using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// w15/gh-prs fix round 2 (GitHub #5): S4, after a game update the game's earlier loader moves out of
/// <c>vulkan-1.dll.original</c> to RHI's own file, so switching to RHI's loader works again; S5, a different Vulkan loader
/// counts as the game's newer one only when its file version is newer than the kept one's; anything else is refused.
/// </summary>
public sealed partial class ReShadeChannelTests
{
    public enum NotNewerLoader { Older, EqualButDifferent, Unreadable }

    /// <summary>S4: a game update, then ReShade's update, then RHI's loader again, then back, then removal.</summary>
    [Fact]
    public async Task GameUpdate_ThenReShadeUpdate_ThenSwitchToRhi_AndBack_ThenRemoval()
    {
        var (game, store, service, handler, loader, original) = await SwitchedToRhisLoaderAsync("vk-s4-cycle");
        var newer = LunarGHandler.Loader(x86: false, version: "1.2.198.0");
        File.WriteAllBytes(loader, newer);
        var archive = loader + ReShadeVulkanLayer.EarlierLoaderSuffix;
        handler.LatestVersion = "1.4.400.0";

        var updated = await service.UpdateAsync(game);
        Assert.True(updated.Success, updated.Message);
        Assert.StartsWith(ReShadeVulkanLayer.GameLoaderInUseMessage + ReShadeVulkanLayer.GameLoaderNewerNotePrefix + archive + ".", updated.Message, StringComparison.Ordinal);
        Assert.Equal(original, File.ReadAllBytes(archive));
        Assert.False(File.Exists(loader + ".original"));

        var toRhi = await service.SetVulkanLoaderAsync(game, rhiLoader: true);
        Assert.True(toRhi.Success, toRhi.Message);
        Assert.Equal(newer, File.ReadAllBytes(loader + ".original"));
        Assert.NotEqual(newer, File.ReadAllBytes(loader));
        Assert.Equal(new VulkanLoaderChoice(true, "1.4.400.0"), service.VulkanLoaderChoiceFor(game));

        var back = await service.SetVulkanLoaderAsync(game, rhiLoader: false);
        Assert.True(back.Success, back.Message);
        Assert.Equal(newer, File.ReadAllBytes(loader));
        Assert.False(File.Exists(loader + ".original"));
        Assert.Equal(original, File.ReadAllBytes(archive)); // still RHI's, still recorded
        Assert.NotNull(ReShadeVulkanLayer.EarlierLoaderFile(store.Find(game, ManagedComponentKind.ReShade)!));

        var removed = await service.RemoveAsync(game);
        Assert.True(removed.Success, removed.Message);
        Assert.Equal(ReShadeVulkanLayer.RemovedGameLoaderKeptMessage + ReShadeVulkanLayer.EarlierLoaderRemovedNotePrefix + archive + ".", removed.Message);
        Assert.Equal(newer, File.ReadAllBytes(loader));
        Assert.False(File.Exists(archive));
        Assert.Null(store.Find(game, ManagedComponentKind.ReShade));
    }

    /// <summary>S4: a game update, then straight to RHI's loader: the earlier loader is archived, and the line says both.</summary>
    [Fact]
    public async Task GameUpdate_ThenSwitchToRhi_ArchivesTheEarlierLoader_AndSaysBoth()
    {
        var (game, _, service, handler, loader, original) = await SwitchedToRhisLoaderAsync("vk-s4-straight");
        var newer = LunarGHandler.Loader(x86: false, version: "1.2.198.0");
        File.WriteAllBytes(loader, newer);
        var archive = loader + ReShadeVulkanLayer.EarlierLoaderSuffix;
        handler.LatestVersion = "1.4.400.0";

        var toRhi = await service.SetVulkanLoaderAsync(game, rhiLoader: true);

        Assert.True(toRhi.Success, toRhi.Message);
        Assert.Equal(ReShadeVulkanLayer.GameLoaderInUseMessage + ReShadeVulkanLayer.GameLoaderNewerNotePrefix + archive + ". "
            + ReShadeVulkanLayer.RhiLoaderInUsePrefix + "1.4.400.0", toRhi.Message);
        Assert.Equal(original, File.ReadAllBytes(archive));
        Assert.Equal(newer, File.ReadAllBytes(loader + ".original"));
    }

    /// <summary>S4: the archive's place taken by a file RHI did not make: refused before the first write.</summary>
    [Fact]
    public async Task GameUpdate_ArchiveTakenByAnotherFile_IsRefusedBeforeAnyWrite()
    {
        var (game, store, service, _, loader, original) = await SwitchedToRhisLoaderAsync("vk-s4-taken");
        var newer = LunarGHandler.Loader(x86: false, version: "1.2.198.0");
        File.WriteAllBytes(loader, newer);
        var archive = loader + ReShadeVulkanLayer.EarlierLoaderSuffix;
        File.WriteAllText(archive, "the user's");

        var back = await service.SetVulkanLoaderAsync(game, rhiLoader: false);

        Assert.Equal(ReShadeVulkanLayer.EarlierLoaderTakenPrefix + archive, back.Message);
        Assert.Equal("the user's", File.ReadAllText(archive));
        Assert.Equal(original, File.ReadAllBytes(loader + ".original"));
        Assert.NotNull(ReShadeVulkanLayer.RhiLoaderFile(store.Find(game, ManagedComponentKind.ReShade)!));
    }

    /// <summary>
    /// Fix round 4 S7 (Sol's sequence): RHI's loader, a game update, back (the earlier loader archived), RHI's loader again, a
    /// second game update, and RHI's archive unreadable. Every change refuses with a fixed line before any write; the archive,
    /// the files and the record stay as they are.
    /// </summary>
    [Fact]
    public async Task SecondGameUpdate_WithAnUnreadableArchive_IsRefusedBeforeAnyWrite()
    {
        var (game, store, service, handler, loader, original) = await SwitchedToRhisLoaderAsync("vk-s7");
        File.WriteAllBytes(loader, LunarGHandler.Loader(x86: false, version: "1.2.198.0"));
        Assert.True((await service.SetVulkanLoaderAsync(game, rhiLoader: false)).Success);
        handler.LatestVersion = "1.4.400.0";
        Assert.True((await service.SetVulkanLoaderAsync(game, rhiLoader: true)).Success);
        var second = LunarGHandler.Loader(x86: false, version: "1.3.250.0");
        File.WriteAllBytes(loader, second);
        var archive = loader + ReShadeVulkanLayer.EarlierLoaderSuffix;
        var kept = File.ReadAllBytes(loader + ".original");
        var recordBefore = System.Text.Json.JsonSerializer.Serialize(store.Find(game, ManagedComponentKind.ReShade));
        File.SetUnixFileMode(archive, UnixFileMode.None);
        try
        {
            foreach (var result in new[]
                     {
                         await service.SetVulkanLoaderAsync(game, rhiLoader: false),
                         await service.SetVulkanLoaderAsync(game, rhiLoader: true),
                         await service.UpdateAsync(game),
                         await service.RemoveAsync(game),
                     })
            {
                Assert.False(result.Success);
                Assert.Equal(ReShadeVulkanLayer.ModifiedFilePrefix + archive, result.Message);
            }
        }
        finally
        {
            File.SetUnixFileMode(archive, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        Assert.Equal(original, File.ReadAllBytes(archive));
        Assert.Equal(second, File.ReadAllBytes(loader));
        Assert.Equal(kept, File.ReadAllBytes(loader + ".original"));
        Assert.Equal(recordBefore, System.Text.Json.JsonSerializer.Serialize(store.Find(game, ManagedComponentKind.ReShade)));
    }

    /// <summary>S7: the update's check of the layer's own files: one RHI cannot read is refused with the fixed line, never thrown.</summary>
    [Fact]
    public async Task Update_WithAnUnreadableLayerFile_IsRefusedBeforeAnyWrite()
    {
        var (game, store, service, handler, _, _) = await SwitchedToRhisLoaderAsync("vk-s7-update");
        var layerDll = ProxyPayloadLocator.ReShadePayload(store.Find(game, ManagedComponentKind.ReShade)!)!.Path;
        var recordBefore = System.Text.Json.JsonSerializer.Serialize(store.Find(game, ManagedComponentKind.ReShade));
        handler.LatestVersion = "1.4.400.0";
        File.SetUnixFileMode(layerDll, UnixFileMode.None);
        ComponentOperationResult updated;
        try { updated = await service.UpdateAsync(game); }
        finally { File.SetUnixFileMode(layerDll, UnixFileMode.UserRead | UnixFileMode.UserWrite); }

        Assert.False(updated.Success);
        Assert.Equal(ReShadeVulkanLayer.ModifiedFilePrefix + layerDll, updated.Message);
        Assert.Equal(recordBefore, System.Text.Json.JsonSerializer.Serialize(store.Find(game, ManagedComponentKind.ReShade)));
    }

    public enum UnreadableLoaderFile { CurrentLoader, KeptOriginal }

    /// <summary>
    /// Fix round 3 S6: a vulkan-1.dll (a replacement of RHI's) or a vulkan-1.dll.original (beside the game's own, back after
    /// Steam's Verify) that cannot be read is changed outside RHI: the ⚙ says so and every change is refused, never thrown.
    /// </summary>
    [Theory]
    [InlineData(UnreadableLoaderFile.CurrentLoader)]
    [InlineData(UnreadableLoaderFile.KeptOriginal)]
    public async Task UnreadableLoaderFile_IsChangedOutsideRhi_AndEveryChangeIsRefused(UnreadableLoaderFile which)
    {
        var (game, store, service, handler, loader, original) = await SwitchedToRhisLoaderAsync("vk-s6-" + which);
        File.WriteAllBytes(loader, which == UnreadableLoaderFile.CurrentLoader ? LunarGHandler.Loader(x86: false, version: "1.3.0.0") : original);
        var locked = which == UnreadableLoaderFile.CurrentLoader ? loader : loader + ".original";
        var recordBefore = System.Text.Json.JsonSerializer.Serialize(store.Find(game, ManagedComponentKind.ReShade));
        handler.LatestVersion = "1.4.400.0";
        File.SetUnixFileMode(locked, UnixFileMode.None);
        try
        {
            Assert.Equal(new VulkanLoaderChoice(false, null, ChangedOutsideRhi: true), service.VulkanLoaderChoiceFor(game));
            foreach (var result in new[]
                     {
                         await service.RemoveAsync(game),
                         await service.SetVulkanLoaderAsync(game, rhiLoader: false),
                         await service.SetVulkanLoaderAsync(game, rhiLoader: true),
                         await service.UpdateAsync(game),
                     })
            {
                Assert.False(result.Success);
                Assert.Equal(ReShadeVulkanLayer.GameLoaderChangedMessage, result.Message);
            }
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        Assert.Equal(original, File.ReadAllBytes(loader + ".original"));
        Assert.Equal(recordBefore, System.Text.Json.JsonSerializer.Serialize(store.Find(game, ManagedComponentKind.ReShade)));
    }

    /// <summary>
    /// S5: a Vulkan loader that is not newer than the game's kept one (older, the same version with other bytes, or a version
    /// that cannot be read) is changed outside RHI: the ⚙ says so, and every change is refused before the first write.
    /// </summary>
    [Theory]
    [InlineData(NotNewerLoader.Older)]
    [InlineData(NotNewerLoader.EqualButDifferent)]
    [InlineData(NotNewerLoader.Unreadable)]
    public async Task GameLoaderNotNewer_IsChangedOutsideRhi_AndEveryChangeIsRefused(NotNewerLoader kind)
    {
        var (game, store, service, handler, loader, original) = await SwitchedToRhisLoaderAsync("vk-s5-" + kind);
        var foreign = kind switch
        {
            NotNewerLoader.Older => LunarGHandler.Loader(x86: false, version: "1.0.0.0"),
            NotNewerLoader.EqualButDifferent => LunarGHandler.Loader(x86: false, version: SurgeLoaderVersion, description: "Vulkan Loader (rebuilt)"),
            _ => LunarGHandler.Loader(x86: false, version: "not a version"),
        };
        Assert.NotEqual(original, foreign);
        File.WriteAllBytes(loader, foreign);
        var recordBefore = System.Text.Json.JsonSerializer.Serialize(store.Find(game, ManagedComponentKind.ReShade));
        handler.LatestVersion = "1.4.400.0";

        Assert.Equal(new VulkanLoaderChoice(false, null, ChangedOutsideRhi: true), service.VulkanLoaderChoiceFor(game));
        foreach (var result in new[]
                 {
                     await service.RemoveAsync(game),
                     await service.SetVulkanLoaderAsync(game, rhiLoader: false),
                     await service.SetVulkanLoaderAsync(game, rhiLoader: true),
                     await service.UpdateAsync(game),
                 })
        {
            Assert.False(result.Success);
            Assert.Equal(ReShadeVulkanLayer.GameLoaderChangedMessage, result.Message);
        }
        Assert.Equal(foreign, File.ReadAllBytes(loader));
        Assert.Equal(original, File.ReadAllBytes(loader + ".original"));
        Assert.False(File.Exists(loader + ReShadeVulkanLayer.EarlierLoaderSuffix));
        Assert.Equal(recordBefore, System.Text.Json.JsonSerializer.Serialize(store.Find(game, ManagedComponentKind.ReShade)));
    }
}
