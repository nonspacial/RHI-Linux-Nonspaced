using RHI.Core.Models;

namespace RHI.Platform.Linux.Overlay;

/// <summary>Why the overlay did not find a game to open over.</summary>
public enum NoOverlayGame
{
    None,
    /// <summary>RHI's own window is in front (upstream: "RHI (or nothing) in front").</summary>
    RhiInFront,
    /// <summary>The window in front isn't a game in RHI's library (Discord, a browser, …): never over other apps.</summary>
    NotAGame,
    /// <summary>No X11 window is in front, the compositor doesn't say what is, and no game RHI launched is running.</summary>
    NothingInFront,
    /// <summary>The desktop doesn't say what is in front, and no game RHI launched is running.</summary>
    NoLaunchedGame,
}

/// <summary>
/// The game the overlay opens over: the library game, the process of its window (0 when not known), its X11 window (0 when
/// not known), and whether it is a game RHI launched and still sees running (the only kind the pause may stop).
/// </summary>
public sealed record OverlayGame(DetectedGame Game, int Pid, nint Window, bool LaunchedByRhi);

/// <summary>
/// w15/overlay (#315, upstream <c>ForegroundGameResolver</c>): which library game the overlay opens over. Upstream takes the
/// foreground window's process and matches its exe against each game's folders, the most specific folder winning. On Linux
/// the window in front is read where the X server says it (<see cref="X11Windows.Front"/>: XWayland on KDE Plasma and other
/// desktops, so every Proton game); its process, or a process it runs under, belongs to a game when an argument names the
/// game's executable or a file in its folder (Wine's <c>Z:</c> path or the Linux path). Where nothing is in front
/// on X, KWin is asked for its active window's process (a Wayland window: fix round 1, C4); where nothing says (gamescope, a
/// compositor that isn't KWin), it is the game RHI launched that still runs (<see cref="Launch.LaunchedGameWatch"/>).
/// </summary>
public static class OverlayGameResolver
{
    /// <param name="front">What the X server says is in front.</param>
    /// <param name="games">The library.</param>
    /// <param name="launchedRunning">The games RHI launched that run now (newest launch first).</param>
    /// <param name="compositorFront">
    /// When no X11 window is in front (a Wayland window, or no X display): the process of the compositor's active window
    /// (<see cref="KWinActiveWindow"/>), null when the compositor doesn't say.
    /// </param>
    /// <param name="key">A game's identity across library reloads (<c>LinuxGameLibraryStore.GameKey</c>; fix round 1, C7).</param>
    public static (OverlayGame? Game, NoOverlayGame Why) Resolve(FrontWindow front, IReadOnlyList<DetectedGame> games,
        IReadOnlyList<DetectedGame> launchedRunning, IProcessTable table, int ownPid, int? compositorFront = null,
        Func<DetectedGame, string>? key = null)
    {
        key ??= Settings.LinuxGameLibraryStore.GameKey;
        var launchedKeys = launchedRunning.Select(key).ToHashSet(StringComparer.Ordinal);
        if (front.Kind == FrontKind.Window) return FromProcess(FrontPid(front, compositorFront), front.Window);
        // A Wayland window in front (KWin says which), else the game RHI launched that still runs.
        if (FrontPid(front, compositorFront) is > 0 and var pid) return FromProcess(pid, 0);
        if (launchedRunning.Count == 0) return (null, front.Kind == FrontKind.None ? NoOverlayGame.NothingInFront : NoOverlayGame.NoLaunchedGame);
        // The launch's copy of the game may be from before a library reload: the library's card is the one the overlay shows.
        var launched = launchedRunning[0];
        var card = games.FirstOrDefault(g => string.Equals(key(g), key(launched), StringComparison.Ordinal)) ?? launched;
        return (new OverlayGame(card, 0, 0, true), NoOverlayGame.None);

        (OverlayGame?, NoOverlayGame) FromProcess(int pid, nint window)
        {
            // RHI's windows are its own process. (A game RHI started itself runs under RHI: not RHI in front.)
            if (pid == ownPid) return (null, NoOverlayGame.RhiInFront);
            if (pid <= 0 || MatchProcess(table, pid, games, ownPid) is not { } game) return (null, NoOverlayGame.NotAGame);
            return (new OverlayGame(game, pid, window, launchedKeys.Contains(key(game))), NoOverlayGame.None);
        }
    }

    /// <summary>
    /// Council r1 (Astra 8): the process in front, the one way the resolver and the passthrough both read it: the X11 window
    /// (XWayland) when there is one, else the compositor's active window (KWin's watch: a native Wayland window); 0 for none.
    /// </summary>
    public static int FrontPid(FrontWindow front, int? compositorFront) => front.Kind == FrontKind.Window ? front.Pid : compositorFront ?? 0;

    /// <summary>The library game <paramref name="pid"/> (or a process it runs under) belongs to; null when none.</summary>
    public static DetectedGame? MatchProcess(IProcessTable table, int pid, IReadOnlyList<DetectedGame> games, int ownPid = 0)
    {
        foreach (var p in ProcessChain.Parents(table, pid).Prepend(pid))
        {
            if (p == ownPid) break; // RHI and what runs it are no game
            if (MatchArguments(table.CommandLine(p), games) is { } game) return game;
        }
        return null;
    }

    /// <summary>
    /// The game an argument list belongs to: one naming a game's executable wins; else the game whose folder holds a file an
    /// argument names, the most specific (longest) folder winning, as upstream's MatchCard.
    /// </summary>
    public static DetectedGame? MatchArguments(IReadOnlyList<string> args, IReadOnlyList<DetectedGame> games)
    {
        if (args.Count == 0) return null;
        foreach (var game in games)
            foreach (var exe in new[] { game.ExecutablePath, game.LaunchExecutablePath })
                if (Full(exe) is { } path && GameProcessTree.Names(args, path)) return game;
        DetectedGame? best = null;
        var bestLength = 0;
        var paths = args.Select(Unix).Where(p => p is not null).ToList();
        foreach (var game in games)
        {
            if (Full(game.InstallPath) is not { } folder) continue;
            var root = folder.TrimEnd('/') + "/";
            if (root.Length <= bestLength) continue;
            // Council r1 (the Xbox app's launcher names the folder itself): an argument equal to the folder is in it too
            if (paths.Any(p => (p!.TrimEnd('/') + "/").StartsWith(root, StringComparison.Ordinal)))
            {
                best = game;
                bestLength = root.Length;
            }
        }
        return best;
    }

    private static string? Full(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    // An argument as a Linux path: Wine's Z:\ spelling, or a rooted path.
    private static string? Unix(string arg)
    {
        arg = arg.Trim();
        return WinePaths.FromZDrive(arg) ?? (arg.StartsWith('/') ? Full(arg) : null);
    }
}
