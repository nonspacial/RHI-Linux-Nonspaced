using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Views;

/// <summary>
/// The game's ⚙ beside its title (upstream DetailLayoutHost.GameSettings): settings that apply to this game only. #331 (upstream
/// 2.9.6 / 2.9.6.3): Game Overrides is gone and its settings live here, in upstream's groups — Game (name, bitness, Graphics
/// API; Linux: Luma mode), Launching (Install folder, Launch executable, Launch arguments, Block Steam updates; Linux: Wine
/// prefix, HDR on launch, resolution), Overlay and display (Display modes) and Reset (Reset this game's settings). Built in code
/// so tests can build it without a window; the window passes what opens its own dialogs.
/// </summary>
internal static class GameSettingsView
{
    private static string T(string key) => UiLocalizationService.Text(key);

    public sealed record Parts(StackPanel Root, ToggleSwitch? SteamSwitch, GameSettingsGroups Groups);

    /// <summary>What the ⚙'s buttons open (the window's Edit game, Reset install folder and Copy launch profile).</summary>
    public sealed record Actions(Func<Task>? EditGame = null, Func<Task>? ResetFolder = null, Func<Task>? CopyLaunchProfile = null);

    /// <param name="close">Closes the panel.</param>
    public static Parts Build(MainWindowViewModel vm, Action close, Actions? actions = null)
    {
        ArgumentNullException.ThrowIfNull(vm);
        ArgumentNullException.ThrowIfNull(close);
        actions ??= new Actions();
        var root = new StackPanel { Spacing = 14, Margin = new Thickness(4), MaxWidth = 520, Name = "GameSettingsPanel", DataContext = vm };
        root.Children.Add(new TextBlock { Text = vm.GameSettingsTitle, FontSize = 16, FontWeight = FontWeight.SemiBold });
        root.Children.Add(new TextBlock { Text = T("Gs.Intro"), Classes = { "muted" }, TextWrapping = TextWrapping.Wrap });
        var groups = new GameSettingsGroups { DataContext = vm };
        root.Children.Add(groups);

        // Buttons that open a dialog close the ⚙ first (one dialog at a time, as upstream's runAfterClose).
        void Wire(string name, Func<Task>? open)
        {
            var button = groups.Named<Button>(name);
            if (open is null) { button.IsVisible = false; return; }
            button.Click += (_, _) =>
            {
                close();
                RHI.Desktop.Diagnostics.UiExceptionGuard.Forget(open(), "game-settings");
            };
        }
        Wire("GameSettingsEditName", actions.EditGame);
        Wire("GameSettingsChangeFolder", actions.EditGame);
        Wire("GameSettingsChangeExe", actions.EditGame);
        Wire("GameSettingsResetFolder", actions.ResetFolder);
        var copy = groups.Named<Button>("GameSettingsCopyLaunchProfile");
        if (actions.CopyLaunchProfile is { } copyProfile)
            copy.Click += (_, _) => RHI.Desktop.Diagnostics.UiExceptionGuard.Forget(copyProfile(), "game-settings");
        else copy.IsVisible = false;
        // The launch arguments save when the box loses focus (upstream), as Enter does.
        groups.Named<TextBox>("GameSettingsLaunchArguments").LostFocus += (_, _) => vm.LaunchArguments.Commit();
        groups.Named<ResolutionToggleRow>("GameSettingsResolution").DataContext = vm.Runtime;
        if (vm.SelectedGame is { } bitnessGame) AddBitness(groups.Named<StackPanel>("GameSettingsBitnessRow"), vm, bitnessGame);

        ToggleSwitch? steam = null;
        if (vm.GameSettingsHasSteamRow)
        {
            steam = new ToggleSwitch
            {
                Name = "BlockSteamUpdatesSwitch", IsChecked = vm.SteamUpdatesBlocked, OnContent = T("Ini.On"), OffContent = T("Ini.Off")
            };
            var status = new TextBlock
            {
                Name = "SteamUpdateBlockStatus", Text = vm.SteamUpdateBlockStatus, FontSize = 12, Classes = { "secondary" },
                TextWrapping = TextWrapping.Wrap, IsVisible = vm.SteamUpdateBlockStatus.Length > 0
            };
            var syncing = false;
            steam.IsCheckedChanged += async (_, _) =>
            {
                if (syncing) return;
                steam.IsEnabled = false; // the password prompt may be open
                try { await vm.SetSteamUpdatesBlockedAsync(steam.IsChecked == true); }
                finally
                {
                    steam.IsEnabled = true;
                    syncing = true;
                    try { steam.IsChecked = vm.SteamUpdatesBlocked; } // a refused change springs back
                    finally { syncing = false; }
                    status.Text = vm.SteamUpdateBlockStatus;
                    status.IsVisible = status.Text.Length > 0;
                }
            };
            // Upstream 2.9.6: Block Steam updates is the last row of Launching.
            groups.Group("GsLaunching").Children.Add(Row(T("Steam.BlockUpdates"), T("Steam.BlockUpdatesTip"), steam, status));
        }

        // w14/display-modes (#311, upstream 2.9.3 AddDisplayModeRow): Display modes · Choose… opens the game's display mode
        // settings; upstream 2.9.6 puts it in Overlay and display.
        var overlay = groups.Group("GsOverlay");
        if (vm.GameSettingsHasDisplayModesRow && vm.SelectedGame is { } dmGame && vm.DisplayModes.OpenGameSettings is { } openDisplayModes)
        {
            var choose = new Button { Name = "GameSettingsDisplayModes", Classes = { "rhi" }, Content = T("Dm.GsChoose") };
            choose.Click += (_, _) =>
            {
                close();
                // w15 review S4 audit: the selected game now (a save in this ⚙ replaces the instance it opened with).
                _ = openDisplayModes(vm.SelectedGame ?? dmGame);
            };
            overlay.Children.Add(Row(T("Dm.CardTitle"), vm.DisplayModes.Enabled
                ? UiLocalizationService.Format("Dm.GsDesc", vm.DisplayModes.ActiveModeName(dmGame)) : T("Dm.GsDescOff"), choose));
        }
        // Upstream's other row there, RHI overlay, is not on Linux: the group shows while it has a row.
        groups.Named<Border>("GsOverlayCard").IsVisible = overlay.Children.Count > 1;

        // w14/layouts-a (#304): Remove from RHI is in the Management section, as upstream.
        return new Parts(root, steam, groups);
    }

    /// <summary>
    /// #331 (upstream 2.9.6 AddIdentityRows › Bitness): Automatic / 32-bit / 64-bit, the game's own choice selected, and the
    /// bitness RHI detects without one under it. A pick is saved as Edit game's; a refused one (components installed) springs
    /// back, and the status line says why.
    /// </summary>
    internal static ComboBox AddBitness(StackPanel row, MainWindowViewModel vm, RHI.Core.Models.DetectedGame game)
    {
        var values = OptionLists.Bitness.Values;
        var combo = new ComboBox
        {
            ItemsSource = OptionLists.Bitness.Items, SelectedIndex = Math.Max(0, values.ToList().IndexOf(game.UserArchitectureOverride)),
            Width = 200, HorizontalAlignment = HorizontalAlignment.Left, Name = "GameSettingsBitness"
        };
        Avalonia.Automation.AutomationProperties.SetName(combo, T("Gs.Bitness"));
        var detected = RHI.Core.Services.GameArchitecture.With(game, null);
        var hint = new TextBlock
        {
            Text = UiLocalizationService.Format("Gs.BitnessDetected", detected is RHI.Core.Models.PeArchitecture.X86 or RHI.Core.Models.PeArchitecture.X64
                ? OptionLists.Bitness.Display(detected) : T("Gs.BitnessUnknown")),
            TextWrapping = TextWrapping.Wrap, Classes = { "cogHelp" }, Name = "GameSettingsBitnessDetected"
        };
        var syncing = false;
        // w15 review S4 (as S1): what this choice last saved. A save refreshes the library and replaces the game instance
        // captured when the ⚙ opened, so that instance can't say what is saved now.
        var lastSaved = game.UserArchitectureOverride;
        combo.SelectionChanged += async (_, _) =>
        {
            if (syncing || combo.SelectedIndex < 0) return;
            var picked = values[combo.SelectedIndex];
            if (picked == lastSaved) return;
            combo.IsEnabled = false;
            try
            {
                var (saved, message) = await vm.ManualGames.SaveBitnessAsync(picked);
                if (message.Length > 0) vm.StatusText = message;
                if (saved) lastSaved = picked;
                else
                {
                    syncing = true;
                    try { combo.SelectedIndex = Math.Max(0, values.ToList().IndexOf(lastSaved)); }
                    finally { syncing = false; }
                }
            }
            finally { combo.IsEnabled = true; }
        };
        row.Children.Add(combo);
        row.Children.Add(hint);
        return combo;
    }

    // Upstream's AddGameSettingRow: label and description on the left, the control on the right.
    private static Grid Row(string label, string description, Control control, Control? below = null)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16 };
        var text = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Classes = { "cogLabel" } });
        text.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, Classes = { "cogHelp" } });
        if (below is not null) text.Children.Add(below);
        grid.Children.Add(text);
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return grid;
    }
}
