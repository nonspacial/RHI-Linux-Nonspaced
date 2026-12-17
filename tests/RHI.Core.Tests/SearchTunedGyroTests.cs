using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.Tune;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// Council r1 (upstream 2.9.6.10 GetInstalledSearchTags): the search box finds a tuned game by "Tuned" (from the Tune ledger,
/// a launch-only preset's too) and a game with Gyro4All by "Gyro4All"; Untune and a removal take the word away again.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class SearchTunedGyroTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-search-tags-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static async Task<string[]> SearchAsync(ViewModelFixture fx, string text)
    {
        fx.Vm.SearchText = text;
        await fx.Vm.SearchApplied;
        return fx.Vm.Games.Select(row => row.Name).Order().ToArray();
    }

    [Fact]
    public async Task Tuned_AndGyro4All_FindTheirGames_AndTheWordGoesWithTheChange()
    {
        UiLocalizationService.Apply("en-US");
        DetectedGame Make(string name)
        {
            var folder = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
            File.WriteAllText(Path.Combine(folder, name + ".exe"), "MZ");
            return new DetectedGame { Name = name, Source = "Manual", InstallPath = folder, BinaryDirectory = folder, ExecutablePath = Path.Combine(folder, name + ".exe"), Runner = "Proton" };
        }
        using var fx = await ViewModelFixture.StartAsync([Make("Alpha"), Make("Bravo"), Make("Charlie")]);
        var tuned = fx.Vm.AllLibraryGames.Single(g => g.Name == "Alpha");
        var gyro = fx.Vm.AllLibraryGames.Single(g => g.Name == "Bravo");
        // A launch-only preset: one NVIDIA launch setting is all it changed
        fx.Vm.TunePresets.SetGameState(LinuxGameLibraryStore.GameKey(tuned), new TunedGameState
        {
            PresetId = "t1", PresetName = "Launch", TunedUtc = DateTime.UtcNow,
            Entries = [new TuneEntry { Kind = TuneEntryKind.Nvidia, Id = "fps", State = TuneEntryState.Done }],
        });
        var dll = Path.Combine(gyro.InstallPath, "winmm.dll");
        File.WriteAllText(dll, "Gyro4All");
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(gyro), GameName = gyro.Name, Component = ManagedComponentKind.Gyro4All, BinaryDirectory = gyro.InstallPath,
            Files = [new() { Path = dll, Sha256 = RHI.Core.Deployment.FileHash.Sha256Hex(dll) }],
        });

        Assert.Equal(["Alpha"], await SearchAsync(fx, "Tuned"));
        Assert.Equal(["Bravo"], await SearchAsync(fx, "Gyro4All"));

        // Untuned since (another window's Untune, the start's clean-up): the word goes at once
        fx.Vm.TunePresets.ClearGame(LinuxGameLibraryStore.GameKey(tuned));
        await SearchAsync(fx, "");
        Assert.Empty(await SearchAsync(fx, "Tuned"));
    }
}
