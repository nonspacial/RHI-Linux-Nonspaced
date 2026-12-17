using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Launch;
using RHI.Platform.Linux.Paths;

namespace RHI.Core.Tests;

/// <summary>
/// Council r2 (should 10): a full Refresh while RHI waits for a store's uninstall replaces the game's instance. The tidy-up
/// looks the game up again by its key (upstream's <c>CleanUpUninstalledGameAsync</c>), so its folder goes to the Trash and
/// its entry leaves the list; and a folder that no longer matches the plan is never trashed.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class UninstallDuringRefreshTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-unin-refresh-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private sealed class Heroic(string folder) : IGameDetector
    {
        public volatile bool Listed = true;
        public volatile string Folder = folder;
        public string Name => "Heroic";
        public Task<IReadOnlyList<DetectedGame>> DetectAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<DetectedGame>>(Listed
                ? [new DetectedGame { Name = "Hollow Knight", Source = "Heroic/GOG", HeroicAppName = "hk", InstallPath = Folder }]
                : []);
    }

    private sealed class Runner : IGameUninstallRunner
    {
        public bool OpenUri(string uri) => true;
        public bool Start(IReadOnlyList<string> argv) => true;
        public Task<int> RunAsync(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken) => Task.FromResult(0);
        public bool IsSteamRunning() => false;
    }

    private FreedesktopTrash Trash() => new(Path.Combine(_root, "Trash"), _ => "/", () => new DateTime(2026, 12, 17), "1000");

    [Fact]
    public async Task AFullRefreshWhileTheStoreConfirmationIsOutstanding_StillTidiesUp()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "Heroic", "Hollow Knight")).FullName;
        File.WriteAllText(Path.Combine(folder, "hk.exe"), "MZ");
        var heroic = new Heroic(folder);
        using var fx = await ViewModelFixture.StartAsync([], detectors: [heroic]);
        fx.Vm.GameUninstalls = new GameUninstallService(new Runner(), Trash());
        var hk = fx.Vm.AllLibraryGames.Single(g => g.Name == "Hollow Knight");
        var saved = MainWindowViewModel.UninstallPoll;
        MainWindowViewModel.UninstallPoll = TimeSpan.FromMilliseconds(20);
        try
        {
            await fx.Vm.UninstallGameAsync(hk);
            await fx.Vm.RefreshCommand.ExecuteAsync(null); // the user's Refresh while Heroic still lists it
            Assert.NotSame(hk, fx.Vm.AllLibraryGames.Single(g => g.Name == "Hollow Knight"));

            heroic.Listed = false; // Heroic let go of it
            await fx.Vm.UninstallWait.WaitAsync(TimeSpan.FromSeconds(20));

            Assert.DoesNotContain(fx.Vm.AllLibraryGames, g => g.Name == "Hollow Knight");
            Assert.False(Directory.Exists(folder));
        }
        finally { MainWindowViewModel.UninstallPoll = saved; }
    }

    [Fact]
    public async Task AFolderThatNoLongerMatchesThePlan_IsNeverTrashed()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "Heroic", "Hollow Knight")).FullName;
        File.WriteAllText(Path.Combine(folder, "hk.exe"), "MZ");
        var heroic = new Heroic(folder);
        using var fx = await ViewModelFixture.StartAsync([], detectors: [heroic]);
        fx.Vm.GameUninstalls = new GameUninstallService(new Runner(), Trash());
        var hk = fx.Vm.AllLibraryGames.Single(g => g.Name == "Hollow Knight");
        var saved = MainWindowViewModel.UninstallPoll;
        MainWindowViewModel.UninstallPoll = TimeSpan.FromMilliseconds(20);
        try
        {
            await fx.Vm.UninstallGameAsync(hk);
            var elsewhere = Directory.CreateDirectory(Path.Combine(_root, "Heroic", "Hollow Knight (moved)")).FullName;
            heroic.Folder = elsewhere; // the game is somewhere else now: the folder the plan named isn't the game's
            await fx.Vm.RefreshCommand.ExecuteAsync(null);

            heroic.Listed = false;
            await fx.Vm.UninstallWait.WaitAsync(TimeSpan.FromSeconds(20));

            Assert.True(Directory.Exists(folder));
            Assert.True(Directory.Exists(elsewhere));
        }
        finally { MainWindowViewModel.UninstallPoll = saved; }
    }
}
