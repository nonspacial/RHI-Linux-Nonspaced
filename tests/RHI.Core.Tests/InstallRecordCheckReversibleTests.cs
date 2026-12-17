using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// Council r2 (should 8): Shift + Refresh drops a record only when nothing it could put back is left: not while a game file
/// it replaced still holds RHI's bytes, a <c>.original</c> copy is there, a Wine override still holds what RHI wrote, or the
/// Vulkan layer's registry values are recorded. A custom DLL record that mixes an added DLL with a replacement included.
/// </summary>
public sealed class InstallRecordCheckReversibleTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-record-check-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private sealed class NotRunning : IGameRunningProbe
    {
        public bool IsRunning(DetectedGame game) => false;
    }

    [Fact]
    public async Task ACustomDllRecord_WithAnAddedDllGone_AndAReplacementStillIn_IsKept()
    {
        var records = new LinuxDeploymentRecordStore(Path.Combine(_root, "deployments.json"));
        var folder = Directory.CreateDirectory(Path.Combine(_root, "Custom", "DLLs")).FullName;
        File.WriteAllBytes(Path.Combine(folder, "SpecialK64.dll"), CustomDllDeploymentServiceTests.Dll(0x8664, 0x51));
        File.WriteAllBytes(Path.Combine(folder, "Extra64.dll"), CustomDllDeploymentServiceTests.Dll(0x8664, 0x61));
        var bin = Directory.CreateDirectory(Path.Combine(_root, "game", "bin")).FullName;
        File.WriteAllBytes(Path.Combine(bin, "Game.exe"), CacheForeignFileRejectionTests.Pe(0x8664, 64 * 1024, 0x11));
        File.WriteAllBytes(Path.Combine(bin, "dxgi.dll"), CustomDllDeploymentServiceTests.Dll(0x8664, 0x01)); // the game's own
        var prefix = Directory.CreateDirectory(Path.Combine(_root, "pfx")).FullName;
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n\n[Software\\\\Wine\\\\Other] 1\n\"x\"=\"y\"\n");
        var game = new DetectedGame
        {
            Name = "Mixed", Source = "Manual", Runner = "Wine", InstallPath = Path.GetDirectoryName(bin)!, BinaryDirectory = bin,
            ExecutablePath = Path.Combine(bin, "Game.exe"), PrefixPath = prefix, GraphicsApi = GraphicsApi.DirectX11,
        };
        var service = new CustomDllDeploymentService(records, new WineDllOverrideService(), folder, new DeploymentJournal(Path.Combine(_root, "journal")), new NotRunning());
        Assert.True((await service.InstallAsync(game, "SpecialK64.dll", "dxgi.dll")).Success); // a replacement (dxgi.dll.original)
        Assert.True((await service.InstallAsync(game, "Extra64.dll", "version.dll")).Success); // an added DLL
        File.Delete(Path.Combine(bin, "version.dll")); // the user deletes the added one

        Assert.Empty(InstallRecordCheck.Gone(records.FindAll(game), prefixPath: prefix));
        Assert.Empty(InstallRecordCheck.Gone(records.FindAll(game))); // the prefix not known: kept too
    }

    private string Bin => Directory.CreateDirectory(Path.Combine(_root, "g", "bin")).FullName;

    private LinuxDeploymentRecord Record(params LinuxDeployedFile[] files)
        => new() { Component = ManagedComponentKind.CustomDll, BinaryDirectory = Bin, Files = [new() { Path = Path.Combine(Bin, "added.dll") }, .. files] };

    [Fact]
    public void AReplacementStillHoldingRhisBytes_KeepsTheRecord_OneTheGameGotBack_DoesNot()
    {
        var replaced = Path.Combine(Bin, "dxgi.dll");
        File.WriteAllText(replaced, "RHI's");
        var record = Record(new LinuxDeployedFile { Path = replaced, ExistedBeforeInstall = true, Sha256 = FileHash.Sha256Hex(replaced) });
        Assert.Empty(InstallRecordCheck.Gone([record], prefixPath: _root));

        File.WriteAllText(replaced, "the game's own, back after Verify");
        Assert.Equal([record], InstallRecordCheck.Gone([record], prefixPath: _root));
    }

    [Fact]
    public void AnOriginalCopy_KeepsTheRecord()
    {
        var replaced = Path.Combine(Bin, "dxgi.dll");
        File.WriteAllText(replaced + ".original", "the game's own");
        var record = Record(new LinuxDeployedFile { Path = replaced, ExistedBeforeInstall = true, Sha256 = "00" });
        Assert.Empty(InstallRecordCheck.Gone([record], prefixPath: _root));
    }

    [Fact]
    public void AWineOverrideThatStillHoldsRhisValue_KeepsTheRecord_OneThatsGone_DoesNot()
    {
        var prefix = Directory.CreateDirectory(Path.Combine(_root, "pfx2")).FullName;
        var hive = Path.Combine(prefix, "user.reg");
        File.WriteAllText(hive, "WINE REGISTRY Version 2\n\n[Software\\\\Wine\\\\Other] 1\n\"x\"=\"y\"\n");
        var written = new WineDllOverrideService().EnsureNativeBuiltin(prefix, "added");
        var record = Record();
        record.AdditionalWineOverrides.Add(written);
        Assert.Empty(InstallRecordCheck.Gone([record], prefixPath: prefix));

        File.WriteAllText(hive, "WINE REGISTRY Version 2\n\n[Software\\\\Wine\\\\Other] 1\n\"x\"=\"y\"\n"); // the prefix was reset
        Assert.Equal([record], InstallRecordCheck.Gone([record], prefixPath: prefix));
    }

    [Fact]
    public void TheVulkanLayersRegistryValues_KeepItsRecord()
    {
        var record = new LinuxDeploymentRecord
        {
            Component = ManagedComponentKind.ReShade, BinaryDirectory = Bin, Files = [new() { Path = Path.Combine(_root, "pfx", "drive_c", "layer.json") }],
            RegistryValues = [new WineRegistryValueRecord { Key = @"Software\Khronos\Vulkan\ImplicitLayers", Name = "C:\\layer.json", ChangedByRhi = true }],
        };
        Assert.Empty(InstallRecordCheck.Gone([record], prefixPath: _root));
    }
}
