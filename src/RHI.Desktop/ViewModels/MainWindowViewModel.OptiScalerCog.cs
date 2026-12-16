using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;

namespace RHI.Desktop.ViewModels;

/// <summary>What the OptiScaler ⚙'s Install / Reinstall and Uninstall buttons show (#370).</summary>
/// <param name="Installed">RHI's OptiScaler is installed: Install reads Reinstall and Uninstall shows.</param>
/// <param name="CanInstall">False while another component blocks OptiScaler (the row's Install is off too).</param>
/// <param name="InstallTip">The 2 s tooltip of Install / Reinstall.</param>
public sealed record OptiScalerCogActions(bool Installed, bool CanInstall, string InstallTip);

// w15/nr-optiscaler (#370, upstream 2.9.6.4 3bbe3271 and 110ea974): the OptiScaler ⚙'s Install / Reinstall and Uninstall
// (the row's own steps, so the same questions are asked) and its Load as ASI setting.
public sealed partial class MainWindowViewModel
{
    /// <summary>The ⚙'s Install / Uninstall state for the selected game, or null without one.</summary>
    internal OptiScalerCogActions? OptiScalerCogActionsFor()
    {
        if (SelectedGame is not { } game) return null;
        var installed = _managedComponents.GetInstalledOptiScalerVariant(game) is not null;
        var row = CurrentAnalysis?.Components.FirstOrDefault(component => component.Kind == ManagedComponentKind.OptiScaler);
        var canInstall = installed || row is { ActionAllowed: true, Availability: ComponentAvailability.Available };
        var tip = !canInstall ? T("Osv.InstallBlockedTip") : installed ? T("Osv.ReinstallTip") : T("Osv.InstallTip");
        return new OptiScalerCogActions(installed, canInstall, tip);
    }

    /// <summary>
    /// Install from the ⚙: the row's install (its questions, the chosen version and DLL name); Reinstall when RHI's OptiScaler
    /// is installed (the same version again, OptiScaler.ini values kept). The ⚙ is closed while it runs.
    /// </summary>
    internal async Task InstallOptiScalerFromCogAsync()
    {
        if (SelectedGame is not { } game) return;
        if (_managedComponents.GetInstalledOptiScalerVariant(game) is null)
        {
            await ManageComponentCommand.ExecuteAsync(ManagedComponentKind.OptiScaler);
            return;
        }
        using var op = BeginOperation("component");
        if (op is null) return;
        try
        {
            StatusText = TF("Vm.Installing", "OptiScaler");
            var result = await _managedComponents.ReinstallOptiScalerAsync(game, op.Token);
            StatusText = OutcomeText(op, result.Success, result.Message);
            if (result.Success) await ReprobeGameAsync(game);
        }
        catch (Exception ex) when (op.WasCancelled(ex))
        {
            StatusText = OperationCancelledText();
        }
    }

    /// <summary>Uninstall from the ⚙: the row's removal of RHI's OptiScaler.</summary>
    internal Task UninstallOptiScalerFromCogAsync()
        => SelectedGame is { } game && _managedComponents.GetInstalledOptiScalerVariant(game) is not null
            ? ManageComponentCommand.ExecuteAsync(ManagedComponentKind.OptiScaler)
            : Task.CompletedTask;

    /// <summary>
    /// Whether <paramref name="game"/> is still the selected game (by its record key: a save or a new analysis replaces the
    /// instance). A ⚙ that closed for a step opens again only then (upstream 2.9.6.10: never over another game).
    /// </summary>
    internal bool IsStillSelected(DetectedGame game)
        => SelectedGame is { } now && RHI.Core.Services.GameRecordKey.Of(now) == RHI.Core.Services.GameRecordKey.Of(game);

    /// <summary>Whether OptiScaler's "Load as ASI" is on for the selected game.</summary>
    internal bool OptiScalerAsiMode() => SelectedGame is { } game && _managedComponents.OptiScalerAsiMode(game);

    /// <summary>
    /// Turns OptiScaler's "Load as ASI" on or off for the selected game as one operation; an installed OptiScaler is renamed
    /// with it. The line to show; the caller reads <see cref="OptiScalerAsiMode"/> back (a refused rename keeps the setting).
    /// </summary>
    internal async Task<string> SetOptiScalerAsiModeAsync(bool on)
    {
        if (SelectedGame is not { } game) return T("Vm.SelectGameFirst");
        using var op = Operations.TryBegin("optiscaler-asi", cancellable: false);
        if (op is null) return T("Vm.AnotherRHIOperationAlreadyRunning");
        var result = await _managedComponents.SetOptiScalerAsiModeAsync(game, on, op.Token);
        var line = UiLocalizationService.Present(result.Message);
        StatusText = line;
        if (result.Success) await ReprobeKeepingStatusAsync(game);
        return line;
    }
}
