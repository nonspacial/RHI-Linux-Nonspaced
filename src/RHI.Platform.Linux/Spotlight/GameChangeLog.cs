using System.Globalization;
using System.Text.RegularExpressions;
using RHI.Core.Services;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Persistence;

namespace RHI.Platform.Linux.Spotlight;

/// <summary>One change. <c>What</c> = the component's name, or <see cref="GameChangeLog.Game"/>. No From = installed, no To = removed.</summary>
public sealed record GameChange(DateTime At, string What, string? From, string? To);

/// <summary>
/// #338 (upstream 2.9.6.10 GameChangeLog): what changed in each game, for Spotlight's Recent changes card: components installed,
/// updated or removed, and updates of the game itself. RHI looks at a game (its component rows and its Steam build) and notes
/// what is different from last time, so it doesn't matter how something changed. Saved in RHI's data folder
/// (<c>game_changes.json</c>, user data). Thread-safe.
/// </summary>
public sealed class GameChangeLog
{
    /// <summary>The game itself (its build).</summary>
    public const string Game = "Game";
    /// <summary>An installed component whose version isn't known.</summary>
    public const string Unknown = "";
    public const int MaxPerGame = 100;

    /// <summary>What's found by reading files: not seeing it doesn't mean it was removed.</summary>
    public static readonly string[] FileNames = [Game, "DLSS Super Resolution", "DLSS Ray Reconstruction", "DLSS Frame Generation", "DLSS Neural Rendering", "Streamline"];

    public sealed class Entry
    {
        public Dictionary<string, string> Now { get; set; } = new(StringComparer.Ordinal);
        public List<GameChange> Log { get; set; } = new();
    }

    public sealed class Data
    {
        public Dictionary<string, Entry> Games { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// What one look at a game found. <c>Managed</c> = what RHI installs, by name, with its version; one that's not in it is
    /// gone. <c>Files</c> = only their version counts (DLSS files, the game's build): they can be found late.
    /// </summary>
    public sealed record Look(string Key, IReadOnlyDictionary<string, string> Managed, IReadOnlyDictionary<string, string> Files);

    private readonly JsonFileStore<Data> _store;
    private readonly Func<DateTime> _utcNow;
    private readonly object _gate = new();
    private readonly HashSet<(string Game, string What)> _missing = new();
    private Data? _data;

    public GameChangeLog(string? path = null, Func<DateTime>? utcNow = null)
    {
        _store = new JsonFileStore<Data>(path ?? Path.Combine(LinuxPaths.RhiData, "game_changes.json"));
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>Raised after a game's changes grew (its key).</summary>
    public event Action<string>? Changed;

    private Data? Load()
    {
        if (_data is not null) return _data;
        var load = _store.Load();
        if (load.IsUnreadable) return null;
        var data = load.Value ?? new Data();
        data.Games = new(data.Games ?? new(), StringComparer.OrdinalIgnoreCase);
        return _data = data;
    }

    /// <summary>Notes what is different from the last look, and saves. Returns the games that changed.</summary>
    public IReadOnlyList<string> Update(IReadOnlyList<Look> looks)
    {
        var changed = new List<string>();
        lock (_gate)
        {
            if (Load() is not { } data) return changed;
            var save = false;
            foreach (var look in looks)
            {
                var first = !data.Games.TryGetValue(look.Key, out var entry);
                if (first) data.Games[look.Key] = entry = new Entry();
                var found = Compare(entry!, look, first, _utcNow(), what => _missing.Add((look.Key, what)), what => _missing.Remove((look.Key, what)), out var different);
                save |= different || first;
                if (found.Count == 0) continue;
                entry!.Log.AddRange(found);
                if (entry.Log.Count > MaxPerGame) entry.Log.RemoveRange(0, entry.Log.Count - MaxPerGame);
                changed.Add(look.Key);
            }
            if (save)
            {
                try { _store.Save(data); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("game-changes", "Recent changes not saved", ex); }
            }
        }
        foreach (var key in changed) Changed?.Invoke(key);
        return changed;
    }

    /// <summary>
    /// The changes between a game's entry and a look at it; the entry is brought up to date. The first look only remembers.
    /// <paramref name="markMissing"/> returns true the first time something is missing (then it waits for the next look: a
    /// component can be gone for a moment while it's replaced); <paramref name="clearMissing"/> forgets that.
    /// </summary>
    public static List<GameChange> Compare(Entry entry, Look look, bool first, DateTime now, Func<string, bool> markMissing, Func<string, bool> clearMissing, out bool different)
    {
        var changes = new List<GameChange>();
        different = false;
        foreach (var (what, version) in look.Managed.Concat(look.Files))
        {
            var file = look.Files.ContainsKey(what);
            clearMissing(what);
            var had = entry.Now.TryGetValue(what, out var before);
            if (had && (before == version || version == Unknown)) continue;
            different = true;
            entry.Now[what] = version;
            if (first) continue;
            if (!had) { if (!file) changes.Add(new(now, what, null, version)); }
            else if (before != Unknown) changes.Add(new(now, what, before, version));
        }
        foreach (var what in entry.Now.Keys.Where(k => !look.Managed.ContainsKey(k) && !look.Files.ContainsKey(k)).ToList())
        {
            if (FileNames.Contains(what) || markMissing(what)) continue;
            clearMissing(what);
            different = true;
            changes.Add(new(now, what, entry.Now[what], null));
            entry.Now.Remove(what);
        }
        return changes;
    }

    /// <summary>A game's changes, newest first.</summary>
    public IReadOnlyList<GameChange> Get(string key)
    {
        lock (_gate) return Load()?.Games.GetValueOrDefault(key)?.Log.AsEnumerable().Reverse().ToList() ?? [];
    }

    /// <summary>The version is lower: the first number that differs is smaller. False when they can't be compared.</summary>
    public static bool IsOlder(string version, string than)
    {
        static List<long> Numbers(string text) =>
            Regex.Matches(text, @"\d{1,18}").Select(m => long.Parse(m.Value, CultureInfo.InvariantCulture)).ToList();
        var (a, b) = (Numbers(version), Numbers(than));
        for (var i = 0; i < Math.Min(a.Count, b.Count); i++)
            if (a[i] != b[i]) return a[i] < b[i];
        return false;
    }

    /// <summary>
    /// The game's own build (upstream ReadBuild), or null. Steam: the app manifest above <c>steamapps/common/&lt;game&gt;</c>
    /// (<c>appmanifest_&lt;id&gt;.acf</c>, <c>buildid</c>). Otherwise, from the install folder up, as upstream: GOG's
    /// <c>goggame-&lt;id&gt;.info</c> / <c>.id</c> (<c>buildId</c>; Heroic's GOG installs have it too) and an Xbox package's
    /// <c>appxmanifest.xml</c> / <c>MicrosoftGame.config</c> (<c>Identity Version</c>). Each folder is listed on its own (never a
    /// recursive walk). Epic's manifests are Windows-side (ProgramData) and not read. Reads files: off the UI thread.
    /// </summary>
    public static string? ReadBuild(string installPath, int? steamAppId)
    {
        try
        {
            if (string.IsNullOrEmpty(installPath) || !Directory.Exists(installPath)) return null;
            var at = installPath.IndexOf("/steamapps/common/", StringComparison.OrdinalIgnoreCase);
            if (at >= 0 && steamAppId is int id)
            {
                var acf = Path.Combine(installPath[..at], "steamapps", $"appmanifest_{id.ToString(CultureInfo.InvariantCulture)}.acf");
                return File.Exists(acf) ? ParseSteamBuild(File.ReadAllText(acf)) : null;
            }
            for (var dir = new DirectoryInfo(installPath); dir is { Parent: not null }; dir = dir.Parent)
            {
                foreach (var gog in dir.EnumerateFiles("goggame-*.i*").Where(f => f.Extension.ToLowerInvariant() is ".id" or ".info"))
                    if (ParseGogBuild(File.ReadAllText(gog.FullName)) is { } build) return build;
                foreach (var name in new[] { "appxmanifest.xml", "MicrosoftGame.config" })
                    if (Path.Combine(dir.FullName, name) is var xml && File.Exists(xml) && ParseXboxVersion(File.ReadAllText(xml)) is { } version)
                        return version;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            AppLog.Warn("game-changes", $"Build of {installPath} not read", ex);
        }
        return null;
    }

    /// <summary>GOG's <c>buildId</c> from a goggame file, or null (upstream).</summary>
    public static string? ParseGogBuild(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object && doc.RootElement.TryGetProperty("buildId", out var build)
                ? Tidy(build.ToString()) : null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>An Xbox package's <c>Identity Version</c>, or null (upstream).</summary>
    public static string? ParseXboxVersion(string xml) =>
        Regex.Match(xml, "<Identity\\b[^>]*\\bVersion\\s*=\\s*\"([0-9.]+)\"") is { Success: true } m ? m.Groups[1].Value : null;

    private static string? Tidy(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim() is { Length: > 60 } t ? t[..60] : text.Trim();

    public static string? ParseSteamBuild(string acf) =>
        Regex.Match(acf, "\"buildid\"\\s+\"(\\d+)\"", RegexOptions.IgnoreCase) is { Success: true } m && m.Groups[1].Value != "0" ? m.Groups[1].Value : null;
}
