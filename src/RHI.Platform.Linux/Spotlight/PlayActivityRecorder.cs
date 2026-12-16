using System.Globalization;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;

namespace RHI.Platform.Linux.Spotlight;

/// <summary>
/// #338 (Linux): the Steam games running now, from <c>/proc</c>, with when each started. Steam starts every game, native or
/// under Proton, through its reaper: <c>…/ubuntu12_32/reaper SteamLaunch AppId=&lt;id&gt; -- …</c> (as Steam's own console log
/// shows), and the reaper lives as long as the game. Only the command line's first three arguments are compared, so no other
/// process (a shell whose text mentions it) counts. The start is the reaper's: <c>/proc/stat</c>'s <c>btime</c> plus field 22 of
/// <c>/proc/&lt;pid&gt;/stat</c> in clock ticks (100 a second, Linux's USER_HZ). A process that can't be read is skipped.
/// </summary>
public static class SteamRunningApps
{
    public const int ClockTicksPerSecond = 100;

    /// <summary>The running Steam apps and when each started (UTC; the earliest when one runs twice).</summary>
    public static IReadOnlyDictionary<int, DateTime> Find(string procRoot = "/proc")
    {
        var found = new Dictionary<int, DateTime>();
        IEnumerable<string> dirs;
        try { dirs = Directory.EnumerateDirectories(procRoot); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return found; }
        var boot = BootTime(procRoot);
        foreach (var dir in dirs)
        {
            var name = Path.GetFileName(dir);
            if (name.Length == 0 || !name.All(char.IsAsciiDigit)) continue;
            try
            {
                var path = Path.Combine(dir, "cmdline");
                if (!File.Exists(path) || AppIdOf(File.ReadAllBytes(path)) is not int id) continue;
                var started = StartedAt(Path.Combine(dir, "stat"), boot);
                if (!found.TryGetValue(id, out var known) || started < known) found[id] = started;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return found;
    }

    /// <summary>The AppID a reaper command line (NUL-separated arguments) runs, or null for any other process.</summary>
    public static int? AppIdOf(byte[] cmdline) => AppIdOf(System.Text.Encoding.UTF8.GetString(cmdline).Split('\0'));

    /// <summary>The AppID a reaper's arguments (<c>reaper SteamLaunch AppId=&lt;id&gt; …</c>) run, or null for any other process.</summary>
    public static int? AppIdOf(IReadOnlyList<string> args)
    {
        if (args.Count < 3 || !string.Equals(Path.GetFileName(args[0]), "reaper", StringComparison.Ordinal)) return null;
        if (args[1] != "SteamLaunch" || !args[2].StartsWith("AppId=", StringComparison.Ordinal)) return null;
        return int.TryParse(args[2].AsSpan(6), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;
    }

    /// <summary>When the PC started (<c>btime</c> in /proc/stat), or the Unix epoch when it can't be read.</summary>
    public static DateTime BootTime(string procRoot)
    {
        try
        {
            foreach (var line in File.ReadLines(Path.Combine(procRoot, "stat")))
                if (line.StartsWith("btime ", StringComparison.Ordinal)
                    && long.TryParse(line.AsSpan(6).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
                    return DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return DateTime.UnixEpoch;
    }

    /// <summary>A process's start from its <c>stat</c> file: field 22, after the command name in brackets (which may hold spaces).</summary>
    public static DateTime StartedAt(string statFile, DateTime boot)
    {
        try
        {
            var text = File.ReadAllText(statFile);
            var after = text.LastIndexOf(')');
            if (after < 0) return boot;
            var fields = text[(after + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            // fields[0] is field 3 (state): field 22 is fields[19]
            return fields.Length > 19 && long.TryParse(fields[19], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                ? boot.AddSeconds((double)ticks / ClockTicksPerSecond) : boot;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return boot; }
    }
}

/// <summary>
/// #338 (upstream 2.9.6.10 PlaytimeTick + PlaySessionStore): records Play activity while RHI is open or in the tray. Once a
/// minute (<see cref="Tick"/>) one game gets that minute, as upstream counts one game a tick. The games seen running: one started
/// from RHI (any store; watched with the running probe from its launch until it closes, or until it hasn't shown up within three
/// minutes) and every Steam game in the library whose reaper runs (<see cref="SteamRunningApps"/>, so games started from Steam
/// itself count too). Of those, the one started last gets the minute. Linux deviation: upstream counts the game in front (a
/// Windows foreground-window check); Wayland tells no app which window has the focus, so the latest started stands in for it.
/// Steam's own totals are compared every tick (<see cref="PlaySessionStore.SyncSteam(IReadOnlyDictionary{int, SteamAppTimes})"/>)
/// for time played while RHI wasn't running.
/// </summary>
public sealed class PlayActivityRecorder
{
    public static readonly TimeSpan TickEvery = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan AppearWithin = TimeSpan.FromMinutes(3);

    private readonly PlaySessionStore _store;
    private readonly Func<IReadOnlyList<DetectedGame>> _library;
    private readonly Func<DetectedGame, string> _key;
    private readonly IGameRunningProbe _running;
    private readonly Func<IReadOnlyDictionary<int, DateTime>> _steamRunning;
    private readonly Func<IReadOnlyDictionary<int, SteamAppTimes>> _steamTimes;
    private readonly Func<DateTime> _utcNow;
    private readonly object _gate = new();
    private readonly Dictionary<string, (DetectedGame Game, DateTime Since, bool Seen)> _launched = new(StringComparer.OrdinalIgnoreCase);

    public PlayActivityRecorder(PlaySessionStore store, Func<IReadOnlyList<DetectedGame>> library, Func<DetectedGame, string> key,
        IGameRunningProbe? running = null, Func<IReadOnlyDictionary<int, DateTime>>? steamRunning = null,
        Func<IReadOnlyDictionary<int, SteamAppTimes>>? steamTimes = null, Func<DateTime>? utcNow = null)
    {
        _store = store;
        _library = library;
        _key = key;
        _running = running ?? new LinuxGameRunningProbe();
        _steamRunning = steamRunning ?? (() => SteamRunningApps.Find());
        _steamTimes = steamTimes ?? (() => new Dictionary<int, SteamAppTimes>());
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>A game was started from RHI: it is watched until it closes.</summary>
    public void Launched(DetectedGame game)
    {
        lock (_gate) _launched[_key(game)] = (game, _utcNow(), false);
    }

    /// <summary>
    /// One look (call once a minute, off the UI thread). Returns the key of the game that got the minute (none, or one).
    /// </summary>
    public IReadOnlyList<string> Tick()
    {
        var now = _utcNow();
        var running = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase); // key → when it started
        List<(string Key, DetectedGame Game, DateTime Since, bool Seen)> launched;
        lock (_gate) launched = _launched.Select(l => (l.Key, l.Value.Game, l.Value.Since, l.Value.Seen)).ToList();
        foreach (var (key, game, since, seen) in launched)
        {
            bool isRunning;
            try { isRunning = _running.IsRunning(game); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { isRunning = false; }
            lock (_gate)
            {
                if (isRunning) _launched[key] = (game, since, true);
                else if (seen || now - since > AppearWithin) _launched.Remove(key); // closed, or never showed up
            }
            if (isRunning) running[key] = since;
        }

        IReadOnlyDictionary<int, DateTime> steam;
        try { steam = _steamRunning(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { steam = new Dictionary<int, DateTime>(); }
        if (steam.Count > 0)
            foreach (var game in _library())
                if (game.SteamAppId is int id && steam.TryGetValue(id, out var started) && string.Equals(game.Source, "Steam", StringComparison.OrdinalIgnoreCase))
                    running.TryAdd(_key(game), started); // started from RHI too: RHI's launch time stands

        var counted = ChooseOne(running);
        foreach (var key in counted) _store.Add(key, TickEvery);
        if (counted.Count > 0) _store.Save();
        try
        {
            if (_steamTimes() is { Count: > 0 } totals && _store.SyncSteam(totals) is > 0 and var added)
                AppLog.Current?.Write("play-activity", $"{added} session(s) from Steam's totals");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("play-activity", "Steam's totals not read", ex); }
        return counted;
    }

    /// <summary>The game started last among those running (one a tick, as upstream); none when nothing runs.</summary>
    public static IReadOnlyList<string> ChooseOne(IReadOnlyDictionary<string, DateTime> running)
        => running.Count == 0 ? [] : [running.OrderByDescending(r => r.Value).ThenBy(r => r.Key, StringComparer.Ordinal).First().Key];
}
