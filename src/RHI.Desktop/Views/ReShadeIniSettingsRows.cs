using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RHI.Core.Models;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.Views;

/// <summary>
/// w5/ini-presets (#181): the Settings → ReShade rows for the effect list style (upstream "Effect list: Tabs/Tree"),
/// "Apply to all games" (screenshot folder, hotkeys, effect list style into every game's ReShade.ini, upstream
/// <c>ApplyScreenshotPath_Click</c>), the INI templates folder and the mass INI deploy (upstream <c>MassDeployHandler</c>),
/// which asks once, inline, before writing to every game. The Settings dialog reads <see cref="UseTabs"/>.
/// </summary>
internal sealed class ReShadeIniSettingsRows
{
    private readonly ComboBox _effectList;
    private readonly ComboBox _builtInAddons;
    private readonly ComboBox _menuPosition;
    private readonly ComboBox _startupBanner;

    /// <param name="readReShadeControls">Copies the dialog's screenshot folder, per-game folder and hotkey controls into the
    /// settings given (the rest of the dialog is saved by Save, as before).</param>
    public ReShadeIniSettingsRows(LinuxAppSettings settings, IniPresetsPresenter presenter, Action<LinuxAppSettings> readReShadeControls,
        Func<string, string?> openFolder, Action<string> showStatus)
    {
        // The saved settings with this tab's ReShade values as shown; "Apply to all games" saves them first (upstream).
        LinuxAppSettings Current()
        {
            var current = presenter.SavedSettings();
            readReShadeControls(current);
            WriteLook(current);
            return current;
        }

        _effectList = new ComboBox
        {
            Name = "ReShadeEffectListStyle",
            ItemsSource = OptionLists.ReShadeEffectListStyle.Items,
            SelectedItem = OptionLists.ReShadeEffectListStyle.Display(settings.ReShadeVariableListUseTabs),
            MinWidth = 190
        };
        // #349 (upstream 2.9.5 / 2.9.6.3 / 2.9.6.10): under Effect list style, in upstream's order.
        _builtInAddons = Combo("ReShadeBuiltInAddons", OptionLists.ReShadeBuiltInAddons.Items, OptionLists.ReShadeBuiltInAddons.Display(settings.ReShadeBuiltInAddonsEnabled));
        _menuPosition = Combo("ReShadeMenuPosition", OptionLists.ReShadeMenuPositions.Items,
            OptionLists.ReShadeMenuPositions.Display(ReShadeIniLook.ParsePosition(settings.ReShadeMenuPosition)));
        _startupBanner = Combo("ReShadeStartupBanner", OptionLists.ReShadeStartupBanner.Items, OptionLists.ReShadeStartupBanner.Display(settings.ReShadeStartupBannerHidden));

        var applyAll = Button("ReShadeApplyAll", UiLocalizationService.Text("Ini.ApplyToAllGames"), UiLocalizationService.Text("Ini.ApplyToAllGamesTip"));
        async Task ApplyAll()
        {
            applyAll.IsEnabled = false;
            try
            {
                var current = Current();
                presenter.Save(current);
                showStatus(await presenter.ApplyReShadeSettingsToAllAsync(current));
            }
            finally { applyAll.IsEnabled = true; }
        }
        // Review finding 5: asks inline with the count before writing into every game.
        var applyAllConfirm = new InlineConfirmation("ReShadeApplyAll", nameof(ReShadeIniSettingsRows));
        applyAll.Click += async (_, _) => await UiExceptionGuard.RunAsync(async () =>
        {
            if (presenter.ApplyToAllQuestion(IniApplyAll.ReShadeSettings, Current()) is { } question) applyAllConfirm.Ask(question, ApplyAll);
            else await ApplyAll();
        }, nameof(ReShadeIniSettingsRows));

        var open = Button("IniTemplatesFolder", UiLocalizationService.Text("Names.OpenOptiScalerTemplates"),
            UiLocalizationService.Format("Ini.TemplatesFolderTip", presenter.TemplatesFolder));
        open.Click += (_, _) =>
        {
            if ((presenter.PrepareTemplatesFolder() ?? openFolder(presenter.TemplatesFolder)) is { } error) showStatus(error);
        };

        // Mass deploy: one button per file; the first click shows how many games it writes and asks inline.
        var confirmText = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var confirmYes = Button("IniDeployAllConfirm", UiLocalizationService.Text("Ini.DeployAllConfirm"), null);
        var confirmNo = Button("IniDeployAllCancel", UiLocalizationService.Text("Win.Cancel"), null);
        var confirmButtons = new WrapPanel { Orientation = Orientation.Horizontal };
        confirmButtons.Children.Add(confirmYes);
        confirmButtons.Children.Add(confirmNo);
        var confirm = new StackPanel { Spacing = 6, IsVisible = false };
        confirm.Children.Add(confirmText);
        confirm.Children.Add(confirmButtons);
        var deployHost = new StackPanel();
        // The one confirmation shows under the row that asked.
        void ShowConfirm(Panel host)
        {
            if (confirm.Parent is Panel previous && !ReferenceEquals(previous, host)) previous.Children.Remove(confirm);
            if (!host.Children.Contains(confirm)) host.Children.Add(confirm);
            confirm.IsVisible = true;
        }
        ManagedComponentKind? pending = null;
        string? pendingPreset = null; // #180: a preset for every game is asked the same way
        confirmNo.Click += (_, _) => { pending = null; pendingPreset = null; confirm.IsVisible = false; };
        var withPacks = new CheckBox { Name = "PresetAllWithPacks", Content = UiLocalizationService.Text("Ini.PresetWithPacks"), IsChecked = true };
        confirmYes.Click += async (_, _) => await UiExceptionGuard.RunAsync(async () =>
        {
            confirm.IsVisible = false;
            if (pendingPreset is { } preset)
            {
                pendingPreset = null;
                showStatus(await presenter.InstallPresetToAllAsync(preset, withPacks.IsChecked == true));
                return;
            }
            if (pending is not { } kind) return;
            pending = null;
            // The question named the files that changed since RHI wrote them: confirmed, each is kept as a backup (review 2).
            showStatus(await presenter.DeployToAllAsync(kind, Current(), replaceChanged: true));
        }, nameof(ReShadeIniSettingsRows));

        var deployButtons = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var kind in new[] { ManagedComponentKind.ReShade, ManagedComponentKind.ReLimiter, ManagedComponentKind.DisplayCommander })
        {
            var file = IniPresetsPresenter.IniFileName(kind);
            var button = Button("IniDeployAll" + kind, file, UiLocalizationService.Text(kind == ManagedComponentKind.ReShade ? "Ini.DeployReShadeTip" : "Ini.DeployAddonTip"));
            // The question reads and hashes every managed game's add-on INI: off the UI thread, an IO error on the status bar.
            button.Click += async (_, _) => await UiExceptionGuard.RunAsync(async () =>
            {
                button.IsEnabled = false;
                IniPresetsPresenter.DeployQuestion question;
                try { question = await presenter.DeployQuestionAsync(kind); }
                finally { button.IsEnabled = true; }
                if (question.Error is { } error)
                {
                    confirm.IsVisible = false;
                    showStatus(error);
                    return;
                }
                if (question.Count == 0)
                {
                    confirm.IsVisible = false;
                    showStatus(UiLocalizationService.Format("Ini.BatchNone", file));
                    return;
                }
                pending = kind;
                pendingPreset = null;
                confirmText.Text = UiLocalizationService.Format(kind == ManagedComponentKind.ReShade ? "Ini.DeployAllReShadeAsk" : "Ini.DeployAllAddonAsk", file, question.Count)
                                   + (question.Changed > 0 ? " " + UiLocalizationService.Format("Ini.DeployAllChangedNote", question.Changed, file) : "");
                ShowConfirm(deployHost);
            }, nameof(ReShadeIniSettingsRows));
            deployButtons.Children.Add(button);
        }

        // #296 (upstream 2.8.9): Effect list style and "Write these to all games" sit in ReShade & RenoDX › Keys, screenshots
        // and brightness; the INI templates and the deploy buttons in Tools & Maintenance › Tools › Deploy to many games.
        var keys = new StackPanel { Spacing = 8 };
        keys.Children.Add(SettingsLayout.Row(UiLocalizationService.Text("Ini.EffectListStyle"), _effectList, tip: UiLocalizationService.Text("Set.EffectListStyleTip")));
        keys.Children.Add(SettingsLayout.Row(UiLocalizationService.Text("Ini.BuiltInAddons"), _builtInAddons, tip: UiLocalizationService.Text("Ini.BuiltInAddonsTip")));
        keys.Children.Add(SettingsLayout.Row(UiLocalizationService.Text("Ini.MenuPosition"), _menuPosition, tip: UiLocalizationService.Text("Ini.MenuPositionTip")));
        keys.Children.Add(SettingsLayout.Row(UiLocalizationService.Text("Ini.StartupBanner"), _startupBanner, tip: UiLocalizationService.Text("Ini.StartupBannerTip")));
        applyAll.Classes.Add("settingsPrimary");
        keys.Children.Add(SettingsLayout.Block(applyAll));
        keys.Children.Add(applyAllConfirm.Control);
        keys.Children.Add(SettingsLayout.Help(UiLocalizationService.Text("Ini.ApplyToAllGamesNote")));
        KeysControl = keys;

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(SettingsLayout.Help(UiLocalizationService.Text("Ini.TemplatesNote")));
        panel.Children.Add(SettingsLayout.Help(UiLocalizationService.Text("Ini.DeployAllHeading")));
        panel.Children.Add(SettingsLayout.Block(deployButtons));
        panel.Children.Add(deployHost);
        panel.Children.Add(SettingsLayout.Block(open));

        // #180: one preset into every game whose ReShade RHI manages (upstream MassPresetInstall); hidden without presets.
        var presets = presenter.AvailablePresets();
        var presetPicker = new ComboBox { Name = "PresetAllPicker", ItemsSource = presets.Select(path => Path.GetFileName(path)).ToList(), MinWidth = 220, Margin = new Thickness(0, 0, 8, 6) };
        if (presets.Count > 0) presetPicker.SelectedIndex = 0;
        var presetPanel = new StackPanel { Spacing = 6 };
        var presetAll = Button("PresetAllInstall", UiLocalizationService.Text("Ini.PresetInstallAll"), UiLocalizationService.Text("Ini.PresetInstallAllTip"));
        presetAll.Click += (_, _) =>
        {
            if (presetPicker.SelectedIndex < 0) return;
            var count = presenter.PresetTargets().Count;
            if (count == 0)
            {
                confirm.IsVisible = false;
                showStatus(UiLocalizationService.Format("Ini.BatchNone", presetPicker.SelectedItem?.ToString() ?? ""));
                return;
            }
            pending = null;
            pendingPreset = presets[presetPicker.SelectedIndex];
            confirmText.Text = UiLocalizationService.Format("Ini.PresetAllAsk", Path.GetFileName(pendingPreset), count);
            ShowConfirm(presetPanel);
        };
        var presetRow = new WrapPanel { Orientation = Orientation.Horizontal };
        presetRow.Children.Add(presetPicker);
        presetRow.Children.Add(presetAll);
        presetPanel.Children.Add(SettingsLayout.SubHeading(UiLocalizationService.Text("Ini.PresetSection")));
        presetPanel.Children.Add(presetRow);
        presetPanel.Children.Add(withPacks);
        if (presets.Count > 0) panel.Children.Add(presetPanel); // no presets: nothing to pick, the rows are left out
        Control = panel;
    }

    /// <summary>Tools &amp; Maintenance › Tools › Deploy to many games: INI templates, one button per INI, a preset for every game.</summary>
    public Control Control { get; }

    /// <summary>ReShade &amp; RenoDX › Keys, screenshots and brightness: Effect list style and Write these to all games.</summary>
    public Control KeysControl { get; }

    public bool UseTabs => OptionLists.ReShadeEffectListStyle.Value(_effectList.SelectedItem?.ToString());

    /// <summary>Copies this card's ReShade looks (effect list, #349 built-in add-ons, menu position, startup banner) into <paramref name="settings"/>.</summary>
    public void WriteLook(LinuxAppSettings settings)
    {
        settings.ReShadeVariableListUseTabs = UseTabs;
        settings.ReShadeBuiltInAddonsEnabled = OptionLists.ReShadeBuiltInAddons.Value(_builtInAddons.SelectedItem?.ToString());
        settings.ReShadeMenuPosition = OptionLists.ReShadeMenuPositions.Value(_menuPosition.SelectedItem?.ToString()).ToString();
        settings.ReShadeStartupBannerHidden = OptionLists.ReShadeStartupBanner.Value(_startupBanner.SelectedItem?.ToString());
    }

    public void Reset(LinuxAppSettings defaults)
    {
        _effectList.SelectedItem = OptionLists.ReShadeEffectListStyle.Display(defaults.ReShadeVariableListUseTabs);
        _builtInAddons.SelectedItem = OptionLists.ReShadeBuiltInAddons.Display(defaults.ReShadeBuiltInAddonsEnabled);
        _menuPosition.SelectedItem = OptionLists.ReShadeMenuPositions.Display(ReShadeIniLook.ParsePosition(defaults.ReShadeMenuPosition));
        _startupBanner.SelectedItem = OptionLists.ReShadeStartupBanner.Display(defaults.ReShadeStartupBannerHidden);
    }

    private static ComboBox Combo(string name, IReadOnlyList<string> items, string selected)
        => new() { Name = name, ItemsSource = items, SelectedItem = selected, MinWidth = 190 };

    private static Button Button(string name, string text, string? tip)
    {
        var button = new Button { Name = name, Content = text, Padding = new Thickness(12, 6), Margin = new Thickness(0, 0, 8, 6), HorizontalAlignment = HorizontalAlignment.Left };
        if (tip is not null)
        {
            ToolTip.SetTip(button, tip);
            ToolTip.SetShowDelay(button, 2000);
        }
        return button;
    }

}
