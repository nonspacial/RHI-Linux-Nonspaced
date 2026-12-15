using System.Security.Cryptography;
using RHI.CliProtocol;
using RHI.Core.Models;
using RHI.Desktop.Cli;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>#329 review round 4 (structural, reproduce first): each test fails on 4f061558 through rhi-cli.</summary>
[Collection(UiLanguageCollection.Name)] // sets RHI's UI language (process-wide)
public sealed class CliRound4Tests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-cli-r4-").FullName;
    private readonly string _run = ShortTempDir.Create("r4-");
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

    private DetectedGame WineGame(string name, GraphicsApi api = GraphicsApi.DirectX12)
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, "games", name)).FullName;
        var exe = Path.Combine(bin, "Game.exe");
        PeArchitectureDetectorTests.WritePe(exe, 0x8664);
        var prefix = Directory.CreateDirectory(Path.Combine(_root, "prefixes", name, "drive_c")).Parent!.FullName;
        return new DetectedGame { Name = name, InstallPath = bin, BinaryDirectory = bin, ExecutablePath = exe, Runner = "Proton", Source = "Heroic", GraphicsApi = api, PrefixPath = prefix };
    }

    private static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    private static LinuxDeploymentRecord Record(DetectedGame game, ManagedComponentKind kind, params (string Path, bool UserChanges)[] files)
        => new()
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = kind, BinaryDirectory = game.BinaryDirectory!, Version = "1.0",
            Files = files.Select(f => new LinuxDeployedFile { Path = f.Path, Sha256 = Sha(f.Path), AllowUserChanges = f.UserChanges }).ToList(),
        };

    // ── 1: an Extra RHI already installed ────────────────────────────────────

    public static TheoryData<string> Extras => new(ControlTargets.All.Where(t => t.Kind == ControlTargets.Kind.Extra && t.Managed is not null).Select(t => t.Name));

    [Theory]
    [MemberData(nameof(Extras))]
    public async Task InstallingAnExtraRhiAlreadyInstalled_IsUnchanged_AndTouchesNothing(string extra)
    {
        var kind = ControlTargets.Find(extra)!.Managed!.Value;
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([WineGame("Extra Game")]);
        using var service = new ControlService(fx.Vm, SocketPath, run => run());
        var game = fx.Vm.AllLibraryGames.Single();
        var payload = Path.Combine(game.BinaryDirectory!, extra + ".dll");
        var settings = Path.Combine(game.BinaryDirectory!, extra + ".ini");
        File.WriteAllText(payload, extra + " as RHI wrote it");
        File.WriteAllText(settings, "the player's settings");
        fx.Records.Upsert(Record(game, kind, (payload, false), (settings, true)));
        var folderBefore = Snapshot(game.InstallPath!);
        var recordBefore = System.Text.Json.JsonSerializer.Serialize(fx.Records.Find(game, kind));

        foreach (var options in new Dictionary<string, string>[] { new() { ["force"] = "true" }, new() { ["force"] = "true", ["reinstall"] = "true" } })
        {
            var reply = await Send("install", "Extra Game", component: extra, options: options);

            Assert.True(reply.Ok, $"{extra}: {reply.Error?.Code} {reply.Error?.Message}");
            Assert.False(reply.Result!["changed"]!.GetValue<bool>());
            Assert.Null(reply.Result["reinstalled"]);
        }
        var bulk = await Send("bulk-install", component: extra, options: new() { ["games"] = "Extra Game", ["force"] = "true", ["reinstall"] = "true" });
        Assert.Equal("unchanged", bulk.Result!["results"]![0]!["status"]!.GetValue<string>());
        Assert.Equal(folderBefore, Snapshot(game.InstallPath!)); // byte for byte, settings included
        Assert.Equal(recordBefore, System.Text.Json.JsonSerializer.Serialize(fx.Records.Find(game, kind)));
    }

    private static Dictionary<string, string> Snapshot(string folder)
        => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(folder, f), Sha);

    // ── 2: a Neural Rendering switch while another method is installed ───────

    [Theory]
    [InlineData("gitc-uplift", "shortfuse-dlss-tool")]
    [InlineData("shortfuse-dlss-tool", "gitc-uplift")]
    [InlineData("dlss5-tool", "gitc-uplift")]       // with its DX11 Bridge (upstream's "DLSS5 Tool + DX11 Bridge")
    [InlineData("dlss5-feeder", "gitc-uplift")]
    [InlineData("dlss5-dx11-bridge", "gitc-uplift")] // a legacy Bridge-only install, no DLSS5 Tool
    public async Task ANeuralRenderingSwitch_WhileAnotherMethodIsInstalled_ChangesNothing_AndNamesIt(string installed, string wanted)
    {
        var detected = WineGame("NR Game", GraphicsApi.DirectX11);
        var bin = detected.BinaryDirectory!;
        File.WriteAllText(Path.Combine(bin, "nvngx_dlss.dll"), "the game's own DLSS");
        File.WriteAllText(Path.Combine(bin, "dxgi.dll"), "reshade");
        (ManagedComponentKind Kind, string File)[] stack = installed switch
        {
            "gitc-uplift" => [(ManagedComponentKind.GitcUplift, "gitc-uplift.addon64")],
            "shortfuse-dlss-tool" => [(ManagedComponentKind.ShortFuse, "renodx-dlss.addon64")],
            "dlss5-tool" => [(ManagedComponentKind.Dlss5Tool, "renodx-dlss5.addon64"), (ManagedComponentKind.Dlss5Dx11Bridge, "dlss5-dx11-bridge.addon64")],
            "dlss5-feeder" => [(ManagedComponentKind.Dlss5Feeder, "dlss5-feed.addon64")],
            _ => [(ManagedComponentKind.Dlss5Dx11Bridge, "dlss5-dx11-bridge.addon64")],
        };
        foreach (var (_, file) in stack) File.WriteAllText(Path.Combine(bin, file), file);
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([detected]);
        using var service = new ControlService(fx.Vm, SocketPath, run => run());
        var game = fx.Vm.AllLibraryGames.Single();
        fx.Records.Upsert(Record(game, ManagedComponentKind.ReShade, (Path.Combine(bin, "dxgi.dll"), false)));
        foreach (var (kind, file) in stack)
        {
            var record = Record(game, kind, (Path.Combine(bin, file), false));
            if (kind == ManagedComponentKind.Dlss5Tool) record.Metadata["Dlss5Tool.WithBridge"] = "1";
            fx.Records.Upsert(record);
        }
        fx.Vm.Session.Invalidate(game);
        var folderBefore = Snapshot(bin);
        var recordsBefore = fx.Records.FindAll(game).Select(r => r.Component).OrderBy(k => k).ToList();

        var reply = await Send("install", "NR Game", component: "neural-rendering", options: new() { ["method"] = wanted, ["force"] = "true" });

        Assert.Equal(ControlErrorCodes.Usage, reply.Error!.Code);
        Assert.Contains(installed, reply.Error.Message);
        Assert.Contains("uninstall neural-rendering", reply.Error.Message + " " + reply.Error.Hint);
        Assert.Equal(folderBefore, Snapshot(bin));
        Assert.Equal(recordsBefore, fx.Records.FindAll(game).Select(r => r.Component).OrderBy(k => k).ToList());

        // What the reply says to do works: the uninstall takes the whole method out (a Bridge's DLSS5 Tool with it)
        var uninstall = await Send("uninstall", "NR Game", component: "neural-rendering");
        Assert.True(uninstall.Ok, uninstall.Error?.Message);
        Assert.Equal([ManagedComponentKind.ReShade], fx.Records.FindAll(game).Select(r => r.Component).ToList());
    }

    // ── 3 (S27): CLI launches one at a time ─────────────────────────────────

    private sealed class CountingLauncher : RHI.Core.Services.IGameLauncher
    {
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Launched = new();
        public bool CanLaunch(DetectedGame game) => true;
        public Task LaunchAsync(DetectedGame game, CancellationToken cancellationToken = default)
        {
            Launched.Enqueue(game.Name);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task TwoLaunchesFromRhiCli_RunOneAtATime()
    {
        var launcher = new CountingLauncher();
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([WineGame("First Game"), WineGame("Second Game")], launcher: launcher);
        using var service = new ControlService(fx.Vm, SocketPath, run => run());
        var hold = new TaskCompletionSource();
        var inside = 0;
        var most = 0;
        var firstPrepared = new TaskCompletionSource();
        fx.Vm.PlayPreparedForTesting = async () =>
        {
            var now = Interlocked.Increment(ref inside);
            most = Math.Max(most, now);
            firstPrepared.TrySetResult();
            await hold.Task; // the first launch's display is prepared, its process not started yet
            Interlocked.Decrement(ref inside);
        };

        var first = SendRaw("launch", "First Game");
        await firstPrepared.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second = SendRaw("launch", "Second Game");
        await Task.Delay(500); // the second request has had time to reach Play
        var overlapped = most;
        hold.SetResult();
        var replies = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(1, overlapped);
        Assert.All(replies, r => Assert.True(r!.Ok, r.Error?.Message));
        Assert.Equal(["First Game", "Second Game"], launcher.Launched.ToArray());
    }

    // ── 4 (S21/S28): deleting the active Custom mode saves first ────────────

    [Fact]
    public async Task DeletingTheActiveCustomMode_WhenItCantBeSaved_ChangesNothing()
    {
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([WineGame("Custom Game")], hdrProfiles: new RHI.Platform.Linux.Hdr.LinuxHdrLaunchProfileService(
            environment: name => name == "XDG_SESSION_TYPE" ? "wayland" : name == "XDG_CURRENT_DESKTOP" ? "KDE" : null,
            commandExists: name => name == "kscreen-doctor", nvidiaVersion: () => null, nvidiaGpu: () => RHI.Platform.Linux.Hdr.NvidiaGpuFacts.None));
        using var service = new ControlService(fx.Vm, SocketPath, run => run());
        var game = fx.Vm.AllLibraryGames.Single();
        var key = DisplayModesPresenter.Key(game);
        var dm = fx.Vm.DisplayModes;
        dm.Enabled = true;
        dm.CreateCustom(game);
        await dm.SwitchAsync(game, RHI.Platform.Linux.DisplayModes.DisplayModeStore.CustomId);
        Assert.Null(await dm.SetCustomItemAsync(game, RHI.Platform.Linux.DisplayModes.DisplayModeItems.Get(RHI.Platform.Linux.DisplayModes.DisplayModeItemKeys.DriverFpsCap)!, true, "90"));
        var libraryKey = RHI.Platform.Linux.Settings.LinuxGameLibraryStore.GameKey(game);
        Assert.Equal(90u, fx.Vm.LibraryStateForUiLogic.FpsLimits![libraryKey]); // the game is in Custom, its FPS cap written
        var folder = Path.GetDirectoryName(dm.FilePath)!;
        var saved = File.ReadAllText(dm.FilePath);
        var mode = File.GetUnixFileMode(folder);
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute); // display-modes.json can't be written
        ControlReply reply;
        try
        {
            reply = await Send("display-mode-custom", "Custom Game", options: new() { ["delete"] = "true", ["force"] = "true" });
        }
        finally { File.SetUnixFileMode(folder, mode); }

        Assert.False(reply.Ok);
        Assert.Equal(saved, File.ReadAllText(dm.FilePath));
        Assert.True(dm.Store.HasCustom(key));
        Assert.True(RHI.Platform.Linux.DisplayModes.DisplayModeStore.IsCustom(dm.Store.ActiveModeId(key))); // still in Custom
        Assert.Equal(90u, fx.Vm.LibraryStateForUiLogic.FpsLimits![libraryKey]); // and its settings weren't put back
    }

    [Fact]
    public async Task DeletingTheActiveCustomMode_SavesThenPutsTheGamesSettingsBack()
    {
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([WineGame("Custom Game")], hdrProfiles: new RHI.Platform.Linux.Hdr.LinuxHdrLaunchProfileService(
            environment: name => name == "XDG_SESSION_TYPE" ? "wayland" : name == "XDG_CURRENT_DESKTOP" ? "KDE" : null,
            commandExists: name => name == "kscreen-doctor", nvidiaVersion: () => null, nvidiaGpu: () => RHI.Platform.Linux.Hdr.NvidiaGpuFacts.None));
        using var service = new ControlService(fx.Vm, SocketPath, run => run());
        var game = fx.Vm.AllLibraryGames.Single();
        var key = DisplayModesPresenter.Key(game);
        var dm = fx.Vm.DisplayModes;
        dm.Enabled = true;
        dm.CreateCustom(game);
        await dm.SwitchAsync(game, RHI.Platform.Linux.DisplayModes.DisplayModeStore.CustomId);
        Assert.Null(await dm.SetCustomItemAsync(game, RHI.Platform.Linux.DisplayModes.DisplayModeItems.Get(RHI.Platform.Linux.DisplayModes.DisplayModeItemKeys.DriverFpsCap)!, true, "90"));

        var reply = await Send("display-mode-custom", "Custom Game", options: new() { ["delete"] = "true", ["force"] = "true" });

        Assert.True(reply.Ok, reply.Error?.Message);
        Assert.True(reply.Result!["restored"]!.GetValue<bool>());
        Assert.False(dm.Store.HasCustom(key));
        Assert.Null(dm.Store.ActiveModeId(key));
        Assert.Null(fx.Library.Load().FpsLimits); // the FPS cap from before Custom is back, on disk
        Assert.DoesNotContain("custom", File.ReadAllText(dm.FilePath), StringComparison.OrdinalIgnoreCase);
    }
}
