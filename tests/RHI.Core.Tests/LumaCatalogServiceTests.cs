using System.Net;
using System.Text;
using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

public sealed class LumaCatalogServiceTests
{
    [Fact]
    public void ParseCompletedMods_ExtractsMetadataNotesAndFeatureSection()
    {
        var html = """
        <html><body>
        <table>
          <tr><th>Name</th><th>Author</th><th>Download Link</th><th>Status</th><th>Special Notes</th><th>Features</th></tr>
          <tr>
            <td>Batman Arkham Knight</td><td>Filoppi</td>
            <td><a href="https://github.com/Filoppi/Luma-Framework/releases/latest/download/Luma-Batman_Arkham_Knight.zip">Download</a></td>
            <td>✅</td><td>Use DX11<br/>Keep HDR enabled</td><td><a href="#batman-features">📌</a></td>
          </tr>
          <tr>
            <td>Work In Progress</td><td>Filoppi</td>
            <td><a href="https://github.com/Filoppi/Luma-Framework/releases/latest/download/Luma-WIP.zip">Download</a></td>
            <td>🚧</td><td></td><td></td>
          </tr>
        </table>
        <h3 id="batman-features">Batman features</h3>
        <p>HDR upgrade path</p>
        <ul><li>Tonemap upgrade</li><li>UI correction</li></ul>
        </body></html>
        """;

        var mods = LumaCatalogService.ParseCompletedMods(html);

        Assert.Equal(2, mods.Count);
        var batman = mods.Single(x => x.Name == "Batman Arkham Knight");
        Assert.Equal("Filoppi", batman.Author);
        Assert.Equal("✅", batman.Status);
        Assert.Contains("Use DX11", batman.SpecialNotes);
        Assert.Contains("Keep HDR enabled", batman.SpecialNotes);
        Assert.Contains("HDR upgrade path", batman.FeatureNotes);
        Assert.Contains("Tonemap upgrade", batman.FeatureNotes);
        Assert.Equal("🚧", mods.Single(x => x.Name == "Work In Progress").Status);
    }

    [Fact]
    public async Task ResolveAsync_UsesPinnedManifestLumaNameOverrideBeforeDirectName()
    {
        const string manifestUrl = "https://example.test/manifest.json";
        const string wikiUrl = "https://example.test/luma-wiki";
        var manifestJson = """
        {
          "version": 2,
          "lumaNameOverrides": {
            "Batman™: Arkham Knight": "Batman Arkham Knight"
          }
        }
        """;
        var html = WikiRow("Batman Arkham Knight", "Luma-Batman_Arkham_Knight.zip");
        using var http = new HttpClient(new FakeHandler(req => req.RequestUri!.AbsoluteUri switch
        {
            manifestUrl => Text(manifestJson, "application/json"),
            wikiUrl => Text(html, "text/html"),
            var url => throw new InvalidOperationException("Unexpected URL: " + url)
        }));
        var manifest = new UpstreamRhiManifestService(http, manifestUrl);
        var catalog = new LumaCatalogService(http, manifest, wikiUrl);
        var game = new DetectedGame { Name = "Batman™: Arkham Knight", InstallPath = "/games/batman" };

        var resolved = await catalog.ResolveAsync(game);

        Assert.NotNull(resolved);
        Assert.Equal("Batman Arkham Knight", resolved!.Name);
    }

    // w5 leftover (#190 × Luma): the Edit-game wiki name finds the Luma mod, as it does RenoDX's (upstream MatchLumaGame
    // step 1), and a changed wiki name is looked up again.
    [Fact]
    public async Task ResolveAsync_UsesTheEditGameWikiName_AndLooksAgainWhenItChanges()
    {
        const string wikiUrl = "https://example.test/luma-wiki";
        using var http = new HttpClient(new FakeHandler(_ => Text(
            WikiRow("Batman Arkham Knight", "Luma-Batman_Arkham_Knight.zip"), "text/html")));
        var catalog = new LumaCatalogService(http, wikiUrl: wikiUrl);
        var game = new DetectedGame { Name = "BatmanAK", InstallPath = "/games/batman" };
        Assert.Null(await catalog.ResolveAsync(game));

        game.WikiNameOverride = "Batman: Arkham Knight";
        var resolved = await catalog.ResolveAsync(game);

        Assert.Equal("Batman Arkham Knight", resolved?.Name);
        Assert.True(catalog.TryGetCached(game, out var cached));
        Assert.Equal("Batman Arkham Knight", cached?.Name);
    }

    [Fact]
    public async Task ResolveAsync_AWikiNameThatNamesNoMod_FallsBackToTheDetectedName()
    {
        const string wikiUrl = "https://example.test/luma-wiki";
        using var http = new HttpClient(new FakeHandler(_ => Text(
            WikiRow("Nioh", "Luma-Nioh.zip"), "text/html")));
        var catalog = new LumaCatalogService(http, wikiUrl: wikiUrl);
        var game = new DetectedGame { Name = "Nioh", InstallPath = "/games/nioh", WikiNameOverride = "Nioh Complete Edition" };

        Assert.Equal("Nioh", (await catalog.ResolveAsync(game))?.Name);
    }

    [Fact]
    public async Task ResolveAsync_DirectNormalizedMatchHandlesTrademarkAndPunctuation()
    {
        const string wikiUrl = "https://example.test/luma-wiki";
        using var http = new HttpClient(new FakeHandler(_ => Text(
            WikiRow("Lego City: Undercover", "Luma-Lego_City_Undercover.zip"), "text/html")));
        var catalog = new LumaCatalogService(http, wikiUrl: wikiUrl);
        var game = new DetectedGame { Name = "LEGO® City Undercover", InstallPath = "/games/lego" };

        var resolved = await catalog.ResolveAsync(game);

        Assert.NotNull(resolved);
        Assert.Equal("Lego City: Undercover", resolved!.Name);
    }

    [Fact]
    public async Task ResolveAsync_DoesNotUseSubstringFalsePositive()
    {
        const string wikiUrl = "https://example.test/luma-wiki";
        using var http = new HttpClient(new FakeHandler(_ => Text(
            WikiRow("Nioh", "Luma-Nioh.zip"), "text/html")));
        var catalog = new LumaCatalogService(http, wikiUrl: wikiUrl);
        var game = new DetectedGame { Name = "Nioh 3", InstallPath = "/games/nioh3" };

        var resolved = await catalog.ResolveAsync(game);

        Assert.Null(resolved);
    }

    [Fact]
    public async Task FetchAsync_CachesWikiForSubsequentGameResolution()
    {
        const string wikiUrl = "https://example.test/luma-wiki";
        var calls = 0;
        using var http = new HttpClient(new FakeHandler(req =>
        {
            if (req.RequestUri!.AbsoluteUri == wikiUrl) calls++; // the release list (#94) is a second, separate request
            return Text(WikiRow("Nioh", "Luma-Nioh.zip"), "text/html");
        }));
        var catalog = new LumaCatalogService(http, wikiUrl: wikiUrl);

        _ = await catalog.ResolveAsync(new DetectedGame { Name = "Nioh", InstallPath = "/games/nioh" });
        _ = await catalog.ResolveAsync(new DetectedGame { Name = "Other", InstallPath = "/games/other" });

        Assert.Equal(1, calls);
    }

    [Fact]
    public void ParseGenericUnrealTable_ExtractsFlagsNotesVersionAndLaunchArgs()
    {
        var entries = LumaCatalogService.ParseGenericUnrealTable(GenericWiki());

        var entry = Assert.Single(entries).Value;
        Assert.Equal("Generic UE Metadata Test", entry.Name);
        Assert.True(entry.HdrSupported);
        Assert.True(entry.DlssFsrSupported);
        Assert.False(entry.DlssFsrBlocked);
        Assert.Equal("5.4.3", entry.UeVersion);
        Assert.Equal("-dx11 -NoSplash", entry.LaunchArgs);
        Assert.Contains("Launch arguments", entry.Notes, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ParseGenericUnrealTable_ExtractsEngineIniDetailsBySection()
    {
        var entry = Assert.Single(LumaCatalogService.ParseGenericUnrealTable(GenericWiki())).Value;

        Assert.Equal(2, entry.EngineIniKeys.Count);
        Assert.Contains(entry.EngineIniKeys, value => value.Section == "SystemSettings" && value.Key == "r.Test.One" && value.Value == "1");
        Assert.Contains(entry.EngineIniKeys, value => value.Section == "/Script/Engine.RendererSettings" && value.Key == "r.Test.Two" && value.Value == "2");
    }

    [Fact]
    public async Task ResolveGenericUnrealAsync_UsesExactNormalizedIdentityWithoutSubstringAdoption()
    {
        const string wikiUrl = "https://example.test/luma-wiki";
        using var http = new HttpClient(new FakeHandler(_ => Text(GenericWiki(), "text/html")));
        var catalog = new LumaCatalogService(http, wikiUrl: wikiUrl);

        var exact = await catalog.ResolveGenericUnrealAsync(new DetectedGame { Name = "Generic UE Metadata Test™", InstallPath = "/games/exact" });
        var falsePositive = await catalog.ResolveGenericUnrealAsync(new DetectedGame { Name = "Generic UE Metadata Test 2", InstallPath = "/games/other" });

        Assert.NotNull(exact);
        Assert.Equal("Generic UE Metadata Test", exact!.Name);
        Assert.Null(falsePositive);
    }

    [Fact]
    public async Task CompletedAndGenericCatalogs_ShareOneWikiRequest()
    {
        const string wikiUrl = "https://example.test/luma-wiki";
        var calls = 0;
        var html = WikiRow("Nioh", "Luma-Nioh.zip") + GenericWiki();
        using var http = new HttpClient(new FakeHandler(req =>
        {
            if (req.RequestUri!.AbsoluteUri == wikiUrl) calls++; // the release list (#94) is a second, separate request
            return Text(html, "text/html");
        }));
        var catalog = new LumaCatalogService(http, wikiUrl: wikiUrl);

        _ = await catalog.FetchAsync();
        _ = await catalog.FetchGenericUnrealAsync();

        Assert.Equal(1, calls);
    }

    private const string Releases = """
    [{"tag_name":"latest-741","assets":[
      {"name":"Luma-Batman_Arkham_Knight-Test.zip","browser_download_url":"https://github.com/Filoppi/Luma-Framework/releases/download/latest-741/Luma-Batman_Arkham_Knight-Test.zip"},
      {"name":"Luma-Batman_Arkham_Knight.zip","browser_download_url":"https://github.com/Filoppi/Luma-Framework/releases/download/latest-741/Luma-Batman_Arkham_Knight.zip"},
      {"name":"Luma-BioShock_Series-x32.zip","browser_download_url":"https://github.com/Filoppi/Luma-Framework/releases/download/latest-741/Luma-BioShock_Series-x32.zip"},
      {"name":"Luma-Deus_Ex_Human_Revolution_Director.s_Cut-x32.zip","browser_download_url":"https://github.com/Filoppi/Luma-Framework/releases/download/latest-741/Luma-Deus_Ex_Human_Revolution_Director.s_Cut-x32.zip"},
      {"name":"Luma-Generic_Mod.zip","browser_download_url":"https://github.com/Filoppi/Luma-Framework/releases/download/latest-741/Luma-Generic_Mod.zip"},
      {"name":"Luma-Graphics_Analyzer-Dev.zip","browser_download_url":"https://github.com/Filoppi/Luma-Framework/releases/download/latest-741/Luma-Graphics_Analyzer-Dev.zip"},
      {"name":"Luma-Nioh.zip","browser_download_url":"https://github.com/Filoppi/Luma-Framework/releases/download/latest-741/Luma-Nioh.zip"},
      {"name":"Source code.zip","browser_download_url":"https://github.com/Filoppi/Luma-Framework/archive/x.zip"}]},
     {"tag_name":"latest-740","assets":[{"name":"Luma-Older_Only.zip","browser_download_url":"https://github.com/Filoppi/Luma-Framework/releases/download/latest-740/Luma-Older_Only.zip"}]}]
    """;

    [Fact]
    public void ReleaseAssets_NameTheGameMods_OfTheNewestReleaseOnly()
    {
        var mods = LumaCatalogService.ParseReleaseMods(Releases);

        Assert.Equal(["Batman Arkham Knight", "BioShock Series", "Deus Ex Human Revolution Director's Cut", "Nioh"], mods.Select(m => m.Name));
        Assert.Equal("https://github.com/Filoppi/Luma-Framework/releases/download/latest-741/Luma-BioShock_Series-x32.zip", mods[1].DownloadUrl);
    }

    [Fact]
    public void Merge_WikiWins_WikiRowWithoutLinkTakesTheAsset_ReleaseOnlyModsAreAdded()
    {
        var wiki = new[]
        {
            new LumaCatalogEntry("Batman: Arkham Knight", "Filoppi", "https://github.com/Filoppi/Luma-Framework/releases/latest/download/wiki.zip", "✅", "notes", null),
            new LumaCatalogEntry("Nioh", "Pumbo", null, "🚧", "wip", "features")
        };

        var merged = LumaCatalogService.MergeReleaseMods(wiki, LumaCatalogService.ParseReleaseMods(Releases));

        Assert.Equal("https://github.com/Filoppi/Luma-Framework/releases/latest/download/wiki.zip", merged[0].DownloadUrl);
        Assert.Equal(new LumaCatalogEntry("Nioh", "Pumbo", "https://github.com/Filoppi/Luma-Framework/releases/download/latest-741/Luma-Nioh.zip", "🚧", "wip", "features"), merged[1]);
        Assert.Equal(["BioShock Series", "Deus Ex Human Revolution Director's Cut"], merged.Skip(2).Select(m => m.Name));
    }

    [Fact]
    public async Task ResolveAsync_FindsAModOnlyBuiltInTheRelease_NotOnTheWikiYet()
    {
        const string wikiUrl = "https://example.test/luma-wiki";
        using var http = new HttpClient(new FakeHandler(req => req.RequestUri!.AbsoluteUri switch
        {
            wikiUrl => Text(WikiRow("Nioh", "Luma-Nioh.zip"), "text/html"),
            LumaCatalogService.ReleasesListApiUrl => Text(Releases, "application/json"),
            var url => throw new InvalidOperationException("Unexpected URL: " + url)
        }));
        var catalog = new LumaCatalogService(http, wikiUrl: wikiUrl);

        var resolved = await catalog.ResolveAsync(new DetectedGame { Name = "BioShock Series", InstallPath = "/games/bioshock" });

        Assert.Equal("https://github.com/Filoppi/Luma-Framework/releases/download/latest-741/Luma-BioShock_Series-x32.zip", resolved?.DownloadUrl);
    }

    [Fact]
    public async Task ReleaseListUnreadable_TheWikiAloneIsUsed()
    {
        const string wikiUrl = "https://example.test/luma-wiki";
        using var http = new HttpClient(new FakeHandler(req => req.RequestUri!.AbsoluteUri == wikiUrl
            ? Text(WikiRow("Nioh", "Luma-Nioh.zip"), "text/html")
            : throw new HttpRequestException("offline test")));
        var catalog = new LumaCatalogService(http, wikiUrl: wikiUrl);

        Assert.Equal(["Nioh"], (await catalog.FetchAsync()).Select(m => m.Name));
    }

    // #382: a release lookup that failed (offline, GitHub's hourly limit) is not kept as the session's answer: the next
    // fetch (background check, Refresh) asks again, and a release-only mod then matches its game.
    [Fact]
    public async Task ReleaseListFailedOnce_TheNextFetchAsksAgain_AndTheReleaseOnlyModMatches()
    {
        const string wikiUrl = "https://example.test/luma-wiki";
        var releaseCalls = 0;
        var wikiCalls = 0;
        using var http = new HttpClient(new FakeHandler(req =>
        {
            if (req.RequestUri!.AbsoluteUri == wikiUrl) { wikiCalls++; return Text(WikiRow("Nioh", "Luma-Nioh.zip"), "text/html"); }
            Assert.Equal(LumaCatalogService.ReleasesListApiUrl, req.RequestUri!.AbsoluteUri);
            return ++releaseCalls == 1 ? throw new HttpRequestException("offline test") : Text(Releases, "application/json");
        }));
        var now = DateTimeOffset.Parse("2026-12-16T10:00:00Z");
        var catalog = new LumaCatalogService(http, wikiUrl: wikiUrl) { Now = () => now };
        var bioshock = new DetectedGame { Name = "BioShock Series", InstallPath = "/games/bioshock" };

        Assert.Null(await catalog.ResolveAsync(bioshock));
        now += LumaCatalogService.ReleaseRetryInterval; // r1 S4: the next try waits for the retry interval
        var resolved = await catalog.ResolveAsync(bioshock);

        Assert.Equal("https://github.com/Filoppi/Luma-Framework/releases/download/latest-741/Luma-BioShock_Series-x32.zip", resolved?.DownloadUrl);
        Assert.Equal(2, releaseCalls);
        Assert.Equal(1, wikiCalls); // the wiki page is still read once
        _ = await catalog.FetchAsync();
        Assert.Equal(2, releaseCalls); // a complete answer is kept
    }

    // Upstream 2.9.6.10 (MergeLumaMods): a wiki name with a bracketed suffix takes the release build named without it, and
    // that build is not listed again as a release-only mod (Available Mods showed "Metro Redux" beside the two Metro games).
    [Fact]
    public void Merge_AWikiNameWithABracketedSuffix_TakesTheReleaseBuild_AndItIsNotListedTwice()
    {
        var wiki = new[] { new LumaCatalogEntry("Metro Redux (2033 and Last Light)", "Pumbo", null, "✅", null, null) };
        var releases = new[] { new LumaCatalogEntry("Metro Redux", "", "https://github.com/Filoppi/Luma-Framework/releases/download/latest-800/Luma-Metro_Redux.zip", "✅", null, null) };

        var merged = LumaCatalogService.MergeReleaseMods(wiki, releases);

        var metro = Assert.Single(merged);
        Assert.Equal("Metro Redux (2033 and Last Light)", metro.Name);
        Assert.Equal(releases[0].DownloadUrl, metro.DownloadUrl);
    }

    // r1 S4: while the release lookup fails, every caller (20 games of one scan) shares one try per interval; the next one
    // after it recovers and the release-only mod matches.
    [Fact]
    public async Task ReleaseListFailing_TwentyGamesMakeOneRequestPerInterval_ThenItRecovers()
    {
        const string wikiUrl = "https://example.test/luma-wiki";
        var releaseCalls = 0;
        var up = false;
        using var http = new HttpClient(new FakeHandler(req =>
        {
            if (req.RequestUri!.AbsoluteUri == wikiUrl) return Text(WikiRow("Nioh", "Luma-Nioh.zip"), "text/html");
            Interlocked.Increment(ref releaseCalls);
            return up ? Text(Releases, "application/json") : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }));
        var now = DateTimeOffset.Parse("2026-12-16T10:00:00Z");
        var catalog = new LumaCatalogService(http, wikiUrl: wikiUrl) { Now = () => now };
        var games = Enumerable.Range(0, 20).Select(i => new DetectedGame { Name = "BioShock Series", InstallPath = "/games/b" + i }).ToArray();

        await Task.WhenAll(games.Select(game => catalog.ResolveAsync(game)));
        foreach (var game in games) await catalog.ResolveAsync(game);
        Assert.Equal(1, releaseCalls);

        up = true;
        now += LumaCatalogService.ReleaseRetryInterval - TimeSpan.FromSeconds(1);
        Assert.Null(await catalog.ResolveAsync(games[0]));
        Assert.Equal(1, releaseCalls);
        now += TimeSpan.FromSeconds(2);
        Assert.NotNull(await catalog.ResolveAsync(games[0]));
        Assert.Equal(2, releaseCalls);
        await Task.WhenAll(games.Select(game => catalog.ResolveAsync(game)));
        Assert.Equal(2, releaseCalls);
    }

    // r1 S4: GitHub's rate limit says when it resets; RHI does not ask again before then.
    [Fact]
    public async Task ReleaseListRateLimited_WaitsForGitHubsReset()
    {
        const string wikiUrl = "https://example.test/luma-wiki";
        var releaseCalls = 0;
        var now = DateTimeOffset.Parse("2026-12-16T10:00:00Z");
        var reset = now.AddHours(1);
        using var http = new HttpClient(new FakeHandler(req =>
        {
            if (req.RequestUri!.AbsoluteUri == wikiUrl) return Text(WikiRow("Nioh", "Luma-Nioh.zip"), "text/html");
            releaseCalls++;
            var limited = new HttpResponseMessage(HttpStatusCode.Forbidden);
            limited.Headers.Add("X-RateLimit-Remaining", "0");
            limited.Headers.Add("X-RateLimit-Reset", reset.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
            return limited;
        }));
        var catalog = new LumaCatalogService(http, wikiUrl: wikiUrl) { Now = () => now };
        var game = new DetectedGame { Name = "Nioh", InstallPath = "/games/nioh" };

        await catalog.FetchAsync();
        now += LumaCatalogService.ReleaseRetryInterval * 2;
        await catalog.FetchAsync();
        Assert.Equal(1, releaseCalls);
        now = reset.AddSeconds(1);
        await catalog.FetchAsync();
        Assert.Equal(2, releaseCalls);
        Assert.Equal("Nioh", (await catalog.ResolveAsync(game))?.Name); // the wiki's mods still match meanwhile
    }

    // Upstream 2.9.6.3 bfc99256: the release list asks for the newest release only.
    [Fact]
    public void ReleaseList_AsksForTheNewestReleaseOnly()
        => Assert.EndsWith("/releases?per_page=1", LumaCatalogService.ReleasesListApiUrl);

    private static string GenericWiki() => """
    <table>
      <tr><th>Name</th><th>HDR</th><th>DLSS / FSR</th><th>Notes</th><th>UE Version</th></tr>
      <tr>
        <td>Generic UE Metadata Test</td>
        <td>✅</td>
        <td>✅</td>
        <td>
          Launch arguments: <code>-dx11 -NoSplash</code>
          <details><summary>Modify Engine.ini</summary>
            <code>[SystemSettings]</code><br/>
            <code>r.Test.One=1</code><br/>
            <code>[/Script/Engine.RendererSettings]</code><br/>
            <code>r.Test.Two=2</code>
          </details>
        </td>
        <td>5.4.3</td>
      </tr>
    </table>
    """;

    private static string WikiRow(string name, string asset) => $"""
    <table>
      <tr><th>Name</th><th>Author</th><th>Download Link</th><th>Status</th><th>Special Notes</th><th>Features</th></tr>
      <tr><td>{name}</td><td>Filoppi</td><td><a href="https://github.com/Filoppi/Luma-Framework/releases/latest/download/{asset}">Download</a></td><td>✅</td><td>Named package</td><td></td></tr>
    </table>
    """;

    private static HttpResponseMessage Text(string value, string mediaType) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(value, Encoding.UTF8, mediaType)
    };

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}
