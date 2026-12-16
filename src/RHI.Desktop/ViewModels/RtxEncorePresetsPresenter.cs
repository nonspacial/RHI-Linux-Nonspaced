using RHI.Desktop.Localization;
using RHI.Platform.Linux.Persistence;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.ViewModels;

/// <summary>
/// #363 (upstream 2.9.5 <c>BuildRtxEncorePresetsPanel</c>): the "Presets" panel at the top of RTX Encore's ⚙ — six slots of
/// the user's own presets shared by every game, with Apply, Save current / Overwrite and "…" (rename or clear), the same
/// flow as OptiScaler's user slots. Save stores every ⚙ setting of this game; Apply writes them to this game's
/// <c>rtx-encore.jsonc</c> (one journaled write); the Neural Rendering file and the DLL name stay as they are per game.
/// </summary>
public sealed class RtxEncorePresetsPresenter
{
    private static string T(string key) => UiLocalizationService.Text(key);
    private static string TF(string key, params object?[] args) => UiLocalizationService.Format(key, args);

    public const int SlotCount = RtxEncorePresetStore.SlotCount;

    private readonly MainWindowViewModel _shell;
    private readonly RtxEncorePresetStore _store;
    private readonly RtxEncorePreset?[] _slots;

    public RtxEncorePresetsPresenter(MainWindowViewModel shell, RtxEncorePresetStore store)
    {
        _shell = shell;
        _store = store;
        _slots = store.Load();
    }

    /// <summary>The slot last picked, kept while RHI runs (the ⚙ reopens after Apply), as upstream.</summary>
    public static int SelectedSlot { get; set; } = -1;

    /// <summary>The slot the dropdown opens on: the last picked, else the first that holds a preset.</summary>
    public int InitialSlot => SelectedSlot is >= 0 and < SlotCount ? SelectedSlot : Math.Max(0, Array.FindIndex(_slots, slot => slot is not null));

    public IReadOnlyList<string> SlotLabels => Enumerable.Range(0, SlotCount).Select(Label).ToArray();

    public RtxEncorePreset? Slot(int index) => _slots[index];

    public string Label(int index) => _slots[index] switch
    {
        null => TF("Rep.SlotEmpty", index + 1),
        { Name: { Length: > 0 } name } => name,
        _ => TF("Rep.Slot", index + 1)
    };

    /// <summary>Whether the game's RTX Encore can take or give a preset (RHI's RTX Encore installed).</summary>
    public bool CanEdit => _shell.RtxEncorePresetValues() is not null;

    /// <summary>
    /// Sol r4 S16: Save current / Overwrite can be used now: RTX Encore is installed and no ⚙ write is still waiting to land
    /// (the preset would otherwise hold the value before it).
    /// </summary>
    public bool CanSave => CanEdit && !_shell.RtxEncoreWriteInFlight;

    /// <summary>Sol r4 S16: an RTX Encore ⚙ write started or landed (<see cref="CanSave"/> may have changed).</summary>
    public event EventHandler? WritesChanged
    {
        add => _shell.RtxEncoreWritesChanged += value;
        remove => _shell.RtxEncoreWritesChanged -= value;
    }

    /// <summary>
    /// Saves this game's settings into <paramref name="index"/> (a used slot keeps its name). The status line. Sol r4 S16:
    /// the settings are read inside RTX Encore's gate, after every ⚙ write queued before.
    /// </summary>
    public async Task<string> SaveSlotAsync(int index)
    {
        if (await _shell.RtxEncorePresetValuesAsync() is not { } values) return T("Rep.InstallFirst");
        var preset = _slots[index] ?? new RtxEncorePreset();
        var before = _slots[index];
        _slots[index] = new RtxEncorePreset { Name = preset.Name, Values = new Dictionary<string, string>(values, StringComparer.Ordinal) };
        if (Persist() is { } refused) { _slots[index] = before; return refused; }
        return TF("Rep.Saved", Label(index));
    }

    /// <summary>Renames a used slot (blank = its number). The refusal, or null.</summary>
    public string? Rename(int index, string? name)
    {
        if (_slots[index] is not { } preset) return null;
        var before = preset.Name;
        preset.Name = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        if (Persist() is { } refused) { preset.Name = before; return refused; }
        return null;
    }

    /// <summary>Empties a slot. The refusal, or null.</summary>
    public string? Clear(int index)
    {
        var before = _slots[index];
        _slots[index] = null;
        if (Persist() is { } refused) { _slots[index] = before; return refused; }
        return null;
    }

    /// <summary>Writes the slot's preset to this game. The status line.</summary>
    public async Task<string> ApplyAsync(int index)
    {
        if (_slots[index] is not { } preset) return T("Rep.EmptyTip");
        var result = await _shell.ApplyRtxEncorePresetAsync(preset);
        return result.Success ? TF("Rep.Applied", Label(index)) : UiLocalizationService.Present(result.Message);
    }

    // The view models' one save path (a refused save is logged and reported with what was not saved, as every store's).
    private string? Persist() => ParityPersistence.TryPersist(() => _store.Save(_slots), "Rep.WhatPresets");
}
