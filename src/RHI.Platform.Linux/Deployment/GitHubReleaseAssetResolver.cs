using System.Text.Json;
using System.Text.RegularExpressions;
using RHI.Core.Deployment;

namespace RHI.Platform.Linux.Deployment;

public sealed record GitHubReleaseAssetQuery(
    string ReleaseApiUrl,
    string? ExactAssetName = null,
    string? AssetNamePattern = null,
    string? BodyVersionPattern = null);

public sealed record GitHubResolvedReleaseAsset(
    string Version,
    string AssetUrl,
    string AssetName,
    string? Sha256);

public sealed record GitHubReleaseVersion(
    string Tag,
    string Version,
    bool Prerelease);

/// <summary>#359: one release of a list with the names of its assets (which bitness a ReLimiter release ships).</summary>
public sealed record GitHubReleaseAssets(string Tag, bool Prerelease, IReadOnlyList<string> AssetNames);

/// <summary>
/// Resolves a downloadable asset from either a single GitHub release object or a release-list response.
/// Asset matching can use an exact name or a regular expression, which is required for upstream RHI
/// add-ons whose release filenames change on every version. The resolver is payload-agnostic: callers
/// may consume PE add-ons, ZIP packages, shader packs, or other release assets after resolution.
/// </summary>
public sealed class GitHubReleaseAssetResolver
{
    private readonly HttpClient _http;

    public GitHubReleaseAssetResolver(HttpClient http) => _http = http;

    public Task<GitHubResolvedReleaseAsset> ResolveAsync(
        GitHubReleaseAssetQuery query,
        CancellationToken cancellationToken = default)
        => ResolveAsync(query, releaseTag: null, cancellationToken);

    public async Task<GitHubResolvedReleaseAsset> ResolveAsync(
        GitHubReleaseAssetQuery query,
        string? releaseTag,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query.ReleaseApiUrl))
            throw new ArgumentException("GitHub release API URL is required.", nameof(query));
        if (string.IsNullOrWhiteSpace(query.ExactAssetName) && string.IsNullOrWhiteSpace(query.AssetNamePattern))
            throw new ArgumentException("An exact asset name or asset-name pattern is required.", nameof(query));

        // An untagged lookup asks exactly the endpoint it was given (upstream 2.8.6, #153): /releases/latest is
        // GitHub's "Latest" release, and a repo that wants prereleases says so with /releases?per_page=1. The old
        // rewrite of /latest to the list sorted by creation date and could hand back an older build.
        var requestUrl = string.IsNullOrWhiteSpace(releaseTag)
            ? query.ReleaseApiUrl
            : BuildReleaseTagApiUrl(query.ReleaseApiUrl, releaseTag);
        using var doc = await GetJsonAsync(requestUrl, cancellationToken).ConfigureAwait(false);

        if (doc.RootElement.ValueKind == JsonValueKind.Object)
            return ResolveFromRelease(doc.RootElement, query)
                ?? throw new InvalidOperationException($"Release does not contain a matching asset ({Describe(query)}).");

        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var release in doc.RootElement.EnumerateArray())
            {
                if (release.ValueKind != JsonValueKind.Object) continue;
                if (release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) continue;
                var resolved = ResolveFromRelease(release, query);
                if (resolved is not null) return resolved;
            }
            throw new InvalidOperationException($"No release in the response contains a matching asset ({Describe(query)}).");
        }

        throw new InvalidOperationException("GitHub release API returned an unexpected JSON shape.");
    }

    public async Task<IReadOnlyList<GitHubReleaseVersion>> ListVersionsAsync(
        string releaseApiUrl,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(releaseApiUrl))
            throw new ArgumentException("GitHub release API URL is required.", nameof(releaseApiUrl));

        using var doc = await GetJsonAsync(BuildReleaseListApiUrl(releaseApiUrl), cancellationToken).ConfigureAwait(false);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("GitHub releases endpoint did not return a release list.");

        var result = new List<GitHubReleaseVersion>();
        foreach (var release in doc.RootElement.EnumerateArray())
        {
            if (release.ValueKind != JsonValueKind.Object) continue;
            if (release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) continue;
            var tag = release.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(tag)) continue;
            var prerelease = release.TryGetProperty("prerelease", out var prereleaseEl) && prereleaseEl.ValueKind == JsonValueKind.True;
            result.Add(new GitHubReleaseVersion(tag, tag.TrimStart('v', 'V'), prerelease));
        }
        // Newest first by version, not publish date, so rc10 lists above rc5 (upstream 2.7.9).
        return ReleaseVersionOrdering.NewestFirst(result);
    }

    /// <summary>
    /// #359: the releases of a list (drafts left out, newest version first) with their asset names; up to 100, one request
    /// (the app's ETag cache revalidates it for the session).
    /// </summary>
    public async Task<IReadOnlyList<GitHubReleaseAssets>> ListReleaseAssetsAsync(string releaseApiUrl, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(releaseApiUrl))
            throw new ArgumentException("GitHub release API URL is required.", nameof(releaseApiUrl));
        using var doc = await GetJsonAsync(BuildReleaseListApiUrl(releaseApiUrl), cancellationToken).ConfigureAwait(false);
        return ParseReleaseAssets(doc.RootElement);
    }

    internal static IReadOnlyList<GitHubReleaseAssets> ParseReleaseAssets(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("GitHub releases endpoint did not return a release list.");
        var found = new List<GitHubReleaseAssets>();
        foreach (var release in root.EnumerateArray())
        {
            if (release.ValueKind != JsonValueKind.Object) continue;
            if (release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) continue;
            var tag = release.TryGetProperty("tag_name", out var tagEl) && tagEl.ValueKind == JsonValueKind.String ? tagEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(tag)) continue;
            var names = new List<string>();
            if (release.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                foreach (var asset in assets.EnumerateArray())
                    if (asset.ValueKind == JsonValueKind.Object && asset.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
                        && nameEl.GetString() is { Length: > 0 } name)
                        names.Add(name);
            var prerelease = release.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True;
            found.Add(new GitHubReleaseAssets(tag, prerelease, names));
        }
        var order = ReleaseVersionOrdering.NewestFirst(found.Select(r => new GitHubReleaseVersion(r.Tag, r.Tag.TrimStart('v', 'V'), r.Prerelease)).ToList());
        return order.Select(v => found.First(r => r.Tag == v.Tag)).ToList();
    }

    /// <summary>
    /// Release metadata from api.github.com only (the GitHub API host policy, checked on redirects too, size cap). The
    /// app's HttpClient revalidates these with ETags for the session, so repeated lookups cost no rate limit (#35).
    /// </summary>
    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken cancellationToken)
    {
        var json = await TrustedDownload.GetStringAsync(_http, url, DownloadSources.GitHubApi, "application/vnd.github+json", cancellationToken).ConfigureAwait(false);
        return JsonDocument.Parse(json);
    }

    internal static string BuildReleaseTagApiUrl(string releaseApiUrl, string releaseTag)
    {
        if (string.IsNullOrWhiteSpace(releaseTag))
            throw new ArgumentException("Release tag is required.", nameof(releaseTag));
        if (!Uri.TryCreate(releaseApiUrl, UriKind.Absolute, out var uri))
            throw new ArgumentException("Release API URL is invalid.", nameof(releaseApiUrl));

        var path = uri.AbsolutePath;
        var releasesIndex = path.IndexOf("/releases", StringComparison.OrdinalIgnoreCase);
        if (releasesIndex < 0)
            throw new ArgumentException("Release API URL must point to a GitHub releases endpoint.", nameof(releaseApiUrl));
        var releasesPath = path[..(releasesIndex + "/releases".Length)];
        var builder = new UriBuilder(uri)
        {
            Path = $"{releasesPath}/tags/{Uri.EscapeDataString(releaseTag.Trim())}",
            Query = string.Empty
        };
        return builder.Uri.AbsoluteUri;
    }

    internal static string BuildReleaseListApiUrl(string releaseApiUrl)
    {
        if (!Uri.TryCreate(releaseApiUrl, UriKind.Absolute, out var uri)) return releaseApiUrl;
        var path = uri.AbsolutePath;
        var releasesIndex = path.IndexOf("/releases", StringComparison.OrdinalIgnoreCase);
        if (releasesIndex < 0) return releaseApiUrl;
        var builder = new UriBuilder(uri)
        {
            Path = path[..(releasesIndex + "/releases".Length)],
            Query = "per_page=100"
        };
        return builder.Uri.AbsoluteUri;
    }

    /// <summary>
    /// A tag's version: the tag without its leading <c>v</c>. #360 r1 R8: BFI Presenter's tags are <c>v.1.0.71</c>, so a
    /// <c>v.</c> prefix goes whole, and only that prefix (a tag that merely starts with '.' is left as it was).
    /// </summary>
    internal static string ReleaseTagVersion(string tag)
        => tag.Length > 2 && (tag[0] is 'v' or 'V') && tag[1] == '.' ? tag[2..] : tag.TrimStart('v', 'V');

    internal static string ReadVersion(JsonElement release, string? bodyVersionPattern)
    {
        if (!string.IsNullOrWhiteSpace(bodyVersionPattern) && release.TryGetProperty("body", out var bodyEl))
        {
            var body = bodyEl.GetString() ?? "";
            var match = Regex.Match(body, bodyVersionPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (match.Success && match.Groups.Count > 1 && !string.IsNullOrWhiteSpace(match.Groups[1].Value))
                return match.Groups[1].Value.Trim();
        }

        var tag = release.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
        if (!string.IsNullOrWhiteSpace(tag) && !tag.Equals("latest", StringComparison.OrdinalIgnoreCase))
            return ReleaseTagVersion(tag);
        var name = release.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
        return string.IsNullOrWhiteSpace(name) ? "latest" : name!;
    }

    private static GitHubResolvedReleaseAsset? ResolveFromRelease(JsonElement release, GitHubReleaseAssetQuery query)
    {
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(name) || !Matches(name, query)) continue;
            var url = asset.TryGetProperty("browser_download_url", out var urlEl) ? urlEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(url)) continue;
            // Only a sha256 digest counts; GitHub publishes "sha256:<hex>" for assets uploaded since mid-2025 (#26).
            var digest = asset.TryGetProperty("digest", out var digestEl) ? digestEl.GetString() : null;
            var sha = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                ? TrustedDownload.NormalizeDigest(digest)
                : null;
            return new GitHubResolvedReleaseAsset(
                ReadVersion(release, query.BodyVersionPattern),
                url,
                name,
                sha);
        }

        return null;
    }

    private static bool Matches(string assetName, GitHubReleaseAssetQuery query)
    {
        if (!string.IsNullOrWhiteSpace(query.ExactAssetName) &&
            string.Equals(assetName, query.ExactAssetName, StringComparison.OrdinalIgnoreCase))
            return true;
        return !string.IsNullOrWhiteSpace(query.AssetNamePattern) &&
               Regex.IsMatch(assetName, query.AssetNamePattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static string Describe(GitHubReleaseAssetQuery query)
    {
        if (!string.IsNullOrWhiteSpace(query.ExactAssetName) && !string.IsNullOrWhiteSpace(query.AssetNamePattern))
            return $"{query.ExactAssetName} or /{query.AssetNamePattern}/";
        if (!string.IsNullOrWhiteSpace(query.ExactAssetName)) return query.ExactAssetName;
        return $"/{query.AssetNamePattern}/";
    }
}
