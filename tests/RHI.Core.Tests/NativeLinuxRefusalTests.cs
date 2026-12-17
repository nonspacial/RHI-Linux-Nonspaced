using RHI.CliProtocol;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Cli;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// Council r1 (blocker 4): RHI never puts Windows DLLs into a native Linux game. Every component kind with an install path
/// refuses one before any write, and so do the background updaters (the custom DLL pass, Update All and its check), also
/// for a game that has RHI's records from before it was switched to its native build (a Steam game keeps its AppID).
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class NativeLinuxRefusalTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-native-refusal-").FullName;
    private readonly string _run = ShortTempDir.Create("nr-");
    private string SocketPath => Path.Combine(_run, "rhi-linux", ControlSocket.SocketFileName);

    public void Dispose()
    {
        foreach (var dir in new[] { _root, _run })
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    private DetectedGame NativeGame(string name)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "games", name)).FullName;
        var binary = Path.Combine(folder, "game.x86_64");
        File.WriteAllText(binary, "#!/bin/sh\n");
        return new DetectedGame
        {
            Name = name, InstallPath = folder, BinaryDirectory = folder, ExecutablePath = binary, Runner = GameRunners.NativeLinux,
            Source = "Steam", SteamAppId = 4242, GraphicsApi = GraphicsApi.Vulkan,
        };
    }

    private static string Tree(string folder)
        => string.Join("\n", Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(p => Path.GetRelativePath(folder, p) + (File.Exists(p) ? "=" + FileHash.Sha256Hex(p) : "/")));

    // The kinds with no rhi-cli install of their own: each comes with another (the DX11 Bridge with the DLSS5 Tool), is a
    // swap or a layer RHI's other code owns, or installs only from its row (custom DLLs, the experimental add-ons): those
    // are asserted through their own service below.
    private static readonly ManagedComponentKind[] NoCliInstall =
    [
        ManagedComponentKind.Dlss5Dx11Bridge, ManagedComponentKind.Dlss, ManagedComponentKind.Streamline, ManagedComponentKind.NrCostScaler,
        ManagedComponentKind.ReShadeAddonManager, ManagedComponentKind.CustomDll, ManagedComponentKind.Urti, ManagedComponentKind.Crcgi,
        ManagedComponentKind.FrameWarp,
    ];

    [Fact]
    public async Task EveryComponentKindWithAnInstallPath_RefusesANativeLinuxGame_BeforeAnyWrite()
    {
        UiLocalizationService.Apply("en-US");
        var game = NativeGame("Tux Kart");
        using var fx = await ViewModelFixture.StartAsync([game]);
        using var service = new ControlService(fx.Vm, SocketPath, run => run());
        var before = Tree(game.InstallPath);
        var cli = new List<ManagedComponentKind>();

        foreach (var kind in Enum.GetValues<ManagedComponentKind>().Where(k => k != ManagedComponentKind.Unknown))
        {
            ControlRequest? request = ControlTargets.ByManaged(kind) is { } target
                ? new(ControlPipe.ProtocolVersion, "install", "Tux Kart", null, target.Name, null, new() { ["force"] = "true" })
                : ControlTargets.NrMethods.FirstOrDefault(m => m.Managed == kind) is { } method
                    ? new(ControlPipe.ProtocolVersion, "install", "Tux Kart", null, "neural-rendering", null, new() { ["force"] = "true", ["method"] = method.Name })
                    : kind == ManagedComponentKind.Gyro4All
                        ? new(ControlPipe.ProtocolVersion, "gyro4all", "Tux Kart", null, null, "install", new() { ["force"] = "true" })
                        : null;
            if (request is null) continue;
            cli.Add(kind);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var reply = await ControlSocketClient.RequestAsync(request, TimeSpan.FromSeconds(2), cts.Token, SocketPath);

            Assert.True(reply?.Error is { Code: ControlErrorCodes.Refused }, $"{kind}: {reply?.Error?.Code} {reply?.Error?.Message}");
            Assert.True(reply!.Error!.Message.Contains("native", StringComparison.OrdinalIgnoreCase), $"{kind}: {reply.Error.Message}");
        }

        Assert.Equal(Enum.GetValues<ManagedComponentKind>().Where(k => k != ManagedComponentKind.Unknown).Except(cli).Order(), NoCliInstall.Order());
        var library = fx.Vm.AllLibraryGames.Single();
        Assert.NotNull(CustomDllDeploymentService.IneligibleReason(library));
        Assert.NotNull(fx.Managed.Urti!.IneligibleReason(library));
        Assert.NotNull(fx.Managed.Crcgi!.IneligibleReason(library));
        Assert.Empty(fx.Records.FindAll(library));
        Assert.Equal(before, Tree(game.InstallPath));
    }

    [Fact]
    public async Task Gyro4AllsUpdate_RefusesAGameNowNative_ThatStillHasItsRecord()
    {
        var game = NativeGame("Switched To Native");
        var records = new LinuxDeploymentRecordStore(Path.Combine(_root, "deployments.json"));
        var dll = Path.Combine(game.InstallPath, "xinput1_3.dll");
        File.WriteAllText(dll, "Gyro4All from the Proton build");
        records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.Gyro4All, BinaryDirectory = game.InstallPath,
            Files = [new LinuxDeployedFile { Path = dll, Sha256 = FileHash.Sha256Hex(dll) }],
        });
        using var http = new HttpClient(new FailingHandler());
        var gyro = new Gyro4AllDeploymentService(http, records, new WineDllOverrideService(), cacheRoot: Path.Combine(_root, "cache"));
        var before = Tree(game.InstallPath);

        var result = await gyro.UpdateAsync(game);

        Assert.Equal(Gyro4AllDeploymentService.NativeLinuxMessage, result.Message);
        Assert.Equal(before, Tree(game.InstallPath));
    }

    private sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("offline");
    }

    // A backend that records every check and update it is asked for.
    private sealed class Recording : ILinuxManagedUpdateBackend
    {
        public List<ManagedComponentKind> Asked { get; } = [];

        public Task<ManagedUpdateCheck> CheckManagedUpdateAsync(DetectedGame game, ManagedComponentKind component, IReadOnlyList<string> indexedFiles, CancellationToken cancellationToken = default)
        {
            Asked.Add(component);
            return Task.FromResult(new ManagedUpdateCheck(true, true, "update", "1", "2"));
        }

        public Task<ComponentOperationResult> UpdateManagedAsync(DetectedGame game, ManagedComponentKind component, IReadOnlyList<string> indexedFiles, CancellationToken cancellationToken = default)
        {
            Asked.Add(component);
            return Task.FromResult(ComponentOperationResult.Ok("updated"));
        }
    }

    private sealed class NotRunning : IGameRunningProbe
    {
        public bool IsRunning(DetectedGame game) => false;
    }

    [Fact]
    public async Task UpdateAll_AndItsBackgroundCheck_LeaveANativeLinuxGameWithRecordsAlone()
    {
        var game = NativeGame("Native With Records");
        var records = new LinuxDeploymentRecordStore(Path.Combine(_root, "deployments.json"));
        foreach (var kind in new[] { ManagedComponentKind.ReShade, ManagedComponentKind.RenoDX, ManagedComponentKind.OptiScaler, ManagedComponentKind.RtxEncore })
            records.Upsert(new LinuxDeploymentRecord
            {
                GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = kind, BinaryDirectory = game.InstallPath, Version = "1",
            });
        var backend = new Recording();
        var service = new LinuxUpdateAllService(records, backend, new NotRunning());

        var manual = await service.RunAsync([game], _ => [], LinuxUpdateRunMode.Manual);
        var background = await service.RunAsync([game], _ => [], LinuxUpdateRunMode.Background);
        var check = await service.CheckOnlyAsync([game], (_, _) => Task.FromResult<IReadOnlyList<string>>([]), null);

        Assert.Empty(backend.Asked);
        Assert.Equal(0, manual.ChangedCount + background.ChangedCount);
        Assert.False(check!.Games[game]);
    }
}
