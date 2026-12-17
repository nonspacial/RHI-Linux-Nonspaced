using System.Diagnostics;
using RHI.Platform.Linux.Overlay;

namespace RHI.Core.Tests;

/// <summary>
/// w15/overlay (#315, upstream GamePauser): Pause the game while open stops the game's processes with SIGSTOP and resumes
/// them on every way out — the overlay closing (Esc, B, the key, Back to game all call Resume), RHI quitting or throwing
/// (its exit hooks call Resume), RHI killed (the watchdog: RHI's own binary in its watchdog mode) and RHI crashing (the
/// record read on the next start). Fix round 1: each pause has its own record with its owner (S1), only the launch's own
/// tree is stopped (C6), signals go through pidfds checked by start time (S2) and a failed SIGCONT stays recorded (C11).
/// Real stand-in processes (sh and sleep) are paused here; their state is read from /proc.
/// </summary>
public sealed class OverlayPauseTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rhi-overlay-pause-" + Guid.NewGuid().ToString("N"));
    private readonly List<ProcessEntry> _started = [];

    public OverlayPauseTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        // Only what this test started, each checked by its start time.
        foreach (var entry in Enumerable.Reverse(_started))
        {
            LinuxProcessTable.Instance.SignalIfSame(entry, ProcessSignals.Continue);
            LinuxProcessTable.Instance.SignalIfSame(entry, 9); // SIGKILL
        }
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string Folder => Path.Combine(_dir, "state", "overlay-pauses");

    private void Track(int pid)
    {
        if (LinuxProcessTable.Instance.Get(pid) is { } entry) _started.Add(entry);
    }

    private static int ChildOf(int parent) => WaitFor(() => LinuxProcessTable.Instance.All().FirstOrDefault(p => p.ParentPid == parent).Pid);

    /// <summary>A stand-in game: a shell whose arguments name <paramref name="exe"/>, with a sleep under it (its helper).</summary>
    private (int Game, int Helper) StartGame(string exe)
    {
        var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("sleep 300 & wait");
        start.ArgumentList.Add("game");
        start.ArgumentList.Add(exe);
        var game = Process.Start(start)!;
        Track(game.Id);
        var helper = ChildOf(game.Id);
        Assert.True(helper > 0, "the stand-in's helper did not start");
        Track(helper);
        return (game.Id, helper);
    }

    /// <summary>
    /// A stand-in RHI that launched the stand-in game (the game is its child, as a launch shell is RHI's): the pause records it
    /// as its owner, so a test can kill it.
    /// </summary>
    private (int Rhi, int Game, int Helper) StartRhiWithGame(string exe)
    {
        var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("/bin/sh -c 'sleep 300 & wait' game \"$1\" & wait");
        start.ArgumentList.Add("rhi");
        start.ArgumentList.Add(exe);
        var rhi = Process.Start(start)!;
        Track(rhi.Id);
        var game = ChildOf(rhi.Id);
        Assert.True(game > 0, "the stand-in game did not start");
        Track(game);
        var helper = ChildOf(game);
        Assert.True(helper > 0, "the stand-in's helper did not start");
        Track(helper);
        return (rhi.Id, game, helper);
    }

    private static void Kill9(int pid)
    {
        Assert.True(LinuxProcessTable.Instance.Get(pid) is { } entry && LinuxProcessTable.Instance.SignalIfSame(entry, 9));
        Assert.True(WaitFor(() => LinuxProcessTable.Instance.Get(pid) is null or { State: 'Z' } ? 1 : 0) == 1);
    }

    /// <summary>The watchdog as RHI starts it: RHI's own binary (here the build next to the tests) in its watchdog mode.</summary>
    private static ProcessStartInfo? Watchdog(string record)
    {
        var appHost = Path.Combine(AppContext.BaseDirectory, "RHI");
        Assert.True(File.Exists(appHost) && File.Exists(Path.Combine(AppContext.BaseDirectory, "RHI.runtimeconfig.json")),
            "RHI's own binary is not next to the tests");
        return PauseWatchdog.CommandFor(record, appHost, null);
    }

    private static int WaitFor(Func<int> probe, int ms = 3000)
    {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < ms)
        {
            var value = probe();
            if (value != 0) return value;
            Thread.Sleep(20);
        }
        return 0;
    }

    private static char State(int pid) => LinuxProcessTable.Instance.Get(pid)?.State ?? '?';

    private static bool Stopped(int pid) => State(pid) is 'T' or 't';

    private string GameExe(string name = "StandIn") => Path.Combine(_dir, "games", name, name + ".exe");

    private string[] Records() => Directory.Exists(Folder) ? Directory.GetFiles(Folder, "*.txt") : [];

    [Fact]
    public void Pause_StopsTheGameAndItsHelper_AndResumeStartsThemAgain_AndRemovesItsRecord()
    {
        var exe = GameExe();
        var (game, helper) = StartGame(exe);
        var pauser = new GamePauser(Folder);

        Assert.Equal(PauseOutcome.Paused, pauser.Pause(exe));
        Assert.True(WaitFor(() => Stopped(game) && Stopped(helper) ? 1 : 0) == 1, $"not stopped: {State(game)} {State(helper)}");
        var record = pauser.RecordPath!;
        Assert.True(File.Exists(record));
        var text = PauseRecord.Read(record)!;
        Assert.Equal(Environment.ProcessId, text.OwnerPid);
        Assert.Equal(Path.GetFileNameWithoutExtension(record), text.Token);
        Assert.Equal(PauseOutcome.AlreadyPaused, pauser.Pause(exe));

        pauser.Resume();
        Assert.True(WaitFor(() => !Stopped(game) && !Stopped(helper) ? 1 : 0) == 1, $"still stopped: {State(game)} {State(helper)}");
        Assert.False(File.Exists(record));
        Assert.False(pauser.IsPaused);
        pauser.Resume(); // any number of times
    }

    [Fact]
    public void Pause_StopsNothing_WhenNoProcessNamesTheGame()
    {
        var (game, helper) = StartGame(GameExe());
        var pauser = new GamePauser(Folder);
        Assert.Equal(PauseOutcome.NotRunning, pauser.Pause(GameExe("Other")));
        Thread.Sleep(100);
        Assert.False(Stopped(game));
        Assert.False(Stopped(helper));
        Assert.Empty(Records());
    }

    [Fact]
    public void Pause_NeverStopsAProcessOutsideTheLaunch_ThatNamesTheSameExecutable()
    {
        // The stand-in runs under the test process, not under this "RHI": another copy, or a tool given the path.
        var exe = GameExe();
        var (outside, outsideHelper) = StartGame(exe);
        var (rhi, _, _) = StartRhiWithGame(GameExe("Launched"));
        var pauser = new GamePauser(Folder, ownPid: rhi);
        Assert.Equal(PauseOutcome.NotRunning, pauser.Pause(exe));
        Thread.Sleep(100);
        Assert.False(Stopped(outside));
        Assert.False(Stopped(outsideHelper));
        Assert.Empty(Records());
    }

    [Fact]
    public void TwoRhis_EachResumesOnlyItsOwnPause_AndANewStartLeavesTheLiveOnesRecord()
    {
        var (rhiA, gameA, helperA) = StartRhiWithGame(GameExe("A"));
        var (rhiB, gameB, helperB) = StartRhiWithGame(GameExe("B"));
        var a = new GamePauser(Folder, ownPid: rhiA);
        var b = new GamePauser(Folder, ownPid: rhiB);
        Assert.Equal(PauseOutcome.Paused, a.Pause(GameExe("A")));
        Assert.Equal(PauseOutcome.Paused, b.Pause(GameExe("B")));
        Assert.True(WaitFor(() => Stopped(gameA) && Stopped(gameB) ? 1 : 0) == 1);
        Assert.Equal(2, Records().Length);
        Assert.NotEqual(a.RecordPath, b.RecordPath);

        a.Resume();
        Assert.True(WaitFor(() => !Stopped(gameA) && !Stopped(helperA) ? 1 : 0) == 1);
        Assert.True(Stopped(gameB) && Stopped(helperB)); // B's pause is B's
        Assert.Equal([b.RecordPath!], Records());

        // A third RHI starting: B still runs, so its record is left to it.
        Assert.Equal(0, GamePauser.ResumeLeftovers(Folder));
        Assert.True(Stopped(gameB));

        Kill9(rhiB); // B dies without its watchdog: the next start resumes what it left
        Assert.Equal(2, GamePauser.ResumeLeftovers(Folder));
        Assert.True(WaitFor(() => !Stopped(gameB) && !Stopped(helperB) ? 1 : 0) == 1);
        Assert.Empty(Records());
    }

    [Fact]
    public void Watchdog_RhisOwnBinary_ResumesTheGame_WhenRhiIsKilledWhileItIsPaused()
    {
        var exe = GameExe();
        var (rhi, game, helper) = StartRhiWithGame(exe);
        var pauser = new GamePauser(Folder, ownPid: rhi, watchdogStart: Watchdog);
        Assert.Equal(PauseOutcome.Paused, pauser.Pause(exe));
        var watchdog = pauser.WatchdogPid!.Value;
        Track(watchdog);
        var args = LinuxProcessTable.Instance.CommandLine(watchdog);
        Assert.Contains(PauseWatchdog.Flag, args);
        Assert.True(WaitFor(() => Stopped(game) && Stopped(helper) ? 1 : 0) == 1);
        var record = pauser.RecordPath!;

        Kill9(rhi); // SIGKILL: RHI runs no code
        Assert.True(WaitFor(() => !Stopped(game) && !Stopped(helper) ? 1 : 0, 8000) == 1, $"still stopped: {State(game)} {State(helper)}");
        Assert.True(WaitFor(() => File.Exists(record) ? 0 : 1) == 1, "the watchdog left the record");
        Assert.True(WaitFor(() => LinuxProcessTable.Instance.Get(watchdog) is null or { State: 'Z' } ? 1 : 0) == 1, "the watchdog still runs");
    }

    [Fact]
    public void Watchdog_LeavesTheGamePaused_WhileRhiRuns_AndEndsAfterANormalResume()
    {
        var exe = GameExe();
        var (rhi, game, _) = StartRhiWithGame(exe);
        var pauser = new GamePauser(Folder, ownPid: rhi, watchdogStart: Watchdog);
        Assert.Equal(PauseOutcome.Paused, pauser.Pause(exe));
        var watchdog = pauser.WatchdogPid!.Value;
        Track(watchdog);
        Thread.Sleep(2500); // the watchdog has looked twice
        Assert.True(Stopped(game));
        pauser.Resume();
        Assert.True(WaitFor(() => LinuxProcessTable.Instance.Get(watchdog) is null or { State: 'Z' } ? 1 : 0) == 1, "the watchdog still runs");
        Assert.False(Stopped(game));
    }

    [Fact]
    public void Watchdog_ResumesOnlyItsOwnRecord()
    {
        var (rhiA, gameA, _) = StartRhiWithGame(GameExe("A"));
        var (rhiB, gameB, _) = StartRhiWithGame(GameExe("B"));
        var a = new GamePauser(Folder, ownPid: rhiA, watchdogStart: Watchdog);
        var b = new GamePauser(Folder, ownPid: rhiB, watchdogStart: Watchdog);
        Assert.Equal(PauseOutcome.Paused, a.Pause(GameExe("A")));
        Assert.Equal(PauseOutcome.Paused, b.Pause(GameExe("B")));
        Track(a.WatchdogPid!.Value);
        Track(b.WatchdogPid!.Value);
        Kill9(rhiA);
        Assert.True(WaitFor(() => !Stopped(gameA) ? 1 : 0, 8000) == 1);
        Thread.Sleep(1500);
        Assert.True(Stopped(gameB)); // B's watchdog waits for B
        b.Resume();
        Assert.False(Stopped(gameB));
    }

    [Fact]
    public void ExitHook_ResumesTheGame_WhenRhiQuits()
    {
        // ProcessExit can't be raised in a test; the hook calls the same Resume, which every close path uses. Checked here:
        // the hook is put in place by the first pause (one subscriber), so RHI quitting reaches Resume.
        var exe = GameExe();
        StartGame(exe);
        var pauser = new GamePauser(Folder);
        var hooked = typeof(GamePauser).GetField("_hooked", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        Assert.False((bool)hooked.GetValue(pauser)!);
        pauser.Pause(exe);
        Assert.True((bool)hooked.GetValue(pauser)!);
        pauser.Resume();
    }

    [Fact]
    public void TerminatingException_ResumesTheGame_ThroughTheUisOneExceptionHook()
    {
        var exe = GameExe();
        var (game, helper) = StartGame(exe);
        var pauser = new GamePauser(Folder);
        RHI.Desktop.Diagnostics.UiExceptionGuard.Terminating += pauser.Resume; // as MainWindow.Overlay.cs subscribes it
        try
        {
            Assert.Equal(PauseOutcome.Paused, pauser.Pause(exe));
            Assert.True(WaitFor(() => Stopped(game) ? 1 : 0) == 1);
            RHI.Desktop.Diagnostics.UiExceptionGuard.RaiseTerminating(); // what the AppDomain hook runs for a terminating exception
            Assert.True(WaitFor(() => !Stopped(game) && !Stopped(helper) ? 1 : 0) == 1);
            Assert.Empty(Records());
        }
        finally { RHI.Desktop.Diagnostics.UiExceptionGuard.Terminating -= pauser.Resume; }
    }

    // ---- the rules, on a made-up process table -------------------------------------------------------------------------

    private sealed class FakeTable(params (ProcessEntry Entry, string[] Args)[] rows) : IProcessTable
    {
        public readonly List<(int Pid, int Signal)> Signals = [];
        public readonly HashSet<int> Refuse = [];
        public readonly Dictionary<int, ProcessEntry> Rows = rows.ToDictionary(r => r.Entry.Pid, r => r.Entry);
        public readonly Dictionary<int, string[]> Args = rows.ToDictionary(r => r.Entry.Pid, r => r.Args);
        public ProcessEntry? Get(int pid) => Rows.TryGetValue(pid, out var e) ? e : null;
        public IReadOnlyList<ProcessEntry> All() => Rows.Values.ToList();
        public IReadOnlyList<string> CommandLine(int pid) => Args.TryGetValue(pid, out var a) ? a : [];
        public bool SignalIfSame(ProcessEntry entry, int signal)
        {
            // As the pidfd does: a number given to another program (another start time) is never signalled.
            if (!Rows.TryGetValue(entry.Pid, out var now) || now.StartTime != entry.StartTime || Refuse.Contains(entry.Pid)) return false;
            Signals.Add((entry.Pid, signal));
            Rows[entry.Pid] = now with { State = signal == ProcessSignals.Stop ? 'T' : 'S' };
            return true;
        }
    }

    private static (ProcessEntry, string[]) P(int pid, int parent, string name, params string[] args) => (new ProcessEntry(pid, parent, 'S', (ulong)pid * 10, name), args);

    private const string Exe = "/games/Stand In/StandIn.exe";

    [Fact]
    public void Tree_IsTheDeepestProcessNamingTheGame_InsideItsLaunch_NeverRhiItsParentsWineserverOrAnOutsideCopy()
    {
        var table = new FakeTable(
            P(1, 0, "systemd"),
            P(9, 1, "steam", "/home/u/.steam/steam"),
            P(10, 9, "reaper", "/home/u/.steam/ubuntu12_32/reaper", "SteamLaunch", "AppId=123", "--", "/rt/_v2-entry-point", "--", "/proton", "waitforexitandrun", Exe),
            P(11, 10, "python3", "python3", "/proton", "waitforexitandrun", Exe),
            P(12, 11, "steam.exe", @"C:\windows\system32\steam.exe", Exe),
            P(13, 12, "StandIn.exe", @"Z:\games\Stand In\StandIn.exe"),
            P(14, 13, "CrashHandler.e", @"Z:\games\Stand In\CrashHandler.exe"),
            P(15, 13, "wineserver", "/proton/files/bin/wineserver"),
            P(16, 9, "reaper", "/home/u/.steam/ubuntu12_32/reaper", "SteamLaunch", "AppId=999", "--", Exe), // another AppID's launch
            P(17, 16, "StandIn.exe", @"Z:\games\Stand In\StandIn.exe"),
            P(20, 1, "other.exe", @"Z:\games\Other\Other.exe"),
            P(21, 1, "StandIn.exe", @"Z:\games\Stand In\StandIn.exe"),  // a copy no launch of RHI's or Steam's started
            P(22, 1, "less", "less", Exe),                              // a tool given the path
            P(30, 1, "fish", "fish", Exe),         // RHI's parent names the game (run from a terminal): never stopped
            P(31, 30, "RHI", "/opt/rhi/RHI", Exe), // RHI itself
            P(32, 31, "sh", "/bin/sh", "-c", "launch", Exe),
            P(33, 32, "StandIn.exe", @"Z:\games\Stand In\StandIn.exe"));
        Assert.Equal([13, 14, 33], GameProcessTree.Find(table, Exe, ownPid: 31, steamAppId: 123).Select(p => p.Pid));
        Assert.Equal([33], GameProcessTree.Find(table, Exe, ownPid: 31).Select(p => p.Pid)); // not Steam: RHI's launch only
    }

    [Fact]
    public void Resume_LeavesAProcessWhoseNumberWasGivenToAnotherProgram()
    {
        var table = new FakeTable(P(1, 0, "systemd"), P(5, 1, "RHI"), P(13, 5, "StandIn.exe", @"Z:\games\Stand In\StandIn.exe"));
        var pauser = new GamePauser(Folder, table, ownPid: 5);
        Assert.Equal(PauseOutcome.Paused, pauser.Pause(Exe));
        table.Rows[13] = new ProcessEntry(13, 1, 'T', 999, "someone else"); // the game went; its number is another program's
        table.Signals.Clear();
        pauser.Resume();
        Assert.Empty(table.Signals);
        Assert.Empty(Records());
    }

    [Fact]
    public void Resume_KeepsAProcessWhoseContinueFailed_InItsRecord_ForTheWatchdogAndTheNextStart()
    {
        var table = new FakeTable(P(1, 0, "systemd"), P(5, 1, "RHI"),
            P(13, 5, "StandIn.exe", @"Z:\games\Stand In\StandIn.exe"), P(14, 13, "helper"));
        var pauser = new GamePauser(Folder, table, ownPid: 5);
        Assert.Equal(PauseOutcome.Paused, pauser.Pause(Exe));
        var record = pauser.RecordPath!;
        table.Refuse.Add(13);
        pauser.Resume();
        Assert.Equal('S', table.Rows[14].State);
        Assert.Equal([(13, 130UL)], PauseRecord.Read(record)!.Processes); // kept, the helper gone from it
        Assert.True(pauser.IsPaused); // still owed a resume (Sol round 2, S11)

        table.Refuse.Clear();
        table.Rows.Remove(5); // that RHI is gone: the next start tries again
        Assert.Equal(1, GamePauser.ResumeLeftovers(Folder, table, ownPid: 6));
        Assert.Equal('S', table.Rows[13].State);
        Assert.False(File.Exists(record));
    }

    [Fact]
    public void AFailedResume_StaysPending_IsTriedAgainOnTheNextResume_AndANewPauseNeverReplacesItsRecordOrWatchdog()
    {
        var table = new FakeTable(P(1, 0, "systemd"), P(5, 1, "RHI"),
            P(13, 5, "StandIn.exe", @"Z:\games\Stand In\StandIn.exe"), P(14, 13, "helper"));
        var watchdogs = 0;
        var pauser = new GamePauser(Folder, table, ownPid: 5, watchdogStart: _ => { watchdogs++; return null; });
        Assert.Equal(PauseOutcome.Paused, pauser.Pause(Exe));
        var record = pauser.RecordPath!;
        table.Refuse.Add(13);
        pauser.Resume(); // SIGCONT refused: the game is still stopped
        Assert.Equal('T', table.Rows[13].State);
        Assert.True(pauser.IsPaused);
        Assert.Equal(record, pauser.RecordPath);

        // The overlay opened again meanwhile, the game still stopped and SIGCONT still refused: no new pause replaces the
        // unresolved one or starts another watchdog, and the overlay is told (Sol round 3, S18)
        Assert.Equal(PauseOutcome.ResumePending, pauser.Pause(Exe));
        Assert.Equal(1, watchdogs);
        Assert.Equal([record], Records());

        table.Refuse.Clear();
        pauser.Resume(); // the next close (or RHI's exit hook) tries again
        Assert.Equal('S', table.Rows[13].State);
        Assert.False(pauser.IsPaused);
        Assert.Empty(Records());
        Assert.Equal(PauseOutcome.Paused, pauser.Pause(Exe)); // resolved: a new pause is fine again
        pauser.Resume();
    }

    [Fact]
    public void AnOwedResume_ThatResolvedAnotherWay_NoLongerBlocksTheNextPause()
    {
        var table = new FakeTable(P(1, 0, "systemd"), P(5, 1, "RHI"), P(13, 5, "StandIn.exe", @"Z:\games\Stand In\StandIn.exe"));
        var pauser = new GamePauser(Folder, table, ownPid: 5);
        Assert.Equal(PauseOutcome.Paused, pauser.Pause(Exe));
        table.Refuse.Add(13);
        pauser.Resume(); // SIGCONT refused once
        Assert.True(pauser.IsPaused);

        // The player restarted the game meanwhile: the old process is gone, a new one runs under RHI's launch
        table.Rows.Remove(13);
        table.Rows[15] = new ProcessEntry(15, 5, 'S', 150, "StandIn.exe");
        table.Args[15] = [@"Z:\games\Stand In\StandIn.exe"];
        Assert.Equal(PauseOutcome.Paused, pauser.Pause(Exe)); // checked first: nothing is owed any more
        Assert.Equal('T', table.Rows[15].State);
        Assert.Equal([(15, 150UL)], PauseRecord.Read(Assert.Single(Records()))!.Processes); // only the new pause's record
        pauser.Resume();
        Assert.Equal('S', table.Rows[15].State);
        Assert.False(pauser.IsPaused);
    }

    [Fact]
    public void AnOwedResume_OfAGameAlreadyRunningAgain_IsResolved_AndTheGameIsPausedAgain()
    {
        var table = new FakeTable(P(1, 0, "systemd"), P(5, 1, "RHI"), P(13, 5, "StandIn.exe", @"Z:\games\Stand In\StandIn.exe"));
        var pauser = new GamePauser(Folder, table, ownPid: 5);
        Assert.Equal(PauseOutcome.Paused, pauser.Pause(Exe));
        table.Refuse.Add(13);
        pauser.Resume();
        table.Refuse.Clear();
        table.Rows[13] = table.Rows[13] with { State = 'S' }; // resumed another way (kill -CONT, a tool)
        Assert.Equal(PauseOutcome.Paused, pauser.Pause(Exe));
        Assert.Equal('T', table.Rows[13].State);
        pauser.Resume();
    }

    [Fact]
    public void ThePauseNote_SaysWhenAnOwedResumeKeptTheGameFromBeingPaused()
    {
        Assert.Null(RHI.Desktop.Views.Overlay.OverlayWindow.PauseNote(PauseOutcome.Paused));
        Assert.Null(RHI.Desktop.Views.Overlay.OverlayWindow.PauseNote(PauseOutcome.AlreadyPaused));
        Assert.StartsWith("The game isn't paused", RHI.Desktop.Views.Overlay.OverlayWindow.PauseNote(PauseOutcome.ResumePending));
    }

    [Fact]
    public void Leftovers_ResumeOnlyRecordedProcessesThatAreStillTheSameAndStopped_IncludingTheOldSingleRecord()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllLines(Path.Combine(Folder, "5-x.txt"), ["owner 5 50 5-x", "13 130", "14 140", "15 150"]);
        var legacy = Path.Combine(_dir, "state", "overlay-paused.txt");
        File.WriteAllLines(legacy, ["rhi 4 40", "16 160"]);
        File.WriteAllLines(Path.Combine(Folder, "7-y.txt"), ["owner 7 70 7-y", "17 170"]); // RHI 7 still runs
        var table = new FakeTable(P(1, 0, "systemd"), P(7, 1, "RHI"), P(13, 1, "StandIn.exe"), P(14, 13, "helper"), P(15, 1, "reused"),
            P(16, 1, "Old.exe"), P(17, 7, "Theirs.exe"));
        table.Rows[13] = table.Rows[13] with { State = 'T' };
        table.Rows[14] = table.Rows[14] with { State = 'S' };                    // running again: not counted (council r1: SIGCONT, a stop may be pending)
        table.Rows[15] = new ProcessEntry(15, 1, 'T', 777, "someone else");       // number given to another program
        table.Rows[16] = table.Rows[16] with { State = 'T' };
        table.Rows[17] = table.Rows[17] with { State = 'T' };
        Assert.Equal(2, GamePauser.ResumeLeftovers(Folder, table, ownPid: 6, legacyRecord: legacy)); // RHIs 5 and 4 are gone
        Assert.Equal([(13, ProcessSignals.Continue), (14, ProcessSignals.Continue), (16, ProcessSignals.Continue)], table.Signals.OrderBy(s => s.Pid));
        Assert.Equal('T', table.Rows[17].State);
        Assert.Equal([Path.Combine(Folder, "7-y.txt")], Records());
        Assert.False(File.Exists(legacy));
    }

    [Fact]
    public void Leftovers_TreatAReusedOwnerNumberAsGone()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllLines(Path.Combine(Folder, "7-y.txt"), ["owner 7 70 7-y", "17 170"]);
        var table = new FakeTable(P(1, 0, "systemd"), P(17, 1, "Game.exe"));
        table.Rows[7] = new ProcessEntry(7, 1, 'S', 12345, "not RHI"); // 7's number now another program's
        table.Rows[17] = table.Rows[17] with { State = 'T' };
        Assert.Equal(1, GamePauser.ResumeLeftovers(Folder, table, ownPid: 6));
    }

    [Fact]
    public void Pause_StopsNothing_WhenTheRecordCanNotBeWritten()
    {
        var blocker = Path.Combine(_dir, "file");
        File.WriteAllText(blocker, "");
        var table = new FakeTable(P(1, 0, "systemd"), P(5, 1, "RHI"), P(13, 5, "StandIn.exe", @"Z:\games\Stand In\StandIn.exe"));
        var pauser = new GamePauser(Path.Combine(blocker, "overlay-pauses"), table, ownPid: 5); // under a file
        Assert.Equal(PauseOutcome.NoRecord, pauser.Pause(Exe));
        Assert.Empty(table.Signals);
    }

    [Fact]
    public void Record_RoundTrips_AndRefusesWhatIsNotOne()
    {
        var record = new PauseRecord(5, 50, "5-abc", [(13, 130UL), (14, 140UL)]);
        Assert.Equal(record.Processes, PauseRecord.Parse(record.ToText())!.Processes);
        Assert.Equal("5-abc", PauseRecord.Parse(record.ToText())!.Token);
        Assert.Null(PauseRecord.Parse(""));
        Assert.Null(PauseRecord.Parse("owner x 50\n13 130"));
        Assert.Equal([(13, 130UL)], PauseRecord.Parse("owner 5 50 t\n1 10\n13 130\n-4 2\nnonsense")!.Processes); // never init
    }

    // ── Council r1: a stop that is still pending, and processes stopped before the pause ──────────────────────────

    // A table whose stops can arrive late (a process in 'D', or one the kernel hasn't scheduled yet: the stop is pending
    // until Wake) and whose state can fail to be read while the process is there.
    private sealed class PendingTable(params (ProcessEntry Entry, string[] Args)[] rows) : IProcessTable
    {
        public readonly List<(int Pid, int Signal)> Signals = [];
        public readonly HashSet<int> Delayed = [], Pending = [], Unreadable = [];
        public readonly Dictionary<int, ProcessEntry> Rows = rows.ToDictionary(r => r.Entry.Pid, r => r.Entry);
        private readonly Dictionary<int, string[]> _args = rows.ToDictionary(r => r.Entry.Pid, r => r.Args);
        public ProcessEntry? Get(int pid) => !Unreadable.Contains(pid) && Rows.TryGetValue(pid, out var e) ? e : null;
        public bool Exists(int pid) => Rows.ContainsKey(pid);
        public IReadOnlyList<ProcessEntry> All() => Rows.Values.Where(e => !Unreadable.Contains(e.Pid)).ToList();
        public IReadOnlyList<string> CommandLine(int pid) => _args.TryGetValue(pid, out var a) ? a : [];
        public bool SignalIfSame(ProcessEntry entry, int signal)
        {
            // As the pidfd does: the start time is read to check it is the same process (a failed read sends nothing)
            if (Get(entry.Pid) is not { } now || now.StartTime != entry.StartTime) return false;
            Signals.Add((entry.Pid, signal));
            if (signal == ProcessSignals.Stop && Delayed.Contains(entry.Pid)) Pending.Add(entry.Pid);
            else if (signal == ProcessSignals.Stop) Rows[entry.Pid] = now with { State = 'T' };
            else
            {
                Pending.Remove(entry.Pid); // SIGCONT discards a pending stop
                if (now.State is 'T' or 't') Rows[entry.Pid] = now with { State = 'S' };
            }
            return true;
        }

        /// <summary>The process runs again in the kernel: a pending stop lands now.</summary>
        public void Wake(int pid)
        {
            if (Pending.Remove(pid)) Rows[pid] = Rows[pid] with { State = 'T' };
            else if (Rows[pid].State == 'D') Rows[pid] = Rows[pid] with { State = 'S' };
        }
    }

    [Theory]
    [InlineData('D')] // in the kernel when the overlay opened: the stop lands once it wakes
    [InlineData('R')] // a stop the kernel hasn't delivered yet when the overlay closes
    public void AStopThatHasntLandedYet_IsCancelledAtResume_SoTheGameNeverStaysFrozen(char state)
    {
        var table = new PendingTable(P(1, 0, "systemd"), P(5, 1, "RHI"), P(13, 5, "StandIn.exe", @"Z:\games\Stand In\StandIn.exe"));
        table.Rows[13] = table.Rows[13] with { State = state };
        table.Delayed.Add(13);
        var pauser = new GamePauser(Folder, table, ownPid: 5);
        Assert.Equal(PauseOutcome.Paused, pauser.Pause(Exe));
        Assert.Contains(13, table.Pending);

        pauser.Resume();
        table.Wake(13);

        Assert.NotEqual('T', table.Rows[13].State);
        Assert.Equal([(13, ProcessSignals.Stop), (13, ProcessSignals.Continue)], table.Signals);
        Assert.False(pauser.IsPaused);
        Assert.Empty(Records());
    }

    [Fact]
    public void AProcessStoppedBeforeThePause_IsLeftOutOfBothPasses()
    {
        var table = new PendingTable(P(1, 0, "systemd"), P(5, 1, "RHI"), P(13, 5, "StandIn.exe", @"Z:\games\Stand In\StandIn.exe"),
            P(14, 13, "helper"), P(15, 13, "debugged"));
        table.Rows[15] = table.Rows[15] with { State = 't' }; // stopped by a debugger before the overlay opened
        var pauser = new GamePauser(Folder, table, ownPid: 5);

        Assert.Equal(PauseOutcome.Paused, pauser.Pause(Exe));
        Assert.Equal([13, 14], PauseRecord.Read(pauser.RecordPath!)!.Processes.Select(p => p.Pid).Order());
        pauser.Resume();

        Assert.DoesNotContain(table.Signals, s => s.Pid == 15);
        Assert.Equal('t', table.Rows[15].State); // still the debugger's
        Assert.Equal('S', table.Rows[13].State);
    }

    [Fact]
    public void AProcessWhoseStateCantBeRead_KeepsItsResume_UntilItCanBe()
    {
        var table = new PendingTable(P(1, 0, "systemd"), P(5, 1, "RHI"), P(13, 5, "StandIn.exe", @"Z:\games\Stand In\StandIn.exe"));
        var pauser = new GamePauser(Folder, table, ownPid: 5);
        Assert.Equal(PauseOutcome.Paused, pauser.Pause(Exe));
        var record = pauser.RecordPath!;

        table.Unreadable.Add(13); // /proc/13/stat can't be read just now; the process is there
        pauser.Resume();
        Assert.True(pauser.IsPaused); // owed, not taken for gone
        Assert.Equal([(13, 130UL)], PauseRecord.Read(record)!.Processes);
        Assert.Equal(0, GamePauser.ResumeRecord(record, PauseRecord.Read(record)!, table)); // the watchdog's pass keeps it too
        Assert.True(File.Exists(record));

        table.Unreadable.Clear();
        pauser.Resume();
        Assert.Equal('S', table.Rows[13].State);
        Assert.False(pauser.IsPaused);
        Assert.False(File.Exists(record));
    }
}
