using System.Text.RegularExpressions;
using RHI.Core.Deployment;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Paths;

namespace RHI.Core.Tests;

/// <summary>
/// Final ui-stores review, findings 2–4 and 8: every line that embeds an exception's or a platform service's text shows
/// it through the UI language's presentation — the store-save helper (TryPersist), Clear cache, the folder and link
/// openers, the update history and HDR mods dialogs, the scan's problems line — so a PT-BR UI never shows a raw English
/// sentence. Samples are the producers' own texts (constants where they exist) with neutral paths.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class ErrorPresentationTests
{
    private const string P = "/jogos/Exemplo/biblioteca.json";

    public static TheoryData<string> StoreSaveErrors() => new()
    {
        $"Access to the path '{P}.rhi-tmp-0a1b' is denied.",
        AtomicFile.VerifyFailurePrefix + P,
        AtomicFile.VerifyFailurePrefix + P + AtomicFile.TempLeftoverFragment + P + ".rhi-tmp-0a1b",
        AtomicFile.NoFolderPrefix + P,
        $"{P} changed while it was being read. Nothing was changed; try again.",
        $"No space left on device : '{P}'",
    };

    public static TheoryData<string> OpenerErrors() => new()
    {
        LinuxDesktopOpener.DirectoryMissingPrefix + "/jogos/Exemplo",
        LinuxDesktopOpener.NoOpenerMessage,
        $"Access to the path '{P}' is denied.",
        $"Could not find a part of the path '{P}'.",
    };

    /// <summary>
    /// No window line embeds an exception's or opener's text without the presentation: <c>ex.Message</c>, an opener's
    /// <c>error</c> out-value handed to a format, or assigned to a text, must go through <c>Present</c> (directly or via
    /// <see cref="ErrorLineText"/>). Assigning the opener's out parameter itself is the one allowed raw use.
    /// </summary>
    [Fact]
    public void DesktopSources_NeverShowRawErrorText()
    {
        var desktop = Path.Combine(RepoFiles.Root, "src", "RHI.Desktop");
        var raw = Directory.EnumerateFiles(desktop, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (file: Path.GetFileName(f), line, i)))
            .Where(x => RawError.IsMatch(x.line) && !x.line.Contains("Present(", StringComparison.Ordinal)
                        && !AllowedRaw.IsMatch(x.line))
            .Select(x => $"{x.file}:{x.i + 1}: {x.line.Trim()}")
            .ToList();

        Assert.Empty(raw);
    }

    /// <summary>
    /// Council r1: no rhi-cli reply or output (rhi-cli's own, RHI's control socket's, the MCP server's) carries an exception's
    /// text: a fixed sentence, the exception to the log (<c>log(</c> / <c>_log(</c> / <c>DiagnosticLog</c>).
    /// </summary>
    [Fact]
    public void CliSources_NeverReplyWithRawExceptionText()
    {
        var src = Path.Combine(RepoFiles.Root, "src");
        var raw = new[] { "RHI.Cli", "RHI.CliProtocol" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(src, project), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (file: Path.GetFileName(f), line, i)))
            .Where(x => CliRawError.IsMatch(x.line) && !CliLog.IsMatch(x.line))
            .Select(x => $"{x.file}:{x.i + 1}: {x.line.Trim()}")
            .ToList();

        Assert.Empty(raw);
    }

    private static readonly Regex CliRawError = new(@"\bex\.Message\b|\{ex\}");
    private static readonly Regex CliLog = new(@"\b_?log\(|DiagnosticLog\?\.Invoke\(");

    private static readonly Regex RawError = new(@"\bex\.Message\b|\berror\.Message\b|(TF|Format)\(.*\berror\)|Text\s*=\s*error\b");
    private static readonly Regex AllowedRaw = new(@"^\s*error = ex\.Message;|Log\.TryWrite|AppLog\.");
}
