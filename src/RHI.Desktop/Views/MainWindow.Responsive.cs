using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Views;

/// <summary>
/// Window-size responsiveness: the library column becomes a slide-out overlay below 900 px, the status-bar version
/// hides below 700 px, the toolbar overflow menu, and dialogs capped to the main window.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Below this window width the library column is removed and opened as an overlay instead.</summary>
    public const double LibraryOverlayBelow = 900;
    private const double LibraryOverlayMaxWidth = 340;
    private const double VersionTextHiddenBelow = 700;
    private const double DialogSideMargin = 32;
    /// <summary>#306: the game page keeps at least this much room when the game list is made wide (upstream).</summary>
    private const double GamePageMinWidth = 360;
    private const string OverflowMenuClass = "toolbarOverflow";

    // Live source of the '…' menu: assigned before the first open so the presenter binds to it. It holds the
    // prebuilt items (one per toolbar button, bindings created once) of the buttons currently overflowing.
    private readonly System.Collections.ObjectModel.ObservableCollection<MenuItem> _overflowMenuItems = [];
    private readonly Dictionary<Button, OverflowMenuEntry> _overflowMenuItemFor = [];
    private bool _libraryOverlayOpen;
    private bool _overflowSyncQueued;
    private string? _libraryLayoutKey;

    /// <summary>True when the library is shown as an overlay (window narrower than <see cref="LibraryOverlayBelow"/>).</summary>
    public bool IsLibraryNarrow { get; private set; }

    /// <summary>True while the library overlay is open.</summary>
    public bool IsLibraryOverlayOpen => _libraryOverlayOpen;

    private void InitializeResponsive()
    {
        if (this.FindControl<ToolbarPanel>("ToolbarRow") is { } toolbar)
        {
            toolbar.OverflowItemsChanged += (_, _) => QueueOverflowMenuSync();
            toolbar.Children.CollectionChanged += (_, _) =>
            {
                DropOverflowMenuItemsOfRemovedButtons(toolbar);
                QueueOverflowMenuSync();
            };
        }
        if (this.FindControl<Button>("ToolbarOverflowButton")?.Flyout is MenuFlyout overflowMenu)
            overflowMenu.ItemsSource = _overflowMenuItems;
        // Enter on a game commits the pick. ListBoxItem marks Enter handled before it bubbles, so listen in the
        // tunnelling phase (and to handled events) rather than with a bubbled KeyDown.
        if (this.FindControl<ListBox>("GameLibraryList") is { } list)
            list.AddHandler(KeyDownEvent, GameLibrary_PreviewKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        SizeChanged += (_, _) => ApplyLibraryLayout();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape && _libraryOverlayOpen)
            {
                CloseLibraryOverlay(restoreFocus: true);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    // #306: the window's content is laid out at its size ÷ the interface size, so every width rule reads layout units.
    private double LayoutWidth => (ClientSize.Width > 0 ? ClientSize.Width : Width) / _uiScale;

    /// <summary>Applies the library column/overlay arrangement for the current width and view mode.</summary>
    private void ApplyLibraryLayout()
    {
        var width = LayoutWidth;
        if (double.IsNaN(width) || width <= 0) return;
        if (ApplySpotlightLibraryLayout()) return; // w14/layouts-b (#305): Spotlight's strip replaces the game list
        // #306 (upstream ChromeSizes): the game list's width follows its size (300 px at 100%); the page keeps 360 px.
        var listScale = DataContext is MainWindowViewModel layoutVm ? layoutVm.GameListScale : InterfaceSize.Normal;
        var listWidth = Math.Floor(Math.Clamp(InterfaceSize.GameListWidth(listScale), 150, Math.Max(150, width - GamePageMinWidth)));
        var narrow = width < LibraryOverlayBelow;
        if (!narrow) _libraryOverlayOpen = false;
        IsLibraryNarrow = narrow;

        var main = this.FindControl<Grid>("MainContentGrid");
        var sidebar = this.FindControl<Border>("LibrarySidebar");
        var backdrop = this.FindControl<Border>("LibraryBackdrop");
        var toggle = this.FindControl<Button>("LibraryToggleButton");
        var version = this.FindControl<TextBlock>("ProductVersionText");
        if (version is not null && version.IsVisible != width >= VersionTextHiddenBelow) version.IsVisible = width >= VersionTextHiddenBelow;
        if (main is null || sidebar is null) return;

        var overlayWidth = Math.Min(LibraryOverlayMaxWidth * listScale / 100.0, Math.Floor(width * 0.85));
        var key = narrow ? $"narrow:{_libraryOverlayOpen}:{overlayWidth}" : $"wide:{listWidth}";
        if (key == _libraryLayoutKey) return;
        _libraryLayoutKey = key;

        // Focus that is about to disappear (a game in the column that becomes a closed overlay, or the toggle that
        // hides when the column returns) moves to the control that now stands for the library.
        var focused = FocusManager?.GetFocusedElement() as Visual;
        var focusInSidebar = focused is not null && sidebar.IsVisualAncestorOf(focused);
        var focusOnToggle = focused is not null && toggle is not null && (ReferenceEquals(focused, toggle) || toggle.IsVisualAncestorOf(focused));

        if (toggle is not null) toggle.IsVisible = narrow;
        if (backdrop is not null) backdrop.IsVisible = narrow && _libraryOverlayOpen;
        if (this.FindControl<Border>("StatusBarBackdrop") is { } statusBackdrop) statusBackdrop.IsVisible = narrow && _libraryOverlayOpen;
        if (narrow)
        {
            main.ColumnDefinitions = new ColumnDefinitions("0,*");
            Grid.SetColumnSpan(sidebar, 2);
            sidebar.HorizontalAlignment = HorizontalAlignment.Left;
            sidebar.Width = overlayWidth;
            sidebar.ZIndex = 11;
            sidebar.IsVisible = _libraryOverlayOpen;
        }
        else
        {
            main.ColumnDefinitions = new ColumnDefinitions($"{listWidth.ToString(System.Globalization.CultureInfo.InvariantCulture)},*");
            Grid.SetColumnSpan(sidebar, 1);
            sidebar.HorizontalAlignment = HorizontalAlignment.Stretch;
            sidebar.Width = double.NaN;
            sidebar.ZIndex = 0;
            sidebar.IsVisible = true;
        }
        ApplyOverlayFocusScope(narrow && _libraryOverlayOpen);

        if (narrow && !_libraryOverlayOpen && focusInSidebar) toggle?.Focus();
        else if (!narrow && focusOnToggle) FocusLibraryList();
    }

    // While the overlay is open, Tab/Shift+Tab cycle inside it (search box, chips, list) and the controls behind
    // it (detail pane, status bar) are no tab stops and take no pointer input; the toolbar above stays usable. The
    // dimmed backdrop covers both (LibraryBackdrop, StatusBarBackdrop), so a click on either closes the overlay.
    private void ApplyOverlayFocusScope(bool open)
    {
        if (this.FindControl<Border>("LibrarySidebar") is { } sidebar)
        {
            if (open) KeyboardNavigation.SetTabNavigation(sidebar, KeyboardNavigationMode.Cycle);
            else sidebar.ClearValue(KeyboardNavigation.TabNavigationProperty);
        }
        foreach (var behind in new Control?[] { this.FindControl<ScrollViewer>("DetailScroller"), this.FindControl<Border>("StatusBar") })
        {
            if (behind is null) continue;
            if (open)
            {
                KeyboardNavigation.SetTabNavigation(behind, KeyboardNavigationMode.None);
                behind.IsHitTestVisible = false;
            }
            else
            {
                behind.ClearValue(KeyboardNavigation.TabNavigationProperty);
                behind.ClearValue(IsHitTestVisibleProperty);
            }
        }
        if (open && FocusManager?.GetFocusedElement() is Visual focused
            && this.FindControl<ScrollViewer>("DetailScroller") is { } detail && detail.IsVisualAncestorOf(focused))
            FocusLibraryList();
    }

    private void FocusLibraryList()
    {
        if (this.FindControl<ListBox>("GameLibraryList") is not { } list) return;
        if (list.SelectedItem is { } selected && list.ContainerFromItem(selected) is { } container) container.Focus();
        else list.Focus();
    }

    private void LibraryToggle_Click(object? sender, RoutedEventArgs e)
    {
        if (_libraryOverlayOpen) CloseLibraryOverlay(restoreFocus: true);
        else OpenLibraryOverlay();
    }

    /// <summary>Opens the library overlay (narrow windows only).</summary>
    public void OpenLibraryOverlay()
    {
        if (!IsLibraryNarrow || _libraryOverlayOpen) return;
        _libraryOverlayOpen = true;
        ApplyLibraryLayout();
        Dispatcher.UIThread.Post(() =>
        {
            if (_libraryOverlayOpen) FocusLibraryList();
        });
    }

    private void CloseLibraryOverlay(bool restoreFocus)
    {
        if (!_libraryOverlayOpen) return;
        _libraryOverlayOpen = false;
        ApplyLibraryLayout();
        if (restoreFocus) this.FindControl<Button>("LibraryToggleButton")?.Focus();
    }

    private void LibraryBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        CloseLibraryOverlay(restoreFocus: true);
        e.Handled = true;
    }

    // Picking a game (pointer on an item, or Enter) closes the overlay; arrow keys only move the selection.
    private void GameLibrary_Tapped(object? sender, TappedEventArgs e)
    {
        if (_libraryOverlayOpen && (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
            CloseLibraryOverlay(restoreFocus: true);
    }

    private void GameLibrary_PreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_libraryOverlayOpen || e.Key != Key.Enter || sender is not ListBox list) return;
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { } item
            && list.ItemFromContainer(item) is { } picked)
            list.SelectedItem = picked;
        CloseLibraryOverlay(restoreFocus: true);
        e.Handled = true;
    }

    // A toolbar button's mirror item in the '…' menu and the bindings that tie it to the button.
    private sealed record OverflowMenuEntry(MenuItem Item, IDisposable[] Bindings);

    // The '…' menu lists the buttons the toolbar moved out of the row, in order, with their labels, enabled state,
    // tooltips and actions. One MenuItem per toolbar button is built the first time that button overflows (a button
    // added to the toolbar later gets one too); afterwards only which of them sit in the menu's collection changes.
    // The bindings live while the button is in the toolbar: removing it disposes them and drops the item, and a
    // button added back gets a fresh one.
    private MenuItem OverflowMenuItemFor(Button button)
    {
        if (_overflowMenuItemFor.TryGetValue(button, out var existing)) return existing.Item;
        var item = new MenuItem();
        item.Classes.Add(OverflowMenuClass);
        IDisposable[] bindings =
        [
            // w14/layouts-a (#303): an icon or composite button (⟳, Update All with its count) is listed by its name.
            string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(button))
                ? item.Bind(MenuItem.HeaderProperty, button.GetObservable(ContentControl.ContentProperty))
                : item.Bind(MenuItem.HeaderProperty, button.GetObservable(Avalonia.Automation.AutomationProperties.NameProperty)),
            item.Bind(IsEnabledProperty, button.GetObservable(IsEffectivelyEnabledProperty)),
            item.Bind(ToolTip.TipProperty, button.GetObservable(ToolTip.TipProperty))
        ];
        if (button.Flyout is MenuFlyout flyout)
        {
            // w14 final review m5: a button that opens a menu (Shaders & Addons) lists that menu's entries under it.
            item.ItemsSource = flyout.Items.OfType<MenuItem>().Select(source =>
            {
                var sub = new MenuItem { Header = source.Header };
                sub.Click += (_, _) => source.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, source));
                return sub;
            }).ToList();
        }
        else item.Click += (_, _) => InvokeToolbarButton(button);
        _overflowMenuItemFor[button] = new OverflowMenuEntry(item, bindings);
        return item;
    }

    // Disposes the bindings of buttons no longer in the toolbar (the button may be kept and re-added elsewhere, so
    // its subscriptions must not keep the old item alive) and takes their items out of the menu.
    private void DropOverflowMenuItemsOfRemovedButtons(ToolbarPanel toolbar)
    {
        foreach (var gone in _overflowMenuItemFor.Keys.Where(b => !toolbar.Children.Contains(b)).ToList())
        {
            var entry = _overflowMenuItemFor[gone];
            _overflowMenuItemFor.Remove(gone);
            foreach (var binding in entry.Bindings) binding.Dispose();
            _overflowMenuItems.Remove(entry.Item);
        }
    }

    private void ToolbarOverflowMenu_Opening(object? sender, EventArgs e) => SyncOverflowMenuItems();

    // Called from the toolbar's measure: sync after layout. A menu left open when the partition changes (resize)
    // closes rather than listing stale items under a button that may have been hidden.
    private void QueueOverflowMenuSync()
    {
        if (_overflowSyncQueued) return;
        _overflowSyncQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _overflowSyncQueued = false;
            if (this.FindControl<Button>("ToolbarOverflowButton")?.Flyout is MenuFlyout { IsOpen: true } menu) menu.Hide();
            SyncOverflowMenuItems();
        });
    }

    private void SyncOverflowMenuItems()
    {
        if (this.FindControl<ToolbarPanel>("ToolbarRow") is not { } toolbar) return;
        DropOverflowMenuItemsOfRemovedButtons(toolbar);
        var wanted = toolbar.OverflowItems.OfType<Button>().Select(OverflowMenuItemFor).ToList();
        if (wanted.SequenceEqual(_overflowMenuItems)) return;
        _overflowMenuItems.Clear();
        foreach (var item in wanted) _overflowMenuItems.Add(item);
    }

    private static void InvokeToolbarButton(Button button)
    {
        if (!button.IsEffectivelyEnabled) return;
        if (button.Command is { } command && command.CanExecute(button.CommandParameter))
            command.Execute(button.CommandParameter);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
    }

    /// <summary>#332: a dialog content that scrolls itself once its template is applied (Settings in its scale box).</summary>
    internal const string OwnsScrollClass = "ownsScroll";

    /// <summary>Caps a dialog to the main window (width − 32 px, height) and lets its content scroll vertically.</summary>
    private void FitDialogToOwner(Window dialog)
    {
        var maxWidth = Math.Max(200, LayoutWidth - DialogSideMargin);
        var maxHeight = Math.Max(160, ClientSize.Height > 0 ? ClientSize.Height : Height);
        dialog.MaxWidth = Math.Min(dialog.MaxWidth, maxWidth);
        dialog.MinWidth = Math.Min(dialog.MinWidth, maxWidth);
        if (!double.IsNaN(dialog.Width)) dialog.Width = Math.Min(dialog.Width, maxWidth);
        dialog.MaxHeight = Math.Min(dialog.MaxHeight, maxHeight);
        dialog.MinHeight = Math.Min(dialog.MinHeight, maxHeight);
        if (!double.IsNaN(dialog.Height)) dialog.Height = Math.Min(dialog.Height, maxHeight);
        // Dialogs that already own a scroll region keep it (their footers stay pinned); the rest scroll as a whole.
        if (dialog.Content is Control content and not ScrollViewer && !content.Classes.Contains(OwnsScrollClass)
            && !content.GetLogicalDescendants().Any(d => d is ScrollViewer or TabControl))
        {
            dialog.Content = null;
            dialog.Content = new ScrollViewer
            {
                Content = content,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
        }
    }

    private Task ShowFittedDialogAsync(Window dialog)
    {
        if (TryShowCogInline(dialog, out var inline)) return inline; // w14/layouts-a (#304): Tabs shows a ⚙ on the page
        FitDialogToOwner(dialog);
        DialogDismiss.Attach(dialog); // #333: mouse Back closes it (a click behind it can't: DialogDismiss says why)
        return dialog.ShowDialog(this);
    }

    private Task<T> ShowFittedDialogAsync<T>(Window dialog)
    {
        FitDialogToOwner(dialog);
        DialogDismiss.Attach(dialog); // #333
        return dialog.ShowDialog<T>(this);
    }
}
