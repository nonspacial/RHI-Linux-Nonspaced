using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RHI.Core.Services.Spotlight;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Controller;

namespace RHI.Desktop.Views;

/// <summary>
/// w15/spotlight (#337, upstream 2.9.6.10 DetailLayoutHost.PageLayout / LayoutEditor / LayoutEditor.Drag): where Spotlight's
/// sections go, and Edit layout (the games list's ⚙). While editing, every section gets a cover that can be dragged to another
/// place (a line or an area shows where it will go: above, below, beside, its own column, or free space), lines beside and
/// under sections that change their size (double-click a height or page line: automatic), ✕ to hide it, and a bar with Add
/// section, Undo, Reset layout and Done. The keyboard and the controller work too: Enter / A picks a section up and puts it
/// down, the arrows / D-pad choose the place (or the next section), Delete / X hides it, Ctrl+Z undoes, Esc / B puts it back or
/// ends editing. The sums are RHI.Core's SpotlightPageLayout and SpotlightBlockMath (upstream's).
/// </summary>
public sealed partial class MainWindow
{
    private const double PageMaxWidth = 1600, MoveStart = 6, PagePad = 24, EditBarRoom = 84;

    private SpotlightPageLayout? _previewLayout;  // shown while a line is dragged; kept on release
    private double? _previewPageWidth;
    private Canvas? _editCanvas;
    private readonly Dictionary<string, Border> _covers = new(StringComparer.Ordinal);
    private string? _moveKey;
    private bool _moveHeld;
    private SpotlightBlockMath.Target? _moveTarget;
    private Border? _moveLine;
    private string? _lastCover;
    private string? _editPartsFor;
    private bool _editSizing;

    private SpotlightPagePanel? Page => this.FindControl<SpotlightPagePanel>("SpotlightPage");

    private bool Editing => _spotVm?.SpotlightLayout.IsEditing == true && _spotOn;

    private SpotlightPageLayout PageLayout => _previewLayout ?? _spotVm!.SpotlightLayout.Layout;

    /// <summary>A section is on the page: shown in the layout and has its control.</summary>
    private bool BlockShown(string key) => _spotVm is { } vm && vm.SpotlightLayout.IsShown(key) && BlockRoot(key) is not null;

    private Control? BlockRoot(string key) => key switch
    {
        SpotlightPageLayout.Hero => this.FindControl<Border>("SpotlightHero"),
        SpotlightPageLayout.Installed => this.FindControl<Control>("SpotlightInstalledBlock"),
        SpotlightPageLayout.Tune => this.FindControl<Control>("SpotlightTuneBlock"),
        _ => _cards.TryGetValue(key, out var card) ? card.Root : null,
    };

    private Func<string, int> Least(double width) => SpotlightLayoutEditor.LeastUnits(width, SpotlightPagePanel.Gap);

    /// <summary>The window is too narrow for the layout: sections show elsewhere than it says, so only their order can change.</summary>
    private bool PageIsNarrow => Page is { PageWidth: > 0 } page && PageLayout.Shown(BlockShown, Least(page.PageWidth)).Narrow;

    // ---- arranging -------------------------------------------------------------------------------------------------------

    private CancellationTokenSource? _playActivityStop;

    private void InitializeSpotlightPage(MainWindowViewModel vm)
    {
        // #338: Play activity is recorded while RHI runs, open or in the tray, whatever the layout (stopped when RHI closes)
        _playActivityStop?.Cancel();
        _playActivityStop = new CancellationTokenSource();
        var stop = _playActivityStop;
        Closed += (_, _) => stop.Cancel();
        RHI.Desktop.Diagnostics.UiExceptionGuard.Forget(vm.RunPlayActivityAsync(stop.Token), "play-activity");
        vm.SpotlightLayout.Changed += OnSpotlightLayoutChanged;
        vm.PlayActivityCounted += OnPlayActivityCounted;
        vm.RecentChangesFound += OnRecentChangesFound;
        vm.ArtworkSourcesChanged += OnArtworkSourcesChanged;
        if (Page is { } page) page.Placed += RefreshEditParts;
        if (this.FindControl<Border>("SpotlightEditBar") is { } bar) MakeEditBarMovable(bar);
        if (this.FindControl<ScrollViewer>("DetailScroller") is { } scroller)
            scroller.SizeChanged += (_, e) => { if (e.HeightChanged && _spotOn) ArrangeSpotlightPage(); };
    }

    private void OnSpotlightLayoutChanged()
    {
        if (_spotVm is not { } vm) return;
        SyncCards(vm, gameChanged: false);
        ArrangeSpotlightPage();
        RefreshAchievements(force: true);
        UpdateEditBar();
    }

    private void OnArtworkSourcesChanged()
    {
        if (!_spotOn) return;
        _coverBitmaps.Clear();
        foreach (var tile in _shelfTiles.ToList()) { tile.SetCover(null); LoadShelfCover(tile); }
        ReloadHero();
    }

    /// <summary>Spotlight's part of the window's game layout: the sections in their places (Spotlight) or stacked (Tabs).</summary>
    private void ApplySpotlightPage(MainWindowViewModel vm, bool gameChanged)
    {
        var on = _spotOn;
        SetVisible("SpotlightInstalledBlock", on && vm.SpotlightLayout.IsShown(SpotlightPageLayout.Installed));
        SetVisible("SpotlightTuneBlock", on && vm.SpotlightLayout.IsShown(SpotlightPageLayout.Tune));
        if (!on)
        {
            if (vm.SpotlightLayout.IsEditing) vm.SpotlightLayout.SetEditing(false);
            SyncCards(vm, gameChanged);
            if (Page is { } page)
            {
                page.Stack();
                page.MaxWidth = double.PositiveInfinity;
                page.HorizontalAlignment = HorizontalAlignment.Stretch;
            }
            return;
        }
        SyncCards(vm, gameChanged);
        if (vm.SelectedGame is null && vm.SpotlightLayout.IsEditing) vm.SpotlightLayout.SetEditing(false);
        ArrangeSpotlightPage();
    }

    private void ArrangeSpotlightPage()
    {
        if (_spotVm is not { } vm || Page is not { } page || !_spotOn) return;
        vm.SpotlightLayout.PlaceNewSections();
        SetVisible("SpotlightInstalledBlock", vm.SpotlightLayout.IsShown(SpotlightPageLayout.Installed));
        SetVisible("SpotlightTuneBlock", vm.SpotlightLayout.IsShown(SpotlightPageLayout.Tune));
        var layout = PageLayout;
        var items = SpotlightPageLayout.Keys.Where(BlockShown).Select(key => new SpotlightPagePanel.Item(key,
            layout.Heights.TryGetValue(key, out var h) ? h : 0,
            Array.IndexOf(SpotlightPageLayout.Long, key) + 1,
            key == SpotlightPageLayout.Hero || SpotlightPageLayout.IsCard(key))).ToList();
        var scroller = this.FindControl<ScrollViewer>("DetailScroller");
        page.Viewport = Math.Max(0, (scroller?.Bounds.Height ?? 0) - 2 * PagePad - 1);
        page.Show(items, width => PageLayout.Shown(BlockShown, Least(width)).Blocks);
        // The page's width: dragged, else all the room with cards on it, else 1600 (upstream PageMax); with the list at the side
        // it sits where Game page says.
        var settings = vm.SpotlightSettings;
        var dragged = _previewPageWidth ?? settings.SpotlightPageWidth;
        page.MaxWidth = dragged > 0 ? Math.Clamp(dragged, SpotlightPageLayout.MinPageWidth, SpotlightPageLayout.MaxPageWidth) - 2 * PagePad
            : _cards.Count > 0 ? SpotlightPageLayout.MaxPageWidth : PageMaxWidth - 2 * PagePad;
        page.HorizontalAlignment = ListAtSide(vm) ? settings.SpotlightPageAlign switch
        {
            "Left" => HorizontalAlignment.Left,
            "Right" => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Center,
        } : HorizontalAlignment.Center;
        page.InvalidateMeasure();
        ApplyEditing(vm);
    }

    // ---- Edit layout -----------------------------------------------------------------------------------------------------

    /// <summary>The games list's ⚙ › Edit layout.</summary>
    private void StartEditLayout(MainWindowViewModel vm, bool withPad)
    {
        if (!_spotOn || vm.SelectedGame is null) return;
        vm.Layout.ClosePanel();
        vm.SpotlightLayout.SetEditing(true);
        if (withPad) Dispatcher.UIThread.Post(() => FocusCover(null), DispatcherPriority.Background);
    }

    private void ApplyEditing(MainWindowViewModel vm)
    {
        var on = Editing;
        SetVisible("SpotlightEditBar", on);
        if (Page is not { } page) return;
        // Room under the page for the bar (upstream EditBarRoom), so it can scroll clear of the last section
        page.Margin = new Thickness(0, 0, 0, on ? EditBarRoom : 0);
        if (!on)
        {
            CancelMove();
            _covers.Clear();
            _editPartsFor = null;
            page.Overlay = null;
            _editCanvas = null;
            foreach (var key in SpotlightPageLayout.Keys) if (BlockRoot(key) is { } root) root.IsHitTestVisible = true;
            return;
        }
        if (_editCanvas is null)
        {
            _editCanvas = new Canvas { Name = "SpotlightEditCanvas" };
            page.Overlay = _editCanvas;
        }
        UpdateEditBar();
        RefreshEditParts();
    }

    /// <summary>
    /// The bar lies over the page: it can be dragged off what it covers (upstream MakeBarMovable), kept inside the page
    /// (<see cref="SpotlightLayoutEditor.ClampEditBar"/>). Its buttons still take clicks; a press elsewhere on it drags.
    /// </summary>
    private void MakeEditBarMovable(Border bar)
    {
        var at = new TranslateTransform();
        bar.RenderTransform = at;
        ToolTip.SetTip(bar, T("Edit.BarTip"));
        Point from = default;
        IPointer? pointer = null;
        Control Layer() => this.FindControl<ScrollViewer>("DetailScroller") ?? (Control)this;
        void Keep(double x, double y)
        {
            var layer = Layer().Bounds;
            (at.X, at.Y) = SpotlightLayoutEditor.ClampEditBar(layer.Width, layer.Height, bar.Bounds.Width, bar.Bounds.Height, x, y);
        }
        bar.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(bar).Properties.IsLeftButtonPressed || (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is not null) return;
            var p = e.GetPosition(Layer());
            from = new Point(p.X - at.X, p.Y - at.Y);
            pointer = e.Pointer;
            e.Pointer.Capture(bar);
            e.Handled = true;
        };
        bar.PointerMoved += (_, e) =>
        {
            if (!ReferenceEquals(pointer, e.Pointer)) return;
            var p = e.GetPosition(Layer());
            Keep(p.X - from.X, p.Y - from.Y);
            e.Handled = true;
        };
        bar.PointerReleased += (_, e) =>
        {
            if (!ReferenceEquals(pointer, e.Pointer)) return;
            pointer = null;
            e.Pointer.Capture(null);
        };
        bar.PointerCaptureLost += (_, _) => pointer = null;
        bar.SizeChanged += (_, _) => Keep(at.X, at.Y);
        Layer().SizeChanged += (_, _) => Keep(at.X, at.Y);
    }

    private void UpdateEditBar()
    {
        if (this.FindControl<Button>("SpotlightEditUndo") is { } undo) undo.IsEnabled = _spotVm?.SpotlightLayout.CanUndo == true;
    }

    /// <summary>Makes the covers and grips for the sections as they are placed now (after every change and resize).</summary>
    private void RefreshEditParts()
    {
        if (!Editing || _editSizing || _editCanvas is null || Page is not { } page || _moveKey is not null && !_moveHeld) return;
        var parts = string.Join(";", page.Shown.Select(b => $"{b.Key}:{b.Bounds}")) + "|" + page.PageWidth;
        if (parts == _editPartsFor) return;
        var focused = FocusedCover;
        _editPartsFor = parts;
        _editCanvas.Children.Clear();
        _covers.Clear();
        _moveLine = null;
        foreach (var block in page.Shown)
        {
            var key = block.Key;
            if (BlockRoot(key) is { } root) root.IsHitTestVisible = false; // its cover takes the clicks
            // The tile sections have no frame of their own: a little room round them, inside the gap to the next one
            var room = key == SpotlightPageLayout.Hero || SpotlightPageLayout.IsCard(key) ? 0 : 7;
            var r = block.Bounds;
            var cover = MakeCover(key);
            Place(cover, r.X - room, r.Y - room, r.Width + room * 2, r.Height + room * 2);
            _covers[key] = cover;
        }
        foreach (var block in page.Shown)
        {
            var key = block.Key;
            var r = block.Bounds;
            if (key == SpotlightPageLayout.Hero || SpotlightPageLayout.Scrolling.Contains(key))
                Place(HeightGrip(key), r.X + 16, Math.Max(0, r.Bottom - 7), Math.Max(0, r.Width - 32), 14);
            foreach (var left in new[] { true, false })
                if (EdgePlace(page, block, left) is { } at) Place(EdgeGrip(key, left), at.X, at.Y, at.Width, at.Height);
        }
        foreach (var left in new[] { true, false })
        {
            if (_spotVm is { } vm && ListAtSide(vm) && vm.SpotlightSettings.SpotlightPageAlign == (left ? "Left" : "Right")) continue;
            Place(PageGrip(left), left ? -PagePad + 4 : page.PageWidth + 4, 0, 16, Math.Max(page.Bounds.Height, page.Viewport));
        }
        if (focused is not null) Dispatcher.UIThread.Post(() => FocusCover(focused), DispatcherPriority.Background);
    }

    private void Place(Control part, double x, double y, double w, double h)
    {
        part.Width = Math.Max(0, w);
        part.Height = Math.Max(0, h);
        Canvas.SetLeft(part, x);
        Canvas.SetTop(part, y);
        _editCanvas!.Children.Add(part);
    }

    /// <summary>Where the grip of a section's left or right edge goes: in the gap, or just inside at the page's edge. Null: none.</summary>
    private LayoutRect? EdgePlace(SpotlightPagePanel page, SpotlightBlockMath.Block at, bool left)
    {
        if (PageIsNarrow) return null;
        var r = at.Bounds;
        bool Level(SpotlightBlockMath.Block b) => SpotlightPageLayout.Level((b.Bounds.Top, b.Bounds.Bottom), (r.Top, r.Bottom));
        // A line between two sections is one line: the right edge of the left one, unless that one is the shorter
        if (page.Shown.Any(b => (left ? b.End == at.X : b.X == at.End) && Level(b)
                && (b.Bounds.Height > r.Height + 0.5 || (left && b.Bounds.Height > r.Height - 0.5)))) return null;
        var x = left ? (at.X == 0 ? r.Left - 1 : r.Left - SpotlightPagePanel.Gap + 1) : at.End == SpotlightPageLayout.Units ? r.Right - 15 : r.Right + 1;
        return new LayoutRect(x, r.Y, 16, r.Height);
    }

    private string? FocusedCover => _covers.FirstOrDefault(c => c.Value.IsFocused).Key;

    /// <summary>Focus on a section's cover; the banner's when that one isn't there.</summary>
    private void FocusCover(string? key)
    {
        if (!Editing) return;
        var cover = key is not null && _covers.TryGetValue(key, out var c) ? c : _covers.GetValueOrDefault(SpotlightPageLayout.Hero);
        cover?.Focus(NavigationMethod.Directional);
        if (cover is not null) cover.BringIntoView();
    }

    private Border MakeCover(string key)
    {
        var name = SpotlightLayoutEditor.Title(key);
        var grid = new Grid();
        grid.Children.Add(new Border { Classes = { "editTint" } }); // the theme's tint at a quarter (the name and ✕ stay clear)
        grid.Children.Add(new Border
        {
            Classes = { "editName" }, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = name }, IsHitTestVisible = false,
        });
        if (key != SpotlightPageLayout.Hero)
        {
            var hide = new Button
            {
                Classes = { "rhi", "topIcon" }, Content = "✕", Width = 28, Height = 28, Padding = new Thickness(0), Margin = new Thickness(10),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Focusable = false, Name = "EditHide" + key,
            };
            ToolTip.SetTip(hide, T("Edit.HideTip"));
            AutomationProperties.SetName(hide, T("Edit.HideTip"));
            hide.Click += (_, e) => { e.Handled = true; HideBlock(key); };
            grid.Children.Add(hide);
        }
        var cover = new Border { Classes = { "editCover" }, Child = grid, Focusable = true, Tag = key, Name = "EditCover" + key, Background = Brushes.Transparent };
        cover.Classes.Add("editCover");
        AutomationProperties.SetName(cover, name);
        ToolTip.SetTip(cover, T("Edit.CoverTip"));
        HookCover(cover, key);
        return cover;
    }

    private void HookCover(Border cover, string key)
    {
        Point start = default;
        IPointer? pointer = null;
        cover.PointerPressed += (_, e) =>
        {
            if (Page is not { } page || !e.GetCurrentPoint(cover).Properties.IsLeftButtonPressed) return;
            CancelMove();
            pointer = e.Pointer;
            start = e.GetPosition(page);
            e.Pointer.Capture(cover);
            e.Handled = true;
        };
        cover.PointerMoved += (_, e) =>
        {
            if (!ReferenceEquals(pointer, e.Pointer) || Page is not { } page) return;
            var at = e.GetPosition(page);
            if (_moveKey is null)
            {
                if (Math.Abs(at.X - start.X) < MoveStart && Math.Abs(at.Y - start.Y) < MoveStart) return;
                BeginMove(key, held: false);
            }
            DragTo(at);
            e.Handled = true;
        };
        cover.PointerReleased += (_, e) =>
        {
            if (!ReferenceEquals(pointer, e.Pointer)) return;
            pointer = null;
            e.Pointer.Capture(null);
            if (_moveKey is not null && !_moveHeld) DropMoved();
            else cover.Focus(NavigationMethod.Pointer);
            e.Handled = true;
        };
        cover.PointerCaptureLost += (_, _) =>
        {
            if (pointer is null) return;
            pointer = null;
            if (!_moveHeld) CancelMove();
        };
        cover.KeyDown += (_, e) => e.Handled = CoverKey(key, e.Key, e.KeyModifiers);
    }

    /// <summary>Keyboard on a section: Enter picks it up and puts it down, the arrows move, Delete hides, Ctrl+Z undoes.</summary>
    private bool CoverKey(string key, Key pressed, KeyModifiers modifiers)
    {
        switch (pressed)
        {
            case Key.Enter or Key.Space: EditSelect(key); return true;
            case Key.Left: EditMove(-1, 0); return true;
            case Key.Right: EditMove(1, 0); return true;
            case Key.Up: EditMove(0, -1); return true;
            case Key.Down: EditMove(0, 1); return true;
            case Key.Delete: HideBlock(key); return true;
            case Key.Z when modifiers.HasFlag(KeyModifiers.Control): UndoEdit(); return true;
            case Key.Escape: EditBack(); return true;
            default: return false;
        }
    }

    // ---- moving ----------------------------------------------------------------------------------------------------------

    private void BeginMove(string key, bool held)
    {
        CancelMove();
        if (!Editing || _editCanvas is null || !_covers.TryGetValue(key, out var cover)) return;
        _moveKey = key;
        _moveHeld = held;
        cover.Classes.Add("moving");
        _moveLine = new Border
        {
            Name = "SpotlightDropLine", IsVisible = false, IsHitTestVisible = false,
            Child = new Border { Classes = { "dropFill" } }, // an area's theme tint at a quarter; a line hides it
        };
        _editCanvas.Children.Add(_moveLine);
        DimEditBar(!held);
    }

    private void CancelMove()
    {
        if (_moveKey is { } key && _covers.TryGetValue(key, out var cover)) cover.Classes.Remove("moving");
        _moveKey = null;
        _moveTarget = null;
        if (_moveLine is not null) _editCanvas?.Children.Remove(_moveLine);
        _moveLine = null;
        DimEditBar(false);
    }

    private void DimEditBar(bool dim)
    {
        if (this.FindControl<Border>("SpotlightEditBar") is { } bar) bar.Opacity = dim ? 0.25 : 1;
    }

    /// <summary>The layout made to say what's on screen now (SpotlightPageLayout.Settle): what a change starts from.</summary>
    private SpotlightPageLayout SettledCopy()
    {
        var layout = PageLayout.Clone();
        if (!PageIsNarrow && Page is { } page) layout.Settle(k => page.PlaceOf(k)?.Top, BlockShown);
        return layout;
    }

    private (IReadOnlyList<SpotlightBlockMath.Block> Shown, LayoutRect Page) OnScreen()
    {
        if (Page is not { } page) return ([], default);
        return (page.Shown, new LayoutRect(0, 0, page.PageWidth, Math.Max(page.Bounds.Height, page.Viewport)));
    }

    /// <summary>Every place the section can go now (each one checked: it changes something and leaves every section wide enough).</summary>
    private List<SpotlightBlockMath.Target> Places(string key)
    {
        var (shown, rect) = OnScreen();
        if (shown.Count == 0 || Page is not { } page) return [];
        var layout = SettledCopy();
        var least = Least(page.PageWidth);
        return SpotlightBlockMath.Targets(shown, key, rect, SpotlightPagePanel.Gap, PageIsNarrow,
            t => layout.Clone().Move(key, t.Drop, t.Anchor, BlockShown, least, t.X, t.W));
    }

    private void ShowTarget(SpotlightBlockMath.Target? target)
    {
        _moveTarget = target;
        if (_moveLine is null) return;
        _moveLine.IsVisible = target is not null;
        if (target is null) return;
        var line = Math.Min(target.Line.Width, target.Line.Height) < 12;
        _moveLine.Classes.Set("dropLine", line);
        _moveLine.Classes.Set("dropArea", !line);
        if (_moveLine.Child is { } fill) fill.IsVisible = !line;
        _moveLine.Width = target.Line.Width;
        _moveLine.Height = target.Line.Height;
        Canvas.SetLeft(_moveLine, target.Line.X);
        Canvas.SetTop(_moveLine, target.Line.Y);
    }

    private void DragTo(Point at)
    {
        if (_moveKey is not { } key) return;
        var (shown, rect) = OnScreen();
        ShowTarget(SpotlightBlockMath.TargetAt(Places(key), shown, key, new LayoutPoint(at.X, at.Y), rect, SpotlightPagePanel.Gap));
    }

    private void DropMoved()
    {
        if (_moveKey is not { } key || _spotVm is not { } vm || Page is not { } page) { CancelMove(); return; }
        var target = _moveTarget;
        CancelMove();
        if (target is null) return;
        var narrow = PageIsNarrow;
        vm.SpotlightLayout.Move(key, target, Least(page.PageWidth), narrow ? null : k => page.PlaceOf(k)?.Top);
        if (vm.SpotlightLayout.LastRefusal is { } refused) vm.StatusText = refused;
        Dispatcher.UIThread.Post(() => FocusCover(key), DispatcherPriority.Background);
    }

    /// <summary>A / Enter on a section: picks it up, or puts it down at the line.</summary>
    private void EditSelect(string key)
    {
        if (_moveKey is null || !_moveHeld) { BeginMove(key, held: true); return; }
        var held = _moveKey;
        DropMoved();
        Dispatcher.UIThread.Post(() => FocusCover(held), DispatcherPriority.Background);
    }

    /// <summary>B / Esc: puts a picked-up section back, else ends editing.</summary>
    private void EditBack()
    {
        if (_moveKey is not null) CancelMove();
        else EndEditing();
    }

    /// <summary>The arrows / D-pad: the held section's next place, else the next section (or the edit bar below the last).</summary>
    private void EditMove(int dx, int dy)
    {
        if (Page is not { } page) return;
        if (_moveKey is { } key && _moveHeld)
        {
            var places = Places(key);
            var from = _moveTarget?.Line ?? (page.PlaceOf(key) is { } r ? new LayoutRect(r.X, r.Y, r.Width, r.Height) : default);
            var next = SpotlightBlockMath.Next(places.Select(p => p.Line).ToList(), from, dx, dy);
            if (next >= 0) ShowTarget(places[next]);
            return;
        }
        var focused = FocusManager?.GetFocusedElement() as Control;
        var bar = EditBarButtons();
        if (focused is not null && bar.IndexOf(focused) is var inBar and >= 0)
        {
            if (dy < 0) FocusCover(_lastCover);
            else if (dx != 0 && inBar + dx >= 0 && inBar + dx < bar.Count) bar[inBar + dx].Focus(NavigationMethod.Directional);
            return;
        }
        if (focused is not Border { Tag: string at } || !_covers.ContainsKey(at)) { FocusCover(_lastCover); return; }
        _lastCover = at;
        var others = _covers.Where(c => c.Key != at).ToList();
        LayoutRect Of(Border b) => new(Canvas.GetLeft(b), Canvas.GetTop(b), b.Width, b.Height);
        var nextCover = SpotlightBlockMath.Next(others.Select(c => Of(c.Value)).ToList(), Of(_covers[at]), dx, dy);
        if (nextCover >= 0) FocusCover(others[nextCover].Key);
        else if (dy > 0 && bar.Count > 0) bar[^1].Focus(NavigationMethod.Directional); // Done
    }

    private List<Control> EditBarButtons() =>
        this.FindControl<StackPanel>("SpotlightEditButtons")?.Children.OfType<Button>().Where(b => b.IsEnabled && b.IsVisible).Cast<Control>().ToList() ?? [];

    /// <summary>The controller while editing (upstream PadAction in the layout editor). False: not for the editor.</summary>
    private bool DoEditPad(PadAction action)
    {
        if (!Editing) return false;
        var focused = FocusManager?.GetFocusedElement() as Control;
        var onCover = focused is Border { Tag: string key } && _covers.ContainsKey(key);
        switch (action)
        {
            case PadAction.Up: EditMove(0, -1); return true;
            case PadAction.Down: EditMove(0, 1); return true;
            case PadAction.Left: EditMove(-1, 0); return true;
            case PadAction.Right: EditMove(1, 0); return true;
            case PadAction.Select when onCover: EditSelect((string)((Border)focused!).Tag!); return true;
            case PadAction.Select: PadControls.Press(focused!); return focused is not null;
            case PadAction.Back: EditBack(); return true;
            case PadAction.GameMenu when onCover: HideBlock((string)((Border)focused!).Tag!); return true;
            case PadAction.Filters: UndoEdit(); return true;
            default: return false;
        }
    }

    // ---- the bar ---------------------------------------------------------------------------------------------------------

    private void SpotlightEditAdd_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control anchor || _spotVm is not { } vm) return;
        var menu = new MenuFlyout { Placement = PlacementMode.TopEdgeAlignedLeft, FlyoutPresenterClasses = { "navy" } };
        foreach (var (key, available) in vm.SpotlightLayout.Hidden())
        {
            var item = new MenuItem
            {
                Name = "Add" + key, IsEnabled = available,
                Header = available ? SpotlightLayoutEditor.Title(key) : TF("Edit.TurnedOff", SpotlightLayoutEditor.Title(key)),
            };
            item.Click += (_, _) => ShowBlock(key);
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = T("Edit.AllShown"), IsEnabled = false });
        menu.ShowAt(anchor);
    }

    private void SpotlightEditUndo_Click(object? sender, RoutedEventArgs e) => UndoEdit();

    private void SpotlightEditReset_Click(object? sender, RoutedEventArgs e)
    {
        CancelMove();
        if (_spotVm is not { } vm) return;
        vm.SpotlightLayout.Reset();
        if (vm.SpotlightLayout.LastRefusal is { } refused) vm.StatusText = refused;
        ApplyHeroHeight();
    }

    private void SpotlightEditDone_Click(object? sender, RoutedEventArgs e) => EndEditing();

    private void EndEditing()
    {
        CancelMove();
        _spotVm?.SpotlightLayout.SetEditing(false);
        if (_spotVm is not null) FocusSelectedCover();
    }

    private void UndoEdit()
    {
        CancelMove();
        if (_spotVm is not { } vm) return;
        vm.SpotlightLayout.Undo();
        if (vm.SpotlightLayout.LastRefusal is { } refused) vm.StatusText = refused;
        ApplyHeroHeight();
    }

    private void HideBlock(string key)
    {
        CancelMove();
        if (_spotVm is not { } vm) return;
        vm.SpotlightLayout.Show(key, false);
        if (vm.SpotlightLayout.LastRefusal is { } refused) vm.StatusText = refused;
        Dispatcher.UIThread.Post(() => FocusCover(null), DispatcherPriority.Background);
    }

    private void ShowBlock(string key)
    {
        CancelMove();
        if (_spotVm is not { } vm) return;
        vm.SpotlightLayout.Show(key, true);
        if (vm.SpotlightLayout.LastRefusal is { } refused) vm.StatusText = refused;
        Dispatcher.UIThread.Post(() => FocusCover(key), DispatcherPriority.Background);
    }

    // ---- sizes -----------------------------------------------------------------------------------------------------------

    /// <summary>A line to drag: <paramref name="change"/> gets the distance from where the drag started; double-click resets.</summary>
    private Border EditGrip(bool horizontal, string tip, string name, Action start, Action<double, KeyModifiers> change, Action done, Action reset)
    {
        var grip = new Border { Classes = { "editGrip" }, Name = name, Cursor = new Cursor(horizontal ? StandardCursorType.SizeWestEast : StandardCursorType.SizeNorthSouth) };
        ToolTip.SetTip(grip, tip);
        Point from = default;
        IPointer? pointer = null;
        Control Reference() => (Control?)_uiScaleHost?.Child ?? this;
        grip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed || e.ClickCount > 1) return;
            CancelMove();
            pointer = e.Pointer;
            from = e.GetPosition(Reference());
            _editSizing = true;
            DimEditBar(true);
            start();
            e.Pointer.Capture(grip);
            e.Handled = true;
        };
        grip.PointerMoved += (_, e) =>
        {
            if (!ReferenceEquals(pointer, e.Pointer)) return;
            var at = e.GetPosition(Reference());
            change(horizontal ? at.X - from.X : at.Y - from.Y, e.KeyModifiers);
        };
        grip.PointerReleased += (_, e) =>
        {
            if (!ReferenceEquals(pointer, e.Pointer)) return;
            pointer = null;
            e.Pointer.Capture(null);
            _editSizing = false;
            DimEditBar(false);
            done();
            _editPartsFor = null;
            RefreshEditParts();
        };
        grip.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            pointer = null;
            _editSizing = false;
            reset();
        };
        return grip;
    }

    private Border EdgeGrip(string key, bool left)
    {
        string from = "";
        var edge = 0;
        double step = 1;
        Dictionary<string, (double Top, double Bottom)> places = [];
        return EditGrip(horizontal: true, T("Edit.WidthTip"), (left ? "EditLeft" : "EditRight") + key,
            () =>
            {
                var settled = SettledCopy();
                from = settled.ToString();
                var at = settled.Find(key);
                edge = left ? at.X : at.End;
                step = (Page!.PageWidth + SpotlightPagePanel.Gap) / SpotlightPageLayout.Units;
                places = Page.Shown.ToDictionary(b => b.Key, b => (b.Bounds.Top, b.Bounds.Bottom));
            },
            // Always from where it started, so going back puts everything back
            (dx, keys) =>
            {
                var layout = SpotlightPageLayout.Parse(from);
                var shift = keys.HasFlag(KeyModifiers.Shift); // Shift: only this part of the line
                _previewLayout = layout.MoveEdge(key, left, edge + (int)Math.Round(dx / _uiScale / step),
                    k => places.TryGetValue(k, out var p) ? p : null, BlockShown, Least(Page!.PageWidth), part: shift) ? layout : SpotlightPageLayout.Parse(from);
                ArrangeSpotlightPage();
            },
            () =>
            {
                if (_previewLayout is { } done && _spotVm is { } vm) vm.SpotlightLayout.Use(done);
                _previewLayout = null;
                ArrangeSpotlightPage();
            },
            () => { });
    }

    private Border HeightGrip(string key)
    {
        double start = 0;
        List<SpotlightBlockMath.Block> shown = [];
        double live = 0;
        return EditGrip(horizontal: false, T("Edit.HeightTip"), "EditHeight" + key,
            () =>
            {
                start = live = Page?.PlaceOf(key)?.Height ?? 0;
                shown = Page?.Shown.ToList() ?? [];
            },
            (dy, _) =>
            {
                if (Page is not { } page) return;
                live = SpotlightBlockMath.SnapHeight(shown, key, start + dy / _uiScale, SpotlightPagePanel.Gap, page.Viewport, SpotlightLayoutEditor.SnapNear);
                if (key == SpotlightPageLayout.Hero)
                {
                    if (this.FindControl<Grid>("SpotlightHeroLayers") is { } layers) layers.MinHeight = SpotlightPresenter.DraggedHeroHeight(live, 0);
                }
                else
                {
                    var preview = (_previewLayout ?? _spotVm!.SpotlightLayout.Layout).Clone();
                    preview.Heights[key] = Math.Round(Math.Clamp(live, SpotlightPageLayout.MinHeight, SpotlightPageLayout.MaxHeight));
                    _previewLayout = preview;
                }
                ArrangeSpotlightPage();
            },
            () =>
            {
                _previewLayout = null;
                _spotVm?.SpotlightLayout.SetHeight(key, live);
                ApplyHeroHeight();
                ArrangeSpotlightPage();
            },
            () =>
            {
                _spotVm?.SpotlightLayout.SetHeight(key, 0);
                ApplyHeroHeight();
            });
    }

    private Border PageGrip(bool left)
    {
        double start = 0, speed = 1, live = 0;
        return EditGrip(horizontal: true, T("Edit.PageTip"), left ? "EditPageLeft" : "EditPageRight",
            () =>
            {
                start = live = (Page?.Bounds.Width ?? 0) + 2 * PagePad;
                // Centred, half of what the page gains goes to each side: twice as much keeps the edge under the pointer
                speed = Page?.HorizontalAlignment == HorizontalAlignment.Center ? 2 : 1;
            },
            (dx, _) =>
            {
                live = Math.Clamp(start + (left ? -dx : dx) * speed / _uiScale, SpotlightPageLayout.MinPageWidth, SpotlightPageLayout.MaxPageWidth);
                _previewPageWidth = live;
                ArrangeSpotlightPage();
            },
            () =>
            {
                _previewPageWidth = null;
                var room = (this.FindControl<ScrollViewer>("DetailScroller")?.Bounds.Width ?? SpotlightPageLayout.MaxPageWidth);
                _spotVm?.SpotlightLayout.SetPageWidth(live, room);
                ArrangeSpotlightPage();
            },
            () =>
            {
                _spotVm?.SpotlightLayout.SetPageWidth(0, 0);
                ArrangeSpotlightPage();
            });
    }
}
