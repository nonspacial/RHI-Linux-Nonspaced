using System.Collections.Concurrent;
using RHI.CliProtocol;
using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// Council r1 (#365 × #353): Gyro4All's first install, from the game's ⚙ and from <c>rhi-cli gyro4all install</c>, asks the
/// shared install notice (Valve Anti-Cheat) as every other first install does, after Gyro4All's own refusals. Cancel, or
/// rhi-cli without --force, downloads and writes nothing.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class Gyro4AllVacTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-gyro-vac-").FullName;
    private readonly ConcurrentQueue<string> _requests = new(); // Gyro4All's own (its release and download)

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private async Task<(ViewModelFixture Fx, DetectedGame Game)> StartAsync(GameVacStatus vac, bool antiCheatList = false)
    {
        UiLocalizationService.Apply("en-US");
        var folder = Directory.CreateDirectory(Path.Combine(_root, "Gyro Game")).FullName;
        var exe = Path.Combine(folder, "Game.exe");
        PeArchitectureDetectorTests.WritePe(exe, 0x8664);
        var prefix = Directory.CreateDirectory(Path.Combine(_root, "prefix", "drive_c")).Parent!.FullName;
        var fx = await ViewModelFixture.StartAsync(
            [new DetectedGame { Name = "Gyro Game", Source = "Steam", SteamAppId = 7000, InstallPath = folder, BinaryDirectory = folder, ExecutablePath = exe, Runner = "Proton", PrefixPath = prefix }],
            httpResponse: request =>
            {
                if (request.RequestUri!.AbsoluteUri.Contains("Gyro4All", StringComparison.OrdinalIgnoreCase)) _requests.Enqueue(request.RequestUri.AbsoluteUri);
                return null;
            });
        fx.Vm.SelectedGame = fx.Vm.Games.Single().Game;
        var game = fx.Vm.SelectedGame!;
        game.Vac = vac;
        game.OnAntiCheatList = antiCheatList;
        return (fx, game);
    }

    private static string Tree(string folder)
        => string.Join("\n", Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));

    [Theory]
    [InlineData(GameVacStatus.Yes)]
    [InlineData(GameVacStatus.Unknown)]
    public async Task TheGearsFirstInstall_AsksTheVacNotice_AndCancelDownloadsAndWritesNothing(GameVacStatus vac)
    {
        var (fx, game) = await StartAsync(vac);
        using var _ = fx;
        var asked = new List<string>();
        fx.Vm.ConfirmDismissibleAsync = notice => { asked.Add(notice.Key); return Task.FromResult(new DismissibleNoticeAnswer(false, false)); };
        var before = Tree(game.InstallPath);
        _requests.Clear();

        Assert.False(await fx.Vm.Gyro4All.InstallAsync(fx.Vm, "winmm.dll"));

        Assert.Equal([InstallNoticePresenter.VacKey(game)], asked);
        Assert.Empty(_requests); // nothing downloaded
        Assert.Equal(before, Tree(game.InstallPath));
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.Gyro4All));
    }

    [Theory]
    [InlineData(GameVacStatus.No)]
    [InlineData(GameVacStatus.NotRead)]
    public async Task TheGearsFirstInstall_OfAGameWithoutVac_AsksNoVacNotice(GameVacStatus vac)
    {
        var (fx, game) = await StartAsync(vac);
        using var _ = fx;
        var asked = new List<string>();
        fx.Vm.ConfirmDismissibleAsync = notice => { asked.Add(notice.Key); return Task.FromResult(new DismissibleNoticeAnswer(false, false)); };

        await fx.Vm.Gyro4All.InstallAsync(fx.Vm, "winmm.dll"); // offline here: the download fails, after the questions

        Assert.DoesNotContain(InstallNoticePresenter.VacKey(game), asked);
        Assert.NotEmpty(_requests); // it went ahead to the download
    }

    [Fact]
    public async Task AGameOnTheAntiCheatList_IsRefusedByGyro4AllItself_BeforeAnyQuestion()
    {
        var (fx, game) = await StartAsync(GameVacStatus.Yes, antiCheatList: true);
        using var _ = fx;
        var asked = new List<string>();
        fx.Vm.ConfirmDismissibleAsync = notice => { asked.Add(notice.Key); return Task.FromResult(new DismissibleNoticeAnswer(true, false)); };

        Assert.False(await fx.Vm.Gyro4All.InstallAsync(fx.Vm, "winmm.dll"));

        Assert.Empty(asked);
        Assert.StartsWith(Gyro4AllDeploymentService.AntiCheatMessage, fx.Vm.StatusText);
        Assert.Empty(_requests);
    }

    [Theory]
    [InlineData(GameVacStatus.Yes, true)]
    [InlineData(GameVacStatus.Unknown, true)]
    [InlineData(GameVacStatus.No, false)]
    [InlineData(GameVacStatus.NotRead, false)]
    public async Task RhiCli_NeedsConfirmation_ForAVacGame_UnlessForced(GameVacStatus vac, bool asks)
    {
        var (fx, game) = await StartAsync(vac);
        using var _ = fx;
        _requests.Clear();
        Task<ControlReply> Send(bool force) => fx.Vm.RunControlRequestAsync(new ControlRequest(ControlPipe.ProtocolVersion, "gyro4all", game.Name, null, null, "install",
            force ? new() { ["force"] = "true" } : null), CancellationToken.None);

        var reply = await Send(force: false);

        if (asks)
        {
            Assert.Equal(ControlErrorCodes.NeedsConfirmation, reply.Error!.Code);
            Assert.Contains("Anti-Cheat", reply.Error.Message + " " + reply.Error.Hint);
            Assert.Empty(_requests);
            Assert.Null(fx.Records.Find(game, ManagedComponentKind.Gyro4All));
            reply = await Send(force: true);
        }
        Assert.NotEqual(ControlErrorCodes.NeedsConfirmation, reply.Error?.Code);
        Assert.NotEmpty(_requests); // answered (or nothing to ask): on to the download (offline here)
    }
}
