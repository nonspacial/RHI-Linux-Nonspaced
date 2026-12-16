// TuneControl.cs -- #347 (upstream 2.9.6.10 Services/ControlCommands.Presets.cs, the Tune part): rhi-cli's preset values. A
// request names a setting by upstream's field name, an Extra's name or an NVIDIA item's key, and a value in upstream's words
// ("on", "leave", "newest", "nvidia-override", "M - TF2", "4x"). No UI here, so it is unit-tested.

using System.Text.Json.Nodes;
using RHI.Desktop.Cli;

namespace RHI.Desktop.Tune;

public static class TuneControl
{
    /// <summary>The lists a preset's values are checked against (RHI's own, passed in so this stays testable).</summary>
    public sealed class Lists
    {
        /// <summary>DLL field → versions RHI offers.</summary>
        public IReadOnlyDictionary<string, IReadOnlyList<string>> DllVersions { get; init; } = new Dictionary<string, IReadOnlyList<string>>();
        public IReadOnlyList<string> NrDllVersions { get; init; } = [];
        public IReadOnlyList<string> OsDllNames { get; init; } = [];
        public Func<string, IReadOnlyList<string>?> ExtraOptions { get; init; } = _ => null;
    }

    /// <summary>A preset's own settings, besides the Extras and the NVIDIA items (upstream's names).</summary>
    public static readonly IReadOnlyList<string> Fields =
    [
        nameof(TunePreset.ReShade), nameof(TunePreset.HdrMod), nameof(TunePreset.FrameLimiter), nameof(TunePreset.DofFix),
        nameof(TunePreset.OptiScaler), nameof(TunePreset.OsDllName), nameof(TunePreset.NrMethod), nameof(TunePreset.NrAddonVersion),
        nameof(TunePreset.NrDllVersion), nameof(TunePreset.DlssSr), nameof(TunePreset.DlssRr), nameof(TunePreset.DlssFg), nameof(TunePreset.Streamline),
    ];

    /// <summary>The one name in <paramref name="names"/> that <paramref name="wanted"/> means (case, spaces and dashes aside), or null.</summary>
    public static string? MatchName(IEnumerable<string> names, string? wanted)
    {
        var norm = ControlTargets.Normalize(wanted ?? "");
        if (norm.Length == 0) return null;
        var hits = names.Where(n => ControlTargets.Normalize(n) == norm).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return hits.Count == 1 ? hits[0] : null;
    }

    /// <summary>Reads <c>Name=Value</c> lines. False with the reason when one can't be read.</summary>
    public static bool TryParseValues(string? raw, out List<(string Name, string Value)> values, out string? error)
    {
        values = [];
        error = null;
        foreach (var line in (raw ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = line.IndexOf('=');
            if (eq <= 0 || line[..eq].Trim().Length == 0)
            {
                error = $"'{line}' isn't Name=Value.";
                return false;
            }
            values.Add((line[..eq].Trim(), line[(eq + 1)..].Trim()));
        }
        return true;
    }

    public static IReadOnlyList<string> SplitNames(string? raw)
        => (raw ?? "").Split([';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static bool? ParseOnOff(string? raw) => ControlTargets.Normalize(raw ?? "") switch
    {
        "on" or "yes" or "true" or "1" or "install" => true,
        "off" or "no" or "false" or "0" or "leave" or "none" => false,
        _ => null,
    };

    private static bool IsLeave(string value) => ControlTargets.Normalize(value) is "" or "leave" or "none" or "off";
    private static bool IsDefault(string value) => ControlTargets.Normalize(value) is "default" or "auto";

    /// <summary>Changes one setting of <paramref name="p"/> the way the preset editor does. Null = done, else why not.</summary>
    public static string? Apply(TunePreset p, string name, string value, Lists lists)
    {
        value = value.Trim();
        if (MatchName(Fields, name) is { } field) return ApplyField(p, field, value, lists);
        if (ControlTargets.Find(name) is { Kind: ControlTargets.Kind.Extra } extra)
        {
            if (value.Length == 0 || ParseOnOff(value) == false) { p.Extras.Remove(extra.AppId); return null; }
            if (ParseOnOff(value) == true || IsDefault(value)) { p.Extras[extra.AppId] = ""; return null; }
            var options = lists.ExtraOptions(extra.AppId) ?? [];
            if (MatchName(options, value) is not { } option)
                return $"'{value}' isn't an option of {extra.Name}. Use on, leave{(options.Count > 0 ? ", " + string.Join(", ", options) : "")}.";
            p.Extras[extra.AppId] = option;
            return null;
        }
        var item = TuneItems.Get(MatchName(TuneItems.All.Select(i => i.Key), name))
                   ?? TuneItems.All.SingleOrDefault(i => ControlTargets.Normalize(i.Label()) == ControlTargets.Normalize(name));
        if (item is not null)
        {
            if (value.Length == 0 || value.Equals("leave", StringComparison.OrdinalIgnoreCase)) { p.Nvidia.Remove(item.Key); return null; }
            var choices = item.Choices();
            var stored = choices.FirstOrDefault(c => c.Label.Equals(value, StringComparison.OrdinalIgnoreCase)).Value
                         ?? choices.FirstOrDefault(c => c.Value.Equals(value, StringComparison.OrdinalIgnoreCase)).Value
                         ?? (choices.Where(c => ControlTargets.Normalize(c.Label) is var l && (l == ControlTargets.Normalize(value) || l.StartsWith(ControlTargets.Normalize(value) + "tf", StringComparison.Ordinal)))
                             .Select(c => c.Value).Distinct().ToList() is [var single] ? single : null);
            if (stored is null) return $"'{value}' isn't a value of {item.Key}. Use one of: {string.Join(", ", choices.Select(c => c.Label))}.";
            p.Nvidia[item.Key] = stored;
            return null;
        }
        if (TuneItemKeys.NotOnLinux.Contains(MatchName(TuneItemKeys.NotOnLinux, name) ?? "", StringComparer.OrdinalIgnoreCase))
            return $"{name} is an NVIDIA driver profile setting; there is no NVIDIA driver profile under Wine/Proton, so RHI Linux can't set it.";
        return $"A Tune preset has no setting called '{name}'.";
    }

    private static string? ApplyField(TunePreset p, string field, string value, Lists lists)
    {
        string Bad(params string[] valid) => $"'{value}' isn't a value of {field}. Use one of: {string.Join(", ", valid)}.";
        var norm = ControlTargets.Normalize(value);
        switch (field)
        {
            case nameof(TunePreset.ReShade) or nameof(TunePreset.DofFix) or nameof(TunePreset.OptiScaler):
                if (ParseOnOff(value) is not { } on) return Bad("on", "leave");
                if (field == nameof(TunePreset.ReShade)) p.ReShade = on;
                else if (field == nameof(TunePreset.DofFix)) p.DofFix = on;
                else p.OptiScaler = on;
                return null;
            case nameof(TunePreset.HdrMod):
                if (IsLeave(value)) p.HdrMod = TuneHdrMod.None;
                else if (MatchName([TuneHdrMod.RenoDx, TuneHdrMod.Luma, TuneHdrMod.RenoDxElseLuma], value) is { } mod) p.HdrMod = mod;
                else return Bad("leave", "renodx", "luma", "renodx-else-luma");
                return null;
            case nameof(TunePreset.FrameLimiter):
                if (IsLeave(value)) p.FrameLimiter = TuneLimiter.None;
                else if (MatchName([TuneLimiter.ReLimiter, TuneLimiter.DisplayCommander], value) is { } limiter) p.FrameLimiter = limiter;
                else return Bad("leave", "relimiter", "display-commander");
                return null;
            case nameof(TunePreset.OsDllName):
                if (value.Length == 0 || IsDefault(value)) p.OsDllName = "";
                else if (MatchName(lists.OsDllNames, value) is { } dll) p.OsDllName = dll;
                else return Bad([.. lists.OsDllNames.Prepend("default")]);
                return null;
            case nameof(TunePreset.NrMethod):
            {
                string method;
                if (IsLeave(value)) method = TuneNr.None;
                else if (norm == "auto") method = TuneNr.Auto;
                else if (ControlTargets.FindNrMethod(value) is { } found) method = found.Key;
                else return Bad([.. ControlTargets.NrMethods.Select(m => m.Name).Prepend("auto").Prepend("leave")]);
                if (method != p.NrMethod) p.NrAddonVersion = ""; // versions belong to one method
                p.NrMethod = method;
                return null;
            }
            case nameof(TunePreset.NrAddonVersion):
                if (value.Length == 0 || norm is "latest" or "default") { p.NrAddonVersion = ""; return null; }
                return "RHI Linux doesn't pin a Neural Rendering add-on version in a preset yet; use latest.";
            case nameof(TunePreset.NrDllVersion):
                if (value.Length == 0 || norm is "latest" or "default") p.NrDllVersion = "";
                else if (lists.NrDllVersions.FirstOrDefault(v => v.Equals(value, StringComparison.OrdinalIgnoreCase)) is { } nr) p.NrDllVersion = nr;
                else return Bad([.. lists.NrDllVersions.Prepend("latest")]);
                return null;
            default: // the DLSS / Streamline files
            {
                var streamline = field == nameof(TunePreset.Streamline);
                var versions = lists.DllVersions.TryGetValue(field, out var list) ? list : [];
                string stored;
                if (IsLeave(value)) stored = TuneDll.Leave;
                else if (norm is "newest" or "latest") stored = TuneDll.Newest;
                else if (norm == "custom") stored = TuneDll.Custom;
                else if (norm == "nvidiaoverride" && !streamline) stored = TuneDll.DriverOverride;
                else if (versions.FirstOrDefault(v => v.Equals(value, StringComparison.OrdinalIgnoreCase)) is { } version) stored = version;
                else return Bad([.. new[] { "leave", "newest", "custom" }.Concat(streamline ? [] : ["nvidia-override"]).Concat(versions)]);
                if (field == nameof(TunePreset.DlssSr)) p.DlssSr = stored;
                else if (field == nameof(TunePreset.DlssRr)) p.DlssRr = stored;
                else if (field == nameof(TunePreset.DlssFg)) p.DlssFg = stored;
                else p.Streamline = stored;
                return null;
            }
        }
    }

    /// <summary>A preset's settings under the names <see cref="Apply"/> takes; only what it changes (upstream's TunePresetJson).</summary>
    public static JsonObject PresetJson(TunePreset p, int tunedGames)
    {
        var settings = new JsonObject();
        void Add(string name, string? value) { if (!string.IsNullOrEmpty(value)) settings[name] = value; }
        if (p.ReShade) Add(nameof(p.ReShade), "on");
        Add(nameof(p.HdrMod), p.HdrMod);
        Add(nameof(p.FrameLimiter), p.FrameLimiter);
        if (p.DofFix) Add(nameof(p.DofFix), "on");
        if (p.OptiScaler) Add(nameof(p.OptiScaler), "on");
        Add(nameof(p.OsDllName), p.OsDllName);
        Add(nameof(p.NrMethod), p.NrMethod is null or "" or TuneNr.Auto ? p.NrMethod : ControlTargets.FindNrMethod(p.NrMethod)?.Name ?? p.NrMethod);
        Add(nameof(p.NrAddonVersion), p.NrAddonVersion);
        Add(nameof(p.NrDllVersion), p.NrDllVersion);
        Add(nameof(p.DlssSr), p.DlssSr);
        Add(nameof(p.DlssRr), p.DlssRr);
        Add(nameof(p.DlssFg), p.DlssFg);
        Add(nameof(p.Streamline), p.Streamline);
        foreach (var (id, option) in p.Extras)
            settings[TuneComponentIds.ExtraTarget(id)?.Name ?? id] = string.IsNullOrEmpty(option) ? "on" : option;
        foreach (var (key, value) in p.Nvidia) settings[key] = TuneItems.Get(key)?.Format(value) ?? value;
        return new JsonObject
        {
            ["id"] = p.Id,
            ["name"] = p.Name,
            ["builtIn"] = TunePresetStore.IsBuiltIn(p.Id),
            ["hidden"] = p.Hidden,
            ["tunedGames"] = tunedGames,
            ["settings"] = settings,
        };
    }
}
