using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;
using RHI.Core.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #375 (upstream 2.9.6.10 9e155ee CrashReporter.SanitisePath): crash reports and logs never name the user. On Linux the
/// crash report is rhi.log (every exception the UI guard catches, with its stack) and recovery.log, both reachable with
/// Settings › Support › Open logs folder and shared as they are. They are written with the home folder as <c>~</c> and the
/// user name as <c>[user]</c>, as the support bundle already masks them.
/// </summary>
public sealed class LogPrivacyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"rhi-logprivacy-{Guid.NewGuid():N}");

    public LogPrivacyTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static string Home => Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    [Fact]
    public void AnExceptionNamingAFileInTheHomeFolder_IsWrittenToRhiLogWithoutTheHomeFolderOrUserName()
    {
        var log = new AppLog(Path.Combine(_dir, "rhi.log"));
        var game = $"{Home}/.local/share/Steam/steamapps/common/Remember Me/Binaries/Win32/RememberMe.exe";
        var prefix = $"/mnt/games/wine/drive_c/users/{Environment.UserName}/AppData/Local/Game/settings.ini";
        var error = new IOException($"Access to the path '{game}' is denied. Settings: {prefix}");

        log.TryWrite("ui-thread", error);
        log.Write("detector", $"Skipped {Home}/Games", error);

        var text = File.ReadAllText(log.FilePath);
        Assert.Contains("~/.local/share/Steam/steamapps/common/Remember Me", text, StringComparison.Ordinal);
        Assert.Contains("drive_c/users/[user]/AppData", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Home + "/", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Scrub_MasksTheHomeFolderAndUserName_ButNotLongerNamesOrOtherFolders()
    {
        Assert.Equal("~/x and ~", LogPrivacy.Scrub("/home/al/x and /home/al", "/home/al", "al"));
        Assert.Equal("/home/alice/x", LogPrivacy.Scrub("/home/alice/x", "/home/al", "al")); // another user's longer folder name
        Assert.Equal("/pfx/drive_c/users/[user]/Saved", LogPrivacy.Scrub("/pfx/drive_c/users/al/Saved", "/home/al", "al"));
        Assert.Equal("the game al folder and /x/al.ini", LogPrivacy.Scrub("the game al folder and /x/al.ini", "/home/al", "al")); // words and file names
        Assert.Equal("/x", LogPrivacy.Scrub("/x", "/", "b")); // a bare root home is left alone
    }

    [Fact]
    public void AOneLetterUserName_IsMaskedInPaths_ButNotInProse()
    {
        Assert.Equal("/pfx/drive_c/users/[user]/AppData and ~/Games", LogPrivacy.Scrub("/pfx/drive_c/users/a/AppData and /home/a/Games", "/home/a", "a"));
        Assert.Equal("a game in /x/a.ini, /x/ab", LogPrivacy.Scrub("a game in /x/a.ini, /x/ab", "/home/a", "a"));
    }

    [Fact]
    public void APathEndingASentence_IsMaskedToo()
    {
        Assert.Equal("Could not read ~. Also drive_c/users/[user].", LogPrivacy.Scrub("Could not read /home/al. Also drive_c/users/al.", "/home/al", "al"));
        Assert.Equal("/home/al.bak and /x/al.ini", LogPrivacy.Scrub("/home/al.bak and /x/al.ini", "/home/al", "al"));
    }

    [Fact]
    public void SteamAccountIdsAndNetworkHosts_AreMasked_AsUpstreamDoes()
    {
        // Upstream 9e155ee SanitisePath: Steam userdata\<id> as [userid], account ids (SIDs on Windows; SteamID64 is the
        // Linux account id in Steam's files), the computer in a network path (\\pc\share; on Linux a GVFS or smb:// host).
        Assert.Equal("/s/Steam/userdata/[userid]/config/localconfig.vdf", LogPrivacy.Scrub("/s/Steam/userdata/123456789/config/localconfig.vdf", "/home/al", "al"));
        Assert.Equal("account [steamid]", LogPrivacy.Scrub("account 76561198012345678", "/home/al", "al"));
        Assert.Equal("/run/user/1000/gvfs/smb-share:server=[pc],share=games/x and smb://[pc]/games/x",
            LogPrivacy.Scrub("/run/user/1000/gvfs/smb-share:server=nas-box,share=games/x and smb://nas-box/games/x", "/home/al", "al"));
    }

    [Fact]
    public void RhiLog_MasksSteamAccountIds()
    {
        var log = new AppLog(Path.Combine(_dir, "rhi.log"));
        log.Write("achievements", "Read /data/Steam/userdata/123456789/config/localconfig.vdf for 76561198012345678");

        var text = File.ReadAllText(log.FilePath);
        Assert.Contains("userdata/[userid]/config", text, StringComparison.Ordinal);
        Assert.Contains("for [steamid]", text, StringComparison.Ordinal);
    }

    [Fact]
    public void RecoveryLog_IsWrittenWithoutTheHomeFolder()
    {
        var logPath = Path.Combine(_dir, "recovery.log");
        var path = $"{Home}/Games/Some Game/dxgi.dll";
        var report = new DeploymentStartupReport(null, 0, null, [$"Could not read {path}"]);

        LinuxDeploymentRecovery.Record(report, logPath);

        var text = File.ReadAllText(logPath);
        Assert.Contains("~/Games/Some Game/dxgi.dll", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Home + "/", text, StringComparison.Ordinal);
    }
}
