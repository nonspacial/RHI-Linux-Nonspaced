using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Views;

/// <summary>The review's answer (upstream's Restore / Don't restore / Later).</summary>
public enum RestoreReviewAnswer { Later, Restore, DontRestore }

/// <summary>
/// #322 (upstream 2.9.5 <c>MainWindow.ShowRestoreReviewAsync</c>): each game in the backup with what RHI had installed there,
/// a box per component (ticked when the game is on this PC and it isn't installed now) and one for its settings files; the
/// games not found say so. Restore, Don't restore and Later.
/// </summary>
internal static class RestoreReviewDialog
{
    private static string T(string key) => UiLocalizationService.Text(key);
    private static string L(string text) => Language.L(text);

    /// <summary>The window's content (built apart so a headless test can lay it out); <paramref name="answer"/> closes it.</summary>
    internal static Control Content(RestoreReview review, bool hasGitHubToken, Action<RestoreReviewAnswer> answer)
    {
        var top = new StackPanel { Spacing = 12 };
        top.Children.Add(new TextBlock { Text = review.Intro, TextWrapping = TextWrapping.Wrap });
        if (!hasGitHubToken)
            top.Children.Add(new TextBlock
            {
                // Many installs in a row can use up GitHub's 60 requests an hour without a token.
                Text = L("Tip: add a GitHub token first (Settings › Accounts & Data), then choose Later and restart RHI. Without one, GitHub allows "
                         + "60 requests an hour, and restoring many games can run out: those installs then fail."),
                TextWrapping = TextWrapping.Wrap, FontSize = 12, Classes = { "warning" }, Name = "RestoreReviewTokenTip",
            });
        foreach (var (note, name) in new[] { (review.MissingFoldersNote, "RestoreReviewMissing"), (review.UnverifiedNote, "RestoreReviewUnverified"), (review.RefusedNote, "RestoreReviewRefused") })
            if (note is not null)
                top.Children.Add(new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.85, Name = name });

        var list = new StackPanel { Spacing = 10, Name = "RestoreReviewList" };
        foreach (var row in review.Rows)
        {
            var item = new StackPanel { Spacing = 4 };
            item.Children.Add(new TextBlock { Text = row.Backup.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            item.Children.Add(new TextBlock { Text = row.Note, FontSize = 12, TextWrapping = TextWrapping.Wrap, Opacity = row.FolderOk ? 0.7 : 0.95 });
            var boxes = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 14, LineSpacing = 2 };
            foreach (var choice in row.Choices)
            {
                var box = new CheckBox { Content = choice.Label, IsChecked = choice.IsSelected, IsEnabled = choice.IsEnabled, MinWidth = 0 };
                if (choice.Tip is { } tip) ToolTip.SetTip(box, tip);
                box.IsCheckedChanged += (_, _) => choice.IsSelected = box.IsChecked == true;
                boxes.Children.Add(box);
            }
            item.Children.Add(boxes);
            list.Children.Add(item);
        }

        if (review.CustomDlls.Count > 0) // council r1 (blocker 3): restored custom DLLs go into a game only once ticked here
        {
            var item = new StackPanel { Spacing = 4, Name = "RestoreReviewCustomDlls" };
            item.Children.Add(new TextBlock { Text = T("Backup.RestoredDllsTitle"), FontWeight = FontWeight.SemiBold });
            item.Children.Add(new TextBlock { Text = review.CustomDllsNote, FontSize = 12, TextWrapping = TextWrapping.Wrap, Opacity = 0.85 });
            foreach (var choice in review.CustomDlls)
            {
                var box = new CheckBox { Content = choice.Label, IsChecked = choice.IsSelected, MinWidth = 0 };
                box.IsCheckedChanged += (_, _) => choice.IsSelected = box.IsChecked == true;
                item.Children.Add(box);
            }
            list.Children.Add(item);
        }

        if (review.LaunchCommands.Count > 0) // council r2 (blocker 2): the backup's launch commands go in only once ticked here
        {
            var item = new StackPanel { Spacing = 4, Name = "RestoreReviewLaunchCommands" };
            item.Children.Add(new TextBlock { Text = T("Backup.LaunchCommandsTitle"), FontWeight = FontWeight.SemiBold });
            item.Children.Add(new TextBlock { Text = T("Backup.LaunchCommandsNote"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Opacity = 0.85 });
            foreach (var choice in review.LaunchCommands)
            {
                var box = new CheckBox
                {
                    IsChecked = choice.IsSelected, MinWidth = 0,
                    Content = new StackPanel
                    {
                        Spacing = 2,
                        Children =
                        {
                            new TextBlock { Text = choice.Name, TextWrapping = TextWrapping.Wrap },
                            // The exact command, as it would run
                            new SelectableTextBlock { Text = choice.Command, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("monospace"), FontSize = 12, Name = "RestoreReviewCommand" },
                        },
                    },
                };
                Avalonia.Automation.AutomationProperties.SetName(box, choice.Name + ": " + choice.Command); // what a screen reader says
                box.IsCheckedChanged += (_, _) => choice.IsSelected = box.IsChecked == true;
                item.Children.Add(box);
            }
            list.Children.Add(item);
        }

        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, ItemSpacing = 8, LineSpacing = 8, Name = "RestoreReviewButtons" };
        Button Make(string text, string name, RestoreReviewAnswer value)
        {
            var b = new Button { Content = text, Padding = new Thickness(14, 7), Name = name };
            b.Click += (_, _) => answer(value);
            buttons.Children.Add(b);
            return b;
        }
        Make(L("Later"), "RestoreReviewLater", RestoreReviewAnswer.Later);
        Make(L("Don't restore"), "RestoreReviewDecline", RestoreReviewAnswer.DontRestore);
        Make(L("Restore"), "RestoreReviewRestore", RestoreReviewAnswer.Restore).Classes.Add("accent");

        var body = new DockPanel { Margin = new Thickness(18), LastChildFill = true };
        DockPanel.SetDock(top, Dock.Top);
        body.Children.Add(top);
        var extras = new TextBlock { Text = review.ExtrasNote, TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.75, Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        buttons.Margin = new Thickness(0, 14, 0, 0);
        body.Children.Add(buttons);
        DockPanel.SetDock(extras, Dock.Bottom);
        body.Children.Add(extras);
        body.Children.Add(new ScrollViewer
        {
            Content = list, MaxHeight = 420, Margin = new Thickness(0, 12, 0, 0),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        });
        return body;
    }

    public static async Task<RestoreReviewAnswer> ShowAsync(Window owner, RestoreReview review, bool hasGitHubToken)
    {
        var result = RestoreReviewAnswer.Later;
        var window = new Window
        {
            Title = review.Title, Width = 820, MinWidth = 320, MaxWidth = Math.Max(320, owner.Bounds.Width - 40),
            MaxHeight = Math.Max(300, owner.Bounds.Height), SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        window.Content = Content(review, hasGitHubToken, answer =>
        {
            result = answer;
            window.Close();
        });
        await window.ShowDialog(owner);
        return result;
    }

    /// <summary>The summary after a restore (upstream's "Restore finished").</summary>
    internal static Control SummaryContent(string text, Action close)
    {
        var ok = new Button { Content = T("Win.Close"), Padding = new Thickness(14, 7), HorizontalAlignment = HorizontalAlignment.Right, Name = "RestoreSummaryClose" };
        ok.Click += (_, _) => close();
        var body = new DockPanel { Margin = new Thickness(18) };
        DockPanel.SetDock(ok, Dock.Bottom);
        ok.Margin = new Thickness(0, 14, 0, 0);
        body.Children.Add(ok);
        body.Children.Add(new ScrollViewer
        {
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Name = "RestoreSummaryText" }, MaxHeight = 400,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        });
        return body;
    }

    public static Task ShowSummaryAsync(Window owner, string text)
    {
        var window = new Window
        {
            Title = L("Restore finished"), Width = 560, MinWidth = 300, SizeToContent = SizeToContent.Height,
            MaxHeight = Math.Max(240, owner.Bounds.Height), WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        window.Content = SummaryContent(text, window.Close);
        return window.ShowDialog(owner);
    }
}
