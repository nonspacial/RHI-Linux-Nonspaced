using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// GitHub #5 (pedroribeiro1718), owner's decision: a game that ships its own LunarG Vulkan loader of its bitness (The Surge 2:
/// x64 <c>bin/vulkan-1.dll</c>, 1.1.70.0) keeps it and the layer uses it; the ReShade ⚙ switches to RHI's newer loader (the
/// game's kept as <c>vulkan-1.dll.original</c>) and back; removing ReShade always puts the game's loader back.
/// </summary>
public sealed partial class ReShadeChannelTests
{
    private const string SurgeLoaderVersion = "1.1.70.0";

    private (DetectedGame Game, LinuxDeploymentRecordStore Store, string Loader, byte[] Own) CreateGameWithItsOwnLoader(string name, bool x86Loader = false)
    {
        var (game, store) = CreateVulkanGame(name);
        var own = Path.Combine(game.BinaryDirectory!, "vulkan-1.dll");
        var bytes = LunarGHandler.Loader(x86: x86Loader, version: SurgeLoaderVersion);
        File.WriteAllBytes(own, bytes);
        return (game, store, own, bytes);
    }

    /// <summary>The PR's test: the game's loader is kept byte for byte, never fetched, never in RHI's record, left by removal.</summary>
    [Fact]
    public async Task VulkanLayer_Install_ReusesAGameProvidedLunarGLoader_AndRemovalLeavesItUntouched()
    {
        var (game, store, own, loader) = CreateGameWithItsOwnLoader("vk-game-loader");
        var handler = new LunarGHandler();
        var service = NewVulkanService(store, handler, Path.Combine(_root, "vk-game-loader-cache"));

        var installed = await service.InstallAsync(game, LayerOptions());

        Assert.True(installed.Success, installed.Message);
        Assert.Contains(ReShadeVulkanLayer.GameLoaderKeptNote, installed.Message, StringComparison.Ordinal);
        Assert.Equal(loader, File.ReadAllBytes(own));
        Assert.Equal(0, handler.ZipRequests);
        var record = store.Find(game, ManagedComponentKind.ReShade)!;
        Assert.DoesNotContain(record.Files, file => Path.GetFullPath(file.Path).Equals(Path.GetFullPath(own), StringComparison.Ordinal));
        Assert.DoesNotContain(ReShadeVulkanLayer.MetaLoaderVersion, record.Metadata.Keys);
        Assert.DoesNotContain(VerifiedDownload.Sha256KeyFor(ReShadeVulkanLayer.DownloadPartLoader), record.Metadata.Keys);
        Assert.Equal(new VulkanLoaderChoice(false, null), service.VulkanLoaderChoiceFor(game));

        var removed = await service.RemoveAsync(game);

        Assert.True(removed.Success, removed.Message);
        Assert.Equal(ReShadeVulkanLayer.RemovedGameLoaderKeptMessage, removed.Message);
        Assert.Equal(loader, File.ReadAllBytes(own));
    }

    /// <summary>A loader of the other bitness is not one the game can use: refused as before, nothing fetched or changed.</summary>
    [Fact]
    public async Task VulkanLayer_Install_RefusesAGameLoaderOfTheWrongBitness()
    {
        var (game, store, own, loader) = CreateGameWithItsOwnLoader("vk-game-loader-x86", x86Loader: true);
        var handler = new LunarGHandler();
        var service = NewVulkanService(store, handler, Path.Combine(_root, "vk-game-loader-x86-cache"));

        var result = await service.InstallAsync(game, LayerOptions());

        Assert.False(result.Success);
        Assert.Equal(ReShadeVulkanLayer.GameShipsLoaderPrefix + own, result.Message);
        Assert.Equal(loader, File.ReadAllBytes(own));
        Assert.Equal(0, handler.RequestCount);
        Assert.Null(store.Find(game, ManagedComponentKind.ReShade));
    }

    /// <summary>An update keeps using the game's loader (no loader download), whatever LunarG lists now.</summary>
    [Fact]
    public async Task VulkanLayer_Update_KeepsTheGamesLoader()
    {
        var (game, store, own, loader) = CreateGameWithItsOwnLoader("vk-game-loader-update");
        var handler = new LunarGHandler();
        var service = NewVulkanService(store, handler, Path.Combine(_root, "vk-game-loader-update-cache"));
        Assert.True((await service.InstallAsync(game, LayerOptions())).Success);
        handler.LatestVersion = "1.4.400.0";

        var updated = await service.UpdateAsync(game);

        Assert.True(updated.Success, updated.Message);
        Assert.Equal(loader, File.ReadAllBytes(own));
        Assert.Equal(0, handler.ZipRequests);
        Assert.True(ReShadeVulkanLayer.KeepsGameLoader(store.Find(game, ManagedComponentKind.ReShade)!));
    }

    /// <summary>A game loader that disappeared: the update puts RHI's in (nothing of the game's is left to keep); removal takes it.</summary>
    [Fact]
    public async Task VulkanLayer_Update_WhenTheGamesLoaderIsGone_PutsRhisLoaderIn()
    {
        var (game, store, own, _) = CreateGameWithItsOwnLoader("vk-game-loader-gone");
        var handler = new LunarGHandler();
        var service = NewVulkanService(store, handler, Path.Combine(_root, "vk-game-loader-gone-cache"));
        Assert.True((await service.InstallAsync(game, LayerOptions())).Success);
        File.Delete(own);

        var updated = await service.UpdateAsync(game);

        Assert.True(updated.Success, updated.Message);
        Assert.Contains(ReShadeVulkanLayer.LoaderRestoredNote, updated.Message, StringComparison.Ordinal);
        Assert.Equal(LunarGHandler.Loader(x86: false), File.ReadAllBytes(own));
        var record = store.Find(game, ManagedComponentKind.ReShade)!;
        Assert.False(ReShadeVulkanLayer.KeepsGameLoader(record));
        Assert.False(Assert.Single(record.Files, file => Path.GetFileName(file.Path) == "vulkan-1.dll").ExistedBeforeInstall);
        Assert.Null(service.VulkanLoaderChoiceFor(game));

        var removed = await service.RemoveAsync(game);
        Assert.Equal(ReShadeVulkanLayer.RemovedMessage, removed.Message);
        Assert.False(File.Exists(own));
    }

    /// <summary>The ⚙ switch: RHI's newest loader in, the game's as .original; back again; nothing of RHI's is left.</summary>
    [Fact]
    public async Task VulkanLoaderSwitch_ToRhisLoaderAndBack_KeepsTheGamesLoaderAsOriginal()
    {
        var (game, store, own, loader) = CreateGameWithItsOwnLoader("vk-loader-switch");
        var handler = new LunarGHandler();
        var service = NewVulkanService(store, handler, Path.Combine(_root, "vk-loader-switch-cache"));
        Assert.True((await service.InstallAsync(game, LayerOptions())).Success);

        var toRhi = await service.SetVulkanLoaderAsync(game, rhiLoader: true);

        Assert.True(toRhi.Success, toRhi.Message);
        Assert.Equal(ReShadeVulkanLayer.RhiLoaderInUsePrefix + "1.4.363.0", toRhi.Message);
        Assert.Equal(LunarGHandler.Loader(x86: false), File.ReadAllBytes(own));
        Assert.Equal(loader, File.ReadAllBytes(own + ".original"));
        var record = store.Find(game, ManagedComponentKind.ReShade)!;
        var entry = Assert.Single(record.Files, file => Path.GetFileName(file.Path) == "vulkan-1.dll");
        Assert.True(entry.ExistedBeforeInstall);
        Assert.Equal("1.4.363.0", record.Metadata[ReShadeVulkanLayer.MetaLoaderVersion]);
        Assert.False(ReShadeVulkanLayer.KeepsGameLoader(record));
        Assert.Equal(new VulkanLoaderChoice(true, "1.4.363.0"), service.VulkanLoaderChoiceFor(game));

        var back = await service.SetVulkanLoaderAsync(game, rhiLoader: false);

        Assert.True(back.Success, back.Message);
        Assert.Equal(ReShadeVulkanLayer.GameLoaderInUseMessage, back.Message);
        Assert.Equal(loader, File.ReadAllBytes(own));
        Assert.False(File.Exists(own + ".original"));
        record = store.Find(game, ManagedComponentKind.ReShade)!;
        Assert.DoesNotContain(record.Files, file => Path.GetFileName(file.Path) == "vulkan-1.dll");
        Assert.True(ReShadeVulkanLayer.KeepsGameLoader(record));
        Assert.DoesNotContain(ReShadeVulkanLayer.MetaLoaderVersion, record.Metadata.Keys);
        Assert.DoesNotContain(VerifiedDownload.Sha256KeyFor(ReShadeVulkanLayer.DownloadPartLoader), record.Metadata.Keys);
    }

    /// <summary>Removing ReShade while RHI's loader is in use puts the game's own back; an update first keeps its .original.</summary>
    [Fact]
    public async Task VulkanLoaderSwitch_RemovalAfterAnUpdate_PutsTheGamesLoaderBack()
    {
        var (game, store, own, loader) = CreateGameWithItsOwnLoader("vk-loader-switch-remove");
        var handler = new LunarGHandler();
        var service = NewVulkanService(store, handler, Path.Combine(_root, "vk-loader-switch-remove-cache"));
        Assert.True((await service.InstallAsync(game, LayerOptions())).Success);
        Assert.True((await service.SetVulkanLoaderAsync(game, rhiLoader: true)).Success);
        handler.LatestVersion = "1.4.400.0";
        var updated = await service.UpdateAsync(game);
        Assert.True(updated.Success, updated.Message);
        Assert.Equal(LunarGHandler.Loader(x86: false, version: "1.4.400.0"), File.ReadAllBytes(own));
        Assert.Equal(loader, File.ReadAllBytes(own + ".original"));
        Assert.True(Assert.Single(store.Find(game, ManagedComponentKind.ReShade)!.Files, file => Path.GetFileName(file.Path) == "vulkan-1.dll").ExistedBeforeInstall);

        var removed = await service.RemoveAsync(game);

        Assert.True(removed.Success, removed.Message);
        Assert.Equal(ReShadeVulkanLayer.RemovedGameLoaderBackMessage, removed.Message);
        Assert.Equal(loader, File.ReadAllBytes(own));
        Assert.False(File.Exists(own + ".original"));
        Assert.Null(store.Find(game, ManagedComponentKind.ReShade));
    }

    /// <summary>Refusals come before the first write: a .original RHI did not make, and a removal without the game's backup.</summary>
    [Fact]
    public async Task VulkanLoaderSwitch_RefusesBeforeAnyWrite()
    {
        var (game, store, own, loader) = CreateGameWithItsOwnLoader("vk-loader-switch-refuse");
        var handler = new LunarGHandler();
        var service = NewVulkanService(store, handler, Path.Combine(_root, "vk-loader-switch-refuse-cache"));
        Assert.True((await service.InstallAsync(game, LayerOptions())).Success);
        File.WriteAllText(own + ".original", "someone else's backup");

        var taken = await service.SetVulkanLoaderAsync(game, rhiLoader: true);

        Assert.False(taken.Success);
        Assert.Equal(ReShadeVulkanLayer.GameLoaderBackupTakenPrefix + own + ".original", taken.Message);
        Assert.Equal(loader, File.ReadAllBytes(own));
        Assert.Equal(0, handler.ZipRequests);
        File.Delete(own + ".original");

        Assert.True((await service.SetVulkanLoaderAsync(game, rhiLoader: true)).Success);
        var rhis = File.ReadAllBytes(own);
        File.Delete(own + ".original");

        var removal = await service.RemoveAsync(game);
        var back = await service.SetVulkanLoaderAsync(game, rhiLoader: false);

        Assert.False(removal.Success);
        Assert.Equal(ReShadeVulkanLayer.GameLoaderBackupMissingPrefix + own + ".original", removal.Message);
        Assert.False(back.Success);
        Assert.Equal(ReShadeVulkanLayer.GameLoaderBackupMissingPrefix + own + ".original", back.Message);
        Assert.Equal(rhis, File.ReadAllBytes(own));
        Assert.NotNull(store.Find(game, ManagedComponentKind.ReShade));
    }

    /// <summary>A switch that fails after the game's loader moved is rolled back both ways: files and record as they were.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VulkanLoaderSwitch_FailingMidWay_IsRolledBack(bool journaled)
    {
        var (game, store, own, loader) = CreateGameWithItsOwnLoader($"vk-loader-switch-fail-{journaled}");
        var journal = journaled ? new DeploymentJournal(Path.Combine(_root, $"vk-loader-switch-fail-{journaled}-journal")) : null;
        var service = NewVulkanService(store, new LunarGHandler(), Path.Combine(_root, $"vk-loader-switch-fail-{journaled}-cache"), journal: journal);
        Assert.True((await service.InstallAsync(game, LayerOptions())).Success);
        var before = LinuxDeploymentRecordStore.Clone(store.Find(game, ManagedComponentKind.ReShade)!);
        service.AfterGameLoaderMovedForTesting = () => throw new IOException("disk full");

        var toRhi = await service.SetVulkanLoaderAsync(game, rhiLoader: true);

        Assert.False(toRhi.Success);
        Assert.StartsWith(ReShadeVulkanLayer.LoaderSwitchFailedMessage, toRhi.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("disk full", toRhi.Message, StringComparison.Ordinal);
        Assert.Equal(loader, File.ReadAllBytes(own));
        Assert.False(File.Exists(own + ".original"));
        Assert.True(ReShadeVulkanLayer.KeepsGameLoader(store.Find(game, ManagedComponentKind.ReShade)!));
        Assert.Equal(before.Files.Count, store.Find(game, ManagedComponentKind.ReShade)!.Files.Count);

        service.AfterGameLoaderMovedForTesting = null;
        Assert.True((await service.SetVulkanLoaderAsync(game, rhiLoader: true)).Success);
        var rhis = File.ReadAllBytes(own);
        service.AfterGameLoaderMovedForTesting = () => throw new IOException("disk full");

        var back = await service.SetVulkanLoaderAsync(game, rhiLoader: false);

        Assert.False(back.Success);
        Assert.Equal(rhis, File.ReadAllBytes(own));
        Assert.Equal(loader, File.ReadAllBytes(own + ".original"));
        Assert.Equal(new VulkanLoaderChoice(true, "1.4.363.0"), service.VulkanLoaderChoiceFor(game));
    }

    /// <summary>No choice where the game has no loader of its own (RHI's loader is the only one) or ReShade is a DLL.</summary>
    [Fact]
    public async Task VulkanLoaderSwitch_IsNotOfferedWithoutTheGamesOwnLoader()
    {
        var (game, store) = CreateVulkanGame("vk-loader-switch-none");
        var service = NewVulkanService(store, new LunarGHandler(), Path.Combine(_root, "vk-loader-switch-none-cache"));
        Assert.Null(service.VulkanLoaderChoiceFor(game));
        Assert.Equal(ReShadeVulkanLayer.LoaderSwitchNeedsLayerMessage, (await service.SetVulkanLoaderAsync(game, true)).Message);
        Assert.True((await service.InstallAsync(game, LayerOptions())).Success);

        Assert.Null(service.VulkanLoaderChoiceFor(game));
        Assert.Equal(ReShadeVulkanLayer.LoaderSwitchNotOfferedMessage, (await service.SetVulkanLoaderAsync(game, false)).Message);
    }
}
