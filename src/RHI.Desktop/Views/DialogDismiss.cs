using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RHI.Desktop.Views;

/// <summary>
/// #333 (upstream 2.9.6.6 DialogService.ShowSafeAsync, issue #208): a dialog RHI opens closes on the mouse's Back button anywhere in
/// it. A dialog that must stay open (a move in progress) already refuses to close (its Closing handler), so dismissing is a plain
/// <see cref="Window.Close()"/>, the same as its Close button.
/// Linux deviation: upstream's dialogs sit inside its window over a dimmed page, so a click beside one closes it. RHI Linux's
/// dialogs are windows of their own: a click on RHI's window behind one goes to the desktop (KWin raises the dialog), and Avalonia
/// tells only its own code about it (<c>IWindowImpl.GotInputWhenDisabled</c> is internal), so that click does not close it.
/// </summary>
public static class DialogDismiss
{
    /// <summary>True when a pointer press should close the dialog: the mouse's Back button, not used by the dialog itself.</summary>
    public static bool IsDismissPress(PointerPointProperties properties, bool handled) => !handled && properties.IsXButton1Pressed;

    /// <summary>Wires mouse Back for as long as <paramref name="dialog"/> is open.</summary>
    public static void Attach(Window dialog)
        // Bubbling: a view that uses Back itself (Settings' section history) handles it first.
        => dialog.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (!IsDismissPress(e.GetCurrentPoint(dialog).Properties, e.Handled)) return;
            e.Handled = true;
            dialog.Close();
        }, RoutingStrategies.Bubble);
}
