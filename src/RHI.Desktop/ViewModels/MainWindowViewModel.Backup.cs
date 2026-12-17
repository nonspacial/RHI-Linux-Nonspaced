using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Backup;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.ViewModels;

// w15/platform-rest (#322): Settings › Tools & Maintenance › Backup and restore, and the restore review after the first scan.
public partial class MainWindowViewModel : IRestoreShell
{
    private BackupPresenter? _backup;

    /// <summary>#322: the Backup and restore card (a test sets one on its own folders).</summary>
    public BackupPresenter Backup
    {
        get => _backup ??= new BackupPresenter(this);
        internal set => _backup = value;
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

    IReadOnlyList<(DetectedGame Game, IReadOnlyList<string> Sources)> IRestoreShell.HeldRestoredDlls()
        => _managedComponents.CustomDlls is not { } service ? []
            : _library.AllGames.Where(g => service.GetRecord(g) is not null)
                .Select(g => (Game: g, Sources: service.HeldRestored(g))).Where(h => h.Sources.Count > 0).ToList();

    bool IRestoreShell.ApproveRestoredDlls(DetectedGame game, IReadOnlyList<string> sources)
        => _managedComponents.CustomDlls?.ApproveRestored(LibraryGameFor(game) ?? game, sources) ?? false;

    async Task IRestoreShell.RunCustomDllUpdatesAsync()
    {
        // The pass waits its turn: another operation holding the gate runs it once free (Sol r1 S8)
        await RunCustomDllUpdatePassAsync();
    }

    /// <summary>#322: the review for a restore waiting for one (after the first scan), or null.</summary>
    internal RestoreReview? PendingRestoreReview() => RestoreReview.For(this, new RhiRestore(Backup.Folders));
}
