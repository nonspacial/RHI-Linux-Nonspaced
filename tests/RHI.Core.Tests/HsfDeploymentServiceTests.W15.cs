using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #361 (upstream 2.9.5–2.9.6.10): HSF test builds dropped as a zip (installed like a release, kept until the next release),
/// the engine and the keys in HSF.ini (Settings' keys into a new HSF.ini, the Overlay corner key), Generic Depth kept on
/// while HSF is there, HSF_safe_try.ini removed with it, HSF 0.12 unlocking the cards itself, OpenGL needing the next HSF.
/// </summary>
public sealed partial class HsfDeploymentServiceTests
{
    private string DropZip(Fx fx, string version, string name)
    {
        fx.Server.Publish(version, helperBytes: "helper " + version);
        var dropped = Path.Combine(_root, name + ".zip");
        File.WriteAllBytes(dropped, fx.Server.Zip);
        return dropped;
    }

    [Fact]
    public async Task ADroppedTestBuild_InstallsLikeARelease_AndStaysUntilTheNextRelease_KeepingTheSettings()
    {
        var fx = Fixture("test-build", GraphicsApi.DirectX12);
        var dropped = DropZip(fx, "0.12.5-test", "HSF-xemfg-test");
        fx.Server.Publish("0.12", helperBytes: "helper 0.12"); // the release out now

        var install = await fx.Service.InstallTestBuildAsync(fx.Game, dropped);

        Assert.True(install.Success, install.Message);
        Assert.Equal(HsfDeploymentService.TestBuildInstalledPrefix + "HSF-xemfg-test", install.Message);
        Assert.Equal("HSF-xemfg-test", fx.Service.InstalledTestBuild(fx.Game));
        Assert.Equal("hsf.addon64 0.12.5-test", File.ReadAllText(Path.Combine(fx.Bin, "hsf.addon64")));
        File.AppendAllText(Path.Combine(fx.Bin, "HSF.ini"), "Multiplier=4\r\n"); // the player's setting

        // The release out when it was dropped is never put back over it.
        var held = await fx.Service.CheckUpdateAsync(fx.Game);
        Assert.False(held.UpdateAvailable);
        Assert.Equal(HsfDeploymentService.TestBuildStaysPrefix + "HSF-xemfg-test", held.Message);

        // The next release replaces it, with the settings carried over, and it is a release again.
        fx.Server.Publish("0.13", helperBytes: "helper 0.13");
        Assert.True((await fx.Service.CheckUpdateAsync(fx.Game)).UpdateAvailable);
        var update = await fx.Service.UpdateAsync(fx.Game);
        Assert.True(update.Success, update.Message);
        Assert.Equal("hsf.addon64 0.13", File.ReadAllText(Path.Combine(fx.Bin, "hsf.addon64")));
        Assert.Contains("Multiplier=4", File.ReadAllText(Path.Combine(fx.Bin, "HSF.ini")));
        Assert.Null(fx.Service.InstalledTestBuild(fx.Game));
    }

    [Fact]
    public async Task ADroppedZipThatIsNotHsf_ChangesNothing()
    {
        var fx = Fixture("not-hsf", GraphicsApi.DirectX12);
        var zip = Path.Combine(_root, "other.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            archive.CreateEntry("readme.txt");

        var result = await fx.Service.InstallTestBuildAsync(fx.Game, zip);

        Assert.Equal(HsfDeploymentService.NotAnHsfBuildMessage, result.Message);
        Assert.Null(fx.Records.Find(fx.Game, ManagedComponentKind.Hsf));
        Assert.False(File.Exists(Path.Combine(fx.Bin, "hsf.addon64")));
    }

    [Fact]
    public async Task EngineAndKeys_AreWrittenIntoHsfIni_OnHsfsRecord_AndAKeyInUseElsewhereIsCleared()
    {
        var fx = Fixture("keys", GraphicsApi.DirectX12);
        fx.Service.GlobalKeys = new Dictionary<string, int> { ["OsdCornerKey"] = 0x75, ["FrameGenKey"] = 0 }; // F6; none stays HSF's default
        Assert.True((await fx.Service.InstallAsync(fx.Game)).Success);
        var ini = Path.Combine(fx.Bin, "HSF.ini");
        var corner = HsfDeploymentService.Keybinds.Single(k => k.IniKey == "OsdCornerKey");
        Assert.Equal(0x75, fx.Service.ReadKeybind(fx.Game, corner)); // Settings' key in the new HSF.ini
        Assert.Equal(0x76, fx.Service.ReadKeybind(fx.Game, HsfDeploymentService.Keybinds.Single(k => k.IniKey == "MfgKey"))); // HSF's F7

        // F7 for frame gen on/off: the multiplier (F7 by default) is set to none, as HSF's own menu does.
        var keys = await fx.Service.SetKeybindsAsync(fx.Game, new Dictionary<string, int> { ["FrameGenKey"] = 0x76 });
        Assert.True(keys.Success, keys.Message);
        var lines = IniLines.Read(ini);
        Assert.Equal(("118", "0"), (IniLines.Get(lines, "HSF", "FrameGenKey"), IniLines.Get(lines, "HSF", "MfgKey")));

        Assert.Equal(HsfDeploymentService.EngineDlssg, fx.Service.ReadFgEngine(fx.Game));
        Assert.True((await fx.Service.SetFgEngineAsync(fx.Game, "XeMFG")).Success);
        Assert.Equal(HsfDeploymentService.EngineXeMfg, fx.Service.ReadFgEngine(fx.Game));
        Assert.Equal("xemfg", IniLines.Get(IniLines.Read(ini), "HSF", "FgEngine"));
        Assert.False(fx.Service.SupportsXeMfg(fx.Game)); // the stand-in add-on has no XeMFG code
    }

    [Fact]
    public async Task GenericDepth_IsOnWhileHsfIsThere_AndOffAgainAfter_AndSafeTryIniGoesWithHsf()
    {
        var fx = Fixture("generic-depth", GraphicsApi.DirectX12);
        var reshadeIni = Path.Combine(fx.Bin, "ReShade.ini");
        File.WriteAllText(reshadeIni, "[ADDON]\nDisabledAddons=Generic Depth,Effect Runtime Sync\n\n" + File.ReadAllText(reshadeIni));
        Assert.True((await fx.Service.InstallAsync(fx.Game)).Success);
        Assert.Equal("Effect Runtime Sync", IniLines.Get(IniLines.Read(reshadeIni), "ADDON", "DisabledAddons"));

        File.WriteAllText(Path.Combine(fx.Bin, "HSF_safe_try.ini"), "[Safe]\nTry=1\n"); // HSF writes it in safe mode
        var removed = await fx.Service.RemoveAsync(fx.Game);

        Assert.True(removed.Success, removed.Message);
        Assert.Equal("Generic Depth,Effect Runtime Sync", IniLines.Get(IniLines.Read(reshadeIni), "ADDON", "DisabledAddons"));
        Assert.False(File.Exists(Path.Combine(fx.Bin, "HSF_safe_try.ini")));
    }

    [Fact]
    public async Task OpenGl_NeedsAnHsfWithTheOpenGlBridge_AndHsf012UnlocksTheCardsItself()
    {
        var fx = Fixture("opengl", GraphicsApi.OpenGL);
        var refused = await fx.Service.InstallAsync(fx.Game);
        Assert.Equal(HsfDeploymentService.OpenGlNeedsNewerMessage, refused.Message);
        Assert.Null(fx.Records.Find(fx.Game, ManagedComponentKind.Hsf));
        Assert.False(File.Exists(Path.Combine(fx.Bin, "hsf.addon64")));

        Assert.True(HsfDeploymentService.UnlocksItself("0.12"));
        Assert.True(HsfDeploymentService.UnlocksItself("v0.12.1"));
        Assert.False(HsfDeploymentService.UnlocksItself("0.10.2"));
        Assert.False(HsfDeploymentService.UnlocksItself(null));
    }
}
