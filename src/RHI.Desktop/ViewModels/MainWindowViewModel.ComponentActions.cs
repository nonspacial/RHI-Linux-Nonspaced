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
        // S2: manifest, VAC and the other notices, through the one confirmation (Tune's earlier installs included). A row,
        // rhi-cli or Tune install is the catalogue's mod: Arkham City's pop-up and the Source engine notice are part of it.
        if (!await ConfirmUserInstallAsync(game, kind, displayName, installsTarget: true, files, alsoInstalled, catalogueMod: true)) return (false, null);
        if (kind == ManagedComponentKind.DxvkHdr && !await DxvkHdr.ConfirmInstallAsync(game)) return (false, null); // w7/dxvk-hdr hook (#200)
        if (kind == ManagedComponentKind.OptiScaler && !await F5Driver.ConfirmInstallAsync(game, optiScalerVariant)) return (false, null); // w11/nr-gpu hook (#231)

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
    /// #357: upstream's Arkham City pop-up (<c>BatmanAcSetup.ShowInstallDialogAsync</c>): what the mod is, what Install also
    /// does, what to do in the game, and that removal keeps the launcher options. Linux: the launcher options are written in
    /// the game's config in its Wine prefix.
    /// </summary>
    internal static string BatmanInstallMessage() => string.Join("\n\n",
        T("HDR for the game's DirectX 11 renderer by boostedwarr, with optional DLAA or FSR anti-aliasing at native resolution. The game is 32-bit, so the anti-aliasing runs in a small 64-bit helper program that the mod starts by itself."),
        T("Clicking Install will also:") + "\n" + T("  •  Install the mod's helper (renodx-batmanac-dlaa-host64.exe) next to it\n  •  Add the newest DLSS (nvngx_dlss.dll) for DLAA and AMD's FSR files for FSR\n  •  Set the launcher's options the mod needs: DirectX 11, MSAA off, FXAA off, Depth of Field on"),
        T("In the game:") + "\n" + T("  •  Turn Anti-Aliasing on in the mod's settings (ReShade menu) once you're in the game, not at the main menu: it can fail to start there and then stays off until the game restarts\n  •  Leave the brightness slider at its default and use the mod's Game Brightness instead\n  •  Keep MSAA and FXAA off and Depth of Field on in the launcher (use the mod's Depth of Field slider for less blur)\n  •  The game runs borderless; the mod needs that for HDR"),
        T("Batman.RemovalPutsBack")); // r1 C5 (Linux): removal also puts the launcher options back (upstream keeps them)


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
        // #286: the Source engine mod needs -insecure in RHI's launch options (upstream AddSourceLaunchArg).
        if (result.Success && kind == ManagedComponentKind.RenoDX && _managedComponents.RenoDxHasSourceSetup(game))
        {
            // Sol r2 S7 / r3 S11: only an -insecure this install added is RHI's to take out (one the user had stays theirs). The
            // intent goes on RenoDX's record first, so a crash between the writes is resolved by the next install or removal.
            ResolveSourceLaunchArg(game);
            if (!RenoDxSourceSetup.HasLaunchArg(LaunchArguments.Saved(game)))
            {
                _managedComponents.SetRenoDxSourceLaunchArg(game, LinuxManagedComponentService.SourceLaunchArgState.Pending);
                SourceLaunchArgStepForTesting?.Invoke("pending");
                var added = SourceLaunchArgument(game, add: true);
                SourceLaunchArgStepForTesting?.Invoke("saved");
                _managedComponents.SetRenoDxSourceLaunchArg(game, added is { Success: true }
                    ? LinuxManagedComponentService.SourceLaunchArgState.Added : LinuxManagedComponentService.SourceLaunchArgState.None);
                SourceLaunchArgStepForTesting?.Invoke("added");
                followOn ??= added;
            }
        }
        return (result, followOn);
    }

    /// <summary>Test seam (Sol r3 S11): runs after each step of adding -insecure ("pending", "saved", "added"); throwing is a crash.</summary>
    internal Action<string>? SourceLaunchArgStepForTesting { get; set; }

    /// <summary>
    /// Sol r3 S11: the Source mod's <c>-insecure</c> marker, a pending one resolved first: the argument there means RHI's
    /// save landed (added), none means it did not (none). The resolved state is written back to RenoDX's record.
    /// </summary>
    internal LinuxManagedComponentService.SourceLaunchArgState ResolveSourceLaunchArg(DetectedGame game)
    {
        var state = _managedComponents.RenoDxSourceLaunchArg(game);
        if (state != LinuxManagedComponentService.SourceLaunchArgState.Pending) return state;
        var resolved = RenoDxSourceSetup.HasLaunchArg(LaunchArguments.Saved(game))
            ? LinuxManagedComponentService.SourceLaunchArgState.Added : LinuxManagedComponentService.SourceLaunchArgState.None;
        _managedComponents.SetRenoDxSourceLaunchArg(game, resolved);
        return resolved;
    }

    /// <summary>
    /// #286: -insecure into (or out of) the game's launch options in RHI; the line saying so, a refusal, or null when they
    /// were as wanted already.
    /// </summary>
    internal ComponentOperationResult? SourceLaunchArgument(DetectedGame game, bool add)
    {
        var saved = LaunchArguments.Saved(game) ?? "";
        var next = add ? RenoDxSourceSetup.AddLaunchArg(saved) : RenoDxSourceSetup.RemoveLaunchArg(saved);
        if (string.Equals(next, saved, StringComparison.Ordinal)) return null;
        return LaunchArguments.Save(game, next.Length == 0 ? null : next) is { } refused
            ? ComponentOperationResult.Fail(refused)
            : ComponentOperationResult.Ok(T(add ? "Source.InsecureAdded" : "Source.InsecureRemoved"));
    }

    /// <summary>The removal a component's row runs (the ASI Loader and HSF have their own).</summary>
    internal async Task<ComponentOperationResult> RemoveComponentAsync(DetectedGame game, ManagedComponentKind kind, CancellationToken token)
    {
        var source = kind == ManagedComponentKind.RenoDX
                     && ResolveSourceLaunchArg(game) == LinuxManagedComponentService.SourceLaunchArgState.Added; // #286, Sol r2 S7 / r3 S11: RHI's -insecure only
        var result = await (kind switch
        {
            ManagedComponentKind.UltimateAsiLoader => _managedComponents.RemoveUltimateAsiLoaderAsync(game, token),
            ManagedComponentKind.Hsf => _managedComponents.RemoveHsfAsync(game, token),
            _ => _managedComponents.RemoveAsync(game, kind, token),
        });
        // #286 (upstream RemoveSourceLaunchArg): the Source engine mod's -insecure goes with it.
        return result.Success && source && SourceLaunchArgument(game, add: false) is { } insecure
            ? result with { Message = result.Message + " · " + insecure.Message }
            : result;
    }
}
