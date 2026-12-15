namespace RHI.Platform.Linux.Paths;

public static class LinuxPaths
{
    // Test seam: an environment (HOME, XDG_*, PATH, XDG_DATA_DIRS) for one async flow, so a test can run the app's own
    // detector list against a whole fake system without changing the process environment parallel tests share.
    private static readonly AsyncLocal<IReadOnlyDictionary<string, string>?> FlowEnvironment = new();

    /// <summary>
    /// Test seam: <see cref="Home"/>, the XDG folders and <see cref="Environment"/> read <paramref name="environment"/> (a
    /// missing variable is unset) in this async flow and the tasks it starts, until the result is disposed.
    /// </summary>
    internal static IDisposable UseEnvironmentInThisFlow(IReadOnlyDictionary<string, string> environment)
    {
        var previous = FlowEnvironment.Value;
        FlowEnvironment.Value = environment;
        return new FlowRestore(previous);
    }

    private sealed class FlowRestore(IReadOnlyDictionary<string, string>? previous) : IDisposable
    {
        public void Dispose() => FlowEnvironment.Value = previous;
    }

    /// <summary>An environment variable as RHI's path rules read it (the test flow's environment when one is set).</summary>
    public static string? Environment(string name)
        => FlowEnvironment.Value is { } flow ? flow.GetValueOrDefault(name) : System.Environment.GetEnvironmentVariable(name);

    public static string Home => FlowEnvironment.Value is { } flow
        ? flow.GetValueOrDefault("HOME") ?? ""
        : System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
    public static string ConfigHome => ConfigHomeFrom(Environment);
    public static string DataHome => DataHomeFrom(Environment);
    public static string CacheHome => CacheHomeFrom(Environment);
    /// <summary>XDG state dir (logs and other state that is not user data); defaults to ~/.local/state.</summary>
    public static string StateHome => StateHomeFrom(Environment);

    // The XDG base-directory spec: an empty or relative value is invalid and is ignored (the default is used), so
    // XDG_CONFIG_HOME="" never turns into a folder relative to whatever directory RHI was started from.
    internal static string ConfigHomeFrom(Func<string, string?> env) => XdgHome(env("XDG_CONFIG_HOME"), ".config");
    internal static string DataHomeFrom(Func<string, string?> env) => XdgHome(env("XDG_DATA_HOME"), ".local", "share");
    internal static string CacheHomeFrom(Func<string, string?> env) => XdgHome(env("XDG_CACHE_HOME"), ".cache");
    internal static string StateHomeFrom(Func<string, string?> env) => XdgHome(env("XDG_STATE_HOME"), ".local", "state");

    private static string XdgHome(string? value, params string[] defaultUnderHome)
        => value is { Length: > 0 } && Path.IsPathRooted(value) ? value : Path.Combine([Home, .. defaultUnderHome]);

    /// <summary>The one app log (<see cref="RHI.Core.Services.AppLog"/>): <c>$XDG_STATE_HOME/rhi-linux/logs/rhi.log</c>.</summary>
    public static string AppLogPath => Path.Combine(LogDirectory, "rhi.log");

    /// <summary>RHI's log folder: the app log, the deployment recovery log and per-launch logs live here.</summary>
    public static string LogDirectory => Path.Combine(RhiState, "logs");

    // #321 (upstream 2.9.6.6 RhiPaths): RHI's own folders. In the user folders (the default) they are rhi-linux under the
    // XDG folders; in self-contained mode they are the config, data, cache and state folders of the Data folder beside the
    // AppImage or the .tar.gz folder (RhiDataLocation). Every RHI file path starts from one of these four; the XDG homes
    // themselves stay the user's (Steam, Heroic and Lutris live there).

    /// <summary>RHI's settings and choices: <c>~/.config/rhi-linux</c>, or <c>Data/config</c> in self-contained mode.</summary>
    public static string RhiConfig => RhiDataLocation.Current(0);

    /// <summary>RHI's records and user files: <c>~/.local/share/rhi-linux</c>, or <c>Data/data</c>.</summary>
    public static string RhiData => RhiDataLocation.Current(1);

    /// <summary>RHI's downloads and caches: <c>~/.cache/rhi-linux</c>, or <c>Data/cache</c>.</summary>
    public static string RhiCache => RhiDataLocation.Current(2);

    /// <summary>RHI's logs and state: <c>~/.local/state/rhi-linux</c>, or <c>Data/state</c>.</summary>
    public static string RhiState => RhiDataLocation.Current(3);

    public static IEnumerable<string> SteamRoots()
        => DistinctExisting(SteamRootCandidates(Home, DataHome));

    internal static IEnumerable<string> SteamRootCandidates(string home, string dataHome)
    {
        yield return Path.Combine(dataHome, "Steam");
        yield return Path.Combine(home, ".steam", "steam");
        yield return Path.Combine(home, ".local", "share", "Steam");
        yield return Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam");
    }

    /// <summary>
    /// Existing directories, one per real location: <c>~/.steam/steam</c> is normally a symlink to
    /// <c>~/.local/share/Steam</c>, and string de-duplication walks both. The first spelling seen is kept,
    /// so library keys built from it do not change.
    /// </summary>
    internal static IEnumerable<string> DistinctExisting(IEnumerable<string> candidates)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate) || !Directory.Exists(candidate)) continue;
            if (seen.Add(RHI.Core.Services.PathIdentity.Canonicalize(candidate))) yield return candidate;
        }
    }

    public static IEnumerable<string> HeroicRoots()
        => DistinctExisting(HeroicRootCandidates(Home, ConfigHome));

    /// <summary>
    /// Legendary's installed.json is not guaranteed to live under ~/.config/heroic.
    /// Native Heroic historically uses ~/.config/legendary, while newer Heroic builds may
    /// keep a bundled Legendary config at heroic/legendaryConfig/legendary. Flatpak has
    /// existed in both sibling-config and bundled-config layouts as well.
    /// </summary>
    public static IEnumerable<string> HeroicLegendaryRoots()
        => DistinctExisting(HeroicLegendaryRootCandidates(Home, ConfigHome));

    public static IEnumerable<string> HeroicPrefixRoots()
    {
        var candidates = HeroicRoots()
            .Select(root => Path.Combine(root, "Prefixes"))
            .Concat(new[]
            {
                Path.Combine(Home, "Games", "Heroic", "Prefixes")
            });

        return DistinctExisting(candidates);
    }

    internal static IEnumerable<string> HeroicRootCandidates(string home, string configHome)
    {
        yield return Path.Combine(configHome, "heroic");
        yield return Path.Combine(home, ".var", "app", "com.heroicgameslauncher.hgl", "config", "heroic");
    }

    internal static IEnumerable<string> HeroicLegendaryRootCandidates(string home, string configHome)
    {
        // Native Heroic / standalone Legendary layout.
        yield return Path.Combine(configHome, "legendary");

        // Heroic-managed Legendary layout used by newer releases.
        yield return Path.Combine(configHome, "heroic", "legendaryConfig", "legendary");

        // Flatpak sibling config layout used by older/current installations.
        yield return Path.Combine(home, ".var", "app", "com.heroicgameslauncher.hgl", "config", "legendary");

        // Flatpak Heroic-managed Legendary layout.
        yield return Path.Combine(home, ".var", "app", "com.heroicgameslauncher.hgl", "config", "heroic", "legendaryConfig", "legendary");
    }

    public static IEnumerable<string> LutrisConfigRoots()
        => DistinctExisting(LutrisConfigRootCandidates(Home, ConfigHome, DataHome));

    /// <summary>
    /// Lutris game configs. The Wine detector skips every prefix these reference, so a root missing
    /// here would make that launcher's games vanish rather than merely duplicate. (A Lutris entry with
    /// no real game folder, e.g. an application behind a wrapper script, is deliberately not listed.)
    /// </summary>
    internal static IEnumerable<string> LutrisConfigRootCandidates(string home, string configHome, string dataHome)
    {
        yield return Path.Combine(configHome, "lutris", "games");
        yield return Path.Combine(dataHome, "lutris", "games");
        yield return Path.Combine(home, ".var", "app", "net.lutris.Lutris", "config", "lutris", "games");
        // Newer Lutris keeps games under its data directory; the flatpak mirrors that under data/.
        yield return Path.Combine(home, ".var", "app", "net.lutris.Lutris", "data", "lutris", "games");
    }
}
