using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using RHI.Desktop.ViewModels;
using RHI.Desktop.Localization;
using RHI.Desktop.Theming;
using RHI.Platform.Linux.Controller;

namespace RHI.Desktop.Views.Overlay;

/// <summary>
/// w15/overlay (upstream <c>OverlayWindow.Panels</c>): the RHI overlay's dashboard, every section on one screen, in columns that
/// adapt to the width (<see cref="ArrangeDashboard"/>), each column scrolling on its own. Home: session time, total playtime,
/// HDR, battery. Achievements, Screenshots, This game, and Info and links (notes, mod notes, Links). Sections are rebuilt
/// each time the overlay opens (cheap, and always current).
/// </summary>
internal sealed partial class OverlayWindow
{
    private TextBlock? _sessionText;
    private TextBlock? _sessionSince;

    // One box per section; ArrangeDashboard moves the boxes between the columns
    private readonly StackPanel _homeBox = new() { Spacing = 12, Name = "OverlayHome" };
    private readonly StackPanel _gameBox = new() { Spacing = 12, Name = "OverlayThisGame" };
    private readonly StackPanel _infoBox = new() { Spacing = 12, Name = "OverlayInfo" };
    private readonly StackPanel _shotBox = new() { Spacing = 16, Name = "OverlayScreenshots" };
    private readonly StackPanel _achBox = new() { Spacing = 12, Name = "OverlayAchievements" };
    private readonly StackPanel[] _cols = [new() { Spacing = 12 }, new() { Spacing = 12 }, new() { Spacing = 12 }];
    private readonly ScrollViewer[] _colScrollers = new ScrollViewer[3];
    private readonly Grid _dash = new() { ColumnDefinitions = new ColumnDefinitions("*,*,*"), ColumnSpacing = 28 };
    private Grid _body = null!;
    private Grid _viewerLayer = null!;
    private readonly StackPanel _viewerBox = new() { Spacing = 14 };
    private ScrollViewer _viewerScroller = null!;
    private int _layoutMode = -1;
    private readonly List<Border> _cards = []; // re-tinted when the theme changes

    // Widths in layout units. Three columns from 1350, two from 860 (upstream).
    private const double ThreeColumnsFrom = 1350, TwoColumnsFrom = 860;

    private Grid BuildDashboardShell()
    {
        for (int c = 0; c < 3; c++)
        {
            _colScrollers[c] = new ScrollViewer
            {
                Content = _cols[c],
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(0, 0, 14, 0),
                Name = "OverlayColumn" + c,
            };
            Grid.SetColumn(_colScrollers[c], c);
            _dash.Children.Add(_colScrollers[c]);
        }
        _viewerScroller = new ScrollViewer
        {
            Content = _viewerBox,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        _viewerLayer = new Grid { IsVisible = false, Name = "OverlayViewer" };
        _viewerLayer.Children.Add(_viewerScroller);
        _body = new Grid();
        _body.Children.Add(_dash);
        _body.Children.Add(_viewerLayer);
        _body.SizeChanged += (_, e) => ArrangeDashboard(e.NewSize.Width);
        return _body;
    }

    /// <summary>Builds every section for the game the overlay is open over.</summary>
    private void BuildDashboard()
    {
        DetachNotes();
        ResetViewer();
        _cards.Clear();
        _sessionText = null;
        foreach (var col in _cols) col.Children.Clear(); // boxes leave their columns before being refilled
        foreach (var box in new[] { _homeBox, _gameBox, _infoBox, _shotBox, _achBox }) box.Children.Clear();

        BuildHomePanel();
        if (_game?.Game is { } game)
        {
            BuildAchievementsPanel(game);
            BuildScreenshotsPanel(game);
            BuildGamePanel(game);
            BuildInfoPanel(game);
        }
        _layoutMode = -1;
        ArrangeDashboard(_body.Bounds.Width);
        foreach (var sv in _colScrollers) sv.Offset = default;
    }

    /// <summary>
    /// Puts the section boxes into columns for the width: three (info | screenshots | achievements), two (info and
    /// screenshots | achievements) or one (everything stacked).
    /// </summary>
    private void ArrangeDashboard(double width)
    {
        if (width <= 0) width = 1600;
        int mode = width >= ThreeColumnsFrom ? 3 : width >= TwoColumnsFrom ? 2 : 1;
        var defs = _dash.ColumnDefinitions;
        if (mode == 3)
        {
            defs[0].Width = new GridLength(Math.Clamp(width * 0.26, 400, 540));
            defs[1].Width = new GridLength(1, GridUnitType.Star);
            defs[2].Width = new GridLength(Math.Clamp(width * 0.3, 440, 680));
        }
        else if (mode == 2)
        {
            defs[0].Width = new GridLength(1, GridUnitType.Star);
            defs[1].Width = new GridLength(0);
            defs[2].Width = new GridLength(Math.Clamp(width * 0.42, 380, 620));
        }
        else
        {
            defs[0].Width = new GridLength(1, GridUnitType.Star);
            defs[1].Width = new GridLength(0);
            defs[2].Width = new GridLength(0);
        }
        _dash.ColumnSpacing = mode == 1 ? 0 : 28;
        if (mode == _layoutMode) return;
        _layoutMode = mode;

        // Empty every column before adding a box elsewhere (a control has one parent)
        foreach (var col in _cols) col.Children.Clear();
        void Put(int c, StackPanel box) { if (box.Children.Count > 0) _cols[c].Children.Add(box); }
        if (mode == 3)
        {
            Put(0, _homeBox); Put(0, _gameBox); Put(0, _infoBox);
            Put(1, _shotBox);
            Put(2, _achBox);
        }
        else if (mode == 2)
        {
            Put(0, _homeBox); Put(0, _shotBox); Put(0, _gameBox); Put(0, _infoBox);
            Put(2, _achBox);
        }
        else
        {
            Put(0, _homeBox); Put(0, _achBox); Put(0, _shotBox); Put(0, _gameBox); Put(0, _infoBox);
        }
        for (int c = 0; c < 3; c++) _colScrollers[c].IsVisible = _cols[c].Children.Count > 0;
    }

    // ── Controller helpers ────────────────────────────────────────────────────

    private ScrollViewer? ScrollerOf(Visual? element)
    {
        for (var v = element; v is not null; v = v.GetVisualParent())
            if (v is ScrollViewer sv && Array.IndexOf(_colScrollers, sv) >= 0) return sv;
        return null;
    }

    private ScrollViewer? FirstVisibleScroller() => _colScrollers.FirstOrDefault(s => s.IsVisible);

    private void FocusColumn(int index)
    {
        var visible = _colScrollers.Where(s => s.IsVisible).ToList();
        if (visible.Count == 0) return;
        var sv = visible[Math.Clamp(index, 0, visible.Count - 1)];
        PadControls.First(sv, this)?.Focus(Avalonia.Input.NavigationMethod.Directional);
    }

    /// <summary>LB / RB: the first control of the previous / next column.</summary>
    private void StepColumn(Visual? focused, int delta)
    {
        var visible = _colScrollers.Where(s => s.IsVisible).ToList();
        if (visible.Count == 0 || ViewerOpen) return;
        int at = ScrollerOf(focused) is { } sv ? visible.IndexOf(sv) : -1;
        FocusColumn(((at < 0 ? (delta > 0 ? -1 : 0) : at) + delta + visible.Count) % visible.Count);
    }

    // ── Home ──────────────────────────────────────────────────────────────────

    private void BuildHomePanel()
    {
        // Equal tiles that fill the column (two side by side when there's room)
        var tiles = new AutoFitPanel { MinColumnWidth = 140, Spacing = 12, Name = "OverlayHomeTiles" };
        _sessionText = BigText("");
        _sessionSince = SmallText("");
        var session = new StackPanel { Spacing = 4 };
        session.Children.Add(_sessionText);
        session.Children.Add(_sessionSince);
        tiles.Children.Add(MakeCard(Language.L("Session"), session, name: "OverlaySessionTile"));
        UpdateSessionText();
        AddHomeTiles(tiles);
        _homeBox.Children.Add(tiles);
    }

    private void UpdateSessionText()
    {
        if (_sessionText is null) return;
        // Big: the time played; small: since when (so the big line fits a narrow tile)
        _sessionText.Text = _gameStart is DateTime start ? FormatDuration(DateTime.Now - start) : Language.L("Playing now");
        if (_sessionSince is not null)
            _sessionSince.Text = _gameStart is DateTime s ? Language.L("Playing since {0:t}", s) : "";
    }

    // ── Building blocks ───────────────────────────────────────────────────────

    private Border MakeCard(string title, Control body, string? name = null)
    {
        var inner = new StackPanel { Spacing = 10 };
        inner.Children.Add(ThemeResources.Bind(new TextBlock { Text = title, FontSize = 14 }, TextBlock.ForegroundProperty, "RhiNavyMutedTextBrush"));
        inner.Children.Add(body);
        var card = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(22, 16, 22, 18),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = inner,
        };
        if (name is not null) card.Name = name;
        ThemeResources.Bind(card, Border.BorderBrushProperty, "RhiNavyCardBorderBrush");
        card.Background = ThemeResources.Tint("RhiNavyCardBrush", 0xE6 / 255.0);
        _cards.Add(card);
        return card;
    }

    private void RebuildCardBrushes()
    {
        foreach (var card in _cards) card.Background = ThemeResources.Tint("RhiNavyCardBrush", 0xE6 / 255.0);
    }

    private static TextBlock BigText(string text) => ThemeResources.Bind(
        new TextBlock { Text = text, FontSize = 22, TextWrapping = TextWrapping.Wrap }, TextBlock.ForegroundProperty, "RhiNavyTextBrush");

    private static TextBlock SmallText(string text) => ThemeResources.Bind(
        new TextBlock { Text = text, FontSize = 14, TextWrapping = TextWrapping.Wrap }, TextBlock.ForegroundProperty, "RhiNavySecondaryTextBrush");

    private static TextBlock SubHeading(string text) => ThemeResources.Bind(
        new TextBlock { Text = text, FontSize = 13 }, TextBlock.ForegroundProperty, "RhiNavyMutedTextBrush");
}
