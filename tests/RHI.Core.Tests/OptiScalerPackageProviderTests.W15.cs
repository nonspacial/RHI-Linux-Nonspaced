using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// w15/nr-optiscaler (#370, upstream 2.9.6.3 1c03d498 and 2.9.6.4 3bbe3271): DLSS NR v0.10+ releases carry a ~1 GB display
/// filter preview zip besides OptiScaler; a second request for a release that is downloading waits for it; a nightly pin
/// older than the newest 30 still downloads and is shown as the pin.
/// </summary>
public sealed partial class OptiScalerPackageProviderTests
{
    private const string PreviewUrl = "https://github.com/rhi-tests/display-filter-v0.10.3.3.zip";
    private const string Rtx40Url = "https://github.com/rhi-tests/OptiScaler-NR-v0.10.3.3-rtx40-mfg.zip";
    private const string PlainUrl = "https://github.com/rhi-tests/OptiScaler-NR-v0.10.3.3.zip";

    // The asset list of the real v0.10.3.3 release (checked on GitHub 2026-12-15), in its order: the preview first and every
    // zip about 1 GB. The plain build is the larger one here, so only the name rule picks -rtx40-mfg.
    private static string DlssNrReleaseList(byte[] rtx40, byte[] plain) => JsonSerializer.Serialize(new[]
    {
        new
        {
            tag_name = "v0.10.3.3", draft = false, prerelease = false,
            assets = new object[]
            {
                new { name = "display-filter-v0.10.3.3.zip", browser_download_url = PreviewUrl, size = 1_133_892_739L },
                new { name = "OptiScaler-NR-v0.10.3.3-rtx40-mfg.zip", browser_download_url = Rtx40Url, size = rtx40.LongLength,
                    digest = "sha256:" + Convert.ToHexString(SHA256.HashData(rtx40)).ToLowerInvariant() },
                new { name = "OptiScaler-NR-v0.10.3.3-SHA256SUMS.txt", browser_download_url = "https://github.com/rhi-tests/sums.txt", size = 296L },
                new { name = "OptiScaler-NR-v0.10.3.3.zip", browser_download_url = PlainUrl, size = plain.LongLength,
                    digest = "sha256:" + Convert.ToHexString(SHA256.HashData(plain)).ToLowerInvariant() },
            }
        }
    });

    [Fact]
    public async Task DlssNr_ARelease_WithA1GbPreviewZip_DownloadsTheRtx40MfgOptiScalerBuild_AndNeverThePreview()
    {
        var rtx40 = CreateArchiveBytes();
        var plain = CreateArchiveBytes().Concat(new byte[4096]).ToArray();
        var handler = new MapHandler(new()
        {
            [OptiScalerPackageProvider.DlssNrReleasesApi] = DlssNrReleaseList(rtx40, plain),
            [Rtx40Url] = rtx40,
            [PlainUrl] = plain,
        });
        using var http = new HttpClient(handler);
        var provider = new OptiScalerPackageProvider(http, new FakeExtractor(), Path.Combine(_root, "dlssnr"));

        var package = await provider.GetLatestAsync(OptiScalerVariant.DlssNr);

        Assert.Equal(Rtx40Url, package.SourceUrl);
        Assert.Equal("0.10.3.3", package.Version);
        Assert.Equal(0, handler.Count(PreviewUrl));
        Assert.Equal(0, handler.Count(PlainUrl));
    }

    [Fact]
    public async Task TwoRequestsForTheSameRelease_TheSecondWaitsForTheDownload_AndUsesIt()
    {
        var rtx40 = CreateArchiveBytes();
        var release = new TaskCompletionSource();
        var handler = new GatedHandler(new()
        {
            [OptiScalerPackageProvider.DlssNrReleasesApi] = DlssNrReleaseList(rtx40, CreateArchiveBytes()),
            [Rtx40Url] = rtx40,
        }, Rtx40Url, release.Task);
        using var http = new HttpClient(handler);
        var extractor = new FakeExtractor();
        var provider = new OptiScalerPackageProvider(http, extractor, Path.Combine(_root, "concurrent"));

        var first = provider.GetLatestAsync(OptiScalerVariant.DlssNr); // e.g. the update check
        await handler.ArchiveRequested.WaitAsync(TimeSpan.FromSeconds(10));
        var second = provider.GetLatestAsync(OptiScalerVariant.DlssNr); // an install meanwhile
        await Task.Delay(200);
        Assert.False(second.IsCompleted); // it waits for the running download instead of starting its own
        release.SetResult();

        var (a, b) = (await first, await second);

        Assert.Equal(a.RootDirectory, b.RootDirectory);
        Assert.Equal(1, handler.Count(Rtx40Url));
        Assert.Equal(1, extractor.CallCount);
    }

    [Fact]
    public async Task ANightlyPinOlderThanTheNewest30_DownloadsByItsTag_AndTheBuildListShowsIt_NotLatest()
    {
        var archive = CreateArchiveBytes();
        var newest = Enumerable.Range(0, 30).Select(i => NightlyRelease($"nightly-{20261101 + i}", "https://github.com/rhi-tests/n.7z", archive));
        var handler = new MapHandler(new()
        {
            [OptiScalerPackageProvider.NightlyReleasesApi] = "[" + string.Join(",", newest) + "]",
            // Control Ultimate Edition's frame generation build (upstream: the 4 October 2026 nightly).
            [OptiScalerPackageProvider.NightlyTagApiUrl("20261004")] = NightlyRelease("nightly-20261004", "https://github.com/rhi-tests/n1004.7z", archive),
            ["https://github.com/rhi-tests/n1004.7z"] = archive,
        });
        using var http = new HttpClient(handler);
        var provider = new OptiScalerPackageProvider(http, new FakeExtractor(), Path.Combine(_root, "old-pin"));

        var builds = await provider.ListNightlyBuildsAsync();
        var pinned = await provider.GetNightlyBuildAsync("20261004");
        var items = OptiScalerNightlyBuildOptions.Items(builds, "20261004");

        Assert.DoesNotContain("20261004", builds);
        Assert.Equal("20261004", pinned.Version);
        Assert.Equal(1, handler.Count("https://github.com/rhi-tests/n1004.7z"));
        Assert.Contains("2026-10-04", items);
        Assert.Equal("20261004", OptiScalerNightlyBuildOptions.Value(items.First(item => item == "2026-10-04")));
        Assert.NotEqual(OptiScalerNightlyBuildOptions.Latest, OptiScalerNightlyBuildOptions.Display("20261004"));
    }

    /// <summary>Answers from a map; the gated URL's answer waits until the test releases it.</summary>
    private sealed class GatedHandler(Dictionary<string, object> map, string gatedUrl, Task gate) : HttpMessageHandler
    {
        private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);
        private readonly TaskCompletionSource _requested = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task ArchiveRequested => _requested.Task;
        public int Count(string url) { lock (_counts) return _counts.GetValueOrDefault(url); }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.AbsoluteUri;
            lock (_counts) _counts[url] = _counts.GetValueOrDefault(url) + 1;
            if (url == gatedUrl)
            {
                _requested.TrySetResult();
                await gate.WaitAsync(cancellationToken);
            }
            return map.TryGetValue(url, out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = body is byte[] bytes ? new ByteArrayContent(bytes) : new StringContent((string)body, Encoding.UTF8, "application/json")
                }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }
}
