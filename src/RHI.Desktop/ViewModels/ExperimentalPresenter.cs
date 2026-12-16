using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;

namespace RHI.Desktop.ViewModels;

/// <summary>One urti.ini setting in URTI's ⚙ (upstream <c>UrtiSetting</c>): its key, the code keys of its label and help, URTI's default and choices.</summary>
public sealed record UrtiSetting(string Key, string LabelKey, string HelpKey, string Default, bool AtStart, IReadOnlyList<string> Values, IReadOnlyList<string>? NameKeys = null);

/// <summary>One CRCGI setting in its ⚙ (upstream <c>CrcgiSetting</c>): a uniform in the effect's preset section, or a compile-time switch.</summary>
public sealed record CrcgiSetting(string Key, string LabelKey, string HelpKey, bool IsDefine, IReadOnlyList<string> Values, IReadOnlyList<string> Displays, string Default, bool Quality);

/// <summary>
/// w15/experimental (#367): what URTI's and CRCGI's ⚙ show and change (upstream DetailPanelBuilder.Experimental.Urti /
/// CrcgiSettings). Every write goes through the managed component service (journaled, behind its guards); the status line
/// says what happened and the rows are probed again.
/// </summary>
public sealed class ExperimentalPresenter(LinuxManagedComponentService components)
{
    private static string T(string key) => UiLocalizationService.Text(key);

    private static string F(double v) => v.ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture);

    private static readonly string[] OffOnKeys = ["Exp.Off", "Exp.On"];

    /// <summary>
    /// URTI's settings and defaults (urti_addon.cpp ReadSettings, as upstream lists them). Linux: Calibration, Capture length
    /// and Reflection F0 are dropdowns of upstream's sensible values (upstream: text boxes); a value set by hand is listed too.
    /// </summary>
    public static readonly IReadOnlyList<UrtiSetting> UrtiSettings =
    [
        new("live", "Urti.StartOn", "Urti.StartOnTip", "0", true, ["0", "1"], OffOnKeys),
        new("shadow_rays", "Urti.ShadowRays", "Urti.ShadowRaysTip", "2", false, ["1", "2", "3", "4"]),
        new("calibration_interval", "Urti.Calibration", "Urti.CalibrationTip", "180", true, ["30", "60", "120", "180", "300", "600"]),
        new("capture_presents", "Urti.Capture", "Urti.CaptureTip", "4", true, ["1", "2", "4", "8"]),
        new("reflect_f0", "Urti.F0", "Urti.F0Tip", "0.04", false, ["0.02", "0.04", "0.08", "0.15", "0.3"]),
        new("jitter", "Urti.Jitter", "Urti.JitterTip", "2", false, ["0", "1", "2"], ["Exp.Off", "Urti.JitterFrame", "Urti.JitterFull"]),
        new("ui_photo", "Urti.UiPhoto", "Urti.UiPhotoTip", "1", false, ["0", "1"], OffOnKeys),
        new("sun_measure", "Urti.Sun", "Urti.SunTip", "1", false, ["0", "1"], OffOnKeys),
    ];

    /// <summary>The UI zone key (a text box: four fractions of the screen, or empty for none).</summary>
    public const string UrtiZoneKey = "ui_zone";

    /// <summary>CRCGI v3's settings and defaults (CRCGI_v3.fx; README: every setting at 1 or half its range), upstream's list.</summary>
    public static readonly IReadOnlyList<CrcgiSetting> CrcgiSettings =
    [
        new("Intensity", "Crcgi.Intensity", "Crcgi.IntensityTip", false, [F(0.5), F(0.75), F(1), F(1.25), F(1.5), F(2), F(3)], ["0.5", "0.75", "1 *", "1.25", "1.5", "2", "3"], F(1), false),
        new("ShadowAmount", "Crcgi.Shadow", "Crcgi.ShadowTip", false, [F(-0.5), F(0), F(0.5), F(1)], ["-0.5", "0", "0.5", "1 *"], F(1), false),
        new("Multibounce", "Crcgi.Multibounce", "Crcgi.MultibounceTip", false, ["0", "1"], ["Exp.Off", "Exp.On"], "1", false),
        new("MultibounceAmount", "Crcgi.MultibounceAmount", "Crcgi.MultibounceAmountTip", false, [F(0.5), F(1), F(1.5), F(2)], ["0.5", "1 *", "1.5", "2"], F(1), false),
        new("ProcessSkyColor", "Crcgi.Sky", "Crcgi.SkyTip", false, ["0", "1"], ["Exp.Off", "Exp.On"], "0", false),
        new("DarkAreaBoost", "Crcgi.DarkBoost", "Crcgi.DarkBoostTip", false, [F(0), F(0.5), F(1), F(2)], ["0 *", "0.5", "1", "2"], F(0), false),
        new("TemporalFrames", "Crcgi.Frames", "Crcgi.FramesTip", false, [F(8), F(16), F(32), F(64)], ["8", "16 *", "32", "64"], F(16), true),
        new("CRCGI_RESOLUTION_DIVISOR", "Crcgi.Resolution", "Crcgi.ResolutionTip", true, ["1", "2", "4"], ["Crcgi.Full", "Crcgi.Half", "Crcgi.Quarter"], "4", true),
        new("CRCGI_CASCADES", "Crcgi.Cascades", "Crcgi.CascadesTip", true, ["4", "5", "6"], ["4", "5 *", "6"], "5", true),
    ];

    /// <summary>The choices of CRCGI's Build, in the ⚙'s order.</summary>
    public static readonly IReadOnlyList<CrcgiChoice> CrcgiChoices = [CrcgiChoice.Auto, CrcgiChoice.Compute, CrcgiChoice.Pixel];

    /// <summary>A display: a code key (translated) or a value shown as it is; "*" marks CRCGI's default (upstream "(default)").</summary>
    public static string Display(string text)
        => text.EndsWith(" *", StringComparison.Ordinal) ? UiLocalizationService.Format("Exp.DefaultValue", text[..^2])
            : text.Contains('.') && !char.IsDigit(text[0]) && text[0] != '-' ? T(text) : text;

    /// <summary>
    /// Index of a value in a setting's list, read as URTI / CRCGI read it (numbers compared as numbers; Off/On: anything not 0
    /// is On). -1 when not listed.
    /// </summary>
    public static int IndexOf(IReadOnlyList<string> values, string? current)
    {
        if (current is null) return -1;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var isNumber = double.TryParse(current.Trim(), System.Globalization.NumberStyles.Float, inv, out var number);
        if (values.Count == 2 && values[0] == "0" && values[1] == "1" && isNumber) return number != 0 ? 1 : 0;
        for (var i = 0; i < values.Count; i++)
        {
            if (string.Equals(values[i], current.Trim(), StringComparison.OrdinalIgnoreCase)) return i;
            if (isNumber && double.TryParse(values[i], System.Globalization.NumberStyles.Float, inv, out var v) && Math.Abs(v - number) < 1e-4) return i;
        }
        return -1;
    }

    public UrtiDeploymentService? Urti => components.Urti;

    public CrcgiDeploymentService? Crcgi => components.Crcgi;

    /// <summary>URTI: one key (null removes it). Whether it was saved; the line is the status text.</summary>
    public Task<bool> SetUrtiAsync(MainWindowViewModel vm, string key, string? value)
        => RunAsync(vm, "urti-settings", (game, token) => components.SetUrtiSettingsAsync(game, [(key, value)], token));

    /// <summary>URTI's "Use RHI's profile": every key the ⚙ shows back to the urti.ini RHI installs (keys it lacks removed).</summary>
    public Task<bool> UseUrtiProfileAsync(MainWindowViewModel vm)
    {
        if (vm.SelectedGame is not { } game || Urti?.CachedProfile(game) is not { } profile) { vm.StatusText = T("Urti.NoProfile"); return Task.FromResult(false); }
        var values = UrtiSettings.Select(s => s.Key).Append(UrtiZoneKey)
            .Select(key => (key, UrtiDeploymentService.ProfileValue(profile, key))).ToArray();
        return RunAsync(vm, "urti-settings", (g, token) => components.SetUrtiSettingsAsync(g, values, token));
    }

    /// <summary>CRCGI: one preset value or compile-time switch.</summary>
    public Task<bool> SetCrcgiAsync(MainWindowViewModel vm, CrcgiSetting setting, string? value)
    {
        if (vm.SelectedGame is not { } game || Crcgi?.EffectOf(game) is not { } section) return Task.FromResult(false);
        return RunAsync(vm, "crcgi-settings", (g, token) => components.EditCrcgiPresetAsync(g, text => setting.IsDefine
            ? CrcgiDeploymentService.SetDefine(text, section, setting.Key, value)
            : ReShadePresetTextValue(text, section, setting.Key, value), token));
    }

    /// <summary>CRCGI's Reset: every value the ⚙ shows back to CRCGI's defaults (other values set in the overlay are kept).</summary>
    public Task<bool> ResetCrcgiAsync(MainWindowViewModel vm)
    {
        if (vm.SelectedGame is not { } game || Crcgi?.EffectOf(game) is not { } section) return Task.FromResult(false);
        return RunAsync(vm, "crcgi-settings", (g, token) => components.EditCrcgiPresetAsync(g, text =>
            CrcgiSettings.Aggregate(text ?? "", (t, s) => s.IsDefine ? CrcgiDeploymentService.SetDefine(t, section, s.Key, null) : ReShadePresetTextValue(t, section, s.Key, null)), token));
    }

    /// <summary>CRCGI's Build: out and back in with the choice.</summary>
    public Task<bool> SetCrcgiBuildAsync(MainWindowViewModel vm, CrcgiChoice choice)
        => RunAsync(vm, "crcgi-build", (game, token) => components.SetCrcgiBuildAsync(game, choice, token));

    /// <summary>The current value of a CRCGI setting in the game's preset, or null.</summary>
    public string? CrcgiValue(DetectedGame game, CrcgiSetting setting)
    {
        if (Crcgi?.EffectOf(game) is not { } section || Crcgi.PresetPath(game) is not { } preset || !File.Exists(preset)) return null;
        var text = File.ReadAllText(preset);
        return setting.IsDefine ? CrcgiDeploymentService.GetDefine(text, section, setting.Key) : RHI.Platform.Linux.Deployment.ReShadePresetText.GetKey(text, section, setting.Key);
    }

    private static string ReShadePresetTextValue(string? text, string section, string key, string? value)
        => value is null
            ? RHI.Platform.Linux.Deployment.ReShadePresetText.RemoveKey(text ?? "", section, key)
            : RHI.Platform.Linux.Deployment.ReShadePresetText.SetKey(text, section, key, value);

    private static async Task<bool> RunAsync(MainWindowViewModel vm, string kind,
        Func<DetectedGame, CancellationToken, Task<ComponentOperationResult>> action)
    {
        if (vm.SelectedGame is not { } game) return false;
        using var op = vm.Operations.TryBegin(kind);
        if (op is null)
        {
            vm.StatusText = T("Vm.AnotherRHIOperationAlreadyRunning");
            return false;
        }
        vm.StatusText = UiLocalizationService.Format("Exp.Saving", game.Name);
        ComponentOperationResult result;
        try
        {
            result = await action(game, op.Token);
        }
        catch (OperationCanceledException) when (op.CancelRequested)
        {
            vm.StatusText = MainWindowViewModel.OperationCancelledText();
            return false;
        }
        vm.StatusText = UiLocalizationService.Present(result.Message);
        await vm.ReprobeSelectedAsync(game);
        return result.Success;
    }
}
