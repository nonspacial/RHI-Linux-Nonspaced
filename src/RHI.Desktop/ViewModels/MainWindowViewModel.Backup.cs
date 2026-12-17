using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Backup;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.ViewModels;

// w15/platform-rest (#322): Settings › Tools & Maintenance › Backup and restore, and the restore review after the first scan.
public partial class MainWindowViewModel : IRestoreShell
{
    private BackupPresenter? _backup;

    /// <summary>#322: the Backup and restore card (a test sets one on its own folders).</summary>
    public BackupPresenter Backup
    {
        get => _backup ??= Watched(new BackupPresenter(this));
        internal set => _backup = value;
    }

    // Council r2 (blocker 5): an automatic backup that wasn't made says so in the window, not only in the log.
    private BackupPresenter Watched(BackupPresenter presenter)
    {
        presenter.AutoBackupFailed += error => StatusText = _statusNotice.Raise(error);
        return presenter;
    }

    /// <summary>#322: a restore is staged and RHI restarts to apply it: no game starts meanwhile (Play, shortcuts, safe mode).</summary>
    internal bool RestoreRestarting => _backup is { Restarting: true };

    /// <summary>The refusal while RHI's data moves or a restore restarts RHI; null when games may start.</summary>
    internal string? LaunchPausedReason => _dataLocation is { IsMoving: true } ? T("Data.NoLaunchWhileMoving")
        : RestoreRestarting ? T("Backup.NoLaunchWhileRestoring")
        : null;

    IReadOnlyList<BackupLibraryGame> IBackupShell.BackupLibrary()
        => _library.AllGames.Select(game =>
            {
                var records = _deploymentRecords.FindAll(game);
                return new BackupLibraryGame(game, LinuxGameLibraryStore.GameKey(game),
                    records.Where(r => BackupComponents.IsRestorable(r.Component))
                        .GroupBy(r => r.Component).Select(g => g.First())
                        .OrderBy(r => BackupComponents.OrderOf(r.Component))
                        .Select(r => new BackupComponent { Id = r.Component.ToString(), Detail = string.IsNullOrWhiteSpace(r.Version) ? null : r.Version })
                        .ToList(),
                    records.Select(r => r.BinaryDirectory).Where(d => !string.IsNullOrWhiteSpace(d)).Distinct(StringComparer.Ordinal).ToList());
            })
            .ToList();

    OperationScope? IBackupShell.BeginBackupOperation(string kind) => _operations.TryBegin(kind, cancellable: false);

    bool IBackupShell.AnyGameRunning() => AnyGameRunning();

    Task<bool> IBackupShell.AnyGameRunningAsync() => AnyGameRunningAsync();

    IReadOnlyList<DetectedGame> IRestoreShell.LibraryGames => _library.AllGames;

    bool IRestoreShell.IsInstalled(DetectedGame game, ManagedComponentKind kind) => _deploymentRecords.Find(LibraryGameFor(game) ?? game, kind) is not null;

    /// <summary>C2: the library's game now with <paramref name="game"/>'s library key (a refresh replaces the objects), or null.</summary>
    internal DetectedGame? LibraryGameFor(DetectedGame game)
    {
        var key = LinuxGameLibraryStore.GameKey(game);
        return _library.AllGames.FirstOrDefault(g => string.Equals(LinuxGameLibraryStore.GameKey(g), key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The review's install: the row's own install (rhi-cli's path: its checks, then the install). A question it would ask is
    /// declined and given back as the reason (a restore never accepts a warning for the user). Waits its turn at the gate.
    /// </summary>
    async Task<string?> IRestoreShell.RestoreInstallAsync(DetectedGame reviewed, ManagedComponentKind kind, CancellationToken cancellationToken)
    {
        if (LibraryGameFor(reviewed) is not { } game) return T("Backup.InstallFailed"); // gone from the library since the review
        OperationScope? op;
        while ((op = _operations.TryBegin("restore-install", cancellable: true, linkedToken: cancellationToken)) is null)
            await _operations.WhenIdleAsync(cancellationToken);
        using (op)
        {
            try
            {
                var analysis = await _session.AnalyzeDetachedAsync(game, op.Token);
                var (error, _, _) = await ControlApplyAsync(game, analysis, kind, install: true, force: false, reinstall: false, op.Token);
                if (error is not null)
                    return error.Error is { } failure ? UiLocalizationService.Present(failure.Message).Trim() : T("Backup.InstallFailed");
                return _deploymentRecords.Find(game, kind) is not null ? null : T("Backup.InstallFailed");
            }
            finally
            {
                _session.Invalidate(game);
                if (SelectedGame is { } selected && LinuxGameLibraryStore.GameKey(selected) == LinuxGameLibraryStore.GameKey(game)) await ReprobeGameAsync(selected);
                Diagnostics.UiExceptionGuard.Forget(RefreshLibraryFactsAsync(), "RefreshLibraryFactsAsync");
            }
        }
    }

    // Council r2 (Opus F1): the window's own confirmation; an rhi-cli request (its own answers) never approves for the user.
    async Task<bool> IPanelHost.ConfirmRestoredProgramsAsync(DetectedGame game, IReadOnlyList<RestoredCustomDlls.Held> held)
    {
        if (held.Count == 0) return true;
        if (RHI.Desktop.Cli.ControlPromptScope.Current is not null || _confirmAsync is not { } confirm) return false;
        var names = string.Join(", ", held.Select(h => h.Name).Distinct(StringComparer.Ordinal));
        // Council r3 (A4): the custom DLL picker's own words (the custom DLL folder, not Custom Addons)
        var dlls = held.All(h => h.Source.StartsWith(RestoredCustomDlls.DllSource(""), StringComparison.Ordinal));
        return await confirm(T(dlls ? "Backup.RestoredDllPickTitle" : "Backup.RestoredPickTitle"),
            TF(dlls ? "Backup.RestoredDllPickText" : "Backup.RestoredPickText", names, game.DisplayName()),
            T("Backup.RestoredPickAccept"));
    }

    // Council r2 (Opus F2): off the UI thread, for the review's copy of the library (records only, never the live list).
    bool IRestoreShell.HasRecord(DetectedGame game, ManagedComponentKind kind) => _deploymentRecords.Find(game, kind) is not null;

    // Council r2 (blocker 1): custom DLLs and Custom Addons alike, per game; (Opus F2) one pass, off the UI thread.
    IReadOnlyList<(DetectedGame Game, IReadOnlyList<RestoredCustomDlls.Held> Held)> IRestoreShell.HeldRestoredDlls(IReadOnlyList<DetectedGame> games)
        => _managedComponents.HeldRestoredPrograms(games, RestoredCustomDlls.ForFolders(Backup.Folders));

    bool IRestoreShell.ApproveRestoredDlls(DetectedGame game, IReadOnlyList<RestoredCustomDlls.Held> held)
    {
        var target = LibraryGameFor(game) ?? game;
        var dlls = held.Where(h => h.Source.StartsWith("DLLs/", StringComparison.Ordinal)).ToList();
        var builds = held.Where(h => RestoredCustomDlls.IsOptiScalerSource(h.Source)).ToList();
        var addons = held.Except(dlls).Except(builds).ToList();
        return (dlls.Count == 0 || (_managedComponents.CustomDlls?.ApproveRestored(target, dlls) ?? false))
               && (addons.Count == 0 || _managedComponents.ApproveRestoredAddons(target, addons))
               && (builds.Count == 0 || RestoredCustomDlls.ForFolders(Backup.Folders).Approve(LinuxDeploymentRecordStore.GameKey(target), builds));
    }

    // Council r2 (Opus F1): Settings › Tools & Maintenance › Backup and restore's list: the library copied here, the files hashed off the UI thread
    // in one pass (each file once, nothing when nothing is held).
    async Task<IReadOnlyList<WaitingApproval>> IBackupShell.WaitingApprovalsAsync()
    {
        var games = _library.AllGames.ToList();
        var folders = Backup.Folders;
        return await Task.Run(() =>
        {
            var pass = RestoredCustomDlls.ForFolders(folders).BeginPass();
            if (pass.NothingHeld) return (IReadOnlyList<WaitingApproval>)[];
            var items = _managedComponents.HeldRestoredPrograms(games, pass)
                .Select(h => new WaitingApproval(h.Game, string.Join(", ", h.Held.Select(x => x.Name).Distinct(StringComparer.Ordinal)), h.Held)).ToList();
            foreach (var game in games)
            {
                if (RHI.Platform.Linux.Deployment.OptiScalerCustomBuilds.Get(ControlOptiScalerVariant(game)) is not { } build) continue;
                if (pass.HeldBuild(LinuxDeploymentRecordStore.GameKey(game), build.Slug, build.Directory) is { Count: > 0 } held)
                    items.Add(new WaitingApproval(game, build.Label, held));
            }
            return items;
        });
    }

    async Task<bool> IBackupShell.ApproveWaitingAsync(WaitingApproval item)
    {
        if (!((IRestoreShell)this).ApproveRestoredDlls(item.Game, item.Held)) return false;
        AppLog.Current?.Write("backup", $"Settings: {item.Held.Count} restored file(s) approved for one game");
        if (item.Held.Any(h => h.Source.StartsWith("DLLs/", StringComparison.Ordinal))) await RunCustomDllUpdatePassAsync();
        return true;
    }

    // Council r2 (Opus 3, Astra 3): the build the review's own install would take (the row's resolution), when it is held.
    (string Label, IReadOnlyList<RestoredCustomDlls.Held> Held)? IRestoreShell.HeldOptiScalerBuild(DetectedGame game)
        => OptiScalerPackageProvider.HeldRestoredBuild(ControlOptiScalerVariant(game), LinuxDeploymentRecordStore.GameKey(game),
            RestoredCustomDlls.ForFolders(Backup.Folders));

    // Council r2 (blocker 2): the approved commands, exactly as the review showed them, then a library refresh so Play uses them.
    async Task<bool> IRestoreShell.ApplyRestoredLaunchCommandsAsync(IReadOnlyList<RestoredLaunchCommand> commands)
    {
        var state = WorkingLibraryCopy();
        RestorePaths.ApplyLaunchCommands(state, commands);
        if (TryPersist(() => _libraryStore.Save(state), "Ui.WhatGameLibrary", sessionOnly: false) is not null) return false;
        _libraryState = state;
        AppLog.Current?.Write("backup", $"restore review: {commands.Count} launch command(s) from the backup approved");
        await RefreshWhenIdleAsync(NoDetectors);
        return true;
    }

    async Task IRestoreShell.RunCustomDllUpdatesAsync()
    {
        // The pass waits its turn: another operation holding the gate runs it once free (Sol r1 S8)
        await RunCustomDllUpdatePassAsync();
    }

    /// <summary>#322: the review for a restore waiting for one (after the first scan), or null.</summary>
    internal Task<RestoreReview?> PendingRestoreReviewAsync() => RestoreReview.ForAsync(this, new RhiRestore(Backup.Folders));
}
