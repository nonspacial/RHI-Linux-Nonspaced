using Avalonia.Controls;
using Avalonia.LogicalTree;
using RHI.Desktop.Localization;
using RHI.Core.Models;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Launch;

namespace RHI.Core.Tests;

/// <summary>
/// #336 (upstream 2.9.6.3): Minimise while a game runs. RHI minimises when it launches a game and comes back as it was (normal or
/// maximised) when the last one it launched closes; it is left alone when the user had it in the tray or minimised, or brought it
/// back meanwhile; under gamescope it is never minimised; it never comes back while a game still runs.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class MinimiseForGameTests
{
    private sealed class FakeWindow : IMinimisableWindow
    {
        public bool IsShown { get; set; } = true;
        public bool IsMinimised { get; set; }
        public bool IsMaximised { get; set; }
        public bool IsActive { get; set; } = true;
        public List<string> Calls { get; } = [];
        public void Minimise() { IsMinimised = true; IsActive = false; Calls.Add("minimise"); }
        public void Restore(bool maximised) { IsMinimised = false; IsMaximised = maximised; IsActive = true; Calls.Add(maximised ? "restore maximised" : "restore normal"); }
        public void BringToFront() { IsMinimised = false; IsActive = true; Calls.Add("front"); }
    }

    private static (MinimiseForGame Minimise, FakeWindow Window) New(bool on = true, bool canMinimise = true)
    {
        var window = new FakeWindow();
        return (new MinimiseForGame(window, () => on, canMinimise), window);
    }

    [Fact]
    public void ALaunch_Minimises_AndTheGameClosing_BringsRhiBackMaximisedAsItWas()
    {
        var (minimise, window) = New();
        window.IsMaximised = true;
        Assert.True(minimise.Launched());
        Assert.True(window.IsMinimised);
        Assert.Equal(GameEndReturn.Back, minimise.Ended());
        Assert.Equal(["minimise", "restore maximised"], window.Calls);
    }

    [Fact]
    public void GameAThenGameB_BClosingKeepsRhiMinimised_AClosingBringsItBack_WithTheControllerAskingToo()
    {
        // Round 1 S2: Spotlight's controller asks for RHI back after each game; it goes through the same coordinator.
        var (minimise, window) = New();
        window.IsMaximised = true;
        Assert.True(minimise.Launched(bringBackOnClose: true)); // A
        Assert.True(minimise.Launched(bringBackOnClose: true)); // B
        Assert.Equal(GameEndReturn.None, minimise.Ended()); // B closes: A still runs
        Assert.True(window.IsMinimised);
        Assert.Equal(GameEndReturn.Back, minimise.Ended()); // A closes
        Assert.Equal(["minimise", "restore maximised"], window.Calls); // the state from before the minimise
    }

    [Fact]
    public void TheControllerAlone_BringsRhiToTheFront_OnlyOnceTheLastLaunchedGameCloses()
    {
        var (minimise, window) = New(on: false);
        window.IsActive = false; // the game has the focus
        Assert.True(minimise.Launched(bringBackOnClose: true));
        Assert.True(minimise.Launched(bringBackOnClose: true));
        Assert.Equal(GameEndReturn.None, minimise.Ended());
        Assert.Empty(window.Calls);
        Assert.Equal(GameEndReturn.Back, minimise.Ended());
        Assert.Equal(["front"], window.Calls);
    }

    [Fact]
    public void OnlyLaunchesMadeWhileOneIsOn_AreWatched_EachUntilItsOwnEnd()
    {
        // Round 1 C5.
        var on = false;
        var window = new FakeWindow();
        var minimise = new MinimiseForGame(window, () => on, canMinimise: true);
        Assert.False(minimise.Launched()); // the option off, no controller: nothing to watch
        Assert.Equal(0, minimise.Watched);
        on = true;
        Assert.True(minimise.Launched());
        Assert.Equal(1, minimise.Watched);
        Assert.Equal(GameEndReturn.Back, minimise.Ended());
        Assert.Equal(0, minimise.Watched);
        Assert.Equal(GameEndReturn.None, minimise.Ended()); // a stray end changes nothing
        Assert.True(minimise.Launched()); // the next launch starts afresh
        Assert.True(window.IsMinimised);
    }

    // Round 3: each launch is followed with LaunchedGameWatch (the watch Defer while gaming uses), by its rules, with a clock the
    // follow's delay moves on.
    private sealed class Launches
    {
        public DateTime Now = new(2026, 12, 16, 20, 0, 0, DateTimeKind.Utc);
        public readonly HashSet<string> Running = [];
        public readonly LaunchedGameWatch Watch;
        public Launches() => Watch = new LaunchedGameWatch(g => g.Name, new Probe(this), () => Now);
        public Func<DateTime, bool> Script = _ => false; // whether the game runs at a time
        public TimeSpan Elapsed => Now - Start;
        private readonly DateTime Start = new(2026, 12, 16, 20, 0, 0, DateTimeKind.Utc);
        public Task Delay(TimeSpan step, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Now += step;
            return Task.CompletedTask;
        }
        public Launch Launch(DetectedGame game)
        {
            Watch.Launched(game);
            return Watch.Latest(game)!.Value;
        }
        private sealed class Probe(Launches owner) : IGameRunningProbe
        {
            public bool IsRunning(DetectedGame game) => owner.Running.Contains(game.Name) || owner.Script(owner.Now);
        }
    }

    private static readonly DetectedGame Quest = new() { Name = "Quest", InstallPath = "/g/quest" };

    // Mutant: FollowAsync returning on Starting (not only on an end) brings RHI back at once here.
    [Fact]
    public async Task AGameSeenAfterTwoMinutes_KeepsRhiMinimisedWhileItRuns_AndItsCloseBringsRhiBack()
    {
        var (minimise, window) = New();
        var launches = new Launches();
        var start = launches.Now;
        launches.Script = now => now - start >= TimeSpan.FromMinutes(2) && now - start < TimeSpan.FromMinutes(40);
        var launch = launches.Launch(Quest);
        Assert.True(minimise.Launched());
        var how = await MinimiseForGame.FollowAsync(() => launches.Watch.Follow(launch), launches.Delay, CancellationToken.None);
        Assert.Equal(LaunchState.Closed, how);
        Assert.True(launches.Elapsed >= TimeSpan.FromMinutes(40)); // followed to the close
        Assert.True(window.IsMinimised);
        Assert.Equal(GameEndReturn.Back, minimise.End(how!.Value));
        Assert.Equal(["minimise", "restore normal"], window.Calls);
        Assert.False(launches.Watch.AnyRunning()); // the same watch Defer while gaming reads: closed
    }

    // Round 2 S7 on LaunchedGameWatch's rules: a launch not seen within its three minutes is forgotten, and that is not a close:
    // RHI stays minimised (a note), and a game that shows up later is not RHI's launch any more. Mutant: End treating
    // NeverShowedUp as Ended restores RHI here.
    [Fact]
    public async Task AGameNotSeenWithinThreeMinutes_LeavesRhiMinimised_WithANote_EvenIfItShowsUpLater()
    {
        var (minimise, window) = New();
        var launches = new Launches();
        var start = launches.Now;
        launches.Script = now => now - start >= TimeSpan.FromMinutes(4) && now - start < TimeSpan.FromMinutes(10);
        var launch = launches.Launch(Quest);
        Assert.True(minimise.Launched());
        var how = await MinimiseForGame.FollowAsync(() => launches.Watch.Follow(launch), launches.Delay, CancellationToken.None);
        Assert.Equal(LaunchState.NeverShowedUp, how);
        Assert.InRange(launches.Elapsed, LaunchedGameWatch.AppearWithin, LaunchedGameWatch.AppearWithin + GameExitWatcher.Poll * 2);
        Assert.Equal(GameEndReturn.LeftAlone, minimise.End(how!.Value)); // the note's moment
        Assert.True(window.IsMinimised);
        Assert.Equal(0, minimise.Watched);
        launches.Now = start + TimeSpan.FromMinutes(5); // the game shows up late, then closes
        Assert.Equal(LaunchState.NeverShowedUp, launches.Watch.Follow(launch));
        Assert.False(launches.Watch.AnyRunning());
        Assert.Equal(["minimise"], window.Calls); // never forward on its own
        Assert.Contains("stopped waiting for Size Test", UiLocalizationService.Format("Win.GaveUpWaiting", "Size Test"));
        Assert.DoesNotContain("starts later", UiLocalizationService.Format("Win.GaveUpWaiting", "Size Test"));
    }

    // Mutant: Dropped bringing RHI back (as Ended does) restores it while B still runs, or when A never showed up.
    [Fact]
    public void ANeverSeenLaunch_AndARelaunch_EndWithoutBringingRhiBack_TheLastSeenCloseDoes()
    {
        var (minimise, window) = New();
        var launches = new Launches();
        var b = new DetectedGame { Name = "B", InstallPath = "/g/b" };
        var neverA = launches.Launch(new DetectedGame { Name = "A", InstallPath = "/g/a" });
        Assert.True(minimise.Launched());
        var firstB = launches.Launch(b);
        Assert.True(minimise.Launched());
        launches.Running.Add("B");
        Assert.Equal(LaunchState.Running, launches.Watch.Follow(firstB));
        launches.Now += TimeSpan.FromSeconds(30);
        var secondB = launches.Launch(b); // started again from RHI
        Assert.True(minimise.Launched());
        Assert.Equal(LaunchState.Relaunched, launches.Watch.Follow(firstB));
        Assert.Equal(GameEndReturn.None, minimise.End(LaunchState.Relaunched));
        launches.Now += LaunchedGameWatch.AppearWithin + TimeSpan.FromSeconds(1);
        Assert.Equal(LaunchState.NeverShowedUp, launches.Watch.Follow(neverA));
        Assert.Equal(GameEndReturn.None, minimise.End(LaunchState.NeverShowedUp)); // B still runs: no note, nothing moves
        Assert.True(window.IsMinimised);
        Assert.Equal(LaunchState.Running, launches.Watch.Follow(secondB));
        launches.Running.Remove("B");
        Assert.Equal(LaunchState.Closed, launches.Watch.Follow(secondB));
        Assert.Equal(GameEndReturn.Back, minimise.End(LaunchState.Closed));
        Assert.Equal(["minimise", "restore normal"], window.Calls);
    }

    [Fact]
    public async Task TheFollow_StopsWhenRhiCloses_AndANeverSeenLaunchTheUserBroughtBack_GetsNoNote()
    {
        var launches = new Launches();
        var launch = launches.Launch(Quest);
        launches.Running.Add("Quest");
        using var closing = new CancellationTokenSource();
        var looks = 0;
        LaunchState Look()
        {
            if (++looks == 3) closing.Cancel(); // RHI closes, say
            return launches.Watch.Follow(launch);
        }
        Assert.Null(await MinimiseForGame.FollowAsync(Look, launches.Delay, closing.Token));

        var (minimise, window) = New();
        minimise.Launched();
        window.IsMinimised = false; // the user brought RHI back
        Assert.Equal(GameEndReturn.None, minimise.End(LaunchState.NeverShowedUp));
        Assert.Equal(["minimise"], window.Calls);
    }

    [Fact]
    public void Off_InTheTray_OrAlreadyMinimised_RhiIsLeftAlone()
    {
        Assert.False(New(on: false).Minimise.Launched());
        var (tray, trayWindow) = New();
        trayWindow.IsShown = false;
        Assert.True(tray.Launched());
        Assert.Equal(GameEndReturn.None, tray.Ended());
        var (already, minimisedWindow) = New();
        minimisedWindow.IsMinimised = true;
        already.Launched();
        Assert.Equal(GameEndReturn.None, already.Ended());
        Assert.Empty(trayWindow.Calls.Concat(minimisedWindow.Calls));
    }

    [Fact]
    public void BroughtBackOrClosedToTheTray_WhileTheGameRuns_RhiStaysAsTheUserPutIt()
    {
        var (minimise, window) = New();
        minimise.Launched();
        window.IsMinimised = false; // the user brought RHI back
        Assert.Equal(GameEndReturn.LeftAlone, minimise.Ended());
        var (tray, trayWindow) = New();
        tray.Launched();
        trayWindow.IsShown = false; // closed to the tray
        Assert.Equal(GameEndReturn.LeftAlone, tray.Ended());
        Assert.Equal(["minimise"], window.Calls);
        Assert.Equal(["minimise"], trayWindow.Calls);
    }

    [Theory]
    [InlineData(null, "KDE", true)]
    [InlineData("gamescope-0", "KDE", false)] // a program gamescope runs
    [InlineData(null, "gamescope", false)] // a Steam Deck's Game Mode
    [InlineData(null, null, true)]
    public void UnderGamescope_RhiIsNeverMinimised(string? gamescopeDisplay, string? desktop, bool can)
    {
        var env = new Dictionary<string, string?> { ["GAMESCOPE_WAYLAND_DISPLAY"] = gamescopeDisplay, ["XDG_CURRENT_DESKTOP"] = desktop };
        Assert.Equal(can, MinimiseForGame.CanMinimise(k => env.GetValueOrDefault(k)));
        Assert.Equal(can, New(canMinimise: can).Minimise.Launched());
    }

    [Fact]
    public async Task TheRow_IsInLaunchAndPresets_WhenAGameStarts_RightColumn_AndIsSaved()
    {
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        var dialog = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null));
        var view = new RHI.Desktop.Views.Dialogs.SettingsDialogView { DataContext = dialog };
        var combo = view.GetLogicalDescendants().OfType<ComboBox>().Single(c => c.Name == "MinimiseWhileGameRuns");
        var section = combo.GetLogicalAncestors().OfType<StackPanel>().First(p => p.Tag as string == "Section:Launch");
        Assert.NotNull(section);
        var texts = combo.GetLogicalAncestors().OfType<Border>().Last(b => b.Classes.Contains("settingsCard") || b.Classes.Contains("card"))
            .GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.True(texts.IndexOf("RHI's window") < texts.IndexOf("Minimise while a game runs"), string.Join(" | ", texts));
        dialog.UseSaveScheduler(run => run());
        dialog.MinimiseWhileGameRuns = true;
        dialog.FlushSave();
        Assert.True(new RHI.Platform.Linux.Settings.LinuxSettingsStore(fx.Settings.SettingsPath).Load().MinimiseWhileGameRuns);
        Assert.True(fx.Vm.MinimiseWhileGameRuns);
    }
}
