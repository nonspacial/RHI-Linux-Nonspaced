using System.Text;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #366: upstream 2.9.5–2.9.6.3 Extras fixes that do not apply to RHI Linux, pinned through the public entry points.
/// </summary>
public sealed partial class UltimateAsiLoaderDeploymentServiceTests
{
    // Upstream 2.9.6.3 (6b8c50a7, "removing Ultimate ASI Loader deleting the settings file of the mod it was chained to, for
    // example Special K's dxgi.ini"): does not apply. RHI Linux's ASI Loader owns only its proxy (and moves the game's own DLL
    // to its Hooked name and back); it never deletes <name>.ini.
    [Fact]
    public async Task Remove_AfterChainingSpecialK_KeepsItsIni_AndPutsItsDllBack()
    {
        using var fixture = CreateGame("chained-ini", 0x8664);
        var dxgi = Path.Combine(fixture.Bin, "dxgi.dll");
        var specialK = Encoding.ASCII.GetBytes("Special K dxgi.dll " + Guid.NewGuid().ToString("N"));
        File.WriteAllBytes(dxgi, specialK);
        var ini = Path.Combine(fixture.Bin, "dxgi.ini");
        File.WriteAllText(ini, "[SpecialK.System]\nShowEULA=false\n");
        using var http = new HttpClient(CreateReleaseHandler(CreateUalZip(0x8664, marker: 0x61), "9.7.4"));
        var records = new LinuxDeploymentRecordStore(Path.Combine(fixture.Root, "deployments.json"));
        var service = new UltimateAsiLoaderDeploymentService(http, records, new WineDllOverrideService(), Path.Combine(fixture.Root, "cache"));

        Assert.True((await service.InstallAsync(fixture.Game, "dxgi.dll")).Success);
        Assert.Equal(specialK, File.ReadAllBytes(Path.Combine(fixture.Bin, "dxgiHooked.dll")));
        var remove = await service.RemoveAsync(fixture.Game);

        Assert.True(remove.Success, remove.Message);
        Assert.Equal(specialK, File.ReadAllBytes(dxgi));
        Assert.Equal("[SpecialK.System]\nShowEULA=false\n", File.ReadAllText(ini));
    }

    // Upstream 2.9.5 ("RE Framework, ASI Loader and other mods that use dinput8.dll overwriting each other"): does not apply.
    // ASI Loader under a name another RHI component holds is refused before any change (RE Framework, in turn, refuses a
    // dinput8.dll it did not place: REFrameworkDeploymentServiceTests.Install_ProtectsExternalDinput8BeforeNetwork).
    [Fact]
    public async Task Install_AsDinput8_WhereRhisReFrameworkIs_IsRefusedAndChangesNothing()
    {
        using var fixture = CreateGame("ref-dinput8", 0x8664);
        var dinput8 = Path.Combine(fixture.Bin, "dinput8.dll");
        var reFramework = Encoding.ASCII.GetBytes("RE Framework dinput8.dll");
        File.WriteAllBytes(dinput8, reFramework);
        var records = new LinuxDeploymentRecordStore(Path.Combine(fixture.Root, "deployments.json"));
        records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(fixture.Game), GameName = fixture.Game.Name, Component = ManagedComponentKind.REFramework,
            BinaryDirectory = fixture.Bin, Version = "1.0",
            Files = [new LinuxDeployedFile { Path = dinput8, Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(reFramework)) }]
        });
        var registry = Registry(fixture);
        using var http = new HttpClient(CreateReleaseHandler(CreateUalZip(0x8664, marker: 0x62), "9.7.4"));
        var service = new UltimateAsiLoaderDeploymentService(http, records, new WineDllOverrideService(), Path.Combine(fixture.Root, "cache"));

        var install = await service.InstallAsync(fixture.Game, "dinput8.dll");

        Assert.False(install.Success);
        Assert.Contains("already owned by another RHI-managed component", install.Message, StringComparison.Ordinal);
        Assert.Equal(reFramework, File.ReadAllBytes(dinput8));
        Assert.False(File.Exists(Path.Combine(fixture.Bin, "dinput8Hooked.dll")));
        Assert.Equal(registry, Registry(fixture));
        Assert.Null(records.Find(fixture.Game, ManagedComponentKind.UltimateAsiLoader));
    }
}

/// <summary>
/// #366 (upstream 2.9.5 <c>ce84be25</c>, "games with DLSS Enabler showing OptiScaler as installed"): does not apply. Upstream
/// took an <c>OptiScaler.ini</c> beside a proxy DLL as OptiScaler; DLSS Enabler 4 writes its own OptiScaler.ini. RHI Linux
/// identifies OptiScaler only by its DLL's version resource (FileDescription OptiScaler, CompanyName nitec, #154).
/// </summary>
public sealed class DlssEnablerNotOptiScalerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rhi-dlss-enabler-probe-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Theory]
    [InlineData("dxgi.dll")]
    [InlineData("version.dll")]
    [InlineData("winmm.dll")]
    public void DlssEnablerWithItsOptiScalerIni_IsNotOptiScaler(string proxy)
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, proxy, "bin")).FullName;
        var exe = Path.Combine(bin, "Game.exe");
        PeArchitectureDetectorTests.WritePe(exe, 0x8664);
        // DLSS Enabler 4.x has OptiScaler built in: its own version resource, OptiScaler's strings in its body.
        var enabler = Path.Combine(bin, proxy);
        File.WriteAllBytes(enabler, PeVersionReaderTests.BuildVersionedPe("4.10.0.23", "4.10.0.23", 300_000,
            extraStrings: [("CompanyName", "Artur Graniszewski"), ("FileDescription", "DLSS Enabler")],
            bodyText: "optiscaler/OptiScaler OptiScaler_DontLoad OptiScaler.ini"));
        var ini = Path.Combine(bin, "OptiScaler.ini");
        File.WriteAllText(ini, "[Upscalers]\nDx12Upscaler=auto\n");
        var game = new DetectedGame { Name = "Townfall", InstallPath = Path.Combine(_root, proxy), BinaryDirectory = bin, ExecutablePath = exe, Runner = "Proton" };

        var components = ComponentProbe.Probe(game, [exe, enabler, ini]);

        Assert.NotEqual(ComponentAvailability.Installed, components.Single(c => c.Kind == ManagedComponentKind.OptiScaler).Availability);

        // The same folder with OptiScaler's own DLL is OptiScaler: the probe above saw the files.
        File.WriteAllBytes(enabler, OptiScalerIdentityTests.OptiScalerDll());
        Assert.Equal(ComponentAvailability.Installed, ComponentProbe.Probe(game, [exe, enabler, ini]).Single(c => c.Kind == ManagedComponentKind.OptiScaler).Availability);
    }
}
