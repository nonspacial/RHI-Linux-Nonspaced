using RHI.Core.Models;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Launch;
using RHI.Platform.Linux.Paths;

namespace RHI.Core.Tests;

/// <summary>
/// Uninstall game… asks whether the game runs (a walk of every <c>/proc</c> entry) before its dialog (and again after it),
/// never on the UI thread: a slow walk must not freeze the window. The real view model on a one-thread UI stand-in.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class GameUninstallResponsivenessTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-unin-ui-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private sealed class FakeRunner : IGameUninstallRunner
    {
        public bool OpenUri(string uri) => true;
        public bool Start(IReadOnlyList<string> argv) => true;
        public Task<int> RunAsync(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken) => Task.FromResult(0);
        public bool IsSteamRunning() => false;
    }

    // Records, for each call, whether it ran on the UI stand-in's thread.
    private sealed class ThreadProbe : IGameRunningProbe
    {
        public UiThreadStandIn? Ui { get; set; }
        public List<bool> OnUiThread { get; } = [];
        public bool IsRunning(DetectedGame game)
        {
            lock (OnUiThread) OnUiThread.Add(Ui?.IsCurrent ?? false);
            return false;
        }
    }

    [Fact]
    public async Task UninstallGame_ChecksWhetherTheGameRuns_OffTheUiThread()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "library", "steamapps", "common", "Hades")).FullName;
        File.WriteAllText(Path.Combine(folder, "Hades.exe"), "MZ");
        File.WriteAllText(Path.Combine(_root, "library", "steamapps", "appmanifest_1145360.acf"), "\"AppState\" { }");
        var probe = new ThreadProbe();
        using var fx = await ViewModelFixture.StartAsync(
            [new DetectedGame { Name = "Hades", Source = "Steam", SteamAppId = 1145360, InstallPath = folder, BinaryDirectory = folder }],
            runningProbe: probe);
        fx.Vm.GameUninstalls = new GameUninstallService(new FakeRunner(), new FreedesktopTrash(Path.Combine(_root, "Trash"), _ => "/", () => DateTime.Now, "1000"));
        var asked = 0;
        fx.Vm.ConfirmUninstallGameAsync = _ =>
        {
            asked++;
            return Task.FromResult<MainWindowViewModel.UninstallGameChoice?>(null); // Cancel: nothing changes
        };
        var game = fx.Vm.AllLibraryGames.Single();
        using var ui = new UiThreadStandIn();
        probe.Ui = ui;

        await ui.RunAsync(() => fx.Vm.UninstallGameAsync(game));

        Assert.Equal(1, asked);
        lock (probe.OnUiThread)
        {
            Assert.NotEmpty(probe.OnUiThread);
            Assert.DoesNotContain(true, probe.OnUiThread);
        }
        Assert.True(Directory.Exists(folder));
    }
}
