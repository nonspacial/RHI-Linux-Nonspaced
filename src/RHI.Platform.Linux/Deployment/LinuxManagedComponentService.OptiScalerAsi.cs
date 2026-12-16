using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Persistence;

namespace RHI.Platform.Linux.Deployment;

// w15/nr-optiscaler (#370, upstream 2.9.6.4 110ea974 MainViewModel.OptiScalerAsi): "Load as ASI" in OptiScaler's ⚙. On
// renames OptiScaler to OptiScaler.asi so an ASI loader loads it, which leaves names like dxgi.dll free for ReShade or other
// mods. On Linux the .asi takes no Wine override: the rename drops OptiScaler's DLL override and the ASI loader's own DLL
// (winmm.dll, version.dll, …) keeps its override. Installs and updates keep the name; the DLL name is locked while it is on.
public sealed partial class LinuxManagedComponentService
{
    /// <summary>The DLL name is locked while Load as ASI is on (PT-BR presentation pair); the file name follows.</summary>
    public const string OptiScalerAsiLocksNamePrefix =
        "OptiScaler is loaded as an ASI for this game; turn off Load as ASI in OptiScaler's ⚙ to choose a DLL name. File: ";

    /// <summary>Fixed text before the name after On renamed (or will install) OptiScaler (PT-BR presentation pair).</summary>
    public const string OptiScalerAsiOnPrefix = "OptiScaler is now: ";

    /// <summary>On while OptiScaler is not installed: only the setting is saved (PT-BR presentation pair).</summary>
    public const string OptiScalerAsiSavedMessage = "Saved. OptiScaler will be installed as OptiScaler.asi.";

    /// <summary>Fixed text before the name after Off renamed OptiScaler back (PT-BR presentation pair).</summary>
    public const string OptiScalerAsiOffPrefix = "OptiScaler is back to: ";

    /// <summary>Off while OptiScaler is not installed (PT-BR presentation pair).</summary>
    public const string OptiScalerAsiOffSavedMessage = "Saved. OptiScaler will be installed under its normal DLL name.";

    /// <summary>
    /// Appended when the game has no ASI loader RHI installed (upstream's warning; PT-BR presentation pair). r1 R6: RHI knows
    /// only the loaders it installed (its ASI Loader, also one adopted from a mod, and ShortFuse's), so it says so.
    /// </summary>
    public const string OptiScalerAsiNoLoaderNote =
        " RHI didn't find an ASI loader it installed in this game, so OptiScaler won't load until one is there (ASI Loader in Extras, or your own).";

    /// <summary>Appended when ReShade is loaded as an ASI too (upstream's note; PT-BR presentation pair).</summary>
    public const string OptiScalerAsiReShadeAsiNote =
        " ReShade is also loaded as ASI. If OptiScaler or ReShade misbehaves, turn one of them back to a DLL name.";

    /// <summary>
    /// r1 R2: the per-game DLL-name file can't be read or written, so neither the rename nor the choice was made (PT-BR
    /// presentation pair); the exception goes to rhi.log.
    /// </summary>
    public const string DllNameChoicesUnavailableMessage =
        "RHI could not read or save this game's DLL names, so nothing was renamed or saved. rhi.log says why.";

    /// <summary>The per-game DLL-name file is not wired (a service built without ReShade; PT-BR presentation pair).</summary>
    public const string OptiScalerAsiUnavailableMessage = "Load as ASI could not be saved: RHI's DLL name settings are not available.";

    /// <summary>Whether OptiScaler's "Load as ASI" is on for <paramref name="game"/>.</summary>
    public bool OptiScalerAsiMode(DetectedGame game) => _reshade?.DllNames.GetOptiScalerAsi(game) == true;

    /// <summary>
    /// Whether <paramref name="game"/> has an ASI loader to load <c>OptiScaler.asi</c>: RHI's ASI Loader (Extras, also one
    /// adopted from a mod) or ShortFuse's, which brings Ultimate ASI Loader.
    /// </summary>
    public bool HasAsiLoader(DetectedGame game)
        => _records.Find(game, ManagedComponentKind.UltimateAsiLoader) is not null
           || _records.Find(game, ManagedComponentKind.ShortFuse) is not null;

    /// <summary>
    /// Turns OptiScaler's "Load as ASI" on or off for <paramref name="game"/>. An installed OptiScaler is renamed in place first
    /// (to <c>OptiScaler.asi</c>, or back to the saved DLL name or the automatic one) in one journaled operation with its Wine
    /// override and record (<see cref="ProxyRename"/>: the DLL override goes with the old name, the .asi gets none), and the
    /// setting is saved in the same write; a refused or failed rename leaves the setting as it was. Without an installed
    /// OptiScaler only the setting is saved. The result warns when the game has no ASI loader.
    /// </summary>
    public async Task<ComponentOperationResult> SetOptiScalerAsiModeAsync(DetectedGame game, bool on, CancellationToken cancellationToken = default)
    {
        if (InstallGuard(game) is { } guard) return guard;
        if (_reshade is not { } reShade) return ComponentOperationResult.Fail(OptiScalerAsiUnavailableMessage);
        var notes = on ? AsiNotes(game) : "";
        var record = _records.Find(game, ManagedComponentKind.OptiScaler);
        try
        {
            if (record is null)
            {
                reShade.DllNames.SetOptiScalerAsi(game, on);
                return ComponentOperationResult.Ok((on ? OptiScalerAsiSavedMessage : OptiScalerAsiOffSavedMessage) + notes);
            }
            if (_optiscaler.RenameBlocker(game) is { } blocked) return ComponentOperationResult.Fail(blocked);
            var installed = OptiScalerDeploymentService.GetProxyName(record);
            var target = on ? OptiScalerDeploymentService.AsiName : OptiScalerNameAfterAsi(game);
            var landed = (on ? OptiScalerAsiOnPrefix : OptiScalerAsiOffPrefix) + target;
            if (target.Equals(installed, StringComparison.OrdinalIgnoreCase))
            {
                reShade.DllNames.SetOptiScalerAsi(game, on);
                return ComponentOperationResult.Ok(landed + notes);
            }
            var staged = reShade.DllNames.StageChoices(game, choices => choices.OptiScalerAsi = on ? true : null);
            var result = await _optiscaler.RenameProxyAsync(game, target, staged, cancellationToken).ConfigureAwait(false);
            if (!result.Success) return result;
            var renamedLine = ProxyRename.RenamedPrefix + $"{installed} → {target}";
            var kept = result.Message.StartsWith(renamedLine, StringComparison.Ordinal) ? result.Message[renamedLine.Length..] : "";
            return result with { Message = landed + kept + notes };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonStoreUnavailableException or ArgumentException)
        {
            // r1 R2: a fixed sentence for the ⚙ and rhi-cli; the exception (its path and reason) goes to rhi.log.
            AppLog.Warn("dll-names", "OptiScaler Load as ASI: the game's DLL names could not be read or saved", ex);
            return ComponentOperationResult.Fail(DllNameChoicesUnavailableMessage);
        }
    }

    // Off: the saved DLL name while it is still free, else the automatic one (upstream: the default, else the first free name).
    private string OptiScalerNameAfterAsi(DetectedGame game)
        => _reshade?.DllNames.GetOptiScaler(game) is { } chosen && OptiScalerProxyNamesFor(game).Contains(chosen, StringComparer.OrdinalIgnoreCase)
            ? chosen
            : OptiScalerAutomaticProxyName(game);

    private string AsiNotes(DetectedGame game)
        => !HasAsiLoader(game) ? OptiScalerAsiNoLoaderNote
            : _reshade?.GetAsiMode(game) == true ? OptiScalerAsiReShadeAsiNote
            : "";
}
