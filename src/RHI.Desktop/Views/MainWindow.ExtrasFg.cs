using Avalonia.Controls;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Views;

/// <summary>w14/extras-fg: the window's side of the FG unlocks — the "Don't show this again" notices (#285, #278) and the MFG Unlock ⚙ (#279).</summary>
public partial class MainWindow
{
    // w14/extras-fg hook (#285): the window answers the shell's "Don't show this again" notices.
    private void AttachDismissibleNotices()
        => DataContextChanged += (_, _) =>
        {
            if (DataContext is MainWindowViewModel vm) vm.ConfirmDismissibleAsync = ShowDismissibleNoticeAsync;
        };

    private async Task<DismissibleNoticeAnswer> ShowDismissibleNoticeAsync(DismissibleNotice notice)
    {
        var parts = DismissibleNoticeView.Build(notice, OpenProjectLink);
        var dialog = new Window
        {
            Title = notice.Title,
            Width = 600,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = parts.Root
        };
        parts.Cancel.Click += (_, _) => dialog.Close(false);
        parts.Accept.Click += (_, _) => dialog.Close(true);
        var accepted = await ShowFittedDialogAsync<bool>(dialog);
        return new DismissibleNoticeAnswer(accepted, parts.DontShow.IsChecked == true);
    }

    // #364: Extras' right-click "Hide this component" / "Show again", Show hidden and Detailed / Compact.
    private void ExtrasHide_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not MenuItem { DataContext: ComponentRowViewModel { ExtrasId: { } id } row } || DataContext is not MainWindowViewModel vm) return;
        vm.StatusText = vm.Extras.List.SetHidden(id, !row.HiddenShown);
    }

    private void ExtrasShowAgain_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ComponentRowViewModel { ExtrasId: { } id } } || DataContext is not MainWindowViewModel vm) return;
        vm.StatusText = vm.Extras.List.SetHidden(id, false);
    }

    private void HsfHide_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        vm.StatusText = vm.Extras.List.SetHidden(ExtrasListPresenter.Ids.Hsf, !vm.Extras.List.HsfHiddenShown);
    }

    private void ExtrasShowHidden_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm) vm.Extras.List.ToggleShowHidden();
    }

    private void ExtrasDetailed_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => SetExtrasCompact(false);

    private void ExtrasCompact_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => SetExtrasCompact(true);

    private void SetExtrasCompact(bool compact)
    {
        if (DataContext is MainWindowViewModel vm && vm.Extras.List.SetCompact(compact) is { } refused) vm.StatusText = refused;
    }

    // w14/extras-fg hook (#279): MFG Unlock's ⚙.
    private void MfgUnlockSettings_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => RunUiSafe(async () =>
    {
        if (sender is not Button { DataContext: ComponentRowViewModel row } || !row.HasMfgUnlockSettings) return;
        if (DataContext is not MainWindowViewModel vm || vm.SelectedGame is null) return;
        await ShowComponentDialogAsync(new ProxyComponentDialogViewModel(vm, ProxyComponentDialogKind.MfgUnlock));
    });
}
