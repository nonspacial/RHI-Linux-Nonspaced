using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using RHI.Core.Services;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Views;

/// <summary>
/// #332 (upstream 2.9.6.10 MainWindow.SectionScales): Ctrl + mouse wheel sizes the part of the window under the pointer: the
/// top bar, the games list (Classic+ / Tabs, or Spotlight's covers), the game page (per layout), Spotlight's slide-out panel,
/// each Spotlight card, the bottom bar, and Settings (in its own window here). Ctrl + Shift + wheel sizes the whole window
/// (Interface size). Ctrl + 0 puts the part under the pointer back to 100%, Ctrl + Shift + 0 the whole window. Each part sits
/// in a <see cref="LayoutTransformControl"/>; the sizes are in settings (<see cref="SectionScales"/>), the top bar's and game
/// list's in their older settings.
/// </summary>
public sealed partial class MainWindow
{
    private LayoutTransformControl? _pageScaleBox, _footerScaleBox, _panelScaleBox, _shelfScaleBox;
    private Visual? _pointerOver;

    /// <summary>Wraps the game page, the bottom bar, the side panel and Spotlight's covers in scale boxes (once).</summary>
    private void InitializeSectionScales()
    {
        if (this.FindControl<ScrollViewer>("DetailScroller") is { Content: Control page } scroller)
        {
            scroller.Content = null;
            scroller.Content = _pageScaleBox = new LayoutTransformControl { Child = page, Name = "PageScaleBox" };
        }
        _footerScaleBox = WrapChild("StatusBar", "FooterScaleBox");
        _panelScaleBox = WrapChild("SpotlightPanelSheet", "PanelScaleBox");
        _shelfScaleBox = WrapChild("SpotlightStrip", "ShelfScaleBox");
        AddHandler(PointerMovedEvent, (_, e) => _pointerOver = e.Source as Visual, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, SectionScale_KeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private LayoutTransformControl? WrapChild(string border, string name)
    {
        if (this.FindControl<Border>(border) is not { Child: { } child } host) return null;
        host.Child = null;
        var box = new LayoutTransformControl { Child = child, Name = name };
        host.Child = box;
        return box;
    }

    /// <summary>The game page's part key for the layout showing.</summary>
    private WindowPart PagePart => WindowPart.Page(DataContext is MainWindowViewModel vm ? vm.Layout.Saved.ToString() : "Classic");

    /// <summary>Applies every part's saved size (start, a size change, a layout change, Reset all sizes).</summary>
    private void ApplySectionScales()
    {
        if (DataContext is not MainWindowViewModel vm) return;
        Scale(_pageScaleBox, vm.PartFactor(PagePart));
        Scale(_footerScaleBox, vm.PartFactor(WindowPart.Footer));
        Scale(_panelScaleBox, vm.PartFactor(WindowPart.Panel));
        Scale(_shelfScaleBox, vm.PartFactor(WindowPart.SpotlightList));
        foreach (var card in _cards.Values)
            if (card.Root.Child is LayoutTransformControl box) Scale(box, vm.PartFactor(WindowPart.Card(card.Key)));
    }

    internal static void Scale(LayoutTransformControl? box, double factor)
    {
        if (box is null) return;
        box.LayoutTransform = Math.Abs(factor - 1) < 0.001 ? null : new ScaleTransform(factor, factor);
    }

    /// <summary>
    /// The part of the window <paramref name="from"/> belongs to (upstream PartOf), or null (a dialog, the empty window). The
    /// nearest marked ancestor wins: a card inside the page, the panel over it.
    /// </summary>
    internal static WindowPart? PartOf(Visual? from, WindowPart pagePart, bool spotlight)
    {
        for (var v = from; v is not null; v = v.GetVisualParent())
        {
            if (v is Border { Name: "TopBar" }) return WindowPart.TopBar;
            if (v is Border { Name: "StatusBar" }) return WindowPart.Footer;
            if (v is Border { Name: "SpotlightPanelSheet" }) return WindowPart.Panel;
            if (v is Border { Tag: string card } border && border.Classes.Contains("pageCard")) return WindowPart.Card(card);
            if (v is Border { Name: "SpotlightStrip" }) return WindowPart.SpotlightList;
            if (v is Border { Name: "LibrarySidebar" }) return spotlight ? WindowPart.SpotlightList : WindowPart.GameList;
            if (v is Control { Name: "DetailScroller" }) return pagePart;
        }
        return null;
    }

    /// <summary>Ctrl + mouse wheel: one step for the part under the pointer; with Shift, the interface size (upstream).</summary>
    private bool StepPartUnder(PointerWheelEventArgs e, MainWindowViewModel vm)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            vm.StepUiScale(WheelUp(e));
            return true;
        }
        // Over something that lies on top (the dimmed area beside the open panel): the page beneath it.
        var part = PartOf(e.Source as Visual, PagePart, _spotOn) ?? PagePart;
        vm.StepPart(part, WheelUp(e));
        return true;
    }

    /// <summary>Shift turns a vertical wheel into a horizontal one on some systems (X11 sends it as Delta.X).</summary>
    internal static bool WheelUp(PointerWheelEventArgs e) => (e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X) > 0;

    private void SectionScale_KeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm) ResetSizeKey(vm, e, PartOf(_pointerOver, PagePart, _spotOn));
    }

    /// <summary>
    /// Round 1 C9: the one Ctrl + 0 handler (the main window and Settings): Ctrl + 0 puts <paramref name="part"/> back to 100%,
    /// Ctrl + Shift + 0 the whole window; the status line says it, or why it couldn't. AltGr counts as Ctrl + Alt: typing (upstream).
    /// </summary>
    internal static void ResetSizeKey(MainWindowViewModel vm, KeyEventArgs e, WindowPart? part)
    {
        if (!IsResetSizeKey(e.Key, e.KeyModifiers)) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) { e.Handled = true; vm.ResetInterfaceSize(); return; }
        if (part is not { } over) return;
        e.Handled = true;
        vm.SetPartPercent(over, 100);
    }

    internal static bool IsResetSizeKey(Key key, KeyModifiers modifiers)
        => key is Key.D0 or Key.NumPad0 && modifiers.HasFlag(KeyModifiers.Control) && !modifiers.HasFlag(KeyModifiers.Alt);

    /// <summary>
    /// Settings (its own window on Linux): Ctrl + mouse wheel sizes it, Ctrl + 0 puts it back (upstream's Settings part); its
    /// size is on top of the interface size, as upstream's Settings page is inside the window.
    /// </summary>
    internal void AttachSettingsScale(Window dialog, LayoutTransformControl box)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        void Apply() => Scale(box, vm.PartFactor(WindowPart.Settings) * vm.UiScale / 100.0);
        Apply();
        vm.SizesChanged += Apply;
        dialog.Closed += (_, _) => vm.SizesChanged -= Apply;
        dialog.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || (e.Delta.Y == 0 && e.Delta.X == 0)) return;
            e.Handled = true;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) vm.StepUiScale(WheelUp(e));
            else vm.StepPart(WindowPart.Settings, WheelUp(e));
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        dialog.AddHandler(KeyDownEvent, (_, e) => ResetSizeKey(vm, e, WindowPart.Settings), RoutingStrategies.Tunnel, handledEventsToo: true);
    }
}
