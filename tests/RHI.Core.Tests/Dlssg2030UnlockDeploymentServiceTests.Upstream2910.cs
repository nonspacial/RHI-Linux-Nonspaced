using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #366 (upstream 2.9.5 <c>5ab5bea9</c>, "the 20/30 FG Unlock update for installs older than 0.4.0 replacing another mod's
/// version.dll"): does not apply. An old install under a name the package no longer ships moves to version.dll only while
/// no file is there; otherwise the update is refused, naming the file, and changes nothing.
/// </summary>
public sealed partial class Dlssg2030UnlockDeploymentServiceTests
{
    [Fact]
    public async Task OldInstallUpdate_WhereAnotherModHoldsVersionDll_IsRefusedAndLeavesIt()
    {
        using var fixture = CreateGame("winhttp-taken", 0x8664, GraphicsApi.DirectX12);
        var handler = new DlssgHandler(CreatePe(0x8664, 320 * 1024, 0x47), UpstreamIni());
        using var http = new HttpClient(handler);
        var records = new LinuxDeploymentRecordStore(Path.Combine(fixture.Root, "deployments.json"));
        var service = CreateService(fixture, http, records);
        var (winhttp, _) = SeedOldInstall(fixture, records, "winhttp.dll");
        var version = Path.Combine(fixture.Bin, "version.dll");
        File.WriteAllBytes(version, [0x4D, 0x5A, 0x43, 0x45, 0x54]); // Cyber Engine Tweaks, ReShade, ASI Loader…
        var winhttpBytes = File.ReadAllBytes(winhttp);

        var update = await service.UpdateAsync(fixture.Game);

        Assert.False(update.Success);
        Assert.StartsWith(Dlssg2030UnlockDeploymentService.RetiredProxyTargetTakenPrefix, update.Message, StringComparison.Ordinal);
        Assert.Equal([0x4D, 0x5A, 0x43, 0x45, 0x54], File.ReadAllBytes(version));
        Assert.Equal(winhttpBytes, File.ReadAllBytes(winhttp));
        Assert.Equal("winhttp.dll", records.Find(fixture.Game, ManagedComponentKind.Dlssg2030Unlock)!.Metadata["FG2030.ProxyName"]);
    }
}
