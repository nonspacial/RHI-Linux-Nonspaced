using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using RHI.Core.Models;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Persistence;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.Views;

public sealed partial class MainWindow : Window
{
    private static string T(string key) => UiLocalizationService.Text(key);
    private static string TF(string key, params object?[] args) => UiLocalizationService.Format(key, args);

    private static FilePickerFileType WindowsDllFileType => new(T("Win.WindowsDLL"))
    {
        Patterns = ["*.dll", "*.DLL"],
    };

    private static FilePickerFileType WindowsExecutableFileType => new(T("Win.WindowsExecutable"))
    {
        Patterns = ["*.exe", "*.EXE"],
    };

    private static FilePickerFileType DeepFriedChickenArchiveFileType => new(T("Win.DeepFriedChickenPackageZIP7Z"))
    {
        Patterns = ["*.zip", "*.ZIP", "*.7z", "*.7Z"],
    };

    /// <summary>Event-handler body runner: nothing a handler throws reaches the dispatcher unreported (UI-05).</summary>
    private static async void RunUiSafe(Func<Task> work, [CallerMemberName] string context = "")
        => await UiExceptionGuard.RunAsync(work, context);

    /// <summary>Creates (if needed) and opens a folder; a failure to create it is reported like a failure to open it.</summary>
    internal static bool TryOpenFolder(string path, out string? error)
    {
        try
        {
            Directory.CreateDirectory(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = ex.Message;
            return false;
        }
        return LinuxDesktopOpener.TryOpenDirectory(path, out error);
    }

    private readonly DetailSectionLayoutStore _detailLayoutStore;
    private DetailSectionLayoutSettings _detailLayout;

    public MainWindow()
    {
        AvaloniaXamlLoader.Load(this);
        InitializeTopBar(); // w14/layouts-a (#303/#306): top bar, game list switch, sizes
        InitializeInlineCogs(); // w14/layouts-a (#304): a ⚙ opens under its component in Tabs
        InitializeSectionScales(); // w15/settings-ui-rest (#332): Ctrl + mouse wheel sizes the part under the pointer
        InitializeNavHistory(); // w15/settings-ui-rest (#333): Back / Forward, Esc out of the page's layers
        InitializeMinimiseForGame(); // w15/settings-ui-rest (#336): Minimise while a game runs
        InitializeSpotlight(); // w14/layouts-b (#305): Spotlight's strip, banner, tiles and side panel
        InitializeController(); // w14/layouts-b (#308): a game controller in Spotlight
        InitializeRhiOverlay(); // w15/overlay (#315): the RHI overlay's key, controller chord and pause
        // #329 S34: rhi-cli's settings set --restart starts RHI again the way Restart now does
        DataContextChanged += (_, _) => { if (DataContext is MainWindowViewModel model) model.ControlRestart = () => RestartRhi(""); };
        _detailLayoutStore = new DetailSectionLayoutStore();
        _detailLayout = _detailLayoutStore.Load();
        ApplyDetailSectionLayout();
        InitializeLinuxUx();
        InitializeResponsive();
        InitializeSectionSummaries();
        AttachDismissibleNotices(); // w14/extras-fg (#285)
        AttachPlatformDialogs(); // w15/platform (#321 #323 #324)
        AttachDisplayModes(); // w14/display-modes (#311)
        Opened += (_, _) => TooltipSweep.Apply(this); // w14/ui-settings (#302): upstream's tooltip sweep
        // The full title and subtitle are only offered as a tooltip when the header had to trim them.
        foreach (var name in new[] { "SelectedTitleText", "SelectedSourceText" })
            if (this.FindControl<TextBlock>(name) is { } trimmed)
                ToolTip.AddToolTipOpeningHandler(trimmed, (_, e) =>
                    e.Cancel = !trimmed.TextLayout.TextLines.Any(line => line.HasCollapsed));
    }

    private void CopyHdrLaunchOptions_Click(object? sender, RoutedEventArgs e) => RunUiSafe(async () =>
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var text = vm.Runtime.GetSelectedHdrLaunchOptions();
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            vm.StatusText = T("Win.ClipboardUnavailableSession");
            return;
        }
        await clipboard.SetTextAsync(text);
        vm.StatusText = HdrLaunchText.Copied(vm.Runtime.SelectedHdrPlan, vm.SelectedGame);
    });


    private void AddGame_Click(object? sender, RoutedEventArgs e) => RunUiSafe(async () =>
    {
        if (DataContext is not MainWindowViewModel) return;
        if (!StorageProvider.CanOpen)
        {
            await ShowSimpleMessageAsync(T("Win.AddGame"), T("Win.SessionPortalDoesNotProvideFile"));
            return;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Win.SelectGameWindowsExecutable"),
            AllowMultiple = false,
            FileTypeFilter = [WindowsExecutableFileType],
        });
        if (files.Count == 0) return;
        var executable = files[0].TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
        {
            await ShowSimpleMessageAsync(T("Win.AddGame"), T("Win.SelectedExecutableNotAvailableAsLocal"));
            return;
        }

        await ShowAddGameDialogForExecutableAsync(executable);
    });

    private void BatchDlss_Click(object? sender, RoutedEventArgs e) => RunUiSafe(async () =>
    {
        if (DataContext is not MainWindowViewModel vm || !vm.CanOpenDlssBatch) return;

        IReadOnlyList<LinuxDlssBatchCandidate> candidates;
        try
        {
            // Null: another operation is running or the user cancelled the analysis; the status line says which.
            if (await vm.Dlss.GetDlssBatchCandidatesAsync() is not { } found) return;
            candidates = found;
        }
        catch (Exception ex)
        {
            await ShowSimpleMessageAsync(T("Win.DLSSBatch"), TF("Win.CouldNotAnalyzeLibrary", UiLocalizationService.Present(ex.Message)));
            return;
        }

        var eligible = DlssBatchDialogViewModel.Eligible(candidates);
        if (eligible.Count == 0)
        {
            await ShowSimpleMessageAsync(T("Win.DLSSBatch"), T("Win.NoEligibleGameLocalDLSSStreamline"));
            return;
        }

        // The layout is the view model's data template (Views/Dialogs/DlssBatchDialogView.axaml; epic #89).
        var model = DlssBatchDialogViewModel.For(vm.Dlss, vm.Operations, eligible);
        var dialog = new Window
        {
            Title = model.WindowTitle,
            // Preferred size, capped to the main window; the minimum fits the 640x480 window floor (the body stacks
            // below 700 px and scrolls, the footer stays pinned).
            Width = 820,
            Height = 650,
            MinWidth = 460,
            MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = model
        };
        model.CloseRequested += dialog.Close;
        dialog.Closing += (_, args) => args.Cancel |= model.IsRunning; // the window's own close button waits for the batch too
        await ShowFittedDialogAsync(dialog);
    });

    private async Task ShowSimpleMessageAsync(string title, string message)
    {
        var close = new Button { Content = "OK", HorizontalAlignment = HorizontalAlignment.Right, Padding = new Avalonia.Thickness(14, 7) };
        var panel = new StackPanel { Spacing = 14, Margin = new Avalonia.Thickness(18) };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 });
        panel.Children.Add(close);
        var dialog = new Window
        {
            Title = title,
            Width = 560,
            Height = 220,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = panel
        };
        close.Click += (_, _) => dialog.Close();
        await ShowFittedDialogAsync(dialog);
    }

    private void Settings_Click(object? sender, RoutedEventArgs e) => OpenSettingsAt(null);

    /// <summary>Opens Settings, at <paramref name="section"/> when given (w14/layouts-b: Artwork's "Add an API key").</summary>
    internal void OpenSettingsAt(string? section) => RunUiSafe(async () =>
    {
        if (DataContext is not MainWindowViewModel vm) return;
        // The layout is the view model's data template (Views/Dialogs/SettingsDialogView.axaml; epic #89); the rows and
        // tabs other lanes added are hosted by that view.
        var model = new SettingsDialogViewModel(vm,
            folder => TryOpenFolder(folder, out var error) ? null : ErrorLineText.FolderNotOpened(error),
            PickFolderAsync, CopyTextToClipboardAsync);
        if (section is not null) model.LastSection = section;
        model.Applied += () =>
        {
            ApplyViewMode();
            SyncAddonWatcherFromSettings();
            SyncTrayIcon();
        };
        model.OpenDlssBatch = () => BatchDlss_Click(null, new RoutedEventArgs()); // #296: DLSS / Streamline › Batch deploy
        model.Restart = RestartIntoSettings; // #328: Language › Restart now
        // #296: upstream's Settings is a full page; here a window the size of the main window (fitted to the screen).
        // #332: in a scale box of its own (Ctrl + mouse wheel sizes Settings, upstream's Settings part); its page scrolls itself.
        var settingsScale = new LayoutTransformControl { Child = new ContentControl { Content = model }, Name = "SettingsScaleBox", Classes = { OwnsScrollClass } };
        var dialog = new Window
        {
            Title = model.WindowTitle,
            Width = Math.Max(760, Bounds.Width),
            Height = Math.Max(680, Bounds.Height),
            MinWidth = 460,
            MinHeight = 400,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = settingsScale
        };
        AttachSettingsScale(dialog, settingsScale);
        dialog.Closing += (_, _) => model.Closing(null); // a pending change is saved; Settings reopens on this section
        SetSettingsLit(true); // w14/layouts-a (#303): the top bar's ⚙ is lit while Settings is open
        try { await ShowFittedDialogAsync(dialog); }
        finally { SetSettingsLit(false); }
    });

    /// <summary>#328 (upstream RestartRhi): RHI starts again once this one has closed, on Settings › General; false when it
    /// can't be started again (Settings then says so).</summary>
    private bool RestartIntoSettings() => RestartRhi(SettingsSections.General);

    /// <summary>#329 S34: rhi-cli's settings set --restart (no section: the new RHI opens as it normally does).</summary>
    internal bool RestartRhi(string section)
    {
        if (!AppRestart.TryStart(section)) return false;
        _forceClose = true; // past "Hide to tray when closing"
        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
        else Close();
        return true;
    }

    private async Task<string?> PickFolderAsync(string title)
    {
        var result = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false
        });
        return result.Count == 0 ? null : result[0].TryGetLocalPath();
    }

    private void ShadersAddons_Click(object? sender, RoutedEventArgs e) => RunUiSafe(async () =>
    {
        if (DataContext is not MainWindowViewModel vm || vm.SelectedGame is null)
            return;
        if (!vm.HasConfirmedPatchTarget)
        {
            vm.StatusText = T("Win.SetTargetExecutableEditGameBefore");
            return;
        }

        vm.StatusText = T("Win.LoadingShadersAddOnsCatalog");
        ShaderAddonManagerUiSnapshot? snapshot;
        try
        {
            snapshot = await vm.ReShadeProfile.GetShaderAddonManagerSnapshotAsync();
        }
        catch (Exception ex)
        {
            vm.StatusText = TF("Win.CouldNotLoadShadersAddOns", UiLocalizationService.Present(ex.Message));
            return;
        }

        if (snapshot is null) return;

        // The layout is the view model's data template (Views/Dialogs/ShaderAddonsDialogView.axaml; epic #89).
        var model = ShaderAddonsDialogViewModel.For(vm, snapshot,
            folder => (TryOpenFolder(folder, out var error), error),
            pack => ShowShaderPackFilesDialogAsync(vm, pack));
        var dialog = new Window
        {
            Title = model.WindowTitle,
            Width = 820,
            Height = 720,
            MinWidth = 620,
            MinHeight = 480,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = model
        };

        await ShowFittedDialogAsync(dialog);
    });

    private async Task ShowShaderPackFilesDialogAsync(MainWindowViewModel vm, ReShadeShaderPackInfo pack)
    {
        var files = await vm.ReShadeProfile.GetShaderPackFilesAsync(pack.Id);
        // The layout is the view model's data template (Views/Dialogs/ShaderPackFilesDialogView.axaml; epic #89).
        var model = new ShaderPackFilesDialogViewModel(pack, files, vm.ReShadeProfile.SetShaderPackExcludedFiles);
        var dialog = new Window
        {
            Title = model.WindowTitle,
            Width = 720,
            Height = 680,
            MinWidth = 560,
            MinHeight = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = model
        };
        model.CloseRequested += dialog.Close;
        await ShowFittedDialogAsync(dialog);
    }

    private void BrowseDlss5FeederConsumer_Click(object? sender, RoutedEventArgs e) => RunUiSafe(async () =>
    {
        var path = await PickDeepFriedChickenArchiveAsync(T("Win.PickDeepFriedChickenPackage"));
        if (!string.IsNullOrWhiteSpace(path) && DataContext is MainWindowViewModel vm)
            vm.Dlss5FeederConsumerPackagePath = path;
    });

    private void ClearDlss5FeederConsumer_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            vm.Dlss5FeederConsumerPackagePath = string.Empty;
    }

    private void Dlssg2030Settings_Click(object? sender, RoutedEventArgs e) => RunUiSafe(async () =>
    {
        if (sender is not Button { DataContext: ComponentRowViewModel row } || !row.HasDlssg2030Settings) return;
        if (DataContext is not MainWindowViewModel vm || vm.SelectedGame is null) return;
        await ShowComponentDialogAsync(new ProxyComponentDialogViewModel(vm, ProxyComponentDialogKind.Dlssg2030));
    });

    private void StandaloneDlssEnablerSettings_Click(object? sender, RoutedEventArgs e) => RunUiSafe(async () =>
    {
        if (sender is not Button { DataContext: ComponentRowViewModel row } || !row.HasStandaloneDlssEnablerSettings) return;
        if (DataContext is not MainWindowViewModel vm || vm.SelectedGame is null) return;
        await ShowComponentDialogAsync(new ProxyComponentDialogViewModel(vm, ProxyComponentDialogKind.DlssEnabler));
    });

    // w3/journal hook (#159): RE Framework ⚙ dialog (Views/ReFrameworkSettingsDialog.cs).
    private void ReFrameworkSettings_Click(object? sender, RoutedEventArgs e) => RunUiSafe(() => DataContext is MainWindowViewModel { SelectedGame: { } game } vm
        ? ShowFittedDialogAsync(ReFrameworkSettingsDialog.Create(vm.ReFrameworkStorage, game.Name, vm)) : Task.CompletedTask);

    // w5/ini-presets hook (#181): the ReShade / ReLimiter / Display Commander INI ⚙ (Views/ComponentIniDialog.cs).
    private void IniSettings_Click(object? sender, RoutedEventArgs e) => RunUiSafe(() => sender is Button { DataContext: ComponentRowViewModel { HasIniSettings: true } row } && DataContext is MainWindowViewModel { SelectedGame: not null } vm
        ? ShowFittedDialogAsync(ComponentIniDialog.Create(vm, row.Kind, row.Name, folder => TryOpenFolder(folder, out var error) ? null : ErrorLineText.FolderNotOpened(error),
            // #331: the ReShade ⚙'s Setup and Shaders and addons (Game Overrides' ReShade card before) open the window's picker and manager.
            new ComponentIniDialog.ReShadeCogHost(PickDllAsync, () => { ShadersAddons_Click(this, new RoutedEventArgs()); return Task.CompletedTask; })))
        : Task.CompletedTask);

    private void Rtx40MfgSettings_Click(object? sender, RoutedEventArgs e) => RunUiSafe(async () =>
    {
        if (sender is not Button { DataContext: ComponentRowViewModel row } || !row.HasRtx40MfgSettings) return;
        if (DataContext is not MainWindowViewModel vm || vm.SelectedGame is null) return;
        await ShowComponentDialogAsync(new ProxyComponentDialogViewModel(vm, ProxyComponentDialogKind.UniversalMfg));
    });

    // w4/encore (#158)
    private void RtxEncoreSettings_Click(object? sender, RoutedEventArgs e) => RunUiSafe(async () =>
    {
        if (sender is not Button { DataContext: ComponentRowViewModel row } || !row.HasRtxEncoreSettings) return;
        if (DataContext is not MainWindowViewModel vm || vm.SelectedGame is null) return;
        await ShowComponentDialogAsync(new ProxyComponentDialogViewModel(vm, ProxyComponentDialogKind.RtxEncore));
    });

    /// <summary>
    /// A component dialog: the shared ⚙ frame (#297, Views/Cog/CogDialog.cs) around its view model, laid out by its data
    /// template (App.axaml).
    /// </summary>
    private async Task ShowComponentDialogAsync(ProxyComponentDialogViewModel model)
    {
        Control body = new ContentControl { Content = model };
        Window? opened = null;
        // #363 (upstream 2.9.5): RTX Encore's presets at the top of its ⚙; after Apply the ⚙ reopens with the applied values.
        if (model.ComponentKind == ManagedComponentKind.RtxEncore && DataContext is MainWindowViewModel encoreShell)
        {
            var stack = new StackPanel { Spacing = 12 };
            stack.Children.Add(RtxEncorePresetsRow.Create(encoreShell.RtxEncorePresets(), line => encoreShell.StatusText = line,
                () => { opened?.Close(); RunUiSafe(() => ShowComponentDialogAsync(new ProxyComponentDialogViewModel(encoreShell, ProxyComponentDialogKind.RtxEncore))); }));
            stack.Children.Add(body);
            body = stack;
        }
        // w15 review S3 (#331): the component's Update All row under its settings.
        if (DataContext is MainWindowViewModel shell) body = ComponentCogExtras.Wrap(body, shell, model.ComponentKind);
        var dialog = CogWindow.Create(model.CogTitle, (DataContext as MainWindowViewModel)?.SelectedGame?.Name, body,
            height: model.Height, width: Math.Max(CogWindow.DefaultWidth, model.Width));
        opened = dialog;
        dialog.Closed += (_, _) => model.Dispose();
        await ShowFittedDialogAsync(dialog);
    }

    private void RenoDxSettings_Click(object? sender, RoutedEventArgs e) => RunUiSafe(async () =>
    {
        if (sender is not Button { DataContext: ComponentRowViewModel row } || !row.HasRenoDxSettings) return;
        if (DataContext is not MainWindowViewModel vm) return;

        var snapshot = await vm.GetRenoDxCompatibilitySettingsAsync();
        // The layout is the view model's data template (Views/Dialogs/RenoDxSettingsDialogView.axaml; epic #89).
        var model = RenoDxSettingsDialogViewModel.For(vm, snapshot);
        // #297: the shared ⚙ frame (title, scroll, status inside, Close).
        // #331: under it, Mod matching and Update All (upstream 2.9.6; Game Overrides before).
        var dialog = CogWindow.Create(CogDialog.TitleFor("RenoDX"), vm.SelectedGame?.Name,
            ComponentCogExtras.Wrap(new ContentControl { Content = model }, vm, ManagedComponentKind.RenoDX), height: 680);
        await ShowFittedDialogAsync(dialog);
    });

    private void OptiScalerSettings_Click(object? sender, RoutedEventArgs e) => RunUiSafe(async () =>
    {
        if (sender is not Button { DataContext: ComponentRowViewModel row } || !row.HasOptiScalerSettings) return;
        if (DataContext is not MainWindowViewModel vm) return;
        await ShowOptiScalerCogAsync(vm);
    });

    /// <summary>
    /// The OptiScaler ⚙ for the selected game. It opens again by itself after a preset (#187), and after Install / Reinstall /
    /// Uninstall (#370), which close it while the step runs on the game page; it opens again only while the same game is
    /// selected (upstream 2.9.6.10: not over another game picked meanwhile), and without the row it was opened from, which
    /// the step's new analysis replaces.
    /// </summary>
    internal async Task ShowOptiScalerCogAsync(MainWindowViewModel vm)
    {
        if (vm.SelectedGame is not { } game) return;
        // The layout is the view model's data template (Views/Dialogs/OptiScalerSettingsDialogView.axaml; epic #89).
        var model = new OptiScalerSettingsDialogViewModel(vm, vm.GetOptiScalerAdvancedSettings());
        // #297: the shared ⚙ frame (title, scroll, status inside, Close).
        var dialog = CogWindow.Create(CogDialog.TitleFor("OptiScaler"), game.Name,
            ComponentCogExtras.Wrap(new ContentControl { Content = model }, vm, ManagedComponentKind.OptiScaler), height: 780, width: 740); // #331: + Update All
        void Reopen()
        {
            if (vm.IsStillSelected(game)) RunUiSafe(() => ShowOptiScalerCogAsync(vm));
        }
        // #187: after a preset is applied the dialog reopens, so every dropdown shows the applied values.
        model.ReopenRequested += () => { dialog.Close(); Reopen(); };
        model.CloseRunAndReopenRequested += step =>
        {
            dialog.Close();
            RunUiSafe(async () => { await step(); Reopen(); });
        };
        dialog.Closed += (_, _) => model.Dispose();
        dialog.Opened += (_, _) => RHI.Desktop.Diagnostics.UiExceptionGuard.Forget(model.LoadVersionsAsync(), "optiscaler-versions"); // #270
        await ShowFittedDialogAsync(dialog);
    }

    private void ToggleSection_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string sectionKey }) return;
        var body = FindSectionBody(sectionKey);
        var toggle = FindSectionToggle(sectionKey);
        if (body is null || toggle is null) return;

        var collapse = body.IsVisible;
        body.IsVisible = !collapse;
        toggle.Content = collapse ? "▶" : "▼";

        _detailLayout.CollapsedSections.RemoveAll(x => x.Equals(sectionKey, StringComparison.OrdinalIgnoreCase));
        if (collapse)
            _detailLayout.CollapsedSections.Add(sectionKey);
        SaveDetailSectionLayout();
        UpdateSectionSummaries();
    }

    private void SectionDragHandle_PointerPressed(object? sender, PointerPressedEventArgs e) => RunUiSafe(async () =>
    {
        if (sender is not Control { Tag: string sectionKey }) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        var data = new DataTransfer();
        data.Add(DataTransferItem.CreateText(sectionKey));
        await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Move);
    });

    private void Section_DragOver(object? sender, DragEventArgs e)
    {
        if (sender is not Control { Tag: string targetKey } ||
            !DetailSectionLayoutStore.DefaultSectionOrder.Contains(targetKey, StringComparer.OrdinalIgnoreCase) ||
            !e.DataTransfer.Formats.Contains(DataFormat.Text))
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }

        e.DragEffects = DragDropEffects.Move;
    }

    private void Section_Drop(object? sender, DragEventArgs e)
    {
        if (sender is not Control { Tag: string targetKey }) return;
        var sourceKey = e.DataTransfer.TryGetText();
        if (string.IsNullOrWhiteSpace(sourceKey) || sourceKey.Equals(targetKey, StringComparison.OrdinalIgnoreCase))
            return;

        var order = _detailLayout.SectionOrder;
        var sourceIndex = order.FindIndex(x => x.Equals(sourceKey, StringComparison.OrdinalIgnoreCase));
        var targetIndex = order.FindIndex(x => x.Equals(targetKey, StringComparison.OrdinalIgnoreCase));
        if (sourceIndex < 0 || targetIndex < 0) return;

        var canonicalSource = order[sourceIndex];
        order.RemoveAt(sourceIndex);
        targetIndex = order.FindIndex(x => x.Equals(targetKey, StringComparison.OrdinalIgnoreCase));
        targetIndex = Math.Clamp(targetIndex, 0, order.Count);
        order.Insert(targetIndex, canonicalSource);

        _detailLayout = DetailSectionLayoutStore.Normalize(_detailLayout);
        ApplyDetailSectionLayout();
        SaveDetailSectionLayout();
        e.DragEffects = DragDropEffects.Move;
    }

    private void ApplyDetailSectionLayout()
    {
        _detailLayout = DetailSectionLayoutStore.Normalize(_detailLayout);
        var panel = this.FindControl<StackPanel>("DetailSectionsPanel");
        if (panel is null) return;

        var orderedControls = _detailLayout.SectionOrder
            .Select(FindSectionContainer)
            .Where(x => x is not null && (x.Parent is null || ReferenceEquals(x.Parent, panel))) // w14/layouts-b: one in Spotlight's side panel stays there
            .Cast<Control>()
            .ToArray();

        panel.Children.Clear();
        foreach (var section in orderedControls)
            panel.Children.Add(section);

        var collapsed = _detailLayout.CollapsedSections.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var key in DetailSectionLayoutStore.DefaultSectionOrder)
        {
            var body = FindSectionBody(key);
            var toggle = FindSectionToggle(key);
            if (body is null || toggle is null) continue;
            var isCollapsed = collapsed.Contains(key);
            body.IsVisible = !isCollapsed;
            toggle.Content = isCollapsed ? "▶" : "▼";
        }
        UpdateSectionSummaries();
        ApplyGameLayout(); // w14/layouts-a (#304): Tabs shows one section at a time, never collapsed
    }

    // w14/layouts-a (#303/#304): every section is "<Key>Section" with "<Key>SectionBody" and "<Key>SectionToggle" (upstream's
    // seven: Components, Game Overrides, Neural Rendering, DLSS / Streamline, Driver Settings, Management, Extras).
    private Control? FindSectionContainer(string key)
        => DetailSectionLayoutStore.DefaultSectionOrder.Contains(key) ? this.FindControl<Border>(key + "Section") : null;

    private Control? FindSectionBody(string key)
        => DetailSectionLayoutStore.DefaultSectionOrder.Contains(key) ? this.FindControl<Control>(key + "SectionBody") : null;

    private Button? FindSectionToggle(string key)
        => DetailSectionLayoutStore.DefaultSectionOrder.Contains(key) ? this.FindControl<Button>(key + "SectionToggle") : null;

    private void SaveDetailSectionLayout()
    {
        try
        {
            _detailLayoutStore.Save(_detailLayout);
        }
        catch (Exception ex)
        {
            UiExceptionGuard.Log.TryWrite("save section layout", ex);
            if (DataContext is MainWindowViewModel vm)
                vm.StatusText = ex is JsonStoreUnavailableException
                    ? MainWindowViewModel.StoreSaveFailedText(ex)
                    : TF("Win.CouldNotSaveSectionLayout", UiLocalizationService.Present(ex.Message));
        }
    }

    private async Task<string?> PickDllAsync(string title)
    {
        if (!StorageProvider.CanOpen)
            return null;

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [WindowsDllFileType],
        });

        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private async Task<string?> PickDeepFriedChickenArchiveAsync(string title)
    {
        if (!StorageProvider.CanOpen)
            return null;

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [DeepFriedChickenArchiveFileType],
        });

        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }
}
