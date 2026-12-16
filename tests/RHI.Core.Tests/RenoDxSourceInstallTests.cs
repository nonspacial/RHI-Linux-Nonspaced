using System.Net;
using System.Text;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #286, the Linux route: RenoDX's Source engine mod installs over the DXVK the runner already has. ReShade is the game's
/// d3d9.dll (RHI's, installed first); RHI adds [GENERAL] Disable=1 to reshade.ini, writes ReShade2.ini for the runtime
/// that draws, and the two deferSurfaceCreation lines to dxvk.conf in the main folder; no DXVK and no [PROXY]. Garry's
/// Mod's other build gets its own ReShade, add-on and configs. Removal (and its dry run) puts it all back.
/// </summary>
public sealed class RenoDxSourceInstallTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rhi-renodx-source-install-" + Guid.NewGuid().ToString("N"));

    public RenoDxSourceInstallTests() => Directory.CreateDirectory(_root);

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private const string MainIni = "[GENERAL]\nEffectSearchPaths=.\\reshade-shaders\\Shaders\\**\nTextureSearchPaths=.\\reshade-shaders\\Textures\\**\n\n[INPUT]\nKeyOverlay=36,0,0,0\n";
    private const string UserDxvkConf = "dxgi.maxFrameRate = 60\n";

    [Fact]
    public async Task ThirtyTwoBitGame_GetsTheModOverTheRunnersDxvk_AndRemovalPutsItAllBack()
    {
        var fx = Fixture(gmod: false);
        File.WriteAllText(Path.Combine(fx.Root, "dxvk.conf"), UserDxvkConf);

        var install = await fx.Service.InstallAsync(fx.Game, [fx.Game.ExecutablePath!]);

        Assert.True(install.Success, install.Message);
        Assert.True(File.Exists(Path.Combine(fx.Main, RenoDxSourceEngine.AddonName32)));
        Assert.Equal("1", Ini(Path.Combine(fx.Main, "ReShade.ini"), "GENERAL", "Disable"));
        Assert.Equal(MainIni, File.ReadAllText(Path.Combine(fx.Main, "ReShade2.ini")));
        Assert.Equal(UserDxvkConf + "dxgi.deferSurfaceCreation = True\nd3d9.deferSurfaceCreation = True\n", File.ReadAllText(Path.Combine(fx.Root, "dxvk.conf")));
        Assert.Empty(Directory.EnumerateFiles(fx.Root, "dxgi_dxvk.dll", SearchOption.AllDirectories)); // no DXVK of RHI's own
        Assert.Null(Ini(Path.Combine(fx.Main, "ReShade.ini"), "PROXY", "ProxyLibrary"));
        Assert.Equal(0, fx.Requests.Count(url => url.EndsWith(RenoDxSourceEngine.AddonName64, StringComparison.Ordinal)));

        var removal = await fx.Service.RemoveAsync(fx.Game);

        Assert.True(removal.Success, removal.Message);
        Assert.Equal(MainIni, File.ReadAllText(Path.Combine(fx.Main, "ReShade.ini")));
        Assert.False(File.Exists(Path.Combine(fx.Main, "ReShade2.ini")));
        Assert.False(File.Exists(Path.Combine(fx.Main, RenoDxSourceEngine.AddonName32)));
        Assert.Equal(UserDxvkConf, File.ReadAllText(Path.Combine(fx.Root, "dxvk.conf")));
        Assert.True(File.Exists(Path.Combine(fx.Main, "d3d9.dll"))); // ReShade stays (its own row removes it)
    }

    [Fact]
    public async Task AnUpdate_ChangesNothingMore_AndRemovalStillPutsTheUsersFilesBack()
    {
        var fx = Fixture(gmod: false);
        File.WriteAllText(Path.Combine(fx.Root, "dxvk.conf"), UserDxvkConf);
        File.WriteAllText(Path.Combine(fx.Main, "ReShade2.ini"), "[GENERAL]\nmine=1\n"); // the user's own: kept

        Assert.True((await fx.Service.InstallAsync(fx.Game, [fx.Game.ExecutablePath!])).Success);
        var afterFirst = Snapshot(fx);
        var update = await fx.Service.InstallAsync(fx.Game, [fx.Game.ExecutablePath!]);

        Assert.True(update.Success, update.Message);
        Assert.Equal(afterFirst, Snapshot(fx));
        Assert.True((await fx.Service.RemoveAsync(fx.Game)).Success);
        Assert.Equal(UserDxvkConf, File.ReadAllText(Path.Combine(fx.Root, "dxvk.conf")));
        Assert.Equal("[GENERAL]\nmine=1\n", File.ReadAllText(Path.Combine(fx.Main, "ReShade2.ini")));
        Assert.Equal(MainIni, File.ReadAllText(Path.Combine(fx.Main, "ReShade.ini")));
    }

    [Fact]
    public async Task DxvkConfRhiWrote_GoesOnRemoval()
    {
        var fx = Fixture(gmod: false);

        Assert.True((await fx.Service.InstallAsync(fx.Game, [fx.Game.ExecutablePath!])).Success);
        Assert.True(File.Exists(Path.Combine(fx.Root, "dxvk.conf")));
        Assert.True((await fx.Service.RemoveAsync(fx.Game)).Success);

        Assert.False(File.Exists(Path.Combine(fx.Root, "dxvk.conf")));
    }

    [Fact]
    public async Task GarrysMod_GetsBothBuilds_AndRemovalTakesTheOtherBuildsInstallOut()
    {
        var fx = Fixture(gmod: true);
        var second = Path.Combine(fx.Root, "bin");

        var install = await fx.Service.InstallAsync(fx.Game, [fx.Game.ExecutablePath!]);

        Assert.True(install.Success, install.Message);
        Assert.Equal(Path.Combine(fx.Root, "bin", "win64"), fx.Main);
        Assert.True(File.Exists(Path.Combine(fx.Main, RenoDxSourceEngine.AddonName64)));
        Assert.Equal(fx.ReShade32, File.ReadAllBytes(Path.Combine(second, "d3d9.dll")));
        Assert.True(File.Exists(Path.Combine(second, RenoDxSourceEngine.AddonName32)));
        Assert.Equal("1", Ini(Path.Combine(second, "reshade.ini"), "GENERAL", "Disable"));
        Assert.Equal(".\\win64\\reshade-shaders\\Shaders\\**", Ini(Path.Combine(second, "reshade.ini"), "GENERAL", "EffectSearchPaths"));
        Assert.Null(Ini(Path.Combine(second, "ReShade2.ini"), "GENERAL", "Disable"));
        Assert.Equal(".\\win64\\reshade-shaders\\Shaders\\**", Ini(Path.Combine(second, "ReShade2.ini"), "GENERAL", "EffectSearchPaths"));

        Assert.True((await fx.Service.RemoveAsync(fx.Game)).Success);

        Assert.Equal(["engine.dll"], Directory.EnumerateFiles(second).Select(path => Path.GetFileName(path)).Order().ToArray());
        Assert.Equal(MainIni, File.ReadAllText(Path.Combine(fx.Main, "ReShade.ini")));
    }

    // Sol r2 S8: a config RHI wrote that the user customised since is theirs: removal keeps it (the unchanged ones go).
    [Fact]
    public async Task ConfigsTheUserCustomised_StayOnRemoval()
    {
        var fx = Fixture(gmod: true);
        var second = Path.Combine(fx.Root, "bin");
        Assert.True((await fx.Service.InstallAsync(fx.Game, [fx.Game.ExecutablePath!])).Success);
        var mine = File.ReadAllText(Path.Combine(fx.Main, "ReShade2.ini")) + "[EFFECTS]\nTechniques=Mine\n";
        File.WriteAllText(Path.Combine(fx.Main, "ReShade2.ini"), mine);
        File.AppendAllText(Path.Combine(second, "reshade.ini"), "[OVERLAY]\nTutorialProgress=4\n");
        var secondIni = File.ReadAllText(Path.Combine(second, "reshade.ini"));

        Assert.True((await fx.Service.RemoveAsync(fx.Game)).Success);

        Assert.Equal(mine, File.ReadAllText(Path.Combine(fx.Main, "ReShade2.ini")));
        Assert.Equal(secondIni, File.ReadAllText(Path.Combine(second, "reshade.ini")));
        Assert.False(File.Exists(Path.Combine(second, "ReShade2.ini"))); // unchanged: RHI's, removed
    }

    [Fact]
    public async Task GarrysMod_AFileRhiDidNotPlaceInTheOtherBuildsFolder_IsRefusedBeforeAnyDownload()
    {
        var fx = Fixture(gmod: true);
        File.WriteAllText(Path.Combine(fx.Root, "bin", "D3D9.dll"), "the user's own");

        var install = await fx.Service.InstallAsync(fx.Game, [fx.Game.ExecutablePath!]);

        Assert.False(install.Success);
        Assert.StartsWith(RenoDxSourceSetup.SecondFolderTakenPrefix, install.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(fx.Requests, url => url.Contains(".addon", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ARunnerWithoutDxvk_ReShadeUnderAnotherName_OrDx9Hdr_AreRefusedBeforeAnyDownload()
    {
        var noDxvk = Fixture(gmod: false, dxvk: false);
        Assert.Equal(RenoDxSourceSetup.NoDxvkMessage, (await noDxvk.Service.InstallAsync(noDxvk.Game, [noDxvk.Game.ExecutablePath!])).Message);

        var dxgi = Fixture(gmod: false, reShadeName: "dxgi.dll");
        Assert.Equal(RenoDxSourceSetup.NeedsReShadeAsD3d9Prefix + "dxgi.dll", (await dxgi.Service.InstallAsync(dxgi.Game, [dxgi.Game.ExecutablePath!])).Message);

        var hdr = Fixture(gmod: false);
        hdr.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(hdr.Game), GameName = hdr.Game.Name, Component = ManagedComponentKind.DxvkHdr,
            BinaryDirectory = hdr.Main, Files = [],
        });
        Assert.Equal(RenoDxSourceSetup.DxvkHdrMessage, (await hdr.Service.InstallAsync(hdr.Game, [hdr.Game.ExecutablePath!])).Message);

        foreach (var fx in new[] { noDxvk, dxgi, hdr })
        {
            Assert.DoesNotContain(fx.Requests, url => url.Contains(".addon", StringComparison.Ordinal));
            Assert.Equal(MainIni, File.ReadAllText(Path.Combine(fx.Main, "ReShade.ini")));
        }
    }

    [Fact]
    public async Task TheRemovalDryRun_ChangesNothing_AndSaysTheRemovalWouldGoAhead()
    {
        var fx = Fixture(gmod: true);
        File.WriteAllText(Path.Combine(fx.Root, "dxvk.conf"), UserDxvkConf);
        Assert.True((await fx.Service.InstallAsync(fx.Game, [fx.Game.ExecutablePath!])).Success);
        var before = Snapshot(fx);

        ComponentOperationResult? result = null;
        using (RemovalDryRun.Begin())
        {
            try { result = await fx.Service.RemoveAsync(fx.Game); }
            catch (RemovalDryRunStop) { }
            Assert.True(RemovalDryRun.Stops > 0);
        }

        Assert.True(result is null || result.Success, result?.Message);
        Assert.Equal(before, Snapshot(fx));
        Assert.NotNull(fx.Records.Find(fx.Game, ManagedComponentKind.RenoDX));
    }

    // ── fixture ────────────────────────────────────────────────────────────────────────────────────────────────

    private sealed record Fx(RenoDxDeploymentService Service, LinuxDeploymentRecordStore Records, DetectedGame Game, string Root, string Main,
        List<string> Requests, byte[] ReShade32);

    private Fx Fixture(bool gmod, bool dxvk = true, string reShadeName = "d3d9.dll")
    {
        var root = Directory.CreateDirectory(Path.Combine(_root, Guid.NewGuid().ToString("N"), gmod ? "GarrysMod" : "Counter-Strike Source")).FullName;
        var bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
        File.WriteAllText(Path.Combine(bin, "engine.dll"), "MZ");
        string exe, main;
        if (gmod)
        {
            PeArchitectureDetectorTests.WritePe(Path.Combine(root, "gmod.exe"), 0x014C);
            exe = Path.Combine(root, "gmod_win64.exe");
            PeArchitectureDetectorTests.WritePe(exe, 0x8664);
            main = Directory.CreateDirectory(Path.Combine(bin, "win64")).FullName;
            File.WriteAllText(Path.Combine(main, "engine.dll"), "MZ");
        }
        else
        {
            exe = Path.Combine(root, "hl2.exe");
            PeArchitectureDetectorTests.WritePe(exe, 0x014C);
            main = bin;
        }
        var prefix = Directory.CreateDirectory(Path.Combine(root, "..", "pfx")).FullName;
        var game = new DetectedGame
        {
            Name = gmod ? "Garry's Mod" : "Counter-Strike: Source", Source = "Steam", Runner = "Proton", InstallPath = root, BinaryDirectory = main,
            ExecutablePath = exe, PrefixPath = prefix, GraphicsApi = GraphicsApi.DirectX9,
        };
        RenoDxSourceSetupTests.WriteSystemD3d9(game, "system32", dxvk);
        RenoDxSourceSetupTests.WriteSystemD3d9(game, "syswow64", dxvk);
        var records = new LinuxDeploymentRecordStore(Path.Combine(root, "..", "records.json"));
        var reshade = Path.Combine(main, reShadeName);
        File.WriteAllText(reshade, "MZ ReShade crosire reshade.me");
        File.WriteAllText(Path.Combine(main, "ReShade.ini"), MainIni);
        records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.ReShade, BinaryDirectory = main,
            Version = "6.7.3", Files = [new LinuxDeployedFile { Path = reshade, Sha256 = FileHash.Sha256Hex(reshade) }],
        });
        var requests = new List<string>();
        var addon64 = Pe(0x8664, 120 * 1024);
        var addon32 = Pe(0x014C, 120 * 1024);
        var reShade32 = Pe(0x014C, 8 * 1024);
        var reShade32Path = Path.Combine(root, "..", "ReShade32.dll");
        File.WriteAllBytes(reShade32Path, reShade32);
        var http = new HttpClient(new Handler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            lock (requests) requests.Add(url);
            if (url == RenoDxSourceDatabaseService.LiveUrl)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(SourceDb, Encoding.UTF8, "application/json") };
            if (url == RenoDxSourceEngine.AddonUrl64) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(addon64) };
            if (url == RenoDxSourceEngine.AddonUrl32) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(addon32) };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        var catalog = new RenoDxCatalogService(http)
        {
            SourceDatabase = new RenoDxSourceDatabaseService(http, Path.Combine(root, "..", "source-db.json")),
        };
        var service = new RenoDxDeploymentService(http, records, catalog, Path.Combine(root, "..", "cache"))
        {
            SourceReShadeDll = (architecture, _) => Task.FromResult(architecture == PeArchitecture.X86 ? reShade32Path : throw new InvalidOperationException("64-bit not staged in this test")),
        };
        return new Fx(service, records, game, root, main, requests, reShade32);
    }

    private const string SourceDb = """[{ "Name": "Counter Strike: Source", "Status": "Done" }, { "Name": "Garry's Mod", "Status": "Done" }]""";

    private static string? Ini(string path, string section, string key)
    {
        var lines = File.ReadAllLines(path).ToList();
        return RenoDxSourceSetup.GetValue(lines, section, key);
    }

    private static string Snapshot(Fx fx)
        => string.Join("\n", Directory.EnumerateFiles(fx.Root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(path => Path.GetRelativePath(fx.Root, path) + "=" + FileHash.Sha256Hex(path)));

    private static byte[] Pe(ushort machine, int size)
    {
        var path = Path.Combine(Path.GetTempPath(), "rhi-source-pe-" + Guid.NewGuid().ToString("N"));
        try
        {
            PeArchitectureDetectorTests.WritePe(path, machine, size);
            return File.ReadAllBytes(path);
        }
        finally { File.Delete(path); }
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }
}
