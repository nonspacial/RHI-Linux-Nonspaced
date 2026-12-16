using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.Views;

/// <summary>
/// w5/ini-presets (#188): Settings → Components → ReLimiter (upstream 2.8.7 Settings "ReLimiter"): the on-screen
/// display key, shared presets, DLSS info on the display, a global FPS cap (upstream's VRR presets or a custom value,
/// whose box shows only for Custom) and "Apply to all games". #359 (upstream 2.9.6.10): the five OSD preset / Move OSD /
/// blackout / OLED Care keys under the Overlay key, Auto VRR in place of Off, the VRR caps from the displays' exact refresh
/// rates, Pacing preference (v4) and Driver FPS limit on install under DLSS hooks, and Save to global relimiter.ini beside
/// Write to all ReLimiter games. The Settings dialog reads the values it saves.
/// </summary>
internal sealed class ReLimiterSettingsRows
{
    private readonly ReShadeHotkeyEditor _osdKey;
    private readonly ComboBox _shared;
    private readonly ComboBox _dlssHooks;
    private readonly ComboBox _fps;
    private readonly NumericUpDown _customFps;
    private readonly Action<string> _showStatus;
    private readonly OptionList<int> _fpsList;
    private readonly ComboBox _pacing;
    private readonly ComboBox _driverFps;
    private readonly IReadOnlyList<(ReLimiterPresetKeys.Bind Bind, ReLimiterKeyBox Box)> _keys;
    private int _savedFps;

    /// <summary>#359: a key, the pacing preference or the driver FPS limit changed (the dialog saves these at once, as upstream).</summary>
    public event Action? Changed;

    public ReLimiterSettingsRows(LinuxAppSettings settings, IniPresetsPresenter presenter, Action<string> showStatus,
        IReadOnlyList<double>? displayRates = null)
    {
        _showStatus = showStatus;
        _savedFps = settings.ReLimiterTargetFps;
        _fpsList = OptionLists.ReLimiterTargetFpsFor(displayRates ?? []); // #359: VRR caps from the displays' exact rates
        _osdKey = new ReShadeHotkeyEditor(ReLimiterIniEditor.ToEditorValue(settings.ReLimiterOsdHotkey), "123,0,0,0");
        _shared = Combo("ReLimiterSharedPresets", settings.ReLimiterSharedPresets, "Ini.ReLimiterSharedPresetsTip");
        _dlssHooks = Combo("ReLimiterDlssHooks", settings.ReLimiterDlssHooks, "Ini.ReLimiterDlssHooksTip");
        _fps = new ComboBox { Name = "ReLimiterTargetFps", ItemsSource = _fpsList.Items, MinWidth = 230 };
        ToolTip.SetTip(_fps, UiLocalizationService.Text("Ini.ReLimiterTargetFpsTip"));
        ToolTip.SetShowDelay(_fps, 2000);
        _customFps = new NumericUpDown
        {
            Name = "ReLimiterCustomFps",
            Minimum = ReLimiterIniEditor.MinTargetFps,
            Maximum = ReLimiterIniEditor.MaxTargetFps,
            Increment = 1,
            FormatString = "0",
            MinWidth = 140,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        _fps.SelectionChanged += (_, _) => _customFps.IsVisible = _fpsList.Value(_fps.SelectedItem?.ToString()) == OptionLists.CustomTargetFps;
        SetFps(settings.ReLimiterTargetFps);

        // #359 (upstream SettingsHandler.ReLimiterKeys): the five keys, under the Overlay key.
        var keyTip = UiLocalizationService.Text("Rl.KeyBoxTip");
        var keys = ReLimiterPresetKeys.Normalize(settings.ReLimiterPresetKeys);
        _keys = ReLimiterPresetKeys.Keys.Select(bind =>
        {
            var box = new ReLimiterKeyBox("ReLimiterKey_" + bind.PresetKey, keys[bind.PresetKey],
                UiLocalizationService.Text(KeyHelp(bind.PresetKey)) + " " + keyTip);
            box.Changed += () => Changed?.Invoke();
            return (bind, box);
        }).ToList();
        // #359 (upstream SettingsHandler.ReLimiterPacing / LimiterDriverFps): under DLSS hooks.
        _pacing = new ComboBox { Name = "ReLimiterPacing", ItemsSource = OptionLists.ReLimiterPacing.Items, MinWidth = 210 };
        _pacing.SelectedItem = OptionLists.ReLimiterPacing.Display(settings.ReLimiterPacingPreference);
        ToolTip.SetTip(_pacing, UiLocalizationService.Text("Rl.PacingTip"));
        ToolTip.SetShowDelay(_pacing, 2000);
        _pacing.SelectionChanged += (_, _) => Changed?.Invoke();
        _driverFps = new ComboBox { Name = "ReLimiterDriverFps", ItemsSource = OptionLists.LimiterDriverFps.Items, MinWidth = 210 };
        _driverFps.SelectedItem = OptionLists.LimiterDriverFps.Display(settings.LimiterTurnsOffDriverFps);
        ToolTip.SetTip(_driverFps, UiLocalizationService.Text("Rl.DriverFpsTip"));
        ToolTip.SetShowDelay(_driverFps, 2000);
        _driverFps.SelectionChanged += (_, _) => Changed?.Invoke();

        var apply = new Button
        {
            Name = "ReLimiterApplyAll",
            Content = UiLocalizationService.Text("Set.WriteReLimiterToAll"),
            Padding = new Thickness(12, 6),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        ToolTip.SetTip(apply, UiLocalizationService.Text("Ini.ReLimiterApplyTip"));
        ToolTip.SetShowDelay(apply, 2000);
        async Task ApplyAll()
        {
            apply.IsEnabled = false;
            try
            {
                var current = presenter.SavedSettings();
                ReadInto(current);
                presenter.Save(current);
                showStatus(await presenter.ApplyReLimiterSettingsToAllAsync(current));
            }
            finally { apply.IsEnabled = true; }
        }
        // Review finding 5: asks inline with the count before writing into every game.
        var confirm = new InlineConfirmation("ReLimiterApplyAll", nameof(ReLimiterSettingsRows));
        apply.Click += async (_, _) => await UiExceptionGuard.RunAsync(async () =>
        {
            var current = presenter.SavedSettings();
            ReadInto(current);
            if (presenter.ApplyToAllQuestion(IniApplyAll.ReLimiterSettings, current) is { } question) confirm.Ask(question, ApplyAll);
            else await ApplyAll();
        }, nameof(ReLimiterSettingsRows));

        // #359 (upstream SettingsHandler.ReLimiterTemplate): beside Write to all, into the global relimiter.ini only.
        var saveGlobal = new Button
        {
            Name = "ReLimiterSaveGlobal",
            Content = UiLocalizationService.Text("Rl.SaveGlobal"),
            Padding = new Thickness(12, 6),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        ToolTip.SetTip(saveGlobal, UiLocalizationService.Text("Rl.SaveGlobalTip"));
        ToolTip.SetShowDelay(saveGlobal, 2000);
        var saveGlobalStatus = new TextBlock { Name = "ReLimiterSaveGlobalStatus", TextWrapping = TextWrapping.Wrap, IsVisible = false, Classes = { "settingsHelp" } };
        saveGlobal.Click += async (_, _) => await UiExceptionGuard.RunAsync(() =>
        {
            var current = presenter.SavedSettings();
            ReadInto(current);
            presenter.Save(current);
            saveGlobalStatus.Text = presenter.SaveReLimiterToTemplate(current);
            saveGlobalStatus.IsVisible = true;
            return Task.CompletedTask;
        }, nameof(ReLimiterSettingsRows));

        var choices = new StackPanel { Spacing = 8 };
        foreach (var (label, control) in new (string, Control)[]
                 {
                     (UiLocalizationService.Text("Ini.ReLimiterSharedPresets"), _shared),
                     (UiLocalizationService.Text("Ini.ReLimiterDlssHooks"), _dlssHooks),
                     (UiLocalizationService.Text("Rl.Pacing"), _pacing),
                     (UiLocalizationService.Text("Rl.DriverFps"), _driverFps)
                 })
        {
            choices.Children.Add(Labeled(label, control));
        }
        var fpsRow = new WrapPanel { Orientation = Orientation.Horizontal };
        _fps.Margin = new Thickness(0, 0, 8, 6);
        fpsRow.Children.Add(_fps);
        fpsRow.Children.Add(_customFps);

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(SettingsLayout.SubHeading("ReLimiter", UiLocalizationService.Text("Ini.ReLimiterApplyNote")));
        // Upstream 2.9.4 (MainWindow.xaml, Components › ReLimiter): Overlay key, Target FPS, Shared presets, DLSS hooks.
        panel.Children.Add(Labeled(UiLocalizationService.Text("Set.OverlayKey"), _osdKey.Control));
        foreach (var (bind, box) in _keys) panel.Children.Add(SettingsLayout.Row(UiLocalizationService.Text(KeyLabel(bind.PresetKey)), box.Control,
            tip: UiLocalizationService.Text(KeyHelp(bind.PresetKey)) + " " + keyTip));
        panel.Children.Add(Labeled(UiLocalizationService.Text("Ini.ReLimiterTargetFps"), fpsRow));
        panel.Children.Add(choices);
        apply.Classes.Add("settingsPrimary");
        panel.Children.Add(SettingsLayout.Block(SettingsLayout.Buttons(apply, saveGlobal)));
        panel.Children.Add(saveGlobalStatus);
        panel.Children.Add(confirm.Control);
        panel.Children.Add(SettingsLayout.Help(UiLocalizationService.Text("Ini.ReLimiterApplyNote")));
        Control = panel;
    }

    public Control Control { get; }

    public string OsdHotkey => ReLimiterIniEditor.FromEditorValue(_osdKey.Value);
    public bool SharedPresets => OptionLists.OffOn.Value(_shared.SelectedItem?.ToString());
    public bool DlssHooks => OptionLists.OffOn.Value(_dlssHooks.SelectedItem?.ToString());

    public int TargetFps
    {
        get
        {
            var selected = _fpsList.Value(_fps.SelectedItem?.ToString());
            if (selected != OptionLists.CustomTargetFps) return selected;
            // #295: an invalid custom value keeps the saved cap and says so (it used to become "no cap" silently).
            var fps = IniPresetsPresenter.CustomTargetFps(_customFps.Value, _savedFps, out var problem);
            if (problem is not null) _showStatus(problem);
            return fps;
        }
    }

    /// <summary>#359: v4's pacing preference (latency | balanced | smooth).</summary>
    public string PacingPreference => OptionLists.ReLimiterPacing.Value(_pacing.SelectedItem?.ToString());

    /// <summary>#359: Driver FPS limit on install: Turn off (true) or Leave alone.</summary>
    public bool LimiterTurnsOffDriverFps => OptionLists.LimiterDriverFps.Value(_driverFps.SelectedItem?.ToString());

    /// <summary>#359: the five keys by their presets.ini name ("" = none).</summary>
    public Dictionary<string, string> PresetKeys => _keys.ToDictionary(k => k.Bind.PresetKey, k => k.Box.Value, StringComparer.OrdinalIgnoreCase);

    public void ReadInto(LinuxAppSettings settings)
    {
        settings.ReLimiterOsdHotkey = OsdHotkey;
        settings.ReLimiterSharedPresets = SharedPresets;
        settings.ReLimiterDlssHooks = DlssHooks;
        settings.ReLimiterTargetFps = TargetFps;
        settings.ReLimiterPacingPreference = PacingPreference;
        settings.LimiterTurnsOffDriverFps = LimiterTurnsOffDriverFps;
        settings.ReLimiterPresetKeys = PresetKeys;
        _savedFps = settings.ReLimiterTargetFps;
    }

    public void Reset(LinuxAppSettings defaults)
    {
        _osdKey.SetValue(ReLimiterIniEditor.ToEditorValue(defaults.ReLimiterOsdHotkey));
        _shared.SelectedItem = OptionLists.OffOn.Display(defaults.ReLimiterSharedPresets);
        _dlssHooks.SelectedItem = OptionLists.OffOn.Display(defaults.ReLimiterDlssHooks);
        SetFps(defaults.ReLimiterTargetFps);
        _pacing.SelectedItem = OptionLists.ReLimiterPacing.Display(defaults.ReLimiterPacingPreference);
        _driverFps.SelectedItem = OptionLists.LimiterDriverFps.Display(defaults.LimiterTurnsOffDriverFps);
        var keys = ReLimiterPresetKeys.Normalize(defaults.ReLimiterPresetKeys);
        foreach (var (bind, box) in _keys) box.Set(keys[bind.PresetKey]);
    }

    // r1 R7: one table for each ReLimiterPresetKeys.Bind's label and help (the language keys stay in RHI.Desktop).
    private static readonly IReadOnlyDictionary<string, (string Label, string Help)> KeyText = new Dictionary<string, (string, string)>
    {
        ["prev_key"] = ("Rl.KeyPrev", "Rl.KeyPrevHelp"),
        ["next_key"] = ("Rl.KeyNext", "Rl.KeyNextHelp"),
        ["position_cycle_key"] = ("Rl.KeyMove", "Rl.KeyMoveHelp"),
        ["blackout_key"] = ("Rl.KeyBlackout", "Rl.KeyBlackoutHelp"),
        ["oled_care_key"] = ("Rl.KeyOledCare", "Rl.KeyOledCareHelp"),
    };

    private static string KeyLabel(string presetKey) => KeyText[presetKey].Label;

    private static string KeyHelp(string presetKey) => KeyText[presetKey].Help;

    // A saved cap that is not one of the presets shows as Custom with its value in the box.
    private void SetFps(int fps)
    {
        var preset = fps == 0 || _fpsList.Values.Contains(fps) ? fps : OptionLists.CustomTargetFps;
        _fps.SelectedItem = _fpsList.Display(preset);
        _customFps.Value = preset == OptionLists.CustomTargetFps ? fps : 165;
        _customFps.IsVisible = preset == OptionLists.CustomTargetFps;
    }

    private static ComboBox Combo(string name, bool value, string tipKey)
    {
        var combo = new ComboBox { Name = name, ItemsSource = OptionLists.OffOn.Items, SelectedItem = OptionLists.OffOn.Display(value), MinWidth = 140 };
        ToolTip.SetTip(combo, UiLocalizationService.Text(tipKey));
        ToolTip.SetShowDelay(combo, 2000);
        return combo;
    }

    // #296: the Settings row layout (name left, control right).
    private static Control Labeled(string label, Control control) => SettingsLayout.Row(label, control, tip: ToolTip.GetTip(control) as string);
}
