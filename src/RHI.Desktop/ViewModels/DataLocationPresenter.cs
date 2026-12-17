using CommunityToolkit.Mvvm.ComponentModel;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Network;
using RHI.Platform.Linux.Paths;

namespace RHI.Desktop.ViewModels;

/// <summary>
/// #321 (upstream 2.9.6.6 <c>SettingsHandler.DataLocation</c>): Settings › Tools &amp; Maintenance › Data location. Shows where
/// RHI keeps its data (the user folders, or the Data folder beside RHI) and moves it either way: the confirmation says from
/// where, to where and how much, with "Delete the old folder after moving"; the copy runs with progress; then RHI restarts in
/// the new place. Refused while a game runs. .deb/.rpm installs keep their data in the user folders (their folder is root's).
/// </summary>
/// <summary>The confirmation's answer: go ahead, delete the old folders afterwards, and what to do with data at the destination.</summary>
public sealed record DataMoveChoice(bool Go, bool DeleteOld, DataMoveExisting Existing);

public sealed partial class DataLocationPresenter : ObservableObject
{
    private static string T(string key) => UiLocalizationService.Text(key);
    private static string TF(string key, params object?[] args) => UiLocalizationService.Format(key, args);

    private readonly Func<bool> _gameRunning;
    private readonly string? _appFolder;
    private readonly RhiDataMode _mode;
    private readonly AppInstallKind _kind;

    /// <param name="gameRunning">Whether a game in the library runs now.</param>
    /// <param name="appFolder">Test seam (default: the folder beside the AppImage or the .tar.gz folder).</param>
    /// <param name="mode">Test seam (default: where this RHI keeps its data now).</param>
    /// <param name="kind">Test seam (default: how this RHI was installed).</param>
    public DataLocationPresenter(Func<bool> gameRunning, string? appFolder = null, RhiDataMode? mode = null, AppInstallKind? kind = null)
    {
        _gameRunning = gameRunning;
        _kind = kind ?? AppInstallation.Current.Kind;
        _appFolder = _kind == AppInstallKind.Package ? null : appFolder ?? RhiDataLocation.AppFolder;
        _mode = mode ?? RhiDataLocation.Mode;
        _statusText = "";
    }

    public RhiDataMode Mode => _mode;

    [ObservableProperty] private string _statusText;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private double _progress;

    /// <summary>"User folders" or "Data folder beside RHI".</summary>
    public string ModeText => T(_mode == RhiDataMode.SelfContained ? "Data.ModePortable" : "Data.ModeUser");

    /// <summary>The four folders in use, one per line.</summary>
    public string PathsText => string.Join("\n", new[] { LinuxPaths.RhiConfig, LinuxPaths.RhiData, LinuxPaths.RhiCache, LinuxPaths.RhiState });

    /// <summary>The folder Open data folder opens.</summary>
    public string OpenFolder => _mode == RhiDataMode.SelfContained && RhiDataLocation.PortableRoot is { } root ? root : LinuxPaths.RhiData;

    public bool CanSwitch => _appFolder is not null && !IsBusy;

    /// <summary>Why there is no switch (a package install, a build from source run in place), or null.</summary>
    public string? CannotSwitchNote => _appFolder is not null ? null : T(_kind == AppInstallKind.Package ? "Data.PackageNote" : "Data.NoFolderNote");

    public string SwitchText => T(_mode == RhiDataMode.SelfContained ? "Data.SwitchToUser" : "Data.SwitchToPortable");

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanSwitch));

    /// <summary>
    /// The confirmation (the window sets it): go ahead or not, whether to delete the old folders afterwards, and (when the
    /// destination has data) whether to copy over it or use it as it is.
    /// </summary>
    public Func<DataMovePlan, Task<DataMoveChoice>>? ConfirmAsync { get; set; }

    /// <summary>Holds RHI's operation gate (no install, update or scan) from before the copy until the restart; null when busy.</summary>
    public Func<IDisposable?>? BeginOperation { get; set; }

    /// <summary>Writes what RHI keeps in memory to its files before they are copied (App: the GitHub API cache).</summary>
    public Action? FlushBeforeCopy { get; set; }

    /// <summary>This RHI's instance file (App: the deployment instance gate's); any other live RHI refuses the move.</summary>
    public string? OwnInstance { get; set; }

    /// <summary>A move runs now: games are not launched (Play and shortcut hand-offs say so).</summary>
    [ObservableProperty] private bool _isMoving;

    /// <summary>Shows a progress window while <paramref name="run"/> works (the window sets it).</summary>
    public Func<Func<Task<DataMoveResult>>, Task>? ShowProgressAsync { get; set; }

    /// <summary>Reopens RHI from <paramref name="executable"/> and closes this one (App sets it); false when it could not start.</summary>
    public Func<string, bool>? RestartInto { get; set; }

    /// <summary>Council r1: the check before the move, asked from the UI thread (the processes looked at on the thread pool).</summary>
    public Func<Task<bool>>? GameRunningAsync { get; init; }

    /// <summary>Test seam: what runs at each step of the move (RhiDataMover's steps).</summary>
    internal Action<string>? StepForTesting { get; set; }

    /// <summary>The move, start to end: refusals first, then the confirmation, the copy and the switch, then the restart.</summary>
    public async Task<DataMoveResult?> SwitchAsync()
    {
        if (_appFolder is null || IsBusy) return null;
        if (await (GameRunningAsync?.Invoke() ?? Task.Run(_gameRunning)))
        {
            StatusText = T("Data.GameRunning");
            return new DataMoveResult(DataMoveProblem.GameRunning);
        }
        var to = _mode == RhiDataMode.SelfContained ? RhiDataMode.UserFolders : RhiDataMode.SelfContained;
        var mover = new RhiDataMover(_appFolder, _gameRunning, OwnInstance);
        IsBusy = true;
        StatusText = T("Data.Scanning");
        DataMovePlan plan;
        try { plan = await Task.Run(() => mover.Plan(to)); }
        finally { IsBusy = false; }
        // S22: the space is asked for once the choice is known (Switch without copying needs none).
        if (!plan.TargetHasData && !plan.EnoughSpace(DataMoveExisting.CopyOver))
        {
            StatusText = TF("Data.NoSpace", Size(plan.Bytes), Size(plan.FreeBytes));
            return new DataMoveResult(DataMoveProblem.NotEnoughSpace);
        }
        var choice = ConfirmAsync is { } confirm ? await confirm(plan) : new DataMoveChoice(true, false, DataMoveExisting.CopyOver);
        if (!choice.Go)
        {
            StatusText = "";
            return null;
        }
        if (!plan.EnoughSpace(choice.Existing))
        {
            StatusText = TF("Data.NoSpace", Size(plan.Bytes + plan.TargetBytes), Size(plan.FreeBytes));
            return new DataMoveResult(DataMoveProblem.NotEnoughSpace);
        }
        // D5: nothing else changes RHI's files from here until the restart.
        var operation = BeginOperation?.Invoke();
        if (BeginOperation is not null && operation is null)
        {
            StatusText = T("Data.Busy");
            return null;
        }
        FlushBeforeCopy?.Invoke();

        DataMoveResult? result = null;
        async Task<DataMoveResult> Run()
        {
            IsBusy = true;
            IsMoving = true;
            Progress = 0;
            StatusText = T("Data.Copying");
            try
            {
                var progress = new Progress<(int Done, int Total, string File)>(step =>
                {
                    Progress = step.Total > 0 ? step.Done * 100.0 / step.Total : 0;
                    StatusText = TF("Data.CopyingOf", step.Done, step.Total);
                });
                result = await Task.Run(() => mover.Move(to, choice.DeleteOld, choice.Existing, progress, step: StepForTesting));
                StatusText = ResultText(result);
                return result;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("data-location", "The data move failed while switching", ex); // the raw text: the log only
                result = new DataMoveResult(DataMoveProblem.CopyFailed);
                StatusText = T("Data.SwitchFailed");
                return result;
            }
            finally { IsBusy = false; }
        }
        try
        {
            if (ShowProgressAsync is { } show) await show(Run);
            else await Run();
            result ??= new DataMoveResult(DataMoveProblem.CopyFailed);
            if (result.Moved && (RestartInto is not { } restart || AppInstallation.Current.Executable is not { } executable || !restart(executable)))
                StatusText = T("Data.SwitchedReopen");
        }
        finally
        {
            // Moved: RHI keeps the gate (and refuses launches) until it closes for the restart; otherwise both are released.
            if (result is not { Moved: true })
            {
                IsMoving = false;
                operation?.Dispose();
            }
        }
        return result;
    }

    public string ResultText(DataMoveResult result) => result.Problem switch
    {
        DataMoveProblem.None => T("Data.Switched"),
        DataMoveProblem.GameRunning => T("Data.GameRunning"),
        DataMoveProblem.NotWritable => TF("Data.NotWritable", UiLocalizationService.Present(result.Detail)),
        DataMoveProblem.NotEnoughSpace => T("Data.NoSpaceShort"),
        DataMoveProblem.AlreadyThere => T("Data.AlreadyThere"),
        DataMoveProblem.Unfinished => T("Data.Unfinished"),
        DataMoveProblem.OtherRhiRunning => T("Data.OtherRhi"),
        DataMoveProblem.DirectoryLink => TF("Data.DirectoryLink", UiLocalizationService.Present(result.Detail)),
        _ => TF("Data.Failed", UiLocalizationService.Present(result.Detail ?? T("Data.UnknownError")))
    };

    /// <summary>Bytes as upstream writes them (B, KB, MB, GB).</summary>
    public static string Size(long bytes)
    {
        if (bytes < 0) return "?";
        if (bytes < 1024) return $"{bytes} B";
        var kb = bytes / 1024.0;
        if (kb < 1024) return kb.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " KB";
        var mb = kb / 1024.0;
        if (mb < 1024) return mb.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " MB";
        return (mb / 1024.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " GB";
    }
}
