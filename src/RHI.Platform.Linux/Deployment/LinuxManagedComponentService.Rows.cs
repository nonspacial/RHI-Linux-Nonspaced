using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Settings;

namespace RHI.Platform.Linux.Deployment;

public sealed partial class LinuxManagedComponentService
{
    public void Decorate(DetectedGame game, IReadOnlyList<ManagedComponent> components)
    {
        var snapshot = _records.FindAll(game); // #32: one ledger read per selection, shared by the row and conflict passes (#364)
        _rows.Decorate(game, components, snapshot);
        DecorateNeuralRenderingRows(game, components); // w11/nr-gpu hook (#230/#231): NR notes last
        DecorateExtraConflicts(game, components, snapshot); // #364 conflicts
        DecorateExperimentalRows(game, components, snapshot); // #367: URTI, CRCGI, FrameWarp
    }

    /// <summary>
    /// #364: an extra that can't go with one already installed shows its Install greyed out as "Remove X first", and its
    /// note says why (upstream <c>ApplyExtraBlock</c>). Installed rows keep their Update and Remove.
    /// </summary>
    private void DecorateExtraConflicts(DetectedGame game, IReadOnlyList<ManagedComponent> components, IReadOnlyList<LinuxDeploymentRecord> snapshot)
    {
        var byHand = ExtrasOnDiskSeen(game); // Sol r2 S11: where each extra loads from, found by the background pass
        var installed = ExtrasConflicts.InstalledKinds(snapshot, byHand);
        foreach (var component in components)
        {
            if (component.Availability is not ComponentAvailability.Available || !ExtrasConflicts.Kinds.Contains(component.Kind)) continue;
            if (ExtrasConflicts.Blocker(installed, component.Kind) is not { } blocker) continue;
            component.ExtraBlocker = blocker;
            component.ActionAllowed = false;
            component.Note = BlockedMessage(game, blocker, byHand);
        }
    }

    // The refusal text when every link of the entry is outside the RenoDX host allow-list; null when one is usable.
    internal static string? UntrustedRenoDxLink(RenoDxModEntry entry)
    {
        var urls = new[] { entry.UrlFor(PeArchitecture.X64), entry.UrlFor(PeArchitecture.X86) }
            .Where(url => !string.IsNullOrWhiteSpace(url))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (urls.Length == 0 || urls.Any(RenoDxDeploymentService.DownloadPolicy.IsTrusted)) return null;
        return new UntrustedDownloadException(urls[0], RenoDxDeploymentService.DownloadPolicy).Message;
    }

    /// <summary>#178: what the game's update inclusion (and Settings, for every game) leaves out of Update All.</summary>
    public UpdateExclusion UpdateExclusionFor(DetectedGame game, ManagedComponentKind component)
        => _updateInclusion?.ExclusionFor(game, component) ?? UpdateExclusion.None;
}
