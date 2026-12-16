using System.Net;
using System.Text;
using System.Xml.Linq;
using RHI.Platform.Linux.Artwork;

namespace RHI.Core.Tests;

/// <summary>
/// #340 (upstream 2.9.5 / 2.9.6): which image a game shows — RHI's pick, then the art set in the user's Steam library
/// (<c>userdata/&lt;account&gt;/config/grid</c>, non-Steam shortcuts from <c>shortcuts.vdf</c> included), then Steam's store art, then
/// SteamGridDB's top-rated one only for games Steam has none for and only with a key; both sources switchable. And #337–#339's
/// views: the page panel holds the banner and the two tile sections, Edit layout's bar, Filters' pop-up, the panel's arrows.
/// </summary>
public sealed class SpotlightArtworkTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-spot-art-{Guid.NewGuid():N}");
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. Enumerable.Repeat((byte)7, 4096)];

    public SpotlightArtworkTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private sealed class Http(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var r = respond(request);
            r.RequestMessage ??= request;
            return Task.FromResult(r);
        }
    }

    private static HttpResponseMessage Image() => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Png) { Headers = { ContentType = new("image/png") } } };

    /// <summary>A shortcuts.vdf in Steam's binary KeyValues layout.</summary>
    private static byte[] Shortcuts(params (int AppId, string Name, string Exe)[] entries)
    {
        var b = new List<byte>();
        void Str(string s) { b.AddRange(Encoding.UTF8.GetBytes(s)); b.Add(0); }
        b.Add(0x00); Str("shortcuts");
        for (var i = 0; i < entries.Length; i++)
        {
            b.Add(0x00); Str(i.ToString());
            b.Add(0x02); Str("appid"); b.AddRange(BitConverter.GetBytes(entries[i].AppId));
            b.Add(0x01); Str("AppName"); Str(entries[i].Name);
            b.Add(0x01); Str("Exe"); Str("\"" + entries[i].Exe + "\"");
            b.Add(0x01); Str("StartDir"); Str("\"/x\"");
            b.Add(0x02); Str("LastPlayTime"); b.AddRange(BitConverter.GetBytes(0));
            b.Add(0x08);
        }
        b.Add(0x08); b.Add(0x08);
        return [.. b];
    }

    [Fact]
    public void Shortcuts_AreReadFromSteamsBinaryFile_AndMatchedByFolderOrName()
    {
        var list = SteamLibraryArt.ParseShortcuts(Shortcuts((-123456, "Cyberpunk 2077 (GOG)", "/games/cp/bin/x64/Cyberpunk2077.exe"), (42, "Hades™", "/other/hades")));
        Assert.Equal(2, list.Count);
        Assert.Equal(unchecked((uint)-123456), list[0].AppId);
        Assert.Equal("/games/cp/bin/x64/Cyberpunk2077.exe", list[0].Executable);
        Assert.Equal([list[0]], SteamLibraryArt.Match(list, "Cyberpunk 2077", "/games/cp"));
        Assert.Equal([list[1]], SteamLibraryArt.Match(list, "Hades", null));
        Assert.Empty(SteamLibraryArt.Match(list, "Hades II", "/games/h2"));
        Assert.Empty(SteamLibraryArt.ParseShortcuts(Shortcuts((7, "A", "/a"))[..20])); // cut off mid-entry: nothing, no crash
        Assert.Empty(SteamLibraryArt.ParseShortcuts([0x99, (byte)'x', 0])); // a type Steam doesn't write
    }

    [Fact]
    public async Task Precedence_RhisPick_ThenTheSteamLibrarysArt_ThenSteams_ThenSteamGridDbOnlyWhereSteamHasNone()
    {
        var config = Path.Combine(_root, "userdata", "1", "config");
        var grid = Path.Combine(config, "grid");
        Directory.CreateDirectory(grid);
        var shortcutId = unchecked((uint)-1000);
        File.WriteAllBytes(Path.Combine(config, "shortcuts.vdf"), Shortcuts((-1000, "Indie Game", "/games/indie/indie.exe")));
        File.WriteAllBytes(Path.Combine(grid, "239160p.jpg"), Png);
        File.WriteAllBytes(Path.Combine(grid, "239160p.png"), Png); // png wins over jpg
        File.WriteAllBytes(Path.Combine(grid, $"{shortcutId}_hero.png"), Png);
        var library = new SteamLibraryArt(() => config);

        var steamArt = new SteamArtworkService(new HttpClient(new Http(r => r.RequestUri!.Host.EndsWith("steamstatic.com") ? Image() : new HttpResponseMessage(HttpStatusCode.NotFound))),
            Path.Combine(_root, "cache"), Path.Combine(_root, "custom"), steamLibraryCache: (_, _) => null);
        var keyStore = new RHI.Platform.Linux.Persistence.SecretFileStore(Path.Combine(_root, "config", "steamgriddb_api.txt"));
        keyStore.Write("key");
        const string sgdbReply = """{"success":true,"data":[{"id":7,"score":9,"width":600,"height":900,"mime":"image/png","url":"https://cdn2.steamgriddb.com/grid/a.png","thumb":"https://cdn2.steamgriddb.com/thumb/a.png","author":{"name":"A"}}]}""";
        var sgdbHttp = new Http(r => r.RequestUri!.Host == "www.steamgriddb.com"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sgdbReply, Encoding.UTF8, "application/json") }
            : Image());
        var sgdb = new SteamGridDbService(new HttpClient(sgdbHttp), keyStore, Path.Combine(_root, "sgdb"));
        var art = new ArtworkResolver(steamArt, library, sgdb);

        // 2: the Steam library's own cover beats Steam's store art (nothing downloaded)
        var steamGame = new ArtSource("Thief|Steam", 239160, "Thief", "/steam/thief", UseLibrary: true, AutoSteamGridDb: true);
        Assert.Equal(Path.Combine(grid, "239160p.png"), art.TryResolveNow(steamGame, ArtworkKind.Cover));
        // switched off: Steam's art, downloaded
        var noLibrary = steamGame with { UseLibrary = false };
        Assert.Null(art.TryResolveNow(noLibrary, ArtworkKind.Cover));
        var downloaded = await art.ResolveAsync(noLibrary, ArtworkKind.Cover, CancellationToken.None);
        Assert.StartsWith(Path.Combine(_root, "cache"), downloaded);
        Assert.Equal(downloaded, art.TryResolveNow(noLibrary, ArtworkKind.Cover));
        Assert.Empty(sgdbHttp.Requests); // Steam had art: SteamGridDB isn't asked

        // A non-Steam shortcut's banner for a game from another store (matched by its folder)
        var gog = new ArtSource("Indie Game|GOG", null, "Indie Game", "/games/indie", true, true);
        Assert.Equal(Path.Combine(grid, $"{shortcutId}_hero.png"), art.TryResolveNow(gog, ArtworkKind.Hero));

        // 1: RHI's pick comes first
        var picked = Path.Combine(_root, "mine.png");
        File.WriteAllBytes(picked, Png);
        Assert.NotNull(steamArt.SetCustom("Thief|Steam", ArtworkKind.Cover, picked, out _));
        Assert.StartsWith(Path.Combine(_root, "custom"), art.TryResolveNow(steamGame, ArtworkKind.Cover));

        // 4: SteamGridDB fills in only where Steam has none: no AppID (or a miss), a key, and the setting on
        var unknown = new ArtSource("Homebrew|Manual", null, "Homebrew", "/games/homebrew", true, AutoSteamGridDb: false);
        Assert.Null(await art.ResolveAsync(unknown, ArtworkKind.Cover, CancellationToken.None));
        Assert.Empty(sgdbHttp.Requests);
        var filled = await art.ResolveAsync(unknown with { AutoSteamGridDb = true }, ArtworkKind.Cover, CancellationToken.None);
        Assert.NotNull(filled);
        Assert.Equal(filled, art.TryResolveNow(unknown with { AutoSteamGridDb = true }, ArtworkKind.Cover));
        Assert.Null(art.TryResolveNow(unknown, ArtworkKind.Cover)); // switched off: not shown
        Assert.All(sgdbHttp.Requests.Where(r => r.RequestUri!.Host != "www.steamgriddb.com"), r => Assert.Null(r.Headers.Authorization));
    }

    [Fact]
    public async Task SteamGridDb_IsNotAskedAfterASteamFailure_OnlyAfterSteamSaidItHasNoArt()
    {
        // S4: a Steam timeout says nothing about the game, so SteamGridDB isn't asked
        var steamDown = true;
        SteamArtworkService Steam() => new(new HttpClient(new Http(r => steamDown
                ? throw new HttpRequestException("timed out")
                : r.RequestUri!.Host == "api.steampowered.com"
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"response\":{}}") }
                    : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("") })),
            Path.Combine(_root, "cache"), Path.Combine(_root, "custom"), steamLibraryCache: (_, _) => null);
        var steamArt = Steam();
        var keyStore = new RHI.Platform.Linux.Persistence.SecretFileStore(Path.Combine(_root, "k", "steamgriddb_api.txt"));
        keyStore.Write("key");
        const string reply = """{"success":true,"data":[{"id":7,"score":9,"width":600,"height":900,"mime":"image/png","url":"https://cdn2.steamgriddb.com/grid/a.png","thumb":"https://cdn2.steamgriddb.com/thumb/a.png","author":{"name":"A"}}]}""";
        var sgdbHttp = new Http(r => r.RequestUri!.Host == "www.steamgriddb.com"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply, Encoding.UTF8, "application/json") } : Image());
        var sgdb = new SteamGridDbService(new HttpClient(sgdbHttp), keyStore, Path.Combine(_root, "sgdb3"));
        var art = new ArtworkResolver(steamArt, null, sgdb);
        var game = new ArtSource("G|Steam", 12345, "G", null, UseLibrary: false, AutoSteamGridDb: true);
        Assert.Null(await art.ResolveAsync(game, ArtworkKind.Cover, CancellationToken.None));
        Assert.Empty(sgdbHttp.Requests);
        steamDown = false; // the next session: Steam answers that it has no such art (a miss, remembered)
        art = new ArtworkResolver(Steam(), null, sgdb);
        Assert.NotNull(await art.ResolveAsync(game, ArtworkKind.Cover, CancellationToken.None));
        Assert.NotEmpty(sgdbHttp.Requests);
    }

    [Fact]
    public async Task SteamGridDbFillIn_NeedsAKey_AndRemembersAMissForAWeek()
    {
        var now = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc);
        var http = new Http(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"success":true,"data":[]}""", Encoding.UTF8, "application/json") });
        var keyStore = new RHI.Platform.Linux.Persistence.SecretFileStore(Path.Combine(_root, "k", "steamgriddb_api.txt"));
        var sgdb = new SteamGridDbService(new HttpClient(http), keyStore, Path.Combine(_root, "sgdb2"), () => now);
        Assert.Null(await sgdb.GetAutoAsync("G", null, "Game", ArtworkKind.Cover, CancellationToken.None));
        Assert.Empty(http.Requests); // no key: nothing is sent
        keyStore.Write("key");
        Assert.Null(await sgdb.GetAutoAsync("G", null, "Game", ArtworkKind.Cover, CancellationToken.None));
        var asked = http.Requests.Count;
        Assert.True(asked > 0);
        now = now.AddDays(3);
        Assert.Null(await sgdb.GetAutoAsync("G", null, "Game", ArtworkKind.Cover, CancellationToken.None));
        Assert.Equal(asked, http.Requests.Count); // SteamGridDB had none: asked again after a week
    }

    // ---- the views (AXAML) -------------------------------------------------------------------------------------------------

    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static XElement Named(XDocument doc, string name) => doc.Descendants().Single(e => (string?)e.Attribute(X + "Name") == name);

    [Fact]
    public void MainWindow_ThePagePanelHoldsTheBannerAndTheTileSections_AndEditLayoutsBar_FiltersPopUp_PanelArrows()
    {
        var doc = XDocument.Load(Path.Combine(LocalizationKeyUsageTests.RepoRoot(), "src", "RHI.Desktop", "Views", "MainWindow.axaml"));
        var page = Named(doc, "SpotlightPage");
        Assert.Equal("SpotlightPagePanel", page.Name.LocalName);
        Assert.Equal(["Hero", "Installed", "Tune"], page.Elements().Select(e => (string?)e.Attribute("Tag")));
        Assert.Equal(["SpotlightEditAdd", "SpotlightEditUndo", "SpotlightEditReset", "SpotlightEditDone"],
            Named(doc, "SpotlightEditButtons").Elements().Select(e => (string?)e.Attribute(X + "Name")));
        Assert.Equal("Popup", Named(doc, "SpotlightFilterBar").Parent!.Name.LocalName); // Filters open in a pop-up
        Assert.Equal("{Binding #SpotlightFiltersButton}", (string?)Named(doc, "SpotlightFiltersPopup").Attribute("PlacementTarget"));
        foreach (var name in new[] { "SpotlightPanelPrev", "SpotlightPanelNext", "SpotlightPanelGrip", "AchPin" }) Named(doc, name);
    }
}
