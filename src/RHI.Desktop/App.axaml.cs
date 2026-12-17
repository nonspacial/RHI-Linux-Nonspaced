using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Desktop.Views;
using RHI.Platform.Linux.Detection;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Launch;
using RHI.Platform.Linux.Network;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop;

public sealed class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Theming.ThemeResources.Apply(Resources, RHI.Core.Services.ThemePalette.Default); // #301: the colour brushes, default look
    }

    public override void OnFrameworkInitializationCompleted()
    {
        UiExceptionGuard.Install();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // #322 S16: the loaders a restore checks a merged store with, before any restore step.
            RHI.Desktop.Tune.TunePresetFile.RegisterRestoreCheck();
            // Round 5 (S11): the first-run lock (outer), then #322 S3's restore start-up barrier (inner), taken before any store is
            // opened. The barrier is held across the restore step below, so a second window never reads a store halfway through a
            // restore; the first-run lock until the start is decided (a first run's settings written, or another window's place).
            var locks = EnterStartupLocks(FirstRunLock.DefaultPath, LinuxPaths.RhiState, FirstRunLock.DefaultWait, out var refusal);
            if (locks is null)
            {
                ShowStartupRefusal(desktop, refusal!, RefusedExitCode);
                base.OnFrameworkInitializationCompleted();
                return;
            }
            var barrier = locks.Barrier;
            // #322 S8: an unfinished restore is put back before this RHI registers or opens anything; while it can't be, this
            // start opens no store and starts no service (another window's registration doesn't change that), and shows the
            // recovery window (S9).
            var unfinished = new RHI.Platform.Linux.Backup.RhiRestore();
            if (unfinished.StartupStep(otherRhiRunning: false) == RHI.Platform.Linux.Backup.StartupRestoreStep.Blocked)
            {
                locks.Dispose();
                desktop.MainWindow = RestoreRecoveryWindow.Create(new RestoreRecoveryPresenter(unfinished));
                base.OnFrameworkInitializationCompleted();
                return;
            }
            // w15/settings-ui-rest (#335, upstream 2.9.6.10 App.OnLaunched): a first run (no settings file in either place RHI can keep
            // one; an unreadable one is an existing user's) starts with the welcome; the main window follows in the language picked
            // there. A restore staged by the welcome (or Settings) is a start like any other: the main start applies it. C6: rhi-cli
            // --start and a handoff skip the welcome; that first run starts in Tabs too.
            // Round 5 (S12): decided under the first-run lock; another window's place (a welcome that finished meanwhile) is a restart
            // into it before any service opens.
            var start = DecideStart(locks.FirstRun, RhiDataLocation.AppFolder, null, RhiDataLocation.Mode,
                showWelcome: !Program.StartMinimized && Program.PendingHandoff is null, () => new LinuxSettingsStore());
            locks.FirstRun.Dispose();
            switch (start.Step)
            {
                case StartStep.Welcome:
                    barrier.Dispose(); // the welcome opens no store and waits for the user holding neither lock; its finish takes them
                    ShowWelcome(desktop);
                    break;
                case StartStep.RestartInto:
                    barrier.Dispose();
                    AppLog.Warn("welcome", $"Another RHI window set RHI up in {start.Place} meanwhile: starting again there");
                    if (AppRestart.TryStart("")) desktop.Shutdown();
                    else ShowStartupRefusal(desktop, UiLocalizationService.Text("Welcome.RestartIntoOther"), RefusedExitCode);
                    break;
                case StartStep.Refused:
                    barrier.Dispose();
                    ShowStartupRefusal(desktop, start.Refusal!, RefusedExitCode);
                    break;
                default:
                    StartMain(desktop, barrier);
                    break;
            }
        }
        base.OnFrameworkInitializationCompleted();
    }


    /// <param name="notice">Round 4 (S9): why the welcome shows again.</param>
    /// <param name="restartAfter">The main start ran its start-up steps already in this run: finishing starts RHI again.</param>
    private void ShowWelcome(IClassicDesktopStyleApplicationLifetime desktop, string? notice = null, bool restartAfter = false)
    {
        UiLocalizationService.ApplyAtStartup(null); // the system's language until one is picked
        var tokenCheck = new RHI.Platform.Linux.Network.GitHubTokenSettingsService(new HttpClient { Timeout = TimeSpan.FromSeconds(30) },
            new RHI.Platform.Linux.Persistence.SecretFileStore(RHI.Platform.Linux.Network.GitHubTokenSettingsService.DefaultTokenPath, "github-token"));
        var welcome = new WelcomeWindow(new WelcomeViewModel(RhiDataLocation.AppFolder, tokenCheck.CheckOnlyAsync, WelcomeRestore.Source, runningMode: RhiDataLocation.Mode) { Notice = notice });
        welcome.View.Finished += outcome =>
        {
            AppLog.Warn("welcome", $"First-run setup done (restart: {outcome.RestartNeeded})");
            if (outcome.RestartNeeded || restartAfter)
            {
                // The Data folder beside RHI is used from the next start (every folder is resolved once a run), and a backup staged on
                // the welcome is restored by it (#322: once this RHI has closed, before any store opens; then the review).
                if (AppRestart.TryStart("")) { desktop.Shutdown(); return; }
                AppLog.Warn("welcome", "RHI could not be started again; this run carries on in the folders it started with (a backup staged there is restored now)");
            }
            StartMain(desktop, barrier: null);
            desktop.MainWindow?.Show();
            if (outcome.Notice is { } said && desktop.MainWindow?.DataContext is MainWindowViewModel main) main.StatusText = said;
            welcome.Close();
        };
        desktop.MainWindow = welcome;
    }

    /// <summary>A start that can't take the first-run lock (or the barrier) in time ends with this code (EX_TEMPFAIL), writing nothing.</summary>
    internal const int RefusedExitCode = 75;

    /// <summary>Both start-up locks, the first-run lock outside the restore barrier; given back barrier first.</summary>
    internal sealed class StartupLocks(IDisposable firstRun, IDisposable barrier) : IDisposable
    {
        public IDisposable FirstRun { get; } = firstRun;
        public IDisposable Barrier { get; } = barrier;

        public void Dispose()
        {
            Barrier.Dispose();
            FirstRun.Dispose();
        }
    }

    /// <summary>
    /// Round 5 (S11): the start-up's locks in the one order every RHI takes them: the first-run lock, then the restore's start-up
    /// barrier in <paramref name="stateFolder"/>. Nothing takes the first-run lock while holding the barrier, so a welcome staging a
    /// restore (first-run lock, then barrier) and a start never wait on each other. Null (with the start-up notice) when either
    /// wasn't free in time: a refusal, nothing written.
    /// </summary>
    internal static StartupLocks? EnterStartupLocks(string firstRunLockPath, string stateFolder, TimeSpan wait, out string? refusal)
    {
        var firstRun = FirstRunLock.Enter(firstRunLockPath, wait);
        if (firstRun is null)
        {
            refusal = UiLocalizationService.Text("Welcome.StartupBusy");
            return null;
        }
        var barrier = RHI.Platform.Linux.Backup.RestoreStartupBarrier.Enter(stateFolder, wait);
        if (barrier is null)
        {
            firstRun.Dispose();
            refusal = UiLocalizationService.Text("Backup.StartupBusy");
            return null;
        }
        refusal = null;
        return new StartupLocks(firstRun, barrier);
    }

    internal enum StartStep { Main, Welcome, RestartInto, Refused }

    /// <summary>What a start does, decided under the first-run lock; Place: where RHI's data is to be (RestartInto).</summary>
    internal sealed record StartDecision(StartStep Step, RhiDataMode Place, string? Refusal = null);

    /// <summary>
    /// Round 5 (S12): a start decided under the first-run lock (<paramref name="firstRunLock"/>, null when it timed out: a refusal).
    /// When the place on disk is another than the one this start resolved (a welcome finished into it meanwhile), RHI starts again
    /// there before anything opens. A first run in its own place shows the welcome, or (rhi-cli --start, a handoff) initialises a
    /// new install (<see cref="InitialiseNewInstall"/>).
    /// </summary>
    internal static StartDecision DecideStart(IDisposable? firstRunLock, string? appFolder, IReadOnlyList<string>? userFolders, RhiDataMode running,
        bool showWelcome, Func<LinuxSettingsStore> store)
    {
        if (firstRunLock is null) return new(StartStep.Refused, running, UiLocalizationService.Text("Welcome.StartupBusy"));
        var place = RhiDataLocation.ModeOnDisk(appFolder);
        if (place == running && WelcomeViewModel.IsFirstRun(WelcomeViewModel.FirstRunPaths(appFolder, userFolders)))
        {
            if (showWelcome) return new(StartStep.Welcome, running);
            var initialised = InitialiseNewInstall(firstRunLock, store(), appFolder, userFolders, running);
            if (initialised.Kind == NewInstall.LockTimedOut) return new(StartStep.Refused, running, UiLocalizationService.Text("Welcome.StartupBusy"));
            place = initialised.Place;
        }
        return place == running ? new(StartStep.Main, running) : new(StartStep.RestartInto, place);
    }

    internal enum NewInstall { Initialised, AnotherWindowFinished, LockTimedOut }

    /// <summary>What a first start without the welcome came to; Place: where RHI's data is now (another window's, when it finished first).</summary>
    internal sealed record NewInstallOutcome(NewInstall Kind, RhiDataMode Place);

    /// <summary>
    /// Round 2 C6: a first run that skips the welcome (rhi-cli --start, a handoff from another RHI) starts in Tabs: a new install's
    /// settings with Tabs are published only where no settings file is, in one step, never by load-modify-save. Round 4/5: only
    /// under the first-run lock the caller holds (<paramref name="firstRunLock"/>; null: it timed out, nothing written), with a look
    /// again under it: settings or a staged restore in either place, or portable.mode naming another place, is another window's
    /// setup, kept as it is, with its place.
    /// </summary>
    internal static NewInstallOutcome InitialiseNewInstall(IDisposable? firstRunLock, LinuxSettingsStore store, string? appFolder,
        IReadOnlyList<string>? userFolders, RhiDataMode running)
    {
        if (firstRunLock is null)
        {
            AppLog.Warn("welcome", "The first-run lock was kept by another RHI; this start writes no settings");
            return new(NewInstall.LockTimedOut, running);
        }
        var place = RhiDataLocation.ModeOnDisk(appFolder);
        if (place != running || !WelcomeViewModel.IsFirstRun(WelcomeViewModel.FirstRunPaths(appFolder, userFolders)))
            return new(NewInstall.AnotherWindowFinished, place);
        try
        {
            return store.TryInitialize(new LinuxAppSettings { MainLayout = LinuxAppSettings.NewInstallLayout })
                ? new(NewInstall.Initialised, running)
                : new(NewInstall.AnotherWindowFinished, running);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("welcome", "A new install's settings could not be written; RHI starts with the defaults", ex);
            return new(NewInstall.Initialised, running);
        }
    }

    /// <summary>
    /// Round 4 (S9): a first run's restore that failed and was put back leaves no settings and nothing staged in either place: the
    /// welcome again (with the reason), not a main window on no settings.
    /// </summary>
    internal static bool BackToWelcome(RHI.Platform.Linux.Backup.RestoreResult? restore, IEnumerable<string> firstRunPaths)
        => restore is { Restored: false } && WelcomeViewModel.IsFirstRun(firstRunPaths);

    private void StartMain(IClassicDesktopStyleApplicationLifetime desktop, IDisposable? barrier)
    {
        // After the welcome: the restore's start-up barrier again (#322 S3), before any store is opened.
        barrier ??= RHI.Platform.Linux.Backup.RestoreStartupBarrier.Enter(LinuxPaths.RhiState, RHI.Platform.Linux.Backup.RestoreStartupBarrier.DefaultWait);
        if (barrier is null)
        {
            ShowStartupRefusal(desktop, UiLocalizationService.Text("Backup.StartupBusy"));
            return;
        }
        {
            var githubTokenPath = Path.Combine(LinuxPaths.RhiConfig, "github_api.txt");
            var githubToken = new GitHubApiTokenHandler(githubTokenPath);
            // Subscribed before any service can send; the post runs once this method returns.
            MainWindowViewModel? tokenNoticeTarget = null;
            githubToken.TokenRejected += (_, _) => Dispatcher.UIThread.Post(() => tokenNoticeTarget?.ReportGitHubTokenRejected(githubToken.RejectedTokenTag));
            githubToken.TokenFileExposed += (_, e) => Dispatcher.UIThread.Post(() => tokenNoticeTarget?.ReportGitHubTokenFileExposed(e.Restricted));
            // GitHub API answers are revalidated with ETags (#35), kept between launches and shared by overlapping lookups
            // (#244); api.github.com requests give up after 30 s, HttpClient.Timeout stays for payloads.
            var (http, gitHubCache) = AppComposition.CreateHttpClient(githubToken);
            desktop.Exit += (_, _) => gitHubCache.Flush(); // #244: the batched save is written before the process ends
            var records = new LinuxDeploymentRecordStore();
            // Roll back deployments a crash interrupted and sweep their leftovers (#23) before any
            // service exists that could deploy (installs, start-up auto-update).
            var (wineOverrides, journal) = AppComposition.CreateWineRecovery(records);
            var recovery = RunDeploymentStartup(desktop, journal, records);
            // #321: a data move a crash cut short is undone, and old folders the user chose to delete go (first instance only).
            if (s_instanceGate?.OtherInstanceRunning() != true) RhiDataMover.FinishAtStartup(RhiDataLocation.AppFolder);
            // #322: a restore staged from Settings is applied now, before any store is read, once the RHI that staged it has closed;
            // a restore a crash cut short is put back first.
            var startupRestore = ApplyStagedRestore();
            barrier.Dispose();
            if (startupRestore.Blocked)
            {
                // #322 S2/S9: a restore that couldn't be put back keeps its record; RHI opens no store, the recovery window offers
                // the way out.
                desktop.MainWindow = RestoreRecoveryWindow.Create(new RestoreRecoveryPresenter(new RHI.Platform.Linux.Backup.RhiRestore()));
                return; // OnFrameworkInitializationCompleted (or the welcome's end) finishes the start
            }
            if (BackToWelcome(startupRestore.Result, WelcomeViewModel.FirstRunPaths(RhiDataLocation.AppFolder)) && !Program.StartMinimized)
            {
                AppLog.Warn("welcome", $"The first run's restore failed ({startupRestore.Result!.Problem}) and was put back: the welcome again");
                ShowWelcome(desktop, UiLocalizationService.Text("Welcome.RestoreFailed"), restartAfter: true);
                return;
            }
            var services = AppComposition.Create(http, records, wineOverrides, journal,
                displayModes: new RHI.Platform.Linux.Hdr.DisplayModeSwitcher()); // w5/shell-launch (#191): only the app touches the display
            var startupSettings = services.SettingsStore.Load();
            // #328: the saved language, or the system's when none was picked; Settings offers a restart after a change.
            UiLocalizationService.ApplyAtStartup(startupSettings.UiLanguage);
            var openSettings = AppRestart.TakeOpenSettingsRequest(); // Language › Restart now reopens Settings › General
            // #328 (upstream 2.9.6.7): languages download themselves (a new one is listed at once, changes are used next start).
            UiExceptionGuard.Forget(Task.Run(() => LanguageUpdateService.SyncAsync(http)), "LanguageUpdate");
            Theming.ThemeResources.Apply(Resources, ThemePresets.Resolve(startupSettings.ColourTheme, startupSettings.CustomThemeColours)); // #301
            var vm = services.CreateViewModel();
            vm.Parity = services.Parity; // w3/parity hook
            vm.Updates.CheckStamps = new UpdateCheckStampStore(); // #292: the update cadence counts across restarts
            vm.Updates.HasGitHubToken = () => githubToken.HasUsableToken; // #292: hourly with a token, 4 h without
            vm.Updates.GitHubRateLimited = () => gitHubCache.RateLimitedNow; // w14/layouts-c: the library check stops at GitHub's limit
            vm.Updates.CheckLoopEnabled = true; // w14/layouts-c: the top bar's Update All count covers the whole library
            tokenNoticeTarget = vm;
            // #324: update checks never move a component to an older release on their own; Component Updates asks.
            var pulledReleases = PulledReleases.CreateDefault();
            services.UpdateAll.PulledReleases = pulledReleases;
            pulledReleases.Detected += pull => Dispatcher.UIThread.Post(() => vm.ReportPulledRelease(pull));
            pulledReleases.RollBackRequested += pull => Dispatcher.UIThread.Post(() => vm.RollBackPulledRelease(pull));
            vm.NoteRunningVersion(ChangelogText.Load()); // #326 What's New's "Changed since"; #323 "Updated to RHI …"
            // w15/driver-displays (#371–#374): only the app reads and changes the monitors and asks NVIDIA for its driver version.
            var kscreen = new RHI.Platform.Linux.Displays.KScreenDoctorRunner();
            vm.DriverDisplays.Attach(new RHI.Platform.Linux.Displays.MonitorService(kscreen), new RHI.Platform.Linux.Displays.DisplayLayoutSwitcher(kscreen),
                new RHI.Platform.Linux.Displays.DisplayLayoutStore(), new RHI.Platform.Linux.Hdr.NvidiaLinuxDriverUpdates(http));
            UiExceptionGuard.Forget(vm.DriverDisplays.WarmAsync(vm.Initialization), "DisplaysRead");
            UiExceptionGuard.Forget(Task.Run(() => vm.DriverDisplays.CheckDriverAtStartupAsync(vm.Initialization)), "NvidiaDriverCheck");
            // #323/#321: an installed update, or a data move, reopens RHI once this one has exited.
            bool Restart(string executable)
            {
                if (!AppSelfUpdater.Relaunch(executable, Environment.ProcessId)) return false;
                Dispatcher.UIThread.Post(() => desktop.Shutdown());
                return true;
            }
            vm.DataLocation.RestartInto = Restart;
            vm.Backup.RestartInto = Restart; // #322: a staged restore reopens RHI, which applies it
            if (vm.Backup.StartupNotice(startupRestore.Result, startupRestore.Kept) is { } restoreNotice)
                Dispatcher.UIThread.Post(() => vm.StatusText = restoreNotice);
            vm.DataLocation.FlushBeforeCopy = gitHubCache.Flush; // #321 D5: the batched GitHub cache is on disk before it is copied
            vm.DataLocation.OwnInstance = s_instanceGate?.InstancePath; // #321 rule 3: any other live RHI refuses the move
            // #321 D7/S24: shortcuts made before wave 15 named an icon in RHI's data folder; they point at the stable folder now,
            // and a data move's old folders go only after that and after the library loaded (a successful start).
            var iconsMoved = new DesktopShortcutService().MoveIconsOutOfAsync(DesktopShortcutService.LegacyIconFolder);
            UiExceptionGuard.Forget(CompleteDataMoveAsync(vm.Initialization, iconsMoved, vm.TuneBackupsCleaned), "DataMoveCleanup");
            journal.CopiesGoneInSession += entry => { var gone = LinuxDeploymentRecovery.RecordSettled(entry); Dispatcher.UIThread.Post(() => vm.ReportDeploymentRecovery(gone)); }; // w10/journal-holds hook (review finding 1)
            UiExceptionGuard.SetReporter(message =>
            {
                if (Dispatcher.UIThread.CheckAccess()) vm.StatusText = message;
                else Dispatcher.UIThread.Post(() => vm.StatusText = message);
            });
            if (recovery.NeedsNotice)
                Dispatcher.UIThread.Post(() => vm.ReportDeploymentRecovery(recovery));
            desktop.Exit += (_, _) => vm.Dispose();
            if (services.Parity is { } parity) // w3/parity hook: start-up update check (#100), single-instance hand-off (#162, #99)
            {
                // #323: an installed update reopens RHI from the new file once this one has exited.
                parity.AppUpdate.RestartInto = Restart;
                UiExceptionGuard.Forget(parity.AppUpdate.NotifyAtStartupAsync(vm.Initialization, vm.ReportParityNotice), "AppUpdateCheck");
                parity.GameLinks.Prefetch(); // #174/#183: the lists behind the card menu's web pages (Nexus, PCGamingWiki, Ultra+, …; 24 h caches)
                // w15/overlay (#404, upstream UltraPlusData.FetchAsync): Ultra+ Manager's setting names, only with unlock_extra.txt
                if (RHI.Platform.Linux.UltraPlus.DevUnlock.IsExtraUnlocked) UiExceptionGuard.Forget(RHI.Platform.Linux.UltraPlus.UltraPlusData.FetchAsync(http), "UltraPlusData");
                if (services.NewModsSources is { } newMods) UiExceptionGuard.Forget(vm.NewMods.CheckAsync(vm.Initialization, newMods), "NewMods"); // #185
                var handoff = RHI.Platform.Linux.Ux.InstanceHandoff.Listen(request =>
                    Dispatcher.UIThread.Post(() => UiExceptionGuard.Forget(parity.HandleHandoffAsync(vm, request), "handoff")));
                desktop.Exit += (_, _) => handoff?.Dispose();
                if (Program.PendingHandoff is { } pending)
                    Dispatcher.UIThread.Post(() => UiExceptionGuard.Forget(parity.HandleHandoffAsync(vm, pending), "handoff"));
            }
            // #329: rhi-cli and its MCP server reach this RHI over the owner-only control socket while Settings › General ›
            // RHI.Cli (scripts and agents) is on.
            var control = new Cli.ControlService(vm);
            desktop.Exit += (_, _) => control.Dispose();
            desktop.MainWindow = new MainWindow
            {
                DataContext = vm,
                UpdateLogStore = services.UpdateLog,
                PulledReleases = pulledReleases, // #324
                HdrModsCatalog = services.HdrModsCatalog, // w3/sync #126 hook; #197: built by AppComposition
                UpstreamManifest = services.UpstreamManifest
            };
            // #329: rhi-cli --start runs RHI --minimized (upstream RHI.exe --minimized)
            if (Program.StartMinimized) desktop.MainWindow.WindowState = Avalonia.Controls.WindowState.Minimized;
            // #322: once the first scan has found the games, the restore review (or else the automatic backup).
            UiExceptionGuard.Forget(((MainWindow)desktop.MainWindow).AfterFirstScanAsync(vm.Initialization, () => githubToken.HasUsableToken), "RestoreReview");
            if (services.Parity is { } windowParity) ((MainWindow)desktop.MainWindow).AttachParity(windowParity); // w3/parity hook (#99)
            if (openSettings is not null)
            {
                var window = (MainWindow)desktop.MainWindow;
                void OpenOnce(object? sender, EventArgs e)
                {
                    window.Opened -= OpenOnce;
                    window.OpenSettingsAt(SettingsSections.Restore(openSettings));
                }
                window.Opened += OpenOnce;
            }
        }
    }

    // #321 rule 2: a finished data move's own folders, and the old ones the user chose to delete, go after the next successful
    // start in the new place: the library loaded, and the shortcut icons were moved out of the old data folder first.
    // Council r1 (blocker 2): and Tune's pre-Tune copies were found in the new place; one that wasn't keeps the old folders.
    private static async Task CompleteDataMoveAsync(Task initialization, Task iconsMoved, Task<bool> tuneCopiesHere)
    {
        await initialization;
        await iconsMoved;
        var keepOld = !await tuneCopiesHere;
        if (s_instanceGate?.OtherInstanceRunning() == true) return; // another RHI may still use the old place
        await Task.Run(() => RhiDataMover.CompleteAfterSuccessfulStart(RhiDataLocation.AppFolder, keepOld));
    }

    // #322 (upstream BackupRestoreHelper.ApplyStagedRestoreAsync): first instance only; waits up to 20 s for the RHI that staged
    // it to close. Kept for later while another RHI uses the same folders.
    private static (RHI.Platform.Linux.Backup.RestoreResult? Result, bool Kept, bool Blocked) ApplyStagedRestore()
    {
        var restore = new RHI.Platform.Linux.Backup.RhiRestore();
        if (s_instanceGate?.OtherInstanceRunning() == true) return (null, restore.HasPending, false);
        try
        {
            if (!restore.HasPending) return (null, false, false);
            if (restore.PendingProcess is int pid && pid != Environment.ProcessId)
                for (var waited = 0; waited < 100 && Directory.Exists($"/proc/{pid}"); waited++) Thread.Sleep(200);
            var result = restore.ApplyPending();
            return (result, false, File.Exists(Path.Combine(LinuxPaths.RhiState, RHI.Platform.Linux.Backup.RhiRestore.RecordName)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("backup", "the staged restore was not applied", ex);
            return (new RHI.Platform.Linux.Backup.RestoreResult(RHI.Platform.Linux.Backup.RestoreProblem.Failed), false,
                File.Exists(Path.Combine(LinuxPaths.RhiState, RHI.Platform.Linux.Backup.RhiRestore.RecordName)));
        }
    }

    // #322 S2/S3: a start that must not open RHI's stores says why in a small window and ends when it is closed.
    private static void ShowStartupRefusal(IClassicDesktopStyleApplicationLifetime desktop, string text, int exitCode = 0)
    {
        if (exitCode != 0) desktop.Exit += (_, e) => e.ApplicationExitCode = exitCode; // round 5: a refused start ends non-zero
        AppLog.Warn("backup", "start-up stopped: " + text);
        var close = new Avalonia.Controls.Button { Content = UiLocalizationService.Text("Win.Close"), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        var panel = new Avalonia.Controls.StackPanel { Spacing = 14, Margin = new Thickness(18) };
        panel.Children.Add(new Avalonia.Controls.TextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        panel.Children.Add(close);
        var window = new Avalonia.Controls.Window { Title = "RHI-Linux", Width = 520, SizeToContent = Avalonia.Controls.SizeToContent.Height, Content = panel };
        close.Click += (_, _) => window.Close();
        desktop.MainWindow = window;
    }

    /// <summary>This process's registration; held (flock) for the app's lifetime so other instances skip their sweep.</summary>
    private static DeploymentInstanceGate? s_instanceGate;

    /// <summary>
    /// Start-up recovery and leftover sweep, synchronously: nothing may deploy until both are done.
    /// Never throws; every outcome goes to the recovery log and the returned summary.
    /// </summary>
    private static DeploymentRecoverySummary RunDeploymentStartup(
        IClassicDesktopStyleApplicationLifetime desktop, DeploymentJournal journal, LinuxDeploymentRecordStore records)
    {
        try
        {
            s_instanceGate = DeploymentInstanceGate.Register(LinuxDeploymentRecovery.InstanceDirectory);
            desktop.Exit += (_, _) => s_instanceGate?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("deployment-recovery", "Could not register this RHI instance; the leftover sweep is skipped", ex);
        }
        // Normally an empty directory listing; runs off the UI thread's context (no deadlock).
        var report = Task.Run(() => LinuxDeploymentRecovery.RunAtStartupAsync(journal, records, s_instanceGate)).GetAwaiter().GetResult();
        return LinuxDeploymentRecovery.Record(report);
    }
}
