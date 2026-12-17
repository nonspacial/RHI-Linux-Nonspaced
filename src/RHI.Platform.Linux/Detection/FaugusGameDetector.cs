using System.Text.Json;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Paths;

namespace RHI.Platform.Linux.Detection;

/// <summary>
/// GitHub #8 (pedroribeiro1718): the games Faugus Launcher lists, from its own <c>games.json</c> (Faugus 1.x source,
/// <c>faugus/path_manager.py</c>: <c>$XDG_DATA_HOME/faugus-launcher/games.json</c>, before that
/// <c>$XDG_CONFIG_HOME/faugus-launcher/games.json</c>; the Flatpak's under
/// <c>~/.var/app/io.github.Faugus.faugus-launcher</c>). Each entry names the game's executable and its own prefix; a prefix
/// Faugus has not made yet reads as "prefix not created", and a <c>Linux-Native</c> entry is a native Linux game (RHI never
/// puts Windows DLLs into it). Faugus starts the game (<c>faugus-launcher --game &lt;id&gt;</c>, or through its Flatpak).
/// </summary>
public sealed class FaugusGameDetector : IGameDetector
{
    public const string SourceName = "Faugus";
    public const string FlatpakId = "io.github.Faugus.faugus-launcher";
    public const string Program = "faugus-launcher";
    public const string PrefixNotCreatedRunner = "Windows/Proton (prefix not created)";
    /// <summary>Faugus' runner for a native Linux game (<c>faugus/runner.py</c>).</summary>
    internal const string NativeRunner = "Linux-Native";

    public string Name => SourceName;

    public Task<IReadOnlyList<DetectedGame>> DetectAsync(CancellationToken cancellationToken = default)
        => Task.Run<IReadOnlyList<DetectedGame>>(() => DetectIn(Registries(LinuxPaths.Home, LinuxPaths.DataHome, LinuxPaths.ConfigHome),
            LinuxPaths.Home, ExternalProcess.FindOnPath(Program) is not null, ExternalProcess.FindOnPath("flatpak") is not null,
            cancellationToken), cancellationToken);

    /// <summary>One <c>games.json</c> Faugus may keep, and whether it is the Flatpak's.</summary>
    internal readonly record struct Registry(string Path, bool Flatpak);

    /// <summary>Where Faugus keeps <c>games.json</c>: the current place, the older config place, and the Flatpak's two.</summary>
    internal static IReadOnlyList<Registry> Registries(string home, string dataHome, string configHome)
    {
        var flatpak = System.IO.Path.Combine(home, ".var", "app", FlatpakId);
        return
        [
            new(System.IO.Path.Combine(dataHome, "faugus-launcher", "games.json"), false),
            new(System.IO.Path.Combine(configHome, "faugus-launcher", "games.json"), false),
            new(System.IO.Path.Combine(flatpak, "data", "faugus-launcher", "games.json"), true),
            new(System.IO.Path.Combine(flatpak, "config", "faugus-launcher", "games.json"), true),
        ];
    }

    /// <summary>The prefixes Faugus' entries name (made or not), for <see cref="LauncherOwnedPrefixes"/>.</summary>
    internal static IReadOnlyList<string> KnownPrefixes(IEnumerable<Registry> registries, string home)
    {
        var prefixes = new List<string>();
        foreach (var registry in registries)
            foreach (var entry in ReadEntries(registry.Path))
                if (PrefixOf(entry, home) is { } prefix) prefixes.Add(prefix);
        return prefixes;
    }

    /// <summary>Test seam: the entries of <paramref name="registries"/> as games.</summary>
    internal static IReadOnlyList<DetectedGame> DetectIn(IEnumerable<Registry> registries, string home, bool nativeOnPath, bool flatpakOnPath,
        CancellationToken cancellationToken)
    {
        var games = new List<DetectedGame>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var files = new HashSet<string>(StringComparer.Ordinal);
        foreach (var registry in registries)
        {
            if (!File.Exists(registry.Path) || !files.Add(PathIdentity.Canonicalize(registry.Path))) continue;
            List<JsonElement> entries;
            try { entries = ReadEntriesOrThrow(registry.Path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                DetectorDiagnostics.Warn($"Faugus game list {registry.Path} skipped", ex);
                continue;
            }
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Game(entry, registry, home, nativeOnPath, flatpakOnPath) is { } game && seen.Add(PathIdentity.Canonicalize(game.ExecutablePath!)))
                    games.Add(game);
            }
        }
        return games;
    }

    private static DetectedGame? Game(JsonElement entry, Registry registry, string home, bool nativeOnPath, bool flatpakOnPath)
    {
        var runner = Text(entry, "runner");
        // A "Steam" runner entry's path is a Steam app id, not a file: the file check below leaves it to Steam's detector.
        if (Text(entry, "path") is not { } configured || Expand(configured, home) is not { } executable
            || !System.IO.Path.IsPathRooted(executable) || !File.Exists(executable))
            return null;
        executable = System.IO.Path.GetFullPath(executable);
        var install = ManualGamePathInference.InferInstallRoot(executable);
        if (!GameRootGuard.IsAcceptable(install)) return null;
        var native = string.Equals(runner, NativeRunner, StringComparison.Ordinal);

        string? prefix = null;
        WinePrefixDetector.PrefixRuntime? runtime = null;
        if (!native && PrefixOf(entry, home) is { } configuredPrefix)
        {
            prefix = CreatedPrefix(configuredPrefix);
            if (prefix is not null)
            {
                try { runtime = WinePrefixDetector.PrefixRuntime.Read(prefix); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    DetectorDiagnostics.Warn($"Faugus prefix {prefix} has unreadable runtime markers", ex);
                }
            }
        }

        var gameId = Text(entry, "gameid");
        return new DetectedGame
        {
            Name = Text(entry, "title") ?? System.IO.Path.GetFileNameWithoutExtension(executable),
            InstallPath = install,
            Source = SourceName,
            ExecutablePath = executable,
            LaunchExecutablePath = executable,
            PrefixPath = prefix,
            Runner = native ? GameRunners.NativeLinux
                : prefix is null ? PrefixNotCreatedRunner
                : runtime?.IsProton == true ? "Faugus Proton" : "Faugus Wine",
            CompatibilityTool = native ? null : runtime?.Version ?? runner,
            CompatibilityLayerType = prefix is null ? null : runtime?.IsProton == true ? "proton" : "wine",
            WineBinaryPath = runtime?.WineBinary,
            WineServerPath = runtime?.WineServer,
            LaunchCommand = gameId is null ? null : LaunchCommandFor(gameId, registry.Flatpak, nativeOnPath, flatpakOnPath),
        };
    }

    /// <summary>
    /// How Faugus starts game <paramref name="gameId"/>: <c>faugus-launcher --game &lt;id&gt;</c>, or for the Flatpak's list
    /// <c>flatpak run --command=/app/bin/faugus-launcher io.github.Faugus.faugus-launcher --game &lt;id&gt;</c> (what Faugus
    /// writes into its own desktop shortcuts). Null when neither program is there.
    /// </summary>
    internal static string? LaunchCommandFor(string gameId, bool flatpak, bool nativeOnPath, bool flatpakOnPath)
        => flatpak && flatpakOnPath ? $"flatpak run --command=/app/bin/{Program} {FlatpakId} --game {Shell(gameId)}"
            : !flatpak && nativeOnPath ? $"{Program} --game {Shell(gameId)}"
            : null;

    /// <summary>Council r2 (should 9): a game's entry in a Faugus list: the list, its <c>gameid</c> and its <c>path</c> as written.</summary>
    public sealed record Entry(string Registry, string? GameId, string? Path);

    /// <summary>Council r2 (should 9): whether a Faugus list still has a game's entry, or RHI can't tell (no list, unreadable, malformed).</summary>
    public enum ListState { Listed, Gone, CantTell }

    /// <summary>The entry of Faugus' lists whose executable is <paramref name="game"/>'s (null when none is).</summary>
    public static Entry? Locate(DetectedGame game) => Locate(Registries(LinuxPaths.Home, LinuxPaths.DataHome, LinuxPaths.ConfigHome), LinuxPaths.Home, game);

    internal static Entry? Locate(IEnumerable<Registry> registries, string home, DetectedGame game)
    {
        if (string.IsNullOrWhiteSpace(game.ExecutablePath)) return null;
        var exe = System.IO.Path.GetFullPath(game.ExecutablePath);
        foreach (var registry in registries)
            foreach (var entry in ReadEntries(registry.Path))
                if (Text(entry, "path") is { } configured && Expand(configured, home) is { } expanded && System.IO.Path.IsPathRooted(expanded)
                    && string.Equals(System.IO.Path.GetFullPath(expanded), exe, StringComparison.Ordinal))
                    return new Entry(registry.Path, Text(entry, "gameid"), configured);
        return null;
    }

    /// <summary>
    /// Council r2 (should 9): whether <paramref name="entry"/>'s list still has it (by its <c>gameid</c>, else its <c>path</c>),
    /// read afresh. Only a list read whole that lacks the entry is <see cref="ListState.Gone"/>: a list that is missing,
    /// can't be read or isn't a list of games is <see cref="ListState.CantTell"/>. The game's executable doesn't matter here.
    /// </summary>
    public static ListState StateOf(Entry entry)
    {
        try
        {
            if (!File.Exists(entry.Registry)) return ListState.CantTell;
            using var document = JsonDocument.Parse(File.ReadAllText(entry.Registry));
            if (document.RootElement.ValueKind != JsonValueKind.Array) return ListState.CantTell;
            foreach (var item in document.RootElement.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
                if (entry.GameId is { } id ? Text(item, "gameid") == id : Text(item, "path") == entry.Path) return ListState.Listed;
            return ListState.Gone;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            DetectorDiagnostics.Warn($"Faugus game list {entry.Registry} unreadable; RHI can't tell whether the game is still there", ex);
            return ListState.CantTell;
        }
    }

    private static IEnumerable<JsonElement> ReadEntries(string path)
    {
        if (!File.Exists(path)) return [];
        try { return ReadEntriesOrThrow(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            DetectorDiagnostics.Warn($"Faugus game list {path} unreadable; its prefixes are not known to be Faugus'", ex);
            return [];
        }
    }

    /// <summary>Fix round 1 C12: an entry's <c>prefix</c> as a full path (expanded as Faugus does), or null.</summary>
    private static string? PrefixOf(JsonElement entry, string home)
        => Text(entry, "prefix") is { } configured && Expand(configured, home) is { } expanded && System.IO.Path.IsPathRooted(expanded)
            ? System.IO.Path.GetFullPath(expanded)
            : null;

    // Fix round 1 C12: one parse of a games.json per change (the Faugus detector and the Wine scan's owned prefixes read the
    // same file in one scan): kept while the file's length and write time are the same.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime Written, long Length, List<JsonElement> Entries)> Parsed =
        new(StringComparer.Ordinal);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Parses = new(StringComparer.Ordinal);

    /// <summary>Test seam: how many times the games.json at <paramref name="path"/> was parsed.</summary>
    internal static int ParsesOf(string path) => Parses.GetValueOrDefault(System.IO.Path.GetFullPath(path));

    private static List<JsonElement> ReadEntriesOrThrow(string path)
    {
        var info = new FileInfo(path);
        var key = System.IO.Path.GetFullPath(path);
        if (Parsed.TryGetValue(key, out var cached) && cached.Written == info.LastWriteTimeUtc && cached.Length == info.Length)
            return cached.Entries;
        Parses.AddOrUpdate(key, 1, (_, count) => count + 1);
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var entries = document.RootElement.ValueKind == JsonValueKind.Array
            ? document.RootElement.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).Select(e => e.Clone()).ToList()
            : [];
        Parsed[key] = (info.LastWriteTimeUtc, info.Length, entries);
        return entries;
    }

    private static string? Text(JsonElement element, string name)
        => element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
           && property.GetString() is { } value && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : null;

    /// <summary>Faugus expands <c>~</c> and environment variables (<c>os.path.expandvars(os.path.expanduser(...))</c>); RHI <c>~</c>, <c>$HOME</c> and <c>${HOME}</c>.</summary>
    internal static string? Expand(string path, string home)
    {
        if (path == "~") return home;
        if (path.StartsWith("~/", StringComparison.Ordinal)) path = System.IO.Path.Combine(home, path[2..]);
        path = path.Replace("${HOME}", home, StringComparison.Ordinal);
        if (path.StartsWith("$HOME/", StringComparison.Ordinal) || path == "$HOME") path = home + path["$HOME".Length..];
        return path.Contains('$') ? null : path;
    }

    private static string? CreatedPrefix(string path)
        => Directory.Exists(System.IO.Path.Combine(path, "drive_c")) && File.Exists(System.IO.Path.Combine(path, "system.reg")) ? path : null;

    private static string Shell(string value) => "'" + value.Replace("'", "'\\''") + "'";
}
