// w15/library (#341–#345): the window's side of Uninstall game…, safe mode, the sort button, Manage collections with the
// Ctrl / Shift multi-select bulk menu, and Shift + click Refresh. The logic is in the view model's Library, SafeMode,
// UninstallGame and GameRefresh parts and in CollectionsPresenter / ManageCollectionsViewModel.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using RHI.Core.Models;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Views;

public partial class MainWindow
{
    private bool _refreshShiftHeld;

    private void InitializeLibraryFeatures()
    {
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not MainWindowViewModel vm) return;
            vm.ConfirmGameRefreshAsync = prompt => ShowConfirmationAsync(prompt.Title, prompt.Body, prompt.RefreshText, height: double.NaN);
            vm.ConfirmUninstallGameAsync = ShowUninstallGameAsync;
            vm.Collections.AskNewCollectionManyAsync = NewCollectionManyAsync;
            vm.Collections.OpenManagerAsync = ManageCollectionsAsync;
        };
        Activated += (_, _) => (DataContext as MainWindowViewModel)?.OnWindowActivated(); // #343: Last played follows Steam
        // #345: whether Shift is held when Refresh is clicked (pointer) or pressed (keyboard).
        AddHandler(PointerPressedEvent, (_, e) => _refreshShiftHeld = e.KeyModifiers.HasFlag(KeyModifiers.Shift), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, (_, e) => _refreshShiftHeld = e.KeyModifiers.HasFlag(KeyModifiers.Shift), RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>Refresh, or with Shift held a full refresh of the selected game only (upstream 2.9.6.10).</summary>
    private void TopBarRefresh_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var command = _refreshShiftHeld ? (System.Windows.Input.ICommand)vm.RefreshSelectedGameCommand : vm.RefreshCommand;
        _refreshShiftHeld = false;
        if (command.CanExecute(null)) command.Execute(null);
    }

    // ── #344: several picked games ───────────────────────────────────────────

    /// <summary>The picked games when more than one is picked and <paramref name="row"/> is one of them; else null.</summary>
    internal static IReadOnlyList<GameRowViewModel>? PickedRows(ListBox list, GameRowViewModel row)
    {
        var picked = list.SelectedItems?.OfType<GameRowViewModel>().ToArray() ?? [];
        return picked.Length > 1 && picked.Contains(row) ? picked : null;
    }

    private void ShowBulkMenu(MainWindowViewModel vm, IReadOnlyList<GameRowViewModel> picked, Control anchor, bool atPointer)
    {
        OpenCardMenu?.Hide();
        var menu = new MenuFlyout { Placement = atPointer ? PlacementMode.Pointer : PlacementMode.BottomEdgeAlignedLeft, ShowMode = FlyoutShowMode.Standard };
        menu.FlyoutPresenterClasses.Add(OverflowMenuClass);
        foreach (var entry in vm.Collections.BulkMenuFor(picked.Select(r => r.Game).ToArray()))
        {
            if (entry.SeparatorBefore && menu.Items.Count > 0) menu.Items.Add(new Separator());
            menu.Items.Add(CardMenuEntry(entry));
        }
        menu.Closed += (_, _) => { if (ReferenceEquals(OpenCardMenu, menu)) OpenCardMenu = null; };
        OpenCardMenu = menu;
        menu.ShowAt(anchor);
    }

    /// <summary>The bulk menu's "New collection with these games…".</summary>
    internal Task NewCollectionManyAsync(IReadOnlyList<DetectedGame> games)
    {
        if (DataContext is not MainWindowViewModel vm) return Task.CompletedTask;
        return ShowCollectionNameDialogAsync(vm.Collections, T("Coll.NewTitle"), TF("Coll.NewPromptMany", games.Count), T("Coll.Create"), "", null,
            name => vm.Collections.CreateWith(name, games));
    }

    /// <summary>Manage collections (the Manage chip, a chip's or a game's menu, the bulk menu).</summary>
    internal async Task ManageCollectionsAsync(string? selected)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var model = new ManageCollectionsViewModel(vm.Collections, () => vm.AllLibraryGames, selected);
        var view = new ManageCollectionsView(model);
        var dialog = new Window
        {
            Title = T("Coll.ManageTitle"), Width = 820, Height = 600, MinWidth = 520, MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = view,
        };
        view.CloseRequested += () => dialog.Close(null);
        dialog.Closed += (_, _) => view.Detach();
        await ShowFittedDialogAsync<object?>(dialog);
    }

    // ── #341: Uninstall game… ────────────────────────────────────────────────

    private async Task<MainWindowViewModel.UninstallGameChoice?> ShowUninstallGameAsync(MainWindowViewModel.UninstallGamePrompt prompt)
    {
        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(18) };
        var direct = new StackPanel { Spacing = 8 };
        foreach (var line in prompt.Lines) direct.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(direct);
        var store = new StackPanel { Spacing = 8, IsVisible = false };
        foreach (var line in prompt.StoreLines) store.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap });
        CheckBox? letSteam = null;
        if (prompt.LetSteamText is { } steamText)
        {
            letSteam = new CheckBox { Content = steamText, Name = "UninstallLetSteam" };
            letSteam.IsCheckedChanged += (_, _) =>
            {
                direct.IsVisible = letSteam.IsChecked != true;
                store.IsVisible = letSteam.IsChecked == true;
            };
            panel.Children.Add(letSteam);
        }
        panel.Children.Add(store);
        panel.Children.Add(new TextBlock { Text = prompt.KeptNote, TextWrapping = TextWrapping.Wrap, Opacity = 0.75 });
        var go = new Button { Content = prompt.UninstallText, Padding = new Thickness(14, 7), Name = "UninstallGameGo" };
        var cancel = new Button { Content = T("Win.Cancel"), Padding = new Thickness(14, 7), Name = "UninstallGameCancel" };
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, ItemSpacing = 8, LineSpacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(go);
        panel.Children.Add(buttons);
        var dialog = new Window
        {
            Title = prompt.Title, Width = 560, MinWidth = 320, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
        };
        cancel.Click += (_, _) => dialog.Close(null);
        go.Click += (_, _) => dialog.Close(new MainWindowViewModel.UninstallGameChoice(letSteam?.IsChecked == true));
        dialog.Opened += (_, _) => cancel.Focus(); // Cancel is the safe answer
        return await ShowFittedDialogAsync<MainWindowViewModel.UninstallGameChoice?>(dialog);
    }
}

/// <summary>
/// w15/library (#344, upstream 2.9.5 <c>CollectionManagerDialog</c>): the Manage collections window. Left: COLLECTIONS with
/// New, Rename, Move up, Move down and Delete (inline name box and inline delete confirmation, as upstream). Right: the
/// picked collection's games or all games (In collection | All games), a search, Add all / Remove all on everything the
/// search finds, and a tick per game; members RHI no longer finds are listed as "not detected". State:
/// <see cref="ManageCollectionsViewModel"/>. The window around it is <see cref="MainWindow.ManageCollectionsAsync"/>'s.
/// </summary>
public sealed class ManageCollectionsView : ContentControl
{
    private static string T(string key) => Localization.UiLocalizationService.Text(key);
    private static string TF(string key, params object?[] args) => Localization.UiLocalizationService.Format(key, args);

    private readonly ManageCollectionsViewModel _model;
    private readonly StackPanel _collections = new() { Spacing = 4, Name = "ManageCollectionsList" };
    private readonly StackPanel _editor = new() { Spacing = 6, IsVisible = false, Name = "ManageCollectionsEditor" };
    private readonly StackPanel _games = new() { Spacing = 2, Name = "ManageCollectionsGames" };
    private readonly TextBox _search = new() { Name = "ManageCollectionsSearch", MinWidth = 220 };
    private readonly SegmentedButtons _view;
    private readonly Button _addAll = new() { Name = "ManageCollectionsAddAll", Padding = new Thickness(10, 4) };
    private readonly Button _removeAll = new() { Name = "ManageCollectionsRemoveAll", Padding = new Thickness(10, 4) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.8, Name = "ManageCollectionsStatus" };
    private readonly TextBlock _empty = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Name = "ManageCollectionsSubtitle" };
    private readonly Button _rename, _up, _down, _delete;
    private bool _confirmBulkRemove;

    /// <summary>Rows shown at first and per "Show more" (upstream shows the list in pages so a big library stays quick).</summary>
    internal const int Page = 200;
    private int _shown = Page;

    /// <summary>Close was clicked.</summary>
    public event Action? CloseRequested;

    /// <summary>The window closed: the view stops following the model.</summary>
    public void Detach() => _model.Refreshed -= Rebuild;

    public ManageCollectionsView(ManageCollectionsViewModel model)
    {
        _model = model;

        var heading = new TextBlock { Text = T("Coll.Heading"), FontWeight = FontWeight.SemiBold, Opacity = 0.8 };
        var create = Make(T("Coll.NewButton"), "ManageCollectionsNew", () => StartEdit(null));
        ToolTip.SetTip(create, T("Coll.NewButtonTip"));
        _rename = Make(T("Coll.RenameShort"), "ManageCollectionsRename", () => StartEdit(_model.Selected));
        _up = Make(T("Coll.MoveUp"), "ManageCollectionsUp", () => _model.Move(-1));
        ToolTip.SetTip(_up, T("Coll.MoveUpTip"));
        _down = Make(T("Coll.MoveDown"), "ManageCollectionsDown", () => _model.Move(1));
        ToolTip.SetTip(_down, T("Coll.MoveDownTip"));
        _delete = Make(T("Coll.DeleteShort"), "ManageCollectionsDelete", StartDelete);
        ToolTip.SetTip(_delete, T("Coll.DeleteTip"));
        var actions = new WrapPanel { ItemSpacing = 6, LineSpacing = 6 };
        foreach (var b in new[] { create, _rename, _up, _down, _delete }) actions.Children.Add(b);
        var left = new DockPanel { Width = 260, Margin = new Thickness(0, 0, 16, 0) };
        var leftTop = new StackPanel { Spacing = 8 };
        leftTop.Children.Add(heading);
        leftTop.Children.Add(actions);
        leftTop.Children.Add(_editor);
        DockPanel.SetDock(leftTop, Dock.Top);
        left.Children.Add(leftTop);
        left.Children.Add(new ScrollViewer { Content = _collections, Margin = new Thickness(0, 8, 0, 0) });

        _search.PlaceholderText = T("Coll.SearchGames");
        _search.TextChanged += (_, _) => { _shown = Page; _confirmBulkRemove = false; _model.Search = _search.Text ?? ""; };
        _view = new SegmentedButtons([T("Coll.InCollection"), T("Coll.AllGames")], [T("Coll.InCollectionTip"), T("Coll.AllGamesTip")],
            index => { _shown = Page; _confirmBulkRemove = false; _model.ShowAll = index == 1; });
        _addAll.Click += (_, _) => _model.Bulk(true);
        ToolTip.SetTip(_addAll, T("Coll.AddAllTip"));
        _removeAll.Click += (_, _) =>
        {
            // Two clicks, as upstream: the first says how many go.
            if (!_confirmBulkRemove) { _confirmBulkRemove = true; Rebuild(); return; }
            _confirmBulkRemove = false;
            _model.Bulk(false);
        };
        ToolTip.SetTip(_removeAll, T("Coll.RemoveAllTip"));
        var tools = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
        tools.Children.Add(_search);
        tools.Children.Add(_view);
        tools.Children.Add(_addAll);
        tools.Children.Add(_removeAll);
        var right = new DockPanel();
        var rightTop = new StackPanel { Spacing = 8 };
        rightTop.Children.Add(tools);
        rightTop.Children.Add(_empty);
        DockPanel.SetDock(rightTop, Dock.Top);
        right.Children.Add(rightTop);
        right.Children.Add(new ScrollViewer { Content = _games, Margin = new Thickness(0, 8, 0, 0), HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });

        var close = new Button { Content = T("Coll.Close"), Padding = new Thickness(14, 7), Name = "ManageCollectionsClose", HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => CloseRequested?.Invoke();
        var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(close, Dock.Right);
        bottom.Children.Add(close);
        bottom.Children.Add(_status);
        var root = new DockPanel { Margin = new Thickness(18) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        DockPanel.SetDock(left, Dock.Left);
        root.Children.Add(bottom);
        root.Children.Add(left);
        root.Children.Add(right);
        Content = root;

        _model.Refreshed += Rebuild;
        _model.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ManageCollectionsViewModel.Status)) _status.Text = _model.Status; };
        Rebuild();
    }

    private static Button Make(string text, string name, Action click)
    {
        var button = new Button { Content = text, Name = name, Padding = new Thickness(10, 4) };
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>Redraws both sides from the model.</summary>
    internal void Rebuild()
    {
        _collections.Children.Clear();
        foreach (var (name, count) in _model.Collections)
        {
            var button = new ToggleButton
            {
                Content = name.Replace("_", "__", StringComparison.Ordinal) + "  (" + count + ")",
                IsChecked = name == _model.Selected, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Name = "ManageCollection-" + name,
            };
            ToolTip.SetTip(button, count == 1 ? TF("Coll.CountTipOne", name) : TF("Coll.CountTip", name, count));
            button.Click += (_, _) => { _shown = Page; _confirmBulkRemove = false; _model.Selected = name; };
            _collections.Children.Add(button);
        }
        if (!_model.HasCollections)
            _collections.Children.Add(new TextBlock { Text = T("Coll.NoneYet"), TextWrapping = TextWrapping.Wrap, Opacity = 0.75 });
        _rename.IsEnabled = _delete.IsEnabled = _model.Selected is not null;
        _up.IsEnabled = _model.CanMoveUp;
        _down.IsEnabled = _model.CanMoveDown;

        _games.Children.Clear();
        var entries = _model.Entries;
        var searching = !string.IsNullOrWhiteSpace(_model.Search);
        _search.IsEnabled = _view.IsEnabled = _model.Selected is not null;
        _addAll.Content = _model.AddAllText;
        _addAll.IsVisible = _model.Selected is not null && _model.ToAdd > 0;
        _removeAll.Content = _confirmBulkRemove ? (_model.ToRemove == 1 ? T("Coll.RemoveAllConfirmOne") : TF("Coll.RemoveAllConfirm", _model.ToRemove)) : _model.RemoveAllText;
        _removeAll.IsVisible = _model.Selected is not null && _model.ToRemove > 0;
        var members = _model.Collections.FirstOrDefault(c => c.Name == _model.Selected).Count;
        _empty.Text = _model.Selected is null ? "" : entries.Count > 0 ? (members == 1 ? T("Coll.SubtitleOne") : TF("Coll.Subtitle", members))
            : searching ? TF("Coll.NoMatch", _model.Search.Trim())
            : _model.ShowAll ? T("Coll.NoGamesDetected") : T("Coll.NoGamesInCollection");
        foreach (var entry in entries.Take(_shown))
        {
            var box = new CheckBox
            {
                IsChecked = entry.IsMember, Tag = entry,
                Content = entry.Note.Length == 0 ? entry.Name : entry.Name + "  · " + entry.Note,
            };
            if (entry.Game is null) ToolTip.SetTip(box, TF("Coll.NotDetectedTip", entry.Name));
            box.IsCheckedChanged += (_, _) => _model.SetMember(entry, box.IsChecked == true);
            _games.Children.Add(box);
        }
        if (entries.Count > _shown)
        {
            var more = new Button { Content = TF("Coll.ShowMore", entries.Count - _shown), Padding = new Thickness(10, 4) };
            more.Click += (_, _) => { _shown += Page; Rebuild(); };
            _games.Children.Add(more);
        }
    }

    /// <summary>The inline name box: a new collection (<paramref name="renaming"/> null) or a new name.</summary>
    private void StartEdit(string? renaming)
    {
        _editor.Children.Clear();
        _editor.IsVisible = true;
        var box = new TextBox
        {
            Text = renaming ?? _model.NextFreeName(), MaxLength = RHI.Platform.Linux.Settings.LinuxGameCollections.MaxNameLength,
            Name = "ManageCollectionsName",
        };
        var save = new Button { Content = renaming is null ? T("Coll.Create") : T("Coll.Save"), Name = "ManageCollectionsSave", Padding = new Thickness(10, 4) };
        var cancel = new Button { Content = T("Win.Cancel"), Padding = new Thickness(10, 4) };
        void Submit()
        {
            if (renaming is null ? _model.Create(box.Text) : _model.Rename(box.Text)) { _editor.IsVisible = false; _editor.Children.Clear(); }
        }
        save.Click += (_, _) => Submit();
        cancel.Click += (_, _) => { _editor.IsVisible = false; _editor.Children.Clear(); };
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Submit(); } };
        _editor.Children.Add(new TextBlock { Text = renaming is null ? T("Coll.NameForNew") : TF("Coll.NewNameFor", renaming), TextWrapping = TextWrapping.Wrap });
        _editor.Children.Add(box);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(save);
        row.Children.Add(cancel);
        _editor.Children.Add(row);
        box.AttachedToVisualTree += (_, _) => { box.Focus(); box.SelectAll(); };
    }

    /// <summary>The inline delete confirmation (upstream: only the collection goes; the games stay with their mods and settings).</summary>
    private void StartDelete()
    {
        if (_model.Selected is not { } name) return;
        _editor.Children.Clear();
        _editor.IsVisible = true;
        var count = _model.Collections.FirstOrDefault(c => c.Name == name).Count;
        _editor.Children.Add(new TextBlock { Text = TF("Coll.DeletePrompt", name, count), TextWrapping = TextWrapping.Wrap });
        var delete = new Button { Content = T("Coll.DeleteShort"), Name = "ManageCollectionsConfirmDelete", Padding = new Thickness(10, 4) };
        var cancel = new Button { Content = T("Win.Cancel"), Padding = new Thickness(10, 4) };
        delete.Click += (_, _) => { _model.Delete(); _editor.IsVisible = false; _editor.Children.Clear(); };
        cancel.Click += (_, _) => { _editor.IsVisible = false; _editor.Children.Clear(); };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(delete);
        row.Children.Add(cancel);
        _editor.Children.Add(row);
    }

    /// <summary>Upstream's "In collection | All games" switch.</summary>
    private sealed class SegmentedButtons : StackPanel
    {
        public SegmentedButtons(IReadOnlyList<string> labels, IReadOnlyList<string> tips, Action<int> picked)
        {
            Orientation = Orientation.Horizontal;
            Spacing = 0;
            var buttons = new List<ToggleButton>();
            for (var i = 0; i < labels.Count; i++)
            {
                var index = i;
                var button = new ToggleButton { Content = labels[i], IsChecked = i == 0, Padding = new Thickness(10, 4), Name = "ManageCollectionsView" + i };
                ToolTip.SetTip(button, tips[i]);
                button.Click += (_, _) =>
                {
                    foreach (var other in buttons) other.IsChecked = ReferenceEquals(other, button);
                    picked(index);
                };
                buttons.Add(button);
                Children.Add(button);
            }
        }
    }
}
