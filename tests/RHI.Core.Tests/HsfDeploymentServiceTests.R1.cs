using System.IO.Compression;
using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>w15/extras-fg fix round 1 (Sol r1 S1, S2, S8, S9): HSF test builds and Generic Depth.</summary>
public sealed partial class HsfDeploymentServiceTests
{
    private static void AddTopLevel(string zipPath, params (string Name, string Text)[] files)
    {
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Update);
        foreach (var (name, text) in files)
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(System.Text.Encoding.ASCII.GetBytes(text));
        }
    }

    // S1 (upstream HsfService.Beta.BetaPathFor): a dropped XeMFG build's top-level libxess_fg.dll and libxell.dll go beside
    // HSF.ini; a game's own copy is kept and comes back on removal.
    [Fact]
    public async Task ADroppedXeMfgBuild_PlacesItsTopLevelDlls_AndRemovalPutsTheGamesOwnBack()
    {
        var fx = Fixture("xemfg-drop", GraphicsApi.DirectX12);
        var dropped = DropZip(fx, "0.12.5-xemfg", "HSF-xemfg");
        AddTopLevel(dropped, ("libxess_fg.dll", "intel fg"), ("libxell.dll", "intel xell"));
        File.WriteAllText(Path.Combine(fx.Bin, "libxell.dll"), "the game's xell");

        var install = await fx.Service.InstallTestBuildAsync(fx.Game, dropped);

        Assert.True(install.Success, install.Message);
        Assert.Equal("intel fg", File.ReadAllText(Path.Combine(fx.Bin, "libxess_fg.dll")));
        Assert.Equal("intel xell", File.ReadAllText(Path.Combine(fx.Bin, "libxell.dll")));
        var record = fx.Records.Find(fx.Game, ManagedComponentKind.Hsf)!;
        Assert.Contains(record.Files, f => f.Path == Path.Combine(fx.Bin, "libxess_fg.dll"));

        var removed = await fx.Service.RemoveAsync(fx.Game);

        Assert.True(removed.Success, removed.Message);
        Assert.False(File.Exists(Path.Combine(fx.Bin, "libxess_fg.dll")));
        Assert.Equal("the game's xell", File.ReadAllText(Path.Combine(fx.Bin, "libxell.dll")));
        Assert.False(File.Exists(Path.Combine(fx.Bin, "libxell.dll" + HsfDeploymentService.GameCopySuffix)));
    }

    // S1: a release replacing the test build takes the build's DLLs out and puts the game's own back.
    [Fact]
    public async Task TheNextRelease_TakesTheTestBuildsDllsOut_AndPutsTheGamesOwnBack()
    {
        var fx = Fixture("xemfg-release", GraphicsApi.DirectX12);
        var dropped = DropZip(fx, "0.12.5-xemfg", "HSF-xemfg");
        AddTopLevel(dropped, ("libxess_fg.dll", "intel fg"), ("libxell.dll", "intel xell"));
        File.WriteAllText(Path.Combine(fx.Bin, "libxell.dll"), "the game's xell");
        Assert.True((await fx.Service.InstallTestBuildAsync(fx.Game, dropped)).Success);

        fx.Server.Publish("0.13", helperBytes: "helper 0.13");
        var update = await fx.Service.UpdateAsync(fx.Game);

        Assert.True(update.Success, update.Message);
        Assert.False(File.Exists(Path.Combine(fx.Bin, "libxess_fg.dll")));
        Assert.Equal("the game's xell", File.ReadAllText(Path.Combine(fx.Bin, "libxell.dll")));
        Assert.False(File.Exists(Path.Combine(fx.Bin, "libxell.dll" + HsfDeploymentService.GameCopySuffix)));
    }

    // S2: replacing an installed HSF (the update, or a dropped build) refuses a build without the OpenGL bridge in an
    // OpenGL game before anything changes, and its staging is cleaned up.
    [Fact]
    public async Task AnOpenGlGame_RefusesABuildWithoutTheBridge_OnUpdateAndOnADrop_AndNothingChanges()
    {
        var fx = Fixture("opengl-update", GraphicsApi.OpenGL);
        fx.Server.Publish("0.13", helperBytes: "helper 0.13", addonTail: " glImportMemoryWin32HandleEXT");
        var install = await fx.Service.InstallAsync(fx.Game);
        Assert.True(install.Success, install.Message);
        var addon = Path.Combine(fx.Bin, "hsf.addon64");
        var before = File.ReadAllText(addon);

        fx.Server.Publish("0.14", helperBytes: "helper 0.14"); // no bridge
        var update = await fx.Service.UpdateAsync(fx.Game);
        var dropped = DropZip(fx, "0.14-test", "HSF-no-gl");
        var drop = await fx.Service.InstallTestBuildAsync(fx.Game, dropped);

        Assert.Equal(HsfDeploymentService.OpenGlNeedsNewerMessage, update.Message);
        Assert.Equal(HsfDeploymentService.OpenGlNeedsNewerMessage, drop.Message);
        Assert.Equal(before, File.ReadAllText(addon));
        Assert.Equal("0.13", fx.Records.Find(fx.Game, ManagedComponentKind.Hsf)!.Version);
        Assert.Null(fx.Service.InstalledTestBuild(fx.Game));
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(_root, "opengl-update-cache"), "staged-*"));
    }

    // S8: the test-build label and the release it waits for are in the record write that commits the files: a record write
    // after the install never happens, so a crash there cannot lose "until the next release".
    [Fact]
    public async Task TheTestBuildMarker_IsInTheCommittingRecordWrite()
    {
        var fx = Fixture("marker", GraphicsApi.DirectX12);
        var dropped = DropZip(fx, "0.12.5-test", "HSF-marker");
        fx.Server.Publish("0.12", helperBytes: "helper 0.12");
        fx.Service.AfterTestBuildPlacedForTesting = () => fx.Records.SaveFaultForTesting = () => new IOException("no record write after the commit");

        var install = await fx.Service.InstallTestBuildAsync(fx.Game, dropped);

        fx.Records.SaveFaultForTesting = null;
        Assert.True(install.Success, install.Message);
        var record = fx.Records.Find(fx.Game, ManagedComponentKind.Hsf)!;
        Assert.Equal("HSF-marker", record.Metadata[HsfDeploymentService.MetaTestBuild]);
        Assert.Equal("0.12", record.Metadata["HSF.TestBuildBaseline"]);
        Assert.Equal("HSF-marker", record.Version); // a dropped build is named by its zip
    }

    // S9: Generic Depth through a ReShade.ini that is a symlink: the link's target is journaled and written, so a failed
    // install leaves the link a link and its target as it was.
    [Fact]
    public async Task GenericDepth_ThroughASymlinkedReShadeIni_RollsBackTheTarget_AndKeepsTheLink()
    {
        var fx = Fixture("gd-link", GraphicsApi.DirectX12);
        var ini = Path.Combine(fx.Bin, "ReShade.ini");
        var target = Path.Combine(fx.Bin, "configs", "ReShade.ini");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        const string text = "[ADDON]\nDisabledAddons=Generic Depth,Effect Runtime Sync\n[GENERAL]\nEffectSearchPaths=.\\reshade-shaders\\Shaders\\**\n";
        File.WriteAllText(target, text);
        File.Delete(ini);
        File.CreateSymbolicLink(ini, target);
        fx.Records.SaveFaultForTesting = () => new IOException("the record write fails");

        var install = await fx.Service.InstallAsync(fx.Game, launchpadOn: false);

        fx.Records.SaveFaultForTesting = null;
        Assert.False(install.Success, install.Message);
        Assert.NotNull(new FileInfo(ini).LinkTarget); // still a link
        Assert.Equal(text, File.ReadAllText(target)); // the target as it was

        // And a successful install edits the target through the link, the link staying a link.
        var second = await fx.Service.InstallAsync(fx.Game, launchpadOn: false);
        Assert.True(second.Success, second.Message);
        Assert.NotNull(new FileInfo(ini).LinkTarget);
        Assert.Contains("DisabledAddons=Effect Runtime Sync", File.ReadAllText(target));
        Assert.True((await fx.Service.RemoveAsync(fx.Game)).Success);
        Assert.NotNull(new FileInfo(ini).LinkTarget);
        Assert.Contains("DisabledAddons=Generic Depth,Effect Runtime Sync", File.ReadAllText(target));
    }

    // Code review R6 (upstream 2.9.6.10 HsfService.Monitor): while this game's HSF Monitor runs (one window, it can
    // outlive the game), removing HSF and dropping a test build stop with upstream's "close HSF Monitor" before anything
    // changes; an install or a release update carries on.
    [Fact]
    public async Task WhileHsfMonitorRuns_RemovalAndATestBuildAreRefused_BeforeAnyChange()
    {
        var fx = Fixture("monitor", GraphicsApi.DirectX12);
        Assert.True((await fx.Service.InstallAsync(fx.Game, launchpadOn: false)).Success);
        var monitor = Path.Combine(fx.Bin, "HSF_streamline", HsfDeploymentService.MonitorExe);
        string? asked = null;
        fx.Service.MonitorRunningForTesting = path => { asked = path; return true; };

        var removal = await fx.Service.RemoveAsync(fx.Game);
        var drop = await fx.Service.InstallTestBuildAsync(fx.Game, DropZip(fx, "0.13-test", "HSF-monitor"));

        Assert.Equal(HsfDeploymentService.MonitorOpenMessage, removal.Message);
        Assert.Equal(HsfDeploymentService.MonitorOpenMessage, drop.Message);
        Assert.Equal(monitor, asked);
        Assert.NotNull(fx.Records.Find(fx.Game, ManagedComponentKind.Hsf));
        Assert.True(File.Exists(Path.Combine(fx.Bin, "hsf.addon64")));
        Assert.Null(fx.Service.InstalledTestBuild(fx.Game));
        fx.Service.MonitorRunningForTesting = _ => false;
        Assert.True((await fx.Service.RemoveAsync(fx.Game)).Success);
    }

    // R6 / Sol r2 S13: a process runs this game's monitor when one of its arguments (NUL-separated, so boundaries are kept)
    // names that file: a Wine drive path resolved through the game's prefix (C: through drive_c, D: through its
    // dosdevices link, Z: as /), a Unix path, or a path relative to the process's working folder. Another game's monitor,
    // or one not in the prefix's drives, isn't it.
    [Fact]
    public void TheMonitorIsFound_ThroughTheGamesWinePrefix_InEveryForm()
    {
        var prefix = Directory.CreateDirectory(Path.Combine(_root, "monitor-pfx")).FullName;
        var dosdevices = Directory.CreateDirectory(Path.Combine(prefix, "dosdevices")).FullName;
        var game = Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "Games", "Foo", "HSF_streamline")).FullName;
        var monitor = Path.Combine(game, HsfDeploymentService.MonitorExe);
        File.WriteAllText(monitor, "monitor");
        var other = Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "Games", "Bar", "HSF_streamline")).FullName;
        File.WriteAllText(Path.Combine(other, HsfDeploymentService.MonitorExe), "monitor");
        var library = Directory.CreateDirectory(Path.Combine(_root, "monitor-library")).FullName;
        File.CreateSymbolicLink(Path.Combine(dosdevices, "c:"), "../drive_c");
        File.CreateSymbolicLink(Path.Combine(dosdevices, "d:"), Path.Combine(prefix, "drive_c", "Games"));

        bool Runs(string? cwd, params string[] args) => HsfDeploymentService.ArgumentsRun(args, monitor, prefix, cwd);

        Assert.True(Runs(null, "C:\\Games\\Foo\\HSF_streamline\\hsf-monitor.exe"));
        Assert.True(Runs(null, "c:\\games\\foo\\hsf_streamline\\HSF-MONITOR.EXE")); // Wine ignores case
        Assert.True(Runs(null, "D:\\Foo\\HSF_streamline\\hsf-monitor.exe"));
        Assert.True(Runs(null, "Z:" + monitor.Replace('/', '\\')));
        Assert.True(Runs(null, "/usr/bin/wine64-preloader", monitor, "--tray"));
        Assert.True(Runs(game, "hsf-monitor.exe"));
        Assert.False(Runs(null, "C:\\Games\\Bar\\HSF_streamline\\hsf-monitor.exe"));
        Assert.False(Runs(null, "E:\\Foo\\HSF_streamline\\hsf-monitor.exe")); // E: isn't mapped
        Assert.False(Runs(library, "hsf-monitor.exe"));
        Assert.False(Runs(null, "/usr/bin/vim", "notes.txt"));
    }
}
