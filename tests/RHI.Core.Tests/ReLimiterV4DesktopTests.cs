using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Desktop.Views;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Hdr;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// #359 (upstream 2.9.6.10): the ReLimiter ⚙ › Version section, the v4 install notices and Settings › Components ›
/// ReLimiter's new rows (the five keys, Auto VRR and the exact-rate VRR caps, Pacing preference, Driver FPS limit on
/// install, Save to global relimiter.ini), headless.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class ReLimiterV4DesktopTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-relimiter-v4-{Guid.NewGuid():N}");
    private bool _nvidia = true;

    public ReLimiterV4DesktopTests() => UiLocalizationService.Apply("en-US");

    public void Dispose()
    {
        UiLocalizationService.Apply("en-US");
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private DetectedGame Game(string name, GraphicsApi api = GraphicsApi.DirectX12)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        var exe = Path.Combine(dir, name + ".exe");
        File.WriteAllBytes(exe, [0x4D, 0x5A]);
        return new DetectedGame
        {
            Name = name, InstallPath = dir, ExecutablePath = exe, BinaryDirectory = dir, Source = "Steam", Runner = "Proton",
            GraphicsApi = api, LaunchCommand = "steam -applaunch 1", ForcedArchitecture = PeArchitecture.X64
        };
    }

    private async Task<ViewModelFixture> Start(DetectedGame game)
    {
        var fx = await ViewModelFixture.StartAsync([game], nvidiaGpu: () => _nvidia ? new NvidiaGpuFacts(true, false, "NVIDIA GeForce RTX 4080") : NvidiaGpuFacts.None);
        fx.Managed.ReLimiterReleaseSource = _ => Task.FromResult<IReadOnlyList<GitHubReleaseAssets>>(
        [
            new("v4.1.15", false, ["relimiter.addon32", "relimiter.addon64"]),
            new("v4.0.0", false, ["relimiter.addon64"]),
            new("v3.3.5", false, ["relimiter.addon32", "relimiter.addon64"]),
            new("v3.3.0", false, ["relimiter.addon64"])
        ]);
        fx.Vm.SelectedGame = fx.Vm.AllLibraryGames.Single(g => g.Name == game.Name);
        await fx.WhenSelectionProbeIdleAsync(TimeSpan.FromSeconds(60));
        return fx;
    }

    private static async Task<(CogDialog Cog, Control Body)> VersionCog(ViewModelFixture fx)
    {
        var cog = ComponentIniDialog.Build(fx.Vm, ManagedComponentKind.ReLimiter, "ReLimiter", _ => null);
        var body = cog.Prepare();
        await Task.WhenAll(cog.Pending);
        return (cog, body);
    }

    private static T Named<T>(Control body, string name) where T : Control
        => body.GetLogicalDescendants().OfType<T>().Single(c => c.Name == name);

    private static void Record(ViewModelFixture fx, DetectedGame game, ManagedComponentKind kind, string version)
        => fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = kind,
            BinaryDirectory = game.BinaryDirectory!, Version = version
        });

    [Fact]
    public async Task VersionSection_OnAnNvidiaCard_ListsAutomaticV4V3AndTheReleases_AndAPickIsKeptForTheInstall()
    {
        using var ui = new UiThreadStandIn();
        await ui.RunAsync(async () =>
        {
            using var fx = await Start(Game("Version Quest"));
            var (cog, body) = await VersionCog(fx);

            var combo = Named<ComboBox>(body, "ReLimiterVersion");
            Assert.True(combo.IsEnabled);
            Assert.Equal(["Automatic", "v4 (latest)", "v3 (final)", "v4.1.15", "v4.0.0", "v3.3.5", "v3.3.0"], combo.ItemsSource!.Cast<string>());
            Assert.Equal(0, combo.SelectedIndex);
            Assert.Equal("ReLimiter isn't installed on this game. The version you pick is used when you install it.",
                Named<TextBlock>(body, "ReLimiterVersionInstalled").Text);
            Assert.Equal("Automatic gives this game ReLimiter v4.", Named<TextBlock>(body, "ReLimiterVersionNote").Text);
            Assert.False(Named<TextBlock>(body, "ReLimiterVersionWarning").IsVisible);
            // Upstream's order: Version first, then Update All and Files.
            var headers = body.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text?.ToUpperInvariant()).ToList();
            Assert.InRange(headers.IndexOf("VERSION"), 0, headers.IndexOf("FILES") - 1);

            combo.SelectedIndex = 2; // v3 (final)
            await Until(() => cog.StatusText.Length > 0 && combo.IsEnabled, "the pick is reported and the list read again");
            Assert.Equal("v3 (final)", combo.SelectedItem);
            Assert.Equal("This game will get ReLimiter v3 when you install ReLimiter.", cog.StatusText);
            Assert.Equal("3", fx.Managed.GetReLimiterMajorChoice(fx.Vm.SelectedGame!));
            Assert.Equal(("v3.3.5", (string?)null), await fx.Managed.ReLimiterInstallTagAsync(fx.Vm.SelectedGame!));

            combo.SelectedIndex = combo.ItemsSource!.Cast<string>().ToList().IndexOf("v4.0.0");
            await Until(() => fx.Managed.GetReLimiterPin(fx.Vm.SelectedGame!) == "v4.0.0", "the release is pinned");
            Assert.Null(fx.Managed.GetReLimiterMajorChoice(fx.Vm.SelectedGame!));
        return true;
        });
    }

    [Fact]
    public async Task VersionSection_WithoutAnNvidiaCard_OffersOnlyV3_AndAV4GameGetsSwitchToV3()
    {
        using var ui = new UiThreadStandIn();
        await ui.RunAsync(async () =>
        {
            _nvidia = false;
            using var fx = await Start(Game("No Card Quest"));
            Record(fx, fx.Vm.SelectedGame!, ManagedComponentKind.ReLimiter, "4.1.15");
            var (_, body) = await VersionCog(fx);

            Assert.Equal(["Automatic", "v3 (final)", "v3.3.5", "v3.3.0"], Named<ComboBox>(body, "ReLimiterVersion").ItemsSource!.Cast<string>());
            Assert.Equal("ReLimiter v4 needs an NVIDIA graphics card. This game stays on v3.", Named<TextBlock>(body, "ReLimiterVersionNote").Text);
            Assert.Equal("Installed: v4.1.15", Named<TextBlock>(body, "ReLimiterVersionInstalled").Text);
            var warning = Named<TextBlock>(body, "ReLimiterVersionWarning");
            Assert.True(warning.IsVisible);
            Assert.StartsWith("This game has ReLimiter v4, which won't work here: ReLimiter v4 needs an NVIDIA graphics card.", warning.Text);
            Assert.True(((Control)Named<Button>(body, "ReLimiterSwitchToV3").Parent!).IsVisible);
        return true;
        });
    }

    [Fact]
    public async Task VersionSection_A32BitGame_GetsOnly32BitReleases_AndTheDx11Notes()
    {
        using var ui = new UiThreadStandIn();
        await ui.RunAsync(async () =>
        {
            var game = Game("Old Quest", GraphicsApi.DirectX11);
            game.ForcedArchitecture = PeArchitecture.X86;
            using var fx = await Start(game);
            var (_, body) = await VersionCog(fx);

            Assert.Equal(["Automatic", "v4 (latest)", "v3 (final)", "v4.1.15", "v3.3.5"], Named<ComboBox>(body, "ReLimiterVersion").ItemsSource!.Cast<string>());
            Assert.Equal("ReLimiter v4 is untested in 32-bit games; it gives them a plain frame rate cap. If it doesn't work well, pick v3 here.",
                Named<TextBlock>(body, "ReLimiterVersionNote").Text);
        return true;
        });
    }

    [Fact]
    public async Task Dmfg_ShowsInTheCog_AndWarnsBeforeEveryV4Install_TheModsNoticeOnlyUntilDismissed()
    {
        using var ui = new UiThreadStandIn();
        await ui.RunAsync(async () =>
        {
            using var fx = await Start(Game("Dmfg Quest"));
            var game = fx.Vm.SelectedGame!;
            fx.Vm.LibraryStateForUiLogic.HdrProfiles[LinuxGameLibraryStore.GameKey(game)] =
                new LinuxHdrGameProfile { Nvidia = new NvidiaGameSettings { FrameGenerationMode = NvidiaFrameGenerationModes.Dynamic } };
            Record(fx, game, ManagedComponentKind.MfgAdaUnlock, "1.0");
            var asked = new List<DismissibleNotice>();
            fx.Vm.ConfirmDismissibleAsync = notice =>
            {
                asked.Add(notice);
                return Task.FromResult(new DismissibleNoticeAnswer(true, DontShowAgain: true));
            };

            var (_, body) = await VersionCog(fx);
            Assert.True(Named<TextBlock>(body, "ReLimiterVersionDmfg").IsVisible);

            Assert.True(await fx.Vm.InstallNotices.ConfirmBeforeInstallAsync(game, ManagedComponentKind.ReLimiter, "ReLimiter"));
            Assert.Equal(["UlDmfgWarning", InstallNoticePresenter.ReLimiterMfgModsKey], asked.Select(n => n.Key));
            Assert.False(asked[0].Dismissible);
            Assert.False(DismissibleNoticeView.Build(asked[0], _ => { }).DontShow.IsVisible);
            Assert.Equal("Install anyway", asked[0].AcceptText);

            asked.Clear();
            Assert.True(await fx.Vm.InstallNotices.ConfirmBeforeInstallAsync(game, ManagedComponentKind.ReLimiter, "ReLimiter"));
            Assert.Equal(["UlDmfgWarning"], asked.Select(n => n.Key)); // the mods notice was dismissed; DMFG asks every time

            // A v3 install (the game's choice) asks nothing.
            fx.Managed.SetReLimiterVersion(game, "3", null);
            asked.Clear();
            Assert.True(await fx.Vm.InstallNotices.ConfirmBeforeInstallAsync(game, ManagedComponentKind.ReLimiter, "ReLimiter"));
            Assert.Empty(asked);
        return true;
        });
    }

    // r1 S3: picking v4 in the ⚙ of a game with ReLimiter v3 asks the v4 notices first; Cancel changes nothing.
    [Fact]
    public async Task VersionPick_OfV4_AsksTheDmfgQuestion_AndCancelKeepsV3AndTheOldChoice()
    {
        using var ui = new UiThreadStandIn();
        await ui.RunAsync(async () =>
        {
            using var fx = await Start(Game("Pick Quest"));
            var game = fx.Vm.SelectedGame!;
            fx.Managed.SetReLimiterVersion(game, "3", null);
            Record(fx, game, ManagedComponentKind.ReLimiter, "3.3.5");
            fx.Vm.LibraryStateForUiLogic.HdrProfiles[LinuxGameLibraryStore.GameKey(game)] =
                new LinuxHdrGameProfile { Nvidia = new NvidiaGameSettings { FrameGenerationMode = NvidiaFrameGenerationModes.Dynamic } };
            var asked = new List<string>();
            fx.Vm.ConfirmDismissibleAsync = notice =>
            {
                asked.Add(notice.Key);
                return Task.FromResult(new DismissibleNoticeAnswer(false, false));
            };
            var view = fx.Vm.ReLimiterVersion.View((await fx.Vm.ReLimiterVersion.LoadAsync())!);

            var (success, line) = await fx.Vm.ReLimiterVersion.ApplyAsync(view.Items.Single(i => i.Choice == "4"));

            Assert.False(success);
            Assert.Equal(["UlDmfgWarning"], asked);
            Assert.Equal("ReLimiter installation cancelled.", line);
            Assert.Equal("3", fx.Managed.GetReLimiterMajorChoice(game));
            Assert.Equal("3.3.5", fx.Managed.ReLimiterInstalledVersion(game));
            return true;
        });
    }

    // w15/reshade S2: the ⚙'s version switch goes through the one confirmation of every user-started install: Valve
    // Anti-Cheat first, then the v4 notices, each asked once; Cancel at any of them installs nothing and keeps the choice.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VersionPick_OfV4_GoesThroughTheOneInstallConfirmation_EachQuestionOnce_AndCancelInstallsNothing(bool cancelAtVac)
    {
        using var ui = new UiThreadStandIn();
        await ui.RunAsync(async () =>
        {
            using var fx = await Start(Game("Vac Pick Quest"));
            var game = fx.Vm.SelectedGame!;
            game.Vac = GameVacStatus.Yes;
            fx.Managed.SetReLimiterVersion(game, "3", null);
            Record(fx, game, ManagedComponentKind.ReLimiter, "3.3.5");
            fx.Vm.LibraryStateForUiLogic.HdrProfiles[LinuxGameLibraryStore.GameKey(game)] =
                new LinuxHdrGameProfile { Nvidia = new NvidiaGameSettings { FrameGenerationMode = NvidiaFrameGenerationModes.Dynamic } };
            var asked = new List<string>();
            fx.Vm.ConfirmDismissibleAsync = notice =>
            {
                asked.Add(notice.Key.Split('|')[0]);
                var accept = !cancelAtVac && notice.Key.StartsWith("VacWarningDismissed", StringComparison.Ordinal);
                return Task.FromResult(new DismissibleNoticeAnswer(accept, false));
            };
            var view = fx.Vm.ReLimiterVersion.View((await fx.Vm.ReLimiterVersion.LoadAsync())!);

            var (success, line) = await fx.Vm.ReLimiterVersion.ApplyAsync(view.Items.Single(i => i.Choice == "4"));

            Assert.False(success);
            Assert.Equal(cancelAtVac ? ["VacWarningDismissed"] : ["VacWarningDismissed", "UlDmfgWarning"], asked);
            Assert.Equal("ReLimiter installation cancelled.", line);
            Assert.Equal("3", fx.Managed.GetReLimiterMajorChoice(game));
            Assert.Equal("3.3.5", fx.Managed.ReLimiterInstalledVersion(game));
            return true;
        });
    }

    [Fact]
    public async Task SettingsRows_HaveUpstreamsNewRows_AutoVrrAndExactCaps_AndSaveToGlobalWritesOnlyTheTemplate()
    {
        using var fx = await Start(Game("Settings Quest"));
        var settings = fx.Vm.IniPresets.SavedSettings();
        var rows = new ReLimiterSettingsRows(settings, fx.Vm.IniPresets, _ => { }, [239.96]);
        var body = rows.Control;

        var fps = Named<ComboBox>(body, "ReLimiterTargetFps");
        var fpsItems = fps.ItemsSource!.Cast<object>().Select(o => o.ToString()).ToList();
        Assert.Equal("Auto VRR", fpsItems[0]);
        Assert.Contains("223 FPS · 240 Hz VRR", fpsItems);
        Assert.Contains("188 FPS · 200 Hz VRR", fpsItems);
        foreach (var key in new[] { "prev_key", "next_key", "position_cycle_key", "blackout_key", "oled_care_key" })
            Assert.NotNull(Named<TextBox>(body, "ReLimiterKey_" + key));
        Assert.Equal(["Lower latency", "Balanced", "Smoother"], Named<ComboBox>(body, "ReLimiterPacing").ItemsSource!.Cast<object>().Select(o => o.ToString()));
        Assert.Equal(["Turn off", "Leave alone"], Named<ComboBox>(body, "ReLimiterDriverFps").ItemsSource!.Cast<object>().Select(o => o.ToString()));
        var labels = body.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.True(labels.IndexOf("Overlay key") < labels.IndexOf("Previous OSD preset"));
        Assert.True(labels.IndexOf("OLED Care") < labels.IndexOf("Target FPS"));
        Assert.True(labels.IndexOf("DLSS hooks") < labels.IndexOf("Pacing preference (v4)"));
        Assert.True(labels.IndexOf("Pacing preference (v4)") < labels.IndexOf("Driver FPS limit on install"));

        Named<ComboBox>(body, "ReLimiterPacing").SelectedIndex = 2; // Smoother
        rows.ReadInto(settings);
        settings.ReLimiterPresetKeys["blackout_key"] = "Ctrl+F3";
        var game = fx.Vm.SelectedGame!;
        File.WriteAllText(Path.Combine(game.BinaryDirectory!, "relimiter.ini"), "[FrameLimiter]\nmine=1\n");
        Record(fx, game, ManagedComponentKind.ReLimiter, "4.1.15");
        var line = fx.Vm.IniPresets.SaveReLimiterToTemplate(settings);

        Assert.StartsWith("Saved to the global relimiter.ini at ", line);
        var template = File.ReadAllText(Path.Combine(fx.Vm.IniPresets.TemplatesFolder, "relimiter.ini"));
        Assert.Contains("pacing_preference=smooth", template);
        Assert.Contains("blackout_key=Ctrl+F3", template);
        Assert.Equal("[FrameLimiter]\nmine=1\n", File.ReadAllText(Path.Combine(game.BinaryDirectory!, "relimiter.ini")));
    }

    [Fact]
    public async Task SettingsRows_ShowWhatTheGlobalRelimiterIniHolds()
    {
        using var fx = await Start(Game("Template Quest"));
        Directory.CreateDirectory(fx.Vm.IniPresets.TemplatesFolder);
        File.WriteAllText(Path.Combine(fx.Vm.IniPresets.TemplatesFolder, "relimiter.ini"),
            "[FrameLimiter]\nosd_toggle_key=Ctrl+Keypad5\ntarget_fps=116\npacing_preference=latency\nosd_preset_prev_key=Keypad2\nshared_presets=1\n");
        var settings = fx.Vm.IniPresets.SavedSettings();

        fx.Vm.IniPresets.SyncReLimiterFromTemplate(settings);

        Assert.Equal("Ctrl+Keypad5", settings.ReLimiterOsdHotkey);
        Assert.Equal(116, settings.ReLimiterTargetFps);
        Assert.Equal("latency", settings.ReLimiterPacingPreference);
        Assert.Equal("Keypad2", settings.ReLimiterPresetKeys["prev_key"]);
        Assert.True(settings.ReLimiterSharedPresets);
        Assert.Equal("latency", fx.Vm.IniPresets.SavedSettings().ReLimiterPacingPreference); // saved
        var rows = new ReLimiterSettingsRows(settings, fx.Vm.IniPresets, _ => { });
        Assert.Equal("Keypad2", Named<TextBox>(rows.Control, "ReLimiterKey_prev_key").Text);
        Assert.Equal("Lower latency", Named<ComboBox>(rows.Control, "ReLimiterPacing").SelectedItem?.ToString());
    }

    private static async Task Until(Func<bool> done, string what)
    {
        for (var i = 0; i < 200 && !done(); i++) await Task.Delay(25);
        Assert.True(done(), what);
    }
}

/// <summary>#360: BFI Presenter's Extras row (Motion Clarity) and its ⚙, headless.</summary>
[Collection(UiLanguageCollection.Name)]
public sealed class BfiPresenterDesktopTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-bfi-ui-{Guid.NewGuid():N}");

    public BfiPresenterDesktopTests() => UiLocalizationService.Apply("en-US");

    public void Dispose()
    {
        UiLocalizationService.Apply("en-US");
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private DetectedGame Game(string name, GraphicsApi api)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        var exe = Path.Combine(dir, name + ".exe");
        File.WriteAllBytes(exe, [0x4D, 0x5A]);
        return new DetectedGame
        {
            Name = name, InstallPath = dir, ExecutablePath = exe, BinaryDirectory = dir, Source = "Manual", Runner = "Proton",
            GraphicsApi = api, LaunchCommand = "umu-run " + name + ".exe", ForcedArchitecture = PeArchitecture.X64
        };
    }

    private static T Named<T>(Control body, string name) where T : Control
        => body.GetLogicalDescendants().OfType<T>().Single(c => c.Name == name);

    [Fact]
    public async Task Row_InMotionClarity_OffersInstall_AndAVulkanGameSaysWhy()
    {
        using var fx = await ViewModelFixture.StartAsync([Game("Strobe Quest", GraphicsApi.DirectX12), Game("Vulkan Quest", GraphicsApi.Vulkan)]);
        fx.Vm.SelectedGame = fx.Vm.AllLibraryGames.Single(g => g.Name == "Strobe Quest");
        await fx.WhenSelectionProbeIdleAsync(TimeSpan.FromSeconds(60));
        var row = new BfiPresenterRow { DataContext = fx.Vm };
        row.Sync();

        Assert.True(row.IsVisible);
        Assert.Equal("Motion Clarity", Named<TextBlock>(row, "BfiGroup").Text);
        Assert.Equal("Ready", Named<TextBlock>(row, "BfiStatus").Text);
        Assert.True(Named<Button>(row, "BfiInstall").IsVisible);
        Assert.True(Named<Button>(row, "BfiInstall").IsEnabled);
        Assert.False(Named<Button>(row, "BfiRemove").IsVisible);

        var vulkan = fx.Vm.Bfi.StateFor(fx.Vm.AllLibraryGames.Single(g => g.Name == "Vulkan Quest"), idle: true);
        Assert.Equal("Not available in this game", vulkan.Status);
        Assert.StartsWith("This is a Vulkan game. BFI Presenter's Vulkan layer is a Windows DLL", vulkan.Refusal);
        Assert.False(vulkan.CanAct);
    }

    // r1 R5 (upstream ShowBfiInstallDialogAsync): before every install, flicker with Ctrl+Shift+B, anti-cheat, where it
    // goes and, for DirectX 11 and 9, borderless or windowed; shown every time, Cancel installs nothing.
    [Theory]
    [InlineData(GraphicsApi.DirectX11, true)]
    [InlineData(GraphicsApi.DirectX12, false)]
    public async Task Install_AsksUpstreamsNotesFirst_EveryTime(GraphicsApi api, bool borderless)
    {
        using var fx = await ViewModelFixture.StartAsync([Game("Notice Quest", api)]);
        var game = fx.Vm.AllLibraryGames.Single();
        var asked = new List<DismissibleNotice>();
        fx.Vm.ConfirmDismissibleAsync = notice =>
        {
            asked.Add(notice);
            return Task.FromResult(new DismissibleNoticeAnswer(false, true));
        };

        Assert.False(await fx.Vm.InstallNotices.ConfirmBeforeInstallAsync(game, ManagedComponentKind.BfiPresenter, "BFI Presenter"));
        Assert.False(await fx.Vm.InstallNotices.ConfirmBeforeInstallAsync(game, ManagedComponentKind.BfiPresenter, "BFI Presenter"));

        Assert.Equal(2, asked.Count); // not dismissible: asked again
        var notice = asked[0];
        Assert.False(notice.Dismissible);
        Assert.Equal("Install BFI Presenter", notice.Title);
        var text = string.Join("\n", notice.Paragraphs);
        Assert.Contains("Ctrl+Shift+B turns the strobe off while playing.", text);
        Assert.Contains("can count as cheating in online games with anti-cheat", text);
        Assert.Contains("BFI Presenter goes next to ReShade as BFIPresenter.addon64.", text);
        Assert.Equal(borderless, text.Contains("Use borderless or windowed mode", StringComparison.Ordinal));
        Assert.Equal("BFI Presenter installation cancelled.", fx.Vm.StatusText);
    }

    // w15/reshade S2: the row's Install goes through the one confirmation: Valve Anti-Cheat, then BFI's notes, each once;
    // Cancel at either installs nothing (no ReShade either, which the install would have added first).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RowInstall_GoesThroughTheOneInstallConfirmation_EachQuestionOnce_AndCancelInstallsNothing(bool cancelAtVac)
    {
        using var fx = await ViewModelFixture.StartAsync([Game("Vac Strobe Quest", GraphicsApi.DirectX12)]);
        var game = fx.Vm.AllLibraryGames.Single();
        fx.Vm.SelectedGame = game;
        await fx.WhenSelectionProbeIdleAsync(TimeSpan.FromSeconds(60));
        game = fx.Vm.SelectedGame!;
        game.Vac = GameVacStatus.Yes;
        var asked = new List<string>();
        fx.Vm.ConfirmDismissibleAsync = notice =>
        {
            asked.Add(notice.Key.Split('|')[0]);
            var accept = !cancelAtVac && notice.Key.StartsWith("VacWarningDismissed", StringComparison.Ordinal);
            return Task.FromResult(new DismissibleNoticeAnswer(accept, false));
        };

        await fx.Vm.Bfi.InstallAsync(fx.Vm);

        Assert.Equal(cancelAtVac ? ["VacWarningDismissed"] : ["VacWarningDismissed", "BfiPresenterInstall"], asked);
        Assert.StartsWith("BFI Presenter installation cancelled.", fx.Vm.StatusText); // (the offline fixture's notice may follow)
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.BfiPresenter));
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.ReShade));
        Assert.Empty(Directory.GetFiles(game.BinaryDirectory!, "*.addon*"));
    }

    // r1 R6: the Adaptive Sync check reads KWin's per-monitor policy; unreadable is "check it yourself", never a pass.
    [Fact]
    public void AdaptiveSyncCheck_ReadsKWinsPolicyPerMonitor()
    {
        static RHI.Platform.Linux.Displays.KScreenOutput Output(string name, bool enabled, bool capable, RHI.Platform.Linux.Displays.VrrPolicy vrr)
            => new() { Id = name.Length, Name = name, Enabled = enabled, Connected = true, VrrCapable = capable, Vrr = vrr };
        var never = RHI.Platform.Linux.Displays.VrrPolicy.Never;
        var auto = RHI.Platform.Linux.Displays.VrrPolicy.Automatic;

        var off = BfiPresenterChecks.AdaptiveSync(kde: true, [Output("DP-1", true, true, never), Output("HDMI-A-1", true, false, auto), Output("DP-2", false, true, auto)]);
        Assert.True(off.Ok);
        Assert.Equal("Adaptive Sync is off on every monitor, so the refresh rate stays fixed.", off.Text);

        var on = BfiPresenterChecks.AdaptiveSync(kde: true, [Output("DP-1", true, true, auto), Output("DP-3", true, true, never)]);
        Assert.False(on.Ok);
        Assert.StartsWith("Adaptive Sync is on for DP-1.", on.Text);

        foreach (var unknown in new[] { BfiPresenterChecks.AdaptiveSync(kde: false, []), BfiPresenterChecks.AdaptiveSync(kde: true, []) })
        {
            Assert.False(unknown.Ok);
            Assert.StartsWith("RHI can't read Adaptive Sync here", unknown.Text);
        }
    }

    // r1 R2 (the ⚙ rule): Fix saves through vm.SelectedGame, never the game captured when the ⚙ was built.
    [Fact]
    public async Task Cog_Fix_SavesThroughTheSelectedGame_NotTheOneCapturedWhenItOpened()
    {
        using var fx = await ViewModelFixture.StartAsync([Game("Strobe A", GraphicsApi.DirectX11), Game("Strobe B", GraphicsApi.DirectX11)]);
        var (a, b) = (fx.Vm.AllLibraryGames.Single(g => g.Name == "Strobe A"), fx.Vm.AllLibraryGames.Single(g => g.Name == "Strobe B"));
        fx.Vm.SelectedGame = a;
        await fx.WhenSelectionProbeIdleAsync(TimeSpan.FromSeconds(60));
        var settings = fx.Settings.Load();
        settings.GlobalFpsLimit = 138;
        fx.Vm.Settings.SaveLinuxSettings(settings);
        var body = BfiPresenterSettingsDialog.Build(fx.Vm, fx.Vm.Bfi.StateFor(fx.Vm)).Prepare();

        fx.Vm.SelectedGame = b; // what a save that replaces the game's instance, or a new selection, leaves behind
        Named<Button>(body, "BfiFixFps").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        var limits = fx.Library.Load().FpsLimits ?? [];
        Assert.Equal(0u, limits[LinuxGameLibraryStore.GameKey(b)]);
        Assert.False(limits.ContainsKey(LinuxGameLibraryStore.GameKey(a)));
    }

    [Fact]
    public async Task Cog_WhenInstalled_ChecksTheFpsLimit_AndFixSetsThisGamesLimitOff()
    {
        using var fx = await ViewModelFixture.StartAsync([Game("Strobe Quest", GraphicsApi.DirectX11)]);
        var game = fx.Vm.AllLibraryGames.Single();
        fx.Vm.SelectedGame = game;
        await fx.WhenSelectionProbeIdleAsync(TimeSpan.FromSeconds(60));
        var addon = Path.Combine(game.BinaryDirectory!, "BFIPresenter.addon64");
        File.WriteAllText(addon, "add-on");
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.BfiPresenter,
            BinaryDirectory = game.BinaryDirectory!, Version = "1.0.71", Files = [new LinuxDeployedFile { Path = addon, Sha256 = RHI.Core.Deployment.FileHash.Sha256Hex(addon) }]
        });
        var settings = fx.Settings.Load();
        settings.GlobalFpsLimit = 138;
        fx.Vm.Settings.SaveLinuxSettings(settings);
        var row = new BfiPresenterRow { DataContext = fx.Vm };
        row.Sync();
        Assert.Equal("v1.0.71", Named<TextBlock>(row, "BfiStatus").Text);
        Assert.True(Named<Button>(row, "BfiSettings").IsVisible);

        var cog = BfiPresenterSettingsDialog.Build(fx.Vm, fx.Vm.Bfi.StateFor(fx.Vm));
        var body = cog.Prepare();
        Assert.StartsWith("This game's FPS limit (138 FPS", Named<TextBlock>(body, "BfiCheckFps").Text);
        Assert.NotNull(Named<ComboBox>(body, "UpdateAll" + ManagedComponentKind.BfiPresenter));
        Named<Button>(body, "BfiFixFps").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Null(fx.Vm.FrameRateLimitFor(game));
        Assert.Equal(0u, fx.Library.Load().FpsLimits![LinuxGameLibraryStore.GameKey(game)]);
        Assert.Equal("No FPS limit acts on this game.",
            Named<TextBlock>(BfiPresenterSettingsDialog.Build(fx.Vm, fx.Vm.Bfi.StateFor(fx.Vm)).Prepare(), "BfiCheckFps").Text);
    }
}
