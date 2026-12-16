using Avalonia.Controls;
using Avalonia.Input;
using RHI.Core.Models;
using RHI.Desktop.ViewModels;
using RHI.Desktop.Views;
using RHI.Platform.Linux.Overlay;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// w15/overlay (#315): the overlay's settings (upstream's names and defaults), the per-game off switch in the game's ⚙ (saved in
/// the library file by the game's key, adopted with the game's older keys, put back on by Reset this game's settings), and
/// Settings' status line and key box (a key on its own is refused, Backspace puts back the default).
/// </summary>
public sealed class OverlaySettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-overlay-settings-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private DetectedGame Game(string name) => new()
    {
        Name = name, InstallPath = Directory.CreateDirectory(Path.Combine(_root, name)).FullName, Source = "Steam",
        Runner = "Proton", GraphicsApi = GraphicsApi.DirectX12,
    };

    [Fact]
    public void Settings_HaveUpstreamsNamesAndDefaults_WithLinuxsKey_AndABadKeyGoesBackToIt()
    {
        var defaults = new LinuxAppSettings();
        Assert.False(defaults.RhiOverlayOn);
        Assert.Equal("71,1,0,1", defaults.RhiOverlayHotkey); // Ctrl + Alt + G
        Assert.True(defaults.RhiOverlayController);
        Assert.False(defaults.RhiOverlayPauseGame);
        var json = System.Text.Json.JsonSerializer.Serialize(defaults);
        foreach (var name in new[] { "RhiOverlayOn", "RhiOverlayHotkey", "RhiOverlayController", "RhiOverlayPauseGame" }) Assert.Contains($"\"{name}\"", json);
        Assert.Equal("71,1,0,1", new LinuxAppSettings { RhiOverlayHotkey = "nonsense" }.Normalize().RhiOverlayHotkey);
        Assert.Equal("79,1,0,1", new LinuxAppSettings { RhiOverlayHotkey = " 79, 1, 0, 1 " }.Normalize().RhiOverlayHotkey);
    }

    [Fact]
    public async Task PerGameSwitch_IsSavedByTheGamesKey_ShownInTheCog_AndResetTurnsItBackOn()
    {
        using var fx = await ViewModelFixture.StartAsync([Game("Quiet Game"), Game("Other Game")]);
        var game = fx.Vm.AllLibraryGames.Single(g => g.Name == "Quiet Game");
        var other = fx.Vm.AllLibraryGames.Single(g => g.Name == "Other Game");
        fx.Vm.SelectedGame = game;
        Assert.False(fx.Vm.IsOverlayDisabled(game));
        Assert.False(fx.Vm.AnyOverlayDisabled);
        var raised = 0;
        fx.Vm.Overlay.SettingChanged += () => raised++;

        // The ⚙'s row: On, flipped off for the selected game
        var row = GameSettingsView.OverlayRow(fx.Vm, game);
        var toggle = Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(row).OfType<ToggleSwitch>().Single();
        Assert.True(toggle.IsChecked);
        toggle.IsChecked = false;
        Assert.True(fx.Vm.IsOverlayDisabled(game));
        Assert.False(fx.Vm.IsOverlayDisabled(other));
        Assert.True(fx.Vm.AnyOverlayDisabled);
        Assert.Equal(1, raised); // the window looks at passthrough again

        // No game selected when it is flipped (fix round 1, C12): nothing is saved, not even for the game the ⚙ opened with
        fx.Vm.SelectedGame = null;
        toggle.IsChecked = true;
        Assert.True(fx.Vm.IsOverlayDisabled(game));
        Assert.False(toggle.IsChecked); // the switch went back
        Assert.Equal(1, raised);
        fx.Vm.SelectedGame = game;

        // On disk, under the game's library key
        var saved = new LinuxGameLibraryStore(Path.Combine(fx.DataDir, "game-library.json")).Load();
        Assert.Contains(LinuxGameLibraryStore.GameKey(game), saved.OverlayDisabledGames!);

        // Reset this game's settings: the overlay is on again, and the status line says so
        var line = await fx.Vm.ResetOverridesCoreAsync(game);
        Assert.Contains("RHI overlay (on again)", line);
        Assert.False(fx.Vm.IsOverlayDisabled(game));
        Assert.Null(new LinuxGameLibraryStore(Path.Combine(fx.DataDir, "game-library.json")).Load().OverlayDisabledGames);
    }

    [Fact]
    public void PerGameSwitch_FollowsTheGameToItsNewKey()
    {
        var game = new DetectedGame { Name = "Moved", Source = "Manual", InstallPath = "/games/new/Moved" };
        var oldKey = LinuxGameLibraryStore.LegacyGameKey(game);
        var state = new LinuxGameLibraryState { OverlayDisabledGames = new(StringComparer.OrdinalIgnoreCase) { oldKey } }.Normalize();
        Assert.True(state.AdoptOlderKeys(game));
        Assert.Contains(LinuxGameLibraryStore.GameKey(game), state.OverlayDisabledGames!);
        Assert.DoesNotContain(oldKey, state.OverlayDisabledGames!);
    }

    [Fact]
    public void Status_SaysOff_Held_OrWhyTheKeyWasRefused()
    {
        var state = new RhiOverlayState();
        var off = new LinuxAppSettings();
        Assert.Equal("The overlay is off.", state.StatusFor(off, out var warn));
        Assert.False(warn);
        var on = new LinuxAppSettings { RhiOverlayOn = true };
        state.KeyActive = true;
        state.Result = new ShortcutResult(true, ShortcutRefusal.None, ShortcutVia.Portal, "Ctrl+Alt+O");
        Assert.Equal("Press Ctrl+Alt+O in a game to open the overlay.", state.StatusFor(on, out warn)); // the desktop's key
        Assert.False(warn);
        state.KeyActive = false;
        state.Result = ShortcutResult.Refused(ShortcutRefusal.Taken, ShortcutVia.KGlobalAccel);
        Assert.StartsWith("Another program is using Ctrl + Alt + G. Pick a different key.", state.StatusFor(on, out warn));
        Assert.True(warn);
        Assert.Contains("controller", state.StatusFor(on, out _)); // the chord still works
        state.Result = ShortcutResult.Refused(ShortcutRefusal.NoDesktopSupport, ShortcutVia.None);
        Assert.Contains("no GlobalShortcuts portal", state.StatusFor(on, out _));
    }

    [Fact]
    public void KeyBox_RefusesAKeyOnItsOwn_TakesOneWithAltOrCtrl_AndBackspacePutsBackTheDefault()
    {
        var settings = new LinuxAppSettings { RhiOverlayOn = true, RhiOverlayHotkey = "79,1,0,1" };
        var card = new RhiOverlaySettingsCard(settings, new RhiOverlayState(), null);
        var changes = 0;
        card.Changed += () => changes++;
        var box = Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(card.Control).OfType<TextBox>().Single(t => t.Name == "RhiOverlayHotkey");
        var status = Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(card.Control).OfType<TextBlock>().Single(t => t.Name == "RhiOverlayStatus");
        Assert.Equal("Ctrl + Alt + O", box.Text);

        void Press(Key key, KeyModifiers mods) => box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = mods, Source = box });
        Press(Key.F, KeyModifiers.None);
        Assert.Equal("79,1,0,1", card.Hotkey);
        Assert.Equal(0, changes);
        Assert.StartsWith("Use the key with Ctrl or Alt", status.Text);
        Press(Key.F, KeyModifiers.Shift);  // Shift + a letter: refused too
        Assert.Equal("79,1,0,1", card.Hotkey);
        Press(Key.F8, KeyModifiers.Shift); // Shift + an F key: fine
        Assert.Equal("119,0,1,0", card.Hotkey);
        Press(Key.OemTilde, KeyModifiers.Control);
        Assert.Equal("192,1,0,0", card.Hotkey);
        Assert.Equal("Ctrl + `", box.Text);
        Press(Key.OemTilde, KeyModifiers.Alt);    // upstream's Alt + `, still a key anyone can pick
        Assert.Equal("192,0,0,1", card.Hotkey);
        Press(Key.Back, KeyModifiers.None);
        Assert.Equal("71,1,0,1", card.Hotkey);    // the default, Ctrl + Alt + G
        Assert.Equal("Ctrl + Alt + G", box.Text);
        Assert.Equal(4, changes);

        var written = new LinuxAppSettings();
        card.WriteTo(written);
        Assert.True(written.RhiOverlayOn);
        Assert.Equal("71,1,0,1", written.RhiOverlayHotkey);
        card.Reset(new LinuxAppSettings());
        card.WriteTo(written);
        Assert.False(written.RhiOverlayOn);
    }
}
