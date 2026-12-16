// MainWindowViewModel.ComponentActions.cs -- #329 review T4: the steps a component's row runs, shared by the row
// (ManageComponentAsync) and rhi-cli (MainWindowViewModel.Control.cs), so a new question or removal path can't reach
// one of them and miss the other.

using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    /// <summary>
    /// The questions a component's install asks first, in the row's order: the manifest's warnings, the DX9 HDR and F5
    /// confirmations, the install notices, and the Control UE dialog (its FG / HDR choices come back in
    /// <c>ControlUe</c>). False when one was declined; nothing has changed then.
    /// </summary>
    internal async Task<(bool Accepted, ControlUeInstallDialogModel? ControlUe)> ConfirmComponentInstallAsync(
        DetectedGame game, ManagedComponentKind kind, string displayName, IReadOnlyList<string>? files, OptiScalerVariant optiScalerVariant,
        IReadOnlyCollection<ManagedComponentKind>? alsoInstalled = null)
    {
        if (!await AcceptManifestInstallWarningsAsync(game, kind, displayName, installsTarget: true, files)) return (false, null);
        if (kind == ManagedComponentKind.DxvkHdr && !await DxvkHdr.ConfirmInstallAsync(game)) return (false, null); // w7/dxvk-hdr hook (#200)
        if (kind == ManagedComponentKind.OptiScaler && !await F5Driver.ConfirmInstallAsync(game, optiScalerVariant)) return (false, null); // w11/nr-gpu hook (#231)
        if (!await InstallNotices.ConfirmBeforeInstallAsync(game, kind, displayName, alsoInstalled)) return (false, null); // w14/extras-fg hook (#285, #278)

        // Upstream 2.7.9: Control Ultimate Edition's RenoDX mod is an RR fix with extra steps; confirm first. Since 2.8.1
        // the confirmation also offers OptiScaler FG and "Using HDR?" (w3/dllnames #136; a plain confirmation = FG No).
        if (kind == ManagedComponentKind.RenoDX && ControlUePostInstallService.IsControlUltimateEdition(game))
        {
            var controlUe = new ControlUeInstallDialogModel();
            var accepted = ConfirmControlUeAsync is { } ask ? await ask(controlUe)
                : ConfirmAsync is not { } confirm || await confirm(controlUe.Title, controlUe.Message, controlUe.AcceptText);
            if (!accepted)
            {
                StatusText = T("Vm.RenoDXInstallationCancelled");
                return (false, null);
            }
            return (true, controlUe);
        }
        return (true, null);
    }

    /// <summary>
    /// The install a component's row runs once its questions were answered. <paramref name="asiLoaderName"/>: the name the
    /// ASI Loader goes in as (its row's pick, a Tune preset's; null = the recommended one).
    /// </summary>
    internal Task<ComponentOperationResult> InstallComponentAsync(DetectedGame game, ManagedComponentKind kind, IReadOnlyList<string> files,
        OptiScalerVariant optiScalerVariant, Dlss5FeederConsumer feederConsumer, string? feederPackagePath, CancellationToken token,
        string? asiLoaderName = null)
        => kind switch
        {
            ManagedComponentKind.UltimateAsiLoader => _managedComponents.InstallUltimateAsiLoaderAsync(game,
                asiLoaderName ?? _managedComponents.GetUltimateAsiLoaderRecommendedProxy(game), token),
            ManagedComponentKind.Hsf => _managedComponents.InstallHsfAsync(game, launchpadOn: true, token),
            // #365: Gyro4All under its default name (its ⚙ and rhi-cli pick another through InstallGyro4AllAsync).
            ManagedComponentKind.Gyro4All => _managedComponents.InstallGyro4AllAsync(game, Gyro4AllDeploymentService.DefaultName, token),
            ManagedComponentKind.Dlss5Feeder => _managedComponents.InstallDlss5FeederAsync(game, feederConsumer, feederPackagePath,
                                                                                            ReShadeProfile.ReShadeD3DCompiler47Path, token),
            ManagedComponentKind.OptiScaler => _managedComponents.InstallOptiScalerAsync(game, optiScalerVariant, token),
            _ => _managedComponents.InstallAsync(game, kind, files, token),
        };

    /// <summary>
    /// <see cref="InstallComponentAsync"/>, then Control UE's OptiScaler FG step when its question asked for it (#136: only
    /// after RenoDX installed; its failure never turns RenoDX's result into one). The row, rhi-cli and Tune share this one
    /// copy (w15/tune review R3); FollowOn is null when there was none.
    /// </summary>
    internal async Task<(ComponentOperationResult Result, ComponentOperationResult? FollowOn)> InstallComponentWithFollowOnAsync(DetectedGame game,
        ManagedComponentKind kind, IReadOnlyList<string> files, OptiScalerVariant optiScalerVariant, Dlss5FeederConsumer feederConsumer,
        string? feederPackagePath, ControlUeInstallDialogModel? controlUe, CancellationToken token, string? asiLoaderName = null,
        string? installId = null)
    {
        // Sol r2 S9: a Tune step's records (the component's and what it brings) carry the identity it saved before it ran
        using var identity = installId is null ? null : LinuxDeploymentRecordStore.NewInstallsCarry(game, installId);
        var result = await InstallComponentAsync(game, kind, files, optiScalerVariant, feederConsumer, feederPackagePath, token, asiLoaderName);
        ComponentOperationResult? followOn = null;
        if (result.Success && controlUe is { InstallOptiScalerFg: true })
            followOn = await _managedComponents.InstallControlUeFrameGenerationAsync(game, controlUe.UseHdr, token);
        return (result, followOn);
    }

    /// <summary>The removal a component's row runs (the ASI Loader and HSF have their own).</summary>
    internal Task<ComponentOperationResult> RemoveComponentAsync(DetectedGame game, ManagedComponentKind kind, CancellationToken token)
        => kind switch
        {
            ManagedComponentKind.UltimateAsiLoader => _managedComponents.RemoveUltimateAsiLoaderAsync(game, token),
            ManagedComponentKind.Hsf => _managedComponents.RemoveHsfAsync(game, token),
            _ => _managedComponents.RemoveAsync(game, kind, token),
        };
}
