using Avalonia.Controls;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Views;

/// <summary>w15/platform: the window's side of the expired-token pop-up (#324), RHI updates (#323) and the data location (#321).</summary>
public partial class MainWindow
{
    private void AttachPlatformDialogs()
    {
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not MainWindowViewModel vm) return;
            vm.AskGitHubTokenNoticeAsync = ShowGitHubTokenNoticeAsync;
            vm.DataLocation.ConfirmAsync = ConfirmDataMoveAsync; // #321
            vm.DataLocation.ShowProgressAsync = run => ShowDataMoveProgressAsync(vm.DataLocation, run);
            if (vm.Parity?.AppUpdate is { } update) // #323
            {
                update.AskUpdateNowAsync = release => AskUpdateNowAsync(update, release);
                update.ShowProgressAsync = run => ShowUpdateProgressAsync(update, run);
            }
        };
        // #326 (upstream ShowPatchNotesIfNewVersionAsync): the first start after an update opens What's New, which starts
        // with what changed since the version you had.
        var shown = false;
        Opened += (_, _) =>
        {
            if (shown || DataContext is not MainWindowViewModel { UpdatedFrom: not null }) return;
            shown = true;
            RunUiSafe(ShowChangelogAsync);
        };
    }

    private async Task<GitHubTokenNoticeAnswer> ShowGitHubTokenNoticeAsync()
    {
        var parts = PlatformDialogViews.GitHubTokenNotice();
        var dialog = new Window
        {
            Title = UiLocalizationService.Text("Token.ExpiredTitle"),
            Width = 600,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = parts.Root
        };
        parts.Later.Click += (_, _) => dialog.Close(GitHubTokenNoticeAnswer.Later);
        parts.OpenSettings.Click += (_, _) => dialog.Close(GitHubTokenNoticeAnswer.OpenSettings);
        parts.MakeNew.Click += (_, _) => dialog.Close(GitHubTokenNoticeAnswer.MakeNewToken);
        var answer = await ShowFittedDialogAsync<GitHubTokenNoticeAnswer>(dialog);
        if (answer is GitHubTokenNoticeAnswer.MakeNewToken or GitHubTokenNoticeAnswer.OpenSettings)
            OpenSettingsAt(SettingsSections.Accounts);
        return answer;
    }

    // #323 (upstream ShowUpdateDialogAsync): Update Now or Later.
    private async Task<bool> AskUpdateNowAsync(AppUpdatePresenter update, RHI.Platform.Linux.Network.AppRelease release)
    {
        var parts = PlatformDialogViews.UpdateAvailable(update.CurrentVersion, release.Version);
        var dialog = new Window
        {
            Title = UiLocalizationService.Text("AppUpd.AvailableTitle"),
            Width = 460,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = parts.Root
        };
        parts.Later.Click += (_, _) => dialog.Close(false);
        parts.UpdateNow.Click += (_, _) => dialog.Close(true);
        return await ShowFittedDialogAsync<bool>(dialog);
    }

    // #323 (upstream 2.9.6.3 "A small progress window shows, then RHI reopens"): it cannot be closed while the download
    // runs; when nothing was installed it says why, with Open GitHub page and Close.
    private async Task ShowUpdateProgressAsync(AppUpdatePresenter update, Func<Task<RHI.Platform.Linux.Network.AppUpdateResult>> run)
    {
        var parts = PlatformDialogViews.UpdateProgress();
        var running = true;
        var dialog = new Window
        {
            Title = UiLocalizationService.Text("AppUpd.DownloadingTitle"),
            Width = 480,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = parts.Root
        };
        dialog.Closing += (_, e) => e.Cancel = running;
        void Sync()
        {
            parts.Text.Text = update.ProgressText ?? "";
            parts.Bar.Value = update.Progress;
        }
        ParitySettingsTab.Bind(parts.Root, update, Sync);
        parts.Close.Click += (_, _) => dialog.Close();
        var shown = ShowFittedDialogAsync(dialog);
        RHI.Platform.Linux.Network.AppUpdateResult result;
        try { result = await run(); }
        finally { running = false; }
        if (result.Installed)
        {
            dialog.Close();
            await shown;
            return;
        }
        parts.Bar.Value = 0;
        parts.Close.IsVisible = true;
        if (update.Installing is { } release)
        {
            parts.OpenPage.IsVisible = true;
            parts.OpenPage.Click += (_, _) => update.OpenPage(release);
        }
        await shown;
    }

    // #321: "Switch to …": From, To, Size; Delete the old folder after moving; Switch and restart / Cancel.
    private async Task<DataMoveChoice> ConfirmDataMoveAsync(RHI.Platform.Linux.Paths.DataMovePlan plan)
    {
        var parts = PlatformDialogViews.DataMoveConfirm(plan);
        var dialog = new Window
        {
            Title = UiLocalizationService.Text(plan.To == RHI.Platform.Linux.Paths.RhiDataMode.SelfContained ? "Data.SwitchToPortableTitle" : "Data.SwitchToUserTitle"),
            Width = 600,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = parts.Root
        };
        parts.Cancel.Click += (_, _) => dialog.Close(false);
        parts.Go.Click += (_, _) => dialog.Close(true);
        return parts.Choice(await ShowFittedDialogAsync<bool>(dialog));
    }

    // #321 (upstream "Moving RHI data"): "Copying 12 of 340...", not closable while it runs; a failure stays with Close.
    private async Task ShowDataMoveProgressAsync(DataLocationPresenter presenter, Func<Task<RHI.Platform.Linux.Paths.DataMoveResult>> run)
    {
        var parts = PlatformDialogViews.UpdateProgress();
        parts.Text.Text = UiLocalizationService.Text("Data.Copying");
        var running = true;
        var dialog = new Window
        {
            Title = UiLocalizationService.Text("Data.MovingTitle"),
            Width = 480,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = parts.Root
        };
        dialog.Closing += (_, e) => e.Cancel = running;
        ParitySettingsTab.Bind(parts.Root, presenter, () =>
        {
            parts.Text.Text = presenter.StatusText;
            parts.Bar.Value = presenter.Progress;
        });
        parts.Close.Click += (_, _) => dialog.Close();
        var shown = ShowFittedDialogAsync(dialog);
        RHI.Platform.Linux.Paths.DataMoveResult result;
        try { result = await run(); }
        finally { running = false; }
        if (result.Moved)
        {
            dialog.Close();
            await shown;
            return;
        }
        parts.Close.IsVisible = true;
        await shown;
    }
}
