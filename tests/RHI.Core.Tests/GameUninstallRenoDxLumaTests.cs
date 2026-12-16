using RHI.Core.Models;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Launch;
using RHI.Platform.Linux.Paths;

namespace RHI.Core.Tests;

/// <summary>
/// w15/renodx-luma: Uninstall game… and its dry run (#341) with the component shapes this lane adds. #357: a RenoDX install
/// from a zip package with Batman: Arkham City's files (the helper, its cache, DLSS and AMD's FSR files beside the add-on).
/// A package file changed outside RHI blocks the uninstall before anything changes; a DLSS the user swapped since (a file
/// RHI lets the user change) does not, and stays. #355: standalone Luma (its dxgi.dll) with RHI's ReShade beside it as
/// ReShade64.dll: a Luma dxgi.dll changed outside RHI blocks up front; otherwise the dry run passes both and the uninstall
/// removes Luma (ReShade back at dxgi.dll), then ReShade.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class GameUninstallRenoDxLumaTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-unin-rl-{Guid.NewGuid():N}");

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private sealed class FakeRunner : IGameUninstallRunner
    {
        public bool OpenUri(string uri) => true;
        public bool Start(IReadOnlyList<string> argv) => true;
        public Task<int> RunAsync(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken) => Task.FromResult(0);
        public bool IsSteamRunning() => false;
    }

    private static string Hash(string path) => RHI.Core.Deployment.FileHash.Sha256Hex(path);

    private static LinuxDeployedFile Owned(string folder, string name, string content, bool allowUserChanges = false)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, content);
        return new() { Path = path, Sha256 = Hash(path), AllowUserChanges = allowUserChanges };
    }

    internal sealed record Plain(ViewModelFixture Fx, DetectedGame Game, string Folder);

    /// <summary>Batman: Arkham City on Steam (Steam closed: RHI does it all) with RenoDX from its zip package.</summary>
    internal async Task<Plain> ArkhamCityAsync()
    {
        var steamapps = Directory.CreateDirectory(Path.Combine(_root, "library", "steamapps")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(steamapps, "common", "Batman Arkham City GOTY")).FullName;
        File.WriteAllText(Path.Combine(folder, "BatmanAC.exe"), "MZ");
        File.WriteAllText(Path.Combine(steamapps, "appmanifest_200260.acf"), "\"AppState\"\n{\n\t\"appid\"\t\t\"200260\"\n\t\"installdir\"\t\t\"Batman Arkham City GOTY\"\n}\n");
        var prefix = Directory.CreateDirectory(Path.Combine(steamapps, "compatdata", "200260", "pfx")).FullName;
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n");
        File.WriteAllText(Path.Combine(prefix, "system.reg"), "WINE REGISTRY Version 2\n");
        var fx = await ViewModelFixture.StartAsync(
            [new DetectedGame { Name = "Batman: Arkham City GOTY", Source = "Steam", SteamAppId = 200260, InstallPath = folder, BinaryDirectory = folder, PrefixPath = prefix }]);
        fx.Vm.GameUninstalls = new GameUninstallService(new FakeRunner(), new FreedesktopTrash(Path.Combine(_root, "Trash"), _ => "/", () => DateTime.Now, "1000"));
        var game = fx.Vm.AllLibraryGames.Single();
        var record = new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.RenoDX, BinaryDirectory = folder,
            Files =
            [
                Owned(folder, BatmanArkhamCitySetup.AddonName, "addon"),
                Owned(folder, BatmanArkhamCitySetup.HelperExe, "helper"),
                Owned(folder, "renodx-batmanac-physx-host64.cache", "cache"),
                Owned(folder, BatmanArkhamCitySetup.DlssName, "dlss", allowUserChanges: true),
                Owned(folder, "amd_fidelityfx_loader_dx12.dll", "loader", allowUserChanges: true),
            ],
        };
        record.Metadata[BatmanArkhamCitySetup.MetadataKey] = "1";
        record.Metadata[RenoDxDeploymentService.PackageMetadataKey] = "renodx-batmanac.zip";
        fx.Records.Upsert(record);
        return new(fx, game, folder);
    }

    private static async Task<Plain> StandaloneLumaAsync(GameUninstallRenoDxLumaTests owner)
    {
        var shell = await owner.ArkhamCityAsync();
        var fx = shell.Fx;
        fx.Records.Remove(shell.Game, ManagedComponentKind.RenoDX);
        var luma = new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(shell.Game), GameName = shell.Game.Name, Component = ManagedComponentKind.LumaFramework,
            BinaryDirectory = shell.Folder,
            Files = [Owned(shell.Folder, "dxgi.dll", "Luma standalone"), Owned(shell.Folder, "Luma.toml", "[Luma]\nDisplayMode = 1\n", allowUserChanges: true)],
            WineOverride = new WineOverrideRecord { DllName = "dxgi", ChangedByRhi = true, WrittenValue = "native,builtin" },
        };
        luma.Metadata[LumaFrameworkDeploymentService.MetaFormat] = LumaFrameworkDeploymentService.StandaloneFormatValue;
        var reShade = new LinuxDeploymentRecord
        {
            GameKey = luma.GameKey, GameName = luma.GameName, Component = ManagedComponentKind.ReShade, BinaryDirectory = shell.Folder,
            Files = [Owned(shell.Folder, "ReShade64.dll", "MZ ReShade crosire")],
        };
        fx.Records.Upsert(luma);
        fx.Records.Upsert(reShade);
        return shell;
    }

    [Fact]
    public async Task StandaloneLuma_ALumaDxgiChangedOutsideRhi_BlocksUpFront_AndNothingChanges()
    {
        var shell = await StandaloneLumaAsync(this);
        using var fx = shell.Fx;
        File.WriteAllText(Path.Combine(shell.Folder, "dxgi.dll"), "replaced by someone");
        var ledger = File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json"));
        var files = Directory.GetFiles(shell.Folder).Order().Select(f => (f, Hash(f))).ToArray();

        Assert.Contains(await fx.Managed.RemovalBlockersAsync(shell.Game), b => b.Component == ManagedComponentKind.LumaFramework);
        var line = await fx.Vm.UninstallGameAsync(shell.Game);

        Assert.StartsWith(shell.Game.Name + " wasn't uninstalled: RHI couldn't remove all of its mods.", line);
        Assert.Equal(files, Directory.GetFiles(shell.Folder).Order().Select(f => (f, Hash(f))).ToArray());
        Assert.Equal(ledger, File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json")));
    }

    [Fact]
    public async Task StandaloneLuma_TheDryRunPasses_AndTheRemovalPutsReShadeBackAtDxgi()
    {
        var shell = await StandaloneLumaAsync(this);
        using var fx = shell.Fx;

        Assert.Empty(await fx.Managed.RemovalBlockersAsync(shell.Game));
        var removed = await fx.Managed.RemoveAsync(shell.Game, ManagedComponentKind.LumaFramework);

        Assert.True(removed.Success, removed.Message);
        Assert.Equal("MZ ReShade crosire", File.ReadAllText(Path.Combine(shell.Folder, "dxgi.dll")));
        Assert.False(File.Exists(Path.Combine(shell.Folder, "ReShade64.dll")));
        Assert.False(File.Exists(Path.Combine(shell.Folder, "Luma.toml")));
        var reShade = fx.Records.Find(shell.Game, ManagedComponentKind.ReShade)!;
        Assert.Equal(Path.Combine(shell.Folder, "dxgi.dll"), Assert.Single(reShade.Files).Path);
        Assert.Equal("dxgi", reShade.WineOverride!.DllName);
    }

    // r1 S2: a dropped standalone Luma zip with Install ReShade with Luma off goes in alone: no ReShade is installed.
    [Fact]
    public async Task DroppedStandaloneLuma_WithInstallReShadeOff_InstallsNoReShade()
    {
        var shell = await ArkhamCityAsync();
        using var fx = shell.Fx;
        fx.Records.Remove(shell.Game, ManagedComponentKind.RenoDX);
        fx.Managed.LumaFramework.InstallReShadeWithLuma = () => false;
        fx.Managed.LumaFramework.Overrides = new WineDllOverrideService();
        var zip = Path.Combine(_root, "Luma-Drop.zip");
        using (var file = File.Create(zip))
        using (var archive = new System.IO.Compression.ZipArchive(file, System.IO.Compression.ZipArchiveMode.Create))
        {
            var pe = new byte[64 * 1024]; pe[0] = (byte)'M'; pe[1] = (byte)'Z'; BitConverter.GetBytes(0x80).CopyTo(pe, 0x3C);
            pe[0x80] = (byte)'P'; pe[0x81] = (byte)'E'; BitConverter.GetBytes((ushort)0x14c).CopyTo(pe, 0x84);
            using (var s = archive.CreateEntry("dxgi.dll").Open()) s.Write(pe);
            using (var s = archive.CreateEntry("Luma/Luma_Shaders.fx").Open()) s.Write(System.Text.Encoding.UTF8.GetBytes(new string('x', 4096)));
        }
        PeArchitectureDetectorTests.WritePe(Path.Combine(shell.Folder, "BatmanAC.exe"), 0x14c, 4096);
        shell.Game.ExecutablePath = Path.Combine(shell.Folder, "BatmanAC.exe");

        var installed = await fx.Managed.InstallLocalLumaPackageAsync(shell.Game, zip);

        Assert.True(installed.Success, installed.Message);
        Assert.Null(fx.Records.Find(shell.Game, ManagedComponentKind.ReShade));
        Assert.True(LumaFrameworkDeploymentService.IsStandalone(fx.Records.Find(shell.Game, ManagedComponentKind.LumaFramework)));
    }

    // #355: standalone Luma does not hold ReShade's removal (ReShade is only its guest), and the RenoDX row is amber beside it.
    [Fact]
    public async Task StandaloneLuma_DoesNotHoldReShadesRemoval_AndRenoDxBesideItIsAmber()
    {
        var shell = await StandaloneLumaAsync(this);
        using var fx = shell.Fx;
        var renoDx = new ManagedComponent { Kind = ManagedComponentKind.RenoDX, DisplayName = "RenoDX", Availability = ComponentAvailability.Installed };
        var reShadeRow = new ManagedComponent { Kind = ManagedComponentKind.ReShade, DisplayName = "ReShade", Availability = ComponentAvailability.Installed };

        fx.Managed.Decorate(shell.Game, [renoDx, reShadeRow]);
        var removed = await fx.Managed.RemoveAsync(shell.Game, ManagedComponentKind.ReShade);

        Assert.Equal(ManagedComponentRowDecorator.RenoDxBesideStandaloneLumaMessage, renoDx.Caution);
        Assert.True(new ComponentRowViewModel(renoDx, new CommunityToolkit.Mvvm.Input.RelayCommand(() => { })).HasCaution);
        Assert.DoesNotContain("depends on it", removed.Message);
        Assert.NotNull(fx.Records.Find(shell.Game, ManagedComponentKind.LumaFramework));
    }

    [Fact]
    public async Task APackageFileChangedOutsideRhi_BlocksTheUninstallUpFront_AndNothingChanges()
    {
        var shell = await ArkhamCityAsync();
        using var fx = shell.Fx;
        File.WriteAllText(Path.Combine(shell.Folder, BatmanArkhamCitySetup.HelperExe), "changed by someone");
        var ledger = File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json"));
        var files = Directory.GetFiles(shell.Folder).Order().Select(f => (f, Hash(f))).ToArray();

        var blockers = await fx.Managed.RemovalBlockersAsync(shell.Game);

        Assert.Contains(blockers, b => b.Component == ManagedComponentKind.RenoDX);
        var line = await fx.Vm.UninstallGameAsync(shell.Game);
        Assert.StartsWith(shell.Game.Name + " wasn't uninstalled: RHI couldn't remove all of its mods.", line);
        Assert.Equal(files, Directory.GetFiles(shell.Folder).Order().Select(f => (f, Hash(f))).ToArray());
        Assert.Equal(ledger, File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json")));
    }

    [Fact]
    public async Task ADlssTheUserSwapped_DoesNotBlock_AndTheRemovalTakesEverythingElse()
    {
        var shell = await ArkhamCityAsync();
        using var fx = shell.Fx;
        var dlss = Path.Combine(shell.Folder, BatmanArkhamCitySetup.DlssName);
        File.WriteAllText(dlss, "a DLSS the user picked");

        Assert.DoesNotContain(await fx.Managed.RemovalBlockersAsync(shell.Game), b => b.Component == ManagedComponentKind.RenoDX);
        var removed = await fx.Managed.RemoveAsync(shell.Game, ManagedComponentKind.RenoDX);

        Assert.True(removed.Success, removed.Message);
        Assert.Equal("a DLSS the user picked", File.ReadAllText(dlss));
        foreach (var name in new[] { BatmanArkhamCitySetup.AddonName, BatmanArkhamCitySetup.HelperExe, "renodx-batmanac-physx-host64.cache", "amd_fidelityfx_loader_dx12.dll" })
            Assert.False(File.Exists(Path.Combine(shell.Folder, name)), name);
        Assert.Null(fx.Records.Find(shell.Game, ManagedComponentKind.RenoDX));
    }
}
