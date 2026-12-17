using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// Council r2 (should 7): the custom DLL updater drops a custom DLL the user deleted, and only that. A game folder on a drive
/// that isn't plugged in, a game whose folder moved, and a game in a safe mode launch (its mods set aside, the game's process
/// not up yet, or RHI restarted since) can't tell: the record stays whole, and so does the Wine override.
/// </summary>
public sealed class CustomDllCantTellTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-cdll-canttell-").FullName;
    private readonly LinuxDeploymentRecordStore _records;
    private string Folder => Path.Combine(_root, "Custom", "DLLs");

    public CustomDllCantTellTests()
    {
        _records = new LinuxDeploymentRecordStore(Path.Combine(_root, "deployments.json"));
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(Path.Combine(Folder, "SpecialK64.dll"), CustomDllDeploymentServiceTests.Dll(0x8664, 0x51));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private sealed class NotRunning : IGameRunningProbe
    {
        public bool IsRunning(DetectedGame game) => false;
    }

    private CustomDllDeploymentService Service() => new(_records, new WineDllOverrideService(), Folder,
        new DeploymentJournal(Path.Combine(_root, "journal")), new NotRunning());

    private async Task<(DetectedGame Game, string Placed, string Hive)> InstalledAsync(string name, int? steamAppId = null)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "drive", name, "bin")).FullName;
        var exe = Path.Combine(dir, "Game.exe");
        File.WriteAllBytes(exe, CacheForeignFileRejectionTests.Pe(0x8664, 64 * 1024, 0x11));
        var prefix = Directory.CreateDirectory(Path.Combine(_root, "prefixes", name)).FullName;
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n\n[Software\\\\Wine\\\\Other] 1\n\"x\"=\"y\"\n");
        var game = new DetectedGame
        {
            Name = name, Source = steamAppId is null ? "Manual" : "Steam", SteamAppId = steamAppId, Runner = "Wine", InstallPath = Path.GetDirectoryName(dir)!, ExecutablePath = exe, BinaryDirectory = dir,
            PrefixPath = prefix, GraphicsApi = GraphicsApi.DirectX11,
        };
        Assert.True((await Service().InstallAsync(game, "SpecialK64.dll", "dxgi.dll")).Success);
        return (game, Path.Combine(dir, "dxgi.dll"), File.ReadAllText(Path.Combine(prefix, "user.reg")));
    }

    private void AssertKept(DetectedGame game, string hive)
    {
        var record = Assert.Single(_records.FindAll(game), r => r.Component == ManagedComponentKind.CustomDll);
        Assert.Single(record.Files);
        Assert.Single(record.AdditionalWineOverrides);
        Assert.Equal(hive, File.ReadAllText(Path.Combine(game.PrefixPath!, "user.reg")));
    }

    [Fact]
    public async Task AGameOnADriveThatIsntPluggedIn_KeepsItsRecord()
    {
        var (game, placed, hive) = await InstalledAsync("unplugged");
        var drive = Path.Combine(_root, "drive", "unplugged");
        Directory.Move(drive, drive + ".away"); // the drive is gone

        var pass = await Service().UpdateAllAsync([game]);

        Assert.Equal(0, pass.Dropped);
        AssertKept(game, hive);
        Directory.Move(drive + ".away", drive); // back
        Assert.True(File.Exists(placed));
    }

    [Fact]
    public async Task AGameWhoseFolderMoved_KeepsItsRecord()
    {
        var (game, _, hive) = await InstalledAsync("moved", steamAppId: 4711); // a Steam game: its key doesn't follow the folder
        var moved = Path.Combine(_root, "drive", "moved-elsewhere");
        Directory.Move(Path.Combine(_root, "drive", "moved"), moved);
        File.Delete(Path.Combine(moved, "bin", "dxgi.dll")); // the new place has no copy (Steam put the game there afresh)
        var now = new DetectedGame
        {
            Name = game.Name, Source = game.Source, SteamAppId = game.SteamAppId, Runner = game.Runner, PrefixPath = game.PrefixPath, GraphicsApi = game.GraphicsApi,
            InstallPath = moved, BinaryDirectory = Path.Combine(moved, "bin"), ExecutablePath = Path.Combine(moved, "bin", "Game.exe"),
        };
        Directory.CreateDirectory(Path.Combine(_root, "drive", "moved", "bin")); // the old folder is there again, empty

        var pass = await Service().UpdateAllAsync([now]);

        Assert.Equal(0, pass.Dropped);
        AssertKept(game, hive);
    }

    [Fact]
    public async Task AGameInASafeModeLaunch_BeforeItsProcessIsUp_KeepsItsRecord_AndAfterARestartToo()
    {
        var (game, placed, hive) = await InstalledAsync("safe");
        var journal = LinuxDeploymentRecovery.CreateJournal(new WineDllOverrideService(), Path.Combine(_root, "safe-journal"), _ => false, _records, isGameRunning: _ => false);
        var safeMode = new SafeModeService(journal, _records);
        var (session, refusal) = await safeMode.SetAsideAsync(game, safeMode.Plan(game));
        Assert.Null(refusal);
        Assert.False(File.Exists(placed)); // set aside
        var hiveAside = File.ReadAllText(Path.Combine(game.PrefixPath!, "user.reg"));
        try
        {
            var pass = await Service().UpdateAllAsync([game]); // the game's process isn't up yet
            Assert.Equal(0, pass.Dropped);
            AssertKept(game, hiveAside);

            SafeModeGate.Leave(session!.Folders); // a restart: the set-aside files are still there, the gate isn't
            pass = await Service().UpdateAllAsync([game]);
            Assert.Equal(0, pass.Dropped);
            AssertKept(game, hiveAside);
        }
        finally
        {
            SafeModeGate.Enter(session!.Folders);
            await safeMode.PutBackAsync(session);
        }
        Assert.True(File.Exists(placed));
        AssertKept(game, hive);
    }

    [Fact]
    public async Task ACustomDllTheUserDeleted_IsStillDropped()
    {
        var (game, placed, _) = await InstalledAsync("deleted");
        File.Delete(placed);

        var pass = await Service().UpdateAllAsync([game]);

        Assert.Equal(1, pass.Dropped);
        Assert.DoesNotContain(_records.FindAll(game), r => r.Component == ManagedComponentKind.CustomDll);
    }
}
