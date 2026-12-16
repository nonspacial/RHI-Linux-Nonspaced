using RHI.Core.Models;

namespace RHI.Platform.Linux.Deployment;

/// <summary>w12/luma (#245): what the selected game's Luma row asks about a Luma mod the wiki lists only on Nexus Mods.</summary>
public sealed partial class LinuxManagedComponentService
{
    /// <summary>#286: RHI's RenoDX on <paramref name="game"/> carries the Source engine mod's setup (its -insecure is RHI's).</summary>
    public bool RenoDxHasSourceSetup(DetectedGame game)
        => _records.Find(game, ManagedComponentKind.RenoDX)?.Metadata.ContainsKey(RenoDxDeploymentService.SourceSetupMetadataKey) == true;

    /// <summary>
    /// Sol r2 S7 / r3 S11: who owns the Source mod's <c>-insecure</c> in the game's launch options. <see cref="Pending"/>: RHI
    /// was about to add it (it was not there) and may have crashed in between; the next install, update or removal resolves
    /// it from the launch options. Removal takes the argument out only when it is <see cref="Added"/>.
    /// </summary>
    public enum SourceLaunchArgState { None, Pending, Added }

    /// <summary>The marker on RenoDX's record (kept across updates); <see cref="SourceLaunchArgState.None"/> without one.</summary>
    public SourceLaunchArgState RenoDxSourceLaunchArg(DetectedGame game)
        => _records.Find(game, ManagedComponentKind.RenoDX)?.Metadata.GetValueOrDefault(RenoDxDeploymentService.SourceLaunchArgMetadataKey) switch
        {
            "1" => SourceLaunchArgState.Added,
            "pending" => SourceLaunchArgState.Pending,
            _ => SourceLaunchArgState.None,
        };

    /// <summary>Writes the marker on RenoDX's record (none removes it); nothing without a record.</summary>
    public void SetRenoDxSourceLaunchArg(DetectedGame game, SourceLaunchArgState state)
    {
        if (_records.Find(game, ManagedComponentKind.RenoDX) is not { } record) return;
        if (state == SourceLaunchArgState.None) record.Metadata.Remove(RenoDxDeploymentService.SourceLaunchArgMetadataKey);
        else record.Metadata[RenoDxDeploymentService.SourceLaunchArgMetadataKey] = state == SourceLaunchArgState.Added ? "1" : "pending";
        _records.Upsert(record);
    }

    /// <summary>
    /// The game's Nexus-only Luma mod page with Nexus's answer when RHI installed it (null: the mod is not Nexus-only).
    /// </summary>
    public Task<LumaNexusPage?> AskNexusAboutLumaAsync(DetectedGame game, CancellationToken cancellationToken = default)
        => _lumaFramework.NexusPageAsync(game, cancellationToken);

    /// <summary>#355: "Write peak brightness to all games", Luma's part (the shared batch counts it with RenoDX's).</summary>
    public Task<IniBatchResult> LumaPeakNitsToAllAsync(IReadOnlyList<DetectedGame> games, int nits, CancellationToken cancellationToken = default)
        => _lumaFramework.PeakNitsToAllAsync(games, nits, cancellationToken);

    /// <summary>#355: the games "Write peak brightness to all games" writes Luma's value into (where RHI installed Luma).</summary>
    public IReadOnlyList<DetectedGame> LumaWriteTargets(IReadOnlyList<DetectedGame> games) => _lumaFramework.WriteTargets(games, standaloneOnly: false);

    /// <summary>#355: Settings › Luma › Write key to all Luma games.</summary>
    public Task<IniBatchResult> LumaMenuKeyToAllAsync(IReadOnlyList<DetectedGame> games, int key, CancellationToken cancellationToken = default)
        => _lumaFramework.MenuKeyToAllAsync(games, key, cancellationToken);

    /// <summary>
    /// #355 / r1 C6 (upstream <c>EnsureLumaSettingsCard</c>): Settings shows the Luma card when the manifest says Luma's
    /// standalone builds are out (<see cref="LumaStandaloneOffered"/>) or a game has RHI's standalone Luma.
    /// </summary>
    public bool AnyStandaloneLuma() => LumaStandaloneOffered
        || _records.All().Any(record => record.Component == ManagedComponentKind.LumaFramework && LumaFrameworkDeploymentService.IsStandalone(record));

    /// <summary>r1 C6: the manifest's <c>featureFlags.lumaStandalone</c>, read at start (<see cref="RefreshLumaStandaloneFlagAsync"/>).</summary>
    public bool LumaStandaloneOffered { get; set; }

    /// <summary>r1 C6: reads the manifest's flag (fail-closed: unreadable = off).</summary>
    public async Task RefreshLumaStandaloneFlagAsync(UpstreamRhiManifestService manifest, CancellationToken cancellationToken = default)
    {
        try { LumaStandaloneOffered = await manifest.FetchLumaStandaloneFlagAsync(cancellationToken).ConfigureAwait(false); }
        // An unreachable manifest is the scan's to report (its manifest step says so); the flag just stays off.
        catch (Exception ex) when (ex is InvalidDataException or HttpRequestException) { _ = ex; }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            RHI.Core.Services.AppLog.Warn("luma", "The manifest's lumaStandalone flag could not be read; the Luma card shows once a game has standalone Luma", ex);
        }
    }

    /// <summary>#356: the Discord thread of the game's Luma mod when the wiki shares it on Discord only, else null.</summary>
    public Task<string?> AskDiscordAboutLumaAsync(DetectedGame game, CancellationToken cancellationToken = default)
        => _lumaFramework.DiscordPageAsync(game, cancellationToken);
}
