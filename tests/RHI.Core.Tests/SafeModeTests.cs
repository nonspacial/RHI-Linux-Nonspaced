using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// w15/library (#342, upstream 2.9.6.10 "Launch in safe mode (no mods)"): RHI's mods are set aside for one launch (journaled,
/// so a crash puts them back at the next start), the game's own copies RHI kept go back meanwhile, mods RHI didn't install
/// stay and are named, every RHI write to the game is refused while the mods are out, and they come back once the game has
/// closed (or with Put mods back). On Linux the launch also goes without RHI's launch variables and with RHI's Wine DLL
/// overrides as builtin.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class SafeModeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-safe-{Guid.NewGuid():N}");

    public SafeModeTests() => SafeModeGate.ClearForTesting();

    public void Dispose()
    {
        SafeModeGate.ClearForTesting();
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private sealed record Setup(DetectedGame Game, LinuxDeploymentRecordStore Records, string Journal, string Dir);

    /// <summary>
    /// A game with RHI's ReShade as dxgi.dll over the game's own dxgi.dll (kept as dxgi.dll.original), an RHI .addon64 and
    /// its ReShade.ini (a config, stays), plus a mod RHI didn't install (dinput8.dll).
    /// </summary>
    private Setup Make(LinuxDeploymentRecordStore? records = null, DetectedGame? game = null)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "games", "Hades")).FullName;
        File.WriteAllText(Path.Combine(dir, "Hades.exe"), "MZ");
        File.WriteAllText(Path.Combine(dir, "dxgi.dll"), "reshade");
        File.WriteAllText(Path.Combine(dir, "dxgi.dll.original"), "game's own dxgi");
        File.WriteAllText(Path.Combine(dir, "renodx-hades.addon64"), "renodx");
        File.WriteAllText(Path.Combine(dir, "ReShade.ini"), "[GENERAL]");
        File.WriteAllText(Path.Combine(dir, "dinput8.dll"), "someone else's mod");
        game ??= new DetectedGame { Name = "Hades", Source = "Steam", SteamAppId = 1145360, InstallPath = dir, BinaryDirectory = dir, ExecutablePath = Path.Combine(dir, "Hades.exe") };
        records ??= new LinuxDeploymentRecordStore(Path.Combine(_root, "deployments.json"));
        var key = LinuxDeploymentRecordStore.GameKey(game);
        records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = key, GameName = "Hades", Component = ManagedComponentKind.ReShade, BinaryDirectory = dir,
            Files =
            [
                new() { Path = Path.Combine(dir, "dxgi.dll"), ExistedBeforeInstall = true },
                new() { Path = Path.Combine(dir, "ReShade.ini"), AllowUserChanges = true },
            ],
            WineOverride = new WineOverrideRecord { DllName = "dxgi", ChangedByRhi = true },
        });
        records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = key, GameName = "Hades", Component = ManagedComponentKind.RenoDX, BinaryDirectory = dir,
            Files = [new() { Path = Path.Combine(dir, "renodx-hades.addon64") }],
            WineOverride = new WineOverrideRecord { DllName = "d3d11", ChangedByRhi = true },
        });
        return new Setup(game, records, Path.Combine(_root, "journal"), dir);
    }

    private static DeploymentJournal Journal(string dir, LinuxDeploymentRecordStore records)
        => LinuxDeploymentRecovery.CreateJournal(new WineDllOverrideService(), dir, _ => false, records);

    private static string Read(string dir, string name) => File.ReadAllText(Path.Combine(dir, name));

    [Fact]
    public void Plan_TakesRhisLoadableFiles_PutsTheGamesOwnCopyBack_LeavesConfigs_AndNamesOtherMods()
    {
        var s = Make();
        var plan = new SafeModeService(Journal(s.Journal, s.Records), s.Records).Plan(s.Game);

        Assert.Equal([Path.Combine(s.Dir, "dxgi.dll"), Path.Combine(s.Dir, "renodx-hades.addon64")], plan.Files.Select(f => f.Path).Order());
        Assert.Equal(Path.Combine(s.Dir, "dxgi.dll.original"), plan.Files.Single(f => f.Path.EndsWith("dxgi.dll", StringComparison.Ordinal)).GameFile);
        Assert.Equal(["dinput8.dll"], plan.OtherMods); // not RHI's: it stays, and the user is told
        Assert.Equal(["d3d11"], plan.DroppedOverrides); // dxgi gets the game's own copy back, so its override stays
    }

    [Fact]
    public async Task SetAside_ThenPutBack_RestoresEveryFile_AndTheWriteGateRefusesMeanwhile()
    {
        var s = Make();
        var service = new SafeModeService(Journal(s.Journal, s.Records), s.Records);
        var (session, refusal) = await service.SetAsideAsync(s.Game, service.Plan(s.Game));
        Assert.Null(refusal);

        Assert.Equal("game's own dxgi", Read(s.Dir, "dxgi.dll")); // the game loads its own dxgi now
        Assert.Equal("reshade", Read(s.Dir, "dxgi.dll.safemode"));
        Assert.Equal("renodx", Read(s.Dir, "renodx-hades.addon64.safemode"));
        Assert.False(File.Exists(Path.Combine(s.Dir, "renodx-hades.addon64")));
        Assert.Equal("someone else's mod", Read(s.Dir, "dinput8.dll"));
        Assert.Equal("[GENERAL]", Read(s.Dir, "ReShade.ini"));
        Assert.Equal(SafeModeGate.Message, XboxWriteGate.Refusal(s.Game)); // every RHI write to the game asks this first
        Assert.Single(Directory.GetFiles(s.Journal, "*.json")); // journaled while the game runs

        Assert.Empty(await service.PutBackAsync(session!));
        Assert.Equal("reshade", Read(s.Dir, "dxgi.dll"));
        Assert.Equal("game's own dxgi", Read(s.Dir, "dxgi.dll.original"));
        Assert.Equal("renodx", Read(s.Dir, "renodx-hades.addon64"));
        Assert.Empty(Directory.GetFiles(s.Dir, "*.safemode"));
        Assert.Null(XboxWriteGate.Refusal(s.Game));
        Assert.Empty(Directory.GetFiles(s.Journal, "*.json"));
    }

    [Fact]
    public async Task ACrashMidLaunch_PutsTheModsBack_AtTheNextStart()
    {
        var s = Make();
        var service = new SafeModeService(Journal(s.Journal, s.Records), s.Records);
        var (session, _) = await service.SetAsideAsync(s.Game, service.Plan(s.Game));
        session!.Operation!.AbandonAsIfCrashed(); // RHI dies while the game runs

        // The next start: start-up recovery rolls the open entry back with the safe mode step.
        var report = await Journal(s.Journal, s.Records).RecoverAsync();
        Assert.Contains(report.Entries, e => e.Outcome == JournalRecoveryOutcome.RolledBack && e.Description.Contains("Safe mode", StringComparison.Ordinal));
        Assert.Equal("reshade", Read(s.Dir, "dxgi.dll"));
        Assert.Equal("game's own dxgi", Read(s.Dir, "dxgi.dll.original"));
        Assert.Equal("renodx", Read(s.Dir, "renodx-hades.addon64"));
        Assert.Empty(Directory.GetFiles(s.Dir, "*.safemode"));
        Assert.Empty(Directory.GetFiles(s.Journal, "*.json"));
    }

    [Fact]
    public void PutBack_KeepsAFileThatTookAModsName_NeverDeletesIt()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "g")).FullName;
        File.WriteAllText(Path.Combine(dir, "x.asi.safemode"), "rhi's");
        File.WriteAllText(Path.Combine(dir, "x.asi"), "a game update's");
        var data = SafeModeCompensator.Describe(new SafeModePayload("", "Game", dir, null, null, [new SafeModeFile(Path.Combine(dir, "x.asi"))]));

        var result = new SafeModeCompensator().Compensate(data);
        Assert.Equal(CompensationStatus.KeptLaterChange, result.Status);
        Assert.Equal("rhi's", Read(dir, "x.asi"));
        Assert.Equal("a game update's", Read(dir, "x.asi" + SafeModeService.NewcomerSuffix));
        Assert.Equal(CompensationStatus.Done, new SafeModeCompensator().Compensate(data).Status); // again: nothing left to do
    }

    [Fact]
    public async Task ALeftoverFromAnEarlierSafeMode_RefusesBeforeAnythingMoves()
    {
        var s = Make();
        File.WriteAllText(Path.Combine(s.Dir, "dxgi.dll.safemode"), "old");
        var service = new SafeModeService(Journal(s.Journal, s.Records), s.Records);
        var (session, refusal) = await service.SetAsideAsync(s.Game, service.Plan(s.Game));
        Assert.Null(session);
        Assert.StartsWith(SafeModeService.LeftoverPrefix, refusal);
        Assert.Equal("reshade", Read(s.Dir, "dxgi.dll"));
    }

    [Fact]
    public void SafeModeOverrides_KeepTheUsersOwn_ThenRhisAsBuiltin()
    {
        Assert.Equal("dxgi,d3d11=b", MainWindowViewModel.SafeModeOverrides(null, ["dxgi", "d3d11"]));
        Assert.Equal("winmm=n,b;dxgi=b", MainWindowViewModel.SafeModeOverrides("winmm=n,b", ["dxgi"]));
    }

    // ── the shell ────────────────────────────────────────────────────────────

    private sealed class Running : IGameRunningProbe
    {
        public volatile bool Now;
        public bool IsRunning(DetectedGame game) => Now;
    }

    private sealed class RecordingLauncher(Func<bool> sawModsAside) : IGameLaunchOptionsLauncher
    {
        public List<GameLaunchOptions?> Launches { get; } = [];
        public bool ModsWereAside { get; private set; }
        public bool CanLaunch(DetectedGame game) => true;
        public Task LaunchAsync(DetectedGame game, CancellationToken cancellationToken = default)
        {
            Launches.Add(null);
            ModsWereAside = sawModsAside();
            return Task.CompletedTask;
        }
        public Task LaunchAsync(DetectedGame game, GameLaunchOptions options, CancellationToken cancellationToken = default)
        {
            Launches.Add(options);
            ModsWereAside = sawModsAside();
            return Task.CompletedTask;
        }
    }

    private async Task<(ViewModelFixture Fx, Setup S, Running Running, RecordingLauncher Launcher)> ShellAsync()
    {
        var running = new Running();
        var dir = Path.Combine(_root, "games", "Hades");
        var launcher = new RecordingLauncher(() => File.Exists(Path.Combine(dir, "renodx-hades.addon64.safemode")));
        Directory.CreateDirectory(dir);
        var game = new DetectedGame
        {
            Name = "Hades", Source = "Wine", InstallPath = dir, BinaryDirectory = dir, ExecutablePath = Path.Combine(dir, "Hades.exe"),
            LaunchCommand = "wine Hades.exe", PrefixPath = Path.Combine(_root, "pfx"),
        };
        var fx = await ViewModelFixture.StartAsync([game], launcher: launcher, runningProbe: running);
        var live = fx.Vm.AllLibraryGames.Single();
        var s = Make(fx.Records, live);
        fx.Vm.SafeMode = new SafeModeService(Journal(s.Journal, fx.Records), fx.Records);
        fx.Vm.SafeModeDelay = (_, _) => Task.Delay(5);
        fx.Vm.SelectedGame = live;
        return (fx, s, running, launcher);
    }

    [Fact]
    public async Task LaunchInSafeMode_SetsTheModsAside_WithoutRhisLaunchVariables_AndPutsThemBackWhenTheGameCloses()
    {
        var (fx, s, running, launcher) = await ShellAsync();
        using var _ = fx;

        var menu = fx.Vm.CardMenuFor(fx.Vm.Games.Single());
        Assert.Contains(menu, item => item.Id == "safe-mode" && item.Label == "Launch in safe mode (no mods)");
        Assert.Equal("uninstall-game", menu[^1].Id); // Uninstall game… is the menu's last entry (#341)

        var outcome = await fx.Vm.PlaySelectedInSafeModeAsync();
        Assert.Equal(MainWindowViewModel.PlayOutcomeKind.Launched, outcome.Kind);
        Assert.Contains("Not from RHI, so still active: dinput8.dll.", outcome.Line);
        Assert.True(launcher.ModsWereAside); // set aside before the game started
        var options = Assert.Single(launcher.Launches);
        Assert.Equal("d3d11=b", options!.Environment!["WINEDLLOVERRIDES"]); // RHI's overrides as builtin, nothing else
        Assert.Single(options.Environment!);
        Assert.Null(options.CommandPrefix);
        Assert.Null(options.Arguments);
        Assert.True(fx.Vm.ShowSafeModeBar);
        Assert.Equal("Hades is in safe mode: its mods come back when it closes.", fx.Vm.SafeModeBarText);
        Assert.DoesNotContain(fx.Vm.CardMenuFor(fx.Vm.Games.Single()), item => item.Id == "safe-mode");

        running.Now = true; // the game shows up…
        await Task.Delay(100);
        running.Now = false; // …and closes
        await fx.Vm.SafeModeWatch.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal("reshade", Read(s.Dir, "dxgi.dll"));
        Assert.Equal("renodx", Read(s.Dir, "renodx-hades.addon64"));
        Assert.False(fx.Vm.ShowSafeModeBar);
        Assert.StartsWith("Hades: its mods are back in place.", fx.Vm.StatusText);
    }

    [Fact]
    public async Task AGameThatNeverShowsUp_KeepsTheBar_AndPutModsBack_EndsIt()
    {
        var (fx, s, _, _) = await ShellAsync();
        using var __ = fx;
        fx.Vm.SafeModeAppearWithin = TimeSpan.FromSeconds(4); // two polls

        await fx.Vm.PlaySelectedInSafeModeAsync();
        await fx.Vm.SafeModeWatch.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(fx.Vm.ShowSafeModeBar); // never started: the mods stay aside, Put mods back is offered
        Assert.StartsWith("Hades didn't show up", fx.Vm.StatusText);
        Assert.False(File.Exists(Path.Combine(s.Dir, "renodx-hades.addon64")));

        await fx.Vm.PutModsBackCommand.ExecuteAsync(null);
        Assert.Equal("renodx", Read(s.Dir, "renodx-hades.addon64"));
        Assert.False(fx.Vm.ShowSafeModeBar);
    }

    // Council r3 (A6): rhi-cli's status says whether the game is in safe mode now.
    [Fact]
    public async Task RhiCli_Status_SaysTheGameIsInSafeMode()
    {
        var (fx, _, _, _) = await ShellAsync();
        using var __ = fx;
        fx.Vm.SafeModeAppearWithin = TimeSpan.FromSeconds(4); // two polls: the game never shows up, the mods stay aside
        var run = ShortTempDir.Create("sm-");
        try
        {
            var socket = Path.Combine(run, "rhi-linux", RHI.CliProtocol.ControlSocket.SocketFileName);
            using var service = new RHI.Desktop.Cli.ControlService(fx.Vm, socket, run => run());
            async Task<bool> InSafeMode() => (await RHI.CliProtocol.ControlSocketClient.RequestAsync(
                    new RHI.CliProtocol.ControlRequest(RHI.CliProtocol.ControlPipe.ProtocolVersion, "status", "Hades"),
                    TimeSpan.FromSeconds(2), new CancellationTokenSource(TimeSpan.FromSeconds(60)).Token, socket))!
                .Result!["safeMode"]!.GetValue<bool>();

            Assert.False(await InSafeMode());
            await fx.Vm.PlaySelectedInSafeModeAsync();
            await fx.Vm.SafeModeWatch.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.True(fx.Vm.ShowSafeModeBar);
            Assert.True(await InSafeMode());
            await fx.Vm.PutModsBackCommand.ExecuteAsync(null);
            Assert.False(await InSafeMode());
        }
        finally { try { Directory.Delete(run, recursive: true); } catch (IOException) { } }
    }

    [Fact]
    public async Task RhiCli_LaunchSafeMode_AndModsBack_AreRouted()
    {
        Assert.Null(RHI.Desktop.Cli.ControlAvailability.Unavailable("launch", new RHI.CliProtocol.ControlRequest(1, "launch", "Hades", Options: new() { ["safe-mode"] = "true" })));
        Assert.Null(RHI.Desktop.Cli.ControlAvailability.Unavailable("game-mods-back", new RHI.CliProtocol.ControlRequest(1, "game-mods-back")));
        Assert.Null(RHI.Desktop.Cli.ControlAvailability.Unavailable("refresh", new RHI.CliProtocol.ControlRequest(1, "refresh", "Hades")));
        Assert.DoesNotContain(RHI.Desktop.Cli.ControlAvailability.NotAvailableCommands, line => line.Contains("safe", StringComparison.Ordinal));
        await Task.CompletedTask;
    }
}
