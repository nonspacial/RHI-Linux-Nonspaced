using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Views;

/// <summary>
/// #296 (upstream 2.8.9 Settings mock-up, Themes/DarkTheme.xaml Settings* styles): the one layout every Settings row uses —
/// cards with a title, setting rows with the name on the left and the control on the right, a short help line under the
/// row and the full explanation as the tooltip — plus upstream's red destructive buttons and their confirmations, which
/// default to Cancel. Colours come from the App.axaml resources (Border.settingsCard, TextBlock.settingsHelp, …), so
/// colour themes apply.
/// </summary>
internal static class SettingsLayout
{
    private static string T(string key) => UiLocalizationService.Text(key);

    /// <summary>A section's heading: title and one line saying what it holds.</summary>
    public static Control SectionHeader(string title, string description)
    {
        var header = new StackPanel { Spacing = 3, Classes = { "settingsSectionHeader" } };
        header.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.Bold, Classes = { "settingsSectionTitle" } });
        header.Children.Add(new TextBlock { Text = description, FontSize = 12, TextWrapping = TextWrapping.Wrap, Classes = { "settingsHelp" } });
        return header;
    }

    /// <summary>A card: title, optional description, then its rows.</summary>
    public static Border Card(string title, string? description, params Control?[] children)
    {
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Classes = { "settingsCardTitle" } });
        if (!string.IsNullOrWhiteSpace(description)) body.Children.Add(Help(description));
        foreach (var child in children)
            if (child is not null) body.Children.Add(child);
        return new Border { Classes = { "settingsCard" }, Child = body };
    }

    /// <summary>
    /// #330 (upstream 2.9.6.4 SettingsHandler.CardParts <c>MakeCardHead</c> + <c>MakeTwoColumns</c>): a card with a title, one
    /// short line and a More link that unfolds the long explanation in place, then its rows in two columns (left, a 1 px
    /// divider, right) that stack on a narrow window. The long text is also the link's tooltip, so Find a setting finds it
    /// while it is folded away.
    /// </summary>
    public static Border Card(string title, string? shortText, string? moreText, IEnumerable<Control?> left, IEnumerable<Control?>? right = null,
        string? moreWarning = null)
    {
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(CardHead(title, shortText, moreText, moreWarning));
        var leftItems = left.Where(c => c is not null).Cast<Control>().ToList();
        var rightItems = right?.Where(c => c is not null).Cast<Control>().ToList() ?? [];
        if (rightItems.Count == 0) foreach (var child in leftItems) body.Children.Add(child);
        else body.Children.Add(TwoColumns(leftItems, rightItems));
        return new Border { Classes = { "settingsCard" }, Child = body };
    }

    /// <summary>The card's title, short line and (with <paramref name="moreText"/> or <paramref name="moreWarning"/>) More.</summary>
    public static StackPanel CardHead(string title, string? shortText, string? moreText = null, string? moreWarning = null, bool asSubHeading = false)
    {
        var head = new StackPanel { Spacing = 3 };
        head.Children.Add(asSubHeading
            ? SubHeading(title)
            : new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Classes = { "settingsCardTitle" } });
        if (string.IsNullOrWhiteSpace(moreText) && string.IsNullOrWhiteSpace(moreWarning))
        {
            if (!string.IsNullOrWhiteSpace(shortText)) head.Children.Add(Help(shortText));
            return head;
        }
        var more = new StackPanel { Spacing = 6, Margin = new Thickness(0, 4, 0, 2), IsVisible = false, Name = "SettingsMoreText" };
        if (!string.IsNullOrWhiteSpace(moreText)) more.Children.Add(Help(moreText));
        if (!string.IsNullOrWhiteSpace(moreWarning))
            more.Children.Add(new TextBlock { Text = moreWarning, FontSize = 11, TextWrapping = TextWrapping.Wrap, Classes = { "settingsHelp", "cogWarning" } });
        var tip = string.Join("\n\n", new[] { moreText, moreWarning }.Where(t => !string.IsNullOrWhiteSpace(t)));
        var link = new Button
        {
            Content = T("More"), Padding = new Thickness(6, 0, 6, 1), MinHeight = 0, VerticalAlignment = VerticalAlignment.Top,
            Classes = { "settingsMore" }, Name = "SettingsMore"
        };
        Avalonia.Automation.AutomationProperties.SetName(link, UiLocalizationService.Format("More about {0}", title));
        Tip(link, tip);
        link.Click += (_, _) =>
        {
            more.IsVisible = !more.IsVisible;
            link.Content = more.IsVisible ? T("Less") : T("More");
            ToolTip.SetTip(link, more.IsVisible ? null : tip); // the tooltip only repeats the text while it is folded
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        var line = Help(shortText ?? "");
        row.Children.Add(line);
        Grid.SetColumn(link, 1);
        row.Children.Add(link);
        head.Children.Add(row);
        head.Children.Add(more);
        return head;
    }

    /// <summary>Upstream's two card columns with a divider; one column under the other below <see cref="TwoColumnMinWidth"/>.</summary>
    public static Control TwoColumns(IEnumerable<Control> left, IEnumerable<Control> right)
    {
        var l = new StackPanel { Spacing = 9, Name = "SettingsColumnLeft" };
        foreach (var child in left) l.Children.Add(child);
        var r = new StackPanel { Spacing = 9, Name = "SettingsColumnRight" };
        foreach (var child in right) r.Children.Add(child);
        return new SettingsColumns(l, r);
    }

    /// <summary>Below this card width the two columns stack (two 300 px columns with their 41 px gap still fit above it).</summary>
    public const double TwoColumnMinWidth = 640;

    /// <summary>
    /// #330 (upstream 2.9.6.4 <c>MakeRowMenuButton</c>): a list row's less-used actions (rename, move, delete…) behind a "⋯"
    /// button, so a row shows Edit… and the menu. Danger items come last, red, after a separator.
    /// </summary>
    public static Button RowMenu(string rowName, IEnumerable<RowAction> actions, string? name = null)
    {
        var button = new Button { Content = "⋯", Padding = new Thickness(10, 6), Classes = { "settingsRowMenu" } };
        if (name is not null) button.Name = name;
        var label = UiLocalizationService.Format("More actions for {0}", rowName);
        Tip(button, label);
        Avalonia.Automation.AutomationProperties.SetName(button, label);
        var items = new List<Control>();
        var separated = false;
        foreach (var action in actions)
        {
            if (action.Danger && !separated && items.Count > 0) { items.Add(new Separator()); separated = true; }
            var item = new MenuItem { Header = action.Text, IsEnabled = action.Enabled, Name = action.Name };
            if (action.Danger) Danger(item);
            Tip(item, action.Tip);
            var run = action.Run;
            item.Click += (_, _) => run();
            items.Add(item);
        }
        button.Flyout = new MenuFlyout { ItemsSource = items, Placement = PlacementMode.BottomEdgeAlignedRight };
        return button;
    }

    /// <summary>A "⋯" menu's red item (upstream's AccentRed): set on the item itself, which the menu theme's colour would override.</summary>
    public static MenuItem Danger(MenuItem item)
    {
        item.Classes.Add("danger");
        Theming.ThemeResources.Bind(item, TemplatedControl.ForegroundProperty, "RhiRemoveForegroundBrush");
        return item;
    }

    /// <summary>A heading inside a card ("Keys and screenshots").</summary>
    public static TextBlock SubHeading(string text, string? tip = null)
    {
        var heading = new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Classes = { "settingsHead" } };
        Tip(heading, tip);
        return heading;
    }

    /// <summary>The short explanation under a setting.</summary>
    public static TextBlock Help(string text)
        => new() { Text = text, FontSize = 11, TextWrapping = TextWrapping.Wrap, Classes = { "settingsHelp" } };

    /// <summary>
    /// One setting: name left, control right, the help line under both, the tooltip on the name and the control. A row is a
    /// Border (class settingsRow) so Find a setting can outline it.
    /// </summary>
    public static Border Row(string label, Control control, string? help = null, string? tip = null)
    {
        var grid = new SettingsRowGrid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16, RowSpacing = 3 };
        var name = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Classes = { "settingsLabel" } };
        grid.Children.Add(name);
        if (control is ComboBox { MinWidth: < 160 } combo) combo.MinWidth = 160; // every Off / On lines up
        control.HorizontalAlignment = HorizontalAlignment.Right;
        control.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(control);
        Grid.SetColumn(control, 1);
        Tip(name, tip ?? help);
        if (tip is not null && ToolTip.GetTip(control) is null) Tip(control, tip);
        if (!string.IsNullOrWhiteSpace(help))
        {
            grid.RowDefinitions = new RowDefinitions("Auto,Auto");
            var line = Help(help);
            grid.Children.Add(line);
            Grid.SetRow(line, 1);
            Grid.SetColumnSpan(line, 2);
        }
        return new Border { Classes = { "settingsRow" }, Child = grid };
    }

    /// <summary>A block that is not a name/control pair (a list, a button row) kept as one outlined row.</summary>
    public static Border Block(Control content) => new() { Classes = { "settingsRow" }, Child = content };

    /// <summary>Buttons side by side, wrapping on a narrow window.</summary>
    public static WrapPanel Buttons(params Control[] buttons)
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
        foreach (var button in buttons) row.Children.Add(button);
        return row;
    }

    public static Button Button(string text, string? tip = null, string? name = null)
    {
        var button = new Button { Content = text, Padding = new Thickness(12, 6) };
        if (name is not null) button.Name = name;
        Tip(button, tip);
        return button;
    }

    /// <summary>A primary action ("Write these to all games").</summary>
    public static Button Primary(string text, string? tip = null, string? name = null)
    {
        var button = Button(text, tip, name);
        button.Classes.Add("settingsPrimary");
        return button;
    }

    /// <summary>Upstream's red destructive button; pair it with <see cref="ConfirmAsync"/>.</summary>
    public static Button Danger(string text, string? tip = null, string? name = null)
    {
        var button = Button(text, tip, name);
        button.Classes.Add("rhi");
        button.Classes.Add("remove");
        return button;
    }

    public static void Tip(Control control, string? tip)
    {
        if (string.IsNullOrWhiteSpace(tip)) return;
        ToolTip.SetTip(control, tip);
        ToolTip.SetShowDelay(control, MiddleEllipsisText.TooltipDelay);
    }

    /// <summary>An Off / On dropdown (upstream's boolean settings), kept in step with <paramref name="get"/>.</summary>
    public static ComboBox OnOff(Func<bool> get, Action<bool> set, INotifyPropertyChanged? source = null, string? property = null, string? name = null)
        => Choice(OptionLists.OffOn.Items, () => OptionLists.OffOn.Display(get()), value => set(OptionLists.OffOn.Value(value)), source, property, name);

    /// <summary>A Show / Hide dropdown (#312), kept in step with <paramref name="get"/>.</summary>
    public static ComboBox ShowHide(Func<bool> get, Action<bool> set, INotifyPropertyChanged? source = null, string? property = null, string? name = null)
    {
        string[] items = [T("Set.Show"), T("Set.Hide")];
        return Choice(items, () => get() ? items[0] : items[1], value => set(value == items[0]), source, property, name);
    }

    /// <summary>A dropdown of <paramref name="items"/> that writes the picked item back and follows the source's changes.</summary>
    public static ComboBox Choice(IReadOnlyList<string> items, Func<string?> get, Action<string> set,
        INotifyPropertyChanged? source = null, string? property = null, string? name = null, double minWidth = 160)
        => Choice<string>(items, get, set, source, property, name, minWidth);

    /// <summary>A dropdown of <typeparamref name="T"/> items shown by their ToString (#328: the Language row binds its
    /// LanguageChoice, so two languages with the same name still save the one picked).</summary>
    public static ComboBox Choice<T>(IReadOnlyList<T> items, Func<T?> get, Action<T> set,
        INotifyPropertyChanged? source = null, string? property = null, string? name = null, double minWidth = 160) where T : class
    {
        var combo = new ComboBox { ItemsSource = items, SelectedItem = get(), MinWidth = minWidth, MaxDropDownHeight = 320 };
        if (name is not null) combo.Name = name;
        var syncing = false;
        combo.SelectionChanged += (_, _) =>
        {
            if (syncing || combo.SelectedItem is not T picked || Equals(picked, get())) return;
            set(picked);
            // w14 final review m6: a refused save leaves the value as it was; the dropdown shows it again.
            if (get() is var saved && !Equals(saved, picked))
            {
                syncing = true;
                try { combo.SelectedItem = saved; }
                finally { syncing = false; }
            }
        };
        Follow(combo, source, property, () =>
        {
            syncing = true;
            try { combo.SelectedItem = get(); }
            finally { syncing = false; }
        });
        return combo;
    }

    /// <summary>A text box committed on Enter or when it loses focus (a typed path is not saved on every key).</summary>
    public static TextBox Text(Func<string?> get, Action<string> set, INotifyPropertyChanged? source = null, string? property = null,
        string? placeholder = null, string? name = null, double minWidth = 300)
    {
        var box = new TextBox { Text = get() ?? "", PlaceholderText = placeholder, MinWidth = minWidth };
        if (name is not null) box.Name = name;
        void Commit()
        {
            var value = box.Text ?? "";
            if (value != (get() ?? "")) set(value);
        }
        box.LostFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(); };
        Follow(box, source, property, () => { if (!box.IsFocused) box.Text = get() ?? ""; });
        return box;
    }

    /// <summary>How a row's resync runs after its source changed: on the UI thread (tests run it in place).</summary>
    internal static Action<Action> RunOnUi { get; set; } = sync => Avalonia.Threading.Dispatcher.UIThread.Post(sync);

    /// <summary>Keeps <paramref name="control"/> in step with <paramref name="source"/> from the start, then while it is shown.</summary>
    private static void Follow(Control control, INotifyPropertyChanged? source, string? property, Action sync)
    {
        if (source is null) return;
        PropertyChangedEventHandler handler = (_, e) =>
        {
            if (property is null || e.PropertyName == property) RunOnUi(sync);
        };
        source.PropertyChanged += handler;
        control.AttachedToVisualTree += (_, _) => { source.PropertyChanged -= handler; source.PropertyChanged += handler; };
        control.DetachedFromVisualTree += (_, _) => source.PropertyChanged -= handler;
    }

    /// <summary>
    /// Upstream's confirmation for a destructive action: the message, Cancel (the default: Enter and Esc both cancel) and
    /// the red action. True only when the action is clicked.
    /// </summary>
    public static Task<bool> ConfirmAsync(Window? owner, string title, string message, string accept)
    {
        if (owner is null) return Task.FromResult(false);
        var cancel = new Button { Content = T("Win.Cancel"), Padding = new Thickness(14, 7), IsDefault = true, IsCancel = true, Name = "ConfirmCancel" };
        var yes = Danger(accept, name: "ConfirmAccept");
        yes.Padding = new Thickness(14, 7);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, ItemSpacing = 8, LineSpacing = 8 };
        buttons.Children.Add(cancel);
        buttons.Children.Add(yes);
        var panel = new StackPanel { Spacing = 14, Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(buttons);
        var dialog = new Window
        {
            Title = title,
            Width = 520,
            MinWidth = 280,
            MaxWidth = Math.Max(280, owner.Bounds.Width - 40),
            MaxHeight = Math.Max(200, owner.Bounds.Height),
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }
        };
        cancel.Click += (_, _) => dialog.Close(false);
        yes.Click += (_, _) => dialog.Close(true);
        dialog.Opened += (_, _) => cancel.Focus();
        return dialog.ShowDialog<bool>(owner);
    }
}

/// <summary>
/// #330: a setting row's grid (name | control, help under both). In a half-width card column a wide control (a hotkey
/// editor) would squeeze the name to a letter per line, so when the name would get less than <see cref="MinLabelWidth"/>
/// the control goes under the name instead, left-aligned, and the help line under it.
/// </summary>
internal sealed class SettingsRowGrid : Grid
{
    public const double MinLabelWidth = 120;

    /// <summary>The control is under the name (the last layout pass).</summary>
    public bool Stacked { get; private set; }

    protected override Size MeasureOverride(Size constraint)
    {
        if (Children.Count >= 2 && !double.IsInfinity(constraint.Width))
        {
            var control = Children[1];
            control.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var stack = constraint.Width - control.DesiredSize.Width - ColumnSpacing < MinLabelWidth;
            if (stack != Stacked) PlaceControl(stack);
        }
        return base.MeasureOverride(constraint);
    }

    private void PlaceControl(bool stacked)
    {
        Stacked = stacked;
        var control = Children[1];
        var help = Children.Count > 2 ? Children[2] : null;
        RowDefinitions = new RowDefinitions(stacked ? (help is null ? "Auto,Auto" : "Auto,Auto,Auto") : (help is null ? "Auto" : "Auto,Auto"));
        SetRow(control, stacked ? 1 : 0);
        SetColumn(control, stacked ? 0 : 1);
        SetColumnSpan(control, stacked ? 2 : 1);
        control.HorizontalAlignment = stacked ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        if (help is not null) SetRow(help, stacked ? 2 : 1);
    }
}

/// <summary>One entry of a list row's "⋯" menu (<see cref="SettingsLayout.RowMenu"/>).</summary>
internal sealed record RowAction(string Text, string? Tip, Action Run, bool Enabled = true, bool Danger = false, string? Name = null);

/// <summary>
/// #330: a Settings card's two columns (upstream's <c>[* | 1 px divider | *]</c> grid). Side by side with a divider while the
/// card is at least <see cref="SettingsLayout.TwoColumnMinWidth"/> wide, one above the other below it.
/// </summary>
internal sealed class SettingsColumns : Panel
{
    private const double Gap = 20;
    private readonly Border _divider = new() { Width = 1, Classes = { "settingsDivider" } };

    public SettingsColumns(Control left, Control right)
    {
        Left = left;
        Right = right;
        Children.Add(left);
        Children.Add(_divider);
        Children.Add(right);
        Name = "SettingsColumns";
    }

    public Control Left { get; }
    public Control Right { get; }

    /// <summary>The columns are side by side (the last layout pass).</summary>
    public bool SideBySide { get; private set; } = true;

    private static bool Wide(double width) => double.IsInfinity(width) || width >= SettingsLayout.TwoColumnMinWidth;

    protected override Size MeasureOverride(Size availableSize)
    {
        SideBySide = Wide(availableSize.Width);
        _divider.IsVisible = SideBySide;
        if (!SideBySide)
        {
            Left.Measure(availableSize);
            Right.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            return new Size(Math.Max(Left.DesiredSize.Width, Right.DesiredSize.Width), Left.DesiredSize.Height + 9 + Right.DesiredSize.Height);
        }
        var column = double.IsInfinity(availableSize.Width) ? double.PositiveInfinity : Math.Max(0, (availableSize.Width - 2 * Gap - 1) / 2);
        var child = new Size(column, availableSize.Height);
        Left.Measure(child);
        Right.Measure(child);
        _divider.Measure(new Size(1, availableSize.Height));
        var width = double.IsInfinity(column) ? Left.DesiredSize.Width + Right.DesiredSize.Width + 2 * Gap + 1 : availableSize.Width;
        return new Size(width, Math.Max(Left.DesiredSize.Height, Right.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (!SideBySide)
        {
            Left.Arrange(new Rect(0, 0, finalSize.Width, Left.DesiredSize.Height));
            Right.Arrange(new Rect(0, Left.DesiredSize.Height + 9, finalSize.Width, Right.DesiredSize.Height));
            return finalSize;
        }
        var column = Math.Max(0, (finalSize.Width - 2 * Gap - 1) / 2);
        Left.Arrange(new Rect(0, 0, column, finalSize.Height));
        _divider.Arrange(new Rect(column + Gap, 0, 1, finalSize.Height));
        Right.Arrange(new Rect(column + 2 * Gap + 1, 0, column, finalSize.Height));
        return finalSize;
    }
}
