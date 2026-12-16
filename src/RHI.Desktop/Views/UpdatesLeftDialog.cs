using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Views;

/// <summary>
/// #325 (upstream 2.9.6.10 <c>MainWindow.ShowUpdatesLeftAsync</c>): after Update All, which updates weren't installed and why
/// when RHI knows: one row per game and component ("Lies of P: ReShade"), the reason under it, and how to try one again.
/// </summary>
internal static class UpdatesLeftDialog
{
    private static string T(string key) => UiLocalizationService.Text(key);

    /// <summary>The window's content (built apart so a headless test can lay it out); <paramref name="close"/> closes it.</summary>
    internal static Control Content(IReadOnlyList<UpdateLeftItem> items, Action close)
    {
        var list = new StackPanel { Spacing = 10, Name = "UpdatesLeftList" };
        list.Children.Add(new TextBlock
        {
            Text = Language.L("To try one again, select the game and use the component's own button."),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Opacity = 0.8,
        });
        foreach (var item in items)
        {
            var row = new StackPanel { Spacing = 1 };
            row.Children.Add(new TextBlock { Text = $"{item.Game}: {item.Component}", TextWrapping = TextWrapping.Wrap, FontSize = 13 });
            if (!string.IsNullOrWhiteSpace(item.Reason))
                row.Children.Add(new TextBlock { Text = item.Reason, TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.8 });
            list.Children.Add(row);
        }
        var closeButton = new Button { Content = T("Win.Close"), Padding = new Thickness(14, 7), Name = "UpdatesLeftClose", HorizontalAlignment = HorizontalAlignment.Right };
        var body = new DockPanel { Margin = new Thickness(18), LastChildFill = true };
        DockPanel.SetDock(closeButton, Dock.Bottom);
        closeButton.Margin = new Thickness(0, 14, 0, 0);
        closeButton.Click += (_, _) => close();
        body.Children.Add(closeButton);
        body.Children.Add(new ScrollViewer
        {
            Content = list,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            MaxHeight = 420,
        });
        return body;
    }

    /// <summary>The window's title (upstream's).</summary>
    internal static string Title => Language.L("Some updates weren't installed");

    public static Task ShowAsync(Window owner, IReadOnlyList<UpdateLeftItem> items)
    {
        var window = new Window
        {
            Title = Title,
            Width = 560,
            MinWidth = 300,
            MaxHeight = Math.Max(240, owner.Bounds.Height),
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        window.Content = Content(items, window.Close);
        return window.ShowDialog(owner);
    }
}
