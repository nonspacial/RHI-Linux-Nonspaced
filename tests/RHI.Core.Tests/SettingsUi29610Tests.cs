using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Desktop.Views;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// w15/settings-ui (#330, #331): Settings in upstream RHI 2.9.6.10's sections and cards, More folds that Find a setting still
/// searches, two-column cards, Edit… and ⋯ list rows; and Game Overrides gone, every one of its settings in the game's ⚙ or
/// a component's ⚙, where it still saves.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class SettingsUi29610Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-settings-ui-{Guid.NewGuid():N}");

    public SettingsUi29610Tests() => UiLocalizationService.Apply("en-US");

    public void Dispose()
    {
        UiLocalizationService.Apply("en-US");
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // Built and read in one go after the fixture's last await: Avalonia objects belong to the thread that made them. With the
    // app's own parity services (Accounts & Data's cards), as SettingsPathsTests builds it.
    private static RHI.Desktop.Views.Dialogs.SettingsDialogView Page(ViewModelFixture fx)
    {
        var http = new HttpClient(new Offline());
        var wine = new RHI.Platform.Linux.Deployment.WineDllOverrideService();
        fx.Vm.Parity = RHI.Desktop.AppComposition.Create(http,
            new LinuxDeploymentRecordStore(Path.Combine(fx.Root, "records.json")), wine,
            LinuxDeploymentRecovery.CreateJournal(wine, Path.Combine(fx.Root, "journal"))).Parity;
        UiLocalizationService.Apply("en-US");
        return new() { DataContext = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null)) };
    }

    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("offline");
    }

    [Fact]
    public async Task MoreFolds_HideTheLongText_AndFindASetting_StillFindsIt()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var view = Page(fx);
        var dm = view.GetLogicalDescendants().OfType<Border>().Single(b => b.Name == "DisplayModesCard");
        var more = dm.GetLogicalDescendants().OfType<Button>().Single(b => b.Classes.Contains("settingsMore"));
        var folded = dm.GetLogicalDescendants().OfType<StackPanel>().Single(p => p.Name == "SettingsMoreText");
        Assert.False(folded.IsVisible);
        Assert.Equal("More", more.Content);

        // Only in the folded text (upstream's long Display modes explanation) and its amber note.
        var hits = view.Find("Modes don't change your display themselves");
        var hit = Assert.Single(hits);
        Assert.Equal(SettingsSections.Launch, hit.Entry.SectionKey);
        Assert.Equal("Display modes", hit.Entry.Label);
        Assert.Contains(view.Find("settings elsewhere in RHI that write to every game"), r => r.Entry.Label == "Display modes");
        // Driver defaults' Linux note is folded the same way.
        Assert.Contains(view.Find("no NVIDIA driver profile under Wine"), r => r.Entry.SectionKey == SettingsSections.Driver);

        more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(folded.IsVisible);
        Assert.Equal("Less", more.Content);
        Assert.Null(ToolTip.GetTip(more)); // the text is on the page now
    }

    [Fact]
    public async Task DisplayModeRows_ShowEditAndAMenu_WhoseActionsWork()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var presenter = fx.Vm.DisplayModes;
        while (presenter.Store.Modes.Count < 2) presenter.AddMode("Mode " + presenter.Store.Modes.Count);
        SettingsLayout.RunOnUi = sync => sync(); // a row's resync runs in place (no UI thread in tests)
        try
        {
        var card = new DisplayModesSettingsCard(presenter, () => null);
        var first = presenter.Store.Modes[0];
        var controls = card.Control.GetLogicalDescendants().OfType<Control>().ToList();
        Assert.Contains(controls, c => c is Button && c.Name == "DmEdit-" + first.Id);
        Assert.DoesNotContain(controls, c => c is Button && c.Name == "DmRename-" + first.Id); // upstream 2.9.6.4: no row of buttons
        var menu = (MenuFlyout)controls.OfType<Button>().Single(b => b.Name == "DmMenu-" + first.Id).Flyout!;
        var items = menu.ItemsSource!.Cast<Control>().ToList();
        Assert.Equal(["Rename", "Move up", "Move down", null, "Delete"], items.Select(i => (i as MenuItem)?.Header as string));
        Assert.IsType<Separator>(items[3]);
        Assert.Contains("danger", items[4].Classes);
        Assert.False(items[1].IsEnabled); // the first mode cannot move up

        ((MenuItem)items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(first.Id, presenter.Store.Modes[1].Id); // Move down ran through the card's busy guard
        }
        finally { SettingsLayout.RunOnUi = sync => Avalonia.Threading.Dispatcher.UIThread.Post(sync); }
    }

    // ── #331: Game Overrides is gone ─────────────────────────────────────────────────────────────────────────────────

    private DetectedGame SteamGame(string name)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        var exe = Path.Combine(dir, name + ".exe");
        File.WriteAllBytes(exe, [0x4D, 0x5A]);
        return new DetectedGame
        {
            Name = name, InstallPath = dir, ExecutablePath = exe, BinaryDirectory = dir, Source = "Steam", Runner = "Proton",
            GraphicsApi = GraphicsApi.DirectX12, LaunchCommand = "steam -applaunch 1"
        };
    }

    [Fact]
    public async Task EveryGameOverridesSetting_IsInTheGamesCog_InUpstreamsGroups_AndStillSaves()
    {
        using var fx = await ViewModelFixture.StartAsync([SteamGame("Override Quest")]);
        var game = fx.Vm.AllLibraryGames.Single(g => g.Name == "Override Quest");
        fx.Vm.SelectedGame = game;
        await fx.WhenSelectionProbeIdleAsync(TimeSpan.FromSeconds(60));
        fx.Vm.DisplayModes.OpenGameSettings = _ => Task.CompletedTask;
        var parts = GameSettingsView.Build(fx.Vm, () => { });

        // Upstream's groups, in order (Controller holds Gyro4All, #365).
        Assert.Equal(["Game", "Launching", "Overlay and display", "Controller", "Reset"],
            parts.Groups.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("cogHeading")).Select(t => t.Text));
        Control In(string group, string name) => parts.Groups.Group(group).GetLogicalDescendants().OfType<Control>().Single(c => c.Name == name);

        // Game › Graphics API: the combo writes the forced API, which is saved in its store.
        _ = In("GsGame", "GameSettingsGraphicsApi");
        fx.Vm.Runtime.SelectedGraphicsApiOverride = fx.Vm.Runtime.GraphicsApiOverrideOptions.ForDisplay("DirectX 11");
        Assert.Equal(GraphicsApi.DirectX11, fx.Vm.SelectedGame!.UserGraphicsApiOverride);
        Assert.Contains("DX11 (override)", fx.Vm.HeaderTags); // upstream: the header's API tag says so
        _ = In("GsGame", "GameSettingsLumaMode"); // Linux: Luma's mode, next to the API

        // Launching › Install folder (upstream 2.9.6.4) and Launch executable, then Launch arguments, saved when the box loses focus.
        _ = In("GsLaunching", "GameSettingsChangeFolder");
        _ = In("GsLaunching", "GameSettingsResetFolder");
        _ = In("GsLaunching", "GameSettingsChangeExe");
        var args = (TextBox)In("GsLaunching", "GameSettingsLaunchArguments");
        fx.Vm.LaunchArguments.Text = "-dx11"; // what the box's binding writes
        fx.Vm.LaunchArguments.CommitCommand.Execute(null); // Enter (the box's key binding; leaving the box does the same)
        Assert.Equal("-dx11", fx.Vm.LaunchArguments.Saved(game));
        Assert.Equal("-dx11", new LinuxGameLibraryStore(fx.Library.LibraryPath).Load().LaunchArguments!.Values.Single());
        Assert.Contains("Launch args", fx.Vm.HeaderTags);
        _ = In("GsOverlay", "GameSettingsDisplayModes");

        // Reset › Reset this game's settings: the forced API goes back.
        fx.Vm.ConfirmResetOverridesAsync = (_, _, _) => Task.FromResult(true);
        _ = In("GsReset", "GameSettingsReset");
        await fx.Vm.ResetOverridesCommand.ExecuteAsync(null);
        Assert.Null(fx.Vm.SelectedGame!.UserGraphicsApiOverride);
    }
}
