using RHI.Core.Models;

namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// w14/extras-fg (#279): MFG Unlock's Intel XeSS files around its add-on (<see cref="MfgUnlockFiles"/>): placed after an
/// install or update, put back before a removal, and planned by the update check for an install from before.
/// </summary>
public sealed partial class LinuxManagedComponentService
{
    /// <summary>MFG Unlock's XeSS files (null: none are placed, as in tests that predate #279).</summary>
    public MfgUnlockFiles? MfgUnlockFiles { get; set; }

    /// <summary>#362 (upstream 2.9.5): MFG Unlock 1.10 supports 64-bit games only.</summary>
    public const string MfgUnlockNeeds64BitMessage = "MFG Unlock works in 64-bit games only, so it was not installed.";

    /// <summary>#362: refuses MFG Unlock in a 32-bit game before anything (ReShade first included) is installed.</summary>
    private static ComponentOperationResult? MfgUnlockBitnessGuard(DetectedGame game, ManagedComponentKind component)
        => component == ManagedComponentKind.MfgAdaUnlock && RHI.Core.Services.GameArchitecture.Of(game) == RHI.Core.Models.PeArchitecture.X86
            ? ComponentOperationResult.Fail(MfgUnlockNeeds64BitMessage)
            : null;

    /// <summary>#348: the user's own DLLs (set by the composition, as MFG Unlock's files); their removal for Remove from RHI.</summary>
    public CustomDllDeploymentService? CustomDlls { get; set; }

    private async Task<ComponentOperationResult> InstallMfgUnlockWithFilesAsync(DetectedGame game, CancellationToken cancellationToken)
    {
        var result = await _mfgAdaUnlock.InstallAsync(game, cancellationToken).ConfigureAwait(false);
        if (!result.Success || MfgUnlockFiles is null) return result;
        return result with { Message = result.Message + await MfgUnlockFiles.PlaceAsync(game, cancellationToken).ConfigureAwait(false) };
    }

    private async Task<ComponentOperationResult> UpdateMfgUnlockAsync(DetectedGame game, CancellationToken cancellationToken)
    {
        var result = await _mfgAdaUnlock.UpdateAsync(game, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!result.Success || MfgUnlockFiles is null) return result;
        return result with { Message = result.Message + await MfgUnlockFiles.PlaceAsync(game, cancellationToken).ConfigureAwait(false) };
    }

    private async Task<ManagedUpdateCheck> CheckMfgUnlockUpdateAsync(DetectedGame game, CancellationToken cancellationToken)
    {
        var check = await _mfgAdaUnlock.CheckUpdateAsync(game, cancellationToken: cancellationToken).ConfigureAwait(false);
        return check is { Managed: true, UpdateAvailable: false, CouldNotCheck: false }
               && MfgUnlockFiles is { } files && _records.Find(game, ManagedComponentKind.MfgAdaUnlock) is { } record && files.NeedsFiles(record)
            ? check with { UpdateAvailable = true, Message = MfgUnlockFiles.DueMessage }
            : check;
    }

    private async Task<ComponentOperationResult> RemoveMfgUnlockAsync(DetectedGame game, CancellationToken cancellationToken)
    {
        var notes = "";
        // S11 (#341): the add-on's own checks first, so a refusal comes before the XeSS files are put back (and an
        // uninstall's dry run, stopped at the first write, sees it).
        if (await _mfgAdaUnlock.RemovalRefusalAsync(game, cancellationToken).ConfigureAwait(false) is { } refused)
            return ComponentOperationResult.Fail(refused);
        if (MfgUnlockFiles is not null)
        {
            var (refusal, restored) = await MfgUnlockFiles.RestoreAsync(game, cancellationToken).ConfigureAwait(false);
            if (refusal is not null) return ComponentOperationResult.Fail(refusal);
            notes = restored;
        }
        var result = await _mfgAdaUnlock.RemoveAsync(game, cancellationToken).ConfigureAwait(false);
        return notes.Length == 0 ? result : result with { Message = result.Message + notes };
    }

    /// <summary>MFG Unlock's Intel files in <paramref name="binaryDirectory"/> (the ⚙'s status line); empty without the service.</summary>
    public IReadOnlyList<MfgUnlockXessFile> MfgUnlockXessState(string binaryDirectory)
        => MfgUnlockFiles?.State(binaryDirectory) ?? [];

    /// <summary>
    /// w14 final review M5: the ⚙'s Frame generation method in MFGAdaUnlock.ini, one journaled operation on MFG Unlock's
    /// record (a file it creates is listed, so removal takes it while unchanged). Refused while RHI's MFG Unlock is not
    /// installed or the game has no confirmed patch target.
    /// </summary>
    public Task<ComponentOperationResult> SetMfgUnlockMethodAsync(DetectedGame game, MfgUnlockMethod method, CancellationToken cancellationToken = default)
        => WriteMfgUnlockIniAsync(game, directory => MfgUnlockIni.WriteMethod(directory, method), cancellationToken);

    /// <summary>w14 final review M5: the ⚙'s DLSS-SR input in MFGAdaUnlock.ini (as <see cref="SetMfgUnlockMethodAsync"/>).</summary>
    public Task<ComponentOperationResult> SetMfgUnlockDlssSrAsync(DetectedGame game, bool on, CancellationToken cancellationToken = default)
        => WriteMfgUnlockIniAsync(game, directory => MfgUnlockIni.WriteDlssSr(directory, on), cancellationToken);

    /// <summary>#362 (upstream 2.9.5, MFG Unlock 1.10.0): the ⚙'s Add frame generation in MFGAdaUnlock.ini.</summary>
    public Task<ComponentOperationResult> SetMfgUnlockAddFrameGenerationAsync(DetectedGame game, bool on, CancellationToken cancellationToken = default)
        => WriteMfgUnlockIniAsync(game, directory => MfgUnlockIni.WriteAddFrameGeneration(directory, on), cancellationToken);

    private Task<ComponentOperationResult> WriteMfgUnlockIniAsync(DetectedGame game, Action<string> write, CancellationToken cancellationToken)
    {
        if (PatchTargetGuard(game) is { } guard) return Task.FromResult(guard);
        if (_records.Find(game, ManagedComponentKind.MfgAdaUnlock) is not { } record || string.IsNullOrWhiteSpace(record.BinaryDirectory))
            return Task.FromResult(ComponentOperationResult.Fail(ComponentSettingsFile.NotInstalledPrefix + "MFG Unlock"));
        var directory = record.BinaryDirectory;
        return ComponentSettingsFile.WriteAsync(MfgUnlockFiles?.Journal, _records, game, ManagedComponentKind.MfgAdaUnlock, "MFG Unlock",
            MfgUnlockIni.PathIn(directory), () => write(directory), cancellationToken);
    }

    /// <summary>RHI's MFG Unlock record for the game, or null.</summary>
    public LinuxDeploymentRecord? GetMfgUnlockRecord(DetectedGame game) => _records.Find(game, ManagedComponentKind.MfgAdaUnlock);
}
