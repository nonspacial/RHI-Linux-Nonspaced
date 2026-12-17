using System.Diagnostics;
using System.Globalization;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Detection;
using RHI.Platform.Linux.Paths;

namespace RHI.Platform.Linux.Launch;

/// <summary>How a game is uninstalled (w15/library #341). What each route does is in <see cref="GameUninstallRoutes"/>.</summary>
public enum GameUninstallRoute
{
    /// <summary>Steam is closed: RHI moves the game folder and its <c>appmanifest_&lt;id&gt;.acf</c> to the Trash itself.</summary>
    SteamDirect,
    /// <summary>Steam's own uninstall (<c>steam://uninstall/&lt;appid&gt;</c>): Steam asks to confirm.</summary>
    SteamClient,
    /// <summary>Heroic opens; the user uninstalls the game there (Heroic offers no uninstall link or command).</summary>
    HeroicClient,
    /// <summary>Lutris opens; the user removes the game there (Lutris 0.5 offers no uninstall link or command).</summary>
    LutrisClient,
    /// <summary>GitHub #8: Faugus opens; the user removes the game there (Faugus has no uninstall command, only its menu's Remove).</summary>
    FaugusClient,
    /// <summary>The game's own uninstaller (<c>unins000.exe</c>…) runs in its Wine prefix.</summary>
    GameUninstaller,
    /// <summary>No store and no uninstaller: the game folder goes to the Trash.</summary>
    Trash
}

/// <summary>w15/library review round 1 (D3): the one place that says what a route does.</summary>
public static class GameUninstallRoutes
{
    /// <summary>The launcher whose own window does the uninstall (Steam, Heroic, Lutris), or null.</summary>
    public static string? Launcher(this GameUninstallRoute route) => route switch
    {
        GameUninstallRoute.SteamClient => "Steam",
        GameUninstallRoute.HeroicClient => "Heroic",
        GameUninstallRoute.LutrisClient => "Lutris",
        GameUninstallRoute.FaugusClient => "Faugus",
        _ => null
    };

    /// <summary>
    /// RHI does it all itself (Steam closed, or no store and no uninstaller): its mods go first, and a mod that can't go
    /// stops the uninstall before anything changes. Every other route lets the store or the uninstaller act first, and
    /// RHI's mods go only once the game is gone (upstream: "If you cancel there, nothing changes").
    /// </summary>
    public static bool RhiDoesItAll(this GameUninstallRoute route) => route is GameUninstallRoute.SteamDirect or GameUninstallRoute.Trash;
}

/// <param name="Folder">The game folder that goes to the Trash (what is left of it after a store's uninstall).</param>
/// <param name="AppManifest">Steam: the game's <c>steamapps/appmanifest_&lt;id&gt;.acf</c>.</param>
/// <param name="Uninstaller">The game's own uninstaller and the Wine that runs it.</param>
/// <param name="Launcher">Lutris and Faugus: the program that opens it (native or Flatpak).</param>
/// <param name="Faugus">Council r2 (should 9): the game's entry in Faugus' list (the list and its game ID); the uninstall is
/// done only once that list, read whole, no longer has it.</param>
public sealed record GameUninstallPlan(GameUninstallRoute Route, string Folder, int? SteamAppId = null, string? AppManifest = null,
    string? Uninstaller = null, string? WineBinary = null, string? Prefix = null, IReadOnlyList<string>? Launcher = null,
    FaugusGameDetector.Entry? Faugus = null)
{
    /// <summary>
    /// U8 (upstream <c>QuietArgs</c>): the uninstaller runs without asking anything (an Inno Setup <c>unins###.exe</c> with
    /// its <c>.dat</c> beside it, given <c>/VERYSILENT /SUPPRESSMSGBOXES /NORESTART</c>); RHI's question is the only one.
    /// </summary>
    public bool Quiet { get; init; }

    /// <summary>The uninstaller's arguments (upstream's quiet ones, or none).</summary>
    public IReadOnlyList<string> Arguments { get; init; } = [];
}

/// <summary>What starts a store's uninstall or the game's uninstaller. Tests use a fake: no real uninstall ever runs there.</summary>
public interface IGameUninstallRunner
{
    /// <summary>Opens a link with the desktop (<c>xdg-open</c>); false when nothing could open it.</summary>
    bool OpenUri(string uri);

    /// <summary>Starts a program (argument vector, no shell) and leaves it running; false when it could not start.</summary>
    bool Start(IReadOnlyList<string> argv);

    /// <summary>Runs a program (argument vector, no shell) with extra environment and waits for it; its exit code.</summary>
    Task<int> RunAsync(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken);

    /// <summary>A Steam client runs for this user.</summary>
    bool IsSteamRunning();
}

/// <summary>The real runner: <c>xdg-open</c>, <see cref="Process"/>, and <c>/proc</c> for Steam.</summary>
public sealed class SystemGameUninstallRunner : IGameUninstallRunner
{
    public bool OpenUri(string uri)
    {
        try
        {
            var psi = new ProcessStartInfo("xdg-open") { UseShellExecute = false, CreateNoWindow = true }.WithoutRhiAppImage(); // GitHub #1
            psi.ArgumentList.Add(uri);
            using var process = Process.Start(psi);
            return process is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AppLog.Warn("uninstall", $"{uri} could not be opened", ex);
            return false;
        }
    }

    public bool Start(IReadOnlyList<string> argv)
    {
        try
        {
            var psi = new ProcessStartInfo(argv[0]) { UseShellExecute = false, CreateNoWindow = true }.WithoutRhiAppImage(); // GitHub #1
            foreach (var argument in argv.Skip(1)) psi.ArgumentList.Add(argument);
            using var process = Process.Start(psi);
            return process is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AppLog.Warn("uninstall", $"{argv[0]} could not be started", ex);
            return false;
        }
    }

    public async Task<int> RunAsync(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo(argv[0]) { UseShellExecute = false, CreateNoWindow = true }.WithoutRhiAppImage(); // GitHub #1
        foreach (var argument in argv.Skip(1)) psi.ArgumentList.Add(argument);
        if (environment is not null)
            foreach (var (key, value) in environment) psi.Environment[key] = value;
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("The uninstaller did not start.");
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return process.ExitCode;
    }

    /// <summary>
    /// A Steam client runs for this user and this home folder: a Steam started with another HOME (another session's, a
    /// sandbox's) keeps its own library files and is not the one that would see RHI's change.
    /// </summary>
    public bool IsSteamRunning() => ProcessNamed(["steam", "steamwebhelper"], home: LinuxPaths.Home);

    internal static bool ProcessNamed(IReadOnlyCollection<string> names, string procRoot = "/proc", string? home = null)
    {
        try
        {
            var uid = File.ReadAllLines(Path.Combine(procRoot, "self", "status")).FirstOrDefault(l => l.StartsWith("Uid:", StringComparison.Ordinal))?
                .Split('\t', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1);
            foreach (var dir in Directory.EnumerateDirectories(procRoot))
            {
                if (!int.TryParse(Path.GetFileName(dir), NumberStyles.None, CultureInfo.InvariantCulture, out _)) continue;
                try
                {
                    var comm = File.ReadAllText(Path.Combine(dir, "comm")).Trim();
                    if (!names.Contains(comm, StringComparer.Ordinal)) continue;
                    var owner = File.ReadAllLines(Path.Combine(dir, "status")).FirstOrDefault(l => l.StartsWith("Uid:", StringComparison.Ordinal))?
                        .Split('\t', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1);
                    if (uid is not null && owner != uid) continue;
                    if (home is not null && HomeOf(dir) is { } theirs && !string.Equals(theirs.TrimEnd('/'), home.TrimEnd('/'), StringComparison.Ordinal))
                        continue;
                    return true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // the process ended meanwhile
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("uninstall", "the process list could not be read", ex);
        }
        return false;
    }

    /// <summary>A process's HOME from <c>/proc/&lt;pid&gt;/environ</c>, or null when it can't be read.</summary>
    private static string? HomeOf(string procDir)
    {
        try
        {
            foreach (var entry in File.ReadAllText(Path.Combine(procDir, "environ")).Split('\0'))
                if (entry.StartsWith("HOME=", StringComparison.Ordinal)) return entry[5..];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }
}

/// <summary>
/// w15/library (#341, upstream 2.9.6.10 <c>GameUninstallService</c> / <c>SteamDirectUninstall</c>): Uninstall game…. The
/// desktop removes RHI's mods first (each component's own journaled removal), then this service uninstalls the game the
/// way its store does it, and moves what is left of the folder to the freedesktop Trash (never deleted). The Wine prefix is
/// never touched, and RHI's settings and notes for the game stay.
/// <list type="bullet">
/// <item>Steam, with Steam closed: RHI does it all (folder and <c>appmanifest_&lt;id&gt;.acf</c> to the Trash); RHI never
/// closes the user's Steam (on a Steam Deck or a gamescope session Steam is the session). With Steam open, or with
/// "Let Steam uninstall it instead": <c>steam://uninstall/&lt;appid&gt;</c>, and Steam asks to confirm.</item>
/// <item>Faugus (GitHub #8) has no uninstall command either (its command line only starts a game), so it opens the same way.</item>
/// <item>Heroic and Lutris have no uninstall link or command (Heroic 2.22's <c>heroic://</c> knows ping and launch only;
/// Lutris 0.5.23's <c>lutris:</c> knows rungame, rungameid and install, and its command line has no game uninstall), so
/// RHI opens the launcher and the user removes the game there; RHI waits until the launcher no longer lists it.</item>
/// <item>A Wine or manually added game: its own uninstaller (<c>unins*.exe</c>, <c>uninstall*.exe</c> in its folder) in its
/// prefix with its Wine, else the folder goes to the Trash.</item>
/// <item>Anything else (itch, Xbox installs, a non-Steam shortcut without a folder) has no plan: uninstall it where it came from.</item>
/// </list>
/// A folder is only ever trashed when it passes <see cref="FolderProblem"/>: never a drive, the home folder or a container
/// of it, a Wine prefix or a folder holding one, a Steam library folder, or a folder that holds another game.
/// </summary>
public sealed class GameUninstallService(IGameUninstallRunner runner, FreedesktopTrash? trash = null)
{
    private readonly FreedesktopTrash _trash = trash ?? new FreedesktopTrash();

    /// <summary>Council r2 (should 9): finds a Faugus game's entry in Faugus' lists (a test points it at its own).</summary>
    internal Func<DetectedGame, FaugusGameDetector.Entry?> LocateFaugus { get; init; } = FaugusGameDetector.Locate;

    /// <summary>U5: Steam is open now (asked again right before RHI acts on a plan made while it was closed).</summary>
    public bool SteamOpen() => runner.IsSteamRunning();

    /// <summary>How <paramref name="game"/> is uninstalled, or null when RHI has no way (uninstall it where it came from).</summary>
    public GameUninstallPlan? Plan(DetectedGame game, bool letSteamDoIt = false)
    {
        var folder = game.InstallPath;
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder)) return null;
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (game.XboxPackage is not null || string.Equals(game.Source, "Xbox", StringComparison.OrdinalIgnoreCase)
            || string.Equals(game.Source, "itch", StringComparison.OrdinalIgnoreCase))
            return null;

        if (string.Equals(game.Source, "Steam", StringComparison.OrdinalIgnoreCase) && game.SteamAppId is int appId and > 0)
        {
            var manifest = SteamManifestFor(folder, appId);
            var direct = !letSteamDoIt && manifest is not null && !runner.IsSteamRunning();
            return new GameUninstallPlan(direct ? GameUninstallRoute.SteamDirect : GameUninstallRoute.SteamClient, folder, appId, manifest);
        }
        if (!string.IsNullOrWhiteSpace(game.HeroicAppName)) return new GameUninstallPlan(GameUninstallRoute.HeroicClient, folder);
        if (string.Equals(game.Source, "Lutris", StringComparison.OrdinalIgnoreCase))
            return new GameUninstallPlan(GameUninstallRoute.LutrisClient, folder, Launcher: LutrisProgram(game));
        if (string.Equals(game.Source, FaugusGameDetector.SourceName, StringComparison.OrdinalIgnoreCase))
            return new GameUninstallPlan(GameUninstallRoute.FaugusClient, folder, Launcher: FaugusProgram(game), Faugus: LocateFaugus(game));

        if (FindUninstaller(folder) is { } uninstaller && !string.IsNullOrWhiteSpace(game.PrefixPath) && Directory.Exists(game.PrefixPath)
            && WineFor(game) is { } wine)
        {
            var quiet = IsQuietInno(uninstaller);
            return new GameUninstallPlan(GameUninstallRoute.GameUninstaller, folder, Uninstaller: uninstaller, WineBinary: wine, Prefix: game.PrefixPath)
            {
                Quiet = quiet,
                Arguments = quiet ? ["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART"] : [],
            };
        }
        return new GameUninstallPlan(GameUninstallRoute.Trash, folder);
    }

    /// <summary>Upstream's quiet rule: an Inno Setup <c>unins###.exe</c> with its <c>.dat</c> beside it.</summary>
    internal static bool IsQuietInno(string uninstaller)
        => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(uninstaller), @"^unins\d{3}\.exe$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
           && File.Exists(Path.ChangeExtension(uninstaller, ".dat"));

    /// <summary>The Lutris the game's own launch uses: Flatpak Lutris when its command runs it, else <c>lutris</c>.</summary>
    internal static IReadOnlyList<string> LutrisProgram(DetectedGame game)
        => (game.LaunchCommand ?? "").Contains("net.lutris.Lutris", StringComparison.Ordinal) ? ["flatpak", "run", "net.lutris.Lutris"] : ["lutris"];

    /// <summary>GitHub #8: the Faugus the game's own launch uses: its Flatpak when the command runs it, else <c>faugus-launcher</c>.</summary>
    internal static IReadOnlyList<string> FaugusProgram(DetectedGame game)
        => (game.LaunchCommand ?? "").Contains(FaugusGameDetector.FlatpakId, StringComparison.Ordinal)
            ? ["flatpak", "run", "--command=/app/bin/" + FaugusGameDetector.Program, FaugusGameDetector.FlatpakId]
            : [FaugusGameDetector.Program];

    /// <summary>Steam's <c>appmanifest_&lt;id&gt;.acf</c> for a game in <c>&lt;library&gt;/steamapps/common/&lt;folder&gt;</c>, or null.</summary>
    public static string? SteamManifestFor(string folder, int appId)
    {
        var common = Path.GetDirectoryName(folder);
        var steamapps = common is null ? null : Path.GetDirectoryName(common);
        if (common is null || steamapps is null || !string.Equals(Path.GetFileName(common), "common", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetFileName(steamapps), "steamapps", StringComparison.OrdinalIgnoreCase))
            return null;
        var manifest = Path.Combine(steamapps, $"appmanifest_{appId.ToString(CultureInfo.InvariantCulture)}.acf");
        return File.Exists(manifest) ? manifest : null;
    }

    /// <summary>The game's own uninstaller in its folder (top level), or null.</summary>
    public static string? FindUninstaller(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return null;
            return Directory.EnumerateFiles(folder, "*.exe")
                .Where(path => Path.GetFileName(path).ToLowerInvariant() is var name
                               && (name.StartsWith("unins", StringComparison.Ordinal) || name.StartsWith("uninstall", StringComparison.Ordinal)
                                   || name.StartsWith("uninst", StringComparison.Ordinal)))
                .Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("uninstall", $"{folder} could not be listed", ex);
            return null;
        }
    }

    private static string? WineFor(DetectedGame game)
    {
        if (!string.IsNullOrWhiteSpace(game.WineBinaryPath) && File.Exists(game.WineBinaryPath)) return game.WineBinaryPath;
        foreach (var dir in (System.Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, "wine");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    // U3: what marks a Wine prefix or a Steam library anywhere inside a folder.
    private static readonly HashSet<string> PrefixDirectories = new(StringComparer.OrdinalIgnoreCase) { "drive_c", "pfx" };
    private static readonly HashSet<string> PrefixFiles = new(StringComparer.OrdinalIgnoreCase) { "system.reg", "user.reg" };

    /// <summary>
    /// Why <paramref name="folder"/> must not go to the Trash (fixed English), or null. Every comparison is by filesystem
    /// identity (symlinks resolved, <see cref="PathIdentity"/>), never by spelling (U2): never a drive, the home folder or
    /// one of its containers, a system folder or a Steam library folder (<see cref="GameRootGuard"/>); never a folder that is
    /// or holds the game's prefix or another game's folder or prefix, or sits inside another game's. Then the whole subtree
    /// is scanned without following links (U3): a prefix (<c>drive_c</c>, <c>pfx</c>, <c>system.reg</c>, <c>user.reg</c>) or a
    /// Steam library (<c>steamapps</c>, <c>libraryfolders.vdf</c>) anywhere in it, or a scan that can't finish, refuses.
    /// </summary>
    /// <param name="otherPrefixes">
    /// Other games' Wine prefixes: refused when one is inside the folder. A folder inside a prefix other games share
    /// (<c>drive_c/Games/X</c>) is fine: only that game's folder goes.
    /// </param>
    public static string? FolderProblem(string folder, string? prefix, IEnumerable<string> otherGameFolders, string? home = null,
        IEnumerable<string>? otherPrefixes = null)
    {
        if (!Directory.Exists(folder)) return null; // nothing left: nothing to trash
        if (GameRootGuard.Check(folder, home) != GameRootProblem.None) return SharedFolderMessage;
        if (!string.IsNullOrWhiteSpace(prefix) && Path.IsPathFullyQualified(prefix) && PathIdentity.IsSameOrInside(prefix, folder)) return PrefixInsideMessage;
        foreach (var other in otherGameFolders)
        {
            if (string.IsNullOrWhiteSpace(other) || !Path.IsPathFullyQualified(other)) continue;
            if (PathIdentity.IsSameOrInside(other, folder) || PathIdentity.IsSameOrInside(folder, other)) return OtherGameMessage;
        }
        foreach (var other in otherPrefixes ?? [])
            if (!string.IsNullOrWhiteSpace(other) && Path.IsPathFullyQualified(other) && PathIdentity.IsSameOrInside(other, folder)) return OtherGameMessage;
        try
        {
            foreach (var entry in SafeFileEnumeration.Entries(folder))
            {
                var isLink = entry.LinkTarget is not null;
                if (entry is DirectoryInfo && !isLink && PrefixDirectories.Contains(entry.Name)) return PrefixInsideMessage;
                if (entry is FileInfo && PrefixFiles.Contains(entry.Name)) return PrefixInsideMessage;
                if ((entry is DirectoryInfo && !isLink && entry.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase))
                    || (entry is FileInfo && entry.Name.Equals("libraryfolders.vdf", StringComparison.OrdinalIgnoreCase)))
                    return SharedFolderMessage;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AppLog.Warn("uninstall", $"{folder} could not be scanned whole, so it is left as it is", ex);
            return ScanFailedMessage;
        }
        return null;
    }

    /// <summary>Starts the store's uninstall (or runs the game's uninstaller to its end). Null when it started; else why not.</summary>
    public async Task<string?> StartAsync(GameUninstallPlan plan, CancellationToken cancellationToken = default)
    {
        switch (plan.Route)
        {
            case GameUninstallRoute.SteamClient:
                return runner.OpenUri("steam://uninstall/" + plan.SteamAppId!.Value.ToString(CultureInfo.InvariantCulture)) ? null : LauncherNotOpenedMessage;
            case GameUninstallRoute.HeroicClient:
                return runner.OpenUri("heroic://ping") ? null : LauncherNotOpenedMessage;
            case GameUninstallRoute.LutrisClient:
                return runner.Start(plan.Launcher ?? ["lutris"]) ? null : LauncherNotOpenedMessage;
            case GameUninstallRoute.FaugusClient:
                return runner.Start(plan.Launcher ?? [FaugusGameDetector.Program]) ? null : LauncherNotOpenedMessage;
            case GameUninstallRoute.GameUninstaller:
                try
                {
                    var code = await runner.RunAsync([plan.WineBinary!, plan.Uninstaller!, .. plan.Arguments],
                        new Dictionary<string, string> { ["WINEPREFIX"] = plan.Prefix! }, cancellationToken).ConfigureAwait(false);
                    AppLog.Current?.Write("uninstall", $"{plan.Uninstaller} ended with {code}");
                    return null;
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
                {
                    AppLog.Warn("uninstall", $"{plan.Uninstaller} did not run", ex);
                    return UninstallerFailedMessage;
                }
            default:
                return null; // SteamDirect and Trash: RHI does it all (TrashLeftovers)
        }
    }

    /// <summary>
    /// Moves what is left of the game folder to the Trash; for a direct Steam uninstall also Steam's record of the game
    /// (<c>appmanifest_&lt;id&gt;.acf</c>) and its caches (<c>shadercache</c>, <c>downloading</c>, <c>temp</c> /
    /// <c>&lt;id&gt;</c>, upstream <c>ForgetGame</c>). Null, or why not.
    /// </summary>
    public string? TrashLeftovers(GameUninstallPlan plan, string? prefix, IEnumerable<string> otherGameFolders, IEnumerable<string>? otherPrefixes = null)
    {
        if (Directory.Exists(plan.Folder))
        {
            if (FolderProblem(plan.Folder, prefix, otherGameFolders, otherPrefixes: otherPrefixes) is { } problem) return problem;
            if (_trash.Trash(plan.Folder, out var error) is null)
            {
                AppLog.Current?.Write("uninstall", $"{plan.Folder} not trashed: {error}");
                return NotTrashedMessage;
            }
        }
        if (plan.Route != GameUninstallRoute.SteamDirect || plan.AppManifest is not { } manifest) return null;
        if (File.Exists(manifest) && _trash.Trash(manifest, out var manifestError) is null)
        {
            AppLog.Current?.Write("uninstall", $"{manifest} not trashed: {manifestError}");
            return ManifestNotTrashedMessage;
        }
        TrashSteamCaches(Path.GetDirectoryName(manifest)!, plan.SteamAppId!.Value);
        return null;
    }

    /// <summary>
    /// U7: <c>steamapps/{shadercache,downloading,temp}/&lt;id&gt;</c> to the Trash, each only when it and its parent are real
    /// folders (never a link) inside this <c>steamapps</c>. A cache that can't go is logged; the game is uninstalled anyway.
    /// </summary>
    private void TrashSteamCaches(string steamapps, int appId)
    {
        foreach (var cache in new[] { "shadercache", "downloading", "temp" })
        {
            var parent = Path.Combine(steamapps, cache);
            var dir = Path.Combine(parent, appId.ToString(CultureInfo.InvariantCulture));
            try
            {
                if (!Directory.Exists(dir)) continue;
                if (new DirectoryInfo(parent).LinkTarget is not null || new DirectoryInfo(dir).LinkTarget is not null
                    || !PathIdentity.IsSameOrInside(dir, steamapps))
                {
                    AppLog.Current?.Write("uninstall", $"Steam's {dir} is a link; left as it is");
                    continue;
                }
                if (_trash.Trash(dir, out var error) is null) AppLog.Current?.Write("uninstall", $"Steam's {dir} not trashed: {error}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("uninstall", $"Steam's {dir} could not be checked", ex);
            }
        }
    }

    // Fixed English (PT-BR in the language files as platform.exact|… pairs).
    public const string SharedFolderMessage = "The game's folder holds more than this game (a drive, a library or a home folder), so RHI left it as it is.";
    public const string PrefixInsideMessage = "The game's folder holds a Wine prefix, so RHI left it as it is. RHI never deletes a prefix unasked.";
    public const string ScanFailedMessage = "RHI couldn't look through the whole game folder, so it left it as it is.";
    public const string OtherGameMessage = "The game's folder holds another game, so RHI left it as it is.";
    public const string LauncherNotOpenedMessage = "The game's launcher couldn't be opened, so nothing was uninstalled.";
    public const string UninstallerFailedMessage = "The game's uninstaller couldn't be started, so nothing was uninstalled.";
    public const string NotTrashedMessage = "The game's folder couldn't be moved to the Trash.";
    public const string ManifestNotTrashedMessage = "The game's folder is in the Trash, but Steam's record of it couldn't be moved there; Steam may still list it.";
}
