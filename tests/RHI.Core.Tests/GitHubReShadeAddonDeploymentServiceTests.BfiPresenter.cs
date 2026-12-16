using System.Net;
using System.Security.Cryptography;
using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Hdr;

namespace RHI.Core.Tests;

// #360: BFI Presenter's DX add-on per game, from the release's DX zip (upstream 2.9.6.10 BfiPresenterService.InstallDx).
public sealed partial class GitHubReShadeAddonDeploymentServiceTests
{
    private (GitHubReShadeAddonDeploymentService Service, LinuxDeploymentRecordStore Records, HttpClient Http, byte[] Addon64, byte[] Addon32) BfiFixture(string name)
    {
        var addon64 = MakePePayload(300 * 1024);
        var addon32 = MakeForeignPePayload(280 * 1024);
        var zip = MakeZipPayload(("BFIPresenter/BFIPresenter.addon64", addon64), ("BFIPresenter/BFIPresenter.addon32", addon32),
            ("BFIPresenter/BFIPresenter.example.ini", "[BFI]\n"u8.ToArray()), ("BFIPresenter/README.md", "# BFI"u8.ToArray()));
        var digest = Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant();
        // The release also carries the Vulkan package, the Manager and the guide: only the DX zip matches.
        var json = System.Text.Json.JsonSerializer.Serialize(new
        {
            tag_name = "v.1.0.71", name = "v.1.0.71", body = "",
            assets = new object[]
            {
                new { name = "BFIPresenter-Vulkan-v1.0.71.zip", browser_download_url = "https://github.com/rhi-tests/bfi-vk" },
                new { name = "BFIPresenterManager-v1.3.22.zip", browser_download_url = "https://github.com/rhi-tests/bfi-manager" },
                new { name = "BFIPresenter-DX-v1.0.71.zip", browser_download_url = "https://github.com/rhi-tests/bfi-dx", digest = "sha256:" + digest },
            }
        });
        var http = new HttpClient(new FakeHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.Contains("api.github", StringComparison.OrdinalIgnoreCase)) return JsonResponse(json);
            return url.EndsWith("bfi-dx", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        var records = new LinuxDeploymentRecordStore(Path.Combine(_root, name + "-records.json"));
        var service = new GitHubReShadeAddonDeploymentService(http, records, LinuxManagedComponentService.BfiPresenterDefinition,
            Path.Combine(CacheDir, name + "-bfi"));
        return (service, records, http, addon64, addon32);
    }

    // r4 S8: an archive's add-on is placed only while the extracted payload holds the bytes this install took from the
    // verified zip; one replaced in the cache meanwhile is refused and the game is left as it was.
    [Fact]
    public async Task BfiPresenter_ExtractedPayloadReplacedBeforeInstalling_IsRefused_AndTheGameIsUnchanged()
    {
        var (service, records, http, _, _) = BfiFixture("bfi-payload-swap");
        using var _ = http;
        var game = CreateGame();
        WriteFakeReShade(Path.Combine(game.BinaryDirectory!, "dxgi.dll"));
        service.AfterDownloadForTesting = () =>
        {
            File.WriteAllBytes(Path.Combine(CacheDir, "bfi-payload-swap-bfi", "1.0.71-BFIPresenter.addon64"), MakePePayload(310 * 1024));
            return Task.CompletedTask;
        };

        var result = await service.InstallAsync(game);

        Assert.False(result.Success);
        Assert.Equal(GitHubReShadeAddonDeploymentService.PayloadChangedMessage, result.Message);
        Assert.False(File.Exists(Path.Combine(game.BinaryDirectory!, "BFIPresenter.addon64")));
        Assert.Null(records.Find(game, ManagedComponentKind.BfiPresenter));
    }

    // r4 S8: a later install takes the extracted payload from the cache (its stamp re-verified) and is held to it too.
    [Fact]
    public async Task BfiPresenter_ReinstallFromTheExtractedCache_PlacesThePayload_AndASwapThereIsRefused()
    {
        var (service, records, http, addon64, _) = BfiFixture("bfi-payload-cached");
        using var _ = http;
        var game = CreateGame();
        WriteFakeReShade(Path.Combine(game.BinaryDirectory!, "dxgi.dll"));
        var addon = Path.Combine(game.BinaryDirectory!, "BFIPresenter.addon64");
        Assert.True((await service.InstallAsync(game)).Success);
        Assert.True((await service.RemoveAsync(game)).Success);

        var again = await service.InstallAsync(game); // from the stamped extracted payload
        Assert.True(again.Success, again.Message);
        Assert.Equal(addon64, File.ReadAllBytes(addon));
        Assert.True((await service.RemoveAsync(game)).Success);

        service.AfterDownloadForTesting = () =>
        {
            File.WriteAllBytes(Path.Combine(CacheDir, "bfi-payload-cached-bfi", "1.0.71-BFIPresenter.addon64"), MakePePayload(310 * 1024));
            return Task.CompletedTask;
        };
        var swapped = await service.InstallAsync(game);
        Assert.Equal(GitHubReShadeAddonDeploymentService.PayloadChangedMessage, swapped.Message);
        Assert.False(File.Exists(addon));
        Assert.Null(records.Find(game, ManagedComponentKind.BfiPresenter));
    }

    [Fact]
    public async Task BfiPresenter_InstallsTheDxAddOnOfTheGamesBitness_BesideReShade_AndRemovalKeepsItsIni()
    {
        var (service, records, http, addon64, addon32) = BfiFixture("bfi-install");
        using var _ = http;
        var game = CreateGame();
        WriteFakeReShade(Path.Combine(game.BinaryDirectory!, "dxgi.dll"));

        var result = await service.InstallAsync(game);

        Assert.True(result.Success, result.Message);
        var addon = Path.Combine(game.BinaryDirectory!, "BFIPresenter.addon64");
        Assert.Equal(addon64, File.ReadAllBytes(addon));
        Assert.False(File.Exists(Path.Combine(game.BinaryDirectory!, "BFIPresenter.addon32")));
        var record = records.Find(game, ManagedComponentKind.BfiPresenter)!;
        Assert.Equal("1.0.71", record.Version); // upstream's "v.1.0.71" tag
        Assert.Equal([addon], record.Files.Select(f => f.Path));

        // The add-on writes BFIPresenter.ini on its first start: the user's settings stay when it is removed.
        File.WriteAllText(Path.Combine(game.BinaryDirectory!, "BFIPresenter.ini"), "[BFI]\nGain=1.0\n");
        Assert.True((await service.RemoveAsync(game)).Success);
        Assert.False(File.Exists(addon));
        Assert.True(File.Exists(Path.Combine(game.BinaryDirectory!, "BFIPresenter.ini")));
        Assert.Null(records.Find(game, ManagedComponentKind.BfiPresenter));

        // A 32-bit game gets the .addon32 from the same zip.
        var old = CreateGame();
        WritePeExecutable(old.ExecutablePath!, 0x014C);
        WriteFakeReShade(Path.Combine(old.BinaryDirectory!, "d3d9.dll"));
        Assert.True((await service.InstallAsync(old)).Success);
        Assert.Equal(addon32, File.ReadAllBytes(Path.Combine(old.BinaryDirectory!, "BFIPresenter.addon32")));
    }

    [Fact]
    public async Task BfiPresenter_NeverStacksOnACopyItDidntPlace_AndNeedsReShade()
    {
        var (service, records, http, _, _) = BfiFixture("bfi-foreign");
        using var _h = http;
        var game = CreateGame();

        var noReShade = await service.InstallAsync(game);
        Assert.False(noReShade.Success);
        Assert.Contains("Install ReShade with full add-on support before BFI Presenter", noReShade.Message);

        WriteFakeReShade(Path.Combine(game.BinaryDirectory!, "dxgi.dll"));
        File.WriteAllBytes(Path.Combine(game.BinaryDirectory!, "BFIPresenter.addon64"), MakeForeignPePayload(300 * 1024)); // the add-on list's copy
        var foreign = await service.InstallAsync(game);
        Assert.False(foreign.Success);
        Assert.Contains("External BFI Presenter installation detected", foreign.Message);
        Assert.Null(records.Find(game, ManagedComponentKind.BfiPresenter));
    }

    [Theory]
    [InlineData(GraphicsApi.Vulkan, LinuxManagedComponentService.BfiPresenterVulkanMessage)]
    [InlineData(GraphicsApi.DirectX8, LinuxManagedComponentService.BfiPresenterDx8Message)]
    [InlineData(GraphicsApi.DirectX10, LinuxManagedComponentService.BfiPresenterDx10Message)]
    [InlineData(GraphicsApi.OpenGL, LinuxManagedComponentService.BfiPresenterOpenGlMessage)]
    [InlineData(GraphicsApi.DirectX12, null)]
    [InlineData(GraphicsApi.DirectX11, null)]
    [InlineData(GraphicsApi.DirectX9, null)]
    public void BfiPresenter_RoutesAsUpstreamsDxAddOn_TheVulkanLayerIsNotPorted(GraphicsApi api, string? refusal)
    {
        var records = new LinuxDeploymentRecordStore(Path.Combine(_root, "bfi-route-records.json"));
        var service = new LinuxManagedComponentService(
            records: records, reshade: null!, addonManager: null!, renodx: null!, renodxUpgrade: null!, optiscaler: null!,
            relimiter: null!, displayCommander: null!, mfgAdaUnlock: null!, dlssg2030: null!, dlssEnablerStandalone: null!,
            rtx40Mfg: null!, dlss5Feeder: null!, dlss5Bridge: null!, d3dCompilerTools: null!, ultimateAsiLoader: null!,
            shortFuse: null!, dofFix: null!, reFramework: null!, lumaFramework: null!, lumaPolicy: null!);
        var game = CreateGame();
        game.GraphicsApi = api;

        Assert.Equal(refusal, service.BfiPresenterRefusal(game));
        if (api == GraphicsApi.OpenGL)
        {
            service.NvidiaGpu = () => new NvidiaGpuFacts(true, false, "NVIDIA GeForce RTX 4080");
            Assert.Null(service.BfiPresenterRefusal(game));
        }
        if (refusal is null)
        {
            // DX9 HDR's DXVK would need the Vulkan layer.
            records.Upsert(new LinuxDeploymentRecord
            {
                GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.DxvkHdr,
                BinaryDirectory = game.BinaryDirectory!, Version = "1"
            });
            Assert.Equal(LinuxManagedComponentService.BfiPresenterDxvkHdrMessage, service.BfiPresenterRefusal(game));
        }
        game.Runner = "Native Linux";
        Assert.Equal(LinuxManagedComponentService.BfiPresenterNativeMessage, service.BfiPresenterRefusal(game));
    }

    [Fact]
    public async Task BfiPresenter_InAVulkanGame_IsRefusedBeforeReShadeIsInstalledForIt()
    {
        var records = new LinuxDeploymentRecordStore(Path.Combine(_root, "bfi-first-records.json"));
        var service = new LinuxManagedComponentService(
            records: records, reshade: null!, addonManager: null!, renodx: null!, renodxUpgrade: null!, optiscaler: null!,
            relimiter: null!, displayCommander: null!, mfgAdaUnlock: null!, dlssg2030: null!, dlssEnablerStandalone: null!,
            rtx40Mfg: null!, dlss5Feeder: null!, dlss5Bridge: null!, d3dCompilerTools: null!, ultimateAsiLoader: null!,
            shortFuse: null!, dofFix: null!, reFramework: null!, lumaFramework: null!, lumaPolicy: null!);
        var (bfi, _, http, _, _) = BfiFixture("bfi-first");
        using var _h = http;
        service.BfiPresenter = bfi;
        var game = CreateGame();
        game.GraphicsApi = GraphicsApi.Vulkan;

        var result = await service.InstallAsync(game, ManagedComponentKind.BfiPresenter, []); // ReShade's service is null: never reached

        Assert.False(result.Success);
        Assert.Equal(LinuxManagedComponentService.BfiPresenterVulkanMessage, result.Message);
        Assert.DoesNotContain(Directory.EnumerateFiles(game.BinaryDirectory!), f => !f.EndsWith(".exe", StringComparison.Ordinal));
    }

    // r1 S4: a game that stopped qualifying (now DirectX 10, or DX9 HDR added) is never updated: the check names the
    // reason, Update All leaves it alone, and the update itself is refused before its first write.
    [Fact]
    public async Task BfiPresenter_InAGameThatNoLongerQualifies_IsNeitherCheckedNorUpdated()
    {
        var (bfi, records, http, addon64, _) = BfiFixture("bfi-update-refused");
        using var _h = http;
        var service = new LinuxManagedComponentService(
            records: records, reshade: null!, addonManager: null!, renodx: null!, renodxUpgrade: null!, optiscaler: null!,
            relimiter: null!, displayCommander: null!, mfgAdaUnlock: null!, dlssg2030: null!, dlssEnablerStandalone: null!,
            rtx40Mfg: null!, dlss5Feeder: null!, dlss5Bridge: null!, d3dCompilerTools: null!, ultimateAsiLoader: null!,
            shortFuse: null!, dofFix: null!, reFramework: null!, lumaFramework: null!, lumaPolicy: null!) { BfiPresenter = bfi };
        var game = CreateGame();
        WriteFakeReShade(Path.Combine(game.BinaryDirectory!, "dxgi.dll"));
        Assert.True((await bfi.InstallAsync(game)).Success);
        var record = records.Find(game, ManagedComponentKind.BfiPresenter)!;
        record.Version = "1.0.70"; // an update would be offered
        records.Upsert(record);
        game.GraphicsApi = GraphicsApi.DirectX10;

        var check = await service.CheckManagedUpdateAsync(game, ManagedComponentKind.BfiPresenter, []);
        var update = await service.UpdateManagedAsync(game, ManagedComponentKind.BfiPresenter, []);
        var all = await new LinuxUpdateAllService(records, service, new BfiNeverRunning()).RunAsync([game], _ => [], LinuxUpdateRunMode.Manual);

        Assert.False(check.UpdateAvailable);
        Assert.True(check.CouldNotCheck && check.LocalReason);
        Assert.Equal(LinuxManagedComponentService.BfiPresenterDx10Message, check.Message);
        Assert.False(update.Success);
        Assert.Equal(LinuxManagedComponentService.BfiPresenterDx10Message, update.Message);
        var item = Assert.Single(all.Items);
        Assert.True(item.Unchecked && item.LocalReason, item.Message);
        Assert.Equal("1.0.70", records.Find(game, ManagedComponentKind.BfiPresenter)!.Version);
        Assert.Equal(addon64, File.ReadAllBytes(Path.Combine(game.BinaryDirectory!, "BFIPresenter.addon64")));
    }

    // r1 R8: BFI Presenter's "v." prefix is the only tag shape that reads differently from before.
    [Theory]
    [InlineData("v.1.0.71", "1.0.71")]
    [InlineData("v4.1.15", "4.1.15")]
    [InlineData("V3.3.5", "3.3.5")]
    [InlineData("vv1.2", "1.2")]
    [InlineData(".hidden", ".hidden")]
    [InlineData("renodx-dlss-SF-8.5.0-rc5", "renodx-dlss-SF-8.5.0-rc5")]
    [InlineData("v1.0.3-hotfix", "1.0.3-hotfix")]
    [InlineData("nightly", "nightly")]
    public void ReleaseTagVersion_OnlyBfisVDotPrefixIsNew(string tag, string version)
    {
        Assert.Equal(version, GitHubReleaseAssetResolver.ReleaseTagVersion(tag));
        if (!tag.StartsWith("v.", StringComparison.OrdinalIgnoreCase)) Assert.Equal(tag.TrimStart('v', 'V'), version); // as before #360
    }

    [Fact]
    public void BfiPresenter_IsLeftOutOfTheAddOnList_AndReservedFromCustomImports()
    {
        Assert.Contains("bfi-presenter", ReShadeAddonManagerService.PickerHiddenIds);
        Assert.True(ReShadeAddonManagerService.IsReservedCustomFileName("BFIPresenter.addon64"));
        Assert.Contains(ManagedComponentKind.BfiPresenter, LinuxUpdateAllService.SupportedComponents);
    }

    private sealed class BfiNeverRunning : IGameRunningProbe
    {
        public bool IsRunning(DetectedGame game) => false;
    }
}
