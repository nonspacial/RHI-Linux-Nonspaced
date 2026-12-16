// TunePlanner.cs -- #347 (upstream 2.9.6.10 Services/TunePlanner.cs): what tuning a game with a preset will do. Pure: built from
// plain facts about the game (TuneService reads them), it lists every step with what changes, or why it is skipped. The plan
// preview shows it, then TuneService runs the steps that aren't skipped through each component's own install step.

using RHI.Core.Models;
using RHI.Desktop.Cli;
using RHI.Desktop.Localization;

namespace RHI.Desktop.Tune;

/// <summary>DLL slots Tune can swap. Never rename: stored (a Dll entry's id).</summary>
public static class TuneDllSlots
{
    public const string Sr = "SR";
    public const string Rr = "RR";
    public const string Fg = "FG";
    public const string Sl = "SL";
    public static readonly IReadOnlyList<string> All = [Sr, Rr, Fg, Sl];

    public static string Label(string slot) => slot switch
    {
        Sr => Language.L("DLSS Super Resolution"),
        Rr => Language.L("DLSS Ray Reconstruction"),
        Fg => Language.L("DLSS Frame Generation"),
        Sl => "Streamline",
        _ => slot,
    };

    /// <summary>The DLSS family of a slot (null for Streamline).</summary>
    public static RHI.Core.Models.DlssComponentKind? DlssKind(string slot) => slot switch
    {
        Sr => RHI.Core.Models.DlssComponentKind.SuperResolution,
        Rr => RHI.Core.Models.DlssComponentKind.RayReconstruction,
        Fg => RHI.Core.Models.DlssComponentKind.FrameGeneration,
        _ => null,
    };

    /// <summary>Quick Apply's versions with only this slot set (the others left alone).</summary>
    public static RHI.Platform.Linux.Deployment.LinuxDlssVersionDefaults OneSlot(string slot, string version) => slot switch
    {
        Sr => new(SuperResolution: version),
        Rr => new(RayReconstruction: version),
        Fg => new(FrameGeneration: version),
        _ => new(Streamline: version),
    };

    /// <summary>The slot's files in a DLSS detection: the DLLs, or every Streamline DLL in its folders.</summary>
    public static IReadOnlyList<string> Files(string slot, RHI.Core.Models.DlssDetectionResult d) => slot switch
    {
        Sr => d.DlssPaths,
        Rr => d.DlssdPaths,
        Fg => d.DlssgPaths,
        _ => d.StreamlineFolders.SelectMany(f => RHI.Core.Services.DlssManagerService.KnownStreamlineDlls.Select(n => System.IO.Path.Combine(f, n)))
            .Where(System.IO.File.Exists).ToList(),
    };

    public static string Want(TunePreset p, string slot) => slot switch
    {
        Sr => p.DlssSr,
        Rr => p.DlssRr,
        Fg => p.DlssFg,
        _ => p.Streamline,
    } ?? "";
}

/// <summary>
/// Component ids Tune uses (upstream's BackupComponents / TuneExtraIds, stored in presets and records: never rename), and the
/// Linux component each one installs as. Extras come from rhi-cli's target table, so an Extra a later lane ports (a component
/// kind given to its target) is installable by Tune without a change here.
/// </summary>
public static class TuneComponentIds
{
    public const string ReShade = "ReShade";
    public const string RenoDx = "RenoDX";
    public const string Luma = "Luma";
    public const string ReLimiter = "ReLimiter";
    public const string DisplayCommander = "DisplayCommander";
    public const string DofFix = "DOFFix";
    public const string OptiScaler = "OptiScaler";
    public const string ReFramework = "REFramework";
    public const string NeuralRendering = "NeuralRendering";
    /// <summary>Installed-list prefix for Extras ("Extra:HSF").</summary>
    public const string ExtraPrefix = "Extra:";

    public static bool IsExtra(string id) => id.StartsWith(ExtraPrefix, StringComparison.Ordinal);
    public static string ExtraOf(string id) => id[ExtraPrefix.Length..];

    /// <summary>Upstream's order: API wrappers first, ASI Loader before the mods that can load through it.</summary>
    public static readonly IReadOnlyList<string> ExtraOrder =
        ["DXVK", "dgVoodoo2", "AsiLoader", "HSF", "RtxEncore", "DlssEnabler", "UniversalMfg", "MfgUnlock", "Dlssg2030", "BfiPresenter"];

    public static ControlTargets.Target? ExtraTarget(string extraId)
        => ControlTargets.All.FirstOrDefault(t => t.Kind == ControlTargets.Kind.Extra && t.AppId.Equals(extraId, StringComparison.OrdinalIgnoreCase));

    /// <summary>The Linux component an id installs as, or null (an Extra not on Linux yet, Neural Rendering).</summary>
    public static ManagedComponentKind? Kind(string id) => id switch
    {
        ReShade => ManagedComponentKind.ReShade,
        RenoDx => ManagedComponentKind.RenoDX,
        Luma => ManagedComponentKind.LumaFramework,
        ReLimiter => ManagedComponentKind.ReLimiter,
        DisplayCommander => ManagedComponentKind.DisplayCommander,
        DofFix => ManagedComponentKind.DofFix,
        OptiScaler => ManagedComponentKind.OptiScaler,
        ReFramework => ManagedComponentKind.REFramework,
        _ when IsExtra(id) => ExtraTarget(ExtraOf(id))?.Managed,
        _ => null,
    };

    /// <summary>The id a Linux component is recorded under (what came with an install, e.g. ReShade for an add-on).</summary>
    public static string? IdOf(ManagedComponentKind kind)
    {
        foreach (var id in new[] { ReShade, ReFramework, RenoDx, Luma, ReLimiter, DisplayCommander, DofFix, OptiScaler })
            if (Kind(id) == kind) return id;
        if (ControlTargets.All.FirstOrDefault(t => t.Kind == ControlTargets.Kind.Extra && t.Managed == kind) is { } extra) return ExtraPrefix + extra.AppId;
        return ControlTargets.NrMethodFor(kind) is not null ? NeuralRendering : null;
    }

    public static string Label(string id) => id switch
    {
        NeuralRendering => Language.L("Neural Rendering"),
        DisplayCommander => "Display Commander",
        DofFix => "DOF Fix",
        ReFramework => "RE Framework",
        _ when IsExtra(id) => ExtraTarget(ExtraOf(id))?.Label ?? ExtraOf(id),
        _ => id,
    };

    /// <summary>The Extras whose option is the DLL name they go in as (the others take none on Linux).</summary>
    public static bool OptionIsDllName(string extraId) => extraId is "AsiLoader" or "RtxEncore" or "DlssEnabler" or "UniversalMfg" or "Dlssg2030";
}

/// <summary>Neural Rendering method keys a preset can pick (upstream's keys; stored: never rename).</summary>
public static class TuneNrMethods
{
    public static IReadOnlyList<string> All => ControlTargets.NrMethods.Select(m => m.Key).ToList();

    /// <summary>What Auto picks: GITC Uplift, the method RHI Linux's Neural Rendering section and rhi-cli pick for every game.</summary>
    public const string AutoKey = "Uplift";

    /// <summary>The component an install step installs as (a Neural Rendering method's for Neural Rendering), or null.</summary>
    public static ManagedComponentKind? StepKind(TuneStep step)
        => step.Id == TuneComponentIds.NeuralRendering ? Find(step.Target)?.Managed : TuneComponentIds.Kind(step.Id);

    public static ControlTargets.NrMethod? Find(string? key)
        => ControlTargets.NrMethods.FirstOrDefault(m => m.Key.Equals(key ?? "", StringComparison.OrdinalIgnoreCase));

    /// <summary>Upstream's label; a key this build doesn't offer (the retired DX11 Bridge) shows as upstream names it.</summary>
    public static string Label(string? key) => Find(key)?.Label ?? key switch
    {
        "DLSS5ToolBridge" => "DLSS5 Tool + DX11 Bridge",
        "DLSS5Tool" => "DLSS5 Tool",
        _ => key ?? "",
    };
}

/// <summary>One component as the game has it now: installed, or why its row can't install it (null = it can).</summary>
public sealed record TuneComponentFacts(bool Installed, string? Blocked);

/// <summary>One DLSS / Streamline file as the game has it now.</summary>
public sealed record TuneDllFacts(bool Present, string? Version, IReadOnlyList<string> Versions);

/// <summary>Everything the planner needs to know about a game.</summary>
public sealed class TuneGameFacts
{
    public string GameName { get; init; } = "";
    /// <summary>Null when Tune can work in the game, else why not.</summary>
    public string? Blocker { get; init; }
    /// <summary>By <see cref="TuneComponentIds"/> id; a missing id is not offered for the game.</summary>
    public Dictionary<string, TuneComponentFacts> Components { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Extras: id → (resolved option, error when the wanted option can't be used).</summary>
    public Dictionary<string, (string? Option, string? Error)> ExtrasOption { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The DLL names OptiScaler can take in the game (its row's list).</summary>
    public IReadOnlyList<string> OsNames { get; init; } = [];

    /// <summary>Neural Rendering method key installed in the game, or null.</summary>
    public string? NrInstalled { get; init; }
    /// <summary>Method key → why it can't be used in the game (missing = it can).</summary>
    public Dictionary<string, string> NrBlocked { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, TuneDllFacts> Dlls { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Why the DLSS section can't swap this game's files (an orchestrated stack, a manifest rule...), or null.</summary>
    public string? DllBlocker { get; init; }

    /// <summary>Why the game's NVIDIA settings aren't offered (no NVIDIA GPU, a launcher that takes no variables...), or null.</summary>
    public string? NvidiaWhyNot { get; init; }
    public bool FrameGenerationOffered { get; init; }
    public bool FrameGenerationPresetOffered { get; init; }
    public bool FpsLimitOffered { get; init; }
    public bool TextureFilteringOffered { get; init; }
    /// <summary>The NVIDIA Override (Newest DLSS from the driver) is on for the game.</summary>
    public bool OverrideOn { get; init; }
    /// <summary>The game's current NVIDIA values (<see cref="TuneItemKeys"/> key → value).</summary>
    public Dictionary<string, string> NvidiaNow { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

public enum TuneStepKind { Install, Dll, Nvidia }

public sealed class TuneStep
{
    public TuneStepKind Kind { get; init; }
    /// <summary><see cref="TuneComponentIds"/> id, <see cref="TuneDllSlots"/> slot or <see cref="TuneItemKeys"/> key.</summary>
    public string Id { get; init; } = "";
    public string Label { get; init; } = "";
    /// <summary>What changes ("310.1.0 → 310.5.3", "Default → M - TF2"); empty for most installs.</summary>
    public string Detail { get; init; } = "";
    /// <summary>Version / value / option to apply.</summary>
    public string Target { get; init; } = "";
    /// <summary>Null = will run; else why it's skipped.</summary>
    public string? Skip { get; init; }
    public bool Runs => Skip is null;

    /// <summary>The preview's line for a step that runs ("Install RenoDX", "DLSS Super Resolution: 310.1.0 → 310.5.3").</summary>
    public string PlanLine => Kind == TuneStepKind.Install
        ? UiLocalizationService.Format("Tune.InstallLine", Label) + (Detail.Length > 0 ? $" ({Detail})" : "")
        : Detail.Length == 0 ? Label : $"{Label}: {Detail}";

    /// <summary>The preview's line for a skipped step ("RenoDX: No RenoDX mod for this game").</summary>
    public string SkipLine => $"{Label}: {Skip}";
}

public sealed class TunePlan
{
    public string? Blocker { get; init; }
    public List<TuneStep> Steps { get; } = [];
    public IEnumerable<TuneStep> Running => Steps.Where(s => s.Runs);
    public IEnumerable<TuneStep> Skipped => Steps.Where(s => !s.Runs);
}

public static class TunePlanner
{
    private static string T(string key) => UiLocalizationService.Text(key);
    private static string TF(string key, params object?[] args) => UiLocalizationService.Format(key, args);

    public static TunePlan Build(TunePreset preset, TuneGameFacts g)
    {
        var plan = new TunePlan { Blocker = g.Blocker };
        if (g.Blocker is not null) return plan;

        string? Already(string id) => g.Components.TryGetValue(id, out var c) && c.Installed ? T("Tune.AlreadyInstalled") : null;
        bool Installed(string id) => g.Components.TryGetValue(id, out var c) && c.Installed;
        string? Blocked(string id) => g.Components.TryGetValue(id, out var c) ? c.Blocked : T("Tune.NotOffered");
        void Install(string id, string? skip, string detail = "", string target = "")
            => plan.Steps.Add(new TuneStep { Kind = TuneStepKind.Install, Id = id, Label = TuneComponentIds.Label(id), Skip = skip, Detail = skip is null ? detail : "", Target = target });

        // ── ReShade ──
        if (preset.ReShade) Install(TuneComponentIds.ReShade, Already(TuneComponentIds.ReShade) ?? Blocked(TuneComponentIds.ReShade));

        // ── HDR mod ── (RHI Linux installs ReShade for them first, as upstream 2.9.6.6 does)
        var hdr = preset.HdrMod ?? "";
        if (hdr == TuneHdrMod.RenoDxElseLuma)
            hdr = Installed(TuneComponentIds.RenoDx) || Blocked(TuneComponentIds.RenoDx) is null ? TuneHdrMod.RenoDx : TuneHdrMod.Luma;
        if (hdr == TuneHdrMod.RenoDx)
            Install(TuneComponentIds.RenoDx, Already(TuneComponentIds.RenoDx)
                ?? (Installed(TuneComponentIds.Luma) ? T("Tune.LumaInstalled") : Blocked(TuneComponentIds.RenoDx)));
        else if (hdr == TuneHdrMod.Luma)
            Install(TuneComponentIds.Luma, Already(TuneComponentIds.Luma)
                ?? (Installed(TuneComponentIds.RenoDx) ? T("Tune.RenoDxInstalled") : Blocked(TuneComponentIds.Luma)));

        // ── Frame limiter ──
        if (preset.FrameLimiter == TuneLimiter.ReLimiter)
            Install(TuneComponentIds.ReLimiter, Already(TuneComponentIds.ReLimiter)
                ?? (Installed(TuneComponentIds.DisplayCommander) ? T("Tune.DcInstalled") : Blocked(TuneComponentIds.ReLimiter)));
        else if (preset.FrameLimiter == TuneLimiter.DisplayCommander)
            Install(TuneComponentIds.DisplayCommander, Already(TuneComponentIds.DisplayCommander)
                ?? (Installed(TuneComponentIds.ReLimiter) ? T("Tune.UlInstalled") : Blocked(TuneComponentIds.DisplayCommander)));

        // ── DOF Fix ──
        if (preset.DofFix)
            Install(TuneComponentIds.DofFix, Already(TuneComponentIds.DofFix)
                ?? (g.Components.ContainsKey(TuneComponentIds.DofFix) ? Blocked(TuneComponentIds.DofFix) : T("Tune.DofNotEligible")));

        // ── Extras: API wrappers (before OptiScaler) ──
        foreach (var id in TuneComponentIds.ExtraOrder.Take(2)) AddExtra(plan, preset, g, id);

        // ── OptiScaler ──
        if (preset.OptiScaler)
        {
            var name = preset.OsDllName ?? "";
            var skip = Already(TuneComponentIds.OptiScaler) ?? Blocked(TuneComponentIds.OptiScaler)
                ?? (name.Length > 0 && !g.OsNames.Contains(name, StringComparer.OrdinalIgnoreCase) ? TF("Tune.OsNameTaken", name) : null);
            Install(TuneComponentIds.OptiScaler, skip, name.Length > 0 ? TF("Tune.AsName", name) : "", name);
        }

        // ── Other Extras ── (and any Extra a later build adds, after them)
        foreach (var id in TuneComponentIds.ExtraOrder.Skip(2)) AddExtra(plan, preset, g, id);
        foreach (var id in preset.Extras.Keys.Where(k => !TuneComponentIds.ExtraOrder.Contains(k, StringComparer.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
            AddExtra(plan, preset, g, id);

        // ── Neural Rendering ──
        if (!string.IsNullOrEmpty(preset.NrMethod))
        {
            var auto = preset.NrMethod.Equals(TuneNr.Auto, StringComparison.OrdinalIgnoreCase);
            // RHI Linux's Neural Rendering section (and rhi-cli) picks GITC Uplift for every game, as upstream 2.9.6.10.
            var method = auto ? TuneNrMethods.AutoKey : preset.NrMethod;
            var label = TuneNrMethods.Label(method);
            var skip = g.NrInstalled is { } nr
                    ? nr.Equals(method, StringComparison.OrdinalIgnoreCase) ? T("Tune.AlreadyInstalled") : TF("Tune.OtherInstalled", TuneNrMethods.Label(nr))
                : TuneNrMethods.Find(method) is null ? TF("Tune.NrNotOffered", label)
                : g.NrBlocked.TryGetValue(method, out var why) ? $"{label}: {why}"
                : !auto && !string.IsNullOrEmpty(preset.NrAddonVersion) || !string.IsNullOrEmpty(preset.NrDllVersion) ? T("Tune.NrPinsNotYet")
                : null;
            plan.Steps.Add(new TuneStep
            {
                Kind = TuneStepKind.Install, Id = TuneComponentIds.NeuralRendering, Label = Language.L("Neural Rendering"),
                Detail = skip is null ? label + ", " + TF("Tune.NrDll", Language.L("latest")) : "", Target = method, Skip = skip,
            });
        }

        // ── DLSS / Streamline files ──
        foreach (var slot in TuneDllSlots.All)
        {
            var want = TuneDllSlots.Want(preset, slot);
            if (want.Length > 0) plan.Steps.Add(DllStep(slot, want, g.Dlls.GetValueOrDefault(slot), g));
        }

        // ── NVIDIA settings ──
        var wantMode = preset.Nvidia.TryGetValue(TuneItemKeys.MfgMode, out var m) ? m : g.NvidiaNow.GetValueOrDefault(TuneItemKeys.MfgMode);
        foreach (var (key, value) in OrderedNvidia(preset))
        {
            var item = TuneItems.Get(key);
            var label = item is null ? key : TuneItems.PlanLabel(item);
            string? skip;
            var detail = "";
            if (item is null) skip = TuneItems.IsNotOnLinux(key) ? T("Tune.NotOnLinux") : T("Tune.UnknownSetting");
            else
            {
                skip = item.Needs switch
                {
                    TuneItemNeeds.FpsLimit => g.FpsLimitOffered ? null : T("Tune.FpsNotOffered"),
                    TuneItemNeeds.TextureFiltering => g.TextureFilteringOffered ? null : T("Tune.TextureNotOffered"),
                    _ => g.NvidiaWhyNot,
                };
                if (skip is null && item.Slot is { } slot && !HasUsableDll(g, slot)) skip = TF("Tune.NoDll", TuneDllSlots.Label(slot));
                if (skip is null && item.Needs == TuneItemNeeds.FrameGeneration && !g.FrameGenerationOffered) skip = T("Tune.MfgNotOffered");
                if (skip is null && item.Needs == TuneItemNeeds.FrameGenerationPreset && !g.FrameGenerationPresetOffered) skip = T("Tune.FgPresetNotOffered");
                if (skip is null && key == TuneItemKeys.MfgFrameCount && wantMode != TuneItems.MfgFixed.ToString()) skip = T("Tune.NeedsFixed");
                if (skip is null && key is TuneItemKeys.MfgDynamicMaxCount or TuneItemKeys.MfgDynamicTargetFps && wantMode != TuneItems.MfgDynamic.ToString()) skip = T("Tune.NeedsDynamic");
                if (skip is null && !item.Choices().Any(c => c.Value.Equals(value, StringComparison.OrdinalIgnoreCase))) skip = TF("Tune.ValueNotOnLinux", value);
                if (skip is null)
                {
                    var target = item.Format(value);
                    if (g.NvidiaNow.TryGetValue(key, out var now))
                    {
                        if (now.Equals(value, StringComparison.OrdinalIgnoreCase)) skip = TF("Tune.Already", target);
                        else detail = $"{item.Format(now)} → {target}";
                    }
                    else detail = target;
                }
            }
            plan.Steps.Add(new TuneStep { Kind = TuneStepKind.Nvidia, Id = key, Label = label, Detail = skip is null ? detail : "", Target = value, Skip = skip });
        }
        return plan;
    }

    /// <summary>The preset's NVIDIA values in the editor's order (upstream's), then any this build doesn't list.</summary>
    public static IEnumerable<(string Key, string Value)> OrderedNvidia(TunePreset preset)
    {
        foreach (var item in TuneItems.All)
            if (preset.Nvidia.TryGetValue(item.Key, out var v)) yield return (item.Key, v);
        foreach (var (k, v) in preset.Nvidia.Where(kv => TuneItems.Get(kv.Key) is null).OrderBy(kv => kv.Key, StringComparer.Ordinal))
            yield return (k, v);
    }

    private static bool HasUsableDll(TuneGameFacts g, string slot)
        => g.Dlls.TryGetValue(slot, out var f) && f.Present && !(slot != TuneDllSlots.Fg && IsV1(f.Version));

    private static bool IsV1(string? version) => version?.StartsWith("1.", StringComparison.Ordinal) == true;

    private static TuneStep DllStep(string slot, string want, TuneDllFacts? f, TuneGameFacts g)
    {
        var label = TuneDllSlots.Label(slot);
        string? target = null, skip = null, detail = null;
        if (g.DllBlocker is { } blocked) skip = blocked;
        else if (f is null || !f.Present) skip = TF("Tune.NoDllFile", label);
        else if (slot != TuneDllSlots.Fg && IsV1(f.Version)) skip = T("Tune.Version1");
        else if (want.Equals(TuneDll.DriverOverride, StringComparison.OrdinalIgnoreCase))
        {
            if (slot == TuneDllSlots.Sl) skip = T("Tune.SlNoOverride");
            else if (g.NvidiaWhyNot is { } why) skip = why;
            else if (g.OverrideOn) skip = T("Tune.OverrideAlreadyOn");
            else { target = TuneDll.DriverOverride; detail = $"{f.Version ?? "?"} → {Language.L("NVIDIA Override")}"; }
        }
        else if (g.OverrideOn && slot != TuneDllSlots.Sl) skip = T("Tune.OverrideOn");
        else if (want.Equals(TuneDll.Custom, StringComparison.OrdinalIgnoreCase)) skip = T("Tune.NoCustomDlss");
        else
        {
            var newest = want.Equals(TuneDll.Newest, StringComparison.OrdinalIgnoreCase);
            target = newest ? f.Versions.FirstOrDefault() : f.Versions.FirstOrDefault(v => v.Equals(want, StringComparison.OrdinalIgnoreCase));
            if (newest && string.IsNullOrEmpty(target)) skip = T("Tune.NoVersions");
            else if (string.IsNullOrEmpty(target)) skip = TF("Tune.VersionNotAvailable", want);
            else if (SameVersion(f.Version, target)) skip = TF("Tune.Already", target);
        }
        return new TuneStep
        {
            Kind = TuneStepKind.Dll, Id = slot, Label = label, Target = target ?? "", Skip = skip,
            Detail = skip is null ? detail ?? $"{f?.Version ?? "?"} → {target}" : "",
        };
    }

    /// <summary>"310.5.3" vs "310.5.3.0": compared as RHI shows them (trailing ".0" parts trimmed).</summary>
    public static bool SameVersion(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        static string Trim(string v)
        {
            var t = v.Trim();
            while (t.EndsWith(".0", StringComparison.Ordinal) && t.Count(c => c == '.') > 2) t = t[..^2];
            return t;
        }
        return Trim(a).Equals(Trim(b), StringComparison.OrdinalIgnoreCase);
    }

    private static void AddExtra(TunePlan plan, TunePreset preset, TuneGameFacts g, string id)
    {
        if (!preset.Extras.TryGetValue(id, out var wanted)) return;
        var componentId = TuneComponentIds.ExtraPrefix + id;
        var target = TuneComponentIds.ExtraTarget(id);
        var (option, error) = g.ExtrasOption.TryGetValue(id, out var o) ? o : (wanted, null);
        string? skip = target is null ? T("Tune.UnknownExtra")
            : target.Managed is null ? TF("Tune.ExtraNotAvailable", target.NotAvailable ?? "")
            : g.Components.TryGetValue(componentId, out var c) && c.Installed ? T("Tune.AlreadyInstalled")
            : g.Components.TryGetValue(componentId, out var blocked) ? blocked.Blocked ?? error
            : T("Tune.NotOffered");
        plan.Steps.Add(new TuneStep
        {
            Kind = TuneStepKind.Install, Id = componentId, Label = target?.Label ?? id,
            Detail = skip is null && !string.IsNullOrEmpty(option) ? TF("Tune.AsName", option) : "", Target = option ?? "", Skip = skip,
        });
    }

    /// <summary>What untuning will do, newest first, as lines for the confirmation ("Remove RenoDX", "DLSS Super Resolution back to 310.1.0").</summary>
    public static List<string> DescribeUndo(TunedGameState st)
    {
        var lines = new List<string>();
        foreach (var e in Enumerable.Reverse(st.Entries))
        {
            switch (e.Kind)
            {
                case TuneEntryKind.Component:
                    lines.Add(e.Id == TuneComponentIds.NeuralRendering && e.NrMethod is not null
                        ? TF("Tune.RemoveNr", TuneNrMethods.Label(e.NrMethod))
                        : TF("Tune.RemoveLine", TuneComponentIds.Label(e.Id)));
                    break;
                case TuneEntryKind.Dll:
                    lines.Add(e.Files.All(f => f.HadOriginal) && e.Files.Count > 0
                        ? TF("Tune.BackToBefore", TuneDllSlots.Label(e.Id))
                        : TF("Tune.BackToOwn", TuneDllSlots.Label(e.Id)));
                    break;
                case TuneEntryKind.Nvidia:
                    foreach (var slot in e.OverrideSlots) lines.Add(TF("Tune.OverrideOffFor", TuneDllSlots.Label(slot)));
                    foreach (var item in TuneItems.All)
                        if (e.Before.TryGetValue(item.Key, out var before) && !before.Equals(e.After.GetValueOrDefault(item.Key), StringComparison.OrdinalIgnoreCase))
                            lines.Add(TF("Tune.BackTo", TuneItems.PlanLabel(item), item.Format(before)));
                    break;
                default:
                    if (!lines.Contains(T("Tune.NamesBack"))) lines.Add(T("Tune.NamesBack"));
                    break;
            }
        }
        return lines;
    }
}
