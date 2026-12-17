using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace RHI.Analyzers;

/// <summary>
/// RHI's code-shape rules. Each one used to be a test that read the source text; as a diagnostic it runs on every build,
/// fails on the line that breaks it, and sees through aliases and line breaks because it checks symbols, not text.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RhiAnalyzer : DiagnosticAnalyzer
{
    private const string Category = "RHI";

    private static DiagnosticDescriptor Rule(string id, string title, string message)
        => new(id, title, message, Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor SkipNeedsIssue = Rule("RHI0003",
        "A skipped test names its tracking issue",
        "Skip reason must start with the tracking issue, e.g. Skip = \"#123 why\"");

    internal static readonly DiagnosticDescriptor RepoFilesOnly = Rule("RHI0004",
        "Tests find the repository only through RepoFiles",
        "Locate repository files through RepoFiles; a test that reads the source text usually belongs in RHI.Analyzers (docs/testing.md)");

    internal static readonly DiagnosticDescriptor RawDeploymentWrite = Rule("RHI0010",
        "Deployment code writes files only through the toolkit",
        "'{0}' copies, moves or writes a whole file without the toolkit's fsync and verification; use AtomicFile or the journaled toolkit");

    internal static readonly DiagnosticDescriptor RecursiveWalk = Rule("RHI0011",
        "Recursive walks go through SafeFileEnumeration",
        "A recursive directory walk follows directory links (a Wine prefix's z: points at /); use SafeFileEnumeration");

    internal static readonly DiagnosticDescriptor ExceptionHooks = Rule("RHI0012",
        "Only UiExceptionGuard installs the unhandled-exception hooks",
        "'{0}' is subscribed outside UiExceptionGuard; a second handler logs every crash twice");

    internal static readonly DiagnosticDescriptor DebugOutput = Rule("RHI0013",
        "The desktop app logs to the app log, not to Debug output",
        "'{0}' goes nowhere in a release build; write recovered failures to AppLog");

    internal static readonly DiagnosticDescriptor DataLocation = Rule("RHI0014",
        "RHI's folders come from the data location",
        "An XDG folder joined with \"rhi-linux\" ignores self-contained mode; use LinuxPaths.RhiConfig/RhiData/RhiCache/RhiState");

    internal static readonly DiagnosticDescriptor BlockingInBatch = Rule("RHI0015",
        "INI batch services never block on a task",
        "'{0}' blocks a pool thread inside an INI batch; await it");

    internal static readonly DiagnosticDescriptor GamelessReShadeIni = Rule("RHI0016",
        "ReShade.ini is written through the game overload",
        "Call ReShadeIniManager.Apply(game, …): the game-less overload skips the Nexus search paths and the game root's link rule");

    internal static readonly DiagnosticDescriptor GameBitness = Rule("RHI0017",
        "Game bitness goes through GameArchitecture",
        "Ask GameArchitecture.Of(game): {0}");

    internal static readonly DiagnosticDescriptor TranslatedFormat = Rule("RHI0018",
        "Translated text is formatted with the fallback-aware formatters",
        "string.Format throws on a translation with bad placeholders; use UiLocalizationService.Format/FormatFor");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(
        SkipNeedsIssue, RepoFilesOnly, RawDeploymentWrite, RecursiveWalk, ExceptionHooks, DebugOutput, DataLocation,
        BlockingInBatch, GamelessReShadeIni, GameBitness, TranslatedFormat);

    private static readonly string[] BatchServices = { "UserIniService", "RenoDxPeakNits", "ReShadePresetService", "LumaSettingsService" };
    private static readonly string[] XdgHomes = { "ConfigHome", "DataHome", "CacheHome", "StateHome" };
    private static readonly string[] TranslationCalls = { "T", "TF", "Text", "TextFor" };

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var assembly = start.Compilation.AssemblyName ?? "";
            var isTests = assembly.EndsWith(".Tests", StringComparison.Ordinal);
            var isDesktop = assembly is "RHI" or "RHI.Desktop"; // src/RHI.Desktop builds the assembly RHI
            var isPlatform = assembly == "RHI.Platform.Linux";

            if (isTests)
            {
                start.RegisterSyntaxNodeAction(CheckSkip, SyntaxKind.Attribute);
                start.RegisterSyntaxNodeAction(CheckRepoLookup, SyntaxKind.StringLiteralExpression);
                return;
            }

            start.RegisterOperationAction(op => CheckInvocation(op, isDesktop, isPlatform), OperationKind.Invocation);
            start.RegisterOperationAction(CheckFieldReference, OperationKind.FieldReference);
            start.RegisterOperationAction(CheckRecursiveOption, OperationKind.SimpleAssignment);
            start.RegisterOperationAction(CheckEventSubscription, OperationKind.EventAssignment);
            start.RegisterOperationAction(op => CheckBlockingRead(op), OperationKind.PropertyReference);
            start.RegisterSyntaxNodeAction(CheckForcedArchitecture, SyntaxKind.SimpleMemberAccessExpression);
        });
    }

    // ── tests ─────────────────────────────────────────────────────────────────────

    private static void CheckSkip(SyntaxNodeAnalysisContext ctx)
    {
        var attribute = (AttributeSyntax)ctx.Node;
        if (attribute.ArgumentList is null) return;
        foreach (var arg in attribute.ArgumentList.Arguments)
        {
            if (arg.NameEquals?.Name.Identifier.Text != "Skip") continue;
            if (arg.Expression is LiteralExpressionSyntax literal && literal.Token.ValueText is { } text
                && text.Length > 1 && text[0] == '#' && char.IsDigit(text[1]))
                continue;
            ctx.ReportDiagnostic(Diagnostic.Create(SkipNeedsIssue, arg.GetLocation()));
        }
    }

    private static void CheckRepoLookup(SyntaxNodeAnalysisContext ctx)
    {
        var literal = (LiteralExpressionSyntax)ctx.Node;
        if (literal.Token.ValueText != "RHI-Linux.sln") return;
        if (ContainingTypeName(literal) == "RepoFiles") return;
        ctx.ReportDiagnostic(Diagnostic.Create(RepoFilesOnly, literal.GetLocation()));
    }

    // ── production code ───────────────────────────────────────────────────────────

    private static void CheckInvocation(OperationAnalysisContext ctx, bool isDesktop, bool isPlatform)
    {
        var call = (IInvocationOperation)ctx.Operation;
        var method = call.TargetMethod;
        var type = method.ContainingType?.ToDisplayString() ?? "";
        var name = method.Name;
        var node = call.Syntax;

        if (isPlatform && IsUnder(node, "/RHI.Platform.Linux/Deployment/"))
        {
            var raw = type == "System.IO.File" && (name is "Copy" or "Move" or "Replace"
                          || name.StartsWith("WriteAll", StringComparison.Ordinal) || name.StartsWith("AppendAll", StringComparison.Ordinal))
                      || type == "System.IO.FileInfo" && name is "CopyTo" or "MoveTo";
            if (raw) ctx.ReportDiagnostic(Diagnostic.Create(RawDeploymentWrite, node.GetLocation(), $"{method.ContainingType!.Name}.{name}"));
        }

        if (isDesktop && type == "System.Diagnostics.Debug" && (name.StartsWith("Write", StringComparison.Ordinal) || name == "Print"))
            ctx.ReportDiagnostic(Diagnostic.Create(DebugOutput, node.GetLocation(), $"Debug.{name}"));

        if (type == "System.IO.Path" && name is "Combine" or "Join" && ContainingTypeName(node) != "RhiDataLocation")
            CheckDataLocation(ctx, call);

        if (isPlatform && name == "Wait" && type.StartsWith("System.Threading.Tasks.Task", StringComparison.Ordinal) && InBatchService(node)
            || isPlatform && name == "GetResult" && type.StartsWith("System.Runtime.CompilerServices.", StringComparison.Ordinal) && InBatchService(node))
            ctx.ReportDiagnostic(Diagnostic.Create(BlockingInBatch, node.GetLocation(), name));

        if (type.EndsWith(".ReShadeIniManager", StringComparison.Ordinal) && name == "Apply"
            && method.Parameters.Length > 0 && method.Parameters[0].Type.SpecialType == SpecialType.System_String
            && ContainingTypeName(node) != "ReShadeIniManager")
            ctx.ReportDiagnostic(Diagnostic.Create(GamelessReShadeIni, node.GetLocation()));

        if (type.EndsWith(".PeArchitectureDetector", StringComparison.Ordinal) && name.StartsWith("Detect", StringComparison.Ordinal)
            && !InBitnessResolver(node) && call.Arguments.Any(a => a.Syntax.ToString().IndexOf("ExecutablePath", StringComparison.Ordinal) >= 0))
            ctx.ReportDiagnostic(Diagnostic.Create(GameBitness, node.GetLocation(), "a header read of the game's exe gives Unknown on an encrypted Xbox exe"));

        if (isDesktop && method.ContainingType?.SpecialType == SpecialType.System_String && name == "Format")
        {
            var format = call.Arguments.FirstOrDefault(a => a.Parameter?.Name == "format");
            if (format is not null && IsTranslation(format.Value))
                ctx.ReportDiagnostic(Diagnostic.Create(TranslatedFormat, node.GetLocation()));
        }
    }

    private static void CheckDataLocation(OperationAnalysisContext ctx, IInvocationOperation call)
    {
        // Path.Combine(paths.ConfigHome, "rhi-linux", …) and the params-array form both come through as expressions here.
        var parts = call.Arguments.SelectMany(a => a.Value is IArrayCreationOperation { Initializer: { } init }
            ? init.ElementValues.ToArray() : new[] { a.Value }).Select(v => v.Syntax.ToString()).ToArray();
        for (var i = 1; i < parts.Length; i++)
        {
            if (parts[i] != "\"rhi-linux\"") continue;
            if (XdgHomes.Any(home => parts[i - 1].EndsWith(home, StringComparison.Ordinal)))
                ctx.ReportDiagnostic(Diagnostic.Create(DataLocation, call.Syntax.GetLocation()));
        }
    }

    private static void CheckFieldReference(OperationAnalysisContext ctx)
    {
        var field = ((IFieldReferenceOperation)ctx.Operation).Field;
        if (field.Name == "AllDirectories" && field.ContainingType?.ToDisplayString() == "System.IO.SearchOption" && !InSafeEnumeration(ctx.Operation.Syntax))
            ctx.ReportDiagnostic(Diagnostic.Create(RecursiveWalk, ctx.Operation.Syntax.GetLocation()));
    }

    private static void CheckRecursiveOption(OperationAnalysisContext ctx)
    {
        var assignment = (ISimpleAssignmentOperation)ctx.Operation;
        if (assignment.Target is IPropertyReferenceOperation { Property: { Name: "RecurseSubdirectories" } property }
            && property.ContainingType?.ToDisplayString() == "System.IO.EnumerationOptions"
            && !(assignment.Value.ConstantValue is { HasValue: true, Value: false })
            && !InSafeEnumeration(assignment.Syntax))
            ctx.ReportDiagnostic(Diagnostic.Create(RecursiveWalk, assignment.Syntax.GetLocation()));
    }

    private static void CheckEventSubscription(OperationAnalysisContext ctx)
    {
        var assignment = (IEventAssignmentOperation)ctx.Operation;
        if (!assignment.Adds || assignment.EventReference is not IEventReferenceOperation reference) return;
        var name = reference.Event.Name;
        if (name is not ("UnhandledException" or "UnobservedTaskException")) return;
        if (ContainingTypeName(assignment.Syntax) == "UiExceptionGuard") return;
        ctx.ReportDiagnostic(Diagnostic.Create(ExceptionHooks, assignment.Syntax.GetLocation(), name));
    }

    private static void CheckBlockingRead(OperationAnalysisContext ctx)
    {
        var read = (IPropertyReferenceOperation)ctx.Operation;
        if (read.Property.Name == "Result" && read.Property.ContainingType?.ToDisplayString().StartsWith("System.Threading.Tasks.", StringComparison.Ordinal) == true
            && InBatchService(read.Syntax))
            ctx.ReportDiagnostic(Diagnostic.Create(BlockingInBatch, read.Syntax.GetLocation(), "Result"));
    }

    private static void CheckForcedArchitecture(SyntaxNodeAnalysisContext ctx)
    {
        // A bare ForcedArchitecture fallback skips the package's declared architecture; ??= (filling it in) is fine.
        var access = (MemberAccessExpressionSyntax)ctx.Node;
        if (access.Name.Identifier.Text != "ForcedArchitecture" || InBitnessResolver(access)) return;
        var fallback = access.Parent switch
        {
            BinaryExpressionSyntax b when b.Left == access && b.IsKind(SyntaxKind.CoalesceExpression) => true,
            BinaryExpressionSyntax b when b.IsKind(SyntaxKind.EqualsExpression) => b.ToString().IndexOf("PeArchitecture.X", StringComparison.Ordinal) >= 0,
            IsPatternExpressionSyntax p => p.Pattern.ToString() == "null" || p.Pattern.ToString().IndexOf("PeArchitecture.X", StringComparison.Ordinal) >= 0,
            _ => false,
        };
        if (fallback) ctx.ReportDiagnostic(Diagnostic.Create(GameBitness, access.GetLocation(), "a bare ForcedArchitecture fallback skips the package's declared architecture"));
    }

    // ── helpers ───────────────────────────────────────────────────────────────────

    private static bool IsTranslation(IOperation value)
    {
        while (value is IConversionOperation conversion) value = conversion.Operand;
        if (value is not IInvocationOperation call) return false;
        return call.TargetMethod.ContainingType?.Name == "UiLocalizationService" || TranslationCalls.Contains(call.TargetMethod.Name);
    }

    private static string? ContainingTypeName(SyntaxNode node)
        => node.Ancestors().OfType<BaseTypeDeclarationSyntax>().LastOrDefault()?.Identifier.Text;

    private static bool IsUnder(SyntaxNode node, string folder)
        => (node.SyntaxTree.FilePath ?? "").Replace('\\', '/').IndexOf(folder, StringComparison.Ordinal) >= 0;

    private static bool InBatchService(SyntaxNode node) => BatchServices.Contains(ContainingTypeName(node));

    private static bool InSafeEnumeration(SyntaxNode node) => ContainingTypeName(node) == "SafeFileEnumeration";

    // Exe selection (which file is the game) re-reads headers by design.
    private static bool InBitnessResolver(SyntaxNode node) => ContainingTypeName(node) is "GameArchitecture" or "DetectionHelpers";
}
