using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// #359 (upstream 2.9.6.10 UlV4RulesTests, VrrCapsTests, ReLimiterPresetKeysTests): who gets ReLimiter v4, the API read
/// from ReShade.log, versions, the relimiter.ini seeded from the template, the VRR caps and ReLimiter's key names.
/// </summary>
public sealed class ReLimiterV4RulesTests
{
    private static ReLimiterV4Verdict Check(bool is32 = false, bool vulkan = false, bool dxvk = false, bool openGl = false,
        ReLimiterGpu gpu = ReLimiterGpu.Nvidia, ReLimiterDx12 dx12 = ReLimiterDx12.Yes)
        => ReLimiterV4Rules.Check(is32, vulkan, dxvk, openGl, gpu, dx12);

    [Fact]
    public void Dx12OnNvidia_IsAutomatic_WithoutNotes()
    {
        var v = Check();
        Assert.True(v.Allowed);
        Assert.True(v.Auto);
        Assert.False(v.NeedsNvidia);
        Assert.Empty(v.Notes);
    }

    [Fact]
    public void NotNvidia_IsBlocked()
    {
        var v = Check(gpu: ReLimiterGpu.NotNvidia);
        Assert.False(v.Allowed);
        Assert.False(v.Auto);
        Assert.True(v.NeedsNvidia);
    }

    [Theory]
    [InlineData(true, false, false, false, ReLimiterV4Note.Untested32Bit)]
    [InlineData(false, true, false, false, ReLimiterV4Note.UntestedVulkan)]
    [InlineData(false, false, true, false, ReLimiterV4Note.UntestedDxvk)]
    [InlineData(false, false, false, true, ReLimiterV4Note.UntestedOpenGl)]
    public void UntestedSetups_AreAutomatic_WithANoteAndPickV3(bool is32, bool vulkan, bool dxvk, bool openGl, ReLimiterV4Note note)
    {
        var v = Check(is32, vulkan, dxvk, openGl);
        Assert.True(v.Allowed);
        Assert.True(v.Auto);
        Assert.Equal([note, ReLimiterV4Note.PickV3IfBad], v.Notes);
    }

    [Fact]
    public void VulkanAndDxvk_NameOnlyVulkan()
        => Assert.Equal([ReLimiterV4Note.UntestedVulkan, ReLimiterV4Note.PickV3IfBad], Check(vulkan: true, dxvk: true).Notes);

    [Fact]
    public void NotDx12_IsAutomatic_WithTheDx12Note()
    {
        var v = Check(dx12: ReLimiterDx12.No);
        Assert.True(v.Auto);
        Assert.Equal([ReLimiterV4Note.BuiltForDx12, ReLimiterV4Note.PickV3IfBad], v.Notes);
        Assert.Empty(Check(dx12: ReLimiterDx12.Unknown).Notes);
    }

    [Fact]
    public void WantsV4_FollowsTheChoiceWithinTheVerdict()
    {
        var auto = Check();
        var manualOnly = new ReLimiterV4Verdict(true, false, false, []); // allowed, not automatic
        var blocked = Check(gpu: ReLimiterGpu.NotNvidia);
        Assert.True(ReLimiterV4Rules.WantsV4(null, auto));
        Assert.False(ReLimiterV4Rules.WantsV4(null, manualOnly));
        Assert.True(ReLimiterV4Rules.WantsV4("4", manualOnly));
        Assert.False(ReLimiterV4Rules.WantsV4("4", blocked));
        Assert.False(ReLimiterV4Rules.WantsV4("3", auto));
        Assert.True(ReLimiterV4Rules.WantsV4("auto", auto));
        Assert.Null(ReLimiterV4Rules.NormalizeChoice("5"));
        Assert.Equal("3", ReLimiterV4Rules.NormalizeChoice(" 3 "));
    }

    // Lines as ReShade 6.8 / ReLimiter write them (upstream's samples from real logs).
    private const string Start = "08:15:48:106 [43216] | INFO  | Initializing crosire's ReShade version '6.8.0.2155' (64-bit) loaded from 'C:\\Games\\X\\dxgi.dll' ...\n";
    private const string D3D12 = "16:44:43:361 [27800] | INFO  | Redirecting D3D12CreateDevice(pAdapter = 0000017F8A5ADE20, MinimumFeatureLevel = 0xc000) ...\n";
    private const string D3D11 = "22:47:05:883 [25368] | INFO  | Redirecting D3D11CreateDevice(pAdapter = 00000235A2D75FB0, DriverType = 0) ...\n";
    private const string D3D11On12 = "06:35:03:010 [34068] | INFO  | Redirecting D3D11On12CreateDevice(pDevice = 000001094EC48B30, Flags = 0x20) ...\n";
    private const string D3D9 = "15:44:50:125 [34424] | INFO  | Redirecting Direct3DCreate9Ex(SDKVersion = 0x20, ppD3D = 000000EF7C37EE88) ...\n";
    private const string VkInstance = "12:00:01:000 [ 1234] | INFO  | Redirecting vkCreateInstance(pCreateInfo = 000000C0FFEE0000) ...\n";
    private const string Running = "18:22:28:417 [26028] | INFO  | Running on NVIDIA GeForce RTX 5090 Driver 617.42.\n";
    private static string Rl(string version) => $"18:22:27:855 [26028] | INFO  | Registered add-on \"ReLimiter\" v{version} using ReShade API version 18.\n";
    private static string RlApi(int api) => $"16:44:47:000 [27800] | WARN  | [ReLimiter] on_present: captured presenting swapchain 00000186FF7493B0 (hwnd=000000000010167E, api={api}, ptr_changed=1)\n";

    [Fact]
    public void ReShadeLog_ReadsReLimitersApiLine_InBothNumberings()
    {
        Assert.Equal(ReLimiterLogApi.Dx12, ReLimiterV4Rules.ApiFromReShadeLog(Start + D3D12 + Rl("3.3.4.0") + RlApi(3) + D3D11 + RlApi(2)));
        Assert.Equal(ReLimiterLogApi.Older, ReLimiterV4Rules.ApiFromReShadeLog(Start + D3D11 + Rl("3.3.5.0") + Running + RlApi(2) + D3D12));
        Assert.Equal(ReLimiterLogApi.Dx12, ReLimiterV4Rules.ApiFromReShadeLog(Start + D3D12 + Rl("3.2.9.0") + RlApi(2)));
        Assert.Equal(ReLimiterLogApi.Older, ReLimiterV4Rules.ApiFromReShadeLog(Start + D3D11 + Rl("3.2.9.0") + RlApi(1)));
    }

    [Fact]
    public void ReShadeLog_UsesTheDeviceInUseWhenReShadeStarted()
    {
        Assert.Equal(ReLimiterLogApi.Older, ReLimiterV4Rules.ApiFromReShadeLog(Start + D3D12 + D3D11 + Running));
        Assert.Equal(ReLimiterLogApi.Dx12, ReLimiterV4Rules.ApiFromReShadeLog(Start + D3D9 + D3D12 + Running + D3D11));
        Assert.Equal(ReLimiterLogApi.Dx12, ReLimiterV4Rules.ApiFromReShadeLog(Start + D3D12 + D3D11On12 + D3D11 + Running));
        Assert.Equal(ReLimiterLogApi.Older, ReLimiterV4Rules.ApiFromReShadeLog(Start + D3D9));
        Assert.Equal(ReLimiterLogApi.Vulkan, ReLimiterV4Rules.ApiFromReShadeLog(Start + VkInstance + Running));
        Assert.Null(ReLimiterV4Rules.ApiFromReShadeLog(Start));
        Assert.Null(ReLimiterV4Rules.ApiFromReShadeLog(null));
    }

    [Fact]
    public void Versions_ParseAndPickTheNewestOfAMajor()
    {
        Assert.Equal(4, ReLimiterV4Rules.MajorOf("v4.1.15"));
        Assert.Equal(3, ReLimiterV4Rules.MajorOf("3.3.5.0"));
        Assert.Null(ReLimiterV4Rules.MajorOf("latest"));
        Assert.Equal("v3.3.5", ReLimiterV4Rules.NewestTagWithMajor(["v4.1.15", "v3.3.4", "v3.3.5", "v3.2.9"], 3));
        Assert.Equal("v3.10.0", ReLimiterV4Rules.NewestTagWithMajor(["v3.9.0", "v3.10.0", "v4.0.0"], 3));
        Assert.Null(ReLimiterV4Rules.NewestTagWithMajor(["v4.0.0"], 3));
        Assert.Equal("relimiter.ini.v3-backup", ReLimiterV4Rules.BackupName(3));
    }

    // r2 S5: the backup names are bounded (upstream's name, then -2 … -100); none free = null, never an endless search.
    [Fact]
    public void BackupNames_AreBounded_AndNullWhenEveryOneIsTaken()
    {
        var dir = Directory.CreateTempSubdirectory("rhi-rl-backups-").FullName;
        try
        {
            var names = ReLimiterV4Rules.BackupCandidates(dir, 3).Select(path => Path.GetFileName(path)).ToArray();
            Assert.Equal(ReLimiterV4Rules.MaxBackupNames, names.Length);
            Assert.Equal(["relimiter.ini.v3-backup", "relimiter.ini.v3-backup-2"], names[..2]);
            Assert.Equal("relimiter.ini.v3-backup-100", names[^1]);

            Assert.Equal(Path.Combine(dir, "relimiter.ini.v3-backup"), ReLimiterV4Rules.UnusedBackupPath(dir, 3));
            foreach (var name in names[..^1]) File.WriteAllText(Path.Combine(dir, name), "");
            File.CreateSymbolicLink(Path.Combine(dir, "relimiter.ini.v3-backup-100"), Path.Combine(dir, "nowhere")); // dangling
            Assert.Null(ReLimiterV4Rules.UnusedBackupPath(dir, 3));
            Assert.Equal(Path.Combine(dir, "relimiter.ini.v4-backup"), ReLimiterV4Rules.UnusedBackupPath(dir, 4));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static readonly ReLimiterGlobals Globals = new("Ctrl+F12", SharedPresets: true, DlssHooks: false, TargetFps: 138);

    [Fact]
    public void SeededIni_ForV4_DropsV3OnlyKeys_KeepsTheTemplatesKey_AddsRhisSettingsAndPacing()
    {
        const string template = "; my template\n[FrameLimiter]\nosd_toggle_key=F10\nadaptive_smoothing=true\nosd_scale=1.2\npacing_test_mode=1\n\n[OSD_Preset_1]\nshow_gpu_power=1\nshow_jitter=1\n";

        var v4 = ReLimiterV4Rules.BuildSeededIni(template, 4, Globals with { PacingPreference = "smooth" });

        Assert.Equal("; my template\n[FrameLimiter]\nosd_toggle_key=F10\nosd_scale=1.2\npacing_test_mode=1\nshared_presets=true\ntarget_fps=138\npacing_preference=smooth\n\n[OSD_Preset_1]\nshow_jitter=1\n", v4);
    }

    [Fact]
    public void SeededIni_ForV3_DropsV4OnlyKeys_AndNeverWritesPacing()
    {
        const string template = "[FrameLimiter]\r\nadaptive_smoothing=true\r\npacing_preference=latency\r\nnative_pcl_enabled=true\r\n";

        var v3 = ReLimiterV4Rules.BuildSeededIni(template, 3, Globals with { SharedPresets = false, PacingPreference = "smooth" });

        Assert.Equal("[FrameLimiter]\r\nadaptive_smoothing=true\r\nosd_toggle_key=Ctrl+F12\r\ntarget_fps=138\r\n", v3);
    }

    [Fact]
    public void SeededIni_WithoutATemplate_IsTheFreshIni()
    {
        Assert.Equal("[FrameLimiter]\nosd_toggle_key=Ctrl+F12\nshared_presets=true\ndlss_info_hooks=false\ntarget_fps=138\npacing_preference=latency\n",
            ReLimiterV4Rules.BuildSeededIni("; only a comment\n[UltraLimiter]\n", 4, Globals with { PacingPreference = "latency" }));
        // Balanced is ReLimiter's default: not written; Auto VRR (0) writes no cap.
        Assert.Equal("[FrameLimiter]\nosd_toggle_key=Ctrl+F12\nshared_presets=true\ndlss_info_hooks=false\n",
            ReLimiterV4Rules.BuildSeededIni(null, 4, Globals with { TargetFps = 0, PacingPreference = "balanced" }));
        Assert.Null(ReLimiterV4Rules.NormalizePacing("fastest"));
        Assert.Equal("smooth", ReLimiterV4Rules.NormalizePacing(" Smooth "));
    }

    [Theory]
    [InlineData(239.96, 223)]
    [InlineData(240.0, 224)]
    [InlineData(143.988, 138)]
    [InlineData(200.0, 188)]
    [InlineData(500.0, 430)]
    [InlineData(0.5, 0)]
    public void VrrCap_IsReLimitersFormula(double hz, int fps) => Assert.Equal(fps, VrrCaps.Cap(hz));

    [Fact]
    public void VrrPresets_UseTheDisplaysExactRate_TheLowestWins()
    {
        var nominal = VrrCaps.Presets([]);
        Assert.Equal(14, nominal.Count);
        Assert.Equal((224, 240), nominal.Single(p => p.Hz == 240));
        Assert.Equal((430, 500), nominal[^1]);
        Assert.Equal(ReLimiterIniEditor.TargetFpsPresets, nominal);

        var measured = VrrCaps.Presets([239.96, 240.01, 59.94, double.NaN]);
        Assert.Equal((223, 240), measured.Single(p => p.Hz == 240));
        Assert.Equal((58, 60), measured.Single(p => p.Hz == 60));
        Assert.Equal((138, 144), measured.Single(p => p.Hz == 144));
    }

    [Theory]
    [InlineData(0x62, false, false, false, "Keypad2")]
    [InlineData(0xBA, false, true, false, "Shift+Semicolon")]
    [InlineData(0x21, false, false, false, "PageUp")]
    [InlineData(0x26, true, false, true, "Ctrl+Alt+UpArrow")]
    [InlineData(0x7B, false, false, false, "F12")]
    [InlineData(0x50, false, false, false, "P")]
    [InlineData(0x6A, false, false, false, "0x6A")]
    [InlineData(0xC0, false, false, false, "GraveAccent")]
    public void HotkeyNames_AreTheOnesReLimiterReads(int vk, bool ctrl, bool shift, bool alt, string expected)
    {
        var binding = new ReShadeHotkeyCodec.Binding(vk, ctrl, shift, alt);
        Assert.Equal(expected, ReLimiterIniEditor.HotkeyName(binding));
        Assert.True(ReLimiterIniEditor.TryParseHotkey(expected, out var back));
        Assert.Equal(binding, back);
    }

    [Theory]
    [InlineData("Num2", "Keypad2")]
    [InlineData("Ctrl+Up", "Ctrl+UpArrow")]
    [InlineData("Shift+;", "Shift+Semicolon")]
    [InlineData("Ctrl+Num+", "Ctrl+0x6B")]
    [InlineData("Alt+Num0", "Alt+Keypad0")]
    public void OlderNames_ReadBack_AndAreWrittenAsReLimitersNames(string stored, string written)
        => Assert.Equal(written, new LinuxAppSettings { ReLimiterOsdHotkey = stored }.Normalize().ReLimiterOsdHotkey);
}
