using RHI.Platform.Linux.Launch;

namespace RHI.Desktop.ViewModels;

/// <summary>#336: what <see cref="MinimiseForGame"/> needs of RHI's window.</summary>
public interface IMinimisableWindow
{
    /// <summary>On screen (false while closed to the tray).</summary>
    bool IsShown { get; }
    bool IsMinimised { get; }
    bool IsMaximised { get; }
    /// <summary>In front, with the focus.</summary>
    bool IsActive { get; }
    void Minimise();
    /// <summary>Back from minimised (maximised when it was), to the front.</summary>
    void Restore(bool maximised);
    /// <summary>To the front with the focus, out of minimised (Spotlight's controller after a game).</summary>
    void BringToFront();
}

/// <summary>How a launch's end left RHI's window.</summary>
public enum GameEndReturn
{
    /// <summary>Another watched launch still runs, or nothing was asked for.</summary>
    None,
    /// <summary>The user put RHI back (or in the tray) meanwhile: left as they put it.</summary>
    LeftAlone,
    /// <summary>RHI came back.</summary>
    Back,
}

/// <summary>
/// #336 (upstream 2.9.6.3 MainWindow.MinimiseForGame, Settings › Launch &amp; presets › When a game starts › Minimise while a game
/// runs): RHI minimises when it launches a game and comes back as it was (normal or maximised) when the last game it launched
/// closes. Left alone when the user had it in the tray or minimised already, or brought it back (or closed it to the tray) while
/// the game ran. One coordinator for every way RHI comes back after a game (round 1 S2): Spotlight's controller asks to be
/// brought to the front through it too, so neither comes back while another watched launch still runs.
/// Round 1 C5: only launches watched here count (those made while one of the two is on), each until its own end. Round 3: each
/// launch is followed with <see cref="LaunchedGameWatch"/>, the watch Defer while gaming uses (<see cref="FollowAsync"/>), by its
/// rules: running from the launch until the game closes, or until it hasn't shown up within its three minutes. Round 2 S7 on top:
/// only a seen close brings RHI back; a launch that never showed up keeps RHI minimised, with a note (<see cref="Dropped"/>).
/// A launch that failed is never watched (no GameLaunched).
/// Linux: never minimised under gamescope (<see cref="CanMinimise"/>). UI thread only.
/// </summary>
public sealed class MinimiseForGame(IMinimisableWindow window, Func<bool> enabled, bool canMinimise)
{
    private int _games;
    private bool _minimised;
    private bool _wasMaximised;
    private bool _bringBack;

    /// <summary>Launches being watched.</summary>
    public int Watched => _games;

    /// <summary>
    /// A launch from RHI. <paramref name="bringBackOnClose"/>: Spotlight's controller wants RHI in front once the game closes. True:
    /// it is watched, and <see cref="Ended"/> must be called once it ends; false: nothing to do for it.
    /// </summary>
    public bool Launched(bool bringBackOnClose = false)
    {
        var minimise = enabled() && canMinimise;
        if (!minimise && !bringBackOnClose) return false;
        if (_games == 0)
        {
            _minimised = _bringBack = false;
            // In the tray or minimised already: the user put RHI away, leave it as it is.
            if (minimise && window.IsShown && !window.IsMinimised)
            {
                _wasMaximised = window.IsMaximised;
                window.Minimise();
                _minimised = true;
            }
        }
        _bringBack |= bringBackOnClose;
        _games++;
        return true;
    }

    /// <summary>A watched launch ended: its game was seen and closed.</summary>
    public GameEndReturn Ended()
    {
        if (_games == 0) return GameEndReturn.None;
        _games--;
        if (_games > 0) return GameEndReturn.None; // another launch still runs: RHI stays behind it
        const GameEndReturn back = GameEndReturn.Back;
        if (_minimised)
        {
            _minimised = _bringBack = false;
            // Brought back or closed to the tray meanwhile: the user's choice wins.
            if (!window.IsShown || !window.IsMinimised) return GameEndReturn.LeftAlone;
            window.Restore(_wasMaximised);
            return back;
        }
        if (_bringBack)
        {
            _bringBack = false;
            if (!window.IsShown || window.IsActive) return GameEndReturn.None;
            window.BringToFront();
            return back;
        }
        return GameEndReturn.None;
    }

    /// <summary>
    /// A watched launch ended without a seen close: its game never showed up within <see cref="LaunchedGameWatch.AppearWithin"/>,
    /// or it was launched again (the newer launch is followed). Round 2 S7: RHI is never brought forward for it; minimised, it
    /// stays minimised once no other watched launch runs, for the user to bring back: <see cref="GameEndReturn.LeftAlone"/> when
    /// it is still minimised then (the note's moment), <see cref="GameEndReturn.None"/> otherwise.
    /// </summary>
    public GameEndReturn Dropped()
    {
        if (_games == 0) return GameEndReturn.None;
        _games--;
        if (_games > 0) return GameEndReturn.None;
        var wasMinimised = _minimised;
        _minimised = _bringBack = false;
        return wasMinimised && window.IsShown && window.IsMinimised ? GameEndReturn.LeftAlone : GameEndReturn.None;
    }

    /// <summary>How a launch <see cref="FollowAsync"/> followed ended, told to the coordinator: only a seen close is <see cref="Ended"/>.</summary>
    public GameEndReturn End(LaunchState how) => how == LaunchState.Closed ? Ended() : Dropped();

    /// <summary>
    /// Follows one launch with <see cref="LaunchedGameWatch.Follow"/> (<paramref name="look"/>) every <see cref="GameExitWatcher.Poll"/>
    /// until it ends: <see cref="LaunchState.Closed"/>, <see cref="LaunchState.NeverShowedUp"/> or <see cref="LaunchState.Relaunched"/>.
    /// Null when the follow was cancelled (RHI closing).
    /// </summary>
    public static async Task<LaunchState?> FollowAsync(Func<LaunchState> look, Func<TimeSpan, CancellationToken, Task> delay,
        CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var state = look();
                if (state is not (LaunchState.Starting or LaunchState.Running)) return state;
                await delay(GameExitWatcher.Poll, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// False under gamescope (its own session, or a Steam Deck's Game Mode), where a window can't be minimised: gamescope shows one
    /// window at a time and ignores the request. Read from the session's environment: gamescope sets GAMESCOPE_WAYLAND_DISPLAY for
    /// the programs it runs, and its session names itself in XDG_CURRENT_DESKTOP.
    /// </summary>
    public static bool CanMinimise(Func<string, string?> env) => !InGamescope(env);

    /// <summary>A gamescope session (Steam's Game Mode, a gamescope desktop), the one test the RHI overlay uses too (C16).</summary>
    public static bool InGamescope(Func<string, string?> env)
        => !string.IsNullOrEmpty(env("GAMESCOPE_WAYLAND_DISPLAY"))
           || (env("XDG_CURRENT_DESKTOP") ?? "").Contains("gamescope", StringComparison.OrdinalIgnoreCase);
}
