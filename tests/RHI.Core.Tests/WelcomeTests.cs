using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Desktop.Views;
using RHI.Platform.Linux.Backup;
using RHI.Platform.Linux.Network;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Persistence;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// #335 (upstream 2.9.5 / 2.9.6.4 / 2.9.6.6 SetupWindow): the first-run welcome on one page: language, how RHI handles ReShade,
/// where it keeps its data, an optional GitHub token, and Restore from a backup once the backup lane provides it; Get started
/// writes the choices into the folder chosen, and new installs start in Tabs (#334).
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class WelcomeTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"rhi-welcome-{Guid.NewGuid():N}")).FullName;

    public WelcomeTests() => UiLocalizationService.Apply("en-US");

    public void Dispose()
    {
        UiLocalizationService.Apply("en-US");
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private static Task<GitHubTokenStatus> Valid(string? token, CancellationToken _) => Task.FromResult(new GitHubTokenStatus(token == "ghp_good" ? GitHubTokenCheck.Valid : GitHubTokenCheck.Rejected));

    private sealed class FakeRestore : IBackupRestoreSource
    {
        public IReadOnlyList<string> FilePatterns => ["*.rhibackup"];
        public Task<BackupDescription> DescribeAsync(string backupPath, CancellationToken cancellationToken)
            => Task.FromResult(new BackupDescription(true, "From 12 December, 40 games."));
        public Task StageAsync(string backupPath, IReadOnlyList<string> folders, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [Fact]
    public void AFirstRun_IsNoSettingsFileInEitherPlace_AndAnUnreadableOneIsAnExistingUsers()
    {
        var app = Directory.CreateDirectory(Path.Combine(_root, "RHI")).FullName;
        var user = UserFolders();
        var paths = WelcomeViewModel.FirstRunPaths(app, user).ToList();
        Assert.Equal([Path.Combine(user[0], "settings.json"), Path.Combine(user[3], RhiRestore.PendingName),
            Path.Combine(app, "Data", "config", "settings.json"), Path.Combine(app, "Data", "state", RhiRestore.PendingName)], paths);
        Assert.True(WelcomeViewModel.IsFirstRun(paths));
        // Round 1 S1: portable.mode went missing, the Data folder's settings are still there: not a new install.
        Directory.CreateDirectory(Path.GetDirectoryName(paths[2])!);
        File.WriteAllText(paths[2], "{ not json"); // unreadable: an existing user's too
        Assert.False(WelcomeViewModel.IsFirstRun(paths));
        Assert.Equal(2, WelcomeViewModel.FirstRunPaths(null, user).Count()); // a package has no Data folder beside it
    }

    [Fact]
    public async Task SettingsAlreadyInTheDataFolder_AreKept_NeverReplacedByANewInstalls()
    {
        // Round 1 S1: the marker is gone but Data/config/settings.json is there; choosing the Data folder keeps them.
        var app = Directory.CreateDirectory(Path.Combine(_root, "RHI")).FullName;
        var folders = RhiDataLocation.FoldersOf(RhiDataMode.SelfContained, app);
        var store = new LinuxSettingsStore(settingsPath: Path.Combine(folders[0], "settings.json"), cacheRoot: folders[2], dataRoot: folders[1]);
        store.Save(new LinuxAppSettings { MainLayout = "Spotlight", ColourTheme = "Ember" });
        var vm = new WelcomeViewModel(app, Valid, null, userFolders: UserFolders()) { UseDataFolderBesideRhi = true, ManageReShade = false };
        Assert.True((await vm.FinishAsync()).Done);
        var kept = store.Load();
        Assert.Equal(("Spotlight", "Ember", false), (kept.MainLayout, kept.ColourTheme, kept.GlobalSkipReShadeUpdates));
    }

    [Fact]
    public async Task ASecondWelcome_FinishingAfterAnotherRhiFinished_KeepsThatRhisSettings()
    {
        var user = UserFolders();
        var vm = new WelcomeViewModel(null, Valid, null, userFolders: user);
        // Another RHI finished its own welcome while this one stayed open.
        var store = new LinuxSettingsStore(settingsPath: Path.Combine(user[0], "settings.json"), cacheRoot: user[2], dataRoot: user[1]);
        store.Save(new LinuxAppSettings { MainLayout = "Classic", UiLanguage = "de" });
        Assert.True((await vm.FinishAsync()).Done);
        Assert.Equal(("Classic", "de"), (store.Load().MainLayout, store.Load().UiLanguage));
    }

    [Fact]
    public async Task ChoosingUserFolders_InARunInTheDataFolder_TakesTheMarkerAway_AndAsksForARestart()
    {
        // Round 1 S3: portable.mode beside RHI, no settings anywhere: the welcome opens on the Data folder (the folders in use).
        var app = Directory.CreateDirectory(Path.Combine(_root, "RHI")).FullName;
        File.WriteAllText(Path.Combine(app, RhiDataLocation.MarkerFileName), "");
        var user = UserFolders();
        var vm = new WelcomeViewModel(app, Valid, null, runningMode: RhiDataMode.SelfContained, userFolders: user);
        Assert.True(vm.UseDataFolderBesideRhi);
        vm.UseDataFolderBesideRhi = false;
        var done = await vm.FinishAsync();
        Assert.True(done.Done);
        Assert.True(done.RestartNeeded);
        Assert.False(File.Exists(Path.Combine(app, RhiDataLocation.MarkerFileName)));
        Assert.False(WelcomeViewModel.IsFirstRun(WelcomeViewModel.FirstRunPaths(app, user))); // the next start has no welcome
        // Staying where this run is needs no restart.
        var stay = new WelcomeViewModel(Directory.CreateDirectory(Path.Combine(_root, "RHI2")).FullName, Valid, null, userFolders: UserFolders("u2"));
        Assert.False((await stay.FinishAsync()).RestartNeeded);
    }

    [Fact]
    public async Task ATokenClearedWhileGitHubChecksIt_IsNotSaved()
    {
        // Round 1 S4.
        var answer = new TaskCompletionSource<GitHubTokenStatus>();
        var user = UserFolders();
        var vm = new WelcomeViewModel(null, (_, _) => answer.Task, null, userFolders: user) { Token = "ghp_good" };
        var check = vm.CheckTokenAsync();
        vm.Token = ""; // cleared while GitHub answers
        answer.SetResult(new GitHubTokenStatus(GitHubTokenCheck.Valid));
        await check;
        Assert.False(vm.TokenVerified);
        Assert.True((await vm.FinishAsync()).Done);
        Assert.False(File.Exists(Path.Combine(user[0], "github_api.txt")));
    }

    [Fact]
    public async Task ATokenClearedAfterGitHubAcceptedIt_IsNotSaved()
    {
        var user = UserFolders();
        var vm = new WelcomeViewModel(null, Valid, null, userFolders: user) { Token = "ghp_good" };
        Assert.True(await vm.CheckTokenAsync());
        vm.Token = "   ";
        Assert.True((await vm.FinishAsync()).Done);
        Assert.False(File.Exists(Path.Combine(user[0], "github_api.txt")));
    }

    [Fact]
    public async Task TwoRhisInitialisingAtOnce_TheFirstFileSurvivesByteForByte_AndTheSecondLoadsIt()
    {
        // Round 2 S1 / C6: "missing, then save" is one step: the settings are published only where no file is.
        for (var round = 0; round < 40; round++)
        {
            var path = Path.Combine(_root, "race" + round, "settings.json");
            LinuxSettingsStore Store() => new(settingsPath: path, cacheRoot: Path.Combine(_root, "race" + round, "cache"), dataRoot: Path.Combine(_root, "race" + round, "data"));
            using var start = new Barrier(2);
            bool Race(LinuxAppSettings settings) { start.SignalAndWait(); return Store().TryInitialize(settings); }
            var a = Task.Run(() => Race(new LinuxAppSettings { MainLayout = "Tabs", UiLanguage = "de" }));
            var b = Task.Run(() => Race(new LinuxAppSettings { MainLayout = "Spotlight", UiLanguage = "fr" }));
            var won = await Task.WhenAll(a, b);
            Assert.Single(won, w => w); // exactly one published
            var bytes = File.ReadAllBytes(path);
            var winner = won[0] ? ("Tabs", "de") : ("Spotlight", "fr");
            var loaded = Store().Load();
            Assert.Equal(winner, (loaded.MainLayout, loaded.UiLanguage)); // the loser loads the winner's
            Assert.False(Store().TryInitialize(new LinuxAppSettings { MainLayout = "Classic" })); // never replaced afterwards
            Assert.Equal(bytes, File.ReadAllBytes(path));
            Assert.Equal([path], Directory.GetFiles(Path.GetDirectoryName(path)!)); // no temp file left
        }
    }

    [Fact]
    public void AFirstStartWithoutTheWelcome_StartsInTabs_OnlyWhereNoSettingsAre()
    {
        // Round 2 C6: rhi-cli --start or a handoff on a first run initialises the settings with Tabs (never a load-modify-save).
        var user = UserFolders();
        var store = UserStore(user);
        var path = store.SettingsPath;
        using var held = FirstRunLock.Enter(FirstRunLock.PathIn(user[RhiDataLocation.ConfigIndex]), TimeSpan.Zero);
        Assert.Equal(new RHI.Desktop.App.NewInstallOutcome(RHI.Desktop.App.NewInstall.Initialised, RhiDataMode.UserFolders),
            RHI.Desktop.App.InitialiseNewInstall(held, store, null, user, RhiDataMode.UserFolders));
        Assert.Equal(LinuxAppSettings.NewInstallLayout, store.Load().MainLayout);
        File.WriteAllText(path, "{\"MainLayout\":\"Classic\",\"UiLanguage\":\"de\"}");
        var before = File.ReadAllBytes(path);
        Assert.Equal(RHI.Desktop.App.NewInstall.AnotherWindowFinished, RHI.Desktop.App.InitialiseNewInstall(held, store, null, user, RhiDataMode.UserFolders).Kind);
        Assert.Equal(before, File.ReadAllBytes(path)); // an existing user's file, byte for byte
    }

    [Fact]
    public async Task TheWelcomeFinishing_AfterAnotherRhiPublished_LoadsThatRhisSettings_AndWritesNoToken()
    {
        var user = UserFolders();
        var vm = new WelcomeViewModel(null, Valid, null, userFolders: user) { Token = "ghp_good", ManageReShade = false };
        Assert.True(await vm.CheckTokenAsync());
        var path = Path.Combine(user[0], "settings.json");
        Directory.CreateDirectory(user[0]);
        File.WriteAllText(path, "{\"MainLayout\":\"Classic\",\"UiLanguage\":\"de\"}"); // the other RHI got there first
        var before = File.ReadAllBytes(path);
        Assert.True((await vm.FinishAsync()).Done);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.False(File.Exists(Path.Combine(user[0], "github_api.txt"))); // its settings, its token (none)
    }

    /// <summary>Stages through #322's restore once <see cref="Go"/> is released (a large backup still copying).</summary>
    private sealed class HeldRestore : IBackupRestoreSource
    {
        private readonly WelcomeBackupRestore _real;
        public HeldRestore(TimeSpan? barrierWait = null) => _real = new WelcomeBackupRestore { BarrierWait = barrierWait ?? RestoreStartupBarrier.DefaultWait };
        public TaskCompletionSource Go { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Staging { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IReadOnlyList<string> FilePatterns => _real.FilePatterns;
        public Task<BackupDescription> DescribeAsync(string backupPath, CancellationToken cancellationToken) => _real.DescribeAsync(backupPath, cancellationToken);
        public async Task StageAsync(string backupPath, IReadOnlyList<string> folders, CancellationToken cancellationToken)
        {
            Staging.TrySetResult();
            await Go.Task;
            await _real.StageAsync(backupPath, folders, cancellationToken);
        }
    }

    // Round 4 S8: one first-run lock around the whole finish. Welcome A stages a restore into the Data folder beside RHI while
    // welcome B (another window, the user folders) finishes: B waits, then sees A's staged restore, leaves portable.mode and
    // writes nothing, and restarts into A's place, whose start applies A's restore. Mutants: FinishAsync without the lock, or
    // without the look again under it, let B take portable.mode away or write its settings here.
    [Fact]
    public async Task TwoWelcomesAtOnce_TheSecondWaits_SeesTheFirstsStagedRestore_AndRestartsIntoIt()
    {
        var app = Directory.CreateDirectory(Path.Combine(_root, "RHI")).FullName;
        var user = UserFolders();
        var held = new HeldRestore();
        var a = new WelcomeViewModel(app, Valid, held, userFolders: user) { UseDataFolderBesideRhi = true };
        await a.ChooseBackupAsync(OldPcBackup());
        var b = new WelcomeViewModel(app, Valid, null, userFolders: user) { UseDataFolderBesideRhi = false, ManageReShade = false, Token = "ghp_good" };
        Assert.True(await b.CheckTokenAsync());

        var finishA = a.FinishAsync();
        await held.Staging.Task; // A holds the lock, portable.mode written, its backup still copying
        var finishB = b.FinishAsync();
        await Task.WhenAny(finishB, Task.Delay(2000)); // long enough for B to finish on a slow disk, were it not waiting
        Assert.False(finishB.IsCompleted); // B waits for A
        held.Go.SetResult();
        Assert.Equal(new WelcomeOutcome(true, true, null), await finishA);
        var outcomeB = await finishB;
        Assert.True(outcomeB.Done);
        Assert.True(outcomeB.RestartNeeded); // into the Data folder beside RHI, A's choice
        Assert.Equal(UiLocalizationService.Text("Welcome.OtherFinished"), outcomeB.Notice);

        Assert.Equal(RhiDataLocation.MarkerText, File.ReadAllText(Path.Combine(app, RhiDataLocation.MarkerFileName))); // not taken away
        Assert.False(File.Exists(Path.Combine(user[RhiDataLocation.ConfigIndex], "settings.json"))); // B's choices: nowhere
        Assert.False(File.Exists(Path.Combine(user[RhiDataLocation.ConfigIndex], "github_api.txt")));
        var folders = RhiDataLocation.FoldersOf(RhiDataMode.SelfContained, app);
        var staged = new RhiRestore(new RhiFolders(folders[RhiDataLocation.ConfigIndex], folders[RhiDataLocation.DataIndex], folders[RhiDataLocation.StateIndex]));
        Assert.True(staged.ApplyPending()!.Restored); // the restart's start
        Assert.Equal("Spotlight", new LinuxSettingsStore(Path.Combine(folders[RhiDataLocation.ConfigIndex], "settings.json")).Load().MainLayout);
    }

    private static LinuxSettingsStore UserStore(IReadOnlyList<string> user)
        => new(settingsPath: Path.Combine(user[RhiDataLocation.ConfigIndex], "settings.json"), cacheRoot: user[RhiDataLocation.CacheIndex], dataRoot: user[RhiDataLocation.DataIndex]);

    // Round 4/5: a first start without the welcome looks again under the first-run lock: a restore another window staged, in
    // either place, is not overwritten with a new install's settings. Mutant: InitialiseNewInstall without the look writes here.
    [Fact]
    public void AFirstStartWithoutTheWelcome_WritesNothing_WhenAnotherWindowStagedARestoreMeanwhile()
    {
        var app = Directory.CreateDirectory(Path.Combine(_root, "RHI")).FullName;
        var user = UserFolders();
        var store = UserStore(user);
        var dataState = Directory.CreateDirectory(RhiDataLocation.FoldersOf(RhiDataMode.SelfContained, app)[RhiDataLocation.StateIndex]).FullName;
        File.WriteAllText(Path.Combine(dataState, RhiRestore.PendingName), "staged by the other window");
        using var held = FirstRunLock.Enter(FirstRunLock.PathIn(user[RhiDataLocation.ConfigIndex]), TimeSpan.Zero);
        Assert.Equal(RHI.Desktop.App.NewInstall.AnotherWindowFinished, RHI.Desktop.App.InitialiseNewInstall(held, store, app, user, RhiDataMode.UserFolders).Kind);
        Assert.False(File.Exists(store.SettingsPath));
    }

    // Round 5 S12: --start resolved the user folders and saw a first run; a welcome then finished into the Data folder beside RHI.
    // Under the lock --start writes nothing and restarts into the Data folder. Mutants: the decision ignoring the place (Main), or
    // InitialiseNewInstall without its look, start on defaults in the user folders here.
    [Fact]
    public async Task AStartThatSawAFirstRun_AfterAWelcomeFinishedIntoTheDataFolder_WritesNothing_AndRestartsIntoIt()
    {
        var app = Directory.CreateDirectory(Path.Combine(_root, "RHI")).FullName;
        var user = UserFolders();
        Assert.True(WelcomeViewModel.IsFirstRun(WelcomeViewModel.FirstRunPaths(app, user))); // what --start saw, then waited for the lock
        var welcome = new WelcomeViewModel(app, Valid, null, userFolders: user) { UseDataFolderBesideRhi = true };
        Assert.True((await welcome.FinishAsync()).Done);

        var store = UserStore(user);
        using var held = FirstRunLock.Enter(FirstRunLock.PathIn(user[RhiDataLocation.ConfigIndex]), TimeSpan.Zero);
        Assert.Equal(new RHI.Desktop.App.NewInstallOutcome(RHI.Desktop.App.NewInstall.AnotherWindowFinished, RhiDataMode.SelfContained),
            RHI.Desktop.App.InitialiseNewInstall(held, store, app, user, RhiDataMode.UserFolders));
        var decision = RHI.Desktop.App.DecideStart(held, app, user, RhiDataMode.UserFolders, showWelcome: false, () => store);
        Assert.Equal(RHI.Desktop.App.StartStep.RestartInto, decision.Step);
        Assert.Equal(RhiDataMode.SelfContained, decision.Place);
        Assert.False(File.Exists(store.SettingsPath)); // nothing in the user folders
        Assert.Equal("Tabs", new LinuxSettingsStore(Path.Combine(RhiDataLocation.FoldersOf(RhiDataMode.SelfContained, app)[0], "settings.json")).Load().MainLayout);
        // Started in the Data folder, the same look says: start there.
        Assert.Equal(RHI.Desktop.App.StartStep.Main, RHI.Desktop.App.DecideStart(held, app, user, RhiDataMode.SelfContained, showWelcome: true, () => store).Step);
    }

    // Round 5 S11: one lock order. A welcome holds the first-run lock in StageAsync (about to take the restore's start-up barrier)
    // while a start begins: the start waits for the first-run lock holding nothing, the welcome takes the barrier and stages, then
    // the start takes both and starts on the staged restore. Mutant: the start taking the barrier first (the old order) leaves the
    // welcome's staging waiting on it until it gives up.
    [Fact]
    public async Task AWelcomeStagingARestore_AndAStartAtOnce_TakeTheLocksInOneOrder()
    {
        var user = UserFolders();
        var held = new HeldRestore(TimeSpan.FromSeconds(3));
        var welcome = new WelcomeViewModel(null, Valid, held, userFolders: user);
        await welcome.ChooseBackupAsync(OldPcBackup());
        var finish = welcome.FinishAsync();
        await held.Staging.Task; // the welcome holds the first-run lock
        var start = Task.Run(() => RHI.Desktop.App.EnterStartupLocks(FirstRunLock.PathIn(user[RhiDataLocation.ConfigIndex]), user[RhiDataLocation.StateIndex],
            TimeSpan.FromSeconds(20), out _));
        await Task.WhenAny(start, Task.Delay(1000));
        Assert.False(start.IsCompleted); // waits for the welcome
        held.Go.SetResult();
        Assert.Equal(new WelcomeOutcome(true, true, null), await finish); // the barrier was free: staged
        using var locks = await start;
        Assert.NotNull(locks);
        var store = UserStore(user);
        Assert.Equal(RHI.Desktop.App.StartStep.Main, RHI.Desktop.App.DecideStart(locks!.FirstRun, null, user, RhiDataMode.UserFolders, showWelcome: false, () => store).Step);
        Assert.False(File.Exists(store.SettingsPath)); // the main start applies the staged restore; nothing initialised over it
        Assert.True(File.Exists(Path.Combine(user[RhiDataLocation.StateIndex], RhiRestore.PendingName)));
    }

    // Round 5: a first-run lock that can't be taken in time is a refusal: nothing written, the barrier not even touched, and the
    // start ends (non-zero) with the start-up notice. Mutant: a timed-out lock treated as going ahead initialises here.
    [Fact]
    public void AFirstRunLockTimeout_IsARefusal_AndWritesNothing()
    {
        var user = UserFolders();
        var lockPath = FirstRunLock.PathIn(user[RhiDataLocation.ConfigIndex]);
        using var other = FirstRunLock.Enter(lockPath, TimeSpan.Zero);
        Assert.Null(RHI.Desktop.App.EnterStartupLocks(lockPath, user[RhiDataLocation.StateIndex], TimeSpan.FromMilliseconds(200), out var refusal));
        Assert.Equal(UiLocalizationService.Text("Welcome.StartupBusy"), refusal);
        Assert.False(File.Exists(Path.Combine(user[RhiDataLocation.StateIndex], RestoreStartupBarrier.FileName)));
        var store = UserStore(user);
        var decision = RHI.Desktop.App.DecideStart(null, null, user, RhiDataMode.UserFolders, showWelcome: false, () => store);
        Assert.Equal(RHI.Desktop.App.StartStep.Refused, decision.Step);
        Assert.Equal(UiLocalizationService.Text("Welcome.StartupBusy"), decision.Refusal);
        Assert.Equal(RHI.Desktop.App.StartStep.Refused, RHI.Desktop.App.DecideStart(null, null, user, RhiDataMode.UserFolders, showWelcome: true, () => store).Step);
        Assert.Equal(RHI.Desktop.App.NewInstall.LockTimedOut, RHI.Desktop.App.InitialiseNewInstall(null, store, null, user, RhiDataMode.UserFolders).Kind);
        Assert.False(File.Exists(store.SettingsPath));
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(user[RhiDataLocation.ConfigIndex]).FullName, "settings.json"), "{}"); // an existing user's start
        Assert.Equal(RHI.Desktop.App.StartStep.Refused, RHI.Desktop.App.DecideStart(null, null, user, RhiDataMode.UserFolders, showWelcome: true, () => store).Step);
        Assert.NotEqual(0, RHI.Desktop.App.RefusedExitCode);
    }

    // Round 5: the welcome holds the first-run lock only while it finishes, never while its window waits for the user. (App gives
    // the start-up's locks back before it shows the welcome: OnFrameworkInitializationCompleted, the Welcome step.)
    [Fact]
    public async Task TheWelcome_HoldsTheFirstRunLock_OnlyWhileItFinishes()
    {
        var user = UserFolders();
        var lockPath = FirstRunLock.PathIn(user[RhiDataLocation.ConfigIndex]);
        bool Free() { using var probe = FirstRunLock.Enter(lockPath, TimeSpan.Zero); return probe is not null; }
        var held = new HeldRestore(TimeSpan.FromSeconds(3));
        var vm = new WelcomeViewModel(null, Valid, held, userFolders: user) { Token = "ghp_good" };
        Assert.True(Free());
        Assert.True(await vm.CheckTokenAsync());
        await vm.ChooseBackupAsync(OldPcBackup());
        Assert.True(Free()); // the page open, the user choosing
        var finish = vm.FinishAsync();
        await held.Staging.Task;
        Assert.False(Free()); // finishing
        held.Go.SetResult();
        Assert.True((await finish).Done);
        Assert.True(Free());
    }

    // Round 4 S9: a first run's restore that failed and was put back leaves no settings and nothing staged: RHI goes back to the
    // welcome (with the reason) instead of opening the main window on no settings. Mutant: BackToWelcome always false.
    [Fact]
    public void AFirstRunRestoreThatFails_GoesBackToTheWelcome_AnExistingUsersDoesNot()
    {
        var app = Directory.CreateDirectory(Path.Combine(_root, "RHI")).FullName;
        var user = UserFolders();
        var into = new RhiFolders(Dir("user/config"), Dir("user/data"), Dir("user/state"));
        Assert.Equal(user[RhiDataLocation.StateIndex], into.State);
        var restore = new RhiRestore(into);
        restore.Stage(OldPcBackup(), Environment.ProcessId);
        File.WriteAllText(restore.PendingPath, "damaged on the way"); // the staged copy can't be read at the start
        var failed = restore.ApplyPending();
        Assert.False(failed!.Restored);
        Assert.True(RHI.Desktop.App.BackToWelcome(failed, WelcomeViewModel.FirstRunPaths(app, user)));
        Assert.False(RHI.Desktop.App.BackToWelcome(null, WelcomeViewModel.FirstRunPaths(app, user))); // nothing was staged
        File.WriteAllText(Path.Combine(into.Config, "settings.json"), "{}"); // an existing user's restore that failed
        Assert.False(RHI.Desktop.App.BackToWelcome(failed, WelcomeViewModel.FirstRunPaths(app, user)));

        var welcome = new WelcomeView(new WelcomeViewModel(app, Valid, null) { Notice = UiLocalizationService.Text("Welcome.RestoreFailed") });
        var notice = welcome.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Name == "WelcomeNotice");
        Assert.Equal(UiLocalizationService.Text("Welcome.RestoreFailed"), notice.Text);
        Assert.Contains("couldn't be restored", notice.Text);
    }

    // Round 5 S13: one lock file for every session, desktop or SSH: the user config folder's, whether or not a runtime folder is
    // set; its folder is made 0700, an existing one keeps its mode. Mutant: the runtime folder's lock when one is set fails here.
    [Fact]
    public void TheFirstRunLock_IsAlwaysInTheUserConfigFolder_WhateverTheRuntimeFolder()
    {
        var runtime = Directory.CreateDirectory(Path.Combine(_root, "run-user")).FullName;
        var config = Path.Combine(_root, "home", ".config");
        var expected = Path.Combine(config, "rhi-linux", "first-run.lock");
        var desktop = new Dictionary<string, string?> { ["XDG_RUNTIME_DIR"] = runtime, ["XDG_CONFIG_HOME"] = config };
        var ssh = new Dictionary<string, string?> { ["XDG_CONFIG_HOME"] = config };
        Assert.Equal(expected, FirstRunLock.PathFrom(desktop.GetValueOrDefault));
        Assert.Equal(expected, FirstRunLock.PathFrom(ssh.GetValueOrDefault));
        Assert.Equal(FirstRunLock.PathIn(RhiDataLocation.FoldersOf(RhiDataMode.UserFolders, null)[RhiDataLocation.ConfigIndex]), FirstRunLock.DefaultPath);
        Assert.Equal(FirstRunLock.DefaultPath, new WelcomeViewModel(null, Valid, null).FirstRunLockPath);

        var fresh = Path.Combine(_root, "fresh", "rhi-linux", FirstRunLock.FileName);
        using (FirstRunLock.Enter(fresh, TimeSpan.Zero))
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.GetDirectoryName(fresh)!));
        var existing = Directory.CreateDirectory(Path.Combine(_root, "existing", "rhi-linux")).FullName;
        const UnixFileMode open = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        File.SetUnixFileMode(existing, open);
        using (FirstRunLock.Enter(FirstRunLock.PathIn(existing), TimeSpan.Zero))
            Assert.Equal(open, File.GetUnixFileMode(existing)); // not chmodded
    }

    private IReadOnlyList<string> UserFolders(string name = "user")
        => RHI.Platform.Linux.Paths.RhiDataLocation.FolderNames.Select(f => Path.Combine(_root, name, f)).ToList();

    [Fact]
    public void NewInstalls_StartInTabs_AndManagingReShadeYourselfTurnsRhisReShadeWorkOff()
    {
        var vm = new WelcomeViewModel(null, Valid, null);
        var managed = vm.Choices(new LinuxAppSettings());
        Assert.Equal("Tabs", managed.MainLayout);
        Assert.False(managed.GlobalSkipReShadeUpdates);
        Assert.True(managed.CacheAllShaders);
        Assert.Equal(new LinuxAppSettings().UiLanguage, managed.UiLanguage); // the picker untouched: the system's language

        vm.ManageReShade = false;
        vm.SelectedLanguage = vm.Languages.First(l => l.Code == "pt-BR");
        var self = vm.Choices(new LinuxAppSettings());
        Assert.True(self.GlobalSkipReShadeUpdates);
        Assert.False(self.CacheAllShaders);
        Assert.Equal("pt-BR", self.UiLanguage);
    }

    [Fact]
    public async Task TheToken_IsCheckedFirst_AndSavedOnlyWhenFinishing_IntoTheDataFolderBesideRhi()
    {
        var app = Directory.CreateDirectory(Path.Combine(_root, "RHI")).FullName;
        var vm = new WelcomeViewModel(app, Valid, null, userFolders: UserFolders()) { Token = "ghp_bad", UseDataFolderBesideRhi = true };
        var refused = await vm.FinishAsync();
        Assert.False(refused.Done); // a token GitHub refuses stops Get started; clearing the box carries on without one
        Assert.EndsWith("Clear the box to carry on without one.", refused.Problem);
        Assert.False(File.Exists(Path.Combine(app, RhiDataLocation.MarkerFileName)));

        vm.Token = "ghp_good";
        Assert.True(await vm.CheckTokenAsync());
        Assert.Equal("Verified. Will be saved when you finish.", vm.TokenStatus);
        var folders = RhiDataLocation.FoldersOf(RhiDataMode.SelfContained, app);
        Assert.False(File.Exists(Path.Combine(folders[0], "github_api.txt"))); // not before finishing

        var done = await vm.FinishAsync();
        Assert.True(done.Done);
        Assert.True(done.RestartNeeded); // the Data folder is used from the next start
        Assert.Equal(RhiDataLocation.MarkerText, File.ReadAllText(Path.Combine(app, RhiDataLocation.MarkerFileName))); // round 1 C2: says what it is
        Assert.Equal("Tabs", new LinuxSettingsStore(Path.Combine(folders[0], "settings.json")).Load().MainLayout);
        Assert.Equal("ghp_good", new SecretFileStore(Path.Combine(folders[0], "github_api.txt")).Read().Value);
    }

    /// <summary>A backup made on another PC: its settings (Spotlight, German), no games.</summary>
    private string OldPcBackup()
    {
        var from = new RhiFolders(Dir("old/config"), Dir("old/data"), Dir("old/state"));
        File.WriteAllText(Path.Combine(from.Config, "settings.json"), """{"MainLayout":"Spotlight","UiLanguage":"de"}""");
        var zip = Path.Combine(_root, "old-pc" + BackupArchive.Extension);
        BackupArchive.Write(zip, new BackupManifest { RhiVersion = "2.9.6.10-test", CreatedUtc = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc) },
            from, new Dictionary<int, string>());
        return zip;
    }

    private string Dir(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    /// <summary>Council r2 (Astra 10): the welcome's preview refuses a damaged manifest as "not an RHI backup".</summary>
    [Theory]
    [MemberData(nameof(DamagedManifest.Shapes), MemberType = typeof(DamagedManifest))]
    public async Task TheWelcomesPreview_RefusesADamagedManifest(string shape)
    {
        var app = Directory.CreateDirectory(Path.Combine(_root, "RHI")).FullName;
        var zip = OldPcBackup();
        DamagedManifest.Apply(zip, shape);
        var vm = new WelcomeViewModel(app, Valid, new WelcomeBackupRestore(), userFolders: UserFolders()) { UseDataFolderBesideRhi = true, Token = "ghp_good" };

        await vm.ChooseBackupAsync(zip);

        Assert.False(vm.Restoring);
        Assert.Equal(UiLocalizationService.Text("Backup.NotABackup"), vm.BackupStatus);
    }

    // Round 3: Restore from a backup on the welcome is the restore Settings › Tools & Maintenance › Backup and restore makes (#322): staged into the
    // place chosen, under the start-up barrier, for the next start (RestartNeeded) to apply before any store opens; the welcome
    // writes no settings. Mutants: FinishAsync initialising the settings when restoring, or not asking for the restart, fail here.
    [Fact]
    public async Task RestoringABackup_StagesItInThePlaceChosen_ForTheNextStart_AndWritesNoSettings()
    {
        var app = Directory.CreateDirectory(Path.Combine(_root, "RHI")).FullName;
        var user = UserFolders();
        var zip = OldPcBackup();
        var notes = Path.Combine(_root, "notes.txt");
        File.WriteAllText(notes, "not a backup");
        var vm = new WelcomeViewModel(app, Valid, new WelcomeBackupRestore(), userFolders: user) { UseDataFolderBesideRhi = true, Token = "ghp_good" };
        Assert.True(vm.ShowRestore);
        Assert.Equal(["*.rhibackup"], vm.BackupPatterns);
        await vm.ChooseBackupAsync(notes);
        Assert.False(vm.Restoring);
        Assert.Equal(UiLocalizationService.Text("Backup.NotABackup"), vm.BackupStatus);
        await vm.ChooseBackupAsync(zip);
        Assert.True(vm.Restoring);
        Assert.Equal("Restore and get started", vm.FinishText);
        Assert.Equal("old-pc.rhibackup. " + BackupPresenter.Describe(BackupArchive.ReadManifest(zip)), vm.BackupStatus);
        Assert.Contains("RHI 2.9.6.10-test", vm.BackupStatus);

        Assert.Equal(new WelcomeOutcome(true, true, null), await vm.FinishAsync()); // RHI starts again: that start restores it
        var folders = RhiDataLocation.FoldersOf(RhiDataMode.SelfContained, app);
        var chosen = new RhiFolders(folders[RhiDataLocation.ConfigIndex], folders[RhiDataLocation.DataIndex], folders[RhiDataLocation.StateIndex]);
        var staged = new RhiRestore(chosen);
        Assert.True(staged.HasPending);
        Assert.Equal(Environment.ProcessId, staged.PendingProcess); // the next start waits for this RHI to close
        Assert.False(File.Exists(Path.Combine(chosen.Config, "settings.json"))); // not through the welcome's own settings write
        Assert.False(File.Exists(Path.Combine(user[RhiDataLocation.StateIndex], RhiRestore.PendingName)));
        Assert.False(WelcomeViewModel.IsFirstRun(WelcomeViewModel.FirstRunPaths(app, user))); // the next start has no welcome
        Assert.Equal("ghp_good", new SecretFileStore(Path.Combine(chosen.Config, "github_api.txt")).Read().Value); // never in a backup

        // The next start (App.ApplyStagedRestore): the backup's settings, as Settings › Tools & Maintenance › Backup and restore would have put them.
        Assert.True(staged.ApplyPending()!.Restored);
        var settings = new LinuxSettingsStore(Path.Combine(chosen.Config, "settings.json")).Load();
        Assert.Equal("Spotlight", settings.MainLayout);
        Assert.Equal("de", settings.UiLanguage);
        Assert.False(staged.HasPending);
    }

    // The start-up barrier: while another RHI's start applies a restore in that place, nothing is staged. Mutant: StageAsync
    // without the barrier stages here.
    [Fact]
    public async Task RestoringABackup_WhileAnotherRhiHoldsTheStartUpBarrier_StagesNothing_AndSaysSo()
    {
        var user = UserFolders();
        var vm = new WelcomeViewModel(null, Valid, new WelcomeBackupRestore { BarrierWait = TimeSpan.FromMilliseconds(200) }, userFolders: user);
        await vm.ChooseBackupAsync(OldPcBackup());
        Assert.True(vm.Restoring);
        using (RestoreStartupBarrier.Enter(user[RhiDataLocation.StateIndex], TimeSpan.Zero))
        {
            var held = await vm.FinishAsync();
            Assert.False(held.Done);
            Assert.Equal(UiLocalizationService.Text("Welcome.NotRestored"), held.Problem);
            Assert.False(File.Exists(Path.Combine(user[RhiDataLocation.StateIndex], RhiRestore.PendingName)));
        }
        Assert.Equal(new WelcomeOutcome(true, true, null), await vm.FinishAsync()); // given back: staged; a restart even in this place
        Assert.True(File.Exists(Path.Combine(user[RhiDataLocation.StateIndex], RhiRestore.PendingName)));
        Assert.False(File.Exists(Path.Combine(user[RhiDataLocation.ConfigIndex], "settings.json")));
    }

    [Fact]
    public void TheView_HasUpstreamsCardsInOrder_AndRestoreWithARestoreSource()
    {
        string[] Cards(WelcomeView view) => view.GetLogicalDescendants().OfType<Border>().Where(b => b.Classes.Contains("card")).Select(b => b.Name ?? "").ToArray();
        var without = new WelcomeView(new WelcomeViewModel(null, Valid, null));
        Assert.Equal(["WelcomeReShade", "WelcomeToken"], Cards(without)); // a package: no data location choice; no restore source

        Assert.IsType<WelcomeBackupRestore>(WelcomeRestore.Source); // what App gives the welcome: #322's restore
        var vm = new WelcomeViewModel(_root, Valid, new FakeRestore());
        var view = new WelcomeView(vm);
        Assert.Equal(["WelcomeReShade", "WelcomeData", "WelcomeToken", "WelcomeRestore"], Cards(view));
        Assert.Equal("RHI Setup", view.Title);
        var texts = view.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("Welcome to RHI", texts);
        Assert.Contains("How should RHI handle ReShade?", texts);
        var tiles = view.GetLogicalDescendants().OfType<ToggleButton>().Where(t => t.Name?.StartsWith("WelcomeReShadeChoice", StringComparison.Ordinal) == true).ToList();
        Assert.Equal([true, false], tiles.Select(t => t.IsChecked == true));
        Assert.Contains(view.GetLogicalDescendants().OfType<ComboBox>(), c => c.Name == "WelcomeLanguage"); // RHI has more than English
        Assert.Equal("Get started", view.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "WelcomeFinish").Content);
    }

    [Fact]
    public void PickingALanguage_BuildsThePageInIt_KeepingWhatWasEntered()
    {
        var vm = new WelcomeViewModel(null, Valid, null) { Token = "ghp_typed", ManageReShade = false };
        var view = new WelcomeView(vm);
        vm.SelectedLanguage = vm.Languages.First(l => l.Code == "pt-BR");
        view.Build(); // the view posts it after the selection event
        Assert.NotEqual("RHI Setup", view.Title);
        Assert.Equal("ghp_typed", view.GetLogicalDescendants().OfType<TextBox>().Single(b => b.Name == "WelcomeTokenBox").Text);
        Assert.Equal([false, true], view.GetLogicalDescendants().OfType<ToggleButton>().Where(t => t.Name?.StartsWith("WelcomeReShadeChoice", StringComparison.Ordinal) == true)
            .Select(t => t.IsChecked == true));
    }
}
