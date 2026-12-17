using System.IO.Compression;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Desktop.Views;
using RHI.Platform.Linux.Backup;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// #322 (upstream 2.9.5): Settings › Tools &amp; Maintenance › Backup and restore — Back up now and automatic backups (once a
/// day, only when something changed, the newest 5), a restore refused while a game runs or RHI is busy, RHI holding its gate
/// and refusing launches until it restarts, and the review after the first scan installing what was in each game.
/// </summary>
[Collection(UiLanguageCollection.Name)]
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class BackupSettingsTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rhi-backup-ui-" + Guid.NewGuid().ToString("N"))).FullName;
    private readonly RhiFolders _folders;

    public BackupSettingsTests()
    {
        UiLocalizationService.Apply("en-US");
        _folders = new RhiFolders(Dir("rhi/config"), Dir("rhi/data"), Dir("rhi/state"));
    }

    public void Dispose()
    {
        UiLocalizationService.Apply("en-US");
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private string Dir(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    private DetectedGame Game(string name, int? steamAppId = null)
    {
        var dir = Dir("games/" + name);
        File.WriteAllText(Path.Combine(dir, name + ".exe"), "MZ");
        File.WriteAllText(Path.Combine(dir, "relimiter.ini"), "[ReLimiter]");
        return new DetectedGame
        {
            Name = name, InstallPath = dir, ExecutablePath = Path.Combine(dir, name + ".exe"), BinaryDirectory = dir,
            Source = steamAppId is null ? "Manual" : "Steam", SteamAppId = steamAppId, Runner = "Proton",
        };
    }

    /// <summary>A shell with a library, a gate and a running probe (the presenter's and the review's view of RHI).</summary>
    private sealed class Shell : IRestoreShell
    {
        public OperationCoordinator Gate { get; } = new();
        public List<BackupLibraryGame> Library { get; } = [];
        public bool Running { get; set; }
        public HashSet<(string, ManagedComponentKind)> Installed { get; } = [];
        public List<(string Game, ManagedComponentKind Kind)> Installs { get; } = [];
        public Dictionary<(string, ManagedComponentKind), string> Refuse { get; } = [];

        public IReadOnlyList<BackupLibraryGame> BackupLibrary() => Library;
        public OperationScope? BeginBackupOperation(string kind) => Gate.TryBegin(kind, cancellable: false);
        public bool AnyGameRunning() => Running;
        public IReadOnlyList<DetectedGame> LibraryGames => Library.Select(g => g.Game).ToList();
        public bool IsInstalled(DetectedGame game, ManagedComponentKind kind) => Installed.Contains((game.Name, kind));

        public Task<string?> RestoreInstallAsync(DetectedGame game, ManagedComponentKind kind, CancellationToken cancellationToken)
        {
            Installs.Add((game.Name, kind));
            if (Refuse.TryGetValue((game.Name, kind), out var why)) return Task.FromResult<string?>(why);
            Installed.Add((game.Name, kind));
            if (kind == ManagedComponentKind.LumaFramework) Installed.Add((game.Name, ManagedComponentKind.ReShade)); // Luma brings ReShade
            return Task.FromResult<string?>(null);
        }
    }

    private static BackupLibraryGame Entry(DetectedGame game, params ManagedComponentKind[] kinds)
        => new(game, LinuxGameLibraryStore.GameKey(game), kinds.Select(k => new BackupComponent { Id = k.ToString(), Detail = "1.0" }).ToList());

    private (BackupPresenter Presenter, BackupSettingsStore Store, Shell Shell, Func<DateTime> Clock, Action<TimeSpan> Advance) Presenter()
    {
        var now = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc);
        var store = new BackupSettingsStore(Path.Combine(_folders.Config, "backup.json"));
        var shell = new Shell();
        var presenter = new BackupPresenter(shell, store, _folders, () => now);
        return (presenter, store, shell, () => now, step => now += step);
    }

    // ── Making backups ─────────────────────────────────────────────────────────

    [Fact]
    public async Task ChoosingTheFirstFolder_TurnsAutomaticBackupsOn_AndMakesABackupOfTheLibrary()
    {
        var (presenter, store, shell, _, _) = Presenter();
        shell.Library.Add(Entry(Game("Lies of P", 1), ManagedComponentKind.ReShade, ManagedComponentKind.ReLimiter));
        shell.Library.Add(Entry(Game("Nothing Installed")));
        File.WriteAllText(Path.Combine(_folders.Config, "settings.json"), "{}");
        var target = Dir("usb/backups");
        presenter.PickFolderAsync = _ => Task.FromResult<string?>(target);

        await presenter.ChooseFolderAsync();

        Assert.True(store.Load().Auto);
        var file = Assert.Single(Directory.GetFiles(target, "RHI-backup-*.rhibackup"));
        Assert.Equal("Saved " + Path.GetFileName(file) + ".", presenter.StatusText);
        var manifest = BackupArchive.ReadManifest(file);
        var game = Assert.Single(manifest.Games); // a game with nothing of RHI's in it is left out
        Assert.Equal(("Lies of P", "steam:1"), (game.Name, game.Key));
        Assert.Equal(["ReShade", "ReLimiter"], game.Components.Select(c => c.Id));
        Assert.Equal(["relimiter.ini"], game.ConfigFiles);
        Assert.Null(shell.Gate.CurrentKind); // the gate is given back
        Assert.StartsWith("Last backup: ", presenter.LastBackupText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AutomaticBackups_AtMostOnceADay_OnlyWhenSomethingChanged_TheNewestFiveKept()
    {
        var (presenter, store, shell, _, advance) = Presenter();
        shell.Library.Add(Entry(Game("Lies of P", 1), ManagedComponentKind.ReShade));
        var settings = Path.Combine(_folders.Config, "settings.json");
        File.WriteAllText(settings, "{}");
        var target = Dir("backups");
        store.Update(s => { s.Folder = target; s.Auto = true; });
        int Count() => Directory.GetFiles(target, "*.rhibackup").Length;

        await presenter.MaybeAutoBackupAsync("startup");
        Assert.Equal(1, Count());
        advance(TimeSpan.FromHours(3));
        File.WriteAllText(settings, """{"x":1}""");
        await presenter.MaybeAutoBackupAsync("startup");
        Assert.Equal(1, Count()); // less than a day since the last one
        advance(TimeSpan.FromDays(1));
        await presenter.MaybeAutoBackupAsync("startup");
        Assert.Equal(2, Count()); // a day later, and something changed
        advance(TimeSpan.FromDays(2));
        await presenter.MaybeAutoBackupAsync("startup");
        Assert.Equal(2, Count()); // nothing changed since

        for (var i = 0; i < 6; i++)
        {
            advance(TimeSpan.FromDays(1));
            File.WriteAllText(settings, $$"""{"x":{{i + 2}}}""");
            await presenter.MaybeAutoBackupAsync("startup");
        }
        Assert.Equal(BackupPresenter.AutoBackupsKept, Count());
    }

    [Fact]
    public async Task BackUpNow_WhileRhiIsBusy_IsRefused_AndWithoutAFolder_SaysToChooseOne()
    {
        var (presenter, store, shell, _, _) = Presenter();
        await presenter.BackUpNowAsync();
        Assert.Equal("Choose a backup folder first.", presenter.StatusText);
        await presenter.SetAutoAsync(true);
        Assert.False(store.Load().Auto); // On needs a folder

        store.Update(s => s.Folder = Dir("b"));
        using (shell.Gate.TryBegin("update-all"))
        {
            await presenter.BackUpNowAsync();
            Assert.Equal(UiLocalizationService.Text("Backup.Busy"), presenter.StatusText);
        }
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "b")));
    }

    // Seen in the real app: a game's executable folder isn't always known (an unconfirmed target), but its settings files sit
    // beside what RHI installed. Mutant: a manifest that searches only the game's own folders leaves relimiter.ini out.
    [Fact]
    public void TheGamesSettingsFiles_AreFoundWhereRhiInstalledItsComponents()
    {
        var root = Dir("games/Thief");
        var bin = Dir("games/Thief/Binaries/Win64");
        File.WriteAllText(Path.Combine(bin, "relimiter.ini"), "[ReLimiter]");
        File.WriteAllText(Path.Combine(bin, "dxgi.dll"), "MZ");
        var game = new DetectedGame { Name = "Thief", InstallPath = root, Source = "Steam", SteamAppId = 239160 };
        var entry = new BackupLibraryGame(game, "steam:239160", [new BackupComponent { Id = "ReLimiter" }], [bin, "/elsewhere/outside"]);

        var (manifest, folders) = BackupPresenter.Manifest([entry], DateTime.UtcNow);

        Assert.Equal(["Binaries/Win64/relimiter.ini"], manifest.Games.Single().ConfigFiles);
        Assert.Equal(root, folders[0]);
    }

    // ── Restoring from Settings ─────────────────────────────────────────────────

    private string ABackup()
    {
        var game = Game("Lies of P", 1);
        var manifest = new BackupManifest
        {
            RhiVersion = "2.9.6.10", CreatedUtc = new DateTime(2026, 12, 1, 9, 30, 0, DateTimeKind.Utc),
            Games = [new BackupGame { Name = game.Name, Store = "Steam", Key = "steam:1", ConfigFolder = "games/0", Components = [new() { Id = "ReShade" }] }],
        };
        var zip = Path.Combine(_root, "chosen.rhibackup");
        BackupArchive.Write(zip, manifest, _folders, new Dictionary<int, string>());
        return zip;
    }

    [Fact]
    public async Task Restore_IsRefusedWhileAGameRuns_OrRhiIsBusy_AndNothingIsStaged()
    {
        var (presenter, _, shell, _, _) = Presenter();
        var zip = ABackup();
        presenter.PickBackupAsync = _ => Task.FromResult<string?>(zip);
        presenter.ConfirmRestoreAsync = (_, _) => Task.FromResult(true);
        shell.Running = true;

        Assert.False(await presenter.RestoreAsync());
        Assert.Equal(UiLocalizationService.Text("Backup.GameRunning"), presenter.StatusText);

        shell.Running = false;
        using (shell.Gate.TryBegin("install"))
        {
            Assert.False(await presenter.RestoreAsync());
            Assert.Equal(UiLocalizationService.Text("Backup.Busy"), presenter.StatusText);
        }
        // A game started while the question was open: asked again after it.
        presenter.ConfirmRestoreAsync = (_, _) => { shell.Running = true; return Task.FromResult(true); };
        Assert.False(await presenter.RestoreAsync());
        Assert.False(new RhiRestore(_folders).HasPending);
        Assert.False(presenter.Restarting);
    }

    /// <summary>Council r2 (Astra 10): a manifest with a null game, key, component list and the rest is "not an RHI backup".</summary>
    [Theory]
    [MemberData(nameof(DamagedManifest.Shapes), MemberType = typeof(DamagedManifest))]
    public async Task Restore_ADamagedManifest_IsNotARhiBackup(string shape)
    {
        var (presenter, _, _, _, _) = Presenter();
        var zip = ABackup();
        DamagedManifest.Apply(zip, shape);
        presenter.PickBackupAsync = _ => Task.FromResult<string?>(zip);
        presenter.ConfirmRestoreAsync = (_, _) => Task.FromResult(true);

        Assert.False(await presenter.RestoreAsync());

        Assert.Equal(UiLocalizationService.Text("Backup.NotABackup"), presenter.StatusText);
        Assert.False(new RhiRestore(_folders).HasPending);
    }

    [Fact]
    public async Task Restore_IsStaged_RhiKeepsTheGateAndRestarts_AndABadFileIsRefused()
    {
        var (presenter, _, shell, _, _) = Presenter();
        var bad = Path.Combine(_root, "photo.rhibackup");
        File.WriteAllText(bad, "not a zip");
        presenter.PickBackupAsync = _ => Task.FromResult<string?>(bad);
        Assert.False(await presenter.RestoreAsync());
        Assert.Equal(UiLocalizationService.Text("Backup.NotABackup"), presenter.StatusText);

        var zip = ABackup();
        string? question = null;
        presenter.PickBackupAsync = _ => Task.FromResult<string?>(zip);
        presenter.ConfirmRestoreAsync = (_, text) => { question = text; return Task.FromResult(true); };
        string? restartedFrom = null;
        presenter.Executable = () => "/opt/RHI.AppImage";
        presenter.RestartInto = exe => { restartedFrom = exe; return true; };

        Assert.True(await presenter.RestoreAsync());

        Assert.StartsWith("Made ", question, StringComparison.Ordinal);
        Assert.Contains("1 game with 1 install.", question, StringComparison.Ordinal);
        Assert.True(new RhiRestore(_folders).HasPending);
        Assert.Equal(Environment.ProcessId, new RhiRestore(_folders).PendingProcess);
        Assert.Equal("restore", shell.Gate.CurrentKind); // held until RHI closes for the restart
        Assert.True(presenter.Restarting);
        Assert.False(presenter.CanBackUp);
        Assert.Equal("/opt/RHI.AppImage", restartedFrom);
    }

    // Mutant: LaunchPausedReason without the restore's part starts the game here.
    [Fact]
    public async Task WhileRhiRestartsToRestore_NoGameStarts()
    {
        using var fx = await ViewModelFixture.StartAsync([Game("Wine Quest")]);
        var presenter = new BackupPresenter(fx.Vm, new BackupSettingsStore(Path.Combine(_folders.Config, "backup.json")), _folders);
        fx.Vm.Backup = presenter;
        presenter.Restarting = true;
        fx.Vm.SelectedGame = fx.Vm.AllLibraryGames.Single();

        var outcome = await fx.Vm.PlaySelectedAsync();

        Assert.Equal(MainWindowViewModel.PlayOutcomeKind.Refused, outcome.Kind);
        Assert.StartsWith(UiLocalizationService.Text("Backup.NoLaunchWhileRestoring"), outcome.Line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheShell_BacksUpTheLibrarysRecords_AsTheComponentsToInstallAgain()
    {
        var game = Game("Wine Quest");
        using var fx = await ViewModelFixture.StartAsync([game]);
        var detected = fx.Vm.AllLibraryGames.Single();
        foreach (var kind in new[] { ManagedComponentKind.ReLimiter, ManagedComponentKind.ReShade, ManagedComponentKind.Hsf })
            fx.Records.Upsert(new LinuxDeploymentRecord
            {
                GameKey = LinuxDeploymentRecordStore.GameKey(detected), GameName = detected.Name, Component = kind, BinaryDirectory = detected.BinaryDirectory!, Version = "6.4.1",
            });

        var entry = ((IBackupShell)fx.Vm).BackupLibrary().Single();

        Assert.Equal(["ReShade", "ReLimiter"], entry.Components.Select(c => c.Id)); // in install order; Extras (HSF) are not installed again
        Assert.Equal("6.4.1", entry.Components[0].Detail);
    }

    // S4: from the moment the confirmed restore takes the gate, while it is still staging, no game starts (Play and rhi-cli
    // launch), and a staging that fails gives the gate and launches back. Mutant: setting Restarting after the staging await.
    [Fact]
    public async Task S4_WhileTheRestoreIsBeingStaged_NoGameStarts_FromPlayOrRhiCli()
    {
        using var fx = await ViewModelFixture.StartAsync([Game("Wine Quest")]);
        var presenter = new BackupPresenter(fx.Vm, new BackupSettingsStore(Path.Combine(_folders.Config, "backup.json")), _folders);
        fx.Vm.Backup = presenter;
        fx.Vm.SelectedGame = fx.Vm.AllLibraryGames.Single();
        var zip = ABackup();
        presenter.PickBackupAsync = _ => Task.FromResult<string?>(zip);
        presenter.ConfirmRestoreAsync = (_, _) => Task.FromResult(true);
        presenter.RestartInto = _ => true;
        presenter.Executable = () => "/opt/RHI.AppImage";
        var staging = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        presenter.StagingForTesting = async () => { held.TrySetResult(); await staging.Task; };

        var restore = presenter.RestoreAsync();
        await held.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var play = await fx.Vm.PlaySelectedAsync();
        Assert.Equal(MainWindowViewModel.PlayOutcomeKind.Refused, play.Kind);
        var cli = await fx.Vm.RunControlRequestAsync(new RHI.CliProtocol.ControlRequest(RHI.CliProtocol.ControlPipe.ProtocolVersion, "launch", "Wine Quest", null, null, null, null), CancellationToken.None);
        Assert.False(cli.Ok);

        staging.SetResult();
        Assert.True(await restore);
        Assert.True(presenter.Restarting);
    }

    [Fact]
    public async Task S4_AStagingThatFails_GivesTheGateAndLaunchesBack()
    {
        var (presenter, _, shell, _, _) = Presenter();
        var zip = ABackup();
        presenter.PickBackupAsync = _ => Task.FromResult<string?>(zip);
        presenter.ConfirmRestoreAsync = (_, _) => Task.FromResult(true);
        presenter.StagingForTesting = () => throw new IOException("disk full");

        Assert.False(await presenter.RestoreAsync());

        Assert.False(presenter.Restarting);
        Assert.Null(shell.Gate.CurrentKind);
        Assert.Equal(UiLocalizationService.Text("Backup.StageFailed"), presenter.StatusText);
    }

    // C2: the review's install finds the game by its library key, not by the object it was built from (a refresh replaces it).
    [Fact]
    public async Task C2_TheReviewsInstall_FindsTheGameByItsKey_AfterTheLibraryReplacedIt()
    {
        using var fx = await ViewModelFixture.StartAsync([Game("Wine Quest")]);
        var live = fx.Vm.AllLibraryGames.Single();
        var stale = live.ShallowClone(); // what the review held before a refresh

        Assert.Same(live, fx.Vm.LibraryGameFor(stale));
        Assert.Null(fx.Vm.LibraryGameFor(new DetectedGame { Name = "Gone", InstallPath = "/nowhere", Source = "Manual" }));
    }

    // ── The review ─────────────────────────────────────────────────────────────

    private (RestoreReview Review, Shell Shell, RhiRestore Restore, DetectedGame Found) Review()
    {
        var found = Game("Lies of P", 1);
        var noFolder = Game("Moved Away", 2);
        var shell = new Shell();
        shell.Library.Add(Entry(found));
        shell.Library.Add(new BackupLibraryGame(new DetectedGame { Name = "Moved Away", Source = "Steam", SteamAppId = 2, InstallPath = "/nowhere/moved" }, "steam:2", []));
        shell.Installed.Add(("Lies of P", ManagedComponentKind.ReShade)); // already back
        var manifest = new BackupManifest
        {
            RhiVersion = "2.9.6.10", CreatedUtc = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc),
            Games =
            [
                new BackupGame { Name = "Not Here", Store = "Steam", Key = "steam:9", Components = [new() { Id = "RenoDX" }] },
                new BackupGame
                {
                    Name = "Lies of P", Store = "Steam", Key = "steam:1", ConfigFolder = "games/1", ConfigFiles = ["relimiter.ini"],
                    Components = [new() { Id = "OptiScaler" }, new() { Id = "ReShade", Detail = "6.4.1" }, new() { Id = "ReLimiter" }, new() { Id = "LumaFramework" }, new() { Id = "SomethingNewer" }],
                },
                new BackupGame { Name = "Moved Away", Store = "Steam", Key = "steam:2", Components = [new() { Id = "ReShade" }] },
            ],
        };
        var zip = Path.Combine(_root, "review.rhibackup");
        File.WriteAllText(Path.Combine(found.InstallPath, "relimiter.ini"), "[ReLimiter]\nFps=141");
        BackupArchive.Write(zip, manifest, _folders, new Dictionary<int, string> { [1] = found.InstallPath });
        var restore = new RhiRestore(_folders);
        Assert.True(restore.Apply(zip).Restored);
        return (RestoreReview.For(shell, restore)!, shell, restore, found);
    }

    [Fact]
    public void Review_ListsFoundGamesFirst_TicksWhatIsntInstalled_AndSaysWhyTheOthersCant()
    {
        var (review, _, _, found) = Review();

        Assert.Equal(["Lies of P", "Moved Away", "Not Here"], review.Rows.Select(r => r.Backup.Name));
        var lies = review.Rows[0];
        Assert.Equal(found.InstallPath, lies.Note);
        Assert.Equal(["ReShade (installed)", "Luma Framework", "ReLimiter", "OptiScaler", "1 config file"], lies.Choices.Select(c => c.Label));
        Assert.Equal([false, true, true, true, true], lies.Choices.Select(c => c.IsSelected)); // what is installed now is not ticked
        Assert.Equal("Was: 6.4.1", lies.Choices[0].Tip);
        Assert.Equal("Found, but its folder is missing. Refresh or set the folder, then restore it later.", review.Rows[1].Note);
        Assert.All(review.Rows[1].Choices, c => Assert.False(c.IsEnabled));
        Assert.Equal("Not found on this PC. Install the game, then Refresh, to restore it later.", review.Rows[2].Note);
    }

    // Mutant: dropping the install order (or the "came with an earlier one" check) changes the calls here.
    [Fact]
    public async Task Review_Restore_InstallsTheTickedOnes_InInstallOrder_ThenTheSettingsFiles_AndSaysWhatDidntGoIn()
    {
        var (review, shell, restore, found) = Review();
        review.Rows[0].Choices.Single(c => c.Kind == ManagedComponentKind.OptiScaler).IsSelected = false; // unticked
        shell.Refuse[("Lies of P", ManagedComponentKind.ReLimiter)] = "ReLimiter needs your answer: install it from the game's page.";
        File.Delete(Path.Combine(found.InstallPath, "relimiter.ini"));
        var lines = new List<string>();

        var outcome = await review.RunAsync(new SyncProgress(lines));

        Assert.Equal([("Lies of P", ManagedComponentKind.LumaFramework), ("Lies of P", ManagedComponentKind.ReLimiter)], shell.Installs);
        Assert.Equal(["Lies of P: Luma Framework"], outcome.Installed);
        Assert.Equal(["Lies of P: ReLimiter — ReLimiter needs your answer: install it from the game's page."], outcome.Failed);
        Assert.Equal(1, outcome.ConfigFiles);
        Assert.Equal("[ReLimiter]\nFps=141", File.ReadAllText(Path.Combine(found.InstallPath, "relimiter.ini")));
        Assert.StartsWith("Installed 1 component. Put back 1 config file.", outcome.Summary, StringComparison.Ordinal);
        Assert.Equal(["Restoring 1 of 1: Lies of P..."], lines);
        Assert.Null(restore.LoadPlan()); // the review doesn't come back
    }

    [Fact]
    public void Review_DontRestore_KeepsTheSettings_AndInstallsNothing()
    {
        var (review, shell, restore, _) = Review();
        Assert.Equal("Your settings stay restored; nothing was installed.", review.Decline());
        Assert.Empty(shell.Installs);
        Assert.Null(restore.LoadPlan());
    }

    private sealed class SyncProgress(List<string> lines) : IProgress<string>
    {
        public void Report(string value) => lines.Add(value);
    }

    // S5: the review lists a game folder from the backup that is here but that this PC's library doesn't have.
    [Fact]
    public void S5_TheReviewListsTheFoldersItCouldntVerify()
    {
        var other = Dir("games/Something Else");
        File.WriteAllText(Path.Combine(_folders.Data, "game-library.json"),
            System.Text.Json.JsonSerializer.Serialize(new { ManualGames = new object[] { new { Name = "Old Manual", InstallPath = other } } }));
        var zip = Path.Combine(_root, "s5.rhibackup");
        BackupArchive.Write(zip, new BackupManifest { RhiVersion = "2.9.6.10", CreatedUtc = DateTime.UtcNow }, _folders, new Dictionary<int, string>());
        File.WriteAllText(Path.Combine(_folders.Data, "game-library.json"), "{}");
        var restore = new RhiRestore(_folders);
        Assert.True(restore.Apply(zip).Restored);

        var review = RestoreReview.For(new Shell(), restore)!;

        Assert.Contains("Old Manual: " + other, review.UnverifiedNote, StringComparison.Ordinal);
        var content = RestoreReviewDialog.Content(review, hasGitHubToken: true, _ => { });
        Assert.Contains(content.GetLogicalDescendants().OfType<TextBlock>(), t => t.Name == "RestoreReviewUnverified" && t.Text!.Contains(other, StringComparison.Ordinal));
    }

    // ── S9: the recovery window ────────────────────────────────────────────────

    // A restore whose rollback couldn't finish: settings.json can't be written back while `failing` holds.
    private (RhiRestore Restore, Func<bool> Failing, Action Fix) Unfinished(bool unreadable = false)
    {
        File.WriteAllText(Path.Combine(_folders.Config, "settings.json"), """{"before":true}""");
        File.WriteAllText(Path.Combine(_folders.Data, "game_notes.json"), """{"before":true}""");
        var zip = Path.Combine(_root, "r.rhibackup");
        BackupArchive.Write(zip, new BackupManifest { RhiVersion = "2.9.6.10", CreatedUtc = DateTime.UtcNow }, _folders, new Dictionary<int, string>());
        File.WriteAllText(Path.Combine(_folders.Config, "settings.json"), """{"changed":true}""");
        File.WriteAllText(Path.Combine(_folders.Data, "game_notes.json"), """{"changed":true}""");
        var failing = true;
        var restore = new RhiRestore(_folders)
        {
            CommitStepForTesting = i => { if (i == 1) throw new IOException("disk full"); },
            RollbackStepForTesting = rel => { if (failing && rel == "settings.json") throw new IOException("read-only"); },
        };
        Assert.Equal(RestoreProblem.Failed, restore.Apply(zip).Problem);
        if (unreadable) File.WriteAllText(Path.Combine(_folders.State, RhiRestore.RecordName), "{ not json");
        return (restore, () => failing, () => failing = false);
    }

    [Fact]
    public async Task RecoveryWindow_NamesTheProblem_AndTryAgainSettlesOnceTheFolderIsWritable()
    {
        var (restore, _, fix) = Unfinished();
        var presenter = new RestoreRecoveryPresenter(restore);
        Assert.Contains("settings.json: could not be written", presenter.Text, StringComparison.Ordinal);
        Assert.Contains(UiLocalizationService.Text("Backup.RecoveryRestoreAgain"), presenter.Text, StringComparison.Ordinal);

        await presenter.TryAgainAsync();
        Assert.False(presenter.Settled);
        Assert.Equal(UiLocalizationService.Text("Backup.RecoveryStillFailing"), presenter.Status);
        fix();
        await presenter.TryAgainAsync();
        Assert.True(presenter.Settled);
        Assert.Equal("""{"changed":true}""", File.ReadAllText(Path.Combine(_folders.Config, "settings.json")));
        Assert.False(restore.HasUnfinished);
    }

    // Round 3: two choices only; the window says how to get the backup's state instead.
    [Fact]
    public void RecoveryWindow_OffersTryAgainAndKeep_AndNoFinish()
    {
        var (restore, _, _) = Unfinished();
        var content = RestoreRecoveryWindow.Content(new RestoreRecoveryPresenter(restore), () => { });
        var names = content.GetLogicalDescendants().OfType<Button>().Select(b => b.Name).ToList();
        Assert.Equal(["RecoveryTryAgain", "RecoveryKeep", "RecoveryClose"], names);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecoveryWindow_KeepThingsAsTheyAreNow_AsksOnce_ThenDropsTheRecord(bool unreadable)
    {
        var (restore, _, _) = Unfinished(unreadable);
        var presenter = new RestoreRecoveryPresenter(restore) { RunChoice = choice => Task.FromResult(choice()) };
        var content = RestoreRecoveryWindow.Content(presenter, () => { });
        if (unreadable) Assert.StartsWith(UiLocalizationService.Text("Backup.RecoveryUnreadable"), presenter.Text, StringComparison.Ordinal);
        var keep = content.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "RecoveryKeep");

        await presenter.KeepAsync();
        Assert.True(restore.HasUnfinished); // asked first
        Assert.Equal(UiLocalizationService.Text("Backup.RecoveryKeepYes"), keep.Content);
        await presenter.KeepAsync();

        Assert.False(restore.HasUnfinished);
        Assert.True(presenter.Settled);
        Assert.False(keep.IsEnabled);
        // Settled: only the "Done" line shows, not an intro asking what went wrong with nothing under it.
        var text = content.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Name == "RecoveryText");
        Assert.False(text.IsVisible);
        var status = content.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Name == "RecoveryStatus");
        Assert.Equal(UiLocalizationService.Text("Backup.RecoverySettled"), status.Text);
        Assert.NotEmpty(Directory.GetDirectories(Path.Combine(_folders.State, RhiRestore.KeepFolderName))); // the copies stay
    }

    // S15: a Keep whose record can't be removed says so and settles nothing.
    [Fact]
    public async Task RecoveryWindow_KeepThatCantRemoveTheRecord_SaysSo_AndSettlesNothing()
    {
        var (restore, _, _) = Unfinished();
        var presenter = new RestoreRecoveryPresenter(restore);
        RestoreStartupBarrier.Enter(_folders.State, TimeSpan.FromSeconds(1))!.Dispose();
        await presenter.KeepAsync();
        File.SetUnixFileMode(_folders.State, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try { await presenter.KeepAsync(); }
        finally { File.SetUnixFileMode(_folders.State, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }

        Assert.False(presenter.Settled);
        Assert.True(presenter.CanChoose);
        Assert.Equal(UiLocalizationService.Text("Backup.RecoveryKeepFailed"), presenter.Status);
        Assert.True(restore.HasUnfinished);
    }

    // S13: a window whose restore was settled (or changed) in another window shows that instead of acting.
    [Fact]
    public async Task RecoveryWindow_AfterAnotherWindowSettledIt_ShowsThat_AndActsOnNothing()
    {
        var (restore, _, fix) = Unfinished();
        var presenter = new RestoreRecoveryPresenter(restore);
        fix();
        var other = new RestoreRecoveryPresenter(new RhiRestore(_folders));
        await other.TryAgainAsync();
        Assert.True(other.Settled);
        File.WriteAllText(Path.Combine(_folders.Config, "settings.json"), """{"after":true}"""); // RHI used since

        await presenter.KeepAsync();
        await presenter.KeepAsync();

        Assert.True(presenter.Settled);
        Assert.Equal(UiLocalizationService.Text("Backup.RecoverySettledElsewhere"), presenter.Status);
        Assert.Equal("""{"after":true}""", File.ReadAllText(Path.Combine(_folders.Config, "settings.json")));
    }

    // ── Layout ─────────────────────────────────────────────────────────────────

    // No theme or font manager in the test host (text isn't measured, as in the repo's other layout tests): the structure that
    // keeps the review usable at any width — buttons that wrap, docked below a list that scrolls only down, every line wrapping.
    [Fact]
    public void ReviewDialog_ButtonsWrapBelowAScrollingList_TheBoxesWrap_AndEveryLineWraps()
    {
        var (review, _, _, _) = Review();
        RestoreReviewAnswer? answered = null;
        var content = Assert.IsType<DockPanel>(RestoreReviewDialog.Content(review, hasGitHubToken: false, a => answered = a));

        var buttons = content.Children.OfType<WrapPanel>().Single(p => p.Name == "RestoreReviewButtons");
        Assert.Equal(Dock.Bottom, DockPanel.GetDock(buttons)); // outside the scrolling part, so always on screen
        Assert.Equal(["RestoreReviewLater", "RestoreReviewDecline", "RestoreReviewRestore"], buttons.Children.OfType<Button>().Select(b => b.Name));
        var scroller = content.Children.OfType<ScrollViewer>().Single();
        Assert.Same(content.Children[^1], scroller);
        Assert.Equal(Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, scroller.HorizontalScrollBarVisibility);
        Assert.True(scroller.MaxHeight <= 420);
        var list = Assert.IsType<StackPanel>(scroller.Content);
        Assert.Equal("RestoreReviewList", list.Name);
        Assert.Equal(3, list.Children.Count);
        Assert.All(list.Children.OfType<StackPanel>(), row => Assert.Single(row.Children.OfType<WrapPanel>())); // the boxes wrap
        Assert.Equal(["ReShade (installed)", "Luma Framework", "ReLimiter", "OptiScaler", "1 config file"],
            list.Children.OfType<StackPanel>().First().GetLogicalDescendants().OfType<CheckBox>().Select(b => b.Content as string));
        Assert.All(content.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.FontWeight != Avalonia.Media.FontWeight.SemiBold),
            t => Assert.Equal(Avalonia.Media.TextWrapping.Wrap, t.TextWrapping));
        Assert.Contains(content.GetLogicalDescendants().OfType<TextBlock>(), t => t.Name == "RestoreReviewTokenTip");

        var box = list.Children.OfType<StackPanel>().First().GetLogicalDescendants().OfType<CheckBox>().Single(b => b.Content as string == "ReLimiter");
        box.IsChecked = false; // unticking a box unticks its choice
        Assert.False(review.Rows[0].Choices.Single(c => c.Kind == ManagedComponentKind.ReLimiter).IsSelected);
        buttons.Children.OfType<Button>().Last().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(RestoreReviewAnswer.Restore, answered);
        Assert.DoesNotContain(RestoreReviewDialog.Content(review, hasGitHubToken: true, _ => { }).GetLogicalDescendants().OfType<TextBlock>(),
            t => t.Name == "RestoreReviewTokenTip"); // with a token, no tip
    }

    [Fact]
    public async Task SettingsCard_SitsAfterGameLibrary_InTwoColumns_AndBackUpNowWaitsForAFolder()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        fx.Vm.Backup = new BackupPresenter(fx.Vm, new BackupSettingsStore(Path.Combine(_folders.Config, "backup.json")), _folders);
        var dialog = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null));
        var view = new RHI.Desktop.Views.Dialogs.SettingsDialogView { DataContext = dialog };
        var tools = view.GetLogicalDescendants().OfType<StackPanel>().Single(p => p.Tag as string == "Section:Tools");
        var titles = tools.Children.OfType<Border>().Where(b => b.Classes.Contains("settingsCard"))
            .Select(card => card.GetLogicalDescendants().OfType<TextBlock>().First(t => t.Classes.Contains("settingsCardTitle")).Text).ToList();
        Assert.Equal("Backup and restore", titles[titles.IndexOf("Game library") + 1]);
        Assert.Equal("Data location", titles[titles.IndexOf("Backup and restore") + 1]);

        var card = tools.Children.OfType<Border>().Single(b => b.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == "Backup and restore"));
        var columns = card.GetLogicalDescendants().OfType<SettingsColumns>().Single();
        Assert.Contains(columns.Left.GetLogicalDescendants().OfType<Button>(), b => b.Name == "BackupChooseFolder");
        Assert.Contains(columns.Right.GetLogicalDescendants().OfType<Button>(), b => b.Name == "BackupRestore");
        var now = columns.Right.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "BackupNow");
        Assert.False(now.IsEnabled); // no folder yet
        Assert.Equal("No backup folder chosen", card.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Name == "BackupFolder").Text);
        Assert.NotEmpty(view.Find("reformat")); // Find a setting reaches the card
    }
}
