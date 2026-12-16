using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Media;
using RHI.CliProtocol;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Desktop.Views;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Launch;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// #325 (upstream 2.9.6.7 / 2.9.6.10): Update All's tooltip lists each game and its updates; afterwards RHI lists what it did
/// not install and why; Components to check has DXVK and Luma (two lists of four); Defer while gaming holds the background
/// checks while a game RHI launched runs and runs them once it closes.
/// </summary>
[Collection(UiLanguageCollection.Name)]
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class UpdateAll29610Tests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rhi-update-all-29610-" + Guid.NewGuid().ToString("N"))).FullName;
    private readonly LinuxDeploymentRecordStore _records;

    public UpdateAll29610Tests()
    {
        _records = new LinuxDeploymentRecordStore(Path.Combine(_root, "deployments.json"));
        UiLocalizationService.Apply("en-US");
    }

    public void Dispose()
    {
        UiLocalizationService.Apply("en-US");
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    // ── Hover preview ──────────────────────────────────────────────────────────

    // The count needs one update per game; the tooltip needs every one. A pass that stops at the first update (as it did)
    // lists only ReShade here.
    [Fact]
    public async Task CheckPass_KeepsEveryComponentWithAnUpdate_InUpdateAllsOrder()
    {
        var game = Game("Lies of P", ManagedComponentKind.RenoDX, ManagedComponentKind.ReShade, ManagedComponentKind.ReLimiter);
        var backend = new Backend
        {
            [("Lies of P", ManagedComponentKind.ReShade)] = new(true, true, "newer"),
            [("Lies of P", ManagedComponentKind.RenoDX)] = new(true, true, "newer"),
        };

        var result = await new LinuxUpdateAllService(_records, backend).CheckOnlyAsync([game], NoFiles, stop: null);

        Assert.True(result!.Games[game]);
        Assert.Equal([ManagedComponentKind.ReShade, ManagedComponentKind.RenoDX], result.Updates[game]);
    }

    [Fact]
    public void TopBar_Tooltip_ListsEachGameAndItsUpdates_ByName_AtMostTwenty()
    {
        var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "b", "a", "c" };
        var bar = new TopBarPresenter(() => DateTimeOffset.UtcNow, () => null, () => covered);
        bar.NoteCheckPass(new Dictionary<string, bool> { ["a"] = true, ["b"] = true, ["c"] = false }, 0,
            new Dictionary<string, (string, IReadOnlyList<string>)> { ["a"] = ("Zeta", ["ReShade", "RenoDX"]), ["b"] = ("Alpha", ["OptiScaler"]) });

        Assert.Equal("Alpha: OptiScaler\nZeta: ReShade, RenoDX", bar.UpdateList);
        Assert.StartsWith("2 game(s) have updates.", bar.UpdateAllTip, StringComparison.Ordinal);
        Assert.EndsWith("\n\nUpdates for:\nAlpha: OptiScaler\nZeta: ReShade, RenoDX", bar.UpdateAllTip, StringComparison.Ordinal);

        bar.NoteGame("a", hasUpdate: false); // its own analysis: current now
        Assert.Equal("Alpha: OptiScaler", bar.UpdateList);
        bar.NoteGame("c", hasUpdate: true, "Mid", ["RE Framework"]);
        Assert.Equal("Alpha: OptiScaler\nMid: RE Framework", bar.UpdateList);

        for (var i = 0; i < 25; i++) covered.Add("g" + i);
        bar.NoteCheckPass(Enumerable.Range(0, 25).ToDictionary(i => "g" + i, _ => true), 0,
            Enumerable.Range(0, 25).ToDictionary(i => "g" + i, i => ($"Game {i:00}", (IReadOnlyList<string>)["ReShade"])));
        var lines = bar.UpdateList.Split('\n');
        Assert.Equal(TopBarPresenter.ListedGames + 1, lines.Length);
        Assert.Equal("…and 7 more", lines[^1]); // 27 games with updates, 20 named

        bar.UpdateAllRan();
        Assert.Equal("", bar.UpdateList);
    }

    // ── "Some updates weren't installed" ───────────────────────────────────────

    [Fact]
    public void NotUpdated_IsWhatFailed_WasDeferred_OrIsHeld_WithTheReason()
    {
        var result = new LinuxUpdateAllResult([
            new("Updated", ManagedComponentKind.ReShade, true, true, false, "updated"),
            new("Current", ManagedComponentKind.ReShade, true, false, false, "current"),
            new("Broken", ManagedComponentKind.RenoDX, false, false, false, "The download failed."),
            new("Running", ManagedComponentKind.ReShade, true, false, true, "Game is running; update deferred until a later Update All/background pass."),
            new("Held", ManagedComponentKind.ShortFuse, true, false, false, "held", HeldBy: "NR Cost Scaler"),
            new("Left out", ManagedComponentKind.OptiScaler, true, false, false, LinuxUpdateAllService.LeftOutMessage, Excluded: true),
            new("Offline", ManagedComponentKind.RenoDX, true, false, false, "offline", Unchecked: true),
            new("Blocked", ManagedComponentKind.ReLimiter, false, false, false, "no target", Blocked: true),
        ]);

        var left = UpdatesViewModel.NotUpdated(result);

        Assert.Equal(["Blocked", "Broken", "Held", "Running"], left.Select(i => i.Game));
        Assert.Equal("The download failed.", left.Single(i => i.Game == "Broken").Reason);
        Assert.Equal(UiLocalizationService.Text("Ui.UpdateAllBlocked"), left.Single(i => i.Game == "Blocked").Reason);
        Assert.Equal(LinuxManagedComponentService.DisplayDependencyName(ManagedComponentKind.RenoDX), left.Single(i => i.Game == "Broken").Component);
    }

    // The test host has no theme or font manager, so text isn't measured here (as in the repo's other layout tests): what keeps
    // the window on screen is its structure — Close docked below a scrolling list that never scrolls sideways, every line wrapping.
    [Fact]
    public void UpdatesLeftDialog_ScrollsItsList_UnderACloseButtonThatStaysOnScreen_AndWrapsEveryLine()
    {
        var items = Enumerable.Range(0, 30).Select(i => new UpdateLeftItem($"A game with a long name number {i}", "Display Commander",
            "The release could not be downloaded because GitHub's request limit was reached; try again in an hour.")).ToList();
        var closed = false;
        var content = Assert.IsType<DockPanel>(UpdatesLeftDialog.Content(items, () => closed = true));
        Assert.Equal("Some updates weren't installed", UpdatesLeftDialog.Title);

        var close = content.Children.OfType<Button>().Single();
        Assert.Equal("UpdatesLeftClose", close.Name);
        Assert.Equal(Dock.Bottom, DockPanel.GetDock(close)); // outside the scrolling part: always on screen
        var scroller = content.Children.OfType<ScrollViewer>().Single();
        Assert.Same(content.Children[^1], scroller); // the last child fills what is left
        Assert.Equal(Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, scroller.HorizontalScrollBarVisibility);
        Assert.Equal(Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, scroller.VerticalScrollBarVisibility);
        Assert.True(scroller.MaxHeight <= 420);
        var list = Assert.IsType<StackPanel>(scroller.Content);
        Assert.Equal(31, list.Children.Count); // the tip, then one row per update
        Assert.All(list.GetLogicalDescendants().OfType<TextBlock>(), t => Assert.Equal(TextWrapping.Wrap, t.TextWrapping));
        var row = Assert.IsType<StackPanel>(list.Children[1]);
        Assert.Equal(["A game with a long name number 0: Display Commander", items[0].Reason], row.Children.OfType<TextBlock>().Select(t => t.Text));
        close.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.True(closed);
    }

    // ── Components to check: DXVK and Luma ─────────────────────────────────────

    [Theory]
    [InlineData(ManagedComponentKind.DxvkHdr)]
    [InlineData(ManagedComponentKind.LumaFramework)]
    public async Task ComponentsToCheck_DxvkAndLuma_LeaveThemOutOfUpdateAll_InEveryGame(ManagedComponentKind kind)
    {
        var settings = new LinuxAppSettings { GlobalSkipDxvkUpdates = kind == ManagedComponentKind.DxvkHdr, GlobalSkipLumaUpdates = kind == ManagedComponentKind.LumaFramework };
        var store = new UpdateInclusionStore(Path.Combine(_root, "inclusion.json"), () => UpdateInclusionStore.GlobalSkipsFrom(settings));
        var game = Game("Any", kind);
        Assert.Equal(UpdateExclusion.AllGames, store.ExclusionFor(game, kind));
        Assert.Equal(UpdateExclusion.None, store.ExclusionFor(game, ManagedComponentKind.ReShade));

        var backend = new Backend { [("Any", kind)] = new(true, true, "newer") };
        backend.Exclusions = store;
        var result = await new LinuxUpdateAllService(_records, backend).RunAsync([game], _ => [], LinuxUpdateRunMode.Background);
        Assert.Equal(1, result.ExcludedCount);
        Assert.Empty(backend.Checked); // never checked, never updated
    }

    [Fact]
    public async Task Settings_ComponentsToCheck_IsTwoListsOfFour_WithDxvkAndLuma_AndDeferWhileGaming_SavesItsChoices()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var dialog = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null));
        var view = new RHI.Desktop.Views.Dialogs.SettingsDialogView { DataContext = dialog };
        dialog.UseSaveScheduler(run => run());
        dialog.Composed();

        var grid = view.GetLogicalDescendants().OfType<Avalonia.Controls.Primitives.UniformGrid>().Single(g => g.Name == "ComponentsToCheck");
        var columns = grid.Children.OfType<StackPanel>().ToList();
        Assert.Equal(2, columns.Count);
        Assert.Equal(new[] { ManagedComponentKind.ReShade, ManagedComponentKind.RenoDX, ManagedComponentKind.ReLimiter, ManagedComponentKind.DisplayCommander }
            .Select(LinuxManagedComponentService.DisplayDependencyName), columns[0].Children.OfType<CheckBox>().Select(b => b.Content as string));
        Assert.Equal(["OptiScaler", "RE Framework", "DXVK", "Luma"], columns[1].Children.OfType<CheckBox>().Select(b => b.Content as string));

        columns[1].Children.OfType<CheckBox>().Single(b => b.Name == "UpdateAllIncludes" + ManagedComponentKind.DxvkHdr).IsChecked = false;
        dialog.DeferUpdatesWhileGaming = true; // the row's switch writes this (and saves)
        dialog.FlushSave();
        var saved = fx.Settings.Load();
        Assert.True(saved.GlobalSkipDxvkUpdates);
        Assert.False(saved.GlobalSkipLumaUpdates);
        Assert.True(saved.DeferUpdatesWhileGaming);
        Assert.Contains(view.GetLogicalDescendants().OfType<Control>(), c => c.Name == "DeferUpdatesWhileGaming");
    }

    [Fact]
    public async Task Cli_SettingsSet_CheckDxvkAndCheckLuma_AreComponentsToCheck()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var off = await fx.Vm.RunControlRequestAsync(R("settings-set", new() { ["check-dxvk"] = "off", ["check-luma"] = "off" }), CancellationToken.None);
        Assert.True(off.Ok, off.Error?.Message);
        Assert.True(fx.Settings.Load().GlobalSkipDxvkUpdates);
        Assert.True(fx.Settings.Load().GlobalSkipLumaUpdates);
        var get = await fx.Vm.RunControlRequestAsync(R("settings-get"), CancellationToken.None);
        Assert.False(get.Result!["checkDxvkUpdates"]!.GetValue<bool>());

        Assert.True((await fx.Vm.RunControlRequestAsync(R("settings-set", new() { ["check-luma"] = "on" }), CancellationToken.None)).Ok);
        Assert.False(fx.Settings.Load().GlobalSkipLumaUpdates);
        Assert.True(fx.Settings.Load().GlobalSkipDxvkUpdates);
        Assert.Equal(ControlErrorCodes.Usage, (await fx.Vm.RunControlRequestAsync(R("settings-set", new() { ["check-dxvk"] = "maybe" }), CancellationToken.None)).Error!.Code);
    }

    // ── Defer while gaming ────────────────────────────────────────────────────

    [Fact]
    public void LaunchedGameWatch_CountsAGameFromItsLaunch_UntilItCloses_OrNeverShowsUp()
    {
        var now = new DateTime(2026, 12, 16, 20, 0, 0, DateTimeKind.Utc);
        var running = new HashSet<string>();
        var watch = new LaunchedGameWatch(g => g.Name, new Probe(running), () => now);
        var slow = new DetectedGame { Name = "Slow", InstallPath = "/g/slow" };
        var quick = new DetectedGame { Name = "Quick", InstallPath = "/g/quick" };
        Assert.False(watch.AnyRunning());

        watch.Launched(slow);
        Assert.True(watch.AnyRunning()); // still starting (Steam hands it over)
        now += LaunchedGameWatch.AppearWithin + TimeSpan.FromSeconds(1);
        Assert.False(watch.AnyRunning()); // never showed up: forgotten

        watch.Launched(quick);
        running.Add("Quick");
        now += TimeSpan.FromHours(2);
        Assert.True(watch.AnyRunning()); // seen: running however long it takes
        running.Remove("Quick");
        Assert.False(watch.AnyRunning()); // closed
        running.Add("Quick");
        Assert.False(watch.AnyRunning()); // a later start from Steam itself is not RHI's launch
    }

    // C6: a relaunch while the watch looks at the game is not overwritten by the earlier launch's time. Mutant: writing back
    // the entry read before the probe forgets the relaunch here.
    [Fact]
    public void LaunchedGameWatch_ARelaunchDuringALook_KeepsItsOwnStart()
    {
        var now = new DateTime(2026, 12, 16, 20, 0, 0, DateTimeKind.Utc);
        var game = new DetectedGame { Name = "Quick", InstallPath = "/g/quick" };
        LaunchedGameWatch? watch = null;
        var relaunch = false;
        var probe = new CallbackProbe(_ =>
        {
            if (!relaunch) return true;
            relaunch = false;
            now += TimeSpan.FromSeconds(5);
            watch!.Launched(game); // the user starts it again while this look runs
            return false; // the first run has just closed
        });
        watch = new LaunchedGameWatch(g => g.Name, probe, () => now);
        watch.Launched(game);
        Assert.True(watch.AnyRunning()); // seen running
        relaunch = true;
        Assert.True(watch.AnyRunning()); // closed, but started again during the look: still starting
        Assert.True(watch.AnyRunning());
    }

    // Round 4 S10 (w15/settings-ui-rest): two looks overlap (Defer while gaming's and Minimise's): the older one's "not running",
    // answered after a newer one saw the game running, never ends the launch. Mutant: applying every look's answer as it comes
    // back closes it here.
    [Fact]
    public async Task LaunchedGameWatch_AnOlderNotRunning_AnsweredAfterANewerRunning_LeavesTheLaunchRunning()
    {
        var now = new DateTime(2026, 12, 16, 20, 0, 0, DateTimeKind.Utc);
        var game = new DetectedGame { Name = "Quick", InstallPath = "/g/quick" };
        var looks = 0;
        using var olderStarted = new ManualResetEventSlim();
        using var olderMayAnswer = new ManualResetEventSlim();
        var probe = new CallbackProbe(_ =>
        {
            switch (Interlocked.Increment(ref looks))
            {
                case 1: return true; // seen running
                case 2: olderStarted.Set(); olderMayAnswer.Wait(); return false; // read /proc a moment before the game's process was found again
                default: return true;
            }
        });
        var watch = new LaunchedGameWatch(g => g.Name, probe, () => now);
        watch.Launched(game);
        var launch = watch.Latest(game)!.Value;
        Assert.Equal(LaunchState.Running, watch.Follow(launch));
        var older = Task.Run(() => watch.Follow(launch));
        olderStarted.Wait();
        Assert.Equal(LaunchState.Running, watch.Follow(launch)); // the newer look
        olderMayAnswer.Set();
        Assert.NotEqual(LaunchState.Closed, await older);
        Assert.Equal(LaunchState.Running, watch.Follow(launch));
        Assert.True(watch.AnyRunning());
    }

    private sealed class CallbackProbe(Func<DetectedGame, bool> running) : IGameRunningProbe
    {
        public bool IsRunning(DetectedGame game) => running(game);
    }

    // Mutant: dropping the hold (HoldWhileGaming always false) records a pass while the game runs and fails at once.
    [Fact]
    public async Task DeferWhileGaming_HoldsBothBackgroundChecks_UntilTheGameCloses_ThenRunsThem()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var updates = fx.Vm.Updates;
        var gaming = true;
        updates.GamingNow = () => gaming;
        var poll = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        updates.GamingPollDelay = async (_, token) => await poll.Task.WaitAsync(token);
        updates.LoopDelay = async (_, token) => await Task.Delay(Timeout.Infinite, token); // one pass each, then the interval
        var lastBefore = updates.LastPass;
        try
        {
            var settings = fx.Settings.Load();
            settings.AutoUpdateComponents = true;
            fx.Vm.Settings.SaveLinuxSettings(settings);
            updates.CheckLoopEnabled = true;
            updates.RestartBackgroundUpdateLoop(runImmediate: true);
            updates.RestartCheckLoop();
            await Until(() => updates.HeldPasses == (UpdatesViewModel.HeldPass.Background | UpdatesViewModel.HeldPass.Check), "both checks held");
            Assert.Equal(lastBefore, updates.LastPass); // a held pass is no check: "last checked" doesn't move
            Assert.Null(updates.LastCheckPass);

            gaming = false; // the game closed
            poll.TrySetResult();
            await updates.HeldWatch!.WaitAsync(TimeSpan.FromSeconds(30));
            await Until(() => updates.LastCheckPass is not null, "the held check pass ran");
            Assert.NotEqual(lastBefore, updates.LastPass); // the held background pass ran
            Assert.Equal(UpdatesViewModel.HeldPass.None, updates.HeldPasses);
        }
        finally { updates.StopBackgroundLoop(); }
    }

    [Fact]
    public async Task DeferWhileGaming_Off_RunsWhatWasHeld_AtOnce()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var updates = fx.Vm.Updates;
        var settings = fx.Settings.Load();
        settings.DeferUpdatesWhileGaming = true;
        fx.Vm.Settings.SaveLinuxSettings(settings);
        var running = new HashSet<string> { "Wine Quest" };
        fx.Vm.LaunchedGames.Launched(new DetectedGame { Name = "Wine Quest", InstallPath = "/g/wq" });
        updates.GamingPollDelay = (_, token) => Task.Delay(Timeout.Infinite, token); // the game never closes
        updates.LoopDelay = async (_, token) => await Task.Delay(Timeout.Infinite, token);
        updates.CheckLoopEnabled = true;
        try
        {
            updates.RestartCheckLoop(); // its first pass runs at once, and is held (the launch is still within its start-up window)
            await Until(() => updates.HeldPasses.HasFlag(UpdatesViewModel.HeldPass.Check), "the check pass held");

            settings = fx.Settings.Load();
            settings.DeferUpdatesWhileGaming = false;
            fx.Vm.Settings.SaveLinuxSettings(settings); // Settings saved: AdoptSettings resumes what was held
            await Until(() => updates.LastCheckPass is not null, "the held check pass ran once Defer while gaming was off");
        }
        finally { updates.StopBackgroundLoop(); }
    }

    // A game RHI never sees close must not stop updates for ever. Mutant: GamingHolds without the cap keeps the watch waiting
    // and fails here.
    [Fact]
    public async Task DeferWhileGaming_RunsTheHeldChecks_WhenAGameSeemsToRunPastTheCap()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var updates = fx.Vm.Updates;
        var now = new DateTimeOffset(2026, 12, 16, 20, 0, 0, TimeSpan.Zero);
        updates.Now = () => now;
        updates.GamingNow = () => true; // the game never seems to end
        updates.MaxGamingHold = TimeSpan.FromHours(6);
        updates.GamingPollInterval = TimeSpan.FromMinutes(30);
        var polls = 0;
        updates.GamingPollDelay = (wait, token) =>
        {
            if (polls >= 12) return Task.Delay(Timeout.Infinite, token); // S11: past the cap it watches on for the session's end
            now += wait;
            polls++;
            return Task.CompletedTask;
        };
        updates.LoopDelay = async (_, token) => await Task.Delay(Timeout.Infinite, token);
        updates.CheckLoopEnabled = true;
        try
        {
            updates.RestartCheckLoop();
            await Until(() => updates.LastCheckPass is not null, "the held check pass ran once the hold reached its cap");
            Assert.Equal(12, polls); // six hours of 30-minute looks, then it runs
            Assert.Equal(UpdatesViewModel.HeldPass.None, updates.HeldPasses);
            Assert.False(updates.HeldWatch!.IsCompleted); // still watching for that session to end
        }
        finally { updates.StopBackgroundLoop(); }
    }

    // S11: after the cap, the watch waits for that session to end; a new session after an idle gap is deferred again.
    // Mutant: a watch that stops at the cap leaves the old start behind and the second session isn't deferred.
    [Fact]
    public async Task DeferWhileGaming_ANewSessionAfterTheCap_IsDeferredAgain()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var updates = fx.Vm.Updates;
        var now = new DateTimeOffset(2026, 12, 16, 20, 0, 0, TimeSpan.Zero);
        updates.Now = () => now;
        var gaming = true;
        updates.GamingNow = () => gaming;
        updates.MaxGamingHold = TimeSpan.FromHours(6);
        updates.GamingPollInterval = TimeSpan.FromMinutes(30);
        var polls = 0;
        updates.GamingPollDelay = (wait, _) =>
        {
            now += wait;
            polls++;
            if (polls == 14) gaming = false; // the first session ends an hour after the cap
            return Task.CompletedTask;
        };
        updates.LoopDelay = async (_, token) => await Task.Delay(Timeout.Infinite, token);
        updates.CheckLoopEnabled = true;
        try
        {
            updates.RestartCheckLoop();
            await Until(() => updates.LastCheckPass is not null, "the held check ran at the cap");
            await updates.HeldWatch!.WaitAsync(TimeSpan.FromSeconds(30)); // and the watch saw the session end
            Assert.Equal(14, polls);

            now += TimeSpan.FromHours(2); // idle
            gaming = true; // a new session, before the next check
            Assert.True(updates.GamingHoldsForTesting()); // deferred again: the cap counts from this session's start
        }
        finally { updates.StopBackgroundLoop(); }
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    private static ControlRequest R(string command, Dictionary<string, string>? options = null)
        => new(ControlPipe.ProtocolVersion, command, null, null, null, null, options);

    private static async Task Until(Func<bool> done, string what)
    {
        for (var i = 0; i < 300 && !done(); i++) await Task.Delay(50);
        Assert.True(done(), what);
    }

    private static readonly Func<DetectedGame, CancellationToken, Task<IReadOnlyList<string>>> NoFiles = (_, _) => Task.FromResult<IReadOnlyList<string>>([]);

    private DetectedGame Game(string name, params ManagedComponentKind[] components)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        var exe = Path.Combine(dir, name + ".exe");
        File.WriteAllBytes(exe, [0x4D, 0x5A]);
        var game = new DetectedGame { Name = name, InstallPath = dir, ExecutablePath = exe, BinaryDirectory = dir, Source = "Manual", Runner = "Manual Windows" };
        foreach (var component in components)
            _records.Upsert(new LinuxDeploymentRecord
            {
                GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = component, BinaryDirectory = dir, Version = "1"
            });
        return game;
    }

    private sealed class Probe(HashSet<string> running) : IGameRunningProbe
    {
        public bool IsRunning(DetectedGame game) => running.Contains(game.Name);
    }

    private sealed class Backend : Dictionary<(string Game, ManagedComponentKind Component), ManagedUpdateCheck>, ILinuxManagedUpdateBackend
    {
        public List<(string, ManagedComponentKind)> Checked { get; } = [];
        public UpdateInclusionStore? Exclusions { get; set; }

        public Task<ManagedUpdateCheck> CheckManagedUpdateAsync(DetectedGame game, ManagedComponentKind component, IReadOnlyList<string> indexedFiles,
            CancellationToken cancellationToken = default)
        {
            Checked.Add((game.Name, component));
            return Task.FromResult(TryGetValue((game.Name, component), out var check) ? check : new ManagedUpdateCheck(true, false, "current"));
        }

        public Task<ComponentOperationResult> UpdateManagedAsync(DetectedGame game, ManagedComponentKind component, IReadOnlyList<string> indexedFiles,
            CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("not in these tests");

        public UpdateExclusion UpdateExclusionFor(DetectedGame game, ManagedComponentKind component)
            => Exclusions?.ExclusionFor(game, component) ?? UpdateExclusion.None;
    }
}

/// <summary>#327 (upstream 2.9.6.3): Spotlight keeps the covers it used last, at most 120.</summary>
public sealed class RecentCacheTests
{
    // Mutant: a Set that never evicts keeps all 200 and fails here.
    [Fact]
    public void KeepsTheEntriesUsedLast_UpToItsCapacity()
    {
        var cache = new RHI.Desktop.Views.RecentCache<string, object>(RHI.Desktop.Views.MainWindow.CoversKept, StringComparer.Ordinal);
        var first = new object();
        cache.Set("cover-0", first);
        for (var i = 1; i < 200; i++)
        {
            cache.Set("cover-" + i, new object());
            Assert.True(cache.TryGetValue("cover-0", out _), "a cover in use stays"); // used again each time: never the oldest
        }
        Assert.Equal(120, cache.Count);
        Assert.True(cache.TryGetValue("cover-0", out var kept));
        Assert.Same(first, kept);
        Assert.False(cache.TryGetValue("cover-1", out _)); // the oldest unused ones went
        Assert.True(cache.TryGetValue("cover-199", out _));
        cache.Clear();
        Assert.Equal(0, cache.Count);
    }
}
