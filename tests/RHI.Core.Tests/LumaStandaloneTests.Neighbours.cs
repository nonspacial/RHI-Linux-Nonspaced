using System.Net;
using System.Security.Cryptography;
using System.Text;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Paths;

namespace RHI.Core.Tests;

/// <summary>
/// #355 r1 C2 (upstream 2.9.6.4: "other components keep off dxgi.dll there"): while standalone Luma is the game's dxgi.dll,
/// every RHI component that can take that name refuses it or takes another, and Luma's file stays as it is. Each test
/// installs standalone Luma for real, so it is Luma's own record that keeps the others off.
/// OptiScaler and RTX Encore have their tests beside their own fixtures (OptiScalerDeploymentServiceTests.DllNameChoice,
/// RtxEncoreDeploymentServiceTests), seeded with the record Luma writes (<see cref="StandaloneLumaHoldsDxgi_OnItsRecord"/>).
/// </summary>
public sealed partial class LumaStandaloneTests
{
    [Fact]
    public async Task StandaloneLumaHoldsDxgi_OnItsRecord()
    {
        var fx = await WithStandaloneLumaAsync();

        var record = fx.Records.Find(fx.Game, ManagedComponentKind.LumaFramework)!;
        Assert.True(LumaFrameworkDeploymentService.IsStandalone(record));
        Assert.Contains(record.Files, file => file.Path == Path.Combine(fx.Bin, "dxgi.dll"));
        Assert.Equal(LinuxManagedComponentService.DisplayDependencyName(ManagedComponentKind.LumaFramework),
            ExtraDllNames.Owners(fx.Records, fx.Game, ManagedComponentKind.Dlssg2030Unlock)["dxgi.dll"]);
    }

    [Fact]
    public async Task CustomDll_CannotTakeLumasDxgi()
    {
        var fx = await WithStandaloneLumaAsync();
        var folder = Path.Combine(fx.Root, "custom-dlls");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "Mine.dll"), CustomDllDeploymentServiceTests.Dll(0x8664, 0x5C));
        var service = new CustomDllDeploymentService(fx.Records, new WineDllOverrideService(), folder);

        var result = await service.InstallAsync(fx.Game, "Mine.dll", "dxgi.dll");

        Assert.False(result.Success);
        Assert.StartsWith(CustomDllDeploymentService.NameHeldPrefix, result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("dxgi.dll", service.FreeNames(fx.Game), StringComparer.OrdinalIgnoreCase);
        AssertLumaKeepsDxgi(fx);
    }

    [Fact]
    public async Task AsiLoader_CannotTakeLumasDxgi()
    {
        var fx = await WithStandaloneLumaAsync();
        using var http = new HttpClient(new NoNetwork());
        var service = new UltimateAsiLoaderDeploymentService(http, fx.Records, new WineDllOverrideService(), Path.Combine(fx.Root, "ual-cache"));

        var result = await service.InstallAsync(fx.Game, "dxgi.dll");

        Assert.False(result.Success);
        Assert.Contains("already owned by another RHI-managed component", result.Message, StringComparison.Ordinal);
        Assert.Null(fx.Records.Find(fx.Game, ManagedComponentKind.UltimateAsiLoader));
        AssertLumaKeepsDxgi(fx);
    }

    [Fact]
    public async Task Extras_CannotTakeLumasDxgi_AndTheirListsMarkItAsLumas()
    {
        var fx = await WithStandaloneLumaAsync();
        var game = fx.Game;
        game.GraphicsApi = GraphicsApi.DirectX12;
        foreach (var name in new[] { "nvngx_dlssg.dll", "sl.interposer.dll" }) File.WriteAllBytes(Path.Combine(fx.Bin, name), Pe(4096, name));
        using var http = new HttpClient(new NoNetwork());
        var overrides = new WineDllOverrideService();
        var luma = LinuxManagedComponentService.DisplayDependencyName(ManagedComponentKind.LumaFramework);

        var fg2030 = await new Dlssg2030UnlockDeploymentService(http, fx.Records, overrides,
            new Dlssg2030PreferenceStore(Path.Combine(fx.Root, "fg2030.json")), Path.Combine(fx.Root, "fg2030-cache")).InstallAsync(game, proxyName: "dxgi.dll");
        var mfg = await new Rtx40MfgStandaloneDeploymentService(http, fx.Records, overrides,
            new Rtx40MfgPreferenceStore(Path.Combine(fx.Root, "mfg.json")), Path.Combine(fx.Root, "mfg-cache")).InstallAsync(game, "dxgi.dll");
        var enabler = await new StandaloneDlssEnablerDeploymentService(http, fx.Records, overrides,
            new StandaloneDlssEnablerPreferenceStore(Path.Combine(fx.Root, "de.json")), Path.Combine(fx.Root, "de-cache")).InstallAsync(game, "dxgi.dll");

        foreach (var result in new[] { fg2030, mfg, enabler })
        {
            Assert.False(result.Success);
            Assert.Contains("dxgi.dll já pertence a outro componente gerenciado pelo RHI", result.Message, StringComparison.Ordinal);
        }
        foreach (var kind in ExtraDllNames.Extras)
            Assert.Equal(luma, ExtraDllNames.Options(fx.Records, game, kind, ["dxgi.dll", "winmm.dll"], current: null)
                .Single(option => option.Name == "dxgi.dll").BlockedBy);
        AssertLumaKeepsDxgi(fx);
    }

    [Fact]
    public async Task DisplayCommander_GoesInAsAReShadeAddon_AndNeverTouchesLumasDxgi()
    {
        // On Linux Display Commander is only a ReShade add-on (upstream can also put it under a DLL name; RHI Linux never does).
        var fx = await WithStandaloneLumaAsync();
        var payload = Pe(600 * 1024, "Display Commander add-on");
        var digest = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var json = $$"""
            { "tag_name": "v0.15.9.3468", "name": "v0.15.9.3468", "body": "",
              "assets": [ { "name": "zzz_display_commander.addon64", "browser_download_url": "https://github.com/rhi-tests/dc", "digest": "sha256:{{digest}}" } ] }
            """;
        using var http = new HttpClient(new Answer(request => request.RequestUri!.Host.Contains("api.github", StringComparison.OrdinalIgnoreCase)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) }));
        var service = new GitHubReShadeAddonDeploymentService(http, fx.Records, cacheDir: Path.Combine(fx.Root, "dc-cache"), definition: new GitHubReShadeAddonDefinition(
            ManagedComponentKind.DisplayCommander, "Display Commander", "https://api.github.com/repos/rhi-tests/dc/releases/latest",
            "zzz_display_commander.addon64", "zzz_display_commander.addon32", 500 * 1024, ManagedComponentKind.ReLimiter))
        {
            ReShadeFound = _ => true, // ReShade is ReShade64.dll beside Luma
        };

        var result = await service.InstallAsync(fx.Game);

        Assert.True(result.Success, result.Message);
        var files = fx.Records.Find(fx.Game, ManagedComponentKind.DisplayCommander)!.Files.Select(file => Path.GetFileName(file.Path)).ToArray();
        Assert.Contains("zzz_display_commander.addon64", files);
        Assert.DoesNotContain(files, name => name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
        AssertLumaKeepsDxgi(fx);
    }

    [Fact]
    public async Task Dx9Translation_AndDxvkHdr_NeverMoveIntoLumasDxgi()
    {
        // Linux has no DXVK install of its own (Proton brings DXVK). What can put a DLL under dxgi.dll is the DirectX 9
        // translation (it moves RHI's ReShade there); DX9 HDR writes only d3d9.dll and dxvk.conf, and moves only a ReShade
        // that is d3d9.dll. Standalone Luma itself refuses a DirectX 9 game (StandaloneDx9Message); this is a game whose API
        // was changed to DirectX 9 afterwards.
        var fx = await WithStandaloneLumaAsync();
        var game = fx.Game;
        game.GraphicsApi = GraphicsApi.DirectX9;
        var overrides = new WineDllOverrideService();

        var translation = await Assert.ThrowsAnyAsync<InvalidOperationException>(
            () => new Dx9TranslationReShadeCoordinator(fx.Records, overrides).MigrateAsync(game));
        Assert.StartsWith(Dx9TranslationReShadeCoordinator.NeedsReShadeAsD3d9Prefix, translation.Message, StringComparison.Ordinal);

        using var http = new HttpClient(new NoNetwork());
        var cache = Path.Combine(fx.Root, "rs-cache");
        var reshade = new ReShadeDeploymentService(http, new TransactionalFileDeploymentService(), fx.Records, overrides,
            new NoExtractor(), cache, new ReShadeShaderPackService(http, Path.Combine(cache, "shader-packs"), customRoot: Path.Combine(cache, "custom-shaders")));
        var dxvk = await new DxvkHdrDeploymentService(http, fx.Records, overrides, reshade, cacheDir: Path.Combine(cache, "dxvk-hdr")).InstallAsync(game);

        Assert.False(dxvk.Success);
        Assert.StartsWith(ReShadeDeploymentService.DxvkHdrReShadeNamePrefix, dxvk.Message, StringComparison.Ordinal);
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.DxvkHdr));
        AssertLumaKeepsDxgi(fx);
    }

    // ── helpers ────────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<Fx> WithStandaloneLumaAsync()
    {
        var fx = Fixture(withReShade: true);
        File.WriteAllText(Path.Combine(fx.Bin, "ReShade.ini"), "[GENERAL]\nPresetPath=x\n");
        var install = await fx.Service.InstallLocalPackageAsync(fx.Game, fx.Zip(Standalone()));
        Assert.True(install.Success, install.Message);
        Assert.Equal(LumaBytes, File.ReadAllBytes(Path.Combine(fx.Bin, "dxgi.dll")));
        return fx;
    }

    private static void AssertLumaKeepsDxgi(Fx fx)
    {
        Assert.Equal(LumaBytes, File.ReadAllBytes(Path.Combine(fx.Bin, "dxgi.dll")));
        Assert.Equal(["dxgi.dll"], Directory.EnumerateFiles(fx.Bin).Select(path => Path.GetFileName(path))
            .Where(name => name.StartsWith("dxgi", StringComparison.OrdinalIgnoreCase)).ToArray());
    }

    private sealed class Answer(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(answer(request));
    }

    private sealed class NoExtractor : IReShadeArchiveExtractor
    {
        public Task ExtractDllsAsync(string setupExe, string outputDirectory, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("no ReShade download in this test");
    }
}
