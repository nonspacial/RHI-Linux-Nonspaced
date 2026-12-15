using System.Diagnostics;
using System.Globalization;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Paths;

namespace RHI.Platform.Linux.Displays;

/// <summary>
/// #371 #372 #373: the <c>kscreen-doctor</c> arguments RHI runs, one argument vector entry each (never a shell string).
/// Every flag here is in kscreen-doctor 6.8's <c>--help</c> and parser (libkscreen <c>doctor.cpp</c>): <c>mode</c>,
/// <c>hdr</c>, <c>iccprofile</c> / <c>hdrIccProfile</c>, <c>colorProfileSource</c> / <c>hdrColorProfileSource</c>,
/// <c>vrrpolicy</c>, <c>enable</c> / <c>disable</c>, <c>mirror</c> and <c>position</c>. kscreen-doctor splits each argument on
/// '.', so an output name never holds one; a mode is passed by id or by its own <c>W</c>x<c>H</c>@<c>Hz</c> name.
/// </summary>
public static class KScreenCommands
{
    private static string Out(string output)
        => KScreenOutputs.IsOutputName(output) ? output : throw new ArgumentException("Not a KScreen output name.", nameof(output));

    public static string Mode(string output, string modeIdOrName) => $"output.{Out(output)}.mode.{modeIdOrName}";

    public static string Hdr(string output, bool on) => $"output.{Out(output)}.hdr.{(on ? "enable" : "disable")}";

    public static string Vrr(string output, VrrPolicy policy) => $"output.{Out(output)}.vrrpolicy.{policy.ToString().ToLowerInvariant()}";

    public static string Enable(string output) => $"output.{Out(output)}.enable";

    public static string Disable(string output) => $"output.{Out(output)}.disable";

    /// <summary><paramref name="source"/> null = stop mirroring (<c>mirror.none</c>).</summary>
    public static string Mirror(string output, string? source) => $"output.{Out(output)}.mirror.{(source is null ? "none" : Out(source))}";

    public static string Position(string output, int x, int y)
        => string.Create(CultureInfo.InvariantCulture, $"output.{Out(output)}.position.{x},{y}");

    /// <summary>The ICC profile file for the output's SDR (<paramref name="hdr"/> false) or HDR mode.</summary>
    public static string IccProfile(string output, string path, bool hdr)
        => ColourProfiles.IsUsablePath(path)
            ? $"output.{Out(output)}.{(hdr ? "hdrIccProfile" : "iccprofile")}.{path}"
            : throw new ArgumentException("Not an ICC profile path RHI passes on.", nameof(path));

    public static string ColourSource(string output, ColourProfileSource source, bool hdr)
    {
        var value = source switch
        {
            ColourProfileSource.SRgb when !hdr => "sRGB",
            ColourProfileSource.Icc => "ICC",
            ColourProfileSource.Edid => "EDID",
            _ => throw new ArgumentException("kscreen-doctor takes sRGB (SDR only), ICC or EDID.", nameof(source))
        };
        return $"output.{Out(output)}.{(hdr ? "hdrColorProfileSource" : "colorProfileSource")}.{value}";
    }
}

/// <summary>
/// #371 #372 #373: finds and runs <c>kscreen-doctor</c> (on PATH, absolute folders only) through <see cref="ExternalProcess"/>
/// with a time limit. The runner is a seam: tests answer with recorded <c>kscreen-doctor -j</c> output and never touch a
/// real display.
/// </summary>
public sealed class KScreenDoctorRunner
{
    public const string Tool = "kscreen-doctor";

    private static readonly TimeSpan ToolTimeout = TimeSpan.FromSeconds(15);
    private readonly Func<string, string?> _environment;
    private readonly Func<string, IReadOnlyList<string>, CancellationToken, Task<ExternalProcessResult>> _run;

    /// <param name="environment">PATH lookup (test seam).</param>
    /// <param name="run">Runs the tool (absolute path, arguments); test seam. Default: <see cref="ExternalProcess.RunAsync"/>.</param>
    public KScreenDoctorRunner(Func<string, string?>? environment = null,
        Func<string, IReadOnlyList<string>, CancellationToken, Task<ExternalProcessResult>>? run = null)
    {
        _environment = environment ?? LinuxPaths.Environment;
        _run = run ?? RunToolAsync;
    }

    /// <summary>The tool's absolute path, or null when it is not on PATH.</summary>
    public string? FindTool()
    {
        foreach (var dir in (_environment("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Path.IsPathRooted(dir)) continue;
            string candidate;
            try { candidate = Path.Combine(dir, Tool); }
            catch (ArgumentException) { continue; }
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>The outputs now (<c>-j</c>, then <c>-o</c> for the colour sources). Throws when the tool fails or answers oddly.</summary>
    public async Task<IReadOnlyList<KScreenOutput>> ReadAsync(CancellationToken cancellationToken = default)
    {
        var tool = FindTool() ?? throw new InvalidOperationException("kscreen-doctor is not installed.");
        var json = await _run(tool, ["-j"], cancellationToken).ConfigureAwait(false);
        if (json.ExitCode != 0) throw new InvalidOperationException(LastLine(json));
        string? text = null;
        try
        {
            var outputs = await _run(tool, ["-o"], cancellationToken).ConfigureAwait(false);
            if (outputs.ExitCode == 0) text = outputs.StandardOutput;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            AppLog.Warn("displays", "kscreen-doctor -o failed; colour profile sources unknown", ex);
        }
        return KScreenOutputs.Parse(json.StandardOutput, text);
    }

    /// <summary>Applies <paramref name="arguments"/> in one kscreen-doctor run (it applies them together). True when it said so.</summary>
    public async Task<KScreenRunResult> ApplyAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
    {
        if (arguments.Count == 0) return new(true, "");
        if (FindTool() is not { } tool) return new(false, "kscreen-doctor is not installed.");
        try
        {
            var result = await _run(tool, arguments, cancellationToken).ConfigureAwait(false);
            // kscreen-doctor exits 0 after a parse error it reported (doctor.cpp applies what it parsed and exits 0):
            // its "not found" and "Wrong input" lines count as failures.
            var said = (result.StandardError + "\n" + result.StandardOutput);
            var refused = said.Contains("not found", StringComparison.OrdinalIgnoreCase) || said.Contains("Wrong input", StringComparison.OrdinalIgnoreCase)
                          || said.Contains("Unable to set", StringComparison.OrdinalIgnoreCase)
                          || said.Contains("Could not", StringComparison.OrdinalIgnoreCase) || said.Contains("Failed", StringComparison.OrdinalIgnoreCase);
            if (result.ExitCode != 0 || refused)
            {
                AppLog.Warn("displays", $"kscreen-doctor {string.Join(' ', arguments)} failed: {LastLine(result)}");
                return new(false, LastLine(result));
            }
            AppLog.Current?.Write("displays", $"kscreen-doctor {string.Join(' ', arguments)}");
            return new(true, "");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            AppLog.Warn("displays", "kscreen-doctor failed", ex);
            return new(false, "");
        }
    }

    /// <summary>The absolute argument vector (tool, then arguments) for the launch shell to run after the game, or null.</summary>
    public IReadOnlyList<string>? CommandFor(IReadOnlyList<string> arguments)
        => FindTool() is { } tool && arguments.Count > 0 ? [tool, .. arguments] : null;

    private static Task<ExternalProcessResult> RunToolAsync(string toolPath, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo(toolPath);
        foreach (var argument in arguments) psi.ArgumentList.Add(argument);
        return ExternalProcess.RunAsync(psi, ToolTimeout, cancellationToken);
    }

    internal static string LastLine(ExternalProcessResult? result)
    {
        var text = (result?.StandardError ?? "").Trim();
        if (text.Length == 0) text = (result?.StandardOutput ?? "").Trim();
        if (text.Length == 0) return result is null ? "?" : $"exit code {result.ExitCode}";
        return text.Split('\n')[^1].Trim();
    }
}

/// <summary>What one kscreen-doctor run did. <see cref="Detail"/> is the tool's last line (for the log, never the UI).</summary>
public sealed record KScreenRunResult(bool Ok, string Detail);

/// <summary>
/// #371 (upstream's calibration buttons, Linux equivalent): opens KDE's own Display Configuration page
/// (<c>systemsettings kcm_kscreen</c>), where its HDR calibration and colour profile settings live.
/// </summary>
public static class KdeDisplaySettings
{
    public const string Program = "systemsettings";
    public const string Module = "kcm_kscreen";

    /// <summary>Starts it (found on PATH, absolute folders only). False when it isn't installed or didn't start.</summary>
    public static bool TryOpen(Func<string, string?>? environment = null)
    {
        environment ??= LinuxPaths.Environment;
        var path = (environment("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(Path.IsPathRooted).Select(dir => Path.Combine(dir, Program)).FirstOrDefault(File.Exists);
        if (path is null) return false;
        try
        {
            var psi = new ProcessStartInfo(path) { UseShellExecute = false };
            psi.ArgumentList.Add(Module);
            using var process = Process.Start(psi);
            return process is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            AppLog.Warn("displays", "could not open KDE's display settings", ex);
            return false;
        }
    }
}
