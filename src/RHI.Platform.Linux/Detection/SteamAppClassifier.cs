using RHI.Core.Models;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Detection;

/// <summary>
/// Decides from Steam's own records (not names) whether an installed app is a game and how Steam runs
/// it: <c>appmanifest</c> <c>StateFlags</c>, the app type and platforms in Steam's app cache (<c>appcache/appinfo.vdf</c> or,
/// #386, the <c>appcache/appinfo/appinfo_XX.vdf</c> shards),
/// and the per-app compatibility tool in <c>config/config.vdf</c> <c>CompatToolMapping</c>. When Steam
/// has no record for an app, the old name list and prefix test still apply.
/// </summary>
internal sealed class SteamAppClassifier
{
    internal enum LaunchPlatform { Unknown, Native, Windows }

    // App types Steam installs that are never games (runtimes, Proton, redistributables, SteamVR,
    // controller configs, soundtracks). Game, Application, Demo, Beta and unknown types stay listed.
    private static readonly HashSet<string> NonGameTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Tool", "Config", "DLC", "Music", "Video", "Series", "Hardware", "Driver", "Plugin"
    };

    private readonly IReadOnlyDictionary<int, SteamAppInfo.Entry> _appInfo;
    private readonly IReadOnlyDictionary<int, string> _compatTools;
    private readonly string? _defaultCompatTool;
    private readonly IReadOnlyDictionary<uint, string> _shortcutTools;
    private readonly bool _appCachePresent;

    private SteamAppClassifier(IReadOnlyDictionary<int, SteamAppInfo.Entry> appInfo, IReadOnlyDictionary<int, string> compatTools, string? defaultCompatTool,
        IReadOnlyDictionary<uint, string> shortcutTools, bool appCachePresent)
    {
        _appCachePresent = appCachePresent;
        _appInfo = appInfo;
        _compatTools = compatTools;
        _defaultCompatTool = defaultCompatTool;
        _shortcutTools = shortcutTools;
    }

    public static SteamAppClassifier Load(string steamRoot, IEnumerable<string> libraries)
        => Load(steamRoot, libraries, new HashSet<int>(), SteamAppInfoCache.Shared);

    /// <summary>Test seam: <paramref name="extraAppIds"/> are classified as well as the libraries' apps, from <paramref name="cache"/>.</summary>
    internal static SteamAppClassifier Load(string steamRoot, IEnumerable<string> libraries, IReadOnlySet<int> extraAppIds, SteamAppInfoCache cache)
    {
        var appIds = new HashSet<int>(extraAppIds);
        foreach (var library in libraries)
        {
            var steamapps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(steamapps)) continue;
            try
            {
                foreach (var acf in Directory.EnumerateFiles(steamapps, "appmanifest_*.acf"))
                    if (SteamGameDetector.ExtractAppIdFromAcfFilename(Path.GetFileName(acf)) is int id) appIds.Add(id);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The detector reports nothing for an unreadable library either.
                DetectorDiagnostics.Warn($"Steam library {steamapps} unreadable; its apps are not classified", ex);
            }
        }

        // #386: the single appcache/appinfo.vdf of older clients or the appcache/appinfo/appinfo_XX.vdf shards of current ones.
        var appInfo = cache.ReadFor(steamRoot, appIds);
        var (tools, defaultTool, shortcutTools) = ReadMapping(Path.Combine(steamRoot, "config", "config.vdf"));
        return new SteamAppClassifier(appInfo, tools, defaultTool, shortcutTools, SteamAppInfoCache.Present(steamRoot));
    }

    /// <summary>Bit 4 of <c>StateFlags</c> is "fully installed"; a missing value is not held against the app.</summary>
    public static bool IsFullyInstalled(string? stateFlags)
        => string.IsNullOrWhiteSpace(stateFlags) || !long.TryParse(stateFlags, out var flags) || (flags & 4) != 0;

    public bool IsNotAGame(int? appId, string name, string installDir)
    {
        if (appId is int id && _appInfo.TryGetValue(id, out var entry) && !string.IsNullOrWhiteSpace(entry.Type))
            return NonGameTypes.Contains(entry.Type.Trim());
        return DetectionHelpers.IsKnownSteamTool(name, installDir);
    }

    /// <summary>#353: Steam's own cache says Valve Anti-Cheat protects the app (read offline, upstream 2.9.6.6).</summary>
    public bool IsVac(int? appId) => appId is int id && _appInfo.TryGetValue(id, out var entry) && entry.IsVac;

    /// <summary>
    /// #346 (upstream 2.9.5 b3bc5a8 <c>FixPlaceholderNames</c>): Steam writes <c>appid_&lt;id&gt;</c> (or no name) into a
    /// manifest when it installs a game before it has the app's details, and keeps it until the game updates. The name
    /// for such a manifest: the one in appinfo.vdf, else the placeholder, else (no name at all) the install folder.
    /// Any other name is the manifest's.
    /// </summary>
    public string NameFor(int? appId, string? manifestName, string installDir)
    {
        if (!IsPlaceholderName(manifestName, appId)) return manifestName!;
        if (appId is int id && _appInfo.TryGetValue(id, out var entry) && !string.IsNullOrWhiteSpace(entry.Name)) return entry.Name.Trim();
        return string.IsNullOrWhiteSpace(manifestName) ? installDir : manifestName;
    }

    /// <summary>No name, or <c>appid_&lt;digits&gt;</c> naming this app (upstream <c>SteamAppInfoReader.IsPlaceholderName</c>).</summary>
    internal static bool IsPlaceholderName(string? name, int? appId)
        => string.IsNullOrWhiteSpace(name)
           || (name.StartsWith("appid_", StringComparison.OrdinalIgnoreCase) && name.Length > 6 && name[6..].All(char.IsAsciiDigit)
               && (appId is null || name[6..] == appId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    public LaunchPlatform Platform(int? appId)
    {
        if (appId is not int id) return LaunchPlatform.Unknown;
        if (_compatTools.TryGetValue(id, out var tool))
            return IsLinuxRuntime(tool) ? LaunchPlatform.Native : LaunchPlatform.Windows;
        if (_appInfo.TryGetValue(id, out var entry) && !string.IsNullOrWhiteSpace(entry.OsList))
            return entry.OsList.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Contains("linux", StringComparer.OrdinalIgnoreCase)
                ? LaunchPlatform.Native
                : LaunchPlatform.Windows;
        return LaunchPlatform.Unknown;
    }

    /// <summary>
    /// #386: Valve Anti-Cheat by Steam's own cache (store category 8). <see cref="SteamAppInfo.VacStatus.Unknown"/> when the
    /// cache has no readable entry for the app (no cache, an unknown format, a damaged shard or entry): never "not VAC".
    /// </summary>
    public SteamAppInfo.VacStatus Vac(int? appId)
        => appId is int id && _appInfo.TryGetValue(id, out var entry)
            ? entry.IsVac ? SteamAppInfo.VacStatus.Yes : SteamAppInfo.VacStatus.No
            : SteamAppInfo.VacStatus.Unknown;

    /// <summary>
    /// w15/reshade (#353 × #386): the game's VAC status: <see cref="Vac"/>, except that Unknown with no app cache at all is
    /// <see cref="GameVacStatus.NotRead"/> (no notice, as upstream) and Unknown with one is the "may use VAC" notice.
    /// </summary>
    public GameVacStatus GameVac(int? appId) => Vac(appId) switch
    {
        SteamAppInfo.VacStatus.Yes => GameVacStatus.Yes,
        SteamAppInfo.VacStatus.No => GameVacStatus.No,
        _ => _appCachePresent ? GameVacStatus.Unknown : GameVacStatus.NotRead,
    };

    /// <summary>The tool Steam will run the app with: its own mapping, else the global default for Windows-only apps.</summary>
    public string? CompatTool(int? appId)
    {
        if (appId is not int id) return null;
        if (_compatTools.TryGetValue(id, out var tool)) return IsLinuxRuntime(tool) ? null : tool;
        return Platform(appId) == LaunchPlatform.Windows ? _defaultCompatTool : null;
    }

    /// <summary>
    /// #176: the tool the user forced for a non-Steam shortcut (keyed by the shortcut's unsigned id); null = none or a
    /// Linux runtime. Steam's global default does not apply to shortcuts.
    /// </summary>
    public string? ShortcutCompatTool(uint shortcutId)
        => _shortcutTools.TryGetValue(shortcutId, out var tool) && !IsLinuxRuntime(tool) ? tool : null;

    // Steam Linux Runtime mappings run a native build inside a container; they are not Proton.
    private static bool IsLinuxRuntime(string tool)
        => tool.StartsWith("steamlinuxruntime", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Per-app tool names; an empty name or <c>None</c> (the user unticked "force a compatibility tool";
    /// both spellings occur in real files) is no mapping.
    /// Key <c>0</c> is the global default Steam applies to Windows-only apps.
    /// </summary>
    internal static (IReadOnlyDictionary<int, string> Tools, string? DefaultTool) ReadCompatToolMapping(string configVdf)
    {
        var (tools, defaultTool, _) = ReadMapping(configVdf);
        return (tools, defaultTool);
    }

    // Steam app ids fit an int; non-Steam shortcut ids have the top bit set (#176) and are kept apart, unsigned.
    private static (Dictionary<int, string> Tools, string? DefaultTool, Dictionary<uint, string> ShortcutTools) ReadMapping(string configVdf)
    {
        var tools = new Dictionary<int, string>();
        var shortcutTools = new Dictionary<uint, string>();
        string? defaultTool = null;
        if (!File.Exists(configVdf)) return (tools, null, shortcutTools);
        SteamKeyValues root;
        try { root = SteamKeyValues.Parse(File.ReadAllText(configVdf)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DetectorDiagnostics.Warn($"Steam {configVdf} unreadable; compatibility tools come from appinfo alone", ex);
            return (tools, null, shortcutTools);
        }

        var mapping = root.Child("InstallConfigStore", "Software", "Valve", "Steam", "CompatToolMapping");
        if (mapping is null) return (tools, null, shortcutTools);
        foreach (var (key, entry) in mapping.Children)
        {
            var name = entry.Value("name")?.Trim();
            if (string.IsNullOrEmpty(name) || name.Equals("None", StringComparison.OrdinalIgnoreCase)) continue;
            if (int.TryParse(key, out var id))
            {
                if (id == 0) defaultTool = name;
                else tools[id] = name;
            }
            else if (uint.TryParse(key, out var shortcutId)) shortcutTools[shortcutId] = name;
        }
        return (tools, defaultTool, shortcutTools);
    }
}
