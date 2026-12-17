using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RHI.Core.Models;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Desktop.Views;

/// <summary>
/// w5/ini-presets: the ⚙ of the ReShade, ReLimiter, Display Commander and Luma rows (#181; upstream 2.8.7 Rs/Ul/Dc cog),
/// on the shared ⚙ layout (#297, upstream 2.9.0 <c>CogDialog</c>): ReShade's Loading card, Display Commander's settings
/// (two per row), the Files card — "Deploy X.ini" from the user's template, its backup, Open X.ini / log as upstream and the
/// INI templates folder — and ReShade's presets; Luma's Unreal Engine rows, or a line saying there is nothing to set. Every
/// result shows in the ⚙'s status line.
/// </summary>
public static class ComponentIniDialog
{
    private static string T(string key) => UiLocalizationService.Text(key);

    public static Window Create(MainWindowViewModel vm, ManagedComponentKind kind, string componentName, Func<string, string?> openFolder,
        ReShadeCogHost? reshade = null)
        => Build(vm, kind, componentName, openFolder, reshade).Build(height: kind is ManagedComponentKind.ReShade or ManagedComponentKind.DisplayCommander ? 680 : 460);

    /// <summary>What the ReShade ⚙'s Setup and Shaders and addons open (the window's file picker and shader manager).</summary>
    public sealed record ReShadeCogHost(Func<string, Task<string?>>? PickDll = null, Func<Task>? OpenShaderManager = null);

    /// <summary>The ⚙'s content (tests read it without a window).</summary>
    internal static CogDialog Build(MainWindowViewModel vm, ManagedComponentKind kind, string componentName, Func<string, string?> openFolder,
        ReShadeCogHost? reshade = null)
    {
        var presenter = vm.IniPresets;
        var cog = new CogDialog(componentName, vm.SelectedGame?.Name);
        if (kind == ManagedComponentKind.ReShade)
        {
            ReShadeCog(cog, vm, openFolder, reshade ?? new ReShadeCogHost());
            return cog;
        }
        if (kind == ManagedComponentKind.LumaFramework)
        {
            // #189 / #297: Luma's settings are upstream's Unreal Engine rows; any other game says it has nothing to set.
            if (presenter.LumaApplies()) LumaSection(cog, presenter);
            else cog.AddEmpty(T("Cog.LumaNotUnreal"));
            UpdateAllCogRow.AddSection(cog, vm, kind); // #331
            return cog;
        }

        if (kind == ManagedComponentKind.DisplayCommander && presenter.DisplayCommanderSettings() is { } dc)
            DisplayCommanderSection(cog, presenter, dc); // #282, above the Files card as upstream
        if (kind == ManagedComponentKind.ReLimiter && vm.SelectedGame is { } game) // #359: upstream's Version section comes first
            cog.Pending.Add(ReLimiterVersionSection.Add(cog, vm.ReLimiterVersion,
                RHI.Core.Services.GameArchitecture.Is32Bit(game)));
        UpdateAllCogRow.AddSection(cog, vm, kind); // #331: upstream 2.9.6's Update All row
        FilesSection(cog, presenter, kind, openFolder);
        return cog;
    }

    /// <summary>
    /// #331 (upstream 2.9.6 ReShade ⚙): Setup (ReShade channel, DLL name, Load ReShade as ASI; Linux: D3DCompiler 47), Shaders
    /// and addons (the game's shader packs, Select ReShade Preset), Updates (Update All; Linux: Manage ReShade.ini) and Files —
    /// what Game Overrides' ReShade card held. The ⚙ is there before ReShade is installed, so the channel can be chosen
    /// first; the parts that need RHI's ReShade in the game (ASI, presets, Files) show once it is.
    /// </summary>
    private static void ReShadeCog(CogDialog cog, MainWindowViewModel vm, Func<string, string?> openFolder, ReShadeCogHost host)
    {
        var presenter = vm.IniPresets;
        var installed = vm.Components.FirstOrDefault(row => row.Kind == ManagedComponentKind.ReShade) is { } row && row.Availability is ComponentAvailability.Installed or ComponentAvailability.UpdateAvailable && row.ManagedByRhi;
        cog.AddSection(T("Setup"));
        cog.AddContent(new ReShadeSetupView { DataContext = vm, PickDll = host.PickDll, Name = "ReShadeSetup" });
        if (installed && presenter.ReShadeAsiMode().Offered) AsiRow(cog, presenter); // #283
        if (installed && presenter.VulkanLoaderChoice() is not null) VulkanLoaderRow(cog, presenter); // GitHub #5

        cog.AddSection(T("Shaders and addons"));
        cog.AddContent(new ReShadeShadersView { DataContext = vm, OpenManager = host.OpenShaderManager, Name = "ReShadeShaders" });
        if (installed && presenter.PresetsApply()) PresetRows(cog, presenter, openFolder); // #180: RHI's ReShade only

        cog.AddSection(T("Updates"));
        UpdateAllCogRow.Add(cog, vm, ManagedComponentKind.ReShade);
        var manageIni = new CheckBox { Content = T("Ui.ManageReShadeIni"), IsChecked = vm.ReShadeProfile.ReShadeManageIni, Name = "ReShadeManageIni" };
        manageIni.IsCheckedChanged += (_, _) => vm.ReShadeProfile.ReShadeManageIni = manageIni.IsChecked == true;
        cog.AddContent(manageIni);

        FilesSection(cog, presenter, ManagedComponentKind.ReShade, openFolder); // its buttons are greyed while a file is missing
        if (installed) ReShadeIniLibraryRows(cog, presenter, openFolder); // #349
    }

    /// <summary>
    /// #349 (upstream 2.9.6.10): Files › Select ReShade.ini puts one of the user's own ReShade.ini files (any name, in
    /// <c>inis/reshade-inis</c> in RHI's data folder) in the game, keeping the old one as ReShade.ini.rhi-backup; the folder
    /// button opens (creating) that folder. The list is read when Select is pressed, so a file just added shows.
    /// </summary>
    private static void ReShadeIniLibraryRows(CogDialog cog, IniPresetsPresenter presenter, Func<string, string?> openFolder)
    {
        var select = CogDialog.StyledButton(Language.L("Select ReShade.ini"), CogButtonKind.Secondary, "ReShadeIniSelect");
        CogLayout.Tip(select, Language.L("Replaces this game's ReShade.ini with one of your own. Put yours in the reshade-inis folder, under any name."));
        var folder = CogDialog.StyledButton(T("Ini.OpenReShadeIniFolder"), CogButtonKind.Secondary, "ReShadeIniFolder");
        CogLayout.Tip(folder, UiLocalizationService.Format("Ini.OpenReShadeIniFolderTip", presenter.ReShadeIniFolder));
        folder.Click += (_, _) =>
        {
            if ((presenter.PrepareReShadeIniFolder() ?? openFolder(presenter.ReShadeIniFolder)) is { } error) cog.SetError(error);
        };

        var from = new TextBlock { Name = "ReShadeIniFrom", TextWrapping = TextWrapping.Wrap, Classes = { "cogNote" } };
        var files = new ComboBox { Name = "ReShadeIniFiles", MinWidth = 260 };
        var use = CogDialog.StyledButton(T("Win.Apply"), CogButtonKind.Primary, "ReShadeIniUse");
        CogLayout.Tip(use, Language.L("Replaces this game's ReShade.ini. The one there now is kept as {0}.", "ReShade.ini" + UserIniService.ReShadeIniBackupSuffix));
        var cancel = CogDialog.StyledButton(T("Win.Cancel"), CogButtonKind.Secondary, "ReShadeIniCancel");
        var row = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
        row.Children.Add(files);
        row.Children.Add(use);
        row.Children.Add(cancel);
        var picker = new StackPanel { Name = "ReShadeIniPicker", Spacing = 6, IsVisible = false };
        picker.Children.Add(from);
        picker.Children.Add(row);

        select.Click += (_, _) =>
        {
            var names = presenter.ReShadeIniFiles();
            from.Text = names.Count == 0
                ? Language.L("No ReShade.ini files found. They can have any name.") + " " + Language.L("Files from: ") + presenter.ReShadeIniFolder
                : Language.L("Files from: ") + presenter.ReShadeIniFolder;
            files.ItemsSource = names;
            files.SelectedIndex = names.Count > 0 ? 0 : -1;
            files.IsVisible = use.IsVisible = names.Count > 0;
            picker.IsVisible = true;
        };
        cancel.Click += (_, _) => picker.IsVisible = false;
        use.Click += async (_, _) => await UiExceptionGuard.RunAsync(async () =>
        {
            if (files.SelectedItem is not string name) return;
            use.IsEnabled = false;
            try
            {
                var line = await presenter.SelectReShadeIniAsync(name);
                cog.SetStatus(line);
                picker.IsVisible = false;
            }
            finally { use.IsEnabled = true; }
        }, nameof(ComponentIniDialog));

        cog.AddButtons(select, folder);
        cog.AddContent(picker);
    }

    /// <summary>
    /// Upstream's "Files" card: Deploy X.ini (review finding 2: a changed relimiter.ini / DisplayCommander.ini is replaced only
    /// after an inline yes, and kept beside it as a backup that Restore puts back), Open X.ini and the log as upstream, and
    /// the INI templates folder.
    /// </summary>
    private static void FilesSection(CogDialog cog, IniPresetsPresenter presenter, ManagedComponentKind kind, Func<string, string?> openFolder)
    {
        cog.AddSection(T("Cog.Files"));
        var file = IniPresetsPresenter.IniFileName(kind);
        var deploy = CogDialog.StyledButton(UiLocalizationService.Format("Ini.DeployFile", file), CogButtonKind.Primary, "IniDeploy");
        CogLayout.Tip(deploy, T(kind == ManagedComponentKind.ReShade ? "Ini.DeployReShadeTip" : "Ini.DeployAddonTip"));
        var confirmText = new TextBlock { Name = "IniDeployChangedAsk", TextWrapping = TextWrapping.Wrap, Classes = { "cogWarning" } };
        var confirmYes = CogDialog.StyledButton(T("Ini.DeployReplaceConfirm"), CogButtonKind.Danger, "IniDeployReplace");
        var confirmNo = CogDialog.StyledButton(T("Win.Cancel"), CogButtonKind.Secondary, "IniDeployKeep");
        var confirmButtons = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
        confirmButtons.Children.Add(confirmYes);
        confirmButtons.Children.Add(confirmNo);
        var confirm = new StackPanel { Spacing = 6, IsVisible = false };
        confirm.Children.Add(confirmText);
        confirm.Children.Add(confirmButtons);

        var restore = CogDialog.StyledButton(UiLocalizationService.Format("Ini.RestoreBackup", file), CogButtonKind.Secondary, "IniRestoreBackup");
        var opens = presenter.OpenFiles(kind).Select((f, i) => cog.MakeOpenFileButton(f.Label, f.Path, $"IniOpenFile{i}")).ToArray();
        void Refresh()
        {
            var backup = presenter.AddonIniBackup(kind);
            restore.IsVisible = backup is not null;
            CogLayout.Tip(restore, backup is null ? null : UiLocalizationService.Format("Ini.RestoreBackupTip", backup));
            var now = presenter.OpenFiles(kind);
            for (var i = 0; i < opens.Length && i < now.Count; i++) opens[i].IsEnabled = now[i].Path is { } path && File.Exists(path);
        }
        Refresh();

        async Task DeployAsync(bool replaceChanged)
        {
            deploy.IsEnabled = false;
            try { cog.SetStatus(await presenter.DeployForSelectedAsync(kind, replaceChanged)); }
            finally
            {
                deploy.IsEnabled = true;
                Refresh();
            }
        }
        deploy.Click += async (_, _) => await UiExceptionGuard.RunAsync(async () =>
        {
            if (presenter.DeployNeedsConfirmation(kind))
            {
                confirmText.Text = UiLocalizationService.Format("Ini.DeployChangedAsk", file);
                confirm.IsVisible = true;
                return;
            }
            confirm.IsVisible = false;
            await DeployAsync(replaceChanged: false);
        }, nameof(ComponentIniDialog));
        confirmNo.Click += (_, _) => confirm.IsVisible = false;
        confirmYes.Click += async (_, _) => await UiExceptionGuard.RunAsync(async () =>
        {
            confirm.IsVisible = false;
            await DeployAsync(replaceChanged: true);
        }, nameof(ComponentIniDialog));
        restore.Click += async (_, _) => await UiExceptionGuard.RunAsync(async () =>
        {
            restore.IsEnabled = false;
            try { cog.SetStatus(await presenter.RestoreAddonIniAsync(kind)); }
            finally
            {
                restore.IsEnabled = true;
                Refresh();
            }
        }, nameof(ComponentIniDialog));

        var templates = CogDialog.StyledButton(T("Names.OpenOptiScalerTemplates"), CogButtonKind.Secondary, "IniOpenTemplates");
        CogLayout.Tip(templates, UiLocalizationService.Format("Ini.TemplatesFolderTip", presenter.TemplatesFolder));
        templates.Click += (_, _) =>
        {
            if ((presenter.PrepareTemplatesFolder() ?? openFolder(presenter.TemplatesFolder)) is { } error) cog.SetError(error);
        };

        cog.AddButtons([deploy, restore, .. opens, templates]);
        cog.AddContent(confirm);
    }

    /// <summary>
    /// #282 (upstream 2.8.9 <c>DcCogButton_Click</c>): Display Commander's main settings, with its own names — FPS Limit
    /// (No limit, the VRR presets or a custom value), then two per row as upstream: FPS Limiter Mode, Inject Reflex, Window
    /// Mode, the four Reflex options and Win+Up grace time — written to the game's DisplayCommander.ini at once; a refused
    /// change goes back to what the file holds. "Open DisplayCommander.ini" is in the Files card.
    /// </summary>
    private static void DisplayCommanderSection(CogDialog cog, IniPresetsPresenter presenter, DisplayCommanderSettings settings)
    {
        cog.AddIntro(T("Dc.Intro"));
        var current = settings;
        async Task<bool> WriteAsync(string key, string value, string label, string shown)
        {
            var (success, line) = await presenter.SetDisplayCommanderAsync(key, value, label, shown);
            cog.SetResult(success, line);
            current = presenter.DisplayCommanderSettings() ?? current;
            return success;
        }
        CogCell Pick(string name, string label, IReadOnlyList<string> items, int index, string tipKey, Func<int, (string Key, string Value)> write)
            => cog.CompactCombo(label, T(tipKey), items, index, async i =>
            {
                var (key, value) = write(i);
                return await WriteAsync(key, value, label, items[i]);
            }, name: name);
        CogCell OnOff(string name, string key, string label, string tipKey, bool on)
            => Pick(name, label, OptionLists.OffOn.Items, on ? 1 : 0, tipKey, i => (key, i == 1 ? "1" : "0"));
        static string Invariant(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

        // ── Frame Rate ──
        cog.AddSection(T("Dc.FrameRate"));
        FpsLimitRow();
        var limiterModes = new[] { T("Dc.LimiterDc"), "NVIDIA Reflex" };
        var windowModes = new[] { "Dc.WindowNoChanges", "Dc.WindowBorderlessFullscreen", "Dc.WindowBorderlessWindowed", "Dc.WindowNoExclusive" }
            .Select(T).ToArray();
        cog.AddCompactGrid(
            Pick("DcFpsLimiterMode", "FPS Limiter Mode", limiterModes, current.FpsLimiterMode, "Dc.FpsLimiterModeTip",
                i => (DisplayCommanderSettingsService.FpsLimiterModeKey, Invariant(i))),
            OnOff("DcInjectReflex", DisplayCommanderSettingsService.InjectReflexKey, "Inject Reflex", "Dc.InjectReflexTip", current.InjectReflex),
            Pick("DcWindowMode", "Window Mode", windowModes, current.WindowMode, "Dc.WindowModeTip",
                i => (DisplayCommanderSettingsService.WindowModeKey, Invariant(i))),
            null);

        // ── Reflex (a product name) ──
        cog.AddSection("Reflex");
        cog.AddCompactGrid(
            OnOff("DcReflexAuto", DisplayCommanderSettingsService.ReflexAutoConfigureKey, "Auto Configure Reflex", "Dc.ReflexAutoTip", current.ReflexAutoConfigure),
            OnOff("DcReflexSleep", DisplayCommanderSettingsService.ReflexEnableSleepKey, "Enable Reflex Sleep Mode", "Dc.ReflexSleepTip", current.ReflexEnableSleep),
            OnOff("DcReflexUseMarkers", DisplayCommanderSettingsService.ReflexUseMarkersKey, "Use Reflex Markers", "Dc.ReflexUseMarkersTip", current.ReflexUseMarkers),
            OnOff("DcReflexGenerateMarkers", DisplayCommanderSettingsService.ReflexGenerateMarkersKey, "Generate Reflex Markers", "Dc.ReflexGenerateMarkersTip", current.ReflexGenerateMarkers));

        // ── Other ──
        cog.AddSection(T("Dc.Other"));
        var graces = DisplayCommanderSettingsService.WinUpGraceChoices;
        string GraceLabel(int seconds) => seconds switch
        {
            0 => T("Ini.Off"),
            1 => T("Dc.GraceOneSecond"),
            61 => T("Dc.GraceAlways"),
            _ => UiLocalizationService.Format("Dc.GraceSeconds", seconds)
        };
        var graceItems = graces.Select(GraceLabel).ToList();
        if (!graces.Contains(current.WinUpGraceSeconds)) graceItems.Add(UiLocalizationService.Format("Dc.GraceSeconds", current.WinUpGraceSeconds)); // a value set by hand stays shown
        var graceIndex = graces.Contains(current.WinUpGraceSeconds) ? graces.ToList().IndexOf(current.WinUpGraceSeconds) : graceItems.Count - 1;
        var handSet = current.WinUpGraceSeconds;
        cog.AddCompactGrid(
            Pick("DcWinUpGrace", "Win+Up grace time", graceItems, graceIndex, "Dc.WinUpGraceTip",
                i => (DisplayCommanderSettingsService.WinUpGraceSecondsKey, Invariant(i < graces.Count ? graces[i] : handSet))),
            null);
        cog.AddNote(T("Dc.Note"));

        // FPS Limit: No limit, the VRR presets, the file's own value when it is none of them, Custom… (a box and Set, as upstream).
        void FpsLimitRow()
        {
            var presets = ReLimiterIniEditor.TargetFpsPresets;
            string Fmt(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            List<string> Items(double fps)
            {
                var items = new List<string> { T("Dc.NoLimit") };
                items.AddRange(presets.Select(p => $"{p.Fps} ({p.Hz}Hz VRR)"));
                if (fps > 0 && !presets.Any(p => p.Fps == fps)) items.Add(UiLocalizationService.Format("Dc.CustomValue", Fmt(fps)));
                items.Add(T("Dc.Custom"));
                return items;
            }
            int Index(List<string> items, double fps)
            {
                if (fps <= 0) return 0;
                var preset = presets.ToList().FindIndex(p => p.Fps == fps);
                return preset >= 0 ? preset + 1 : items.Count - 2;
            }
            const string label = "FPS Limit";
            var startItems = Items(current.FpsLimit);
            var combo = CogDialog.MakeCombo(startItems, Index(startItems, current.FpsLimit), name: "DcFpsLimit");
            var box = new NumericUpDown
            {
                Name = "DcCustomFps", Minimum = (decimal)DisplayCommanderSettingsService.MinCustomFps, Maximum = (decimal)DisplayCommanderSettingsService.MaxCustomFps,
                Increment = 1, FormatString = "0.###", Value = 120, MinWidth = 140
            };
            var set = CogDialog.StyledButton(T("Ini.PeakGameSetButton"), CogButtonKind.Secondary, "DcCustomFpsSet");
            var reverting = false;
            cog.AddRow(label, combo, T("Dc.FpsLimitTip"));
            var custom = cog.AddRow(T("Dc.Custom"), CogDialog.Inline(box, set), T("Dc.CustomFpsTip"));
            custom.IsVisible = false;
            void Refresh()
            {
                reverting = true;
                var items = Items(current.FpsLimit);
                combo.ItemsSource = items;
                combo.SelectedIndex = Index(items, current.FpsLimit);
                custom.IsVisible = false;
                reverting = false;
            }
            async Task SetAsync(double fps)
            {
                var shown = fps == 0 ? T("Dc.NoLimit") : $"{Fmt(fps)} FPS";
                await WriteAsync(DisplayCommanderSettingsService.FpsLimitKey, Fmt(fps), label, shown);
                Refresh();
            }
            combo.SelectionChanged += async (_, _) => await UiExceptionGuard.RunAsync(async () =>
            {
                if (reverting || combo.SelectedIndex < 0) return;
                var items = (List<string>)combo.ItemsSource!;
                if (combo.SelectedIndex == items.Count - 1) { custom.IsVisible = true; return; } // Custom…
                custom.IsVisible = false;
                if (combo.SelectedIndex == 0) await SetAsync(0);
                else if (combo.SelectedIndex - 1 < presets.Count) await SetAsync(presets[combo.SelectedIndex - 1].Fps);
                // the "(Custom)" row is already the file's value
            }, nameof(ComponentIniDialog));
            set.Click += async (_, _) => await UiExceptionGuard.RunAsync(async () =>
            {
                if (box.Value is not { } value) { cog.SetError(T("Dc.FpsRange")); return; }
                await SetAsync(Math.Round((double)value, 3));
            }, nameof(ComponentIniDialog));
        }
    }

    /// <summary>
    /// #283 (upstream 2.8.9): the "Loading" card of ReShade's ⚙ with "Load ReShade as ASI" (Off / On). A change is applied
    /// at once (ReShade renamed in place); a refused one goes back to what the game has. Hidden for the Vulkan layer.
    /// </summary>
    private static void AsiRow(CogDialog cog, IniPresetsPresenter presenter)
    {
        cog.AddCombo(T("Ini.ReShadeAsi"), T("Ini.ReShadeAsiTip"), OptionLists.OffOn.Items, presenter.ReShadeAsiMode().On ? 1 : 0, async i =>
        {
            var on = i == 1;
            cog.SetStatus(await presenter.SetReShadeAsiModeAsync(on));
            return presenter.ReShadeAsiMode().On == on;
        }, name: "ReShadeAsi");
    }

    /// <summary>
    /// GitHub #5 (owner's decision): on a game that ships its own LunarG Vulkan loader, ReShade's layer uses it; this row
    /// switches to RHI's newer loader (the game's kept as vulkan-1.dll.original) and back. Applied at once; a refused change
    /// goes back to what the game has. Shown only for RHI's Vulkan layer on such a game. Fix round 2 S5: a vulkan-1.dll changed
    /// outside RHI shows as that (a third entry, with a tip saying what to do), never as the game's own.
    /// </summary>
    private static void VulkanLoaderRow(CogDialog cog, IniPresetsPresenter presenter)
    {
        var choice = presenter.VulkanLoaderChoice();
        var changed = choice?.ChangedOutsideRhi == true;
        IReadOnlyList<string> items = changed ? [.. OptionLists.VulkanLoader.Items, T("Ini.VulkanLoaderChanged")] : OptionLists.VulkanLoader.Items;
        cog.AddCombo(T("Ini.VulkanLoader"), T(changed ? "Ini.VulkanLoaderChangedTip" : "Ini.VulkanLoaderTip"), items,
            changed ? 2 : choice?.UsesRhiLoader == true ? 1 : 0, async i =>
        {
            if (i > 1) return false;
            var rhi = i == 1;
            cog.SetStatus(await presenter.SetVulkanLoaderAsync(rhi));
            return presenter.VulkanLoaderChoice() is { ChangedOutsideRhi: false } now && now.UsesRhiLoader == rhi;
        }, name: "ReShadeVulkanLoader");
    }

    /// <summary>
    /// #180: install a preset from the presets folder (and, when ticked, the shader packs it needs), open the folder, and
    /// the presets RHI installed in this game with Remove. With no preset in the folder the picker and its buttons are
    /// hidden and one line says where presets go.
    /// </summary>
    private static void PresetRows(CogDialog cog, IniPresetsPresenter presenter, Func<string, string?> openFolder)
    {
        cog.AddContent(SettingsLayout.SubHeading(T("Ini.PresetSection")));
        var empty = cog.AddNote(T("Ini.PresetNone"));
        var picker = new ComboBox { Name = "PresetPicker" };
        var pickerRow = cog.AddRow(T("Ini.PresetInstall"), picker);
        var withPacks = new CheckBox { Name = "PresetWithPacks", Content = T("Ini.PresetWithPacks"), IsChecked = true };
        CogLayout.Tip(withPacks, T("Ini.PresetWithPacksTip"));
        cog.AddContent(withPacks);
        var install = CogDialog.StyledButton(T("Ini.PresetInstall"), CogButtonKind.Primary, "PresetInstall");
        var openPresets = CogDialog.StyledButton(T("Ini.PresetOpenFolder"), CogButtonKind.Secondary, "PresetOpenFolder");
        CogLayout.Tip(openPresets, UiLocalizationService.Format("Ini.TemplatesFolderTip", presenter.PresetsFolder));
        cog.AddButtons(install, openPresets);
        var installed = cog.AddContent(new StackPanel { Spacing = 6 });

        void Refresh()
        {
            var available = presenter.AvailablePresets();
            picker.ItemsSource = available.Select(path => Path.GetFileName(path)).ToList();
            if (available.Count > 0 && picker.SelectedIndex < 0) picker.SelectedIndex = 0;
            pickerRow.IsVisible = withPacks.IsVisible = install.IsVisible = available.Count > 0;
            empty.IsVisible = available.Count == 0;

            installed.Children.Clear();
            installed.Children.Add(CogLayout.Text(T("Ini.PresetInstalledHeading"), "cogIntro"));
            foreach (var preset in presenter.InstalledPresets())
            {
                var fileName = preset.FileName;
                var remove = cog.MakeButton(T("Ui.ActionRemove"), CogButtonKind.Danger, async () =>
                {
                    cog.SetStatus(await presenter.RemovePresetAsync(fileName));
                    Refresh();
                }, T("Ini.PresetRemoveTip"));
                var name = new TextBlock { Text = fileName, Classes = { "cogLabel" }, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                CogLayout.Tip(name, fileName);
                installed.Children.Add(CogDialog.Inline(name, remove));
            }
            installed.IsVisible = installed.Children.Count > 1;
        }

        install.Click += async (_, _) => await UiExceptionGuard.RunAsync(async () =>
        {
            if (picker.SelectedIndex < 0) return;
            var path = presenter.AvailablePresets()[picker.SelectedIndex];
            install.IsEnabled = false;
            try { cog.SetStatus(await presenter.InstallPresetAsync(path, withPacks.IsChecked == true)); }
            finally
            {
                install.IsEnabled = true;
                Refresh();
            }
        }, nameof(ComponentIniDialog));
        openPresets.Click += (_, _) =>
        {
            if ((presenter.PreparePresetsFolder() ?? openFolder(presenter.PresetsFolder)) is { } error) cog.SetError(error);
            Refresh();
        };
        Refresh();
    }

    /// <summary>
    /// #189 (upstream <c>LumaCogButton_Click</c>, "Unreal Engine" card): HDR on first boot (Default / Off / On) and TAA
    /// (Off / On); each change is written at once and a refused one goes back to what the files hold. TAA is hidden when no
    /// Engine.ini location can be found for the game.
    /// </summary>
    private static void LumaSection(CogDialog cog, IniPresetsPresenter presenter)
    {
        var snapshot = presenter.LumaSettings();
        cog.AddSection("Unreal Engine"); // a product name, as upstream's section
        var hdrItems = OptionLists.LumaHdrMode.Items;
        cog.AddCombo(T("Ini.LumaHdr"), T("Ini.LumaHdrTip"), hdrItems, IndexOf(hdrItems, OptionLists.LumaHdrMode.Display(snapshot?.Hdr ?? LumaHdrMode.Default)), async i =>
        {
            var chosen = OptionLists.LumaHdrMode.Value(hdrItems[i]);
            cog.SetStatus(await presenter.SetLumaHdrAsync(chosen));
            return (presenter.LumaSettings()?.Hdr ?? LumaHdrMode.Default) == chosen;
        }, name: "LumaHdr");
        if (snapshot?.EngineIniPath is null) return;
        cog.AddCombo("TAA", T("Ini.LumaTaaTip"), OptionLists.OffOn.Items, snapshot.TaaOn ? 1 : 0, async i =>
        {
            var on = i == 1;
            cog.SetStatus(await presenter.SetLumaTaaAsync(on));
            return presenter.LumaSettings()?.TaaOn == on;
        }, name: "LumaTaa");
    }

    private static int IndexOf(IReadOnlyList<string> items, string value)
    {
        for (var i = 0; i < items.Count; i++)
            if (items[i] == value) return i;
        return 0;
    }
}
