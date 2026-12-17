using System.Net;
using Avalonia.LogicalTree;
using System.Text;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Backup;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// Council r2 (Opus F1): after "Don't restore" a restored Custom Addon isn't stuck. The user's own pick in a game's add-on
/// list puts it in once they confirm a dialog that names the file and says it came from a backup: that approves it for that
/// game. Saying no changes nothing. Update All and the background pass stay held (for every other game too), and Settings ›
/// Backup and restore lists what is still waiting, each with its own Approve. The real view model, Addon Manager and holds.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class RestoredAddonPickTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-restored-pick-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static HttpResponseMessage? Catalogue(HttpRequestMessage request)
        => request.RequestUri!.AbsoluteUri == ReShadeAddonManagerService.AddonsIniUrl
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[01]\nPackageName=Generic\nDownloadUrl64=https://example.test/x.addon64\n", Encoding.UTF8) }
            : null;

    private DetectedGame Game(string name, int appId)
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, name, "bin")).FullName;
        File.WriteAllText(Path.Combine(bin, "dxgi.dll"), "ReShade by crosire");
        PeArchitectureDetectorTests.WritePe(Path.Combine(bin, "Game.exe"), 0x8664, 64 * 1024);
        return new DetectedGame
        {
            Name = name, Source = "Steam", SteamAppId = appId, InstallPath = Path.GetDirectoryName(bin)!, BinaryDirectory = bin,
            ExecutablePath = Path.Combine(bin, "Game.exe"), Runner = "Proton", GraphicsApi = GraphicsApi.DirectX11,
        };
    }

    // Avalonia's controls check the thread that first touched its dispatcher: bound to this one (as AddonPickerLayoutTests).
    private static void OwnTheUiThread()
    {
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) return;
        var reset = typeof(Avalonia.Threading.Dispatcher).GetMethod("ResetBeforeUnitTests",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
            ?? throw new InvalidOperationException("Avalonia's Dispatcher.ResetBeforeUnitTests is gone");
        reset.Invoke(null, null);
    }

    private static byte[] AddonBytes(byte marker) => CacheForeignFileRejectionTests.Pe(0x8664, 4096, marker);

    [Fact]
    public async Task DontRestore_ThenTheUsersOwnPick_LetsTheAddOnIn_OnceConfirmed_WhileUpdateAllStaysHeld()
    {
        using var fx = await ViewModelFixture.StartAsync([Game("Picked", 4301), Game("Other", 4302)], httpResponse: Catalogue);
        UiLocalizationService.Apply("en-US");
        var (picked, other) = (fx.Vm.AllLibraryGames.Single(g => g.Name == "Picked"), fx.Vm.AllLibraryGames.Single(g => g.Name == "Other"));
        foreach (var game in new[] { picked, other })
            fx.Records.Upsert(new LinuxDeploymentRecord
            {
                GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.ReShade,
                BinaryDirectory = game.BinaryDirectory!, Version = "6.8.0",
                Files = [new LinuxDeployedFile { Path = Path.Combine(game.BinaryDirectory!, "dxgi.dll"), Sha256 = FileHash.Sha256Hex(Path.Combine(game.BinaryDirectory!, "dxgi.dll")) }],
            });
        var manager = fx.Managed.AddonManagerForTesting;
        var custom = Path.Combine(fx.ConfigDir, "prefs", "custom-addons", "Mine.addon64");
        Directory.CreateDirectory(Path.GetDirectoryName(custom)!);
        // This PC's own copy is in the other game (and its global set); then a restore brings the backup's bytes, held
        File.WriteAllBytes(custom, AddonBytes(50));
        Assert.True((await manager.ApplySelectionAsync(other, ["custom-Mine"])).Success);
        var otherPlaced = Path.Combine(other.BinaryDirectory!, "Mine.addon64");
        var holds = new RestoredCustomDlls(Path.Combine(fx.Root, "state", RestoredCustomDlls.FileName));
        manager.Restored = holds;
        File.WriteAllBytes(custom, AddonBytes(51));
        holds.Mark([(RestoredCustomDlls.AddonSource("Mine.addon64"), FileHash.Sha256Hex(custom))]); // what the restore wrote; then Don't restore
        fx.Vm.SelectedGame = picked;
        var pick = new ShaderAddonSetSelection(ShaderAddonMode.Select, [], ShaderAddonMode.Select, ["custom-Mine"]);
        // No window to ask in (rhi-cli, or none set): nothing restored is approved for the user
        Assert.False((await fx.Vm.ReShadeProfile.ApplyShaderAddonChoicesAsync(pick)).Success);
        Assert.False(File.Exists(Path.Combine(picked.BinaryDirectory!, "Mine.addon64")));
        var asked = new List<(string Title, string Text, string Accept)>();
        var answer = false;
        fx.Vm.ConfirmAsync = (title, text, accept) => { asked.Add((title, text, accept)); return Task.FromResult(answer); };

        // No: nothing changes, nothing is approved, the game's choice isn't saved
        var declined = await fx.Vm.ReShadeProfile.ApplyShaderAddonChoicesAsync(pick);
        Assert.False(declined.Success);
        Assert.Equal(UiLocalizationService.Text("Backup.RestoredPickDeclined"), declined.Message);
        var (title, text, accept) = Assert.Single(asked);
        Assert.Equal("Use an add-on from a backup?", title);
        Assert.Contains("Mine.addon64 came from a backup", text);
        Assert.Contains("Picked", text);
        Assert.Equal("Put it in", accept);
        Assert.False(File.Exists(Path.Combine(picked.BinaryDirectory!, "Mine.addon64")));
        Assert.Equal(["Mine.addon64"], fx.Managed.HeldRestoredAddons(picked, ["custom-Mine"]).Select(h => h.Name));

        // Yes: the user's own pick is the approval, for this game and these bytes
        answer = true;
        var applied = await fx.Vm.ReShadeProfile.ApplyShaderAddonChoicesAsync(pick);
        Assert.True(applied.Success, applied.Message);
        Assert.Equal(AddonBytes(51), File.ReadAllBytes(Path.Combine(picked.BinaryDirectory!, "Mine.addon64")));
        Assert.Empty(fx.Managed.HeldRestoredAddons(picked, ["custom-Mine"]));

        // Update All and the background pass stay held for the other game
        var update = await manager.UpdateAsync(other);
        Assert.False(update.Success);
        Assert.StartsWith(ReShadeAddonManagerService.RestoredHeldPrefix, update.Message, StringComparison.Ordinal);
        Assert.Equal(AddonBytes(50), File.ReadAllBytes(otherPlaced));
        Assert.Equal(ReShadeAddonManagerService.RestoreReviewHolder, (await manager.CheckUpdateAsync(other)).HeldBy);

        // The other game, which already had the add-on picked (this PC's bytes): its own pick, confirmed, puts the backup's in
        fx.Vm.SelectedGame = other;
        var again = await fx.Vm.ReShadeProfile.ApplyShaderAddonChoicesAsync(pick);
        Assert.True(again.Success, again.Message);
        Assert.Contains(asked, a => a.Text.Contains("Put it into Other", StringComparison.Ordinal));
        Assert.Equal(AddonBytes(51), File.ReadAllBytes(otherPlaced));
    }

    [Fact]
    public async Task Settings_ListsWhatStillWaits_AndItsApproveLetsThatOneIn()
    {
        using var fx = await ViewModelFixture.StartAsync([Game("Waiting", 4401)], httpResponse: Catalogue);
        UiLocalizationService.Apply("en-US");
        var game = fx.Vm.AllLibraryGames.Single();
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.ReShade,
            BinaryDirectory = game.BinaryDirectory!, Version = "6.8.0",
            Files = [new LinuxDeployedFile { Path = Path.Combine(game.BinaryDirectory!, "dxgi.dll"), Sha256 = FileHash.Sha256Hex(Path.Combine(game.BinaryDirectory!, "dxgi.dll")) }],
        });
        var manager = fx.Managed.AddonManagerForTesting;
        var custom = Path.Combine(fx.ConfigDir, "prefs", "custom-addons", "Mine.addon64");
        Directory.CreateDirectory(Path.GetDirectoryName(custom)!);
        File.WriteAllBytes(custom, AddonBytes(50));
        Assert.True((await manager.ApplySelectionAsync(game, ["custom-Mine"])).Success);
        var holds = RestoredCustomDlls.ForFolders(fx.Vm.Backup.Folders);
        manager.Restored = holds;
        File.WriteAllBytes(custom, AddonBytes(51));
        holds.Mark([(RestoredCustomDlls.AddonSource("Mine.addon64"), FileHash.Sha256Hex(custom))]);

        // The card lives on the UI thread (a one-thread stand-in, Avalonia's dispatcher bound to it)
        using var ui = new UiThreadStandIn();
        await ui.RunAsync(async () =>
        {
            OwnTheUiThread();
            var card = RHI.Desktop.Views.BackupSettingsCard.WaitingSection(fx.Vm.Backup);
            Assert.False(card.IsVisible);
            await fx.Vm.Backup.LoadWaitingAsync(); // as the card does when Settings opens

            var item = Assert.Single(fx.Vm.Backup.Waiting);
            Assert.Equal("Waiting: Mine.addon64", item.Label);
            Assert.True(card.IsVisible);
            Assert.Equal(["Waiting: Mine.addon64"], card.GetLogicalDescendants().OfType<Avalonia.Controls.TextBlock>().Where(t => t.Name == "BackupWaitingItem").Select(t => t.Text));
            Assert.True(await fx.Vm.Backup.ApproveAsync(item));
            Assert.Empty(fx.Vm.Backup.Waiting);
            Assert.False(card.IsVisible);
            return true;
        });
        Assert.True((await manager.UpdateAsync(game)).Success);
        Assert.Equal(AddonBytes(51), File.ReadAllBytes(Path.Combine(game.BinaryDirectory!, "Mine.addon64")));
    }
}
