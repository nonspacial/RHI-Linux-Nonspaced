using RHI.Core.Models;
using RHI.Desktop.Tune;
using RHI.Platform.Linux.Hdr;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// Council r1 (blocker 2): Tune's pre-Tune copies live in RHI's data folder, so a data move (copy, then the old place deleted)
/// must keep every copy the ledger names, and Untune must still put the game's own DLL back.
/// </summary>
public sealed partial class TuneDesktopTests
{
    // A data move of the whole fixture (config and data), then RHI started in the new place and its start's clean-up done.
    private async Task<ViewModelFixture> MovedAsync(ViewModelFixture fx, DetectedGame game, string name)
    {
        ViewModelFixture.MoveRootTo(fx, Path.Combine(_root, name));
        try
        {
            var moved = await StartAsync(game, NvidiaGpuFacts.None);
            Assert.True(await moved.Vm.TuneBackupsCleaned); // every copy is where the ledger says
            return moved;
        }
        finally { ViewModelFixture.ForgetNextRoot(); }
    }

    private static byte[] Sha(byte[] bytes) => System.Security.Cryptography.SHA256.HashData(bytes);

    [Fact]
    public async Task CouncilR1_ADataMoveEachWayWithDeletion_KeepsThePreTuneCopies_AndUntuneBringsTheOriginalBack()
    {
        var game = Game("Moved Twice");
        var target = Path.Combine(game.InstallPath!, "nvngx_dlss.dll");
        var original = File.ReadAllBytes(target);
        var fx = await StartAsync(game, NvidiaGpuFacts.None);
        try
        {
            game = fx.Vm.SelectedGame!;
            var preset = new TunePreset { Id = "t1", Name = "SR", DlssSr = "9.9.9" };
            Assert.Empty((await fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset)))!.Failed);
            Assert.NotEqual(original, File.ReadAllBytes(target)); // swapped for real
            Assert.All(OnDisk(fx, game)!.Entries.SelectMany(e => e.Files), f => Assert.False(Path.IsPathRooted(f.PreCopy), f.PreCopy));

            fx = await MovedAsync(fx, game, "moved-to-data-folder");
            fx = await MovedAsync(fx, game, "moved-back-to-user-folders");
            game = fx.Vm.SelectedGame!;
            Assert.NotEmpty(BackupFiles(fx));
            var untuned = await fx.Vm.UntuneWithGateAsync(game);

            Assert.Empty(untuned!.Failed);
            Assert.Equal(Sha(original), Sha(File.ReadAllBytes(target)));
            Assert.Null(fx.Vm.TunedStateFor(game));
        }
        finally { fx.Dispose(); }
    }

    // An entry a build before the fix wrote: PreCopy absolute, in the data folder RHI moved from (its copy came along).
    private static TunedGameState WithOldPlace(ViewModelFixture fx, DetectedGame game, string oldPlace)
    {
        var st = OnDisk(fx, game)!;
        foreach (var file in st.Entries.SelectMany(e => e.Files))
        {
            var old = Path.Combine(oldPlace, "tune-backups", file.PreCopy);
            Directory.CreateDirectory(Path.GetDirectoryName(old)!);
            File.Copy(Path.Combine(fx.DataDir, "tune-backups", file.PreCopy), old);
            file.PreCopy = old;
        }
        return st;
    }

    [Fact]
    public async Task CouncilR1_AnAbsoluteEntryFromAnOlderBuild_IsVerifiedAndMadeRelative_SoTheOldPlaceCanGo()
    {
        var game = Game("Older Ledger");
        var target = Path.Combine(game.InstallPath!, "nvngx_dlss.dll");
        var original = File.ReadAllBytes(target);
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        var preset = new TunePreset { Id = "t1", Name = "SR", DlssSr = "9.9.9" };
        Assert.Empty((await fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset)))!.Failed);
        var oldPlace = Path.Combine(_root, "old-data-folder");
        Restart(fx, game, WithOldPlace(fx, game, oldPlace));

        Assert.True(await fx.Vm.CleanTuneBackupsForTestingAsync());
        Directory.Delete(oldPlace, recursive: true); // the data move's old folders go after the start

        Assert.All(OnDisk(fx, game)!.Entries.SelectMany(e => e.Files), f => Assert.False(Path.IsPathRooted(f.PreCopy), f.PreCopy));
        var untuned = await fx.Vm.UntuneWithGateAsync(game);
        Assert.Empty(untuned!.Failed);
        Assert.Equal(Sha(original), Sha(File.ReadAllBytes(target)));
    }

    [Fact]
    public async Task CouncilR1_AnAbsoluteEntryWhoseCopyHereCannotBeVerified_DeletesNothing_AndKeepsTheOldPlace()
    {
        var game = Game("Unverified");
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        var preset = new TunePreset { Id = "t1", Name = "SR", DlssSr = "9.9.9" };
        Assert.Empty((await fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset)))!.Failed);
        var oldPlace = Path.Combine(_root, "old-data-folder");
        var st = WithOldPlace(fx, game, oldPlace);
        Restart(fx, game, st);
        var here = BackupFiles(fx).Single();
        File.WriteAllText(here, "not the bytes it was taken with");
        var orphan = Path.Combine(fx.DataDir, "tune-backups", "0123456789abcdef", "orphan.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(orphan)!);
        File.WriteAllText(orphan, "no entry names it");

        Assert.False(await fx.Vm.CleanTuneBackupsForTestingAsync()); // the data move keeps its old folders

        Assert.True(File.Exists(orphan)); // nothing is deleted
        Assert.True(File.Exists(here));
        var oldCopy = st.Entries.SelectMany(e => e.Files).Single().PreCopy;
        Assert.True(File.Exists(oldCopy));
        Assert.Equal(oldCopy, OnDisk(fx, game)!.Entries.SelectMany(e => e.Files).Single().PreCopy); // left as it was
    }
}
