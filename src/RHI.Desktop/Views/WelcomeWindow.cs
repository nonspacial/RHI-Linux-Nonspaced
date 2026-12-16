using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Paths;

namespace RHI.Desktop.Views;

/// <summary>
/// #335 (upstream 2.9.6.10 SetupWindow): the first-run welcome, one resizable page in the Tabs / Spotlight look: Welcome to RHI with
/// the language beside it, How should RHI handle ReShade?, Where should RHI store its data?, Add a GitHub token, Coming from
/// another PC, or a reformat? (when the backup lane provides it), and a footer that stays in view with Get started.
/// Picking a language builds the page again in it, keeping what was entered. <see cref="WelcomeView.Finished"/> reports the outcome.
/// </summary>
public sealed class WelcomeWindow : Window
{
    public WelcomeWindow(WelcomeViewModel vm)
    {
        Width = 760;
        Height = 920;
        MinWidth = 520;
        MinHeight = 480;
        CanResize = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Name = "WelcomeWindow";
        View = new WelcomeView(vm);
        View.TitleChanged += title => Title = title;
        Title = View.Title;
        Content = View;
        Opened += (_, _) =>
        {
            // Never taller than the screen: the page scrolls, the footer stays.
            if (Screens.ScreenFromWindow(this) is { } screen && Height > screen.WorkingArea.Height / screen.Scaling - 40)
                Height = Math.Max(MinHeight, screen.WorkingArea.Height / screen.Scaling - 40);
        };
    }

    public WelcomeView View { get; }
}

/// <summary>#335: the welcome's page (headless tests build it on its own).</summary>
public sealed class WelcomeView : UserControl
{
    private static string L(string key) => Language.L(key);
    private static string L(string key, params object?[] args) => Language.L(key, args);

    private readonly WelcomeViewModel _vm;
    private bool _finishing;

    /// <summary>Get started went through: the choices are saved (RestartNeeded: RHI starts again in its Data folder).</summary>
    public event Action<WelcomeOutcome>? Finished;

    private readonly List<System.ComponentModel.PropertyChangedEventHandler> _handlers = [];

    public string Title { get; private set; } = "";
    public event Action<string>? TitleChanged;

    public WelcomeView(WelcomeViewModel vm)
    {
        _vm = vm;
        vm.LanguageChanged += () =>
        {
            UiLocalizationService.Apply(vm.ChosenLanguage ?? "");
            Avalonia.Threading.Dispatcher.UIThread.Post(Build); // after the selection event: building replaces the picker
        };
        Build();
    }

    /// <summary>Follows the view model while this build of the page shows (a language change builds it again).</summary>
    private void Follow(System.ComponentModel.PropertyChangedEventHandler handler)
    {
        _handlers.Add(handler);
        _vm.PropertyChanged += handler;
    }

    /// <summary>Builds the page (again, in the language picked).</summary>
    internal void Build()
    {
        foreach (var handler in _handlers) _vm.PropertyChanged -= handler;
        _handlers.Clear();
        Title = L("RHI Setup");
        TitleChanged?.Invoke(Title);
        var page = new StackPanel { Spacing = 18, Margin = new Thickness(40, 34, 40, 28), MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Center };

        var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16 };
        titleRow.Children.Add(new TextBlock { Text = L("Welcome to RHI"), FontSize = 28, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (_vm.ShowLanguage)
        {
            var picker = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
            picker.Children.Add(new TextBlock { Text = L("Language"), Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center });
            var combo = new ComboBox { ItemsSource = _vm.Languages, SelectedItem = _vm.SelectedLanguage, MinWidth = 190, Name = "WelcomeLanguage",
                ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<LanguageChoice>((c, _) => new TextBlock { Text = c?.Label }) };
            ToolTip.SetTip(combo, L("Partly translated languages show the rest in English. You can change this later in Settings › General."));
            Avalonia.Automation.AutomationProperties.SetName(combo, L("Language"));
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedItem is LanguageChoice choice && choice != _vm.SelectedLanguage) _vm.SelectedLanguage = choice;
            };
            picker.Children.Add(combo);
            Grid.SetColumn(picker, 1);
            titleRow.Children.Add(picker);
        }
        page.Children.Add(titleRow);
        // Round 4 (S9): why the welcome is back (a first run's restore that failed and was put back).
        if (!string.IsNullOrEmpty(_vm.Notice))
            page.Children.Add(new TextBlock { Text = _vm.Notice, Classes = { "errorText" }, TextWrapping = TextWrapping.Wrap, Name = "WelcomeNotice" });
        page.Children.Add(Muted(L("RHI installs and keeps up to date ReShade, RenoDX, frame limiters and more for every game on your PC. A few quick choices and you're in."), 14));

        page.Children.Add(ReShadeCard());
        if (_vm.ShowDataLocation) page.Children.Add(DataCard());
        page.Children.Add(TokenCard());
        if (_vm.ShowRestore) page.Children.Add(RestoreCard());

        var finishNote = Muted(_vm.FinishNote, 12);
        finishNote.VerticalAlignment = VerticalAlignment.Center;
        var finish = new Button { Classes = { "rhi", "settingsPrimary" }, Content = _vm.FinishText, MinWidth = 170, Padding = new Thickness(16, 10), Name = "WelcomeFinish" };
        var problem = new TextBlock { Classes = { "errorText" }, TextWrapping = TextWrapping.Wrap, IsVisible = false, Name = "WelcomeProblem" };
        finish.Click += (_, _) => UiExceptionGuard.Forget(FinishAsync(finish, problem), "WelcomeFinish");
        Follow((_, e) =>
        {
            if (e.PropertyName == nameof(WelcomeViewModel.FinishText)) finish.Content = _vm.FinishText;
            if (e.PropertyName == nameof(WelcomeViewModel.FinishNote)) finishNote.Text = _vm.FinishNote;
        });
        var footerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16 };
        footerGrid.Children.Add(new StackPanel { Spacing = 4, Children = { finishNote, problem } });
        Grid.SetColumn(finish, 1);
        footerGrid.Children.Add(finish);
        var footer = new Border { Classes = { "welcomeFooter" }, Padding = new Thickness(40, 14), BorderThickness = new Thickness(0, 1, 0, 0), Child = footerGrid };

        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        root.Children.Add(new ScrollViewer { Content = page, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Name = "WelcomeScroll" });
        Grid.SetRow(footer, 1);
        root.Children.Add(footer);
        Content = root;
    }

    private static TextBlock Muted(string text, double size) => new() { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };

    /// <summary>A card: the title (and a Recommended pill), an optional line, then the body.</summary>
    private static (Border Card, StackPanel Body) Card(string title, string? description, bool recommended, string name)
    {
        var body = new StackPanel { Spacing = 12 };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        head.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (recommended) head.Children.Add(Pill());
        body.Children.Add(head);
        if (description is not null) body.Children.Add(Muted(description, 13));
        return (new Border { Classes = { "card" }, Padding = new Thickness(22, 20, 22, 22), Child = body, Name = name }, body);
    }

    private static Border Pill() => new() { Classes = { "newTag" }, VerticalAlignment = VerticalAlignment.Center, Child = new TextBlock { Text = L("Recommended") } };

    /// <summary>Two choice tiles side by side (a ring marks the one chosen), stacked when the page is narrow.</summary>
    private static Control Choices(string name, (string Title, string Text, bool Recommended)[] tiles, Func<int> chosen, Action<int> choose, Func<int, bool>? enabled = null)
    {
        var grid = new UniformGrid { Columns = 2, Name = name };
        var buttons = new List<ToggleButton>();
        void Sync()
        {
            for (var i = 0; i < buttons.Count; i++) buttons[i].IsChecked = chosen() == i;
        }
        for (var i = 0; i < tiles.Length; i++)
        {
            var index = i;
            var content = new StackPanel { Spacing = 6 };
            content.Children.Add(new TextBlock { Text = tiles[i].Title, FontSize = 14, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
            if (tiles[i].Recommended) content.Children.Add(new Border { HorizontalAlignment = HorizontalAlignment.Left, Child = Pill() });
            content.Children.Add(Muted(tiles[i].Text, 12));
            var tile = new ToggleButton
            {
                Classes = { "welcomeChoice" }, Content = content, Margin = new Thickness(index == 0 ? 0 : 6, 0, index == 0 ? 6 : 0, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top,
                Padding = new Thickness(16, 14), Name = name + index, IsEnabled = enabled?.Invoke(index) ?? true,
            };
            Avalonia.Automation.AutomationProperties.SetName(tile, tiles[i].Title);
            tile.Click += (_, _) => { choose(index); Sync(); };
            buttons.Add(tile);
            grid.Children.Add(tile);
        }
        Sync();
        return grid;
    }

    private Control ReShadeCard()
    {
        var (card, body) = Card(L("How should RHI handle ReShade?"), null, false, "WelcomeReShade");
        body.Children.Add(Choices("WelcomeReShadeChoice",
        [
            (L("Manage it for me"), L("Installs and updates ReShade in each game with the right DLL name, and keeps your shader packs in every game. Shaders already in a game folder are backed up first."), true),
            (L("I'll manage it myself"), L("For a hand-tuned ReShade setup. RHI won't install, update or change ReShade or shaders in your games."), false),
        ], () => _vm.ManageReShade ? 0 : 1, i => _vm.ManageReShade = i == 0));
        var fromBackup = Muted(L("Your backup brings back the choice you made before."), 12);
        body.Children.Add(fromBackup);
        void Sync()
        {
            card.Opacity = _vm.Restoring ? 0.45 : 1;
            card.IsHitTestVisible = !_vm.Restoring;
            fromBackup.IsVisible = _vm.Restoring;
        }
        Follow((_, e) => { if (e.PropertyName == nameof(WelcomeViewModel.Restoring)) Sync(); });
        Sync();
        return card;
    }

    private Control DataCard()
    {
        var (card, body) = Card(L("Where should RHI store its data?"), L("Settings, logs, caches and downloaded mods are all kept in this folder."), false, "WelcomeData");
        var user = RhiDataLocation.FoldersOf(RhiDataMode.UserFolders, null);
        var beside = RhiDataLocation.PortableRootFor(_vm.AppFolder!);
        body.Children.Add(Choices("WelcomeDataChoice",
        [
            (T("Data.ModeUser"), TF("Welcome.UserFoldersText", user[RhiDataLocation.ConfigIndex]), true),
            (T("Data.ModePortable"), TF("Welcome.BesideRhiText", beside), false),
        ], () => _vm.UseDataFolderBesideRhi ? 1 : 0, i => _vm.UseDataFolderBesideRhi = i == 1));
        return card;
    }

    private static string T(string key) => UiLocalizationService.Text(key);
    private static string TF(string key, params object?[] args) => UiLocalizationService.Format(key, args);

    private Control TokenCard()
    {
        var (card, body) = Card(L("Add a GitHub token"),
            L("RHI downloads from GitHub. Without a token it can only ask GitHub 60 times an hour, and with a big library installs and update checks can fail until the hour is up. A free token raises that to 5,000."),
            true, "WelcomeToken");
        body.Children.Add(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = L("1.  Open GitHub and choose Generate token. Any name and expiry; leave every box unticked."), TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = L("2.  Copy the token and paste it below."), TextWrapping = TextWrapping.Wrap },
            },
        });
        var link = new Button { Classes = { "tabsLink" }, Content = L("Make a token on GitHub"), Name = "WelcomeTokenLink" };
        link.Click += (_, _) => { if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher) UiExceptionGuard.Forget(launcher.LaunchUriAsync(new Uri(NewTokenUrl)), "WelcomeTokenLink"); };
        body.Children.Add(link);
        var box = new TextBox { PlaceholderText = "ghp_...", PasswordChar = '•', RevealPassword = false, Text = _vm.Token, Name = "WelcomeTokenBox" };
        box.TextChanged += (_, _) => _vm.Token = box.Text ?? "";
        var check = new Button { Classes = { "rhi" }, Content = L("Check and save"), Name = "WelcomeTokenCheck" };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Name = "WelcomeTokenStatus" };
        check.Click += (_, _) => UiExceptionGuard.Forget(_vm.CheckTokenAsync(), "WelcomeTokenCheck");
        void Sync()
        {
            status.Text = _vm.TokenStatus;
            status.IsVisible = _vm.TokenStatus.Length > 0;
            status.Classes.Set("installedText", _vm.TokenVerified);
            check.IsEnabled = !_vm.IsBusy;
        }
        Follow((_, _) => Sync());
        Sync();
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
        row.Children.Add(box);
        Grid.SetColumn(check, 1);
        row.Children.Add(check);
        body.Children.Add(row);
        body.Children.Add(status);
        body.Children.Add(Muted(L("Optional. Kept on this PC only (not in backups). Add or change it later in Settings › Accounts & Data."), 12));
        return card;
    }

    /// <summary>GitHub's page for a new classic token (upstream GitHubTokenSetup.NewTokenUrl: no scopes are needed).</summary>
    public const string NewTokenUrl = "https://github.com/settings/tokens/new?description=RHI";

    private Control RestoreCard()
    {
        var (card, body) = Card(L("Coming from another PC, or a reformat?"),
            L("Restore a backup made in Settings › Tools & Maintenance › Backup and restore. Your settings, collections and per-game choices come back, and once your games are found RHI offers to install everything again."),
            false, "WelcomeRestore");
        var pick = new Button { Classes = { "rhi" }, Name = "WelcomeRestorePick" };
        var clear = new Button { Classes = { "tabsLink" }, Content = L("Don't restore"), Name = "WelcomeRestoreClear", VerticalAlignment = VerticalAlignment.Center };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Name = "WelcomeRestoreStatus" };
        pick.Click += (_, _) => UiExceptionGuard.Forget(PickBackupAsync(), "WelcomeRestorePick");
        clear.Click += (_, _) => _vm.ClearBackup();
        void Sync()
        {
            pick.Content = L(_vm.Restoring ? "Choose another..." : "Choose a backup...");
            clear.IsVisible = _vm.Restoring;
            status.Text = _vm.BackupStatus;
            status.IsVisible = _vm.BackupStatus.Length > 0;
        }
        Follow((_, _) => Sync());
        Sync();
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children = { pick, clear } });
        body.Children.Add(status);
        return card;
    }

    private async Task PickBackupAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L("Choose a backup..."),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(T("Welcome.BackupFiles")) { Patterns = _vm.BackupPatterns.ToList() }],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) await _vm.ChooseBackupAsync(path);
    }

    private async Task FinishAsync(Button finish, TextBlock problem)
    {
        if (_finishing) return;
        _finishing = true;
        finish.IsEnabled = false;
        try
        {
            var outcome = await _vm.FinishAsync();
            problem.Text = outcome.Problem ?? "";
            problem.IsVisible = outcome.Problem is not null && !outcome.Done;
            if (outcome.Done) Finished?.Invoke(outcome);
        }
        finally
        {
            _finishing = false;
            finish.IsEnabled = true;
        }
    }
}
