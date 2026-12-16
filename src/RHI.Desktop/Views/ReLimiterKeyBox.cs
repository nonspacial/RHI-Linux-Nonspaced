using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.Views;

/// <summary>
/// #359 (upstream 2.9.6.10 <c>SettingsHandler.ReLimiterKeys</c>): one of ReLimiter's OSD preset / Move OSD / blackout /
/// OLED Care keys. Click the box and press a key (Ctrl, Alt and Shift combinations work); Backspace or ↺ clears it. The
/// value is ReLimiter's key name (<see cref="ReLimiterIniEditor.HotkeyName"/>), "" for none.
/// </summary>
internal sealed class ReLimiterKeyBox
{
    private readonly TextBox _box;
    private string _value = "";

    public ReLimiterKeyBox(string name, string value, string tip)
    {
        _box = new TextBox { Name = name, IsReadOnly = true, MinWidth = 160, PlaceholderText = UiLocalizationService.Text("Uplift.KeyNone") };
        var clear = new Button { Content = "↺", Name = name + "Clear", Padding = new Thickness(8, 2) };
        ToolTip.SetTip(_box, tip);
        ToolTip.SetShowDelay(_box, 2000);
        ToolTip.SetTip(clear, tip);
        _box.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (GitcUpliftPresenter.VirtualKey(e.Key) is not { } vk) return; // Tab, Enter, Escape and modifiers keep their job
            e.Handled = true;
            if (vk == 0) { Set(""); return; }
            var mods = e.KeyModifiers;
            Set(ReLimiterIniEditor.HotkeyName(new ReShadeHotkeyCodec.Binding(vk, mods.HasFlag(KeyModifiers.Control),
                mods.HasFlag(KeyModifiers.Shift), mods.HasFlag(KeyModifiers.Alt))));
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        clear.Click += (_, _) => Set("");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(_box);
        row.Children.Add(clear);
        Control = row;
        Set(value);
    }

    public Control Control { get; }

    /// <summary>The key in ReLimiter's form, "" for none.</summary>
    public string Value => _value;

    public event Action? Changed;

    public void Set(string? value)
    {
        var normalized = ReLimiterIniEditor.TryParseHotkey(value, out var binding) ? ReLimiterIniEditor.HotkeyName(binding) : "";
        var changed = normalized != _value;
        _value = normalized;
        _box.Text = normalized;
        if (changed) Changed?.Invoke();
    }
}
