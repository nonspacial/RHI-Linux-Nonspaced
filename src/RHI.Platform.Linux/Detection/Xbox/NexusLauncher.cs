using System.Text.Json;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Detection.Xbox;

/// <summary>
/// GitHub #1 (pedroribeiro1718): Nexus Launcher (<c>xodus-nexus</c>, Xodus' successor) keeps its titles outside the payload, in
/// <c>~/.config/xodus-nexus/launcher-state.json</c>: each title's 16-hex id, its payload folder and runtime family. The prefix
/// is <c>&lt;data&gt;/compatdata/&lt;id&gt;/pfx</c> beside <c>settings.runtimeRoot</c>, and the runtime in use is the release
/// <c>variants/&lt;family&gt;/current.json</c> names (only that release's Wine: another, or the system's, could run wineboot
/// over a prefix it did not make). A title is attached only once its prefix exists. Nexus starts a title with
/// <c>--nexus-profile &lt;state folder&gt; --launch-game &lt;id&gt;</c>.
/// </summary>
internal static class NexusLauncher
{
    public const string StateFolder = "xodus-nexus";
    public const string StateFileName = "launcher-state.json";
    public const string RunnerName = "Nexus Launcher";
    /// <summary>The temporary copy Nexus makes beside a title while it streams it.</summary>
    public const string ChainFolderPrefix = ".xodus-chain-";

    /// <summary>One title Nexus lists, with its prefix and the Wine of its runtime when RHI could resolve it.</summary>
    internal sealed record Title(string Prefix, string Id, string Profile, string? Runtime, string? Wine, string? WineServer)
    {
        /// <summary>How Nexus starts this title (RHI's AppImage variables are removed from every launch, AppImageEnvironment).</summary>
        public string LaunchCommand(string launcher)
            => $"{launcher} --nexus-profile {OwningAppLocator.Shell(Profile)} --launch-game {OwningAppLocator.Shell(Id)}";
    }

    /// <summary>The titles in <paramref name="stateFile"/> whose prefix exists, keyed by their payload folder (canonical).</summary>
    internal static IReadOnlyDictionary<string, Title> Titles(string? stateFile)
    {
        var titles = new Dictionary<string, Title>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(stateFile) || !File.Exists(stateFile)) return titles;
        try
        {
            using var doc = JsonDocument.Parse(XboxInstallerInstance.ReadSmall(stateFile, 16 * 1024 * 1024));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return titles;
            var runtimeRoot = root.TryGetProperty("settings", out var settings) && settings.ValueKind == JsonValueKind.Object
                ? XboxInstallerInstance.String(settings, "runtimeRoot")
                : null;
            var dataRoot = runtimeRoot is null ? null : Path.GetDirectoryName(runtimeRoot);
            var profile = Path.GetDirectoryName(Path.GetFullPath(stateFile));
            if (runtimeRoot is null || !Path.IsPathRooted(runtimeRoot) || dataRoot is null || profile is null ||
                !root.TryGetProperty("games", out var games) || games.ValueKind != JsonValueKind.Array)
                return titles;

            foreach (var game in games.EnumerateArray())
            {
                if (game.ValueKind != JsonValueKind.Object) continue;
                var id = XboxInstallerInstance.String(game, "id");
                var path = XboxInstallerInstance.String(game, "path");
                if (id is null || path is null || !Path.IsPathRooted(path) || id.Length != 16 || !id.All(char.IsAsciiHexDigit)) continue;
                var prefix = Path.Combine(dataRoot, "compatdata", id, "pfx");
                if (!Directory.Exists(Path.Combine(prefix, "drive_c"))) continue;
                var runtime = Runtime(runtimeRoot, XboxInstallerInstance.String(game, "runtime"));
                titles.TryAdd(PathIdentity.Canonicalize(path), new Title(prefix, id, profile, runtime.Name, runtime.Wine, runtime.WineServer));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            DetectorDiagnostics.Warn($"Nexus Launcher state {stateFile} unreadable; its Wine/Proton prefixes were not detected", ex);
        }
        return titles;
    }

    /// <summary>The Wine of the release <c>variants/&lt;family&gt;/current.json</c> selects (its 64-hex <c>buildId</c>), or none.</summary>
    private static (string? Name, string? Wine, string? WineServer) Runtime(string runtimeRoot, string? family)
    {
        if (string.IsNullOrWhiteSpace(family) || !family.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')) return default;
        var pointer = Path.Combine(runtimeRoot, "variants", family, "current.json");
        try
        {
            if (!File.Exists(pointer)) return (family, null, null);
            using var doc = JsonDocument.Parse(XboxInstallerInstance.ReadSmall(pointer, 64 * 1024));
            var buildId = doc.RootElement.ValueKind == JsonValueKind.Object ? XboxInstallerInstance.String(doc.RootElement, "buildId") : null;
            if (buildId is null || buildId.Length != 64 || !buildId.All(char.IsAsciiHexDigit)) return (family, null, null);
            var bin = Path.Combine(runtimeRoot, "variants", family, "releases", buildId, "files", "bin");
            var wine = Path.Combine(bin, "wine");
            var wineServer = Path.Combine(bin, "wineserver");
            return File.Exists(wine) && File.Exists(wineServer) ? (family, wine, wineServer) : (family, null, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            DetectorDiagnostics.Warn($"Nexus Launcher runtime selection {pointer} unreadable; its Wine binary was not detected", ex);
            return (family, null, null);
        }
    }
}
