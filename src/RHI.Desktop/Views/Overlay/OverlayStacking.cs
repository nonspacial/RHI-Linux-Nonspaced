using Avalonia.Controls;
using Avalonia.Threading;
using RHI.Core.Services;
using RHI.Desktop.Diagnostics;
using RHI.Platform.Linux.Overlay;
using RHI.Platform.Linux.Paths;

namespace RHI.Desktop.Views.Overlay;

/// <summary>
/// w15/overlay (#315): getting the overlay in front of the game, per desktop (checked: UPSTREAM.md, lane overlay).
/// <list type="bullet">
/// <item>KDE Plasma (KWin, Wayland or X11): the overlay is full screen and keep-above; once it is the active window the
/// game drops below it. Avalonia asks for the focus; when KWin's focus stealing prevention keeps that out (nothing was
/// pressed in RHI), RHI asks KWin to activate it by script (<see cref="KWinActivation"/>).</item>
/// <item>gamescope: the window carries GAMESCOPE_EXTERNAL_OVERLAY and is drawn over the game (input stays with the game).</item>
/// <item>Other desktops: keep-above and full screen are asked for; whether it comes over a fullscreen game is the window
/// manager's call (EWMH lets a focused fullscreen window sit above keep-above ones).</item>
/// </list>
/// </summary>
internal static class OverlayStacking
{
    /// <summary>A gamescope session (<see cref="ViewModels.MinimiseForGame.InGamescope"/>).</summary>
    public static bool InGamescope => ViewModels.MinimiseForGame.InGamescope(Environment.GetEnvironmentVariable);

    /// <summary>Where the overlay's one-off KWin scripts are written (and the note of the ones loaded).</summary>
    internal static string ScriptFolder => Path.Combine(LinuxPaths.RhiCache, "overlay");

    /// <summary>The overlay was shown and asked for the focus: if it hasn't got it a moment later, KWin is asked.</summary>
    public static void MakeActive(Window overlay)
    {
        if (InGamescope) return;
        DispatcherTimer.RunOnce(() =>
        {
            if (!overlay.IsVisible || overlay.IsActive) return;
            AppLog.Warn("overlay", "The overlay did not get the focus: asking KWin");
            UiExceptionGuard.Forget(KWinActivation.ActivateAsync(Environment.ProcessId, overlay.Title, ScriptFolder), "overlay-activate");
        }, TimeSpan.FromMilliseconds(250));
    }

    /// <summary>Back to game: the game's window gets the focus (KWin gives it to the window under the overlay anyway).</summary>
    public static void ActivateGame(OverlayGame game)
    {
        if (InGamescope || game.Pid <= 0) return;
        DispatcherTimer.RunOnce(() =>
        {
            if (X11Windows.Front() is { Kind: FrontKind.Window } front && front.Window == game.Window) return;
            UiExceptionGuard.Forget(KWinActivation.ActivateAsync(game.Pid, null, ScriptFolder), "overlay-back-to-game");
        }, TimeSpan.FromMilliseconds(150));
    }
}
