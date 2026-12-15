using System.Text.Json;
using System.Text.RegularExpressions;
using RHI.Core;
using RHI.Core.Deployment;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;

namespace RHI.Platform.Linux.Network;

/// <summary>What an app update check found (no wording: the UI words it).</summary>
public enum AppUpdateCheckResult
{
    /// <summary>The newest published release is not newer than this build.</summary>
    UpToDate,

    /// <summary>A newer release is published; see <see cref="AppUpdateCheck.Latest"/>.</summary>
    UpdateAvailable,

    /// <summary>The project publishes no release this build can compare with (or its repository is not found).</summary>
    NoReleases,

    /// <summary>GitHub could not be asked (offline, refused, unreadable answer).</summary>
    CouldNotCheck,

    /// <summary>#266: GitHub's hourly request limit is reached; nothing current could be read (never "up to date").</summary>
    RateLimited
}

/// <summary>A published release: its version text, the repository, its release page on github.com and (#323) its files.</summary>
public sealed record AppRelease(string Version, string Repository, string PageUrl, bool IsPrerelease, IReadOnlyList<AppReleaseAsset>? Assets = null)
{
    /// <summary>The release's files (empty when GitHub listed none).</summary>
    public IReadOnlyList<AppReleaseAsset> Files => Assets ?? [];
}

/// <summary>#323: one file of a release: its name, its github.com download link and the SHA-256 GitHub publishes for it (<c>digest</c>).</summary>
public sealed record AppReleaseAsset(string Name, string Url, string? Sha256);

/// <summary>The outcome of a check, with the running version and the newest release found (when any).</summary>
public sealed record AppUpdateCheck(AppUpdateCheckResult Result, string CurrentVersion, AppRelease? Latest = null);

/// <summary>
/// RHI-Linux's own update check (#100; upstream <c>UpdateService</c>, which checks RankFTW/RHI's releases and offers its
/// installer). Owner decision: only this project's releases (<see cref="Repository"/>) are checked and the user is only
/// told — nothing is downloaded, swapped or installed; the owner installs builds himself. No other repository is ever
/// asked (owner decision 2026-10-27: the project publishes its own releases; the port it started from is credited, not
/// followed). Release lists are read under <see cref="DownloadSources.GitHubApi"/> (so the session's ETag cache and the
/// GitHub token apply); drafts are skipped and pre-releases count only while the running build is itself a pre-release
/// (upstream offers betas only to beta opt-ins; builds before 2.8.7 were betas, 2.8.7 and later releases carry no label).
/// </summary>
public sealed class AppUpdateCheckService
{
    public const string Repository = "nonspacial/RHI-Linux-Nonspaced";

    private readonly HttpClient _http;
    private readonly string _currentVersion;
    private readonly string _repository;

    /// <param name="currentVersion">Test seam (default: <see cref="RhiProductInfo.Version"/>).</param>
    /// <param name="repository">Test seam (default: <see cref="Repository"/>).</param>
    public AppUpdateCheckService(HttpClient http, string? currentVersion = null, string? repository = null)
    {
        _http = http;
        _currentVersion = currentVersion ?? RhiProductInfo.Version;
        _repository = repository ?? Repository;
    }

    public string CurrentVersion => _currentVersion;

    public static string ReleasesUrl(string repository) => $"https://api.github.com/repos/{repository}/releases?per_page=20";

    /// <summary>The check with betas off (full releases only).</summary>
    public Task<AppUpdateCheck> CheckAsync(CancellationToken cancellationToken = default) => CheckAsync(betaOptIn: false, cancellationToken: cancellationToken);

    /// <summary>
    /// #323 (upstream 2.9.5 <c>VersionResolver</c>): the newest release, betas (this project's GitHub pre-releases) included only
    /// when <paramref name="betaOptIn"/> is on, offered only when it is newer than this build. So a beta user moves to the
    /// release of the same version, and turning betas off never downgrades: a beta stays until a newer release.
    /// <paramref name="usable"/> (an installation that updates itself): the newest release it can install is preferred, so a
    /// beta published without a .tar.gz never hides a newer full release that has one; with none usable, the newest is told.
    /// </summary>
    public async Task<AppUpdateCheck> CheckAsync(bool betaOptIn, Func<AppRelease, bool>? usable = null, CancellationToken cancellationToken = default)
    {
        var current = AppVersion.TryParse(_currentVersion);
        IReadOnlyList<AppRelease>? releases;
        try
        {
            releases = await ListAsync(_repository, betaOptIn, cancellationToken).ConfigureAwait(false);
        }
        catch (GitHubAnswerNotCurrentException ex)
        {
            AppLog.Warn("app-update", $"GitHub did not answer the release check of {_repository} ({ex.Message}); not reading the cached list as current");
            return new AppUpdateCheck(ex.RateLimited ? AppUpdateCheckResult.RateLimited : AppUpdateCheckResult.CouldNotCheck, _currentVersion);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UntrustedDownloadException
                                       or InvalidDataException or JsonException or IOException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AppLog.Warn("app-update", $"Could not read the releases of {_repository}", ex);
            return new AppUpdateCheck(AppUpdateCheckResult.CouldNotCheck, _currentVersion);
        }
        if (releases is null || releases.Count == 0) return new AppUpdateCheck(AppUpdateCheckResult.NoReleases, _currentVersion);

        AppRelease? Newest(IEnumerable<AppRelease> list) => list.MaxBy(release => AppVersion.TryParse(release.Version)!, AppVersion.Comparer);
        var newerThanThis = releases.Where(release => current is null || AppVersion.Comparer.Compare(AppVersion.TryParse(release.Version), current) > 0).ToList();
        var newest = (usable is null ? null : Newest(newerThanThis.Where(usable))) ?? Newest(newerThanThis) ?? Newest(releases)!;
        var newer = current is null || AppVersion.Comparer.Compare(AppVersion.TryParse(newest.Version), current) > 0;
        return new AppUpdateCheck(newer ? AppUpdateCheckResult.UpdateAvailable : AppUpdateCheckResult.UpToDate, _currentVersion, newest);
    }

    /// <summary>
    /// #323 (upstream 2.9.6.3 <c>FetchStableReleaseAsync</c>, Back to stable): the newest full release, whether or not it is
    /// newer than this build. Null when there is none or GitHub could not be asked.
    /// </summary>
    public async Task<AppRelease?> LatestStableAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var releases = await ListAsync(_repository, includePrereleases: false, cancellationToken).ConfigureAwait(false);
            return releases is { Count: > 0 } ? releases.MaxBy(release => AppVersion.TryParse(release.Version)!, AppVersion.Comparer) : null;
        }
        catch (Exception ex) when (ex is GitHubAnswerNotCurrentException or HttpRequestException or TaskCanceledException or UntrustedDownloadException
                                       or InvalidDataException or JsonException or IOException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AppLog.Warn("app-update", $"Could not read the stable releases of {_repository}", ex);
            return null;
        }
    }

    /// <summary>The comparable releases of <paramref name="repository"/>; null when the repository does not exist (404).</summary>
    private async Task<IReadOnlyList<AppRelease>?> ListAsync(string repository, bool includePrereleases, CancellationToken cancellationToken)
    {
        string json;
        try
        {
            json = await TrustedDownload.GetStringAsync(_http, ReleasesUrl(repository), DownloadSources.GitHubApi,
                accept: "application/vnd.github+json", cancellationToken: cancellationToken, onResponse: RefuseStandIns).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
        return Parse(json, repository, includePrereleases);
    }

    /// <summary>
    /// #266 (upstream 2.9.4): an answer the GitHub API cache stood in with after GitHub refused is an older list, so it can
    /// never say "up to date"; GitHub's own rate-limit refusal is named as such.
    /// </summary>
    private static void RefuseStandIns(HttpResponseMessage response)
    {
        if (GitHubConditionalCacheHandler.StandInReason(response) is { } reason)
            throw new GitHubAnswerNotCurrentException(reason, reason == "rate-limit");
        if (GitHubConditionalCacheHandler.IsRateLimitRefusal(response))
            throw new GitHubAnswerNotCurrentException("rate-limit", rateLimited: true);
    }

    private sealed class GitHubAnswerNotCurrentException(string reason, bool rateLimited) : Exception(reason)
    {
        public bool RateLimited { get; } = rateLimited;
    }

    internal static IReadOnlyList<AppRelease> Parse(string json, string repository, bool includePrereleases)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException("GitHub's release list is not a list.");
        var releases = new List<AppRelease>();
        foreach (var release in doc.RootElement.EnumerateArray())
        {
            if (Bool(release, "draft")) continue;
            var prerelease = Bool(release, "prerelease");
            if (prerelease && !includePrereleases) continue;
            var tag = String(release, "tag_name");
            var version = AppVersion.TryParse(tag) is not null ? tag! : String(release, "name");
            if (AppVersion.TryParse(version) is null) continue;
            releases.Add(new AppRelease(AppVersion.Display(version!), repository, PageUrl(repository, String(release, "html_url"), tag ?? version!), prerelease,
                Assets(release, repository)));
        }
        return releases;
    }

    // #323: the files whose download link is a github.com release file of this repository (anything else is left out).
    private static List<AppReleaseAsset> Assets(JsonElement release, string repository)
    {
        var assets = new List<AppReleaseAsset>();
        if (!release.TryGetProperty("assets", out var list) || list.ValueKind != JsonValueKind.Array) return assets;
        var prefix = $"https://github.com/{repository}/releases/download/";
        foreach (var asset in list.EnumerateArray())
        {
            var name = String(asset, "name");
            var url = String(asset, "browser_download_url");
            if (string.IsNullOrWhiteSpace(name) || url is null || !url.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var digest = String(asset, "digest");
            var sha = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? TrustedDownload.NormalizeDigest(digest) : null;
            assets.Add(new AppReleaseAsset(name, url, sha is { Length: 64 } && sha.All(Uri.IsHexDigit) ? sha.ToLowerInvariant() : null));
        }
        return assets;
    }

    /// <summary>The release page GitHub names, if it is on github.com under this repository; otherwise the tag's page.</summary>
    internal static string PageUrl(string repository, string? htmlUrl, string tag)
    {
        var prefix = $"https://github.com/{repository}/releases/";
        if (htmlUrl is not null && Uri.TryCreate(htmlUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            && uri.Host == "github.com" && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo)
            && uri.AbsoluteUri.StartsWith(prefix, StringComparison.Ordinal))
            return uri.AbsoluteUri;
        return prefix + "tag/" + Uri.EscapeDataString(tag);
    }

    private static bool Bool(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string? String(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>
/// An RHI-Linux version (<c>2.8.7</c>, <c>2.8.7.1</c>, <c>0.9.23.4-beta.1</c>; tags <c>v2.8.7</c>): up to four numbers, then an optional
/// SemVer pre-release label. Ordered as SemVer orders them: numbers first, a release above any pre-release of the same
/// numbers, labels compared identifier by identifier (numbers numerically, below words; more identifiers above fewer).
/// </summary>
public sealed record AppVersion(int[] Numbers, string[] Label)
{
    private static readonly Regex Pattern = new(@"(\d+(?:\.\d+){1,3})(?:-([0-9A-Za-z]+(?:\.[0-9A-Za-z]+)*))?", RegexOptions.CultureInvariant);

    public bool IsPrerelease => Label.Length > 0;

    public static IComparer<AppVersion?> Comparer { get; } = Comparer<AppVersion?>.Create(Compare);

    public static AppVersion? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var match = Pattern.Match(text);
        if (!match.Success) return null;
        var numbers = new int[4];
        var parts = match.Groups[1].Value.Split('.');
        for (var i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], out numbers[i])) return null;
        var label = match.Groups[2].Success ? match.Groups[2].Value.Split('.') : [];
        return new AppVersion(numbers, label);
    }

    /// <summary>The version part of a tag or name (<c>v0.9.24-beta.1</c> → <c>0.9.24-beta.1</c>).</summary>
    public static string Display(string text) => Pattern.Match(text) is { Success: true } match ? match.Value : text.Trim();

    private static int Compare(AppVersion? a, AppVersion? b)
    {
        if (a is null || b is null) return a is null ? (b is null ? 0 : -1) : 1;
        for (var i = 0; i < 4; i++)
            if (a.Numbers[i] != b.Numbers[i]) return a.Numbers[i].CompareTo(b.Numbers[i]);
        if (a.Label.Length == 0 || b.Label.Length == 0) return Math.Sign(b.Label.Length.CompareTo(a.Label.Length));
        for (var i = 0; i < Math.Min(a.Label.Length, b.Label.Length); i++)
        {
            var x = a.Label[i];
            var y = b.Label[i];
            var xNumeric = int.TryParse(x, out var xn);
            var yNumeric = int.TryParse(y, out var yn);
            var order = (xNumeric, yNumeric) switch
            {
                (true, true) => xn.CompareTo(yn),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(x, y)
            };
            if (order != 0) return order;
        }
        return a.Label.Length.CompareTo(b.Label.Length);
    }
}
