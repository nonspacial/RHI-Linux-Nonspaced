using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// Council r1: "is a game running?" for the whole library is one look at the processes, matched against the games'
/// executables built once, never one /proc walk per game (the data move, the restore and Settings ask it on the UI thread,
/// and libraries have hundreds of games).
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class RunningProbeSnapshotTests
{
    private static DetectedGame Game(int i) => new() { Name = $"Game {i}", InstallPath = $"/games/Game {i}", ExecutablePath = $"/games/Game {i}/Game.exe" };

    [Fact]
    public void AnyRunning_ReadsTheProcessesOnce_ForTheWholeLibrary_AndMatchesWinesSpelling()
    {
        var reads = 0;
        IReadOnlyList<string>[] processes =
        [
            ["/usr/bin/fish"],
            ["/proton/files/bin/wine64-preloader", @"Z:\games\Game 37\Game.exe"],
            ["less", "/games/Game 99/readme.txt"],
        ];
        var probe = new LinuxGameRunningProbe(() => { reads++; return processes; });
        var library = Enumerable.Range(0, 200).Select(Game).ToList();

        Assert.True(probe.AnyRunning(library));
        Assert.Equal(1, reads);
        Assert.False(probe.AnyRunning(library.Where(g => g.Name != "Game 37").ToList()));
        Assert.Equal(2, reads);
        Assert.True(probe.IsRunning(library[37]));
        Assert.False(probe.IsRunning(library[99])); // a file in its folder isn't the game
    }

    private sealed class CountingProbe : IGameRunningProbe
    {
        public int Each, Whole;
        public bool IsRunning(DetectedGame game) { Each++; return false; }
        public bool AnyRunning(IReadOnlyList<DetectedGame> games) { Whole++; return false; }
    }

    [Fact]
    public async Task TheLibrarysCheck_IsOneLookForEveryGame_FromTheUiThreadToo()
    {
        var probe = new CountingProbe();
        using var fx = await ViewModelFixture.StartAsync(Enumerable.Range(0, 30).Select(Game).ToList(), runningProbe: probe);
        (probe.Each, probe.Whole) = (0, 0);

        Assert.False(fx.Vm.AnyGameRunning());
        Assert.False(await fx.Vm.AnyGameRunningAsync());

        Assert.Equal((0, 2), (probe.Each, probe.Whole));
    }
}
