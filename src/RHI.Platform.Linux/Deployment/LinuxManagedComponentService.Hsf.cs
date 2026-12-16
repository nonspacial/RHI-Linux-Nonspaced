using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Hdr;

namespace RHI.Platform.Linux.Deployment;

// w14/extras-addons (#277): HSF frame generation, through the same guards and update history as every component.
public sealed partial class LinuxManagedComponentService
{
    /// <summary>The HSF service (AppComposition); null in builds and tests constructed without it.</summary>
    public HsfDeploymentService? Hsf { get; set; }

    /// <summary>The host's NVIDIA card generation (#277: Universal MFG Unlocker is offered with HSF on RTX 20/30/40). Test seam.</summary>
    public Func<RtxGeneration> GpuGeneration { get; set; } = () => NvidiaGpuProbe.Read().Generation;

    public Task<ComponentOperationResult> InstallHsfAsync(DetectedGame game, bool launchpadOn, CancellationToken cancellationToken = default)
        => (InstallGuard(game) ?? ConflictGuard(game, ManagedComponentKind.Hsf)) is { } guard ? Task.FromResult(guard) // #364
            : Hsf is null ? Task.FromResult(ComponentOperationResult.Fail(HsfDeploymentService.NotInstalledMessage))
            : Track(game, ManagedComponentKind.Hsf, ComponentUpdateAction.Install, () => Hsf.InstallAsync(game, launchpadOn, cancellationToken));

    public Task<ComponentOperationResult> RemoveHsfAsync(DetectedGame game, CancellationToken cancellationToken = default)
        => PatchTargetGuard(game) is { } guard ? Task.FromResult(guard)
            : Hsf is null ? Task.FromResult(ComponentOperationResult.Fail(HsfDeploymentService.NotInstalledMessage))
            : Track(game, ManagedComponentKind.Hsf, ComponentUpdateAction.Remove, () => Hsf.RemoveAsync(game, cancellationToken));

    public Task<ComponentOperationResult> UpdateHsfAsync(DetectedGame game, CancellationToken cancellationToken = default)
        => PatchTargetGuard(game) is { } guard ? Task.FromResult(guard)
            : Hsf is null ? Task.FromResult(ComponentOperationResult.Fail(HsfDeploymentService.NotInstalledMessage))
            : Track(game, ManagedComponentKind.Hsf, ComponentUpdateAction.Update, () => Hsf.UpdateAsync(game, cancellationToken));

    /// <summary>The ⚙'s Launchpad switch and DirectX 12 mode, behind the patch-target guard (no history entry).</summary>
    public Task<ComponentOperationResult> SetHsfLaunchpadAsync(DetectedGame game, bool on, CancellationToken cancellationToken = default)
        => PatchTargetGuard(game) is { } guard ? Task.FromResult(guard)
            : Hsf is null ? Task.FromResult(ComponentOperationResult.Fail(HsfDeploymentService.NotInstalledMessage))
            : Hsf.SetLaunchpadAsync(game, on, cancellationToken);

    public Task<ComponentOperationResult> SetHsfRouteAsync(DetectedGame game, HsfRoute route, CancellationToken cancellationToken = default)
        => PatchTargetGuard(game) is { } guard ? Task.FromResult(guard)
            : Hsf is null ? Task.FromResult(ComponentOperationResult.Fail(HsfDeploymentService.NotInstalledMessage))
            : Hsf.SetRouteAsync(game, route, cancellationToken);


    /// <summary>#361: HSF's ⚙ — engine (DLSS-G / XeMFG) and keys, journaled on HSF's record.</summary>
    public Task<ComponentOperationResult> SetHsfEngineAsync(DetectedGame game, string engine, CancellationToken cancellationToken = default)
        => PatchTargetGuard(game) is { } guard ? Task.FromResult(guard)
            : Hsf is null ? Task.FromResult(ComponentOperationResult.Fail(HsfDeploymentService.NotInstalledMessage))
            : Hsf.SetFgEngineAsync(game, engine, cancellationToken);

    public Task<ComponentOperationResult> SetHsfKeysAsync(DetectedGame game, IReadOnlyDictionary<string, int> keys, CancellationToken cancellationToken = default)
        => PatchTargetGuard(game) is { } guard ? Task.FromResult(guard)
            : Hsf is null ? Task.FromResult(ComponentOperationResult.Fail(HsfDeploymentService.NotInstalledMessage))
            : Hsf.SetKeybindsAsync(game, keys, cancellationToken);

    /// <summary>#361: a dropped HSF test build into <paramref name="game"/>, behind the install guards (conflicts too).</summary>
    public Task<ComponentOperationResult> InstallHsfTestBuildAsync(DetectedGame game, string zipPath, bool launchpadOn, CancellationToken cancellationToken = default)
        => (InstallGuard(game) ?? ConflictGuard(game, ManagedComponentKind.Hsf)) is { } guard ? Task.FromResult(guard)
            : Hsf is null ? Task.FromResult(ComponentOperationResult.Fail(HsfDeploymentService.NotInstalledMessage))
            : Track(game, ManagedComponentKind.Hsf, Hsf.GetRecord(game) is null ? ComponentUpdateAction.Install : ComponentUpdateAction.Update,
                () => Hsf.InstallTestBuildAsync(game, zipPath, launchpadOn, cancellationToken));
}
