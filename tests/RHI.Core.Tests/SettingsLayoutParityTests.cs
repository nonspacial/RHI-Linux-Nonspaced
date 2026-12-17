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

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Find_ABlankQuery_ShowsThePageAgain(string? query) => Assert.Empty(SettingsSearch.Match(Page, query));

    [Fact]
    public void Find_IgnoresCase_AndTrims() => Assert.Equal(2, SettingsSearch.Match(Page, "  OVERLAY KEY ").Count);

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
