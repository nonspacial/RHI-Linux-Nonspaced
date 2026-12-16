using RHI.Core.Models;

namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// w14/extras-fg (#278): Universal MFG Unlocker follows OptiScaler. After RHI installs OptiScaler Nightly, F5 DLSSNR or
/// DLSS NR, a proxy install of the mod moves into OptiScaler's plugins folder; before RHI removes OptiScaler, a plugin
/// install moves back beside the game. Either move's outcome is added to OptiScaler's own message; a move that cannot be
/// made never turns OptiScaler's result into a failure.
/// </summary>
public sealed partial class LinuxManagedComponentService
{
    private async Task<ComponentOperationResult> MovingUniversalMfgIntoOptiScalerAsync(
        DetectedGame game, Task<ComponentOperationResult> install, CancellationToken cancellationToken)
    {
        var result = await install.ConfigureAwait(false);
        if (!result.Success || _rtx40Mfg is null) return result;
        var moved = await _rtx40Mfg.MoveIntoOptiScalerAsync(game, cancellationToken).ConfigureAwait(false);
        return moved is null ? result : result with { Message = result.Message + moved };
    }

    private async Task<ComponentOperationResult> RemoveOptiScalerMovingUniversalMfgAsync(DetectedGame game, CancellationToken cancellationToken)
    {
        // S11 (#341): OptiScaler's own checks before the plugin is moved out (a committed move of its own), so a refused
        // removal leaves the plugin where it is and an uninstall's dry run, stopped at the first write, sees the refusal.
        if (_rtx40Mfg is not null && _optiscaler.GetRecord(game) is not null
            && await _optiscaler.RemovalRefusalAsync(game, cancellationToken).ConfigureAwait(false) is { } refused)
            return ComponentOperationResult.Fail(refused);
        var moved = _rtx40Mfg is null || _optiscaler.GetRecord(game) is null ? null : await _rtx40Mfg.MoveOutOfOptiScalerAsync(game, cancellationToken).ConfigureAwait(false);
        var result = await _optiscaler.RemoveAsync(game, cancellationToken).ConfigureAwait(false);
        return moved is null ? result : result with { Message = result.Message + moved };
    }

    /// <summary>Universal MFG Unlocker's ⚙ facts for the game (#278).</summary>
    public UniversalMfgStatus? UniversalMfgStatus(DetectedGame game) => _rtx40Mfg?.Status(game);

    /// <summary>#362: the ⚙'s RTX Hair facts (null while RHI's Universal MFG Unlocker is not installed).</summary>
    public Rtx40MfgStandaloneDeploymentService.RtxHairStatus? UniversalMfgRtxHair(DetectedGame game) => _rtx40Mfg?.ReadRtxHairStatus(game);

    /// <summary>#362: RTX Hair On/Off in RTXMFG.RtxHair.ini beside the exe, journaled on the mod's record.</summary>
    public ComponentOperationResult SetUniversalMfgRtxHair(DetectedGame game, bool on)
    {
        if (PatchTargetGuard(game) is { } guard) return guard;
        if (_records.Find(game, ManagedComponentKind.Rtx40MfgStandalone) is not { BinaryDirectory.Length: > 0 } record)
            return ComponentOperationResult.Fail(ComponentSettingsFile.NotInstalledPrefix + Rtx40MfgStandaloneDeploymentService.DisplayName);
        var folder = record.BinaryDirectory;
        return Task.Run(() => ComponentSettingsFile.WriteAsync(_rtx40Mfg.Journal, _records, game, ManagedComponentKind.Rtx40MfgStandalone,
            Rtx40MfgStandaloneDeploymentService.DisplayName, Path.Combine(folder, Rtx40MfgStandaloneDeploymentService.RtxHairIniName),
            () => Rtx40MfgStandaloneDeploymentService.WriteRtxHairOn(folder, on))).GetAwaiter().GetResult();
    }

    /// <summary>Whether installing Universal MFG Unlocker now would put it in OptiScaler's plugins folder (#278).</summary>
    public bool UniversalMfgWouldBePlugin(DetectedGame game) => _rtx40Mfg?.WouldInstallAsPlugin(game) == true;

    /// <summary>
    /// Whether installing Universal MFG Unlocker now warrants upstream's ReShade warning (#278): it would go beside the game
    /// (not into OptiScaler), ReShade is there (RHI's or the user's) and the game is not Vulkan (ReShade's Vulkan layer).
    /// </summary>
    /// <param name="alsoInstalled">Components that will be in the game first (a Tune plan's earlier steps, w15/tune S20):
    /// ReShade, or an add-on that brings it, counts as ReShade being there.</param>
    public bool UniversalMfgNeedsReShadeWarning(DetectedGame game, IReadOnlyCollection<ManagedComponentKind>? alsoInstalled = null)
    {
        if (UniversalMfgWouldBePlugin(game) || game.EffectiveGraphicsApi == GraphicsApi.Vulkan) return false;
        if (_records.Find(game, ManagedComponentKind.ReShade) is not null) return true;
        if (alsoInstalled?.Any(BringsReShade) == true) return true;
        var binaryDir = Rtx40MfgStandaloneDeploymentService.ResolveBinaryDirectory(game);
        return binaryDir is not null && GitHubReShadeAddonDeploymentService.HasReShade(binaryDir);
    }
}
