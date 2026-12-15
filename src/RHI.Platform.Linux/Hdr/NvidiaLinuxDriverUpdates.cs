using System.Globalization;
using System.Text.RegularExpressions;
using RHI.Core.Deployment;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;

namespace RHI.Platform.Linux.Hdr;

/// <summary>What the NVIDIA driver check found (upstream's <c>driver status</c> fields).</summary>
/// <param name="Applicable">An NVIDIA driver is loaded (<c>/proc/driver/nvidia/version</c>).</param>
/// <param name="Latest">NVIDIA's newest Linux driver, or null before a check or when it could not be read.</param>
public sealed record NvidiaDriverStatus(bool Applicable, string? Installed, string? Latest, DateTime? CheckedUtc)
{
    public bool UpdateAvailable => Applicable && Installed is not null && Latest is not null && NvidiaLinuxDriverUpdates.Compare(Latest, Installed) > 0;

    /// <summary>The driver's notes on NVIDIA's site (its README), or null.</summary>
    public string? DetailsUrl => Latest is null ? null : NvidiaLinuxDriverUpdates.NotesUrl(Latest);
}

/// <summary>
/// #374 (upstream 2.9.6.4 NVIDIA driver updates, Linux equivalent): on Linux the driver comes from the distribution's
/// packages, so RHI installs nothing. It reads the loaded driver's version and NVIDIA's newest Linux driver from
/// <c>latest.txt</c> on download.nvidia.com (anonymous, one line: <c>620.73.04 620.73.04/NVIDIA-Linux-x86_64-620.73.04.run</c>,
/// the file NVIDIA has kept there for its production branch for years), and says when NVIDIA has a newer one, with a link to
/// that driver's notes. The fetch is a seam: tests answer it.
/// </summary>
public sealed partial class NvidiaLinuxDriverUpdates
{
    public const string LatestUrl = "https://download.nvidia.com/XFree86/Linux-x86_64/latest.txt";

    [GeneratedRegex(@"^\d{2,4}(\.\d{1,3}){1,2}$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionShape();

    private readonly Func<CancellationToken, Task<string>> _fetchLatest;
    private readonly Func<string?> _installed;
    private readonly Func<DateTime> _now;
    private NvidiaDriverStatus? _last;

    public NvidiaLinuxDriverUpdates(HttpClient? http = null, Func<CancellationToken, Task<string>>? fetchLatest = null,
        Func<string?>? installed = null, Func<DateTime>? now = null)
    {
        _fetchLatest = fetchLatest ?? (token => TrustedDownload.GetStringAsync(http ?? throw new InvalidOperationException("No HTTP client."),
            LatestUrl, DownloadSources.NvidiaLinuxDriverVersion, cancellationToken: token));
        _installed = installed ?? NvidiaGpuProbe.ReadDriverVersion;
        _now = now ?? (() => DateTime.UtcNow);
    }

    /// <summary>The last check's answer, or the loaded driver alone before one.</summary>
    public NvidiaDriverStatus Status => _last ?? new NvidiaDriverStatus(_installed() is not null, _installed(), null, null);

    /// <summary>Asks NVIDIA for its newest Linux driver (nothing is asked without an NVIDIA driver loaded).</summary>
    public async Task<NvidiaDriverStatus> CheckAsync(CancellationToken cancellationToken = default)
    {
        var installed = _installed();
        if (installed is null) return _last = new NvidiaDriverStatus(false, null, null, _now());
        string? latest = null;
        try { latest = ParseLatest(await _fetchLatest(cancellationToken).ConfigureAwait(false)); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or TaskCanceledException
                                       or UntrustedDownloadException)
        {
            AppLog.Warn("nvidia-driver", "could not read NVIDIA's newest Linux driver version", ex);
        }
        _last = new NvidiaDriverStatus(true, installed, latest ?? _last?.Latest, _now());
        AppLog.Current?.Write("nvidia-driver", $"loaded {installed}, newest {latest ?? "unknown"}");
        return _last;
    }

    /// <summary>The version on <c>latest.txt</c>'s first line, or null when it isn't one.</summary>
    public static string? ParseLatest(string? text)
    {
        var first = (text ?? "").Split('\n', 2)[0].Trim().Split(' ', 2)[0].Trim();
        return VersionShape().IsMatch(first) ? first : null;
    }

    /// <summary>Compares two driver versions part by part (595.58.03 &lt; 620.73.04 &lt; 620.85.02).</summary>
    public static int Compare(string a, string b)
    {
        var x = a.Split('.');
        var y = b.Split('.');
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            var p = i < x.Length && int.TryParse(x[i], NumberStyles.None, CultureInfo.InvariantCulture, out var xi) ? xi : 0;
            var q = i < y.Length && int.TryParse(y[i], NumberStyles.None, CultureInfo.InvariantCulture, out var yi) ? yi : 0;
            if (p != q) return p.CompareTo(q);
        }
        return 0;
    }

    /// <summary>NVIDIA's README for that driver version (it has no stable release-notes link).</summary>
    public static string NotesUrl(string version)
        => VersionShape().IsMatch(version) ? $"https://download.nvidia.com/XFree86/Linux-x86_64/{version}/README/index.html"
            : throw new ArgumentException("Not a driver version.", nameof(version));
}
