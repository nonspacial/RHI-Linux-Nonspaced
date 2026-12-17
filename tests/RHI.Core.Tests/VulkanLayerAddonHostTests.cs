using System.Net;
using System.Text;
using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// GitHub #6 (pedroribeiro1718), finished: everywhere an add-on can go, RHI's Vulkan-layer ReShade (its record, no DLL beside
/// the game) is a ReShade host, through the one shared <see cref="ReShadeDeploymentService.ReShadeAddonHostFound"/>:
/// the Shaders/Add-ons manager, a dropped add-on, RenoDX Upgrade. A game with no ReShade in any form is still refused.
/// </summary>
internal static class VulkanLayerReShade
{
    /// <summary>Saves RHI's Vulkan-layer ReShade record for <paramref name="game"/> (the layer itself lives in the prefix).</summary>
    public static void Record(LinuxDeploymentRecordStore store, DetectedGame game) => store.Upsert(new LinuxDeploymentRecord
    {
        GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.ReShade,
        BinaryDirectory = game.BinaryDirectory!,
        Metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [ReShadeVulkanLayer.MetaPath] = ReShadeVulkanLayer.PathValue },
    });
}

public sealed class VulkanLayerAddonHostTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rhi-vulkan-addon-host-" + Guid.NewGuid().ToString("N"));

    public VulkanLayerAddonHostTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private DetectedGame Game(string name)
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        PeArchitectureDetectorTests.WritePe(Path.Combine(bin, "Game.exe"), 0x8664, 64 * 1024);
        return new DetectedGame
        {
            Name = name, Source = "Steam", SteamAppId = 4242, InstallPath = bin, BinaryDirectory = bin,
            ExecutablePath = Path.Combine(bin, "Game.exe"), Runner = "Proton",
        };
    }

    /// <summary>The Shaders/Add-ons manager puts the chosen add-on beside the game when ReShade is the Vulkan layer.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddonManager_TakesTheVulkanLayerAsReShade(bool layer)
    {
        var game = Game("manager-" + layer);
        var custom = Directory.CreateDirectory(Path.Combine(_root, "custom-" + layer)).FullName;
        File.WriteAllBytes(Path.Combine(custom, "Alpha.addon64"), CacheForeignFileRejectionTests.Pe(0x8664, 4096, 1));
        var store = new LinuxDeploymentRecordStore(Path.Combine(_root, $"manager-{layer}-records.json"));
        if (layer) VulkanLayerReShade.Record(store, game);
        using var http = new HttpClient(new RouteHandler(req => req.RequestUri?.AbsoluteUri == ReShadeAddonManagerService.AddonsIniUrl
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[01]\nPackageName=Generic\n", Encoding.UTF8) }
            : req.RequestUri?.AbsoluteUri == "https://manifest.test/manifest.json"
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"version\":2}", Encoding.UTF8) }
                : new HttpResponseMessage(HttpStatusCode.NotFound)));
        var manifest = new UpstreamRhiManifestService(http, "https://manifest.test/manifest.json", null, Path.Combine(_root, $"manifest-{layer}.json"));
        var service = new ReShadeAddonManagerService(http, manifest, Path.Combine(_root, $"addon-cache-{layer}"), custom,
            Path.Combine(_root, $"state-{layer}", "addon-manager.json"), store);

        var result = await service.ApplySelectionAsync(game, ["custom-Alpha"]);

        Assert.Equal(layer, result.Success);
        Assert.Equal(layer, File.Exists(Path.Combine(game.BinaryDirectory!, "Alpha.addon64")));
    }

    /// <summary>A dropped add-on is offered to a Vulkan-layer game (the drop dialog lists only games where this is null).</summary>
    [Fact]
    public void DroppedAddon_IsOfferedToAVulkanLayerGame()
    {
        var game = Game("dropped");
        var store = new LinuxDeploymentRecordStore(Path.Combine(_root, "dropped-records.json"));
        var managed = new LinuxManagedComponentService(store, reshade: null!, addonManager: null!, renodx: null!, renodxUpgrade: null!,
            optiscaler: null!, relimiter: null!, displayCommander: null!, mfgAdaUnlock: null!, dlssg2030: null!,
            dlssEnablerStandalone: null!, rtx40Mfg: null!, dlss5Feeder: null!, dlss5Bridge: null!, d3dCompilerTools: null!,
            ultimateAsiLoader: null!, shortFuse: null!, dofFix: null!, reFramework: null!, lumaFramework: null!, lumaPolicy: null!);
        Assert.Equal(LinuxManagedComponentService.DroppedAddonNeedsReShadeMessage, managed.DroppedAddonRefusal(game));

        VulkanLayerReShade.Record(store, game);

        Assert.Null(managed.DroppedAddonRefusal(game));
    }

    private sealed class RouteHandler(Func<HttpRequestMessage, HttpResponseMessage> route) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(route(request));
    }
}
