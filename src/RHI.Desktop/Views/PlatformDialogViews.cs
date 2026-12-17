using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RHI.Desktop.Localization;

namespace RHI.Desktop.Views;

/// <summary>
/// w15/platform: the content of RHI's own pop-ups (#324 the expired GitHub token; #323 RHI updates; #321 the data location),
/// built in code so tests can build them without a window.
/// </summary>
internal static class PlatformDialogViews
{
    private static string T(string key) => UiLocalizationService.Text(key);

    internal static TextBlock Paragraph(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 540, LineHeight = 20 };

    internal static Button DialogButton(string name, string text, bool isDefault = false)
        => new() { Name = name, Content = text, Padding = new Thickness(14, 7), IsDefault = isDefault };

    internal static StackPanel ButtonRow(params Control[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        foreach (var button in buttons) row.Children.Add(button);
        return row;
    }

    internal sealed record TokenNoticeParts(StackPanel Root, Button MakeNew, Button OpenSettings, Button Later);

    /// <summary>#324 (upstream 2.9.6 "Your GitHub token has expired"): what happened, what it means, how to fix it.</summary>
    internal static TokenNoticeParts GitHubTokenNotice()
    {
        var root = new StackPanel { Spacing = 10, Margin = new Thickness(18) };
        root.Children.Add(Paragraph(T("Token.ExpiredBody1")));
        root.Children.Add(Paragraph(T("Token.ExpiredBody2")));
        root.Children.Add(Paragraph(T("Token.ExpiredBody3")));
        var later = DialogButton("TokenNoticeLater", T("Token.Later"));
        var settings = DialogButton("TokenNoticeSettings", T("Token.OpenSettings"));
        var makeNew = DialogButton("TokenNoticeMakeNew", T("Token.MakeNew"), isDefault: true);
        root.Children.Add(ButtonRow(later, settings, makeNew));
        return new TokenNoticeParts(root, makeNew, settings, later);
    }

    internal sealed record UpdateAvailableParts(StackPanel Root, Button UpdateNow, Button Later);

    /// <summary>#323 (upstream ShowUpdateDialogAsync): "A new version of RHI is available!", Installed / Available, Update Now / Later.</summary>
    internal static UpdateAvailableParts UpdateAvailable(string installed, string available)
    {
        var root = new StackPanel { Spacing = 10, Margin = new Thickness(18) };
        root.Children.Add(Paragraph(UiLocalizationService.Format("AppUpd.AvailableBody", installed, available)));
        var later = DialogButton("AppUpdateLater", T("AppUpd.Later"));
        var now = DialogButton("AppUpdateNowDialog", T("AppUpd.UpdateNow"), isDefault: true);
        root.Children.Add(ButtonRow(later, now));
        return new UpdateAvailableParts(root, now, later);
    }

    internal sealed record ProgressParts(StackPanel Root, TextBlock Text, ProgressBar Bar, Button OpenPage, Button Close);

    /// <summary>#323 (upstream "Downloading Update"): the text, a bar, and (once it ended without installing) Open GitHub page and Close.</summary>
    internal static ProgressParts UpdateProgress()
    {
        var root = new StackPanel { Spacing = 12, Margin = new Thickness(18), MinWidth = 420 };
        var text = Paragraph(T("AppUpd.Starting"));
        text.Name = "AppUpdateProgressText";
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 6, Name = "AppUpdateProgressBar" };
        var open = DialogButton("AppUpdateOpenPage", T("AppUpd.OpenGitHub"));
        var close = DialogButton("AppUpdateClose", T("AppUpd.Close"), isDefault: true);
        open.IsVisible = close.IsVisible = false;
        root.Children.Add(text);
        root.Children.Add(bar);
        root.Children.Add(ButtonRow(open, close));
        return new ProgressParts(root, text, bar, open, close);
    }

    internal sealed record DataMoveParts(StackPanel Root, CheckBox DeleteOld, RadioButton CopyOver, RadioButton UseExisting, Button Go, Button Cancel)
    {
        /// <summary>The answer the dialog's controls give now.</summary>
        public ViewModels.DataMoveChoice Choice(bool go) => new(go, DeleteOld.IsChecked == true && UseExisting.IsChecked != true,
            UseExisting.IsChecked == true ? RHI.Platform.Linux.Paths.DataMoveExisting.UseExisting : RHI.Platform.Linux.Paths.DataMoveExisting.CopyOver);
    }

    /// <summary>#321 (upstream "Switch to installation folder"): what moves, from where to where, the old folder choice.</summary>
    internal static DataMoveParts DataMoveConfirm(RHI.Platform.Linux.Paths.DataMovePlan plan)
    {
        var root = new StackPanel { Spacing = 10, Margin = new Thickness(18) };
        var toPortable = plan.To == RHI.Platform.Linux.Paths.RhiDataMode.SelfContained;
        root.Children.Add(Paragraph(T(toPortable ? "Data.ConfirmToPortable" : "Data.ConfirmToUser")));
        root.Children.Add(new SelectableTextBlock
        {
            Text = UiLocalizationService.Format("Data.FromTo", string.Join("\n", plan.Sources), string.Join("\n", plan.Targets),
                ViewModels.DataLocationPresenter.Size(plan.Bytes), plan.Files),
            TextWrapping = TextWrapping.Wrap, FontSize = 12, MaxWidth = 540, Name = "DataMoveFromTo"
        });
        // D2 (upstream's two choices): copy over what is there, or switch to it without copying.
        var copyOver = new RadioButton { Content = T("Data.ExistingCopyOver"), GroupName = "DataMoveExisting", IsChecked = true, Name = "DataMoveCopyOver" };
        var useExisting = new RadioButton { Content = T("Data.ExistingUse"), GroupName = "DataMoveExisting", Name = "DataMoveUseExisting" };
        if (plan.TargetHasData)
        {
            root.Children.Add(new TextBlock { Text = T("Data.TargetHasData"), TextWrapping = TextWrapping.Wrap, MaxWidth = 540, Classes = { "alertText" } });
            root.Children.Add(copyOver);
            root.Children.Add(useExisting);
        }
        var deleteOld = new CheckBox { Content = T("Data.DeleteOld"), Name = "DataMoveDeleteOld" };
        ToolTip.SetTip(deleteOld, T("Data.DeleteOldTip"));
        // Council r1 (upstream SettingsHandler.DataLocation.cs: deleteOld only when copying): switching without copying keeps
        // the old folder, the only copy of the current data, so the box is cleared and disabled while it is chosen.
        useExisting.PropertyChanged += (_, e) =>
        {
            if (e.Property != Avalonia.Controls.Primitives.ToggleButton.IsCheckedProperty) return;
            var copying = useExisting.IsChecked != true;
            deleteOld.IsEnabled = copying;
            if (!copying) deleteOld.IsChecked = false;
        };
        root.Children.Add(deleteOld);
        var cancel = DialogButton("DataMoveCancel", T("Win.Cancel"));
        var go = DialogButton("DataMoveGo", T("Data.SwitchAndRestart"), isDefault: true);
        root.Children.Add(ButtonRow(cancel, go));
        return new DataMoveParts(root, deleteOld, copyOver, useExisting, go, cancel);
    }
}
