using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Launch.LauncherOptions;

namespace RHI.Desktop.Views;

/// <summary>
/// The game's ⚙ beside its title (upstream DetailLayoutHost.GameSettings): settings that apply to this game only. #331 (upstream
/// 2.9.6 / 2.9.6.3): Game Overrides is gone and its settings live here, in upstream's groups — Game (name, bitness, Graphics
/// API; Linux: Luma mode), Launching (Install folder, Launch executable, Launch arguments, Block Steam updates; Linux: Wine
/// prefix, HDR on launch, resolution), Overlay and display (RHI overlay, Display modes) and Reset (Reset this game's settings). Built in code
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
        if (vm.SelectedGame is { } overlayGame) overlay.Children.Add(OverlayRow(vm, overlayGame));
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
        // The group shows while it has a row (every game has the RHI overlay row).
        groups.Named<Border>("GsOverlayCard").IsVisible = overlay.Children.Count > 1;

        // #365 (upstream 2.9.6.6): Controller › Gyro4All; the group shows for a game Gyro4All can go into (or has).
        groups.Named<Border>("GsControllerCard").IsVisible = AddGyro4All(groups.Group("GsController"), vm, close);

        // w14/layouts-a (#304): Remove from RHI is in the Management section, as upstream.
        return new Parts(root, steam, groups);
    }

    /// <summary>
    /// #365 (upstream 2.9.6.6 Gyro4All row): status, the DLL name, Install / Update / Remove / Manage with RHI, the games
    /// list, the old Visual C++ runtime rename, and on Linux whether Steam Input may hold the gyro. False when it can't apply.
    /// </summary>
    internal static bool AddGyro4All(StackPanel group, MainWindowViewModel vm, Action close)
    {
        var state = vm.Gyro4All.StateFor(vm.SelectedGame);
        if (!state.Applies && !state.Installed)
        {
            if (state.RefusalKind == RHI.Platform.Linux.Deployment.Gyro4AllRefusal.AntiCheat && state.Refusal is { } refusal) // code review R8: by kind
            {
                group.Children.Add(Row("Gyro4All", UiLocalizationService.Present(refusal), new TextBlock()));
                return true;
            }
            return false;
        }
        var status = state.Installed
            ? UiLocalizationService.Format("Gyro.Installed", state.Version ?? "?") + " · " + state.Name
            : state.Manual is { } manual ? UiLocalizationService.Format("Gyro.HandInstalled", manual.Version ?? "?", manual.Name)
            : T("Gyro.NotInstalled");
        var names = new ComboBox
        {
            ItemsSource = RHI.Platform.Linux.Deployment.Gyro4AllDeploymentService.InstallNames, SelectedIndex = 0, MinWidth = 150,
            Name = "Gyro4AllName", IsEnabled = !state.Installed && state.Manual is null
        };
        if (state.Name is { } installedName) names.SelectedItem = installedName;
        ToolTip.SetTip(names, T("Gyro.NameTip"));
        var buttons = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
        Button Make(string name, string content, string tip, Func<Task<bool>> run, bool visible, bool danger = false)
        {
            var button = new Button { Name = name, Classes = { "rhi" }, Content = content, IsVisible = visible, Padding = new Thickness(12, 6) };
            if (danger) button.Classes.Add("remove");
            ToolTip.SetTip(button, tip);
            button.Click += (_, _) => RHI.Desktop.Diagnostics.UiExceptionGuard.Forget(Go(), name);
            async Task Go()
            {
                button.IsEnabled = false;
                try { if (await run()) close(); }
                finally { button.IsEnabled = true; }
            }
            buttons.Children.Add(button);
            return button;
        }
        Make("Gyro4AllInstall", T("Vm.Install"), T("Gyro.InstallTip"), () => vm.Gyro4All.InstallAsync(vm, names.SelectedItem as string ?? "winmm.dll"),
            !state.Installed && state.Manual is null);
        Make("Gyro4AllAdopt", T("Gyro.Manage"), T("Gyro.ManageTip"), () => vm.Gyro4All.AdoptAsync(vm), !state.Installed && state.Manual is not null);
        Make("Gyro4AllUpdate", T("Vm.Update"), T("Gyro.UpdateTip"), () => vm.Gyro4All.UpdateAsync(vm), state.Installed);
        Make("Gyro4AllRemove", T("Vm.Remove"), T("Gyro.RemoveTip"), () => vm.Gyro4All.RemoveAsync(vm), state.Installed, danger: true);
        var games = new Button { Name = "Gyro4AllGames", Classes = { "rhi" }, Content = T("Gyro.GamesList"), Padding = new Thickness(12, 6) };
        ToolTip.SetTip(games, T("Gyro.GamesListTip"));
        games.Click += (_, _) => vm.OpenWebLink(RHI.Platform.Linux.Deployment.Gyro4AllDeploymentService.GamesUrl);
        buttons.Children.Add(games);

        var below = new StackPanel { Spacing = 6 };
        below.Children.Add(new TextBlock { Text = status, Classes = { "installedText" }, TextWrapping = TextWrapping.Wrap, Name = "Gyro4AllStatus" });
        below.Children.Add(names);
        below.Children.Add(buttons);
        // The game's old Visual C++ runtime (upstream: Alan Wake 2): renamed on request, put back on removal.
        if (state.Installed && state.Runtimes is { Old.Count: > 0 } runtimes)
        {
            var list = string.Join(", ", runtimes.Old.Select(o => $"{o.Name} {o.Version}"));
            below.Children.Add(new TextBlock
            {
                Text = UiLocalizationService.Format(runtimes.SystemOk ? "Gyro.RuntimeOld" : "Gyro.RuntimeOldSystemToo", list),
                Classes = { "warningText" }, TextWrapping = TextWrapping.Wrap, Name = "Gyro4AllRuntime"
            });
            if (runtimes.SystemOk)
            {
                var rename = new Button { Name = "Gyro4AllRename", Classes = { "rhi" }, Content = T("Gyro.Rename"), Padding = new Thickness(12, 6), HorizontalAlignment = HorizontalAlignment.Left };
                ToolTip.SetTip(rename, T("Gyro.RenameTip"));
                rename.Click += (_, _) => RHI.Desktop.Diagnostics.UiExceptionGuard.Forget(Rename(), "gyro4all-runtimes");
                async Task Rename() { if (await vm.Gyro4All.RenameRuntimesAsync(vm)) close(); }
                below.Children.Add(rename);
            }
        }
        // Linux: Steam Input takes the controller (and its gyro) for a Steam game unless it is off for the game.
        if (state.SteamInput is SteamInputState.OnOrDefault or SteamInputState.Unknown)
            below.Children.Add(new TextBlock { Text = T("Gyro.SteamInputOn"), Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, Name = "Gyro4AllSteamInput" });
        else if (state.SteamInput == SteamInputState.Off)
            below.Children.Add(new TextBlock { Text = T("Gyro.SteamInputOff"), Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, Name = "Gyro4AllSteamInput" });
        group.Children.Add(Row("Gyro4All", T("Gyro.Description"), new TextBlock(), below));
        return true;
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

    /// <summary>
    /// w15/overlay (#315, upstream 2.9.6 AddOverlayRow): the RHI overlay On / Off for this game, first in Overlay and display.
    /// Off: the key and the controller chord go to the game (passthrough). The switch acts on the game selected when it is
    /// flipped (a save replaces the instance the ⚙ opened with), and nothing when no game is selected then (fix round 1, C12:
    /// never the instance the ⚙ opened with); a refused save springs back with the reason under it.
    /// </summary>
    internal static Grid OverlayRow(MainWindowViewModel vm, RHI.Core.Models.DetectedGame opened)
    {
        var toggle = new ToggleSwitch
        {
            Name = "GameSettingsRhiOverlay", IsChecked = !vm.IsOverlayDisabled(opened),
            OnContent = Language.L("On"), OffContent = Language.L("Off"),
        };
        Avalonia.Automation.AutomationProperties.SetName(toggle, Language.L("RHI overlay"));
        var status = new TextBlock { Name = "GameSettingsRhiOverlayStatus", FontSize = 12, Classes = { "secondary" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var syncing = false;
        toggle.IsCheckedChanged += (_, _) =>
        {
            if (syncing) return;
            if (vm.SelectedGame is not { } game)
            {
                syncing = true; // the switch goes back: nothing was saved
                try { toggle.IsChecked = !toggle.IsChecked; }
                finally { syncing = false; }
                return;
            }
            var refused = vm.SetOverlayDisabled(game, toggle.IsChecked != true);
            status.Text = refused ?? "";
            status.IsVisible = refused is not null;
            syncing = true;
            try { toggle.IsChecked = !vm.IsOverlayDisabled(game); }
            finally { syncing = false; }
        };
        var desc = Language.L("Open the RHI overlay over this game with its hotkey or the controller. When off, the hotkey goes to the game.");
        if (!vm.OverlaySettings.RhiOverlayOn) desc += " " + Language.L("The overlay is currently off for all games in Settings.");
        return Row(Language.L("RHI overlay"), desc, toggle, status);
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
