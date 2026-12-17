using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using RHI.CliProtocol;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Desktop.Views;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Displays;
using RHI.Platform.Linux.Hdr;

namespace RHI.Core.Tests;

/// <summary>
/// w15/driver-displays through the view model, the views and rhi-cli: the display layout goes on before the resolution switch
/// and back after it, the game's Texture Filtering reaches its launch as DXVK_CONFIG, the Settings cards and the game's rows
/// show and save, and rhi-cli's monitors / display-layout / driver-settings / driver routes answer. kscreen-doctor never runs:
/// one fake answers both switchers from recorded output that the test changes as a real display would.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class DriverDisplaysDesktopTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rhi-ddd-" + Guid.NewGuid().ToString("N"))).FullName;

    public DriverDisplaysDesktopTests() => UiLocalizationService.Apply("en-US");

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    /// <summary>One kscreen-doctor for both switchers: answers -j / -o from <see cref="Json"/> and logs every call in order.</summary>
    private sealed class Screen
    {
        public string Json = DriverDisplaysPlatformTests.Fixture("two-monitors-hdr.json");
        public readonly List<string> Calls = [];
        public string Bin = "";

        public Task<ExternalProcessResult> Run(string tool, IReadOnlyList<string> args, CancellationToken _)
        {
            lock (Calls) Calls.Add(string.Join(" ", args));
            if (args is ["-j"]) return Task.FromResult(new ExternalProcessResult(0, Json, ""));
            if (args is ["-o"]) return Task.FromResult(new ExternalProcessResult(0, DriverDisplaysPlatformTests.Fixture("two-monitors-hdr.o.txt"), ""));
            // Like KWin: an adaptive sync change shows in the next read.
            if (args is [var a] && a.StartsWith("output.HDMI-A-1.vrrpolicy.", StringComparison.Ordinal))
                lock (Calls) Json = System.Text.RegularExpressions.Regex.Replace(Json, "\"vrrPolicy\": \\d", "\"vrrPolicy\": " +
                    (int)Enum.Parse<VrrPolicy>(a["output.HDMI-A-1.vrrpolicy.".Length..], ignoreCase: true));
            return Task.FromResult(new ExternalProcessResult(0, "", ""));
        }

        public string[] Applied() { lock (Calls) return Calls.Where(c => c is not ("-j" or "-o")).ToArray(); }
    }

    private sealed class Launcher : IGameLaunchOptionsLauncher
    {
        public List<GameLaunchOptions?> Launches { get; } = [];
        public bool CanLaunch(DetectedGame game) => true;
        public Task LaunchAsync(DetectedGame game, CancellationToken cancellationToken = default) { Launches.Add(null); return Task.CompletedTask; }
        public Task LaunchAsync(DetectedGame game, GameLaunchOptions options, CancellationToken cancellationToken = default) { Launches.Add(options); return Task.CompletedTask; }
    }

    private DetectedGame Game(string name)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        var exe = Path.Combine(dir, "Game.exe");
        PeArchitectureDetectorTests.WritePe(exe, 0x8664);
        return new DetectedGame
        {
            Name = name, Source = "Wine", InstallPath = dir, ExecutablePath = exe, BinaryDirectory = dir, LaunchExecutablePath = exe,
            Runner = "Proton", CompatibilityTool = "GE-Proton11-3", CompatibilityLayerType = "proton", LaunchCommand = "WINEPREFIX=/tmp/pfx wine Game.exe",
            GraphicsApi = GraphicsApi.DirectX11,
        };
    }

    private async Task<(ViewModelFixture Fx, Screen Screen, Launcher Launcher)> StartAsync(bool kde = true)
    {
        var launcher = new Launcher();
        var hdr = new LinuxHdrLaunchProfileService(
            environment: name => name switch { "XDG_SESSION_TYPE" => "wayland", "XDG_CURRENT_DESKTOP" => kde ? "KDE" : "GNOME", _ => null },
            commandExists: command => command == KScreenDoctorRunner.Tool, nvidiaVersion: () => null);
        var fx = await ViewModelFixture.StartAsync([Game("Wine Quest")], launcher: launcher, hdrProfiles: hdr);
        fx.Vm.SelectedGame = fx.Vm.Games.Single().Game;
        for (var i = 0; i < 200 && (fx.Vm.IsSelectionProbeBusy || !fx.Vm.StatusText.StartsWith("Ready", StringComparison.Ordinal)); i++) await Task.Delay(25);
        fx.Vm.Runtime.LastHdrHost ??= hdr.ProbeHost();
        var screen = new Screen { Bin = Directory.CreateDirectory(Path.Combine(_root, "bin")).FullName };
        File.WriteAllText(Path.Combine(screen.Bin, KScreenDoctorRunner.Tool), "#!/bin/sh\nexit 99\n"); // found on PATH, never run
        var runner = new KScreenDoctorRunner(n => n == "PATH" ? screen.Bin : null, screen.Run);
        fx.Vm.DriverDisplays.Attach(new MonitorService(runner, (_, token) => Task.Delay(Timeout.Infinite, token), store: new MonitorChangeStore(Path.Combine(_root, "state", "monitor-change")), startWatchdog: _ => true),
            new DisplayLayoutSwitcher(runner, Path.Combine(_root, "state", "display-layout.json"), (_, _) => false),
            new DisplayLayoutStore(Path.Combine(_root, "config", "display-layouts.json")),
            new NvidiaLinuxDriverUpdates(fetchLatest: _ => Task.FromResult("620.73.04 620.73.04/NVIDIA-Linux-x86_64-620.73.04.run"), installed: () => "595.58.03"));
        fx.Vm.DriverDisplays.Post = action => action();
        fx.Vm.Resolution.Switcher = new DisplayModeSwitcher(Path.Combine(_root, "state", "display-mode.json"), n => n == "PATH" ? screen.Bin : null,
            run: screen.Run, isRunning: (_, _) => false);
        await fx.Vm.Resolution.DisplaySizesListed;
        await fx.Vm.DriverDisplays.ReadOutputsAsync();
        lock (screen.Calls) screen.Calls.Clear();
        return (fx, screen, launcher);
    }

    private static string WithDeskOff(string json) => json.Replace(
        "\"enabled\": true, \"followPreferredMode\": false,\n      \"iccProfilePath\": \"\", \"icon\": \"\", \"id\": 1",
        "\"enabled\": false, \"followPreferredMode\": false,\n      \"iccProfilePath\": \"\", \"icon\": \"\", \"id\": 1");

    [Fact]
    public async Task Play_ChangesTheLayoutBeforeTheResolution_AndPutsItBackAfterIt()
    {
        var (fx, screen, launcher) = await StartAsync();
        using var _ = fx;
        var game = fx.Vm.SelectedGame!;
        fx.Vm.GameDriverSettings.SelectedLayout = fx.Vm.GameDriverSettings.LayoutChoices.Single(c => c.Value == "Only|HDMI-A-1");
        Assert.Equal("Only|HDMI-A-1", fx.Library.Load().DriverDisplay![RHI.Platform.Linux.Settings.LinuxGameLibraryStore.GameKey(game)].DisplayLayout);
        fx.Vm.Runtime.ResolutionToggle = true;
        fx.Vm.Runtime.SelectedResolution = fx.Vm.Runtime.ResolutionOptions.For("2560x1440");

        await fx.Vm.LaunchCommand.ExecuteAsync(null);

        var options = Assert.Single(launcher.Launches)!;
        string[] layout = ["output.HDMI-A-1.enable", "output.HDMI-A-1.position.1920,0", "output.HDMI-A-1.mirror.none", "output.DP-2.disable"];
        Assert.Equal([string.Join(" ", layout), "output.HDMI-A-1.mode.50"], screen.Applied()); // the layout first, then the resolution
        string[] layoutBack = ["output.HDMI-A-1.enable", "output.HDMI-A-1.position.1920,0", "output.HDMI-A-1.mirror.none",
                               "output.DP-2.enable", "output.DP-2.position.0,226", "output.DP-2.mirror.none"];
        // The launch shell's own restore: one kscreen-doctor run, the resolution's argument first, then the layout's.
        Assert.Equal([Path.Combine(screen.Bin, KScreenDoctorRunner.Tool), "output.HDMI-A-1.mode.3840x2160@144", .. layoutBack], options.AfterExit);
        Assert.Contains("Display layout: Only HDMI-A-1.", fx.Vm.StatusText);

        options.Started!(Environment.ProcessId);
        Assert.Equal(Environment.ProcessId, fx.Vm.DriverDisplays.Layouts!.Pending!.GamePid);
        // The game ran: the TV is alone, at 2560x1440.
        screen.Json = WithDeskOff(screen.Json).Replace("\"currentModeId\": \"33\"", "\"currentModeId\": \"50\"");
        lock (screen.Calls) screen.Calls.Clear();
        options.Exited!();
        for (var i = 0; i < 200 && fx.Vm.DriverDisplays.Layouts.Pending is not null; i++) await Task.Delay(10);
        Assert.Null(fx.Vm.DriverDisplays.Layouts.Pending);
        Assert.Equal(["output.HDMI-A-1.mode.3840x2160@144", string.Join(" ", layoutBack)], screen.Applied()); // resolution back, then the layout
    }

    [Fact]
    public async Task Play_WithOnlyALayout_StillSwitchesAndRestores_AndAFailedLaunchPutsItBack()
    {
        var launcher = new Launcher();
        var (fx, screen, _) = await StartAsync();
        using var __ = fx;
        Assert.Null(fx.Vm.DriverDisplays.Save(fx.Vm.SelectedGame!, s => s.DisplayLayout = "Clone"));
        await fx.Vm.LaunchCommand.ExecuteAsync(null);
        Assert.Equal(["output.HDMI-A-1.enable output.HDMI-A-1.position.1920,0 output.HDMI-A-1.mirror.none output.DP-2.enable output.DP-2.position.1920,0 output.DP-2.mirror.HDMI-A-1"],
            screen.Applied());
        Assert.NotNull(fx.Vm.DriverDisplays.Layouts!.Pending);
        await fx.Vm.DriverDisplays.RestoreAsync();
        Assert.Null(fx.Vm.DriverDisplays.Layouts.Pending);
    }

    [Fact]
    public async Task TextureFiltering_SavedForTheSelectedGame_ReachesItsLaunchAsDxvkConfig_AndResetClearsIt()
    {
        var (fx, _, launcher) = await StartAsync();
        using var __ = fx;
        var rows = fx.Vm.GameDriverSettings;
        Assert.True(rows.IsTextureShown);
        Assert.Contains(rows.LodChoices, c => c.Label == "-0.625  (DLSS Quality)");
        rows.SelectedLod = rows.LodChoices.Single(c => c.Value == -8);
        rows.SelectedAnisotropy = rows.AnisotropyChoices.Single(c => c.Value == 16);
        Assert.Equal("Anisotropic filtering for Wine Quest: 16x.", fx.Vm.StatusText);
        Assert.Equal("d3d9.samplerLodBias = -1.000; d3d11.samplerLodBias = -1.000; d3d9.samplerAnisotropy = 16; d3d11.samplerAnisotropy = 16",
            fx.Vm.Runtime.SelectedHdrPlan.Environment["DXVK_CONFIG"]);

        await fx.Vm.LaunchCommand.ExecuteAsync(null);
        Assert.Contains("samplerAnisotropy = 16", Assert.Single(launcher.Launches)!.Environment!["DXVK_CONFIG"]);

        // Default again: written away.
        rows.SelectedLod = rows.LodChoices[0];
        rows.SelectedAnisotropy = rows.AnisotropyChoices[0];
        Assert.False(fx.Vm.Runtime.SelectedHdrPlan.Environment.ContainsKey("DXVK_CONFIG"));
        Assert.Null(fx.Library.Load().DriverDisplay);

        rows.SelectedBackground = rows.BackgroundChoices.Single(c => c.Value == 30);
        Assert.Equal(30u, fx.Vm.DriverDisplays.BackgroundFpsFor(fx.Vm.SelectedGame!));
        await fx.Vm.ResetOverridesCommand.ExecuteAsync(null);
        Assert.Null(fx.Library.Load().DriverDisplay);
    }

    [Fact]
    public async Task Views_MonitorsCard_DriverUpdates_GameSettingsLayout_AndTheDriverGroups()
    {
        var (fx, screen, _) = await StartAsync();
        using var __ = fx;
        await fx.Vm.DriverDisplays.Driver!.CheckAsync();
        var shown = new List<string>();
        var tv = fx.Vm.DriverDisplays.Outputs[0];
        Assert.Equal(MonitorChangeOutcome.Changed, (await fx.Vm.DriverDisplays.Monitors!.SetModeAsync(tv, tv.Modes.Single(m => m.Id == "31"))).Outcome);
        // Built and read with no await in between: Avalonia objects belong to the thread that made them.
        var monitors = RHI.Desktop.Views.DriverDisplaysSettingsCards.Monitors(fx.Vm, shown.Add);
        var combos = monitors.GetLogicalDescendants().OfType<ComboBox>().ToDictionary(c => c.Name!);
        Assert.True(combos["MonitorHdrHDMI-A-1"].IsEnabled);
        Assert.Equal(1, combos["MonitorHdrHDMI-A-1"].SelectedIndex);
        Assert.False(combos["MonitorHdrDP-2"].IsEnabled); // no HDR on that monitor
        Assert.Contains("143.988 Hz", (combos["MonitorRefreshHDMI-A-1"].ItemsSource as IEnumerable<string>)!);
        Assert.Equal("None (sRGB)", (combos["MonitorProfileDP-2"].ItemsSource as IList<string>)![0]);
        Assert.Contains(monitors.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "HDMI-A-1 (main display)");
        Assert.Equal(["output.HDMI-A-1.mode.31"], screen.Applied());
        Assert.True(monitors.GetLogicalDescendants().OfType<StackPanel>().Single(p => p.Name == "MonitorsPending").IsVisible);
        Assert.StartsWith("Keep these display settings for HDMI-A-1? Going back to 3840 x 2160 at 143.988 Hz in 1",
            monitors.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Name == "MonitorsPendingText").Text);
        monitors.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "MonitorsKeep").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Null(fx.Vm.DriverDisplays.Monitors.Pending);
        Assert.False(monitors.GetLogicalDescendants().OfType<StackPanel>().Single(p => p.Name == "MonitorsPending").IsVisible);

        var driver = RHI.Desktop.Views.DriverDisplaysSettingsCards.DriverUpdates(fx.Vm, shown.Add);
        Assert.Equal("NVIDIA has a newer Linux driver: 620.73.04 (you have 595.58.03). Your distribution's packages install it; RHI installs nothing.",
            driver.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Name == "DriverUpdatesLine").Text);

        // The game ⚙ › Launching holds the layout choice (bindings read from the XAML: no UI thread runs them in tests).
        var parts = RHI.Desktop.Views.GameSettingsView.Build(fx.Vm, () => { });
        Assert.Single(parts.Groups.Group("GsLaunching").GetLogicalDescendants().OfType<ComboBox>(), c => c.Name == "GameSettingsDisplayLayout");
        var xaml = File.ReadAllText(Path.Combine(LocalizationKeyUsageTests.RepoRoot(), "src", "RHI.Desktop", "Views", "GameSettingsGroups.axaml"));
        Assert.Contains("DataContext=\"{Binding GameDriverSettings}\"", xaml);
        Assert.Contains("SelectedItem=\"{Binding SelectedLayout, Mode=TwoWay}\"", xaml);
        Assert.Equal(["Follow Settings (Don't change)", "Don't change", "Extend all displays", "Duplicate all displays", "Only HDMI-A-1", "Only DP-2"],
            fx.Vm.GameDriverSettings.LayoutChoices.Select(c => c.Label));
        // Driver Settings: Texture Filtering and Power, G-Sync and FPS side by side, bound to the game's rows.
        var main = File.ReadAllText(Path.Combine(LocalizationKeyUsageTests.RepoRoot(), "src", "RHI.Desktop", "Views", "MainWindow.axaml"));
        var (texture, power) = (main.IndexOf("x:Name=\"DriverTextureGroup\"", StringComparison.Ordinal), main.IndexOf("x:Name=\"DriverPowerGroup\"", StringComparison.Ordinal));
        Assert.True(texture >= 0, "DriverTextureGroup is missing from MainWindow.axaml");
        Assert.True(power >= 0, "DriverPowerGroup is missing from MainWindow.axaml");
        Assert.True(texture < power);
        Assert.Contains("SelectedItem=\"{Binding GameDriver.SelectedLod}\"", main);
        Assert.Contains("SelectedItem=\"{Binding GameDriver.SelectedBackground}\"", main);
    }

    [Fact]
    public async Task S3_GSync_AutomaticNeverAutomatic_InOneOpenList_EndsOnAutomatic()
    {
        var (fx, screen, _) = await StartAsync();
        using var __ = fx;
        var opened = fx.Vm.DriverDisplays.Outputs.Single(o => o.Name == "HDMI-A-1"); // what the list showed when it opened
        Assert.Equal(VrrPolicy.Automatic, opened.Vrr);
        var first = fx.Vm.DriverDisplays.SetVrrAsync("HDMI-A-1", VrrPolicy.Never);
        var second = fx.Vm.DriverDisplays.SetVrrAsync("HDMI-A-1", VrrPolicy.Automatic); // picked before the first finished
        Assert.Equal((MonitorChangeOutcome.Changed, MonitorChangeOutcome.Changed), (await first, await second));
        Assert.Equal(["output.HDMI-A-1.vrrpolicy.never", "output.HDMI-A-1.vrrpolicy.automatic"], screen.Applied());
        Assert.Equal(VrrPolicy.Automatic, (await fx.Vm.DriverDisplays.ReadOutputsAsync())!.Single(o => o.Name == "HDMI-A-1").Vrr);
    }

    [Fact]
    public async Task S4_ADisplayModeSwitch_ShowsItsLayoutInTheGamesRow_AndOffPutsItBack()
    {
        var (fx, _, _) = await StartAsync();
        using var __ = fx;
        var game = fx.Vm.SelectedGame!;
        var dm = fx.Vm.DisplayModes;
        dm.Enabled = true;
        dm.SetModeValue("tv", RHI.Platform.Linux.DisplayModes.DisplayModeItemKeys.DisplayLayout, "Only|HDMI-A-1");
        Assert.Equal("settings", fx.Vm.GameDriverSettings.SelectedLayout!.Value);

        await dm.SwitchAsync(game, "tv");
        Assert.Equal("Only|HDMI-A-1", fx.Vm.DriverDisplays.For(game).DisplayLayout);
        Assert.Equal("Only|HDMI-A-1", fx.Vm.GameDriverSettings.SelectedLayout!.Value); // the row follows the switch

        await dm.SwitchAsync(game, null);
        Assert.Null(fx.Vm.DriverDisplays.For(game).DisplayLayout);
        Assert.Equal("settings", fx.Vm.GameDriverSettings.SelectedLayout!.Value);
    }

    [Fact]
    public async Task S5_ResetSettings_PutsTheDefaultLayoutRowBack_SoALaterSaveKeepsDontChange()
    {
        var (fx, _, _) = await StartAsync();
        using var __ = fx;
        var model = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null));
        RHI.Desktop.Views.SettingsLayout.RunOnUi = sync => sync();
        try
        {
            var view = new RHI.Desktop.Views.Dialogs.SettingsDialogView { DataContext = model };
            var row = view.GetLogicalDescendants().OfType<ComboBox>().Single(c => c.Name == "DisplayLayoutDefault");
            row.SelectedIndex = (row.ItemsSource as IList<string>)!.IndexOf("Duplicate all displays");
            Assert.Equal("Clone", model.Read().DisplayLayoutDefault);

            model.ResetCommand.Execute(null);

            Assert.Equal("Don't change", row.SelectedItem);
            Assert.Equal("Off", model.Read().DisplayLayoutDefault);
        }
        finally { RHI.Desktop.Views.SettingsLayout.RunOnUi = sync => Avalonia.Threading.Dispatcher.UIThread.Post(sync); }
    }

    [Fact]
    public async Task G3_ANativeGame_GetsTheBackgroundFpsCog_InTheWindow_AsRhiCliAllows()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "Tux Kart")).FullName;
        var native = new DetectedGame { Name = "Tux Kart", Source = "Manual", InstallPath = dir, Runner = "Native Linux", LaunchCommand = "sleep 1" };
        using var fx = await ViewModelFixture.StartAsync([native]);
        fx.Vm.SelectedGame = fx.Vm.Games.Single().Game;
        var rows = fx.Vm.GameDriverSettings;
        Assert.True(rows.IsBackgroundShown);
        Assert.False(rows.IsTextureShown); // DXVK doesn't render a native game
        Assert.False(fx.Vm.FrameRateLimit.IsShown);
        rows.SelectedBackground = rows.BackgroundChoices.Single(c => c.Value == 20);
        Assert.Equal(20u, fx.Vm.DriverDisplays.BackgroundFpsFor(fx.Vm.SelectedGame!));
        var main = File.ReadAllText(Path.Combine(LocalizationKeyUsageTests.RepoRoot(), "src", "RHI.Desktop", "Views", "MainWindow.axaml"));
        Assert.Contains("x:Name=\"DriverSettingsGroups\" MinColumnWidth=\"260\" Spacing=\"16\" MaxColumns=\"5\"\n                                      IsVisible=\"{Binding GameDriver.IsBackgroundShown}\"", main);
    }

    [Fact]
    public async Task OffKde_TheLayoutAndMonitorsSayWhy_AndNothingRuns()
    {
        var (fx, screen, launcher) = await StartAsync(kde: false);
        using var __ = fx;
        Assert.False(fx.Vm.DriverDisplays.CanChangeDisplays);
        Assert.False(fx.Vm.GameDriverSettings.IsLayoutShown);
        Assert.Equal(UiLocalizationService.Text("Dd.LayoutKdeOnly"), fx.Vm.GameDriverSettings.LayoutNote);
        Assert.Null(fx.Vm.DriverDisplays.Save(fx.Vm.SelectedGame!, s => s.DisplayLayout = "Clone"));
        await fx.Vm.LaunchCommand.ExecuteAsync(null);
        Assert.Empty(screen.Applied());
        var card = RHI.Desktop.Views.DriverDisplaysSettingsCards.Monitors(fx.Vm, _ => { });
        Assert.Contains(card.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == UiLocalizationService.Text("Dd.MonitorsKdeOnly"));

        // G1: GNOME on Wayland lists its monitors read only, through Mutter (recorded answer).
        var bin = Directory.CreateDirectory(Path.Combine(_root, "rbin")).FullName;
        File.WriteAllText(Path.Combine(bin, "busctl"), "");
        var asked = new List<string>();
        fx.Vm.DriverDisplays.ReadOnlyEnvironment = n => n == "PATH" ? bin : null;
        fx.Vm.DriverDisplays.ReadOnlyRun = (tool, args, _) =>
        {
            asked.Add(Path.GetFileName(tool) + " " + string.Join(" ", args));
            return Task.FromResult(new ExternalProcessResult(0, DriverDisplaysPlatformTests.Fixture("mutter-getcurrentstate.busctl.json"), ""));
        };
        Assert.NotNull(await fx.Vm.DriverDisplays.ReadReadOnlyAsync());
        Assert.Equal(["busctl --user --json=short call org.gnome.Mutter.DisplayConfig /org/gnome/Mutter/DisplayConfig org.gnome.Mutter.DisplayConfig GetCurrentState"], asked);
        card = RHI.Desktop.Views.DriverDisplaysSettingsCards.Monitors(fx.Vm, _ => { });
        var lines = card.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("DP-1 (Dell Inc. 27\") (main display)", lines);
        Assert.Contains("Now 3840 x 2160 at 119.88 Hz.", lines);
        Assert.Empty(card.GetLogicalDescendants().OfType<ComboBox>()); // read only
        var cli = await fx.Vm.RunControlRequestAsync(R("monitors"), CancellationToken.None);
        Assert.True(cli.Ok, cli.Error?.Message);
        Assert.Equal("HDMI-1", cli.Result!["monitors"]!.AsArray()[1]!["display"]!.GetValue<string>());
        Assert.Equal(ControlErrorCodes.Failed, (await fx.Vm.RunControlRequestAsync(R("monitors", options: new() { ["monitor"] = "DP-1", ["color-profile"] = "sRGB" }), CancellationToken.None)).Error!.Code);
    }

    // ---- rhi-cli ----------------------------------------------------------------------------------------------

    private static ControlRequest R(string command, string? game = null, string? value = null, Dictionary<string, string>? options = null)
        => new(ControlPipe.ProtocolVersion, command, game, null, null, value, options);

    [Fact]
    public async Task Cli_MonitorsAndDisplayLayout_RouteThroughTheSameCode()
    {
        var (fx, screen, _) = await StartAsync();
        using var __ = fx;
        var icc = Directory.CreateDirectory(Path.Combine(_root, "icc")).FullName;
        var list = await fx.Vm.RunControlRequestAsync(R("monitors"), CancellationToken.None);
        Assert.True(list.Ok, list.Error?.Message);
        var tv = list.Result!["monitors"]!.AsArray()[0]!;
        Assert.Equal(("HDMI-A-1", true, "HDR", 143.988), (tv["name"]!.GetValue<string>(), tv["hdrOn"]!.GetValue<bool>(), tv["profileMode"]!.GetValue<string>(), tv["refreshHz"]!.GetValue<double>()));
        Assert.Equal("tv-hdr", tv["colorProfile"]!.GetValue<string>());
        var edid = await fx.Vm.RunControlRequestAsync(R("monitors", options: new() { ["monitor"] = "dp-2", ["color-profile"] = "sRGB" }), CancellationToken.None);
        Assert.True(edid.Ok, edid.Error?.Message);
        Assert.Equal(["output.DP-2.colorProfileSource.sRGB"], screen.Applied());
        Assert.Equal(ControlErrorCodes.NotFound, (await fx.Vm.RunControlRequestAsync(R("monitors", options: new() { ["monitor"] = "DP-9" }), CancellationToken.None)).Error!.Code);

        var saved = await fx.Vm.RunControlRequestAsync(R("display-layout", value: "save", options: new() { ["name"] = "Desk" }), CancellationToken.None);
        Assert.True(saved.Ok, saved.Error?.Message);
        Assert.Equal("Extend: HDMI-A-1, DP-2", saved.Result!["saved"]!.AsArray()[0]!["layout"]!.GetValue<string>());
        var dflt = await fx.Vm.RunControlRequestAsync(R("display-layout", value: "default", options: new() { ["layout"] = "only hdmi-a-1" }), CancellationToken.None);
        Assert.True(dflt.Ok, dflt.Error?.Message);
        Assert.Equal("HDMI-A-1 only", dflt.Result!["default"]!.GetValue<string>());
        Assert.Equal("Only|HDMI-A-1", fx.Settings.Load().DisplayLayoutDefault);
        var game = await fx.Vm.RunControlRequestAsync(R("display-layout", "Wine Quest", "game", new() { ["layout"] = "Desk" }), CancellationToken.None);
        Assert.Equal(("Desk", "set for this game"), (game.Result!["layout"]!.GetValue<string>(), game.Result["from"]!.GetValue<string>()));
        var delete = await fx.Vm.RunControlRequestAsync(R("display-layout", value: "delete", options: new() { ["name"] = "Desk" }), CancellationToken.None);
        Assert.Equal(ControlErrorCodes.NeedsConfirmation, delete.Error!.Code);
        Assert.True((await fx.Vm.RunControlRequestAsync(R("display-layout", value: "delete", options: new() { ["name"] = "Desk", ["force"] = "true" }), CancellationToken.None)).Ok);
        Assert.Null(fx.Vm.DriverDisplays.For(fx.Vm.SelectedGame!).DisplayLayout); // the game follows Settings again
        Assert.Equal(ControlErrorCodes.Usage, (await fx.Vm.RunControlRequestAsync(R("display-layout", value: "default", options: new() { ["layout"] = "sideways" }), CancellationToken.None)).Error!.Code);
    }

    [Fact]
    public async Task Cli_DriverSettingsAndDriver_RouteThroughTheSameCode()
    {
        var (fx, _, _) = await StartAsync();
        using var __ = fx;
        var set = await fx.Vm.RunControlRequestAsync(R("driver-settings", "Wine Quest", options: new() { ["bg-fps"] = "30", ["fps"] = "116" }), CancellationToken.None);
        Assert.True(set.Ok, set.Error?.Message);
        Assert.Equal((116u, 30u, false), (set.Result!["fpsLimit"]!.GetValue<uint>(), set.Result["backgroundFpsLimit"]!.GetValue<uint>(), set.Result["backgroundFpsFollowsGlobal"]!.GetValue<bool>()));
        Assert.Equal("gamescope -o 30 --hdr-enabled --",
            new LinuxHdrLaunchProfileService(environment: _ => null, commandExists: _ => true).BuildPlan(fx.Vm.SelectedGame!, new LinuxHdrGameProfile { Mode = LinuxHdrModes.Gamescope },
                new LinuxHdrHostSnapshot(true, "KDE", true, null, false), null, backgroundFps: fx.Vm.DriverDisplays.BackgroundFpsFor(fx.Vm.SelectedGame!)).CommandPrefix);
        var fg = await fx.Vm.RunControlRequestAsync(R("driver-settings", "Wine Quest", options: new() { ["fg-mode"] = "fixed", ["fg-count"] = "3x" }), CancellationToken.None);
        Assert.True(fg.Ok, fg.Error?.Message);
        Assert.Equal(("Fixed", "3x"), (fg.Result!["fgMode"]!.GetValue<string>(), fg.Result["fgCount"]!.GetValue<string>()));
        Assert.Equal("3x", fg.Result["updated"]!["fgCount"]!.GetValue<string>());
        // G2 (upstream ParseMfg): --fg-count alone while the game is in Fixed, 'app' hands it back to the game
        Task<ControlReply> Mfg(Dictionary<string, string> o) => fx.Vm.RunControlRequestAsync(R("driver-settings", "Wine Quest", options: o), CancellationToken.None);
        Assert.Equal("5x", (await Mfg(new() { ["fg-count"] = "5" })).Result!["fgCount"]!.GetValue<string>());
        Assert.Equal("App-controlled", (await Mfg(new() { ["fg-count"] = "app" })).Result!["fgCount"]!.GetValue<string>());
        var needsDynamic = await Mfg(new() { ["fg-max"] = "4x" });
        Assert.Equal((ControlErrorCodes.Usage, "--fg-max and --fg-target need FG Mode Dynamic. Add --fg-mode Dynamic."), (needsDynamic.Error!.Code, needsDynamic.Error.Message));
        var dynamic = await Mfg(new() { ["fg-mode"] = "Dynamic", ["fg-max"] = "6x", ["fg-target"] = "max" });
        Assert.Equal(("Dynamic", "6x", "Max refresh rate", true), (dynamic.Result!["fgMode"]!.GetValue<string>(), dynamic.Result["fgMax"]!.GetValue<string>(),
            dynamic.Result["fgTarget"]!.GetValue<string>(), dynamic.Result["dmfgOn"]!.GetValue<bool>()));
        Assert.Equal("App-controlled", dynamic.Result["fgCount"]!.GetValue<string>()); // the mode change cleared Fixed's count
        Assert.Equal("Follow global", (await Mfg(new() { ["fg-target"] = "global" })).Result!["fgTarget"]!.GetValue<string>());
        var nvidia = fx.Library.Load().HdrProfiles[RHI.Platform.Linux.Settings.LinuxGameLibraryStore.GameKey(fx.Vm.SelectedGame!)].Nvidia!;
        Assert.Equal((5u, 0u), (nvidia.DynamicMaxFrameCount, nvidia.DynamicTargetFrameRate)); // what the launch variables take
        var needsFixed = await Mfg(new() { ["fg-count"] = "3x" });
        Assert.Equal("--fg-count needs FG Mode Fixed. Add --fg-mode Fixed.", needsFixed.Error!.Message);
        Assert.Equal(ControlErrorCodes.Usage, (await Mfg(new() { ["fg-mode"] = "dynamic", ["fg-max"] = "2x" })).Error!.Code); // 3x-6x only
        var vsync = await fx.Vm.RunControlRequestAsync(R("driver-settings", "Wine Quest", options: new() { ["vsync"] = "on" }), CancellationToken.None);
        Assert.Equal(ControlErrorCodes.NotAvailable, vsync.Error!.Code);
        Assert.Contains("not available on Linux", vsync.Error.Message);
        Assert.Equal(ControlErrorCodes.Usage, (await fx.Vm.RunControlRequestAsync(R("driver-settings", "Wine Quest", options: new() { ["bg-fps"] = "2" }), CancellationToken.None)).Error!.Code);
        var global = await fx.Vm.RunControlRequestAsync(R("settings-set", options: new() { ["global-bg-fps"] = "20" }), CancellationToken.None);
        Assert.True(global.Ok, global.Error?.Message);
        Assert.Equal(20u, fx.Settings.Load().GlobalBackgroundFpsLimit);

        var check = await fx.Vm.RunControlRequestAsync(R("driver-check"), CancellationToken.None);
        Assert.Equal((true, "595.58.03", "620.73.04", true), (check.Result!["applicable"]!.GetValue<bool>(), check.Result["installedVersion"]!.GetValue<string>(),
            check.Result["latestVersion"]!.GetValue<string>(), check.Result["updateAvailable"]!.GetValue<bool>()));
        Assert.Equal("https://download.nvidia.com/XFree86/Linux-x86_64/620.73.04/README/index.html",
            (await fx.Vm.RunControlRequestAsync(R("driver-status"), CancellationToken.None)).Result!["detailsUrl"]!.GetValue<string>());
    }

    private static string WithVrr(string json, VrrPolicy policy)
        => System.Text.RegularExpressions.Regex.Replace(json, "\"vrrPolicy\": \\d", "\"vrrPolicy\": " + (int)policy);

    // w15/relimiter r2 S6 (#360): BFI Presenter's ⚙ reads Adaptive Sync again when it opens; the outputs read at start-up are
    // never its verdict. Until the fresh read is in, the line says to check it yourself.
    [Theory]
    [InlineData(VrrPolicy.Never, VrrPolicy.Automatic, "Adaptive Sync is on for HDMI-A-1.", false)]
    [InlineData(VrrPolicy.Automatic, VrrPolicy.Never, "Adaptive Sync is off on every monitor", true)]
    public async Task BfiCog_AdaptiveSync_FollowsAFreshRead_NotTheOutputsReadAtStartUp(VrrPolicy cached, VrrPolicy now, string verdict, bool ok)
    {
        var (fx, screen, _) = await StartAsync();
        using var __ = fx;
        lock (screen.Calls) screen.Json = WithVrr(screen.Json, cached);
        await fx.Vm.DriverDisplays.ReadOutputsAsync();
        Assert.Equal(cached, fx.Vm.DriverDisplays.Outputs.Single(o => o.Name == "HDMI-A-1").Vrr);
        lock (screen.Calls) screen.Json = WithVrr(screen.Json, now); // changed in KDE since

        using var ui = new UiThreadStandIn();
        await ui.RunAsync(async () =>
        {
            var cog = BfiPresenterSettingsDialog.Build(fx.Vm, fx.Vm.Bfi.StateFor(fx.Vm));
            var line = cog.Prepare().GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Name == "BfiCheckVrr");
            Assert.StartsWith("Reading Adaptive Sync from KDE Plasma", line.Text); // check it yourself, never the cached verdict
            Assert.Contains("cogWarning", line.Classes);

            await Task.WhenAll(cog.Pending);

            Assert.StartsWith(verdict, line.Text);
            Assert.Equal(ok, line.Classes.Contains("cogNote"));
            Assert.Equal(!ok, line.Classes.Contains("cogWarning"));
            return true;
        });
    }

    // r2 S6: a fresh read that fails leaves "check it yourself", never the verdict from the outputs read at start-up.
    [Fact]
    public async Task BfiCog_AdaptiveSync_WhenTheFreshReadFails_SaysToCheckIt()
    {
        var (fx, screen, _) = await StartAsync();
        using var __ = fx;
        lock (screen.Calls) screen.Json = WithVrr(screen.Json, VrrPolicy.Never);
        await fx.Vm.DriverDisplays.ReadOutputsAsync();
        lock (screen.Calls) screen.Json = "kscreen-doctor: no backend";

        using var ui = new UiThreadStandIn();
        await ui.RunAsync(async () =>
        {
            var cog = BfiPresenterSettingsDialog.Build(fx.Vm, fx.Vm.Bfi.StateFor(fx.Vm));
            var line = cog.Prepare().GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Name == "BfiCheckVrr");
            await Task.WhenAll(cog.Pending);

            Assert.StartsWith("RHI can't read Adaptive Sync here", line.Text);
            Assert.Contains("cogWarning", line.Classes);
            return true;
        });
    }
}
