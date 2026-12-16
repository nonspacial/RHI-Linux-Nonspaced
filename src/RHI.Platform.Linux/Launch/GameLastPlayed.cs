using System.Text.Json;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Launch.LauncherOptions;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Persistence;
using RHI.Platform.Linux.Settings;

namespace RHI.Platform.Linux.Launch;

/// <summary>
/// w15/library (#343, upstream 2.9.6.5 <c>GameLastPlayed</c>): when each game was last played, for the game list's Last
/// played order. The newest of RHI's own record (a launch from RHI, and the moment RHI saw a game it started close) and,
/// for Steam games, Steam's <c>LastPlayed</c> in every account's <c>userdata/&lt;account&gt;/config/localconfig.vdf</c> (so
/// games started from Steam count too). <see cref="Refresh"/> reads the files (off the UI thread; Steam's only when they
/// changed); <see cref="Get"/> reads the snapshot only, so sorting never touches the disk.
/// </summary>
public sealed class GameLastPlayed
{
    private sealed record Snapshot(IReadOnlyDictionary<string, DateTime> Rhi, IReadOnlyDictionary<int, DateTime> Steam);

    private readonly Func<IEnumerable<string>> _steamRoots;
    private readonly JsonFileStore<Dictionary<string, DateTime>> _history;
    private readonly object _gate = new();
    private readonly Dictionary<string, (DateTime WriteTime, Dictionary<int, DateTime> Apps)> _steamFiles = new(StringComparer.Ordinal);
    private volatile Snapshot _snapshot = new(new Dictionary<string, DateTime>(), new Dictionary<int, DateTime>());

    /// <param name="steamRoots">Steam folders (default <see cref="LinuxPaths.SteamRoots"/>).</param>
    /// <param name="historyPath">RHI's record (default <c>&lt;state&gt;/last-played.json</c>).</param>
    public GameLastPlayed(Func<IEnumerable<string>>? steamRoots = null, string? historyPath = null)
    {
        _steamRoots = steamRoots ?? LinuxPaths.SteamRoots;
        _history = new JsonFileStore<Dictionary<string, DateTime>>(historyPath ?? Path.Combine(LinuxPaths.RhiState, "last-played.json"));
    }

    /// <summary>The times were read at least once.</summary>
    public bool IsLoaded { get; private set; }

    /// <summary>Re-reads RHI's record and Steam's localconfig.vdf files (each only when it changed). Blocking: off the UI thread.</summary>
    public void Refresh()
    {
        lock (_gate)
        {
            var rhi = new Dictionary<string, DateTime>(_history.Load().Value ?? [], StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in SteamFiles())
            {
                seen.Add(file);
                try
                {
                    var time = File.GetLastWriteTimeUtc(file);
                    if (_steamFiles.TryGetValue(file, out var known) && known.WriteTime == time) continue;
                    _steamFiles[file] = (time, SteamLocalConfig.ReadAllLastPlayed(File.ReadAllBytes(file)));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppLog.Warn("last-played", $"Steam's {file} could not be read", ex);
                }
            }
            foreach (var gone in _steamFiles.Keys.Where(file => !seen.Contains(file)).ToArray()) _steamFiles.Remove(gone);
            var steam = new Dictionary<int, DateTime>();
            foreach (var (_, apps) in _steamFiles.Values)
                foreach (var (appId, played) in apps)
                    if (!steam.TryGetValue(appId, out var known) || played > known) steam[appId] = played;
            _snapshot = new Snapshot(rhi, steam);
            IsLoaded = true;
        }
    }

    /// <summary>The game's last played time (UTC), or null when neither RHI nor Steam has one. Cached data only.</summary>
    public DateTime? Get(DetectedGame game)
    {
        var snapshot = _snapshot;
        DateTime? best = snapshot.Rhi.TryGetValue(LinuxGameLibraryStore.GameKey(game), out var rhi) ? rhi : null;
        if (IsSteamGame(game) && game.SteamAppId is int appId && snapshot.Steam.TryGetValue(appId, out var steam) && (best is null || steam > best))
            best = steam;
        return best;
    }

    /// <summary>
    /// Notes that <paramref name="game"/> was played now (a launch from RHI, or the close of a game RHI started). A file
    /// that cannot be written only loses this time; it is logged.
    /// </summary>
    public void RecordPlayed(DetectedGame game, DateTime? utc = null)
    {
        var key = LinuxGameLibraryStore.GameKey(game);
        var when = utc ?? DateTime.UtcNow;
        lock (_gate)
        {
            try
            {
                var load = _history.Load();
                if (load.IsUnreadable) return;
                var history = new Dictionary<string, DateTime>(load.Value ?? [], StringComparer.OrdinalIgnoreCase) { [key] = when };
                _history.Save(history);
                var current = _snapshot;
                var rhi = new Dictionary<string, DateTime>(current.Rhi, StringComparer.OrdinalIgnoreCase) { [key] = when };
                _snapshot = current with { Rhi = rhi };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                AppLog.Warn("last-played", $"the last played time of {game.Name} was not saved", ex);
            }
        }
    }

    private static bool IsSteamGame(DetectedGame game)
        => string.Equals(game.Source, "Steam", StringComparison.OrdinalIgnoreCase);

    private IEnumerable<string> SteamFiles()
    {
        foreach (var root in _steamRoots().Distinct(StringComparer.Ordinal))
        {
            var userdata = Path.Combine(root, "userdata");
            string[] accounts;
            try { accounts = Directory.Exists(userdata) ? Directory.GetDirectories(userdata) : []; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("last-played", $"Steam userdata {userdata} not readable", ex);
                continue;
            }
            foreach (var account in accounts.Order(StringComparer.Ordinal))
            {
                var file = Path.Combine(account, "config", SteamLocalConfig.FileName);
                if (File.Exists(file)) yield return file;
            }
        }
    }
}
