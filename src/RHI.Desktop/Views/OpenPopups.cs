using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace RHI.Desktop.Views;

/// <summary>
/// w15/overlay (fix round 1, "Popups"): the flyouts, context menus and drop-downs open in RHI's windows. On X11 each is a window
/// of its own that stays above every other window, so a Game settings ⚙ left open in RHI's main window would show over the
/// RHI overlay (proof f3/01-open-paused.png). Upstream's flyouts are WinUI light-dismiss ones, closed when RHI's main window
/// loses the focus to the overlay; RHI Linux closes the main window's open ones as the overlay opens (<see cref="CloseIn"/>).
/// </summary>
internal static class OpenPopups
{
    private static readonly List<WeakReference<AvaloniaObject>> Open = [];
    private static bool _tracking;

    /// <summary>Starts noting what opens (once per run).</summary>
    public static void Track()
    {
        if (_tracking) return;
        _tracking = true;
        FlyoutBase.IsOpenProperty.Changed.AddClassHandler<FlyoutBase>((f, e) => Note(f, e.NewValue is true));
        ContextMenu.IsOpenProperty.Changed.AddClassHandler<ContextMenu>((m, e) => Note(m, e.NewValue is true));
        ComboBox.IsDropDownOpenProperty.Changed.AddClassHandler<ComboBox>((c, e) => Note(c, e.NewValue is true));
    }

    private static void Note(AvaloniaObject popup, bool open)
    {
        Open.RemoveAll(w => !w.TryGetTarget(out var o) || ReferenceEquals(o, popup));
        if (open) Open.Add(new WeakReference<AvaloniaObject>(popup));
    }

    /// <summary>Closes every open flyout, context menu and drop-down of <paramref name="window"/>; returns how many.</summary>
    public static int CloseIn(TopLevel window)
    {
        var closed = 0;
        foreach (var popup in Open.Select(w => w.TryGetTarget(out var o) ? o : null).OfType<AvaloniaObject>().ToList())
        {
            switch (popup)
            {
                case FlyoutBase { IsOpen: true, Target: { } target } flyout when TopLevel.GetTopLevel(target) == window:
                    flyout.Hide();
                    closed++;
                    break;
                case ContextMenu { IsOpen: true } menu when (menu.PlacementTarget ?? menu.Parent as Control) is { } owner && TopLevel.GetTopLevel(owner) == window:
                    menu.Close();
                    closed++;
                    break;
                case ComboBox { IsDropDownOpen: true } combo when TopLevel.GetTopLevel(combo) == window:
                    combo.IsDropDownOpen = false;
                    closed++;
                    break;
            }
        }
        return closed;
    }
}
