using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Launch;

namespace RHI.Core.Tests;

/// <summary>#286, the Linux route: the DXVK check and the text RenoDX's Source engine mod needs (upstream SourceEngineSetupTests).</summary>
public sealed class RenoDxSourceSetupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rhi-renodx-source-setup-" + Guid.NewGuid().ToString("N"));

    public RenoDxSourceSetupTests() => Directory.CreateDirectory(_root);

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    [Theory]
    [InlineData(0x014C, "syswow64")]
    [InlineData(0x8664, "system32")]
    public void APrefixWhoseD3d9IsDxvk_RunsTheMod_ReadFromTheGamesBuild(ushort machine, string folder)
    {
        var game = Game(machine);
        WriteSystemD3d9(game, folder, dxvk: true);
        WriteSystemD3d9(game, folder == "system32" ? "syswow64" : "system32", dxvk: false);

        Assert.Null(RenoDxSourceSetup.DxvkRefusal(game));
    }

    // Sol r2 S10: a 32-bit-only prefix (#arch=win32) has no syswow64; its 32-bit DLLs are in system32.
    [Fact]
    public void AThirtyTwoBitOnlyPrefix_IsReadFromSystem32()
    {
        var game = Game(0x014C);
        File.WriteAllText(Path.Combine(game.PrefixPath!, "system.reg"), "WINE REGISTRY Version 2\n;; All keys relative to \\Machine\n\n#arch=win32\n\n[Software]\n");
        WriteSystemD3d9(game, "system32", dxvk: true);

        Assert.Null(RenoDxSourceSetup.DxvkRefusal(game));

        WriteSystemD3d9(game, "system32", dxvk: false);
        Assert.Equal(RenoDxSourceSetup.NoDxvkMessage, RenoDxSourceSetup.DxvkRefusal(game));
    }

    [Fact]
    public void WinesOwnD3d9_OrNone_IsRefused_WithTheReason()
    {
        var game = Game(0x014C);
        Assert.Equal(RenoDxSourceSetup.NoDxvkMessage, RenoDxSourceSetup.DxvkRefusal(game));

        WriteSystemD3d9(game, "syswow64", dxvk: false);
        WriteSystemD3d9(game, "system32", dxvk: true); // the other build's DXVK does not count
        Assert.Equal(RenoDxSourceSetup.NoDxvkMessage, RenoDxSourceSetup.DxvkRefusal(game));
    }

    [Theory]
    [InlineData("PROTON_USE_WINED3D=1 %command%", true)]
    [InlineData("PROTON_USE_WINED3D=0 %command%", false)]
    [InlineData("%command% -novid", false)]
    public void ProtonToldToUseWined3d_IsRefused(string command, bool refused)
    {
        var game = Game(0x014C);
        WriteSystemD3d9(game, "syswow64", dxvk: true);
        game.LaunchCommand = command;

        Assert.Equal(refused ? RenoDxSourceSetup.WineD3dMessage : null, RenoDxSourceSetup.DxvkRefusal(game));
    }

    [Fact]
    public void SecondRuntimeIni_IsReShadeIni_WithoutTheFirstRuntimesLines()
    {
        const string ini = "[GENERAL]\r\nDisable=1\r\nEffectSearchPaths=.\\reshade-shaders\\Shaders\\**\r\n\r\n[PROXY]\r\nEnableProxyLibrary=1\r\n\r\n[INPUT]\r\nKeyOverlay=36,0,0,0\r\n";

        Assert.Equal("[GENERAL]\r\nEffectSearchPaths=.\\reshade-shaders\\Shaders\\**\r\n\r\n[INPUT]\r\nKeyOverlay=36,0,0,0\r\n",
            RenoDxSourceSetup.SecondRuntimeText(ini));
        Assert.Equal("[GENERAL]\nDisable=1\n", RenoDxSourceSetup.WithFirstRuntimeOff("[GENERAL]\n"));
    }

    [Fact]
    public void ASecondInstall_ReadsTheMainInstallsShaders_UnlessTheUserSetAPath()
    {
        const string ini = "[GENERAL]\nEffectSearchPaths=.\\reshade-shaders\\Shaders\\**\nTextureSearchPaths=D:\\mine\\**\n";

        Assert.Equal("[GENERAL]\nEffectSearchPaths=.\\win64\\reshade-shaders\\Shaders\\**\nTextureSearchPaths=D:\\mine\\**\n",
            RenoDxSourceSetup.ShareShaderPaths(ini, "win64"));
    }

    [Fact]
    public void DxvkConf_GetsTheTwoLines_AndRemovalPutsTheUsersBack()
    {
        var previous = new Dictionary<string, string?>();
        const string mine = "# my settings\nd3d9.deferSurfaceCreation = False\ndxgi.maxFrameRate = 60\n";

        var written = RenoDxSourceSetup.WithDxvkConf(mine, previous);

        Assert.Equal("# my settings\nd3d9.deferSurfaceCreation = True\ndxgi.maxFrameRate = 60\ndxgi.deferSurfaceCreation = True\n", written);
        Assert.Equal(mine, RenoDxSourceSetup.WithoutDxvkConf(written, previous));
        Assert.Equal(written, RenoDxSourceSetup.WithDxvkConf(written, previous)); // an update changes nothing
        Assert.Equal("d3d9.deferSurfaceCreation = False", previous["d3d9.deferSurfaceCreation"]); // the first state stays

        var fresh = new Dictionary<string, string?>();
        Assert.Null(RenoDxSourceSetup.WithoutDxvkConf(RenoDxSourceSetup.WithDxvkConf(null, fresh), fresh)); // RHI's file goes
    }

    [Fact]
    public void LaunchArgument_IsAddedOnce_AndTakenOut()
    {
        Assert.Equal("-novid -insecure", RenoDxSourceSetup.AddLaunchArg("-novid"));
        Assert.Equal("-insecure", RenoDxSourceSetup.AddLaunchArg(null));
        Assert.Equal("-INSECURE -novid", RenoDxSourceSetup.AddLaunchArg("-INSECURE -novid"));
        Assert.Equal("-novid", RenoDxSourceSetup.RemoveLaunchArg("-novid -insecure"));
    }

    /// <summary>
    /// Council r2 (Astra 5): -insecure is looked for the way the launcher splits the arguments (a Windows command line), so one
    /// inside a quoted argument is not taken for it; adding it passes it as its own argument, and taking it out leaves the
    /// user's quoted arguments exactly as they typed them.
    /// </summary>
    [Fact]
    public void LaunchArgument_InsideAQuotedArgument_IsNotTakenForIt_AndTheUsersArgumentsStay()
    {
        const string quoted = "+name \"A -insecure B\"";
        Assert.Equal(["+name", "A -insecure B"], LaunchArguments.Split(quoted));
        Assert.False(RenoDxSourceSetup.HasLaunchArg(quoted));

        var added = RenoDxSourceSetup.AddLaunchArg(quoted);
        Assert.Equal(["+name", "A -insecure B", "-insecure"], LaunchArguments.Split(added));
        Assert.True(RenoDxSourceSetup.HasLaunchArg(added));
        Assert.Equal(quoted, RenoDxSourceSetup.RemoveLaunchArg(added));
        Assert.Equal(quoted, RenoDxSourceSetup.RemoveLaunchArg(quoted));

        // One the launcher does pass as -insecure (quoted on its own) counts, and goes
        Assert.True(RenoDxSourceSetup.HasLaunchArg("-novid \"-insecure\""));
        Assert.Equal("-novid", RenoDxSourceSetup.RemoveLaunchArg("-novid \"-insecure\""));
        // An open quote at the end: added where the launcher still sees it
        Assert.True(RenoDxSourceSetup.HasLaunchArg(RenoDxSourceSetup.AddLaunchArg("+name \"open")));
        Assert.Contains("+name \"open", RenoDxSourceSetup.AddLaunchArg("+name \"open"));
    }

    private DetectedGame Game(ushort machine)
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, Guid.NewGuid().ToString("N"), "game")).FullName;
        var exe = Path.Combine(bin, "hl2.exe");
        PeArchitectureDetectorTests.WritePe(exe, machine);
        var prefix = Directory.CreateDirectory(Path.Combine(_root, Guid.NewGuid().ToString("N"), "pfx")).FullName;
        return new DetectedGame { Name = "Half-Life 2", InstallPath = bin, BinaryDirectory = bin, ExecutablePath = exe, PrefixPath = prefix, Runner = "Proton" };
    }

    internal static void WriteSystemD3d9(DetectedGame game, string folder, bool dxvk)
    {
        var dir = Directory.CreateDirectory(Path.Combine(game.PrefixPath!, "drive_c", "windows", folder)).FullName;
        File.WriteAllText(Path.Combine(dir, "d3d9.dll"), dxvk ? "MZ ... DXVK_LOG_LEVEL dxvk 2.7" : "MZ ... Wine builtin DLL wined3d");
    }
}
