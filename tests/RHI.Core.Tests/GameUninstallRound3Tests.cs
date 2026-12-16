using System.Text.Json;
using RHI.Core.Models;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Launch;
using RHI.Platform.Linux.Paths;

namespace RHI.Core.Tests;

/// <summary>
/// w15/library review round 3 (#341): the uninstall pre-check is a dry run stopped at each remover's first write, so a
/// remover makes every refusal check before it writes anything (S11: MFG Unlock put the game's XeSS files back before its
/// add-on's hash check; ShortFuse saved a repaired add-on path before its ReShade and loader checks). A component the dry
/// run passed shows the files its removal would put back (S12: NR Cost Scaler puts the owner's runtime back over its proxy,
/// so ShortFuse under it is not refused). And where RHI does it all, a removal that still refuses part-way stops the
/// uninstall at once: the folder stays, and the status line names what went and what is still installed (safety net).
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class GameUninstallRound3Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-unin-r3-{Guid.NewGuid():N}");

    public void Dispose()
    {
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

    private sealed record Shell(ViewModelFixture Fx, DetectedGame Game, string Folder, string Manifest, string Dof);

    /// <summary>Hades in a Steam library (Steam closed: RHI does it all), with DOF Fix installed.</summary>
    private async Task<Shell> ShellAsync(Func<string, bool>? wineRunning = null)
    {
        var steamapps = Directory.CreateDirectory(Path.Combine(_root, "library", "steamapps")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(steamapps, "common", "Hades")).FullName;
        File.WriteAllText(Path.Combine(folder, "Hades.exe"), "MZ");
        var manifest = Path.Combine(steamapps, "appmanifest_1145360.acf");
        File.WriteAllText(manifest, "\"AppState\"\n{\n\t\"appid\"\t\t\"1145360\"\n\t\"installdir\"\t\t\"Hades\"\n}\n");
        var prefix = Directory.CreateDirectory(Path.Combine(steamapps, "compatdata", "1145360", "pfx")).FullName;
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n");
        File.WriteAllText(Path.Combine(prefix, "system.reg"), "WINE REGISTRY Version 2\n");
        var fx = await ViewModelFixture.StartAsync(
            [new DetectedGame { Name = "Hades", Source = "Steam", SteamAppId = 1145360, InstallPath = folder, BinaryDirectory = folder, PrefixPath = prefix }],
            wineRunning: wineRunning);
        fx.Vm.GameUninstalls = new GameUninstallService(new FakeRunner(), new FreedesktopTrash(Path.Combine(_root, "Trash"), _ => "/", () => DateTime.Now, "1000"));
        var game = fx.Vm.AllLibraryGames.Single();
        var dof = Path.Combine(folder, "dof-fix.asi");
        File.WriteAllText(dof, "dof fix");
        fx.Records.Upsert(Record(game, ManagedComponentKind.DofFix, folder, new LinuxDeployedFile { Path = dof, Sha256 = Hash(dof) }));
        return new(fx, game, folder, manifest, dof);
    }

    private static LinuxDeploymentRecord Record(DetectedGame game, ManagedComponentKind kind, string folder, params LinuxDeployedFile[] files) => new()
    {
        GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = kind, BinaryDirectory = folder, Files = [.. files],
    };

    private static LinuxDeployedFile Owned(string folder, string name, string content)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, content);
        return new() { Path = path, Sha256 = Hash(path) };
    }

    private const string Refused = "Hades wasn't uninstalled: RHI couldn't remove all of its mods.";

    // ── S11: every refusal check before the first write ───────────────────────

    [Fact]
    public async Task S11_MfgUnlock_ChecksItsAddOnBeforePuttingTheXessFilesBack()
    {
        var shell = await ShellAsync();
        using var fx = shell.Fx;
        var addon = Owned(shell.Folder, "renodx-mfgunlock.addon64", "addon");
        var xess = Owned(shell.Folder, "libxess_fg.dll", "RHI's libxess_fg");
        var record = Record(shell.Game, ManagedComponentKind.MfgAdaUnlock, shell.Folder, addon);
        record.Metadata["MfgUnlock.IntelXess"] = JsonSerializer.Serialize(new[] { new IntelXessEntry { File = "libxess_fg.dll", Path = xess.Path, Sha256 = xess.Sha256! } });
        fx.Records.Upsert(record);
        fx.Managed.MfgUnlockFiles = new MfgUnlockFiles(new IntelXessFiles(new HttpClient(), Path.Combine(_root, "xess-cache")), fx.Records, journal: null);
        File.WriteAllText(addon.Path, "the add-on, changed outside RHI");

        var blockers = await fx.Managed.RemovalBlockersAsync(shell.Game);
        var line = await fx.Vm.UninstallGameAsync(shell.Game);

        Assert.Contains(blockers, b => b.Component == ManagedComponentKind.MfgAdaUnlock);
        Assert.StartsWith(Refused, line);
        Assert.True(File.Exists(shell.Dof)); // refused before DOF Fix went
        Assert.True(File.Exists(xess.Path)); // and before MFG Unlock's XeSS files went
        Assert.Equal(2, fx.Records.FindAll(shell.Game).Count);
        Assert.True(Directory.Exists(shell.Folder));
    }

    [Fact]
    public async Task S11_ShortFuse_ChecksReShadeBeforeSavingItsRepairedAddOnPath()
    {
        var shell = await ShellAsync();
        using var fx = shell.Fx;
        // An interrupted load-order rename: the record names renodx-dlss.addon64, the add-on is under its ZZZ name.
        var zzz = Owned(shell.Folder, ShortFuseDeploymentService.ZzzAddonFileName, "ShortFuse add-on");
        var record = Record(shell.Game, ManagedComponentKind.ShortFuse, shell.Folder,
            new LinuxDeployedFile { Path = Path.Combine(shell.Folder, ShortFuseDeploymentService.AddonFileName), Sha256 = zzz.Sha256 });
        // ShortFuse owns a ReShade transformation, but ReShade's record is gone: its removal refuses.
        record.Metadata[ShortFuseDeploymentService.MetaReShadeOriginalPath] = Path.Combine(shell.Folder, "dxgi.dll");
        fx.Records.Upsert(record);
        var ledger = File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json"));

        var blockers = await fx.Managed.RemovalBlockersAsync(shell.Game);

        Assert.Contains(blockers, b => b.Component == ManagedComponentKind.ShortFuse && b.Reason.Contains("ReShade deployment record is missing", StringComparison.Ordinal));
        Assert.Equal(ledger, File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json")));

        var line = await fx.Vm.UninstallGameAsync(shell.Game);

        Assert.StartsWith(Refused, line);
        Assert.True(File.Exists(shell.Dof));
        Assert.Equal(2, fx.Records.FindAll(shell.Game).Count);
        Assert.Equal(ledger, File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json"))); // the repaired path not saved either
    }

    [Fact]
    public async Task S11_OptiScaler_ChecksItselfBeforeMovingUniversalMfgOutOfItsPlugins()
    {
        var shell = await ShellAsync();
        using var fx = shell.Fx;
        var folder = shell.Folder;
        var proxy = Owned(folder, "dxgi.dll", "OptiScaler");
        fx.Records.Upsert(Record(shell.Game, ManagedComponentKind.OptiScaler, folder, proxy));
        Directory.CreateDirectory(Path.Combine(folder, "OptiScaler", "plugins"));
        var plugin = Owned(folder, Rtx40MfgStandaloneDeploymentService.PluginRelativePath, "Universal MFG Unlocker");
        var unlocker = Record(shell.Game, ManagedComponentKind.Rtx40MfgStandalone, folder, plugin);
        unlocker.Metadata["UniversalMFG.Placement"] = "OptiScalerPlugin";
        fx.Records.Upsert(unlocker);
        File.WriteAllText(proxy.Path, "OptiScaler, changed outside RHI"); // OptiScaler's removal refuses
        var before = Directory.GetFiles(folder).Order().ToArray();
        var ledger = File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json"));

        var blockers = await fx.Managed.RemovalBlockersAsync(shell.Game);
        var removed = await fx.Managed.RemoveAsync(shell.Game, ManagedComponentKind.OptiScaler);

        Assert.Contains(blockers, b => b.Component == ManagedComponentKind.OptiScaler);
        Assert.False(removed.Success);
        Assert.Contains("Protected modified file", removed.Message);
        Assert.True(File.Exists(plugin.Path)); // the plugin was not moved out for a removal that refused
        Assert.Equal(before, Directory.GetFiles(folder).Order().ToArray());
        Assert.Equal(ledger, File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json")));
    }

    // ── S12: what a passed component would put back ───────────────────────────

    [Fact]
    public async Task S12_ShortFuseWrappedByNrCostScaler_BothUnchanged_PassesThePreCheck()
    {
        var shell = await ShellAsync();
        using var fx = shell.Fx;
        var folder = shell.Folder;
        // ShortFuse's runtime, renamed to _real by NR Cost Scaler, whose proxy now has the runtime's name.
        var runtime = Path.Combine(folder, NrCostScalerService.ProxyDllName);
        File.WriteAllText(runtime, "ShortFuse's nvngx_dlssnr");
        var runtimeSha = Hash(runtime);
        var addon = Owned(folder, ShortFuseDeploymentService.AddonFileName, "ShortFuse add-on");
        fx.Records.Upsert(Record(shell.Game, ManagedComponentKind.ShortFuse, folder, new LinuxDeployedFile { Path = runtime, Sha256 = runtimeSha }, addon));
        var real = Path.Combine(folder, NrCostScalerService.RealDllName);
        File.Move(runtime, real);
        var proxy = Owned(folder, NrCostScalerService.ProxyDllName, "NR Cost Scaler proxy");
        var ini = Owned(folder, NrCostScalerService.IniFileName, "[scale]\n");
        var scaler = Record(shell.Game, ManagedComponentKind.NrCostScaler, folder, new LinuxDeployedFile { Path = real, Sha256 = runtimeSha }, proxy, ini);
        scaler.Metadata["NrCostScaler.Owner"] = "ShortFuse";
        scaler.Metadata["NrCostScaler.OwnerSha256"] = runtimeSha;
        fx.Records.Upsert(scaler);

        var blockers = await fx.Managed.RemovalBlockersAsync(shell.Game);

        Assert.Empty(blockers);
        Assert.Equal("NR Cost Scaler proxy", File.ReadAllText(runtime)); // the dry run changed nothing
        Assert.Equal("ShortFuse's nvngx_dlssnr", File.ReadAllText(real));
        Assert.Equal(3, fx.Records.FindAll(shell.Game).Count);
    }

    [Fact]
    public async Task S12_ThePutBackIsOnlyWhatThePassedComponentWouldRestore()
    {
        var shell = await ShellAsync();
        using var fx = shell.Fx;
        var folder = shell.Folder;
        var runtime = Path.Combine(folder, NrCostScalerService.ProxyDllName);
        File.WriteAllText(runtime, "ShortFuse's nvngx_dlssnr");
        var runtimeSha = Hash(runtime);
        fx.Records.Upsert(Record(shell.Game, ManagedComponentKind.ShortFuse, folder, new LinuxDeployedFile { Path = runtime, Sha256 = runtimeSha }));
        var real = Path.Combine(folder, NrCostScalerService.RealDllName);
        File.Move(runtime, real);
        File.WriteAllText(real, "ShortFuse's runtime, changed outside RHI"); // the scaler refuses, so it puts nothing back
        var proxy = Owned(folder, NrCostScalerService.ProxyDllName, "NR Cost Scaler proxy");
        var scaler = Record(shell.Game, ManagedComponentKind.NrCostScaler, folder, new LinuxDeployedFile { Path = real, Sha256 = runtimeSha }, proxy);
        scaler.Metadata["NrCostScaler.Owner"] = "ShortFuse";
        fx.Records.Upsert(scaler);

        var blockers = await fx.Managed.RemovalBlockersAsync(shell.Game);

        Assert.Contains(blockers, b => b.Component == ManagedComponentKind.NrCostScaler);
        Assert.Contains(blockers, b => b.Component == ManagedComponentKind.ShortFuse);
    }

    // ── Safety net: a refusal part-way stops the uninstall ────────────────────

    [Fact]
    public async Task SafetyNet_ALateRefusalStopsAtOnce_TheFolderStays_AndTheStatusNamesBothLists()
    {
        string? dof = null;
        // Wine starts in the prefix once DOF Fix is gone: the pre-check saw it idle, RTX Encore's real removal refuses.
        var shell = await ShellAsync(_ => dof is not null && !File.Exists(dof));
        dof = shell.Dof;
        using var fx = shell.Fx;
        var bink = Owned(shell.Folder, "bink2w64.dll", "RTX Encore proxy");
        File.WriteAllText(Path.Combine(shell.Folder, "bink2w64Hooked.dll"), "the game's own Bink");
        var encore = Record(shell.Game, ManagedComponentKind.RtxEncore, shell.Folder, bink);
        encore.Metadata["RtxEncore.Name"] = "bink2w64.dll";
        encore.Metadata["RtxEncore.KeptOriginal"] = "bink2w64Hooked.dll";
        fx.Records.Upsert(encore);
        var exe = Owned(shell.Folder, "relimiter.addon64", "ReLimiter");
        fx.Records.Upsert(Record(shell.Game, ManagedComponentKind.ReLimiter, shell.Folder, exe)); // between the two: removed before Encore

        var line = await fx.Vm.UninstallGameAsync(shell.Game);

        Assert.StartsWith("Hades wasn't uninstalled: a mod's removal refused part-way, so RHI stopped and left the game folder as it is.", line);
        Assert.Contains("Removed: Universal UE DOF Fix, ReLimiter.", line);
        Assert.Contains("Still installed: RTX Encore (", line);
        Assert.False(File.Exists(shell.Dof));
        Assert.True(File.Exists(bink.Path));
        Assert.Equal([ManagedComponentKind.RtxEncore], fx.Records.FindAll(shell.Game).Select(r => r.Component));
        Assert.True(Directory.Exists(shell.Folder));
        Assert.True(File.Exists(shell.Manifest));
        Assert.False(Directory.Exists(Path.Combine(_root, "Trash", "files")));
    }

    [Fact]
    public async Task SafetyNet_NothingIsTriedAfterTheRefusal()
    {
        string? dof = null;
        var shell = await ShellAsync(_ => dof is not null && !File.Exists(dof));
        dof = shell.Dof;
        using var fx = shell.Fx;
        var bink = Owned(shell.Folder, "bink2w64.dll", "RTX Encore proxy");
        File.WriteAllText(Path.Combine(shell.Folder, "bink2w64Hooked.dll"), "the game's own Bink");
        var encore = Record(shell.Game, ManagedComponentKind.RtxEncore, shell.Folder, bink);
        encore.Metadata["RtxEncore.Name"] = "bink2w64.dll";
        encore.Metadata["RtxEncore.KeptOriginal"] = "bink2w64Hooked.dll";
        fx.Records.Upsert(encore);
        var asi = Owned(shell.Folder, "dxgi.dll", "Ultimate ASI Loader"); // removed last: never reached
        fx.Records.Upsert(Record(shell.Game, ManagedComponentKind.UltimateAsiLoader, shell.Folder, asi));

        var line = await fx.Vm.UninstallGameAsync(shell.Game);

        Assert.Contains("Still installed: RTX Encore (", line);
        Assert.Contains("Ultimate ASI Loader", line);
        Assert.True(File.Exists(asi.Path));
        Assert.Equal(new[] { ManagedComponentKind.RtxEncore, ManagedComponentKind.UltimateAsiLoader }.Order(), fx.Records.FindAll(shell.Game).Select(r => r.Component).Order());
    }
}
