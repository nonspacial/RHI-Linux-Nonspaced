using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Backup;
using RHI.Platform.Linux.Paths;

namespace RHI.Desktop.ViewModels;

/// <summary>
/// #335 round 3: the welcome's Restore from a backup, by the restore Settings › Tools & Maintenance › Backup and restore makes (#322,
/// <see cref="BackupPresenter.RestoreAsync"/>): the backup is checked and described as there, then staged (<see cref="RhiRestore.Stage"/>)
/// into the state folder of the place chosen on the welcome, under the restore's start-up barrier; RHI starts again, and that
/// start applies it before any store is opened and opens the review of the installs to restore. Nothing is written into RHI's
/// settings here: they come from the backup.
/// </summary>
public sealed class WelcomeBackupRestore : IBackupRestoreSource
{
    public IReadOnlyList<string> FilePatterns { get; } = ["*" + BackupArchive.Extension];

    /// <summary>Test seam: how long staging waits for another RHI's start-up restore step.</summary>
    internal TimeSpan BarrierWait { get; init; } = RestoreStartupBarrier.DefaultWait;

    public async Task<BackupDescription> DescribeAsync(string backupPath, CancellationToken cancellationToken)
    {
        try
        {
            var manifest = await Task.Run(() => BackupArchive.ReadManifest(backupPath), cancellationToken);
            return new(true, BackupPresenter.Describe(manifest));
        }
        catch (InvalidDataException ex)
        {
            return new(false, UiLocalizationService.Text(BackupArchive.ProblemOf(ex) == RestoreProblem.Newer ? "Backup.Newer" : "Backup.NotABackup"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("welcome", "the chosen backup could not be read", ex);
            return new(false, UiLocalizationService.Text("Backup.NotABackup"));
        }
    }

    public Task StageAsync(string backupPath, IReadOnlyList<string> folders, CancellationToken cancellationToken)
        => Task.Run(() =>
        {
            var into = new RhiFolders(folders[RhiDataLocation.ConfigIndex], folders[RhiDataLocation.DataIndex], folders[RhiDataLocation.StateIndex]);
            using var barrier = RestoreStartupBarrier.Enter(into.State, BarrierWait)
                ?? throw new IOException("another RHI held the restore's start-up barrier");
            new RhiRestore(into).Stage(backupPath, Environment.ProcessId);
        }, cancellationToken);
}
