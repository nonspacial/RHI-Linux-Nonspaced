using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Detection;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// #346: upstream 2.9.5–2.9.6.10 detection fixes checked against RHI Linux through the same entry points the library
/// scan uses. Each test is upstream's own case.
/// </summary>
public sealed class UpstreamDetectionFixesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-upstream-detect-{Guid.NewGuid():N}");

    public UpstreamDetectionFixesTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Exe(string folder, string relative, int kib, ushort machine = 0x8664)
    {
        var path = Path.Combine(folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bytes = new byte[kib * 1024];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(bytes, 0x3C);
        "PE\0\0"u8.ToArray().CopyTo(bytes, 0x80);
        BitConverter.GetBytes(machine).CopyTo(bytes, 0x84);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void HelperProgramsLargerThanTheGame_AreNeverPickedAsItsExe()
    {
        // Upstream 2.9.6.10 db1cf47 (CustomGameFolderTests.LargestGameExe_SkipsHelpers), with the helpers much larger.
        var game = Path.Combine(_root, "Largest");
        var expected = Exe(game, "Game.exe", 10);
        Exe(game, "Small.exe", 5);
        Exe(game, "launcher.exe", 600);
        Exe(game, "unins001.exe", 500);
        Exe(game, "EasyAntiCheat_EOS_Setup.exe", 700);
        Exe(game, "EpicOnlineServicesInstaller.exe", 800);
        Exe(game, "UbisoftConnectInstaller.exe", 900);
        Exe(game, "UnityCrashHandler64.exe", 1000);
        Exe(game, "UE4PrereqSetup_x64.exe", 1100);
        Exe(game, "crashpad_handler.exe", 1200);

        Assert.Equal(expected, DetectionHelpers.FindLikelyExecutable(game));
    }

    [Fact]
    public void OnlyAnUninstaller_IsNoGameExe()
    {
        var game = Path.Combine(_root, "OnlyHelpers");
        Exe(game, "unins000.exe", 10);

        Assert.Null(DetectionHelpers.FindLikelyExecutable(game));
    }

    [Fact]
    public void AGameSeenWhileDownloading_IsNotTakenFor64Bit_AndIsRightOnceItsExeArrives()
    {
        // Upstream 2.9.6.10 e4e6a02: a game first seen while downloading (no exe yet) kept a cached 64-bit for good. RHI
        // Linux keeps no bitness cache: the exe's PE header is read whenever the bitness is needed.
        var folder = Path.Combine(_root, "Downloading");
        Directory.CreateDirectory(folder);
        var game = new DetectedGame { Name = "Downloading", InstallPath = folder, ExecutablePath = Path.Combine(folder, "Game.exe") };

        Assert.Equal(PeArchitecture.Unknown, GameArchitecture.Of(game)); // installs refuse: "RHI cannot tell whether…"

        Exe(folder, "Game.exe", 4, machine: 0x014C);
        Assert.Equal(PeArchitecture.X86, GameArchitecture.Of(game));
    }

    [Fact]
    public void RenamingOneStoresCopy_LeavesTheOtherCopy_AndSurvivesTheNextScan()
    {
        // Upstream 2.9.6.10 b236856 / GameRenameTests: renames and per-game settings were keyed by name + store, so the
        // copy in the other store changed too, and a rename went back to the store's name after a scan when the exe was
        // in a subfolder (Unreal) or the folder was picked by hand. RHI Linux keys a game's library state by its store id
        // (steam:<AppID>, heroic:<app>) or, for other sources, its source and library folder; the name is never the key.
        var steamDir = Directory.CreateDirectory(Path.Combine(_root, "steam", "Game")).FullName;
        var heroicDir = Directory.CreateDirectory(Path.Combine(_root, "heroic", "Game")).FullName;
        var lutrisDir = Directory.CreateDirectory(Path.Combine(_root, "lutris", "Game")).FullName;
        DetectedGame Steam() => new() { Name = "Game", Source = "Steam", SteamAppId = 10, InstallPath = steamDir, LibraryIdentityPath = steamDir,
            ExecutablePath = Path.Combine(steamDir, "Proj", "Binaries", "Win64", "Game-Win64-Shipping.exe") };
        DetectedGame Heroic() => new() { Name = "Game", Source = "Heroic (Epic)", HeroicAppName = "abc", InstallPath = heroicDir, LibraryIdentityPath = heroicDir };
        DetectedGame Lutris() => new() { Name = "Game", Source = "Lutris", InstallPath = lutrisDir, LibraryIdentityPath = lutrisDir,
            ExecutablePath = Path.Combine(lutrisDir, "Proj", "Binaries", "Win64", "Game.exe") };
        var store = new LinuxGameLibraryStore(Path.Combine(_root, "library.json"));
        var state = store.Load();
        state.GameEdits[LinuxGameLibraryStore.GameKey(Steam())] = new LinuxGameEditOverride { DisplayName = "Steam name", Architecture = PeArchitecture.X86 };
        state.GameEdits[LinuxGameLibraryStore.GameKey(Lutris())] = new LinuxGameEditOverride { DisplayName = "Lutris name" };
        store.Save(state);

        // The next scan: new cards, the saved state read again, applied as the library merge does.
        var saved = store.Load();
        var games = new[] { Steam(), Heroic(), Lutris() };
        foreach (var game in games)
        {
            saved.GameEdits.TryGetValue(LinuxGameLibraryStore.GameKey(game), out var edit);
            LinuxGameIdentityService.ApplyDetectedIdentity(game, edit);
        }

        Assert.Equal(["Steam name", "Game", "Lutris name"], games.Select(game => game.DisplayName()));
        Assert.Equal([PeArchitecture.X86, null, null], games.Select(game => game.UserArchitectureOverride));
    }
}
