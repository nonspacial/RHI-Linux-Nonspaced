using Avalonia;
using Avalonia.Controls;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.Views;

/// <summary>
/// #355 (upstream 2.9.6.4 <c>SettingsHandler.Luma</c>): Settings › ReShade, RenoDX &amp; Luma › Luma, for Luma's standalone
/// builds: Install ReShade with Luma (Off / On, default On) on the left; Luma menu key and Write key to all Luma games on the
/// right. Shown once a game has RHI's standalone Luma (upstream also with its <c>lumaStandalone</c> manifest flag or a dev
/// unlock). Linux: the key is picked from a list (as the OptiScaler overlay key row), not captured from a key press.
/// </summary>
internal sealed class LumaSettingsCard
{
    private static string T(string key) => UiLocalizationService.Text(key);

    /// <summary>The keys offered (Windows virtual-key codes, as Luma.toml stores them); 0 = Luma's default, Insert.</summary>
    internal static readonly IReadOnlyList<(int Code, string Name)> Keys =
    [
        (0, ""), (0x24, "Home"), (0x23, "End"), (0x21, "Page Up"), (0x22, "Page Down"), (0x2E, "Delete"), (0x13, "Pause"), (0x91, "Scroll Lock"),
        .. Enumerable.Range(0, 12).Select(i => (0x70 + i, "F" + (i + 1)))
    ];

    private readonly ComboBox _reShade;
    private readonly ComboBox _key;

    public Border Control { get; }

    /// <summary>A choice changed (the dialog saves it at once, as upstream).</summary>
    public event Action? Changed;

    public LumaSettingsCard(LinuxAppSettings settings, Func<int, Task<string>> writeToAll, Action<string> show)
    {
        _reShade = new ComboBox
        {
            Name = "LumaInstallsReShade",
            ItemsSource = RHI.Desktop.ViewModels.OptionLists.OffOn.Items,
            SelectedItem = RHI.Desktop.ViewModels.OptionLists.OffOn.Display(settings.LumaInstallsReShade),
            MinWidth = 160
        };
        _key = new ComboBox
        {
            Name = "LumaMenuKey",
            ItemsSource = Keys.Select(key => key.Code == 0 ? T("Default (Insert)") : key.Name).ToArray(),
            SelectedIndex = Math.Max(0, Keys.ToList().FindIndex(key => key.Code == settings.LumaMenuKey)),
            MinWidth = 180
        };
        SettingsLayout.Tip(_key, LumaKeyTip);
        _reShade.SelectionChanged += (_, _) => Changed?.Invoke();
        _key.SelectionChanged += (_, _) => Changed?.Invoke();
        var write = SettingsLayout.Primary(T("Write key to all Luma games"),
            T("Writes the key into Luma.toml in every game where RHI installed a Luma build that runs without ReShade. Default removes RHI's key so Luma uses Insert. Skips hidden games and games that are running."),
            "LumaMenuKeyWriteAll");
        write.Click += (_, _) => UiExceptionGuard.Forget(WriteAsync(), "LumaMenuKeyWriteAll");
        async Task WriteAsync()
        {
            write.IsEnabled = false;
            try { show(await writeToAll(Key)); }
            finally { write.IsEnabled = true; }
        }

        Control = SettingsLayout.Card("Luma",
            T("For Luma builds that run without ReShade (Luma is the game's dxgi.dll). Luma's peak brightness is the one above, shared with RenoDX."), null,
            [SettingsLayout.Row(T("Install ReShade with Luma"), _reShade, tip: LumaReShadeTip)],
            [SettingsLayout.Row(T("Luma menu key"), _key, tip: LumaKeyTip), SettingsLayout.Block(write)]);
        Control.Name = "LumaSettingsCard";
    }

    private static string LumaReShadeTip => T("Newer Luma builds are dxgi.dll themselves and run without ReShade. With this on, RHI also installs ReShade beside Luma (as ReShade64.dll or ReShade32.dll, which Luma loads), so ReShade effects and add-ons such as RenoDX and ReLimiter work in that game. Off installs Luma alone; a ReShade RHI already installed in the game is always kept and moved beside Luma.");

    private static string LumaKeyTip => T("Lu.MenuKeyTip");

    /// <summary>Install ReShade with Luma as chosen.</summary>
    public bool InstallsReShade => _reShade.SelectedItem is string chosen && RHI.Desktop.ViewModels.OptionLists.OffOn.Value(chosen);

    /// <summary>The chosen Luma menu key (0 = Luma's default).</summary>
    public int Key => Keys[Math.Clamp(_key.SelectedIndex, 0, Keys.Count - 1)].Code;

    /// <summary>Settings' Reset: upstream's defaults (on, Luma's default key).</summary>
    public void Reset(LinuxAppSettings defaults)
    {
        _reShade.SelectedItem = RHI.Desktop.ViewModels.OptionLists.OffOn.Display(defaults.LumaInstallsReShade);
        _key.SelectedIndex = Math.Max(0, Keys.ToList().FindIndex(key => key.Code == defaults.LumaMenuKey));
    }
}
