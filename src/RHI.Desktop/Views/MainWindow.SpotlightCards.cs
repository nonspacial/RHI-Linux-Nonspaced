using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Platform.Storage;
using RHI.Core.Models;
using RHI.Core.Services.Spotlight;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Artwork;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Spotlight;

namespace RHI.Desktop.Views;

/// <summary>
/// w15/spotlight (#338, upstream 2.9.6.10 DetailLayoutHost.Cards / TimeToBeatCard / ActivityCard / InfoCards / ScreenshotsCard /
/// AchievementsCard): Spotlight's cards. Each sits on the page where the layout puts it (MainWindow.SpotlightLayout.cs), with its
/// title, what goes beside it, and ✕ (turns it off; the games list's ⚙ › Cards brings it back). A card loads what it shows off
/// the UI thread when the game changes, and keeps the last game's content (dimmed) until the new one is there.
/// </summary>
public sealed partial class MainWindow
{
    private const int ActivityDays = 30, ActivityMonths = 12, ActivitySessions = 10, CardShots = 12;
    private const double ActivityChartHeight = 110;

    private sealed class CardView
    {
        public required string Key { get; init; }
        public required Border Root { get; init; }
        public required StackPanel Body { get; init; }
        public ScrollViewer? Scroll { get; init; }
        public string? Game { get; set; }
        public int Seq { get; set; }
        public long ReadAt { get; set; }
    }

    private readonly Dictionary<string, CardView> _cards = new(StringComparer.Ordinal);
    private bool _activityByMonth;
    private TextBox? _notesBox;
    private DispatcherTimer? _notesTimer;
    private bool _notesSetting;

    /// <summary>The card frames on the page now (the layout places them).</summary>
    private IEnumerable<Control> CardRoots => _cards.Values.Select(c => c.Root);

    /// <summary>Makes the cards that should be on show, drops the others, and fills them for the selected game.</summary>
    private void SyncCards(MainWindowViewModel vm, bool gameChanged)
    {
        var page = this.FindControl<SpotlightPagePanel>("SpotlightPage");
        var wanted = _spotOn && vm.SelectedGame is not null
            ? SpotlightLayoutEditor.CardKeys.Where(vm.SpotlightLayout.IsShown).ToList() : [];
        foreach (var key in _cards.Keys.Where(k => !wanted.Contains(k)).ToList())
        {
            if (key == SpotlightPageLayout.Notes) FlushNotes();
            page?.Children.Remove(_cards[key].Root);
            _cards.Remove(key);
        }
        foreach (var key in wanted.Where(k => !_cards.ContainsKey(k)))
        {
            var card = BuildCard(vm, key);
            _cards[key] = card;
            page?.Children.Add(card.Root);
        }
        foreach (var card in _cards.Values) RefreshCard(vm, card, force: false, gameChanged);
    }

    private CardView BuildCard(MainWindowViewModel vm, string key)
    {
        var body = new StackPanel { Spacing = 14, Margin = new Thickness(20, 0, 20, 18) };
        var scrolls = SpotlightPageLayout.Scrolling.Contains(key);
        Control content = body;
        ScrollViewer? scroll = null;
        if (key == SpotlightPageLayout.Notes) content = BuildNotesBox(vm);
        else if (scrolls)
        {
            scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
            content = scroll;
        }
        Control? action = key switch
        {
            SpotlightPageLayout.Screenshots => CardButton(T("Shots.ChooseFolder"), () => RunUiSafe(() => ChooseScreenshotFolderAsync(vm))),
            _ => null,
        };
        var head = CardHead(vm, key, action);
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(content, 1);
        grid.Children.Add(head);
        grid.Children.Add(content);
        // #332: each card has its own size (Ctrl + mouse wheel over it).
        var scaleBox = new LayoutTransformControl { Child = grid, Name = "CardScale" + key };
        Scale(scaleBox, vm.PartFactor(WindowPart.Card(key)));
        var root = new Border { Classes = { "pageCard" }, Tag = key, Name = "Card" + key, Child = scaleBox };
        AutomationProperties.SetName(root, SpotlightLayoutEditor.CardTitle(key));
        return new CardView { Key = key, Root = root, Body = body, Scroll = scroll };
    }

    private Grid CardHead(MainWindowViewModel vm, string key, Control? action)
    {
        var head = new Grid { Margin = new Thickness(20, 16, 14, 12), ColumnSpacing = 10, ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        head.Children.Add(new TextBlock { Classes = { "cardHeading" }, Text = SpotlightLayoutEditor.CardTitle(key) });
        if (action is not null)
        {
            Grid.SetColumn(action, 1);
            head.Children.Add(action);
        }
        var hide = new Button { Classes = { "rhi", "topIcon" }, Content = "✕", Width = 28, Height = 28, Padding = new Thickness(0), Name = "CardHide" + key };
        ToolTip.SetTip(hide, T("Card.HideTip"));
        AutomationProperties.SetName(hide, T("Card.HideTip"));
        hide.Click += (_, _) =>
        {
            if (vm.SpotlightLayout.SetCard(key, false) is { } refused) vm.StatusText = refused;
        };
        Grid.SetColumn(hide, 2);
        head.Children.Add(hide);
        return head;
    }

    private static Button CardButton(string text, Action click)
    {
        var b = new Button { Classes = { "rhi" }, Content = text, Padding = new Thickness(10, 4) };
        b.Click += (_, _) => click();
        return b;
    }

    private static TextBlock CardNote(string text, double size = 13) => new()
    {
        Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Classes = { "spotMuted" },
    };

    private Button CardLink(string text, string url, double size = 12)
    {
        var link = new Button { Classes = { "tabsLink" }, Content = text, FontSize = size, Padding = new Thickness(0) };
        link.Click += (_, _) =>
        {
            if (_spotVm is { } vm && !vm.OpenWebLink(url)) vm.StatusText = TF("Card.LinkNotOpened", url);
        };
        return link;
    }

    private static Border FigureTile(string label, string value, double size)
    {
        var none = value == "—";
        return new Border
        {
            Classes = { "spotCard" }, Padding = new Thickness(12),
            Child = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new TextBlock { Classes = { "figureLabel" }, Text = label },
                    new TextBlock { Classes = { "figureValue", none ? "none" : "some" }, Text = value, FontSize = size },
                },
            },
        };
    }

    private static Grid FigureRow(IReadOnlyList<(string Label, string Value)> figures, double size)
    {
        var row = new Grid { ColumnSpacing = 8 };
        for (var i = 0; i < figures.Count; i++)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            var tile = FigureTile(figures[i].Label, figures[i].Value, size);
            Grid.SetColumn(tile, i);
            row.Children.Add(tile);
        }
        return row;
    }

    /// <summary>Fills a card for the selected game (again after <paramref name="force"/>, or once it's stale).</summary>
    private void RefreshCard(MainWindowViewModel vm, CardView card, bool force, bool gameChanged)
    {
        if (vm.SelectedGame is not { } game) return;
        var key = SpotlightCardsPresenter.Key(game);
        var now = Environment.TickCount64;
        var fresh = card.Key switch
        {
            SpotlightPageLayout.News => 15 * 60_000,
            SpotlightPageLayout.About => long.MaxValue,
            SpotlightPageLayout.Notes => long.MaxValue,
            _ => 30_000,
        };
        if (!force && key == card.Game && now - card.ReadAt < fresh) return;
        var same = key == card.Game;
        card.Game = key;
        card.ReadAt = now;
        var seq = ++card.Seq;
        if (!same) card.Body.Opacity = 0.4;
        void Show<T>(Func<CancellationToken, Task<T>> load, Action<T> render)
        {
            var token = SpotlightLoads();
            _ = Task.Run(async () =>
            {
                try
                {
                    if (!same && card.Key is SpotlightPageLayout.News or SpotlightPageLayout.About) await Task.Delay(250, token); // going through the list quickly asks less
                    if (seq != card.Seq) return;
                    var value = await load(token).ConfigureAwait(false);
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (seq != card.Seq || !_cards.ContainsValue(card)) return;
                        card.Body.Children.Clear();
                        render(value);
                        card.Body.Opacity = 1;
                        if (!same && card.Scroll is { } scroll) scroll.Offset = default;
                    });
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    RHI.Core.Services.AppLog.Warn("spotlight-cards", $"{card.Key} not shown", ex);
                }
            }, CancellationToken.None);
        }
        var cards = vm.SpotlightCards;
        switch (card.Key)
        {
            case SpotlightPageLayout.TimeToBeat: Show(t => cards.TimeToBeatAsync(game, t), v => RenderTimeToBeat(card.Body, game, v)); break;
            case SpotlightPageLayout.Activity: Show(_ => Task.FromResult(cards.Activity(game)), v => RenderActivity(card.Body, v)); break;
            case SpotlightPageLayout.Changes: Show(_ => Task.FromResult(cards.RecentChanges(game)), v => RenderChanges(card.Body, v)); break;
            case SpotlightPageLayout.News: Show(t => cards.NewsAsync(game, t), v => RenderNews(card.Body, v)); break;
            case SpotlightPageLayout.About: Show(t => cards.AboutAsync(game, t), v => RenderAbout(card.Body, v)); break;
            case SpotlightPageLayout.Screenshots: Show(_ => Task.FromResult(vm.FindScreenshots(game)), v => RenderShotsCard(card.Body, vm, game, v)); break;
            case SpotlightPageLayout.Notes: ShowNotes(vm, key); card.Body.Opacity = 1; break;
            case SpotlightPageLayout.Achievements:
                card.Body.Opacity = 1;
                if (card.Body.Children.Count == 0) card.Body.Children.Add(BuildAchievementsPanelCore(vm));
                else _achPanelRefresh?.Invoke();
                break;
        }
    }

    /// <summary>The background scan noted changes in these games: the Recent changes card shows them.</summary>
    private void OnRecentChangesFound(IReadOnlyList<string> keys) => Dispatcher.UIThread.Post(() =>
    {
        if (_spotVm is not { SelectedGame: { } game } vm || !keys.Contains(SpotlightCardsPresenter.Key(game), StringComparer.OrdinalIgnoreCase)) return;
        if (_cards.TryGetValue(SpotlightPageLayout.Changes, out var card)) RefreshCard(vm, card, force: true, gameChanged: false);
    });

    /// <summary>Play activity was counted for these games: their Play activity and Time to beat cards show it.</summary>
    private void OnPlayActivityCounted(IReadOnlyList<string> keys) => Dispatcher.UIThread.Post(() =>
    {
        if (_spotVm is not { SelectedGame: { } game } vm || !keys.Contains(SpotlightCardsPresenter.Key(game), StringComparer.OrdinalIgnoreCase)) return;
        foreach (var key in new[] { SpotlightPageLayout.Activity, SpotlightPageLayout.TimeToBeat })
            if (_cards.TryGetValue(key, out var card)) RefreshCard(vm, card, force: true, gameChanged: false);
    });

    // ---- Time to beat ----------------------------------------------------------------------------------------------------

    private void RenderTimeToBeat(StackPanel body, DetectedGame game, TimeToBeatView view)
    {
        var times = view.Times;
        (string Label, int Minutes)[] figures = times is null ? []
            : [(T("Card.MainStory"), times.Main), (T("Card.MainExtras"), times.Extras), (T("Card.Complete"), times.Complete)];
        if (times is null) body.Children.Add(CardNote(view.Loaded ? T("Card.TtbNone") : T("Card.TtbOffline")));
        else body.Children.Add(FigureRow(figures.Select(f => (f.Label, f.Minutes > 0 ? SpotlightCardsPresenter.Hours(f.Minutes) : "—")).ToList(), 22));
        if (view.PlayedMinutes > 0)
        {
            var mine = new StackPanel { Spacing = 8 };
            var line = new Grid { ColumnSpacing = 12, ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            line.Children.Add(new TextBlock { Classes = { "cardBody" }, Text = TF("Card.YouPlayed", SpotlightCardsPresenter.Hours(view.PlayedMinutes)) });
            mine.Children.Add(line);
            if (figures.Any(f => f.Minutes > 0))
            {
                var next = figures.FirstOrDefault(f => f.Minutes > view.PlayedMinutes);
                if (next.Minutes > 0)
                {
                    var goal = CardNote(TF("Card.Next", next.Label), 12);
                    Grid.SetColumn(goal, 1);
                    line.Children.Add(goal);
                }
                mine.Children.Add(new ProgressBar
                {
                    Classes = { "achBar" }, Height = 8, MinHeight = 8, Minimum = 0, Maximum = 1,
                    Value = next.Minutes > 0 ? (double)view.PlayedMinutes / next.Minutes : 1,
                });
            }
            body.Children.Add(mine);
        }
        var links = new WrapPanel { ItemSpacing = 14, LineSpacing = 4 };
        if (times is not null)
        {
            var from = times.Players == 1 ? T("Card.IgdbOne") : TF("Card.IgdbMany", times.Players.ToString("N0", CultureInfo.CurrentCulture));
            links.Children.Add(times.Url is { } url ? CardLink(from, url) : CardNote(from, 12));
        }
        var hltb = CardLink(T("Card.Hltb"), "https://howlongtobeat.com/?q=" + Uri.EscapeDataString(game.Name));
        ToolTip.SetTip(hltb, T("Card.HltbTip"));
        links.Children.Add(hltb);
        body.Children.Add(links);
    }

    // ---- Play activity ---------------------------------------------------------------------------------------------------

    private void RenderActivity(StackPanel body, ActivityView view)
    {
        var sessions = view.Sessions;
        var today = DateOnly.FromDateTime(DateTime.Now);
        var month = PlaySessionStore.PerDay(sessions, today.AddDays(1 - ActivityDays), ActivityDays, TimeZoneInfo.Local);
        body.Children.Add(FigureRow(
        [
            (T("Card.LastPlayed"), view.LastPlayedUtc is { } l ? SpotlightCardsPresenter.DayName(l) : "—"),
            (T("Card.InTotal"), view.TotalMinutes > 0 ? SpotlightCardsPresenter.Hours(view.TotalMinutes) : "—"),
            (T("Card.Last30"), month.Sum() >= 60 ? SpotlightCardsPresenter.Hours((int)(month.Sum() / 60)) : "—"),
        ], 17));
        if (sessions.Count == 0)
        {
            body.Children.Add(CardNote(T("Card.ActivityNone")));
            return;
        }
        var bars = new List<(string Name, string ShortName, long Seconds)>();
        var c = CultureInfo.CurrentCulture;
        if (_activityByMonth)
        {
            var first = new DateOnly(today.Year, today.Month, 1).AddMonths(1 - ActivityMonths);
            var days = PlaySessionStore.PerDay(sessions, first, today.DayNumber - first.DayNumber + 1, TimeZoneInfo.Local);
            for (var m = 0; m < ActivityMonths; m++)
            {
                var at = first.AddMonths(m);
                long sum = 0;
                for (var d = at; d.Month == at.Month && d <= today; d = d.AddDays(1)) sum += days[d.DayNumber - first.DayNumber];
                bars.Add((at.ToString("MMMM yyyy", c), at.ToString("MMM", c), sum));
            }
        }
        else
            for (var i = 0; i < ActivityDays; i++)
            {
                var d = today.AddDays(i + 1 - ActivityDays);
                bars.Add((d.ToString("ddd d MMM", c), d.ToString("d MMM", c), month[i]));
            }
        var most = bars.Max(b => b.Seconds);
        var head = new Grid { ColumnSpacing = 10, ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var top = CardNote(most == 0 ? T(_activityByMonth ? "Card.Not12Months" : "Card.Not30Days")
            : TF(_activityByMonth ? "Card.MostMonth" : "Card.MostDay", SpotlightCardsPresenter.PlayLength(most)), 12);
        top.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(top);
        var pick = new SegmentedSwitch { Width = 200, Items = [new SegmentItem(T("Card.Days30"), null), new SegmentItem(T("Card.Months12"), null)], SelectedIndex = _activityByMonth ? 1 : 0 };
        pick.SelectionRequested += index =>
        {
            _activityByMonth = index == 1;
            body.Children.Clear();
            RenderActivity(body, view);
        };
        Grid.SetColumn(pick, 1);
        head.Children.Add(pick);
        body.Children.Add(head);
        body.Children.Add(ActivityChart(bars, most));
        body.Children.Add(new TextBlock { Classes = { "groupHeading" }, Text = T("Card.LastSessions") });
        var list = new StackPanel { Spacing = 8 };
        foreach (var s in Enumerable.Reverse(sessions).Take(ActivitySessions)) list.Children.Add(SessionRow(s));
        body.Children.Add(list);
    }

    private static Control ActivityChart(List<(string Name, string ShortName, long Seconds)> bars, long most)
    {
        var chart = new Grid { Height = ActivityChartHeight, ColumnSpacing = bars.Count > 20 ? 3 : 8 };
        for (var i = 0; i < bars.Count; i++)
        {
            var (name, _, seconds) = bars[i];
            chart.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            var column = new Grid { Background = Brushes.Transparent }; // the whole column answers to the mouse
            if (seconds > 0)
                column.Children.Add(new Border
                {
                    Classes = { "chartBar" }, VerticalAlignment = VerticalAlignment.Bottom,
                    Height = Math.Max(4, (ActivityChartHeight - 1) * seconds / Math.Max(1, most)),
                });
            ToolTip.SetTip(column, seconds > 0 ? $"{name}: {SpotlightCardsPresenter.PlayLength(seconds)}" : TF("Card.NotPlayedOn", name));
            Grid.SetColumn(column, i);
            chart.Children.Add(column);
        }
        var dates = new Grid();
        foreach (var (bar, side) in new[] { (0, HorizontalAlignment.Left), (bars.Count / 2, HorizontalAlignment.Center), (bars.Count - 1, HorizontalAlignment.Right) })
        {
            var text = CardNote(bars[bar].ShortName, 11);
            text.HorizontalAlignment = side;
            dates.Children.Add(text);
        }
        var framed = new Border { Classes = { "chartBase" }, Child = chart, Name = "ActivityChart" };
        AutomationProperties.SetName(framed, string.Join(", ", bars.Where(b => b.Seconds > 0).Select(b => $"{b.Name}: {SpotlightCardsPresenter.PlayLength(b.Seconds)}")));
        return new StackPanel { Spacing = 5, Children = { framed, dates } };
    }

    private static Grid SessionRow(PlaySession s)
    {
        var c = CultureInfo.CurrentCulture;
        DateTime start = s.Start.ToLocalTime(), end = s.End.ToLocalTime();
        var row = new Grid { ColumnSpacing = 12, ColumnDefinitions = new ColumnDefinitions("*,1.2*,90") };
        var day = new TextBlock { Classes = { "cardBody" }, Text = start.ToString(start.Year == DateTime.Now.Year ? "ddd d MMM" : "d MMM yyyy", c) };
        var times = CardNote(s.FromSteam ? T("Card.FromSteam") : $"{start.ToString("t", c)} – {end.ToString("t", c)}");
        times.TextWrapping = TextWrapping.NoWrap;
        if (s.FromSteam) ToolTip.SetTip(times, T("Card.FromSteamTip"));
        var length = new TextBlock { Classes = { "statusLine" }, FontSize = 13, Text = SpotlightCardsPresenter.PlayLength(s.Seconds), HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetColumn(times, 1);
        Grid.SetColumn(length, 2);
        row.Children.Add(day);
        row.Children.Add(times);
        row.Children.Add(length);
        return row;
    }

    // ---- Recent changes --------------------------------------------------------------------------------------------------

    private static void RenderChanges(StackPanel body, IReadOnlyList<GameChange> changes)
    {
        body.Spacing = 10;
        if (changes.Count == 0)
        {
            body.Children.Add(CardNote(T("Card.ChangesNone")));
            return;
        }
        string? day = null;
        foreach (var change in changes)
        {
            var name = SpotlightCardsPresenter.DayName(change.At);
            if (name != day)
            {
                body.Children.Add(new TextBlock { Classes = { "groupHeading" }, FontSize = 12, Text = name, Margin = new Thickness(0, day is null ? 0 : 6, 0, 0) });
                day = name;
            }
            var row = new Grid { ColumnSpacing = 12, ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var text = new StackPanel { Spacing = 1 };
            text.Children.Add(new TextBlock { Classes = { "cardBody", change.What == GameChangeLog.Game ? "game" : "component" }, FontSize = 14, Text = SpotlightCardsPresenter.ChangeText(change) });
            if (SpotlightCardsPresenter.ChangeVersions(change) is { } versions) text.Children.Add(CardNote(versions, 12));
            row.Children.Add(text);
            var at = CardNote(change.At.ToLocalTime().ToString("t", CultureInfo.CurrentCulture), 12);
            at.Margin = new Thickness(0, 2, 0, 0);
            Grid.SetColumn(at, 1);
            row.Children.Add(at);
            body.Children.Add(row);
        }
    }

    // ---- News ------------------------------------------------------------------------------------------------------------

    private void RenderNews(StackPanel body, SteamCardView<IReadOnlyList<SteamNews>> view)
    {
        body.Spacing = 8;
        if (view.AppId is not int id || view.Value is not { Count: > 0 } news)
        {
            body.Children.Add(CardNote(view.AppId is null ? T("Card.NewsNotOnSteam") : view.Value is null ? T("Card.SteamOffline") : T("Card.NewsNone")));
            return;
        }
        foreach (var n in news)
        {
            var text = new StackPanel { Spacing = 3 };
            text.Children.Add(new TextBlock { Classes = { "spotStrong" }, Text = n.Title, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
            var line = CardNote("", 12);
            line.Inlines = [new Run(SpotlightCardsPresenter.DayName(n.Date))];
            if (n.Update) line.Inlines.Add(new Run("  ·  " + T("Card.GameUpdate")) { Foreground = Brush("RhiNavyAccentBrush") });
            text.Children.Add(line);
            if (n.Summary.Length > 0)
                text.Children.Add(new TextBlock { Classes = { "statusLine" }, FontSize = 13, Text = n.Summary, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
            var row = new Button
            {
                Classes = { "glanceTile" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = text,
            };
            AutomationProperties.SetName(row, n.Title);
            var url = n.Url;
            row.Click += (_, _) => { if (_spotVm is { } vm && !vm.OpenWebLink(url)) vm.StatusText = TF("Card.LinkNotOpened", url); };
            body.Children.Add(row);
        }
        body.Children.Add(CardLink(T("Card.AllNews"), SteamGameInfoService.NewsPage(id), 13));
    }

    private IBrush? Brush(string key) => this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : null;

    // ---- About the game --------------------------------------------------------------------------------------------------

    private void RenderAbout(StackPanel body, SteamCardView<SteamAbout> view)
    {
        if (view.Value is not { } about || view.AppId is not int id)
        {
            body.Children.Add(CardNote(view.AppId is null ? T("Card.AboutNotOnSteam") : T("Card.AboutNone")));
            if (view.AppId is int known) body.Children.Add(CardLink(T("Card.SteamPage"), SteamGameInfoService.StorePage(known), 13));
            if (view.AppId is not null && _cards.TryGetValue(SpotlightPageLayout.About, out var card)) card.Game = null; // look again next time
            return;
        }
        if (about.Description.Length > 0) body.Children.Add(new TextBlock { Classes = { "cardBody" }, FontSize = 14, LineHeight = 21, Text = about.Description });
        var facts = new Grid { ColumnSpacing = 18, RowSpacing = 8, ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        void Fact(string label, string value)
        {
            if (value.Length == 0) return;
            var row = facts.RowDefinitions.Count;
            facts.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var name = CardNote(label);
            var text = new TextBlock { Classes = { "cardBody" }, Text = value };
            Grid.SetRow(name, row);
            Grid.SetRow(text, row);
            Grid.SetColumn(text, 1);
            facts.Children.Add(name);
            facts.Children.Add(text);
        }
        var makers = string.Join(", ", about.Developers);
        var publishers = string.Join(", ", about.Publishers);
        Fact(T("Card.Released"), about.ReleaseDate);
        Fact(T("Card.Developer"), makers);
        if (publishers != makers) Fact(T("Card.Publisher"), publishers);
        Fact(T("Card.Genres"), string.Join(", ", about.Genres));
        if (about.Reviews > 0)
            Fact(T("Card.SteamReviews"), TF("Card.ReviewLine", SpotlightCardsPresenter.ReviewWords(about.Positive, about.Reviews),
                (int)Math.Floor(100.0 * about.Positive / about.Reviews), about.Reviews.ToString("N0", CultureInfo.CurrentCulture)));
        if (about.Metacritic is int score) Fact("Metacritic", score.ToString(CultureInfo.CurrentCulture));
        if (facts.RowDefinitions.Count > 0) body.Children.Add(facts);
        var links = new WrapPanel { ItemSpacing = 16, LineSpacing = 4 };
        links.Children.Add(CardLink(T("Card.SteamPage"), SteamGameInfoService.StorePage(id), 13));
        if (about.Website is { } site) links.Children.Add(CardLink(T("Card.Website"), site, 13));
        if (about.MetacriticUrl is { } meta) links.Children.Add(CardLink("Metacritic", meta, 13));
        body.Children.Add(links);
    }

    // ---- Notes (saved as you type) ---------------------------------------------------------------------------------------

    private Control BuildNotesBox(MainWindowViewModel vm)
    {
        var box = new TextBox
        {
            Name = "NotesBox", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, PlaceholderText = T("Card.NotesPlaceholder"),
            Margin = new Thickness(20, 0, 20, 18), MinHeight = 110, VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top,
        };
        AutomationProperties.SetName(box, SpotlightLayoutEditor.CardTitle(SpotlightPageLayout.Notes));
        _notesTimer ??= new DispatcherTimer { Interval = NotesAutosave.Delay };
        _notesTimer.Tick -= NotesTimer_Tick;
        _notesTimer.Tick += NotesTimer_Tick;
        box.TextChanged += (_, _) =>
        {
            // Only text typed into a box that shows this game's notes (a new box is filled first, never typed over)
            if (_notesSetting || !vm.SpotlightCards.NotesCard.Typed(box.Text ?? "")) return;
            _notesTimer.Interval = NotesAutosave.Delay;
            _notesTimer.Stop();
            _notesTimer.Start();
        };
        box.LostFocus += (_, _) => FlushNotes();
        _notesBox = box;
        vm.SpotlightCards.NotesCard.NewBox(); // a new box shows nothing yet: ShowNotes fills it
        if (!_notesFollowing)
        {
            // w15/overlay (fix round 1, S8): notes saved in the overlay show here too, while nothing typed here waits.
            _notesFollowing = true;
            vm.SpotlightCards.Notes.NotesChanged += key => Dispatcher.UIThread.Post(() => FollowNotes(key));
        }
        return box;
    }

    private bool _notesFollowing;

    private void FollowNotes(string gameKey)
    {
        if (_notesBox is null || _spotVm is not { } vm || vm.SpotlightCards.NotesCard.Changed(gameKey, _notesBox.Text) is not { } text) return;
        _notesSetting = true;
        _notesBox.Text = text;
        _notesSetting = false;
    }

    private void NotesTimer_Tick(object? sender, EventArgs e) => FlushNotes();

    /// <summary>
    /// Saves what was typed (a moment after the last key, on leaving the box, another game, or closing RHI). A save that
    /// fails is tried again every few seconds, for the game it was typed for.
    /// </summary>
    private void FlushNotes()
    {
        _notesTimer?.Stop();
        if (_spotVm is not { } vm || vm.SpotlightCards.Autosave.Flush()) return;
        vm.StatusText = T("Card.NotesNotSaved");
        if (_notesTimer is null) return;
        _notesTimer.Interval = NotesAutosave.RetryEvery;
        _notesTimer.Start();
    }

    /// <summary>Fills the box with a game's notes (another game, or a new box for the same game): its waiting text, else the saved.</summary>
    private void ShowNotes(MainWindowViewModel vm, string gameKey)
    {
        if (_notesBox is null || vm.SpotlightCards.NotesCard.Show(gameKey) is not { } text) return; // saves what waits first, each to its own game
        var autosave = vm.SpotlightCards.Autosave;
        if (autosave.HasPending) FlushNotes(); // something still failed: keep trying, for its own game
        _notesSetting = true;
        _notesBox.Text = text;
        _notesSetting = false;
        var unreadable = autosave.Unreadable;
        _notesBox.IsReadOnly = unreadable;
        _notesBox.PlaceholderText = unreadable ? T("Card.NotesUnreadable") : T("Card.NotesPlaceholder");
    }

    // ---- Screenshots -----------------------------------------------------------------------------------------------------

    private void RenderShotsCard(StackPanel body, MainWindowViewModel vm, DetectedGame game, ScreenshotListing listing)
    {
        if (listing.Shots.Count == 0)
        {
            body.Children.Add(CardNote(listing.Folder is null ? T("Shots.HowNoFolder") : T("Shots.How")));
            return;
        }
        var grid = new AutoFitPanel { Name = "ShotsCardGrid", MinColumnWidth = 180, Spacing = 8 };
        var aspect = ScreenAspect();
        foreach (var file in listing.Shots.Take(CardShots)) grid.Children.Add(MakeShotThumb(grid, vm, game, file, aspect));
        body.Children.Add(grid);
        if (listing.Shots.Count > CardShots)
            body.Children.Add(CardButton(TF("Shots.More", listing.Shots.Count - CardShots), () => vm.Layout.OpenPanel(SpotlightPresenter.ScreenshotsKey)));
    }

    /// <summary>Screenshots › Choose folder…: the folder this game's screenshots are in (Steam, another tool); Use default undoes it.</summary>
    private async Task ChooseScreenshotFolderAsync(MainWindowViewModel vm)
    {
        if (vm.SelectedGame is not { } game || !StorageProvider.CanPickFolder) return;
        var folders = await StorageProvider.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions
        {
            Title = TF("Shots.ChooseFolderTitle", game.DisplayName()), AllowMultiple = false,
        });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } path) return;
        SetScreenshotFolder(vm, game, path);
    }

    private void SetScreenshotFolder(MainWindowViewModel vm, DetectedGame game, string? folder)
    {
        if (!vm.SpotlightCards.ChooseScreenshotFolder(game, folder)) { vm.StatusText = T("Shots.FolderNotSaved"); return; }
        vm.StatusText = folder is null ? TF("Shots.FolderDefault", game.DisplayName()) : TF("Shots.FolderChosen", game.DisplayName(), folder);
        if (_cards.TryGetValue(SpotlightPageLayout.Screenshots, out var card)) RefreshCard(vm, card, force: true, gameChanged: false);
        if (vm.Layout.PanelKey == SpotlightPresenter.ScreenshotsKey) ShowSpotlightPanel(SpotlightPresenter.ScreenshotsKey, rebuild: true);
    }
}
