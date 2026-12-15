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

    [Fact]
    public async Task Settings_KeepsTheRhiCliCard_TheUpdatesRows_AndTheDataLocationCard()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var dialog = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null));
        dialog.UseSaveScheduler(run => run());
        dialog.Composed();
        var view = new RHI.Desktop.Views.Dialogs.SettingsDialogView { DataContext = dialog };
        StackPanel Section(string key) => view.GetLogicalDescendants().OfType<StackPanel>().Single(p => p.Tag as string == "Section:" + key);
        var general = Section("General");
        var tools = Section("Tools");
        bool Has(StackPanel section, string name) => section.GetLogicalDescendants().OfType<Control>().Any(c => c.Name == name);

        Assert.True(Has(general, "ControlSocket"));                                             // #329: RHI.Cli (scripts and agents)
        Assert.True(Has(general, "SettingsNextCheck") && Has(general, "AutoUpdateComponents")); // platform: General › Updates
        Assert.Contains(general.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "RHI.Cli (scripts and agents)");
        Assert.True(Has(tools, "DataLocationSwitch") && Has(tools, "DataLocationOpen"));         // platform: Data location
        if (fx.Vm.Parity is not null) Assert.True(Has(general, "AppUpdateNow"));                // platform: Update Now, when wired
    }

    [Fact] // the walk rule both lanes now share (#64; ReleaseContractTests): never into a symlinked folder
    public async Task GameSize_CountsTheGamesOwnFiles_NeverASymlinkedFolderOrFile()
    {
        var game = WineGame("Sized Game");
        var exeBytes = new FileInfo(game.ExecutablePath!).Length;
        File.WriteAllBytes(Path.Combine(game.InstallPath!, "data.pak"), new byte[1000]);
        var outside = Directory.CreateDirectory(Path.Combine(_root, "outside")).FullName;
        File.WriteAllBytes(Path.Combine(outside, "huge.bin"), new byte[50_000]);
        Directory.CreateSymbolicLink(Path.Combine(game.InstallPath!, "linked"), outside);
        File.CreateSymbolicLink(Path.Combine(game.InstallPath!, "linked.bin"), Path.Combine(outside, "huge.bin"));
        using var fx = await ViewModelFixture.StartAsync([game]);
        using var service = new ControlService(fx.Vm, SocketPath, run => run());

        var reply = await Send("game-size", "Sized Game");

        Assert.True(reply.Ok, reply.Error?.Message);
        Assert.Equal(exeBytes + 1000, reply.Result!["bytes"]!.GetValue<long>());
    }
}
