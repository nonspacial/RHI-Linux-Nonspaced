using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RHI.Core.Models;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Paths;

namespace RHI.Desktop.Views;

/// <summary>
/// #360: Extras › Motion Clarity (upstream 2.9.6.10's Extras group) with BFI Presenter's row: one AXAML element
/// (<c>&lt;views:BfiPresenterRow/&gt;</c>), all state from <see cref="BfiPresenterPresenter"/>. Install / Check / Update /
/// Remove and the ⚙; a game it can't go into says why.
/// </summary>
public sealed class BfiPresenterRow : ContentControl
{
    private static string T(string key) => UiLocalizationService.Text(key);

    private readonly TextBlock _status = new() { Name = "BfiStatus", Classes = { "installedText" }, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _note = new() { Name = "BfiNote", Classes = { "muted" }, TextWrapping = TextWrapping.Wrap };
    private readonly Button _install = new() { Name = "BfiInstall", Classes = { "rhi" }, Content = T("Vm.Install"), Padding = new Thickness(12, 6) };
    private readonly Button _check = new() { Name = "BfiCheck", Classes = { "rhi" }, Content = T("Ui.CheckUpdate"), Padding = new Thickness(12, 6) };
    private readonly Button _update = new() { Name = "BfiUpdate", Classes = { "rhi" }, Content = T("Vm.Update"), Padding = new Thickness(12, 6) };
    private readonly Button _gear = new() { Name = "BfiSettings", Classes = { "rhi" }, Content = "⚙", Padding = new Thickness(10, 6) };
    private readonly Button _remove = new() { Name = "BfiRemove", Classes = { "rhi", "remove" }, Content = T("Vm.Remove"), Padding = new Thickness(12, 6) };
    private MainWindowViewModel? _vm;

    public BfiPresenterRow()
    {
        IsVisible = false;
        var name = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        name.Children.Add(new TextBlock { Text = LinuxManagedComponentService.BfiPresenterDisplayName, FontWeight = FontWeight.SemiBold });
        name.Children.Add(new TextBlock { Text = T("Bfi.Subtitle"), Classes = { "muted" }, FontSize = 10 });
        ToolTip.SetTip(name, T("Bfi.Tip"));
        ToolTip.SetShowDelay(name, MiddleEllipsisText.TooltipDelay);
        ToolTip.SetTip(_remove, T("Bfi.RemoveTip"));
        ToolTip.SetTip(_gear, T("Bfi.SettingsTip"));
        var buttons = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
        foreach (var control in new Control[] { _install, _check, _update, _gear, _remove }) buttons.Children.Add(control);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*,Auto"), ColumnSpacing = 10 };
        grid.Children.Add(name);
        grid.Children.Add(_status);
        Grid.SetColumn(_status, 1);
        grid.Children.Add(buttons);
        Grid.SetColumn(buttons, 2);
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new Border { Height = 1, Classes = { "dividerStrong" }, Margin = new Thickness(0, 4) });
        panel.Children.Add(new TextBlock { Name = "BfiGroup", Text = T("Exs.MotionClarity"), FontWeight = FontWeight.SemiBold, Classes = { "muted" } });
        panel.Children.Add(grid);
        panel.Children.Add(_note);
        Content = panel;

        _install.Click += (_, _) => Run(p => p.InstallAsync(_vm!), "BfiInstall");
        _check.Click += (_, _) => Run(p => p.CheckAsync(_vm!), "BfiCheck");
        _update.Click += (_, _) => Run(p => p.UpdateAsync(_vm!), "BfiUpdate");
        _remove.Click += (_, _) => Run(p => p.RemoveAsync(_vm!), "BfiRemove");
        _gear.Click += (_, _) => Run(async p =>
        {
            if (TopLevel.GetTopLevel(this) is Window owner && _vm is { } vm)
                await BfiPresenterSettingsDialog.Build(vm, p.StateFor(vm)).Build(height: 560).ShowDialog(owner);
        }, "BfiSettings");
    }

    private void Run(Func<BfiPresenterPresenter, Task> action, string context)
    {
        if (_vm?.Bfi is { } presenter) UiExceptionGuard.Forget(action(presenter), context);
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

    internal void Sync()
    {
        var state = _vm?.Bfi.StateFor(_vm);
        IsVisible = state?.Visible == true;
        if (state is null || !state.Visible) return;
        _status.Text = state.Status;
        _note.Text = state.Refusal ?? (state.Installed ? "" : T("Bfi.InstallNote"));
        _note.IsVisible = _note.Text.Length > 0;
        _install.IsVisible = !state.Installed;
        _check.IsVisible = _gear.IsVisible = _remove.IsVisible = state.Installed;
        _update.IsVisible = state.Installed && state.UpdateAvailable;
        foreach (var control in new Control[] { _install, _check, _update, _gear, _remove }) control.IsEnabled = state.CanAct;
    }
}

/// <summary>
/// #360 (upstream 2.9.6.10 <c>DetailPanelBuilder.Extras.BfiPresenterSettings</c>), on the shared ⚙ layout: Setup (what
/// BFI needs, with a one-click Fix where Linux has the setting: the game's FPS limit Off; a frame limiter RHI installed;
/// Adaptive Sync per monitor in KDE), Update All and Files (Open BFIPresenter.ini and the project page). BFI Presenter's
/// own settings are in the ReShade overlay's BFI Presenter tab.
/// </summary>
internal static class BfiPresenterSettingsDialog
{
    private static string T(string key) => UiLocalizationService.Text(key);

    public static CogDialog Build(MainWindowViewModel vm, BfiPresenterRowState state)
    {
        var cog = new CogDialog(LinuxManagedComponentService.BfiPresenterDisplayName, vm.SelectedGame?.Name);
        cog.AddIntro(T("Bfi.GearIntro"));
        cog.AddSection(T("Bfi.Setup"));
        if (vm.SelectedGame is { } game)
        {
            foreach (var check in BfiPresenterChecks.For(vm, game))
            {
                var line = check.Ok ? cog.AddNote(check.Text) : cog.AddWarning(check.Text);
                line.Name = "BfiCheck" + check.Id;
                // r2 S6: Adaptive Sync is read again now; the outputs read at start-up are never the verdict.
                if (check.Id == BfiPresenterChecks.VrrId) cog.Pending.Add(BfiPresenterChecks.ShowFreshAdaptiveSyncAsync(line, vm.DriverDisplays));
                if (check.Fix is { } fix)
                {
                    var button = CogDialog.StyledButton(T("Bfi.Fix"), CogButtonKind.Primary, "BfiFix" + check.Id);
                    button.Click += (_, _) =>
                    {
                        cog.SetResult(fix(), vm.StatusText);
                        button.IsEnabled = false;
                    };
                    cog.AddButtons(button);
                }
            }
        }
        UpdateAllCogRow.AddSection(cog, vm, ManagedComponentKind.BfiPresenter);
        cog.AddSection(T("Cog.Files"));
        cog.AddButtons(
            cog.MakeOpenFileButton(UiLocalizationService.Format("Fg.OpenFile", LinuxManagedComponentService.BfiPresenterIniName), state.IniPath, "BfiOpenIni"),
            cog.MakeButton(T("Bfi.OpenProject"), CogButtonKind.Secondary, () =>
            {
                if (!LinuxDesktopOpener.TryOpenUri(LinuxManagedComponentService.BfiPresenterRepositoryUrl, out var error))
                    cog.SetError(UiLocalizationService.Format("Parity.LinkNotOpened", UiLocalizationService.Present(error)));
            }, name: "BfiOpenProject"));
        return cog;
    }
}

/// <summary>One line of BFI Presenter's ⚙ › Setup: what it says, whether it is fine, and the fix RHI can make.</summary>
internal sealed record BfiPresenterCheck(string Id, bool Ok, string Text, Func<bool>? Fix = null);

/// <summary>
/// #360 (upstream's setup checks: G-SYNC off, VSync, no frame rate limit): the Linux equivalents RHI can read. The NVIDIA
/// profile's VSync and power settings have no Wine/Proton equivalent (see UPSTREAM.md, lane driver-displays).
/// </summary>
internal static class BfiPresenterChecks
{
    private static string T(string key) => UiLocalizationService.Text(key);

    public static IReadOnlyList<BfiPresenterCheck> For(MainWindowViewModel vm, DetectedGame game)
    {
        var checks = new List<BfiPresenterCheck>();
        if (vm.FrameRateLimitFor(game) is { } fps)
            // r1 R2 (the ⚙ rule): saved through the game selected now, never the instance captured when the ⚙ opened.
            checks.Add(new("Fps", false, UiLocalizationService.Format("Bfi.FpsLimitOn", fps), () => vm.SelectedGame is { } now && vm.FrameRateLimit.Save(now, 0)));
        else checks.Add(new("Fps", true, T("Bfi.FpsLimitOff")));
        if (vm.FrameLimiterInstalled(game)) checks.Add(new("Limiter", false, T("Bfi.FrameLimiterInstalled")));
        // r2 S6: "check it yourself" until the ⚙'s fresh read is in (ShowFreshAdaptiveSyncAsync).
        checks.Add(new(VrrId, false, T("Bfi.VrrReading")));
        return checks;
    }

    /// <summary>The Adaptive Sync line's id (its TextBlock is <c>BfiCheckVrr</c>).</summary>
    internal const string VrrId = "Vrr";

    /// <summary>
    /// r2 S6: reads the monitors from KDE again (off the UI thread) and puts the verdict from that read on
    /// <paramref name="line"/>; a read that fails, or none off KDE Plasma, leaves "check it yourself" (Bfi.VrrUnknown).
    /// </summary>
    internal static async Task ShowFreshAdaptiveSyncAsync(TextBlock line, DriverDisplaysPresenter displays)
    {
        var fresh = await displays.ReadOutputsAsync().ConfigureAwait(true);
        var check = AdaptiveSync(kde: fresh is not null, fresh ?? []);
        line.Text = check.Text;
        line.Classes.Set("cogNote", check.Ok);
        line.Classes.Set("cogWarning", !check.Ok);
    }

    /// <summary>
    /// r1 R6: KWin's Adaptive Sync policy of the monitors that are on (read from kscreen-doctor, #373; r2 S6: read when the
    /// ⚙ opens). Any VRR-capable
    /// monitor not on Never is named (RHI can't tell which one the game will use). Off KDE Plasma, or before the outputs
    /// were read, it says to check it, never that it is fine.
    /// </summary>
    internal static BfiPresenterCheck AdaptiveSync(bool kde, IReadOnlyList<RHI.Platform.Linux.Displays.KScreenOutput> outputs)
    {
        var enabled = outputs.Where(o => o.Enabled).ToList();
        if (!kde || enabled.Count == 0) return new(VrrId, false, T("Bfi.VrrUnknown"));
        var on = enabled.Where(o => o.VrrCapable && o.Vrr != RHI.Platform.Linux.Displays.VrrPolicy.Never).Select(o => o.Name).ToList();
        return on.Count == 0
            ? new(VrrId, true, T("Bfi.VrrOff"))
            : new(VrrId, false, UiLocalizationService.Format("Bfi.VrrOn", string.Join(", ", on)));
    }
}
