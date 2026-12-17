using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Backup;

namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// Council r2 (blocker 1): Custom Addons a restore wrote (<see cref="RestoredCustomDlls"/>) reach no game until the restore
/// review approves those exact bytes for it. The update check calls such an add-on held, and every apply (Update All, the
/// background pass, the global set, the review's own install, a selection change) refuses before its first write while a
/// held add-on would go into the game with new bytes. A game that already has those bytes is not held.
/// </summary>
public sealed partial class ReShadeAddonManagerService
{
    /// <summary>The restore's hold list (set by the composition; null in tests that don't restore: nothing is held).</summary>
    public RestoredCustomDlls? Restored { get; set; }

    /// <summary>Who holds an add-on a restore brought (the update check's <c>HeldBy</c>).</summary>
    public const string RestoreReviewHolder = "the restore review";

    /// <summary>Fixed text before the add-on names when a restored add-on isn't approved for the game (PT-BR pair).</summary>
    public const string RestoredHeldPrefix = "A restored add-on came from a backup and isn't approved for this game yet. Pick it in this game's add-on list, or approve it in Settings › Tools & Maintenance › Backup and restore: ";

    // The Custom Addons file a custom add-on id stands for in a game of this bitness, or null.
    private string? CustomFileOf(string id, PeArchitecture architecture)
    {
        if (!IsCustomId(id)) return null;
        var path = Path.Combine(_customRoot, id["custom-".Length..] + (architecture == PeArchitecture.X86 ? ".addon32" : ".addon64"));
        return File.Exists(path) ? path : null;
    }

    // The game's placed copy of a custom add-on (its record's file), or null.
    private static string? PlacedCopyOf(LinuxDeploymentRecord? record, string id)
        => record?.Files.FirstOrDefault(f => AddonIdOf(record, f.Path).Equals(id, StringComparison.OrdinalIgnoreCase))?.Path is { } path
           && File.Exists(path) ? path : null;

    /// <summary>
    /// The restored Custom Addons <paramref name="game"/> would take with new bytes and hasn't approved (its effective set and
    /// its recorded selection: an update re-applies the one, a selection change the other). Hashes files: off the UI thread.
    /// </summary>
    public IReadOnlyList<RestoredCustomDlls.Held> HeldRestored(DetectedGame game)
        => Restored is null ? [] : HeldRestored(game, Restored.BeginPass());

    /// <summary>As <see cref="HeldRestored(DetectedGame)"/>, inside one pass over the library (the list read once, each file hashed once).</summary>
    public IReadOnlyList<RestoredCustomDlls.Held> HeldRestored(DetectedGame game, RestoredCustomDlls.Pass pass)
        => Restored is null || pass.NothingHeld ? []
            : HeldRestored(game, (EffectiveSelectionFor(game) is { HeldByNoAddons: false } effective ? effective.Ids : [])
                .Concat(SelectedIdsOf(_records.Find(game, RecordKind))), pass);

    private IReadOnlyList<RestoredCustomDlls.Held> HeldRestored(DetectedGame game, IEnumerable<string> ids, RestoredCustomDlls.Pass? pass = null)
    {
        if (Restored is null) return [];
        pass ??= Restored.BeginPass();
        if (pass.NothingHeld) return [];
        var architecture = RenoDxUpgradeDeploymentService.ResolveArchitecture(game);
        if (architecture is not (PeArchitecture.X86 or PeArchitecture.X64)) return [];
        var key = LinuxDeploymentRecordStore.GameKey(game);
        var record = _records.Find(game, RecordKind);
        var held = new List<RestoredCustomDlls.Held>();
        foreach (var id in ids.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (CustomFileOf(id, architecture) is not { } file) continue;
                var source = RestoredCustomDlls.AddonSource(Path.GetFileName(file));
                if (!pass.MayHold(source)) continue;
                var sha = pass.Hash(file);
                if (!pass.Holds(key, source, sha)) continue;
                if (PlacedCopyOf(record, id) is { } placed && FileHash.HexEquals(pass.Hash(placed), sha)) continue; // has them already
                held.Add(new(source, sha));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("addon-manager", "A custom add-on couldn't be read; it is held", ex);
                held.Add(new(RestoredCustomDlls.AddonSource(id), ""));
            }
        }
        return held;
    }

    /// <summary>
    /// Council r2 (Opus F1): the restored Custom Addons among <paramref name="ids"/> (the user's own picks in the game's
    /// add-on list) that would go into <paramref name="game"/> with bytes it hasn't approved. Hashes files: off the UI thread.
    /// </summary>
    public IReadOnlyList<RestoredCustomDlls.Held> HeldRestoredIn(DetectedGame game, IEnumerable<string> ids) => HeldRestored(game, ids);

    /// <summary>The review's approval of the exact bytes it showed for <paramref name="game"/>. False when it couldn't be saved.</summary>
    public bool ApproveRestored(DetectedGame game, IEnumerable<RestoredCustomDlls.Held> held)
        => Restored?.Approve(LinuxDeploymentRecordStore.GameKey(game), held) ?? true;

    // Before an apply's first write: the refusal when a held add-on would go in with new bytes, else the hash each custom
    // payload was cleared with (the placement checks that the same bytes landed).
    private (string? Refusal, Dictionary<string, string> Cleared) CheckRestored(DetectedGame game, IEnumerable<(ReShadeAddonDefinition Definition, string Source)> items)
    {
        var cleared = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Restored is null) return (null, cleared);
        var key = LinuxDeploymentRecordStore.GameKey(game);
        var record = _records.Find(game, RecordKind);
        var held = new List<string>();
        foreach (var (definition, source) in items.Where(i => i.Definition.IsCustom))
        {
            var sha = FileHash.Sha256Hex(source);
            if (Restored.Holds(key, RestoredCustomDlls.AddonSource(Path.GetFileName(source)), sha)
                && !(PlacedCopyOf(record, definition.Id) is { } placed && FileHash.HexEquals(FileHash.Sha256Hex(placed), sha)))
                held.Add(definition.DisplayName);
            else cleared[source] = sha;
        }
        return (held.Count > 0 ? RestoredHeldPrefix + string.Join(", ", held) : null, cleared);
    }

    // Right after a custom add-on was placed: other bytes than the ones cleared landed (the folder changed meanwhile) and
    // they are held for the game. The apply rolls back.
    private void ThrowIfPlacedHeld(DetectedGame game, ReShadeAddonDefinition definition, string source, string placedSha, Dictionary<string, string> cleared)
    {
        if (!definition.IsCustom || Restored is null) return;
        if (cleared.TryGetValue(source, out var sha) && FileHash.HexEquals(sha, placedSha)) return;
        if (Restored.Holds(LinuxDeploymentRecordStore.GameKey(game), RestoredCustomDlls.AddonSource(Path.GetFileName(source)), placedSha))
            throw new IOException("a restored custom add-on changed in the folder while it was applied");
    }
}
