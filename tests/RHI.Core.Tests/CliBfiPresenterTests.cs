using RHI.CliProtocol;
using RHI.Core.Models;
using RHI.Desktop.Cli;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #360: rhi-cli's `bfi-presenter` target (no longer `not_available`): BFI Presenter has no component row, so its state is
/// RHI's record (as HSF and the ASI Loader), and a game it can't go into is refused with the row's reason.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class CliBfiPresenterTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-cli-bfi-").FullName;
    private readonly string _run = ShortTempDir.Create("bfi-");
    private string SocketPath => Path.Combine(_run, "rhi-linux", ControlSocket.SocketFileName);

    public void Dispose()
    {
        foreach (var dir in new[] { _root, _run })
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    private async Task<ControlReply> Send(string command, string game, string component)
        => (await ControlSocketClient.RequestAsync(new ControlRequest(ControlPipe.ProtocolVersion, command, game, null, component, null,
            new Dictionary<string, string> { ["force"] = "true" }), TimeSpan.FromSeconds(2), new CancellationTokenSource(TimeSpan.FromSeconds(60)).Token, SocketPath))!;

    private DetectedGame Game(string name, GraphicsApi api)
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, "games", name)).FullName;
        var exe = Path.Combine(bin, "Game.exe");
        PeArchitectureDetectorTests.WritePe(exe, 0x8664);
        var prefix = Directory.CreateDirectory(Path.Combine(_root, "prefixes", name, "drive_c")).Parent!.FullName;
        return new DetectedGame
        {
            Name = name, InstallPath = bin, BinaryDirectory = bin, ExecutablePath = exe, Runner = "Proton", Source = "Heroic",
            GraphicsApi = api, PrefixPath = prefix,
        };
    }

    [Fact]
    public async Task Install_InAVulkanGame_IsRefusedWithTheReason_AndAnInstalledOneIsLeftAsItIs()
    {
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([Game("Vulkan Game", GraphicsApi.Vulkan), Game("Strobe Game", GraphicsApi.DirectX12)]);
        using var service = new ControlService(fx.Vm, SocketPath, run => run());

        var vulkan = await Send("install", "Vulkan Game", "bfi-presenter");

        Assert.False(vulkan.Ok);
        Assert.Equal("refused", vulkan.Error!.Code);
        Assert.Equal("bfi-presenter can't be installed here: " + LinuxManagedComponentService.BfiPresenterVulkanMessage, vulkan.Error.Message);

        var game = fx.Vm.AllLibraryGames.Single(g => g.Name == "Strobe Game");
        var addon = Path.Combine(game.BinaryDirectory!, "BFIPresenter.addon64");
        File.WriteAllText(addon, "add-on");
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.BfiPresenter,
            BinaryDirectory = game.BinaryDirectory!, Version = "1.0.71", Files = [new LinuxDeployedFile { Path = addon }],
        });
        fx.Vm.Session.Invalidate(game);

        var installed = await Send("install", "Strobe Game", "bfi-presenter");

        Assert.True(installed.Ok, installed.Error?.Message);
        Assert.False(installed.Result!["changed"]!.GetValue<bool>());
        Assert.True(installed.Result!["installed"]!.GetValue<bool>());
        Assert.Equal("add-on", File.ReadAllText(addon));
    }
}
