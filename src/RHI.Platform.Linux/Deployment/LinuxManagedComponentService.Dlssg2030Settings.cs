using RHI.Core.Models;

namespace RHI.Platform.Linux.Deployment;

/// <summary>w14/extras-fg (#281): 20/30 FG Unlock's ⚙ reads and writes the installed <c>dlssg_sm86.ini</c>.</summary>
public sealed partial class LinuxManagedComponentService
{
    public IReadOnlyList<string>? Dlssg2030IniLines(DetectedGame game) => _dlssg2030.InstalledIniLines(game);

    /// <summary>Writes one setting (the refusal, or null). Refused for a game without a confirmed patch target.</summary>
    public string? SetDlssg2030IniSetting(DetectedGame game, Dlssg2030Setting setting, int index)
        => PatchTargetGuard(game)?.Message ?? _dlssg2030.SetIniSetting(game, setting, index);

    /// <summary>
    /// w14 final review M5: one RTX Encore ⚙ setting in rtx-encore.jsonc, one journaled operation on RTX Encore's record
    /// (a file it creates is listed, so removal takes it while unchanged). Refused while RHI's RTX Encore is not installed
    /// or the game has no confirmed patch target. Sol r3 S15: asynchronous — it waits its turn behind RTX Encore's other
    /// changes (the Intel change waits for Intel's SDK) without holding the caller.
    /// </summary>
    public Task<ComponentOperationResult> SetRtxEncoreSettingAsync(DetectedGame game, string section, string key, string value)
        => PatchTargetGuard(game) is { } refused ? Task.FromResult(refused)
           : _rtxEncore is null
               ? Task.FromResult(ComponentOperationResult.Fail(ComponentSettingsFile.NotInstalledPrefix + RtxEncoreDeploymentService.DisplayName))
               : _rtxEncore.SetConfigValueAsync(game, section, key, value);

    /// <summary>w14 final review M5: <see cref="SetMfgUnlockMethodAsync"/> for the ⚙ rows, which save synchronously.</summary>
    public ComponentOperationResult SetMfgUnlockMethod(DetectedGame game, MfgUnlockMethod method)
        => Task.Run(() => SetMfgUnlockMethodAsync(game, method)).GetAwaiter().GetResult();

    /// <summary>w14 final review M5: <see cref="SetMfgUnlockDlssSrAsync"/> for the ⚙ rows, which save synchronously.</summary>
    public ComponentOperationResult SetMfgUnlockDlssSr(DetectedGame game, bool on)
        => Task.Run(() => SetMfgUnlockDlssSrAsync(game, on)).GetAwaiter().GetResult();

    /// <summary>#362: <see cref="SetMfgUnlockAddFrameGenerationAsync"/> for the ⚙ rows, which save synchronously.</summary>
    public ComponentOperationResult SetMfgUnlockAddFrameGeneration(DetectedGame game, bool on)
        => Task.Run(() => SetMfgUnlockAddFrameGenerationAsync(game, on)).GetAwaiter().GetResult();

    /// <summary>#362: <c>dlss-enabler.ini</c> beside RHI's DLSS Enabler (its defaults when not there yet), or null when not installed.</summary>
    public string? DlssEnablerSettingsText(DetectedGame game)
    {
        if (_records.Find(game, ManagedComponentKind.DlssEnablerStandalone) is not { BinaryDirectory.Length: > 0 } record) return null;
        try { return DlssEnablerConfig.ReadOrDefault(record.BinaryDirectory); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            RHI.Core.Services.AppLog.Warn("dlss-enabler", "Could not read dlss-enabler.ini", ex);
            return null;
        }
    }

    /// <summary>
    /// #362 (upstream 2.9.5): one DLSS Enabler ⚙ setting in <c>dlss-enabler.ini</c>, one journaled operation on its record;
    /// the file is created from DLSS Enabler's defaults the first time (listed, so removal takes it while unchanged).
    /// </summary>
    public ComponentOperationResult SetDlssEnablerSetting(DetectedGame game, string section, string key, string value)
    {
        if (PatchTargetGuard(game) is { } guard) return guard;
        if (_records.Find(game, ManagedComponentKind.DlssEnablerStandalone) is not { BinaryDirectory.Length: > 0 } record)
            return ComponentOperationResult.Fail(ComponentSettingsFile.NotInstalledPrefix + "DLSS Enabler");
        var folder = record.BinaryDirectory;
        return Task.Run(() => ComponentSettingsFile.WriteAsync(_dlssEnablerStandalone.Journal, _records, game, ManagedComponentKind.DlssEnablerStandalone, "DLSS Enabler",
            DlssEnablerConfig.PathIn(folder), () => DlssEnablerConfig.Set(folder, section, key, value))).GetAwaiter().GetResult();
    }

    /// <summary>#280: rtx-encore.jsonc beside RHI's RTX Encore, or null.</summary>
    public string? RtxEncoreConfigPath(DetectedGame game) => _rtxEncore?.ConfigPath(game);

    /// <summary>#280: RTX Encore's Intel XeSS files, or null.</summary>
    public RtxEncoreXessStatus? RtxEncoreXessStatus(DetectedGame game) => _rtxEncore?.XessStatus(game);
}
