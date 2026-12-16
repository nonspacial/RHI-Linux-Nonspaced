using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Deployment;

public sealed partial class LinuxManagedComponentService
{
    /// <summary>Fixed English (PT-BR in the language files as platform.exact|… pairs).</summary>
    public const string RemovalPrefixBusyMessage = "Wine is running in the game's prefix, so RHI can't undo its Wine settings now.";

    /// <summary>
    /// S14 (#341): RHI's install records cannot be read, so which mods the game has is unknown; nothing is removed or trashed.
    /// The quarantined copy (or the records file) follows.
    /// </summary>
    public const string RemovalLedgerUnreadablePrefix = "RHI's install records can't be read, so RHI can't tell which mods this game has and changed nothing. The records are kept at: ";

    /// <summary>
    /// S14 (#341): the refusal every "remove the game's mods" route gives while RHI's install records can't be read (as
    /// RenoDX, start-up recovery, the Addon Manager and the Wine registry values refuse then), or null when they read.
    /// </summary>
    public string? RemovalLedgerRefusal() => _records.CorruptLedgerPath is { } corrupt ? RemovalLedgerUnreadablePrefix + corrupt : null;

    /// <summary>S13 (#341): a remover's own checks failed to read a file (I/O, permission): its removal would refuse.</summary>
    public const string RemovalUnreadableMessage = "RHI couldn't read this mod's files to check them, so it left the game as it is.";

    /// <summary>
    /// w15/library review rounds 1–4 (U1, S10, S13, #341): what would stop "uninstall every component" before any of it
    /// runs, so Uninstall game on a route where RHI does it all (Steam closed, or the Trash) refuses before anything changes
    /// instead of leaving the game half done. Each component is asked through its own removal, the one
    /// <see cref="RemoveAllComponentsAsync"/> runs, in the same order, under <see cref="RemovalDryRun"/>: the remover makes
    /// all of its own checks (its record, the hashes it guards, a file the game had there before, the Wine prefix, the
    /// write gates, a moved game, an earlier change still held, the INI links it writes through) and is stopped at its
    /// first write, so nothing changes. A component that got that far would go, and is hidden from the ledger for the rest
    /// of the run, as its real removal would take it; one whose removal refused (or whose checks threw) is a blocker with
    /// its own reason. One pass and no retries, as the direct routes remove (S13: stopping at the first refusal), so a
    /// refusal is never cleared by a later component the real removal would not reach; the components after it are still
    /// asked, so the line names every one in the way. A busy Wine prefix also blocks when RHI's Wine settings would have to
    /// be undone, as that edit comes after a remover's first write. Empty: nothing in the way RHI can see.
    /// </summary>
    public async Task<IReadOnlyList<(ManagedComponentKind Component, string Reason)>> RemovalBlockersAsync(
        DetectedGame game, CancellationToken cancellationToken = default)
    {
        // S14 (#341): records that can't be read list nothing, which is not "no mods": before the "nothing to remove" answer.
        if (RemovalLedgerRefusal() is { } unreadable) return [(ManagedComponentKind.Unknown, unreadable)];
        var removable = _records.FindAll(game).Where(record => IsRemovableComponent(record.Component)).ToArray();
        if (removable.Length == 0) return [];
        if (XboxWriteGate.Refusal(game) is { } gate) return [(ManagedComponentKind.Unknown, gate)];
        if (_relocation.Guard(game) is { } moved) return [(ManagedComponentKind.Unknown, moved.Message)];

        var gameKey = LinuxDeploymentRecordStore.GameKey(game);
        var blockers = new List<(ManagedComponentKind, string)>();
        using (RemovalDryRun.Begin())
        {
            foreach (var kind in RemovableComponents(game))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var stopsBefore = RemovalDryRun.Stops;
                RemovalDryRun.BeginComponent();
                bool goes;
                var reason = "";
                if (_records.Find(game, kind) is null) goes = true; // taken along with another one
                else
                {
                    try
                    {
                        var result = await RemoveOneAsync(game, kind, cancellationToken).ConfigureAwait(false);
                        // A remover that caught the stop and reported it as a failure still got past its checks.
                        goes = result.Success || RemovalDryRun.Stops > stopsBefore;
                        reason = result.Message;
                    }
                    catch (RemovalDryRunStop)
                    {
                        goes = true;
                    }
                    catch (Exception) when (RemovalDryRun.Stops > stopsBefore)
                    {
                        goes = true; // the stop, wrapped by the remover on its way out
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // S13 (#341): the remover's own checks threw (a file it could not read to hash): its removal would
                        // refuse, so it is a blocker with a fixed line, never an exception out of the pre-check.
                        AppLog.Warn("uninstall", $"{game.Name}: {kind}'s removal checks failed", ex);
                        goes = false;
                        reason = RemovalUnreadableMessage;
                    }
                }
                if (goes) RemovalDryRun.Hide(gameKey, kind);
                else blockers.Add((kind, reason));
            }
        }

        var touchesPrefix = removable.Any(record => record.WineOverride is { ChangedByRhi: true }
                                                     || record.AdditionalWineOverrides.Any(o => o.ChangedByRhi) || record.RegistryValues.Count > 0);
        if (touchesPrefix && !string.IsNullOrWhiteSpace(game.PrefixPath) && WineServerProbe.IsRunningFor(game.PrefixPath))
            blockers.Add((ManagedComponentKind.Unknown, RemovalPrefixBusyMessage));
        return blockers;
    }
}
