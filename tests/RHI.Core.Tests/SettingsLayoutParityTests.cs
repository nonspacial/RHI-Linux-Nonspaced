using Avalonia.Controls;
using Avalonia.LogicalTree;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// w14/ui-settings (#296, #312): upstream 2.9.4's Settings page — eight sections in its order, Find a setting, the section
/// index, reopening on the last section, Tabs, save on change — and the Show / Hide choice for the HDR and Resolution rows.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class SettingsLayoutParityTests
{
    [Fact]
    public void Sections_AreUpstreamsEight_InUpstreamsOrder_WithUpstreamsTitles()
    {
        UiLocalizationService.Apply("en-US");
        // Upstream 2.9.6.10 MainWindow.xaml: Tag="Section:<Key>" in this order, with the C#-built Launch (after Display) and
        // RhiOverlay (before Tools), and the headings each section shows (#330; SettingsUi29610Tests has the cards).
        Assert.Equal(["General", "Accounts", "ReShade", "Display", "Launch", "Dlss", "Driver", "Components", "RhiOverlay", "Tools"], SettingsSections.Order);
        Assert.Equal(["General", "Accounts & Data", "ReShade, RenoDX & Luma", "Displays", "Launch & presets", "DLSS / Streamline", "Driver Settings", "Components",
                "Overlay & Achievements", "Tools & Maintenance"],
            SettingsSections.Order.Select(SettingsSections.Title));
        foreach (var key in SettingsSections.Order)
        {
            Assert.DoesNotContain("Set.", SettingsSections.Description(key));
            Assert.DoesNotContain("Set.", SettingsSections.Title(key));
        }
    }

    [Theory]
    [InlineData("Display", "Display")]
    [InlineData("tools", "Tools")]
    [InlineData(" Dlss ", "Dlss")]
    [InlineData("Shaders/Add-ons", "General")] // an old tab name, or a section a later build dropped: General
    [InlineData("", "General")]
    [InlineData(null, "General")]
    public void Restore_OpensTheSectionLeftLast_OrGeneral(string? saved, string expected)
        => Assert.Equal(expected, SettingsSections.Restore(saved));

    private static readonly SettingsSearchEntry[] Page =
    [
        new("Updates", null, "General", "General"),
        new("Components to check", "Choose which components RHI checks for updates.", "General", "General › Updates"),
        new("Overlay key", "Opens the ReShade overlay in game.", "ReShade", "ReShade & RenoDX › Keys, screenshots and brightness"),
        new("Overlay key", "The key that opens the OptiScaler overlay in game.", "Components", "Components › ReLimiter and OptiScaler"),
        new("Browse", "Pick a folder for screenshots", "ReShade", "ReShade & RenoDX › Keys, screenshots and brightness"),
        new("HDR button on game pages", "Show or hide the HDR row on game pages.", "Display", "Display & HDR › Display"),
        new("HDR button on game pages", "the same row's control tooltip, mentioning hotkey", "Display", "Display & HDR › Display"),
    ];

    [Fact]
    public void Find_NamesFirst_ThenTooltips_OneResultPerSetting_InPageOrder()
    {
        var results = SettingsSearch.Match(Page, "overlay");
        // Both "Overlay key" rows (different cards), in page order; their tooltips also say "overlay" but they are one row each.
        Assert.Equal(["ReShade", "Components"], results.Select(r => r.Entry.SectionKey));
        Assert.All(results, r => Assert.Equal("Overlay key", r.Display));

        var byTip = Assert.Single(SettingsSearch.Match(Page, "screenshots"));
        Assert.Equal("Browse — Pick a folder for screenshots", byTip.Display); // found by its tooltip: name — tooltip

        // The label wins over its control's tooltip: one result for the HDR row, not two.
        Assert.Single(SettingsSearch.Match(Page, "HDR button"));
        Assert.Single(SettingsSearch.Match(Page, "hotkey"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Find_ABlankQuery_ShowsThePageAgain(string? query) => Assert.Empty(SettingsSearch.Match(Page, query));

    [Fact]
    public void Find_IgnoresCase_AndTrims() => Assert.Equal(2, SettingsSearch.Match(Page, "  OVERLAY KEY ").Count);

    [Fact]
    public void Find_CountLine_FollowsUpstream()
    {
        UiLocalizationService.Apply("en-US");
        Assert.Equal("No settings match \"zzz\"", SettingsSearch.CountText(0, "zzz"));
        Assert.Equal("1 setting matches \"hdr\"", SettingsSearch.CountText(1, " hdr "));
        Assert.Equal("4 settings match \"key\"", SettingsSearch.CountText(4, "key"));
        Assert.Equal("61 settings match \"e\". Showing the first 60; keep typing to narrow it down.", SettingsSearch.CountText(61, "e"));
        UiLocalizationService.Apply("pt-BR");
        try { Assert.Equal("1 configuração corresponde a \"hdr\"", SettingsSearch.CountText(1, "hdr")); }
        finally { UiLocalizationService.Apply("en-US"); }
    }

    [Fact]
    public void Excerpt_KeepsShortTexts_AndCutsLongOnesAroundTheMatch()
    {
        Assert.Equal("short", SettingsSearch.Excerpt("short", "x", 60));
        var text = new string('a', 100) + "needle" + new string('b', 100);
        var cut = SettingsSearch.Excerpt(text, "needle", 60);
        Assert.Contains("needle", cut);
        Assert.StartsWith("…", cut);
        Assert.EndsWith("…", cut);
        Assert.Equal(62, cut.Length); // 60 characters and the two ellipses
    }

    [Fact]
    public void ScrollSpy_HighlightsTheSectionAtTheTop_TheLastAtTheBottom_AndAJumpedToSection()
    {
        (string, double)[] tops = [("General", 0), ("Accounts", 800), ("ReShade", 1200), ("Tools", 3000)];
        Assert.Equal("General", SettingsScrollSpy.Highlight(tops, 0, 600, 3300));
        Assert.Equal("Accounts", SettingsScrollSpy.Highlight(tops, 700, 600, 3300)); // its top is in the top quarter
        Assert.Equal("ReShade", SettingsScrollSpy.Highlight(tops, 1150, 600, 3300));
        Assert.Equal("Tools", SettingsScrollSpy.Highlight(tops, 2700, 600, 3300)); // the bottom: a short last section
        Assert.Equal("Tools", SettingsScrollSpy.Highlight(tops, 2690, 600, 3300, "Tools", 2690)); // jumped to, it stays
        Assert.Equal("ReShade", SettingsScrollSpy.Highlight(tops, 1300, 600, 3300, "Tools", 2690)); // scrolled away since
        Assert.Null(SettingsScrollSpy.Highlight([], 0, 600, 0));
    }

    [Fact]
    public void CentreOffset_PutsTheSettingInTheMiddle_WithinTheScrollableRange()
    {
        Assert.Equal(1000 - (600 - 40) / 2.0, SettingsScrollSpy.CentreOffset(1000, 40, 600, 3000));
        Assert.Equal(0, SettingsScrollSpy.CentreOffset(100, 40, 600, 3000)); // near the top: no negative offset
        Assert.Equal(2400, SettingsScrollSpy.CentreOffset(2950, 40, 600, 3000)); // near the end: the last page
        Assert.Equal(1000, SettingsScrollSpy.CentreOffset(1000, 900, 600, 3000)); // taller than the view: its top
    }

    [Fact]
    public async Task SaveOnChange_AChangedSetting_IsSaved_WithoutASaveButton()
    {
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        var dialog = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null));
        var scheduled = new List<Action>();
        dialog.UseSaveScheduler(scheduled.Add);
        dialog.Composed();

        var before = Saved(fx).CacheAllShaders;
        dialog.CacheAllShaders = !dialog.CacheAllShaders;
        dialog.VerboseLogging = !dialog.VerboseLogging; // one gesture, one save
        Assert.Single(scheduled);
        Assert.Equal(before, Saved(fx).CacheAllShaders); // not yet
        scheduled[0]();
        Assert.Equal(dialog.CacheAllShaders, Saved(fx).CacheAllShaders);
        Assert.Equal(dialog.VerboseLogging, Saved(fx).VerboseLogging);

        // A preset or version choice is saved the same way.
        dialog.DefaultFgPreset.Selected = dialog.DefaultFgPreset.Items[^1];
        Assert.Equal(2, scheduled.Count);
        scheduled[1]();
        Assert.Equal(dialog.DefaultFgPreset.Value ?? 0, Saved(fx).DefaultFgPreset);
    }

    [Fact]
    public async Task SaveOnChange_AnEditThatChangesNothing_WritesNothing()
    {
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        var dialog = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null));
        dialog.UseSaveScheduler(run => run());
        dialog.Composed();
        dialog.Status = null;
        var before = File.Exists(fx.Settings.SettingsPath) ? File.ReadAllText(fx.Settings.SettingsPath) : null;
        dialog.SaveSoon(); // e.g. a dropdown opened and closed on the same value
        Assert.Null(dialog.Status);
        Assert.Equal(before, File.Exists(fx.Settings.SettingsPath) ? File.ReadAllText(fx.Settings.SettingsPath) : null);
        dialog.VerboseLogging = !dialog.VerboseLogging; // a real change is written
        Assert.NotNull(dialog.Status);
        Assert.Equal(dialog.VerboseLogging, Saved(fx).VerboseLogging);
    }

    [Fact]
    public async Task Reset_IsNotFollowedByAnotherSave_OfTheResetFields()
    {
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        var dialog = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null));
        var scheduled = new List<Action>();
        dialog.UseSaveScheduler(scheduled.Add);
        dialog.Composed();
        dialog.ResetCommand.Execute(null);
        Assert.Empty(scheduled);
        Assert.Equal(UiLocalizationService.Text("Vm.SettingsRestoredLinuxDefaults"), dialog.Status);
    }

    [Fact]
    public async Task ReopensWhereLeft_TheSectionInViewIsSavedOnClose_AndTabsIsKept()
    {
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        var dialog = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null));
        Assert.Equal("General", dialog.LastSection); // first time: General
        dialog.LastSection = "Components"; // the index follows the scroll
        dialog.Tabbed = true;
        dialog.Closing(null);
        var saved = Saved(fx);
        Assert.Equal("Components", saved.SettingsLastSection);
        Assert.True(saved.SettingsTabbed);

        var again = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null));
        Assert.Equal("Components", again.LastSection);
        Assert.True(again.Tabbed);
    }

    [Fact]
    public async Task HdrAndResolutionButtons_HidingOnlyHidesTheRows_TheGamesChoiceStays()
    {
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        var runtime = fx.Vm.Runtime;
        Assert.True(runtime.ShowHdrSection); // no game selected: the section applies
        Assert.True(runtime.ShowHdrRow);
        var dialog = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null));
        Assert.True(dialog.ShowHdrLaunchButton);
        Assert.True(dialog.ShowResLaunchButton);
        var changed = new List<string?>();
        runtime.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        dialog.ShowHdrLaunchButton = false;
        dialog.ShowResLaunchButton = false;
        dialog.FlushSave();

        Assert.False(Saved(fx).ShowHdrLaunchButton);
        Assert.False(Saved(fx).ShowResLaunchButton);
        Assert.False(runtime.ShowHdrRow);
        Assert.False(runtime.ShowResolutionRow);
        Assert.True(runtime.ShowHdrSection); // the launch logic still sees the section: the game's HDR choice applies
        Assert.Contains(nameof(RuntimePanelViewModel.ShowHdrRow), changed);
        Assert.Contains(nameof(RuntimePanelViewModel.ShowResolutionRow), changed);
    }

    [Fact]
    public void Store_KeepsTheNewFields_AndDefaultsShowBothRows()
    {
        using var temp = new TempDir();
        var store = new LinuxSettingsStore(Path.Combine(temp.Path, "settings.json"), Path.Combine(temp.Path, "cache"), Path.Combine(temp.Path, "data"));
        var defaults = store.Load();
        Assert.True(defaults.ShowHdrLaunchButton);
        Assert.True(defaults.ShowResLaunchButton);
        Assert.Equal("", defaults.SettingsLastSection);
        Assert.False(defaults.SettingsTabbed);
        store.Save(new LinuxAppSettings { ShowHdrLaunchButton = false, SettingsLastSection = " Tools ", SettingsTabbed = true });
        var loaded = store.Load();
        Assert.False(loaded.ShowHdrLaunchButton);
        Assert.True(loaded.ShowResLaunchButton);
        Assert.Equal("Tools", loaded.SettingsLastSection);
        Assert.True(loaded.SettingsTabbed);
    }

    [Fact]
    public async Task Page_HoldsTheEightSections_InOrder_FindLocatesRows_AndDestructiveButtonsAreRed()
    {
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        var model = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null));
        var view = new RHI.Desktop.Views.Dialogs.SettingsDialogView { DataContext = model };
        var all = view.GetLogicalDescendants().ToList();

        var sections = all.OfType<StackPanel>().Select(p => p.Tag as string).Where(t => t?.StartsWith("Section:", StringComparison.Ordinal) == true).ToList();
        // #330: the sections that have a card on Linux, in upstream's order (no Displays card; no Accounts without its services).
        Assert.Equal(view.ShownSections.Select(k => "Section:" + k), sections);
        Assert.Equal(SettingsSections.Order.Where(view.ShownSections.Contains), view.ShownSections);
        Assert.Equal(view.ShownSections.Select(SettingsSections.Title),
            all.OfType<Button>().Where(b => b.Name?.StartsWith("SettingsNav", StringComparison.Ordinal) == true).Select(b => b.Content as string));
        Assert.Contains(all.OfType<TextBox>(), b => b.Name == "SettingsFind");
        Assert.Contains(all.OfType<Avalonia.Controls.Primitives.ToggleButton>(), b => b.Name == "SettingsTabsToggle");

        // Find a setting: names in their sections and cards (the context line), tooltips too.
        var overlay = view.Find("Overlay key");
        Assert.Equal(["ReShade", "Components", "Components"], overlay.Select(r => r.Entry.SectionKey)); // ReShade, ReLimiter, OptiScaler
        Assert.StartsWith("ReShade, RenoDX & Luma › Keys, screenshots and brightness", overlay[0].Entry.Context);
        Assert.Contains(view.Find("Remove old Nightly"), r => r.Entry.SectionKey == "Components");
        Assert.Contains(view.Find("HDR button on game pages"), r => r.Entry.SectionKey == "Launch"); // #330: Launch & presets › When a game starts
        Assert.Contains(view.Find("Clear cache"), r => r.Entry.SectionKey == "Tools" && r.Entry.Target is Button);
        Assert.Contains(view.Find("Components to check"), r => r.Entry.SectionKey == "General");
        // #298: the update countdown in General › Updates, from the status bar's clock.
        Assert.Contains(view.Find("Next check in"), r => r.Entry.SectionKey == "General");
        Assert.Equal(StatusBarText.Countdown(fx.Vm.StatusBar.NextCheck, fx.Vm.StatusBar.Now),
            all.OfType<TextBlock>().Single(t => t.Name == "SettingsNextCheck").Text);

        // Upstream's red destructive buttons.
        foreach (var name in new[] { "SettingsReset", "SettingsClearCache" })
            Assert.Contains("remove", all.OfType<Button>().Single(b => b.Name == name).Classes);
        // Every setting row is one layout: a name on the left (a TextBlock in column 0) and its control in column 1.
        var rows = all.OfType<Border>().Where(b => b.Classes.Contains("settingsRow") && b.Child is Grid).Select(b => (Grid)b.Child!).ToList();
        Assert.True(rows.Count > 25);
        Assert.All(rows, g => Assert.IsType<TextBlock>(g.Children[0]));
        Assert.All(rows, g => Assert.Equal(1, Grid.GetColumn(g.Children[1])));
    }

    [Fact]
    public async Task Components_ReLimiterAndOptiScalerRows_InUpstreamsOrder()
    {
        // Upstream 2.9.4 (MainWindow.xaml, Components › ReLimiter and OptiScaler): ReLimiter's Overlay key, Target FPS, Shared
        // presets, DLSS hooks; OptiScaler's GPU type, DLSS inputs, then its Overlay key.
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        var model = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null));
        var view = new RHI.Desktop.Views.Dialogs.SettingsDialogView { DataContext = model };
        var section = view.GetLogicalDescendants().OfType<StackPanel>().Single(p => p.Tag as string == "Section:Components");
        string[] labels = ["Overlay key", "Target FPS", "Shared presets", "DLSS hooks", "GPU type", UiLocalizationService.Text("Names.OptiScalerDlssInputs")];
        var order = section.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).Where(t => labels.Contains(t)).ToList();
        Assert.Equal(["Overlay key", "Target FPS", "Shared presets", "DLSS hooks", "GPU type", labels[5], "Overlay key"], order);
    }

    [Fact]
    public async Task Troubleshooting_FullRefreshComesFirst_Red_AndRescansTheLibrary()
    {
        // Upstream 2.9.4 Tools & Maintenance › Troubleshooting: Full refresh, then (Linux) Clear cache and Reset settings.
        UiLocalizationService.Apply("en-US");
        var steam = new CountingDetector("Steam");
        using var fx = await ViewModelFixture.StartAsync([], detectors: [steam]);
        var model = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null));
        var view = new RHI.Desktop.Views.Dialogs.SettingsDialogView { DataContext = model };
        var tools = view.GetLogicalDescendants().OfType<StackPanel>().Single(p => p.Tag as string == "Section:Tools");
        var buttons = tools.GetLogicalDescendants().OfType<Button>().Where(b => b.Classes.Contains("remove")).Select(b => b.Name).ToList();
        Assert.Equal(["SettingsFullRefresh", "SettingsClearCache", "SettingsReset"], buttons);
        Assert.Contains(view.Find("Full refresh"), r => r.Entry.SectionKey == "Tools" && r.Entry.Context.Contains("Troubleshooting", StringComparison.Ordinal));

        var before = steam.Scans;
        await model.FullRefreshCommand.ExecuteAsync(null);
        Assert.True(steam.Scans > before);
        Assert.Equal("Full refresh started: the main window shows its progress.", model.Status);
    }

    private sealed class CountingDetector(string name) : RHI.Core.Services.IGameDetector
    {
        private int _scans;
        public int Scans => Volatile.Read(ref _scans);
        public string Name => name;
        public Task<IReadOnlyList<RHI.Core.Models.DetectedGame>> DetectAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _scans);
            return Task.FromResult<IReadOnlyList<RHI.Core.Models.DetectedGame>>([]);
        }
    }

    // ---- w14 final review m6: rows that went stale ---------------------------------------------------------------------

    [Fact]
    public void Choice_ARefusedSave_PutsTheDropdownBackToTheSavedValue()
    {
        var saved = "Off";
        var combo = RHI.Desktop.Views.SettingsLayout.Choice(["Off", "On"], () => saved, _ => { /* refused: nothing saved */ });
        combo.SelectedItem = "On";
        Assert.Equal("Off", combo.SelectedItem);
        var accepting = RHI.Desktop.Views.SettingsLayout.Choice(["Off", "On"], () => saved, v => saved = v);
        accepting.SelectedItem = "On";
        Assert.Equal("On", accepting.SelectedItem);
    }

    [Fact]
    public async Task SizeControllerAndAchievementRows_FollowTheirValues_AndResetSettings()
    {
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        var vm = fx.Vm;
        var model = new SettingsDialogViewModel(vm, _ => null, _ => Task.FromResult<string?>(null));
        RHI.Desktop.Views.SettingsLayout.RunOnUi = sync => sync();
        try
        {
            var view = new RHI.Desktop.Views.Dialogs.SettingsDialogView { DataContext = model };
            ComboBox Row(string name) => view.GetLogicalDescendants().OfType<ComboBox>().Single(c => c.Name == name);

            Assert.Null(vm.SetUiScale(150));
            Assert.Null(vm.SetGameListScale(120));
            Assert.Null(vm.SetControllerSupport(false));
            Assert.Null(vm.Achievements.SetSteamOn(true));
            Assert.Equal("150%", Row("UiScale").SelectedItem);
            Assert.Equal("120%", Row("GameListScale").SelectedItem);
            Assert.Equal("Off", Row("ControllerSupport").SelectedItem);
            Assert.Equal("On", Row("SteamAchievements").SelectedItem);

            model.ResetCommand.Execute(null);
            Assert.Equal(InterfaceSize.Label(InterfaceSize.Normal), Row("UiScale").SelectedItem);
            Assert.Equal(InterfaceSize.Label(InterfaceSize.Normal), Row("GameListScale").SelectedItem);
            Assert.Equal("On", Row("ControllerSupport").SelectedItem);
            Assert.Equal("Off", Row("SteamAchievements").SelectedItem);
            Assert.Equal("Off", Row("AchievementsShowHidden").SelectedItem);
        }
        finally { RHI.Desktop.Views.SettingsLayout.RunOnUi = sync => Avalonia.Threading.Dispatcher.UIThread.Post(sync); }
    }

    [Fact]
    public async Task ARefusedSave_IsShownInSettings_AndTheRowKeepsTheSavedValue()
    {
        if (!PermissionDenial.Enforced) return; // PermissionDenial.SkipReason
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        var vm = fx.Vm;
        var model = new SettingsDialogViewModel(vm, _ => null, _ => Task.FromResult<string?>(null));
        var view = new RHI.Desktop.Views.Dialogs.SettingsDialogView { DataContext = model };
        ComboBox Row(string name) => view.GetLogicalDescendants().OfType<ComboBox>().Single(c => c.Name == name);
        var mainLine = vm.StatusText;
        PermissionDenial.MakeReadOnly(fx.ConfigDir);
        try
        {
            foreach (var (name, picked) in new[] { ("UiScale", "150%"), ("ControllerSupport", "Off"), ("SteamAchievements", "On"), ("AchievementsShowHidden", "On") })
            {
                var before = Row(name).SelectedItem;
                model.Status = "";
                Row(name).SelectedItem = picked;
                Assert.Equal(before, Row(name).SelectedItem);
                Assert.False(string.IsNullOrEmpty(model.Status), name);
            }
        }
        finally { PermissionDenial.MakeWritable(fx.ConfigDir); }
        Assert.Equal(mainLine, vm.StatusText); // not on the main window's line
        Assert.Equal(InterfaceSize.Normal, vm.UiScale);
        Assert.True(vm.SpotlightSettings.ControllerSupport);
    }

    [Fact]
    public void TooltipSweep_EveryFilterAndSection_HasItsTooltip_InBothLanguages()
    {
        // #302 (upstream 2.8.9): the library filters and the game panel's sections explain themselves.
        foreach (var filter in new[] { "All Games", "Favourites", "Installed", "Unreal", "Unity", "Other", "RenoDX", "Luma", "Hidden" })
        {
            var key = RHI.Desktop.Views.TooltipSweep.FilterTipKey(filter);
            Assert.NotNull(key);
            Assert.NotEqual(key, UiLocalizationService.TextFor("en-US", key!));
            Assert.NotEqual(key, UiLocalizationService.TextFor("pt-BR", key!));
        }
        foreach (var section in RHI.Platform.Linux.Paths.DetailSectionLayoutStore.DefaultSectionOrder) // w14/layouts-a: upstream's seven
            Assert.NotNull(RHI.Desktop.Views.TooltipSweep.SectionTipKey(section));
        Assert.Null(RHI.Desktop.Views.TooltipSweep.FilterTipKey("Collection:x")); // unknown chips keep whatever they have
    }

    [Fact]
    public async Task TooltipSweep_KeepsATooltipAControlAlreadyHas()
    {
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        var panel = new StackPanel();
        var own = new Button { Classes = { "chip" }, CommandParameter = "Hidden" };
        ToolTip.SetTip(own, "mine");
        var bare = new Button { Classes = { "chip" }, CommandParameter = "Favourites" };
        panel.Children.Add(own);
        panel.Children.Add(bare);
        RHI.Desktop.Views.TooltipSweep.Apply(panel);
        Assert.Equal("mine", ToolTip.GetTip(own));
        Assert.Equal(UiLocalizationService.Text("Tip.FilterFavourites"), ToolTip.GetTip(bare));
    }

    [Fact]
    public async Task SaveOnChange_KeepsSettingsTheFormDoesNotShow_WhatsNewsChoices()
    {
        // Merge of #309 into #296: Settings writes the whole settings file, so What's New's own choices must survive it.
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        var seeded = fx.Vm.Settings.GetLinuxSettingsSnapshot().Settings;
        seeded.WhatsNewNavHidden = true;
        seeded.WhatsNewFontSize = 17;
        fx.Vm.Settings.SaveLinuxSettings(seeded);
        var dialog = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null));
        dialog.VerboseLogging = !dialog.VerboseLogging;
        dialog.FlushSave();
        Assert.True(Saved(fx).WhatsNewNavHidden);
        Assert.Equal(17, Saved(fx).WhatsNewFontSize);
    }

    /// <summary>
    /// w14 final review m10: Settings' save on change writes the whole settings file from the copy it holds, so a field the
    /// page does not show (or shows through a row another lane built) must come back as it was. Every
    /// <see cref="LinuxAppSettings"/> property is set to a value that is not its default, the full page is composed (with the
    /// rows it hosts), an unrelated setting is changed, and every property is compared after the save and a load.
    /// </summary>
    [Fact]
    public async Task SaveOnChange_KeepsEverySetting_ThroughASaveAndALoad()
    {
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        var defaults = new LinuxAppSettings().Normalize();
        var start = fx.Vm.Settings.GetLinuxSettingsSnapshot().Settings;
        foreach (var property in SettingsProperties) property.SetValue(start, NotDefault(property, property.GetValue(defaults)));
        start.AddonWatchFolder = Directory.CreateDirectory(Path.Combine(fx.Root, "watched")).FullName; // a folder that exists
        start.ScreenshotPath = Directory.CreateDirectory(Path.Combine(fx.Root, "shots")).FullName;
        fx.Vm.Settings.SaveLinuxSettings(start);
        var expected = Saved(fx);
        // Every value survived the store's own normalisation: the comparison below covers every property.
        Assert.All(SettingsProperties, property => Assert.False(Json(property.GetValue(expected)) == Json(property.GetValue(defaults)),
            $"{property.Name}: the test value did not survive the store; pick one Normalize keeps"));
        UiLocalizationService.Apply("en-US");

        try
        {
            var dialog = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null));
            _ = new RHI.Desktop.Views.Dialogs.SettingsDialogView { DataContext = dialog }; // every row, the hosted ones too
            dialog.UseSaveScheduler(run => run()); // the view's own scheduler waits for the UI thread
            dialog.Composed();
            dialog.VerboseLogging = !dialog.VerboseLogging; // an unrelated change: the whole file is written
            dialog.FlushSave();

            var saved = Saved(fx);
            Assert.True(!expected.VerboseLogging == saved.VerboseLogging, "not saved: " + dialog.Status);
            var changed = SettingsProperties.Where(p => p.Name != nameof(LinuxAppSettings.VerboseLogging) && !NotPersisted.ContainsKey(p.Name))
                .Where(p => Json(p.GetValue(saved)) != Json(p.GetValue(expected)))
                .Select(p => $"{p.Name}: {Json(p.GetValue(expected))} became {Json(p.GetValue(saved))}").ToList();
            Assert.True(changed.Count == 0, string.Join("\n", changed));
        }
        finally { UiLocalizationService.Apply("en-US"); }
    }

    /// <summary>Settings the page deliberately does not write back, each with its reason (none today).</summary>
    private static readonly IReadOnlyDictionary<string, string> NotPersisted = new Dictionary<string, string>(StringComparer.Ordinal);

    private static readonly System.Reflection.PropertyInfo[] SettingsProperties = typeof(LinuxAppSettings)
        .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
        .Where(p => p is { CanRead: true, CanWrite: true } && p.GetIndexParameters().Length == 0)
        .ToArray();

    private static string Json(object? value) => System.Text.Json.JsonSerializer.Serialize(value);

    /// <summary>A value the store keeps (Normalize) that is not <paramref name="defaultValue"/>.</summary>
    private static object? NotDefault(System.Reflection.PropertyInfo property, object? defaultValue) => property.Name switch
    {
        nameof(LinuxAppSettings.UiLanguage) => (string?)defaultValue == "pt-BR" ? "en-US" : "pt-BR",
        nameof(LinuxAppSettings.ReShadeChannel) => "Nightly",
        nameof(LinuxAppSettings.OverlayHotkey) => "45,0,0,0",
        nameof(LinuxAppSettings.ScreenshotHotkey) => "46,1,0,0",
        nameof(LinuxAppSettings.RhiOverlayHotkey) => "79,1,0,1", // w15/overlay: Ctrl + Alt + O, a key Normalize keeps
        nameof(LinuxAppSettings.ViewMode) => "Compact",
        nameof(LinuxAppSettings.UpdateCheckIntervalHours) => 6,
        nameof(LinuxAppSettings.OptiScalerGpuType) => "AMD",
        nameof(LinuxAppSettings.OptiScalerDlssInputs) => false,
        nameof(LinuxAppSettings.OptiScalerDefaultVersion) => "Nightly",
        nameof(LinuxAppSettings.ReLimiterOsdHotkey) => "Ctrl+F11",
        nameof(LinuxAppSettings.ReLimiterTargetFps) => 141,
        nameof(LinuxAppSettings.ReLimiterPacingPreference) => "smooth", // #359
        nameof(LinuxAppSettings.ReLimiterPresetKeys) => new Dictionary<string, string> { ["blackout_key"] = "Ctrl+F3" }, // #359
        nameof(LinuxAppSettings.PeakNits) => 800,
        nameof(LinuxAppSettings.PeakNitsPresets) => new List<int> { 2 },
        nameof(LinuxAppSettings.OptiScalerMenuKey) => "0x2D",
        nameof(LinuxAppSettings.UpliftEnableKey) => 0x77,
        nameof(LinuxAppSettings.HsfKeys) => new Dictionary<string, int> { ["OsdCornerKey"] = 0x75 }, // #361
        nameof(LinuxAppSettings.DefaultSrPreset) or nameof(LinuxAppSettings.DefaultRrPreset) or nameof(LinuxAppSettings.DefaultFgPreset) => 6u,
        nameof(LinuxAppSettings.ColourTheme) => "OledBlack",
        nameof(LinuxAppSettings.CustomThemeColours) => "Background=#101010;Text=#F0F0F0",
        nameof(LinuxAppSettings.GlobalFpsLimit) => 141u,
        nameof(LinuxAppSettings.GlobalBackgroundFpsLimit) => 30u, // w15/driver-displays
        nameof(LinuxAppSettings.DisplayLayoutDefault) => "Clone",
        nameof(LinuxAppSettings.NvidiaDriverNoticeDismissed) => "620.73.04",
        nameof(LinuxAppSettings.SettingsLastSection) => "Driver",
        nameof(LinuxAppSettings.GameSortOrder) => "LastPlayed", // w15/library #343: Name, LastPlayed or Platform
        nameof(LinuxAppSettings.ReShadeMenuPosition) => "Right", // w15/reshade #349: Default, Left or Right
        nameof(LinuxAppSettings.SpotlightPageAlign) => "Right", // w15/spotlight #339: Center, Left or Right
        nameof(LinuxAppSettings.SavedThemes) => new List<RHI.Core.Services.SavedTheme> { new() { Name = "Dusk", Colors = "Background=#101010;Text=#F0F0F0" } }, // #332
        nameof(LinuxAppSettings.SectionScales) => "Footer=120;Page.Tabs=90", // #332: Ctrl + mouse wheel's part sizes
        nameof(LinuxAppSettings.WhatsNewFontSize) => 16d,
        nameof(LinuxAppSettings.MainLayout) => "Tabs",
        nameof(LinuxAppSettings.DetailSelectedTab) => "Extras",
        nameof(LinuxAppSettings.UiScale) => 125,
        nameof(LinuxAppSettings.TopBarScale) => 90,
        nameof(LinuxAppSettings.GameListScale) => 110,
        nameof(LinuxAppSettings.SpotlightHeroHeight) => 400d,
        nameof(LinuxAppSettings.SpotlightCoverScale) => 1.2,
        nameof(LinuxAppSettings.DefaultDlssVersion) or nameof(LinuxAppSettings.DefaultDlssdVersion) or nameof(LinuxAppSettings.DefaultDlssgVersion)
            or nameof(LinuxAppSettings.DefaultDlssnrVersion) or nameof(LinuxAppSettings.DefaultStreamlineVersion) => "310.2.1.0",
        _ => defaultValue switch
        {
            bool b => !b,
            int i => i + 7,
            uint u => u + 7,
            double d => d + 1,
            string => "/tmp/rhi-settings-" + property.Name,
            null when property.PropertyType == typeof(string) => "/tmp/rhi-settings-" + property.Name,
            _ => throw new InvalidOperationException($"{property.Name}: give it a test value"),
        },
    };

    private static LinuxAppSettings Saved(ViewModelFixture fx) => new LinuxSettingsStore(fx.Settings.SettingsPath).Load();

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = Directory.CreateDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rhi-settings-layout-" + Guid.NewGuid().ToString("N"))).FullName;
        public void Dispose() { try { Directory.Delete(Path, recursive: true); } catch (IOException) { } }
    }
}
