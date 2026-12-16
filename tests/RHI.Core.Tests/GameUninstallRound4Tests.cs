using System.Text.Json;
using RHI.Core.Models;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Launch;
using RHI.Platform.Linux.Paths;

namespace RHI.Core.Tests;

/// <summary>
/// w15/library review round 4 (S13, #341): Luma Framework and the DLSS5 Feeder put ReShade back from its DirectX 9
/// translation (dxgi.dll back to d3d9.dll) inside their removal. The restore's checks now run before the remover's first
/// write, so a restore that would refuse (the translated dxgi.dll missing) is seen by the uninstall's pre-check, and an
/// earlier component (ShortFuse, removed before both) stays installed. The wrapper the removal itself deletes at d3d9.dll
/// does not count against it.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class GameUninstallRound4Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-unin-r4-{Guid.NewGuid():N}");

    public void Dispose()
    {
        foreach (var dir in Directory.Exists(_root) ? Directory.GetDirectories(_root, "*", SearchOption.AllDirectories) : [])
            try { File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        foreach (var file in Directory.Exists(_root) ? Directory.GetFiles(_root, "*", SearchOption.AllDirectories) : [])
            try { File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private sealed class FakeRunner : IGameUninstallRunner
    {
        public bool OpenUri(string uri) => true;
        public bool Start(IReadOnlyList<string> argv) => true;
        public Task<int> RunAsync(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken) => Task.FromResult(0);
        public bool IsSteamRunning() => false;
    }

    private static string Hash(string path) => RHI.Core.Deployment.FileHash.Sha256Hex(path);

    private sealed record Shell(ViewModelFixture Fx, DetectedGame Game, string Folder, string ShortFuseAddon, string TranslatedDxgi);

    private static LinuxDeployedFile Owned(string folder, string name, string content)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, content);
        return new() { Path = path, Sha256 = Hash(path) };
    }

    private static LinuxDeploymentRecord Record(DetectedGame game, ManagedComponentKind kind, string folder, params LinuxDeployedFile[] files) => new()
    {
        GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = kind, BinaryDirectory = folder, Files = [.. files],
    };

    /// <summary>
    /// A DirectX 9 game (Steam closed: RHI does it all) with ShortFuse, ReShade translated to dxgi.dll, and
    /// <paramref name="kind"/> (Luma or the Feeder) holding the translation with its dgVoodoo2 wrapper at d3d9.dll.
    /// </summary>
    private async Task<Shell> ShellAsync(ManagedComponentKind kind)
    {
        var steamapps = Directory.CreateDirectory(Path.Combine(_root, "library", "steamapps")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(steamapps, "common", "Fable")).FullName;
        File.WriteAllText(Path.Combine(folder, "Fable.exe"), "MZ");
        File.WriteAllText(Path.Combine(steamapps, "appmanifest_204030.acf"), "\"AppState\"\n{\n\t\"appid\"\t\t\"204030\"\n\t\"installdir\"\t\t\"Fable\"\n}\n");
        var prefix = Directory.CreateDirectory(Path.Combine(steamapps, "compatdata", "204030", "pfx")).FullName;
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n");
        File.WriteAllText(Path.Combine(prefix, "system.reg"), "WINE REGISTRY Version 2\n");
        var fx = await ViewModelFixture.StartAsync(
            [new DetectedGame { Name = "Fable", Source = "Steam", SteamAppId = 204030, InstallPath = folder, BinaryDirectory = folder, PrefixPath = prefix, GraphicsApi = GraphicsApi.DirectX9 }]);
        fx.Vm.GameUninstalls = new GameUninstallService(new FakeRunner(), new FreedesktopTrash(Path.Combine(_root, "Trash"), _ => "/", () => DateTime.Now, "1000"));
        var game = fx.Vm.AllLibraryGames.Single();

        var addon = Owned(folder, ShortFuseDeploymentService.AddonFileName, "ShortFuse add-on");
        fx.Records.Upsert(Record(game, ManagedComponentKind.ShortFuse, folder, addon));

        var dxgi = Owned(folder, "dxgi.dll", "ReShade, translated from d3d9.dll");
        fx.Records.Upsert(Record(game, ManagedComponentKind.ReShade, folder, dxgi));

        var wrapper = Owned(folder, "d3d9.dll", "dgVoodoo2");
        var conf = Owned(folder, "dgVoodoo.conf", "[General]\n");
        var mod = kind == ManagedComponentKind.LumaFramework ? Owned(folder, "Luma.addon64", "Luma") : Owned(folder, "DeepFried.addon64", "Feeder");
        var record = Record(game, kind, folder, wrapper, conf, mod);
        var state = new ReShadeDx9MigrationState(wrapper.Path, dxgi.Path, dxgi.Sha256!, new WineOverrideRecord { DllName = "d3d9" });
        record.Metadata[kind == ManagedComponentKind.LumaFramework ? LumaFrameworkDeploymentService.MetaDx9Migration : Dlss5FeederFullDeploymentService.MetaDx9Migration]
            = JsonSerializer.Serialize(state);
        if (kind == ManagedComponentKind.Dlss5Feeder) record.Metadata["Feeder.FullStack"] = "1";
        fx.Records.Upsert(record);
        return new(fx, game, folder, addon.Path, dxgi.Path);
    }

    [Theory]
    [InlineData(ManagedComponentKind.LumaFramework)]
    [InlineData(ManagedComponentKind.Dlss5Feeder)]
    public async Task S13_ATranslatedReShadeThatIsMissing_BlocksBeforeAnythingGoes(ManagedComponentKind kind)
    {
        var shell = await ShellAsync(kind);
        using var fx = shell.Fx;
        File.Delete(shell.TranslatedDxgi); // the user deleted (or moved) ReShade's translated dxgi.dll
        var ledger = File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json"));
        var files = Directory.GetFiles(shell.Folder).Order().Select(f => (f, File.ReadAllText(f))).ToArray();

        var blockers = await fx.Managed.RemovalBlockersAsync(shell.Game);

        Assert.Contains(blockers, b => b.Component == kind && b.Reason.Contains("Translated ReShade dxgi.dll is missing", StringComparison.Ordinal));

        var line = await fx.Vm.UninstallGameAsync(shell.Game);

        Assert.StartsWith("Fable wasn't uninstalled: RHI couldn't remove all of its mods.", line);
        Assert.True(File.Exists(shell.ShortFuseAddon)); // the earlier component stayed
        Assert.Equal(files, Directory.GetFiles(shell.Folder).Order().Select(f => (f, File.ReadAllText(f))).ToArray());
        Assert.Equal(ledger, File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json")));
    }

    [Theory]
    [InlineData(ManagedComponentKind.LumaFramework)]
    [InlineData(ManagedComponentKind.Dlss5Feeder)]
    public async Task S13_TheRemoversOwnWrapperAtD3d9_IsNoRefusal(ManagedComponentKind kind)
    {
        var shell = await ShellAsync(kind);
        using var fx = shell.Fx;

        var blockers = await fx.Managed.RemovalBlockersAsync(shell.Game);

        Assert.DoesNotContain(blockers, b => b.Component == kind);
    }

    [Theory]
    [InlineData(ManagedComponentKind.LumaFramework)]
    [InlineData(ManagedComponentKind.Dlss5Feeder)]
    public async Task S13_AChangedFileAtD3d9_IsNotTheWrapper_AndRefuses(ManagedComponentKind kind)
    {
        var shell = await ShellAsync(kind);
        using var fx = shell.Fx;
        // The record still names the wrapper, but d3d9.dll is not what RHI placed: the restore would overwrite it.
        var record = fx.Records.Find(shell.Game, kind)!;
        record.Files.First(f => Path.GetFileName(f.Path) == "d3d9.dll").Sha256 = "00";
        fx.Records.Upsert(record);
        var ledger = File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json"));

        var removed = await fx.Managed.RemoveAsync(shell.Game, kind);

        Assert.False(removed.Success);
        Assert.True(File.Exists(Path.Combine(shell.Folder, "d3d9.dll")));
        Assert.Equal(ledger, File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json")));
    }

    // Part C of the round-4 sweep: an I/O error in a remover's own checks (a file it cannot read to hash) throws instead of
    // returning a refusal. The pre-check reports it as a blocker of that component (a fixed line, never the raw error)
    // instead of letting it escape, and nothing changes.
    [Fact]
    public async Task S13_AnUnreadableFileInARemoversChecks_IsABlocker_NotAThrow()
    {
        var shell = await ShellAsync(ManagedComponentKind.LumaFramework);
        using var fx = shell.Fx;
        File.SetUnixFileMode(shell.ShortFuseAddon, UnixFileMode.None); // ShortFuse's hash check can't read its add-on
        var ledger = File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json"));

        var blockers = await fx.Managed.RemovalBlockersAsync(shell.Game);

        Assert.Contains(blockers, b => b.Component == ManagedComponentKind.ShortFuse && b.Reason == LinuxManagedComponentService.RemovalUnreadableMessage);
        var line = await fx.Vm.UninstallGameAsync(shell.Game);
        Assert.StartsWith("Fable wasn't uninstalled: RHI couldn't remove all of its mods.", line);
        Assert.True(File.Exists(shell.ShortFuseAddon));
        Assert.Equal(ledger, File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json")));
    }

    // ── The round-4 sweep: every refusal before the remover's first write ──────────────────────────────

    private sealed record Plain(ViewModelFixture Fx, DetectedGame Game, string Folder, string Prefix);

    /// <summary>A plain game (Steam closed) with no mods yet.</summary>
    private async Task<Plain> PlainAsync()
    {
        var steamapps = Directory.CreateDirectory(Path.Combine(_root, "library", "steamapps")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(steamapps, "common", "Hades")).FullName;
        File.WriteAllText(Path.Combine(folder, "Hades.exe"), "MZ");
        File.WriteAllText(Path.Combine(steamapps, "appmanifest_1145360.acf"), "\"AppState\"\n{\n\t\"appid\"\t\t\"1145360\"\n\t\"installdir\"\t\t\"Hades\"\n}\n");
        var prefix = Directory.CreateDirectory(Path.Combine(steamapps, "compatdata", "1145360", "pfx")).FullName;
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n");
        File.WriteAllText(Path.Combine(prefix, "system.reg"), "WINE REGISTRY Version 2\n");
        var fx = await ViewModelFixture.StartAsync(
            [new DetectedGame { Name = "Hades", Source = "Steam", SteamAppId = 1145360, InstallPath = folder, BinaryDirectory = folder, PrefixPath = prefix }]);
        fx.Vm.GameUninstalls = new GameUninstallService(new FakeRunner(), new FreedesktopTrash(Path.Combine(_root, "Trash"), _ => "/", () => DateTime.Now, "1000"));
        return new(fx, fx.Vm.AllLibraryGames.Single(), folder, prefix);
    }

    /// <summary>ReShade.ini in <paramref name="folder"/> as a link to a file outside every folder RHI writes a ReShade.ini through.</summary>
    private string LinkedIniOutside(string folder)
    {
        var elsewhere = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;
        var target = Path.Combine(elsewhere, "ReShade.ini");
        File.WriteAllText(target, "[GENERAL]\nEffectSearchPaths=.\\reshade-shaders\\Shaders\\**\n");
        var link = Path.Combine(folder, "ReShade.ini");
        File.CreateSymbolicLink(link, target);
        return link;
    }

    private static string Ledger(ViewModelFixture fx) => File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json"));

    private static async Task AssertBlockedAndUnchangedAsync(ViewModelFixture fx, DetectedGame game, string folder, ManagedComponentKind kind)
    {
        var ledger = Ledger(fx);
        var files = Directory.GetFiles(folder).Order().Select(f => (f, File.Exists(f) ? Hash(f) : "")).ToArray();

        var blockers = await fx.Managed.RemovalBlockersAsync(game);

        Assert.Contains(blockers, b => b.Component == kind);
        var line = await fx.Vm.UninstallGameAsync(game);
        Assert.StartsWith(game.Name + " wasn't uninstalled: RHI couldn't remove all of its mods.", line);
        Assert.Equal(files, Directory.GetFiles(folder).Order().Select(f => (f, File.Exists(f) ? Hash(f) : "")).ToArray());
        Assert.Equal(ledger, Ledger(fx));
    }

    [Fact]
    public async Task Sweep_RenoDx_ALinkedReShadeIniItMayNotWriteThrough_BlocksUpFront()
    {
        var shell = await PlainAsync();
        using var fx = shell.Fx;
        var link = LinkedIniOutside(shell.Folder);
        var record = Record(shell.Game, ManagedComponentKind.RenoDX, shell.Folder, Owned(shell.Folder, "renodx-hades.addon64", "RenoDX"));
        record.Metadata[RenoDxIniOverrideManager.MetadataKey] = RenoDxIniOverrideManager.Serialize(new RenoDxIniOverrideState(link, false, []));
        fx.Records.Upsert(record);

        await AssertBlockedAndUnchangedAsync(fx, shell.Game, shell.Folder, ManagedComponentKind.RenoDX);
    }

    [Fact]
    public async Task Sweep_RenoDx_AReadOnlyReShadeIni_IsCleanedKeepingItsLock()
    {
        var shell = await PlainAsync();
        using var fx = shell.Fx;
        var ini = Path.Combine(shell.Folder, "ReShade.ini");
        File.WriteAllText(ini, "[GENERAL]\nPresetPath=x\n[renodx]\nToneMapType=3\n");
        File.SetUnixFileMode(ini, UnixFileMode.UserRead); // the user locked it after the install
        var record = Record(shell.Game, ManagedComponentKind.RenoDX, shell.Folder, Owned(shell.Folder, "renodx-hades.addon64", "RenoDX"));
        record.Metadata[RenoDxIniOverrideManager.MetadataKey] = RenoDxIniOverrideManager.Serialize(
            new RenoDxIniOverrideState(ini, true, [new RenoDxIniOverrideEntry("ToneMapType", "3", false, null)]));
        fx.Records.Upsert(record);

        var removed = await fx.Managed.RemoveAsync(shell.Game, ManagedComponentKind.RenoDX);

        Assert.True(removed.Success, removed.Message);
        Assert.DoesNotContain("ToneMapType", File.ReadAllText(ini));
        Assert.False(File.GetUnixFileMode(ini).HasFlag(UnixFileMode.UserWrite)); // still locked
    }

    [Fact]
    public async Task Sweep_Luma_ALinkedReShadeIniItMayNotWriteThrough_BlocksUpFront()
    {
        var shell = await PlainAsync();
        using var fx = shell.Fx;
        var link = LinkedIniOutside(shell.Folder);
        var record = Record(shell.Game, ManagedComponentKind.LumaFramework, shell.Folder, Owned(shell.Folder, "Luma.addon64", "Luma"));
        record.Metadata[LumaIniOverrideManager.MetadataKey] = LumaIniOverrideManager.Serialize(new LumaIniOverrideState(link, false, []));
        fx.Records.Upsert(record);

        await AssertBlockedAndUnchangedAsync(fx, shell.Game, shell.Folder, ManagedComponentKind.LumaFramework);
    }

    [Fact]
    public async Task Sweep_Luma_ALinkedReShadeIniItMayWriteThrough_IsCleaned_NotRefused()
    {
        var shell = await PlainAsync();
        using var fx = shell.Fx;
        // ReShade.ini linked to a shared copy inside the game folder (allowed), as Luma's HDR setting writes through it.
        var shared = Directory.CreateDirectory(Path.Combine(shell.Folder, "shared")).FullName;
        var target = Path.Combine(shared, "ReShade.ini");
        File.WriteAllText(target, "[GENERAL]\nPresetPath=x\n[Luma]\nHDR=1\n");
        var link = Path.Combine(shell.Folder, "ReShade.ini");
        File.CreateSymbolicLink(link, target);
        var record = Record(shell.Game, ManagedComponentKind.LumaFramework, shell.Folder, Owned(shell.Folder, "Luma.addon64", "Luma"));
        record.Metadata[LumaIniOverrideManager.MetadataKey] = LumaIniOverrideManager.Serialize(
            new LumaIniOverrideState(link, true, [new LumaIniOverrideEntry("HDR", "1", false, null)]));
        fx.Records.Upsert(record);

        Assert.DoesNotContain(await fx.Managed.RemovalBlockersAsync(shell.Game), b => b.Component == ManagedComponentKind.LumaFramework);
        var removed = await fx.Managed.RemoveAsync(shell.Game, ManagedComponentKind.LumaFramework);

        Assert.True(removed.Success, removed.Message);
        Assert.NotNull(new FileInfo(link).LinkTarget); // still the user's link
        Assert.DoesNotContain("HDR=1", File.ReadAllText(target)); // cleaned through it
    }

    [Fact]
    public async Task Sweep_Feeder_ALinkedReShadeIniItMayNotWriteThrough_BlocksUpFront()
    {
        var shell = await PlainAsync();
        using var fx = shell.Fx;
        var link = LinkedIniOutside(shell.Folder);
        var record = Record(shell.Game, ManagedComponentKind.Dlss5Feeder, shell.Folder, Owned(shell.Folder, "DeepFried.addon64", "Feeder"));
        record.Metadata["Feeder.FullStack"] = "1";
        record.Metadata["Feeder.ReShadeIniPath"] = link;
        fx.Records.Upsert(record);

        await AssertBlockedAndUnchangedAsync(fx, shell.Game, shell.Folder, ManagedComponentKind.Dlss5Feeder);
    }

    [Fact]
    public async Task Sweep_GitcUplift_ALinkedReShadeIniItMayNotWriteThrough_BlocksUpFront()
    {
        var shell = await PlainAsync();
        using var fx = shell.Fx;
        var link = LinkedIniOutside(shell.Folder);
        var record = Record(shell.Game, ManagedComponentKind.GitcUplift, shell.Folder, Owned(shell.Folder, "uplift.addon64", "Uplift"));
        record.Metadata[GitcUpliftDeploymentService.MetaIniPath] = link;
        fx.Records.Upsert(record);

        await AssertBlockedAndUnchangedAsync(fx, shell.Game, shell.Folder, ManagedComponentKind.GitcUplift);
    }

    [Fact]
    public async Task Sweep_Hsf_LaunchpadsSearchPathsInALinkedReShadeIniItMayNotWriteThrough_BlockUpFront()
    {
        var shell = await PlainAsync();
        using var fx = shell.Fx;
        LinkedIniOutside(shell.Folder);
        fx.Records.Upsert(Record(shell.Game, ManagedComponentKind.Hsf, shell.Folder, Owned(shell.Folder, HsfPackage.Addon64, "HSF")));

        await AssertBlockedAndUnchangedAsync(fx, shell.Game, shell.Folder, ManagedComponentKind.Hsf);
    }

    [Fact]
    public async Task Sweep_ShortFuse_AReadOnlyReShadeIni_BlocksUpFront()
    {
        var shell = await PlainAsync();
        using var fx = shell.Fx;
        var ini = Path.Combine(shell.Folder, "ReShade.ini");
        File.WriteAllText(ini, "[INSTALL]\nHookStreamline=1\n");
        File.SetUnixFileMode(ini, UnixFileMode.UserRead);
        var record = Record(shell.Game, ManagedComponentKind.ShortFuse, shell.Folder, Owned(shell.Folder, ShortFuseDeploymentService.AddonFileName, "ShortFuse"));
        record.Metadata[ShortFuseDeploymentService.MetaIniPath] = ini;
        fx.Records.Upsert(record);

        await AssertBlockedAndUnchangedAsync(fx, shell.Game, shell.Folder, ManagedComponentKind.ShortFuse);
    }

    [Fact]
    public async Task Sweep_ReShade_AnUnreadableShaderManifest_BlocksUpFront()
    {
        var shell = await PlainAsync();
        using var fx = shell.Fx;
        fx.Records.Upsert(Record(shell.Game, ManagedComponentKind.ReShade, shell.Folder, Owned(shell.Folder, "dxgi.dll", "ReShade")));
        var manifest = Path.Combine(Directory.CreateDirectory(Path.Combine(shell.Folder, "reshade-shaders", "RHI")).FullName, ".rhi-manifest.json");
        File.WriteAllText(manifest, "{ not json");

        await AssertBlockedAndUnchangedAsync(fx, shell.Game, shell.Folder, ManagedComponentKind.ReShade);
    }

    [Fact]
    public async Task Sweep_OptiScaler_ReShadeBackUnderItsOwnNameWithoutAPrefix_BlocksUpFront()
    {
        var shell = await PlainAsync();
        using var fx = shell.Fx;
        var game = shell.Game;
        game.PrefixPath = null; // the prefix is gone: ReShade's own name can't get its override
        var opti = Record(game, ManagedComponentKind.OptiScaler, shell.Folder, Owned(shell.Folder, "dxgi.dll", "OptiScaler"));
        opti.Metadata[OptiScalerDeploymentService.ProxyNameMetadataKey] = "dxgi.dll";
        fx.Records.Upsert(opti);
        var reshade = Record(game, ManagedComponentKind.ReShade, shell.Folder, Owned(shell.Folder, "ReShade64.dll", "ReShade"));
        reshade.Metadata[OptiScalerDeploymentService.ReShadeChainNameMetadataKey] = "d3d11.dll";
        fx.Records.Upsert(reshade);
        var ledger = Ledger(fx);

        var blockers = await fx.Managed.RemovalBlockersAsync(game);
        var removed = await fx.Managed.RemoveAsync(game, ManagedComponentKind.OptiScaler);

        Assert.Contains(blockers, b => b.Component == ManagedComponentKind.OptiScaler);
        Assert.False(removed.Success);
        Assert.True(File.Exists(Path.Combine(shell.Folder, "dxgi.dll")));
        Assert.True(File.Exists(Path.Combine(shell.Folder, "ReShade64.dll")));
        Assert.Equal(ledger, Ledger(fx));
    }

    [Fact]
    public async Task Sweep_UltimateAsiLoader_AnExtraToReleaseWithoutUserReg_RefusesBeforeItsFirstWrite()
    {
        var shell = await PlainAsync();
        using var fx = shell.Fx;
        File.Delete(Path.Combine(shell.Prefix, "user.reg")); // the extra could not get its name's override
        var ual = Record(shell.Game, ManagedComponentKind.UltimateAsiLoader, shell.Folder, Owned(shell.Folder, "winmm.dll", "Ultimate ASI Loader"));
        ual.Metadata[UltimateAsiLoaderDeploymentService.MetaProxyName] = "winmm.dll";
        fx.Records.Upsert(ual);
        var extra = Record(shell.Game, ManagedComponentKind.Dlssg2030Unlock, shell.Folder, Owned(shell.Folder, "winmmHooked.dll", "20/30 FG Unlock"));
        extra.Metadata["FG2030.ProxyName"] = "winmmHooked.dll";
        fx.Records.Upsert(extra);
        var ledger = Ledger(fx);

        // Uninstall game takes the extra out first (it ranks before ASI Loader), so nothing is released there and the
        // pre-check does not block on it; Remove of ASI Loader on its own refuses before its first write.
        var blockers = await fx.Managed.RemovalBlockersAsync(shell.Game);
        var removed = await fx.Managed.RemoveUltimateAsiLoaderAsync(shell.Game);

        Assert.DoesNotContain(blockers, b => b.Component == ManagedComponentKind.UltimateAsiLoader);
        Assert.False(removed.Success);
        Assert.Equal(RHI.Platform.Linux.Deployment.WineRegistryEditor.MissingHiveMessage, removed.Message); // up front, not a rollback
        Assert.True(File.Exists(Path.Combine(shell.Folder, "winmm.dll")));
        Assert.Equal(ledger, Ledger(fx));
    }

    // Part C, note 2: in the real run (stopping at the first refusal) a remover whose checks throw (a file unreadable since
    // the pre-check) is that refusal, with the fixed line: the run stops there and the exception never escapes.
    [Fact]
    public async Task SafetyNet_ARemoverThatThrows_IsTheRefusalThatStopsTheRun()
    {
        var shell = await PlainAsync();
        using var fx = shell.Fx;
        var addon = Owned(shell.Folder, ShortFuseDeploymentService.AddonFileName, "ShortFuse");
        fx.Records.Upsert(Record(shell.Game, ManagedComponentKind.ShortFuse, shell.Folder, addon));
        var dof = Owned(shell.Folder, "dof-fix.asi", "DOF Fix");
        fx.Records.Upsert(Record(shell.Game, ManagedComponentKind.DofFix, shell.Folder, dof));
        File.SetUnixFileMode(addon.Path, UnixFileMode.None);

        var result = await fx.Managed.RemoveAllComponentsAsync(shell.Game, stopAtFirstRefusal: true);

        Assert.Empty(result.Removed);
        Assert.Equal((ManagedComponentKind.ShortFuse, LinuxManagedComponentService.RemovalUnreadableMessage), result.Kept[0]);
        Assert.Contains(result.Kept, k => k.Component == ManagedComponentKind.DofFix);
        Assert.True(File.Exists(dof.Path));
    }

    // Part A, R7 (Remove ReShade on its own, in OptiScaler's chain): OptiScaler.ini missing refuses before the first write.
    [Fact]
    public async Task Sweep_ReShadeInOptiScalersChain_WithoutOptiScalerIni_RefusesBeforeItsFirstWrite()
    {
        var shell = await PlainAsync();
        using var fx = shell.Fx;
        var opti = Record(shell.Game, ManagedComponentKind.OptiScaler, shell.Folder, Owned(shell.Folder, "dxgi.dll", "OptiScaler"));
        fx.Records.Upsert(opti);
        fx.Records.Upsert(Record(shell.Game, ManagedComponentKind.ReShade, shell.Folder, Owned(shell.Folder, "ReShade64.dll", "ReShade")));
        var ledger = Ledger(fx);

        var removed = await fx.Managed.RemoveAsync(shell.Game, ManagedComponentKind.ReShade);

        Assert.False(removed.Success);
        Assert.Equal("OptiScaler.ini was not found beside the game executable.", removed.Message);
        Assert.True(File.Exists(Path.Combine(shell.Folder, "ReShade64.dll")));
        Assert.Equal(ledger, Ledger(fx));
    }

    // Part B, open finding 2: the file a removal edits must sit in a folder that takes a new file (its copy and the write's
    // temp file go there). Asked with the link check, before the first write.
    [Fact]
    public async Task Sweep_Luma_AReShadeIniInAFolderThatTakesNoNewFile_BlocksUpFront()
    {
        var shell = await PlainAsync();
        using var fx = shell.Fx;
        var shared = Directory.CreateDirectory(Path.Combine(shell.Folder, "shared")).FullName;
        var target = Path.Combine(shared, "ReShade.ini");
        File.WriteAllText(target, "[GENERAL]\n[Luma]\nHDR=1\n");
        var link = Path.Combine(shell.Folder, "ReShade.ini");
        File.CreateSymbolicLink(link, target); // allowed: inside the game folder
        File.SetUnixFileMode(shared, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var record = Record(shell.Game, ManagedComponentKind.LumaFramework, shell.Folder, Owned(shell.Folder, "Luma.addon64", "Luma"));
        record.Metadata[LumaIniOverrideManager.MetadataKey] = LumaIniOverrideManager.Serialize(
            new LumaIniOverrideState(link, true, [new LumaIniOverrideEntry("HDR", "1", false, null)]));
        fx.Records.Upsert(record);

        await AssertBlockedAndUnchangedAsync(fx, shell.Game, shell.Folder, ManagedComponentKind.LumaFramework);
        Assert.Contains("HDR=1", File.ReadAllText(target));
    }

    // Part B, open finding 1: Control UE's renderer.ini, locked by the user after the install, goes back keeping its lock
    // (it used to refuse after RenoDX's first write and the Control UE DLL restores).
    [Fact]
    public async Task Sweep_RenoDx_ALockedControlRendererIni_IsRestoredKeepingItsLock()
    {
        var shell = await PlainAsync();
        using var fx = shell.Fx;
        var renderer = Path.Combine(shell.Folder, "renderer.ini");
        var original = "{\n  \"m_eHDRPreset\": 0\n}\n"u8.ToArray();
        File.WriteAllText(renderer, "{\n  \"m_eHDRPreset\": 3\n}\n");
        var applied = Hash(renderer);
        File.SetUnixFileMode(renderer, UnixFileMode.UserRead);
        var record = Record(shell.Game, ManagedComponentKind.RenoDX, shell.Folder, Owned(shell.Folder, "renodx-control.addon64", "RenoDX"));
        record.Metadata[ControlUePostInstallService.MetadataKey] = ControlUePostInstallService.Serialize(
            new ControlUePostInstallState([], new ControlUeRendererIniEdit(renderer, Convert.ToBase64String(original), applied, "0")));
        fx.Records.Upsert(record);

        Assert.DoesNotContain(await fx.Managed.RemovalBlockersAsync(shell.Game), b => b.Component == ManagedComponentKind.RenoDX);
        var removed = await fx.Managed.RemoveAsync(shell.Game, ManagedComponentKind.RenoDX);

        Assert.True(removed.Success, removed.Message);
        Assert.Equal(original, File.ReadAllBytes(renderer));
        Assert.False(File.GetUnixFileMode(renderer).HasFlag(UnixFileMode.UserWrite));
    }
}
