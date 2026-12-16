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
    private readonly Dictionary<string, (DetectedGame Game, DateTime Since, bool Seen)> _launched = new(StringComparer.Ordinal);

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
        lock (_gate) _launched[_key(game)] = (game, _utcNow(), false);
    }

    /// <summary>
    /// Whether any game RHI launched runs now (or is still starting). Games that closed, or never showed up, are forgotten.
    /// Reads /proc: call it off the UI thread.
    /// </summary>
    public bool AnyRunning()
    {
        List<(string Key, DetectedGame Game, DateTime Since, bool Seen)> launched;
        lock (_gate) launched = _launched.Select(entry => (entry.Key, entry.Value.Game, entry.Value.Since, entry.Value.Seen)).ToList();
        var now = _utcNow();
        var any = false;
        foreach (var (key, game, since, seen) in launched)
        {
            bool running;
            try { running = _probe.IsRunning(game); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { running = false; }
            lock (_gate)
            {
                // C6: the entry as it is now; a relaunch during the look (a new start time) is a new launch, still starting.
                if (!_launched.TryGetValue(key, out var latest)) continue; // forgotten meanwhile
                if (latest.Since != since)
                {
                    any = true;
                    continue;
                }
                if (running) _launched[key] = (latest.Game, since, true);
                else if (seen || now - since > AppearWithin)
                {
                    _launched.Remove(key); // closed, or the launcher never started it
                    continue;
                }
            }
            any = true; // running, or launched moments ago and not shown up yet
        }
        return any;
    }
}
