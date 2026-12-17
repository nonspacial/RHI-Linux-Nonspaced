// TuneModel.cs -- #347 (upstream 2.9.6.3 / 2.9.6.6 / 2.9.6.10 Models/TunePreset.cs): Tune presets, a named set of components,
// DLSS files and NVIDIA settings that the Tune button beside a game's name installs and applies in one go, and what Tune did
// to each game so the Tuned button can undo exactly that. Saved in RHI's config folder as tune-presets.json (TuneData; upstream
// keeps it in settings.json as "TunePresets"). Field names and stored values are upstream's, so a preset reads the same.

using System.Text.Json.Serialization;

namespace RHI.Desktop.Tune;

/// <summary>Values of <see cref="TunePreset.HdrMod"/>. Never rename: stored.</summary>
public static class TuneHdrMod
{
    public const string None = "";
    public const string RenoDx = "RenoDX";
    public const string Luma = "Luma";
    /// <summary>RenoDX when the game has a mod, else Luma.</summary>
    public const string RenoDxElseLuma = "RenoDXElseLuma";
}

/// <summary>Values of <see cref="TunePreset.FrameLimiter"/>. Never rename: stored.</summary>
public static class TuneLimiter
{
    public const string None = "";
    public const string ReLimiter = "ReLimiter";
    public const string DisplayCommander = "DisplayCommander";
}

/// <summary>Values of <see cref="TunePreset.NrMethod"/> besides the method keys (<see cref="TuneNrMethods"/>).</summary>
public static class TuneNr
{
    public const string None = "";
    /// <summary>The method the Neural Rendering section picks for the game.</summary>
    public const string Auto = "Auto";
}

/// <summary>
/// Values of the DLL fields: "" = leave, "Newest", "Custom" (the user's own file from RHI's Custom folder), "NvidiaOverride"
/// (the driver's newest DLSS; not Streamline), or a version from the list. Never rename: stored.
/// </summary>
public static class TuneDll
{
    public const string Leave = "";
    public const string Newest = "Newest";
    public const string Custom = "Custom";
    public const string DriverOverride = "NvidiaOverride";
}

/// <summary>One preset. Empty / missing values mean "leave the game as it is".</summary>
public sealed class TunePreset
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Not offered on game pages.</summary>
    public bool Hidden { get; set; }

    public bool ReShade { get; set; }
    public string HdrMod { get; set; } = TuneHdrMod.None;
    public string FrameLimiter { get; set; } = TuneLimiter.None;
    /// <summary>Install DOF Fix in eligible Unreal Engine games (needs ReShade).</summary>
    public bool DofFix { get; set; }

    public string DlssSr { get; set; } = TuneDll.Leave;
    public string DlssRr { get; set; } = TuneDll.Leave;
    public string DlssFg { get; set; } = TuneDll.Leave;
    public string Streamline { get; set; } = TuneDll.Leave;

    /// <summary>Install OptiScaler (Extras), with <see cref="OsDllName"/> ("" = OptiScaler's default name for the game).</summary>
    public bool OptiScaler { get; set; }
    public string OsDllName { get; set; } = "";

    /// <summary>
    /// Other Extras to install: extra id (upstream's TuneExtraIds, <see cref="TuneComponentIds.ExtraOrder"/>) → option ("" =
    /// the row's default; else a DLL name, DXVK variant or dgVoodoo2 version). Missing = leave. Open to ids a later build
    /// adds: an id this build doesn't know is kept and skipped with the reason.
    /// </summary>
    public Dictionary<string, string> Extras { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Neural Rendering method: "" = none, "Auto" = the section's pick, or a method key.</summary>
    public string NrMethod { get; set; } = TuneNr.None;
    /// <summary>DLSS5 Tool / ShortFuse / Uplift add-on version for the method ("" = Latest). Only with a fixed method.</summary>
    public string NrAddonVersion { get; set; } = "";
    /// <summary>nvngx_dlssnr.dll version the method deploys ("" = Latest).</summary>
    public string NrDllVersion { get; set; } = "";

    /// <summary>NVIDIA settings (DLSS presets, render scales, MFG, driver settings): <see cref="TuneItemKeys"/> key → value.</summary>
    public Dictionary<string, string> Nvidia { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public TunePreset Clone() => new()
    {
        Id = Id ?? "",
        Name = Name ?? "",
        Hidden = Hidden,
        ReShade = ReShade,
        HdrMod = HdrMod ?? "",
        FrameLimiter = FrameLimiter ?? "",
        DofFix = DofFix,
        DlssSr = DlssSr ?? "",
        DlssRr = DlssRr ?? "",
        DlssFg = DlssFg ?? "",
        Streamline = Streamline ?? "",
        OptiScaler = OptiScaler,
        OsDllName = OsDllName ?? "",
        NrMethod = NrMethod ?? "",
        NrAddonVersion = NrAddonVersion ?? "",
        NrDllVersion = NrDllVersion ?? "",
        Extras = Copy(Extras),
        Nvidia = Copy(Nvidia),
    };

    private static Dictionary<string, string> Copy(Dictionary<string, string>? source)
    {
        var copy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in source ?? [])
            if (!string.IsNullOrWhiteSpace(k)) copy[k.Trim()] = v ?? "";
        return copy;
    }

    /// <summary>How many things the preset does (for "RHI Tuned (7 steps)").</summary>
    [JsonIgnore]
    public int StepCount =>
        (ReShade ? 1 : 0)
        + (string.IsNullOrEmpty(HdrMod) ? 0 : 1)
        + (string.IsNullOrEmpty(FrameLimiter) ? 0 : 1)
        + (DofFix ? 1 : 0)
        + (string.IsNullOrEmpty(DlssSr) ? 0 : 1)
        + (string.IsNullOrEmpty(DlssRr) ? 0 : 1)
        + (string.IsNullOrEmpty(DlssFg) ? 0 : 1)
        + (string.IsNullOrEmpty(Streamline) ? 0 : 1)
        + (OptiScaler ? 1 : 0)
        + (Extras?.Count ?? 0)
        + (string.IsNullOrEmpty(NrMethod) ? 0 : 1)
        + (Nvidia?.Count ?? 0);
}

/// <summary>What one ledger entry is about. Never renumber: stored.</summary>
public enum TuneEntryKind { Component = 0, Dll = 1, Nvidia = 2, Name = 3 }

/// <summary>
/// The step's install phase. Pending: on disk before the step runs, with what it will own (a crash leaves it; Untune
/// matches that against what is there). Done: the step landed. What the last Untune made of it is apart from this
/// (<see cref="TuneEntry.Problem"/>, Sol r2 S11). Never renumber: stored.
/// </summary>
public enum TuneEntryState { Pending = 0, Done = 1 }

/// <summary>One file Tune changed: its exact path, its bytes before (a copy of its own), and the hash Tune wrote.</summary>
public sealed class TuneFile
{
    public string Path { get; set; } = "";
    /// <summary>SHA-256 of the file before Tune.</summary>
    public string PreSha256 { get; set; } = "";
    /// <summary>
    /// The pre-Tune copy, in RHI's data folder: relative to its tune-backups folder (council r1: so a data move keeps it), or
    /// an absolute path as builds before that wrote it (migrated at the start's clean-up).
    /// </summary>
    public string PreCopy { get; set; } = "";
    /// <summary>A <c>.original</c> was beside it before Tune (an earlier swap's): it stays as it is.</summary>
    public bool HadOriginal { get; set; }
    /// <summary>SHA-256 Tune's swap left at <see cref="Path"/> (null while the step is pending).</summary>
    public string? WrittenSha256 { get; set; }
    /// <summary>SHA-256 of the staged payload the swap is about to write here, saved before it replaces the file (Sol r2 S10).</summary>
    public string? ExpectedSha256 { get; set; }
}

/// <summary>One step of the ledger, written before it runs and marked done once it lands (Sol r1 S1–S5).</summary>
public sealed class TuneEntry
{
    public TuneEntryKind Kind { get; set; }
    /// <summary>Component: its <see cref="TuneComponentIds"/> id. Dll: the slot. Nvidia: "nvidia". Name: the <see cref="TuneSettingKeys"/> key.</summary>
    public string Id { get; set; } = "";
    public TuneEntryState State { get; set; }
    public DateTime StartedUtc { get; set; }

    /// <summary>Component: the ManagedComponentKind it installs as (a Neural Rendering method's kind for Neural Rendering).</summary>
    public int? Component { get; set; }
    /// <summary>
    /// Component: the install identity the step gives every record it creates, chosen and saved before it runs (Sol r2
    /// S9): what it brought is the records carrying it. Updates keep it; a remove and install again gets a new one. An
    /// entry without one never authorises removing a record.
    /// </summary>
    public string? InstallId { get; set; }
    public string? NrMethod { get; set; }

    /// <summary>Dll: every file the slot's swap changes.</summary>
    public List<TuneFile> Files { get; set; } = [];
    public string? Version { get; set; }

    /// <summary>Nvidia: the values before and after (<see cref="TuneItemKeys"/>, incl. the NVIDIA Override); Name: "value".</summary>
    public Dictionary<string, string> Before { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> After { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Nvidia: the slots set to NVIDIA Override.</summary>
    public List<string> OverrideSlots { get; set; } = [];

    /// <summary>Why the last Untune couldn't put it back (null: none did, or it hasn't been tried). The next Untune tries again.</summary>
    public string? Problem { get; set; }

    public TuneEntry Copy() => new()
    {
        Kind = Kind, Id = Id ?? "", State = State, StartedUtc = StartedUtc, Component = Component, InstallId = InstallId,
        NrMethod = NrMethod, Version = Version, Problem = Problem,
        Files = (Files ?? []).Where(f => f is not null).Select(f => new TuneFile
        {
            Path = f.Path ?? "", PreSha256 = f.PreSha256 ?? "", PreCopy = f.PreCopy ?? "", HadOriginal = f.HadOriginal, WrittenSha256 = f.WrittenSha256,
            ExpectedSha256 = f.ExpectedSha256,
        }).ToList(),
        Before = new(Before ?? [], StringComparer.OrdinalIgnoreCase),
        After = new(After ?? [], StringComparer.OrdinalIgnoreCase),
        OverrideSlots = [.. OverrideSlots ?? []],
    };
}

/// <summary>What Tune did to one game: its ledger, so Untune can undo exactly that, one entry at a time.</summary>
public sealed class TunedGameState
{
    public string PresetId { get; set; } = "";
    public string PresetName { get; set; } = "";
    public DateTime TunedUtc { get; set; }
    public List<TuneEntry> Entries { get; set; } = [];

    [JsonIgnore]
    public bool ChangedAnything => Entries.Count > 0;

    public TunedGameState Copy() => new()
    {
        PresetId = PresetId ?? "", PresetName = PresetName ?? "", TunedUtc = TunedUtc,
        Entries = (Entries ?? []).Where(e => e is not null).Select(e => e.Copy()).ToList(),
    };
}

/// <summary>The ids of Name entries (<see cref="TuneEntry.Id"/>). Never rename: stored.</summary>
public static class TuneSettingKeys
{
    public const string OsDllName = "OsDllName";
    /// <summary>"Extra:" + extra id: the extra's per-game DLL name.</summary>
    public const string ExtraPrefix = "Extra:";
}

/// <summary>Everything saved in tune-presets.json.</summary>
public sealed class TuneData
{
    public List<TunePreset> Presets { get; set; } = [];
    /// <summary>Tuned games by library key.</summary>
    public Dictionary<string, TunedGameState> Games { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Settings › Launch &amp; presets › Tune presets › Show on game pages (upstream's TunePresetsEnabled; on by default).</summary>
    public bool ShowOnGamePages { get; set; } = true;
}
