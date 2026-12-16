using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// w15/library (#345, upstream 2.9.6.10 "Fully refresh one game"): Shift + click Refresh looks at the selected game from
/// scratch (its own store's scan, its analysis, its component records against the disk) and leaves its settings and every
/// other game alone.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class FullGameRefreshTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-refresh1-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private sealed class Counting(string name, Func<IReadOnlyList<DetectedGame>> games) : IGameDetector
    {
        public int Scans;
        public string Name => name;
        public Task<IReadOnlyList<DetectedGame>> DetectAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Scans);
            return Task.FromResult<IReadOnlyList<DetectedGame>>(games().Select(g => g.ShallowClone()).ToList());
        }
    }

    private string Dir(string name) => Directory.CreateDirectory(Path.Combine(_root, "games", name)).FullName;

    [Fact]
    public async Task ShiftRefresh_RescansOnlyThatGamesStore_DropsGoneRecords_AndTouchesNoOtherGame()
    {
        var hadesDir = Dir("Hades");
        var celesteDir = Dir("Celeste");
        var diabloDir = Dir("Diablo");
        var hadesEngine = "Unknown";
        var steam = new Counting("Steam", () =>
        [
            new DetectedGame { Name = "Hades", Source = "Steam", SteamAppId = 1145360, InstallPath = hadesDir, EngineHint = hadesEngine },
            new DetectedGame { Name = "Celeste", Source = "Steam", SteamAppId = 504230, InstallPath = celesteDir },
        ]);
        var lutris = new Counting("Lutris", () => [new DetectedGame { Name = "Diablo", Source = "Lutris", InstallPath = diabloDir }]);
        using var fx = await ViewModelFixture.StartAsync([], detectors: [steam, lutris]);
        var hades = fx.Vm.AllLibraryGames.Single(g => g.Name == "Hades");
        var celeste = fx.Vm.AllLibraryGames.Single(g => g.Name == "Celeste");
        var diablo = fx.Vm.AllLibraryGames.Single(g => g.Name == "Diablo");
        fx.Vm.SelectedGame = hades;
        fx.Vm.ToggleFavouriteCommand.Execute(null); // a setting of the game: kept

        // Hades: one record whose files are gone, one whose files are there. Celeste: a record whose files are gone too.
        File.WriteAllText(Path.Combine(hadesDir, "dxgi.dll"), "reshade");
        void Record(DetectedGame game, ManagedComponentKind kind, string dir, string file) => fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = kind, BinaryDirectory = dir,
            Files = [new() { Path = Path.Combine(dir, file) }],
        });
        Record(hades, ManagedComponentKind.ReShade, hadesDir, "dxgi.dll");
        Record(hades, ManagedComponentKind.ReLimiter, hadesDir, "relimiter.addon64"); // deleted by hand: gone
        Record(celeste, ManagedComponentKind.ReLimiter, celesteDir, "relimiter.addon64"); // gone too, but not this game's refresh
        hadesEngine = "Unreal Engine 4"; // what a fresh look finds
        var (steamBefore, lutrisBefore) = (steam.Scans, lutris.Scans);

        string? asked = null;
        fx.Vm.ConfirmGameRefreshAsync = prompt => { asked = prompt.Title; return Task.FromResult(true); };
        await fx.Vm.RefreshSelectedGameCommand.ExecuteAsync(null);

        Assert.Equal("Fully refresh Hades?", asked);
        // The game is selected again, so its page's "Ready — …" line can land after the refresh line, sooner or later:
        // either way the refresh result stays on the line (it was overwritten under load, w15 experimental gate).
        const string refreshed = "Hades refreshed. No longer installed: ReLimiter.";
        Assert.Contains(refreshed, fx.Vm.StatusText);
        fx.Vm.StatusText = "Ready — Hades: 1 files indexed in 2 ms"; // the page's line arriving late
        Assert.Contains(refreshed, fx.Vm.StatusText);
        Assert.Equal(steamBefore + 1, steam.Scans); // its own store's scan, once
        Assert.Equal(lutrisBefore, lutris.Scans); // the other stores are not scanned again
        var fresh = fx.Vm.AllLibraryGames.Single(g => g.Name == "Hades");
        Assert.NotSame(hades, fresh); // found again from scratch
        Assert.Equal("Unreal Engine 4", fresh.EngineHint);
        Assert.Same(fresh, fx.Vm.SelectedGame);
        Assert.True(fresh.IsFavourite); // its settings stay
        Assert.Same(celeste, fx.Vm.AllLibraryGames.Single(g => g.Name == "Celeste")); // other games untouched
        Assert.Same(diablo, fx.Vm.AllLibraryGames.Single(g => g.Name == "Diablo"));
        Assert.Equal([ManagedComponentKind.ReShade], fx.Records.FindAll(fresh).Select(r => r.Component));
        Assert.Single(fx.Records.FindAll(celeste)); // another game's stale record is left for its own refresh
    }

    [Fact]
    public async Task ShiftRefresh_WithoutAGame_OrWhileTheGameRuns_SaysSo_AndChangesNothing()
    {
        var running = new Running();
        var dir = Dir("Hades");
        using var fx = await ViewModelFixture.StartAsync([new DetectedGame { Name = "Hades", Source = "Steam", SteamAppId = 1145360, InstallPath = dir }],
            runningProbe: running);
        fx.Vm.SelectedGame = null;
        await fx.Vm.RefreshSelectedGameCommand.ExecuteAsync(null);
        Assert.StartsWith("Select a game first, then Shift + click Refresh.", fx.Vm.StatusText);

        var hades = fx.Vm.AllLibraryGames.Single();
        fx.Vm.SelectedGame = hades;
        running.Now = true;
        var (done, line) = await fx.Vm.FullRefreshGameAsync(hades);
        Assert.False(done);
        Assert.Equal("Hades is running. Close it and try again.", line);
        Assert.Same(hades, fx.Vm.AllLibraryGames.Single());
    }

    private sealed class Running : IGameRunningProbe
    {
        public bool Now;
        public bool IsRunning(DetectedGame game) => Now;
    }

    [Fact]
    public void RecordCheck_OnlyWhenTheFolderIsThere_AndOnlyRhisOwnFiles()
    {
        var dir = Dir("G");
        var gone = new LinuxDeploymentRecord { Component = ManagedComponentKind.OptiScaler, BinaryDirectory = dir, Files = [new() { Path = Path.Combine(dir, "nvngx.dll") }] };
        var unplugged = new LinuxDeploymentRecord { Component = ManagedComponentKind.OptiScaler, BinaryDirectory = Path.Combine(_root, "unplugged"), Files = [new() { Path = Path.Combine(_root, "unplugged", "x.dll") }] };
        var swapOnly = new LinuxDeploymentRecord { Component = ManagedComponentKind.Dlss, BinaryDirectory = dir, Files = [new() { Path = Path.Combine(dir, "nvngx_dlss.dll"), ExistedBeforeInstall = true }] };
        var configOnly = new LinuxDeploymentRecord { Component = ManagedComponentKind.ReShade, BinaryDirectory = dir, Files = [new() { Path = Path.Combine(dir, "ReShade.ini"), AllowUserChanges = true }] };
        Assert.Equal([gone], InstallRecordCheck.Gone([gone, unplugged, swapOnly, configOnly]));
    }
}
