using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// w15/nr-optiscaler (#370, upstream 2.9.6.4 110ea974): OptiScaler's "Load as ASI". On renames an installed OptiScaler to
/// OptiScaler.asi and drops its own dxgi Wine override (the ASI loader's DLL has its override); Off goes back to the DLL name
/// with its override. An install while it is on goes in as OptiScaler.asi with no override; the DLL name is locked meanwhile;
/// the result warns while the game has no ASI loader.
/// </summary>
public sealed partial class OptiScalerDeploymentServiceTests
{
    [Fact]
    public async Task LoadAsAsi_On_RenamesToOptiScalerAsi_DropsTheDxgiOverride_AndOffPutsBothBack()
    {
        var (game, store) = CreateGame("asi-rename", GraphicsApi.DirectX12);
        var userReg = Path.Combine(game.PrefixPath!, "user.reg");
        var registryBefore = RegistryShape(userReg);
        var (managed, names) = ManagedWithChoice(store, CreatePackage("asi-rename-package"), "asi-rename");
        Assert.True((await managed.InstallOptiScalerAsync(game, OptiScalerVariant.Stable, nightlyBuild: null)).Success);
        var bin = game.BinaryDirectory!;
        var bytes = File.ReadAllBytes(Path.Combine(bin, "dxgi.dll"));
        Assert.Equal("native,builtin", Override(game, "dxgi"));

        var on = await managed.SetOptiScalerAsiModeAsync(game, true);

        Assert.True(on.Success, on.Message);
        Assert.StartsWith(LinuxManagedComponentService.OptiScalerAsiOnPrefix + OptiScalerDeploymentService.AsiName, on.Message);
        Assert.EndsWith(LinuxManagedComponentService.OptiScalerAsiNoLoaderNote, on.Message); // no ASI loader in this game yet
        // r1 R6: RHI knows only the loaders it installed (its ASI Loader, ShortFuse's), so it says that, not "none in this game".
        Assert.Contains("RHI didn't find an ASI loader it installed", on.Message);
        Assert.Contains("or your own", on.Message);
        Assert.False(File.Exists(Path.Combine(bin, "dxgi.dll")));
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(bin, OptiScalerDeploymentService.AsiName)));
        Assert.Null(Override(game, "dxgi")); // OptiScaler's override went with the DLL name
        Assert.Null(Override(game, "OptiScaler"));
        var record = store.Find(game, ManagedComponentKind.OptiScaler)!;
        Assert.Equal(OptiScalerDeploymentService.AsiName, OptiScalerDeploymentService.GetProxyName(record));
        Assert.Null(record.WineOverride);
        Assert.True(names.GetOptiScalerAsi(game));
        Assert.True(managed.OptiScalerAsiMode(game));

        // The DLL name is greyed out while it is on: no rename, and Reset DLL names leaves the .asi.
        var (targets, refusal) = managed.OptiScalerRenameOptions(game);
        Assert.Empty(targets);
        Assert.StartsWith(LinuxManagedComponentService.OptiScalerAsiLocksNamePrefix, refusal);
        Assert.False((await managed.RenameOptiScalerProxyAsync(game, "winmm.dll")).Success);
        Assert.True((await managed.ResetDllNamesAsync(game)).Success);
        Assert.True(File.Exists(Path.Combine(bin, OptiScalerDeploymentService.AsiName)));

        var off = await managed.SetOptiScalerAsiModeAsync(game, false);

        Assert.True(off.Success, off.Message);
        Assert.StartsWith(LinuxManagedComponentService.OptiScalerAsiOffPrefix + "dxgi.dll", off.Message);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(bin, "dxgi.dll")));
        Assert.False(File.Exists(Path.Combine(bin, OptiScalerDeploymentService.AsiName)));
        Assert.Equal("native,builtin", Override(game, "dxgi"));
        Assert.False(names.GetOptiScalerAsi(game));

        Assert.True((await managed.RemoveAsync(game, ManagedComponentKind.OptiScaler)).Success);
        Assert.Equal(registryBefore, RegistryShape(userReg));
    }

    [Fact]
    public async Task LoadAsAsi_SavedBeforeInstall_InstallsAsOptiScalerAsiWithNoOverride_KeepsItOnUpdate_AndRemovesCleanly()
    {
        var (game, store) = CreateGame("asi-install", GraphicsApi.DirectX12);
        var userReg = Path.Combine(game.PrefixPath!, "user.reg");
        var registryBefore = RegistryShape(userReg);
        SeedAsiLoader(game, store);
        var (managed, _) = ManagedWithChoice(store, CreatePackage("asi-install-package"), "asi-install");

        var saved = await managed.SetOptiScalerAsiModeAsync(game, true);
        Assert.True(saved.Success, saved.Message);
        Assert.Equal(LinuxManagedComponentService.OptiScalerAsiSavedMessage, saved.Message); // an ASI loader is there: no warning
        Assert.Equal(OptiScalerDeploymentService.AsiName, managed.OptiScalerProxyNameFor(game));

        var installed = await managed.InstallOptiScalerAsync(game, OptiScalerVariant.Stable, nightlyBuild: null);

        Assert.True(installed.Success, installed.Message);
        var asi = Path.Combine(game.BinaryDirectory!, OptiScalerDeploymentService.AsiName);
        Assert.True(BinarySignatureInspector.LooksLikeOptiScaler(asi));
        Assert.False(File.Exists(Path.Combine(game.BinaryDirectory!, "dxgi.dll")));
        Assert.Null(Override(game, "dxgi"));
        Assert.Null(store.Find(game, ManagedComponentKind.OptiScaler)!.WineOverride);
        Assert.Equal(registryBefore, RegistryShape(userReg)); // nothing written to the prefix for the .asi

        var updated = await managed.UpdateManagedAsync(game, ManagedComponentKind.OptiScaler, []);
        Assert.True(updated.Success, updated.Message);
        Assert.True(File.Exists(asi)); // installs and updates keep the name
        Assert.Null(Override(game, "dxgi"));

        Assert.True((await managed.RemoveAsync(game, ManagedComponentKind.OptiScaler)).Success);
        Assert.False(File.Exists(asi));
        Assert.Equal(registryBefore, RegistryShape(userReg));
    }

    [Fact]
    public async Task AnOptiScalerAsiRhiDidNotInstall_RefusesASecondOptiScaler()
    {
        var (game, store) = CreateGame("asi-foreign", GraphicsApi.DirectX12);
        var foreign = Path.Combine(game.BinaryDirectory!, OptiScalerDeploymentService.AsiName);
        File.Copy(Path.Combine(CreatePackage("asi-foreign-source").RootDirectory, "OptiScaler.dll"), foreign);
        var (managed, _) = ManagedWithChoice(store, CreatePackage("asi-foreign-package"), "asi-foreign");

        var result = await managed.InstallOptiScalerAsync(game, OptiScalerVariant.Stable, nightlyBuild: null);

        Assert.False(result.Success);
        Assert.Equal(OptiScalerDeploymentService.OptiScalerAlreadyPresentPrefix + OptiScalerDeploymentService.AsiName, result.Message);
        Assert.False(File.Exists(Path.Combine(game.BinaryDirectory!, "dxgi.dll")));
    }

    // RHI's ASI Loader as winmm.dll (its own override is the loader's business; the test only needs the record).
    private static void SeedAsiLoader(DetectedGame game, LinuxDeploymentRecordStore store)
    {
        var winmm = Path.Combine(game.BinaryDirectory!, "winmm.dll");
        File.WriteAllBytes(winmm, [0x4D, 0x5A, 0x90, 0x00]);
        store.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.UltimateAsiLoader,
            BinaryDirectory = game.BinaryDirectory!, Version = "9.0", Files = [new LinuxDeployedFile { Path = winmm }]
        });
    }
}

/// <summary>w15/nr-optiscaler (#370, upstream 2.9.5 5ab5bea9): the 2.9.5 OptiScaler fixes RHI Linux already had, pinned.</summary>
public sealed partial class OptiScalerDeploymentServiceTests
{
    // Upstream 2.9.5: "installing OptiScaler making RHI forget other mods in the same game (DLSS5 Tool Foveated, Neural
    // Rendering, RTX Encore, HSF)". RHI Linux keeps one record per component; OptiScaler's install and removal write only
    // its own (and RHI's ReShade's, when it moves aside).
    [Fact]
    public async Task InstallAndRemoval_KeepEveryOtherModsRecordInTheGame()
    {
        var (game, store) = CreateGame("os-keeps-others", GraphicsApi.DirectX12);
        var others = new[] { ManagedComponentKind.Dlss5Tool, ManagedComponentKind.GitcUplift, ManagedComponentKind.RtxEncore, ManagedComponentKind.Hsf,
            ManagedComponentKind.NeuralSliders };
        foreach (var kind in others)
            store.Upsert(new LinuxDeploymentRecord
            {
                GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = kind,
                BinaryDirectory = game.BinaryDirectory!, Version = "1.0", Metadata = { ["Dlss5Tool.Build"] = "foveated" }
            });
        var service = NewService(store, CreatePackage("os-keeps-others-package"));

        Assert.True((await service.InstallAsync(game, OptiScalerVariant.Stable, null, "dxgi.dll")).Success);
        Assert.All(others, kind => Assert.Equal("foveated", store.Find(game, kind)?.Metadata["Dlss5Tool.Build"]));
        Assert.True((await service.RemoveAsync(game)).Success);
        Assert.All(others, kind => Assert.NotNull(store.Find(game, kind)));
    }
}

/// <summary>r1 R2 (#370): a DLL-name file RHI can't read gives a fixed sentence, never the exception's own text.</summary>
public sealed partial class OptiScalerDeploymentServiceTests
{
    [Fact]
    public async Task LoadAsAsiAndRename_WithAnUnreadableDllNameFile_SayAFixedSentence()
    {
        var (game, store) = CreateGame("asi-unreadable", GraphicsApi.DirectX12);
        var scratch = Path.Combine(_root, "asi-unreadable-scratch");
        var (managed, _) = ManagedWithChoice(store, new FakePackageProvider(CreatePackage("asi-unreadable-package")), scratch);
        Assert.True((await managed.InstallOptiScalerAsync(game, OptiScalerVariant.Stable, nightlyBuild: null)).Success);
        File.WriteAllText(Path.Combine(scratch, "dll-names.json"), "{ not json");

        var asi = await managed.SetOptiScalerAsiModeAsync(game, true);
        var rename = await managed.RenameOptiScalerProxyAsync(game, "winmm.dll");

        Assert.False(asi.Success);
        Assert.Equal(LinuxManagedComponentService.DllNameChoicesUnavailableMessage, asi.Message);
        Assert.False(rename.Success);
        Assert.Equal(LinuxManagedComponentService.DllNameChoicesUnavailableMessage, rename.Message);
        Assert.True(File.Exists(Path.Combine(game.BinaryDirectory!, "dxgi.dll"))); // nothing renamed
    }
}
