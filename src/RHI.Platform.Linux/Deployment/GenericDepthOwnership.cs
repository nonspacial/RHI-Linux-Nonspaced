using RHI.Core.Models;

namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// w15/experimental round 1 (Sol S1): ReShade's Generic Depth add-on, which RHI's ReShade.ini lists in
/// <c>[ADDON] DisabledAddons</c>, is needed by HSF, URTI and CRCGI. Whether RHI turned it on is ONE fact of the game, kept on
/// every one of those components' records (the ledger), so whichever is installed first or removed last:
/// <list type="bullet">
/// <item>an install that finds it off turns it on and records <see cref="RhiTurnedOnKey"/>; one that finds it on takes the
/// fact from the others' records (RHI turned it on for them), else records <see cref="UserHadItOnKey"/> (the player's);</item>
/// <item>a removal leaves it alone while another of them is still in the game, and the last one out turns it off again only
/// when RHI turned it on.</item>
/// </list>
/// Records written before round 1 carry the fact under their old keys (<see cref="LegacyKeys"/>).
/// </summary>
public static class GenericDepthOwnership
{
    public const string Addon = "Generic Depth";
    public const string RhiTurnedOnKey = "GenericDepth.RhiTurnedOn";
    public const string UserHadItOnKey = "GenericDepth.UserHadItOn";

    /// <summary>The keys HSF (#361) and the first Experimental build kept the same fact under.</summary>
    internal static readonly string[] LegacyKeys = ["HSF.GenericDepthEnabled", "Experimental.GenericDepthEnabled"];

    /// <summary>The components RHI installs that read depth through Generic Depth.</summary>
    public static readonly IReadOnlyList<ManagedComponentKind> Consumers = [ManagedComponentKind.Hsf, ManagedComponentKind.Urti, ManagedComponentKind.Crcgi];

    /// <summary>The record says RHI turned Generic Depth on in its game.</summary>
    public static bool TurnedOnByRhi(LinuxDeploymentRecord? record)
        => record is not null && (record.Metadata.GetValueOrDefault(RhiTurnedOnKey) == "1" || LegacyKeys.Any(key => record.Metadata.GetValueOrDefault(key) == "1"));

    /// <summary>Another consumer than <paramref name="except"/> is installed by RHI in the game.</summary>
    public static bool OtherConsumer(LinuxDeploymentRecordStore records, DetectedGame game, ManagedComponentKind except)
        => Consumers.Any(kind => kind != except && records.Find(game, kind) is not null);

    /// <summary>Another consumer's record holds the fact that RHI turned it on.</summary>
    private static bool OthersSayRhi(LinuxDeploymentRecordStore records, DetectedGame game, ManagedComponentKind except)
        => Consumers.Where(kind => kind != except).Any(kind => TurnedOnByRhi(records.Find(game, kind)));

    /// <summary>Takes Generic Depth out of DisabledAddons in <paramref name="lines"/>; true when it was listed (the lines changed).</summary>
    public static bool Enable(List<string> lines)
    {
        if (IniLines.Get(lines, "ADDON", "DisabledAddons") is not { } disabled) return false;
        var names = Split(disabled);
        if (names.RemoveAll(name => name.Equals(Addon, StringComparison.OrdinalIgnoreCase)) == 0) return false;
        IniLines.Set(lines, "ADDON", "DisabledAddons", string.Join(",", names));
        return true;
    }

    /// <summary>Puts Generic Depth back first in DisabledAddons; true when the lines changed.</summary>
    public static bool Disable(List<string> lines)
    {
        var names = Split(IniLines.Get(lines, "ADDON", "DisabledAddons") ?? "");
        if (names.Contains(Addon, StringComparer.OrdinalIgnoreCase)) return false;
        names.Insert(0, Addon);
        IniLines.Set(lines, "ADDON", "DisabledAddons", string.Join(",", names));
        return true;
    }

    /// <summary>
    /// Records the fact on an installing (or updated) consumer's metadata: RHI's when it turned it on now, when its own record
    /// already said so, or when another consumer's record says so; the player's otherwise.
    /// </summary>
    public static void Record(IDictionary<string, string> metadata, bool turnedOnNow, LinuxDeploymentRecordStore records, DetectedGame game, ManagedComponentKind kind)
    {
        var rhi = turnedOnNow || Is(metadata, RhiTurnedOnKey) || LegacyKeys.Any(key => Is(metadata, key))
                  || OthersSayRhi(records, game, kind);
        foreach (var key in LegacyKeys) metadata.Remove(key);
        metadata.Remove(rhi ? UserHadItOnKey : RhiTurnedOnKey);
        metadata[rhi ? RhiTurnedOnKey : UserHadItOnKey] = "1";
    }

    /// <summary>The removal of <paramref name="record"/> turns Generic Depth off: it is the last consumer, and RHI turned it on.</summary>
    public static bool TurnOffAtRemoval(LinuxDeploymentRecordStore records, DetectedGame game, LinuxDeploymentRecord record)
        => TurnedOnByRhi(record) && !OtherConsumer(records, game, record.Component);

    private static bool Is(IDictionary<string, string> metadata, string key) => metadata.TryGetValue(key, out var value) && value == "1";

    private static List<string> Split(string value) => value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
}
