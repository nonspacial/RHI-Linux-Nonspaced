using RHI.Core.Models;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Launch;
using RHI.Platform.Linux.Paths;

namespace RHI.Core.Tests;

/// <summary>
/// w15/extras-fg after the library merge (#341 with #361–#365): Uninstall game takes out this lane's components, each
/// through its own remover in the removal order: RTX Encore with the NVIDIA files it added for a game without DLSS, HSF,
/// Gyro4All with the game's Visual C++ runtime put back, Universal MFG Unlocker with RTX Hair's Microsoft files, and an
/// ASI Loader taken over from a mod (the mod's copy goes back). A running HSF Monitor refuses in the dry run, before
/// anything changes.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class GameUninstallExtrasFgTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-unin-xfg-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private sealed class FakeRunner : IGameUninstallRunner
    {
        public bool OpenUri(string uri) => true;
        public bool Start(IReadOnlyList<string> argv) => true;
        public Task<int> RunAsync(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken) => Task.FromResult(0);
        public bool IsSteamRunning() => false; // Steam closed: RHI does it all, its dry run first
    }

    private sealed record Shell(ViewModelFixture Fx, DetectedGame Game, string Folder);

    private static LinuxDeployedFile Owned(string folder, string name, string content)
    {
        var path = Path.Combine(folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return new() { Path = path, Sha256 = RHI.Core.Deployment.FileHash.Sha256Hex(path) };
    }

    private static LinuxDeploymentRecord Record(DetectedGame game, ManagedComponentKind kind, string folder, params LinuxDeployedFile[] files) => new()
    {
        GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = kind, BinaryDirectory = folder, Files = [.. files],
    };

    private async Task<Shell> ShellAsync()
    {
        var steamapps = Directory.CreateDirectory(Path.Combine(_root, "library", "steamapps")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(steamapps, "common", "Hades")).FullName;
        File.WriteAllText(Path.Combine(folder, "Hades.exe"), "MZ");
        File.WriteAllText(Path.Combine(steamapps, "appmanifest_1145360.acf"), "\"AppState\"\n{\n\t\"appid\"\t\t\"1145360\"\n\t\"installdir\"\t\t\"Hades\"\n}\n");
        var prefix = Directory.CreateDirectory(Path.Combine(steamapps, "compatdata", "1145360", "pfx")).FullName;
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n");
        File.WriteAllText(Path.Combine(prefix, "system.reg"), "WINE REGISTRY Version 2\n");
        var fx = await ViewModelFixture.StartAsync(
            [new DetectedGame { Name = "Hades", Source = "Steam", SteamAppId = 1145360, InstallPath = folder, BinaryDirectory = folder, PrefixPath = prefix, GraphicsApi = GraphicsApi.DirectX12 }]);
        fx.Vm.GameUninstalls = new GameUninstallService(new FakeRunner(), new FreedesktopTrash(Path.Combine(_root, "Trash"), _ => "/", () => DateTime.Now, "1000"));
        fx.Vm.ConfirmUninstallGameAsync = _ => Task.FromResult<MainWindowViewModel.UninstallGameChoice?>(new(false));
        var game = fx.Vm.AllLibraryGames.Single();

        // RTX Encore, with NVIDIA's DLSS file RHI added because the game has none (#363).
        var encore = Record(game, ManagedComponentKind.RtxEncore, folder, Owned(folder, "winmm.dll", "RTX Encore"), Owned(folder, "nvngx_dlss.dll", "NVIDIA DLSS 310.9.16"));
        encore.Metadata["RtxEncore.Name"] = "winmm.dll";
        encore.Metadata[RtxEncoreDeploymentService.MetaNoDlss] = "nvngx_dlss.dll";
        fx.Records.Upsert(encore);

        // HSF as a ReShade add-on beside the exe (#361).
        fx.Records.Upsert(Record(game, ManagedComponentKind.Hsf, folder, Owned(folder, HsfPackage.Addon64, "HSF add-on"),
            Owned(folder, Path.Combine(HsfPackage.StreamlineFolder, "sl.interposer.dll"), "HSF Streamline")));

        // Gyro4All, which renamed the game's old Visual C++ runtime so the prefix's newer one loads (#365).
        File.WriteAllText(Path.Combine(folder, "msvcp140.dll" + Gyro4AllDeploymentService.RuntimeBackupSuffix), "the game's msvcp140 14.29");
        var gyro = Record(game, ManagedComponentKind.Gyro4All, folder, Owned(folder, "xinput1_3.dll", "Gyro4All"),
            Owned(folder, Path.Combine(Gyro4AllDeploymentService.FolderName, "Gyro4All.dll"), "Gyro4All core"));
        gyro.Metadata["Gyro4All.RenamedRuntimes"] = "msvcp140.dll";
        fx.Records.Upsert(gyro);

        // Universal MFG Unlocker with RTX Hair's Microsoft DirectX Shader Compiler files (#362).
        var umfg = Record(game, ManagedComponentKind.Rtx40MfgStandalone, folder, Owned(folder, "version.dll", "Universal MFG Unlocker"),
            Owned(folder, "dxcompiler.dll", "Microsoft dxcompiler"), Owned(folder, "dxil.dll", "Microsoft dxil"));
        umfg.Metadata["UniversalMFG.ProxyName"] = "version.dll";
        umfg.Metadata[Rtx40MfgStandaloneDeploymentService.MetaRtxHairFiles] = "dxcompiler.dll|dxil.dll";
        fx.Records.Upsert(umfg);

        // An ASI Loader RHI took over from a mod (#364): the mod's own copy is kept to go back.
        var loader = Owned(folder, "dinput8.dll", "RHI's Ultimate ASI Loader");
        File.WriteAllText(UltimateAsiLoaderDeploymentService.ModBackupPath(loader.Path), "the mod's ASI Loader");
        var ual = Record(game, ManagedComponentKind.UltimateAsiLoader, folder, loader);
        ual.Metadata[UltimateAsiLoaderDeploymentService.MetaProxyName] = "dinput8.dll";
        ual.Metadata[UltimateAsiLoaderDeploymentService.MetaAdoptedFromMod] = "1";
        ual.Metadata["UAL.ModBackup"] = UltimateAsiLoaderDeploymentService.ModBackupPath(loader.Path);
        fx.Records.Upsert(ual);
        return new(fx, game, folder);
    }

    private static readonly ManagedComponentKind[] Lane =
    [
        ManagedComponentKind.Hsf, ManagedComponentKind.Gyro4All, ManagedComponentKind.RtxEncore,
        ManagedComponentKind.Rtx40MfgStandalone, ManagedComponentKind.UltimateAsiLoader
    ];

    [Fact]
    public async Task UninstallGame_RemovesEachOfTheLanesComponents_ThroughItsOwnRemover()
    {
        var shell = await ShellAsync();
        using var fx = shell.Fx;
        var monitorAsked = new List<string>();
        fx.Managed.Hsf!.MonitorRunningForTesting = path => { monitorAsked.Add(path); return false; };

        Assert.Equal(Lane.OrderBy(LinuxManagedComponentService.RemovalRank), fx.Managed.RemovableComponents(shell.Game));
        Assert.Empty(await fx.Managed.RemovalBlockersAsync(shell.Game));
        Assert.True(File.Exists(Path.Combine(shell.Folder, "nvngx_dlss.dll"))); // the dry run changed nothing

        var line = await fx.Vm.UninstallGameAsync(shell.Game);

        Assert.Equal("Hades was uninstalled.", line);
        Assert.Empty(fx.Records.FindAll(shell.Game));
        Assert.NotEmpty(monitorAsked); // HSF's own remover ran its Monitor check (dry run and removal)
        var trashed = Path.Combine(_root, "Trash", "files", "Hades");
        Assert.True(Directory.Exists(trashed));
        string[] gone = ["winmm.dll", "nvngx_dlss.dll", HsfPackage.Addon64, "xinput1_3.dll", "version.dll", "dxcompiler.dll", "dxil.dll", "dinput8.dll.original"];
        Assert.All(gone, name => Assert.False(File.Exists(Path.Combine(trashed, name)), name));
        Assert.False(File.Exists(Path.Combine(trashed, Gyro4AllDeploymentService.FolderName, "Gyro4All.dll")));
        Assert.Equal("the game's msvcp140 14.29", File.ReadAllText(Path.Combine(trashed, "msvcp140.dll"))); // Gyro4All's runtime restore
        Assert.Equal("the mod's ASI Loader", File.ReadAllText(Path.Combine(trashed, "dinput8.dll"))); // the taken-over loader's mod copy back
    }

    [Fact]
    public async Task ARunningHsfMonitor_RefusesInTheDryRun_AndNothingChanges()
    {
        var shell = await ShellAsync();
        using var fx = shell.Fx;
        fx.Managed.Hsf!.MonitorRunningForTesting = _ => true;
        var ledger = File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json"));
        var files = Directory.GetFiles(shell.Folder, "*", SearchOption.AllDirectories).Order().Select(f => (f, File.ReadAllText(f))).ToArray();

        var blockers = await fx.Managed.RemovalBlockersAsync(shell.Game);

        Assert.Equal([(ManagedComponentKind.Hsf, HsfDeploymentService.MonitorOpenMessage)], blockers);
        var line = await fx.Vm.UninstallGameAsync(shell.Game);
        Assert.StartsWith("Hades wasn't uninstalled: RHI couldn't remove all of its mods.", line);
        Assert.True(Directory.Exists(shell.Folder));
        Assert.False(Directory.Exists(Path.Combine(_root, "Trash", "files")));
        Assert.Equal(files, Directory.GetFiles(shell.Folder, "*", SearchOption.AllDirectories).Order().Select(f => (f, File.ReadAllText(f))).ToArray());
        Assert.Equal(ledger, File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json")));
        Assert.Equal(Lane.Length, fx.Records.FindAll(shell.Game).Count);
    }

    // Sol r5 S17: HSF turned Generic Depth on, and ReShade.ini is now a link to a file outside the game and the ReShade
    // config folder, which no ReShade.ini write follows. HSF's restore can't go through it, so the dry run refuses for HSF
    // and nothing changes: GITC Uplift (removed before HSF, sharing Launchpad's files) and HSF both stay installed.
    [Fact]
    public async Task AReShadeIniLinkOutsideTheRules_RefusesForHsfInTheDryRun_WithTheEarlierComponentKept()
    {
        var shell = await ShellAsync();
        using var fx = shell.Fx;
        fx.Managed.Hsf!.MonitorRunningForTesting = _ => false;
        var launchpad = Owned(shell.Folder, Path.Combine("reshade-shaders", "RHI", ImmerseLaunchpadService.TreeName, "Shaders", "Launchpad.fx"), "Launchpad");
        var hsf = fx.Records.Find(shell.Game, ManagedComponentKind.Hsf)!;
        hsf.Metadata["HSF.GenericDepthEnabled"] = "1";
        hsf.Files.Add(launchpad);
        fx.Records.Upsert(hsf);
        fx.Records.Upsert(Record(shell.Game, ManagedComponentKind.GitcUplift, shell.Folder, Owned(shell.Folder, "gitc_uplift.addon64", "GITC Uplift"), launchpad));
        var elsewhere = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName, "ReShade.ini");
        File.WriteAllText(elsewhere, "[ADDON]\nDisabledAddons=Effect Runtime Sync\n");
        File.CreateSymbolicLink(Path.Combine(shell.Folder, "ReShade.ini"), elsewhere);
        var ledger = File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json"));
        var files = Directory.GetFiles(shell.Folder, "*", SearchOption.AllDirectories).Order().Select(f => (f, File.ReadAllText(f))).ToArray();

        var blockers = await fx.Managed.RemovalBlockersAsync(shell.Game);

        var blocker = Assert.Single(blockers);
        Assert.Equal(ManagedComponentKind.Hsf, blocker.Component);
        Assert.StartsWith(RenoDxIniOverrideManager.LinkRefusalPrefix, blocker.Reason, StringComparison.Ordinal);
        var line = await fx.Vm.UninstallGameAsync(shell.Game);
        Assert.StartsWith("Hades wasn't uninstalled: RHI couldn't remove all of its mods.", line);
        Assert.NotNull(fx.Records.Find(shell.Game, ManagedComponentKind.GitcUplift));
        Assert.NotNull(fx.Records.Find(shell.Game, ManagedComponentKind.Hsf));
        Assert.Equal(files, Directory.GetFiles(shell.Folder, "*", SearchOption.AllDirectories).Order().Select(f => (f, File.ReadAllText(f))).ToArray());
        Assert.Equal(ledger, File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json")));
        Assert.Equal("[ADDON]\nDisabledAddons=Effect Runtime Sync\n", File.ReadAllText(elsewhere));
    }
}
