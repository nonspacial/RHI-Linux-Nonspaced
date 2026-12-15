using System.Net;
using System.Text;
using System.Text.Json;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #358 review round 1 of the DX9 dgVoodoo2 path (RHI's own dgVoodoo2 and a package's bundled one): a file of another mod
/// under a name the translation writes (any case) refuses the install before any change (S1); a bundle in a downloaded
/// package wins over RHI's dgVoodoo2 download, as upstream (S2); an update of a bundle-installed Luma on a game the
/// manifest does not list works (S3).
/// </summary>
public sealed partial class LumaFrameworkDeploymentServiceTests
{
    private const string Dx9WikiUrl = "https://github.com/rhi-tests/luma-dx9-wiki";
    private const string DgVoodooApi = "https://api.github.com/repos/dege-diosg/dgVoodoo2/releases/latest";
    private const string DgVoodooUrl = "https://github.com/dege-diosg/dgVoodoo2/releases/download/v2.86/dgVoodoo2_86.zip";

    private sealed record Dx9Fx(LumaFrameworkDeploymentService Service, LinuxDeploymentRecordStore Records, DetectedGame Game, string Root,
        string Bin, byte[] ReShade, List<string> Requests);

    /// <summary>A DX9 game with RHI's ReShade at d3d9.dll; the wiki names it with <paramref name="package"/> as its download.</summary>
    private Dx9Fx Dx9Fixture(string name, string gameName, byte[] package)
    {
        var root = Path.Combine(_root, name);
        var bin = Path.Combine(root, "game");
        var prefix = Path.Combine(root, "pfx");
        Directory.CreateDirectory(bin);
        Directory.CreateDirectory(prefix);
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n");
        var exe = Path.Combine(bin, "Game.exe");
        File.WriteAllBytes(exe, MakePePayload(0x8664, 4096));
        var game = new DetectedGame
        {
            Name = gameName, InstallPath = bin, BinaryDirectory = bin, ExecutablePath = exe, PrefixPath = prefix,
            Source = "Steam", Runner = "Proton", GraphicsApi = GraphicsApi.DirectX9
        };
        File.WriteAllText(Path.Combine(bin, "ReShade.ini"), "[GENERAL]\nEffectSearchPaths=.\\reshade-shaders\\Shaders\\**\n");
        var reshade = MakePePayload(0x8664, 256 * 1024);
        var d3d9 = Path.Combine(bin, "d3d9.dll");
        File.WriteAllBytes(d3d9, reshade);
        var records = new LinuxDeploymentRecordStore(Path.Combine(root, "records.json"));
        var journalDirectory = Path.Combine(root, "journal");
        var (journal, overrides) = SimulatedDeath.NewJournal(journalDirectory, records);
        records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.ReShade,
            BinaryDirectory = bin, Version = "6.5.1",
            WineOverride = new WineDllOverrideService().EnsureNativeBuiltin(prefix, "d3d9", "Game.exe"),
            Files = [new LinuxDeployedFile { Path = d3d9, Sha256 = Sha256(reshade) }]
        });
        var asset = "Luma-" + gameName.Replace(' ', '_') + ".zip";
        var wiki = $"""
        <table>
          <tr><th>Name</th><th>Author</th><th>Download Link</th><th>Status</th><th>Special Notes</th><th>Features</th></tr>
          <tr><td>{gameName}</td><td>Filoppi</td><td><a href="https://github.com/Filoppi/Luma-Framework/releases/latest/download/{asset}">Download</a></td><td>✅</td><td></td><td></td></tr>
        </table>
        """;
        var dgVoodooZip = ZipOf(("MS/x64/D3D9.dll", MakePePayload(0x8664, 128 * 1024)), ("MS/x86/D3D9.dll", MakePePayload(0x014c, 128 * 1024)));
        var dgRelease = JsonSerializer.Serialize(new[] { new { tag_name = "v2.86",
            assets = new[] { new { name = "dgVoodoo2_86.zip", browser_download_url = DgVoodooUrl, digest = "sha256:" + Sha256(dgVoodooZip) } } } });
        var requests = new List<string>();
        var current = package;
        var http = new HttpClient(new FakeHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            lock (requests) requests.Add(url);
            return url switch
            {
                Dx9WikiUrl => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(wiki, Encoding.UTF8, "text/html") },
                var u when u == LumaFrameworkDeploymentService.LatestReleaseApiUrl => JsonResponse("[" + JsonSerializer.Serialize(new
                {
                    tag_name = "latest-" + Sha256(current)[..8], draft = false,
                    assets = new[] { new { name = asset, browser_download_url = "https://github.com/rhi-tests/" + asset, digest = "sha256:" + Sha256(current) } }
                }) + "]"),
                var u when u == "https://github.com/rhi-tests/" + asset => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(current) },
                DgVoodooApi => JsonResponse(dgRelease),
                DgVoodooUrl => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(dgVoodooZip) },
                _ => throw new InvalidOperationException("Unexpected URL: " + url)
            };
        }));
        var service = new LumaFrameworkDeploymentService(http, records, Path.Combine(root, "cache"), new LumaCatalogService(http, wikiUrl: Dx9WikiUrl),
            dgVoodoo: new DgVoodooDeploymentService(http, Path.Combine(root, "cache-dg")),
            dx9ReShade: new Dx9TranslationReShadeCoordinator(records, overrides, journal), journal: journal);
        return new Dx9Fx(service, records, game, root, bin, reshade, requests);
    }

    // S1: on Linux a file named D3D9.dll (another mod's, or the game's) can sit beside RHI's d3d9.dll; the translation would
    // put dgVoodoo2's wrapper over it. Every name it writes is checked ignoring case, before anything changes.
    [Theory]
    [InlineData("D3D9.dll", true)]
    [InlineData("D3D9.dll", false)]
    [InlineData("DGVOODOO.CONF", true)]
    [InlineData("DXGI.dll", false)]
    public async Task Dx9Translation_AnotherModsFileUnderANameItWrites_AnyCase_IsRefusedAndLeftAlone(string foreignName, bool bundledPackage)
    {
        var package = bundledPackage ? MakeLumaZipWithDgVoodoo() : MakeLumaZip();
        var fx = Dx9Fixture($"foreign-{foreignName}-{bundledPackage}", bundledPackage ? "Tales from the Borderlands" : "Vanquish", package);
        var foreign = Path.Combine(fx.Bin, foreignName);
        File.WriteAllBytes(foreign, [0x4D, 0x5A, 0x53, 0x4B]); // Special K, ENB, a d3d9 wrapper…
        var drop = Path.Combine(fx.Root, "drop.zip");
        File.WriteAllBytes(drop, package);
        var before = CancelAtWritePhase.Snapshot(fx.Bin, fx.Game.PrefixPath!);
        var ledger = File.ReadAllText(Path.Combine(fx.Root, "records.json"));

        var install = await fx.Service.InstallLocalPackageAsync(fx.Game, drop);

        Assert.False(install.Success);
        Assert.StartsWith(LumaFrameworkDeploymentService.Dx9TargetTakenPrefix, install.Message, StringComparison.Ordinal);
        Assert.EndsWith(foreignName, install.Message, StringComparison.Ordinal);
        CancelAtWritePhase.AssertUnchanged(before, fx.Bin, fx.Game.PrefixPath!);
        Assert.Equal([0x4D, 0x5A, 0x53, 0x4B], File.ReadAllBytes(foreign));
        Assert.Equal(fx.ReShade, File.ReadAllBytes(Path.Combine(fx.Bin, "d3d9.dll")));
        Assert.Equal(ledger, File.ReadAllText(Path.Combine(fx.Root, "records.json")));
    }

    // S2 (upstream 354dc4a8: "skip if the archive already bundled its own dgVoodoo2"): a game the manifest lists as needing
    // dgVoodoo2 whose downloaded package brings its own gets the package's, and RHI's dgVoodoo2 is not downloaded.
    [Fact]
    public async Task DownloadedPackageWithItsOwnDgVoodoo_OnAListedGame_WinsOverRhisDgVoodoo()
    {
        var fx = Dx9Fixture("listed-bundle", "Vanquish", MakeLumaZipWithDgVoodoo());

        var install = await fx.Service.InstallAsync(fx.Game);

        Assert.True(install.Success, install.Message);
        Assert.Equal(BundledWrapper, File.ReadAllBytes(Path.Combine(fx.Bin, "D3D9.dll")));
        Assert.Equal(BundledConf, File.ReadAllText(Path.Combine(fx.Bin, "dgVoodoo.conf")));
        Assert.Equal(fx.ReShade, File.ReadAllBytes(Path.Combine(fx.Bin, "dxgi.dll")));
        Assert.DoesNotContain(fx.Requests, url => url.Contains("dgVoodoo2", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(LumaFrameworkDeploymentService.BundledDgVoodooVersion,
            fx.Records.Find(fx.Game, ManagedComponentKind.LumaFramework)!.Metadata["LumaFramework.DgVoodooVersion"]);
    }

    // S3: a Luma a bundle installed on a game the manifest does not list is updated from a download (whose package brings
    // its dgVoodoo2 again), instead of refusing with "the current catalog no longer requires that path".
    [Fact]
    public async Task BundleInstalledLuma_OnAnUnlistedGame_UpdatesFromADownload()
    {
        var fx = Dx9Fixture("unlisted-update", "Tales from the Borderlands", MakeLumaZipWithDgVoodoo());
        var drop = Path.Combine(fx.Root, "drop.zip");
        File.WriteAllBytes(drop, MakeLumaZipWithDgVoodoo());
        Assert.True((await fx.Service.InstallLocalPackageAsync(fx.Game, drop)).Success);

        var update = await fx.Service.InstallAsync(fx.Game);

        Assert.True(update.Success, update.Message);
        Assert.Equal(BundledWrapper, File.ReadAllBytes(Path.Combine(fx.Bin, "D3D9.dll")));
        Assert.Equal(fx.ReShade, File.ReadAllBytes(Path.Combine(fx.Bin, "dxgi.dll")));
        Assert.True((await fx.Service.RemoveAsync(fx.Game)).Success);
        Assert.Equal(fx.ReShade, File.ReadAllBytes(Path.Combine(fx.Bin, "d3d9.dll")));
        Assert.False(File.Exists(Path.Combine(fx.Bin, "dgVoodoo.conf")));
    }
}
