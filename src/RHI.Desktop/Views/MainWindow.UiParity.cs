using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Views;

// #309 small UI parity (upstream 2.8.9): the store badge opens the game's Steam Community page on a left click. Upstream
// 2.9.4: the ⚙ beside the title opens Game settings.
public sealed partial class MainWindow
{
    private void StoreBadge_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { StoreBadgeOpensCommunity: true } vm) return;
        if (!e.GetCurrentPoint(sender as Avalonia.Visual).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        vm.OpenSteamCommunityCommand.Execute(null);
    }

    private void GameSettings_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control anchor) OpenGameSettings(anchor);
    }

    /// <summary>
    /// Opens the game's ⚙ (a flyout under <paramref name="anchor"/>, or the header's ⚙ when null) and, with
    /// <paramref name="focus"/>, focuses that control in it (the Launch menu's Launch arguments…, upstream 2.9.6.3).
    /// </summary>
    internal GameSettingsView.Parts? OpenGameSettings(Control? anchor = null, string? focus = null)
    {
        if (DataContext is not MainWindowViewModel { SelectedGame: not null } vm) return null;
        anchor ??= new[] { "TabsGameSettings", "GameSettingsButton" }.Select(name => this.FindControl<Control>(name))
            .FirstOrDefault(c => c is { IsEffectivelyVisible: true });
        if (anchor is null) return null;
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        var parts = GameSettingsView.Build(vm, flyout.Hide, GameSettingsActions(vm));
        flyout.Content = parts.Root;
        if (focus is not null)
            flyout.Opened += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (parts.Groups.FindControl<Control>(focus) is not { } target) return;
                target.BringIntoView();
                target.Focus();
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        flyout.ShowAt(anchor);
        return parts;
    }

    /// <summary>#331: the ⚙'s Change (Edit game: name, bitness, folders, executable), Reset (install folder) and Copy launch profile.</summary>
    internal GameSettingsView.Actions GameSettingsActions(MainWindowViewModel vm) => new(
        EditGame: () => { EditGame_Click(this, new RoutedEventArgs()); return Task.CompletedTask; },
        ResetFolder: () => { ResetInstallFolder_Click(this, new RoutedEventArgs()); return Task.CompletedTask; },
        CopyLaunchProfile: () => { CopyHdrLaunchOptions_Click(this, new RoutedEventArgs()); return Task.CompletedTask; });
}
