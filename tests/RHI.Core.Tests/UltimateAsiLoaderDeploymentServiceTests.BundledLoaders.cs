using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #364 (upstream 2.9.6.8 <c>UltimateAsiLoaderService.Adopt</c>, 2.9.6.9 CET fix): an Ultimate ASI Loader a mod brought is
/// taken over (the mod's copy kept as a backup and put back on removal) instead of chained behind RHI's; Cyberpunk 2077
/// keeps CET's version.dll and RED4ext's winmm.dll free.
/// </summary>
public sealed partial class UltimateAsiLoaderDeploymentServiceTests
{
    /// <summary>An Ultimate ASI Loader build as mods ship it (its version resource names it).</summary>
    private static byte[] ModsLoader(string version, string marker)
        => PeVersionReaderTests.BuildVersionedPe(version, version, 96 * 1024,
            extraStrings: [("ProductName", "Ultimate-ASI-Loader"), ("FileDescription", "Ultimate ASI Loader " + marker)]);

    [Fact]
    public async Task Install_WhereAModBroughtItsOwnLoader_TakesItOver_AndRemovePutsTheModsCopyBack()
    {
        using var fixture = CreateGame("bundled", 0x8664);
        var winmm = Path.Combine(fixture.Bin, "winmm.dll");
        var modsCopy = ModsLoader("5.0.0.0", "mod");
        File.WriteAllBytes(winmm, modsCopy);
        var modIni = Path.Combine(fixture.Bin, "winmm.ini");
        File.WriteAllText(modIni, "[globalsets]\nloadplugins=1\n");
        using var http = new HttpClient(CreateReleaseHandler(CreateUalZip(0x8664, marker: 0x71), "9.7.4"));
        var records = new LinuxDeploymentRecordStore(Path.Combine(fixture.Root, "deployments.json"));
        var service = new UltimateAsiLoaderDeploymentService(http, records, new WineDllOverrideService(), Path.Combine(fixture.Root, "cache"));

        Assert.Equal("winmm.dll", service.FindBundledLoader(fixture.Game));
        var install = await service.InstallAsync(fixture.Game, "winmm.dll");

        Assert.True(install.Success, install.Message);
        Assert.Contains(UltimateAsiLoaderDeploymentService.AdoptedPrefix + "winmm.dll", install.Message, StringComparison.Ordinal);
        Assert.NotEqual(modsCopy, File.ReadAllBytes(winmm)); // RHI's build now
        Assert.Equal(modsCopy, File.ReadAllBytes(winmm + ".original"));
        Assert.False(File.Exists(Path.Combine(fixture.Bin, "winmmHooked.dll"))); // never a second loader behind RHI's
        var record = records.Find(fixture.Game, ManagedComponentKind.UltimateAsiLoader);
        Assert.True(UltimateAsiLoaderDeploymentService.IsAdoptedFromMod(record));
        Assert.Null(service.FindBundledLoader(fixture.Game)); // RHI manages it now

        var remove = await service.RemoveAsync(fixture.Game);

        Assert.True(remove.Success, remove.Message);
        Assert.Equal(UltimateAsiLoaderDeploymentService.ModCopyBackMessage, remove.Message.Split(" Wine")[0].TrimEnd());
        Assert.Equal(modsCopy, File.ReadAllBytes(winmm));
        Assert.False(File.Exists(winmm + ".original"));
        Assert.Equal("[globalsets]\nloadplugins=1\n", File.ReadAllText(modIni));
        Assert.Null(records.Find(fixture.Game, ManagedComponentKind.UltimateAsiLoader));
    }

    [Fact]
    public async Task Update_OfATakenOverLoader_KeepsTheModsBackup_AndRemovalStillPutsItBack()
    {
        using var fixture = CreateGame("bundled-update", 0x8664);
        var version = Path.Combine(fixture.Bin, "version.dll");
        var modsCopy = ModsLoader("5.0.0.0", "mod");
        File.WriteAllBytes(version, modsCopy);
        var zip1 = CreateUalZip(0x8664, 0x72);
        var zip2 = CreateUalZip(0x8664, 0x73);
        var records = new LinuxDeploymentRecordStore(Path.Combine(fixture.Root, "deployments.json"));
        using (var http = new HttpClient(CreateReleaseHandler(zip1, "9.7.4")))
            Assert.True((await new UltimateAsiLoaderDeploymentService(http, records, new WineDllOverrideService(), Path.Combine(fixture.Root, "cache"))
                .InstallAsync(fixture.Game, "version.dll")).Success);
        using var http2 = new HttpClient(CreateReleaseHandler(zip2, "9.8.0"));
        var service = new UltimateAsiLoaderDeploymentService(http2, records, new WineDllOverrideService(), Path.Combine(fixture.Root, "cache2"));

        var update = await service.UpdateAsync(fixture.Game);

        Assert.True(update.Success, update.Message);
        Assert.Equal("9.8.0", records.Find(fixture.Game, ManagedComponentKind.UltimateAsiLoader)!.Version);
        Assert.Equal(modsCopy, File.ReadAllBytes(version + ".original"));
        Assert.True((await service.RemoveAsync(fixture.Game)).Success);
        Assert.Equal(modsCopy, File.ReadAllBytes(version));
    }

    [Fact]
    public async Task Install_WhereTheModsLoaderIsNewerThanRhis_LeavesItAsItIs()
    {
        using var fixture = CreateGame("bundled-newer", 0x8664);
        var winmm = Path.Combine(fixture.Bin, "winmm.dll");
        var modsCopy = ModsLoader("9.0.0.0", "newer");
        File.WriteAllBytes(winmm, modsCopy);
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var entry = zip.CreateEntry("dinput8.dll").Open();
            entry.Write(ModsLoader("8.0.0.0", "rhi"));
        }
        using var http = new HttpClient(CreateReleaseHandler(ms.ToArray(), "8.0.0"));
        var records = new LinuxDeploymentRecordStore(Path.Combine(fixture.Root, "deployments.json"));
        var service = new UltimateAsiLoaderDeploymentService(http, records, new WineDllOverrideService(), Path.Combine(fixture.Root, "cache"));
        var registry = Registry(fixture);

        var install = await service.InstallAsync(fixture.Game, "winmm.dll");

        Assert.False(install.Success);
        Assert.Equal(UltimateAsiLoaderDeploymentService.BundledNewerPrefix + "9.0.0.0", install.Message);
        Assert.Equal(modsCopy, File.ReadAllBytes(winmm));
        Assert.False(File.Exists(winmm + ".original"));
        Assert.Equal(registry, Registry(fixture));
        Assert.Null(records.Find(fixture.Game, ManagedComponentKind.UltimateAsiLoader));
    }

    [Fact]
    public async Task Install_OverAnotherDll_StillChainsIt_AsBefore()
    {
        // Only Ultimate ASI Loader builds are taken over; any other DLL under the name keeps the Hooked chaining.
        using var fixture = CreateGame("bundled-other", 0x8664);
        var winmm = Path.Combine(fixture.Bin, "winmm.dll");
        var other = PeVersionReaderTests.BuildVersionedPe("1.0.0.0", "1.0.0.0", 8192, extraStrings: [("ProductName", "Special K")]);
        File.WriteAllBytes(winmm, other);
        using var http = new HttpClient(CreateReleaseHandler(CreateUalZip(0x8664, marker: 0x74), "9.7.4"));
        var records = new LinuxDeploymentRecordStore(Path.Combine(fixture.Root, "deployments.json"));
        var service = new UltimateAsiLoaderDeploymentService(http, records, new WineDllOverrideService(), Path.Combine(fixture.Root, "cache"));

        Assert.Null(service.FindBundledLoader(fixture.Game));
        Assert.True((await service.InstallAsync(fixture.Game, "winmm.dll")).Success);

        Assert.Equal(other, File.ReadAllBytes(Path.Combine(fixture.Bin, "winmmHooked.dll")));
        Assert.False(UltimateAsiLoaderDeploymentService.IsAdoptedFromMod(records.Find(fixture.Game, ManagedComponentKind.UltimateAsiLoader)));
    }

    [Fact]
    public async Task Cyberpunk_CetsVersionDll_IsNeverTakenOver_AndItsNamesAreRefused()
    {
        using var fixture = CreateGame("cyberpunk", 0x8664);
        fixture.Game.Name = "Cyberpunk 2077";
        // CET ships its own ASI Loader build as version.dll; RED4ext is winmm.dll.
        var cet = ModsLoader("6.0.0.0", "CET");
        File.WriteAllBytes(Path.Combine(fixture.Bin, "version.dll"), cet);
        using var http = new HttpClient(CreateReleaseHandler(CreateUalZip(0x8664, marker: 0x75), "9.7.4"));
        var records = new LinuxDeploymentRecordStore(Path.Combine(fixture.Root, "deployments.json"));
        var service = new UltimateAsiLoaderDeploymentService(http, records, new WineDllOverrideService(), Path.Combine(fixture.Root, "cache"));

        Assert.Null(service.FindBundledLoader(fixture.Game));
        Assert.Equal("winhttp.dll", UltimateAsiLoaderDeploymentService.RecommendedDefaultFor(fixture.Game));
        foreach (var name in new[] { "version.dll", "WINMM.DLL" })
        {
            var install = await service.InstallAsync(fixture.Game, name);
            Assert.False(install.Success);
            Assert.Equal(UltimateAsiLoaderDeploymentService.ReservedNamePrefix + name, install.Message);
        }
        Assert.Equal(cet, File.ReadAllBytes(Path.Combine(fixture.Bin, "version.dll")));
        Assert.Null(records.Find(fixture.Game, ManagedComponentKind.UltimateAsiLoader));
        // Another game takes the same names.
        Assert.Equal("version.dll", UltimateAsiLoaderDeploymentService.RecommendedDefaultFor(new DetectedGame { Name = "Elden Ring", ExecutablePath = fixture.Game.ExecutablePath }));
    }
}

/// <summary>#364: upstream's <c>ReservedDllNamesTests</c>, and Cyberpunk 2077's names kept free by the extras' installs.</summary>
public sealed partial class StandaloneDlssEnablerDeploymentServiceTests
{
    [Theory]
    [InlineData("version.dll", "Cyber Engine Tweaks")]
    [InlineData("WINMM.DLL", "RED4ext")]
    [InlineData(@"bin\x64\version.dll", "Cyber Engine Tweaks")]
    public void Cyberpunk_ReservesCetAndRed4ext(string name, string mod)
        => Assert.Equal(mod, ReservedDllNames.ReservedBy("Cyberpunk 2077", name));

    [Fact]
    public void ReservedNames_OnlyInCyberpunk_AndAllowedKeepsTheOrder()
    {
        Assert.False(ReservedDllNames.IsReserved("Cyberpunk 2077", "dxgi.dll"));
        Assert.False(ReservedDllNames.IsReserved("Elden Ring", "version.dll"));
        Assert.False(ReservedDllNames.IsReserved(null, "winmm.dll"));
        Assert.Equal(["dinput8.dll", "dbghelp.dll"], ReservedDllNames.Allowed("Cyberpunk 2077", ["version.dll", "dinput8.dll", "winmm.dll", "dbghelp.dll"]));
    }

    [Fact]
    public async Task Cyberpunk_DefaultVersionDll_IsInstalledUnderTheFirstFreeName_AndTheGameKeepsCetsFile()
    {
        using var fixture = CreateGame("cyberpunk", 0x8664, GraphicsApi.DirectX12);
        fixture.Game.Name = "Cyberpunk 2077";
        using var handler = DlssEnablerHandler.WithVersions(("4.10.0", CreateZip(("version.dll", CreatePe(0x8664, 256 * 1024, 0x4A)))));
        using var http = new HttpClient(handler);
        var records = new LinuxDeploymentRecordStore(Path.Combine(fixture.Root, "deployments.json"));
        var service = CreateService(fixture, http, records);

        var install = await service.InstallAsync(fixture.Game);

        Assert.True(install.Success, install.Message);
        Assert.EndsWith(ReservedDllNames.MovedOffPrefix + "dxgi.dll", install.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(fixture.Bin, "version.dll")));
        Assert.True(File.Exists(Path.Combine(fixture.Bin, "dxgi.dll")));
        Assert.Equal("dxgi.dll", records.Find(fixture.Game, ManagedComponentKind.DlssEnablerStandalone)!.Metadata["DLSSEnabler.ProxyName"]);
    }
}
