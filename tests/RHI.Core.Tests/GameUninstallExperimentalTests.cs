using RHI.Core.Models;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Launch;
using RHI.Platform.Linux.Paths;

namespace RHI.Core.Tests;

/// <summary>
/// w15/experimental after the library lane (#341 with #367): Uninstall game takes out URTI and CRCGI, each through its own
/// remover in the removal order (before ReShade): their files, the technique RHI switched on, the search path and Generic
/// Depth back off. A URTI add-on changed outside RHI refuses in the dry run, before anything changes.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class GameUninstallExperimentalTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-unin-exp-{Guid.NewGuid():N}");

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

    private sealed record Shell(ViewModelFixture Fx, DetectedGame Game, string Folder);

    private static LinuxDeployedFile Owned(string folder, string name, string content, bool settings = false)
    {
        var path = Path.Combine(folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return new() { Path = path, Sha256 = RHI.Core.Deployment.FileHash.Sha256Hex(path), AllowUserChanges = settings };
    }

    private async Task<Shell> ShellAsync()
    {
        var steamapps = Directory.CreateDirectory(Path.Combine(_root, "library", "steamapps")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(steamapps, "common", "RDR2")).FullName;
        File.WriteAllText(Path.Combine(folder, "RDR2.exe"), "MZ");
        File.WriteAllText(Path.Combine(steamapps, "appmanifest_1174180.acf"), "\"AppState\"\n{\n\t\"appid\"\t\t\"1174180\"\n\t\"installdir\"\t\t\"RDR2\"\n}\n");
        var prefix = Directory.CreateDirectory(Path.Combine(steamapps, "compatdata", "1174180", "pfx")).FullName;
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n");
        File.WriteAllText(Path.Combine(prefix, "system.reg"), "WINE REGISTRY Version 2\n");
        var fx = await ViewModelFixture.StartAsync(
            [new DetectedGame { Name = "Red Dead Redemption 2", Source = "Steam", SteamAppId = 1174180, InstallPath = folder, BinaryDirectory = folder, PrefixPath = prefix, GraphicsApi = GraphicsApi.DirectX12 }]);
        fx.Vm.GameUninstalls = new GameUninstallService(new FakeRunner(), new FreedesktopTrash(Path.Combine(_root, "Trash"), _ => "/", () => DateTime.Now, "1000"));
        fx.Vm.ConfirmUninstallGameAsync = _ => Task.FromResult<MainWindowViewModel.UninstallGameChoice?>(new(false));
        var game = fx.Vm.AllLibraryGames.Single();

        var ini = Path.Combine(folder, "ReShade.ini");
        File.WriteAllText(ini, "[ADDON]\nDisabledAddons=Effect Runtime Sync\n\n[GENERAL]\nEffectSearchPaths=.\\reshade-shaders\\Shaders\\**,.\\reshade-shaders\\RHI\\URTI\\Shaders\\**\n");
        var preset = Path.Combine(folder, "ReShadePreset.ini");
        File.WriteAllText(preset, "Techniques=SMAA@SMAA.fx,URTI@urti.fx,CRCGI_v3@CRCGI_v3.fx\n");
        var tree = Path.Combine("reshade-shaders", "RHI");

        var urti = new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.Urti, BinaryDirectory = folder, Version = "108",
            Files = [Owned(folder, UrtiDeploymentService.Addon64, "URTI add-on"), Owned(folder, UrtiDeploymentService.IniName, "live=1\n", settings: true),
                Owned(folder, Path.Combine(tree, "URTI", "Shaders", "urti.fx"), "URTI effect")],
            DirectoriesCreatedByRhi = [Path.Combine(folder, "reshade-shaders")],
        };
        urti.Metadata[ExperimentalAddonDeploymentService.MetaTechnique] = UrtiDeploymentService.Technique;
        urti.Metadata[ExperimentalAddonDeploymentService.MetaPresetPath] = preset;
        urti.Metadata[ExperimentalAddonDeploymentService.MetaIniPath] = ini;
        urti.Metadata[ExperimentalAddonDeploymentService.MetaIniEffectAdded] = "[\".\\\\reshade-shaders\\\\RHI\\\\URTI\\\\Shaders\\\\**\"]";
        urti.Metadata[GenericDepthOwnership.RhiTurnedOnKey] = "1";
        fx.Records.Upsert(urti);

        var crcgi = new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.Crcgi, BinaryDirectory = folder, Version = "3",
            Files = [Owned(folder, Path.Combine(tree, "CRCGI", "Shaders", "CRCGI_v3.fx"), "CRCGI pixel build")],
            DirectoriesCreatedByRhi = [Path.Combine(folder, "reshade-shaders")],
        };
        crcgi.Metadata[ExperimentalAddonDeploymentService.MetaTechnique] = "CRCGI_v3@CRCGI_v3.fx";
        crcgi.Metadata[ExperimentalAddonDeploymentService.MetaPresetPath] = preset;
        crcgi.Metadata[ExperimentalAddonDeploymentService.MetaIniPath] = ini;
        crcgi.Metadata[GenericDepthOwnership.RhiTurnedOnKey] = "1";
        crcgi.Metadata[CrcgiDeploymentService.MetaBuild] = nameof(CrcgiBuild.Pixel);
        fx.Records.Upsert(crcgi);
        return new(fx, game, folder);
    }

    [Fact]
    public void BothComeOut_BeforeReShade_AndFrameWarpIsInTheOrderToo()
    {
        Assert.True(LinuxManagedComponentService.RemovalRank(ManagedComponentKind.Urti) < LinuxManagedComponentService.RemovalRank(ManagedComponentKind.ReShade));
        Assert.True(LinuxManagedComponentService.RemovalRank(ManagedComponentKind.Crcgi) < LinuxManagedComponentService.RemovalRank(ManagedComponentKind.ReShade));
        Assert.True(LinuxManagedComponentService.RemovalRank(ManagedComponentKind.FrameWarp) < LinuxManagedComponentService.RemovalRank(ManagedComponentKind.ReShade));
        Assert.True(LinuxManagedComponentService.IsRemovableComponent(ManagedComponentKind.Urti));
    }

    [Fact]
    public async Task UninstallGame_RemovesUrtiAndCrcgi_ThroughTheirOwnRemovers()
    {
        var shell = await ShellAsync();
        using var fx = shell.Fx;

        Assert.Equal([ManagedComponentKind.Urti, ManagedComponentKind.Crcgi], fx.Managed.RemovableComponents(shell.Game));
        Assert.Empty(await fx.Managed.RemovalBlockersAsync(shell.Game));
        Assert.True(File.Exists(Path.Combine(shell.Folder, UrtiDeploymentService.Addon64))); // the dry run changed nothing

        var line = await fx.Vm.UninstallGameAsync(shell.Game);

        Assert.Equal("Red Dead Redemption 2 was uninstalled.", line);
        Assert.Empty(fx.Records.FindAll(shell.Game));
        var trashed = Path.Combine(_root, "Trash", "files", "RDR2");
        Assert.False(File.Exists(Path.Combine(trashed, UrtiDeploymentService.Addon64)));
        Assert.False(File.Exists(Path.Combine(trashed, UrtiDeploymentService.IniName)));
        Assert.False(Directory.Exists(Path.Combine(trashed, "reshade-shaders")));
        Assert.Equal("Techniques=SMAA@SMAA.fx\n", File.ReadAllText(Path.Combine(trashed, "ReShadePreset.ini")).ReplaceLineEndings("\n"));
        var ini = File.ReadAllText(Path.Combine(trashed, "ReShade.ini"));
        Assert.Contains("DisabledAddons=Generic Depth,Effect Runtime Sync", ini); // the last one out turned it off again
        Assert.DoesNotContain(@"RHI\URTI", ini);
    }

    [Fact]
    public async Task AChangedUrtiAddon_RefusesInTheDryRun_AndNothingChanges()
    {
        var shell = await ShellAsync();
        using var fx = shell.Fx;
        File.WriteAllText(Path.Combine(shell.Folder, UrtiDeploymentService.Addon64), "someone else's add-on");
        var ledger = File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json"));
        var files = Directory.GetFiles(shell.Folder, "*", SearchOption.AllDirectories).Order().Select(f => (f, File.ReadAllText(f))).ToArray();

        var blockers = await fx.Managed.RemovalBlockersAsync(shell.Game);

        var blocker = Assert.Single(blockers);
        Assert.Equal(ManagedComponentKind.Urti, blocker.Component);
        Assert.StartsWith("URTI" + ExperimentalAddonDeploymentService.ModifiedTail, blocker.Reason, StringComparison.Ordinal);
        var line = await fx.Vm.UninstallGameAsync(shell.Game);
        Assert.StartsWith("Red Dead Redemption 2 wasn't uninstalled: RHI couldn't remove all of its mods.", line);
        Assert.Equal(files, Directory.GetFiles(shell.Folder, "*", SearchOption.AllDirectories).Order().Select(f => (f, File.ReadAllText(f))).ToArray());
        Assert.Equal(ledger, File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json")));
    }

    /// <summary>Round 1 (Sol S5): URTI's Shaders folder can't take a new file: the dry run refuses for URTI and nothing changes.</summary>
    [Fact]
    public async Task AnUnwritableShadersFolder_RefusesInTheDryRun_AndNothingChanges()
    {
        var shell = await ShellAsync();
        using var fx = shell.Fx;
        var shaders = Path.Combine(shell.Folder, "reshade-shaders", "RHI", "URTI", "Shaders");
        var ledger = File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json"));
        var files = Directory.GetFiles(shell.Folder, "*", SearchOption.AllDirectories).Order().Select(f => (f, File.ReadAllText(f))).ToArray();
        File.SetUnixFileMode(shaders, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var blockers = await fx.Managed.RemovalBlockersAsync(shell.Game);

            var blocker = Assert.Single(blockers);
            Assert.Equal(ManagedComponentKind.Urti, blocker.Component);
            Assert.StartsWith(RHI.Core.Deployment.AtomicFile.FolderNotWritablePrefix, blocker.Reason, StringComparison.Ordinal);
            var line = await fx.Vm.UninstallGameAsync(shell.Game);
            Assert.StartsWith("Red Dead Redemption 2 wasn't uninstalled: RHI couldn't remove all of its mods.", line);
            Assert.Equal(files, Directory.GetFiles(shell.Folder, "*", SearchOption.AllDirectories).Order().Select(f => (f, File.ReadAllText(f))).ToArray());
            Assert.Equal(ledger, File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json")));
        }
        finally { File.SetUnixFileMode(shaders, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }

    /// <summary>Sol r2 S7: a ReShade.ini the removal would snapshot but can't read refuses in the dry run; nothing changes.</summary>
    [Fact]
    public async Task AnUnreadableReShadeIni_RefusesInTheDryRun_AndNothingChanges()
    {
        var shell = await ShellAsync();
        using var fx = shell.Fx;
        var ini = Path.Combine(shell.Folder, "ReShade.ini");
        var ledger = File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json"));
        var before = File.ReadAllText(ini);
        File.SetUnixFileMode(ini, UnixFileMode.None);
        try
        {
            var blockers = await fx.Managed.RemovalBlockersAsync(shell.Game);

            Assert.Equal(ManagedComponentKind.Urti, blockers[0].Component);
            Assert.Equal(LinuxManagedComponentService.RemovalUnreadableMessage, blockers[0].Reason);
            var line = await fx.Vm.UninstallGameAsync(shell.Game);
            Assert.StartsWith("Red Dead Redemption 2 wasn't uninstalled: RHI couldn't remove all of its mods.", line);
            Assert.Equal(ledger, File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json")));
            Assert.True(File.Exists(Path.Combine(shell.Folder, UrtiDeploymentService.Addon64)));
        }
        finally { File.SetUnixFileMode(ini, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
        Assert.Equal(before, File.ReadAllText(ini));
    }
}
