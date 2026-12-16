using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// w15/library review round 1 (#342, M1–M5): path-based writes refused inside a safe-mode game, one transition per game at a
/// time, a put-back that failed keeps the session and can be retried, every newcomer kept under its own name, and start-up
/// recovery waits for a game that still runs.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class SafeModeRound1Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-safe-r1-{Guid.NewGuid():N}");

    public SafeModeRound1Tests() => SafeModeGate.ClearForTesting();

    public void Dispose()
    {
        SafeModeGate.ClearForTesting();
        if (Directory.Exists(_root))
            foreach (var dir in SafeFileEnumeration.Directories(_root, ignoreInaccessible: true).Prepend(_root).ToArray())
                try { File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private string Dir => Path.Combine(_root, "games", "Hades");
    private string JournalDir => Path.Combine(_root, "journal");

    private DetectedGame Game() => new()
    {
        Name = "Hades", Source = "Wine", InstallPath = Dir, BinaryDirectory = Dir, ExecutablePath = Path.Combine(Dir, "Hades.exe"),
        LaunchCommand = "wine Hades.exe",
    };

    private void Files(LinuxDeploymentRecordStore records, DetectedGame game)
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "Hades.exe"), "MZ");
        File.WriteAllText(Path.Combine(Dir, "dxgi.dll"), "reshade");
        File.WriteAllText(Path.Combine(Dir, "dxgi.dll.original"), "game's own dxgi");
        File.WriteAllText(Path.Combine(Dir, "renodx.addon64"), "renodx");
        records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.ReShade, BinaryDirectory = Dir,
            Files = [new() { Path = Path.Combine(Dir, "dxgi.dll"), ExistedBeforeInstall = true }, new() { Path = Path.Combine(Dir, "renodx.addon64") }],
        });
    }

    private static DeploymentJournal Journal(string dir, LinuxDeploymentRecordStore records, Func<string, bool>? running = null)
        => LinuxDeploymentRecovery.CreateJournal(new WineDllOverrideService(), dir, _ => false, records, isGameRunning: running ?? (_ => false));

    private string Read(string name) => File.ReadAllText(Path.Combine(Dir, name));

    private async Task<(SafeModeService Service, SafeModeSession Session, DetectedGame Game, LinuxDeploymentRecordStore Records)> AsideAsync(Func<string, bool>? running = null)
    {
        var records = new LinuxDeploymentRecordStore(Path.Combine(_root, "deployments.json"));
        var game = Game();
        Files(records, game);
        var service = new SafeModeService(Journal(JournalDir, records, running), records);
        var (session, refusal) = await service.SetAsideAsync(game, service.Plan(game));
        Assert.Null(refusal);
        return (service, session!, game, records);
    }

    // ── M1: path-based writes ────────────────────────────────────────────────

    [Fact]
    public async Task M1_DlssSwapRestoreAndStreamline_AreRefusedInsideTheGame_ByAnySpelling()
    {
        var (service, session, _, _) = await AsideAsync();
        File.WriteAllText(Path.Combine(Dir, "nvngx_dlss.dll"), "dlss");
        File.WriteAllText(Path.Combine(Dir, "nvngx_dlss.dll.original"), "the game's dlss");
        var alias = Path.Combine(_root, "alias");
        Directory.CreateSymbolicLink(alias, Path.Combine(_root, "games"));
        var dlss = new DlssManagerService(new HttpClient(), new TransactionalFileDeploymentService(), Path.Combine(_root, "cache"));

        var swap = await dlss.SwapAsync(DlssComponentKind.SuperResolution, [Path.Combine(alias, "Hades", "nvngx_dlss.dll")], "310.1.0");
        Assert.False(swap.Success);
        Assert.Equal(SafeModeGate.Message, swap.Error);
        var restore = await dlss.RestoreAsync(DlssComponentKind.SuperResolution, [Path.Combine(Dir, "nvngx_dlss.dll")]);
        Assert.Equal(SafeModeGate.Message, restore.Error);
        var streamline = await dlss.SwapStreamlineAsync(Dir, "2.7.2");
        Assert.Equal(SafeModeGate.Message, streamline.Error);
        Assert.Throws<XboxTitleBusyException>(() => XboxWriteGate.ThrowIfRefused(Path.Combine(Dir, "ReShade.ini")));
        Assert.Null(XboxWriteGate.Refusal(Path.Combine(_root, "elsewhere.dll")));

        Assert.Empty(await service.PutBackAsync(session)); // the put-back itself is allowed
        Assert.Equal("reshade", Read("dxgi.dll"));
        Assert.Null(XboxWriteGate.Refusal(Path.Combine(Dir, "nvngx_dlss.dll")));
    }

    // ── M2: one transition at a time ─────────────────────────────────────────

    private sealed class SlowLauncher : IGameLaunchOptionsLauncher
    {
        public int Launches;
        public bool CanLaunch(DetectedGame game) => true;
        public Task LaunchAsync(DetectedGame game, CancellationToken cancellationToken = default) { Interlocked.Increment(ref Launches); return Task.CompletedTask; }
        public Task LaunchAsync(DetectedGame game, GameLaunchOptions options, CancellationToken cancellationToken = default) => LaunchAsync(game, cancellationToken);
    }

    [Fact]
    public async Task M2_TwoSafeModeLaunchesAtOnce_OneWins_TheOtherIsRefused_AndLeavesItsFilesAlone()
    {
        var launcher = new SlowLauncher();
        Directory.CreateDirectory(Dir);
        using var fx = await ViewModelFixture.StartAsync([Game()], launcher: launcher);
        var live = fx.Vm.AllLibraryGames.Single();
        Files(fx.Records, live);
        fx.Vm.SafeMode = new SafeModeService(Journal(JournalDir, fx.Records), fx.Records);
        fx.Vm.SafeModeDelay = (_, _) => Task.Delay(5);
        fx.Vm.SelectedGame = live;

        var menu = fx.Vm.PlaySelectedInSafeModeAsync(); // the menu…
        var cli = fx.Vm.PlaySelectedInSafeModeAsync(); // …and rhi-cli, before the first one's first await is done
        var outcomes = await Task.WhenAll(menu, cli);

        Assert.Single(outcomes, o => o.Kind == MainWindowViewModel.PlayOutcomeKind.Launched);
        Assert.Single(outcomes, o => o.Kind == MainWindowViewModel.PlayOutcomeKind.Refused);
        Assert.Equal(1, launcher.Launches);
        Assert.Equal("reshade", Read("dxgi.dll.safemode")); // the winner's set-aside is untouched
        Assert.Equal("game's own dxgi", Read("dxgi.dll"));
        Assert.Single(fx.Vm.SafeMode.Active);
        await fx.Vm.PutModsBackCommand.ExecuteAsync(null);
        Assert.Equal("reshade", Read("dxgi.dll"));
    }

    [Fact]
    public async Task M2_PutModsBack_DuringAnotherTransitionOfTheGame_IsRefused_AndTouchesNothing()
    {
        Directory.CreateDirectory(Dir);
        using var fx = await ViewModelFixture.StartAsync([Game()], launcher: new SlowLauncher());
        var live = fx.Vm.AllLibraryGames.Single();
        Files(fx.Records, live);
        var service = new SafeModeService(Journal(JournalDir, fx.Records), fx.Records);
        fx.Vm.SafeMode = service;
        var (session, _) = await service.SetAsideAsync(live, service.Plan(live));
        Assert.NotNull(session);

        using (service.TryBeginTransition(live)) // another transition of this game is running (a launch setting files aside)
        {
            Assert.Null(service.TryBeginTransition(Path.Combine(_root, "games", "..", "games", "Hades"))); // any spelling of it
            var (back, line) = await fx.Vm.PutModsBackCoreAsync(null);
            Assert.Empty(back);
            Assert.StartsWith("RHI is still busy with this game", line);
            Assert.Equal("reshade", Read("dxgi.dll.safemode")); // nothing moved
        }
        var (backNow, _) = await fx.Vm.PutModsBackCoreAsync(null);
        Assert.Equal(["Hades"], backNow);
        Assert.Equal("reshade", Read("dxgi.dll"));
    }

    // ── M3: a put-back that failed ───────────────────────────────────────────

    [Fact]
    public async Task M3_ARestoreThatFails_KeepsTheSessionAndTheRefusal_AndARetryFinishesIt()
    {
        var (service, session, game, _) = await AsideAsync();
        File.SetUnixFileMode(Dir, UnixFileMode.UserRead | UnixFileMode.UserExecute); // a rename in the folder fails
        var failed = await service.PutBackAsync(session);
        Assert.NotEmpty(failed);
        Assert.Same(session, service.Find(game)); // the bar and Put mods back stay
        Assert.Equal(SafeModeGate.Message, XboxWriteGate.Refusal(game));
        Assert.Single(Directory.GetFiles(JournalDir, "*.json"));

        File.SetUnixFileMode(Dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Assert.Empty(await service.PutBackAsync(session)); // Put mods back again: the kept entry is retried
        Assert.Null(service.Find(game));
        Assert.Null(XboxWriteGate.Refusal(game));
        Assert.Equal("reshade", Read("dxgi.dll"));
        Assert.Equal("game's own dxgi", Read("dxgi.dll.original"));
        Assert.Equal("renodx", Read("renodx.addon64"));
        Assert.Empty(Directory.GetFiles(JournalDir, "*.json"));
    }

    [Fact]
    public void M3_ASafeModeProbe_HoldsItsOwnGame_SoAFailedUndoRegisters()
    {
        var check = new LedgerCommitCheck(new LinuxDeploymentRecordStore(Path.Combine(_root, "d.json")));
        var probe = SafeModeService.ProbePrefix + "/games/Hades";
        Assert.True(check.HoldsUp(probe, probe));
        Assert.True(check.HoldsUp(probe, "record|ReShade|/games/Hades"));
        Assert.False(check.HoldsUp(probe, "record|ReShade|/games/Celeste"));
    }

    // ── M4: newcomers ────────────────────────────────────────────────────────

    [Fact]
    public async Task M4_TheGameRecreatesTheSameDllTwice_BothNewcomersSurvive()
    {
        var records = new LinuxDeploymentRecordStore(Path.Combine(_root, "deployments.json"));
        var game = Game();
        Files(records, game);
        var service = new SafeModeService(Journal(JournalDir, records), records);
        for (var round = 1; round <= 2; round++)
        {
            var (session, refusal) = await service.SetAsideAsync(game, service.Plan(game));
            Assert.Null(refusal);
            File.WriteAllText(Path.Combine(Dir, "renodx.addon64"), $"the game's own, round {round}");
            Assert.Empty(await service.PutBackAsync(session!));
        }
        var kept = Directory.GetFiles(Dir, "renodx.addon64" + SafeModeService.NewcomerSuffix + "*").Select(File.ReadAllText).Order().ToArray();
        Assert.Equal(["the game's own, round 1", "the game's own, round 2"], kept);
        Assert.Equal("renodx", Read("renodx.addon64"));
    }

    // ── M5: a restart while the game still runs ──────────────────────────────

    [Fact]
    public async Task M5_StartupRecoveryWaits_WhileTheGameRuns_TheSessionComesBack_AndPutsBackOnceItEnds()
    {
        var running = true;
        var (_, session, game, records) = await AsideAsync(_ => running);
        session.Operation!.AbandonAsIfCrashed(); // RHI dies while the game runs

        // The next start, the game still running: recovery leaves the files aside.
        var journal = Journal(JournalDir, records, _ => running);
        var report = await journal.RecoverAsync();
        Assert.Contains(report.Entries, e => e.Outcome == JournalRecoveryOutcome.Deferred);
        Assert.Equal("game's own dxgi", Read("dxgi.dll"));
        Assert.True(File.Exists(Path.Combine(Dir, "renodx.addon64.safemode")));

        var service = new SafeModeService(journal, records);
        service.ResumeKept();
        var resumed = Assert.Single(service.Active); // the session (and so the bar and the refusal) is back
        Assert.Equal("Hades", resumed.GameName);
        Assert.Equal(SafeModeGate.Message, XboxWriteGate.Refusal(game));
        Assert.NotEmpty(await service.PutBackAsync(resumed)); // still running: not yet
        Assert.True(File.Exists(Path.Combine(Dir, "renodx.addon64.safemode")));

        running = false; // the game ended
        Assert.Empty(await service.PutBackAsync(resumed));
        Assert.Equal("reshade", Read("dxgi.dll"));
        Assert.Equal("renodx", Read("renodx.addon64"));
        Assert.Empty(service.Active);
        Assert.Null(XboxWriteGate.Refusal(game));
        Assert.Empty(Directory.GetFiles(JournalDir, "*.json"));
    }

    [Fact]
    public async Task M5_TheShell_WatchesAResumedSession_AndPutsTheModsBackWhenTheGameCloses()
    {
        var running = new Running { Now = true };
        var (_, session, _, _) = await AsideAsync(_ => running.Now);
        session.Operation!.AbandonAsIfCrashed();
        SafeModeGate.ClearForTesting();

        using var fx = await ViewModelFixture.StartAsync([Game()], runningProbe: running);
        var records = new LinuxDeploymentRecordStore(Path.Combine(_root, "deployments.json"));
        var journal = Journal(JournalDir, records, _ => running.Now);
        await journal.RecoverAsync();
        var service = new SafeModeService(journal, records);
        service.ResumeKept();
        fx.Vm.SafeMode = service;
        fx.Vm.SafeModeDelay = (_, _) => Task.Delay(5);
        fx.Vm.ResumeSafeModeWatches();
        Assert.True(fx.Vm.ShowSafeModeBar);

        running.Now = false;
        await fx.Vm.SafeModeWatch.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal("renodx", Read("renodx.addon64"));
        Assert.False(fx.Vm.ShowSafeModeBar);
    }

    private sealed class Running : IGameRunningProbe
    {
        public volatile bool Now;
        public bool IsRunning(DetectedGame game) => Now;
    }
}
