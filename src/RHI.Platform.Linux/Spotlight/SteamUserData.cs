using System.Globalization;
using RHI.Core.Services;
using RHI.Platform.Linux.Achievements;
using RHI.Platform.Linux.Launch.LauncherOptions;

namespace RHI.Platform.Linux.Spotlight;

/// <summary>A Steam app's total playtime (minutes) and when it was last played, from Steam's localconfig.vdf.</summary>
public readonly record struct SteamAppTimes(int Minutes, DateTime? LastPlayedUtc);

/// <summary>
/// w15/spotlight (#338–#340): the signed-in Steam account's own folder, <c>&lt;steam&gt;/userdata/&lt;account&gt;</c>, under
/// native or Flatpak Steam (<see cref="SteamLocalFiles"/>'s roots, the first that has the account's folder). Read only: RHI
/// never writes into Steam's folders. What Spotlight reads there:
/// <list type="bullet">
/// <item><c>config/localconfig.vdf</c>: each app's <c>Playtime</c> (minutes) and <c>LastPlayed</c> (Unix time), as upstream's
/// SteamPlaytimeService reads it on Windows;</item>
/// <item><c>config/grid/</c> and <c>config/shortcuts.vdf</c>: the art the user set in the Steam library (<see cref="SteamLibraryArt"/>);</item>
/// <item><c>760/remote/&lt;appid&gt;/screenshots/</c>: Steam's screenshots of a game.</item>
/// </list>
/// </summary>
public sealed class SteamUserData
{
    private readonly SteamLocalFiles _steam;
    private readonly object _gate = new();
    private string? _folder;
    private DateTime _checkedUtc;
    private (DateTime Stamp, string Path, IReadOnlyDictionary<int, SteamAppTimes> Apps)? _times;

    public SteamUserData(SteamLocalFiles? steam = null) => _steam = steam ?? new SteamLocalFiles();

    /// <summary>The account's <c>userdata/&lt;account&gt;</c> folder, or null. Looked up again at most once a minute.</summary>
    public string? AccountFolder()
    {
        lock (_gate)
        {
            if (_folder is not null && DateTime.UtcNow - _checkedUtc < TimeSpan.FromMinutes(1)) return _folder.Length == 0 ? null : _folder;
            _checkedUtc = DateTime.UtcNow;
            _folder = "";
            foreach (var root in _steam.Roots())
            {
                if (_steam.AccountId(root) is not { } account) continue;
                var folder = Path.Combine(root, "userdata", account.ToString(CultureInfo.InvariantCulture));
                if (!Directory.Exists(folder)) continue;
                _folder = folder;
                break;
            }
            return _folder.Length == 0 ? null : _folder;
        }
    }

    public string? ConfigFolder() => AccountFolder() is { } account ? Path.Combine(account, "config") : null;

    /// <summary>Steam's screenshot folder for a game (it may not exist yet), or null without a Steam account.</summary>
    public string? ScreenshotFolder(int appId)
        => AccountFolder() is { } account ? Path.Combine(account, "760", "remote", appId.ToString(CultureInfo.InvariantCulture), "screenshots") : null;

    /// <summary>Every app's playtime and last played time; read again only when localconfig.vdf changed. Empty without Steam.</summary>
    public IReadOnlyDictionary<int, SteamAppTimes> AppTimes()
    {
        if (ConfigFolder() is not { } config) return new Dictionary<int, SteamAppTimes>();
        var path = Path.Combine(config, SteamLocalConfig.FileName);
        try
        {
            if (!File.Exists(path)) return new Dictionary<int, SteamAppTimes>();
            var stamp = File.GetLastWriteTimeUtc(path);
            lock (_gate)
                if (_times is { } cached && cached.Stamp == stamp && cached.Path == path) return cached.Apps;
            var apps = ParseAppTimes(File.ReadAllBytes(path));
            lock (_gate) _times = (stamp, path, apps);
            return apps;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            AppLog.Warn("steam-playtime", $"{path} not read", ex);
            return new Dictionary<int, SteamAppTimes>();
        }
    }

    /// <summary>The apps block's Playtime and LastPlayed values (localconfig.vdf's bytes).</summary>
    public static IReadOnlyDictionary<int, SteamAppTimes> ParseAppTimes(byte[] localConfig)
    {
        var result = new Dictionary<int, SteamAppTimes>();
        foreach (var (id, values) in SteamLocalConfig.ReadApps(localConfig, "Playtime", "LastPlayed"))
        {
            var minutes = values.TryGetValue("Playtime", out var p) && int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var m) ? m : 0;
            DateTime? last = values.TryGetValue("LastPlayed", out var l) && long.TryParse(l, NumberStyles.None, CultureInfo.InvariantCulture, out var unix) && unix > 0
                ? DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime : null;
            if (minutes > 0 || last is not null) result[id] = new SteamAppTimes(minutes, last);
        }
        return result;
    }
}
