using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #363 (upstream 2.9.6.3 <c>2d253edc</c>): RTX Encore's ⚙ "Game's Intel files" — Replace (as before) or Keep, which puts the
/// game's own XeSS files back and leaves them alone (Wuthering Waves keeps them by default, from the manifest).
/// </summary>
public sealed partial class RtxEncoreDeploymentServiceTests
{
    private string GameXessCopy(out byte[] gamesXess)
    {
        var plugin = Path.Combine(_bin, "Engine", "Plugins", "XeSS");
        Directory.CreateDirectory(plugin);
        gamesXess = PeVersionReaderTests.BuildVersionedPe("2.1.0.0", "2.1.0.0", extraStrings: [("CompanyName", "Intel Corporation")]);
        var path = Path.Combine(plugin, "libxess.dll");
        File.WriteAllBytes(path, gamesXess);
        return path;
    }

    [Fact]
    public async Task GamesIntelFiles_Keep_PutsTheGamesCopyBack_AndReplace_PutsIntelsOverItAgain()
    {
        var copy = GameXessCopy(out var gamesXess);
        var (xess, bytes) = EncoreXess();
        var service = ServiceWithXess(new EncoreHandler(), xess);
        Assert.False(service.KeepsGameIntelFiles(_game)); // Replace is the default
        Assert.True((await service.InstallAsync(_game)).Success);
        Assert.Equal(bytes["libxess.dll"], File.ReadAllBytes(copy));

        var kept = await service.SetKeepGameIntelFilesAsync(_game, keep: true, gameRunning: false);

        Assert.True(kept.Success, kept.Message);
        Assert.StartsWith(RtxEncoreDeploymentService.IntelKeptMessage, kept.Message, StringComparison.Ordinal);
        Assert.Equal(gamesXess, File.ReadAllBytes(copy));
        Assert.False(File.Exists(copy + ".encore-original"));
        Assert.True(service.KeepsGameIntelFiles(_game));
        Assert.Equal(new RtxEncoreXessStatus(true, 0), service.XessStatus(_game));
        // Update leaves the game's copy alone from now on.
        Assert.False((await service.CheckManagedUpdateAsync(_game)).UpdateAvailable);

        var replaced = await service.SetKeepGameIntelFilesAsync(_game, keep: false, gameRunning: false);

        Assert.True(replaced.Success, replaced.Message);
        Assert.Equal(bytes["libxess.dll"], File.ReadAllBytes(copy));
        Assert.Equal(gamesXess, File.ReadAllBytes(copy + ".encore-original"));
        Assert.True((await service.RemoveAsync(_game)).Success);
        Assert.Equal(gamesXess, File.ReadAllBytes(copy));
    }

    [Fact]
    public async Task GamesIntelFiles_KeepByTheManifest_LeavesTheGamesCopy_AndIsRefusedWhileTheGameRuns()
    {
        var copy = GameXessCopy(out var gamesXess);
        _game.RtxEncoreKeepsGameIntelByManifest = true; // manifest encoreKeepGameIntelFiles (Wuthering Waves)
        var (xess, _) = EncoreXess();
        var service = ServiceWithXess(new EncoreHandler(), xess);

        Assert.True(service.KeepsGameIntelFiles(_game));
        Assert.True((await service.InstallAsync(_game)).Success);
        Assert.Equal(gamesXess, File.ReadAllBytes(copy));
        Assert.False(File.Exists(copy + ".encore-original"));

        var running = await service.SetKeepGameIntelFilesAsync(_game, keep: false, gameRunning: true);
        Assert.Equal(RtxEncoreDeploymentService.IntelGameRunningMessage, running.Message);
        Assert.Equal(gamesXess, File.ReadAllBytes(copy));
        Assert.True(service.KeepsGameIntelFiles(_game)); // nothing saved
    }
}
