using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Overlay;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.Views;

/// <summary>
/// w15/overlay (#315, upstream 2.9.3+ <c>SettingsHandler.Overlay</c>): Settings › Overlay &amp; Achievements › RHI overlay,
/// before Achievements. Upstream's two columns: RHI overlay (Off / On) and Controller (hold View + Menu) on the left; Hotkey
/// (click, then press the key with Ctrl or Alt; Backspace puts back the default) and Pause the game while open on the right;
/// the status line under them. Each change is saved at once and the window follows it (the key registered again).
/// Linux: the key goes to the desktop (the GlobalShortcuts portal or KGlobalAccel); where the desktop keeps its own key for
/// RHI (the portal, after the first time) the status line shows the desktop's key, and Desktop shortcut settings opens them.
/// </summary>
internal sealed class RhiOverlaySettingsCard
{
    private static string T(string key) => UiLocalizationService.Text(key);

    private readonly ComboBox _on;
    private readonly ComboBox _pad;
    private readonly ComboBox _pause;
    private readonly TextBox _key;
    private readonly TextBlock _status;
    private readonly Button _desktop;
    private readonly RhiOverlayState _state;
    private string _hotkey;
    private string? _keyHint; // a refused key press ("use Ctrl or Alt"), shown until the next change

    public Border Control { get; }

    /// <summary>A setting changed (the dialog saves it at once, as upstream).</summary>
    public event Action? Changed;

    /// <param name="openDesktopShortcuts">Opens the desktop's shortcut settings for RHI (portal version 2); null when not offered.</param>
    public RhiOverlaySettingsCard(LinuxAppSettings settings, RhiOverlayState state, Func<Task<bool>>? openDesktopShortcuts)
    {
        _state = state;
        _hotkey = settings.RhiOverlayHotkey;
        var offOn = OptionLists.OffOn.Items;
        ComboBox OnOff(string name, bool value, string label)
        {
            var combo = new ComboBox { Name = name, ItemsSource = offOn, SelectedItem = OptionLists.OffOn.Display(value), MinWidth = 160 };
            Avalonia.Automation.AutomationProperties.SetName(combo, label);
            combo.SelectionChanged += (_, _) => { _keyHint = null; Changed?.Invoke(); };
            return combo;
        }
        _on = OnOff("RhiOverlayOn", settings.RhiOverlayOn, Language.L("RHI overlay"));
        _pad = OnOff("RhiOverlayController", settings.RhiOverlayController, Language.L("Open the RHI overlay with a controller"));
        _pause = OnOff("RhiOverlayPauseGame", settings.RhiOverlayPauseGame, Language.L("Pause the game while the RHI overlay is open"));
        SettingsLayout.Tip(_on, T("Ov.OnTip"));
        SettingsLayout.Tip(_pad, Language.L("Hold View + Menu (Back + Start; Share + Options on PlayStation) for half a second in a game to open or close the overlay. While it's open: D-pad to move, A to select, B to go back, LB / RB to jump between columns, right stick to scroll."));
        SettingsLayout.Tip(_pause, T("Ov.PauseTip"));

        _key = new TextBox { Name = "RhiOverlayHotkey", IsReadOnly = true, MinWidth = 160, Text = Display(_hotkey) };
        Avalonia.Automation.AutomationProperties.SetName(_key, Language.L("RHI overlay hotkey"));
        SettingsLayout.Tip(_key, UiLocalizationService.Format("Ov.HotkeyTip", OverlayKey.Default.Display())); // Linux's default
        _key.AddHandler(InputElement.KeyDownEvent, KeyPressed, RoutingStrategies.Tunnel);

        _status = new TextBlock { Name = "RhiOverlayStatus", TextWrapping = TextWrapping.Wrap, Classes = { "settingsHelp" } };
        _desktop = SettingsLayout.Button(T("Ov.DesktopShortcuts"), T("Ov.DesktopShortcutsTip"), "RhiOverlayDesktopShortcuts");
        _desktop.IsVisible = false;
        if (openDesktopShortcuts is not null)
            _desktop.Click += (_, _) => RHI.Desktop.Diagnostics.UiExceptionGuard.Forget(openDesktopShortcuts(), "RhiOverlayDesktopShortcuts");

        Control = SettingsLayout.Card(Language.L("RHI overlay"),
            Language.L("A full-screen RHI page over your game, opened with a key or a controller: achievements, screenshots, your notes, playtime and the game's mod setup. Works while RHI is running, including from the tray."),
            null,
            [SettingsLayout.Row(Language.L("RHI overlay"), _on), SettingsLayout.Row(Language.L("Controller (hold View + Menu)"), _pad)],
            [SettingsLayout.Row(Language.L("Hotkey"), _key), SettingsLayout.Row(Language.L("Pause the game while open"), _pause)]);
        Control.Name = "RhiOverlaySettingsCard";
        if (Control.Child is StackPanel body)
        {
            body.Children.Add(_status);
            body.Children.Add(SettingsLayout.Block(_desktop));
        }
        state.PropertyChanged += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => UpdateStatus(Current()));
        UpdateStatus(settings);
    }

    private static string Display(string hotkey) => (OverlayKey.Parse(hotkey) ?? OverlayKey.Default).Display();

    public bool On => _on.SelectedItem is string s && OptionLists.OffOn.Value(s);
    public bool Controller => _pad.SelectedItem is string s && OptionLists.OffOn.Value(s);
    public bool PauseGame => _pause.SelectedItem is string s && OptionLists.OffOn.Value(s);
    public string Hotkey => _hotkey;

    /// <summary>Writes what the card shows into the settings being saved.</summary>
    public void WriteTo(LinuxAppSettings settings)
    {
        settings.RhiOverlayOn = On;
        settings.RhiOverlayHotkey = _hotkey;
        settings.RhiOverlayController = Controller;
        settings.RhiOverlayPauseGame = PauseGame;
    }

    /// <summary>Settings › Reset: the defaults (upstream's: off, controller on, pause off; RHI Linux's key, Ctrl + Alt + G).</summary>
    public void Reset(LinuxAppSettings defaults)
    {
        _on.SelectedItem = OptionLists.OffOn.Display(defaults.RhiOverlayOn);
        _pad.SelectedItem = OptionLists.OffOn.Display(defaults.RhiOverlayController);
        _pause.SelectedItem = OptionLists.OffOn.Display(defaults.RhiOverlayPauseGame);
        _hotkey = defaults.RhiOverlayHotkey;
        _key.Text = Display(_hotkey);
        _keyHint = null;
    }

    private LinuxAppSettings Current()
    {
        var settings = new LinuxAppSettings();
        WriteTo(settings);
        return settings;
    }

    private void UpdateStatus(LinuxAppSettings settings)
    {
        var warn = false;
        _status.Text = _keyHint ?? _state.StatusFor(settings, out warn);
        if (_keyHint is not null) warn = true;
        _status.Classes.Set("warning", warn);
        _desktop.IsVisible = settings.RhiOverlayOn && _state.Result?.Via == ShortcutVia.Portal;
    }

    /// <summary>The key box (upstream RhiOverlayHotkeyBox_PreviewKeyDown): a key with Ctrl or Alt, or Shift with an F key.</summary>
    private void KeyPressed(object? sender, KeyEventArgs e)
    {
        if (IsModifier(e.Key) || e.Key is Key.Tab or Key.Escape) return; // focus moves on; a modifier alone waits for the key
        e.Handled = true;
        string hotkey;
        if (e.Key == Key.Back) hotkey = OverlayKey.DefaultText;
        else
        {
            if (OverlayKeyCapture.VirtualKey(e.Key) is not { } vk) return;
            var key = new OverlayKey(vk, e.KeyModifiers.HasFlag(KeyModifiers.Control), e.KeyModifiers.HasFlag(KeyModifiers.Shift),
                e.KeyModifiers.HasFlag(KeyModifiers.Alt));
            if (!key.HasModifier)
            {
                // A key on its own (or Shift + a letter) would be taken from every program while RHI runs
                _keyHint = Language.L("Use the key with Ctrl or Alt (or Shift with an F key), so games and other programs still get the key on its own.");
                UpdateStatus(Current());
                return;
            }
            hotkey = key.ToText();
        }
        _keyHint = null;
        _key.Text = Display(hotkey);
        if (hotkey == _hotkey) return;
        _hotkey = hotkey;
        Changed?.Invoke();
    }

    private static bool IsModifier(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
        or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin;
}

/// <summary>Avalonia's keys as Windows virtual-key codes (the overlay key's saved form, upstream's).</summary>
internal static class OverlayKeyCapture
{
    public static int? VirtualKey(Key key)
    {
        var vk = RHI.Desktop.ViewModels.VirtualKeys.Of(key);
        return vk is { } code && OverlayKey.Known(code) ? code : null;
    }
}
