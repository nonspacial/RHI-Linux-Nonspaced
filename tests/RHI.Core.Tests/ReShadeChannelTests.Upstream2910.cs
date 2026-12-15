using System.Security.Cryptography;
using System.Text;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Paths;

namespace RHI.Core.Tests;

/// <summary>
/// #354: upstream 2.9.5–2.9.6.10 ReShade fixes, through ReShade's install, update and removal. The ones that do not apply
/// to RHI Linux are pinned here too, so a change that would bring the upstream bug in goes red.
/// </summary>
public sealed partial class ReShadeChannelTests
{
    // Upstream 2.9.5 (f49c08a7): DOOM Eternal sets DISABLE_VK_LAYER_reshade_1 to switch ReShade's Vulkan layer off. The layer
    // names another off-switch, so the game's variable no longer reaches it (the Windows loader RHI installs reads it as on Windows).
    [Fact]
    public async Task VulkanLayer_Manifest_NamesAnOffSwitchDoomEternalDoesNotSet()
    {
        var (game, store) = CreateVulkanGame("vk-offswitch");
        var service = NewVulkanService(store, new LunarGHandler(), Path.Combine(_root, "vk-offswitch-cache"));

        Assert.True((await service.InstallAsync(game, LayerOptions())).Success);

        var manifest = File.ReadAllText(Path.Combine(LayerFolder(game), "ReShade64.json"));
        Assert.Contains("\"DISABLE_VK_LAYER_reshade_2\": \"1\"", manifest, StringComparison.Ordinal);
        Assert.DoesNotContain("DISABLE_VK_LAYER_reshade_1", manifest, StringComparison.Ordinal);
    }

    /// <summary>Install with RHI's shader pack (CrosireMaster, native compiler), as a user who picked shaders would.</summary>
    private async Task<(DetectedGame Game, LinuxDeploymentRecordStore Store, ReShadeDeploymentService Service, ReShadeInstallOptions Options)> InstalledWithPackAsync(string name)
    {
        var (game, store) = CreateGame(name);
        var cache = Path.Combine(_root, name + "-cache");
        SeedShaderCache(cache, "CrosireMaster");
        var compiler = Path.Combine(_root, name + "-native", "D3DCompiler_47.dll");
        WriteNativeD3DCompiler(compiler, 0x8664);
        var options = new ReShadeInstallOptions { ManageIni = true, D3DCompiler47Path = compiler, ShaderPackIds = ["CrosireMaster"] };
        var service = NewService(store, new MutableHandler(), cache);
        return (game, store, service, options);
    }

    // Upstream 2.9.5 (5ab5bea9, "RHI sometimes deleting your own reshade-shaders folder"): does not apply. RHI Linux's packs
    // live in reshade-shaders/RHI, owned file by file; the user's own reshade-shaders files are never mirrored, moved or deleted.
    [Fact]
    public async Task UsersOwnReShadeShaders_SurviveInstallUpdateAndRemoval()
    {
        var (game, store, service, options) = await InstalledWithPackAsync("user-shaders");
        var own = Path.Combine(game.BinaryDirectory!, "reshade-shaders", "Shaders", "MyOwn.fx");
        var ownTexture = Path.Combine(game.BinaryDirectory!, "reshade-shaders", "Textures", "MyOwn.png");
        Directory.CreateDirectory(Path.GetDirectoryName(own)!);
        Directory.CreateDirectory(Path.GetDirectoryName(ownTexture)!);
        File.WriteAllText(own, "user shader");
        File.WriteAllText(ownTexture, "user texture");

        Assert.True((await service.InstallAsync(game, options)).Success);
        Assert.True(File.Exists(Path.Combine(game.BinaryDirectory!, "reshade-shaders", "RHI", ".rhi-manifest.json")));
        Assert.True((await service.InstallAsync(game, new ReShadeInstallOptions { ManageIni = true, D3DCompiler47Path = options.D3DCompiler47Path })).Success); // the packs go again
        Assert.True((await service.InstallAsync(game, options)).Success);
        Assert.True((await service.RemoveAsync(game)).Success);

        Assert.Equal("user shader", File.ReadAllText(own));
        Assert.Equal("user texture", File.ReadAllText(ownTexture));
        Assert.False(Directory.Exists(Path.Combine(game.BinaryDirectory!, "reshade-shaders", "RHI")));
        Assert.Null(store.Find(game, ManagedComponentKind.ReShade));
    }

    // Upstream 2.9.5 ("uninstalling ReShade deleting ReShadePreset.ini, and reshade.ini in games where you'd locked it"): does
    // not apply. Removal deletes only the files on ReShade's record; ReShade.ini goes only when RHI created it and nobody
    // changed it since, and ReShadePreset.ini (and ReShade2.ini) are never RHI's.
    [Fact]
    public async Task Remove_KeepsReShadePresetIni_ReShade2Ini_AndAReShadeIniTheUserChanged()
    {
        var (game, store) = CreateGame("keep-presets");
        var service = NewService(store, new MutableHandler(), Path.Combine(_root, "keep-presets-cache"));
        Assert.True((await service.InstallAsync(game, new ReShadeInstallOptions { ManageIni = true })).Success);
        var bin = game.BinaryDirectory!;
        var preset = Path.Combine(bin, "ReShadePreset.ini");
        var second = Path.Combine(bin, "ReShade2.ini");
        var ini = ReShadeIniManager.ResolveIniPath(bin);
        File.WriteAllText(preset, "Techniques=SMAA@SMAA.fx\n");
        File.WriteAllText(second, "[GENERAL]\nPresetPath=.\\ReShadePreset.ini\n");
        File.AppendAllText(ini, "\n[OVERLAY]\nTutorialProgress=4\n"); // ReShade itself writes here once the game runs

        Assert.True((await service.RemoveAsync(game)).Success);

        Assert.Equal("Techniques=SMAA@SMAA.fx\n", File.ReadAllText(preset));
        Assert.True(File.Exists(second));
        Assert.Contains("TutorialProgress=4", File.ReadAllText(ini), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(bin, "dxgi.dll")));
    }

    // Upstream 2.9.5 ("installing ReShade under another name (opengl32, d3d12, version, winmm or .asi) replacing another mod's
    // file without asking"): does not apply. Any name RHI installs ReShade under is refused while a file it did not place is
    // there; upstream now asks and keeps a backup, RHI Linux keeps refusing (choose another name, or move the file).
    [Theory]
    [InlineData("opengl32.dll", false)]
    [InlineData("d3d12.dll", false)]
    [InlineData("winmm.dll", false)]
    [InlineData("version.dll", false)]
    [InlineData("ReShade64.asi", true)]
    public async Task Install_UnderAnyName_NeverReplacesAnotherModsFile(string name, bool asAsi)
    {
        var (game, store) = CreateGame("foreign-" + name);
        var names = new DllNamePreferenceStore(Path.Combine(_root, "foreign-" + name, "dll-names.json"));
        if (asAsi) names.SetReShadeAsi(game, true);
        else names.SetReShade(game, name);
        var http = new HttpClient(new MutableHandler());
        var cache = Path.Combine(_root, "foreign-" + name + "-cache");
        var service = new ReShadeDeploymentService(http, new TransactionalFileDeploymentService(), store, new WineDllOverrideService(), new FakeExtractor(), cache,
            new ReShadeShaderPackService(http, Path.Combine(cache, "shader-packs"), customRoot: Path.Combine(cache, "custom-shaders")), dllNames: names);
        var foreign = Path.Combine(game.BinaryDirectory!, name);
        File.WriteAllBytes(foreign, [0x4D, 0x5A, 7, 7, 7]);
        var registry = File.ReadAllText(Path.Combine(game.PrefixPath!, "user.reg"));

        var result = await service.InstallAsync(game, new ReShadeInstallOptions { ManageIni = false });

        Assert.False(result.Success);
        Assert.Contains("Foreign DLL protection", result.Message, StringComparison.Ordinal);
        Assert.Equal([0x4D, 0x5A, 7, 7, 7], File.ReadAllBytes(foreign));
        Assert.False(File.Exists(foreign + TransactionalFileDeploymentService.BackupExtension));
        Assert.Equal(registry, File.ReadAllText(Path.Combine(game.PrefixPath!, "user.reg")));
        Assert.Null(store.Find(game, ManagedComponentKind.ReShade));
    }

    // Upstream 2.9.6.5 ("reinstalling ReShade under a new DLL name deleting whatever file had since taken its old name, when
    // that file wasn't ReShade"): does not apply. A reinstall keeps the recorded name and checks RHI's hash there; another
    // mod's file at the old name refuses the reinstall and the rename alike, and stays.
    [Fact]
    public async Task Reinstall_AfterTheNameChanged_NeverDeletesAnotherModsFileAtTheOldName()
    {
        var (game, store) = CreateGame("old-name");
        var names = new DllNamePreferenceStore(Path.Combine(_root, "old-name", "dll-names.json"));
        var http = new HttpClient(new MutableHandler());
        var cache = Path.Combine(_root, "old-name-cache");
        var service = new ReShadeDeploymentService(http, new TransactionalFileDeploymentService(), store, new WineDllOverrideService(), new FakeExtractor(), cache,
            new ReShadeShaderPackService(http, Path.Combine(cache, "shader-packs"), customRoot: Path.Combine(cache, "custom-shaders")), dllNames: names);
        Assert.True((await service.InstallAsync(game, new ReShadeInstallOptions { ManageIni = false })).Success);
        var oldName = Path.Combine(game.BinaryDirectory!, "dxgi.dll");
        File.WriteAllBytes(oldName, [0x4D, 0x5A, 9, 9, 9]); // another mod (OptiScaler, Special K…) took dxgi.dll since
        names.SetReShade(game, "winmm.dll");

        var reinstall = await service.InstallAsync(game, new ReShadeInstallOptions { ManageIni = false });
        var rename = await service.RenameProxyAsync(game, "winmm.dll");

        Assert.False(reinstall.Success);
        Assert.False(rename.Success);
        Assert.Equal([0x4D, 0x5A, 9, 9, 9], File.ReadAllBytes(oldName));
        Assert.False(File.Exists(Path.Combine(game.BinaryDirectory!, "winmm.dll")));
        Assert.NotNull(store.Find(game, ManagedComponentKind.ReShade));
    }

    // Upstream 2.9.6.3 ("removing ReShade while the game was running taking out its shaders and add-ons and then failing"): does
    // not apply. While Wine runs in the prefix the removal is refused before its first change, shader packs included; add-ons
    // that need ReShade must be removed first anyway (ReShade's removal is refused while one is installed).
    [Fact]
    public async Task Remove_WhileTheGameRuns_LeavesTheShaderPacksAndEverythingElse()
    {
        var (game, store, service, options) = await InstalledWithPackAsync("running-packs");
        Assert.True((await service.InstallAsync(game, options)).Success);
        var packs = Path.Combine(game.BinaryDirectory!, "reshade-shaders", "RHI");
        var before = CancelAtWritePhase.Snapshot(game.BinaryDirectory!, game.PrefixPath!);
        var http = new HttpClient(new MutableHandler());
        var cache = Path.Combine(_root, "running-packs-cache");
        var running = new ReShadeDeploymentService(http, new TransactionalFileDeploymentService(), store,
            new WineDllOverrideService(new WineRegistryEditor(_ => true)), new FakeExtractor(), cache,
            new ReShadeShaderPackService(http, Path.Combine(cache, "shader-packs"), customRoot: Path.Combine(cache, "custom-shaders")));

        var remove = await running.RemoveAsync(game);

        Assert.False(remove.Success);
        Assert.StartsWith(WineRegistryEditor.PrefixInUseRefusalPrefix, remove.Message, StringComparison.Ordinal);
        Assert.True(Directory.EnumerateFiles(packs, "*.fx", SearchOption.AllDirectories).Any());
        CancelAtWritePhase.AssertUnchanged(before, game.BinaryDirectory!, game.PrefixPath!);
        Assert.NotNull(store.Find(game, ManagedComponentKind.ReShade));
    }

    // An install from before keeps ReShade's stock off-switch until its next update, which writes the renamed one.
    [Fact]
    public async Task VulkanLayer_Update_RewritesAStockOffSwitch()
    {
        var (game, store) = CreateVulkanGame("vk-offswitch-update");
        var handler = new LunarGHandler();
        var service = NewVulkanService(store, handler, Path.Combine(_root, "vk-offswitch-update-cache"));
        Assert.True((await service.InstallAsync(game, LayerOptions())).Success);
        var manifestPath = Path.Combine(LayerFolder(game), "ReShade64.json");
        var stock = File.ReadAllText(manifestPath).Replace("DISABLE_VK_LAYER_reshade_2", "DISABLE_VK_LAYER_reshade_1", StringComparison.Ordinal);
        File.WriteAllText(manifestPath, stock);
        var record = store.Find(game, ManagedComponentKind.ReShade)!;
        record.Files.Single(file => file.Path == manifestPath).Sha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stock)));
        store.Upsert(record);
        handler.Inner.StableVersion = "10.0.0";

        var update = await service.UpdateAsync(game);

        Assert.True(update.Success, update.Message);
        Assert.Contains("DISABLE_VK_LAYER_reshade_2", File.ReadAllText(manifestPath), StringComparison.Ordinal);
        Assert.DoesNotContain("DISABLE_VK_LAYER_reshade_1", File.ReadAllText(manifestPath), StringComparison.Ordinal);
    }
}
