using Avalonia.Controls;
using Avalonia.Media;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Views;

/// <summary>
/// #321 (upstream 2.9.6.6 Settings › Tools &amp; Maintenance › Data location): where RHI keeps its data, Open data folder and
/// the switch. Self-contained (one card, one presenter), so the Settings reorganisation (#330) can move it as a piece.
/// </summary>
internal static class DataLocationSettingsCard
{
    private static string T(string key) => UiLocalizationService.Text(key);

    internal static Border Create(DataLocationPresenter presenter, Func<string, string?> openFolder, Action<string> show)
    {
        var mode = new TextBlock { FontWeight = FontWeight.SemiBold, Name = "DataLocationMode" };
        var paths = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Name = "DataLocationPaths" };
        var open = SettingsLayout.Button(T("Data.Open"), T("Data.OpenTip"), "DataLocationOpen");
        var switchButton = SettingsLayout.Button(presenter.SwitchText, T("Data.SwitchTip"), "DataLocationSwitch");
        var note = SettingsLayout.Help(presenter.CannotSwitchNote ?? "");
        note.IsVisible = presenter.CannotSwitchNote is not null;
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.85, Name = "DataLocationStatus" };

        void Sync()
        {
            mode.Text = presenter.ModeText;
            paths.Text = presenter.PathsText;
            switchButton.IsEnabled = presenter.CanSwitch;
            switchButton.IsVisible = presenter.CannotSwitchNote is null;
            status.Text = presenter.StatusText;
            status.IsVisible = presenter.StatusText.Length > 0;
        }
        var body = new StackPanel { Spacing = 8 };
        ParitySettingsTab.Bind(body, presenter, Sync);
        open.Click += (_, _) =>
        {
            Directory.CreateDirectory(presenter.OpenFolder);
            if (openFolder(presenter.OpenFolder) is { } error) show(error);
        };
        switchButton.Click += (_, _) => UiExceptionGuard.Forget(presenter.SwitchAsync(), "DataLocationSwitch");

        body.Children.Add(SettingsLayout.Buttons(open, switchButton));
        body.Children.Add(note);
        body.Children.Add(status);
        // #330 (upstream 2.9.6.6 SettingsHandler.DataLocation): two columns — where the data is on the left, the buttons and
        // what they did on the right.
        return SettingsLayout.Card(T("Data.Title"), T("Data.Description"), null,
            [SettingsLayout.Row(T("Data.Current"), mode, tip: T("Data.CurrentTip")), SettingsLayout.Block(paths)],
            [SettingsLayout.Block(body)]);
    }
}
