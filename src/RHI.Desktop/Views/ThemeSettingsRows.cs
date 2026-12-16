using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using RHI.Core.Services;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Views;

/// <summary>
/// #301: the Colour theme card in Settings (upstream 2.9.3 Settings › General › Colour theme): the theme list, and for
/// Custom the nine colours (a swatch and #RRGGBB each, Look and Status colours side by side), the contrast warning, Start
/// from a theme…, Reset to default, Share theme and Import theme…. Everything is applied and saved by
/// <see cref="ThemeSettingsPresenter"/> as it changes. #332 (upstream 2.9.6.3 <c>SettingsHandler.ThemeSaved</c>): Save theme…
/// (after Reset to default), the import's name and Add to saved themes, and the Saved themes list under the buttons (a strip
/// of the theme's colours, its name, Use, Rename and Delete).
/// </summary>
public sealed class ThemeSettingsRows
{
    private static string T(string key) => UiLocalizationService.Text(key);

    private readonly ThemeSettingsPresenter _presenter;
    private readonly Func<string, Task<bool>> _copy;
    private readonly ComboBox _themes;
    private readonly StackPanel _custom;
    private readonly TextBlock _contrast;
    private readonly TextBlock _status;
    private readonly Dictionary<string, (Border Swatch, TextBox Hex, ColorPicker Picker)> _rows = new(StringComparer.Ordinal);
    private readonly StackPanel _import;
    private readonly TextBox _importBox;
    private readonly TextBlock _importNote;
    private readonly TextBox _importName;
    private readonly CheckBox _importSave;
    private readonly StackPanel _savedList;
    private IReadOnlyList<string>? _shownNames;
    private string? _shownSaved;

    public ThemeSettingsRows(ThemeSettingsPresenter presenter, Func<string, Task<bool>> copy)
    {
        _presenter = presenter;
        _copy = copy;
        var panel = new StackPanel { Spacing = 6 };
        // The Settings card holds the title and the intro (Theme.Title, Theme.Intro).

        _themes = new ComboBox { Name = "ColourTheme", Width = 240 };
        ToolTip.SetTip(_themes, Language.L("OLED Black uses a true black background. High Contrast makes text and borders stronger. Colour-blind Friendly uses status colours that stay apart with red-green colour blindness (blue = installed, pink = update, yellow = warning, orange = error). Your saved themes are listed after the built-in ones."));
        ToolTip.SetShowDelay(_themes, MiddleEllipsisText.TooltipDelay);
        _themes.SelectionChanged += (_, _) =>
        {
            if (_themes.SelectedIndex >= 0 && _themes.SelectedIndex != presenter.SelectedThemeIndex)
                presenter.SelectedThemeIndex = _themes.SelectedIndex;
        };
        panel.Children.Add(_themes);

        _custom = new StackPanel { Spacing = 8, Margin = new Thickness(0, 6, 0, 0), Name = "ColourThemeCustom" };
        // #332: the Status colours wrap under the Look colours when the card's half column is too narrow for both (the size
        // rows and Reset all sizes sit beside it), instead of running into the right column.
        var columns = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 24, LineSpacing = 12, Name = "ColourThemeColumns" };
        var look = new StackPanel { Spacing = 6 };
        var statusColours = new StackPanel { Spacing = 6 };
        look.Children.Add(new TextBlock { Text = T("Theme.Look"), FontWeight = FontWeight.SemiBold, Opacity = 0.8 });
        statusColours.Children.Add(new TextBlock { Text = T("Theme.StatusColours"), FontWeight = FontWeight.SemiBold, Opacity = 0.8 });
        foreach (var row in presenter.CustomColours)
            (row.IsStatus ? statusColours : look).Children.Add(ColourRow(row));
        columns.Children.Add(look);
        columns.Children.Add(statusColours);
        _custom.Children.Add(columns);

        _contrast = new TextBlock { Text = T("Theme.ContrastWarning"), TextWrapping = TextWrapping.Wrap, Classes = { "warningText" }, Name = "ColourThemeContrast" };
        _custom.Children.Add(_contrast);

        // Import theme: paste a code (upstream's dialog, here a row under the buttons).
        _importBox = new TextBox { PlaceholderText = ThemePalette.SharePrefix + "…", FontFamily = new FontFamily("monospace"), MinWidth = 320, Name = "ImportThemeCode" };
        _importNote = new TextBlock { Text = ImportPrompt, FontSize = 11, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
        // #332: the name the import is saved under, and whether it is (upstream's Name box and Add to saved themes).
        _importName = new TextBox { PlaceholderText = Language.L("Imported theme"), MaxLength = SavedThemes.MaxNameLength, MinWidth = 220, Name = "ImportThemeName" };
        _importSave = new CheckBox { Content = Language.L("Add to saved themes"), IsChecked = true, Name = "ImportThemeSave" };
        _importSave.IsCheckedChanged += (_, _) => _importName.IsEnabled = _importSave.IsChecked == true;
        var importApply = new Button { Classes = { "rhi" }, Content = T("Theme.ImportButton"), Name = "ImportThemeApply" };
        importApply.Click += (_, _) => Import();
        void ImportOnEnter(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Import();
        }
        _importBox.KeyDown += ImportOnEnter;
        _importName.KeyDown += ImportOnEnter;
        var importRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        importRow.Children.Add(_importBox);
        importRow.Children.Add(importApply);
        _import = new StackPanel { Spacing = 6, IsVisible = false };
        _import.Children.Add(_importNote);
        _import.Children.Add(importRow);
        var importNameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        importNameRow.Children.Add(new TextBlock { Text = Language.L("Name"), VerticalAlignment = VerticalAlignment.Center });
        importNameRow.Children.Add(_importName);
        importNameRow.Children.Add(_importSave);
        _import.Children.Add(importNameRow);
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
        var startFrom = Button("Theme.StartFrom", "Theme.StartFromTip");
        startFrom.Click += (_, _) => ShowStartFromMenu(startFrom);
        var reset = Button("Theme.ResetCustom", "Theme.ResetCustomTip");
        reset.Click += (_, _) => presenter.ResetCustom();
        var share = Button("Theme.Share", "Theme.ShareTip");
        share.Name = "ShareTheme";
        share.Click += (_, _) => UiExceptionGuard.Forget(ShareAsync(), "ShareTheme");
        // #332: Save theme… after Reset to default (upstream's order).
        var save = new Button { Classes = { "rhi" }, Content = Language.L("Save theme..."), Name = "SaveTheme" };
        ToolTip.SetTip(save, Language.L("Saves these colours under a name, so you can switch back to them from the Theme list."));
        ToolTip.SetShowDelay(save, MiddleEllipsisText.TooltipDelay);
        save.Click += (_, _) => ShowSaveFlyout(save);
        var import = Button("Theme.Import", null);
        ToolTip.SetTip(import, Language.L("Paste a theme code someone shared to use their colours, and save it to your saved themes."));
        import.Name = "ImportTheme";
        import.Click += (_, _) =>
        {
            _import.IsVisible = !_import.IsVisible;
            if (_import.IsVisible) _importBox.Focus();
        };
        buttons.Children.Add(startFrom);
        buttons.Children.Add(reset);
        buttons.Children.Add(save);
        buttons.Children.Add(share);
        buttons.Children.Add(import);
        _custom.Children.Add(buttons);

        _custom.Children.Add(_import);

        // #332: Saved themes, under the buttons (upstream BuildSavedThemesSection).
        var savedSection = new StackPanel { Spacing = 8, Margin = new Thickness(0, 6, 0, 0), Name = "SavedThemes" };
        savedSection.Children.Add(new TextBlock { Text = Language.L("Saved themes"), FontWeight = FontWeight.SemiBold, Opacity = 0.8 });
        _savedList = new StackPanel { Spacing = 6, Name = "SavedThemesList" };
        savedSection.Children.Add(_savedList);
        _custom.Children.Add(savedSection);
        panel.Children.Add(_custom);

        _status = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 11, Opacity = 0.8, Name = "ColourThemeStatus" };
        panel.Children.Add(_status);

        presenter.PropertyChanged += OnPresenterChanged;
        foreach (var row in presenter.CustomColours) row.PropertyChanged += OnRowChanged;
        // The presenter outlives the dialog: let go of it when the dialog closes.
        panel.DetachedFromVisualTree += (_, _) =>
        {
            presenter.PropertyChanged -= OnPresenterChanged;
            foreach (var row in presenter.CustomColours) row.PropertyChanged -= OnRowChanged;
        };
        Control = panel;
        Sync();
    }

    public Control Control { get; }

    private Control ColourRow(ThemeColourRow row)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        // A plain brush on purpose: the swatch shows the picked colour itself, not a themed version (upstream).
        var swatch = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1) };
        Theming.ThemeResources.Bind(swatch, Border.BorderBrushProperty, "RhiSwatchBorderBrush");
        var hex = new TextBox { Width = 96, FontFamily = new FontFamily("monospace"), Name = "ThemeColour-" + row.Key, MaxLength = 7 };
        ToolTip.SetTip(hex, UiLocalizationService.Format("Theme.ColourTip", row.Label));
        ToolTip.SetShowDelay(hex, MiddleEllipsisText.TooltipDelay);
        void Commit()
        {
            if (!string.Equals(hex.Text?.Trim(), row.Hex, StringComparison.OrdinalIgnoreCase)) _presenter.SetColour(row.Key, hex.Text);
        }
        hex.LostFocus += (_, _) => Commit();
        hex.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Commit();
        };
        // w14/layouts-a (#301 owner decision): a real colour picker beside the hex field (upstream has one). A drag sends
        // many colours; the last one is applied and saved once the picker has been still for a moment.
        var picker = new ColorPicker
        {
            Name = "ThemeColourPicker-" + row.Key, IsAlphaEnabled = false, IsAlphaVisible = false,
            IsAccentColorsVisible = false, VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(picker, UiLocalizationService.Format("Theme.PickerTip", row.Label));
        ToolTip.SetShowDelay(picker, MiddleEllipsisText.TooltipDelay);
        var settle = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        settle.Tick += (_, _) =>
        {
            settle.Stop();
            var picked = PickedHex(picker.Color);
            if (!string.Equals(picked, row.Hex, StringComparison.OrdinalIgnoreCase)) _presenter.SetColour(row.Key, picked);
        };
        picker.ColorChanged += (_, _) =>
        {
            if (_syncing) return;
            settle.Stop();
            settle.Start();
        };
        line.Children.Add(swatch);
        line.Children.Add(hex);
        line.Children.Add(picker);
        line.Children.Add(new TextBlock { Text = row.Label, VerticalAlignment = VerticalAlignment.Center, MinWidth = 120 });
        _rows[row.Key] = (swatch, hex, picker);
        return line;
    }

    private bool _syncing;

    /// <summary>The #RRGGBB the picker shows (alpha ignored: theme colours are opaque).</summary>
    public static string PickedHex(Color colour) => $"#{colour.R:X2}{colour.G:X2}{colour.B:X2}";

    private static Button Button(string textKey, string? tipKey)
    {
        var button = new Button { Classes = { "rhi" }, Content = T(textKey) };
        if (tipKey is not null) ToolTip.SetTip(button, T(tipKey));
        ToolTip.SetShowDelay(button, MiddleEllipsisText.TooltipDelay);
        return button;
    }

    private static string ImportPrompt => Language.L("Paste a theme code (it starts with RHI-THEME:). It replaces your custom colours and is added to your saved themes.");

    private void ShowStartFromMenu(Control anchor)
    {
        var menu = new ContextMenu();
        for (var i = 0; i < _presenter.PresetNames.Count; i++)
        {
            var index = i;
            var item = new MenuItem { Header = _presenter.PresetNames[i] };
            item.Click += (_, _) => _presenter.StartFrom(index);
            menu.Items.Add(item);
        }
        // #332: then the saved themes, after a line (upstream).
        if (_presenter.Saved.Count > 0) menu.Items.Add(new Separator());
        foreach (var saved in _presenter.Saved)
        {
            var name = saved.Name;
            var item = new MenuItem { Header = name };
            item.Click += (_, _) => _presenter.StartFromSaved(name);
            menu.Items.Add(item);
        }
        anchor.ContextMenu = menu;
        menu.Open(anchor);
    }

    private async Task ShareAsync()
    {
        var code = _presenter.ShareCode;
        var copied = await _copy(code);
        // Without a clipboard the code is shown in the box, ready to copy by hand (upstream shows it in its dialog).
        _status.Text = copied ? T("Theme.Copied") : UiLocalizationService.Format("Theme.CopyByHand", code);
    }

    private void Import()
    {
        var (imported, message) = _presenter.Import(_importBox.Text, _importName.Text, _importSave.IsChecked == true);
        _importNote.Text = imported ? ImportPrompt : message;
        if (!imported) return;
        _importBox.Text = "";
        _importName.Text = "";
        _import.IsVisible = false;
    }

    // ---- #332 saved themes ------------------------------------------------------------------------------------------

    private void RebuildSavedList()
    {
        _savedList.Children.Clear();
        if (_presenter.Saved.Count == 0)
        {
            _savedList.Children.Add(new TextBlock
            {
                Text = Language.L("No saved themes yet. Use Save theme to keep these colours under a name; imported theme codes are saved here too."),
                TextWrapping = TextWrapping.Wrap, FontSize = 11, Opacity = 0.7, Name = "SavedThemesEmpty",
            });
            return;
        }
        foreach (var theme in _presenter.Saved) _savedList.Children.Add(SavedRow(theme));
    }

    /// <summary>"[colour strip] Name | Use | Rename | Delete" (upstream MakeSavedThemeRow).</summary>
    private Control SavedRow(SavedTheme theme)
    {
        var name = theme.Name;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10, Name = "SavedTheme-" + name };
        // The theme's own colours (plain brushes, not themed), so saved themes can be told apart at a glance.
        var palette = SavedThemes.PaletteOf(theme);
        var strip = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var key in new[] { "Background", "Panel", "Text", "Accent", "Buttons", "Installed", "Update", "Warning", "Error" })
            strip.Children.Add(new Border { Width = 12, Height = 16, Background = new SolidColorBrush(Theming.ThemeResources.ToAvalonia(palette.Get(key))) });
        var stripBorder = new Border { CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Child = strip, VerticalAlignment = VerticalAlignment.Center, ClipToBounds = true };
        Theming.ThemeResources.Bind(stripBorder, Border.BorderBrushProperty, "RhiSwatchBorderBrush");
        row.Children.Add(stripBorder);
        var label = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(label, name);
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        buttons.Children.Add(RowButton(Language.L("Use"), Language.L("Switches RHI to this theme's colours."), _ => _presenter.UseSaved(name), "Use"));
        buttons.Children.Add(RowButton(Language.L("Rename"), Language.L("Gives this saved theme a new name."), b => ShowRenameFlyout(b, name), "Rename"));
        buttons.Children.Add(RowButton(Language.L("Delete"), Language.L("Removes this saved theme. The colours RHI shows now stay as they are."), b => ShowDeleteFlyout(b, name), "Delete"));
        Grid.SetColumn(buttons, 2);
        row.Children.Add(buttons);
        return row;
    }

    private static Button RowButton(string text, string tip, Action<Button> click, string role)
    {
        var button = new Button { Classes = { "rhi" }, Content = text, Name = "SavedTheme" + role };
        ToolTip.SetTip(button, tip);
        ToolTip.SetShowDelay(button, MiddleEllipsisText.TooltipDelay);
        button.Click += (_, _) => click(button);
        return button;
    }

    /// <summary>A name box, a note line and a button, shared by Save theme and Rename (upstream MakeNameFlyout).</summary>
    private static (Flyout Flyout, TextBox Box, TextBlock Note, Button Ok) NameFlyout(string intro, string initial, string okText, string name)
    {
        var panel = new StackPanel { Spacing = 8, Width = 320, Name = name };
        panel.Children.Add(new TextBlock { Text = intro, TextWrapping = TextWrapping.Wrap, FontSize = 12 });
        var box = new TextBox { Text = initial, MaxLength = SavedThemes.MaxNameLength, PlaceholderText = Language.L("Theme name"), Name = name + "Box" };
        panel.Children.Add(box);
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, IsVisible = false, Name = name + "Note" };
        panel.Children.Add(note);
        var ok = new Button { Classes = { "rhi", "settingsPrimary" }, Content = okText, Name = name + "Ok" };
        panel.Children.Add(ok);
        var flyout = new Flyout { Content = panel };
        flyout.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        return (flyout, box, note, ok);
    }

    private static void ShowNote(TextBlock note, string? text, bool error)
    {
        note.Text = text ?? "";
        note.Classes.Set("warningText", !error && text is not null);
        note.Classes.Set("errorText", error);
        note.IsVisible = !string.IsNullOrEmpty(text);
    }

    private static void Wire(TextBox box, Button ok, Action run)
    {
        ok.Click += (_, _) => run();
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            run();
        };
    }

    /// <summary>Save theme…: the flyout under the button (upstream ShowSaveThemeFlyout).</summary>
    public Flyout ShowSaveFlyout(Control anchor)
    {
        var (flyout, box, note, ok) = NameFlyout(Language.L("Save your custom colours under a name. You can pick it from the Theme list later."),
            _presenter.SaveThemeInitialName(), Language.L("Save"), "SaveThemeFlyout");
        void UpdateNote() => ShowNote(note, _presenter.SaveThemeNote(box.Text), error: false);
        box.TextChanged += (_, _) => UpdateNote();
        UpdateNote();
        Wire(box, ok, () =>
        {
            if (_presenter.SaveTheme(box.Text) is { } refused) { ShowNote(note, refused, error: true); return; }
            flyout.Hide();
        });
        flyout.ShowAt(anchor);
        return flyout;
    }

    private void ShowRenameFlyout(Control anchor, string name)
    {
        var (flyout, box, note, ok) = NameFlyout(Language.L("New name for \"{0}\".", name), name, Language.L("Rename"), "RenameThemeFlyout");
        box.TextChanged += (_, _) => note.IsVisible = false;
        Wire(box, ok, () =>
        {
            if (_presenter.RenameSaved(name, box.Text) is { } refused) { ShowNote(note, refused, error: true); return; }
            flyout.Hide();
        });
        flyout.ShowAt(anchor);
    }

    private void ShowDeleteFlyout(Control anchor, string name)
    {
        var panel = new StackPanel { Spacing = 8, Width = 320, Name = "DeleteThemeFlyout" };
        panel.Children.Add(new TextBlock { Text = Language.L("Delete the saved theme \"{0}\"? The colours RHI shows now stay as they are.", name), TextWrapping = TextWrapping.Wrap, FontSize = 12 });
        var delete = new Button { Classes = { "rhi", "remove" }, Content = Language.L("Delete"), Name = "DeleteThemeFlyoutOk" };
        panel.Children.Add(delete);
        var flyout = new Flyout { Content = panel };
        delete.Click += (_, _) =>
        {
            if (_presenter.DeleteSaved(name) is null) flyout.Hide();
        };
        flyout.ShowAt(anchor);
    }

    private void OnPresenterChanged(object? sender, PropertyChangedEventArgs e) => Sync();

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is ThemeColourRow row) ShowRow(row);
    }

    private void Sync()
    {
        var names = _presenter.ThemeNames;
        if (_shownNames is null || !_shownNames.SequenceEqual(names))
        {
            _shownNames = names;
            _themes.ItemsSource = names;
        }
        // Round 1 S6: the saved rows follow their names and their colours (saving over a theme keeps its name).
        var saved = string.Join("\n", _presenter.Saved.Select(t => t.Name + "=" + t.Colors));
        if (saved != _shownSaved)
        {
            _shownSaved = saved;
            RebuildSavedList();
        }
        if (_themes.SelectedIndex != _presenter.SelectedThemeIndex) _themes.SelectedIndex = _presenter.SelectedThemeIndex;
        _custom.IsVisible = _presenter.IsCustom;
        _contrast.IsVisible = _presenter.ContrastWarning;
        if (!string.IsNullOrEmpty(_presenter.Status)) _status.Text = _presenter.Status;
        foreach (var row in _presenter.CustomColours) ShowRow(row);
    }

    private void ShowRow(ThemeColourRow row)
    {
        if (!_rows.TryGetValue(row.Key, out var controls)) return;
        controls.Hex.Text = row.Hex;
        var known = ThemePalette.TryHex(row.Hex, out var colour);
        controls.Swatch.Background = known ? new SolidColorBrush(Theming.ThemeResources.ToAvalonia(colour)) : Brushes.Transparent;
        if (!known || string.Equals(PickedHex(controls.Picker.Color), row.Hex, StringComparison.OrdinalIgnoreCase)) return;
        _syncing = true;
        try { controls.Picker.Color = Theming.ThemeResources.ToAvalonia(colour); }
        finally { _syncing = false; }
    }

    /// <summary>The Settings dialog was reset or reopened: the saved choice again.</summary>
    public void Reload()
    {
        _presenter.Load();
        Sync();
    }
}
