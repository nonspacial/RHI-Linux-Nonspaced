using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Desktop.Theming;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Controller;
using RHI.Platform.Linux.Overlay;

namespace RHI.Desktop.Views.Overlay;

/// <summary>What the overlay window needs from RHI (the main window passes it).</summary>
internal sealed record OverlayHost(
    MainWindowViewModel Vm,
    Func<string> KeyText,
    GamePauser Pauser,
    Func<OverlayGame, DateTime?> LaunchedAt);

/// <summary>
/// w15/overlay (#315, upstream 2.9.3–2.9.6.10 <c>OverlayWindow</c>): the RHI overlay, a borderless, keep-above RHI window
/// over the whole monitor of the game being played. Nothing is loaded into the game. Made on first use, then hidden and
/// shown again. Closing: the key again, Esc, B, Back to game, the game closing, or the overlay losing the focus (another
/// window clicked: the game is not brought back). Layout as upstream: the top bar (RHI OVERLAY, the game, its store; the clock
/// and Back to game), the dashboard (OverlayWindow.Panels.cs) and the hint line.
/// Linux (UPSTREAM.md, lane overlay): full screen and keep-above, then activated, because KWin keeps an active fullscreen
/// window above every keep-above one and drops it to the normal layer once another window on its monitor is active (the game
/// stays full screen, not minimised). In gamescope the window is also marked GAMESCOPE_EXTERNAL_OVERLAY, which gamescope draws
/// over the game while the keyboard stays with the game (the controller still drives the overlay).
/// </summary>
internal sealed partial class OverlayWindow : Window
{
    private readonly OverlayHost _host;
    private readonly TextBlock _title = new() { FontSize = 36, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _subtitle = new() { FontSize = 15 };
    private readonly TextBlock _clock = new() { FontSize = 30, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _hint = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Name = "OverlayHint" };
    private readonly Button _back;
    private readonly Grid _dashRoot;
    private readonly DispatcherTimer _timer;
    private OverlayGame? _game;
    private DateTime? _gameStart;
    private int _openCount;      // bumped on every open: background reads drop results meant for an earlier one
    private bool _closing;       // our own Close(): ignore the deactivation it causes
    private bool _allowDestroy;  // only RHI shutting down really closes the window
    private long _shownAt;       // the focus arriving can lag the show: a deactivation just after it is not a click away
    private bool _padUsed;

    /// <summary>True while the overlay is shown.</summary>
    internal bool IsOpen { get; private set; }

    /// <summary>The game the overlay is open over (null when closed).</summary>
    internal OverlayGame? CurrentGame => IsOpen ? _game : null;

    /// <summary>The overlay closed (the window follows: the key's state, the pad).</summary>
    internal event Action? Hidden;

    internal OverlayWindow(OverlayHost host)
    {
        _host = host;
        Title = "RHI Overlay";
        Name = "RhiOverlayWindow";
        WindowDecorations = WindowDecorations.None;
        Topmost = true;
        ShowInTaskbar = false;
        CanResize = false;
        CanMinimize = false;
        CanMaximize = false;
        // See-through: the game shows under the dim (OverlayBackdrop.cs picks the blur where the desktop has one).
        TransparencyLevelHint = OverlayBackdrop.Levels;
        Background = Brushes.Transparent;

        _back = new Button { Content = Language.L("Back to game"), Name = "OverlayBackToGame", Classes = { "rhi", "accent" }, Height = 44, FontSize = 15, Padding = new Thickness(20, 0),
            VerticalContentAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center };
        _back.Click += (_, _) => Close(returnToGame: true);

        _dashRoot = BuildContent();
        Content = _dashRoot;
        ApplyTheme();
        ThemeResources.Changed += ApplyTheme;
        // What the compositor really gave can change after the window is shown (Avalonia raises it as a property change)
        PropertyChanged += (_, e) => { if (e.Property == ActualTransparencyLevelProperty) ApplyTheme(); };

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Tick();

        Deactivated += (_, _) =>
        {
            // Clicking another window or Alt+Tab hides the overlay without bringing the game back to the front
            if (IsOpen && !_closing && Environment.TickCount64 - _shownAt > 600 && !UltraPlusDialogOpen) Close(returnToGame: false);
        };
        Closing += (_, e) =>
        {
            if (_allowDestroy) return;
            e.Cancel = true; // Alt+F4 and the like: hide, keep the window for next time
            Close(returnToGame: true);
        };
    }

    private Grid BuildContent()
    {
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), Margin = new Thickness(56, 40, 56, 32), Name = "OverlayRoot" };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; GoBack(); }
            else if (ViewerOpen && FocusManager?.GetFocusedElement() is not TextBox && e.Key is Key.Left or Key.Right)
            {
                e.Handled = true;
                OpenViewer(_viewerIndex + (e.Key == Key.Left ? -1 : 1));
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        // Top: game name and store on the left, clock and Back to game on the right
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 24 };
        var titles = new StackPanel { Spacing = 4 };
        titles.Children.Add(Themed(new TextBlock { Text = "RHI OVERLAY", FontSize = 12, LetterSpacing = 1.4 }, "RhiNavyMutedTextBrush"));
        titles.Children.Add(Themed(_title, "RhiNavyTextBrush"));
        titles.Children.Add(Themed(_subtitle, "RhiNavySecondaryTextBrush"));
        top.Children.Add(titles);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24, VerticalAlignment = VerticalAlignment.Top };
        right.Children.Add(Themed(_clock, "RhiNavyTextBrush"));
        right.Children.Add(_back);
        Grid.SetColumn(right, 1);
        top.Children.Add(right);
        root.Children.Add(top);

        // Body: the dashboard (columns that adapt to the width) and the screenshot viewer over it
        var body = BuildDashboardShell();
        body.Margin = new Thickness(0, 28, 0, 14);
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        Grid.SetRow(_hint, 2);
        root.Children.Add(Themed(_hint, "RhiNavyMutedTextBrush"));
        // Two layers, as upstream: the backdrop (upstream's SystemBackdrop: thin acrylic, or its fallback tint) and over it the
        // page's own light dim (upstream OverlayWindow.cs: 0x40).
        var page = new Border { Child = root, Name = "OverlayPage" };
        _page = page;
        _backdrop = new Border { Child = page, Name = "OverlayBackdrop" };
        var grid = new Grid();
        grid.Children.Add(_backdrop);
        return grid;
    }

    private Border _page = null!;
    private Border _backdrop = null!;
    private bool _blurLoaded; // KWin's blur effect is loaded (asked on each open)

    private static T Themed<T>(T text, string key) where T : TextBlock => ThemeResources.Bind(text, TextBlock.ForegroundProperty, key);

    private void ApplyTheme()
    {
        var blurred = OverlayBackdrop.Blurred(ActualTransparencyLevel, _blurLoaded);
        _backdrop.Background = ThemeResources.Tint("RhiNavyPageBrush", OverlayBackdrop.BackdropAlpha(ActualTransparencyLevel, blurred));
        _page.Background = ThemeResources.Tint("RhiNavyPageBrush", OverlayBackdrop.PageAlpha); // the game stays visible
        RebuildCardBrushes();
    }

    /// <summary>Shows the overlay over <paramref name="game"/>'s monitor.</summary>
    internal void Open(OverlayGame game)
    {
        _game = game;
        _openCount++;
        _pauseNote = null;
        var gameName = game.Game.DisplayName();
        _title.Text = gameName;
        _subtitle.Text = game.Game.Source ?? "";
        _gameStart = GameStart(game);
        // Closed from the Ultra+ settings last time: its content is still in the window (see ExitUltraPlus)
        bool swapped = !ReferenceEquals(Content, _dashRoot);
        if (swapped) Content = _dashRoot;

        PlaceOnGameMonitor(game);
        int blurAsk = _openCount;
        KWinEffects.BlurLoadedAsync().ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            if (blurAsk != _openCount) return;
            _blurLoaded = t.IsCompletedSuccessfully && t.Result == true;
            ApplyTheme();
        }), TaskScheduler.Default);
        UpdateHint();
        BuildDashboard();
        Tick();

        IsOpen = true;
        _closing = false;
        _shownAt = Environment.TickCount64;
        _host.Vm.Overlay.IsOpen = true;
        Show();
        WindowState = WindowState.FullScreen;
        if (OverlayStacking.InGamescope && TryGetPlatformHandle() is { } handle) X11Windows.MarkGamescopeOverlay(handle.Handle);
        Activate();
        OverlayStacking.MakeActive(this);
        _back.Focus();
        Dispatcher.UIThread.Post(() => { if (IsOpen && !_upMode) _back.Focus(); }, DispatcherPriority.Background);
        _timer.Start();
        // Optional: freeze the game so it doesn't react to the controller (Settings › RHI overlay, off by default). Only a
        // game RHI launched and still sees running.
        if (_host.Vm.OverlaySettings.RhiOverlayPauseGame && game.LaunchedByRhi)
        {
            var exe = game.Game.ExecutablePath;
            var outcome = _host.Pauser.Pause(exe, game.Game.SteamStoreAppId);
            AppLog.Warn("overlay", "Pause the game while open: " + outcome);
            _pauseNote = PauseNote(outcome);
            UpdateHint();
        }
        else if (_host.Vm.OverlaySettings.RhiOverlayPauseGame)
            AppLog.Warn("overlay", $"'{gameName}' was not launched by RHI (or isn't seen running): not paused");
        // Closed while changing Ultra+ settings: come back to them for the same game
        if (_upReopenFor is { } reopen && reopen == gameName && UltraPlusAvailable(game.Game))
            Dispatcher.UIThread.Post(() => EnterUltraPlus(), DispatcherPriority.Background);
        AppLog.Warn("overlay", $"Open over '{gameName}' (PID {game.Pid}, window 0x{game.Window:X}, launched by RHI: {game.LaunchedByRhi})");
    }

    /// <summary>Hides the overlay; <paramref name="returnToGame"/> gives the game the focus back.</summary>
    internal void Close(bool returnToGame)
    {
        if (!IsOpen) return;
        DetachNotes();
        StopShotWatcher();
        _upReopenFor = _upMode ? _game?.Game.DisplayName() : null;
        ExitUltraPlus(closing: true);
        IsOpen = false;
        _closing = true;
        _timer.Stop();
        _padUsed = false;
        try
        {
            _host.Pauser.Resume(); // before the game gets the focus back
            Hide();
            // Hidden, KWin gives the focus to the window under it (the game); asked for, it is made active by name too.
            if (returnToGame && _game is { Window: not 0 } g) OverlayStacking.ActivateGame(g);
        }
        finally
        {
            _closing = false;
            _host.Vm.Overlay.IsOpen = false;
        }
        AppLog.Warn("overlay", $"Closed (back to game: {returnToGame})");
        Hidden?.Invoke();
    }

    /// <summary>RHI is shutting down: really close the window.</summary>
    internal void Destroy()
    {
        _timer.Stop();
        _allowDestroy = true;
        _host.Pauser.Resume();
        DetachNotes(); // notes typed just before RHI exits
        ThemeResources.Changed -= ApplyTheme;
        base.Close();
    }

    private void Tick()
    {
        _clock.Text = DateTime.Now.ToString("t", System.Globalization.CultureInfo.CurrentCulture);
        if (_game is { Pid: > 0 } g && IsOpen && LinuxProcessTable.Instance.Get(g.Pid) is null or { State: 'Z' or 'X' })
        {
            Close(returnToGame: false); // the game closed
            return;
        }
        UpdateSessionText();
    }

    /// <summary>When the game started: its process's start time, else when RHI launched it.</summary>
    private DateTime? GameStart(OverlayGame game)
    {
        if (game.Pid > 0 && LinuxProcessTable.Instance.Get(game.Pid) is { } entry && BootTime() is { } boot)
            return boot.AddSeconds(entry.StartTime / (double)ClockTicks).ToLocalTime();
        return _host.LaunchedAt(game)?.ToLocalTime();
    }

    private const long ClockTicks = 100; // USER_HZ, 100 on every Linux architecture RHI runs on

    private static DateTime? BootTime()
    {
        try
        {
            foreach (var line in File.ReadLines("/proc/stat"))
                if (line.StartsWith("btime ", StringComparison.Ordinal) && long.TryParse(line[6..].Trim(), out var seconds))
                    return DateTime.UnixEpoch.AddSeconds(seconds);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private Avalonia.Platform.Screen? _monitor; // the game's monitor (the Ultra+ panel sits on its right edge)

    /// <summary>Covers the game's whole monitor (not just the work area); its shape sizes the screenshot thumbnails.</summary>
    private void PlaceOnGameMonitor(OverlayGame game)
    {
        var screens = Screens;
        Avalonia.Platform.Screen? screen = null;
        if (game.Window != 0 && X11Windows.Bounds(game.Window) is { } b)
            screen = screens.ScreenFromPoint(new PixelPoint(b.X + b.Width / 2, b.Y + b.Height / 2));
        screen ??= screens.Primary ?? screens.All.FirstOrDefault();
        if (screen is null) return;
        _monitor = screen;
        PlaceOn(screen);
        if (screen.Bounds.Width > 0 && screen.Bounds.Height > 0) _thumbAspect = (double)screen.Bounds.Height / screen.Bounds.Width;
    }

    private void PlaceOn(Avalonia.Platform.Screen screen)
    {
        WindowState = WindowState.Normal;
        Position = screen.Bounds.Position;
        var scale = screen.Scaling > 0 ? screen.Scaling : 1;
        Width = screen.Bounds.Width / scale;
        Height = screen.Bounds.Height / scale;
    }

    /// <summary>Esc / B: out of the Ultra+ settings or the screenshot viewer first, then back to the game.</summary>
    private void GoBack()
    {
        if (_upMode) { ExitUltraPlus(); return; }
        if (ViewerOpen) { CloseViewer(); return; }
        Close(returnToGame: true);
    }

    private string? _pauseNote; // why the game wasn't paused, shown on the hint line while the overlay is open

    /// <summary>What the overlay says about the pause (Sol round 3, S18): only when an owed resume kept the game running.</summary>
    internal static string? PauseNote(PauseOutcome outcome)
        => outcome == PauseOutcome.ResumePending ? UiLocalizationService.Text("Ov.PauseBlocked") : null;

    private void UpdateHint()
    {
        _hint.Text = (_pauseNote is { } note ? note + "    " : "") + (_padUsed
            ? Language.L("D-pad: move    A: select    B: back    LB / RB: previous / next column (screenshot when one is open)    Right stick: scroll    Hold View + Menu: close")
            : Language.L("Press {0} or Esc to go back to the game", _host.KeyText()));
    }

    /// <summary>A controller action while the overlay is open (MainWindow.Overlay.cs reads the controller).</summary>
    internal void HandlePad(PadAction action)
    {
        if (!IsOpen) return;
        // Ultra+ settings: no controller yet (the game reads the pad too); B still goes back to the dashboard
        if (_upMode) { if (action == PadAction.Back) ExitUltraPlus(); return; }
        if (!_padUsed) { _padUsed = true; UpdateHint(); }
        var focused = FocusManager?.GetFocusedElement() as Control;
        switch (action)
        {
            case PadAction.Up or PadAction.Down or PadAction.Left or PadAction.Right:
                // The screenshot viewer: left / right step through screenshots unless a button row has focus
                if (focused is not Button && ViewerOpen && action is PadAction.Left or PadAction.Right)
                {
                    OpenViewer(_viewerIndex + (action == PadAction.Left ? -1 : 1));
                    break;
                }
                if (focused is null || !_dashRoot.IsVisualAncestorOf(focused)) { FocusColumn(0); break; }
                PadControls.Move(_dashRoot, this, focused, action);
                break;
            case PadAction.Select:
                if (focused is not null) PadControls.Press(focused);
                break;
            case PadAction.Back:
                GoBack();
                break;
            case PadAction.PrevGame:
                if (ViewerOpen) OpenViewer(_viewerIndex - 1); // a screenshot is open: previous one
                else StepColumn(focused, -1);
                break;
            case PadAction.NextGame:
                if (ViewerOpen) OpenViewer(_viewerIndex + 1);
                else StepColumn(focused, 1);
                break;
        }
    }

    /// <summary>Right stick: scroll the column with focus (or the screenshot viewer).</summary>
    internal void PadScroll(double pixels)
    {
        if (!IsOpen || pixels == 0 || _upMode) return;
        var sv = ViewerOpen ? _viewerScroller : ScrollerOf(FocusManager?.GetFocusedElement() as Visual) ?? FirstVisibleScroller();
        if (sv is not null) PadControls.ScrollBy(sv, 0, pixels);
    }

    internal static string FormatDuration(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        if (t.TotalMinutes < 1) return Language.L("less than a minute");
        if (t.TotalHours < 1) return Language.L("{0} min", (int)t.TotalMinutes);
        return Language.L("{0} h {1} min", (int)t.TotalHours, t.Minutes);
    }
}
