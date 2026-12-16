using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.Views;

/// <summary>
/// #333 (upstream 2.9.6.6 MainWindow.NavHistory / EscapeKey, issue #208): Back / Forward like a browser with the mouse's Back /
/// Forward buttons (X11 / Wayland buttons 8 and 9, Avalonia's XButton1 / XButton2) and Alt + Left / Alt + Right, through games,
/// Tabs tabs and Spotlight panels (<see cref="NavigationHistory{T}"/>); Left / Right step between Spotlight's panel sections;
/// Esc (and Back) closes one layer on the page at a time: Edit layout, a ⚙ on the page, a ⚙ in the side panel, the side panel.
/// Settings is its own window here, with its own section history (SettingsDialogView).
/// </summary>
public sealed partial class MainWindow
{
    private readonly NavigationHistory<NavEntry> _nav = new();
    private bool _navApplying;
    private MainWindowViewModel? _navVm;

    private void InitializeNavHistory()
    {
        AddHandler(PointerPressedEvent, Nav_PointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, Nav_KeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, Escape_KeyDown, RoutingStrategies.Bubble); // only Esc nothing else used (a drop-down closes itself)
        DataContextChanged += (_, _) => AttachNav(DataContext as MainWindowViewModel);
    }

    private void AttachNav(MainWindowViewModel? vm)
    {
        if (ReferenceEquals(vm, _navVm)) return;
        if (_navVm is { } old)
        {
            old.PropertyChanged -= NavVm_PropertyChanged;
            old.Layout.Changed -= RecordNavSoon;
        }
        _navVm = vm;
        _nav.Clear();
        if (vm is null) return;
        vm.PropertyChanged += NavVm_PropertyChanged;
        vm.Layout.Changed += RecordNavSoon;
        RecordNavStep();
    }

    private void NavVm_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.SelectedGame)) RecordNavSoon();
    }

    private void RecordNavSoon()
    {
        if (_navApplying) return;
        if (Dispatcher.UIThread.CheckAccess()) RecordNavStep();
        else Dispatcher.UIThread.Post(RecordNavStep);
    }

    private NavEntry CurrentNavEntry()
    {
        if (_navVm is not { } vm) return new NavEntry(null, null, null);
        var game = vm.SelectedGame is { } g ? LinuxGameLibraryStore.GameKey(g) : null;
        var tab = vm.Layout.IsTabs ? vm.Layout.SelectedTab : null;
        var panel = vm.Layout.IsSpotlight && NavRules.IsRecordablePanel(vm.Layout.PanelKey) ? vm.Layout.PanelKey : null;
        return new NavEntry(game, tab, panel);
    }

    private void RecordNavStep()
    {
        if (_navApplying || _navVm is null) return;
        var entry = CurrentNavEntry();
        var current = _nav.Current;
        var now = DateTime.UtcNow;
        var gameChanged = current is not null && !string.Equals(current.Game, entry.Game, StringComparison.OrdinalIgnoreCase);
        var replaces = gameChanged && _nav.IsQuickKeyStep(now, fromNoGame: current!.Game is null);
        _nav.Record(entry, now, replaces);
    }

    /// <summary>A passing layer opened on the page (a ⚙ on the page or in the side panel, the artwork picker): Forward goes.</summary>
    private void NoteTransientLayerOpened()
    {
        if (!_navApplying) _nav.DropForward();
    }

    private void Nav_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _nav.NotePointer(); // round 1 S5: a click after an arrow key is its own step
        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsXButton1Pressed) { e.Handled = true; NavigateHistory(back: true); }
        else if (props.IsXButton2Pressed) { e.Handled = true; NavigateHistory(back: false); }
    }

    private void Nav_KeyDown(object? sender, KeyEventArgs e)
    {
        var mods = e.KeyModifiers;
        if (mods == KeyModifiers.None && e.Key is Key.Up or Key.Down or Key.Left or Key.Right or Key.PageUp or Key.PageDown or Key.Home or Key.End)
            _nav.NoteKeyNavigation(DateTime.UtcNow); // keyboard arrowing through games coalesces (mouse clicks never do)
        if (e.Key is not (Key.Left or Key.Right)) return;
        if (mods == KeyModifiers.Alt)
        {
            e.Handled = true;
            NavigateHistory(back: e.Key == Key.Left);
            return;
        }
        // Plain Left / Right with a Spotlight section open in the side panel: the previous / next section (upstream 2.9.6.6).
        if (mods == KeyModifiers.None && !e.Handled && _spotOn && _panelCog is null && !HorizontalControlFocused()
            && _navVm?.Layout.PanelKey is { } key && SpotlightPresenter.PanelNeighbour(key, 1) is not null)
        {
            e.Handled = true;
            StepPanel(e.Key == Key.Left ? -1 : 1);
        }
    }

    private bool HorizontalControlFocused() => FocusManager?.GetFocusedElement() is TextBox or Slider or Avalonia.Controls.Primitives.ScrollBar or ComboBox or NumericUpDown;

    private void Escape_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && CloseInPageLayer()) e.Handled = true;
    }

    /// <summary>The layer Esc / Back would close now.</summary>
    private InPageLayer OpenInPageLayer()
        => EscapeOrder.Next(Editing, _inlineCog is not null, _panelCog is not null, _spotOn && _navVm?.Layout.PanelKey is not null);

    /// <summary>Closes one thing open on the game page that isn't a window (upstream CloseInPageLayer). False when nothing was.</summary>
    private bool CloseInPageLayer()
    {
        switch (OpenInPageLayer())
        {
            case InPageLayer.Editing:
                EditBack();
                return true;
            case InPageLayer.InlineCog:
                var anchor = _inlineCog!.Source;
                CloseInlineCog(false);
                Dispatcher.UIThread.Post(() => anchor?.Focus(NavigationMethod.Directional));
                return true;
            case InPageLayer.PanelCog:
                CloseSpotlightCog();
                return true;
            case InPageLayer.Panel:
                _navVm!.Layout.ClosePanel();
                return true;
            default:
                return false;
        }
    }

    /// <summary>One step back or forward. Back closes a ⚙ on the page or a passing panel first (upstream NavigateHistory).</summary>
    private void NavigateHistory(bool back)
    {
        if (_navVm is not { } vm) return;
        if (back && (_inlineCog is not null || _panelCog is not null || (_spotOn && vm.Layout.PanelKey is { } open && !NavRules.IsRecordablePanel(open))))
        {
            if (CloseInPageLayer()) return;
        }
        RecordNavStep(); // the current place, in case a change is still queued
        var layout = vm.Layout.Layout;
        var target = _nav.Step(back, CanShowNavEntry, (entry, current) => NavRules.ChangesSomething(entry, current, layout));
        if (target is not null)
        {
            ApplyNavEntry(vm, target);
            return;
        }
        // Nothing further back while a Spotlight panel is open: close it (upstream's fallback).
        if (back) CloseInPageLayer();
    }

    private bool CanShowNavEntry(NavEntry entry) => entry.Game is null || FindRow(entry.Game) is not null;

    private GameRowViewModel? FindRow(string key)
        => _navVm?.Games.FirstOrDefault(r => string.Equals(LinuxGameLibraryStore.GameKey(r.Game), key, StringComparison.OrdinalIgnoreCase));

    private void ApplyNavEntry(MainWindowViewModel vm, NavEntry entry)
    {
        _navApplying = true;
        try
        {
            if (entry.Game is { } key && FindRow(key) is { } row && !ReferenceEquals(row.Game, vm.SelectedGame))
            {
                if (vm.Layout.IsSpotlight && entry.Panel is null) vm.Layout.ClosePanel();
                vm.SelectedGameRow = row;
            }
            if (vm.Layout.IsTabs && entry.Tab is { } tab && vm.Layout.SelectTab(tab) is { } refused) vm.StatusText = refused;
            if (vm.Layout.IsSpotlight)
            {
                if (entry.Panel is { } panel)
                {
                    if (vm.Layout.PanelKey != panel) { vm.Layout.ClosePanel(); vm.Layout.OpenPanel(panel); }
                }
                else vm.Layout.ClosePanel();
            }
        }
        finally
        {
            _navApplying = false;
            _nav.Settle(CurrentNavEntry());
        }
    }
}
