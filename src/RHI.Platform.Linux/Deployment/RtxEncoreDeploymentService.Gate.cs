using RHI.Core.Models;
using RHI.Platform.Linux.Settings;

namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// Sol r2 S10: every change to RTX Encore's files and record — install, update, removal, the Neural Rendering file, the
/// game's Intel files, a ⚙ setting or a preset written into rtx-encore.jsonc, the NVIDIA files' reconcile — runs one at a
/// time per service, so each reads the record as the previous one left it. (The Intel change waits for Intel's SDK; a ⚙
/// setting written meanwhile used to be lost when it committed its older copy of the record.)
/// </summary>
public sealed partial class RtxEncoreDeploymentService
{
    private readonly SemaphoreSlim _mutations = new(1, 1);

    // Sol r4 S16: a caller takes its place in the queue when it calls (the gate is entered in call order, so a preset saved
    // right after a ⚙ change reads it), and the change itself runs off the caller's thread (the UI never waits on it).
    private async Task<T> GatedAsync<T>(Func<Task<T>> change, CancellationToken cancellationToken)
    {
        await _mutations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await Task.Run(change, CancellationToken.None).ConfigureAwait(false); }
        finally { _mutations.Release(); }
    }

    /// <summary>Test seam: holds the gate as a long change would (dispose to release).</summary>
    internal async Task<IDisposable> HoldMutationsForTestingAsync()
    {
        await _mutations.WaitAsync().ConfigureAwait(false);
        return new Releaser(_mutations);
    }

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        private int _released;
        public void Dispose() { if (Interlocked.Exchange(ref _released, 1) == 0) gate.Release(); }
    }

    /// <summary>
    /// Sol r4 S16: <see cref="PresetValues"/> read inside the gate, so Save current / Overwrite sees every ⚙ write queued
    /// before it (a value still waiting for Intel's SDK download is not lost from the preset).
    /// </summary>
    public Task<IReadOnlyDictionary<string, string>?> PresetValuesAsync(DetectedGame game, CancellationToken cancellationToken = default)
        => GatedAsync(() => Task.FromResult(PresetValues(game)), cancellationToken);

    public Task<ComponentOperationResult> InstallAsync(DetectedGame game, CancellationToken cancellationToken = default)
        => GatedAsync(() => InstallCoreAsync(game, cancellationToken), cancellationToken);

    public Task<ComponentOperationResult> RemoveAsync(DetectedGame game, CancellationToken cancellationToken = default)
        => GatedAsync(() => RemoveCoreAsync(game, cancellationToken), cancellationToken);

    public Task<ComponentOperationResult> UpdateAsync(DetectedGame game, CancellationToken cancellationToken = default)
        => GatedAsync(() => UpdateCoreAsync(game, cancellationToken), cancellationToken);

    /// <summary>The ⚙ "Neural Rendering file" choice (see <see cref="SetNeuralRenderingCoreAsync"/>).</summary>
    public Task<ComponentOperationResult> SetNeuralRenderingAsync(DetectedGame game, bool enabled, CancellationToken cancellationToken = default)
        => GatedAsync(() => SetNeuralRenderingCoreAsync(game, enabled, cancellationToken), cancellationToken);

    /// <summary>#363: "Game's Intel files" (see <see cref="SetKeepGameIntelFilesCoreAsync"/>); the record is read inside the gate.</summary>
    public Task<ComponentOperationResult> SetKeepGameIntelFilesAsync(DetectedGame game, bool keep, bool gameRunning, CancellationToken cancellationToken = default)
        => GatedAsync(() => SetKeepGameIntelFilesCoreAsync(game, keep, gameRunning, cancellationToken), cancellationToken);

    /// <summary>One ⚙ setting into rtx-encore.jsonc, journaled on the record (see <see cref="SetConfigValueCoreAsync"/>).</summary>
    public Task<ComponentOperationResult> SetConfigValueAsync(DetectedGame game, string section, string key, string value, CancellationToken cancellationToken = default)
        => GatedAsync(() => SetConfigValueCoreAsync(game, section, key, value, cancellationToken), cancellationToken);

    /// <summary>#363: a preset into rtx-encore.jsonc in one write (see <see cref="ApplyPresetCoreAsync"/>).</summary>
    public Task<ComponentOperationResult> ApplyPresetAsync(DetectedGame game, RtxEncorePreset preset, CancellationToken cancellationToken = default)
        => GatedAsync(() => ApplyPresetCoreAsync(game, preset, cancellationToken), cancellationToken);

    /// <summary>Sol r1 S3: RTX Encore's NVIDIA files reconciled after HSF or OptiScaler (see <see cref="ReconcileNoDlssCoreAsync"/>).</summary>
    public Task<string> ReconcileNoDlssAsync(DetectedGame game, CancellationToken cancellationToken = default)
        => GatedAsync(() => ReconcileNoDlssCoreAsync(game, cancellationToken), cancellationToken);
}
