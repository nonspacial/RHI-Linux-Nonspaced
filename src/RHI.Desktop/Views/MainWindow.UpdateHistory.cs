using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Desktop.Views;

public sealed partial class MainWindow
{
    /// <summary>Shared with the component service by App; falls back to the default path.</summary>
    public ComponentUpdateLogStore? UpdateLogStore { get; set; }

    /// <summary>#324: releases their authors pulled (set by App); listed at the top of Component Updates with Roll back and Keep.</summary>
    public PulledReleases? PulledReleases { get; set; }

    // #324 (upstream 2.9.6.4 UpdateLogWindow): "Releases pulled by their authors", each with Roll back to … and Keep ….
    private void AddPulledReleases(StackPanel list, Action rebuild)
    {
        if (PulledReleases is not { } pulled || pulled.Active is not { Count: > 0 } active) return;
        list.Children.Add(new TextBlock
        {
            Text = T("Pulled.Heading"),
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            Opacity = 0.7,
            Margin = new Thickness(0, 8, 0, 4)
        });
        list.Children.Add(new Border { Height = 1, Classes = { "divider" } });
        foreach (var pull in active)
        {
            var rollBack = new Button { Content = TF("Pulled.RollBack", pull.Latest), Padding = new Thickness(12, 6), Name = "PulledRollBack" };
            ToolTip.SetTip(rollBack, TF("Pulled.RollBackTip", pull.Component, pull.Latest));
            var keep = new Button { Content = TF("Pulled.Keep", pull.Current), Padding = new Thickness(12, 6), Name = "PulledKeep" };
            ToolTip.SetTip(keep, TF("Pulled.KeepTip", pull.Current, pull.Component));
            rollBack.Click += (_, _) => { pulled.RollBack(pull); rebuild(); };
            keep.Click += (_, _) => { pulled.Keep(pull); rebuild(); };
            var row = new StackPanel { Spacing = 6, Margin = new Thickness(0, 8, 0, 8) };
            row.Children.Add(new TextBlock { Text = TF("Pulled.Row", pull.Component, pull.Current, pull.Latest), TextWrapping = TextWrapping.Wrap });
            row.Children.Add(new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { rollBack, keep } });
            list.Children.Add(row);
        }
    }

    private void UpdateHistory_Click(object? sender, RoutedEventArgs e) => RunUiSafe(async () =>
    {
        var store = UpdateLogStore ??= new ComponentUpdateLogStore();
        var list = new StackPanel { Spacing = 0 };
        var count = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Opacity = 0.6 };
        var clear = new Button { Content = T("Win.ClearHistory"), Padding = new Thickness(14, 7) };
        var close = new Button { Content = T("Win.Close"), Padding = new Thickness(14, 7) };

        void Rebuild()
        {
            list.Children.Clear();
            AddPulledReleases(list, Rebuild); // #324
            IReadOnlyList<ComponentUpdateLogEntry> entries;
            string? corrupt;
            string? notSaved;
            try
            {
                entries = store.GetAll();
                corrupt = store.CorruptLogPath;
                notSaved = ComponentUpdateHistoryPresenter.WriteErrorText(store);
            }
            catch (Exception ex)
            {
                entries = [];
                corrupt = null;
                notSaved = null;
                list.Children.Add(new TextBlock { Text = ErrorLineText.Of(ex), TextWrapping = TextWrapping.Wrap, Classes = { "alertText" } });
            }

            if (notSaved is not null)
            {
                list.Children.Add(new TextBlock
                {
                    Text = notSaved,
                    TextWrapping = TextWrapping.Wrap,
                    Classes = { "alertText" },
                    Margin = new Thickness(0, 8, 0, 0)
                });
            }

            if (corrupt is not null)
            {
                list.Children.Add(new TextBlock
                {
                    Text = TF("Win.UpdateHistoryCouldNotReadWas", corrupt),
                    TextWrapping = TextWrapping.Wrap,
                    Classes = { "alertText" },
                    Margin = new Thickness(0, 8, 0, 0)
                });
            }

            count.Text = entries.Count == 0
                ? T("Win.NoUpdatesRecordedYet")
                : TF("Win.EventSRecorded", entries.Count);
            clear.IsEnabled = entries.Count > 0 || corrupt is not null;

            if (entries.Count == 0 && corrupt is null)
            {
                list.Children.Add(new TextBlock
                {
                    Text = T("Win.NoComponentUpdatesHaveBeenRecorded"),
                    TextWrapping = TextWrapping.Wrap,
                    Opacity = 0.7,
                    Margin = new Thickness(0, 8, 0, 0)
                });
                return;
            }

            var today = DateTime.Today;
            foreach (var group in ComponentUpdateLogStore.GroupByLocalDate(entries))
            {
                list.Children.Add(new TextBlock
                {
                    Text = ComponentUpdateHistoryPresenter.DayLabel(group.LocalDate, today),
                    FontSize = 11,
                    FontWeight = FontWeight.SemiBold,
                    Opacity = 0.7,
                    Margin = new Thickness(0, 16, 0, 4)
                });
                list.Children.Add(new Border { Height = 1, Classes = { "divider" } });
                foreach (var entry in group.Entries)
                    list.Children.Add(BuildUpdateHistoryRow(entry));
            }
        }

        Rebuild();

        var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8, Margin = new Thickness(0, 10, 0, 0) };
        footer.Children.Add(count); Grid.SetColumn(count, 0);
        footer.Children.Add(clear); Grid.SetColumn(clear, 1);
        footer.Children.Add(close); Grid.SetColumn(close, 2);

        var panel = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Margin = new Thickness(18) };
        var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        panel.Children.Add(scroll);
        panel.Children.Add(footer); Grid.SetRow(footer, 1);

        var dialog = new Window
        {
            Title = T("Win.RHILinuxComponentUpdates"),
            Width = 820,
            Height = 540,
            MinWidth = 620,
            MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = panel
        };
        close.Click += (_, _) => dialog.Close();
        clear.Click += (_, _) => RunUiSafe(async () =>
        {
            var confirmed = await ShowConfirmationAsync(
                T("Win.ClearHistory"),
                T("Win.DeleteWholeComponentUpdateHistoryInstalled"),
                T("Win.Clear"));
            if (!confirmed) return;
            try
            {
                store.Clear();
            }
            catch (Exception ex)
            {
                count.Text = ErrorLineText.Of(ex);
                return;
            }
            Rebuild();
        });
        await ShowFittedDialogAsync(dialog);
    });

    private static Control BuildUpdateHistoryRow(ComponentUpdateLogEntry entry)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("52,*,210,140"), Margin = new Thickness(0, 5) };
        var time = new TextBlock { Text = entry.TimestampUtc.ToLocalTime().ToString("HH:mm"), FontSize = 11, Opacity = 0.5, VerticalAlignment = VerticalAlignment.Center };
        var name = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        name.Children.Add(new TextBlock { Text = entry.ComponentName, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
        name.Children.Add(new TextBlock { Text = entry.GameName, FontSize = 10, Opacity = 0.6, TextTrimming = TextTrimming.CharacterEllipsis });
        var version = new TextBlock { Text = ComponentUpdateHistoryPresenter.VersionText(entry), FontSize = 11, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var action = new TextBlock
        {
            Text = ComponentUpdateHistoryPresenter.ActionText(entry),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Classes = { entry.Success ? "headingText" : "alertText" }
        };
        if (!string.IsNullOrWhiteSpace(entry.Message))
            ToolTip.SetTip(row, UiLocalizationService.Present(entry.Message));
        row.Children.Add(time); Grid.SetColumn(time, 0);
        row.Children.Add(name); Grid.SetColumn(name, 1);
        row.Children.Add(version); Grid.SetColumn(version, 2);
        row.Children.Add(action); Grid.SetColumn(action, 3);
        return row;
    }
}
