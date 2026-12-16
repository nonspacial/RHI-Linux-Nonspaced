using Avalonia.Controls;

namespace RHI.Desktop.Views.Overlay;

/// <summary>
/// w15/overlay (#403, upstream <c>OverlayBackdrop</c>: Windows' thin acrylic, a light blur of the game with a faint dark tint).
/// On Linux the compositor's blur behind the window where it has one (Avalonia asks KWin for it on X11 through
/// _KDE_NET_WM_BLUR_BEHIND_REGION), else an opaque page. Upstream dims the page at 0x40 over the acrylic and falls back to a
/// 0xB0 tint without it; on Linux, without a blur, the game's own text read through even at 0xC4 (fix round 1, C1: proof
/// r1-0xC4), so the page is opaque then.
/// </summary>
internal static class OverlayBackdrop
{
    /// <summary>What the window asks for, best first.</summary>
    public static readonly IReadOnlyList<WindowTransparencyLevel> Levels =
        [WindowTransparencyLevel.Blur, WindowTransparencyLevel.Transparent, WindowTransparencyLevel.None];

    /// <summary>Upstream's page dim over the backdrop (OverlayWindow.cs: #400B0F17).</summary>
    public const double PageAlpha = 0x40 / 255.0;

    /// <summary>
    /// The game is really blurred under the window: Avalonia got Blur from the compositor and KWin's blur effect is loaded
    /// (Avalonia reports Blur whenever KWin offers it, also with the effect off).
    /// </summary>
    public static bool Blurred(WindowTransparencyLevel level, bool blurEffectLoaded)
        => (level == WindowTransparencyLevel.Blur || level == WindowTransparencyLevel.AcrylicBlur) && blurEffectLoaded;

    /// <summary>
    /// The backdrop layer under the page (upstream's SystemBackdrop): blurred, about 0x52 of the page colour (standing in for
    /// thin acrylic's 0.15 tint and 0.2 luminosity); opaque without a blur. Upstream's 0xB0 fallback (about 0xC4 with the
    /// page's 0x40) left the game's header text readable through RHI's in the nested KWin, the collision the fix list names.
    /// </summary>
    public static double BackdropAlpha(WindowTransparencyLevel level, bool blurred) => blurred ? 0x52 / 255.0 : 1.0;
}
