using RHI.Core.Models;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// #364 (upstream 2.9.6 <c>DetailPanelBuilder.Extras.Conflicts</c>): Extras that can't be installed in the same game. One
/// table, checked both ways. Only a fresh install is refused: an extra that is installed can still be updated, and every
/// removal stays possible. The install says which extra to remove first.
/// </summary>
public static class ExtrasConflicts
{
    /// <summary>Upstream's pairs (<c>ExclusiveExtras</c>), in its order, with RHI Linux's component kinds.</summary>
    public static readonly IReadOnlyList<(ManagedComponentKind A, ManagedComponentKind B)> Pairs =
    [
        (ManagedComponentKind.OptiScaler, ManagedComponentKind.DlssEnablerStandalone),
        (ManagedComponentKind.DlssEnablerStandalone, ManagedComponentKind.Rtx40MfgStandalone),
        (ManagedComponentKind.DlssEnablerStandalone, ManagedComponentKind.MfgAdaUnlock),
        (ManagedComponentKind.DlssEnablerStandalone, ManagedComponentKind.Dlssg2030Unlock),
        (ManagedComponentKind.DlssEnablerStandalone, ManagedComponentKind.Hsf),
        (ManagedComponentKind.Hsf, ManagedComponentKind.Dlssg2030Unlock),
        (ManagedComponentKind.Rtx40MfgStandalone, ManagedComponentKind.MfgAdaUnlock),
        (ManagedComponentKind.Rtx40MfgStandalone, ManagedComponentKind.Dlssg2030Unlock),
        (ManagedComponentKind.MfgAdaUnlock, ManagedComponentKind.Dlssg2030Unlock),
        (ManagedComponentKind.RtxEncore, ManagedComponentKind.OptiScaler),
        (ManagedComponentKind.RtxEncore, ManagedComponentKind.DlssEnablerStandalone),
        (ManagedComponentKind.RtxEncore, ManagedComponentKind.Rtx40MfgStandalone),
        (ManagedComponentKind.RtxEncore, ManagedComponentKind.MfgAdaUnlock),
        (ManagedComponentKind.RtxEncore, ManagedComponentKind.Dlssg2030Unlock),
    ];

    /// <summary>The components the table names.</summary>
    public static readonly IReadOnlySet<ManagedComponentKind> Kinds =
        Pairs.SelectMany(pair => new[] { pair.A, pair.B }).ToHashSet();

    /// <summary>
    /// The installed extra that keeps <paramref name="self"/> from being installed, or null. Null while
    /// <paramref name="self"/> is installed itself: updating it stays possible.
    /// </summary>
    /// <summary>
    /// The extras of the conflict table in <paramref name="records"/> (a game's records, read once by the caller) and, put
    /// there by hand, in <paramref name="byHand"/>.
    /// </summary>
    public static IReadOnlySet<ManagedComponentKind> InstalledKinds(IEnumerable<LinuxDeploymentRecord> records, IReadOnlyDictionary<ManagedComponentKind, string>? byHand)
    {
        var installed = records.Select(record => record.Component).Where(Kinds.Contains).ToHashSet();
        foreach (var kind in byHand?.Keys ?? []) installed.Add(kind);
        return installed;
    }

    public static ManagedComponentKind? Blocker(IReadOnlySet<ManagedComponentKind> installed, ManagedComponentKind self)
    {
        if (installed.Contains(self)) return null;
        foreach (var (a, b) in Pairs)
        {
            if (a == self && installed.Contains(b)) return b;
            if (b == self && installed.Contains(a)) return a;
        }
        return null;
    }

    /// <summary>Upstream's short names for the row's "Remove X first" button.</summary>
    public static string ShortName(ManagedComponentKind kind) => kind switch
    {
        ManagedComponentKind.Rtx40MfgStandalone => "Universal MFG",
        ManagedComponentKind.Dlssg2030Unlock => "20/30 FG",
        _ => LinuxManagedComponentService.DisplayDependencyName(kind)
    };

    /// <summary>The install's refusal; the name of the extra to remove follows.</summary>
    public const string BlockedPrefix = "These two extras can't be used together in the same game. Remove this one first: ";

    /// <summary>Sol r2 S11: after the extra's name when the copy in the way was put there by hand (its file follows).</summary>
    public const string ByHandPrefix = " — put there by hand, so remove this file: ";
}

public sealed partial class LinuxManagedComponentService
{
    /// <summary>
    /// #364: the extras in <paramref name="game"/> that the conflict table names: RHI's (its records) and, code review R4 /
    /// Sol r2 S11 (upstream <c>GetInstalledExtras</c> reads the game folder), the ones put there by hand where they load
    /// from (<paramref name="byHand"/>, from <see cref="ExtrasConflictProbe"/>). Reads no game file.
    /// </summary>
    public IReadOnlySet<ManagedComponentKind> InstalledExtras(DetectedGame game, IReadOnlyDictionary<ManagedComponentKind, string>? byHand = null)
        => ExtrasConflicts.InstalledKinds(_records.FindAll(game), byHand);

    // Sol r2 S11: what the background pass (PrepareGameAsync) found in the game folder, for the rows (Decorate reads no file).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyDictionary<ManagedComponentKind, string>> _extrasOnDisk = new(StringComparer.Ordinal);

    private void ProbeExtrasOnDisk(DetectedGame game)
        => _extrasOnDisk[LinuxDeploymentRecordStore.GameKey(game)] = ExtrasConflictProbe.Detect(game);

    private IReadOnlyDictionary<ManagedComponentKind, string>? ExtrasOnDiskSeen(DetectedGame game)
        => _extrasOnDisk.TryGetValue(LinuxDeploymentRecordStore.GameKey(game), out var found) ? found : null;

    /// <summary>The refusal: the extra to remove first, and, when it was put there by hand, the file that shows it.</summary>
    internal string BlockedMessage(DetectedGame game, ManagedComponentKind blocker, IReadOnlyDictionary<ManagedComponentKind, string>? byHand)
        => ExtrasConflicts.BlockedPrefix + DisplayDependencyName(blocker)
           + (_records.Find(game, blocker) is null && byHand?.GetValueOrDefault(blocker) is { } file ? ExtrasConflicts.ByHandPrefix + file : "");

    /// <summary>#364: the installed extra to remove before <paramref name="kind"/> can be installed, or null (reads the game folder).</summary>
    public ManagedComponentKind? ExtraBlocker(DetectedGame game, ManagedComponentKind kind)
        => ExtrasConflicts.Kinds.Contains(kind) ? ExtrasConflicts.Blocker(InstalledExtras(game, ExtrasConflictProbe.Detect(game)), kind) : null;

    /// <summary>#364: refuses a fresh install of an extra that can't go with one already installed, naming it.</summary>
    private ComponentOperationResult? ConflictGuard(DetectedGame game, ManagedComponentKind kind)
    {
        if (!ExtrasConflicts.Kinds.Contains(kind)) return null;
        var byHand = ExtrasConflictProbe.Detect(game);
        return ExtrasConflicts.Blocker(InstalledExtras(game, byHand), kind) is { } blocker
            ? ComponentOperationResult.Fail(BlockedMessage(game, blocker, byHand))
            : null;
    }
}
