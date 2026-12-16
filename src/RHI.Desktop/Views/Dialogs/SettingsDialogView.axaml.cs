using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Views.Dialogs;

/// <summary>
/// #296 (upstream 2.8.9/2.9.3 Settings page): the eight sections in upstream's order, each made of cards of one row layout
/// (<see cref="SettingsLayout"/>); on the left the section index with "Find a setting" and the Tabs button. The index
/// follows the scroll, Settings reopens on the section left last, Find centres and outlines the setting it finds, and
/// Tabs shows one section at a time with a tab strip. Rows other lanes built (code-built controls) are put into their
/// cards here and registered with <see cref="SettingsRowsHost"/>; every change is saved shortly after it is made.
/// </summary>
public sealed partial class SettingsDialogView : UserControl
{
    private const double NavWidth = 244;
    private const double ContentMaxWidth = 944;
    private const double MinContentWidth = 560;

    private sealed record Section(string Key, StackPanel Panel, Button NavButton, Button TabButton);

    private readonly List<Section> _sections = [];
    private bool _composed;
    private SettingsDialogViewModel? _model;
    private ScrollViewer? _scroll;
    private StackPanel? _content;
    private StackPanel? _results;
    private Border? _nav;
    private StackPanel? _navList;
    private StackPanel? _searchPanel;
    private Border? _topHost;
    private StackPanel? _topStack;
    private WrapPanel? _tabStrip;
    private TextBox? _search;
    private ToggleButton? _tabsToggle;
    private ColumnDefinition? _navColumn;
    private bool _topLayout;
    private string? _current;
    private string? _pinnedKey;
    private double _pinnedOffset = double.NaN;
    private DispatcherTimer? _searchDebounce;
    private readonly List<(Visual Target, Control Adorner)> _flashes = [];
    private DispatcherTimer? _flashTimer;

    // #333 (upstream 2.9.6.6): Back / Forward through the sections jumped to (the mouse's Back / Forward buttons, Alt + Left / Right);
    // Back past the first one closes Settings, as upstream's Back goes from the Settings page to the games.
    private readonly NavigationHistory<string> _sectionHistory = new();

    /// <summary>The section showing (tests, the controller).</summary>
    internal string? CurrentSection => _current;

    /// <summary>One section back or forward; false when there is none.</summary>
    internal bool StepSection(bool back)
    {
        var target = _sectionHistory.Step(back, key => _sections.Any(s => s.Key == key), (entry, current) => entry != current);
        if (target is null) return false;
        ClearSearch();
        ShowSection(target, scroll: true);
        return true;
    }

    private void SectionHistory_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsXButton1Pressed && StepSection(back: true)) e.Handled = true; // none left: DialogDismiss closes Settings
        else if (props.IsXButton2Pressed) { StepSection(back: false); e.Handled = true; }
    }

    private void SectionHistory_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.Alt || e.Key is not (Key.Left or Key.Right)) return;
        e.Handled = true;
        var back = e.Key == Key.Left;
        if (!StepSection(back) && back && TopLevel.GetTopLevel(this) is Window settings) settings.Close();
    }

    public SettingsDialogView()
    {
        AvaloniaXamlLoader.Load(this);
        TopLevel? historyTop = null;
        AttachedToVisualTree += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not { } top) return;
            historyTop = top;
            top.AddHandler(PointerPressedEvent, SectionHistory_PointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            top.AddHandler(KeyDownEvent, SectionHistory_KeyDown, RoutingStrategies.Tunnel);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            historyTop?.RemoveHandler(PointerPressedEvent, SectionHistory_PointerPressed);
            historyTop?.RemoveHandler(KeyDownEvent, SectionHistory_KeyDown);
            historyTop = null;
        };
        DataContextChanged += (_, _) =>
        {
            if (!_composed && DataContext is SettingsDialogViewModel model) Compose(model);
        };
    }

    /// <summary>#328: Language (every language RHI has, by its own name) and, after a change, the restart note and button.</summary>
    internal static Control LanguageRows(SettingsDialogViewModel model)
    {
        var tip = T("Lang.Note") + "\n\n" + T("Lang.Partial");
        var row = SettingsLayout.Row(T("Ui.Language"), SettingsLayout.Choice(model.Languages, () => model.SelectedLanguage, v => model.SelectedLanguage = v,
            model, nameof(model.SelectedLanguage), "UiLanguage"), tip: tip);
        var restart = SettingsLayout.Primary(T("Lang.RestartNow"), name: "LanguageRestart");
        restart.Command = model.RestartNowCommand;
        var note = new TextBlock { Text = T("Lang.AfterRestart"), TextWrapping = Avalonia.Media.TextWrapping.Wrap, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        var panel = new WrapPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, ItemSpacing = 12, LineSpacing = 6, Name = "LanguageRestartPanel" };
        panel.Children.Add(note);
        panel.Children.Add(restart);
        void Sync() => panel.IsVisible = model.LanguageNeedsRestart;
        model.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SettingsDialogViewModel.LanguageNeedsRestart)) Sync(); };
        Sync();
        var rows = new StackPanel { Spacing = 8 };
        rows.Children.Add(row);
        rows.Children.Add(SettingsLayout.Block(panel));
        return rows;
    }

    private static string T(string key) => UiLocalizationService.Text(key);

    /// <summary>#332 (upstream 2.9.6.10 AddSectionSizesHelp): what Ctrl + mouse wheel does, and the button that puts every size back.</summary>
    internal static Control SectionSizesHelp(MainWindowViewModel vm)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock
        {
            Text = Language.L("Hold Ctrl and turn the mouse wheel over any part of RHI (games list, game page, slide-out panel, cards, top bar, bottom bar, Settings) to size just that part. Ctrl + 0 puts the part under the mouse back to 100%. Ctrl + Shift + wheel sizes everything."),
            TextWrapping = TextWrapping.Wrap, Classes = { "muted" }, Name = "SectionSizesHelp",
        });
        var reset = new Button { Classes = { "rhi" }, Content = Language.L("Reset all sizes"), Name = "ResetAllSizes", HorizontalAlignment = HorizontalAlignment.Left };
        ToolTip.SetTip(reset, Language.L("Puts the interface size and the size of every part of RHI back to 100%."));
        reset.Click += (_, _) =>
        {
            if (vm.ResetAllSizes() is { } refused) vm.StatusText = refused;
        };
        panel.Children.Add(reset);
        return panel;
    }

    private void Compose(SettingsDialogViewModel model)
    {
        _composed = true;
        _model = model;
        model.BeginHosting(this); // a rebuilt template's rows replace this model's earlier ones (w6/vmsplit review 2)
        model.UseSaveScheduler(run => DispatcherTimer.RunOnce(run, TimeSpan.FromMilliseconds(250)));

        var sections = BuildSections(model);
        BuildPage(model, sections);
        model.Composed();

        // Save on change (upstream 2.8.9): every edit gesture inside the page asks for a save; the model writes only when
        // a setting really changed. The search box and the page's own controls are not settings.
        AddHandler(SelectingItemsControl.SelectionChangedEvent, (_, e) => { if (IsSetting(e.Source)) model.SaveSoon(); }, RoutingStrategies.Bubble);
        AddHandler(ToggleButton.IsCheckedChangedEvent, (_, e) => { if (IsSetting(e.Source)) model.SaveSoon(); }, RoutingStrategies.Bubble);
        AddHandler(LostFocusEvent, (_, e) => { if (IsSetting(e.Source)) model.SaveSoon(); }, RoutingStrategies.Bubble);
        AddHandler(NumericUpDown.ValueChangedEvent, (_, e) => { if (IsSetting(e.Source)) model.SaveSoon(); }, RoutingStrategies.Bubble);
    }

    private bool IsSetting(object? source) => source is Control control && !ReferenceEquals(control, _search) && !ReferenceEquals(control, _tabsToggle)
                                              && _content is not null && control.GetLogicalAncestors().Contains(_content);

    // ── Sections and their cards ─────────────────────────────────────────────

    private Dictionary<string, List<Control>> BuildSections(SettingsDialogViewModel model)
    {
        var vm = model.Shell;
        var settings = model.Settings;
        void Show(string line) => model.Status = line;
        var cards = SettingsSections.Order.ToDictionary(key => key, _ => new List<Control>());

        // Rows other lanes built: their values reach the saved settings through Host.
        var overlayHotkey = new ReShadeHotkeyEditor(settings.OverlayHotkey, "36,0,0,0");
        var screenshotHotkey = new ReShadeHotkeyEditor(settings.ScreenshotHotkey, "44,0,0,0");
        model.Host(new(
            current => { current.OverlayHotkey = overlayHotkey.Value; current.ScreenshotHotkey = screenshotHotkey.Value; },
            defaults => { overlayHotkey.SetValue(defaults.OverlayHotkey); screenshotHotkey.SetValue(defaults.ScreenshotHotkey); }));
        var optiScalerTemplates = new OptiScalerTemplateSettingsRows(settings, Path.Combine(model.Snapshot.ConfigRoot, "inis"), // w3/dllnames hook (#97)
            model.OpenFolder, Show);
        model.Host(new(current =>
        {
            current.OptiScalerGpuType = optiScalerTemplates.GpuType;
            current.OptiScalerDlssInputs = optiScalerTemplates.DlssInputs;
            current.OptiScalerDefaultVersion = optiScalerTemplates.DefaultVersion; // #270
            current.OptiScalerRemoveOldNightlyBuilds = optiScalerTemplates.RemoveOldNightlyBuilds;
        }, optiScalerTemplates.Reset));
        // w14/ui-logic rows
        var themeRows = new ThemeSettingsRows(vm.Theme, model.CopyText); // #301 colour theme (applied and saved as it changes; Read() keeps it)
        var fpsRow = new FpsLimitSettingsRow(settings); // #310 global FPS limit (saved on change)
        model.Host(new(current => current.GlobalFpsLimit = fpsRow.Value(settings.GlobalFpsLimit), defaults => fpsRow.Set(defaults.GlobalFpsLimit)));
        var updatePolicyRows = new UpdatePolicySettingsRows(settings); // #177 Follow newest DLSS / Streamline, #178 Update All includes
        model.Host(new(current =>
        {
            current.FollowNewestDlss = updatePolicyRows.FollowDlss;
            current.FollowNewestStreamline = updatePolicyRows.FollowStreamline;
            current.GlobalSkipReShadeUpdates = updatePolicyRows.Skips(ManagedComponentKind.ReShade);
            current.GlobalSkipRenoDxUpdates = updatePolicyRows.Skips(ManagedComponentKind.RenoDX);
            current.GlobalSkipReLimiterUpdates = updatePolicyRows.Skips(ManagedComponentKind.ReLimiter);
            current.GlobalSkipDisplayCommanderUpdates = updatePolicyRows.Skips(ManagedComponentKind.DisplayCommander);
            current.GlobalSkipOptiScalerUpdates = updatePolicyRows.Skips(ManagedComponentKind.OptiScaler);
            current.GlobalSkipReFrameworkUpdates = updatePolicyRows.Skips(ManagedComponentKind.REFramework);
            current.GlobalSkipDxvkUpdates = updatePolicyRows.Skips(ManagedComponentKind.DxvkHdr); // #325
            current.GlobalSkipLumaUpdates = updatePolicyRows.Skips(ManagedComponentKind.LumaFramework); // #325
        }, updatePolicyRows.Reset));
        var iniRows = new ReShadeIniSettingsRows(settings, vm.IniPresets, current => // #181: effect list, apply to all, INI templates
        {
            model.WriteReShadeFields(current);
            current.OverlayHotkey = overlayHotkey.Value;
            current.ScreenshotHotkey = screenshotHotkey.Value;
        }, model.OpenFolder, Show);
        model.Host(new(iniRows.WriteLook, iniRows.Reset));
        // #359: the global relimiter.ini is the rows' source (upstream SyncUlSettingsFromTemplate); the VRR caps follow the
        // displays' exact refresh rates.
        vm.IniPresets.SyncReLimiterFromTemplate(settings);
        var relimiterRows = new ReLimiterSettingsRows(settings, vm.IniPresets, Show, vm.DriverDisplays.ActiveRefreshRates); // #188
        relimiterRows.Changed += model.SaveSoon; // #359: keys, pacing and the driver FPS limit save at once, as upstream
        model.Host(new(relimiterRows.ReadInto, relimiterRows.Reset));
        var peakRows = new PeakBrightnessSettingsRows(settings, vm.IniPresets, Show); // #182
        model.Host(new(current =>
        {
            current.PeakNits = peakRows.Nits;
            current.PeakNitsEnabled = peakRows.Enabled;
            current.PeakNitsPresets = peakRows.Presets;
        }, peakRows.Reset));
        var optiScalerMenuKey = new OptiScalerMenuKeyRow(settings, vm.OptiScalerPresets, vm.Settings, Show); // #187
        model.Host(new(current => current.OptiScalerMenuKey = optiScalerMenuKey.Key, optiScalerMenuKey.Reset));
        var shaderSets = new ShaderSetsSettingsRows(vm, Show); // #179 global shader mode, set and add-ons (apply at once, not on Save)
        var gitcUplift = new GitcUpliftSettingsCard(settings, vm.GitcUplift, vm.Settings, Show); // #274 NR on/off key
        gitcUplift.AddHsfKeys(settings, vm.Settings.SaveHsfKeys, // #361 HSF keys
            keys => vm.Parity?.Hsf is { } hsf ? hsf.WriteKeysToAllAsync(vm, keys) : Task.FromResult(UiLocalizationService.Text("Hsf.PickKeyFirst")), Show);
        gitcUplift.KeyChanged += model.SaveSoon; // #297 (upstream): saved the moment the key is pressed
        model.Host(new(current => current.UpliftEnableKey = gitcUplift.Key, gitcUplift.Reset));
        // w14 lane rows: Settings rows (build the row, add it to its card below, Host its values)
        // w15/driver-displays (#372 #373): the display layout default and the background FPS limit (saved with Settings)
        var layoutRow = new DriverDisplaysSettingsCards.LayoutRow(vm, settings, Show, model.SaveSoon);
        var backgroundFps = new DriverDisplaysSettingsCards.BackgroundFpsRow(settings);
        backgroundFps.Changed += model.SaveSoon;
        model.Host(new(current =>
        {
            current.DisplayLayoutDefault = layoutRow.Value(settings.DisplayLayoutDefault);
            current.GlobalBackgroundFpsLimit = backgroundFps.Value;
        }, defaults =>
        {
            backgroundFps.Set(defaults.GlobalBackgroundFpsLimit);
            layoutRow.Set(defaults.DisplayLayoutDefault); // S5: Reset settings puts Don't change back, so a later save keeps it
        }));

        // #330: every card in upstream 2.9.6.10's place (SettingsHandler.Navigation OnSettingsPageOpened, MainWindow.xaml); the
        // Linux-only cards where a Windows user looks for the nearest upstream one (UPSTREAM.md, lane settings-ui).
        // ── General ── (upstream: Updates; Windows and Admin Mode; Language and appearance)
        var parity = vm.Parity;
        // #298 (upstream SettingsHandler.UpdateCountdown): "Next check in" and "Last checked", ticking once a second while
        // Settings is open.
        var nextCheck = new TextBlock { Name = "SettingsNextCheck", FontFamily = new FontFamily("monospace") };
        var lastCheck = new TextBlock { Name = "SettingsLastCheck" };
        void Tick()
        {
            var now = vm.StatusBar.Now;
            nextCheck.Text = StatusBarText.Countdown(vm.StatusBar.NextCheck, now);
            lastCheck.Text = StatusBarText.LastChecked(vm.StatusBar.LastCheck, now);
        }
        Tick();
        var countdown = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        countdown.Tick += (_, _) => Tick();
        nextCheck.AttachedToVisualTree += (_, _) => countdown.Start();
        nextCheck.DetachedFromVisualTree += (_, _) => countdown.Stop();
        // Upstream 2.9.6.4: DLSS / Streamline automatic updates left this card for DLSS / Streamline › Updates and options.
        cards[SettingsSections.General].Add(SettingsLayout.Card(T("Set.CardUpdates"), null, null,
            [
                SettingsLayout.Row(T("Set.NextCheckIn"), nextCheck, tip: T("Set.CheckCadenceTip")),
                SettingsLayout.Row(T("Set.LastChecked"), lastCheck, tip: T("Set.CheckCadenceTip")),
                parity is null ? null : SettingsLayout.Block(ParitySettingsTab.AppUpdateSection(parity.AppUpdate)),
            ],
            [
                updatePolicyRows.InclusionControl,
                SettingsLayout.SubHeading(T("Set.AutomaticUpdates")),
                SettingsLayout.Row(T("Set.AutoComponents"), SettingsLayout.OnOff(() => model.AutoUpdateComponents, v => model.AutoUpdateComponents = v, model,
                    nameof(model.AutoUpdateComponents), "AutoUpdateComponents"), T("Set.AutoComponentsHelp"), T("Win.DisabledByDefaultWhenEnabledRHI")),
                // #325 (upstream 2.9.6.7 SettingsHandler.DeferUpdates): Defer while gaming, after the components row.
                SettingsLayout.Row(Localization.Language.L("Defer while gaming"), SettingsLayout.OnOff(() => model.DeferUpdatesWhileGaming,
                        v => model.DeferUpdatesWhileGaming = v, model, nameof(model.DeferUpdatesWhileGaming), "DeferUpdatesWhileGaming"),
                    Localization.Language.L("Pause background update checks while a game launched through RHI is running, and run them once it closes."),
                    Localization.Language.L("When On, RHI pauses all background update checks while a game launched through RHI is running and runs them once it closes.")),
                // Upstream MainWindow.xaml (Updates card, under Components): where the DLSS / Streamline updates went, then RHI's own.
                SettingsLayout.Help(T("Set.DlssUpdatesWhere")),
                SettingsLayout.Help(T("Set.OwnUpdatesNote")),
            ]));
        var closeToTray = SettingsLayout.OnOff(() => model.CloseToTray, v => model.CloseToTray = v, model, nameof(model.CloseToTray), "CloseToTray");
        void SyncTray()
        {
            closeToTray.IsEnabled = model.CloseToTrayEnabled;
            SettingsLayout.Tip(closeToTray, model.CloseToTrayEnabled ? T("Set.CloseToTrayTip") : T("Set.CloseToTrayGreyed")); // #302: greyed says why
        }
        ToolTip.SetShowOnDisabled(closeToTray, true);
        model.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(model.CloseToTrayEnabled)) SyncTray(); };
        SyncTray();
        // w14/layouts-a (#306, upstream 2.9.0–2.9.3): Interface size, Top bar size and Game list size, 50–200% in 5% steps, applied
        // and saved as they change (the window's Ctrl + mouse wheel and edge drags set them too). w14 final review m6: each row
        // follows its value (Ctrl + mouse wheel, edge drags, Reset settings), a refused save puts the dropdown back, and the
        // refusal shows here.
        ComboBox SizeChoice(string name, string property, Func<int> get, Func<int, string?> set)
        {
            var labels = InterfaceSize.Options.Select(InterfaceSize.Label).ToList();
            return SettingsLayout.Choice(labels, () => InterfaceSize.Label(InterfaceSize.Nearest(get())), label =>
            {
                if (set(InterfaceSize.Options[labels.IndexOf(label)]) is { } refused) Show(refused);
            }, vm, property, name);
        }
        void Saved(string? refused) { if (refused is not null) Show(refused); }
        cards[SettingsSections.General].Add(SettingsLayout.Card(T("Set.CardWindows"), null, null,
            [
                SettingsLayout.Row(T("Set.TrayIcon"), SettingsLayout.OnOff(() => model.TrayIconEnabled, v => { model.TrayIconEnabled = v; model.TrayIconClicked(); },
                    model, nameof(model.TrayIconEnabled), "TrayIcon"), T("Win.TraySupportDependsDesktopEnvironmentKDE"), T("Win.EnableSystemTrayIconStatusNotifierItemAppIndicat")),
                SettingsLayout.Row(T("Set.CloseToTray"), closeToTray, tip: T("Set.CloseToTrayTip")),
            ],
            [
                // w14/layouts-a (#303): the View mode row (Compact view) left: the top bar's layout switch replaced it, as upstream.
                SettingsLayout.Row(T("Set.MotdAtStart"), SettingsLayout.OnOff(() => model.ShowMotdOnStartup, v => model.ShowMotdOnStartup = v, model,
                    nameof(model.ShowMotdOnStartup), "ShowMotd"), tip: T("Win.ShowEachNewMOTDOnceAt")),
                // w14/layouts-b (#308, upstream 2.9.0 Settings › General › Windows): Controller support, saved at once.
                SettingsLayout.Row(T("Pad.Setting"), SettingsLayout.OnOff(() => vm.SpotlightSettings.ControllerSupport,
                    v => Saved(vm.SetControllerSupport(v)), vm, nameof(vm.SpotlightSettings), "ControllerSupport"), T("Pad.SettingHelp"), T("Pad.SettingTip")),
                // #329 (upstream 2.9.6.6 SettingsHandler.ControlPipe: the row under Controller support): RHI.Cli (scripts and agents),
                // saved and applied at once. S6: when it is on but RHI can't listen (no private runtime folder), the row says why, and
                // so does the status line the moment it is turned on.
                SettingsLayout.Row(T("Cli.Setting"), SettingsLayout.OnOff(() => vm.ControlSocketEnabled,
                    v => { Saved(vm.SetControlSocketEnabled(v)); if (v && vm.ControlSocketProblem is { } problem) Show(UiLocalizationService.Present(problem)); },
                    vm, nameof(vm.ControlSocketEnabled), "ControlSocket"),
                    // #329: why RHI isn't listening, in the UI language (its phrases are platform| entries; the path stays as it is)
                    vm.ControlSocketProblem is { } notListening ? T("Cli.SettingHelp") + " " + UiLocalizationService.Present(notListening) : T("Cli.SettingHelp"),
                    T("Cli.SettingTip")),
            ]));
        // #301/#328 (upstream 2.9.6.4 SettingsHandler.Theme + .Language): Language and appearance — the Language row and the colour
        // theme on the left, the interface, top bar and game list sizes on the right.
        cards[SettingsSections.General].Add(SettingsLayout.Card(T("Lang.Title"), T("Lang.CardDesc"), null,
            [LanguageRows(model), SettingsLayout.Block(themeRows.Control)],
            [
                SettingsLayout.Row(T("Size.Interface"), SizeChoice("UiScale", nameof(vm.UiScale), () => vm.UiScale, vm.SetUiScale), tip: T("Size.InterfaceTip")),
                SettingsLayout.Row(T("Size.TopBar"), SizeChoice("TopBarScale", nameof(vm.TopBarScale), () => vm.TopBarScale, vm.SetTopBarScale), tip: T("Size.TopBarTip")),
                SettingsLayout.Row(T("Size.GameList"), SizeChoice("GameListScale", nameof(vm.GameListScale), () => vm.GameListScale, vm.SetGameListScale), tip: T("Size.GameListTip")),
                SettingsLayout.Block(SectionSizesHelp(vm)), // #332 (upstream 2.9.6.10 AddSectionSizesHelp): Ctrl + wheel's help, Reset all sizes
            ]));

        // ── Accounts & Data ── (upstream: Accounts and mod data — GitHub token | Nexus Mods; Artwork)
        if (parity is not null)
            cards[SettingsSections.Accounts].Add(SettingsLayout.Card(T("Set.CardAccounts"), null, null,
                [SettingsLayout.Block(ParitySettingsTab.GitHubTokenSection(parity.GitHubToken))],
                [SettingsLayout.Block(ParitySettingsTab.NexusSection(parity.NexusAccount))]));
        // w14/layouts-b (#305, upstream 2.9.5): the SteamGridDB API key, in upstream 2.9.6's Artwork card. w15/spotlight (#340,
        // upstream 2.9.6): Sources on the left (the Steam library's art, SteamGridDB filling in what Steam lacks), saved at once.
        if (vm.SteamGridDbKey is { } sgdbKey)
            cards[SettingsSections.Accounts].Add(SettingsLayout.Card(T("Artwork"), T("Art.CardShort"), T("Art.CardMore"),
                [
                    SettingsLayout.Row(T("Art.UseLibrary"), SettingsLayout.OnOff(() => vm.SpotlightSettings.UseSteamLibraryArt, v => Saved(vm.SetUseSteamLibraryArt(v)),
                        vm, nameof(vm.SpotlightSettings), "UseSteamLibraryArt"), tip: T("Art.UseLibraryTip")),
                    SettingsLayout.Row(T("Art.AutoSgdb"), SettingsLayout.OnOff(() => vm.SpotlightSettings.AutoSteamGridDbArt, v => Saved(vm.SetAutoSteamGridDbArt(v)),
                        vm, nameof(vm.SpotlightSettings), "AutoSteamGridDbArt"), tip: T("Art.AutoSgdbTip")),
                ],
                [SettingsLayout.Block(SteamGridDbKeySection.Create(sgdbKey))]));

        // ── ReShade, RenoDX & Luma ── (upstream: Keys, screenshots and brightness; Shaders and addons; Luma once Luma's builds are out)
        var screenshotFolder = SettingsLayout.Text(() => model.ScreenshotPath, v => model.ScreenshotPath = v, model, nameof(model.ScreenshotPath),
            T("Win.OptionalScreenshotFolder"), "ScreenshotPath", minWidth: 200);
        var browseScreenshots = SettingsLayout.Button(T("Win.Browse"), T("Set.ScreenshotBrowseTip"));
        browseScreenshots.Command = model.BrowseScreenshotsCommand;
        var applyToGame = SettingsLayout.Button(T("Set.ApplyToSelectedGame"), T("Set.ApplyToSelectedGameTip"), "ApplyReShadeDefaultsToGame");
        applyToGame.Command = model.ApplyToGameCommand;
        applyToGame.IsEnabled = model.CanApplyToGame;
        if (!model.CanApplyToGame)
        {
            ToolTip.SetShowOnDisabled(applyToGame, true);
            SettingsLayout.Tip(applyToGame, T("Set.ApplyToSelectedGameGreyed")); // #302
        }
        cards[SettingsSections.ReShade].Add(SettingsLayout.Card(T("Set.CardKeys"), null, null,
            [
                SettingsLayout.SubHeading(T("Set.KeysAndScreenshots"), T("Set.KeysAndScreenshotsTip")),
                SettingsLayout.Row(T("Set.OverlayKey"), overlayHotkey.Control, T("Win.DefaultHomeRHIStoresHotkeyFormat"), T("Set.OverlayKeyTip")),
                SettingsLayout.Row(T("Set.ScreenshotKey"), screenshotHotkey.Control, T("Win.DefaultPrintScreenRHIStoresHotkey"), T("Set.ScreenshotKeyTip")),
                SettingsLayout.Row(T("Win.ScreenshotFolder"), SettingsLayout.Buttons(screenshotFolder, browseScreenshots), T("Win.EmptyKeepsSavePathAlreadyConfigured"), T("Set.ScreenshotFolderTip")),
                SettingsLayout.Row(T("Set.FolderPerGame"), SettingsLayout.OnOff(() => model.PerGameScreenshots, v => model.PerGameScreenshots = v, model,
                    nameof(model.PerGameScreenshots), "PerGameScreenshots"), tip: T("Win.CreateScreenshotSubfolderEachGame")),
            ],
            [iniRows.KeysControl, SettingsLayout.Block(applyToGame), peakRows.Control]));
        var watchFolder = SettingsLayout.Text(() => model.AddonWatchFolder, v => model.AddonWatchFolder = v, model, nameof(model.AddonWatchFolder),
            T("Win.OptionalWatchedFolderDefaultDownloads"), "AddonWatchFolder", minWidth: 200);
        var browseWatch = SettingsLayout.Button(T("Win.Browse"), T("Set.WatchBrowseTip"));
        browseWatch.Command = model.BrowseWatchFolderCommand;
        cards[SettingsSections.ReShade].Add(SettingsLayout.Card(T("Set.CardShaders"), null, null,
            [SettingsLayout.Block(shaderSets.Control)],
            [
                SettingsLayout.Row(T("Set.DownloadAllShaders"), SettingsLayout.OnOff(() => model.CacheAllShaders, v => model.CacheAllShaders = v, model,
                    nameof(model.CacheAllShaders), "CacheAllShaders"), T("Win.KeepsDownloadedShaderPacksRHIXDG"), T("Set.DownloadAllShadersTip")),
                SettingsLayout.Row(T("Set.WatchAddons"), SettingsLayout.OnOff(() => model.AddonWatcherEnabled, v => model.AddonWatcherEnabled = v, model,
                    nameof(model.AddonWatcherEnabled), "AddonWatcher"), tip: T("Win.WatchSelectedFolderDownloadedAddOns")),
                SettingsLayout.Row(T("Set.AddonWatchFolder"), SettingsLayout.Buttons(watchFolder, browseWatch), T("Win.NativeLinuxWatcherNeverDeletesSource"), T("Set.AddonWatchFolderTip")),
            ]));
        // Linux: the default ReShade channel and ReShade.ini search paths (upstream keeps the channel per game only), after
        // upstream's cards, where its Luma card goes once Luma's own builds are out.
        cards[SettingsSections.ReShade].Add(SettingsLayout.Card(T("Set.CardReShadeDefaults"), T("Win.NativeLinuxPersistenceRHICompatibleSettings"), null,
            [
                SettingsLayout.Row(T("Win.DefaultReShadeChannel"), SettingsLayout.Choice(model.ReShadeChannels, () => model.ReShadeChannel, v => model.ReShadeChannel = v, model,
                    nameof(model.ReShadeChannel), "ReShadeChannel"), tip: T("Set.DefaultChannelTip")),
            ],
            [
                SettingsLayout.Row(T("Set.ManageIni"), SettingsLayout.OnOff(() => model.ManageIni, v => model.ManageIni = v, model, nameof(model.ManageIni), "ManageIni"),
                    tip: T("Win.ManageReShadeIniSearchPaths")),
            ]));
        // #355 (upstream 2.9.6.4): the Luma card, last in ReShade, RenoDX & Luma, once a game has RHI's standalone Luma.
        if (vm.IniPresets.AnyStandaloneLuma())
        {
            var luma = new LumaSettingsCard(settings, vm.IniPresets.WriteLumaMenuKeyToAllAsync, Show);
            luma.Changed += model.SaveSoon;
            model.Host(new(current =>
            {
                current.LumaInstallsReShade = luma.InstallsReShade;
                current.LumaMenuKey = luma.Key;
            }, luma.Reset));
            cards[SettingsSections.ReShade].Add(luma.Control);
        }

        // ── Displays ── (upstream 2.9.6.4: Monitors first, then Colour, DLDSR and RTX Video.) w15/driver-displays (#371): Monitors
        // through KDE Plasma's kscreen-doctor; Colour, DLDSR and RTX Video are NVIDIA driver settings with no Linux equivalent.
        cards[SettingsSections.Display].Add(DriverDisplaysSettingsCards.Monitors(vm, Show));

        // ── Launch & presets ── (upstream 2.9.6.4: When a game starts; Display modes; Tune presets)
        cards[SettingsSections.Launch].Add(SettingsLayout.Card(T("Set.WhenAGameStarts"), T("Set.WhenAGameStartsHelp"), null,
            [
                SettingsLayout.Row(T("Set.HdrButton"), SettingsLayout.ShowHide(() => model.ShowHdrLaunchButton, v => model.ShowHdrLaunchButton = v, model,
                    nameof(model.ShowHdrLaunchButton), "ShowHdrLaunchButton"), tip: T("Set.HdrButtonTip")),
                SettingsLayout.Row(T("Set.ResButton"), SettingsLayout.ShowHide(() => model.ShowResLaunchButton, v => model.ShowResLaunchButton = v, model,
                    nameof(model.ShowResLaunchButton), "ShowResLaunchButton"), tip: T("Set.ResButtonTip")),
                // w15/driver-displays (#372, upstream 2.9.6.4): Display layout, with Save current layout
                SettingsLayout.Row(T("Dd.DisplayLayout"), layoutRow.Control, T("Dd.DisplayLayoutHelp"), T("Dd.LayoutDefaultTip")),
            ],
            [
                // w15/settings-ui-rest (#336, upstream 2.9.6.3 SettingsHandler.MinimiseForGame): the right column, "RHI's window".
                SettingsLayout.SubHeading(Language.L("RHI's window")),
                SettingsLayout.Row(Language.L("Minimise while a game runs"),
                    SettingsLayout.OnOff(() => model.MinimiseWhileGameRuns, v => model.MinimiseWhileGameRuns = v, model, nameof(model.MinimiseWhileGameRuns), "MinimiseWhileGameRuns"),
                    MinimiseForGame.CanMinimise(Environment.GetEnvironmentVariable) ? null : T("Win.MinimiseGamescope"),
                    Language.L("RHI minimises when you launch a game from it, and comes back as it was (normal or maximised) when the game closes.\nIf you bring RHI back or close it to the tray while the game runs, it's left as you put it.")),
            ]));
        // w14/display-modes (#311): Display modes, after When a game starts (upstream 2.9.6.4 moved it here from Display).
        cards[SettingsSections.Launch].Add(new DisplayModesSettingsCard(vm.DisplayModes, () => TopLevel.GetTopLevel(this) as Window).Control);
        // w15/tune (#347, upstream 2.9.6.4 SettingsHandler.TunePresets): Tune presets, after Display modes.
        cards[SettingsSections.Launch].Add(new TunePresetsSettingsCard(vm, () => TopLevel.GetTopLevel(this) as Window).Control);

        // ── DLSS / Streamline ── (upstream: Defaults; Updates and options)
        Control Version(string label, VersionChoice choice) => SettingsLayout.Row(label,
            SettingsLayout.Choice(choice.Items, () => choice.Selected, v => choice.Selected = v, choice, nameof(VersionChoice.Selected), minWidth: 200));
        Control Preset(PresetChoice choice)
        {
            var combo = new ComboBox { ItemsSource = choice.Items, SelectedItem = choice.Selected, MinWidth = 200, MaxDropDownHeight = 300 };
            combo.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<OptionItem>((item, _) => new TextBlock { Text = item?.Display });
            combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is OptionItem<uint?> item) choice.Selected = item; };
            choice.PropertyChanged += (_, _) => combo.SelectedItem = choice.Selected;
            return SettingsLayout.Row(choice.Label, combo, tip: choice.Tip);
        }
        cards[SettingsSections.Dlss].Add(SettingsLayout.Card(T("Set.CardDefaults"), T("Win.QuickApplyBatchApplyReplaceOnly"), null,
            [
                Version(T("Win.SuperResolutionNvngxDlssDll"), model.DefaultDlss),
                Version(T("Win.RayReconstructionNvngxDlssdDll"), model.DefaultDlssd),
                Version(T("Win.FrameGenerationNvngxDlssgDll"), model.DefaultDlssg),
                Version(T("Win.NeuralRenderingNvngxDlssnrDll"), model.DefaultDlssnr),
                Version("Streamline", model.DefaultStreamline),
            ],
            [
                SettingsLayout.SubHeading(T("Dp.DefaultPresets"), model.DefaultPresetsTip),
                Preset(model.DefaultSrPreset),
                Preset(model.DefaultRrPreset),
                Preset(model.DefaultFgPreset),
            ]));
        var batch = SettingsLayout.Primary(T("Set.BatchDeploy"), T("Ui.BatchDlssTip"), "SettingsBatchDeploy");
        batch.Click += (_, _) => model.OpenDlssBatch?.Invoke();
        batch.IsEnabled = model.OpenDlssBatch is not null && vm.CanOpenDlssBatch;
        ToolTip.SetShowOnDisabled(batch, true);
        if (!batch.IsEnabled) SettingsLayout.Tip(batch, T("Set.BatchDeployGreyed")); // #302
        // Upstream 2.9.6.4 Updates and options: the DLSS indicator and Dynamic multi frame generation on the left (NVIDIA driver
        // profile settings, not ported: UPSTREAM.md), Automatic updates then Batch deploy on the right; on Linux that right
        // column is the card.
        cards[SettingsSections.Dlss].Add(SettingsLayout.Card(T("Updates and options"), null, null,
            [SettingsLayout.SubHeading(T("Set.AutomaticUpdates")), updatePolicyRows.FollowControl,
             SettingsLayout.SubHeading(T("Set.CardBatch")), SettingsLayout.Help(T("Set.BatchDeployHelp")), SettingsLayout.Block(batch)]));

        // ── Driver Settings ── (upstream: Driver updates; Driver defaults; Profiles. Linux: per-game launch settings, see the note)
        // #310 (upstream 2.8.9 Driver Settings › FPS Limit): on Linux the global cap is a launch variable (DXVK_FRAME_RATE /
        // VKD3D_FRAME_RATE), as the card's note describes for the per-game NVIDIA settings.
        // w15/driver-displays (#374, upstream 2.9.6.4): Driver updates first; on Linux a notice, nothing is installed.
        cards[SettingsSections.Driver].Add(DriverDisplaysSettingsCards.DriverUpdates(vm, Show));
        var fpsWithCog = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
        fpsWithCog.Children.Add(fpsRow.Control);
        fpsWithCog.Children.Add(backgroundFps.Cog); // #373 (upstream 2.9.6.8): the ⚙ beside FPS Limit
        cards[SettingsSections.Driver].Add(SettingsLayout.Card(T("Set.CardDriverDefaults"), T("Set.DriverDefaultsShort"), T("Set.DriverDefaultsLinux"),
            [
                SettingsLayout.Row(T("Fps.Label"), fpsWithCog, T("Fps.GlobalNote"), T("Fps.GlobalTip")),
                SettingsLayout.Row(T("Dd.GSync"), DriverDisplaysSettingsCards.GSyncRow(vm, Show), T("Dd.GSyncNote")), // #373 (upstream 2.9.6.3)
            ]));

        // ── Components ── (upstream: ReLimiter and OptiScaler, with OptiScaler's Custom builds in its column; GITC Uplift and HSF keys)
        optiScalerTemplates.PlaceAfterDlssInputs(optiScalerMenuKey.Control);
        cards[SettingsSections.Components].Add(SettingsLayout.Card(T("Set.CardReLimiterOptiScaler"), null, null,
            [relimiterRows.Control],
            [
                optiScalerTemplates.Control,
                // #271 (applies at once). Upstream 2.9.6.4: under OptiScaler's defaults, headed Custom builds.
                SettingsLayout.CardHead(T("Custom builds"), T("Osc.Short"), T("Osc.Description"), asSubHeading: true),
                Untitled(new OptiScalerCustomBuildsSettingsRows(vm.OptiScalerCustomBuilds).Control),
            ]));
        cards[SettingsSections.Components].Add(gitcUplift.Control);

        // ── Overlay & Achievements ── (upstream 2.9.5: RHI overlay; Achievements.)
        // w15/overlay (#315, upstream SettingsHandler.Overlay): the RHI overlay card first, saved at once.
        var overlayCard = new RhiOverlaySettingsCard(settings, vm.Overlay, vm.OpenDesktopShortcutsAsync);
        overlayCard.Changed += model.SaveSoon;
        model.Host(new(overlayCard.WriteTo, overlayCard.Reset));
        cards[SettingsSections.Overlay].Add(overlayCard.Control);
        // w14/layouts-b (#307, upstream 2.9.2): Steam (off by default) and Show hidden, saved at once.
        cards[SettingsSections.Overlay].Add(SettingsLayout.Card(T("Ach.Section"), T("Ach.StoresHelp"), null,
            [
                SettingsLayout.Row("Steam", SettingsLayout.OnOff(() => vm.Achievements.SteamOn, v => Saved(vm.Achievements.SetSteamOn(v)),
                    vm, nameof(vm.SpotlightSettings), "SteamAchievements"), tip: T("Ach.SteamTip")),
                SettingsLayout.Row(T("Ach.ShowHidden"), SettingsLayout.OnOff(() => vm.Achievements.ShowHidden, v => Saved(vm.Achievements.SetShowHidden(v)),
                    vm, nameof(vm.SpotlightSettings), "AchievementsShowHidden"), tip: T("Ach.ShowHiddenTip")),
            ]));

        // ── Tools & Maintenance ── (upstream 2.9.6.10: Game library; Backup and restore; ZeroHook; Data location; Tools; Troubleshooting)
        // Upstream 2.9.5 Game library: Custom game folders | Removed games. Linux: the Xbox app folders sit with the custom folders.
        var xbox = Unwrap(XboxFoldersSettingsTab.Create(vm.Settings.XboxFolders, Show, model.PickFolder)); // w3/scan (#90)
        cards[SettingsSections.Tools].Add(SettingsLayout.Card(T("Game library"), null, null,
            [
                SettingsLayout.SubHeading(T("CustomFolders.Tab")),
                Unwrap(CustomGameFoldersSettingsTab.Create(vm, Show, model.PickFolder)), // #293
                xbox is null ? null : SettingsLayout.SubHeading(XboxFoldersPresenter.Label),
                xbox,
            ],
            [SettingsLayout.SubHeading(T("Removed.Tab")), Unwrap(RemovedGamesSettingsTab.Create(vm, Show))])); // #293 Removed games
        // #322 (upstream 2.9.5 SettingsHandler.Backup: after the Game library card): Backup and restore.
        cards[SettingsSections.Tools].Add(BackupSettingsCard.Create(vm.Backup, model.PickFolder, model.OpenFolder, Show));
        // #321 (upstream 2.9.6.6 SettingsHandler.DataLocation: after Backup and restore, else after the Game library card): Data
        // location, before Tools.
        cards[SettingsSections.Tools].Add(DataLocationSettingsCard.Create(vm.DataLocation, model.OpenFolder, Show));
        var paths = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"), ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 14, RowSpacing = 6 };
        void PathRow(int row, string label, string path)
        {
            var name = new TextBlock { Text = label, Classes = { "settingsHelp" } };
            var value = new SelectableTextBlock { Text = path, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
            Grid.SetRow(name, row);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            paths.Children.Add(name);
            paths.Children.Add(value);
        }
        PathRow(0, "settings.json", model.Snapshot.SettingsPath);
        PathRow(1, T("Win.Configuration"), model.Snapshot.ConfigRoot);
        PathRow(2, "Cache", model.Snapshot.CacheRoot);
        PathRow(3, T("Win.Data"), model.Snapshot.DataRoot);
        // w15/tune (#348, upstream 2.9.6.3 SettingsHandler.CustomDlls): Custom DLLs, after the folder buttons: opens the custom DLL folder.
        Button CustomDllsFolder()
        {
            var button = SettingsLayout.Button(T("Cdll.Title"), T("Cdll.SettingsTip"), "SettingsCustomDlls");
            button.Click += (_, _) => { if (model.OpenFolder(vm.CustomDlls.EnsureFolder()) is { } error) Show(error); };
            return button;
        }
        Button Folder(string text, string tip, System.Windows.Input.ICommand command)
        {
            var button = SettingsLayout.Button(text, tip);
            button.Command = command;
            return button;
        }
        cards[SettingsSections.Tools].Add(SettingsLayout.Card(T("Set.CardTools"), null, null,
            [SettingsLayout.SubHeading(T("Set.DeployToMany")), iniRows.Control],
            [
                SettingsLayout.SubHeading(T("Set.FoldersAndLogs"), T("Set.FoldersAndLogsTip")),
                SettingsLayout.Block(paths),
                SettingsLayout.Block(SettingsLayout.Buttons(
                    Folder(T("Win.OpenConfiguration"), T("Set.OpenConfigurationTip"), model.OpenConfigurationCommand),
                    Folder(T("Win.OpenCache"), T("Set.OpenCacheTip"), model.OpenCacheCommand),
                    Folder(T("Win.OpenData"), T("Set.OpenDataTip"), model.OpenDataCommand),
                    CustomDllsFolder())),
                Untitled(SupportSettingsTab.Create(vm.Support, Show, model.OpenFolder, model.CopyText).Content as Control), // #192 Copy logs, Open logs folder, Export game data
                SettingsLayout.Row(T("Win.VerboseLogging"), SettingsLayout.OnOff(() => model.VerboseLogging, v => model.VerboseLogging = v, model,
                    nameof(model.VerboseLogging), "VerboseLogging"), T("Win.PreferencePersistedComponentLogsRemainUnder")),
            ]));
        // Upstream 2.9.4 Troubleshooting: Full refresh first. (Its Purge staging files keeps shaders; RHI Linux has one cache,
        // and Clear cache deletes all of it, shaders included: see UPSTREAM.md.)
        var fullRefresh = SettingsLayout.Danger(T("Set.FullRefresh"), T("Set.FullRefreshTip"), "SettingsFullRefresh");
        fullRefresh.Click += async (_, _) =>
        {
            if (await SettingsLayout.ConfirmAsync(TopLevel.GetTopLevel(this) as Window, T("Set.FullRefresh"), T("Set.FullRefreshAsk"), T("Set.FullRefresh")))
                await model.FullRefreshCommand.ExecuteAsync(null);
        };
        var clearCache = SettingsLayout.Danger(T("Win.ClearCache"), T("Win.ClearCacheRemovesOnlyRHILinux"), "SettingsClearCache");
        clearCache.Click += async (_, _) =>
        {
            if (await SettingsLayout.ConfirmAsync(TopLevel.GetTopLevel(this) as Window, T("Win.ClearCache"), T("Set.ClearCacheAsk"), T("Win.ClearCache")))
                await model.ClearCacheCommand.ExecuteAsync(null);
        };
        model.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(model.CanClearCache)) clearCache.IsEnabled = model.CanClearCache; };
        var reset = SettingsLayout.Danger(T("Ui.ResetSettings"), T("Set.ResetSettingsTip"), "SettingsReset");
        reset.Click += async (_, _) =>
        {
            if (await SettingsLayout.ConfirmAsync(TopLevel.GetTopLevel(this) as Window, T("Ui.ResetSettings"), T("Set.ResetSettingsAsk"), T("Ui.ResetSettings")))
                model.ResetCommand.Execute(null);
        };
        cards[SettingsSections.Tools].Add(SettingsLayout.Card(T("Set.CardTroubleshooting"), T("Set.TroubleshootingDesc"), null,
            [SettingsLayout.Block(SettingsLayout.Buttons(fullRefresh, clearCache, reset)), SettingsLayout.Help(T("Win.ClearCacheRemovesOnlyRHILinux"))]));
        // w14 lane rows: Settings cards (add to cards[SettingsSections.<Key>])
        return cards;
    }

    /// <summary>A former Settings tab's content as card rows: the tab's own big heading is left out (the card has the title).</summary>
    private static Control? Unwrap(TabItem tab)
    {
        if (!tab.IsVisible) return null;
        var content = tab.Content as Control;
        tab.Content = null;
        return Untitled(content);
    }

    private static Control? Untitled(Control? content)
    {
        if (content is ScrollViewer scroll)
        {
            var inner = scroll.Content as Control;
            scroll.Content = null;
            content = inner;
        }
        if (content is StackPanel panel)
        {
            panel.Margin = default;
            if (panel.Children.Count > 0 && panel.Children[0] is TextBlock { FontSize: >= 15 } title) panel.Children.Remove(title);
            foreach (var text in panel.Children.OfType<TextBlock>()) text.Classes.Add("settingsHelp");
        }
        return content;
    }

    // ── The page: index, Find a setting, Tabs, sections ──────────────────────

    private void BuildPage(SettingsDialogViewModel model, Dictionary<string, List<Control>> cards)
    {
        _content = new StackPanel { Spacing = 28, Margin = new Thickness(28, 24, 24, 40), MaxWidth = ContentMaxWidth, HorizontalAlignment = HorizontalAlignment.Left };
        _results = new StackPanel { Spacing = 10, IsVisible = false, Name = "SettingsSearchResults" };
        _content.Children.Add(_results);
        _navList = new StackPanel { Spacing = 2, Margin = new Thickness(24, 24, 0, 24) };
        _tabStrip = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6, IsVisible = false };

        _search = new TextBox { PlaceholderText = T("Set.FindPlaceholder"), Name = "SettingsFind", MinHeight = 34 };
        SettingsLayout.Tip(_search, T("Set.FindTip"));
        _search.TextChanged += (_, _) => { _searchDebounce?.Stop(); _searchDebounce?.Start(); };
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { _searchDebounce?.Stop(); ApplySearch(); e.Handled = true; }
            else if (e.Key == Key.Escape && !string.IsNullOrEmpty(_search.Text)) { _search.Text = ""; e.Handled = true; }
        };
        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _searchDebounce.Tick += (_, _) => { _searchDebounce.Stop(); ApplySearch(); };
        _tabsToggle = new ToggleButton { Content = T("Set.Tabs"), IsChecked = model.Tabbed, Name = "SettingsTabsToggle", Padding = new Thickness(10, 6) };
        SettingsLayout.Tip(_tabsToggle, T("Set.TabsTip"));
        _tabsToggle.IsCheckedChanged += (_, _) =>
        {
            model.Tabbed = _tabsToggle.IsChecked == true;
            UpdateLayoutMode(Bounds.Width);
            ShowSection(_current ?? model.LastSection, scroll: true);
        };
        var searchRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        searchRow.Children.Add(_search);
        Grid.SetColumn(_tabsToggle, 1);
        searchRow.Children.Add(_tabsToggle);
        _searchPanel = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 0, 10) };
        _searchPanel.Children.Add(new TextBlock { Text = T("Set.FindLabel"), FontSize = 11, Margin = new Thickness(4, 0), Classes = { "settingsHelp" } });
        _searchPanel.Children.Add(searchRow);
        _navList.Children.Add(_searchPanel);

        // #330: Displays (upstream's cards are Windows display settings) is left out of the page and the index while it has no
        // card, and comes back by itself once a card is added to it.
        foreach (var key in SettingsSections.Order.Where(k => cards[k].Count > 0 || !SettingsSections.HiddenWhileEmpty.Contains(k)))
        {
            var panel = new StackPanel { Spacing = 12, Name = "SettingsSection" + key, Tag = "Section:" + key };
            panel.Children.Add(SettingsLayout.SectionHeader(SettingsSections.Title(key), SettingsSections.Description(key)));
            foreach (var card in cards[key]) panel.Children.Add(card);
            _content.Children.Add(panel);
            var nav = new Button { Content = SettingsSections.Title(key), Classes = { "settingsNav" }, HorizontalAlignment = HorizontalAlignment.Stretch, Name = "SettingsNav" + key };
            nav.Click += (_, _) => { ClearSearch(); ShowSection(key, scroll: true); };
            _navList.Children.Add(nav);
            var tab = new Button { Content = SettingsSections.Title(key), Classes = { "settingsNav" }, Name = "SettingsTab" + key };
            tab.Click += (_, _) => { ClearSearch(); ShowSection(key, scroll: true); };
            _tabStrip.Children.Add(tab);
            _sections.Add(new(key, panel, nav, tab));
        }

        _scroll = new ScrollViewer { Content = _content, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Name = "SettingsScroll" };
        _scroll.ScrollChanged += (_, _) => UpdateHighlight();
        _nav = new Border
        {
            Width = NavWidth,
            HorizontalAlignment = HorizontalAlignment.Right,
            Classes = { "settingsNavColumn" },
            Child = new ScrollViewer { Content = _navList, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }
        };
        _topStack = new StackPanel { Spacing = 12 };
        _topStack.Children.Add(_tabStrip);
        _topHost = new Border { Padding = new Thickness(24, 16, 24, 0), MaxWidth = ContentMaxWidth, IsVisible = false, Child = _topStack, HorizontalAlignment = HorizontalAlignment.Left };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        _navColumn = new ColumnDefinition(NavWidth, GridUnitType.Pixel);
        root.ColumnDefinitions.Add(_navColumn);
        root.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        Grid.SetRowSpan(_nav, 2);
        Grid.SetColumn(_topHost, 1);
        Grid.SetColumn(_scroll, 1);
        Grid.SetRow(_scroll, 1);
        root.Children.Add(_nav);
        root.Children.Add(_topHost);
        root.Children.Add(_scroll);
        root.SizeChanged += (_, e) => UpdateLayoutMode(e.NewSize.Width);
        if (this.FindControl<Panel>("PageHost") is { } host) host.Children.Add(root);

        _current = Shown(model.LastSection);
        SetHighlight(_current);
        // Reopens where it was left (upstream SettingsLastSection): once laid out, the last section is scrolled to.
        AttachedToVisualTree += (_, _) => RestoreWhenLaidOut(0);
    }

    /// <summary>The section if the page shows it, else General (a saved section with no card on Linux).</summary>
    private string Shown(string key) => _sections.Any(s => s.Key == key) ? key : SettingsSections.General;

    /// <summary>The sections the page shows, in order (tests).</summary>
    internal IReadOnlyList<string> ShownSections => _sections.Select(s => s.Key).ToList();

    private void RestoreWhenLaidOut(int attempt)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_scroll is null || _model is null) return;
            if (_scroll.Extent.Height <= 0 || _scroll.Viewport.Height <= 0)
            {
                if (attempt < 20) RestoreWhenLaidOut(attempt + 1);
                return;
            }
            ShowSection(_model.LastSection, scroll: true);
        }, DispatcherPriority.Background);
    }

    /// <summary>Search on top and no index on a narrow window (or with Tabs, where the tab strip replaces the index).</summary>
    private void UpdateLayoutMode(double width)
    {
        if (_nav is null || _navColumn is null || _topHost is null || _searchPanel is null || _navList is null || _topStack is null || _content is null
            || _tabStrip is null || width <= 0) return;
        var tabbed = _model?.Tabbed == true;
        var top = width < NavWidth + MinContentWidth || tabbed;
        if (!top)
        {
            var spare = Math.Max(0, width - NavWidth - ContentMaxWidth - 52);
            _navColumn.Width = new GridLength(NavWidth + Math.Floor(spare / 2)); // the index and the cards sit together, centred
        }
        _tabStrip.IsVisible = tabbed;
        foreach (var section in _sections) section.Panel.IsVisible = (!tabbed || section.Key == _current) && !(_results?.IsVisible ?? false);
        if (top == _topLayout) return;
        _topLayout = top;
        if (_searchPanel.Parent is Panel parent) parent.Children.Remove(_searchPanel);
        if (top)
        {
            _searchPanel.Margin = default;
            _topStack.Children.Insert(0, _searchPanel);
            _topHost.IsVisible = true;
            _nav.IsVisible = false;
            _navColumn.Width = new GridLength(0);
        }
        else
        {
            _searchPanel.Margin = new Thickness(0, 0, 0, 10);
            _navList.Children.Insert(0, _searchPanel);
            _topHost.IsVisible = false;
            _nav.IsVisible = true;
        }
    }

    /// <summary>Goes to a section: with Tabs, shows only that one; otherwise scrolls it to the top.</summary>
    private void ShowSection(string key, bool scroll)
    {
        if (_scroll is null || _content is null) return;
        _current = Shown(SettingsSections.Restore(key));
        _sectionHistory.Record(_current, DateTime.UtcNow); // #333: a jump to a section is a step (a step back is already the current one)
        var tabbed = _model?.Tabbed == true;
        foreach (var section in _sections) section.Panel.IsVisible = !tabbed || section.Key == _current;
        SetHighlight(_current);
        if (!scroll) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_sections.FirstOrDefault(s => s.Key == _current) is not { } target) return;
            var top = tabbed ? 0 : target.Panel.TranslatePoint(default, _content)?.Y ?? 0;
            var offset = Math.Clamp(top, 0, Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height));
            _pinnedKey = _current;
            _pinnedOffset = offset;
            _scroll.Offset = new Vector(0, offset);
        }, DispatcherPriority.Background);
    }

    private void UpdateHighlight()
    {
        if (_scroll is null || _content is null || _results?.IsVisible == true) return;
        if (_model?.Tabbed == true) { SetHighlight(_current); return; }
        var tops = _sections.Where(s => s.Panel.IsVisible)
            .Select(s => (s.Key, Top: s.Panel.TranslatePoint(default, _content)?.Y ?? 0)).ToList();
        var key = SettingsScrollSpy.Highlight(tops, _scroll.Offset.Y, _scroll.Viewport.Height, _scroll.Extent.Height, _pinnedKey, _pinnedOffset);
        if (key is null) return;
        if (_pinnedKey is not null && key != _pinnedKey) _pinnedKey = null;
        _current = key;
        SetHighlight(key);
    }

    private void SetHighlight(string? key)
    {
        foreach (var section in _sections)
        {
            section.NavButton.Classes.Set("active", section.Key == key);
            section.TabButton.Classes.Set("active", section.Key == key);
        }
        if (key is not null && _model is not null) _model.LastSection = key; // remembered on close
    }

    // ── The controller (w14 controller fixes; upstream 2.9.4 SettingsHandler.Navigation PadStartButton / PadJumpSection) ──

    /// <summary>
    /// Where the controller starts in Settings: the shown section's button in the index (with Tabs, its tab); on a narrow
    /// window without the index, the section's first control.
    /// </summary>
    internal Control? PadStart()
    {
        var section = _sections.FirstOrDefault(s => s.Key == _current && s.Panel.IsVisible) ?? _sections.FirstOrDefault(s => s.Panel.IsVisible);
        if (section is null) return null;
        if (_model?.Tabbed == true && section.TabButton.IsEffectivelyVisible) return section.TabButton;
        if (section.NavButton.IsEffectivelyVisible) return section.NavButton;
        return PadControls.First(section.Panel, this);
    }

    /// <summary>Controller LB / RB: the previous / next section (stopping at the ends); its panel, to focus its first setting.</summary>
    internal Control? PadJumpSection(int step)
    {
        var tabbed = _model?.Tabbed == true;
        var keys = _sections.Where(s => tabbed || s.Panel.IsVisible || _results?.IsVisible == true).Select(s => s.Key).ToList();
        if (PadRouter.StepSection(keys, _current, step) is not { } key) return null;
        ClearSearch();
        ShowSection(key, scroll: true);
        return _sections.FirstOrDefault(s => s.Key == key)?.Panel;
    }

    /// <summary>The section list on the left (null while it is hidden: a narrow window, or Tabs).</summary>
    internal Visual? PadNav => _nav is { IsEffectivelyVisible: true } nav ? nav : null;

    /// <summary>The shown section's first setting (the D-pad's Right from the section list).</summary>
    internal Control? PadSectionFirst()
        => _sections.FirstOrDefault(s => s.Key == _current && s.Panel.IsVisible) is { } section ? PadControls.First(section.Panel, this) : null;

    /// <summary>The settings' scroll area (the right stick).</summary>
    internal ScrollViewer? PadScroller => _scroll;

    // ── Find a setting ───────────────────────────────────────────────────────

    private void ClearSearch()
    {
        if (_search is not null && !string.IsNullOrEmpty(_search.Text)) _search.Text = "";
        _searchDebounce?.Stop();
        if (_results?.IsVisible == true) ApplySearch();
    }

    private void ApplySearch()
    {
        if (_results is null || _search is null) return;
        var query = _search.Text?.Trim() ?? "";
        _results.Children.Clear();
        if (query.Length == 0)
        {
            _results.IsVisible = false;
            UpdateLayoutMode(Bounds.Width);
            ShowSection(_current ?? SettingsSections.General, scroll: true);
            return;
        }
        var matches = SettingsSearch.Match(Index(), query);
        _results.IsVisible = true;
        foreach (var section in _sections) section.Panel.IsVisible = false;
        _results.Children.Add(new TextBlock { Text = T("Set.FindResults"), FontSize = 18, FontWeight = FontWeight.Bold });
        _results.Children.Add(new TextBlock { Text = SettingsSearch.CountText(matches.Count, query), TextWrapping = TextWrapping.Wrap, Classes = { "settingsHelp" } });
        foreach (var match in matches.Take(SettingsSearch.MaxResults))
        {
            var body = new StackPanel { Spacing = 2 };
            body.Children.Add(new TextBlock { Text = match.Display, TextWrapping = TextWrapping.Wrap });
            body.Children.Add(new TextBlock { Text = match.Entry.Context, FontSize = 11, TextWrapping = TextWrapping.Wrap, Classes = { "settingsResultContext" } });
            var row = new Button { Content = body, Classes = { "settingsResult" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
            row.Click += (_, _) => GoTo(match.Entry);
            _results.Children.Add(row);
        }
        _scroll?.ScrollToHome();
    }

    /// <summary>Leaves the results, shows the setting's section, centres the setting and outlines it and its card.</summary>
    private void GoTo(SettingsSearchEntry entry)
    {
        if (_scroll is null || _content is null || _search is null) return;
        _search.Text = "";
        _searchDebounce?.Stop();
        if (_results is not null) { _results.Children.Clear(); _results.IsVisible = false; }
        ShowSection(entry.SectionKey, scroll: false);
        UpdateLayoutMode(Bounds.Width);
        var target = entry.Target as Control;
        var row = target is null ? null : FindRow(target, entry.Card as Control);
        Dispatcher.UIThread.Post(() =>
        {
            var anchor = row ?? target ?? entry.Card as Control;
            if (anchor?.TranslatePoint(default, _content) is not { } point) return;
            var offset = SettingsScrollSpy.CentreOffset(point.Y, anchor.Bounds.Height, _scroll.Viewport.Height, _scroll.Extent.Height);
            _pinnedKey = entry.SectionKey;
            _pinnedOffset = offset;
            _scroll.Offset = new Vector(0, offset);
            Flash(entry.Card as Control, row ?? target);
        }, DispatcherPriority.Background);
    }

    /// <summary>The setting's row (a settings row border), or the control itself when it is not in one.</summary>
    private static Control? FindRow(Control target, Control? card)
    {
        for (Control? node = target; node is not null && !ReferenceEquals(node, card); node = node.Parent as Control)
            if (node is Border border && border.Classes.Contains("settingsRow")) return border;
        return target;
    }

    private void Flash(Control? card, Control? row)
    {
        EndFlash();
        foreach (var (visual, thickness, pad) in new (Control? Visual, double Thickness, double Pad)[] { (card, 1.5, 0), (row, 1.5, 4) })
        {
            if (visual is null || ReferenceEquals(visual, card) && ReferenceEquals(row, card) && pad > 0) continue;
            var adorner = new Border
            {
                BorderThickness = new Thickness(thickness),
                CornerRadius = new CornerRadius(8),
                Margin = new Thickness(-pad),
                IsHitTestVisible = false,
                Name = "SettingsFindOutline"
            };
            Theming.ThemeResources.Bind(adorner, Border.BorderBrushProperty, "RhiAccentBrush"); // #301: follows the colour theme
            AdornerLayer.SetAdorner(visual, adorner);
            _flashes.Add((visual, adorner));
        }
        _flashTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _flashTimer.Tick -= FlashEnded;
        _flashTimer.Tick += FlashEnded;
        _flashTimer.Start();
    }

    private void FlashEnded(object? sender, EventArgs e) => EndFlash();

    private void EndFlash()
    {
        _flashTimer?.Stop();
        foreach (var (visual, _) in _flashes) AdornerLayer.SetAdorner(visual, null);
        _flashes.Clear();
    }

    /// <summary>Find a setting's results for <paramref name="query"/> over the page as built (tests).</summary>
    internal IReadOnlyList<SettingsSearchResult> Find(string query) => SettingsSearch.Match(Index(), query);

    /// <summary>
    /// Everything Find a setting searches, in page order: card titles, headings, setting names (with their help line and
    /// tooltip), button and check box texts with their tooltips. Built on each search, so rows that fill in later (folder
    /// lists, accounts) are found too.
    /// </summary>
    private List<SettingsSearchEntry> Index()
    {
        var entries = new List<SettingsSearchEntry>();
        foreach (var section in _sections)
        {
            var title = SettingsSections.Title(section.Key);
            Border? card = null;
            string? cardTitle = null, subHeading = null;
            var headIndex = -1; // the entry of the card title or heading a More link belongs to
            // Where a setting is, as upstream's results show it: "Section › Card › Sub-heading".
            string Context() => string.Join(" › ", new[] { title, cardTitle, subHeading }.Where(t => !string.IsNullOrWhiteSpace(t)));
            void Walk(ILogical node)
            {
                if (node is Control { IsVisible: false }) return;
                switch (node)
                {
                    case Border border when border.Classes.Contains("settingsCard"):
                        card = border;
                        cardTitle = subHeading = null;
                        headIndex = -1;
                        break;
                    case Button { Classes: var classes } more when classes.Contains("settingsMore"):
                        // #330: a folded explanation is searched as its card's (or heading's) description, as upstream's
                        // More link holds it in its tooltip while it is folded.
                        if (headIndex >= 0 && ToolTip.GetTip(more) is string folded)
                            entries[headIndex] = entries[headIndex] with
                            {
                                Tooltip = string.Join("\n", new[] { entries[headIndex].Tooltip, folded }.Where(t => !string.IsNullOrWhiteSpace(t)))
                            };
                        return;
                    case TextBlock text when !string.IsNullOrWhiteSpace(text.Text):
                        if (text.Classes.Contains("settingsHelp"))
                        {
                            // A help line explains the setting before it: it is searched as that setting's description.
                            if (entries.Count > 0 && entries[^1].SectionKey == section.Key)
                                entries[^1] = entries[^1] with { Tooltip = string.Join("\n", new[] { entries[^1].Tooltip, text.Text }.Where(t => !string.IsNullOrWhiteSpace(t))) };
                            return;
                        }
                        if (text.Classes.Contains("settingsCardTitle"))
                        {
                            entries.Add(new(text.Text!, ToolTip.GetTip(text) as string, section.Key, title, text, card));
                            headIndex = entries.Count - 1;
                            cardTitle = text.Text;
                            return;
                        }
                        if (text.Classes.Contains("settingsHead"))
                        {
                            subHeading = null;
                            entries.Add(new(text.Text!, ToolTip.GetTip(text) as string, section.Key, Context(), text, card));
                            headIndex = entries.Count - 1;
                            subHeading = text.Text;
                            return;
                        }
                        entries.Add(new(text.Text!, ToolTip.GetTip(text) as string, section.Key, Context(), text, card));
                        return;
                    case ContentControl { Content: string label } control when control is Button or CheckBox or ToggleButton:
                        entries.Add(new(label, ToolTip.GetTip(control) as string, section.Key, Context(), control, card));
                        return;
                    case ItemsControl:
                        return; // never the items of a list or dropdown
                }
                foreach (var child in node.LogicalChildren) Walk(child);
            }
            foreach (var child in section.Panel.Children.Skip(1)) Walk(child); // [0] = the section's heading
        }
        return entries;
    }
}
