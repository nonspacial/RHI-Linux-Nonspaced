using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Desktop.Views;

/// <summary>
/// #277: HSF's row in Extras (upstream: Extras › MFG Unlocks): one AXAML element (<c>&lt;views:HsfRow/&gt;</c>), all state
/// from <see cref="HsfPresenter"/>. Install / Check / Update / Remove, the ⚙ and, on RTX 20/30/40, Universal MFG Unlocker.
/// </summary>
public sealed class HsfRow : ContentControl
{
    private static string T(string key) => UiLocalizationService.Text(key);

    private readonly TextBlock _status = new() { Classes = { "installedText" }, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _warning = new() { Classes = { "muted" }, TextWrapping = TextWrapping.Wrap };
    private readonly CheckBox _launchpad = new() { Name = "HsfLaunchpad", Content = "iMMERSE Launchpad", IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _install = new() { Name = "HsfInstall", Classes = { "rhi" }, Content = T("Vm.Install"), Padding = new Thickness(12, 6) };
    private readonly Button _check = new() { Name = "HsfCheck", Classes = { "rhi" }, Content = T("Ui.CheckUpdate"), Padding = new Thickness(12, 6) };
    private readonly Button _update = new() { Name = "HsfUpdate", Classes = { "rhi" }, Content = T("Vm.Update"), Padding = new Thickness(12, 6) };
    private readonly Button _gear = new() { Name = "HsfSettings", Classes = { "rhi" }, Content = "⚙", Padding = new Thickness(10, 6) };
    private readonly Button _remove = new() { Name = "HsfRemove", Classes = { "rhi", "remove" }, Content = T("Vm.Remove"), Padding = new Thickness(12, 6) };
    private MainWindowViewModel? _vm;

    public HsfRow()
    {
        IsVisible = false;
        var name = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        name.Children.Add(new TextBlock { Text = "HSF", FontWeight = FontWeight.SemiBold });
        name.Children.Add(new TextBlock { Text = T("Hsf.Subtitle"), Classes = { "muted" }, FontSize = 10 });
        ToolTip.SetTip(name, T("Hsf.Tip"));
        ToolTip.SetShowDelay(name, MiddleEllipsisText.TooltipDelay);
        ToolTip.SetTip(_launchpad, T("Hsf.LaunchpadTip"));
        ToolTip.SetTip(_gear, T("Hsf.SettingsTip"));
        var buttons = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
        foreach (var control in new Control[] { _launchpad, _install, _check, _update, _gear, _remove }) buttons.Children.Add(control);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*,Auto"), ColumnSpacing = 10 };
        grid.Children.Add(name);
        grid.Children.Add(_status);
        Grid.SetColumn(_status, 1);
        grid.Children.Add(buttons);
        Grid.SetColumn(buttons, 2);
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new Border { Height = 1, Classes = { "dividerStrong" }, Margin = new Thickness(0, 4) });
        panel.Children.Add(grid);
        panel.Children.Add(_warning);
        Content = panel;

        _install.Click += (_, _) => Run(p => p.InstallAsync(_vm!, _launchpad.IsChecked == true), "HsfInstall");
        _check.Click += (_, _) => Run(p => p.CheckAsync(_vm!), "HsfCheck");
        _update.Click += (_, _) => Run(p => p.UpdateAsync(_vm!), "HsfUpdate");
        _remove.Click += (_, _) => Run(p => p.RemoveAsync(_vm!), "HsfRemove");
        _gear.Click += (_, _) => Run(async p =>
        {
            var moved = await p.PrepareGearAsync(_vm!);
            if (TopLevel.GetTopLevel(this) is Window owner && p.StateFor(_vm!) is { Settings: { } settings })
                await HsfSettingsDialog.Build(_vm!, p, settings, moved).Build(height: 600).ShowDialog(owner);
        }, "HsfSettings");
    }

    private void Run(Func<HsfPresenter, Task> action, string context)
    {
        if (_vm?.Parity?.Hsf is { } presenter) UiExceptionGuard.Forget(action(presenter), context);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.PropertyChanged -= OnVmChanged;
        _vm = DataContext as MainWindowViewModel ?? (DataContext as PanelViewModel)?.Shell;
        if (_vm is not null) _vm.PropertyChanged += OnVmChanged;
        Sync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_vm is not null) _vm.PropertyChanged -= OnVmChanged;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_vm is not null) { _vm.PropertyChanged -= OnVmChanged; _vm.PropertyChanged += OnVmChanged; }
        Sync();
    }

    private void OnVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.SelectedGame) or nameof(MainWindowViewModel.IsBusy)
            or nameof(MainWindowViewModel.IsSelectionProbeBusy) or nameof(MainWindowViewModel.StatusText))
            Sync();
    }

    private void Sync()
    {
        var state = _vm?.Parity?.Hsf?.StateFor(_vm);
        IsVisible = state?.Visible == true;
        if (state is null || !state.Visible) return;
        _status.Text = state.Status;
        _warning.Text = state.Warning ?? "";
        _warning.IsVisible = state.Warning is not null;
        _launchpad.IsVisible = _install.IsVisible = !state.Installed;
        _check.IsVisible = _gear.IsVisible = _remove.IsVisible = state.Installed;
        _update.IsVisible = state.Installed && state.UpdateAvailable;
        foreach (var control in new Control[] { _launchpad, _install, _check, _update, _gear, _remove }) control.IsEnabled = state.CanAct;
    }
}

/// <summary>
/// #277: HSF's ⚙ on the shared ⚙ layout (#297; upstream 2.9.3 <c>HsfCogButton_Click</c>): "This game" (installed version),
/// "DirectX 12" (HSF.ini's D3D12 mode), "Motion" (iMMERSE Launchpad on/off), each saved the moment it changes and put back
/// when refused, the result in the ⚙'s status line; Open HSF.ini and Open helper log as upstream.
/// </summary>
internal static class HsfSettingsDialog
{
    private static string T(string key) => UiLocalizationService.Text(key);

    private static readonly (HsfRoute Route, string Key)[] Routes =
        [(HsfRoute.None, "Hsf.RouteNone"), (HsfRoute.GameStreamline, "Hsf.RouteGame"), (HsfRoute.BringIn, "Hsf.RouteBringIn")];

    /// <summary>The helper's log beside HSF.ini (upstream <c>HSF_streamline/hsf_dlssg.log</c>).</summary>
    internal static string? HelperLog(HsfState settings)
        => settings.IniPath is { } ini && Path.GetDirectoryName(ini) is { } dir ? Path.Combine(dir, HsfPackage.StreamlineFolder, "hsf_dlssg.log") : null;

    public static CogDialog Build(MainWindowViewModel vm, HsfPresenter presenter, HsfState settings, string? note)
    {
        var cog = new CogDialog("HSF", vm.SelectedGame?.Name);
        cog.AddIntro(T("Hsf.GearNote"));
        cog.AddSection(T("Cog.HsfThisGame"));
        cog.AddNote(UiLocalizationService.Format("Hsf.Installed", settings.Version ?? "?"));

        cog.AddSection("DirectX 12"); // upstream's section name (an API name)
        if (settings.RouteSwitchedOff) cog.AddNote(T("Hsf.RouteOff"));
        cog.AddCombo(T("Hsf.RouteLabel"), T("Hsf.RouteTip"), Routes.Select(r => T(r.Key)).ToArray(),
            Math.Max(0, Array.FindIndex(Routes, r => r.Route == settings.Route)), async i =>
            {
                var saved = await presenter.SetRouteAsync(vm, Routes[i].Route);
                cog.SetResult(saved, vm.StatusText);
                return saved;
            }, name: "HsfRoute");

        // #361 (upstream 2.9.6.2 / 2.9.6.10): the engine, for a build that knows XeMFG; both run 2x to 6x with no unlocker since 0.12.
        var current = presenter.Settings(vm);
        if (current.XeMfg)
        {
            cog.AddSection(T("Hsf.EngineSection"));
            cog.AddIntro(T("Hsf.EngineIntro"));
            cog.AddCombo(T("Dsg.Engine"), T("Hsf.EngineTip"), ["DLSS-G", "XeMFG"],
                current.Engine == HsfDeploymentService.EngineXeMfg ? 1 : 0, async i =>
                {
                    var saved = await presenter.SetEngineAsync(vm, i == 1 ? HsfDeploymentService.EngineXeMfg : HsfDeploymentService.EngineDlssg);
                    cog.SetResult(saved, saved ? T(i == 1 ? "Hsf.EngineXeMfgSet" : "Hsf.EngineDlssgSet") : vm.StatusText);
                    return saved;
                }, name: "HsfEngine");
            cog.AddNote(T("Hsf.EngineScRgb"));
        }

        // #361 (upstream 2.9.6.2 / 2.9.6.4): HSF's in-game keys for this game, the Overlay corner key included.
        cog.AddSection(T("Hsf.KeysSection"));
        cog.AddNote(T("Hsf.KeysNeedsNewer"));
        foreach (var bind in HsfDeploymentService.Keybinds)
        {
            var vk = current.Keys.GetValueOrDefault(bind.IniKey, bind.Default);
            var choices = HsfKeyChoices.With(vk);
            cog.AddCombo(T(HsfKeyChoices.LabelKey(bind)), T(HsfKeyChoices.TipKey(bind)), choices.Select(c => c.Label).ToArray(),
                Math.Max(0, choices.FindIndex(c => c.Vk == vk)), async i =>
                {
                    var saved = await presenter.SetKeyAsync(vm, bind, choices[i].Vk);
                    cog.SetResult(saved, vm.StatusText);
                    return saved;
                }, name: "HsfKey" + bind.IniKey);
        }

        cog.AddSection(T("Hsf.LaunchpadLabel"));
        cog.AddCombo("iMMERSE Launchpad", T("Hsf.LaunchpadTip"), OptionLists.OffOn.Items, settings.LaunchpadOn ? 1 : 0, async i =>
        {
            var saved = await presenter.SetLaunchpadAsync(vm, i == 1);
            cog.SetResult(saved, vm.StatusText);
            return saved;
        }, name: "HsfLaunchpadSetting");

        cog.AddSection(T("Cog.Files"));
        cog.AddButtons(
            cog.MakeOpenFileButton(UiLocalizationService.Format("Fg.OpenFile", HsfPackage.IniName), settings.IniPath, "HsfOpenIni"),
            cog.MakeOpenFileButton(T("Cog.OpenHelperLog"), HelperLog(settings), "HsfOpenLog"));
        UpdateAllCogRow.AddSection(cog, vm, RHI.Core.Models.ManagedComponentKind.Hsf); // w15 review S3 (#331)
        if (note is not null) cog.SetStatus(note);
        return cog;
    }
}

/// <summary>
/// #361: the keys HSF's key rows offer (Win32 virtual-key codes, as HSF.ini holds them): None, F1–F12, the navigation keys and
/// the number pad; a key set another way is listed too. Upstream captures any key; Linux offers this list (a dropdown).
/// </summary>
internal static class HsfKeyChoices
{
    public sealed record Choice(int Vk, string Label);

    private static readonly Choice[] Base = BuildBase();

    private static Choice[] BuildBase()
    {
        var list = new List<Choice> { new(0, UiLocalizationService.Text("Hsf.KeyNone")) };
        for (var i = 1; i <= 12; i++) list.Add(new(0x6F + i, "F" + i));
        list.AddRange([new(0x2D, "Insert"), new(0x2E, "Delete"), new(0x24, "Home"), new(0x23, "End"), new(0x21, "Page Up"), new(0x22, "Page Down"),
            new(0x13, "Pause"), new(0x91, "Scroll Lock")]);
        for (var i = 0; i <= 9; i++) list.Add(new(0x60 + i, "Numpad " + i));
        return list.ToArray();
    }

    public static List<Choice> With(int vk)
        => Base.Any(c => c.Vk == vk) ? Base.ToList() : [.. Base, new Choice(vk, UiLocalizationService.Format("Hsf.KeyCode", vk))];

    public static string LabelKey(HsfKeybind bind) => bind.IniKey switch
    {
        "FrameGenKey" => "Hsf.KeyFrameGen",
        "MfgKey" => "Hsf.KeyMultiplier",
        "OsdKey" => "Hsf.KeyOverlay",
        _ => "Hsf.KeyOverlayCorner"
    };

    public static string TipKey(HsfKeybind bind) => bind.IniKey switch
    {
        "FrameGenKey" => "Hsf.KeyFrameGenTip",
        "MfgKey" => "Hsf.KeyMultiplierTip",
        "OsdKey" => "Hsf.KeyOverlayTip",
        _ => "Hsf.KeyOverlayCornerTip"
    };
}
