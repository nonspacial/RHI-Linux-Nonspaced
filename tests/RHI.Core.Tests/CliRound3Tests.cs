using System.Text.Json.Nodes;
using RHI.CliProtocol;
using RHI.Core.Models;
using RHI.Desktop.Cli;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>#329 review round 3 (reproduce first): each test fails on fcd144ac through rhi-cli or the Play path.</summary>
[Collection(UiLanguageCollection.Name)] // sets RHI's UI language (process-wide)
public sealed class CliRound3Tests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-cli-r3-").FullName;
    private readonly string _run = ShortTempDir.Create("r3-");
    private string SocketPath => Path.Combine(_run, "rhi-linux", ControlSocket.SocketFileName);

    public void Dispose()
    {
        foreach (var dir in new[] { _root, _run })
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    private Task<ControlReply?> SendRaw(string command, string? game = null, string? component = null, string? value = null, Dictionary<string, string>? options = null)
        => ControlSocketClient.RequestAsync(new ControlRequest(ControlPipe.ProtocolVersion, command, game, null, component, value, options),
            TimeSpan.FromSeconds(2), new CancellationTokenSource(TimeSpan.FromSeconds(60)).Token, SocketPath);

    private async Task<ControlReply> Send(string command, string? game = null, string? component = null, string? value = null, Dictionary<string, string>? options = null)
        => (await SendRaw(command, game, component, value, options))!;

    // ── S19 ──────────────────────────────────────────────────────────────────

    /// <summary>HSF's GitHub release (HsfDeploymentServiceTests' server), switchable offline.</summary>
    private sealed class HsfRelease
    {
        private readonly HttpMessageInvoker _server;
        public volatile bool Offline;

        public HsfRelease()
        {
            var server = new HsfDeploymentServiceTests.HsfServer(badDigest: false);
            server.Publish("0.9.8.8", helperBytes: "helper 0.9.8.8");
            _server = new HttpMessageInvoker(server);
        }

        public HttpResponseMessage? Answer(HttpRequestMessage request)
            => Offline ? null : _server.SendAsync(request, CancellationToken.None).GetAwaiter().GetResult() is { IsSuccessStatusCode: true } ok ? ok : null;
    }

    /// <summary>A DX12 Wine game with RHI's ReShade, HSF installed by its row (Launchpad off) and HSF.ini changed by the player.</summary>
    private async Task<(ViewModelFixture Fx, ControlService Service, DetectedGame Game, string Ini, HsfRelease Release)> StartWithHsfAsync()
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, "games", "Hsf Game")).FullName;
        var exe = Path.Combine(bin, "Game.exe");
        PeArchitectureDetectorTests.WritePe(exe, 0x8664);
        File.WriteAllText(Path.Combine(bin, "ReShade.ini"), "[GENERAL]\nEffectSearchPaths=.\\reshade-shaders\\Shaders\\**\nTextureSearchPaths=.\\reshade-shaders\\Textures\\**\n");
        var prefix = Directory.CreateDirectory(Path.Combine(_root, "prefixes", "Hsf Game", "drive_c")).Parent!.FullName;
        var detected = new DetectedGame
        {
            Name = "Hsf Game", InstallPath = bin, BinaryDirectory = bin, ExecutablePath = exe, Runner = "Proton", Source = "Heroic",
            GraphicsApi = GraphicsApi.DirectX12, PrefixPath = prefix,
        };
        var release = new HsfRelease();
        UiLocalizationService.Apply("en-US");
        var fx = await ViewModelFixture.StartAsync([detected], httpResponse: release.Answer);
        var service = new ControlService(fx.Vm, SocketPath, run => run());
        var game = fx.Vm.AllLibraryGames.Single();
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.ReShade,
            BinaryDirectory = bin, Version = "6.6.2", Files = [new LinuxDeployedFile { Path = Path.Combine(bin, "dxgi.dll") }],
        });
        var install = await fx.Managed.InstallHsfAsync(game, launchpadOn: false);
        Assert.True(install.Success, install.Message);
        var ini = Path.Combine(bin, HsfPackage.IniName);
        File.AppendAllText(ini, "Multiplier=4\r\n");
        fx.Vm.Session.Invalidate(game);
        return (fx, service, game, ini, release);
    }

    [Fact]
    public async Task S19_InstallingAnInstalledHsf_WhenTheDownloadFails_LeavesHsfAndItsSettingsAsTheyWere()
    {
        var (fx, service, game, ini, release) = await StartWithHsfAsync();
        using var _ = fx;
        using var __ = service;
        var iniBefore = File.ReadAllText(ini);
        var recordBefore = fx.Records.Find(game, ManagedComponentKind.Hsf);
        Assert.NotNull(recordBefore);
        release.Offline = true;

        var reply = await Send("install", "Hsf Game", component: "hsf", options: new() { ["force"] = "true" });

        // Review r4: an Extra RHI already installed is left as it is (changed: false), whatever the network does
        Assert.True(reply.Ok, reply.Error?.Message);
        Assert.False(reply.Result!["changed"]!.GetValue<bool>());
        Assert.NotNull(fx.Records.Find(game, ManagedComponentKind.Hsf));
        Assert.True(File.Exists(ini));
        Assert.Equal(iniBefore, File.ReadAllText(ini));
        Assert.False(fx.Managed.Hsf!.Read(game).LaunchpadOn);
    }

    [Fact]
    public async Task S19_InstallingAnInstalledHsf_KeepsItsLaunchpadChoiceAndSettings()
    {
        var (fx, service, game, ini, _) = await StartWithHsfAsync();
        using var _ = fx;
        using var __ = service;

        var reply = await Send("install", "Hsf Game", component: "hsf", options: new() { ["force"] = "true" });

        Assert.True(reply.Ok, reply.Error?.Message);
        Assert.Contains("Multiplier=4", File.ReadAllText(ini));
        Assert.False(fx.Managed.Hsf!.Read(game).LaunchpadOn);
    }

    // ── S4 ───────────────────────────────────────────────────────────────────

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

    private DetectedGame WineGame(string name)
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, "games", name)).FullName;
        var exe = Path.Combine(bin, "Game.exe");
        PeArchitectureDetectorTests.WritePe(exe, 0x8664);
        var prefix = Directory.CreateDirectory(Path.Combine(_root, "prefixes", name, "drive_c")).Parent!.FullName;
        return new DetectedGame { Name = name, InstallPath = bin, BinaryDirectory = bin, ExecutablePath = exe, Runner = "Proton", Source = "Heroic", GraphicsApi = GraphicsApi.DirectX11, PrefixPath = prefix };
    }

    [Fact]
    public async Task S4_AWriteToAGame_StillHoldsPlay_AfterTheLibraryIsRefreshed()
    {
        var launcher = new CountingLauncher();
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([WineGame("Moved Game")], launcher: launcher);
        using var service = new ControlService(fx.Vm, SocketPath, run => run());
        var before = fx.Vm.AllLibraryGames.Single();
        using var writing = fx.Vm.ControlWriting(before); // rhi-cli is moving the game's mods (game reset-folder --move-mods)

        Assert.True((await Send("refresh")).Ok); // the move refreshes the library part-way
        var after = fx.Vm.AllLibraryGames.Single();
        fx.Vm.SelectedGame = after;
        await fx.WhenSelectionProbeIdleAsync(TimeSpan.FromSeconds(30));
        var outcome = await fx.Vm.PlaySelectedAsync();

        Assert.False(ReferenceEquals(before, after)); // the refresh made a new instance of the same game
        Assert.Equal(MainWindowViewModel.PlayOutcomeKind.Refused, outcome.Kind);
        Assert.Equal(0, launcher.Launches);
    }

    // ── S2 ───────────────────────────────────────────────────────────────────

    private static async Task<ControlReply?> Settle(Task<ControlReply?> pending)
    {
        try { return await pending.WaitAsync(TimeSpan.FromSeconds(30)); }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException) { return null; } // the connection may go with the socket
    }

    [Fact]
    public async Task S2_ALaunchStoppedAfterPlayPrepared_NeverStartsTheGame()
    {
        var launcher = new CountingLauncher();
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([WineGame("Late Game"), WineGame("Other")], launcher: launcher);
        using var service = new ControlService(fx.Vm, SocketPath, run => run());
        fx.Vm.PlayPreparedForTesting = () =>
        {
            Assert.Null(fx.Vm.SetControlSocketEnabled(false)); // the Settings row: Off, once Play has prepared the display
            return Task.CompletedTask;
        };

        var reply = await Settle(SendRaw("launch", "Late Game"));

        if (reply is not null) Assert.Contains("stopped listening", reply.Error!.Message);
        Assert.Equal(0, launcher.Launches);
    }

    // ── S21 ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task S21_ACustomDeleteThatCantBeSaved_IsAFailure_AndRhiStillHasTheMode()
    {
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([WineGame("Unsaved Game")]);
        using var service = new ControlService(fx.Vm, SocketPath, run => run());
        var game = fx.Vm.AllLibraryGames.Single();
        var dm = fx.Vm.DisplayModes;
        dm.Enabled = true;
        dm.CreateCustom(game);
        var folder = Path.GetDirectoryName(dm.FilePath)!;
        var saved = File.ReadAllText(dm.FilePath);
        var mode = File.GetUnixFileMode(folder);
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute); // display-modes.json can't be written
        ControlReply reply;
        try
        {
            reply = await Send("display-mode-custom", "Unsaved Game", options: new() { ["delete"] = "true", ["force"] = "true" });
        }
        finally { File.SetUnixFileMode(folder, mode); }

        Assert.False(reply.Ok);
        Assert.Equal(saved, File.ReadAllText(dm.FilePath)); // the file still has the Custom mode
        Assert.True(dm.Store.HasCustom(DisplayModesPresenter.Key(game))); // and so does RHI, as it was last saved
    }

    // ── S16 ──────────────────────────────────────────────────────────────────

    private static string Sha(string path) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    private static LinuxDeploymentRecord Record(DetectedGame game, ManagedComponentKind kind, params (string Path, bool UserChanges)[] files)
        => new()
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = kind, BinaryDirectory = game.InstallPath!, Version = "1.0",
            Files = files.Select(f => new LinuxDeployedFile { Path = f.Path, Sha256 = Sha(f.Path), AllowUserChanges = f.UserChanges }).ToList(),
        };

    [Fact]
    public async Task S16_ResetFolder_OfAGameOnItsDetectedFolder_MovingOnlyLeftoverMods_IsUnchangedWithModsMoved()
    {
        var detected = WineGame("Leftover Game");
        // RHI's ReLimiter is still in a folder the game used before (its edit was reset, the install stayed behind)
        var old = Directory.CreateDirectory(Path.Combine(_root, "old", "Leftover Game")).FullName;
        var addon = Path.Combine(old, "relimiter.addon64");
        File.WriteAllText(addon, "relimiter as RHI wrote it");
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([detected]);
        using var service = new ControlService(fx.Vm, SocketPath, run => run());
        var game = fx.Vm.AllLibraryGames.Single();
        var record = Record(game, ManagedComponentKind.ReLimiter, (addon, false));
        record.BinaryDirectory = old;
        fx.Records.Upsert(record);
        Assert.Equal(old, fx.Managed.InstallFolderLeftBehind(game));
        Assert.False(fx.Library.Load(out var _).GameEdits.ContainsKey(LinuxGameLibraryStore.GameKey(game))); // no folder of its own

        var reply = await Send("game-reset-folder", "Leftover Game", options: new() { ["move-mods"] = "true" });

        Assert.True(reply.Ok, reply.Error?.Message);
        Assert.True(File.Exists(Path.Combine(game.BinaryDirectory!, "relimiter.addon64"))); // the mods did move
        Assert.True(reply.Result!["modsMoved"]!.GetValue<bool>());
        Assert.False(reply.Result["changed"]!.GetValue<bool>()); // the game's folder didn't
    }
}
