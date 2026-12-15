using System.Globalization;
using RHI.Core.Deployment;
using RHI.Desktop.Localization;

namespace RHI.Desktop.ViewModels;

/// <summary>
/// #324 (upstream 2.9.6.3 <c>MainViewModel.OnUpdateCheckDownloadProgress</c>): what a slow update check waits for, for the
/// status bar: "Checking for updates: downloading renodx-ue-extended.addon64 (12 of 65 MB)", "... and 2 more" while others
/// run beside it, and the plain "Checking for updates..." when nothing is downloading. Thread-safe; <see cref="Report"/>
/// returns the text to show after each report.
/// </summary>
public sealed class UpdateCheckProgress
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (long Received, long? Total)> _downloads = new(StringComparer.OrdinalIgnoreCase);
    private string? _shown;

    /// <summary>The text with nothing downloading.</summary>
    public static string IdleText => UiLocalizationService.Text("Sb.ActCheckingUpdates");

    /// <summary>Notes one download report and returns the status bar text now.</summary>
    public string Report(DownloadProgressReport report)
    {
        lock (_gate)
        {
            if (report.Finished) _downloads.Remove(report.File);
            else
            {
                _downloads[report.File] = (report.Received, report.Total);
                _shown = report.File;
            }
            if (_shown is null || !_downloads.ContainsKey(_shown)) _shown = _downloads.Keys.FirstOrDefault();
            if (_shown is null) return IdleText;
            var (received, total) = _downloads[_shown];
            var size = total is > 0
                ? UiLocalizationService.Format("Upd.SizeOf", Mb(received), Mb(total.Value))
                : Mb(received) + " MB"; // the unit alone is the same in every language
            var others = _downloads.Count - 1;
            return others > 0
                ? UiLocalizationService.Format("Upd.CheckingDownloadingMore", _shown, size, others)
                : UiLocalizationService.Format("Upd.CheckingDownloading", _shown, size);
        }
    }

    /// <summary>Megabytes as upstream writes them: one decimal under 10 MB, whole above.</summary>
    internal static string Mb(long bytes)
        => (bytes / 1048576.0).ToString(bytes < 10 * 1048576L ? "0.0" : "0", CultureInfo.InvariantCulture);
}
