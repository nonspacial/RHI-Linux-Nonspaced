using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using RHI.Core.Services.Spotlight;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Views;

/// <summary>
/// w15/spotlight (#339, upstream 2.9.6 / 2.9.6.10 MainWindow.SpotlightSideList / SpotlightChrome / SpotlightFilters): the games
/// list above, below, left or right of the page (on a side its page-facing edge drags how many covers sit side by side), the
/// games list's ⚙ (Games list, Game page, Cover size, Slide-out panel, Cards, Edit layout, No background), the Last played
/// headings, the slide-out panel on either side with its previous / next arrows and drag edge, and Filters in a pop-up.
/// </summary>
public sealed partial class MainWindow
{
    private const double SideGripWidth = 10;
    private bool _shelfIsGrid;
    private Border? _sideGrip;

    private static bool ListAtSide(MainWindowViewModel vm) => vm.Spotlight.ListAtSide;

    // ---- the games list's ⚙ ----------------------------------------------------------------------------------------------

    private void SpotlightShelfOptions_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control anchor || _spotVm is not { } vm) return;
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight, FlyoutPresenterClasses = { "navy" } };
        void Refused(string? refused) { if (refused is not null) vm.StatusText = refused; }
        MenuItem Choice<TValue>(string name, string text, (string Label, TValue Value)[] options, Func<TValue, bool> isOn, Action<TValue> pick)
        {
            var sub = new MenuItem { Name = name, Header = text };
            foreach (var (label, value) in options)
            {
                var item = new MenuItem { Header = label, ToggleType = MenuItemToggleType.Radio, GroupName = name, IsChecked = isOn(value) };
                item.Click += (_, _) => { pick(value); Dispatcher.UIThread.Post(() => anchor.Focus(), DispatcherPriority.Loaded); };
                sub.Items.Add(item);
            }
            menu.Items.Add(sub);
            return sub;
        }
        Choice("SpotlightListSide", T("Spot.GamesList"),
        [
            (T("Spot.ListTop"), SpotlightListPosition.Top), (T("Spot.ListBottom"), SpotlightListPosition.Bottom),
            (T("Spot.ListLeft"), SpotlightListPosition.Left), (T("Spot.ListRight"), SpotlightListPosition.Right),
        ], p => p == vm.Spotlight.ListPosition, p => Refused(vm.Spotlight.SetListPosition(p)));
        if (vm.Spotlight.ListAtSide)
            Choice("SpotlightPageAlign", T("Spot.GamePage"),
            [
                (T("Spot.PageCentre"), SpotlightPageAlign.Center), (T("Spot.PageLeft"), SpotlightPageAlign.Left), (T("Spot.PageRight"), SpotlightPageAlign.Right),
            ], a => a == vm.Spotlight.PageAlign, a => Refused(vm.Spotlight.SetPageAlign(a)));
        Choice("SpotlightCoverSize", T("Spot.CoverSize"),
        [
            (T("Spot.CoverSmall"), SpotlightPresenter.CoverSmall), (T("Spot.CoverMedium"), SpotlightPresenter.CoverMedium), (T("Spot.CoverLarge"), SpotlightPresenter.CoverLarge),
        ], v => Math.Abs(v - vm.Spotlight.CoverScale) < 0.005, v => Refused(vm.Spotlight.SetCoverScale(v)));
        Choice("SpotlightPanelSide", T("Spot.SlideOut"),
            [(T("Spot.FromLeft"), true), (T("Spot.FromRight"), false)], v => v == vm.Spotlight.PanelLeft, v => Refused(vm.Spotlight.SetPanelLeft(v)));
        var cards = new MenuItem { Name = "SpotlightCards", Header = T("Spot.Cards") };
        foreach (var key in SpotlightLayoutEditor.CardKeys)
        {
            var available = vm.SpotlightLayout.CardAvailable(key);
            var on = vm.SpotlightLayout.HasCard(key);
            var item = new MenuItem
            {
                Name = "SpotlightCard" + key, ToggleType = MenuItemToggleType.CheckBox, IsChecked = on, IsEnabled = available,
                Header = available ? SpotlightLayoutEditor.CardTitle(key) : TF("Edit.TurnedOff", SpotlightLayoutEditor.CardTitle(key)),
            };
            item.Click += (_, _) => Refused(vm.SpotlightLayout.SetCard(key, !on));
            cards.Items.Add(item);
        }
        menu.Items.Add(cards);
        if (vm.SelectedGame is not null)
        {
            var edit = new MenuItem { Name = "SpotlightEditLayout", Header = T("Edit.EditLayout") };
            ToolTip.SetTip(edit, T("Edit.EditLayoutTip"));
            edit.Click += (_, _) => StartEditLayout(vm, withPad: Classes.Contains("pad"));
            menu.Items.Add(edit);
        }
        menu.Items.Add(new Separator());
        var plain = new MenuItem { Name = "SpotlightNoBackground", Header = T("Spot.NoBackground"), ToggleType = MenuItemToggleType.CheckBox, IsChecked = vm.Spotlight.ShelfPlain };
        ToolTip.SetTip(plain, T("Spot.NoBackgroundTip"));
        plain.Click += (_, _) => Refused(vm.Spotlight.SetShelfPlain(!vm.Spotlight.ShelfPlain));
        menu.Items.Add(plain);
        menu.ShowAt(anchor);
    }

    // ---- the list on a side ------------------------------------------------------------------------------------------------

    /// <summary>The strip above or below the page, or a column of covers left or right of it.</summary>
    private void ApplyListSide(MainWindowViewModel vm)
    {
        var strip = this.FindControl<Border>("SpotlightStrip");
        var scroller = this.FindControl<ScrollViewer>("DetailScroller");
        var main = this.FindControl<Grid>("MainContentGrid");
        var shelf = this.FindControl<ListBox>("SpotlightShelf");
        if (strip is null || scroller is null || main is null || shelf is null) return;
        var side = vm.Spotlight.ListPosition;
        var atSide = side is SpotlightListPosition.Left or SpotlightListPosition.Right;
        UseGridShelf(shelf, atSide);
        strip.Classes.Set("side", atSide);
        if (!atSide)
        {
            ArrangeSearchRow(side: false, 0);
            strip.Width = double.NaN;
            if (_sideGrip is not null) _sideGrip.IsVisible = false;
            SetVisible("SpotlightCoverGrip", true);
            return;
        }
        SetVisible("SpotlightCoverGrip", false);
        var left = side == SpotlightListPosition.Left;
        var slot = ShelfTileWidth + SpotlightPresenter.TileGap;
        var room = Math.Max(0, main.Bounds.Width);
        var columns = SpotlightListLayout.ColumnsFor(vm.Spotlight.ListColumns, room, slot);
        var width = SpotlightListLayout.WidthFor(columns, slot);
        main.RowDefinitions = new RowDefinitions("*");
        main.ColumnDefinitions = left ? new ColumnDefinitions($"{width},*") : new ColumnDefinitions($"*,{width}");
        Grid.SetRow(strip, 0);
        Grid.SetRowSpan(strip, 1);
        Grid.SetColumn(strip, left ? 0 : 1);
        Grid.SetColumnSpan(strip, 1);
        strip.Width = width;
        ArrangeSearchRow(side: true, width);
        Grid.SetRow(scroller, 0);
        Grid.SetRowSpan(scroller, 1);
        Grid.SetColumn(scroller, left ? 1 : 0);
        if (this.FindControl<Grid>("SpotlightSearchRow") is { } search) Grid.SetRow(search, 0);
        Grid.SetRow(shelf, 2);
        if (this.FindControl<Control>("SpotlightEmptyText") is { } empty) Grid.SetRow(empty, 2);
        if (this.FindControl<Grid>("SpotlightStripGrid") is { } grid)
        {
            grid.RowDefinitions = new RowDefinitions("Auto,Auto,*");
            EnsureSideGrip(grid);
            _sideGrip!.IsVisible = true;
            _sideGrip.HorizontalAlignment = left ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            _sideGrip.Margin = left ? new Thickness(0, 0, -SideGripWidth / 2, 0) : new Thickness(-SideGripWidth / 2, 0, 0, 0);
        }
        shelf.Padding = new Thickness(SpotlightListLayout.PadLeft, 6, 4, 10);
        if (this.FindControl<Grid>("SpotlightPanelOverlay") is { } overlay) { Grid.SetRowSpan(overlay, 1); Grid.SetColumnSpan(overlay, 2); }
        if (this.FindControl<Border>("SpotlightEditBar") is { } bar) { Grid.SetRow(bar, 0); Grid.SetColumn(bar, left ? 1 : 0); }
    }

    /// <summary>
    /// The search row: one line in the strip (search, Filters, All | Installed | …, collections; the counts and ⚙ at the right),
    /// stacked in a list at the side, as wide as the list (upstream's side list keeps the same controls under each other).
    /// </summary>
    private void ArrangeSearchRow(bool side, double width)
    {
        if (this.FindControl<Grid>("SpotlightSearchRow") is not { Children.Count: >= 3 } row) return;
        var (controls, counts, cog) = (row.Children[0], row.Children[1], row.Children[2]);
        var inner = Math.Max(120, width - SpotlightListLayout.PadLeft - SpotlightListLayout.PadRight);
        row.Margin = side ? new Thickness(SpotlightListLayout.PadLeft, 14, SpotlightListLayout.PadRight, 6) : new Thickness(24, 14, 24, 6);
        row.ColumnDefinitions = side ? new ColumnDefinitions("*,Auto") : new ColumnDefinitions("*,Auto,Auto");
        row.RowDefinitions = side ? new RowDefinitions("Auto,Auto") : new RowDefinitions("Auto");
        Grid.SetColumnSpan(controls, side ? 2 : 1);
        Grid.SetRow(counts, side ? 1 : 0);
        Grid.SetColumn(counts, side ? 0 : 1);
        Grid.SetRow(cog, side ? 1 : 0);
        Grid.SetColumn(cog, side ? 1 : 2);
        counts.Margin = side ? new Thickness(0, 8, 0, 0) : default;
        cog.Margin = side ? new Thickness(0, 8, 0, 0) : default;
        if (this.FindControl<TextBox>("SpotlightSearch") is { } search)
            search.Width = side ? Math.Max(80, inner - 130) : 320; // room for the sort button and the +
        if (this.FindControl<SegmentedSwitch>("SpotlightMainFilter") is { } filter) filter.Width = side ? inner : 340;
    }

    /// <summary>The covers in a row (strip) or in a grid of whole columns (side list); a heading starts a new row in the grid.</summary>
    private void UseGridShelf(ListBox shelf, bool grid)
    {
        if (grid == _shelfIsGrid) return;
        _shelfIsGrid = grid;
        shelf.ItemsPanel = grid
            ? new FuncTemplate<Panel?>(() => new ShelfGroupPanel())
            : new FuncTemplate<Panel?>(() => new VirtualizingStackPanel { Orientation = Orientation.Horizontal });
        ScrollViewer.SetHorizontalScrollBarVisibility(shelf, grid ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(shelf, grid ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
        shelf.Height = grid ? double.NaN : ShelfCoverHeight + 58 + (HeadingsShown ? ShelfGroupPanel.HeadingHeight : 0);
        shelf.VerticalAlignment = grid ? VerticalAlignment.Stretch : VerticalAlignment.Top;
    }

    /// <summary>The list is sorted by Last played (the library lane's sort, #343): every tile keeps a heading line.</summary>
    private bool HeadingsShown => _spotVm?.Games.Any(r => r.ShowsHeadingSlot) == true;

    private void EnsureSideGrip(Grid grid)
    {
        if (_sideGrip is not null) return;
        _sideGrip = new Border
        {
            Name = "SpotlightSideGrip", Classes = { "resizeGrip" }, Width = SideGripWidth, Background = Avalonia.Media.Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.SizeWestEast), VerticalAlignment = VerticalAlignment.Stretch, ZIndex = 5,
        };
        ToolTip.SetTip(_sideGrip, T("Spot.SideGripTip"));
        Grid.SetRowSpan(_sideGrip, 3);
        grid.Children.Add(_sideGrip);
        double startX = 0, startWidth = 0;
        var columns = 0;
        var dragging = false;
        Control Reference() => (Control?)_uiScaleHost?.Child ?? this;
        _sideGrip.PointerPressed += (_, e) =>
        {
            if (_spotVm is null || !e.GetCurrentPoint(_sideGrip).Properties.IsLeftButtonPressed || e.ClickCount > 1) return;
            startX = e.GetPosition(Reference()).X;
            startWidth = this.FindControl<Border>("SpotlightStrip")?.Bounds.Width ?? 0;
            dragging = true;
            e.Pointer.Capture(_sideGrip);
            e.Handled = true;
        };
        _sideGrip.PointerMoved += (_, e) =>
        {
            if (!dragging || _spotVm is not { } vm || this.FindControl<Grid>("MainContentGrid") is not { } main) return;
            var dx = (e.GetPosition(Reference()).X - startX) / _uiScale;
            var left = vm.Spotlight.ListPosition == SpotlightListPosition.Left;
            var slot = ShelfTileWidth + SpotlightPresenter.TileGap;
            columns = SpotlightListLayout.ColumnsFor(SpotlightListLayout.ColumnsAt(startWidth + (left ? dx : -dx), slot), main.Bounds.Width, slot);
            var width = SpotlightListLayout.WidthFor(columns, slot);
            main.ColumnDefinitions = left ? new ColumnDefinitions($"{width},*") : new ColumnDefinitions($"*,{width}");
            if (this.FindControl<Border>("SpotlightStrip") is { } strip) strip.Width = width;
        };
        _sideGrip.PointerReleased += (_, e) =>
        {
            if (!dragging) return;
            dragging = false;
            e.Pointer.Capture(null);
            if (_spotVm is { } vm && columns > 0 && vm.Spotlight.SetListColumns(columns) is { } refused) vm.StatusText = refused;
        };
        _sideGrip.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            if (_spotVm is { } vm && vm.Spotlight.SetListColumns(SpotlightListLayout.DefaultColumns) is { } refused) vm.StatusText = refused;
        };
    }

    // ---- Last played headings --------------------------------------------------------------------------------------------

    /// <summary>The headings follow the list (the library lane sets them: sorted by Last played, no search); the strip makes room.</summary>
    private void RefreshShelfHeadings()
    {
        if (!_spotOn || _spotVm is null) return;
        if (this.FindControl<ListBox>("SpotlightShelf") is { } shelf && !_shelfIsGrid)
            shelf.Height = ShelfCoverHeight + 58 + (HeadingsShown ? ShelfGroupPanel.HeadingHeight : 0);
    }

    // ---- the slide-out panel ---------------------------------------------------------------------------------------------

    /// <summary>The panel from the left or the right, at its dragged or automatic width, and its arrows.</summary>
    private void ApplyPanelSide()
    {
        if (_spotVm is not { } vm || this.FindControl<Border>("SpotlightPanelSheet") is not { } sheet) return;
        var left = vm.Spotlight.PanelLeft;
        sheet.HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        sheet.BorderThickness = left ? new Thickness(0, 0, 1, 0) : new Thickness(1, 0, 0, 0);
        if (this.FindControl<Grid>("SpotlightPanelOverlay") is { } overlay) sheet.Width = vm.Spotlight.PanelWidth(overlay.Bounds.Width);
        if (this.FindControl<Border>("SpotlightPanelGrip") is { } grip)
        {
            grip.HorizontalAlignment = left ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            grip.Margin = left ? new Thickness(0, 0, -5, 0) : new Thickness(-5, 0, 0, 0);
        }
    }

    private void RefreshPanelArrows()
    {
        var key = _spotVm?.Layout.PanelKey;
        var prev = SpotlightPresenter.PanelNeighbour(key, -1);
        var next = SpotlightPresenter.PanelNeighbour(key, 1);
        foreach (var (name, target) in new[] { ("SpotlightPanelPrev", prev), ("SpotlightPanelNext", next) })
        {
            if (this.FindControl<Button>(name) is not { } arrow) continue;
            arrow.IsVisible = target is not null && _panelCog is null;
            if (target is null) continue;
            var tip = TF(name == "SpotlightPanelPrev" ? "Spot.PanelPrevTip" : "Spot.PanelNextTip", SpotlightPresenter.PanelTitle(target));
            ToolTip.SetTip(arrow, tip);
            Avalonia.Automation.AutomationProperties.SetName(arrow, tip);
        }
    }

    private void SpotlightPanelPrev_Click(object? sender, RoutedEventArgs e) => StepPanel(-1);

    private void SpotlightPanelNext_Click(object? sender, RoutedEventArgs e) => StepPanel(1);

    private void StepPanel(int step)
    {
        if (_spotVm is not { } vm || SpotlightPresenter.PanelNeighbour(vm.Layout.PanelKey, step) is not { } next) return;
        vm.Layout.ClosePanel();
        vm.Layout.OpenPanel(next);
    }

    private void HookPanelGrip()
    {
        if (this.FindControl<Border>("SpotlightPanelGrip") is not { } grip) return;
        double startX = 0, startWidth = 0, live = 0;
        var dragging = false;
        Control Reference() => (Control?)_uiScaleHost?.Child ?? this;
        grip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed || e.ClickCount > 1) return;
            startX = e.GetPosition(Reference()).X;
            startWidth = live = this.FindControl<Border>("SpotlightPanelSheet")?.Bounds.Width ?? 0;
            dragging = true;
            e.Pointer.Capture(grip);
            e.Handled = true;
        };
        grip.PointerMoved += (_, e) =>
        {
            if (!dragging || _spotVm is not { } vm || this.FindControl<Border>("SpotlightPanelSheet") is not { } sheet) return;
            var dx = (e.GetPosition(Reference()).X - startX) / _uiScale;
            var room = this.FindControl<Grid>("SpotlightPanelOverlay")?.Bounds.Width ?? 2000;
            live = Math.Min(room, Math.Clamp(startWidth + (vm.Spotlight.PanelLeft ? dx : -dx), RHI.Platform.Linux.Settings.LinuxAppSettings.SpotlightPanelMinWidth,
                RHI.Platform.Linux.Settings.LinuxAppSettings.SpotlightPanelMaxWidth));
            sheet.Width = live; // only the width changes: text and controls keep their size
        };
        grip.PointerReleased += (_, e) =>
        {
            if (!dragging) return;
            dragging = false;
            e.Pointer.Capture(null);
            if (_spotVm is { } vm && vm.Spotlight.SetPanelWidth(live) is { } refused) vm.StatusText = refused;
            ApplyPanelSide();
        };
        grip.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            dragging = false;
            if (_spotVm is { } vm && vm.Spotlight.SetPanelWidth(0) is { } refused) vm.StatusText = refused;
            ApplyPanelSide();
        };
    }

    /// <summary>The panel slides in from its own side.</summary>
    private string SlideFrom => _spotVm?.Spotlight.PanelLeft == true ? "translateX(-80px)" : "translateX(80px)";

    // ---- Filters in a pop-up ---------------------------------------------------------------------------------------------

    private void SpotlightFilters_Changed(object? sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton toggle || this.FindControl<Popup>("SpotlightFiltersPopup") is not { } popup) return;
        popup.IsOpen = toggle.IsChecked == true;
    }

    private void SpotlightFiltersPopup_Closed(object? sender, EventArgs e)
    {
        if (this.FindControl<ToggleButton>("SpotlightFiltersButton") is { IsChecked: true } toggle) toggle.IsChecked = false;
    }

    internal static TransformOperations SlideTransform(string text) => TransformOperations.Parse(text);
}

/// <summary>
/// w15/spotlight (#339, upstream SpotlightListLayout.Step / RowTop): the covers of a games list at the side, in whole columns;
/// each Last played heading's games start on a new row under their heading (the heading itself is in the first tile).
/// </summary>
public sealed class ShelfGroupPanel : Panel
{
    /// <summary>The heading line ShelfTile shows over a cover (16) and the tile's spacing (8).</summary>
    public const double HeadingHeight = 24;

    protected override Size MeasureOverride(Size availableSize)
    {
        var (_, size) = Layout(availableSize.Width, measure: true);
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Layout(finalSize.Width, measure: false);
        return finalSize;
    }

    private (int Columns, Size Size) Layout(double width, bool measure)
    {
        double x = 0, y = 0, row = 0, widest = 0;
        var first = true;
        foreach (var child in Children)
        {
            if (measure) child.Measure(Size.Infinity);
            var size = child.DesiredSize;
            var starts = (child as Control)?.DataContext is GameRowViewModel { GroupHeading: { Length: > 0 } } && !first;
            if (!first && (starts || x + size.Width > width + 0.5))
            {
                y += row;
                x = 0;
                row = 0;
            }
            if (!measure) child.Arrange(new Rect(x, y, size.Width, size.Height));
            x += size.Width;
            row = Math.Max(row, size.Height);
            widest = Math.Max(widest, x);
            first = false;
        }
        return (0, new Size(double.IsFinite(width) ? width : widest, y + row));
    }
}
