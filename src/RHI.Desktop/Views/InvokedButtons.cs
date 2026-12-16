using Avalonia.Controls;
using Avalonia.Interactivity;

namespace RHI.Desktop.Views;

/// <summary>
/// #389: reports every button's and menu item's Click as it starts, whatever raised it: a pointer, Enter or Space, a controller,
/// or an assistive technology through the control's automation peer (a screen reader, AT-SPI). Class handlers, so they run before
/// the control's own Click handlers and before its command.
/// </summary>
public static class InvokedButtons
{
    private static bool _watching;

    /// <summary>Raised on the UI thread, before the control's own Click handlers: a button, or a menu item.</summary>
    public static event Action<Control>? Clicked;

    /// <summary>Starts watching (once per process).</summary>
    public static void Watch()
    {
        if (_watching) return;
        _watching = true;
        Button.ClickEvent.AddClassHandler<Button>((button, _) => Clicked?.Invoke(button), RoutingStrategies.Bubble, handledEventsToo: true);
        MenuItem.ClickEvent.AddClassHandler<MenuItem>((item, _) => Clicked?.Invoke(item), RoutingStrategies.Bubble, handledEventsToo: true);
    }
}

/// <summary>
/// Round 1 C4 (#389): the ⚙ an in-page ⚙ belongs under. Only a ⚙ button's own click counts (its content is "⚙"); a click of any
/// other button or a menu item forgets it, so a ⚙ opened from a menu, or by anything but its ⚙ button, gets the Overview fallback.
/// Taken once, and only within <see cref="Fresh"/> (an opener that awaits before showing the ⚙).
/// </summary>
public sealed class CogOpenerTracker
{
    public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(5);
    private (WeakReference<Button> Button, DateTime At)? _opener;

    public static bool IsCogOpener(Control control) => control is Button { Content: string text } && text.Trim() == "⚙";

    /// <summary>A button or menu item was clicked.</summary>
    public void Note(Control clicked, DateTime now)
        => _opener = IsCogOpener(clicked) ? (new WeakReference<Button>((Button)clicked), now) : null;

    /// <summary>The ⚙ button that opened the ⚙ being shown, once; null when it wasn't a ⚙ button (or too long ago).</summary>
    public Button? Take(DateTime now)
    {
        var opener = _opener;
        _opener = null;
        return opener is { } o && now - o.At < Fresh && o.Button.TryGetTarget(out var button) ? button : null;
    }
}
