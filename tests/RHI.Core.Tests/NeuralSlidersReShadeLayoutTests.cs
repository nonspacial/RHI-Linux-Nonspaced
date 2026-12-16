using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// w15/nr-optiscaler r1 S1 (#369): DLSS 5 Neural Sliders goes beside ReShade however RHI installed it — as a DLL, as
/// <c>ReShade64.asi</c> (Load ReShade as ASI, or ShortFuse's auto-config) and as the Vulkan layer — and is refused over the
/// No Addons build, which can't load add-ons. Built on ReShade installs made by RHI's own ReShade service.
/// </summary>
internal static class NeuralSlidersLayouts
{
    public const string Url = "https://github.com/speedlemur/dlss5-neural-sliders/releases/download/v0.2/renodx-dlss5sliders.addon64";
    public static readonly byte[] Addon = CacheForeignFileRejectionTests.Pe(0x8664, 64 * 1024, 9);

    public static HttpClient Http() => new(new Handler());

    private sealed class Handler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url == LinuxManagedComponentService.NeuralSlidersReleasesApi)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new[]
                    {
                        new { tag_name = "v0.2", draft = false, prerelease = false, assets = new[]
                        {
                            new { name = LinuxManagedComponentService.NeuralSlidersAddonFileName, browser_download_url = Url,
                                  digest = "sha256:" + Convert.ToHexString(SHA256.HashData(Addon)).ToLowerInvariant() }
                        } }
                    }), Encoding.UTF8, "application/json")
                });
            return Task.FromResult(url == Url
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Addon) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    /// <summary>A managed service over <paramref name="reshade"/> with the Neural Sliders add-on and one method recorded.</summary>
    public static LinuxManagedComponentService Managed(LinuxDeploymentRecordStore records, ReShadeDeploymentService reshade, DetectedGame game)
    {
        var managed = new LinuxManagedComponentService(records, reshade: reshade, addonManager: null!, renodx: null!, renodxUpgrade: null!,
            optiscaler: null!, relimiter: null!, displayCommander: null!, mfgAdaUnlock: null!, dlssg2030: null!,
            dlssEnablerStandalone: null!, rtx40Mfg: null!, dlss5Feeder: null!, dlss5Bridge: null!, d3dCompilerTools: null!,
            ultimateAsiLoader: null!, shortFuse: null!, dofFix: null!, reFramework: null!, lumaFramework: null!, lumaPolicy: null!)
        {
            NeuralSliders = new GitHubReShadeAddonDeploymentService(Http(), records, LinuxManagedComponentService.NeuralSlidersDefinition),
        };
        records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.GitcUplift,
            BinaryDirectory = game.BinaryDirectory!, Version = "2.0.0", Files = []
        });
        return managed;
    }
}

public sealed partial class DllNameRenameTests
{
    [Fact]
    public async Task NeuralSliders_InstallsBesideAReShadeLoadedAsAsi()
    {
        var fx = Fixture("sliders-asi");
        Assert.True((await fx.Service.InstallAsync(fx.Game, new ReShadeInstallOptions { ManageIni = false })).Success);
        Assert.True((await fx.Service.SetAsiModeAsync(fx.Game, true)).Success);
        Assert.False(File.Exists(Path.Combine(fx.Bin, "dxgi.dll")));
        var managed = NeuralSlidersLayouts.Managed(fx.Records, fx.Service, fx.Game);

        Assert.Null(managed.NeuralSlidersRefusal(fx.Game));
        var on = await managed.SetNeuralSlidersAsync(fx.Game, true);

        Assert.True(on.Success, on.Message);
        Assert.Equal(NeuralSlidersLayouts.Addon, File.ReadAllBytes(Path.Combine(fx.Bin, LinuxManagedComponentService.NeuralSlidersAddonFileName)));
        Assert.True((await managed.SetNeuralSlidersAsync(fx.Game, false)).Success);
    }

    [Fact]
    public async Task NeuralSliders_IsRefusedOverTheNoAddonsBuild()
    {
        var fx = Fixture("sliders-noaddons");
        Assert.True((await fx.Service.InstallAsync(fx.Game, new ReShadeInstallOptions { ManageIni = false })).Success);
        var reShade = fx.Records.Find(fx.Game, ManagedComponentKind.ReShade)!;
        reShade.Metadata["ReShade.Channel"] = ReShadeChannel.NoAddons.ToString();
        fx.Records.Upsert(reShade);
        var managed = NeuralSlidersLayouts.Managed(fx.Records, fx.Service, fx.Game);

        Assert.StartsWith(ReShadeDeploymentService.NoAddonsBlocksAddonPrefix, managed.NeuralSlidersRefusal(fx.Game));
        Assert.False((await managed.SetNeuralSlidersAsync(fx.Game, true)).Success);
        Assert.False(File.Exists(Path.Combine(fx.Bin, LinuxManagedComponentService.NeuralSlidersAddonFileName)));
    }
}

public sealed partial class ReShadeChannelTests
{
    [Fact]
    public async Task NeuralSliders_InstallsBesideTheVulkanLayer()
    {
        var (game, store) = CreateVulkanGame("sliders-vk");
        var service = NewVulkanService(store, new LunarGHandler(), Path.Combine(_root, "sliders-vk-cache"));
        Assert.True((await service.InstallAsync(game, LayerOptions())).Success);
        Assert.False(File.Exists(Path.Combine(game.BinaryDirectory!, "dxgi.dll")));
        var managed = NeuralSlidersLayouts.Managed(store, service, game);

        Assert.Null(managed.NeuralSlidersRefusal(game));
        var on = await managed.SetNeuralSlidersAsync(game, true);

        Assert.True(on.Success, on.Message);
        Assert.True(File.Exists(Path.Combine(game.BinaryDirectory!, LinuxManagedComponentService.NeuralSlidersAddonFileName)));
    }
}
