using System.Diagnostics;
using Avalonia.Threading;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Desktop.Views.Overlay;
using RHI.Platform.Linux.Controller;
using RHI.Platform.Linux.Overlay;

namespace RHI.Desktop.Views;

/// <summary>
/// w15/overlay (#315, upstream 2.9.3–2.9.6.10 <c>MainWindow.Overlay</c> and <c>.Overlay.Passthrough</c>): wires the RHI overlay
/// into the main window — the desktop-wide key (the GlobalShortcuts portal, else KGlobalAccel), the controller (hold View +
/// Menu for half a second to open or close; the pad drives the overlay while it's open, read while the game has the focus),
/// the game in front (<see cref="OverlayGameResolver"/>), the pause, and passthrough: while a game with the overlay switched off
/// is in front the key is let go, so the game gets it, and taken back when anything else comes to the front.
/// On start, a pause an RHI that crashed or was killed left behind is undone first (<see cref="GamePauser.ResumeLeftover"/>).
/// </summary>
public sealed partial class MainWindow
{
    private OverlayHotkeyService? _overlayHotkey;
    private OverlayWindow? _overlayWindow;
    private GamePauser? _overlayPauser;
    private CancellationTokenSource? _overlayRegister;

    // Controller: read on its own timer, separate from Spotlight's controller code (which only acts while an RHI window is
    // active). Holding View + Menu toggles the overlay; while it's open the pad drives it.
    private DispatcherTimer? _overlayPadTimer;
    private readonly ControllerPoller _overlayPoller = new();
    private bool _overlayPadActive;
    private long _overlayComboSince = -1;
    private bool _overlayComboUsed;
    private const ushort OverlayCombo = ControllerPoller.Start | ControllerPoller.BackBtn;
    private const long OverlayComboHoldMs = 500;
    private const int OverlayPadIdleMs = 100, OverlayPadFastMs = 16, OverlayPadNoneMs = 500;

    // Passthrough (upstream: a WinEvent foreground hook; here the window in front is looked at every 300 ms while needed)
    private DispatcherTimer? _passthroughTimer;
    private bool _hotkeyPassthrough;   // key let go because a game with the overlay off is in front
    private int _passthroughPid;       // last window process looked at (0 = none)
    private bool _passthroughBusy;
    // Council r1 (Astra 8): KWin's active window, watched while the passthrough runs (a native Wayland game in front)
    private KWinActiveWindowWatch? _activeWindowWatch;

    /// <summary>Starts the overlay (once, after startup). Runs whether RHI starts shown or in the tray.</summary>
    private void InitializeRhiOverlay()
    {
        // A game left paused by an RHI that crashed or was killed runs again before anything else (only records whose RHI is
        // gone: another running instance keeps its own).
        GamePauser.ResumeLeftovers(GamePauser.DefaultFolder, legacyRecord: GamePauser.LegacyRecordPath);
        UiExceptionGuard.Forget(Task.Run(() => KWinScripts.CleanUpAbandonedAsync()), "overlay-kwin-cleanup");
        _overlayPauser = new GamePauser(GamePauser.DefaultFolder,
            watchdogStart: record => PauseWatchdog.CommandFor(record, Environment.ProcessPath, typeof(Program).Assembly.Location));
        UiExceptionGuard.Terminating += _overlayPauser.Resume; // an exception ending RHI: the game runs again first
        OpenPopups.Track();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not MainWindowViewModel vm || _overlayHotkey is not null) return;
            _overlayHotkey = OverlayHotkeyService.ForDesktop("rhi-linux", "RHI Linux", UiLocalizationService.Text("Ov.ShortcutName"));
            _overlayHotkey.Pressed += () => Dispatcher.UIThread.Post(() => ToggleRhiOverlay("key"));
            // The key's session name was lost (S19): Settings' status says the key isn't held, and the next apply binds again
            _overlayHotkey.KeyLost += () => Dispatcher.UIThread.Post(() =>
            {
                _appliedOn = null;
                vm.Overlay.Result = _overlayHotkey.Last;
                vm.Overlay.KeyActive = _hotkeyPassthrough;
            });
            vm.Overlay.SettingChanged += () => Dispatcher.UIThread.Post(ApplyRhiOverlaySetting);
            vm.OpenDesktopShortcuts = () => _overlayHotkey.Portal is { } portal ? portal.ConfigureAsync() : Task.FromResult(false);
            // A key a crashed or killed RHI left grabbed is let go first (S3); the first bind follows, so a key Settings wants
            // is taken straight back. Only when no RHI in this desktop session holds the key (its session lock, S12).
            var hotkey = _overlayHotkey;
            var leftover = Task.Run(() => hotkey.CleanUpLeftoverAsync(
                () => KGlobalAccelShortcuts.ReleaseLeftoverAsync("RHI Linux", UiLocalizationService.Text("Ov.ShortcutName"))));
            leftover.ContinueWith(_ => Dispatcher.UIThread.Post(ApplyRhiOverlaySetting, DispatcherPriority.Background), TaskScheduler.Default);
        };
        Closed += (_, _) => DisposeRhiOverlay();
    }

    private string RhiOverlayKeyText()
    {
        if (DataContext is not MainWindowViewModel vm) return OverlayKey.Default.Display();
        return vm.Overlay.Result is { Held: true, DesktopKey: { Length: > 0 } shown } ? shown
            : (OverlayKey.Parse(vm.OverlaySettings.RhiOverlayHotkey) ?? OverlayKey.Default).Display();
    }

    private string? _appliedKey;   // the key registered last ("" = released), so a save that changes nothing else keeps it
    private bool? _appliedOn;

    /// <summary>
    /// Registers or lets go of the key (and starts or stops the controller and passthrough) to match Settings. Upstream's
    /// ApplyRhiOverlaySetting; the answer (held, or refused and why) goes to Settings' status line.
    /// </summary>
    private void ApplyRhiOverlaySetting()
    {
        if (DataContext is not MainWindowViewModel vm || _overlayHotkey is null) return;
        var settings = vm.OverlaySettings;
        UpdateOverlayPadTimer();
        if (!settings.RhiOverlayOn)
        {
            _overlayWindow?.Close(returnToGame: true);
            _hotkeyPassthrough = false;
            if (_appliedOn != false)
            {
                _appliedOn = false;
                _appliedKey = "";
                _overlayRegister?.Cancel();
                UiExceptionGuard.Forget(_overlayHotkey.ReleaseAsync(), "overlay-release");
                vm.Overlay.Result = null;
                vm.Overlay.KeyActive = false;
                AppLog.Warn("overlay", "Overlay off");
            }
            RefreshOverlayPassthrough();
            return;
        }
        if (_appliedOn == true && _appliedKey == settings.RhiOverlayHotkey) { RefreshOverlayPassthrough(); return; }
        _appliedOn = true;
        _appliedKey = settings.RhiOverlayHotkey;
        _hotkeyPassthrough = false;
        UiExceptionGuard.Forget(RegisterOverlayKeyAsync(vm, settings.RhiOverlayHotkey), "overlay-register");
    }

    private async Task RegisterOverlayKeyAsync(MainWindowViewModel vm, string hotkey)
    {
        _overlayRegister?.Cancel();
        var cancel = _overlayRegister = new CancellationTokenSource();
        ShortcutResult result;
        try { result = await _overlayHotkey!.RegisterAsync(OverlayKey.Parse(hotkey), cancel.Token); }
        catch (OperationCanceledException) { return; } // turned off or changed meanwhile: nothing was left bound
        if (cancel.IsCancellationRequested) return;
        vm.Overlay.Result = result;
        vm.Overlay.KeyActive = result.Held || _hotkeyPassthrough;
        AppLog.Warn("overlay", $"Overlay key {hotkey}: {(result.Held ? "held via " + result.Via : "refused (" + result.Refusal + ")")}");
        RefreshOverlayPassthrough();
    }

    /// <summary>The key, the controller chord: open the overlay over the game in front, or close it.</summary>
    private void ToggleRhiOverlay(string from)
    {
        if (DataContext is not MainWindowViewModel vm || !vm.OverlaySettings.RhiOverlayOn) return;
        if (_overlayWindow?.IsOpen == true)
        {
            _overlayWindow.Close(returnToGame: true);
            return;
        }
        var games = vm.OverlayLibraryGames;
        var watch = vm.LaunchedGames;
        var watched = _activeWindowWatch?.Pid; // council r1: the watch's answer when it runs, else KWin is asked once
        UiExceptionGuard.Forget(Task.Run(() =>
        {
            var running = watch.RunningGames();
            var front = X11Windows.Front();
            // No X11 window in front: a Wayland window may be (fix round 1, C4); KWin says whose it is.
            var compositor = front.Kind == FrontKind.Window ? null
                : watched is { } known ? (known > 0 ? known : null)
                : KWinActiveWindow.PidAsync(OverlayStacking.ScriptFolder).GetAwaiter().GetResult();
            return OverlayGameResolver.Resolve(front, games, running, LinuxProcessTable.Instance, Environment.ProcessId, compositor);
        }).ContinueWith(t => Dispatcher.UIThread.Post(() => OpenResolved(vm, t.Result, from)), TaskScheduler.Default), "overlay-resolve");
    }

    private void OpenResolved(MainWindowViewModel vm, (OverlayGame? Game, NoOverlayGame Why) resolved, string from)
    {
        if (!vm.OverlaySettings.RhiOverlayOn || _overlayWindow?.IsOpen == true) return;
        if (resolved.Game is not { } target)
        {
            AppLog.Warn("overlay", $"Overlay ({from}): not opened, {resolved.Why}"); // never over RHI itself or other apps
            return;
        }
        if (vm.IsOverlayDisabled(target.Game)) // switched off for this game (its ⚙)
        {
            AppLog.Warn("overlay", $"Overlay ({from}): off for '{target.Game.Name}', not opened");
            return;
        }
        // The main window's open flyouts, menus and drop-downs close first, as upstream's light-dismiss ones do when the overlay
        // takes the focus: on X11 they would stay above it.
        if (OpenPopups.CloseIn(this) is > 0 and var closed) AppLog.Warn("overlay", $"Closed {closed} open popup(s) of the main window");
        _overlayWindow ??= NewOverlayWindow(vm);
        _overlayWindow.Open(target);
    }

    private OverlayWindow NewOverlayWindow(MainWindowViewModel vm)
    {
        var window = new OverlayWindow(new OverlayHost(vm, RhiOverlayKeyText, _overlayPauser!,
            g => vm.LaunchedGames.Latest(g.Game)?.Since));
        window.Hidden += () => _overlayPadActive = false;
        return window;
    }

    // ── Controller ────────────────────────────────────────────────────────────

    private void UpdateOverlayPadTimer()
    {
        var on = DataContext is MainWindowViewModel vm && vm.OverlaySettings.RhiOverlayOn && vm.OverlaySettings.RhiOverlayController;
        if (on && _overlayPadTimer is null)
        {
            _overlayPadTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(OverlayPadIdleMs) };
            _overlayPadTimer.Tick += (_, _) =>
            {
                try { OverlayPadTick(); }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { AppLog.Warn("overlay", "controller step failed", ex); }
            };
        }
        if (on)
        {
            _pad ??= new SdlGamepad(); // the reader Spotlight's controller code shares
            if (_pad.Available) _overlayPadTimer!.Start();
        }
        else _overlayPadTimer?.Stop();
    }

    private void OverlayPadTick()
    {
        if (_pad is null || _overlayPadTimer is null) return;
        bool open = _overlayWindow?.IsOpen == true;
        // An RHI window in front (not the overlay): Spotlight's controller code has the pad
        if (!open && RhiWindows().Any(w => w.IsActive))
        {
            ResetOverlayCombo();
            SetOverlayPadInterval(OverlayPadIdleMs);
            return;
        }
        long now = _padClock.ElapsedMilliseconds;
        if (!_pad.TryRead(now, out var state))
        {
            ResetOverlayCombo();
            SetOverlayPadInterval(OverlayPadNoneMs);
            return;
        }
        // Hold View + Menu: open / close
        if ((state.Buttons & OverlayCombo) == OverlayCombo)
        {
            if (_overlayComboSince < 0) _overlayComboSince = now;
            else if (!_overlayComboUsed && now - _overlayComboSince >= OverlayComboHoldMs)
            {
                _overlayComboUsed = true;
                _overlayPadActive = false; // ignore what's held when the overlay appears
                ToggleRhiOverlay("controller");
                open = _overlayWindow?.IsOpen == true;
            }
        }
        else ResetOverlayCombo();

        if (!open)
        {
            _overlayPadActive = false;
            SetOverlayPadInterval(OverlayPadIdleMs);
            return;
        }
        SetOverlayPadInterval(OverlayPadFastMs);
        if (!_overlayPadActive)
        {
            _overlayPadActive = true;
            _overlayPoller.Reset(state);
            return;
        }
        var actions = _overlayPoller.Update(state, now, out var scroll);
        foreach (var a in actions)
            if (a is not (PadAction.Settings or PadAction.Filters)) // Menu / View are the close combo
                _overlayWindow!.HandlePad(a);
        if (scroll != 0) _overlayWindow!.PadScroll(scroll);
    }

    private void ResetOverlayCombo()
    {
        _overlayComboSince = -1;
        _overlayComboUsed = false;
    }

    private void SetOverlayPadInterval(int ms)
    {
        if (_overlayPadTimer is not null && (int)_overlayPadTimer.Interval.TotalMilliseconds != ms) _overlayPadTimer.Interval = TimeSpan.FromMilliseconds(ms);
    }

    // ── Passthrough ───────────────────────────────────────────────────────────

    /// <summary>Starts or stops watching the window in front to match Settings and the per-game switches. UI thread.</summary>
    private void RefreshOverlayPassthrough()
    {
        _passthroughPid = 0; // switches may have changed: look at the window in front again
        var want = DataContext is MainWindowViewModel vm && _overlayHotkey is not null && vm.OverlaySettings.RhiOverlayOn
                   && vm.AnyOverlayDisabled && (_overlayHotkey.Held || _hotkeyPassthrough);
        if (!want)
        {
            _passthroughTimer?.Stop();
            if (_activeWindowWatch is { } watch)
            {
                _activeWindowWatch = null;
                UiExceptionGuard.Forget(watch.DisposeAsync().AsTask(), "overlay-kwin-watch");
            }
            if (_hotkeyPassthrough) TakeBackHotkey("no game has the overlay off");
            return;
        }
        if (_activeWindowWatch is null)
        {
            _activeWindowWatch = KWinActiveWindowWatch.ForSession(OverlayStacking.ScriptFolder);
            UiExceptionGuard.Forget(_activeWindowWatch.StartAsync(), "overlay-kwin-watch");
        }
        if (_passthroughTimer is null)
        {
            _passthroughTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _passthroughTimer.Tick += (_, _) => CheckForegroundForPassthrough();
        }
        if (!_passthroughTimer.IsEnabled)
        {
            _passthroughTimer.Start();
            AppLog.Warn("overlay", "Watching the window in front (games with the overlay off)");
        }
        CheckForegroundForPassthrough();
    }

    private void CheckForegroundForPassthrough()
    {
        if (_passthroughBusy || DataContext is not MainWindowViewModel vm || _overlayHotkey is null) return;
        var games = vm.OverlayLibraryGames;
        var watched = _activeWindowWatch?.Pid;
        _passthroughBusy = true;
        UiExceptionGuard.Forget(Task.Run(() =>
        {
            // The resolver's way (council r1): the X11 window in front, else KWin's active window (a Wayland window)
            var front = X11Windows.Front();
            var pid = OverlayGameResolver.FrontPid(front, watched);
            // RHI's own windows (main window, overlay) change nothing: opening the overlay keeps the state
            if (pid == 0 || pid == Environment.ProcessId) return (Pid: -1, Game: (DetectedGame?)null);
            return (Pid: pid, Game: OverlayGameResolver.MatchProcess(LinuxProcessTable.Instance, pid, games, Environment.ProcessId));
        }).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            _passthroughBusy = false;
            if (!t.IsCompletedSuccessfully || t.Result.Pid < 0 || t.Result.Pid == _passthroughPid) return;
            _passthroughPid = t.Result.Pid;
            var off = t.Result.Game is { } g && vm.IsOverlayDisabled(g) ? g : null;
            if (off is not null && !_hotkeyPassthrough && _overlayHotkey.Held)
            {
                _hotkeyPassthrough = true;
                UiExceptionGuard.Forget(_overlayHotkey.ReleaseAsync(), "overlay-passthrough");
                vm.Overlay.KeyActive = true;
                AppLog.Warn("overlay", $"'{off.Name}' in front has the overlay off: key passed to the game");
            }
            else if (off is null && _hotkeyPassthrough) TakeBackHotkey("another window is in front");
        }), TaskScheduler.Default), "overlay-passthrough-check");
    }

    private void TakeBackHotkey(string why)
    {
        _hotkeyPassthrough = false;
        if (DataContext is not MainWindowViewModel vm || _overlayHotkey is null || !vm.OverlaySettings.RhiOverlayOn) return;
        AppLog.Warn("overlay", "Key back: " + why);
        UiExceptionGuard.Forget(RegisterOverlayKeyAsync(vm, vm.OverlaySettings.RhiOverlayHotkey), "overlay-take-back");
    }

    // ── Shutdown ──────────────────────────────────────────────────────────────

    private void DisposeRhiOverlay()
    {
        _overlayPadTimer?.Stop();
        _passthroughTimer?.Stop();
        if (_activeWindowWatch is { } activeWatch)
        {
            _activeWindowWatch = null;
            try { activeWatch.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2)); }
            catch (AggregateException ex) { AppLog.Warn("overlay", "KWin's watch script was not unloaded", ex); }
        }
        _overlayPauser?.Resume();
        _overlayWindow?.Destroy(); // saves the notes being typed
        _overlayWindow = null;
        if (_overlayHotkey is { } hotkey)
        {
            _overlayHotkey = null;
            // Let go of the key before RHI's process ends (the desktop drops it with the connection anyway).
            try { hotkey.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2)); }
            catch (AggregateException ex) { AppLog.Warn("overlay", "Could not let go of the overlay key", ex); }
        }
    }
}
