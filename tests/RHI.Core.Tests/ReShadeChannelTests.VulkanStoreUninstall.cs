using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// Council r2 (should 6): after the game's store uninstalled it (its folder gone), a Vulkan layer that switched in RHI's
/// loader has nothing to put back: Remove takes the prefix side (the registration, the layer's files there) and the record
/// away. While the game's folder is there, a missing loader with no backup is still refused.
/// </summary>
public sealed partial class ReShadeChannelTests
{
    [Fact]
    public async Task VulkanLayer_WithRhisLoaderSwitchedIn_IsRemoved_AfterTheStoreUninstalledTheGame()
    {
        var (game, store, own, _) = CreateGameWithItsOwnLoader("vk-store-uninstalled");
        var service = NewVulkanService(store, new LunarGHandler(), Path.Combine(_root, "vk-store-uninstalled-cache"));
        var systemBefore = File.ReadAllBytes(Path.Combine(game.PrefixPath!, "system.reg"));
        Assert.True((await service.InstallAsync(game, LayerOptions())).Success);
        Assert.True((await service.SetVulkanLoaderAsync(game, rhiLoader: true)).Success);
        Assert.Contains("ImplicitLayers", File.ReadAllText(Path.Combine(game.PrefixPath!, "system.reg")), StringComparison.Ordinal);

        Directory.Delete(game.InstallPath, recursive: true); // the store's uninstall

        var removed = await service.RemoveAsync(game);

        Assert.True(removed.Success, removed.Message);
        Assert.Equal(systemBefore, File.ReadAllBytes(Path.Combine(game.PrefixPath!, "system.reg")));
        Assert.False(Directory.Exists(LayerFolder(game)));
        Assert.Null(store.Find(game, ManagedComponentKind.ReShade));
        Assert.False(File.Exists(own));
    }

    [Fact]
    public async Task VulkanLayer_WithRhisLoaderGoneButTheFolderThere_IsStillRefused()
    {
        var (game, store, own, _) = CreateGameWithItsOwnLoader("vk-loader-gone-folder-there");
        var service = NewVulkanService(store, new LunarGHandler(), Path.Combine(_root, "vk-loader-gone-folder-there-cache"));
        Assert.True((await service.InstallAsync(game, LayerOptions())).Success);
        Assert.True((await service.SetVulkanLoaderAsync(game, rhiLoader: true)).Success);
        File.Delete(own);
        File.Delete(own + ".original");

        var removed = await service.RemoveAsync(game);

        Assert.False(removed.Success);
        Assert.Equal(ReShadeVulkanLayer.GameLoaderBackupMissingPrefix + own + ".original", removed.Message);
        Assert.NotNull(store.Find(game, ManagedComponentKind.ReShade));
    }
}
