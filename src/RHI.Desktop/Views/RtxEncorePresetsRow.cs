using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Views;

/// <summary>
/// #363 (upstream 2.9.5 <c>BuildRtxEncorePresetsPanel</c>): the Presets panel at the top of RTX Encore's ⚙ — "Your presets
/// (shared by all games)": one dropdown of six slots, Apply, Save current / Overwrite and "…" (rename or clear), laid out as
/// OptiScaler's user slots (<see cref="OptiScalerPresetsRow"/>). After Apply the ⚙ reopens so every row shows the values.
/// </summary>
internal static class RtxEncorePresetsRow
{
    private static string T(string key) => UiLocalizationService.Text(key);

    public static Control Create(RtxEncorePresetsPresenter presets, Action<string> show, Action reopen)
    {
        var panel = new StackPanel { Spacing = 8, Name = "RtxEncorePresets" };
        panel.Children.Add(new TextBlock { Text = T("Rep.Heading"), FontWeight = FontWeight.SemiBold, FontSize = 14 });
        panel.Children.Add(new TextBlock { Text = T("Rep.Yours"), Opacity = 0.78 });

        var slots = new ComboBox { ItemsSource = presets.SlotLabels, SelectedIndex = presets.InitialSlot, MinWidth = 200, Name = "RtxEncorePresetSlot" };
        ToolTip.SetTip(slots, T("Rep.SlotsTip"));
        var apply = new Button { Content = T("Win.Apply"), Padding = new Thickness(10, 4), Name = "RtxEncorePresetApply" };
        var save = new Button { Padding = new Thickness(10, 4), Name = "RtxEncorePresetSave" };
        var more = new Button { Content = "…", Padding = new Thickness(10, 4), Name = "RtxEncorePresetMore" };
        ToolTip.SetTip(more, T("Rep.More"));
        foreach (var control in new Control[] { slots, apply, save, more }) ToolTip.SetShowDelay(control, MiddleEllipsisText.TooltipDelay);

        int Index() => Math.Clamp(slots.SelectedIndex, 0, RtxEncorePresetsPresenter.SlotCount - 1);
        var saving = false;
        void Refresh()
        {
            var used = presets.Slot(Index()) is not null;
            var canEdit = presets.CanEdit;
            apply.IsEnabled = used && canEdit;
            save.IsEnabled = presets.CanSave && !saving; // Sol r4 S16: not while an RTX Encore ⚙ write is still landing
            save.Content = T(used ? "Osp.Overwrite" : "Osp.SaveCurrent");
            ToolTip.SetTip(apply, T(!canEdit ? "Rep.InstallToApply" : used ? "Rep.ApplyTip" : "Rep.EmptyTip"));
            ToolTip.SetTip(save, T(!canEdit ? "Rep.InstallToSave" : used ? "Rep.OverwriteTip" : "Rep.SaveTip"));
        }
        void Relabel()
        {
            var index = Index();
            slots.ItemsSource = presets.SlotLabels;
            slots.SelectedIndex = index;
            Refresh();
        }
        slots.SelectionChanged += (_, _) =>
        {
            if (slots.SelectedIndex < 0) return;
            RtxEncorePresetsPresenter.SelectedSlot = slots.SelectedIndex;
            Refresh();
        };
        apply.Click += (_, _) => UiExceptionGuard.Forget(ApplyAsync(), "RtxEncorePresetApply");
        async Task ApplyAsync()
        {
            apply.IsEnabled = save.IsEnabled = false;
            try
            {
                show(await presets.ApplyAsync(Index()));
                reopen();
            }
            finally { Refresh(); }
        }
        save.Click += (_, _) => UiExceptionGuard.Forget(SaveAsync(), "RtxEncorePresetSave");
        async Task SaveAsync()
        {
            saving = true;
            apply.IsEnabled = save.IsEnabled = false;
            try { show(await presets.SaveSlotAsync(Index())); }
            finally
            {
                saving = false;
                Relabel();
            }
        }

        var name = new TextBox { MinWidth = 180, Name = "RtxEncorePresetName", PlaceholderText = T("Rep.NamePlaceholder") };
        var rename = new Button { Content = T("Parity.ShaderProfileRename"), Padding = new Thickness(10, 4) };
        var clear = new Button { Content = T("Rep.Clear"), Padding = new Thickness(10, 4), Classes = { "remove" } };
        var flyoutPanel = new StackPanel { Spacing = 8 };
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        nameRow.Children.Add(name);
        nameRow.Children.Add(rename);
        flyoutPanel.Children.Add(nameRow);
        flyoutPanel.Children.Add(clear);
        var flyout = new Flyout { Content = flyoutPanel };
        more.Flyout = flyout;
        flyout.Opened += (_, _) =>
        {
            var used = presets.Slot(Index()) is not null;
            name.Text = presets.Slot(Index())?.Name ?? "";
            rename.IsEnabled = clear.IsEnabled = used;
        };
        void Rename()
        {
            if (presets.Rename(Index(), name.Text) is { } refused) show(refused);
            Relabel();
            flyout.Hide();
        }
        rename.Click += (_, _) => Rename();
        name.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true; // Enter must not close the ⚙
            Rename();
        };
        clear.Click += (_, _) =>
        {
            var index = Index();
            show(presets.Clear(index) ?? UiLocalizationService.Format("Rep.Cleared", index + 1));
            Relabel();
            flyout.Hide();
        };

        var row = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
        foreach (var control in new Control[] { slots, apply, save, more }) row.Children.Add(control);
        panel.Children.Add(row);
        panel.Children.Add(new TextBlock { Text = T("Rep.Caption"), Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, FontSize = 11 });
        Refresh();
        // Sol r4 S16: Save follows the ⚙'s writes in flight (raised on the thread that finished one; shown on the UI thread).
        void WritesChanged(object? sender, EventArgs e) => Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);
        panel.AttachedToVisualTree += (_, _) => presets.WritesChanged += WritesChanged;
        panel.DetachedFromVisualTree += (_, _) => presets.WritesChanged -= WritesChanged;
        var border = new Border { Child = panel, Padding = new Thickness(14, 12), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
        border.Bind(Border.BackgroundProperty, border.GetResourceObservable("RhiPanelInsetBrush"));
        border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("RhiPanelInsetBorderBrush"));
        return border;
    }
}
