using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #358 (upstream 2.9.5 <c>36edb205</c>, issue #138): an Unreal game owned on Steam and Game Pass has both a <c>Windows</c>
/// and a <c>WinGDK</c> config folder when both copies ran in one Wine prefix. Each copy's Engine.ini edits (UE-Extended's
/// keys, RenoDX's LUT key, Luma's settings) go to its own store's folder: Game Pass uses WinGDK only, every other store
/// Windows, then WindowsNoEditor, then WinGDK.
/// </summary>
public sealed class EngineIniStoreFolderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rhi-engine-ini-store-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private DetectedGame Game(bool gamePass, params string[] platformFolders)
    {
        var prefix = Path.Combine(_root, "pfx");
        foreach (var folder in platformFolders)
            Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "users", "steamuser", "AppData", "Local", "Hela", "Saved", "Config", folder));
        var bin = Path.Combine(_root, "game", "Hela", "Binaries", "Win64");
        Directory.CreateDirectory(bin);
        var exe = Path.Combine(bin, "Hela-Win64-Shipping.exe");
        PeArchitectureDetectorTests.WritePe(exe, 0x8664);
        return new DetectedGame
        {
            Name = "Hela", InstallPath = Path.Combine(_root, "game"), BinaryDirectory = bin, ExecutablePath = exe, PrefixPath = prefix,
            Runner = "Proton", EngineHint = "Unreal Engine 5",
            XboxPackage = gamePass ? new XboxPackageInfo("9HELA", "Xbox", null, null) : null
        };
    }

    private static string Folder(string? engineIni) => Path.GetFileName(Path.GetDirectoryName(engineIni))!;

    [Fact]
    public void SteamCopy_UsesWindows_EvenWhenTheGamePassCopysWinGdkIsThere()
        => Assert.Equal("Windows", Folder(RenoDxEngineIni.ResolvePath(Game(gamePass: false, "WinGDK", "Windows"))));

    [Fact]
    public void GamePassCopy_UsesWinGdk_EvenWhenTheSteamCopysWindowsIsThere()
        => Assert.Equal("WinGDK", Folder(RenoDxEngineIni.ResolvePath(Game(gamePass: true, "Windows", "WinGDK"))));

    [Fact]
    public void GamePassCopy_NeverTakesTheOtherStoresFolder()
        => Assert.Null(RenoDxEngineIni.ResolvePath(Game(gamePass: true, "Windows", "WindowsNoEditor")));

    [Fact]
    public void SteamCopy_FallsBackToWindowsNoEditor_ThenWinGdk()
    {
        Assert.Equal("WindowsNoEditor", Folder(RenoDxEngineIni.ResolvePath(Game(gamePass: false, "WinGDK", "WindowsNoEditor"))));
        Directory.Delete(Path.Combine(_root, "pfx"), true);
        Assert.Equal("WinGDK", Folder(RenoDxEngineIni.ResolvePath(Game(gamePass: false, "WinGDK"))));
    }

    [Fact]
    public void MyGamesFolder_FollowsTheStoreToo()
    {
        var game = Game(gamePass: false);
        foreach (var folder in new[] { "WinGDK", "Windows" })
            Directory.CreateDirectory(Path.Combine(game.PrefixPath!, "drive_c", "users", "steamuser", "Documents", "My Games", "Hela", "Saved", "Config", folder));
        Assert.Equal("Windows", Folder(RenoDxEngineIni.ResolvePath(game)));
        game.XboxPackage = new XboxPackageInfo("9HELA", "Xbox", null, null);
        Assert.Equal("WinGDK", Folder(RenoDxEngineIni.ResolvePath(game)));
    }
}
