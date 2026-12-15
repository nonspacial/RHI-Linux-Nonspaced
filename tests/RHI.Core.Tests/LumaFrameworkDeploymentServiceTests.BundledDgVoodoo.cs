using System.IO.Compression;
using System.Net;
using System.Text;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #358 (upstream 2.9.6.10 <c>354dc4a8</c>): a Luma mod that brings its own dgVoodoo2 (<c>dgVoodoo.conf</c> and the
/// DirectX 9 wrapper <c>D3D9.dll</c>, e.g. Tales from the Borderlands) installs that dgVoodoo2 when dropped on RHI, instead
/// of RHI skipping its <c>D3D9.dll</c> and <c>dgVoodoo.conf</c> as a ReShade or proxy file. It goes the way of RHI's own
/// DX9 Luma path: RHI's ReShade moves to dxgi.dll, the archive's wrapper and config go beside the game, and removing Luma
/// puts ReShade back at d3d9.dll. No dgVoodoo2 is downloaded.
/// </summary>
public sealed partial class LumaFrameworkDeploymentServiceTests
{
    private static readonly byte[] BundledWrapper = MakePePayload(0x8664, 160 * 1024);
    private const string BundledConf = "[General]\nOutputAPI = d3d11_fl11_0\n; the Luma author's dgVoodoo2 settings\n";

    private static byte[] MakeLumaZipWithDgVoodoo(bool withWrapper = true)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(zip, "Luma.addon64", Enumerable.Range(0, 96 * 1024).Select(i => (byte)(i * 13 + 7)).ToArray());
            WriteEntry(zip, "Shaders/Luma.fx", Encoding.UTF8.GetBytes("// luma shader\n" + new string('x', 2048)));
            if (withWrapper) WriteEntry(zip, "D3D9.dll", BundledWrapper);
            WriteEntry(zip, "dgVoodoo.conf", Encoding.UTF8.GetBytes(BundledConf));
            WriteEntry(zip, "dxgi.dll", Encoding.UTF8.GetBytes("bundled proxy must be skipped"));
        }
        return output.ToArray();
    }

    [Fact]
    public async Task DroppedLumaWithItsOwnDgVoodoo_OnADx9Game_InstallsItsWrapper_AndRemovalPutsReShadeBack()
    {
        var (service, records, game, _, _, _, _, _) = CreateDx9LumaFixture("bundled-dg");
        game.Name = "Tales from the Borderlands"; // not on the manifest's list of DX9 Luma games that need RHI's dgVoodoo2
        var bin = game.BinaryDirectory!;
        var reshadeBytes = File.ReadAllBytes(Path.Combine(bin, "d3d9.dll"));
        var package = Path.Combine(_root, "bundled-dg-Luma-Tales.zip");
        File.WriteAllBytes(package, MakeLumaZipWithDgVoodoo());

        var install = await service.InstallLocalPackageAsync(game, package);

        Assert.True(install.Success, install.Message);
        Assert.Equal(BundledWrapper, File.ReadAllBytes(Path.Combine(bin, "D3D9.dll")));
        Assert.Equal(BundledConf, File.ReadAllText(Path.Combine(bin, "dgVoodoo.conf")));
        Assert.Equal(reshadeBytes, File.ReadAllBytes(Path.Combine(bin, "dxgi.dll"))); // RHI's ReShade, moved
        Assert.Equal(Path.Combine(bin, "dxgi.dll"), Assert.Single(records.Find(game, ManagedComponentKind.ReShade)!.Files).Path);
        Assert.True(File.Exists(Path.Combine(bin, "Luma.addon64")));

        var remove = await service.RemoveAsync(game);

        Assert.True(remove.Success, remove.Message);
        Assert.Equal(reshadeBytes, File.ReadAllBytes(Path.Combine(bin, "d3d9.dll")));
        Assert.False(File.Exists(Path.Combine(bin, "dgVoodoo.conf")));
        Assert.False(File.Exists(Path.Combine(bin, "dxgi.dll")));
        Assert.Equal(Path.Combine(bin, "d3d9.dll"), Assert.Single(records.Find(game, ManagedComponentKind.ReShade)!.Files).Path);
    }

    // A dgVoodoo2 archive for a game RHI does not take for DirectX 9 (or one that brings only the DirectX 8 wrapper) is
    // refused before any change, with the reason: installing it without its wrapper, as before, left a Luma that does not work.
    [Theory]
    [InlineData(GraphicsApi.DirectX11, true)]
    [InlineData(GraphicsApi.DirectX9, false)]
    public async Task DroppedLumaWithItsOwnDgVoodoo_ItCannotUse_IsRefusedBeforeAnyChange(GraphicsApi api, bool withWrapper)
    {
        var (service, records, game, root, _, _, _, _) = CreateDx9LumaFixture($"bundled-dg-refused-{api}-{withWrapper}");
        game.Name = "Tales from the Borderlands";
        game.GraphicsApi = api;
        var package = Path.Combine(_root, $"bundled-dg-refused-{api}-{withWrapper}.zip");
        File.WriteAllBytes(package, MakeLumaZipWithDgVoodoo(withWrapper));
        var before = CancelAtWritePhase.Snapshot(root);

        var install = await service.InstallLocalPackageAsync(game, package);

        Assert.False(install.Success);
        Assert.Equal(LumaFrameworkDeploymentService.BundledDgVoodooNotDx9Message, install.Message);
        CancelAtWritePhase.AssertUnchanged(before, root);
        Assert.Null(records.Find(game, ManagedComponentKind.LumaFramework));
    }
}

/// <summary>
/// #358: upstream 2.9.5's Luma data-safety fixes that do not apply to RHI Linux, pinned: Luma never replaces another mod's
/// file (upstream: "installing a Luma mod replacing OptiScaler, DXVK, Special K or ENB without a warning or backup"), and
/// removing it never takes the user's shaders or ReShade.ini ("uninstalling or turning off Luma deleting your own shaders,
/// or reshade.ini while ReShade was still installed"). Luma's proxy, ReShade and DLSS files are skipped, a package file
/// over a file RHI did not place refuses the install, and removal deletes only the files on Luma's record.
/// </summary>
public sealed partial class LumaFrameworkDeploymentServiceTests
{
    [Theory]
    [InlineData("dxgi.dll")]     // OptiScaler, Special K, DXVK's dxgi
    [InlineData("d3d11.dll")]    // DXVK, ENB
    [InlineData("d3d9.dll")]     // ENB, DXVK's d3d9
    public async Task Install_LeavesAnotherModsProxyUntouched_AndRemoval_KeepsTheUsersShadersAndReShadeIni(string proxy)
    {
        var game = CreateGame();
        var records = NewRecords($"other-mod-{proxy}.json");
        SeedManagedReShade(records, game);
        var bin = game.BinaryDirectory!;
        var other = Path.Combine(bin, proxy);
        File.WriteAllBytes(other, [0x4D, 0x5A, 4, 2]);
        var ini = Path.Combine(bin, "ReShade.ini");
        File.WriteAllText(ini, "[ADDON]\nAddonPath=.\\addons\n");
        var ownShader = Path.Combine(bin, "reshade-shaders", "Shaders", "MyOwn.fx");
        Directory.CreateDirectory(Path.GetDirectoryName(ownShader)!);
        File.WriteAllText(ownShader, "user shader");
        var zip = MakeLumaZip(proxy == "dxgi.dll" ? [] : [proxy]); // MakeLumaZip already ships a dxgi.dll
        using var http = BuildHttp(zip, Sha256(zip));
        var service = new LumaFrameworkDeploymentService(http, records, Path.Combine(_root, $"cache-other-mod-{proxy}"));

        var install = await service.InstallAsync(game);

        Assert.True(install.Success, install.Message);
        Assert.Equal([0x4D, 0x5A, 4, 2], File.ReadAllBytes(other));
        Assert.DoesNotContain(Directory.EnumerateFiles(bin), file => Path.GetFileName(file).StartsWith(proxy + ".", StringComparison.OrdinalIgnoreCase)); // no backup made
        Assert.DoesNotContain(records.Find(game, ManagedComponentKind.LumaFramework)!.Files, file => Path.GetFileName(file.Path).Equals(proxy, StringComparison.OrdinalIgnoreCase));
        File.AppendAllText(ini, "\n[OVERLAY]\nTutorialProgress=4\n");

        var remove = await service.RemoveAsync(game);

        Assert.True(remove.Success, remove.Message);
        Assert.Equal("user shader", File.ReadAllText(ownShader));
        Assert.Contains("TutorialProgress=4", File.ReadAllText(ini), StringComparison.Ordinal);
        Assert.Equal([0x4D, 0x5A, 4, 2], File.ReadAllBytes(other));
    }
}
