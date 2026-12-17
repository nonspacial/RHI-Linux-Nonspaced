using System.Text.Json;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Detection;
using RHI.Platform.Linux.Launch;
using RHI.Platform.Linux.Paths;

namespace RHI.Core.Tests;

/// <summary>
/// Council r2 (should 9, #410): Uninstall game for a Faugus game is done only once Faugus' own list, read whole, no longer has
/// the game's entry. A list that disappears, can't be read or is malformed can't tell, and a game whose executable went (an
/// unplugged drive) but is still listed isn't gone: the folder and the game's entry stay. The real Faugus detector on its own
/// lists, the real uninstall flow.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class FaugusUninstallTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-faugus-unin-").FullName;
    private string Home => Path.Combine(_root, "home");
    private string List => Path.Combine(Home, ".local", "share", "faugus-launcher", "games.json");
    private IReadOnlyList<FaugusGameDetector.Registry> Registries => FaugusGameDetector.Registries(Home, Path.Combine(Home, ".local", "share"), Path.Combine(Home, ".config"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    /// <summary>Faugus' detector on this test's own lists (the real one reads the user's).</summary>
    private sealed class Detector(FaugusUninstallTests owner) : IGameDetector
    {
        public string Name => FaugusGameDetector.SourceName;
        public Task<IReadOnlyList<DetectedGame>> DetectAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(FaugusGameDetector.DetectIn(owner.Registries, owner.Home, nativeOnPath: true, flatpakOnPath: false, cancellationToken));
    }

    private sealed class Runner : IGameUninstallRunner
    {
        public List<IReadOnlyList<string>> Started { get; } = [];
        public bool OpenUri(string uri) => true;
        public bool Start(IReadOnlyList<string> argv) { Started.Add(argv); return true; }
        public Task<int> RunAsync(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken) => Task.FromResult(0);
        public bool IsSteamRunning() => false;
    }

    private void WriteList(params object[] entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(List)!);
        File.WriteAllText(List, JsonSerializer.Serialize(entries));
        File.SetLastWriteTimeUtc(List, DateTime.UtcNow.AddSeconds(Random.Shared.Next(1, 1000))); // a new write time each time
    }

    private async Task<(ViewModelFixture Fx, DetectedGame Game, string Folder, string Exe, object Entry)> StartAsync()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Home, "Games", "Faugus Game")).FullName;
        var exe = Path.Combine(folder, "Game.exe");
        File.WriteAllText(exe, "MZ");
        var entry = new { title = "Faugus Game", gameid = "faugus-game", path = exe, prefix = Path.Combine(Home, "Faugus", "faugus-game") };
        WriteList(entry);
        var fx = await ViewModelFixture.StartAsync([], detectors: [new Detector(this)]);
        fx.Vm.GameUninstalls = new GameUninstallService(new Runner(), new FreedesktopTrash(Path.Combine(_root, "Trash"), _ => "/", () => new DateTime(2026, 12, 17), "1000"))
        {
            LocateFaugus = game => FaugusGameDetector.Locate(Registries, Home, game),
        };
        return (fx, fx.Vm.AllLibraryGames.Single(g => g.Name == "Faugus Game"), folder, exe, entry);
    }

    private static async Task Waiting(ViewModelFixture fx, DetectedGame game, string folder)
    {
        await Task.Delay(250);
        Assert.True(Directory.Exists(folder));
        Assert.Contains(game, fx.Vm.AllLibraryGames);
    }

    [Fact]
    public async Task AListThatDisappearsOrIsMalformed_CantTell_AndOnlyAListWithoutTheEntryFinishes()
    {
        var (fx, game, folder, _, entry) = await StartAsync();
        using var _fx = fx;
        var saved = MainWindowViewModel.UninstallPoll;
        MainWindowViewModel.UninstallPoll = TimeSpan.FromMilliseconds(20);
        try
        {
            await fx.Vm.UninstallGameAsync(game);
            File.Delete(List); // the list is gone (Faugus moved it, or its folder isn't there)
            await Waiting(fx, game, folder);
            File.WriteAllText(List, "{ not a list");
            File.SetLastWriteTimeUtc(List, DateTime.UtcNow.AddSeconds(2000));
            await Waiting(fx, game, folder);
            WriteList(entry); // still listed
            await Waiting(fx, game, folder);

            WriteList(); // Faugus removed it
            await fx.Vm.UninstallWait.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.DoesNotContain(fx.Vm.AllLibraryGames, g => g.Name == "Faugus Game");
            Assert.False(Directory.Exists(folder));
        }
        finally { MainWindowViewModel.UninstallPoll = saved; }
    }

    [Fact]
    public async Task AGameWhoseExecutableWent_ButIsStillListed_IsNotGone()
    {
        var (fx, game, folder, exe, _) = await StartAsync();
        using var _fx = fx;
        var saved = MainWindowViewModel.UninstallPoll;
        MainWindowViewModel.UninstallPoll = TimeSpan.FromMilliseconds(20);
        try
        {
            await fx.Vm.UninstallGameAsync(game);
            File.Delete(exe); // the executable went (the scan skips the entry), Faugus still lists it
            await Waiting(fx, game, folder);
        }
        finally
        {
            MainWindowViewModel.UninstallPoll = saved;
            fx.Vm.UninstallMenuItem(game).Command.Execute(null); // Stop waiting
            await fx.Vm.UninstallWait.WaitAsync(TimeSpan.FromSeconds(20));
        }
    }

    [Fact]
    public void ThePlan_NamesTheListAndTheGamesId()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Home, "Games", "Planned")).FullName;
        var exe = Path.Combine(folder, "Game.exe");
        File.WriteAllText(exe, "MZ");
        WriteList(new { title = "Planned", gameid = "planned-id", path = exe });
        var game = new DetectedGame { Name = "Planned", Source = FaugusGameDetector.SourceName, InstallPath = folder, ExecutablePath = exe };

        var plan = new GameUninstallService(new Runner()) { LocateFaugus = g => FaugusGameDetector.Locate(Registries, Home, g) }.Plan(game)!;

        Assert.Equal(new FaugusGameDetector.Entry(List, "planned-id", exe), plan.Faugus);
        Assert.Equal(FaugusGameDetector.ListState.Listed, FaugusGameDetector.StateOf(plan.Faugus!));
    }
}
