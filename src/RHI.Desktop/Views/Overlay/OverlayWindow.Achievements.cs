using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Desktop.Theming;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Achievements;

namespace RHI.Desktop.Views.Overlay;

/// <summary>
/// w15/overlay (#403, upstream <c>OverlayWindow.Achievements</c>): the overlay's Achievements, the same data as Spotlight's
/// (<see cref="SteamAchievementService"/>, Settings › Overlay &amp; Achievements › Achievements › Steam and Show hidden),
/// shown larger: progress, a search, Show hidden, then locked (easiest first when rarity is known) and unlocked. Steam games
/// only: Xbox achievements don't apply on Linux (#313).
/// </summary>
internal sealed partial class OverlayWindow
{
    private const double OvAchIcon = 64;
    private AchievementSet? _ovAchSet;
    private string? _ovAchGameKey;   // which game _ovAchSet belongs to
    private int _ovAchListSeq;
    private TextBox? _ovAchSearch;
    private StackPanel? _ovAchList;
    private Border? _ovAchSummary;

    private void BuildAchievementsPanel(DetectedGame game)
    {
        _ovAchListSeq++; // stop any rows still being added
        var achievements = Vm.Achievements;
        if (!achievements.SteamOn)
        {
            _achBox.Children.Add(MakeCard(Language.L("Achievements"), SmallText(UiLocalizationService.Text("Ov.AchOff")), name: "OverlayAchievementsOff"));
            return;
        }
        if (achievements.AppIdFor(game) is not int appId || achievements.Service is not { } service)
        {
            _achBox.Children.Add(MakeCard(Language.L("Achievements"), SmallText(Language.L("RHI can't find achievements for this game."))));
            return;
        }
        _ovAchSummary = new Border();
        _ovAchSearch = new TextBox { Name = "OverlayAchSearch", PlaceholderText = Language.L("Search achievements"), FontSize = 15, MinHeight = 40 };
        Avalonia.Automation.AutomationProperties.SetName(_ovAchSearch, Language.L("Search achievements"));
        _ovAchSearch.TextChanged += (_, _) => RenderAchievementList();
        _ovAchList = new StackPanel { Spacing = 8, Name = "OverlayAchList" };
        _achBox.Children.Add(_ovAchSummary);
        var searchRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
        searchRow.Children.Add(_ovAchSearch);
        var toggle = MakeHiddenAchToggle(searchRow);
        Grid.SetColumn(toggle, 1);
        searchRow.Children.Add(toggle);
        _achBox.Children.Add(searchRow);
        _achBox.Children.Add(_ovAchList);

        var key = SpotlightKey(game);
        if (_ovAchSet is not null && _ovAchGameKey == key) RenderAchievements();
        else
        {
            _ovAchSet = null;
            _ovAchSummary.Child = SmallText(Language.L("Loading achievements…"));
        }
        // Always read again (cheap when unchanged): new unlocks show up each time the overlay opens
        int openCount = _openCount;
        _ = Task.Run(async () =>
        {
            try
            {
                var set = service.Load(appId);
                Dispatcher.UIThread.Post(() => ApplyOverlayAchievements(openCount, key, set));
                if (set is null || set.HasRarity) return;
                var rarity = await service.GetRarityAsync(appId, CancellationToken.None).ConfigureAwait(false);
                if (rarity is null) return;
                var withRarity = SteamAchievementService.WithRarity(set, rarity);
                Dispatcher.UIThread.Post(() => ApplyOverlayAchievements(openCount, key, withRarity));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or InvalidDataException or TaskCanceledException)
            {
                AppLog.Warn("overlay", "Achievements not read for the overlay", ex);
            }
        });
    }

    private static string SpotlightKey(DetectedGame game) => RHI.Desktop.ViewModels.SpotlightCardsPresenter.Key(game);

    /// <summary>Show hidden (the same setting as Spotlight's): names and descriptions of locked hidden achievements.</summary>
    private Button MakeHiddenAchToggle(Grid row)
    {
        bool on = Vm.Achievements.ShowHidden;
        var b = new Button { Content = Language.L("Show hidden"), Name = "OverlayAchShowHidden", Padding = new Thickness(16, 0), VerticalAlignment = VerticalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center, Classes = { "rhi" } };
        b.Classes.Set("accent", on);
        ToolTip.SetTip(b, on
            ? Language.L("Hidden achievements show their name and description. Click to hide them again.")
            : Language.L("Show the name and description of hidden achievements (may spoil the story)."));
        Avalonia.Automation.AutomationProperties.SetName(b, on ? Language.L("Show hidden achievements: on") : Language.L("Show hidden achievements: off"));
        b.Click += (_, _) =>
        {
            if (Vm.Achievements.SetShowHidden(!on) is { } refused) { Vm.StatusText = refused; return; }
            int i = row.Children.IndexOf(b);
            var next = MakeHiddenAchToggle(row);
            Grid.SetColumn(next, 1);
            if (i >= 0) row.Children[i] = next;
            next.Focus();
            RenderAchievementList();
        };
        return b;
    }

    private void ApplyOverlayAchievements(int openCount, string key, AchievementSet? set)
    {
        if (openCount != _openCount || _ovAchSummary is null) return;
        if (set is not null && _ovAchSet is not null && _ovAchGameKey == key && set.Items.SequenceEqual(_ovAchSet.Items)) return;
        _ovAchSet = set;
        _ovAchGameKey = key;
        if (set is null)
        {
            _ovAchSummary.Child = SmallText(UiLocalizationService.Text("Ov.AchNone"));
            _ovAchList?.Children.Clear();
            return;
        }
        RenderAchievements();
    }

    private void RenderAchievements()
    {
        if (_ovAchSet is not { } set || _ovAchSummary is null) return;
        var body = new StackPanel { Spacing = 12 };
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        top.Children.Add(BigText(Language.L("{0} of {1} earned", set.Unlocked, set.Total)));
        var pct = BigText($"{set.PercentDone}%");
        Grid.SetColumn(pct, 1);
        top.Children.Add(pct);
        body.Children.Add(top);
        body.Children.Add(ProgressBar(set));
        _ovAchSummary.Child = MakeCard(Language.L("Achievements"), body, name: "OverlayAchievementsCard");
        RenderAchievementList();
    }

    private void RenderAchievementList()
    {
        if (_ovAchSet is not { } set || _ovAchList is null) return;
        // Spotlight's rows (fix round 1, C15: its titles, masking, search, UI-language dates and rarity), in upstream's overlay
        // order: locked first, most-earned first (the easiest next ones) when rarity is known, else the game's order; then unlocked.
        var all = AchievementsPresenter.Rows(set, Vm.Achievements.ShowHidden, _ovAchSearch?.Text, DateTime.UtcNow);
        var unlocked = all.Where(r => r.Unlocked).ToList();
        var locked = all.Where(r => !r.Unlocked).ToList();
        if (set.HasRarity) locked = locked.OrderByDescending(r => r.Source.Percent ?? -1).ToList();
        var rows = new List<Func<Control>>();
        if (locked.Count > 0)
        {
            rows.Add(() => Heading(set.HasRarity ? Language.L("Locked ({0}), most earned first", locked.Count) : Language.L("Locked ({0})", locked.Count)));
            rows.AddRange(locked.Select(a => (Func<Control>)(() => MakeAchievementRow(set, a))));
        }
        if (unlocked.Count > 0)
        {
            rows.Add(() => Heading(Language.L("Unlocked ({0})", unlocked.Count)));
            rows.AddRange(unlocked.Select(a => (Func<Control>)(() => MakeAchievementRow(set, a))));
        }
        if (rows.Count == 0) rows.Add(() => SmallText(Language.L("No achievements match your search.")));
        // Built in chunks so hundreds of achievements don't stall the overlay
        int seq = ++_ovAchListSeq;
        _ovAchList.Children.Clear();
        int next = 0;
        void AddChunk()
        {
            if (seq != _ovAchListSeq || _ovAchList is null) return;
            int end = Math.Min(rows.Count, next + 30);
            for (; next < end; next++) _ovAchList.Children.Add(rows[next]());
            if (next < rows.Count) Dispatcher.UIThread.Post(AddChunk, DispatcherPriority.Background);
        }
        AddChunk();
    }

    private static TextBlock Heading(string text) => ThemeResources.Bind(new TextBlock
    {
        Text = text, FontSize = 15, FontWeight = FontWeight.SemiBold, Margin = new Thickness(2, 10, 0, 2),
    }, TextBlock.ForegroundProperty, "RhiNavyMutedTextBrush");

    private static Grid ProgressBar(AchievementSet set)
    {
        const double h = 10;
        double done = set.Total == 0 ? 0 : (double)set.Unlocked / set.Total;
        var bar = new Grid { Height = h, ColumnDefinitions = new ColumnDefinitions($"{Math.Max(done, 0.0001).ToString(System.Globalization.CultureInfo.InvariantCulture)}*,{Math.Max(1 - done, 0.0001).ToString(System.Globalization.CultureInfo.InvariantCulture)}*") };
        var track = ThemeResources.Bind(new Border { CornerRadius = new CornerRadius(h / 2) }, Border.BackgroundProperty, "RhiNavyControlBorderBrush");
        Grid.SetColumnSpan(track, 2);
        bar.Children.Add(track);
        if (done > 0) bar.Children.Add(ThemeResources.Bind(new Border { CornerRadius = new CornerRadius(h / 2) }, Border.BackgroundProperty, "RhiNavyAccentBrush"));
        return bar;
    }

    private Border MakeAchievementRow(AchievementSet set, AchievementRow r)
    {
        var a = r.Source;
        var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(ThemeResources.Bind(new TextBlock
        {
            Text = r.Title, FontSize = 17, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
        }, TextBlock.ForegroundProperty, a.Unlocked ? "RhiNavyTextBrush" : "RhiNavySecondaryTextBrush"));
        if (r.Description.Length > 0) text.Children.Add(SmallText(r.Description));
        if (r.Rarity is { } rarity)
            text.Children.Add(ThemeResources.Bind(new TextBlock { Text = rarity, FontSize = 13 }, TextBlock.ForegroundProperty, "RhiNavyMutedTextBrush"));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 18 };
        grid.Children.Add(AchievementIcon(set, a.Unlocked ? a.Icon : a.IconGray ?? a.Icon, dim: !a.Unlocked));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        if (r.When is { } whenText)
        {
            var when = ThemeResources.Bind(new TextBlock
            {
                Text = whenText, FontSize = 13, TextAlignment = TextAlignment.Right, MaxWidth = 180, TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
            }, TextBlock.ForegroundProperty, "RhiNavySecondaryTextBrush");
            Grid.SetColumn(when, 2);
            grid.Children.Add(when);
        }
        var row = new Border
        {
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 12, 20, 12), MaxWidth = 1100,
            HorizontalAlignment = HorizontalAlignment.Stretch, Child = grid,
            Background = ThemeResources.Tint("RhiNavyCardBrush", (a.Unlocked ? 0xE6 : 0xD9) / 255.0),
        };
        ThemeResources.Bind(row, Border.BorderBrushProperty, "RhiNavyCardBorderBrush");
        return row;
    }

    private Border AchievementIcon(AchievementSet set, string? file, bool dim)
    {
        var image = new Image { Width = OvAchIcon, Height = OvAchIcon, Stretch = Stretch.UniformToFill };
        var frame = ThemeResources.Bind(new Border
        {
            Width = OvAchIcon, Height = OvAchIcon, CornerRadius = new CornerRadius(6), Opacity = dim ? 0.6 : 1, Child = image, ClipToBounds = true,
        }, Border.BackgroundProperty, "RhiNavyIconButtonBrush");
        if (file is null || Vm.Achievements.Service is not { } service) return frame;
        int decode = (int)Math.Ceiling(OvAchIcon * Math.Max(1, RenderScaling));
        void Show(string path) => image.Source = ShotFiles.Decode(path, decode, "overlay");
        if (service.TryGetCachedIcon(set.AppId, file) is { } cached) { Show(cached); return frame; }
        UiAfter(service.GetIconAsync(set.AppId, file, CancellationToken.None), path => { if (path is not null) Show(path); });
        return frame;
    }
}
