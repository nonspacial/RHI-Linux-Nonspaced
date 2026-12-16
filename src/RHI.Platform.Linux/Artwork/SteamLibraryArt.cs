using System.Text;
using RHI.Core.Services;
using RHI.Platform.Linux.Spotlight;

namespace RHI.Platform.Linux.Artwork;

/// <summary>
/// #340 (upstream 2.9.5 SteamLibraryArtService): the art the user set for their games in their own Steam library, so Spotlight
/// shows the same covers and banners as Steam does. Steam keeps them per account in <c>userdata/&lt;account&gt;/config/grid/</c>
/// (Linux, native or Flatpak Steam): <c>{id}p.png|jpg</c> = cover (600 × 900), <c>{id}_hero.png|jpg</c> = banner. <c>{id}</c> is the
/// Steam AppID, or for a non-Steam game added to Steam the shortcut's id from <c>config/shortcuts.vdf</c> (binary KeyValues;
/// matched to RHI's game by the shortcut's executable being inside the game's folder, or by name, letters and digits only).
/// Read only: RHI never writes into Steam's folders. Read again only when the grid folder or shortcuts.vdf changed.
/// </summary>
public sealed class SteamLibraryArt
{
    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".webp"];

    private readonly Func<string?> _configFolder;
    private readonly object _gate = new();
    private string? _dir;
    private DateTime _gridStamp;
    private Dictionary<string, string> _grid = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _shortcutsStamp;
    private List<Shortcut> _shortcuts = [];

    public sealed record Shortcut(uint AppId, string AppName, string Exe, string StartDir)
    {
        public string Executable { get; } = Exe.Trim().Trim('"');
        public string NameKey { get; } = TimeToBeatService.Key(AppName);
    }

    /// <param name="configFolder">The account's <c>userdata/&lt;account&gt;/config</c> folder, or null (<see cref="SteamUserData.ConfigFolder"/>).</param>
    public SteamLibraryArt(Func<string?> configFolder) => _configFolder = configFolder;

    /// <summary>
    /// The user's own Steam art for this game: a non-Steam shortcut's art first (that's the entry the user sees for a game
    /// owned elsewhere), then the Steam AppID's. Null when there is none.
    /// </summary>
    public string? TryGet(int? appId, string gameName, string? installPath, ArtworkKind kind)
    {
        try
        {
            lock (_gate)
            {
                if (!Refresh() || _grid.Count == 0) return null;
                var suffix = kind == ArtworkKind.Cover ? "p" : "_hero";
                foreach (var shortcut in Match(_shortcuts, gameName, installPath))
                    if (_grid.TryGetValue(shortcut.AppId + suffix, out var file)) return file;
                if (appId is int id && id > 0 && _grid.TryGetValue(id + suffix, out var steam)) return steam;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("artwork", $"Steam library art for {gameName} not read", ex); }
        return null;
    }

    private bool Refresh()
    {
        var dir = _configFolder();
        if (!string.Equals(dir, _dir, StringComparison.Ordinal))
        {
            _dir = dir;
            _gridStamp = _shortcutsStamp = default;
            _grid = new(StringComparer.OrdinalIgnoreCase);
            _shortcuts = [];
        }
        if (string.IsNullOrEmpty(_dir)) return false;

        // A folder's write time changes when files are added, removed or renamed
        var gridDir = Path.Combine(_dir, "grid");
        var gridStamp = Directory.Exists(gridDir) ? Directory.GetLastWriteTimeUtc(gridDir) : DateTime.MinValue;
        if (gridStamp != _gridStamp)
        {
            _gridStamp = gridStamp;
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (gridStamp != DateTime.MinValue)
                foreach (var f in Directory.EnumerateFiles(gridDir))
                {
                    var ext = Path.GetExtension(f);
                    if (!Extensions.Contains(ext, StringComparer.OrdinalIgnoreCase)) continue;
                    var stem = Path.GetFileNameWithoutExtension(f);
                    // png before jpg when both exist (Steam writes one; tools sometimes leave the other)
                    if (!map.TryGetValue(stem, out var existing) || Rank(ext) < Rank(Path.GetExtension(existing))) map[stem] = f;
                }
            _grid = map;
        }

        var vdf = Path.Combine(_dir, "shortcuts.vdf");
        var vdfStamp = File.Exists(vdf) ? File.GetLastWriteTimeUtc(vdf) : DateTime.MinValue;
        if (vdfStamp != _shortcutsStamp)
        {
            _shortcutsStamp = vdfStamp;
            _shortcuts = vdfStamp == DateTime.MinValue ? [] : ParseShortcuts(File.ReadAllBytes(vdf));
        }
        return true;
    }

    private static int Rank(string ext) => Array.FindIndex(Extensions, e => e.Equals(ext, StringComparison.OrdinalIgnoreCase));

    /// <summary>Shortcuts for this game: its executable is inside the game's folder, or the names match (letters and digits).</summary>
    public static IEnumerable<Shortcut> Match(IReadOnlyList<Shortcut> shortcuts, string gameName, string? installPath)
    {
        if (shortcuts.Count == 0) yield break;
        var folder = string.IsNullOrWhiteSpace(installPath) ? null : installPath.TrimEnd('/') + "/";
        var name = TimeToBeatService.Key(gameName);
        foreach (var shortcut in shortcuts)
        {
            var byPath = folder is { Length: > 1 } && shortcut.Executable.StartsWith(folder, StringComparison.Ordinal);
            var byName = name.Length > 0 && shortcut.NameKey == name;
            if (byPath || byName) yield return shortcut;
        }
    }

    // ---- shortcuts.vdf (binary KeyValues) ----------------------------------------------------------------------------
    // Each entry: type byte, NUL-terminated UTF-8 name, value. 0x00 = nested map (ends with 0x08), 0x01 = string,
    // 0x02 = int32, 0x03 = float, 0x04 = pointer, 0x06 = colour (4 bytes), 0x07 / 0x0A = 64-bit.

    /// <summary>The shortcuts in a shortcuts.vdf file. Entries without an id are skipped; a damaged file gives what was read.</summary>
    public static List<Shortcut> ParseShortcuts(byte[] data)
    {
        var result = new List<Shortcut>();
        var pos = 0;
        try
        {
            var root = ReadMap(data, ref pos);
            if (Get(root, "shortcuts") is not Dictionary<string, object> list) return result;
            foreach (var entry in list.Values)
            {
                if (entry is not Dictionary<string, object> sc || Get(sc, "appid") is not int id || id == 0) continue;
                result.Add(new Shortcut(unchecked((uint)id), Get(sc, "AppName") as string ?? "", Get(sc, "Exe") as string ?? "", Get(sc, "StartDir") as string ?? ""));
            }
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException)
        {
            AppLog.Warn("artwork", $"shortcuts.vdf ends early or is damaged; {result.Count} shortcut(s) read", ex);
        }
        return result;
    }

    private static object? Get(Dictionary<string, object> map, string key)
        => map.FirstOrDefault(kv => string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)).Value;

    private static Dictionary<string, object> ReadMap(byte[] d, ref int pos)
    {
        var map = new Dictionary<string, object>(StringComparer.Ordinal);
        while (pos < d.Length)
        {
            var type = d[pos++];
            if (type == 0x08) break;
            var name = ReadString(d, ref pos);
            object value;
            switch (type)
            {
                case 0x00: value = ReadMap(d, ref pos); break;
                case 0x01: value = ReadString(d, ref pos); break;
                case 0x02:
                    if (pos + 4 > d.Length) throw new IndexOutOfRangeException();
                    value = BitConverter.ToInt32(d, pos); pos += 4; break;
                case 0x03 or 0x04 or 0x06: value = 0; pos += 4; break;
                case 0x07 or 0x0A: value = 0L; pos += 8; break;
                default: throw new ArgumentException($"Unknown value type 0x{type:X2} at {pos}");
            }
            map[name] = value;
        }
        return map;
    }

    private static string ReadString(byte[] d, ref int pos)
    {
        var end = Array.IndexOf(d, (byte)0, pos);
        if (end < 0) throw new IndexOutOfRangeException();
        var s = Encoding.UTF8.GetString(d, pos, end - pos);
        pos = end + 1;
        return s;
    }
}

/// <summary>What a game's artwork is chosen from (upstream ArtSource).</summary>
public sealed record ArtSource(string GameKey, int? AppId, string GameName, string? InstallPath, bool UseLibrary, bool AutoSteamGridDb);

/// <summary>
/// #340 (upstream 2.9.5 SteamArtworkService.TryResolveNow / ResolveAsync): which image a game shows. 1. the art the user picked in
/// RHI (Artwork menu, Browse); 2. the art they set in their Steam library (Settings › Accounts &amp; Data › Artwork, on by default);
/// 3. Steam's store art; 4. SteamGridDB's top-rated image, only when Steam has none for the game and a SteamGridDB key is saved
/// (the same Settings card, on by default).
/// </summary>
public sealed class ArtworkResolver
{
    private readonly SteamArtworkService _steam;
    private readonly SteamLibraryArt? _library;
    private readonly SteamGridDbService? _sgdb;

    public ArtworkResolver(SteamArtworkService steam, SteamLibraryArt? library, SteamGridDbService? sgdb)
    {
        _steam = steam;
        _library = library;
        _sgdb = sgdb;
    }

    /// <summary>The image to show that is already on disk, or null when it has to be downloaded first.</summary>
    public string? TryResolveNow(ArtSource s, ArtworkKind kind)
    {
        if (_steam.TryGetCustom(s.GameKey, kind) is { } custom) return custom;
        if (s.UseLibrary && _library?.TryGet(s.AppId, s.GameName, s.InstallPath, kind) is { } library) return library;
        if (s.AppId is int id && _steam.TryGetCached(id, kind) is { } steam) return steam;
        // SteamGridDB's pick only stands in for Steam art Steam doesn't have
        if (s.AutoSteamGridDb && (s.AppId is not int missId || _steam.IsKnownMiss(missId, kind)) && _sgdb?.TryGetAuto(s.GameKey, kind) is { } auto) return auto;
        return null;
    }

    /// <summary>
    /// Downloads the image when <see cref="TryResolveNow"/> found none: Steam's art, else SteamGridDB's. Null when there is none.
    /// For a game with an AppID, SteamGridDB only stands in once Steam said it has no such art (a remembered miss); a Steam
    /// request that failed (offline, a timeout) says nothing about the game, so nothing is asked of SteamGridDB then.
    /// </summary>
    public async Task<string?> ResolveAsync(ArtSource s, ArtworkKind kind, CancellationToken cancellationToken)
    {
        if (s.AppId is int id)
        {
            if (await _steam.GetAsync(id, kind, cancellationToken).ConfigureAwait(false) is { } steam) return steam;
            if (!_steam.IsKnownMiss(id, kind)) return null;
        }
        if (!s.AutoSteamGridDb || _sgdb is null || cancellationToken.IsCancellationRequested) return null;
        return await _sgdb.GetAutoAsync(s.GameKey, s.AppId, s.GameName, kind, cancellationToken).ConfigureAwait(false);
    }
}
