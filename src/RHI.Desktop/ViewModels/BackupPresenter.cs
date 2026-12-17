using CommunityToolkit.Mvvm.ComponentModel;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Backup;
using RHI.Platform.Linux.Persistence;

namespace RHI.Desktop.ViewModels;

/// <summary>What the backup and the restore review need from the shell (the app: <see cref="MainWindowViewModel"/>).</summary>
internal interface IBackupShell
{
    /// <summary>The library for a backup: each game with something RHI installed (read on the UI thread).</summary>
    IReadOnlyList<BackupLibraryGame> BackupLibrary();
    /// <summary>RHI's operation gate (no install, update, scan or data move meanwhile); null when busy.</summary>
    OperationScope? BeginBackupOperation(string kind);
    /// <summary>A game in the library runs now (or is in safe mode).</summary>
    bool AnyGameRunning();
    /// <summary>Council r1: the same, asked from the UI thread (the processes looked at on the thread pool).</summary>
    Task<bool> AnyGameRunningAsync() => Task.FromResult(AnyGameRunning());
    /// <summary>
    /// Council r2 (Opus F1): what a restore brought that still waits for approval, per game (custom DLLs, Custom Addons, a
    /// custom OptiScaler build), worked out off the UI thread.
    /// </summary>
    Task<IReadOnlyList<WaitingApproval>> WaitingApprovalsAsync() => Task.FromResult<IReadOnlyList<WaitingApproval>>([]);
    /// <summary>Approves <paramref name="item"/>'s exact files for its game; false when that couldn't be saved.</summary>
    Task<bool> ApproveWaitingAsync(WaitingApproval item) => Task.FromResult(false);
}

/// <summary>Council r2 (Opus F1): files a restore brought for <paramref name="Game"/> that wait for approval (exact bytes).</summary>
public sealed record WaitingApproval(RHI.Core.Models.DetectedGame Game, string What, IReadOnlyList<RestoredCustomDlls.Held> Held)
{
    public string Label => $"{Game.DisplayName()}: {What}";
}

/// <summary>
/// #322 (upstream 2.9.5 <c>SettingsHandler.Backup</c>, <c>MainViewModel.Backup</c>): Settings › Tools &amp; Maintenance › Backup and
/// restore. The backup folder (choosing one turns automatic backups on and makes the first), Automatic backups (at most once a
/// day, only when something changed, the newest 5 kept), Back up now, Restore from a backup… and Open folder.
/// <para>A backup holds the gate while it reads (so no install changes what it copies) and is written beside its name, then
/// renamed. A restore is refused while a game runs or RHI is busy; it is staged, RHI keeps the gate and refuses launches,
/// and restarts: the next start applies it before reading any setting (<see cref="RhiRestore"/>).</para>
/// </summary>
public sealed partial class BackupPresenter : ObservableObject
{
    private static string T(string key) => UiLocalizationService.Text(key);
    private static string TF(string key, params object?[] args) => UiLocalizationService.Format(key, args);
    private static string L(string text) => Language.L(text);
    private static string L(string text, params object?[] args) => Language.L(text, args);

    /// <summary>How many automatic backups are kept (upstream's 5).</summary>
    public const int AutoBackupsKept = 5;

    private readonly IBackupShell _shell;
    private readonly BackupSettingsStore _store;
    private readonly RhiFolders _folders;
    private readonly Func<DateTime> _utcNow;
    private int _writing;

    internal BackupPresenter(IBackupShell shell, BackupSettingsStore? store = null, RhiFolders? folders = null, Func<DateTime>? utcNow = null)
    {
        _shell = shell;
        _store = store ?? new BackupSettingsStore();
        _folders = folders ?? RhiFolders.Current;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _statusText = "";
    }

    internal RhiFolders Folders => _folders;

    [ObservableProperty] private string _statusText;
    [ObservableProperty] private bool _statusIsError;
    [ObservableProperty] private bool _isBusy;

    /// <summary>
    /// Council r2 (Opus F1): what a restore brought that still waits for approval (after "Don't restore" or "Later", say),
    /// each with its own Approve. Empty until <see cref="LoadWaitingAsync"/>.
    /// </summary>
    public System.Collections.ObjectModel.ObservableCollection<WaitingApproval> Waiting { get; } = [];

    public bool HasWaiting => Waiting.Count > 0;

    private int _waitingLoad;

    /// <summary>Fills <see cref="Waiting"/> (the files are hashed off the UI thread); only the newest load is shown.</summary>
    public async Task LoadWaitingAsync()
    {
        var load = ++_waitingLoad;
        var items = await _shell.WaitingApprovalsAsync();
        if (load != _waitingLoad) return; // a newer one is on its way (an approval meanwhile)
        Waiting.Clear();
        foreach (var item in items) Waiting.Add(item);
        OnPropertyChanged(nameof(HasWaiting));
    }

    /// <summary>Approve: <paramref name="item"/>'s files go into its game (a custom DLL at once; the others at their next update or install).</summary>
    public async Task<bool> ApproveAsync(WaitingApproval item)
    {
        if (!await _shell.ApproveWaitingAsync(item))
        {
            Say(T("Backup.RestoredDllsNotSaved"), error: true);
            return false;
        }
        Say(TF("Backup.WaitingApproved", item.Label));
        await LoadWaitingAsync(); // what still waits now
        return true;
    }

    /// <summary>A restore is staged and RHI is restarting to apply it: games are not launched meanwhile.</summary>
    [ObservableProperty] private bool _restarting;

    public BackupSettings Saved => _store.Load();

    public string FolderText => Saved.Folder is { Length: > 0 } folder ? folder : L("No backup folder chosen");

    public bool HasFolder => Saved.Folder.Length > 0;

    public bool AutoBackups => Saved.Auto;

    public string LastBackupText => Saved.LastBackupUtc is { } last
        ? L("Last backup: {0:d MMMM yyyy, HH:mm}", last.ToLocalTime())
        : L("No backup made yet.");

    public bool CanBackUp => HasFolder && !IsBusy && !Restarting;

    public bool CanRestore => !IsBusy && !Restarting;

    // ── Hooks the view sets ─────────────────────────────────────────────────────

    /// <summary>Picks a folder (the current one, or null); null when cancelled.</summary>
    public Func<string?, Task<string?>>? PickFolderAsync { get; set; }

    /// <summary>Picks a .rhibackup file (starting in the backup folder, or null); null when cancelled.</summary>
    public Func<string?, Task<string?>>? PickBackupAsync { get; set; }

    /// <summary>The restore confirmation (upstream's text and Restore and restart / Cancel); true to go ahead.</summary>
    public Func<string, string, Task<bool>>? ConfirmRestoreAsync { get; set; }

    /// <summary>Reopens RHI from <paramref name="executable"/> and closes this one (App sets it); false when it couldn't start.</summary>
    public Func<string, bool>? RestartInto { get; set; }

    /// <summary>Test seam: the executable RHI restarts from (default: this installation's).</summary>
    internal Func<string?> Executable { get; set; } = () => RHI.Platform.Linux.Network.AppInstallation.Current.Executable;

    /// <summary>Test seam: awaited after the gate is taken, before the backup is staged.</summary>
    internal Func<Task>? StagingForTesting { get; set; }

    /// <summary>Raised after a backup was written (the card's "Last backup" line follows).</summary>
    public event Action? BackupWritten;

    /// <summary>Council r2 (blocker 5): an automatic backup wasn't made, and why (the window shows it as a notice).</summary>
    public event Action<string>? AutoBackupFailed;

    private void Refresh()
    {
        OnPropertyChanged(nameof(Saved));
        OnPropertyChanged(nameof(FolderText));
        OnPropertyChanged(nameof(HasFolder));
        OnPropertyChanged(nameof(AutoBackups));
        OnPropertyChanged(nameof(LastBackupText));
        OnPropertyChanged(nameof(CanBackUp));
        OnPropertyChanged(nameof(CanRestore));
    }

    partial void OnIsBusyChanged(bool value) => Refresh();
    partial void OnRestartingChanged(bool value) => Refresh();

    private void Say(string text, bool error = false)
    {
        StatusText = text;
        StatusIsError = error;
    }

    private string? Save(Action<BackupSettings> change)
    {
        try
        {
            _store.Update(change);
            Refresh();
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonStoreUnavailableException)
        {
            AppLog.Warn("backup", "the backup choices were not saved", ex);
            return T("Backup.ChoicesNotSaved");
        }
    }

    // ── The folder and automatic backups ────────────────────────────────────────

    /// <summary>Choose folder…: the first folder chosen turns automatic backups on and makes a backup (upstream's opt-in).</summary>
    public async Task ChooseFolderAsync()
    {
        if (PickFolderAsync is not { } pick) return;
        var current = Saved.Folder;
        var folder = await pick(current.Length > 0 ? current : null);
        if (string.IsNullOrWhiteSpace(folder)) return;
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var first = current.Length == 0;
        if (Save(s =>
            {
                s.Folder = folder;
                if (first) s.Auto = true;
            }) is { } refused)
        {
            Say(refused, error: true);
            return;
        }
        // Linux: a folder inside RHI's own data would go with it (a reinstall wipes both); upstream warns about the Windows drive.
        if (InsideRhiData(folder)) Say(T("Backup.FolderInsideRhi"));
        else Say(first ? L("Automatic backups are on.") : "");
        if (first) await BackUpNowAsync();
    }

    private bool InsideRhiData(string folder)
        => new[] { _folders.Config, _folders.Data, _folders.State, RHI.Platform.Linux.Paths.LinuxPaths.RhiCache }
            .Any(root => folder == root || folder.StartsWith(Path.TrimEndingDirectorySeparator(root) + "/", StringComparison.Ordinal));

    /// <summary>Automatic backups Off / On (On needs a folder).</summary>
    public async Task SetAutoAsync(bool on)
    {
        if (on && !HasFolder)
        {
            Say(L("Choose a backup folder first."), error: true);
            Refresh(); // the switch goes back to Off
            return;
        }
        if (Save(s => s.Auto = on) is { } refused)
        {
            Say(refused, error: true);
            return;
        }
        if (on) await MaybeAutoBackupAsync("turned on");
    }

    // ── Making a backup ─────────────────────────────────────────────────────────

    /// <summary>Back up now.</summary>
    public async Task BackUpNowAsync()
    {
        var (path, error) = await CreateBackupAsync(onlyIfChanged: false, auto: false);
        if (error is not null) Say(error, error: true);
        else if (path is not null) Say(L("Saved {0}.", Path.GetFileName(path)));
    }

    /// <summary>
    /// Writes a backup into the backup folder. The file, or null with the reason (null, null: nothing changed since the last one
    /// and <paramref name="onlyIfChanged"/> is set).
    /// </summary>
    internal async Task<(string? Path, string? Error)> CreateBackupAsync(bool onlyIfChanged, bool auto)
    {
        var settings = Saved;
        if (settings.Folder.Length == 0) return (null, L("Choose a backup folder first."));
        if (Interlocked.CompareExchange(ref _writing, 1, 0) != 0) return (null, L("A backup is already being made."));
        IsBusy = true;
        try
        {
            using var op = _shell.BeginBackupOperation("backup");
            if (op is null) return (null, T("Backup.Busy"));
            var games = _shell.BackupLibrary();
            var now = _utcNow();
            var folder = settings.Folder;
            var result = await Task.Run(() =>
            {
                var (manifest, installFolders) = Manifest(games, now);
                var hash = BackupArchive.Fingerprint(manifest, _folders, installFolders);
                if (onlyIfChanged && string.Equals(hash, settings.LastHash, StringComparison.Ordinal)) return (Path: (string?)null, Hash: hash);
                Directory.CreateDirectory(folder);
                var file = NewName(folder, now.ToLocalTime());
                BackupArchive.Write(file, manifest, _folders, installFolders);
                if (auto) Prune(folder);
                return (Path: (string?)file, Hash: hash);
            });
            if (result.Path is null)
            {
                AppLog.Current?.Write("backup", "automatic backup: nothing changed since the last one");
                return (null, null);
            }
            Save(s =>
            {
                s.LastBackupUtc = now;
                s.LastHash = result.Hash;
            });
            AppLog.Current?.Write("backup", $"wrote {result.Path} ({(auto ? "automatic" : "Back up now")})");
            BackupWritten?.Invoke();
            return (result.Path, null);
        }
        catch (BackupIncompleteException ex)
        {
            // Council r2 (blocker 5): nothing was published, the last backup's fingerprint stays and no older one is removed.
            AppLog.Warn("backup", "the backup was not written: it would not be complete", ex);
            return (null, ex.TooLarge ? TF("Backup.TooLarge", ex.Entry) : TF("Backup.NotComplete", ex.Entry));
        }
        catch (UnauthorizedAccessException ex)
        {
            AppLog.Warn("backup", "the backup folder is not writable", ex);
            return (null, L("RHI can't write to the backup folder. Choose another folder."));
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            AppLog.Warn("backup", "the backup was not written", ex);
            return (null, T("Backup.WriteFailed"));
        }
        finally
        {
            IsBusy = false;
            Interlocked.Exchange(ref _writing, 0);
        }
    }

    /// <summary>The manifest for <paramref name="games"/> and each one's folder (off the UI thread: finding settings files reads folders).</summary>
    internal static (BackupManifest Manifest, Dictionary<int, string> Folders) Manifest(IReadOnlyList<BackupLibraryGame> games, DateTime utcNow)
    {
        var manifest = new BackupManifest { RhiVersion = RHI.Core.RhiProductInfo.Version, CreatedUtc = utcNow };
        var folders = new Dictionary<int, string>();
        foreach (var entry in games)
        {
            var game = entry.Game;
            if (entry.Components.Count == 0 || string.IsNullOrWhiteSpace(game.InstallPath)) continue; // nothing of RHI's in it
            var index = manifest.Games.Count;
            manifest.Games.Add(new BackupGame
            {
                Name = game.Name, Store = game.Source ?? "", Key = entry.Key, SteamAppId = game.SteamAppId, HeroicAppName = game.HeroicAppName,
                InstallPath = game.InstallPath, Components = [.. entry.Components], ConfigFolder = $"games/{index}",
                ConfigFiles = BackupArchive.FindGameConfigFiles(game.InstallPath, [game.BinaryDirectory, .. entry.Folders ?? []]),
            });
            folders[index] = game.InstallPath;
        }
        return (manifest, folders);
    }

    private static string NewName(string folder, DateTime local)
    {
        var name = Path.Combine(folder, $"{BackupArchive.AutoPrefix}{local:yyyyMMdd-HHmm}{BackupArchive.Extension}");
        for (var i = 2; File.Exists(name); i++)
            name = Path.Combine(folder, $"{BackupArchive.AutoPrefix}{local:yyyyMMdd-HHmm}-{i}{BackupArchive.Extension}");
        return name;
    }

    /// <summary>Keeps the newest <see cref="AutoBackupsKept"/> automatic backups (RHI-backup-*.rhibackup) in the folder.</summary>
    internal static void Prune(string folder)
    {
        try
        {
            foreach (var old in new DirectoryInfo(folder).GetFiles(BackupArchive.AutoPrefix + "*" + BackupArchive.Extension)
                         .Where(f => f.LinkTarget is null).OrderByDescending(f => f.LastWriteTimeUtc).Skip(AutoBackupsKept))
            {
                old.Delete();
                AppLog.Current?.Write("backup", $"removed the old automatic backup {old.Name}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("backup", "old automatic backups were not removed", ex);
        }
    }

    /// <summary>Automatic backup: on, a folder chosen, the last one over a day ago, and something changed.</summary>
    public async Task MaybeAutoBackupAsync(string trigger)
    {
        var settings = Saved;
        if (!settings.Auto || settings.Folder.Length == 0 || Restarting) return;
        if (settings.LastBackupUtc is { } last && _utcNow() - last < TimeSpan.FromDays(1)) return;
        AppLog.Current?.Write("backup", $"automatic backup ({trigger})");
        var (_, error) = await CreateBackupAsync(onlyIfChanged: true, auto: true);
        if (error is null) return;
        AppLog.Warn("backup", "the automatic backup was not made: " + error);
        Say(error, error: true);
        AutoBackupFailed?.Invoke(error);
    }

    // ── Restoring ───────────────────────────────────────────────────────────────

    /// <summary>One line about a backup: when it was made and what is in it (upstream's).</summary>
    public static string Describe(BackupManifest manifest)
    {
        var installs = manifest.Games.Sum(g => g.Components.Count);
        return L("Made {0} by RHI {1}: {2} with {3}", manifest.CreatedUtc.ToLocalTime().ToString("d MMMM yyyy, HH:mm", UiLocalizationService.CultureFor(UiLocalizationService.CurrentLanguage)),
                   manifest.RhiVersion, Language.Plural(manifest.Games.Count, "1 game", "{0} games"), Language.Plural(installs, "1 install", "{0} installs")) + ".";
    }

    /// <summary>
    /// Restore from a backup…: pick the file, check it, refuse while a game runs or RHI is busy, confirm, stage it and restart.
    /// From the confirmation to the restart RHI keeps its gate and starts no game.
    /// </summary>
    public async Task<bool> RestoreAsync()
    {
        if (!CanRestore || PickBackupAsync is not { } pick) return false;
        var path = await pick(HasFolder ? Saved.Folder : null);
        if (string.IsNullOrWhiteSpace(path)) return false;
        BackupManifest manifest;
        try { manifest = await Task.Run(() => BackupArchive.ReadManifest(path)); }
        catch (InvalidDataException ex)
        {
            Say(BackupArchive.ProblemOf(ex) == RestoreProblem.Newer ? T("Backup.Newer") : T("Backup.NotABackup"), error: true);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("backup", "the chosen backup could not be read", ex);
            Say(T("Backup.NotABackup"), error: true);
            return false;
        }
        if (await RefusalAsync() is { } refused)
        {
            Say(refused, error: true);
            return false;
        }
        var text = Describe(manifest) + "\n\n" + T("Backup.ConfirmText");
        if (ConfirmRestoreAsync is { } confirm && !await confirm(L("Restore from a backup"), text)) return false;
        if (await RefusalAsync() is { } late) // asked again: a game may have started while the question was open
        {
            Say(late, error: true);
            return false;
        }
        var op = _shell.BeginBackupOperation("restore");
        if (op is null)
        {
            Say(T("Backup.Busy"), error: true);
            return false;
        }
        // S4: from here RHI keeps the gate and refuses launches until it closes (the next start applies the restore); a staging
        // that fails gives both back.
        Restarting = true;
        try
        {
            if (StagingForTesting is { } hold) await hold();
            await Task.Run(() => new RhiRestore(_folders).Stage(path, Environment.ProcessId));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Restarting = false;
            op.Dispose();
            AppLog.Warn("backup", "the restore was not staged", ex);
            Say(T("Backup.StageFailed"), error: true);
            return false;
        }
        if (RestartInto is not { } restart || Executable() is not { } executable || !restart(executable))
            Say(T("Backup.RestartManually"));
        return true;
    }

    private async Task<string?> RefusalAsync()
        => await _shell.AnyGameRunningAsync() ? T("Backup.GameRunning") : null;

    /// <summary>Start-up: what the restore staged by the last RHI came to (App passes it once the window exists).</summary>
    public string? StartupNotice(RestoreResult? result, bool keptForLater)
    {
        if (keptForLater) return T("Backup.RestoreOtherRhi");
        if (result is null) return null;
        return result.Problem switch
        {
            RestoreProblem.None => L("Backup restored. RHI is finding your games; the list of installs to restore opens when it's done."),
            RestoreProblem.DirectoryLink => TF("Backup.RestoreLink", UiLocalizationService.Present(result.Detail ?? "")),
            RestoreProblem.Newer => T("Backup.Newer"),
            RestoreProblem.NotABackup or RestoreProblem.Damaged => T("Backup.NotABackup"),
            _ => T("Backup.RestoreFailed"),
        };
    }
}
