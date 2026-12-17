using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// w15/gh-prs fix round 1 (GitHub #5): S2/C2, RHI's loader is in use when Steam's Verify integrity puts the game's own back,
/// or a game update brings a newer one; S3, two changes to the layer at once; C6, never a native Linux game.
/// </summary>
public sealed partial class ReShadeChannelTests
{
    public enum LoaderReplacement { SteamVerify, GameUpdate }
    public enum LoaderStep { Removal, SwitchBack, Update }

    private async Task<(DetectedGame Game, LinuxDeploymentRecordStore Store, ReShadeDeploymentService Service, LunarGHandler Handler, string Loader, byte[] Own)>
        SwitchedToRhisLoaderAsync(string name)
    {
        var (game, store, own, bytes) = CreateGameWithItsOwnLoader(name);
        var handler = new LunarGHandler();
        var service = NewVulkanService(store, handler, Path.Combine(_root, name + "-cache"));
        Assert.True((await service.InstallAsync(game, LayerOptions())).Success);
        Assert.True((await service.SetVulkanLoaderAsync(game, rhiLoader: true)).Success);
        return (game, store, service, handler, own, bytes);
    }

    [Theory]
    [InlineData(LoaderReplacement.SteamVerify, LoaderStep.Removal)]
    [InlineData(LoaderReplacement.SteamVerify, LoaderStep.SwitchBack)]
    [InlineData(LoaderReplacement.SteamVerify, LoaderStep.Update)]
    [InlineData(LoaderReplacement.GameUpdate, LoaderStep.Removal)]
    [InlineData(LoaderReplacement.GameUpdate, LoaderStep.SwitchBack)]
    [InlineData(LoaderReplacement.GameUpdate, LoaderStep.Update)]
    public async Task RhisLoaderReplacedByTheGame_IsNeverOverwritten(LoaderReplacement replacement, LoaderStep step)
    {
        var (game, store, service, handler, loader, original) = await SwitchedToRhisLoaderAsync($"vk-replaced-{replacement}-{step}");
        var newer = LunarGHandler.Loader(x86: false, version: "1.2.198.0");
        File.WriteAllBytes(loader, replacement == LoaderReplacement.SteamVerify ? original : newer);
        var current = File.ReadAllBytes(loader);
        Assert.Equal(new VulkanLoaderChoice(false, null), service.VulkanLoaderChoiceFor(game)); // the ⚙ says what is there

        handler.LatestVersion = "1.4.400.0";
        var result = step switch
        {
            LoaderStep.Removal => await service.RemoveAsync(game),
            LoaderStep.SwitchBack => await service.SetVulkanLoaderAsync(game, rhiLoader: false),
            _ => await service.UpdateAsync(game),
        };

        Assert.True(result.Success, result.Message);
        Assert.Equal(current, File.ReadAllBytes(loader)); // the game's file, as the game left it
        // Fix round 2 S4: vulkan-1.dll.original is always free afterwards; the game's earlier loader, after a game update, is
        // RHI's own file beside it (removal deletes it, and says where it was).
        var archive = loader + ReShadeVulkanLayer.EarlierLoaderSuffix;
        Assert.False(File.Exists(loader + ".original"));
        Assert.Equal(replacement == LoaderReplacement.GameUpdate && step != LoaderStep.Removal, File.Exists(archive));
        if (File.Exists(archive)) Assert.Equal(original, File.ReadAllBytes(archive));
        if (step == LoaderStep.Removal)
        {
            Assert.Equal(replacement == LoaderReplacement.SteamVerify ? ReShadeVulkanLayer.RemovedGameLoaderBackMessage
                    : ReShadeVulkanLayer.RemovedGameLoaderKeptMessage + ReShadeVulkanLayer.EarlierLoaderRemovedNotePrefix + loader + ".original.",
                result.Message);
            Assert.Null(store.Find(game, ManagedComponentKind.ReShade));
            return;
        }
        var record = store.Find(game, ManagedComponentKind.ReShade)!;
        Assert.True(ReShadeVulkanLayer.KeepsGameLoader(record));
        Assert.Null(ReShadeVulkanLayer.RhiLoaderFile(record));
        Assert.Equal(new VulkanLoaderChoice(false, null), service.VulkanLoaderChoiceFor(game));
        // The update and the switch-back both say what happened to the game's loader (S4: and where the earlier one went).
        var note = replacement == LoaderReplacement.SteamVerify ? ReShadeVulkanLayer.GameLoaderBackNote : ReShadeVulkanLayer.GameLoaderNewerNotePrefix + archive + ".";
        Assert.StartsWith(ReShadeVulkanLayer.GameLoaderInUseMessage + note, result.Message, StringComparison.Ordinal);
        Assert.Equal(replacement == LoaderReplacement.GameUpdate, ReShadeVulkanLayer.EarlierLoaderFile(record) is not null);
    }

    /// <summary>A vulkan-1.dll that is neither RHI's loader nor a loader at all: removal and switching back refuse, nothing changes.</summary>
    [Fact]
    public async Task RhisLoaderReplacedByAnUnknownFile_IsRefusedBeforeAnyWrite()
    {
        var (game, store, service, _, loader, original) = await SwitchedToRhisLoaderAsync("vk-replaced-unknown");
        File.WriteAllText(loader, "someone else's file");

        var removal = await service.RemoveAsync(game);
        var back = await service.SetVulkanLoaderAsync(game, rhiLoader: false);

        Assert.Equal(ReShadeVulkanLayer.GameLoaderChangedMessage, removal.Message);
        Assert.Equal(ReShadeVulkanLayer.GameLoaderChangedMessage, back.Message);
        Assert.Equal("someone else's file", File.ReadAllText(loader));
        Assert.Equal(original, File.ReadAllBytes(loader + ".original"));
        Assert.NotNull(store.Find(game, ManagedComponentKind.ReShade));
    }

    /// <summary>S3: a second switch (or a removal) while one is under way is refused; the first finishes as it would alone.</summary>
    [Fact]
    public async Task LoaderSwitch_WhileAnotherIsUnderWay_IsRefused()
    {
        var (game, store, own, loader) = CreateGameWithItsOwnLoader("vk-loader-concurrent");
        var service = NewVulkanService(store, new LunarGHandler(), Path.Combine(_root, "vk-loader-concurrent-cache"));
        Assert.True((await service.InstallAsync(game, LayerOptions())).Success);
        ComponentOperationResult? second = null, removal = null;
        service.AfterGameLoaderMovedForTesting = () =>
        {
            second = service.SetVulkanLoaderAsync(game, rhiLoader: false).GetAwaiter().GetResult();
            removal = service.RemoveAsync(game).GetAwaiter().GetResult();
        };

        var first = await service.SetVulkanLoaderAsync(game, rhiLoader: true);

        Assert.True(first.Success, first.Message);
        Assert.Equal(ReShadeVulkanLayer.LayerBusyMessage, second!.Message);
        Assert.Equal(ReShadeVulkanLayer.LayerBusyMessage, removal!.Message);
        Assert.Equal(loader, File.ReadAllBytes(own + ".original"));
        Assert.Equal(new VulkanLoaderChoice(true, "1.4.363.0"), service.VulkanLoaderChoiceFor(game));
    }

    /// <summary>C6: a native Linux game is never offered the choice and never switched.</summary>
    [Fact]
    public async Task LoaderSwitch_RefusesANativeLinuxGame()
    {
        var (game, store, own, loader) = CreateGameWithItsOwnLoader("vk-loader-native");
        var service = NewVulkanService(store, new LunarGHandler(), Path.Combine(_root, "vk-loader-native-cache"));
        Assert.True((await service.InstallAsync(game, LayerOptions())).Success);
        game.Runner = GameRunners.NativeLinux;

        Assert.Null(service.VulkanLoaderChoiceFor(game));
        var switched = await service.SetVulkanLoaderAsync(game, rhiLoader: true);
        Assert.False(switched.Success);
        // Refused as a game without the layer, never "the game has no Vulkan loader of its own" (it has, and a native one).
        Assert.Equal(ReShadeVulkanLayer.LoaderSwitchNeedsLayerMessage, switched.Message);
        Assert.Equal(loader, File.ReadAllBytes(own));
        Assert.False(File.Exists(own + ".original"));
    }
}
