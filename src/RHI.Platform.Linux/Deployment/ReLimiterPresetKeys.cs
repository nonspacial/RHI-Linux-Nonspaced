namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// #359 (upstream 2.9.6.10 <c>ReLimiterPresetKeys</c>): ReLimiter's Previous / Next OSD preset, Move OSD, Blackout other
/// monitors and OLED Care keys. Each has a name in ReLimiter's shared presets file (<c>presets.ini [Presets]</c>) and
/// another in a game's <c>relimiter.ini [FrameLimiter]</c> (ReLimiter's config.cpp). Linux: the values live in RHI's
/// settings and the global relimiter.ini; ReLimiter's own presets.ini is in each game's Wine prefix (its
/// <c>%LocalAppData%</c>), so there is no one shared file for Settings to show (see UPSTREAM.md, lane relimiter).
/// </summary>
public static class ReLimiterPresetKeys
{
    /// <summary>One key: its presets.ini name and its relimiter.ini name.</summary>
    public sealed record Bind(string PresetKey, string GameKey);

    public static IReadOnlyList<Bind> Keys { get; } =
    [
        new("prev_key", "osd_preset_prev_key"),
        new("next_key", "osd_preset_next_key"),
        new("position_cycle_key", "osd_position_cycle_key"),
        new("blackout_key", "blackout_key"),
        new("oled_care_key", "oled_care_key"),
    ];

    /// <summary>
    /// Every key by its presets.ini name, in ReLimiter's key-name form ("" = no key); a name RHI can't read is dropped to
    /// "". Unknown entries are left out.
    /// </summary>
    public static Dictionary<string, string> Normalize(IReadOnlyDictionary<string, string>? values)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var bind in Keys)
        {
            var value = values is not null && values.TryGetValue(bind.PresetKey, out var v) ? v : null;
            result[bind.PresetKey] = ReLimiterIniEditor.TryParseHotkey(value, out var binding) ? ReLimiterIniEditor.HotkeyName(binding) : "";
        }
        return result;
    }

    /// <summary>Writes every key into a relimiter.ini's [FrameLimiter] (upstream <c>WriteToGameIni</c>). True when a line changed.</summary>
    public static bool WriteToGameIni(List<string> lines, IReadOnlyDictionary<string, string> values)
    {
        var changed = false;
        var normalized = Normalize(values);
        foreach (var bind in Keys)
            changed |= IniLines.Set(lines, ReLimiterIniEditor.Section, bind.GameKey, normalized[bind.PresetKey]);
        return changed;
    }

    /// <summary>The keys a relimiter.ini holds (by presets.ini name); a key it does not have is left out.</summary>
    public static Dictionary<string, string> ReadFromGameIni(IReadOnlyList<string> lines)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var bind in Keys)
            if (IniLines.Get(lines, ReLimiterIniEditor.Section, bind.GameKey) is { } value) result[bind.PresetKey] = value;
        return result;
    }
}
