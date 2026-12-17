using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// w15/experimental (#367): URTI and CRCGI v3 (upstream 2.9.6 / 2.9.6.9). The zips' entry names are pinned from the real
/// releases (URTI v108's URTI.zip, CRCGI's v3 package, downloaded 2026-12-16); the payloads are synthetic files in that layout.
/// </summary>
public sealed class ExperimentalDeploymentTests
{
    private static string[] Entries(string fixture)
        => File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture)).Where(l => l.Length > 0).ToArray();

    [Fact]
    public void UrtiReleases_SkipV109sUnrealOnlyPackage_ForTheNewestWithUrtiZip()
    {
        // The real list on 2026-12-16: v109 holds only URTI-Unreal.zip; upstream 2.9.6.10 reads releases/latest for URTI.zip.
        var json = JsonSerializer.Serialize(new object[]
        {
            new { tag_name = "v109", draft = false, prerelease = false, assets = new[] { new { name = "URTI-Unreal.zip", browser_download_url = "https://github.com/Skynizz/URTI/releases/download/v109/URTI-Unreal.zip", digest = "sha256:" + new string('9', 64) } } },
            new { tag_name = "v108", draft = false, prerelease = false, assets = new[] { new { name = "URTI.zip", browser_download_url = "https://github.com/Skynizz/URTI/releases/download/v108/URTI.zip", digest = "sha256:32FFAED7275BE7CCBE942E4E03051693CCDA0DB5AF7957178090884E0C3279B5" } } },
        });
        var service = new UrtiDeploymentService(new HttpClient(), new LinuxDeploymentRecordStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json")));

        var newest = service.ParseNewest(json);

        Assert.NotNull(newest);
        Assert.Equal("108", newest.Version);
        Assert.Equal("URTI.zip", newest.AssetName);
        Assert.Equal("32ffaed7275be7ccbe942e4e03051693ccda0db5af7957178090884e0c3279b5", newest.Sha256);
    }

    [Fact]
    public async Task Urti_InstallPlacesAddonIniAndEffects_SwitchesOnItsTechniqueAndGenericDepth_RemovePutsTheGameBack()
    {
        using var f = new Fixture(ManagedComponentKind.Urti);
        var iniBefore = File.ReadAllText(f.IniPath);

        var install = await f.Urti.InstallAsync(f.Game);

        Assert.True(install.Success, install.Message);
        Assert.StartsWith("URTI" + ExperimentalAddonDeploymentService.InstalledTail + "108.", install.Message);
        foreach (var path in new[] { "urti.addon64", "urti.ini", "reshade-shaders/RHI/URTI/Shaders/urti.fx", "reshade-shaders/RHI/URTI/Shaders/urti_depth.fx",
                     "reshade-shaders/RHI/URTI/Shaders/ReShade.fxh", "reshade-shaders/RHI/URTI/Shaders/ReShadeUI.fxh" })
            Assert.True(File.Exists(Path.Combine(f.Bin, path)), path);
        Assert.Equal("URTI@urti.fx", RHI.Platform.Linux.Deployment.ReShadePresetText.GetKey(File.ReadAllText(f.PresetPath), "", "Techniques"));
        var ini = File.ReadAllText(f.IniPath);
        Assert.Contains(@".\reshade-shaders\RHI\URTI\Shaders\**", ini);
        Assert.Contains("DisabledAddons=Effect Runtime Sync", ini); // Generic Depth on
        Assert.NotNull(f.Records.Find(f.Game, ManagedComponentKind.Urti));

        // URTI writes its own log beside the add-on: removal takes it too (upstream).
        File.WriteAllText(Path.Combine(f.Bin, UrtiDeploymentService.LogName), "log");
        var remove = await f.Urti.RemoveAsync(f.Game);

        Assert.True(remove.Success, remove.Message);
        Assert.Equal(["Game.exe", "ReShade.ini", "dxgi.dll"], Directory.GetFiles(f.Bin).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.False(Directory.Exists(Path.Combine(f.Bin, "reshade-shaders")));
        Assert.Equal(iniBefore.ReplaceLineEndings(), File.ReadAllText(f.IniPath).ReplaceLineEndings());
        Assert.Null(f.Records.Find(f.Game, ManagedComponentKind.Urti));
    }

    [Fact]
    public async Task Urti_ThePlayersOwnUrtiIni_IsKept_AndNeverTakenByTheRemoval()
    {
        using var f = new Fixture(ManagedComponentKind.Urti);
        File.WriteAllText(Path.Combine(f.Bin, "urti.ini"), "live=0\n");

        Assert.True((await f.Urti.InstallAsync(f.Game)).Success);
        Assert.Equal("live=0\n", File.ReadAllText(Path.Combine(f.Bin, "urti.ini")));
        Assert.True((await f.Urti.RemoveAsync(f.Game)).Success);
        Assert.Equal("live=0\n", File.ReadAllText(Path.Combine(f.Bin, "urti.ini")));
    }

    [Fact]
    public async Task Urti_RemovalRefuses_BeforeAnyWrite_WhenItsAddonChanged()
    {
        using var f = new Fixture(ManagedComponentKind.Urti);
        Assert.True((await f.Urti.InstallAsync(f.Game)).Success);
        var addon = Path.Combine(f.Bin, "urti.addon64");
        File.WriteAllBytes(addon, Fixture.Pe(4096, tag: "someone else's"));
        var preset = File.ReadAllText(f.PresetPath);
        var ini = File.ReadAllText(f.IniPath);

        var remove = await f.Urti.RemoveAsync(f.Game);

        Assert.False(remove.Success);
        Assert.StartsWith("URTI" + ExperimentalAddonDeploymentService.ModifiedTail, remove.Message);
        Assert.Equal(preset, File.ReadAllText(f.PresetPath)); // nothing written before the refusal
        Assert.Equal(ini, File.ReadAllText(f.IniPath));
        Assert.NotNull(f.Records.Find(f.Game, ManagedComponentKind.Urti));
    }

    [Theory]
    [InlineData(GraphicsApi.DirectX11, false, "works in DirectX 12 games only")]
    [InlineData(GraphicsApi.DirectX12, true, "64-bit")]
    [InlineData(GraphicsApi.DirectX12, false, null)]
    public void Urti_IsOffered_InSixtyFourBitDirectX12GamesOnly(GraphicsApi api, bool x86, string? refusal)
    {
        using var f = new Fixture(ManagedComponentKind.Urti, api, x86);
        var reason = f.Urti.IneligibleReason(f.Game);
        if (refusal is null) Assert.Null(reason);
        else Assert.Contains(refusal, reason);
    }

    [Fact]
    public void Urti_AnAntiCheatGame_IsRefused()
    {
        using var f = new Fixture(ManagedComponentKind.Urti);
        f.Game.OnAntiCheatList = true;
        Assert.Equal("URTI" + ExperimentalAddonDeploymentService.AntiCheatTail, f.Urti.IneligibleReason(f.Game));
    }

    [Fact]
    public async Task Urti_SettingsWrite_UrtiIni_AndTheProfileComesBack()
    {
        using var f = new Fixture(ManagedComponentKind.Urti);
        Assert.True((await f.Urti.InstallAsync(f.Game)).Success);

        Assert.True((await f.Urti.SetSettingAsync(f.Game, "shadow_rays", "4")).Success);
        Assert.Equal("4", f.Urti.GetSetting(f.Game, "shadow_rays"));
        Assert.True((await f.Urti.SetSettingAsync(f.Game, "ui_zone", null)).Success);
        Assert.Null(f.Urti.GetSetting(f.Game, "ui_zone"));

        var profile = f.Urti.CachedProfile(f.Game)!;
        Assert.Equal("2", UrtiDeploymentService.ProfileValue(profile, "shadow_rays"));
        // RHI's copy changed only through the ⚙: removal still takes it (its hash follows each write).
        Assert.True((await f.Urti.RemoveAsync(f.Game)).Success);
        Assert.False(File.Exists(Path.Combine(f.Bin, "urti.ini")));
    }

    [Theory]
    [InlineData("0.012,0.69,0.16,0.97", "0.012,0.69,0.16,0.97")]
    [InlineData(" ", "")]
    [InlineData("0.5,0.5,0.4,0.9", null)]
    [InlineData("0,0,1", null)]
    [InlineData("0,0,1.5,1", null)]
    public void Urti_UiZone_IsFourFractions_LeftTopBelowRightBottom(string text, string? expected)
        => Assert.Equal(expected, UrtiDeploymentService.NormalizeZone(text));

    [Fact]
    public void UrtiIni_SetValue_ReplacesTheFirstLine_DropsDuplicates_KeepsTheRest()
    {
        const string text = "live=1\r\njitter=0\r\nlive=0\r\n";
        Assert.Equal("live=0\r\njitter=0\r\n", UrtiDeploymentService.SetValue(text, "live", "0"));
        Assert.Equal("jitter=0\r\n", UrtiDeploymentService.SetValue(text, "live", null));
        Assert.Equal("live=1\r\njitter=0\r\nlive=0\r\nsun_measure=1\r\n", UrtiDeploymentService.SetValue(text, "sun_measure", "1"));
        Assert.Equal("1", UrtiDeploymentService.GetValue(text, "live"));
    }

    [Theory]
    [InlineData(GraphicsApi.DirectX11, false, CrcgiChoice.Auto, CrcgiBuild.Compute)]
    [InlineData(GraphicsApi.DirectX12, false, CrcgiChoice.Auto, CrcgiBuild.Compute)]
    [InlineData(GraphicsApi.Vulkan, false, CrcgiChoice.Auto, CrcgiBuild.Compute)]
    [InlineData(GraphicsApi.DirectX9, false, CrcgiChoice.Auto, CrcgiBuild.Pixel)]
    [InlineData(GraphicsApi.OpenGL, false, CrcgiChoice.Auto, CrcgiBuild.Pixel)]
    [InlineData(GraphicsApi.DirectX11, true, CrcgiChoice.Auto, CrcgiBuild.Pixel)]
    [InlineData(GraphicsApi.DirectX11, true, CrcgiChoice.Compute, CrcgiBuild.Pixel)] // the compute build is 64-bit only
    [InlineData(GraphicsApi.DirectX12, false, CrcgiChoice.Pixel, CrcgiBuild.Pixel)]
    [InlineData(GraphicsApi.DirectX9, false, CrcgiChoice.Compute, CrcgiBuild.Compute)]
    public void Crcgi_ResolveBuild_AsUpstream(GraphicsApi api, bool x86, CrcgiChoice choice, CrcgiBuild build)
    {
        using var f = new Fixture(ManagedComponentKind.Crcgi, api, x86);
        Assert.Equal(build, f.Crcgi.ResolveBuild(f.Game, choice));
    }

    [Fact]
    public async Task Crcgi_Compute_InstallsTheAddonAndItsKernels_PixelInstallsOneEffect_BuildSwitchKeepsTheChoice()
    {
        using var f = new Fixture(ManagedComponentKind.Crcgi, GraphicsApi.DirectX12);

        var install = await f.Crcgi.InstallAsync(f.Game);

        Assert.True(install.Success, install.Message);
        Assert.True(File.Exists(Path.Combine(f.Bin, "CRCGI_v3_Compute.addon64")));
        foreach (var name in new[] { "CRCGI_v3.fx", "CRCGI_v3.hlsl", "CRCGI_v3.compute.ini" })
            Assert.True(File.Exists(Path.Combine(f.Bin, "reshade-shaders/RHI/CRCGI/Shaders", name)), name);
        Assert.Equal(CrcgiBuild.Compute, f.Crcgi.BuildOf(f.Game));
        Assert.Equal("CRCGI_v3@CRCGI_v3.fx", RHI.Platform.Linux.Deployment.ReShadePresetText.GetKey(File.ReadAllText(f.PresetPath), "", "Techniques"));

        var pixel = await f.Crcgi.SetBuildAsync(f.Game, CrcgiChoice.Pixel);

        Assert.True(pixel.Success, pixel.Message);
        Assert.False(File.Exists(Path.Combine(f.Bin, "CRCGI_v3_Compute.addon64")));
        Assert.Equal(["CRCGI_v3.fx"], Directory.GetFiles(Path.Combine(f.Bin, "reshade-shaders/RHI/CRCGI/Shaders")).Select(Path.GetFileName));
        Assert.Contains("pixel build", File.ReadAllText(Path.Combine(f.Bin, "reshade-shaders/RHI/CRCGI/Shaders/CRCGI_v3.fx")));
        Assert.Equal(CrcgiBuild.Pixel, f.Crcgi.BuildOf(f.Game));
        Assert.Equal(CrcgiChoice.Pixel, f.Crcgi.ChoiceOf(f.Game));
    }

    [Fact]
    public async Task Crcgi_EffectResolution_IsWrittenAsAPreprocessorDefinition_InItsSection()
    {
        using var f = new Fixture(ManagedComponentKind.Crcgi, GraphicsApi.DirectX11);
        Assert.True((await f.Crcgi.InstallAsync(f.Game)).Success);

        var write = await f.Crcgi.EditPresetAsync(f.Game, text => CrcgiDeploymentService.SetDefine(text, "CRCGI_v3.fx", "CRCGI_RESOLUTION_DIVISOR", "2"));

        Assert.True(write.Success, write.Message);
        var preset = File.ReadAllText(f.PresetPath);
        Assert.Equal("2", CrcgiDeploymentService.GetDefine(preset, "CRCGI_v3.fx", "CRCGI_RESOLUTION_DIVISOR"));
        Assert.Equal("CRCGI_v3@CRCGI_v3.fx", RHI.Platform.Linux.Deployment.ReShadePresetText.GetKey(preset, "", "Techniques"));
    }

    [Fact]
    public void Crcgi_Defines_KeepTheOthersInTheirOrder()
    {
        var text = "[CRCGI_v3.fx]\nPreprocessorDefinitions=A=1,CRCGI_CASCADES=5,B=2\n";
        Assert.Equal("A=1,CRCGI_CASCADES=6,B=2", RHI.Platform.Linux.Deployment.ReShadePresetText.GetKey(
            CrcgiDeploymentService.SetDefine(text, "CRCGI_v3.fx", "CRCGI_CASCADES", "6"), "CRCGI_v3.fx", "PreprocessorDefinitions"));
        Assert.Equal("A=1,B=2", RHI.Platform.Linux.Deployment.ReShadePresetText.GetKey(
            CrcgiDeploymentService.SetDefine(text, "CRCGI_v3.fx", "CRCGI_CASCADES", null), "CRCGI_v3.fx", "PreprocessorDefinitions"));
        Assert.Equal("5", CrcgiDeploymentService.GetDefine(text, "CRCGI_v3.fx", "CRCGI_CASCADES"));
    }

    [Fact]
    public async Task GenericDepth_StaysOn_WhileAnotherExperimentalAddonStillReadsDepth()
    {
        using var f = new Fixture(ManagedComponentKind.Urti, GraphicsApi.DirectX12);
        Assert.True((await f.Urti.InstallAsync(f.Game)).Success);
        Assert.True((await f.Crcgi.InstallAsync(f.Game)).Success);

        Assert.True((await f.Urti.RemoveAsync(f.Game)).Success);
        Assert.Contains("DisabledAddons=Effect Runtime Sync", File.ReadAllText(f.IniPath)); // CRCGI still needs it
        Assert.True((await f.Crcgi.RemoveAsync(f.Game)).Success);
        Assert.Contains("DisabledAddons=Generic Depth,Effect Runtime Sync", File.ReadAllText(f.IniPath));
    }

    [Fact]
    public async Task Update_TakesTheNewerRelease_AndNeverGoesBackToAnOlderOne()
    {
        using var f = new Fixture(ManagedComponentKind.Urti);
        Assert.True((await f.Urti.InstallAsync(f.Game)).Success);
        Assert.False((await f.Urti.CheckUpdateAsync(f.Game)).UpdateAvailable);

        f.PublishUrti("110");
        var check = await f.Urti.CheckUpdateAsync(f.Game);
        Assert.True(check.UpdateAvailable, check.Message);
        var update = await f.Urti.UpdateAsync(f.Game);
        Assert.True(update.Success, update.Message);
        Assert.Contains("110", File.ReadAllText(Path.Combine(f.Bin, "reshade-shaders/RHI/URTI/Shaders/urti.fx")));
        Assert.Equal("110", f.Records.Find(f.Game, ManagedComponentKind.Urti)!.Version);

        f.PublishUrti("107"); // the author pulled 110 and 108: GitHub's newest goes back
        Assert.False((await f.Urti.CheckUpdateAsync(f.Game)).UpdateAvailable);
        Assert.True((await f.Urti.UpdateAsync(f.Game)).Success);
        Assert.Equal("110", f.Records.Find(f.Game, ManagedComponentKind.Urti)!.Version);
    }

    /// <summary>w15/gh-prs fix round 1 C5 (GitHub #6): ReShade loaded as an .asi is a ReShade host too (the one shared check).</summary>
    [Fact]
    public async Task Install_TakesReShadeLoadedAsAnAsi()
    {
        using var f = new Fixture(ManagedComponentKind.Urti);
        File.Move(Path.Combine(f.Bin, "dxgi.dll"), Path.Combine(f.Bin, "ReShade64.asi"));

        var result = await f.Urti.InstallAsync(f.Game);

        Assert.NotEqual("URTI" + ExperimentalAddonDeploymentService.NeedsReShadeTail, result.Message);
        Assert.True(result.Success, result.Message);
    }

    [Fact]
    public async Task Install_RefusesWhileTheGameRuns_AndWithoutReShade()
    {
        using var f = new Fixture(ManagedComponentKind.Urti);
        f.Running.Value = true;
        Assert.Equal("URTI" + ExperimentalAddonDeploymentService.RunningTail, (await f.Urti.InstallAsync(f.Game)).Message);
        f.Running.Value = false;
        File.Delete(Path.Combine(f.Bin, "dxgi.dll"));
        Assert.Equal("URTI" + ExperimentalAddonDeploymentService.NeedsReShadeTail, (await f.Urti.InstallAsync(f.Game)).Message);
        Assert.Empty(f.Requests); // refused before any download
    }

    // ── round 1 (Sol S1–S5, review C3, C5) ────────────────────────────────────────────────────────────────────────

    private static readonly ManagedComponentKind[] DepthUsers = [ManagedComponentKind.Hsf, ManagedComponentKind.Urti, ManagedComponentKind.Crcgi];

    public static TheoryData<bool, int[], bool> GenericDepthOrders()
    {
        var data = new TheoryData<bool, int[], bool>();
        int[][] orders = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];
        foreach (var userHadItOn in new[] { false, true })
            foreach (var order in orders)
                foreach (var reverseRemoval in new[] { false, true })
                    data.Add(userHadItOn, order, reverseRemoval);
        return data;
    }

    private static Task<RHI.Core.Models.ComponentOperationResult> Install(Fixture f, ManagedComponentKind kind) => kind switch
    {
        ManagedComponentKind.Hsf => f.Hsf.InstallAsync(f.Game),
        ManagedComponentKind.Urti => f.Urti.InstallAsync(f.Game),
        _ => f.Crcgi.InstallAsync(f.Game),
    };

    private static Task<RHI.Core.Models.ComponentOperationResult> Remove(Fixture f, ManagedComponentKind kind) => kind switch
    {
        ManagedComponentKind.Hsf => f.Hsf.RemoveAsync(f.Game),
        ManagedComponentKind.Urti => f.Urti.RemoveAsync(f.Game),
        _ => f.Crcgi.RemoveAsync(f.Game),
    };

    /// <summary>
    /// S1: "RHI turned Generic Depth on" is one fact of the game, whoever comes first: every order of HSF, URTI and CRCGI in
    /// and out ends where it started: off again when RHI turned it on, on when the player had it on.
    /// </summary>
    [Theory]
    [MemberData(nameof(GenericDepthOrders))]
    public async Task GenericDepth_EveryOrderOfHsfUrtiAndCrcgi_EndsWhereItStarted(bool userHadItOn, int[] order, bool reverseRemoval)
    {
        using var f = new Fixture(ManagedComponentKind.Urti);
        var start = userHadItOn ? "Effect Runtime Sync" : "Generic Depth,Effect Runtime Sync";
        File.WriteAllText(f.IniPath, File.ReadAllText(f.IniPath).Replace("DisabledAddons=Generic Depth,Effect Runtime Sync", "DisabledAddons=" + start));
        var kinds = order.Select(i => DepthUsers[i]).ToArray();

        foreach (var kind in kinds)
        {
            var installed = await Install(f, kind);
            Assert.True(installed.Success, kind + ": " + installed.Message);
            Assert.Equal("Effect Runtime Sync", IniLines.Get(IniLines.Read(f.IniPath), "ADDON", "DisabledAddons")); // on while any is there
        }
        foreach (var kind in reverseRemoval ? kinds.Reverse() : kinds)
        {
            var removed = await Remove(f, kind);
            Assert.True(removed.Success, kind + ": " + removed.Message);
        }

        Assert.Equal(start, IniLines.Get(IniLines.Read(f.IniPath), "ADDON", "DisabledAddons"));
    }

    /// <summary>S2: a build change keeps the preset CRCGI created and the values its ⚙ wrote.</summary>
    [Fact]
    public async Task Crcgi_ABuildChange_KeepsThePresetAndItsSettings()
    {
        using var f = new Fixture(ManagedComponentKind.Crcgi, GraphicsApi.DirectX12);
        Assert.True((await f.Crcgi.InstallAsync(f.Game)).Success);
        Assert.True((await f.Crcgi.EditPresetAsync(f.Game, t => ReShadePresetText.SetKey(t, "CRCGI_v3.fx", "Intensity", "1.500000"))).Success);

        var pixel = await f.Crcgi.SetBuildAsync(f.Game, CrcgiChoice.Pixel);

        Assert.True(pixel.Success, pixel.Message);
        Assert.Equal(CrcgiBuild.Pixel, f.Crcgi.BuildOf(f.Game));
        var preset = File.ReadAllText(f.PresetPath);
        Assert.Equal("1.500000", ReShadePresetText.GetKey(preset, "CRCGI_v3.fx", "Intensity"));
        Assert.Contains("CRCGI_v3@CRCGI_v3.fx", ReShadePresetText.GetKey(preset, "", "Techniques"));
    }

    /// <summary>S4: a build change whose new download fails leaves the installed build installed and recorded.</summary>
    [Fact]
    public async Task Crcgi_ABuildChangeWhoseDownloadFails_KeepsTheOldBuild()
    {
        using var f = new Fixture(ManagedComponentKind.Crcgi, GraphicsApi.DirectX12);
        Assert.True((await f.Crcgi.InstallAsync(f.Game)).Success);
        f.PublishCrcgi("4", badDigest: true);

        var pixel = await f.Crcgi.SetBuildAsync(f.Game, CrcgiChoice.Pixel);

        Assert.False(pixel.Success);
        Assert.True(File.Exists(Path.Combine(f.Bin, "CRCGI_v3_Compute.addon64")));
        Assert.True(File.Exists(Path.Combine(f.Bin, "reshade-shaders/RHI/CRCGI/Shaders/CRCGI_v3.hlsl")));
        Assert.Equal(CrcgiBuild.Compute, f.Crcgi.BuildOf(f.Game));
        Assert.Equal(CrcgiChoice.Auto, f.Crcgi.ChoiceOf(f.Game));
    }

    /// <summary>S3: URTI and CRCGI out, in either order, take their techniques with them (the preset URTI created too).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BothOut_InEitherOrder_LeaveNoTechniqueOfTheirs(bool urtiFirst)
    {
        using var f = new Fixture(ManagedComponentKind.Urti, GraphicsApi.DirectX12);
        Assert.True((await f.Urti.InstallAsync(f.Game)).Success); // creates the preset
        Assert.True((await f.Crcgi.InstallAsync(f.Game)).Success); // edits it

        Assert.True((await (urtiFirst ? f.Urti.RemoveAsync(f.Game) : f.Crcgi.RemoveAsync(f.Game))).Success);
        Assert.True((await (urtiFirst ? f.Crcgi.RemoveAsync(f.Game) : f.Urti.RemoveAsync(f.Game))).Success);

        var techniques = File.Exists(f.PresetPath) ? ReShadePresetText.GetKey(File.ReadAllText(f.PresetPath), "", "Techniques") ?? "" : "";
        Assert.DoesNotContain("URTI@urti.fx", techniques);
        Assert.DoesNotContain("CRCGI_v3@CRCGI_v3.fx", techniques);
    }

    /// <summary>S3: a preset URTI created and the player changed since stays, without URTI's technique.</summary>
    [Fact]
    public async Task APresetUrtiCreated_ChangedOutsideRhi_StaysWithoutUrtisTechnique()
    {
        using var f = new Fixture(ManagedComponentKind.Urti);
        Assert.True((await f.Urti.InstallAsync(f.Game)).Success);
        File.WriteAllText(f.PresetPath, ReShadePresetText.SetKey(File.ReadAllText(f.PresetPath), "", "Techniques", "URTI@urti.fx,SMAA@SMAA.fx"));

        Assert.True((await f.Urti.RemoveAsync(f.Game)).Success);

        Assert.True(File.Exists(f.PresetPath));
        Assert.Equal("SMAA@SMAA.fx", ReShadePresetText.GetKey(File.ReadAllText(f.PresetPath), "", "Techniques"));
    }

    /// <summary>S5: a folder the removal must write in that can't take a new file refuses before anything changes.</summary>
    [Fact]
    public async Task Removal_RefusesBeforeAnyWrite_WhenTheShadersFolderIsNotWritable()
    {
        using var f = new Fixture(ManagedComponentKind.Urti);
        Assert.True((await f.Urti.InstallAsync(f.Game)).Success);
        var shaders = Path.Combine(f.Bin, "reshade-shaders/RHI/URTI/Shaders");
        var preset = File.ReadAllText(f.PresetPath);
        var ini = File.ReadAllText(f.IniPath);
        File.SetUnixFileMode(shaders, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var removed = await f.Urti.RemoveAsync(f.Game);

            Assert.False(removed.Success);
            Assert.StartsWith(RHI.Core.Deployment.AtomicFile.FolderNotWritablePrefix, removed.Message, StringComparison.Ordinal);
            Assert.Equal(preset, File.ReadAllText(f.PresetPath));
            Assert.Equal(ini, File.ReadAllText(f.IniPath));
            Assert.True(File.Exists(Path.Combine(f.Bin, "urti.addon64")));
            Assert.NotNull(f.Records.Find(f.Game, ManagedComponentKind.Urti));
        }
        finally { File.SetUnixFileMode(shaders, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }

    /// <summary>C3: urti.ini is written under ReShade.ini's link rule: a link to anywhere else is refused, its target untouched.</summary>
    [Fact]
    public async Task UrtiIni_ALinkOutsideTheRules_IsRefused_AndItsTargetUntouched()
    {
        using var f = new Fixture(ManagedComponentKind.Urti);
        Assert.True((await f.Urti.InstallAsync(f.Game)).Success);
        var ini = Path.Combine(f.Bin, "urti.ini");
        var elsewhere = Path.Combine(Path.GetDirectoryName(f.Bin)!, "elsewhere-urti.ini");
        File.WriteAllText(elsewhere, "live=1\n");
        File.Delete(ini);
        File.CreateSymbolicLink(ini, elsewhere);

        var write = await f.Urti.SetSettingAsync(f.Game, "live", "0");

        Assert.False(write.Success);
        Assert.Equal("live=1\n", File.ReadAllText(elsewhere));
        Assert.NotNull(new FileInfo(ini).LinkTarget);
    }

    /// <summary>C5 (upstream UrtiBlock): a card RHI can read as no ray tracing is refused; RTX passes; one it can't read is said so.</summary>
    [Fact]
    public async Task Urti_TheRayTracingCheck_WhereRhiCanReadTheCard()
    {
        using var f = new Fixture(ManagedComponentKind.Urti);
        f.Urti.Gpu = () => new RHI.Platform.Linux.Hdr.NvidiaGpuFacts(true, false, "NVIDIA GeForce GTX 1660 SUPER");
        f.Urti.DisplayVendors = () => [RHI.Platform.Linux.Hdr.NvidiaGpuProbe.NvidiaVendorId]; // the only display device: NVIDIA
        Assert.Equal(UrtiDeploymentService.NoRayTracingPrefix + "NVIDIA GeForce GTX 1660 SUPER.", f.Urti.IneligibleReason(f.Game));

        f.Urti.Gpu = () => new RHI.Platform.Linux.Hdr.NvidiaGpuFacts(true, false, "NVIDIA GeForce RTX 4090") { Generation = RtxGeneration.Rtx40 };
        Assert.Null(f.Urti.IneligibleReason(f.Game));

        f.Urti.Gpu = () => RHI.Platform.Linux.Hdr.NvidiaGpuFacts.None; // AMD, Intel, nouveau: RHI can't read it
        Assert.Null(f.Urti.IneligibleReason(f.Game));
        Assert.Contains(UrtiDeploymentService.CardUnknownNote.Trim(), f.Urti.ConfirmNotes(f.Game)); // asked before the install
        Assert.True((await f.Urti.InstallAsync(f.Game)).Success);
    }

    /// <summary>Sol r2 S8: a GTX beside an AMD card: RHI can't tell which renders the game, so URTI installs, with the note.</summary>
    [Fact]
    public async Task Urti_AnAmdCardAndASecondaryGtx_InstallsWithTheNote()
    {
        using var f = new Fixture(ManagedComponentKind.Urti);
        f.Urti.Gpu = () => new RHI.Platform.Linux.Hdr.NvidiaGpuFacts(true, false, "NVIDIA GeForce GTX 1050 Ti");
        f.Urti.DisplayVendors = () => ["0x1002", RHI.Platform.Linux.Hdr.NvidiaGpuProbe.NvidiaVendorId];

        Assert.Null(f.Urti.IneligibleReason(f.Game));
        Assert.Contains(UrtiDeploymentService.CardUnknownNote.Trim(), f.Urti.ConfirmNotes(f.Game));
        Assert.True((await f.Urti.InstallAsync(f.Game)).Success);

        f.Urti.Gpu = () => new RHI.Platform.Linux.Hdr.NvidiaGpuFacts(true, false, "NVIDIA GeForce RTX 3080") { Generation = RtxGeneration.Rtx30 };
        f.Urti.DisplayVendors = () => [RHI.Platform.Linux.Hdr.NvidiaGpuProbe.NvidiaVendorId];
        Assert.Empty(f.Urti.ConfirmNotes(f.Game)); // an RTX and nothing else: nothing to say
    }

    /// <summary>
    /// Sol r2 S6 (guard): the fact is on every user's record, so when one record is dropped (Shift+Refresh forgets it) the
    /// others still carry it, and the last removal turns Generic Depth off again.
    /// </summary>
    [Fact]
    public async Task GenericDepth_ARecordDropped_TheOthersStillCarryTheFact()
    {
        using var f = new Fixture(ManagedComponentKind.Urti);
        Assert.True((await f.Urti.InstallAsync(f.Game)).Success);
        Assert.True((await f.Crcgi.InstallAsync(f.Game)).Success);
        f.Records.Remove(f.Game, ManagedComponentKind.Urti);

        Assert.True(GenericDepthOwnership.TurnedOnByRhi(f.Records.Find(f.Game, ManagedComponentKind.Crcgi)));
        Assert.True((await f.Crcgi.RemoveAsync(f.Game)).Success);
        Assert.Equal("Generic Depth,Effect Runtime Sync", IniLines.Get(IniLines.Read(f.IniPath), "ADDON", "DisabledAddons"));
    }

    internal sealed class Fixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "rhi-exp-" + Guid.NewGuid().ToString("N"));
        private readonly Dictionary<string, byte[]> _responses = new(StringComparer.Ordinal);
        private readonly HttpClient _http;
        private readonly HttpClient _hsfHttp;
        public string Bin { get; }
        public string IniPath => Path.Combine(Bin, "ReShade.ini");
        public string PresetPath => Path.Combine(Bin, "ReShadePreset.ini");
        public DetectedGame Game { get; }
        public LinuxDeploymentRecordStore Records { get; }
        public UrtiDeploymentService Urti { get; }
        public CrcgiDeploymentService Crcgi { get; }
        public HsfDeploymentService Hsf { get; }
        public GitcUpliftDeploymentServiceTests.FakeRunning Running { get; } = new();
        public List<string> Requests { get; } = [];

        public Fixture(ManagedComponentKind kind, GraphicsApi api = GraphicsApi.DirectX12, bool x86 = false)
        {
            Bin = Directory.CreateDirectory(Path.Combine(_root, "game")).FullName;
            var exe = Path.Combine(Bin, "Game.exe");
            File.WriteAllBytes(exe, Pe(128 * 1024, x86 ? (ushort)0x14c : (ushort)0x8664));
            var reshade = Pe(2 * 1024 * 1024, x86 ? (ushort)0x14c : (ushort)0x8664);
            Encoding.ASCII.GetBytes("ReShade reshade.me crosire").CopyTo(reshade, 4096);
            File.WriteAllBytes(Path.Combine(Bin, "dxgi.dll"), reshade);
            File.WriteAllText(IniPath, "[ADDON]\nDisabledAddons=Generic Depth,Effect Runtime Sync\n\n[GENERAL]\nEffectSearchPaths=.\\reshade-shaders\\Shaders\\**\nTextureSearchPaths=.\\reshade-shaders\\Textures\\**\n");
            Game = new DetectedGame { Name = "Synthetic " + kind + " game", InstallPath = Bin, BinaryDirectory = Bin, ExecutablePath = exe,
                PrefixPath = Directory.CreateDirectory(Path.Combine(_root, "prefix")).FullName, Source = "Test", Runner = "Wine", GraphicsApi = api };
            Records = new LinuxDeploymentRecordStore(Path.Combine(_root, "deployments.json"));
            PublishUrti("108");
            PublishCrcgi();
            _http = new HttpClient(new Handler(_responses, Requests));
            Urti = new UrtiDeploymentService(_http, Records, Path.Combine(_root, "cache-urti"), running: Running);
            Crcgi = new CrcgiDeploymentService(_http, Records, Path.Combine(_root, "cache-crcgi"), running: Running);
            // HSF in the same game (it shares Generic Depth with URTI and CRCGI): RHI's ReShade record, as HSF needs one.
            Records.Upsert(new LinuxDeploymentRecord
            {
                GameKey = LinuxDeploymentRecordStore.GameKey(Game), GameName = Game.Name, Component = ManagedComponentKind.ReShade,
                BinaryDirectory = Bin, Version = "6.9.0", Files = [new LinuxDeployedFile { Path = Path.Combine(Bin, "dxgi.dll") }]
            });
            var hsfServer = new HsfDeploymentServiceTests.HsfServer(false);
            hsfServer.Publish("0.9.8.8", helperBytes: "helper 0.9.8.8");
            _hsfHttp = new HttpClient(hsfServer);
            Hsf = new HsfDeploymentService(_hsfHttp, Records, null, new ImmerseLaunchpadService(_hsfHttp, new GitcUpliftDeploymentServiceTests.FakeRunning()),
                Path.Combine(_root, "cache-hsf"));
        }

        /// <summary>URTI's release list with <paramref name="version"/> newest: an Unreal-only release above it, as v109.</summary>
        public void PublishUrti(string version)
        {
            var url = $"https://github.com/Skynizz/URTI/releases/download/v{version}/URTI.zip";
            var files = Entries("urti-v108.entries.txt").Where(e => !e.EndsWith('/')).Select(entry => (entry, Path.GetFileName(entry) switch
            {
                "urti.addon64" => Pe(64 * 1024, 0x8664, "urti " + version),
                "urti.ini" => Encoding.ASCII.GetBytes("live=1\ncalibration_interval=120\nshadow_rays=2\nui_zone=0.012,0.69,0.16,0.97\n"),
                var name => Encoding.UTF8.GetBytes($"// {name} {version}\n"),
            })).ToArray();
            var zip = Zip(files);
            _responses[url] = zip;
            _responses[UrtiDeploymentService.ReleasesApi] = JsonSerializer.SerializeToUtf8Bytes(new object[]
            {
                new { tag_name = "v999", draft = false, prerelease = false, assets = new[] { new { name = "URTI-Unreal.zip", browser_download_url = "https://github.com/Skynizz/URTI/releases/download/v999/URTI-Unreal.zip", digest = (string?)null } } },
                new { tag_name = "v" + version, draft = false, prerelease = false, assets = new[] { new { name = "URTI.zip", browser_download_url = url, digest = (string?)("sha256:" + Hash(zip)) } } },
            });
        }

        /// <summary>CRCGI's release list with <paramref name="version"/> newest; <paramref name="badDigest"/>: GitHub's digest doesn't match.</summary>
        public void PublishCrcgi(string version = "3", bool badDigest = false)
        {
            var url = $"https://github.com/FlibbertigibbetLollygagger/CRCGI-Compensated-Radiance-Cascade-SSGI/releases/download/v{version}/CRCGI_v3_Release_Package.zip";
            var files = Entries("crcgi-v3.entries.txt").Where(e => !e.EndsWith('/')).Select(entry => (entry, Path.GetFileName(entry) switch
            {
                "CRCGI_v3_Compute.addon64" => Pe(64 * 1024, 0x8664, "crcgi compute"),
                "CRCGI_v3.fx" => Encoding.UTF8.GetBytes("// compute build\ntechnique CRCGI_v3 { }\n"),
                "CRCGI_v3_PixelShader.fx" => Encoding.UTF8.GetBytes("// pixel build\ntechnique CRCGI_v3 { }\n"),
                var name => Encoding.UTF8.GetBytes($"// {name}\n"),
            })).ToArray();
            var zip = Zip(files);
            _responses[url] = zip;
            _responses[CrcgiDeploymentService.ReleasesApi] = JsonSerializer.SerializeToUtf8Bytes(new object[]
            {
                new { tag_name = "v" + version, draft = false, prerelease = false, assets = new[] { new { name = "CRCGI_v3_Release_Package.zip", browser_download_url = url, digest = "sha256:" + (badDigest ? new string('0', 64) : Hash(zip)) } } },
            });
        }

        /// <summary>The fixture's GitHub answer for <paramref name="request"/> (a release list or zip), or null (the app's other requests).</summary>
        public HttpResponseMessage? Respond(HttpRequestMessage request)
            => _responses.TryGetValue(request.RequestUri!.AbsoluteUri, out var payload)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload), RequestMessage = request }
                : null;

        public static byte[] Pe(int length, ushort machine = 0x8664, string? tag = null) => GitcUpliftDeploymentServiceTests.UpliftFixture.Pe(length, machine, tag);

        private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        private static byte[] Zip(params (string Name, byte[] Bytes)[] entries)
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
                foreach (var (name, bytes) in entries)
                {
                    using var output = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
                    output.Write(bytes);
                }
            return stream.ToArray();
        }

        public void Dispose()
        {
            _http.Dispose();
            _hsfHttp.Dispose();
            try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
        }

        private sealed class Handler(Dictionary<string, byte[]> responses, List<string> requests) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var url = request.RequestUri!.AbsoluteUri;
                requests.Add(url);
                return Task.FromResult(responses.TryGetValue(url, out var payload)
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload), RequestMessage = request }
                    : new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
            }
        }
    }
}
