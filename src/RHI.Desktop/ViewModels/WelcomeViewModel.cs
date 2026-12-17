using CommunityToolkit.Mvvm.ComponentModel;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Network;
using RHI.Platform.Linux.Persistence;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.ViewModels;

/// <summary>What a backup holds, as the welcome's Restore card shows it after the file is picked.</summary>
public sealed record BackupDescription(bool CanRestore, string Text);

/// <summary>
/// #335: Restore from a backup on the first-run welcome (<see cref="WelcomeBackupRestore"/>: the backup and restore of #322, as
/// Settings › Tools & Maintenance › Backup and restore makes it). Without one, the welcome has no Restore card.
/// </summary>
public interface IBackupRestoreSource
{
    /// <summary>The file picker's patterns ("*.rhibackup").</summary>
    IReadOnlyList<string> FilePatterns { get; }
    /// <summary>Reads the backup's description (what it holds, from when); CanRestore false with the reason when it can't be used.</summary>
    Task<BackupDescription> DescribeAsync(string backupPath, CancellationToken cancellationToken);
    /// <summary>
    /// Stages the backup to be restored by the next start of RHI in <paramref name="folders"/> (config, data, cache, state): that
    /// start applies it (its settings included) and opens the review. Throws (IO, InvalidData) when it couldn't be staged.
    /// </summary>
    Task StageAsync(string backupPath, IReadOnlyList<string> folders, CancellationToken cancellationToken);
}

/// <summary>#335: where the welcome finds Restore from a backup (null: no Restore card).</summary>
public static class WelcomeRestore
{
    public static IBackupRestoreSource? Source { get; set; } = new WelcomeBackupRestore();
}

/// <summary>
/// What the welcome decided once Get started is pressed. RestartNeeded: RHI starts again, to use a Data folder beside it or to
/// apply the backup staged for its next start. Notice (round 4): for the main window's status line (another window finished first).
/// </summary>
public sealed record WelcomeOutcome(bool Done, bool RestartNeeded, string? Problem, string? Notice = null);

/// <summary>
/// #335 (upstream 2.9.5 / 2.9.6.4 / 2.9.6.6 SetupWindow): the first-run welcome on one page. The language (when RHI has more than
/// one), how RHI handles ReShade (Manage it for me / I'll manage it myself), where RHI keeps its data (the user folders or a Data
/// folder beside RHI, when RHI isn't a package), an optional GitHub token (checked, and saved when finishing into the folder
/// chosen), and Restore from a backup (<see cref="IBackupRestoreSource"/>). Get started writes the choices; new installs start in
/// the Tabs layout (upstream 2.9.6.6). UI thread only.
/// </summary>
public sealed partial class WelcomeViewModel : ObservableObject
{
    private readonly Func<string?, CancellationToken, Task<GitHubTokenStatus>> _checkToken;
    private readonly IBackupRestoreSource? _restore;
    private string? _checkedToken;
    private readonly IReadOnlyList<string>? _userFolders;

    /// <param name="appFolder">Where a Data folder beside RHI would go (null for a package: the choice isn't offered).</param>
    /// <param name="checkToken">Checks a token with GitHub without saving it.</param>
    /// <param name="runningMode">The folders this run uses (round 1 S3: the choice starts there; another one needs a restart).</param>
    public WelcomeViewModel(string? appFolder, Func<string?, CancellationToken, Task<GitHubTokenStatus>> checkToken, IBackupRestoreSource? restore,
        IReadOnlyList<LanguageChoice>? languages = null, RhiDataMode runningMode = RhiDataMode.UserFolders, IReadOnlyList<string>? userFolders = null)
    {
        _userFolders = userFolders; // test seam: where "User folders" is (default: the XDG folders' rhi-linux)
        // Round 4: the first-run lock's one fixed place (the test seam keeps a test's lock beside its user folders).
        FirstRunLockPath = userFolders is null ? FirstRunLock.DefaultPath : FirstRunLock.PathIn(userFolders[RhiDataLocation.ConfigIndex]);
        AppFolder = appFolder;
        RunningMode = appFolder is null ? RhiDataMode.UserFolders : runningMode;
        _useDataFolderBesideRhi = RunningMode == RhiDataMode.SelfContained;
        _checkToken = checkToken;
        _restore = restore;
        Languages = languages ?? LanguageChoices.Load();
        _selectedLanguage = LanguageChoices.ChoiceFor(Languages, "");
    }

    public string? AppFolder { get; }
    public RhiDataMode RunningMode { get; }

    /// <summary>Round 4 (S9): why the welcome shows again (a first run's restore that failed and was put back), at the top.</summary>
    public string? Notice { get; init; }

    /// <summary>The first-run lock (round 5: the user config folder's; the test seam's user folders have their own).</summary>
    internal string FirstRunLockPath { get; }

    /// <summary>
    /// Round 1 S1: a first run only when neither place RHI can keep its settings has a settings file (the user folders, and the Data
    /// folder beside RHI when RHI has a folder of its own). An unreadable file counts as there: it is an existing user's. Round 3:
    /// nor a restore staged there (the welcome's Restore from a backup): the start after the welcome restores it.
    /// </summary>
    public static bool IsFirstRun(string? appFolder) => IsFirstRun(FirstRunPaths(appFolder));

    public static bool IsFirstRun(IEnumerable<string> paths) => paths.All(path => !File.Exists(path));

    /// <summary>What a start that isn't a first run has, in each place: the settings file, and a restore staged for the next start.</summary>
    public static IEnumerable<string> FirstRunPaths(string? appFolder, IReadOnlyList<string>? userFolders = null)
    {
        var places = new List<IReadOnlyList<string>> { userFolders ?? RhiDataLocation.FoldersOf(RhiDataMode.UserFolders, null) };
        if (appFolder is not null) places.Add(RhiDataLocation.FoldersOf(RhiDataMode.SelfContained, appFolder));
        foreach (var folders in places)
        {
            yield return SettingsPath(folders);
            yield return Path.Combine(folders[RhiDataLocation.StateIndex], RHI.Platform.Linux.Backup.RhiRestore.PendingName);
        }
    }

    private static string SettingsPath(IReadOnlyList<string> folders) => Path.Combine(folders[RhiDataLocation.ConfigIndex], "settings.json");
    public IReadOnlyList<LanguageChoice> Languages { get; }

    /// <summary>The language picker shows when RHI has a language besides English (upstream).</summary>
    public bool ShowLanguage => Languages.Count > 1;

    [ObservableProperty] private LanguageChoice _selectedLanguage;
    /// <summary>The language picked here, or null while the picker wasn't touched (the setting stays "follow the system").</summary>
    public string? ChosenLanguage { get; private set; }

    partial void OnSelectedLanguageChanged(LanguageChoice value)
    {
        ChosenLanguage = value.Code;
        LanguageChanged?.Invoke(); // the view builds itself again in the new language, keeping what was entered
    }

    public event Action? LanguageChanged;

    /// <summary>True: Manage it for me (recommended); false: I'll manage it myself.</summary>
    [ObservableProperty] private bool _manageReShade = true;

    /// <summary>The data location card shows when RHI can keep a Data folder beside itself (an AppImage or the .tar.gz).</summary>
    public bool ShowDataLocation => AppFolder is not null;
    [ObservableProperty] private bool _useDataFolderBesideRhi;

    [ObservableProperty] private string _token = "";
    [ObservableProperty] private string _tokenStatus = "";
    [ObservableProperty] private bool _tokenVerified;
    [ObservableProperty] private bool _isBusy;

    partial void OnTokenChanged(string value)
    {
        _checkedToken = null;
        TokenVerified = false;
        TokenStatus = "";
    }

    /// <summary>The Restore card shows once the backup lane provides it.</summary>
    public bool ShowRestore => _restore is not null;
    public IReadOnlyList<string> BackupPatterns => _restore?.FilePatterns ?? [];
    [ObservableProperty] private string? _backupPath;
    [ObservableProperty] private string _backupStatus = "";

    /// <summary>A backup is chosen: the ReShade choice comes from it (upstream greys that card).</summary>
    public bool Restoring => BackupPath is not null;
    partial void OnBackupPathChanged(string? value)
    {
        OnPropertyChanged(nameof(Restoring));
        OnPropertyChanged(nameof(FinishText));
        OnPropertyChanged(nameof(FinishNote));
    }

    public string FinishText => Language.L(Restoring ? "Restore and get started" : "Get started");
    public string FinishNote => Language.L(Restoring
        ? "RHI restores your settings, then lists what to reinstall once your games are found."
        : "You can change all of this later in Settings.");

    /// <summary>Check and save: GitHub checks the token; it is saved when finishing (upstream). True when there is nothing to check or it was accepted.</summary>
    public async Task<bool> CheckTokenAsync(CancellationToken cancellationToken = default)
    {
        var token = Token.Trim();
        if (token.Length == 0 || token == _checkedToken) return true;
        IsBusy = true;
        try
        {
            TokenStatus = Language.L("Checking...");
            var status = await _checkToken(token, cancellationToken);
            // Round 1 S4: the box changed while GitHub answered (cleared, say): this answer is about a token no longer there.
            if (Token.Trim() != token)
            {
                TokenStatus = "";
                return Token.Trim().Length == 0;
            }
            if (status.Result != GitHubTokenCheck.Valid)
            {
                TokenStatus = Language.L("{0} Clear the box to carry on without one.", GitHubTokenPresenter.FailureText(status, saving: true));
                return false;
            }
            _checkedToken = token;
            TokenVerified = true;
            TokenStatus = Language.L("Verified. Will be saved when you finish.");
            return true;
        }
        finally { IsBusy = false; }
    }

    /// <summary>Choose a backup…: reads what it holds; a backup that can't be used is not kept.</summary>
    public async Task ChooseBackupAsync(string? path, CancellationToken cancellationToken = default)
    {
        if (_restore is null || string.IsNullOrWhiteSpace(path)) return;
        var description = await _restore.DescribeAsync(path, cancellationToken);
        BackupPath = description.CanRestore ? path : null;
        BackupStatus = description.CanRestore ? Path.GetFileName(path) + ". " + description.Text : description.Text;
    }

    public void ClearBackup()
    {
        BackupPath = null;
        BackupStatus = "";
    }

    /// <summary>
    /// Get started: a token typed but not checked yet is checked first; then the data location is committed and the choices are
    /// written into it, or (round 3) the backup is staged there for the next start, which restores it: no choice of the welcome is
    /// written then, the backup's settings are used. RestartNeeded: RHI must start again.
    /// </summary>
    public async Task<WelcomeOutcome> FinishAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy) return new(false, false, null);
        if (!await CheckTokenAsync(cancellationToken)) return new(false, false, TokenStatus);
        IsBusy = true;
        IDisposable? firstRun = null;
        try
        {
            // Round 4 (S1/S8): the whole finish under the one first-run lock, and a look again under it: another window (or a
            // --start) that finished first keeps its choices, and this one restarts into them instead of writing its own.
            firstRun = await Task.Run(() => FirstRunLock.Enter(FirstRunLockPath, FirstRunLock.DefaultWait), cancellationToken);
            if (firstRun is null) return new(false, false, UiLocalizationService.Text("Welcome.Busy"));
            if (!IsFirstRun(FirstRunPaths(AppFolder, _userFolders)))
            {
                var theirs = RhiDataLocation.ModeOnDisk(AppFolder);
                RHI.Core.Services.AppLog.Warn("welcome", $"Another RHI finished the first-run setup first ({theirs}): its choices are kept, nothing written");
                return new(true, theirs != RunningMode, null, UiLocalizationService.Text("Welcome.OtherFinished"));
            }
            var mode = UseDataFolderBesideRhi && AppFolder is not null ? RhiDataMode.SelfContained : RhiDataMode.UserFolders;
            IReadOnlyList<string> folders;
            try
            {
                folders = RhiDataLocation.CommitFirstRunChoice(mode, AppFolder);
                if (mode == RhiDataMode.UserFolders && _userFolders is not null) folders = _userFolders;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                RHI.Core.Services.AppLog.Warn("welcome", "Could not put portable.mode beside RHI", ex);
                return new(false, false, UiLocalizationService.Text("Welcome.NoWriteBesideRhi"));
            }
            bool ours, restoring = false;
            // Round 3: as Settings › Tools & Maintenance › Backup and restore, staged for the next start (under the restore's start-up barrier), which
            // restores it before any store opens and shows the review. Secrets are never in a backup: a checked token is kept.
            if (BackupPath is { } backup && _restore is not null)
            {
                await _restore.StageAsync(backup, folders, cancellationToken);
                ours = restoring = true;
            }
            else
            {
                // Round 2 S1: published only where no settings file is, in one step (a temp file linked in): settings already there,
                // or another RHI's whose welcome finished in the same moment, are kept as they are and loaded.
                var store = new LinuxSettingsStore(settingsPath: SettingsPath(folders), cacheRoot: folders[RhiDataLocation.CacheIndex], dataRoot: folders[RhiDataLocation.DataIndex]);
                if (!(ours = store.TryInitialize(Choices(new LinuxAppSettings()))))
                    RHI.Core.Services.AppLog.Warn("welcome", $"Settings already in {store.SettingsPath}: kept, nothing written over them");
            }
            // Round 1 S4: only a token GitHub accepted that is still the one in the box (a change to the box forgets the answer); and
            // only with the settings this welcome wrote (another RHI's settings come with that RHI's token, or none).
            var tokenPath = Path.Combine(folders[RhiDataLocation.ConfigIndex], "github_api.txt");
            if (_checkedToken is { } token && ours)
                new SecretFileStore(tokenPath, "github-token").Write(token);
            return new(true, restoring || mode != RunningMode, null); // round 1 S3: any change from the folders this run uses takes a restart
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonStoreUnavailableException or InvalidDataException)
        {
            RHI.Core.Services.AppLog.Warn("welcome", "The first-run choices could not be saved", ex);
            return new(false, false, UiLocalizationService.Text(BackupPath is null ? "Welcome.NotSaved" : "Welcome.NotRestored"));
        }
        finally
        {
            firstRun?.Dispose();
            IsBusy = false;
        }
    }

    /// <summary>The settings a new install starts with: the choices made here, in the Tabs layout.</summary>
    public LinuxAppSettings Choices(LinuxAppSettings settings)
    {
        settings.MainLayout = LinuxAppSettings.NewInstallLayout; // upstream 2.9.6.6: new installs start in Tabs
        if (ChosenLanguage is { } picked) settings.UiLanguage = picked;
        if (!ManageReShade)
        {
            // Upstream: GlobalSkipRsUpdates on, CacheAllShaders off, GlobalShadersOff on. The global shader list starts empty on
            // Linux (nothing ticked = Off), so the first two are what's left to set.
            settings.GlobalSkipReShadeUpdates = true;
            settings.CacheAllShaders = false;
        }
        return settings;
    }
}
