using CommunityToolkit.Mvvm.ComponentModel;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Backup;

namespace RHI.Desktop.ViewModels;

/// <summary>
/// #322 S9: the window a start shows instead of RHI while a restore can't be put back on its own. It names the problem and
/// offers Try again and Keep things as they are now (asked once more; the record goes, the copies stay in before-restore).
/// Round 3: no "finish": the backup's state comes from restoring the backup file again, which checks it afresh. S13: each
/// choice runs under the start-up barrier (off the UI thread) and acts only on the record this window shows; one another
/// window changed or settled is shown again instead. Each choice is logged.
/// </summary>
public sealed partial class RestoreRecoveryPresenter : ObservableObject
{
    private static string T(string key) => UiLocalizationService.Text(key);

    private readonly RhiRestore _restore;

    public RestoreRecoveryPresenter(RhiRestore restore)
    {
        _restore = restore;
        _report = restore.InspectRecovery();
        _status = "";
    }

    [ObservableProperty] private RecoveryReport _report;
    [ObservableProperty] private string _status;
    /// <summary>Keep things as they are now was chosen once: the next choice confirms it.</summary>
    [ObservableProperty] private bool _confirmingKeep;
    /// <summary>The restore is settled: RHI can be opened again.</summary>
    [ObservableProperty] private bool _settled;
    /// <summary>A choice is running.</summary>
    [ObservableProperty] private bool _working;

    public string Text => (Report.Kind == RecoveryKind.RecordUnreadable ? T("Backup.RecoveryUnreadable") : T("Backup.RecoveryIntro"))
                          + "\n\n" + string.Join("\n", Report.Problems.Take(12)) + "\n\n" + T("Backup.RecoveryRestoreAgain");

    public bool CanChoose => !Settled && !Working;

    /// <summary>Runs a choice off the UI thread (tests with controls run it inline: no dispatcher in the test host).</summary>
    internal Func<Func<RecoveryOutcome>, Task<RecoveryOutcome>> RunChoice { get; set; } = Task.Run;

    partial void OnReportChanged(RecoveryReport value) => OnPropertyChanged(nameof(Text));

    partial void OnSettledChanged(bool value) => OnPropertyChanged(nameof(CanChoose));

    partial void OnWorkingChanged(bool value) => OnPropertyChanged(nameof(CanChoose));

    private async Task RunAsync(Func<string?, RecoveryOutcome> choice, string failed)
    {
        if (!CanChoose) return;
        Working = true;
        RecoveryOutcome outcome;
        try
        {
            var seen = Report.Version;
            outcome = await RunChoice(() => choice(seen));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            RHI.Core.Services.AppLog.Warn("backup", "recovery: the choice failed", ex);
            outcome = RecoveryOutcome.Failed;
        }
        finally { Working = false; }
        ConfirmingKeep = false;
        Report = _restore.InspectRecovery();
        switch (outcome)
        {
            case RecoveryOutcome.Settled:
                Settled = true;
                Status = T("Backup.RecoverySettled");
                break;
            case RecoveryOutcome.Changed when Report.Kind == RecoveryKind.None:
                Settled = true;
                Status = T("Backup.RecoverySettledElsewhere");
                break;
            case RecoveryOutcome.Changed:
                Status = T("Backup.RecoveryChanged");
                break;
            case RecoveryOutcome.Busy:
                Status = T("Backup.RecoveryBusy");
                break;
            default:
                Status = failed;
                break;
        }
    }

    public Task TryAgainAsync() => RunAsync(_restore.TryAgain, T("Backup.RecoveryStillFailing"));

    /// <summary>The first call asks to confirm; the second keeps things as they are now.</summary>
    public Task KeepAsync()
    {
        if (!CanChoose) return Task.CompletedTask;
        if (!ConfirmingKeep)
        {
            ConfirmingKeep = true;
            Status = T("Backup.RecoveryKeepConfirm");
            return Task.CompletedTask;
        }
        return RunAsync(_restore.KeepAsNow, T("Backup.RecoveryKeepFailed"));
    }
}
