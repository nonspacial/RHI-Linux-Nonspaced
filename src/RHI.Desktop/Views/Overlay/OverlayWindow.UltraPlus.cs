using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Desktop.Theming;
using RHI.Platform.Linux.UltraPlus;

namespace RHI.Desktop.Views.Overlay;

/// <summary>
/// w15/overlay (#404, upstream 2.9.4+ <c>OverlayWindow.UltraPlus</c>, unlock_extra.txt only): Ultra+ settings in the overlay.
/// "Ultra+ settings" in the This game card switches the overlay into Ultra+ mode: the window becomes a panel on the right of
/// the game's monitor (the rest of the screen is the game, running, so changes are seen live) and holds the Ultra+ panel —
/// search, a category list (All settings, Changed from default, Ultra+ Manager's groups), Descriptions and Numbers switches,
/// presets (Ultra+'s, then yours), Save as preset, Restore defaults with Undo, and one row per setting (a slider or a list,
/// Game default, Reset, cost, the in-game key). Full overlay / Esc / B go back to the dashboard. Values are written to
/// UltraPlusConfig.ini as they change (<see cref="UltraPlusFiles"/>); Ultra+ reloads them live with AutoApplyConfig=on, which
/// RHI turns on when it is off. Changes made in the file outside RHI show while the panel is open. Upstream fc2b2a07: closing
/// the overlay from the Ultra+ panel leaves its content in place and the next open puts the dashboard back (swapping the
/// content and resizing while hiding ended upstream's RHI).
/// </summary>
internal sealed partial class OverlayWindow
{
    private const double UpPanelWidth = 560; // layout units
    private const string UpAll = "All", UpChanged = "Changed", UpOther = "Other";
    private Grid? _upRoot;
    private bool _upMode;
    private string? _upReopenFor;             // closed in Ultra+ mode: reopen in it for the same game
    private UltraPlusState? _up;
    private readonly Dictionary<string, string> _upValues = new(StringComparer.OrdinalIgnoreCase); // what the rows show
    private UltraPlusEdits _upEdits = new(); // the file's values and the writes still waiting (Sol round 2, S14)

    /// <summary>The rows' values again: the file's, with every change still waiting in the write queue over them.</summary>
    private void ShowUpEdits()
    {
        _upValues.Clear();
        foreach (var (key, value) in _upEdits.Shown) _upValues[key] = value;
    }
    private readonly Dictionary<string, UpRow> _upRows = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _upCategoryOf = new(StringComparer.OrdinalIgnoreCase);
    private List<string> _upCategoryOrder = [];
    private string _upCategory = UpAll;
    private string _upSearch = "";
    private UpPrefs _upPrefs = UpPrefs.Load();
    private StackPanel _upList = null!;
    private ScrollViewer _upScroller = null!;
    private ComboBox _upCategories = null!;
    private TextBlock _upStatus = null!;
    private TextBlock? _upSubtitle;
    private Button _upUndo = null!, _upDeletePreset = null!;
    private TextBlock _upInfo = null!;
    private ComboBox _upPresets = null!;
    private Grid _upSaveRow = null!;
    private TextBox _upSaveName = null!;
    private Dictionary<string, string>? _upUndoValues;
    private string? _upLastCustomPreset;
    private FileSystemWatcher? _upWatcher;
    private DispatcherTimer? _upReloadTimer;
    private bool _upSilent;                   // control values set from code: don't write
    private int _upWriteSeq;
    // Fix round 1 (S7): bumped on entering and leaving Ultra+ mode. A reload, write, or preset save or delete that finishes for an
    // earlier panel, another open of the overlay (another game) or another config file is dropped (UpAfter).
    private int _upGeneration;
    private int _upChangedCount = -1;

    private bool UltraPlusDialogOpen => false;

    /// <summary>One setting's row: its controls, for live updates.</summary>
    private sealed class UpRow
    {
        public UltraPlusSetting Setting = null!;
        public Border Root = null!;
        public ComboBox? Combo;
        public Slider? Slider;
        public TextBlock? SliderValue;
        public CheckBox? GameDefault;
        public TextBlock Changed = null!, Cost = null!, State = null!, Description = null!;
        public Button Reset = null!;
        public DispatcherTimer? Debounce;
        public bool Applied; // "Applied" is showing (cleared after a moment)
    }

    private readonly record struct UpTicket(int Generation, int Open, string ConfigPath);

    private UpTicket UpNow() => new(_upGeneration, _openCount, _up?.ConfigPath ?? "");

    /// <summary>Runs <paramref name="then"/> on the UI thread only while the same Ultra+ panel, open and config file are up.</summary>
    private void UpAfter<T>(Task<T> task, Action<T> then)
    {
        var ticket = UpNow();
        UiAfter(task, result =>
        {
            if (_upMode && UpNow() == ticket) then(result);
        });
    }

    /// <summary>The panel's own view choices (upstream ui.json), in RHI's cache with Ultra+ Manager's data.</summary>
    private sealed class UpPrefs
    {
        public bool ShowDescriptions { get; set; }
        /// <summary>Number settings as a slider (false) or as UPM's list of values (true).</summary>
        public bool NumbersAsList { get; set; }

        private static string PathFor => Path.Combine(UltraPlusData.CacheDir, "ui.json");

        public static UpPrefs Load()
        {
            try { return File.Exists(PathFor) ? JsonSerializer.Deserialize<UpPrefs>(File.ReadAllText(PathFor)) ?? new() : new(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                AppLog.Warn("ultraplus", "ui.json not read", ex);
                return new();
            }
        }

        public void Save()
        {
            try { AtomicFile.WriteStoreFile(PathFor, JsonSerializer.SerializeToUtf8Bytes(this)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("ultraplus", "ui.json not saved", ex); }
        }
    }

    // ── Entry and exit ───────────────────────────────────────────────────────

    private static bool UltraPlusAvailable(DetectedGame game) => DevUnlock.IsExtraUnlocked && UltraPlusFiles.Find(game.InstallPath) is not null;

    /// <summary>The "Ultra+ settings" button for the This game card, or null (no unlock_extra.txt, or no Ultra+ in the game).</summary>
    private Control? MakeUltraPlusButton(DetectedGame game)
    {
        if (!UltraPlusAvailable(game)) return null;
        var btn = new Button { Content = Language.L("Ultra+ settings"), Name = "OverlayUltraPlus", Classes = { "rhi", "accent" }, Height = 40, FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(btn, Language.L("Change this game's Ultra+ settings and watch them change in the game"));
        btn.Click += (_, _) => EnterUltraPlus();
        return btn;
    }

    /// <summary>Opens Ultra+ mode; a failure is logged and said on the dashboard, never a crash of the overlay.</summary>
    private void EnterUltraPlus() => EnterUltraPlusAsync().ContinueWith(t =>
    {
        if (t.Exception is not { } ex) return;
        Dispatcher.UIThread.Post(() =>
        {
            AppLog.Warn("ultraplus", "Ultra+ settings not opened", ex);
            if (_upMode) ExitUltraPlus();
            _hint.Text = Language.L("Couldn't open the Ultra+ settings. The log has the details.");
        });
    }, TaskScheduler.Default);

    private async Task EnterUltraPlusAsync()
    {
        if (_upMode || _game?.Game is not { } game) return;
        int open = _openCount, generation = ++_upGeneration;
        var installPath = game.InstallPath;
        var state = await Task.Run(() => UltraPlusFiles.Load(installPath));
        if (open != _openCount || generation != _upGeneration || !IsOpen) return;
        if (state is null) { AppLog.Warn("ultraplus", $"No readable Ultra+ files for '{game.Name}'"); return; }
        string? notice = null;
        if (!state.AutoApplyOn)
        {
            // Ultra+ only reloads its settings live with AutoApplyConfig=on
            var path = state.ConfigPath;
            if ((await UltraPlusFiles.WriteAsync(path, new Dictionary<string, string> { [UltraPlusConfig.AutoApplyKey] = "on" }, installPath)).ConfigWritten)
            {
                state = await Task.Run(() => UltraPlusFiles.Load(installPath)) ?? state;
                notice = Language.L("Turned on Ultra+'s Automatically Apply Configuration so changes show straight away. Press F12 in the game once (or restart it) for Ultra+ to pick that up.");
            }
            else notice = Language.L("Ultra+'s Automatically Apply Configuration is off and RHI couldn't turn it on: changes apply when you press F12 in the game.");
        }
        if (open != _openCount || generation != _upGeneration || !IsOpen) return;
        _up = state;
        _upEdits = new UltraPlusEdits(); // a new panel: no write of an earlier one is waited for
        _upEdits.Load(state.Values);
        ShowUpEdits();
        BuildUpCategories();
        _upRoot = BuildUltraPlusRoot(game.DisplayName());
        _upMode = true;
        Content = _upRoot;
        _host.Pauser.Resume(); // the game must run to show the changes
        // A panel on the right of the game's monitor; the rest of the screen is the game. Placed again once the window manager
        // has taken it out of full screen (KWin puts back the size and place it had before full screen, after this call).
        WindowState = WindowState.Normal;
        PlaceUltraPlusPanel();
        Dispatcher.UIThread.Post(PlaceUltraPlusPanel, DispatcherPriority.Background);
        DispatcherTimer.RunOnce(PlaceUltraPlusPanel, TimeSpan.FromMilliseconds(250));
        RebuildUpList();
        SetUpStatus(notice);
        StartUpWatcher(state.ConfigPath);
        AppLog.Warn("ultraplus", $"Opened for '{game.Name}' ({state.Settings.Count} settings, {state.Presets.Count} presets, Ultra+ {state.Version ?? "?"})");
    }

    private void PlaceUltraPlusPanel()
    {
        if (!_upMode || _monitor is not { } monitor) return;
        var scale = monitor.Scaling > 0 ? monitor.Scaling : 1;
        var width = (int)Math.Min(Math.Round(UpPanelWidth * scale), monitor.Bounds.Width * 0.5);
        Position = new PixelPoint(monitor.Bounds.X + monitor.Bounds.Width - width, monitor.Bounds.Y);
        Width = width / scale;
        Height = monitor.Bounds.Height / scale;
    }

    /// <summary>
    /// Back to the full dashboard (the window covers the monitor again). When the overlay is <paramref name="closing"/> the
    /// Ultra+ content stays in the window and Open puts the dashboard back (upstream fc2b2a07).
    /// </summary>
    private void ExitUltraPlus(bool closing = false)
    {
        if (!_upMode) return;
        _upMode = false;
        _upGeneration++;
        StopUpWatcher();
        foreach (var row in _upRows.Values) row.Debounce?.Stop();
        if (closing) return;
        Content = _dashRoot;
        if (_monitor is not null) { PlaceOn(_monitor); WindowState = WindowState.FullScreen; }
        if (Vm.OverlaySettings.RhiOverlayPauseGame && _game is { LaunchedByRhi: true } g) _host.Pauser.Pause(g.Game.ExecutablePath, g.Game.SteamStoreAppId);
        BuildDashboard(); // values shown on the dashboard may have changed
        _back.Focus();
    }

    // ── Layout ───────────────────────────────────────────────────────────────

    private Grid BuildUltraPlusRoot(string gameName)
    {
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto"), RowSpacing = 12, Margin = new Thickness(22, 22, 22, 16), Name = "UltraPlusRoot" };
        var page = new Border { Child = root, Background = ThemeResources.Tint("RhiNavyPageBrush", 0xD8 / 255.0) };
        var outer = new Grid();
        outer.Children.Add(page);
        root.AddHandler(KeyDownEvent, (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; ExitUltraPlus(); } }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        // Header: Ultra+ / game / version, and Full overlay
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        var titles = new StackPanel { Spacing = 2 };
        titles.Children.Add(Themed(new TextBlock { Text = Language.L("ULTRA+ SETTINGS"), FontSize = 11, LetterSpacing = 1.2 }, "RhiNavyMutedTextBrush"));
        titles.Children.Add(Themed(new TextBlock { Text = gameName, FontSize = 22, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis }, "RhiNavyTextBrush"));
        _upSubtitle = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap };
        titles.Children.Add(_upSubtitle);
        UpdateUpSubtitle();
        header.Children.Add(titles);
        var back = UpButton(Language.L("Full overlay"), "UltraPlusFullOverlay", accent: true);
        back.VerticalAlignment = VerticalAlignment.Top;
        ToolTip.SetTip(back, Language.L("Back to the full RHI overlay (Esc)"));
        back.Click += (_, _) => ExitUltraPlus();
        Grid.SetColumn(back, 1);
        header.Children.Add(back);
        outer.Tag = back; // focused when the panel opens
        root.Children.Add(header);

        // Search and category on one row; the view switches below
        var tools = new StackPanel { Spacing = 10 };
        var findRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,220"), ColumnSpacing = 8 };
        var search = new TextBox { PlaceholderText = Language.L("Search settings"), Text = _upSearch, FontSize = 14, Name = "UltraPlusSearch" };
        search.TextChanged += (_, _) => { _upSearch = search.Text?.Trim() ?? ""; RebuildUpList(); };
        findRow.Children.Add(search);
        _upCategories = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 14, Name = "UltraPlusCategory" };
        ToolTip.SetTip(_upCategories, Language.L("Show one group of settings, or only the ones changed from Ultra+'s defaults"));
        _upCategories.SelectionChanged += (_, _) =>
        {
            if (_upSilent || _upCategories.SelectedItem is not ComboBoxItem { Tag: string name } || name == _upCategory) return;
            _upCategory = name;
            RebuildUpList();
        };
        Grid.SetColumn(_upCategories, 1);
        findRow.Children.Add(_upCategories);
        tools.Children.Add(findRow);
        RebuildUpChips();
        var switches = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 18 };
        switches.Children.Add(UpSwitch(Language.L("Descriptions"), [Language.L("Off"), Language.L("On")], _upPrefs.ShowDescriptions ? 1 : 0,
            Language.L("On: every setting's description. Off: the description of the setting under the mouse shows at the bottom."),
            i => { _upPrefs.ShowDescriptions = i == 1; _upPrefs.Save(); ApplyUpDescriptionMode(); }));
        var numbers = UpSwitch(Language.L("Numbers"), [Language.L("Slider"), Language.L("List")], _upPrefs.NumbersAsList ? 1 : 0,
            Language.L("How number settings are changed: a slider, or a list of every allowed value (like Ultra+ Manager)."),
            i => { _upPrefs.NumbersAsList = i == 1; _upPrefs.Save(); RebuildUpList(keepScroll: true); });
        Grid.SetColumn(numbers, 1);
        switches.Children.Add(numbers);
        tools.Children.Add(switches);
        Grid.SetRow(tools, 1);
        root.Children.Add(tools);

        // Presets, Save, Restore defaults, status
        var presetsArea = new StackPanel { Spacing = 8 };
        var presetRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8 };
        _upPresets = new ComboBox { PlaceholderText = Language.L("Apply a preset"), HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 14, Name = "UltraPlusPresets" };
        ToolTip.SetTip(_upPresets, Language.L("Presets that came with Ultra+ for this game, then your own"));
        FillUpPresets();
        _upPresets.SelectionChanged += (_, _) =>
        {
            if (_upSilent || _upPresets.SelectedItem is not ComboBoxItem { Tag: UltraPlusPreset p }) return;
            ApplyUpPreset(p);
            _upSilent = true; _upPresets.SelectedIndex = -1; _upSilent = false;
        };
        presetRow.Children.Add(_upPresets);
        var save = UpButton(Language.L("Save as preset"), "UltraPlusSavePreset", accent: true);
        ToolTip.SetTip(save, Language.L("Save the current settings as your own preset for this game (Ultra+ Manager sees it too)"));
        save.Click += (_, _) => { _upSaveRow.IsVisible = true; _upSaveName.Text = ""; _upSaveName.Focus(); };
        Grid.SetColumn(save, 1);
        presetRow.Children.Add(save);
        var restore = UpButton(Language.L("Restore defaults"), "UltraPlusRestore");
        ToolTip.SetTip(restore, Language.L("Set every setting back to Ultra+'s default. You can undo it."));
        restore.Click += (_, _) => RestoreUpDefaults();
        Grid.SetColumn(restore, 2);
        presetRow.Children.Add(restore);
        presetsArea.Children.Add(presetRow);
        _upSaveRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8, IsVisible = false };
        _upSaveName = new TextBox { PlaceholderText = Language.L("Preset name"), FontSize = 14, MaxLength = 60, Name = "UltraPlusPresetName" };
        _upSaveName.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; SaveUpPreset(); } };
        _upSaveRow.Children.Add(_upSaveName);
        var saveOk = UpButton(Language.L("Save"), "UltraPlusSave", accent: true);
        saveOk.Click += (_, _) => SaveUpPreset();
        Grid.SetColumn(saveOk, 1);
        _upSaveRow.Children.Add(saveOk);
        var saveCancel = UpButton(Language.L("Cancel"), "UltraPlusSaveCancel");
        saveCancel.Click += (_, _) => _upSaveRow.IsVisible = false;
        Grid.SetColumn(saveCancel, 2);
        _upSaveRow.Children.Add(saveCancel);
        presetsArea.Children.Add(_upSaveRow);
        var statusRow = new WrapPanel { ItemSpacing = 10, LineSpacing = 6 };
        _upStatus = Themed(new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, MaxWidth = 380, VerticalAlignment = VerticalAlignment.Center, Name = "UltraPlusStatus" }, "RhiNavySecondaryTextBrush");
        _upUndo = UpButton(Language.L("Undo"), "UltraPlusUndo");
        _upUndo.IsVisible = false;
        _upUndo.Click += (_, _) => UndoUp();
        _upDeletePreset = UpButton(Language.L("Delete preset"), "UltraPlusDeletePreset");
        _upDeletePreset.Classes.Add("remove");
        _upDeletePreset.IsVisible = false;
        _upDeletePreset.Click += (_, _) => DeleteUpPreset();
        statusRow.Children.Add(_upStatus);
        statusRow.Children.Add(_upUndo);
        statusRow.Children.Add(_upDeletePreset);
        presetsArea.Children.Add(statusRow);
        Grid.SetRow(presetsArea, 2);
        root.Children.Add(presetsArea);

        // The settings
        _upList = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 12, 12), Name = "UltraPlusList" };
        _upScroller = new ScrollViewer { Content = _upList, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        Grid.SetRow(_upScroller, 3);
        root.Children.Add(_upScroller);

        // Bottom: the pointed-at setting's description (descriptions off), and the credit
        var bottom = new StackPanel { Spacing = 6, Margin = new Thickness(0, 10, 0, 0) };
        _upInfo = Themed(new TextBlock { FontSize = 13, LineHeight = 19, Height = 5 * 19, MaxLines = 5, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.Wrap }, "RhiNavyControlTextBrush");
        bottom.Children.Add(_upInfo);
        bottom.Children.Add(Themed(new TextBlock
        {
            Text = UltraPlusData.HasData
                ? Language.L("Ultra+ by the Ultra+ team. Setting names, descriptions and costs from Ultra+ Manager. Esc: full overlay.")
                : Language.L("Ultra+ by the Ultra+ team. Esc: full overlay."),
            FontSize = 11, TextWrapping = TextWrapping.Wrap,
        }, "RhiNavyMutedTextBrush"));
        Grid.SetRow(bottom, 4);
        root.Children.Add(bottom);
        ApplyUpDescriptionMode();
        Dispatcher.UIThread.Post(() => back.Focus(), DispatcherPriority.Background);
        return outer;
    }

    private static Button UpButton(string text, string name, bool accent = false)
    {
        var b = new Button { Content = text, Name = name, Classes = { "rhi" }, Height = 34, FontSize = 13, VerticalContentAlignment = VerticalAlignment.Center };
        b.Classes.Set("accent", accent);
        return b;
    }

    /// <summary>A labelled two-way switch (upstream's segmented Off / On).</summary>
    private static Control UpSwitch(string title, string[] labels, int selected, string tooltip, Action<int> onPick)
    {
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(Themed(new TextBlock { Text = title, FontSize = 12 }, "RhiNavyMutedTextBrush"));
        var segments = new SegmentedSwitch { Items = labels.Select(l => new SegmentItem(l)).ToList(), SelectedIndex = selected, Name = "UltraPlusSwitch" + title };
        segments.SelectionRequested += i => { segments.SelectedIndex = i; onPick(i); };
        panel.Children.Add(segments);
        ToolTip.SetTip(panel, tooltip);
        return panel;
    }

    // ── Categories ───────────────────────────────────────────────────────────

    private void BuildUpCategories()
    {
        _upCategoryOf = new(StringComparer.OrdinalIgnoreCase);
        _upCategoryOrder = [];
        foreach (var (name, keys) in UltraPlusData.Categories)
        {
            _upCategoryOrder.Add(name);
            foreach (var k in keys) _upCategoryOf.TryAdd(k, name);
        }
        if (!_upCategoryOrder.Contains(_upCategory) && _upCategory is not (UpAll or UpChanged or UpOther)) _upCategory = UpAll;
    }

    private string CategoryOf(UltraPlusSetting s) => _upCategoryOf.TryGetValue(s.Key, out var c) ? c : UpOther;

    private IEnumerable<UltraPlusSetting> VisibleUpSettings() => _up?.Settings ?? [];

    /// <summary>The category list: All, Changed, then UPM's groups present in this game, with counts.</summary>
    private void RebuildUpChips()
    {
        if (_upCategories is null) return;
        var visible = VisibleUpSettings().ToList();
        var present = visible.Select(CategoryOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = new List<string> { UpAll, UpChanged };
        names.AddRange(_upCategoryOrder.Where(present.Contains));
        if (present.Contains(UpOther) && _upCategoryOrder.Count > 0) names.Add(UpOther);
        if (!names.Contains(_upCategory)) _upCategory = UpAll;
        _upSilent = true;
        try
        {
            _upCategories.Items.Clear();
            foreach (var name in names)
            {
                int count = name switch
                {
                    UpAll => visible.Count,
                    UpChanged => visible.Count(IsUpChanged),
                    _ => visible.Count(s => CategoryOf(s).Equals(name, StringComparison.OrdinalIgnoreCase)),
                };
                var label = name switch { UpAll => Language.L("All settings"), UpChanged => Language.L("Changed from default"), _ => ShortCategory(name) };
                var item = new ComboBoxItem { Content = Language.L("{0}  ({1})", label, count), Tag = name };
                if (label != name && name is not (UpAll or UpChanged)) ToolTip.SetTip(item, name);
                _upCategories.Items.Add(item);
                if (name == _upCategory) _upCategories.SelectedItem = item;
            }
        }
        finally { _upSilent = false; }
    }

    private static string ShortCategory(string name) => name.StartsWith("Upscaling", StringComparison.OrdinalIgnoreCase) ? Language.L("Upscaling and FG") : name;

    // ── Rows ─────────────────────────────────────────────────────────────────

    private void RebuildUpList(bool keepScroll = false)
    {
        var offset = _upScroller?.Offset ?? default;
        if (_up is null || _upList is null) return;
        foreach (var r in _upRows.Values) r.Debounce?.Stop();
        _upRows.Clear();
        _upList.Children.Clear();
        IEnumerable<UltraPlusSetting> list = VisibleUpSettings();
        if (_upCategory == UpChanged) list = list.Where(IsUpChanged);
        else if (_upCategory != UpAll) list = list.Where(s => CategoryOf(s).Equals(_upCategory, StringComparison.OrdinalIgnoreCase));
        if (_upSearch.Length > 0)
            list = list.Where(s => UltraPlusData.NameOf(s.Key).Contains(_upSearch, StringComparison.OrdinalIgnoreCase)
                || s.Key.Contains(_upSearch, StringComparison.OrdinalIgnoreCase)
                || (UltraPlusData.DescriptionOf(s)?.Contains(_upSearch, StringComparison.OrdinalIgnoreCase) ?? false));
        // In All / Changed: grouped by category (UPM's order) under small headings
        var items = list.ToList();
        bool grouped = _upCategory is UpAll or UpChanged && _upCategoryOrder.Count > 0;
        if (grouped)
        {
            var order = _upCategoryOrder.Append(UpOther).ToList();
            items = items.OrderBy(s => order.IndexOf(CategoryOf(s)) is var i && i >= 0 ? i : int.MaxValue).ThenBy(KeyIndexInCategory).ToList();
        }
        else if (_upCategoryOrder.Count > 0) items = items.OrderBy(KeyIndexInCategory).ToList();
        string? lastCat = null;
        foreach (var s in items)
        {
            if (grouped && CategoryOf(s) is var cat && cat != lastCat)
            {
                lastCat = cat;
                _upList.Children.Add(Themed(new TextBlock { Text = cat.ToUpperInvariant(), FontSize = 11, LetterSpacing = 1, Margin = new Thickness(2, _upList.Children.Count == 0 ? 0 : 10, 0, 0) }, "RhiNavyMutedTextBrush"));
            }
            var row = BuildUpRow(s);
            _upRows[s.Key] = row;
            _upList.Children.Add(row.Root);
        }
        if (items.Count == 0)
            _upList.Children.Add(SmallText(_upCategory == UpChanged ? Language.L("Nothing is changed from Ultra+'s defaults.") : Language.L("No settings match.")));
        if (_upScroller is not null) _upScroller.Offset = keepScroll ? offset : default;
    }

    private int KeyIndexInCategory(UltraPlusSetting s)
    {
        foreach (var (name, keys) in UltraPlusData.Categories)
            if (name.Equals(CategoryOf(s), StringComparison.OrdinalIgnoreCase))
            {
                var i = keys.FindIndex(k => k.Equals(s.Key, StringComparison.OrdinalIgnoreCase));
                return i >= 0 ? i : int.MaxValue;
            }
        return int.MaxValue;
    }

    private UpRow BuildUpRow(UltraPlusSetting s)
    {
        var row = new UpRow { Setting = s };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,210"), ColumnSpacing = 14 };
        var left = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(Themed(new TextBlock { Text = UltraPlusData.NameOf(s.Key), FontSize = 15, TextWrapping = TextWrapping.Wrap }, "RhiNavyTextBrush"));
        var meta = new WrapPanel { ItemSpacing = 8, LineSpacing = 2 };
        row.Changed = Themed(new TextBlock { Text = Language.L("Changed"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center }, "RhiUpdateBrush");
        ToolTip.SetTip(row.Changed, Language.L("Not Ultra+'s default"));
        row.Cost = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        row.State = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        meta.Children.Add(row.Changed);
        meta.Children.Add(row.Cost);
        if (!string.IsNullOrEmpty(s.Shortcut))
        {
            var key = Themed(new TextBlock { Text = s.Shortcut, FontSize = 11, VerticalAlignment = VerticalAlignment.Center }, "RhiNavyMutedTextBrush");
            ToolTip.SetTip(key, Language.L("Ultra+ toggles this with {0} in the game when its keybinds are on", s.Shortcut));
            meta.Children.Add(key);
        }
        row.Reset = new Button { Content = Language.L("Reset"), Padding = new Thickness(8, 1, 8, 2), Height = 24, FontSize = 11, Classes = { "rhi" } };
        row.Reset.Click += (_, _) => { if (_up is not null) WriteUpValues(new() { [s.Key] = _up.DefaultOf(s) }, undo: null, status: null); };
        meta.Children.Add(row.Reset);
        meta.Children.Add(row.State);
        left.Children.Add(meta);
        row.Description = Themed(new TextBlock { Text = UltraPlusData.DescriptionOf(s) ?? "", FontSize = 13, LineHeight = 19, TextWrapping = TextWrapping.Wrap }, "RhiNavySecondaryTextBrush");
        left.Children.Add(row.Description);
        grid.Children.Add(left);
        var control = BuildUpControl(row);
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        row.Root = new Border
        {
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10), Child = grid,
            Background = ThemeResources.Tint("RhiNavyCardBrush", 0xE6 / 255.0), Name = "UltraPlusRow_" + s.Key,
        };
        ThemeResources.Bind(row.Root, Border.BorderBrushProperty, "RhiNavyCardBorderBrush");
        void ShowInfo()
        {
            if (_upPrefs.ShowDescriptions) return;
            var text = UltraPlusData.DescriptionOf(s) ?? UltraPlusData.NameOf(s.Key);
            _upInfo.Text = text;
            ToolTip.SetTip(_upInfo, text.Length > 300 ? text : null); // a long one may be cut off: the full text here
        }
        row.Root.PointerEntered += (_, _) => ShowInfo();
        row.Root.GotFocus += (_, _) => ShowInfo();
        row.Description.IsVisible = _upPrefs.ShowDescriptions && row.Description.Text?.Length > 0;
        RefreshUpRow(row);
        return row;
    }

    /// <summary>Numbers get a slider (and Game default when the game's own value is allowed); everything else a list.</summary>
    private Control BuildUpControl(UpRow row)
    {
        var s = row.Setting;
        var choices = UltraPlusConfig.Choices(s);
        // A slider when the range is complete and every choice is on it ("-1" only when the range starts there); else UPM's list
        bool slider = !_upPrefs.NumbersAsList && s.IsNumeric && s.Min is double min && s.Max is double max && s.Step is double step && step > 0
            && max > min && (max - min) / step <= 2000 && (!choices.Contains("-1") || min == -1);
        if (slider)
        {
            var panel = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            row.SliderValue = Themed(new TextBlock { FontSize = 14, HorizontalAlignment = HorizontalAlignment.Right }, "RhiNavyTextBrush");
            if (choices.Contains("game", StringComparer.OrdinalIgnoreCase))
            {
                row.GameDefault = new CheckBox { Content = Language.L("Game default"), FontSize = 12, MinWidth = 0 };
                ToolTip.SetTip(row.GameDefault, Language.L("Use the game's own value"));
                row.GameDefault.Click += (_, _) =>
                {
                    if (row.GameDefault.IsChecked == true) WriteUpValues(new() { [s.Key] = "game" }, null, null);
                    else WriteUpValues(new() { [s.Key] = FormatUpNumber(s, row.Slider!.Value) }, null, null);
                };
                top.Children.Add(row.GameDefault);
            }
            Grid.SetColumn(row.SliderValue, 1);
            top.Children.Add(row.SliderValue);
            panel.Children.Add(top);
            row.Slider = new Slider
            {
                Minimum = s.Min!.Value, Maximum = s.Max!.Value, TickFrequency = s.Step!.Value, IsSnapToTickEnabled = true,
                SmallChange = s.Step.Value, LargeChange = s.Step.Value * 5,
            };
            Avalonia.Automation.AutomationProperties.SetName(row.Slider, UltraPlusData.NameOf(s.Key));
            row.Slider.ValueChanged += (_, e) =>
            {
                row.SliderValue!.Text = FormatUpNumber(s, e.NewValue);
                if (_upSilent) return;
                if (row.GameDefault is not null) { _upSilent = true; row.GameDefault.IsChecked = false; _upSilent = false; }
                // Written after a short pause while dragging
                row.Debounce ??= CreateDebounce(row);
                row.Debounce.Stop();
                row.Debounce.Start();
            };
            panel.Children.Add(row.Slider);
            return panel;
        }
        row.Combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center, FontSize = 14 };
        Avalonia.Automation.AutomationProperties.SetName(row.Combo, UltraPlusData.NameOf(s.Key));
        foreach (var c in choices) row.Combo.Items.Add(c);
        row.Combo.SelectionChanged += (_, _) =>
        {
            if (_upSilent || row.Combo.SelectedItem is not string v) return;
            WriteUpValues(new() { [s.Key] = v }, null, null);
        };
        return row.Combo;
    }

    private DispatcherTimer CreateDebounce(UpRow row)
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (row.Slider is not null) WriteUpValues(new() { [row.Setting.Key] = FormatUpNumber(row.Setting, row.Slider.Value) }, null, null);
        };
        return t;
    }

    private static string FormatUpNumber(UltraPlusSetting s, double v) => s.ValueType == "int"
        ? ((int)Math.Round(v)).ToString(CultureInfo.InvariantCulture)
        : UltraPlusConfig.NormalizeNumeric(v.ToString("R", CultureInfo.InvariantCulture), s.Step);

    private string UpValueOf(UltraPlusSetting s) => UltraPlusConfig.Normalize(s, _upValues.TryGetValue(s.Key, out var v) ? v : s.Default);

    private bool IsUpChanged(UltraPlusSetting s) => _up is not null && !string.Equals(UpValueOf(s), _up.DefaultOf(s), StringComparison.OrdinalIgnoreCase);

    /// <summary>Puts the current value into the row's control and updates its marks.</summary>
    private void RefreshUpRow(UpRow row)
    {
        var s = row.Setting;
        var value = UpValueOf(s);
        _upSilent = true;
        try
        {
            if (row.Combo is not null)
            {
                int idx = -1;
                for (int i = 0; i < row.Combo.Items.Count; i++)
                    if (string.Equals(row.Combo.Items[i] as string, value, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
                if (idx < 0 && value.Length > 0) { row.Combo.Items.Add(value); idx = row.Combo.Items.Count - 1; } // a value the list doesn't have: shown
                row.Combo.SelectedIndex = idx;
            }
            else if (row.Slider is not null)
            {
                bool isGame = value.Equals("game", StringComparison.OrdinalIgnoreCase);
                if (row.GameDefault is not null) row.GameDefault.IsChecked = isGame;
                if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n))
                    row.Slider.Value = Math.Clamp(n, row.Slider.Minimum, row.Slider.Maximum);
                row.Slider.Opacity = isGame ? 0.45 : 1;
                row.SliderValue!.Text = isGame ? Language.L("Game") : FormatUpNumber(s, row.Slider.Value);
            }
        }
        finally { _upSilent = false; }
        bool changed = IsUpChanged(s);
        row.Changed.IsVisible = changed;
        row.Reset.IsVisible = changed;
        if (_up is not null) ToolTip.SetTip(row.Reset, Language.L("Back to Ultra+'s default: {0}", _up.DefaultOf(s)));
        var cost = UltraPlusData.CostOf(s.Key, value);
        (string text, string brush) = cost?.ToLowerInvariant() switch
        {
            "low" => (Language.L("Low cost"), "RhiInstalledBrush"),
            "medium" => (Language.L("Medium cost"), "RhiWarningBrush"),
            "high" => (Language.L("High cost"), "RhiUpdateBrush"),
            "very_high" => (Language.L("Very high cost"), "RhiErrorTextBrush"),
            _ => ("", "RhiNavyMutedTextBrush"),
        };
        row.Cost.Text = text;
        ThemeResources.Bind(row.Cost, TextBlock.ForegroundProperty, brush);
        row.Cost.IsVisible = text.Length > 0;
        if (text.Length > 0) ToolTip.SetTip(row.Cost, Language.L("Performance cost of the current value (Ultra+ Manager's estimate)"));
    }

    private void ApplyUpDescriptionMode()
    {
        foreach (var r in _upRows.Values) r.Description.IsVisible = _upPrefs.ShowDescriptions && r.Description.Text?.Length > 0;
        if (_upInfo is null) return;
        _upInfo.IsVisible = !_upPrefs.ShowDescriptions;
        if (!_upPrefs.ShowDescriptions && string.IsNullOrEmpty(_upInfo.Text)) _upInfo.Text = Language.L("Point at a setting to see what it does.");
    }

    // ── Writing ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Writes values (only those that differ), updates the rows and the status. <paramref name="undo"/> = the values Undo puts back
    /// (presets, Restore defaults); one setting has no Undo (its Reset puts the default back).
    /// </summary>
    private void WriteUpValues(Dictionary<string, string> values, Dictionary<string, string>? undo, string? status)
    {
        if (_up is null) return;
        var changes = values.Where(kv => !string.Equals(_upValues.TryGetValue(kv.Key, out var cur) ? cur : null, kv.Value, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
        if (changes.Count == 0) { if (status is not null) SetUpStatus(status); return; }
        var edit = _upEdits.Begin(changes); // shown at once; the watcher sees our own write as nothing new
        ShowUpEdits();
        var path = _up.ConfigPath;
        var gameFolder = _game?.Game.InstallPath;
        int seq = ++_upWriteSeq;
        foreach (var key in changes.Keys)
            if (_upRows.TryGetValue(key, out var row)) { RefreshUpRow(row); row.State.Text = ""; row.Applied = false; }
        // Queued per config file (S5): writes land in the order they were made.
        UpAfter(UltraPlusFiles.WriteAsync(path, changes, gameFolder), result =>
        {
            var ok = result.ConfigWritten;
            // Refused (read-only, a link RHI doesn't follow, the folder): only this change is dropped; the rows show the
            // file's values with the changes still waiting over them, never a value that was not saved.
            if (ok) _upEdits.Succeeded(edit);
            else _upEdits.Failed(edit);
            ShowUpEdits();
            foreach (var key in changes.Keys)
            {
                if (!_upRows.TryGetValue(key, out var row)) continue;
                if (!ok) RefreshUpRow(row);
                row.Applied = ok;
                row.State.Text = ok ? Language.L("Applied") : Language.L("Not applied");
                ThemeResources.Bind(row.State, TextBlock.ForegroundProperty, ok ? "RhiInstalledBrush" : "RhiErrorTextBrush");
                ToolTip.SetTip(row.State, ok ? null : Language.L("RHI couldn't write Ultra+'s settings file. Is it read-only, or open in another program?"));
                if (ok) ClearAppliedLater(row, seq);
            }
            if (status is not null || undo is not null || !ok || result.LiveChangeIncomplete)
            {
                _upUndoValues = ok ? undo : null;
                SetUpStatus(!ok ? Language.L("Couldn't save the change: Ultra+'s settings file couldn't be written.")
                    : result.LiveChangeIncomplete ? UiLocalizationService.Text("Ov.UpLiveIncomplete") // S9: saved, Ultra+ not told
                    : status, showUndo: ok && undo is not null);
            }
            RebuildUpChipCounts();
        });
    }

    private void ClearAppliedLater(UpRow row, int seq)
        => DispatcherTimer.RunOnce(() =>
        {
            if (seq != _upWriteSeq || !row.Applied) return;
            row.Applied = false;
            row.State.Text = "";
        }, TimeSpan.FromSeconds(1.6));

    /// <summary>The line under the game: changes are live only while AutoApplyConfig is on.</summary>
    private void UpdateUpSubtitle()
    {
        if (_upSubtitle is null) return;
        bool live = _upValues.TryGetValue(UltraPlusConfig.AutoApplyKey, out var v) && v.Equals("on", StringComparison.OrdinalIgnoreCase);
        var version = _up?.Version is { } ver ? $"Ultra+ {ver} · " : "";
        _upSubtitle.Text = version + (live ? Language.L("changes apply in the game as you make them")
            : Language.L("Automatically Apply Configuration is off: press F12 in the game to apply changes"));
        ThemeResources.Bind(_upSubtitle, TextBlock.ForegroundProperty, live ? "RhiNavySecondaryTextBrush" : "RhiWarningBrush");
    }

    /// <summary>The category counts follow Changed (refilled only when that count moves); the subtitle follows AutoApplyConfig.</summary>
    private void RebuildUpChipCounts()
    {
        UpdateUpSubtitle();
        int count = VisibleUpSettings().Count(IsUpChanged);
        if (count == _upChangedCount) return;
        _upChangedCount = count;
        RebuildUpChips();
    }

    private void SetUpStatus(string? text, bool showUndo = false, bool showDelete = false)
    {
        if (_upStatus is null) return;
        _upStatus.Text = text ?? "";
        _upStatus.IsVisible = !string.IsNullOrEmpty(text);
        _upUndo.IsVisible = showUndo;
        _upDeletePreset.IsVisible = showDelete || (_upLastCustomPreset is not null && showUndo);
    }

    private Dictionary<string, string> CurrentUpValues(IEnumerable<string> keys) => keys.ToDictionary(k => k, k => _upValues.TryGetValue(k, out var v) ? v
        : _up?.Settings.FirstOrDefault(s => s.Key.Equals(k, StringComparison.OrdinalIgnoreCase))?.Default ?? "", StringComparer.OrdinalIgnoreCase);

    private void ApplyUpPreset(UltraPlusPreset p)
    {
        if (_up is null) return;
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in p.Values)
            if (_up.Settings.FirstOrDefault(s => s.Key.Equals(kv.Key, StringComparison.OrdinalIgnoreCase)) is { } s
                && UltraPlusConfig.Normalize(s, kv.Value) is var v && UltraPlusConfig.IsAllowed(s, v))
                values[s.Key] = v;
        int changed = values.Count(kv => !string.Equals(UpValueOf(_up.Settings.First(s => s.Key == kv.Key)), kv.Value, StringComparison.OrdinalIgnoreCase));
        _upLastCustomPreset = p.IsCustom ? p.StorageName : null;
        var undo = CurrentUpValues(values.Keys);
        WriteUpValues(values, undo, changed == 0
            ? Language.L("{0}: the settings already match.", p.DisplayName)
            : Language.L("Applied {0} ({1})", p.DisplayName, changed == 1 ? Language.L("1 setting changed") : Language.L("{0} settings changed", changed)));
        AppLog.Warn("ultraplus", $"Preset '{p.StorageName}' ({changed} changed)");
        if (changed == 0) SetUpStatus(_upStatus.Text, showDelete: p.IsCustom);
    }

    private void RestoreUpDefaults()
    {
        if (_up is null) return;
        var values = _up.Settings.Where(IsUpChanged).ToDictionary(s => s.Key, s => _up.DefaultOf(s), StringComparer.OrdinalIgnoreCase);
        // Keep live-apply on: restoring the defaults would otherwise switch it off again
        values.Remove(UltraPlusConfig.AutoApplyKey);
        _upLastCustomPreset = null;
        if (values.Count == 0) { SetUpStatus(Language.L("Every setting is already at Ultra+'s default.")); return; }
        WriteUpValues(values, CurrentUpValues(values.Keys), Language.L("Restored Ultra+'s defaults ({0}).",
            values.Count == 1 ? Language.L("1 setting") : Language.L("{0} settings", values.Count)));
    }

    private void UndoUp()
    {
        if (_upUndoValues is not { } undo) return;
        _upUndoValues = null;
        _upLastCustomPreset = null;
        WriteUpValues(undo, null, Language.L("Undone."));
        SetUpStatus(Language.L("Undone."));
    }

    private void FillUpPresets()
    {
        _upSilent = true;
        _upPresets.Items.Clear();
        foreach (var p in _up?.Presets ?? [])
        {
            var item = new ComboBoxItem { Content = p.IsCustom ? Language.L("{0} (yours)", p.DisplayName) : p.DisplayName, Tag = p };
            if (p.Description is not null) ToolTip.SetTip(item, p.Description);
            _upPresets.Items.Add(item);
        }
        _upPresets.IsEnabled = _upPresets.Items.Count > 0;
        if (_upPresets.Items.Count == 0) _upPresets.PlaceholderText = Language.L("No presets for this game");
        _upSilent = false;
    }

    private void SaveUpPreset()
    {
        if (_up is null) return;
        var name = _upSaveName.Text?.Trim() ?? "";
        var values = _up.Settings.Select(s => new KeyValuePair<string, string>(s.Key, UpValueOf(s))).ToList();
        var dir = _up.DataDir;
        UpAfter(Task.Run(() => UltraPlusFiles.SavePreset(dir, name, null, values)), refusal =>
        {
            if (refusal != UltraPlusFiles.PresetRefusal.None)
            {
                SetUpStatus(refusal switch
                {
                    UltraPlusFiles.PresetRefusal.BadName => Language.L("Use a name of up to 60 characters without \\ / : * ? \" < > |."),
                    UltraPlusFiles.PresetRefusal.ShippedByUltraPlus => Language.L("Ultra+ has a preset with that name. Choose another name."),
                    _ => UiLocalizationService.Text("Ov.UpPresetNotSaved"),
                });
                return;
            }
            _upSaveRow.IsVisible = false;
            ReloadUpState(Language.L("Saved your preset \"{0}\".", name));
        });
    }

    private void DeleteUpPreset()
    {
        if (_up is null || _upLastCustomPreset is not { } storage) return;
        var dir = _up.DataDir;
        UpAfter(Task.Run(() => UltraPlusFiles.DeletePreset(dir, storage)), ok =>
        {
            _upLastCustomPreset = null;
            if (ok) ReloadUpState(Language.L("Deleted your preset \"{0}\".", UltraPlusConfig.PresetDisplayName(storage)));
            else SetUpStatus(UiLocalizationService.Text("Ov.UpPresetNotDeleted"));
        });
    }

    /// <summary>Reads the files again (presets saved or deleted, or the file changed outside RHI) and redraws.</summary>
    private void ReloadUpState(string? status = null)
    {
        if (_game?.Game is not { } game) return;
        var installPath = game.InstallPath;
        UpAfter(Task.Run(() => UltraPlusFiles.Load(installPath)), state =>
        {
            if (state is null) return;
            _up = state;
            _upEdits.Load(state.Values); // changes still waiting stay over the file's values
            ShowUpEdits();
            FillUpPresets();
            foreach (var row in _upRows.Values) RefreshUpRow(row);
            RebuildUpChipCounts();
            if (status is not null) SetUpStatus(status);
        });
    }

    // ── Changes made outside RHI while the panel is open ─────────────────────

    private void StartUpWatcher(string configPath)
    {
        StopUpWatcher();
        try
        {
            _upWatcher = new FileSystemWatcher(Path.GetDirectoryName(configPath)!, Path.GetFileName(configPath))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            };
            _upWatcher.Changed += (_, _) => Dispatcher.UIThread.Post(QueueUpReload);
            _upWatcher.Renamed += (_, _) => Dispatcher.UIThread.Post(QueueUpReload); // an atomic replace lands as a rename
            _upWatcher.Created += (_, _) => Dispatcher.UIThread.Post(QueueUpReload);
            _upWatcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("ultraplus", "Ultra+'s settings file not watched", ex);
            _upWatcher = null;
        }
    }

    private void StopUpWatcher()
    {
        _upReloadTimer?.Stop();
        if (_upWatcher is null) return;
        try { _upWatcher.EnableRaisingEvents = false; _upWatcher.Dispose(); }
        catch (Exception ex) when (ex is ObjectDisposedException or IOException) { }
        _upWatcher = null;
    }

    private void QueueUpReload()
    {
        if (_upReloadTimer is null)
        {
            _upReloadTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _upReloadTimer.Tick += (_, _) => { _upReloadTimer.Stop(); if (_upMode) ReloadUpState(); };
        }
        _upReloadTimer.Stop();
        _upReloadTimer.Start();
    }
}
