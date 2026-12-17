using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Views;

/// <summary>
/// #322 (upstream 2.9.5 <c>SettingsHandler.Backup</c>, Settings › Tools &amp; Maintenance, after Game library): the backup
/// folder with Choose folder…, Automatic backups and the last backup's line on the left; Back up now, Restore from a backup…
/// and Open folder with what they did on the right. Self-contained (one card, one presenter).
/// </summary>
internal static class BackupSettingsCard
{
    private static string T(string key) => UiLocalizationService.Text(key);
    private static string L(string text) => Language.L(text);

    /// <param name="pickFolder">The Settings page's folder picker (its title).</param>
    /// <param name="openFolder">Opens a folder; the error to show, or null.</param>
    internal static Border Create(BackupPresenter presenter, Func<string, Task<string?>> pickFolder, Func<string, string?> openFolder, Action<string> show)
    {
        var folder = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Name = "BackupFolder" };
        var choose = SettingsLayout.Button(L("Choose folder..."), T("Backup.FolderTip"), "BackupChooseFolder");
        var folderRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
        folderRow.Children.Add(folder);
        Grid.SetColumn(choose, 1);
        folderRow.Children.Add(choose);
        var auto = SettingsLayout.OnOff(() => presenter.AutoBackups, on => UiExceptionGuard.Forget(presenter.SetAutoAsync(on), "BackupAuto"),
            presenter, nameof(BackupPresenter.AutoBackups), "BackupAuto");
        var last = SettingsLayout.Help("");
        last.Name = "BackupLast";
        var now = SettingsLayout.Button(L("Back up now"), L("Make a backup in the backup folder now."), "BackupNow");
        var restore = SettingsLayout.Button(L("Restore from a backup..."),
            L("Choose a backup. RHI restarts, brings back its settings, and once your games are found offers to install everything again."), "BackupRestore");
        var open = SettingsLayout.Button(L("Open folder"), L("Open the backup folder."), "BackupOpen");
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.85, Name = "BackupStatus" };

        var body = new StackPanel { Spacing = 8 };
        void Sync()
        {
            folder.Text = presenter.FolderText;
            ToolTip.SetTip(folder, presenter.HasFolder ? presenter.FolderText : null);
            last.Text = presenter.LastBackupText;
            now.Content = presenter.IsBusy ? L("Backing up...") : L("Back up now");
            now.IsEnabled = presenter.CanBackUp;
            restore.IsEnabled = presenter.CanRestore;
            open.IsEnabled = presenter.HasFolder && Directory.Exists(presenter.Saved.Folder);
            status.Text = presenter.StatusText;
            status.IsVisible = presenter.StatusText.Length > 0;
            status.Classes.Set("settingsError", presenter.StatusIsError);
        }
        ParitySettingsTab.Bind(body, presenter, Sync);
        Sync();

        presenter.PickFolderAsync = _ => pickFolder(T("Backup.ChooseFolderTitle"));
        presenter.PickBackupAsync = async start =>
        {
            if (TopLevel.GetTopLevel(body) is not { } top) return null;
            var options = new FilePickerOpenOptions
            {
                Title = L("Choose an RHI backup"),
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(L("RHI backups (*.rhibackup)")) { Patterns = ["*.rhibackup"] }, FilePickerFileTypes.All],
            };
            if (start is not null && Directory.Exists(start)) options.SuggestedStartLocation = await top.StorageProvider.TryGetFolderFromPathAsync(start);
            var files = await top.StorageProvider.OpenFilePickerAsync(options);
            return files.Count == 0 ? null : files[0].TryGetLocalPath();
        };
        presenter.ConfirmRestoreAsync = (title, text) => TopLevel.GetTopLevel(body) is Window owner
            ? ParityDialogs.AskAsync(owner, title, text, L("Restore and restart"))
            : Task.FromResult(false);
        choose.Click += (_, _) => UiExceptionGuard.Forget(presenter.ChooseFolderAsync(), "BackupChooseFolder");
        now.Click += (_, _) => UiExceptionGuard.Forget(presenter.BackUpNowAsync(), "BackupNow");
        restore.Click += (_, _) => UiExceptionGuard.Forget(presenter.RestoreAsync(), "BackupRestore");
        open.Click += (_, _) =>
        {
            if (presenter.HasFolder && openFolder(presenter.Saved.Folder) is { } error) show(error);
        };

        body.Children.Add(SettingsLayout.Buttons(now, restore, open));
        body.Children.Add(status);
        body.Children.Add(WaitingSection(presenter));
        UiExceptionGuard.Forget(presenter.LoadWaitingAsync(), "BackupWaiting"); // council r2 (Opus F1): what still waits
        // Upstream's two columns: where and when on the left, the actions on the right.
        return SettingsLayout.Card(L("Backup and restore"), L("A copy of your RHI setup for a reformat or a new PC."), T("Backup.More"),
            [
                SettingsLayout.SubHeading(L("Backup folder")),
                SettingsLayout.Block(folderRow),
                SettingsLayout.Row(L("Automatic backups"), auto,
                    tip: L("Makes a backup in the backup folder at most once a day, only when something changed. The newest 5 are kept.")),
                last,
            ],
            [SettingsLayout.SubHeading(L("Back up and restore")), SettingsLayout.Block(body)]);
    }

    /// <summary>
    /// Council r2 (Opus F1): what a restore brought that still waits for approval (after "Don't restore" or "Later"), one row
    /// per game and its files, each with its own Approve. Hidden while there is none; filled when the card opens.
    /// </summary>
    internal static StackPanel WaitingSection(BackupPresenter presenter)
    {
        var rows = new StackPanel { Spacing = 6, Name = "BackupWaitingRows" };
        var section = new StackPanel { Spacing = 6, Name = "BackupWaiting", Margin = new Avalonia.Thickness(0, 6, 0, 0) };
        section.Children.Add(new TextBlock { Text = T("Backup.WaitingTitle"), FontWeight = FontWeight.SemiBold });
        section.Children.Add(new TextBlock { Text = T("Backup.WaitingNote"), TextWrapping = TextWrapping.Wrap, Opacity = 0.85 });
        section.Children.Add(rows);
        void Sync()
        {
            rows.Children.Clear();
            foreach (var item in presenter.Waiting)
            {
                var label = new TextBlock { Text = item.Label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Name = "BackupWaitingItem" };
                var approve = new Button { Content = T("Backup.WaitingApprove"), Name = "BackupWaitingApprove" };
                Avalonia.Automation.AutomationProperties.SetName(approve, T("Backup.WaitingApprove") + ": " + item.Label);
                approve.Click += (_, _) => UiExceptionGuard.Forget(presenter.ApproveAsync(item), "BackupWaitingApprove");
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
                row.Children.Add(label);
                Grid.SetColumn(approve, 1);
                row.Children.Add(approve);
                rows.Children.Add(row);
            }
            section.IsVisible = presenter.HasWaiting;
        }
        presenter.Waiting.CollectionChanged += (_, _) => Sync();
        Sync();
        return section;
    }
}
