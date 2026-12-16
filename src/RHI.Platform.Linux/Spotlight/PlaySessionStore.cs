using System.Text.Json.Serialization;
using RHI.Core.Services;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Persistence;

namespace RHI.Platform.Linux.Spotlight;

/// <summary>One time a game was played (upstream 2.9.6.10 PlaySession). Times are UTC.</summary>
public sealed class PlaySession
{
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    /// <summary>Time the game ran; less than End - Start after a break.</summary>
    public long Seconds { get; set; }
    /// <summary>Only for entries made from Steam's total: when RHI had last looked at it. The clock times aren't known then.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? SteamSince { get; set; }

    [JsonIgnore] public bool FromSteam => SteamSince is not null;
}

/// <summary>
/// #338 (upstream 2.9.6.10 PlaySessionStore): when each game was played, for Spotlight's Play activity card. RHI adds a minute
/// to each game it sees running (<see cref="PlayActivityRecorder"/>). For Steam games played while RHI wasn't running, the growth
/// of Steam's own total since RHI last looked becomes one entry, on the day Steam says the game was last played. Saved in RHI's
/// data folder (<c>play_sessions.json</c>, user data: an unreadable file is copied aside and never written over). Thread-safe.
/// </summary>
public sealed class PlaySessionStore
{
    /// <summary>A shorter break doesn't start a new session.</summary>
    public static readonly TimeSpan Break = TimeSpan.FromMinutes(15);
    public const int MaxPerGame = 1500;
    /// <summary>Steam's total counts the launcher and loading too: a smaller difference isn't a session.</summary>
    public const int SteamLeastMinutes = 5;

    public sealed class Data
    {
        /// <summary>By the game's library key.</summary>
        public Dictionary<string, List<PlaySession>> Games { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>From Steam's totals, by AppID.</summary>
        public Dictionary<int, List<PlaySession>> Steam { get; set; } = new();
        public Dictionary<int, int> SteamMinutes { get; set; } = new();
        public DateTime? SteamCheckedUtc { get; set; }
    }

    private readonly JsonFileStore<Data> _store;
    private readonly object _gate = new();
    private readonly Func<DateTime> _utcNow;
    private Data? _data;
    private bool _dirty;
    private bool _unreadable;

    public PlaySessionStore(string? path = null, Func<DateTime>? utcNow = null)
    {
        _store = new JsonFileStore<Data>(path ?? DefaultPath);
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public static string DefaultPath => Path.Combine(LinuxPaths.RhiData, "play_sessions.json");

    public string FilePath => _store.FilePath;

    /// <summary>Raised (on the caller's thread) after a game's sessions grew.</summary>
    public event Action<string>? Changed;

    private Data Load()
    {
        if (_data is not null) return _data;
        var load = _store.Load();
        if (load.IsUnreadable)
        {
            _unreadable = true;
            return new Data(); // asked again next time; never saved over
        }
        _unreadable = false;
        var data = load.Value ?? new Data();
        data.Games = new(data.Games ?? new(), StringComparer.OrdinalIgnoreCase);
        data.Steam ??= new();
        data.SteamMinutes ??= new();
        return _data = data;
    }

    /// <summary>Writes what changed since the last save. False when the file could not be written.</summary>
    public bool Save()
    {
        lock (_gate)
        {
            if (!_dirty || _data is null || _unreadable) return true;
            try
            {
                _store.Save(_data);
                _dirty = false;
                Saves++;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("play-activity", "Play sessions not saved", ex);
                return false;
            }
        }
    }

    /// <summary>The game ran for <paramref name="time"/> until now (saved by <see cref="Save"/>).</summary>
    public void Add(string gameKey, TimeSpan time)
    {
        lock (_gate)
        {
            var data = Load();
            if (_unreadable) return;
            if (!data.Games.TryGetValue(gameKey, out var list)) data.Games[gameKey] = list = new();
            Extend(list, _utcNow(), time);
            _dirty = true;
        }
        Changed?.Invoke(gameKey);
    }

    /// <summary>Adds to the last session, or starts one after a break (upstream Extend).</summary>
    public static void Extend(List<PlaySession> list, DateTime now, TimeSpan time)
    {
        if (list.Count > 0 && list[^1] is var last && now - last.End <= Break && now >= last.End)
        {
            last.End = now;
            last.Seconds += (long)time.TotalSeconds;
            return;
        }
        list.Add(new() { Start = now - time, End = now, Seconds = (long)time.TotalSeconds });
        if (list.Count > MaxPerGame) list.RemoveRange(0, list.Count - MaxPerGame);
    }

    /// <summary>
    /// Compares Steam's totals with the last ones seen. Returns how many sessions were added. Marked to be saved only when
    /// something changed (a session added, an app or a total Steam didn't have before); every call saves what waits, so an
    /// unchanged minute writes nothing unless an earlier write failed.
    /// </summary>
    public int SyncSteam(IReadOnlyDictionary<int, SteamAppTimes> apps)
    {
        if (apps.Count == 0) return 0;
        int added;
        bool changed;
        lock (_gate)
        {
            var data = Load();
            if (_unreadable) return 0;
            var before = new Dictionary<int, int>(data.SteamMinutes);
            var first = data.SteamCheckedUtc is null;
            added = SyncSteam(data, apps, _utcNow());
            changed = added > 0 || first || before.Count != data.SteamMinutes.Count
                      || data.SteamMinutes.Any(m => !before.TryGetValue(m.Key, out var was) || was != m.Value);
            if (changed) _dirty = true;
        }
        Save(); // also after an unchanged minute: a write that failed before is tried again (Save skips when nothing waits)
        return added;
    }

    /// <summary>Saves done (tests count them).</summary>
    public int Saves { get; private set; }

    /// <summary>An app seen for the first time only gets its total remembered (upstream SyncSteam).</summary>
    public static int SyncSteam(Data data, IReadOnlyDictionary<int, SteamAppTimes> apps, DateTime now)
    {
        var added = 0;
        foreach (var (id, times) in apps)
        {
            var known = data.SteamMinutes.TryGetValue(id, out var before);
            data.SteamMinutes[id] = times.Minutes;
            // A game that wasn't in Steam's list last time was started since then
            if (!known && data.SteamCheckedUtc is null) continue;
            var grown = times.Minutes - (known ? before : 0);
            if (grown < SteamLeastMinutes || times.LastPlayedUtc is not { } last || data.SteamCheckedUtc is not { } since) continue;
            if (last > now) last = now;
            var start = last.AddMinutes(-grown - 5);
            // Last played before that: an old game that only turned up now (another account, a family library)
            if (!known && last < since.AddMinutes(-grown - 5)) continue;
            if (!data.Steam.TryGetValue(id, out var list)) data.Steam[id] = list = new();
            list.Add(new() { Start = last, End = last, Seconds = grown * 60L, SteamSince = start < since ? start : since });
            added++;
        }
        data.SteamCheckedUtc = now;
        return added;
    }

    /// <summary>A game's sessions, oldest first. Steam's entries are left out where RHI was counting itself.</summary>
    public List<PlaySession> Get(string gameKey, int? steamAppId)
    {
        lock (_gate)
        {
            var data = Load();
            return Merge(data.Games.GetValueOrDefault(gameKey), steamAppId is int id ? data.Steam.GetValueOrDefault(id) : null);
        }
    }

    /// <summary>
    /// w15/overlay (#403, upstream's Total playtime from Steam's records): Steam's own total for the app as RHI last read it
    /// from Steam's local files, in minutes; null when Steam has none.
    /// </summary>
    public int? SteamTotalMinutes(int appId)
    {
        lock (_gate) return Load().SteamMinutes.TryGetValue(appId, out var minutes) && minutes > 0 ? minutes : null;
    }

    /// <summary>w15/overlay (#403): the time RHI itself counted the game running, and since when (null when none).</summary>
    public (TimeSpan Time, DateTime Since)? CountedByRhi(string gameKey)
    {
        lock (_gate)
        {
            if (Load().Games.GetValueOrDefault(gameKey) is not { Count: > 0 } list) return null;
            return (TimeSpan.FromSeconds(list.Sum(s => s.Seconds)), list[0].Start);
        }
    }

    /// <summary>When RHI last counted the game running, or null.</summary>
    public DateTime? LastEnd(string gameKey)
    {
        lock (_gate) return Load().Games.GetValueOrDefault(gameKey) is { Count: > 0 } list ? list[^1].End : null;
    }

    public static List<PlaySession> Merge(IReadOnlyList<PlaySession>? own, IReadOnlyList<PlaySession>? steam)
    {
        static PlaySession Copy(PlaySession s) => new() { Start = s.Start, End = s.End, Seconds = s.Seconds, SteamSince = s.SteamSince };
        own ??= Array.Empty<PlaySession>();
        var list = own.Select(Copy).ToList();
        foreach (var s in steam ?? Array.Empty<PlaySession>())
        {
            // What RHI counted since the last look is part of Steam's growth; the rest was played without RHI
            var counted = own.Where(o => o.End > s.SteamSince && o.Start < s.End + Break).Sum(o => o.Seconds);
            if (counted == 0) list.Add(Copy(s));
        }
        return list.OrderBy(s => s.Start).ToList();
    }

    /// <summary>Seconds per local day, from <paramref name="first"/> on. A session over midnight counts for both days.</summary>
    public static long[] PerDay(IEnumerable<PlaySession> sessions, DateOnly first, int days, TimeZoneInfo zone)
    {
        var result = new long[days];
        void Put(DateTime local, double seconds)
        {
            var i = DateOnly.FromDateTime(local).DayNumber - first.DayNumber;
            if (i >= 0 && i < days) result[i] += (long)Math.Round(seconds);
        }
        foreach (var s in sessions)
        {
            var start = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(s.Start, DateTimeKind.Utc), zone);
            var end = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(s.End, DateTimeKind.Utc), zone);
            var length = (end - start).TotalSeconds;
            if (length <= 0 || start.Date == end.Date) { Put(start, s.Seconds); continue; }
            for (var at = start; at < end;)
            {
                var next = at.Date.AddDays(1) < end ? at.Date.AddDays(1) : end;
                Put(at, s.Seconds * (next - at).TotalSeconds / length);
                at = next;
            }
        }
        return result;
    }
}
