using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Persistence;

namespace RHI.Platform.Linux.Settings;

/// <summary>
/// #363 (upstream 2.9.5 <c>RtxEncorePreset</c>): a user-made RTX Encore preset — the values of the settings in RTX Encore's
/// ⚙, as <c>rtx-encore.jsonc</c> holds them. Keys are "section|key" (nested sections "parent/child|key").
/// </summary>
public sealed class RtxEncorePreset
{
    public string? Name { get; set; }
    public Dictionary<string, string> Values { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>The presets file: always <see cref="RtxEncorePresetStore.SlotCount"/> slots (null = empty).</summary>
public sealed class RtxEncorePresetFile
{
    public List<RtxEncorePreset?> Slots { get; set; } = [];
}

/// <summary>
/// #363 (upstream 2.9.5 <c>RtxEncorePresetService</c>): the user's own RTX Encore presets, six slots shared by every game,
/// in <c>~/.config/rhi-linux/rtx-encore-presets.json</c> (upstream: <c>rtx_encore_presets.json</c> in its data folder). An
/// unreadable file shows empty slots and refuses saves (the store quarantines it).
/// </summary>
public sealed class RtxEncorePresetStore
{
    public const int SlotCount = 6;

    private readonly JsonFileStore<RtxEncorePresetFile> _file;

    public RtxEncorePresetStore(string? path = null)
        => _file = new JsonFileStore<RtxEncorePresetFile>(path ?? Path.Combine(LinuxPaths.RhiConfig, "rtx-encore-presets.json"));

    public string FilePath => _file.FilePath;

    /// <summary>Exactly <see cref="SlotCount"/> entries (null = empty slot). Never throws.</summary>
    public RtxEncorePreset?[] Load()
    {
        var result = new RtxEncorePreset?[SlotCount];
        var loaded = _file.Load().Value?.Slots ?? [];
        for (var i = 0; i < SlotCount && i < loaded.Count; i++) result[i] = loaded[i];
        return result;
    }

    /// <summary>Saves every slot. Throws <see cref="JsonStoreUnavailableException"/> while an unreadable file is on disk.</summary>
    public void Save(IReadOnlyList<RtxEncorePreset?> slots)
        => _file.Save(new RtxEncorePresetFile { Slots = Enumerable.Range(0, SlotCount).Select(i => i < slots.Count ? slots[i] : null).ToList() });

    /// <summary>A preset's key for one setting.</summary>
    public static string KeyOf(string section, string key) => section + "|" + key;
}
