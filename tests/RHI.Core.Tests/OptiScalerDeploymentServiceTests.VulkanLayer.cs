using System.Security.Cryptography;
using System.Text;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// Fix round 1 C1/S1 (GitHub #7): RHI's Vulkan-layer ReShade lists a <c>ReShade64.dll</c> too, in the prefix's
/// <c>ProgramData\RHI-Linux\ReShadeVulkan</c>, but it is no ReShade chained to OptiScaler. Removing OptiScaler beside it
/// moved that DLL into the game as OptiScaler's name, repointed ReShade's record and took over its Wine override.
/// </summary>
public sealed partial class OptiScalerDeploymentServiceTests
{
    private static async Task<LinuxDeploymentRecord> SeedVulkanLayerAsync(DetectedGame game, LinuxDeploymentRecordStore store)
    {
        var folder = Path.Combine(game.PrefixPath!, "drive_c", "ProgramData", "RHI-Linux", "ReShadeVulkan", "game");
        Directory.CreateDirectory(folder);
        var dll = Path.Combine(folder, "ReShade64.dll");
        var bytes = new byte[300_000];
        Encoding.ASCII.GetBytes("MZ ReShade reshade.me crosire").CopyTo(bytes, 0);
        File.WriteAllBytes(dll, bytes);
        var manifest = Path.Combine(folder, "ReShade64.json");
        File.WriteAllText(manifest, "{\"layer\":{\"library_path\":\".\\\\ReShade64.dll\",\"name\":\"VK_LAYER_reshade\"}}");
        var ini = Path.Combine(game.BinaryDirectory!, "ReShade.ini");
        File.WriteAllText(ini, "[GENERAL]\n");
        var wineOverride = await new WineDllOverrideService().EnsureNativeBuiltinAsync(null, game.PrefixPath!, "vulkan-1", "Game.exe");
        static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
        var record = new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.ReShade,
            BinaryDirectory = game.BinaryDirectory!, Version = "6.9.0", WineOverride = wineOverride,
            Files =
            [
                new LinuxDeployedFile { Path = dll, Sha256 = Sha(dll) },
                new LinuxDeployedFile { Path = manifest, Sha256 = Sha(manifest) },
                new LinuxDeployedFile { Path = ini, Sha256 = Sha(ini), AllowUserChanges = true },
            ],
            Metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [ReShadeVulkanLayer.MetaPath] = ReShadeVulkanLayer.PathValue, [ReShadeVulkanLayer.MetaGameLoader] = "1",
            },
        };
        store.Upsert(record);
        return record;
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task VulkanLayerReShade_IsNoChainedReShade_EitherInstallOrder_EitherRemovalFirst(bool layerFirst, bool reShadeRemovedFirst)
    {
        var (game, store) = CreateGame($"layer-chain-{layerFirst}-{reShadeRemovedFirst}", GraphicsApi.Vulkan);
        game.GraphicsApis = [GraphicsApi.Vulkan];
        var (managed, _) = ManagedWithChoice(store, CreatePackage($"layer-chain-{layerFirst}-{reShadeRemovedFirst}-package"), "layer-chain");
        LinuxDeploymentRecord? seeded = layerFirst ? await SeedVulkanLayerAsync(game, store) : null;
        var installed = await managed.InstallOptiScalerAsync(game, OptiScalerVariant.Stable, nightlyBuild: null);
        Assert.True(installed.Success, installed.Message);
        seeded ??= await SeedVulkanLayerAsync(game, store);
        var layerDll = seeded.Files[0].Path;
        var layerBytes = File.ReadAllBytes(layerDll);
        var userRegBefore = File.ReadAllText(Path.Combine(game.PrefixPath!, "user.reg"));
        Assert.DoesNotContain("LoadReshade=true", File.ReadAllText(Path.Combine(game.BinaryDirectory!, "OptiScaler.ini")), StringComparison.OrdinalIgnoreCase);

        if (reShadeRemovedFirst)
        {
            var reShade = await managed.RemoveAsync(game, ManagedComponentKind.ReShade);
            Assert.True(reShade.Success, reShade.Message);
            Assert.True(BinarySignatureInspector.LooksLikeOptiScaler(Path.Combine(game.BinaryDirectory!, "winmm.dll")));
        }

        var optiScaler = await managed.RemoveAsync(game, ManagedComponentKind.OptiScaler);

        Assert.True(optiScaler.Success, optiScaler.Message);
        Assert.False(File.Exists(Path.Combine(game.BinaryDirectory!, "winmm.dll")));
        Assert.False(File.Exists(Path.Combine(game.BinaryDirectory!, "ReShade64.dll")));
        if (reShadeRemovedFirst) return;
        Assert.Equal(layerBytes, File.ReadAllBytes(layerDll)); // the layer's DLL stays where its manifest points
        var after = store.Find(game, ManagedComponentKind.ReShade)!;
        Assert.Equal(seeded.Files.Select(f => f.Path), after.Files.Select(f => f.Path));
        Assert.Equal("vulkan-1", after.WineOverride!.DllName);
        Assert.Contains("\"vulkan-1\"=\"native,builtin\"", File.ReadAllText(Path.Combine(game.PrefixPath!, "user.reg")), StringComparison.Ordinal);
        Assert.Contains("\"vulkan-1\"=\"native,builtin\"", userRegBefore, StringComparison.Ordinal);
    }
}
