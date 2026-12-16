using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Settings;

namespace RHI.Platform.Linux.Deployment;

public sealed partial class LinuxManagedComponentService
{
    // w3/parity (#96): the NR Cost Scaler's own install and removal, through the same guard and history as every component.
    public Task<ComponentOperationResult> InstallNrCostScalerAsync(DetectedGame game, CancellationToken cancellationToken = default)
        => InstallGuard(game) is { } guard ? Task.FromResult(guard)
            : _nrCostScaler is null ? Task.FromResult(ComponentOperationResult.Fail(NrCostScalerService.NoOwnerMessage))
            : Track(game, ManagedComponentKind.NrCostScaler, ComponentUpdateAction.Install, () => _nrCostScaler.InstallAsync(game, cancellationToken));

    public Task<ComponentOperationResult> RemoveNrCostScalerAsync(DetectedGame game, CancellationToken cancellationToken = default)
        => PatchTargetGuard(game) is { } guard ? Task.FromResult(guard)
            : _nrCostScaler is null ? Task.FromResult(ComponentOperationResult.Fail(NrCostScalerService.NotInstalledMessage))
            : Track(game, ManagedComponentKind.NrCostScaler, ComponentUpdateAction.Remove, () => _nrCostScaler.RemoveAsync(game, cancellationToken));

    /// <summary>w7/dxvk-hdr (#200): the ⚙ preset choice, behind the patch-target guard (a conf rewrite, not an update: no history entry).</summary>
    public Task<ComponentOperationResult> SetDxvkHdrPresetAsync(DetectedGame game, int preset, CancellationToken cancellationToken = default)
        => PatchTargetGuard(game) is { } guard ? Task.FromResult(guard)
            : _dxvkHdr is null ? Task.FromResult(ComponentOperationResult.Fail(DxvkHdrDeploymentService.NotInstalledMessage))
            : _dxvkHdr.SetPresetAsync(game, preset, cancellationToken);

    public async Task<ManagedUpdateCheck> CheckManagedUpdateAsync(
        DetectedGame game,
        ManagedComponentKind component,
        IReadOnlyList<string> indexedFiles,
        CancellationToken cancellationToken = default)
    {
        if (_records.Find(game, component) is null)
            return new ManagedUpdateCheck(false, false, $"{component} is not managed by RHI Linux.");

        // A managed component on a game without a confirmed patch target is blocked, as
        // UpdateManagedAsync would refuse it: Update All reports a failure, not "current".
        var patchGuard = PatchTargetUpdateGuard(game);
        if (patchGuard is not null) return patchGuard;

        return HeldByLayer(game, component, component switch // w3/parity (#96)
        {
            ManagedComponentKind.ReShade => await CheckReShadeManagedUpdateAsync(game, cancellationToken).ConfigureAwait(false),
            ManagedComponentKind.RenoDX => await _renodx.CheckUpdateAsync(game, indexedFiles, cancellationToken).ConfigureAwait(false),
            ManagedComponentKind.ReLimiter => await CheckReLimiterUpdateAsync(game, cancellationToken).ConfigureAwait(false), // #359: pins, v3 hold
            ManagedComponentKind.DisplayCommander => await _displayCommander.CheckUpdateAsync(game, cancellationToken).ConfigureAwait(false),
            ManagedComponentKind.OptiScaler => await _optiscaler.CheckUpdateAsync(game, cancellationToken).ConfigureAwait(false),
            ManagedComponentKind.REFramework => await _reFramework.CheckUpdateAsync(game, cancellationToken).ConfigureAwait(false),
            ManagedComponentKind.LumaFramework => await _lumaFramework.CheckUpdateAsync(game, cancellationToken).ConfigureAwait(false),
            ManagedComponentKind.DofFix => await _dofFix.CheckUpdateAsync(game, cancellationToken).ConfigureAwait(false),
            ManagedComponentKind.DlssEnablerStandalone => await _dlssEnablerStandalone.CheckManagedUpdateAsync(game, cancellationToken).ConfigureAwait(false),
            ManagedComponentKind.Rtx40MfgStandalone => await _rtx40Mfg.CheckManagedUpdateAsync(game, cancellationToken).ConfigureAwait(false),
            ManagedComponentKind.RtxEncore when _rtxEncore is not null => await _rtxEncore.CheckManagedUpdateAsync(game, cancellationToken).ConfigureAwait(false),
            ManagedComponentKind.Dlss5Dx11Bridge => await _dlss5Bridge.CheckUpdateAsync(game, _neuralVersionPins.Get(game, ManagedComponentKind.Dlss5Dx11Bridge), cancellationToken).ConfigureAwait(false),
            // w11/nr-gpu (#230): the add-on check as before, plus a "Latest" NR DLL that is not the one made for this card.
            ManagedComponentKind.Dlss5Feeder => await WithNeuralRenderingMoveAsync(game, component,
                await _dlss5Feeder.CheckUpdateAsync(game, _neuralVersionPins.Get(game, ManagedComponentKind.Dlss5Feeder), cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false),
            ManagedComponentKind.ShortFuse => await WithNeuralRenderingMoveAsync(game, component,
                await _shortFuse.CheckManagedUpdateAsync(game, _neuralVersionPins.Get(game, ManagedComponentKind.ShortFuse), cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false),
            ManagedComponentKind.ReShadeAddonManager => await _addonManager.CheckUpdateAsync(game, cancellationToken).ConfigureAwait(false), // #194
            // w7 lane rows: update checks (one arm each)
            // w7/smalls rows
            ManagedComponentKind.NrCostScaler when _nrCostScaler is not null => await _nrCostScaler.CheckUpdateAsync(game, cancellationToken).ConfigureAwait(false), // #199
            ManagedComponentKind.NeuralSliders when NeuralSliders is not null => await NeuralSliders.CheckUpdateAsync(game, cancellationToken).ConfigureAwait(false), // #369
            ManagedComponentKind.BfiPresenter when BfiPresenter is not null => await CheckBfiPresenterUpdateAsync(game, cancellationToken).ConfigureAwait(false), // #360
            // w7/reshade rows
            // w7/shader-sets rows
            // w7/nvapi-launch rows
            // w7/dxvk-hdr rows
            ManagedComponentKind.DxvkHdr when _dxvkHdr is not null => await _dxvkHdr.CheckUpdateAsync(game, cancellationToken).ConfigureAwait(false),
            // w10 lane rows: update checks (one arm each)
            // w10/dlss-presets rows
            // w10/archives rows
            // w10/journal-holds rows
            ManagedComponentKind.Hsf when Hsf is not null => await Hsf.CheckUpdateAsync(game, cancellationToken).ConfigureAwait(false), // w14/extras-addons (#277)
            ManagedComponentKind.Gyro4All when Gyro4All is not null => await Gyro4All.CheckUpdateAsync(game, cancellationToken).ConfigureAwait(false), // #365
            ManagedComponentKind.Urti when Urti is not null => await Urti.CheckUpdateAsync(game, cancellationToken).ConfigureAwait(false), // #367
            ManagedComponentKind.Crcgi when Crcgi is not null => await Crcgi.CheckUpdateAsync(game, cancellationToken).ConfigureAwait(false), // #367
            // w11 lane rows: update checks (one arm each)
            // w11/download-idle rows
            // w11/nr-gpu rows
            // w11/nightly-switch rows
            // w11/nr-check rows
            // w12 lane rows: update checks (one arm each)
            // w12/mfg rows
            ManagedComponentKind.MfgAdaUnlock => await CheckMfgUnlockUpdateAsync(game, cancellationToken).ConfigureAwait(false), // #237; w14/extras-fg hook (#279)
            ManagedComponentKind.Dlssg2030Unlock => await _dlssg2030.CheckManagedUpdateAsync(game, cancellationToken).ConfigureAwait(false), // #238
            ManagedComponentKind.UltimateAsiLoader => await _ultimateAsiLoader.CheckManagedUpdateAsync(game, cancellationToken).ConfigureAwait(false), // #238
            // w12/shaders rows
            // w12/update-all rows
            // w12/github-cache rows
            // w12/luma rows
            // w12/epic rows
            // w12/nr-logs rows
            // w12/pins rows
            // w12/hdr-wsi rows
            // w14/nr rows
            ManagedComponentKind.GitcUplift when GitcUplift is not null => await GitcUplift.CheckUpdateAsync(game, _neuralVersionPins.Get(game, ManagedComponentKind.GitcUplift), cancellationToken).ConfigureAwait(false), // #274
            // w14/nr-2 rows
            // #317: the add-on on its installed build's releases, plus a "Latest" NR DLL not made for this card (#230).
            ManagedComponentKind.Dlss5Tool when Dlss5Tool is not null => await WithNeuralRenderingMoveAsync(game, component,
                await Dlss5Tool.CheckUpdateAsync(game, _neuralVersionPins.Get(game, ManagedComponentKind.Dlss5Tool), cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false),
            _ => new ManagedUpdateCheck(true, false, $"{component} não participa do fluxo Atualizar tudo.")
        });
    }

    // w3/parity (#96): an NR method's update found while NR Cost Scaler wraps its runtime is held, not attempted (the
    // update itself is refused by LayerGuard): Update All reports it as held by the scaler, never as a failure.
    private ManagedUpdateCheck HeldByLayer(DetectedGame game, ManagedComponentKind component, ManagedUpdateCheck check)
        => check.UpdateAvailable && NrCostScalerService.OwnerChangeRefusal(_records, game, component) is { } layered
            ? check with { UpdateAvailable = false, Message = layered, HeldBy = NrCostScalerService.DisplayName }
            // #170: an add-on turned off for No Addons is held by ReShade's channel, not updated.
            : check.UpdateAvailable && AddonOffGuard(game, component) is { } off
                ? check with { UpdateAvailable = false, Message = off.Message, HeldBy = ReShadeNoAddonsName }
                : check;

    /// <summary>What holds an add-on turned off for No Addons in Update All's summary (#170).</summary>
    public const string ReShadeNoAddonsName = "ReShade No Addons";

    private async Task<ManagedUpdateCheck> CheckReShadeManagedUpdateAsync(DetectedGame game, CancellationToken cancellationToken)
    {
        var status = await _reshade.CheckUpdateAsync(game, cancellationToken).ConfigureAwait(false);
        return new ManagedUpdateCheck(status.IsInstalled, status.UpdateAvailable, status.Message, status.InstalledVersion, status.LatestVersion,
            CouldNotCheck: status.CouldNotCheck);
    }

    public Task<ComponentOperationResult> UpdateManagedAsync(
        DetectedGame game,
        ManagedComponentKind component,
        IReadOnlyList<string> indexedFiles,
        CancellationToken cancellationToken = default)
    {
        var guard = PatchTargetGuard(game) ?? LayerGuard(game, component) ?? AddonOffGuard(game, component); // w3/parity (#96), #170
        if (guard is not null) return Task.FromResult(guard);

        return Track(game, component, ComponentUpdateAction.Update, () => component switch
        {
            ManagedComponentKind.ReShade => InstallReShadeForShaderSetAsync(game, _reshade.GetInstalledOptions(game), update: true, cancellationToken), // w7/shader-sets hook (#179 review major 2)
            ManagedComponentKind.RenoDX => _renodx.UpdateAsync(game, indexedFiles, cancellationToken),
            ManagedComponentKind.ReLimiter => InstallReLimiterAsync(game, update: true, cancellationToken), // #359
            ManagedComponentKind.DisplayCommander => _displayCommander.UpdateAsync(game, cancellationToken),
            ManagedComponentKind.OptiScaler => _optiscaler.UpdateAsync(game, cancellationToken),
            ManagedComponentKind.REFramework => _reFramework.UpdateAsync(game, cancellationToken),
            ManagedComponentKind.LumaFramework => _lumaFramework.UpdateAsync(game, cancellationToken),
            ManagedComponentKind.DofFix => _dofFix.UpdateAsync(game, cancellationToken),
            ManagedComponentKind.DlssEnablerStandalone => _dlssEnablerStandalone.UpdateAsync(game, cancellationToken),
            ManagedComponentKind.Rtx40MfgStandalone => _rtx40Mfg.UpdateAsync(game, cancellationToken),
            ManagedComponentKind.RtxEncore when _rtxEncore is not null => _rtxEncore.UpdateAsync(game, cancellationToken),
            ManagedComponentKind.Dlss5Dx11Bridge => SwapNeuralAddonVersionCoreAsync(game, component, cancellationToken),
            // w11/nr-gpu (#230): the add-on as before, and a "Latest" NR DLL moved onto the one made for this card.
            ManagedComponentKind.Dlss5Feeder or ManagedComponentKind.ShortFuse => UpdateNeuralRenderingOwnerAsync(game, component, cancellationToken),
            ManagedComponentKind.ReShadeAddonManager => _addonManager.UpdateAsync(game, cancellationToken), // #194
            // w7 lane rows: updates (one arm each)
            // w7/smalls rows
            ManagedComponentKind.NrCostScaler when _nrCostScaler is not null => _nrCostScaler.UpdateAsync(game, cancellationToken), // #199
            ManagedComponentKind.NeuralSliders when NeuralSliders is not null => NeuralSliders.UpdateAsync(game, cancellationToken), // #369
            ManagedComponentKind.BfiPresenter when BfiPresenter is not null => UpdateBfiPresenterAsync(game, cancellationToken), // #360
            // w7/reshade rows
            // w7/shader-sets rows
            // w7/nvapi-launch rows
            // w7/dxvk-hdr rows
            ManagedComponentKind.DxvkHdr when _dxvkHdr is not null => _dxvkHdr.UpdateAsync(game, cancellationToken),
            // w10 lane rows: updates (one arm each)
            // w10/dlss-presets rows
            // w10/archives rows
            // w10/journal-holds rows
            ManagedComponentKind.Hsf when Hsf is not null => Hsf.UpdateAsync(game, cancellationToken), // w14/extras-addons (#277)
            ManagedComponentKind.Gyro4All when Gyro4All is not null => Gyro4All.UpdateAsync(game, cancellationToken), // #365: its settings kept
            ManagedComponentKind.Urti when Urti is not null => Urti.UpdateAsync(game, cancellationToken), // #367: urti.ini kept
            ManagedComponentKind.Crcgi when Crcgi is not null => Crcgi.UpdateAsync(game, cancellationToken), // #367: its build kept
            // w11 lane rows: updates (one arm each)
            // w11/download-idle rows
            // w11/nr-gpu rows
            // w11/nightly-switch rows
            // w11/nr-check rows
            // w12 lane rows: updates (one arm each)
            // w12/mfg rows
            ManagedComponentKind.MfgAdaUnlock => UpdateMfgUnlockAsync(game, cancellationToken), // #237; w14/extras-fg hook (#279)
            ManagedComponentKind.Dlssg2030Unlock => _dlssg2030.UpdateAsync(game, cancellationToken), // #238
            ManagedComponentKind.UltimateAsiLoader => _ultimateAsiLoader.UpdateAsync(game, cancellationToken), // #238
            // w12/shaders rows
            // w12/update-all rows
            // w12/github-cache rows
            // w12/luma rows
            // w12/epic rows
            // w12/nr-logs rows
            // w12/pins rows
            // w12/hdr-wsi rows
            // w14/nr rows
            ManagedComponentKind.GitcUplift when GitcUplift is not null => GitcUplift.UpdateAsync(game, _neuralVersionPins.Get(game, ManagedComponentKind.GitcUplift), cancellationToken), // #274
            // w14/nr-2 rows
            ManagedComponentKind.Dlss5Tool when Dlss5Tool is not null => UpdateNeuralRenderingOwnerAsync(game, component, cancellationToken), // #317
            _ => Task.FromResult(ComponentOperationResult.Fail($"{component} não participa do fluxo Atualizar tudo."))
        });
    }

    public async Task<ComponentOperationResult> InstallAsync(
        DetectedGame game,
        ManagedComponentKind component,
        IReadOnlyList<string> indexedFiles,
        CancellationToken cancellationToken = default)
    {
        var guard = InstallGuard(game) ?? LayerGuard(game, component) ?? AddonOffGuard(game, component) // w3/parity (#96), #170
                    ?? VulkanLayerConflict(game, component) // w5/reshade-core (#92)
                    ?? ConflictGuard(game, component) // #364: extras that can't go together
                    ?? MfgUnlockBitnessGuard(game, component) // #362: MFG Unlock 1.10 is 64-bit only
                    ?? (component == ManagedComponentKind.BfiPresenter && BfiPresenterRefusal(game) is { } bfi
                        ? ComponentOperationResult.Fail(bfi) : null); // #360: before ReShade is installed for it

        if (guard is not null) return guard;
        if (component == ManagedComponentKind.ReShade) game = ReShadeViewForDxvkHdr(game); // w7/dxvk-hdr hook (#200): ReShade beside DX9 HDR takes the Vulkan layer

        // #355 (upstream 2.9.6.4): with Install ReShade with Luma off, a standalone Luma build goes in alone; an add-on build
        // still gets ReShade first (the normal path below, after Luma said it needs it; the download is reused).
        if (component == ManagedComponentKind.LumaFramework && LumaWithoutReShade(game))
        {
            var alone = await Track(game, component, ComponentUpdateAction.Install,
                () => _lumaFramework.InstallWithoutReShadeAsync(game, cancellationToken)).ConfigureAwait(false);
            if (alone.Message != LumaFrameworkDeploymentService.NeedsReShadeMessage) return alone;
        }

        return await Track(game, component, ComponentUpdateAction.Install, () => InstallWithManagedDependenciesAsync(
            game,
            component,
            indexedFiles,
            () => InstallCoreAsync(game, component, indexedFiles, cancellationToken),
            cancellationToken)).ConfigureAwait(false);
    }

    private Task<ComponentOperationResult> InstallCoreAsync(
        DetectedGame game,
        ManagedComponentKind component,
        IReadOnlyList<string> indexedFiles,
        CancellationToken cancellationToken)
        => component switch
        {
            ManagedComponentKind.ReShade => InstallReShadeForShaderSetAsync(game, ReShadeRowOptions(game), update: false, cancellationToken), // w5/reshade-core (#92); w7/shader-sets hook (#179 review major 2)
            ManagedComponentKind.RenoDX => _renodx.InstallAsync(game, indexedFiles, cancellationToken),
            ManagedComponentKind.RenoDXUpgrade => _renodxUpgrade.InstallAsync(game, cancellationToken),
            ManagedComponentKind.OptiScaler => InstallOptiScalerUnderChosenNameAsync(game, OptiScalerVariant.Stable, null, cancellationToken), // #172
            ManagedComponentKind.ReLimiter => InstallReLimiterAsync(game, update: false, cancellationToken), // #359
            ManagedComponentKind.DisplayCommander => _displayCommander.InstallAsync(game, cancellationToken),
            ManagedComponentKind.MfgAdaUnlock => InstallMfgAdaUnlockAsync(game, cancellationToken),
            ManagedComponentKind.Dlssg2030Unlock => _dlssg2030.InstallAsync(game, cancellationToken: cancellationToken),
            ManagedComponentKind.DlssEnablerStandalone => _dlssEnablerStandalone.InstallAsync(game, cancellationToken: cancellationToken),
            ManagedComponentKind.Rtx40MfgStandalone => _rtx40Mfg.InstallAsync(game, cancellationToken: cancellationToken),
            ManagedComponentKind.RtxEncore when _rtxEncore is not null => _rtxEncore.InstallAsync(game, cancellationToken),
            ManagedComponentKind.Dlss5Feeder => InstallNeuralRenderingManagedAsync(game, ManagedComponentKind.Dlss5Feeder, cancellationToken),
            // w15 (#369, upstream 2.9.6.4 dd763b40): the DX11 Bridge is retired; an installed one can still be removed.
            ManagedComponentKind.Dlss5Dx11Bridge => Task.FromResult(ComponentOperationResult.Fail(BridgeRetiredMessage)),
            ManagedComponentKind.NeuralSliders => SetNeuralSlidersAsync(game, true, cancellationToken), // #369
            ManagedComponentKind.BfiPresenter => InstallBfiPresenterAsync(game, cancellationToken), // #360
            ManagedComponentKind.ShortFuse => InstallNeuralRenderingManagedAsync(game, ManagedComponentKind.ShortFuse, cancellationToken),
            ManagedComponentKind.DofFix => _dofFix.InstallAsync(game, cancellationToken),
            ManagedComponentKind.REFramework => _reFramework.InstallAsync(game, cancellationToken),
            ManagedComponentKind.LumaFramework => _lumaFramework.InstallAsync(game, cancellationToken),
            // w7 lane rows: installs (one arm each)
            // w7/smalls rows
            // w7/reshade rows
            // w7/shader-sets rows
            // w7/nvapi-launch rows
            // w7/dxvk-hdr rows
            ManagedComponentKind.DxvkHdr when _dxvkHdr is not null => _dxvkHdr.InstallAsync(game, cancellationToken),
            // w10 lane rows: installs (one arm each)
            // w10/dlss-presets rows
            // w10/archives rows
            // w10/journal-holds rows
            // w11 lane rows: installs (one arm each)
            // w11/download-idle rows
            // w11/nr-gpu rows
            // w11/nightly-switch rows
            // w11/nr-check rows
            // w12 lane rows: installs (one arm each)
            // w12/mfg rows
            // w12/shaders rows
            // w12/update-all rows
            // w12/github-cache rows
            // w12/luma rows
            // w12/epic rows
            // w12/nr-logs rows
            // w12/pins rows
            // w12/hdr-wsi rows
            // w14/nr rows
            ManagedComponentKind.GitcUplift => InstallGitcUpliftCoreAsync(game, cancellationToken), // #274
            // w14/nr-2 rows
            ManagedComponentKind.Dlss5Tool => InstallDlss5ToolCoreAsync(game, withBridge: false, cancellationToken), // #317
            // w15/experimental rows (#367)
            ManagedComponentKind.Urti when Urti is not null => Urti.InstallAsync(game, cancellationToken),
            ManagedComponentKind.Crcgi when Crcgi is not null => Crcgi.InstallAsync(game, cancellationToken),
            ManagedComponentKind.FrameWarp => Task.FromResult(ComponentOperationResult.Fail(FrameWarpSupport.NotOnProtonMessage)),
            _ => Task.FromResult(ComponentOperationResult.Fail($"{component} installation is not available yet."))
        };

    private Task<ComponentOperationResult> InstallMfgAdaUnlockAsync(DetectedGame game, CancellationToken cancellationToken)
    {
        if (_records.Find(game, ManagedComponentKind.Dlssg2030Unlock) is not null)
            return Task.FromResult(ComponentOperationResult.Fail("20/30 FG Unlock já está ativo. Remova-o antes de instalar MFG Unlock."));
        if (_records.Find(game, ManagedComponentKind.Rtx40MfgStandalone) is not null)
            return Task.FromResult(ComponentOperationResult.Fail("Universal MFG Unlocker já está ativo. Remova-o antes de instalar MFG Unlock."));
        return InstallMfgUnlockWithFilesAsync(game, cancellationToken); // w14/extras-fg hook (#279)
    }

    public Task<ComponentOperationResult> RemoveAsync(
        DetectedGame game,
        ManagedComponentKind component,
        CancellationToken cancellationToken = default)
        => RemoveCoreAsync(game, component, neuralSlidersFirst: true, cancellationToken);

    // r1 R5: neuralSlidersFirst is false once Neural Sliders' own removal has run, so the two never call each other again.
    private Task<ComponentOperationResult> RemoveCoreAsync(
        DetectedGame game,
        ManagedComponentKind component,
        bool neuralSlidersFirst,
        CancellationToken cancellationToken)
    {
        var guard = PatchTargetGuard(game) ?? LayerGuard(game, component); // w3/parity (#96)
        if (guard is not null) return Task.FromResult(guard);

        if (component == ManagedComponentKind.REFramework &&
            REFrameworkDeploymentService.IsGameEligible(game) &&
            _records.Find(game, ManagedComponentKind.ReShade) is not null)
        {
            return Task.FromResult(ComponentOperationResult.Fail(
                "Remove RHI-managed ReShade first. This RE Engine ReShade installation depends on RE Framework."));
        }

        if (component == ManagedComponentKind.ReShade)
        {
            var dependent = Enum.GetValues<ManagedComponentKind>()
                .Where(kind =>
                    LinuxComponentDependencyPolicy.ManagedDependenciesFor(game, kind).Contains(ManagedComponentKind.ReShade) &&
                    _records.Find(game, kind) is { } dependentRecord
                    // #355: standalone Luma runs without ReShade (ReShade is only its guest), so it does not hold ReShade's removal.
                    && !(kind == ManagedComponentKind.LumaFramework && LumaFrameworkDeploymentService.IsStandalone(dependentRecord)))
                .Select(kind => (ManagedComponentKind?)kind)
                .FirstOrDefault();
            if (dependent is { } dependentKind)
            {
                return Task.FromResult(ComponentOperationResult.Fail(
                    $"Remove RHI-managed {DisplayDependencyName(dependentKind)} first. ReShade removal is blocked while a managed ReShade add-on depends on it."));
            }
        }

        // #369 (upstream NeuralSlidersService.Uninstall in the method's removal): Neural Sliders goes first.
        if (neuralSlidersFirst && NeuralRenderingMethodKinds.Contains(component) && NeuralSlidersInstalled(game))
            return RemoveAfterNeuralSlidersAsync(game, component, cancellationToken);

        return Track(game, component, ComponentUpdateAction.Remove, () => component switch
        {
            ManagedComponentKind.ReShade => _reshade.RemoveAsync(game, cancellationToken),
            ManagedComponentKind.NeuralSliders when NeuralSliders is not null => NeuralSliders.RemoveAsync(game, cancellationToken), // #369
            ManagedComponentKind.BfiPresenter when BfiPresenter is not null => BfiPresenter.RemoveAsync(game, cancellationToken), // #360
            ManagedComponentKind.RenoDX => _renodx.RemoveAsync(game, cancellationToken),
            ManagedComponentKind.RenoDXUpgrade => _renodxUpgrade.RemoveAsync(game, cancellationToken),
            ManagedComponentKind.OptiScaler => RemoveOptiScalerForgettingIniChoicesAsync(game, cancellationToken), // #272
            ManagedComponentKind.ReLimiter => _relimiter.RemoveAsync(game, cancellationToken),
            ManagedComponentKind.DisplayCommander => _displayCommander.RemoveAsync(game, cancellationToken),
            ManagedComponentKind.MfgAdaUnlock => RemoveMfgUnlockAsync(game, cancellationToken), // w14/extras-fg hook (#279)
            ManagedComponentKind.Dlssg2030Unlock => _dlssg2030.RemoveAsync(game, cancellationToken),
            ManagedComponentKind.DlssEnablerStandalone => _dlssEnablerStandalone.RemoveAsync(game, cancellationToken),
            ManagedComponentKind.Rtx40MfgStandalone => _rtx40Mfg.RemoveAsync(game, cancellationToken),
            ManagedComponentKind.RtxEncore when _rtxEncore is not null => _rtxEncore.RemoveAsync(game, cancellationToken),
            ManagedComponentKind.Dlss5Feeder => _dlss5Feeder.RemoveAsync(game, cancellationToken),
            ManagedComponentKind.Dlss5Dx11Bridge => RemoveBridgeWithDlss5ToolAsync(game, cancellationToken), // w14/nr-2 (#317): its DLSS5 Tool too
            ManagedComponentKind.ShortFuse => _shortFuse.RemoveAsync(game, cancellationToken),
            ManagedComponentKind.DofFix => _dofFix.RemoveAsync(game, cancellationToken),
            ManagedComponentKind.REFramework => _reFramework.RemoveAsync(game, cancellationToken),
            ManagedComponentKind.LumaFramework => _lumaFramework.RemoveAsync(game, cancellationToken),
            // w7 lane rows: removals (one arm each)
            // w7/smalls rows
            // w7/reshade rows
            // w7/shader-sets rows
            // w7/nvapi-launch rows
            // w7/dxvk-hdr rows
            ManagedComponentKind.DxvkHdr when _dxvkHdr is not null => _dxvkHdr.RemoveAsync(game, cancellationToken),
            // w10 lane rows: removals (one arm each)
            // w10/dlss-presets rows
            // w10/archives rows
            // w10/journal-holds rows
            // w11 lane rows: removals (one arm each)
            // w11/download-idle rows
            // w11/nr-gpu rows
            // w11/nightly-switch rows
            // w11/nr-check rows
            // w12 lane rows: removals (one arm each)
            // w12/mfg rows
            // w12/shaders rows
            // w12/update-all rows
            // w12/github-cache rows
            // w12/luma rows
            // w12/epic rows
            // w12/nr-logs rows
            // w12/pins rows
            // w12/hdr-wsi rows
            // w14/nr rows
            ManagedComponentKind.GitcUplift when GitcUplift is not null => GitcUplift.RemoveAsync(game, cancellationToken), // #274
            // w14/nr-2 rows
            ManagedComponentKind.Dlss5Tool when Dlss5Tool is not null => Dlss5Tool.RemoveAsync(game, cancellationToken), // #317
            ManagedComponentKind.Hsf when Hsf is not null => Hsf.RemoveAsync(game, cancellationToken), // w14 final review M1 (#277)
            ManagedComponentKind.Gyro4All when Gyro4All is not null => Gyro4All.RemoveAsync(game, cancellationToken), // #365
            ManagedComponentKind.Urti when Urti is not null => Urti.RemoveAsync(game, cancellationToken), // #367
            ManagedComponentKind.Crcgi when Crcgi is not null => Crcgi.RemoveAsync(game, cancellationToken), // #367
            ManagedComponentKind.CustomDll when CustomDlls is not null => CustomDlls.RemoveAllAsync(game, cancellationToken), // #348
            _ => Task.FromResult(ComponentOperationResult.Fail($"{component} removal is not available yet."))
        });
    }

    private async Task<ComponentOperationResult> RemoveAfterNeuralSlidersAsync(DetectedGame game, ManagedComponentKind method, CancellationToken cancellationToken)
    {
        var first = await Track(game, ManagedComponentKind.NeuralSliders, ComponentUpdateAction.Remove,
            async () => await RemoveNeuralSlidersBeforeMethodAsync(game, method, cancellationToken).ConfigureAwait(false)
                        ?? ComponentOperationResult.Ok(NeuralSlidersDisplayName)).ConfigureAwait(false);
        if (!first.Success) return first;
        return await RemoveCoreAsync(game, method, neuralSlidersFirst: false, cancellationToken).ConfigureAwait(false);
    }

    // w3/journal (#159): RE Framework ⚙ "Delete _storage_ folder", behind the patch-target guard.
    public Task<ComponentOperationResult> DeleteReFrameworkStorageFolderAsync(DetectedGame game, CancellationToken cancellationToken = default)
    {
        var guard = PatchTargetGuard(game);
        return guard is null
            ? _reFramework.DeleteStorageFolderAsync(game, cancellationToken)
            : Task.FromResult(guard);
    }

    // w5/ini-presets hook (#182 review 9): the RenoDX ⚙ UE-Extended switch is a RenoDX update carrying the choice, guarded
    // and tracked like Update; the choice is saved only by that update's own stamped record.
    public Task<ComponentOperationResult> UpdateRenoDxUeExtendedAsync(DetectedGame game, IReadOnlyList<string> indexedFiles, bool on, CancellationToken cancellationToken = default)
    {
        var guard = PatchTargetGuard(game) ?? LayerGuard(game, ManagedComponentKind.RenoDX) ?? AddonOffGuard(game, ManagedComponentKind.RenoDX);
        if (guard is not null) return Task.FromResult(guard);
        return Track(game, ManagedComponentKind.RenoDX, ComponentUpdateAction.Update,
            () => _renodx.UpdateAsync(game, indexedFiles, cancellationToken, on ? "on" : "off"));
    }
}
