using RHI.Core.Models;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Launch;
using RHI.Platform.Linux.Paths;

namespace RHI.Core.Tests;

/// <summary>
/// Council r1 (upstream MainWindow.UninstallGame.cs): Uninstall game turns Block Steam updates off only after every refusal
/// it can make, and on again whenever the game is still installed afterwards: a refusal after it, Stop waiting in Steam's
/// window, and the wait giving up. A game that went keeps it off (its manifest went with it).
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class UninstallSteamBlockTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-unin-block-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private sealed class FakeRunner : IGameUninstallRunner
    {
        public bool SteamRunning;
        public bool OpenUri(string uri) => true;
        public bool Start(IReadOnlyList<string> argv) => true;
        public Task<int> RunAsync(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken) => Task.FromResult(0);
        public bool IsSteamRunning() => SteamRunning;
    }

    private FreedesktopTrash Trash() => new(Path.Combine(_root, "Trash"), _ => "/", () => new DateTime(2026, 12, 16), "1000");

    // Hades in a Steam library, Block Steam updates on (chattr +i on its manifest).
    private async Task<(ViewModelFixture Fx, DetectedGame Game, string Folder, string Manifest)> BlockedAsync(bool steamRunning = false)
    {
        var steamapps = Directory.CreateDirectory(Path.Combine(_root, "library", "steamapps")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(steamapps, "common", "Hades")).FullName;
        File.WriteAllText(Path.Combine(folder, "Hades.exe"), "MZ");
        var manifest = Path.Combine(steamapps, "appmanifest_1145360.acf");
        File.WriteAllText(manifest, "\"AppState\"\n{\n\t\"appid\"\t\t\"1145360\"\n\t\"name\"\t\t\"Hades\"\n\t\"installdir\"\t\t\"Hades\"\n\t\"StateFlags\"\t\t\"4\"\n}\n");
        var fx = await ViewModelFixture.StartAsync([new DetectedGame { Name = "Hades", Source = "Steam", SteamAppId = 1145360, InstallPath = folder }]);
        fx.Vm.GameUninstalls = new GameUninstallService(new FakeRunner { SteamRunning = steamRunning }, Trash());
        fx.Vm.ConfirmUninstallGameAsync = _ => Task.FromResult<MainWindowViewModel.UninstallGameChoice?>(new(false));
        fx.SteamPrivileged.Immutable.Add(manifest);
        return (fx, fx.Vm.AllLibraryGames.Single(), folder, manifest);
    }

    private static bool TurnedOff(ViewModelFixture fx, string manifest)
        => fx.SteamPrivileged.Calls.Any(call => call.Arguments.SequenceEqual([FakePrivilegedRunner.Chattr, "-i", manifest]));

    [Fact]
    public async Task AModThatCantGo_RefusesBeforeBlockSteamUpdatesIsTouched()
    {
        var (fx, game, folder, manifest) = await BlockedAsync();
        using var _ = fx;
        var reframework = Path.Combine(folder, "dinput8.dll");
        File.WriteAllText(reframework, "re framework");
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.REFramework, BinaryDirectory = folder,
            Files = [new() { Path = reframework, Sha256 = null }], // its removal would refuse
        });

        var line = await fx.Vm.UninstallGameAsync(game);

        Assert.StartsWith("Hades wasn't uninstalled: RHI couldn't remove all of its mods.", line);
        Assert.False(TurnedOff(fx, manifest));
        Assert.Contains(manifest, fx.SteamPrivileged.Immutable);
    }

    [Fact]
    public async Task AFolderThatMayNotGo_RefusesBeforeBlockSteamUpdatesIsTouched()
    {
        var (fx, game, folder, manifest) = await BlockedAsync();
        using var _ = fx;
        Directory.CreateDirectory(Path.Combine(folder, "drive_c")); // a Wine prefix inside the game's folder

        var line = await fx.Vm.UninstallGameAsync(game);

        Assert.StartsWith("Hades wasn't uninstalled", line);
        Assert.True(Directory.Exists(folder));
        Assert.False(TurnedOff(fx, manifest));
        Assert.Contains(manifest, fx.SteamPrivileged.Immutable);
    }

    [Fact]
    public async Task StopWaitingInSteamsWindow_TurnsBlockSteamUpdatesBackOn()
    {
        var (fx, game, _, manifest) = await BlockedAsync(steamRunning: true);
        using var __ = fx;
        var saved = MainWindowViewModel.UninstallPoll;
        MainWindowViewModel.UninstallPoll = TimeSpan.FromMilliseconds(20);
        try
        {
            await fx.Vm.UninstallGameAsync(game); // Steam's uninstall window opens; RHI waits
            Assert.True(TurnedOff(fx, manifest)); // Steam needs to take the manifest

            fx.Vm.CardMenuFor(fx.Vm.Games.Single())[^1].Command.Execute(null); // Stop waiting for the uninstall
            await fx.Vm.UninstallWait.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.True(File.Exists(manifest));
            Assert.Contains(manifest, fx.SteamPrivileged.Immutable); // on again
        }
        finally { MainWindowViewModel.UninstallPoll = saved; }
    }

    [Fact]
    public async Task TheWaitGivingUp_TurnsBlockSteamUpdatesBackOn_AndAGameThatWentKeepsItOff()
    {
        var (fx, game, _, manifest) = await BlockedAsync(steamRunning: true);
        using var __ = fx;
        var (poll, limit) = (MainWindowViewModel.UninstallPoll, MainWindowViewModel.UninstallWaitLimit);
        MainWindowViewModel.UninstallPoll = TimeSpan.FromMilliseconds(20);
        MainWindowViewModel.UninstallWaitLimit = TimeSpan.FromMilliseconds(100);
        try
        {
            await fx.Vm.UninstallGameAsync(game);
            await fx.Vm.UninstallWait.WaitAsync(TimeSpan.FromSeconds(10)); // the user closed Steam's window: still installed

            Assert.Contains(manifest, fx.SteamPrivileged.Immutable);

            MainWindowViewModel.UninstallWaitLimit = TimeSpan.FromSeconds(20);
            fx.SteamPrivileged.Calls.Clear();
            await fx.Vm.UninstallGameAsync(game);
            File.Delete(manifest); // this time Steam uninstalled it
            await fx.Vm.UninstallWait.WaitAsync(TimeSpan.FromSeconds(20));

            Assert.DoesNotContain(fx.SteamPrivileged.Calls, call => call.Arguments.SequenceEqual([FakePrivilegedRunner.Chattr, "+i", manifest]));
        }
        finally { (MainWindowViewModel.UninstallPoll, MainWindowViewModel.UninstallWaitLimit) = (poll, limit); }
    }
}
