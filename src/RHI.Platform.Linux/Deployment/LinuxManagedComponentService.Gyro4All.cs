using RHI.Core.Models;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Deployment;

// #365 (upstream 2.9.6.6): Gyro4All from the game's ⚙ › Controller, through the same guards and update history as every component.
public sealed partial class LinuxManagedComponentService
{
    /// <summary>The Gyro4All service (AppComposition); null in builds and tests constructed without it.</summary>
    public Gyro4AllDeploymentService? Gyro4All { get; set; }

    private Task<ComponentOperationResult> NoGyro4All() => Task.FromResult(ComponentOperationResult.Fail(Gyro4AllDeploymentService.NotInstalledMessage));

    public Task<ComponentOperationResult> InstallGyro4AllAsync(DetectedGame game, string name, CancellationToken cancellationToken = default)
        => InstallGuard(game) is { } guard ? Task.FromResult(guard)
            : Gyro4All is null ? NoGyro4All()
            : Track(game, ManagedComponentKind.Gyro4All, ComponentUpdateAction.Install, () => Gyro4All.InstallAsync(game, name, cancellationToken));

    public Task<ComponentOperationResult> UpdateGyro4AllAsync(DetectedGame game, CancellationToken cancellationToken = default)
        => PatchTargetGuard(game) is { } guard ? Task.FromResult(guard)
            : Gyro4All is null ? NoGyro4All()
            : Track(game, ManagedComponentKind.Gyro4All, ComponentUpdateAction.Update, () => Gyro4All.UpdateAsync(game, cancellationToken));

    public Task<ComponentOperationResult> RemoveGyro4AllAsync(DetectedGame game, CancellationToken cancellationToken = default)
        => PatchTargetGuard(game) is { } guard ? Task.FromResult(guard)
            : Gyro4All is null ? NoGyro4All()
            : Track(game, ManagedComponentKind.Gyro4All, ComponentUpdateAction.Remove, () => Gyro4All.RemoveAsync(game, cancellationToken));

    /// <summary>Manage with RHI: a hand-installed Gyro4All taken over.</summary>
    public Task<ComponentOperationResult> AdoptGyro4AllAsync(DetectedGame game, CancellationToken cancellationToken = default)
        => PatchTargetGuard(game) is { } guard ? Task.FromResult(guard)
            : Gyro4All is null ? NoGyro4All()
            : Gyro4All.AdoptAsync(game, cancellationToken);

    /// <summary>The game's old Visual C++ runtime files renamed so the prefix's newer ones load (put back on removal).</summary>
    public Task<ComponentOperationResult> RenameGyro4AllRuntimesAsync(DetectedGame game, CancellationToken cancellationToken = default)
        => PatchTargetGuard(game) is { } guard ? Task.FromResult(guard)
            : Gyro4All is null ? NoGyro4All()
            : Gyro4All.RenameOldRuntimesAsync(game, cancellationToken);
}
