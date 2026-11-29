using System.Text.Json;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Paths;

namespace RHI.Platform.Linux.Detection;

/// <summary>Reads Faugus' own game registry, including prefixes that UMU/Proton has not initialized yet.</summary>
public sealed class FaugusGameDetector : IGameDetector
{
    public string Name => "Faugus";

    public Task<IReadOnlyList<DetectedGame>> DetectAsync(CancellationToken cancellationToken = default)
        => Task.Run<IReadOnlyList<DetectedGame>>(() => DetectIn(GameFiles(LinuxPaths.Home, LinuxPaths.DataHome), LinuxPaths.Home,
            FindLauncherCommand(), cancellationToken), cancellationToken);

    /// <summary>Test seam for Faugus <c>games.json</c> files and the launcher command available to the host.</summary>
    internal static IReadOnlyList<DetectedGame> DetectIn(IEnumerable<string> gameFiles, string home, string? launcherCommand,
        CancellationToken cancellationToken)
    {
        var games = new List<DetectedGame>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in gameFiles.Where(File.Exists).DistinctBy(PathIdentity.Canonicalize))
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(file));
                if (document.RootElement.ValueKind != JsonValueKind.Array) continue;
                foreach (var entry in document.RootElement.EnumerateArray())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!Text(entry, "path", out var executable)) continue;
                    executable = ExpandHome(executable, home);
                    if (!File.Exists(executable) || !seen.Add(PathIdentity.Canonicalize(executable))) continue;
                    var install = ManualGamePathInference.InferInstallRoot(executable);
                    if (!GameRootGuard.IsAcceptable(install)) continue;

                    var prefix = Text(entry, "prefix", out var configuredPrefix)
                        ? CreatedPrefix(ExpandHome(configuredPrefix, home))
                        : null;
                    WinePrefixDetector.PrefixRuntime? runtime = null;
                    if (prefix is not null)
                    {
                        try { runtime = WinePrefixDetector.PrefixRuntime.Read(prefix); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            DetectorDiagnostics.Warn($"Faugus prefix {prefix} has unreadable runtime markers", ex);
                        }
                    }

                    var title = Text(entry, "title", out var configuredTitle)
                        ? configuredTitle
                        : Path.GetFileNameWithoutExtension(executable);
                    var gameId = Text(entry, "gameid", out var configuredId) ? configuredId : null;
                    games.Add(new DetectedGame
                    {
                        Name = title,
                        InstallPath = install,
                        Source = "Faugus",
                        ExecutablePath = executable,
                        LaunchExecutablePath = executable,
                        PrefixPath = prefix,
                        Runner = prefix is null ? "Windows/Proton (prefix not created)"
                            : runtime?.IsProton == true ? "Faugus Proton" : "Faugus Wine",
                        CompatibilityTool = runtime?.Version,
                        CompatibilityLayerType = prefix is null ? null : runtime?.IsProton == true ? "proton" : "wine",
                        WineBinaryPath = runtime?.WineBinary,
                        WineServerPath = runtime?.WineServer,
                        LaunchCommand = launcherCommand is not null && gameId is not null ? launcherCommand + " --game " + Shell(gameId) : null
                    });
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                DetectorDiagnostics.Warn($"Faugus game registry {file} skipped", ex);
            }
        }
        return games;
    }

    internal static IEnumerable<string> GameFiles(string home, string dataHome)
    {
        yield return Path.Combine(dataHome, "faugus-launcher", "games.json");
        yield return Path.Combine(home, ".var", "app", "io.github.Faugus.faugus-launcher", "data", "faugus-launcher", "games.json");
    }

    private static string? FindLauncherCommand()
        => (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(folder => Path.Combine(folder, "faugus-launcher"))
            .FirstOrDefault(File.Exists) is null ? null : "faugus-launcher";

    private static bool Text(JsonElement element, string name, out string value)
    {
        value = "";
        if (!element.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String) return false;
        var candidate = property.GetString();
        if (string.IsNullOrWhiteSpace(candidate)) return false;
        value = candidate;
        return true;
    }

    private static string ExpandHome(string path, string home)
        => path == "~" ? home : path.StartsWith("~/", StringComparison.Ordinal) ? Path.Combine(home, path[2..]) : path;

    private static string? CreatedPrefix(string path)
        => Directory.Exists(Path.Combine(path, "drive_c")) && File.Exists(Path.Combine(path, "system.reg"))
            ? Path.GetFullPath(path)
            : null;

    private static string Shell(string value) => "'" + value.Replace("'", "'\\''") + "'";
}
