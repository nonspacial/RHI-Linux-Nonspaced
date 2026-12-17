using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Views;

/// <summary>
/// #322 (upstream 2.9.5 <c>MainWindow.Restore.AfterScanAsync</c>): once the first scan has found every game, the restore review
/// when a restore is waiting for one, else the automatic backup.
/// </summary>
public sealed partial class MainWindow
{
    private int _afterFirstScan;

    internal async Task AfterFirstScanAsync(Task initialization, Func<bool> hasGitHubToken)
    {
        if (Interlocked.Exchange(ref _afterFirstScan, 1) == 1) return;
        try { await initialization; }
        catch (Exception ex) when (ex is not OperationCanceledException) { RHI.Core.Services.AppLog.Warn("backup", "start-up failed; no restore review", ex); return; }
        await Task.Delay(1500); // let the list settle (selection, detail panel) before a window opens over it
        if (DataContext is not MainWindowViewModel vm) return;
        if (await vm.PendingRestoreReviewAsync() is not { } review)
        {
            await vm.Backup.MaybeAutoBackupAsync("startup");
            return;
        }
        switch (await RestoreReviewDialog.ShowAsync(this, review, hasGitHubToken()))
        {
            case RestoreReviewAnswer.DontRestore:
                vm.StatusText = review.Decline();
                return;
            case RestoreReviewAnswer.Later:
                vm.StatusText = RestoreReview.Postpone();
                return;
        }
        var outcome = await review.RunAsync(new Progress<string>(line => vm.StatusText = line));
        vm.StatusText = Language.L("Restore finished.");
        await RestoreReviewDialog.ShowSummaryAsync(this, outcome.Summary);
    }
}
