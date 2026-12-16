using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Platform.Linux.Launch;

/// <summary>
/// #325 (upstream 2.9.6.7 <c>IsAnyGameRunningFromRhi</c>, Defer while gaming): whether a game RHI launched runs now. Upstream
/// counts the processes it started; RHI Linux often hands a launch to Steam, Heroic or Lutris, so it watches each launched
/// game with the running probe Update All defers games with (the game's executable on a process command line, which Wine and
/// Proton keep). A game counts as running from its launch until it closes, or until it has not shown up within
/// <see cref="AppearWithin"/> (a launcher that never started it), as Play activity watches launches.
/// </summary>
public sealed class LaunchedGameWatch
{
    /// <summary>How long a launched game may take to show up as a process (a launcher starting, a Proton prefix waking).</summary>
    public static readonly TimeSpan AppearWithin = TimeSpan.FromMinutes(3);

    private readonly IGameRunningProbe _probe;
    private readonly Func<DateTime> _utcNow;
    private readonly Func<DetectedGame, string> _key;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _launched = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (DateTime Since, LaunchState How)> _ended = new(StringComparer.Ordinal); // how each last launch ended

    public LaunchedGameWatch(Func<DetectedGame, string> key, IGameRunningProbe? probe = null, Func<DateTime>? utcNow = null)
    {
        _key = key;
        _probe = probe ?? new LinuxGameRunningProbe();
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>A game was started from RHI.</summary>
    public void Launched(DetectedGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        lock (_gate) _launched[_key(game)] = new Entry(game, _utcNow());
    }

    /// <summary>
    /// Whether any game RHI launched runs now (or is still starting). Games that closed, or never showed up, are forgotten.
    /// Reads /proc: call it off the UI thread.
    /// </summary>
    public bool AnyRunning()
    {
        List<(string Key, DetectedGame Game, DateTime Since)> launched;
        lock (_gate) launched = _launched.Select(entry => (entry.Key, entry.Value.Game, entry.Value.Since)).ToList();
        var any = false;
        foreach (var (key, game, since) in launched)
        {
            // C6: a relaunch during the look (a new start time) is a new launch, still starting.
            var state = Look(key, game, since);
            if (state is LaunchState.Starting or LaunchState.Running or LaunchState.Relaunched) any = true;
        }
        return any;
    }

    /// <summary>
    /// w15/overlay (#315): the games RHI launched that run now (seen running, not only starting), newest launch first: the
    /// game the overlay opens over when the desktop doesn't say what is in front, and the only games its pause may stop.
    /// Reads /proc: call it off the UI thread.
    /// </summary>
    public IReadOnlyList<DetectedGame> RunningGames()
    {
        List<(string Key, DetectedGame Game, DateTime Since)> launched;
        lock (_gate) launched = _launched.Select(entry => (entry.Key, entry.Value.Game, entry.Value.Since)).ToList();
        return launched.Where(l => Look(l.Key, l.Game, l.Since) == LaunchState.Running)
            .OrderByDescending(l => l.Since).Select(l => l.Game).ToList();
    }

    /// <summary>
    /// w15/settings-ui-rest (#336, Minimise while a game runs): the launch just made of <paramref name="game"/>, to follow with
    /// <see cref="Follow"/>. Null when it isn't watched (never launched, or already forgotten).
    /// </summary>
    public Launch? Latest(DetectedGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        var key = _key(game);
        lock (_gate) return _launched.TryGetValue(key, out var entry) ? new Launch(key, entry.Since) : null;
    }

    /// <summary>
    /// Where one launch stands, by the same rules as <see cref="AnyRunning"/> (a look at /proc: off the UI thread). Once it has
    /// ended, it keeps answering how it ended until the game is launched again (then <see cref="LaunchState.Relaunched"/>).
    /// </summary>
    public LaunchState Follow(Launch launch)
    {
        DetectedGame game;
        lock (_gate)
        {
            if (_launched.TryGetValue(launch.Key, out var entry)) game = entry.Game; // a relaunch since: Look tells
            else return _ended.TryGetValue(launch.Key, out var end) && end.Since == launch.Since ? end.How : LaunchState.Relaunched;
        }
        return Look(launch.Key, game, launch.Since) ?? LaunchState.Relaunched;
    }

    /// <summary>One look at a launch; null when it was forgotten meanwhile and another launch's end replaced its record.</summary>
    private LaunchState? Look(string key, DetectedGame game, DateTime since)
    {
        // Round 4 S10: each look is numbered before it reads /proc; an answer older than one already taken is not applied (an
        // older "not running" never ends a launch a newer look saw running).
        long look;
        lock (_gate)
        {
            if (!_launched.TryGetValue(key, out var entry))
                return _ended.TryGetValue(key, out var end) && end.Since == since ? end.How : null;
            if (entry.Since != since) return LaunchState.Relaunched;
            look = ++entry.Looks;
        }
        bool running;
        try { running = _probe.IsRunning(game); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { running = false; }
        var now = _utcNow();
        lock (_gate)
        {
            if (!_launched.TryGetValue(key, out var latest))
                return _ended.TryGetValue(key, out var end) && end.Since == since ? end.How : null; // forgotten meanwhile
            if (latest.Since != since) return LaunchState.Relaunched;
            if (look < latest.Applied) return latest.Seen ? LaunchState.Running : LaunchState.Starting; // a newer look answered first
            latest.Applied = look;
            if (running)
            {
                latest.Seen = true;
                return LaunchState.Running;
            }
            if (!latest.Seen && now - since <= AppearWithin) return LaunchState.Starting; // launched moments ago, not shown up yet
            var how = latest.Seen ? LaunchState.Closed : LaunchState.NeverShowedUp; // closed, or the launcher never started it
            _launched.Remove(key);
            _ended[key] = (since, how);
            return how;
        }
    }

    /// <summary>A launch being watched: seen running yet, and its looks (numbered as they start; the newest answer applied).</summary>
    private sealed class Entry(DetectedGame game, DateTime since)
    {
        public DetectedGame Game { get; } = game;
        public DateTime Since { get; } = since;
        public bool Seen { get; set; }
        public long Looks { get; set; }
        public long Applied { get; set; }
    }
}

/// <summary>One launch <see cref="LaunchedGameWatch"/> follows: the game's key and when it was launched.</summary>
public readonly record struct Launch(string Key, DateTime Since);

/// <summary>Where a launch <see cref="LaunchedGameWatch"/> follows stands.</summary>
public enum LaunchState
{
    /// <summary>Launched, not shown up yet, within <see cref="LaunchedGameWatch.AppearWithin"/>.</summary>
    Starting,
    Running,
    /// <summary>Seen running, and gone now.</summary>
    Closed,
    /// <summary>Not seen within <see cref="LaunchedGameWatch.AppearWithin"/>: forgotten (a launcher that never started it).</summary>
    NeverShowedUp,
    /// <summary>The game was launched again since: the newer launch is the one followed.</summary>
    Relaunched,
}
