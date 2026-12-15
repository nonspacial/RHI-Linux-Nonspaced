using System.Text.Json.Nodes;
using RHI.CliProtocol;
using RHI.Core.Models;
using RHI.Desktop.Cli;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>#329 review round 2: rules rhi-cli requests keep, each failing on a2b599fe.</summary>
[Collection(UiLanguageCollection.Name)] // sets RHI's UI language (process-wide)
public sealed class CliRound2Tests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-cli-r2-").FullName;
    private readonly string _run = ShortTempDir.Create("r2-");
    private string SocketPath => Path.Combine(_run, "rhi-linux", ControlSocket.SocketFileName);

    public void Dispose()
    {
        foreach (var dir in new[] { _root, _run })
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    private DetectedGame WineGame(string name, string store = "Heroic")
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, "games", name)).FullName;
        var exe = Path.Combine(bin, "Game.exe");
        PeArchitectureDetectorTests.WritePe(exe, 0x8664);
        var prefix = Directory.CreateDirectory(Path.Combine(_root, "prefixes", name, "drive_c")).Parent!.FullName;
        return new DetectedGame { Name = name, InstallPath = bin, BinaryDirectory = bin, ExecutablePath = exe, Runner = "Proton", Source = store, GraphicsApi = GraphicsApi.DirectX11, PrefixPath = prefix };
    }

    private sealed class RunningProbe : IGameRunningProbe
    {
        public volatile bool Running;
        public bool IsRunning(DetectedGame game) => Running;
    }

    private async Task<(ViewModelFixture Fx, ControlService Service)> StartAsync(DetectedGame[] games, Action<LinuxGameLibraryStore>? seed = null,
        IGameRunningProbe? runningProbe = null, RHI.Platform.Linux.Hdr.LinuxHdrLaunchProfileService? hdrProfiles = null)
    {
        UiLocalizationService.Apply("en-US");
        var fx = await ViewModelFixture.StartAsync(games, seed: seed, runningProbe: runningProbe, hdrProfiles: hdrProfiles);
        var service = new ControlService(fx.Vm, SocketPath, run => run());
        Assert.True(service.Listening);
        return (fx, service);
    }

    private async Task<ControlReply> Send(string command, string? game = null, string? component = null, string? value = null, Dictionary<string, string>? options = null)
        => (await ControlSocketClient.RequestAsync(new ControlRequest(ControlPipe.ProtocolVersion, command, game, null, component, value, options),
            TimeSpan.FromSeconds(2), new CancellationTokenSource(TimeSpan.FromSeconds(60)).Token, SocketPath))!;

    // ── S16 ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task S16_ResetFolder_ResetsOnlyTheFolder_AndKeepsTheGamesOtherEdits()
    {
        var game = WineGame("Edited Game");
        var moved = Directory.CreateDirectory(Path.Combine(_root, "elsewhere", "Edited Game")).FullName;
        PeArchitectureDetectorTests.WritePe(Path.Combine(moved, "Game.exe"), 0x8664);
        var key = LinuxGameLibraryStore.GameKey(game);
        var (fx, service) = await StartAsync([game], seed: library =>
        {
            var state = library.Load(out var unreadable);
            state.GameEdits[key] = new LinuxGameEditOverride
            {
                PatchExecutablePath = Path.Combine(moved, "Game.exe"), GameRootPath = moved, BinaryDirectory = moved,
                LaunchCommand = "gamemoderun %command%", DisplayName = "My Name", WikiName = "Wiki Name", Architecture = PeArchitecture.X64,
            };
            library.Save(state);
        });
        using var _ = fx;
        using var __ = service;
        Assert.Equal(moved, fx.Vm.AllLibraryGames.Single().InstallPath);

        var reply = await Send("game-reset-folder", "My Name");

        Assert.True(reply.Ok, reply.Error?.Message);
        Assert.True(reply.Result!["changed"]!.GetValue<bool>());
        var edit = fx.Library.Load(out var _).GameEdits[key];
        Assert.False(edit.HasPatchTarget);
        Assert.Equal("gamemoderun %command%", edit.LaunchCommand);
        Assert.Equal("My Name", edit.DisplayName);
        Assert.Equal("Wiki Name", edit.WikiName);
        Assert.Equal(PeArchitecture.X64, edit.Architecture);
        Assert.Equal(game.InstallPath, fx.Vm.AllLibraryGames.Single().InstallPath);
    }

    [Fact]
    public async Task S16_ResetFolder_OfAGameWithNoFolderOverride_IsUnchanged()
    {
        var game = WineGame("Plain Game");
        var key = LinuxGameLibraryStore.GameKey(game);
        var (fx, service) = await StartAsync([game], seed: library =>
        {
            var state = library.Load(out var unreadable);
            state.GameEdits[key] = new LinuxGameEditOverride { LaunchCommand = "gamemoderun %command%" };
            library.Save(state);
        });
        using var _ = fx;
        using var __ = service;

        var reply = await Send("game-reset-folder", "Plain Game");

        Assert.True(reply.Ok, reply.Error?.Message);
        Assert.False(reply.Result!["changed"]!.GetValue<bool>());
        Assert.Equal("gamemoderun %command%", fx.Library.Load(out var _).GameEdits[key].LaunchCommand);
    }

    // ── S17 ──────────────────────────────────────────────────────────────────

    private static void SeedRecords(ViewModelFixture fx, DetectedGame game, bool refusedReLimiter)
    {
        var key = LinuxDeploymentRecordStore.GameKey(fx.Vm.AllLibraryGames.Single(g => g.Name == game.Name));
        if (refusedReLimiter)
        {
            // A ReLimiter file changed outside RHI: its removal guard refuses it (RHI never deletes a file it didn't write)
            var addon = Path.Combine(game.InstallPath, "relimiter.addon64");
            File.WriteAllText(addon, "changed by the user");
            fx.Records.Upsert(new LinuxDeploymentRecord
            {
                GameKey = key, GameName = game.Name, Component = ManagedComponentKind.ReLimiter, BinaryDirectory = game.InstallPath,
                Files = [new LinuxDeployedFile { Path = addon, Sha256 = new string('0', 64) }],
            });
        }
        // A DLSS swap: the game's own DLL swapped in place, never "uninstalled"
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = key, GameName = game.Name, Component = ManagedComponentKind.Dlss, BinaryDirectory = game.InstallPath, Files = [],
        });
    }

    [Fact]
    public async Task S17_RemoveUninstallingComponents_RefusesARunningGame()
    {
        var probe = new RunningProbe { Running = true };
        var game = WineGame("Busy Game");
        var (fx, service) = await StartAsync([game], runningProbe: probe);
        using var _ = fx;
        using var __ = service;
        SeedRecords(fx, game, refusedReLimiter: false);

        var reply = await Send("game-remove", "Busy Game", options: new() { ["uninstall-components"] = "true" });

        Assert.Equal(ControlErrorCodes.Refused, reply.Error!.Code);
        Assert.Contains(fx.Vm.AllLibraryGames, g => g.Name == "Busy Game");
    }

    [Fact]
    public async Task S17_ARemovalThatFails_KeepsTheGame_AndSaysWhatStayed()
    {
        var game = WineGame("Kept Game");
        var (fx, service) = await StartAsync([game, WineGame("Other")]);
        using var _ = fx;
        using var __ = service;
        SeedRecords(fx, game, refusedReLimiter: true);

        var reply = await Send("game-remove", "Kept Game", options: new() { ["uninstall-components"] = "true" });

        Assert.False(reply.Ok);
        Assert.Contains("relimiter", reply.Error!.Message);
        Assert.Contains(fx.Vm.AllLibraryGames, g => g.Name == "Kept Game");
        Assert.DoesNotContain(fx.Library.Load(out var _).RemovedGames ?? [], r => r.Name == "Kept Game");
    }

    [Fact]
    public async Task S17_Uninstalled_ListsOnlyWhatTheRemovalTookOut_NeverADlssSwap()
    {
        var game = WineGame("Swapped Game");
        var (fx, service) = await StartAsync([game, WineGame("Other")]);
        using var _ = fx;
        using var __ = service;
        SeedRecords(fx, game, refusedReLimiter: false);

        var reply = await Send("game-remove", "Swapped Game", options: new() { ["uninstall-components"] = "true" });

        Assert.True(reply.Ok, reply.Error?.Message);
        Assert.Empty(reply.Result!["uninstalled"]!.AsArray());
        Assert.DoesNotContain(reply.Result["leftInFolder"]!.AsArray(), n => n!.GetValue<string>() is "dlss" or "streamline");
    }

    // ── S15 ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task S15_DeletingTheActiveCustomMode_IsASuccess_ThatSaysTheGameWasPutBack()
    {
        var game = WineGame("Custom Game");
        var (fx, service) = await StartAsync([game], hdrProfiles: new RHI.Platform.Linux.Hdr.LinuxHdrLaunchProfileService(
            environment: name => name == "XDG_SESSION_TYPE" ? "wayland" : name == "XDG_CURRENT_DESKTOP" ? "KDE" : null,
            commandExists: name => name == "kscreen-doctor", nvidiaVersion: () => null, nvidiaGpu: () => RHI.Platform.Linux.Hdr.NvidiaGpuFacts.None));
        using var _ = fx;
        using var __ = service;
        var dm = fx.Vm.DisplayModes;
        dm.Enabled = true;
        var shown = fx.Vm.AllLibraryGames.Single();
        dm.CreateCustom(shown);
        await dm.SwitchAsync(shown, RHI.Platform.Linux.DisplayModes.DisplayModeStore.CustomId);
        Assert.True(RHI.Platform.Linux.DisplayModes.DisplayModeStore.IsCustom(dm.Store.ActiveModeId(DisplayModesPresenter.Key(shown))));

        var reply = await Send("display-mode-custom", "Custom Game", options: new() { ["delete"] = "true", ["force"] = "true" });

        Assert.True(reply.Ok, reply.Error?.Message);
        Assert.True(reply.Result!["changed"]!.GetValue<bool>());
        Assert.False(reply.Result["hasCustom"]!.GetValue<bool>());
        Assert.True(reply.Result["restored"]!.GetValue<bool>());
    }

    // ── S7 (app) ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("driver-settings", "reset")]
    [InlineData("launch", "safe-mode")]
    public async Task S7_AMalformedFlag_IsUsage_EvenOnACommandRhiLinuxLacks(string command, string flag)
    {
        var (fx, service) = await StartAsync([WineGame("Flag Game")]);
        using var _ = fx;
        using var __ = service;

        var reply = await Send(command, "Flag Game", options: new() { [flag] = "maybe" });

        Assert.Equal(ControlErrorCodes.Usage, reply.Error!.Code);
    }

    // ── S18 ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task S18_AGlobalF5Default_GetsTheF5Warning_AndTheF5Install_FromRhiCli()
    {
        var requests = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var dir = Directory.CreateDirectory(Path.Combine(_root, "F5 Default Quest")).FullName;
        var prefix = Directory.CreateDirectory(Path.Combine(_root, "F5 Default Quest-pfx")).FullName;
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n");
        var exe = Path.Combine(dir, "F5DefaultQuest.exe");
        File.WriteAllBytes(exe, CacheForeignFileRejectionTests.Pe(0x8664, 4096, 7));
        var game = new DetectedGame
        {
            Name = "F5 Default Quest", Source = "Manual", Runner = "Manual Windows", InstallPath = dir, ExecutablePath = exe, BinaryDirectory = dir,
            PrefixPath = prefix, GraphicsApi = GraphicsApi.DirectX12,
        };
        var facts = NrGpuTestKit.Facts(RHI.Core.Services.RtxGeneration.Rtx40, "610.57.04");
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([game], httpResponse: request =>
        {
            requests.Enqueue(request.RequestUri!.AbsoluteUri);
            return NeuralRenderingGpuViewModelTests.Answer(request);
        }, hdrProfiles: NrGpuTestKit.Hdr(facts), nvidiaGpu: () => facts);
        using var service = new ControlService(fx.Vm, SocketPath, run => run());
        var settings = fx.Vm.Settings.GetLinuxSettingsSnapshot().Settings;
        settings.OptiScalerDefaultVersion = "F5"; // Settings › Components › OptiScaler › Default version; the game has no choice
        fx.Vm.Settings.SaveLinuxSettings(settings);

        var asked = await Send("install", "F5 Default Quest", component: "optiscaler");

        Assert.Equal(ControlErrorCodes.NeedsConfirmation, asked.Error!.Code);
        Assert.Contains("610.57.04", asked.Error.Message);
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.OptiScaler));

        requests.Clear();
        await Send("install", "F5 Default Quest", component: "optiscaler", options: new() { ["force"] = "true" });

        Assert.Contains(requests, url => url == OptiScalerPackageProvider.F5ReleasesApi); // the F5 package, not Stable's
    }

    // ── S2 ───────────────────────────────────────────────────────────────────

    private sealed class CountingDetector : RHI.Core.Services.IGameDetector
    {
        public volatile int Scans;
        public string Name => "counting";
        public Task<IReadOnlyList<DetectedGame>> DetectAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Scans);
            return Task.FromResult<IReadOnlyList<DetectedGame>>([]);
        }
    }

    private sealed class CountingLauncher : RHI.Core.Services.IGameLauncher
    {
        public volatile int Launches;
        public bool CanLaunch(DetectedGame game) => true;
        public Task LaunchAsync(DetectedGame game, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Launches);
            return Task.CompletedTask;
        }
    }

    private Task<ControlReply?> SendRaw(string command, string? game = null, string? component = null, Dictionary<string, string>? options = null)
        => ControlSocketClient.RequestAsync(new ControlRequest(ControlPipe.ProtocolVersion, command, game, null, component, null, options),
            TimeSpan.FromSeconds(2), new CancellationTokenSource(TimeSpan.FromSeconds(60)).Token, SocketPath);

    private static async Task<ControlReply?> Settle(Task<ControlReply?> pending)
    {
        try { return await pending.WaitAsync(TimeSpan.FromSeconds(30)); }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException) { return null; } // the connection may go with the socket
    }

    [Fact]
    public async Task S2_ARefreshWaitingForTheGate_NeverRunsOnceRhiCliIsOff()
    {
        var detector = new CountingDetector();
        var game = WineGame("Gate Game");
        game.ManifestInstallWarnings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["reshade"] = "Warned." };
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([game], detectors: [detector]);
        using var service = new ControlService(fx.Vm, SocketPath, run => run());
        var hold = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        fx.Vm.ControlChangeStartedForTesting = () => { started.TrySetResult(); return hold.Task; };
        var install = SendRaw("install", "Gate Game", component: "reshade", options: new() { ["force"] = "true" });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var scansBefore = detector.Scans;

        var refresh = SendRaw("refresh");
        await Task.Delay(300); // the refresh is now waiting for the gate
        Assert.Null(fx.Vm.SetControlSocketEnabled(false));
        hold.SetResult();
        var reply = await Settle(refresh);
        await Settle(install);
        for (var i = 0; i < 20 && fx.Vm.IsBusy; i++) await Task.Delay(100);
        await Task.Delay(300);

        if (reply is not null) Assert.Contains("stopped listening", reply.Error!.Message);
        Assert.Equal(scansBefore, detector.Scans);
    }

    [Fact]
    public async Task S2_ALaunchStoppedWhileItsGameIsSelected_NeverStartsTheGame()
    {
        var launcher = new CountingLauncher();
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([WineGame("Stopped Game"), WineGame("Other")], launcher: launcher);
        using var service = new ControlService(fx.Vm, SocketPath, run => run());
        fx.Vm.ControlGameSelectedForTesting = () =>
        {
            Assert.Null(fx.Vm.SetControlSocketEnabled(false)); // the Settings row: Off, while the request waits for its game
            return Task.CompletedTask;
        };

        var reply = await Settle(SendRaw("launch", "Stopped Game"));

        if (reply is not null) Assert.Contains("stopped listening", reply.Error!.Message);
        Assert.Equal(0, launcher.Launches);
    }

    // ── S4 ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task S4_AWriteThatStartsWhilePlayPrepares_StopsTheLaunch()
    {
        var launcher = new CountingLauncher();
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([WineGame("Prepared Game")], launcher: launcher);
        var game = fx.Vm.AllLibraryGames.Single();
        fx.Vm.SelectedGame = game;
        await fx.WhenSelectionProbeIdleAsync(TimeSpan.FromSeconds(30));
        IDisposable? writing = null;
        fx.Vm.PlayPreparedForTesting = () => { writing = fx.Vm.ControlWriting(game); return Task.CompletedTask; }; // rhi-cli starts a removal

        var outcome = await fx.Vm.PlaySelectedAsync();

        using var _ = writing;
        Assert.NotNull(writing);
        Assert.Equal(MainWindowViewModel.PlayOutcomeKind.Refused, outcome.Kind);
        Assert.Equal(0, launcher.Launches);
    }


}
