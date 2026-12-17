using System.Xml.Linq;
using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Desktop.Views;
using RHI.Platform.Linux.Hdr;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// w14/layouts-a (#303 #304 #306): upstream 2.9.0–2.9.4's window layouts. The layout switch (Classic+ | Tabs | Spotlight),
/// the Tabs layout's fixed tab order and remembered tab, the sections and their order, the top bar's Help menu, "Checked …
/// ago" and Update All count, the interface / top bar / game list sizes, the game list's main filter switch, and the
/// Management section's actions.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class LayoutsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-layouts-{Guid.NewGuid():N}");

    public LayoutsTests()
    {
        UiLocalizationService.Apply("en-US");
        // w14/layouts-b (#305) turned Spotlight on; these tests keep checking the switch's "not available" path.
        GameLayoutPresenter.SpotlightAvailable = false;
    }

    public void Dispose()
    {
        GameLayoutPresenter.SpotlightAvailable = true;
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private (GameLayoutPresenter Layout, LinuxSettingsStore Store, LinuxAppSettings Settings) NewLayout(LinuxAppSettings? start = null)
    {
        var store = new LinuxSettingsStore(Path.Combine(_root, "config", "settings.json"), Path.Combine(_root, "cache"), Path.Combine(_root, "data"));
        var settings = start ?? new LinuxAppSettings();
        store.Save(settings);
        string? Save(Action<LinuxAppSettings> change)
        {
            var copy = store.Load();
            change(copy);
            store.Save(copy);
            return null;
        }
        return (new GameLayoutPresenter(() => settings, Save), store, settings);
    }

    [Fact]
    public void ChoosingTabs_ShowsAndSavesIt_SpotlightIsRefusedWhileAPlaceholder()
    {
        var (layout, store, _) = NewLayout();
        var changed = 0;
        layout.Changed += () => changed++;

        Assert.Null(layout.SetLayout(MainLayout.Tabs));
        Assert.Equal("Tabs", store.Load().MainLayout);
        Assert.True(layout.IsTabs);
        Assert.Equal(1, changed);

        Assert.Equal("Spotlight comes in a later update of RHI Linux.", layout.SetLayout(MainLayout.Spotlight));
        Assert.Equal("Tabs", store.Load().MainLayout);
        Assert.Equal(1, changed);
    }

    [Fact]
    public void ASavedSpotlight_OpensClassicPlus_UntilSpotlightIsAvailable_AndIsKept()
    {
        var (layout, store, _) = NewLayout(new LinuxAppSettings { MainLayout = "Spotlight" });
        Assert.Equal(MainLayout.Spotlight, layout.Saved);
        Assert.Equal(MainLayout.Classic, layout.Layout);
        Assert.Equal("Spotlight", store.Load().MainLayout);

        GameLayoutPresenter.SpotlightAvailable = true; // the layouts-b lane (#305)
        Assert.Equal(MainLayout.Spotlight, layout.Layout);
        Assert.True(layout.Choices[2].IsEnabled);
    }

    [Theory]
    [InlineData("tabs", "Tabs")]
    [InlineData("Classic", "Classic")]
    [InlineData("Grid", "Classic")]
    [InlineData(null, "Classic")]
    public void MainLayout_IsNormalised(string? saved, string expected)
        => Assert.Equal(expected, new LinuxAppSettings { MainLayout = saved! }.Normalize().MainLayout);

    [Fact]
    public void TheTabYouWereOn_IsRemembered()
    {
        var (layout, store, settings) = NewLayout(new LinuxAppSettings { MainLayout = "Tabs" });
        Assert.Null(layout.SelectTab(GamePageSections.Extras));
        Assert.Equal("Extras", store.Load().DetailSelectedTab);

        var again = new GameLayoutPresenter(() => store.Load(), _ => null);
        Assert.Equal(GamePageSections.Extras, again.SelectedTab);
        Assert.True(again.Tabs.Single(t => t.Key == GamePageSections.Extras).IsSelected);

        layout.SelectTab(GamePageSections.Overview);
        Assert.Equal("", store.Load().DetailSelectedTab);
        Assert.Equal("", settings.DetailSelectedTab);
    }

    [Theory]
    [InlineData("", GamePageSections.Overview)]
    [InlineData("Nonsense", GamePageSections.Overview)]
    [InlineData("ManagedComponents", GamePageSections.Overview)] // Overview shows the components
    [InlineData("management", GamePageSections.Management)]
    public void ASavedTab_OpensItsTab_OrOverview(string saved, string expected)
    {
        var (layout, _, _) = NewLayout(new LinuxAppSettings { MainLayout = "Tabs", DetailSelectedTab = saved });
        Assert.Equal(expected, layout.SelectedTab);
    }

    [Fact]
    public void ADraggedOrder_IsKept_TheReShadeProfileBecomesNeuralRendering_NewSectionsGoWhereUpstreamPutsThem()
    {
        var normalised = DetailSectionLayoutStore.Normalize(new DetailSectionLayoutSettings
        {
            SectionOrder = ["Extras", "ReShadeProfile", "Runtime", "ManagedComponents", "DlssStreamline"],
            CollapsedSections = ["ReShadeProfile"]
        });
        // #331: a saved Game Overrides ("Runtime") is dropped, as upstream 2.9.6.3 drops its saved GameOverrides keys.
        Assert.Equal(["Extras", "NeuralRendering", "ManagedComponents", "DlssStreamline", "DriverSettings", "Experimental", "Management"],
            normalised.SectionOrder);
        Assert.Equal(["NeuralRendering"], normalised.CollapsedSections);
    }

    [Fact]
    public void AnAnalysis_CountsAnUpdate_ByTheCheckPassesRules()
    {
        // w14 final review m7: as LinuxUpdateAllService.CheckOnlyAsync, a component left out of Update All (#178), one RHI
        // did not install, one Update All does not update, or a game whose executable is not confirmed adds nothing.
        var game = new DetectedGame { Name = "Count Game", InstallPath = "/games/count" };
        Assert.True(game.HasConfirmedPatchTarget);
        ManagedComponent Row(ManagedComponentKind kind, UpdateExclusion exclusion = UpdateExclusion.None, bool rhi = true) => new()
        {
            Kind = kind, DisplayName = kind.ToString(), Availability = ComponentAvailability.UpdateAvailable, ManagedByRhi = rhi, UpdateExclusion = exclusion,
        };
        Assert.True(TopBarPresenter.AnalysisFindsUpdate(game, [Row(ManagedComponentKind.ReShade)]));
        Assert.False(TopBarPresenter.AnalysisFindsUpdate(game, [Row(ManagedComponentKind.ReShade, UpdateExclusion.ThisGame)])); // its only update is left out
        Assert.False(TopBarPresenter.AnalysisFindsUpdate(game, [Row(ManagedComponentKind.ReShade, UpdateExclusion.AllGames)]));
        Assert.False(TopBarPresenter.AnalysisFindsUpdate(game, [Row(ManagedComponentKind.ReShade, rhi: false)]));
        Assert.False(TopBarPresenter.AnalysisFindsUpdate(game, [Row(ManagedComponentKind.Dlss)])); // not an Update All component
        var missing = new DetectedGame { Name = "Missing", InstallPath = "/games/missing", FolderMissing = true };
        Assert.False(missing.HasConfirmedPatchTarget);
        Assert.False(TopBarPresenter.AnalysisFindsUpdate(missing, [Row(ManagedComponentKind.ReShade)])); // updates blocked
    }

    [Fact]
    public void UpdateAllCount_CountsGamesWithUpdates_ThatUpdateAllCovers_AndStartsAgainAfterUpdateAll()
    {
        var covered = new HashSet<string> { "a", "b" };
        var bar = new TopBarPresenter(() => DateTimeOffset.UtcNow, () => null, () => covered);
        Assert.False(bar.HasUpdateCount);
        Assert.Equal("Updates the components RHI installed across your library (hidden games are left out).", bar.UpdateAllTip);

        bar.NoteGame("a", hasUpdate: true);
        bar.NoteGame("hidden", hasUpdate: true); // not covered (hidden)
        Assert.Equal(1, bar.UpdateCount);
        Assert.Equal("1", bar.UpdateCountText);
        bar.NoteGame("b", hasUpdate: true);
        Assert.Equal(2, bar.UpdateCount);
        bar.NoteGame("b", hasUpdate: false); // updated since
        Assert.Equal(1, bar.UpdateCount);
        Assert.StartsWith("1 game(s) have updates.", bar.UpdateAllTip); // w14/layouts-c: the library-wide check, not only games seen

        bar.UpdateAllRan();
        Assert.Equal(0, bar.UpdateCount);
        Assert.False(bar.HasUpdateCount);
    }

    [Theory]
    [InlineData(100, true, 105)]
    [InlineData(100, false, 95)]
    [InlineData(67, true, 70)]   // a dragged size steps to the next one on the list
    [InlineData(67, false, 65)]
    [InlineData(200, true, 200)]
    [InlineData(50, false, 50)]
    public void CtrlWheel_StepsToTheNextSize(int current, bool larger, int expected)
        => Assert.Equal(expected, InterfaceSize.Next(current, larger));

    [Theory]
    [InlineData(100, 50, 25, 150)]  // the top bar dragged half its height taller
    [InlineData(100, 300, -150, 50)]
    [InlineData(150, 300, 600, 200)] // clamped
    [InlineData(120, 0, 40, 120)]    // nothing measured yet: unchanged
    public void DraggingAnEdge_ScalesBySizeMoved(int start, double extent, double delta, int expected)
        => Assert.Equal(expected, InterfaceSize.FromDrag(start, extent, delta));

    [Theory]
    [InlineData(0, 100)]
    [InlineData(10, 50)]
    [InlineData(500, 200)]
    [InlineData(67, 67)]
    public void SavedSizes_AreClamped(int saved, int expected)
    {
        var settings = new LinuxAppSettings { UiScale = saved, TopBarScale = saved, GameListScale = saved }.Normalize();
        Assert.Equal((expected, expected, expected), (settings.UiScale, settings.TopBarScale, settings.GameListScale));
        Assert.Equal(65, InterfaceSize.Nearest(67));
        Assert.Equal(300 * 1.5, InterfaceSize.GameListWidth(150));
    }

    // ---- view-model wiring ------------------------------------------------------------------------------------------

    private static DetectedGame Game(string root, string name, bool manual = false) => new()
    {
        Name = name, InstallPath = Directory.CreateDirectory(Path.Combine(root, name)).FullName, Source = manual ? "Manual" : "Steam",
        IsManuallyAdded = manual, Runner = "Proton", GraphicsApi = GraphicsApi.DirectX12,
    };

    private static DetectedGame Library(ViewModelFixture fx, string name) => fx.Vm.AllLibraryGames.Single(g => g.Name == name);

    [Fact]
    public async Task Sizes_AreSavedOnTheirOwn_CtrlWheelSaysTheNewSize_AndASettingsSaveKeepsThem()
    {
        using var fx = await ViewModelFixture.StartAsync([Game(_root, "Sized Game")]);
        var raised = 0;
        fx.Vm.SizesChanged += () => raised++;

        fx.Vm.StepUiScale(larger: true);
        Assert.Equal(105, fx.Vm.UiScale);
        Assert.StartsWith("Interface size: 105%", fx.Vm.StatusText); // #332: upstream 2.9.6.10's "{0} size: {1}%"; a pending notice may follow
        Assert.Null(fx.Vm.SetTopBarScale(80));
        Assert.Null(fx.Vm.SetGameListScale(130));
        Assert.Equal(3, raised);
        var saved = fx.Settings.Load();
        Assert.Equal((105, 80, 130), (saved.UiScale, saved.TopBarScale, saved.GameListScale));

        fx.Vm.Layout.SetLayout(MainLayout.Tabs);
        fx.Vm.Layout.SelectTab(GamePageSections.Management);
        var dialog = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null));
        var written = dialog.Read();
        Assert.Equal(("Tabs", "Management", 105, 80, 130),
            (written.MainLayout, written.DetailSelectedTab, written.UiScale, written.TopBarScale, written.GameListScale));
    }

    [Fact]
    public async Task Management_ResetInstallFolder_OnlyForADetectedGameWithAChangedFolder_RemoveFromRhiForEveryGame()
    {
        using var fx = await ViewModelFixture.StartAsync([Game(_root, "Detected Game"), Game(_root, "Hand Added", manual: true)]);
        fx.Vm.SelectedGame = Library(fx, "Detected Game");
        Assert.False(fx.Vm.CanResetInstallFolder);
        Assert.True(fx.Vm.ShowResetInstallFolder);
        Assert.Equal("This game uses the folder RHI detected; there is nothing to reset.", fx.Vm.ResetInstallFolderTip);
        Assert.True(fx.Vm.CanRemoveFromRhiAny);
        Assert.Equal("Take this game out of RHI for good; undo in Settings", fx.Vm.RemoveFromRhiDesc);

        fx.Vm.SelectedGame = Library(fx, "Hand Added");
        Assert.False(fx.Vm.CanResetInstallFolder);
        Assert.True(fx.Vm.ShowResetInstallFolder); // #331: the game ⚙ › Install folder › Reset, greyed; its tip says why
        fx.Vm.Layout.SetLayout(MainLayout.Tabs);
        Assert.True(fx.Vm.ShowResetInstallFolder); // the ⚙ is the same in every layout
        fx.Vm.Layout.SetLayout(MainLayout.Classic);
        Assert.Equal("You added this game yourself, so there's no detected folder to go back to. Use Change.", fx.Vm.ResetInstallFolderTip);
        Assert.True(fx.Vm.CanRemoveFromRhiAny);
        Assert.Equal("Remove this game you added yourself", fx.Vm.RemoveFromRhiDesc);
    }

    [Fact]
    public async Task ResetOverrides_PutsTheForcedApiAndUpdateInclusionBack_AndSaysWhat()
    {
        using var fx = await ViewModelFixture.StartAsync([Game(_root, "Override Game")]);
        var game = Library(fx, "Override Game");
        fx.Vm.SelectedGame = game;
        Assert.Equal("Override Game had no overrides.", await fx.Vm.ResetOverridesCoreAsync(game));

        fx.Vm.Runtime.SelectedGraphicsApiOverride = fx.Vm.Runtime.GraphicsApiOverrideOptions.ForDisplay("DirectX 11");
        Assert.Equal(GraphicsApi.DirectX11, game.UserGraphicsApiOverride);
        var inclusion = fx.Vm.UpdatePolicy?.Inclusion;
        inclusion?.SetExcluded(game, [ManagedComponentKind.ReShade], [ManagedComponentKind.ReShade]);

        var line = await fx.Vm.ResetOverridesCoreAsync(game);

        Assert.Null(game.UserGraphicsApiOverride);
        Assert.Null(new GraphicsApiOverrideStore(Path.Combine(fx.ConfigDir, "rhi-linux", "game-api-overrides.json")).Get(game));
        if (inclusion is not null)
        {
            Assert.Empty(inclusion.ExcludedFor(game));
            Assert.Equal("Override Game: overrides reset (forced API, Update All inclusion).", line);
        }
        else Assert.Equal("Override Game: overrides reset (forced API).", line);
        Assert.Equal("Override Game had no overrides.", await fx.Vm.ResetOverridesCoreAsync(game));
    }

    [Fact]
    public async Task ResetThisGamesSettings_PutsTheHdrAndResButtons_AndReFrameworksUpdateAllChoice_Back()
    {
        // #346 (upstream 2.9.6.10 fe2d754 ResetGameSettingsAsync): the game ⚙'s Reset also clears the HDR and RES buttons
        // (Linux: the game's HDR on launch mode and its resolution switch) and RE Framework's Update All choice.
        using var fx = await ViewModelFixture.StartAsync([Game(_root, "Reset Game")]);
        var game = Library(fx, "Reset Game");
        fx.Vm.SelectedGame = game;
        var key = LinuxGameLibraryStore.GameKey(game);
        fx.Vm.Runtime.SelectedHdrMode = fx.Vm.Runtime.HdrModeOptions.ForDisplay(UiLocalizationService.Text("Ui.HdrNativeWayland"));
        fx.Vm.Runtime.ResolutionToggle = true;
        Assert.Equal(LinuxHdrModes.NativeWayland, ((IPanelHost)fx.Vm).LibraryState.HdrProfiles[key].Mode);
        Assert.True(((IPanelHost)fx.Vm).LibraryState.HdrProfiles[key].ResolutionToggle);
        var inclusion = fx.Vm.UpdatePolicy?.Inclusion;
        inclusion?.SetExcluded(game, [ManagedComponentKind.REFramework], [ManagedComponentKind.REFramework]);

        var line = await fx.Vm.ResetOverridesCoreAsync(game);

        Assert.Equal(UiLocalizationService.Text("Ui.HdrOff"), fx.Vm.Runtime.SelectedHdrMode.Display);
        Assert.False(fx.Vm.Runtime.ResolutionToggle);
        var saved = new LinuxGameLibraryStore(Path.Combine(fx.DataDir, "game-library.json")).Load();
        Assert.True(File.Exists(Path.Combine(fx.DataDir, "game-library.json")));
        Assert.True(!saved.HdrProfiles.TryGetValue(key, out var profile) || (profile.Mode == LinuxHdrModes.Off && !profile.ResolutionToggle));
        Assert.Contains(UiLocalizationService.Text("Mgmt.HdrAndResolution"), line, StringComparison.Ordinal);
        if (inclusion is not null) Assert.Empty(inclusion.ExcludedFor(game));
        Assert.Equal("Reset Game had no overrides.", await fx.Vm.ResetOverridesCoreAsync(game));
    }

    [Fact]
    public async Task ResetThisGamesSettings_WhenTheHdrProfileCannotBeSaved_SaysSo_AndThatItLastsForThisSession()
    {
        // S3 (Sol r2): a refused library save is not reported as reset; the line says the change lasts until RHI closes.
        using var fx = await ViewModelFixture.StartAsync([Game(_root, "Readonly Game")]);
        var game = Library(fx, "Readonly Game");
        fx.Vm.SelectedGame = game;
        fx.Vm.Runtime.SelectedHdrMode = fx.Vm.Runtime.HdrModeOptions.ForDisplay(UiLocalizationService.Text("Ui.HdrNativeWayland"));
        fx.Vm.Runtime.ResolutionToggle = true;

        var mode = File.GetUnixFileMode(fx.DataDir);
        File.SetUnixFileMode(fx.DataDir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        string line;
        try { line = await fx.Vm.ResetOverridesCoreAsync(game); }
        finally { File.SetUnixFileMode(fx.DataDir, mode); }

        var label = UiLocalizationService.Text("Mgmt.HdrAndResolution");
        Assert.StartsWith("Readonly Game: overrides reset (—); could not reset: " + label + " (Could not save the HDR launch profile: ", line);
        Assert.EndsWith("The change only lasts until RHI is closed.)", line);
        var saved = new LinuxGameLibraryStore(Path.Combine(fx.DataDir, "game-library.json")).Load();
        Assert.Equal(LinuxHdrModes.NativeWayland, saved.HdrProfiles[LinuxGameLibraryStore.GameKey(game)].Mode); // nothing reached the file
    }
}
