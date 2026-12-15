using System.Net;
using System.Text;
using RHI.Desktop.Localization;

namespace RHI.Core.Tests;

/// <summary>
/// #328 (upstream 2.9.6.7 LanguageUpdateService): languages listed in our repo's Languages/languages.json download
/// themselves into the cache folder, revalidated with their ETag; a new language is listed at once; a failed, unusable or
/// off-host download keeps the copy RHI has; a language no longer listed is removed.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class LanguageUpdateServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-langdl-{Guid.NewGuid():N}");
    private readonly IDisposable _folders;
    private readonly FakeGitHub _github = new();

    public LanguageUpdateServiceTests()
    {
        _folders = Language.UseFoldersForTests(Path.Combine(_root, "drop"), Downloaded);
    }

    private string Downloaded => Path.Combine(_root, "cache", "languages");

    public void Dispose()
    {
        _folders.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private Task SyncAsync() => LanguageUpdateService.SyncAsync(new HttpClient(_github));

    [Fact]
    public async Task ANewLanguage_IsDownloaded_AndListedAtOnce()
    {
        _github.Files["languages.json"] = """{ "languages": ["de", "es"] }""";
        _github.Files["de.json"] = """{ "_language": "Deutsch", "Language": "Sprache (main)" }""";
        _github.Files["es.json"] = """{ "_language": "Español", "_translators": ["Ana"], "Language": "Idioma" }""";
        Assert.DoesNotContain(Language.Available(), l => l.Code == "es");

        await SyncAsync();

        Assert.Contains(Language.Available(), l => l.Code == "es" && l.Name == "Español"); // no restart needed to pick it
        Assert.Equal("Idioma", Language.TextIn("es", "Language"));
        Assert.Equal("Sprache (main)", Language.TextIn("de", "Language")); // a fix on main, over the embedded German
        Assert.Equal("Allgemein", Language.TextIn("de", "General"));       // ... which still fills the rest
        Assert.All(_github.Requests, r => Assert.StartsWith(LanguageUpdateService.BaseUrl, r.RequestUri!.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnUnchangedFile_CostsA304_AndIsKept()
    {
        _github.Files["languages.json"] = """{ "languages": ["de"] }""";
        _github.Files["de.json"] = """{ "_language": "Deutsch", "Language": "Sprache (main)" }""";
        await SyncAsync();
        _github.Requests.Clear();
        _github.Responses.Clear();

        await SyncAsync();

        Assert.Equal(2, _github.Requests.Count);
        Assert.All(_github.Requests, r => Assert.Single(r.Headers.IfNoneMatch));
        Assert.All(_github.Responses, s => Assert.Equal(HttpStatusCode.NotModified, s));
        Assert.True(File.Exists(Path.Combine(Downloaded, "de.json")));
        Assert.Equal("Sprache (main)", Language.TextIn("de", "Language"));
    }

    [Fact]
    public async Task AFailedOrUnusableDownload_KeepsTheCopyRhiHas()
    {
        _github.Files["languages.json"] = """{ "languages": ["de"] }""";
        _github.Files["de.json"] = """{ "_language": "Deutsch", "Language": "Sprache (gut)" }""";
        await SyncAsync();

        _github.Files["de.json"] = """{ "Language": "kaputt" """; // not JSON
        _github.Etags = false;
        await SyncAsync();
        Assert.Equal("Sprache (gut)", Language.TextIn("de", "Language"));

        _github.Files["de.json"] = """{ "Language": "ohne Namen" }"""; // no _language: not a usable language file
        await SyncAsync();
        Assert.Equal("Sprache (gut)", Language.TextIn("de", "Language"));

        _github.Offline = true; // the list and the files fail: nothing changes, nothing is removed
        await SyncAsync();
        Assert.Equal("Sprache (gut)", Language.TextIn("de", "Language"));
    }

    [Fact]
    public async Task ALanguageNoLongerListed_IsRemoved_TheEmbeddedCopyStays()
    {
        _github.Files["languages.json"] = """{ "languages": ["de", "es"] }""";
        _github.Files["de.json"] = """{ "_language": "Deutsch", "Language": "Sprache (main)" }""";
        _github.Files["es.json"] = """{ "_language": "Español", "Language": "Idioma" }""";
        await SyncAsync();

        _github.Files["languages.json"] = """{ "languages": ["es"] }""";
        await SyncAsync();

        Assert.False(File.Exists(Path.Combine(Downloaded, "de.json")));
        Assert.Equal("Sprache", Language.TextIn("de", "Language")); // the copy built into RHI
        Assert.True(File.Exists(Path.Combine(Downloaded, "es.json")));
    }

    [Fact]
    public async Task ARedirectOffGitHub_IsRefused()
    {
        _github.Files["languages.json"] = """{ "languages": ["es"] }""";
        _github.Files["es.json"] = """{ "_language": "Español", "Language": "Idioma" }""";
        _github.RedirectTo = new Uri("https://example.com/es.json");

        await SyncAsync();

        Assert.False(File.Exists(Path.Combine(Downloaded, "es.json")));
        Assert.DoesNotContain(Language.Available(), l => l.Code == "es");
    }

    [Theory]
    [InlineData("""{ "languages": ["de", "en", "de", " fr "] }""", "de,fr")]
    [InlineData("""{ "languages": ["de", "../x"] }""", null)] // review S3: one bad entry and the list is refused
    [InlineData("""{ "languages": [null] }""", null)]
    [InlineData("""{ "languages": ["de"], "languages": [] }""", null)] // review S13: exactly one "languages"
    [InlineData("""{ "langs": ["de"] }""", null)]
    [InlineData("""[ "de" ]""", null)]
    [InlineData("""not json""", null)]
    public void TheList_HoldsLanguageCodesOnly(string json, string? expected)
        => Assert.Equal(expected, LanguageUpdateService.ReadIndex(Encoding.UTF8.GetBytes(json)) is { } codes ? string.Join(",", codes) : null);

    /// <summary>raw.githubusercontent.com for our Languages folder: 200 with an ETag, 304 when it matches.</summary>
    private sealed class FakeGitHub : HttpMessageHandler
    {
        /// <summary>The body's own tag, as GitHub's: a changed file has a new one.</summary>
        private static string TagOf(string body) => $"\"{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(body)))[..12]}\"";
        public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);
        public List<HttpRequestMessage> Requests { get; } = [];
        public List<HttpStatusCode> Responses { get; } = [];
        public bool Etags { get; set; } = true;
        public bool Offline { get; set; }
        public Uri? RedirectTo { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (Offline) throw new HttpRequestException("offline");
            var name = Path.GetFileName(request.RequestUri!.AbsolutePath);
            HttpResponseMessage response;
            if (!Files.TryGetValue(name, out var body)) response = new HttpResponseMessage(HttpStatusCode.NotFound);
            else if (Etags && request.Headers.IfNoneMatch.Any(t => t.Tag == TagOf(body))) response = new HttpResponseMessage(HttpStatusCode.NotModified);
            else
            {
                response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8) };
                if (Etags) response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue(TagOf(body));
            }
            response.RequestMessage = RedirectTo is null ? request : new HttpRequestMessage(HttpMethod.Get, RedirectTo);
            Responses.Add(response.StatusCode);
            return Task.FromResult(response);
        }
    }
}
