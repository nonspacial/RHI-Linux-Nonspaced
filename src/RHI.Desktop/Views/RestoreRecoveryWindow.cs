using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Views;

/// <summary>#322 S9: the recovery window (<see cref="RestoreRecoveryPresenter"/>), shown instead of RHI.</summary>
internal static class RestoreRecoveryWindow
{
    private static string T(string key) => UiLocalizationService.Text(key);

    internal static Control Content(RestoreRecoveryPresenter presenter, Action close)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Name = "RecoveryText" };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.85, Name = "RecoveryStatus" };
        Button Make(string label, string name) => new() { Content = label, Padding = new Thickness(14, 7), Name = name };
        var tryAgain = Make(T("Try again"), "RecoveryTryAgain");
        var keep = Make(T("Backup.RecoveryKeep"), "RecoveryKeep");
        var closeButton = Make(T("Win.Close"), "RecoveryClose");
        tryAgain.Click += (_, _) => _ = presenter.TryAgainAsync();
        keep.Click += (_, _) => _ = presenter.KeepAsync();
        closeButton.Click += (_, _) => close();
        void Sync()
        {
            text.Text = presenter.Text;
            text.IsVisible = !presenter.Settled; // settled: only the "Done" line
            status.Text = presenter.Status;
            status.IsVisible = presenter.Status.Length > 0;
            tryAgain.IsEnabled = presenter.CanChoose;
            keep.IsEnabled = presenter.CanChoose;
            keep.Content = presenter.ConfirmingKeep ? T("Backup.RecoveryKeepYes") : T("Backup.RecoveryKeep");
        }
        presenter.PropertyChanged += (_, _) => Sync();
        Sync();
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, ItemSpacing = 8, LineSpacing = 8, Name = "RecoveryButtons" };
        foreach (var b in new[] { tryAgain, keep, closeButton }) buttons.Children.Add(b);
        var panel = new StackPanel { Spacing = 14, Margin = new Thickness(18) };
        panel.Children.Add(text);
        panel.Children.Add(status);
        panel.Children.Add(buttons);
        return new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    }

    public static Window Create(RestoreRecoveryPresenter presenter)
    {
        var window = new Window { Title = T("Backup.RecoveryTitle"), Width = 620, MinWidth = 320, SizeToContent = SizeToContent.Height };
        window.Content = Content(presenter, window.Close);
        return window;
    }
}
