using RHI.Core.Models;
using RHI.Platform.Linux.Settings;

namespace RHI.Platform.Linux.Deployment;

// #363 (upstream 2.9.5 37a9fd8d "RTX Encore user presets"): save a game's RTX Encore settings into one of six named slots and
// apply them to any other game.
public sealed partial class RtxEncoreDeploymentService
{
    /// <summary>
    /// The values of every ⚙ setting in this game's <c>rtx-encore.jsonc</c> (a setting the file lacks is its default, as
    /// upstream's Save current), keyed "section|key"; null while RHI's RTX Encore is not installed.
    /// </summary>
    public IReadOnlyDictionary<string, string>? PresetValues(DetectedGame game)
    {
        if (ConfigPath(game) is not { } path) return null;
        var text = RtxEncoreConfig.Read(path);
        return RtxEncoreSettings.All.ToDictionary(setting => RtxEncorePresetStore.KeyOf(setting.Section, setting.Key),
            setting => RtxEncoreSettings.ValueOf(text, setting), StringComparer.Ordinal);
    }

    /// <summary>
    /// Writes <paramref name="preset"/>'s values into this game's <c>rtx-encore.jsonc</c> in one journaled operation on RTX
    /// Encore's record. Only the settings the ⚙ shows are written (a preset from another RHI may hold fewer or more); the
    /// Neural Rendering file and the DLL name stay as they are for each game.
    /// </summary>
    private Task<ComponentOperationResult> ApplyPresetCoreAsync(DetectedGame game, RtxEncorePreset preset, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preset);
        if (ConfigPath(game) is not { } path)
            return Task.FromResult(ComponentOperationResult.Fail(ComponentSettingsFile.NotInstalledPrefix + DisplayName));
        var writes = RtxEncoreSettings.All
            .Select(setting => (setting, Value: preset.Values.GetValueOrDefault(RtxEncorePresetStore.KeyOf(setting.Section, setting.Key))))
            .Where(write => write.Value is not null && IsValid(write.setting, write.Value))
            .ToArray();
        return ComponentSettingsFile.WriteAsync(_journal, _records, game, ManagedComponentKind.RtxEncore, DisplayName, path, () =>
        {
            foreach (var (setting, value) in writes) RtxEncoreConfig.SetInFile(path, setting.Section, setting.Key, value!);
        }, cancellationToken);
    }

    // A value the ⚙ could have written (a hand-edited presets file can't put anything else into the game's file).
    private static bool IsValid(RtxEncoreSetting setting, string value)
        => setting.Values.Count == 0
            ? int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var number)
              && number >= setting.Min && number <= setting.Max
            : setting.Values.Contains(value, StringComparer.OrdinalIgnoreCase) || (setting.IsBool && value is "true" or "false");
}
