using Avalonia.Controls;
using Avalonia.LogicalTree;
using RHI.CliProtocol;
using RHI.Core.Models;
using RHI.Desktop.Cli;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;

namespace RHI.Core.Tests;

/// <summary>
/// #329 × the platform lane (#321 #323 #324 #326, merged together): rhi-cli's launches meet the data move's Play refusal,
/// and the RHI.Cli card shares Settings with the Updates rows and the Data location card.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class CliPlatformInteractionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-cli-platform-").FullName;
    private readonly string _run = ShortTempDir.Create("pl-");
    private string SocketPath => Path.Combine(_run, "rhi-linux", ControlSocket.SocketFileName);

    public CliPlatformInteractionTests() => UiLocalizationService.Apply("en-US");

    public void Dispose()
    {
        foreach (var dir in new[] { _root, _run })
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    private async Task<ControlReply> Send(string command, string? game = null)
        => (await ControlSocketClient.RequestAsync(new ControlRequest(ControlPipe.ProtocolVersion, command, game, null, null, null, null),
            TimeSpan.FromSeconds(2), new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token, SocketPath))!;

    private DetectedGame WineGame(string name)
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, "games", name)).FullName;
        var exe = Path.Combine(bin, "Game.exe");
        PeArchitectureDetectorTests.WritePe(exe, 0x8664);
        var prefix = Directory.CreateDirectory(Path.Combine(_root, "prefixes", name, "drive_c")).Parent!.FullName;
        return new DetectedGame { Name = name, InstallPath = bin, BinaryDirectory = bin, ExecutablePath = exe, Runner = "Proton", Source = "Heroic", GraphicsApi = GraphicsApi.DirectX11, PrefixPath = prefix };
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

    [Fact]
    public async Task ALaunchFromRhiCli_WhileRhisDataMoves_IsRefusedWithTheMovesReason_AndTheNextLaunchStillRuns()
    {
        var launcher = new CountingLauncher();
        using var fx = await ViewModelFixture.StartAsync([WineGame("Moving Game")], launcher: launcher);
        using var service = new ControlService(fx.Vm, SocketPath, run => run());
        fx.Vm.DataLocation.IsMoving = true;

        var refused = await Send("launch", "Moving Game");

        Assert.Equal(ControlErrorCodes.Refused, refused.Error!.Code);
        Assert.StartsWith("RHI's data is being moved", refused.Error.Message, StringComparison.Ordinal);
        Assert.Equal(0, launcher.Launches);

        fx.Vm.DataLocation.IsMoving = false; // the move is done: the launch gate wasn't left held
        var launched = await Send("launch", "Moving Game");
        Assert.True(launched.Ok, launched.Error?.Message);
        Assert.Equal(1, launcher.Launches);
    }

    [Fact]
    public async Task ADataMoveThatStartsWhileACliLaunchPrepares_StopsTheLaunch()
    {
        var launcher = new CountingLauncher();
        using var fx = await ViewModelFixture.StartAsync([WineGame("Late Move Game")], launcher: launcher);
        using var service = new ControlService(fx.Vm, SocketPath, run => run());
        fx.Vm.PlayPreparedForTesting = () => { fx.Vm.DataLocation.IsMoving = true; return Task.CompletedTask; };

        var refused = await Send("launch", "Late Move Game");

        Assert.Equal(ControlErrorCodes.Refused, refused.Error!.Code);
        Assert.StartsWith("RHI's data is being moved", refused.Error.Message, StringComparison.Ordinal);
        Assert.Equal(0, launcher.Launches);
    }
}
