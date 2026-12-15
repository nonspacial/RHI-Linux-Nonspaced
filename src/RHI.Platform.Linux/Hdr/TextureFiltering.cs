using System.Globalization;
using System.Text.Json.Serialization;
using RHI.Core.Models;
using RHI.Platform.Linux.Launch;

namespace RHI.Platform.Linux.Hdr;

/// <summary>
/// #372 #373: one game's Driver Settings and launch display settings that have no place in the HDR launch profile: the
/// Texture Filtering group (LOD bias, anisotropic filtering), the background FPS limit and the display layout on launch.
/// Saved by library key in <see cref="Settings.LinuxGameLibraryState.DriverDisplay"/>; every member is "not set" by default
/// and is not written then.
/// </summary>
public sealed class GameDriverDisplaySettings
{
    /// <summary>LOD bias in eighths (upstream's unit); null = Default (DXVK's own, the game decides).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LodBias { get; set; }

    /// <summary>Forced anisotropic filtering 2/4/8/16; 0 = App controlled.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public uint Anisotropy { get; set; }

    /// <summary>Background FPS limit: null = follow Settings, 0 = Off, else the cap (5–1000).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public uint? BackgroundFps { get; set; }

    /// <summary>Display layout on launch (<see cref="Displays.DisplayLayouts"/> value); null = follow Settings.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DisplayLayout { get; set; }

    public GameDriverDisplaySettings Normalize()
    {
        LodBias = TextureFiltering.ValidLodBias(LodBias);
        Anisotropy = TextureFiltering.ValidAnisotropy(Anisotropy);
        BackgroundFps = BackgroundFpsLimit.ValidOrOff(BackgroundFps);
        DisplayLayout = Displays.DisplayLayouts.Normalize(DisplayLayout);
        return this;
    }

    public bool IsDefault() => LodBias is null && Anisotropy == 0 && BackgroundFps is null && DisplayLayout is null;

    public GameDriverDisplaySettings Copy() => (GameDriverDisplaySettings)MemberwiseClone();
}

/// <summary>
/// #373 (upstream 2.9.6.3 Driver Settings › Texture Filtering, NVIDIA Profile Inspector's LOD bias, anisotropic filtering
/// and texture filtering quality). The NVIDIA driver profile does not exist under Wine/Proton; DXVK has the first two as
/// <c>d3d9.samplerLodBias</c> / <c>d3d11.samplerLodBias</c> (−2.0 to 1.0, added to the game's own bias) and
/// <c>d3d9.samplerAnisotropy</c> / <c>d3d11.samplerAnisotropy</c> (0–16), so RHI hands them over at launch in
/// <c>DXVK_CONFIG</c>, the launch variable DXVK reads after (and over) any dxvk.conf, the way the FPS limit goes through
/// <c>DXVK_FRAME_RATE</c> (#310). DirectX 8–11 only: VKD3D-Proton (DirectX 12) has no sampler options, and DXVK has no
/// texture filtering quality setting.
/// </summary>
public static class TextureFiltering
{
    public const string DxvkConfigVariable = "DXVK_CONFIG";

    /// <summary>DXVK's range in eighths: −2.000 to +1.000 (upstream's −3.000 to +1.000 is the driver's).</summary>
    public const int MinLodBias = -16;
    public const int MaxLodBias = 8;

    /// <summary>Upstream's marked starting values (log2 of render width / output width), in eighths.</summary>
    public static readonly IReadOnlyDictionary<int, string> DlssStartingPoints = new Dictionary<int, string>
    {
        [-5] = "DLSS Quality",
        [-6] = "DLSS Balanced",
        [-8] = "DLSS Performance",
        [-13] = "DLSS Ultra Performance",
    };

    /// <summary>Upstream's anisotropic levels (0 = App controlled).</summary>
    public static readonly IReadOnlyList<uint> AnisotropyLevels = [0, 2, 4, 8, 16];

    public static int? ValidLodBias(int? eighths) => eighths is >= MinLodBias and <= MaxLodBias ? eighths : null;

    public static uint ValidAnisotropy(uint level) => AnisotropyLevels.Contains(level) ? level : 0;

    /// <summary>"-0.625", "+0.000", "+1.000" (upstream's <c>FormatLodBias</c>, for display).</summary>
    public static string FormatLodBias(int eighths)
        => (eighths >= 0 ? "+" : "") + (eighths / 8.0).ToString("0.000", CultureInfo.InvariantCulture);

    /// <summary>The value DXVK parses: no '+' (DXVK refuses one), a dot, three decimals.</summary>
    private static string DxvkFloat(int eighths) => (eighths / 8.0).ToString("0.000", CultureInfo.InvariantCulture);

    /// <summary>The <c>DXVK_CONFIG</c> text for the game's choices, or null when none is set.</summary>
    public static string? DxvkConfig(GameDriverDisplaySettings? settings)
    {
        if (settings is null) return null;
        var parts = new List<string>();
        if (ValidLodBias(settings.LodBias) is { } bias)
        {
            parts.Add($"d3d9.samplerLodBias = {DxvkFloat(bias)}");
            parts.Add($"d3d11.samplerLodBias = {DxvkFloat(bias)}");
        }
        if (ValidAnisotropy(settings.Anisotropy) is var level and > 0)
        {
            var value = level.ToString(CultureInfo.InvariantCulture);
            parts.Add($"d3d9.samplerAnisotropy = {value}");
            parts.Add($"d3d11.samplerAnisotropy = {value}");
        }
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    /// <summary>
    /// The user's own <c>DXVK_CONFIG</c> (in RHI's environment) with RHI's after it, so RHI's entries win a clash (DXVK keeps
    /// the last value of a key) and the user's other entries stay.
    /// </summary>
    public static string Merge(string? inherited, string ours)
        => string.IsNullOrWhiteSpace(inherited) ? ours : inherited.Trim().TrimEnd(';') + "; " + ours;

    /// <summary>The Texture Filtering group applies to the game (a Wine/Proton game whose launcher takes launch variables).</summary>
    public static bool Applies(DetectedGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (string.Equals(game.Runner, "Native Linux", StringComparison.OrdinalIgnoreCase)) return false;
        return LaunchHandoffClassifier.Classify(game) is not (LaunchHandoff.StoreClient or LaunchHandoff.Xbox);
    }

    /// <summary>The launch variables for the game's choices (none when nothing is set or the group doesn't apply).</summary>
    public static IReadOnlyDictionary<string, string> Environment(DetectedGame game, GameDriverDisplaySettings? settings)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Applies(game) && DxvkConfig(settings) is { } config) env[DxvkConfigVariable] = config;
        return env;
    }
}

/// <summary>
/// #373 (upstream 2.9.6.8 Background Application Max Frame Rate). Neither DXVK (dxvk.conf has only <c>maxFrameRate</c> and
/// <c>d3d9.deviceLossOnFocusLoss</c>) nor VKD3D-Proton (only <c>VKD3D_FRAME_RATE</c>) caps a game that isn't in front;
/// gamescope does (<c>-o</c> / <c>--nested-unfocused-refresh</c>, "game refresh rate when unfocused"), so the limit applies
/// to games RHI starts in gamescope (HDR on launch › Gamescope) and is added to gamescope's command line there.
/// </summary>
public static class BackgroundFpsLimit
{
    /// <summary>Upstream's bounds: presets 5–60, a value of your own up to 1000.</summary>
    public const uint Min = 5;
    public const uint Max = 1000;
    public const uint Off = 0;

    /// <summary>Upstream's presets.</summary>
    public static readonly IReadOnlyList<uint> Presets = [5, 10, 15, 20, 30, 40, 60];

    public static uint? Valid(uint? fps) => fps is >= Min and <= Max ? fps : null;

    /// <summary>A per-game value RHI keeps: Off or a cap; anything else = follow Settings.</summary>
    public static uint? ValidOrOff(uint? fps) => fps == Off ? Off : Valid(fps);

    /// <summary>The cap for one launch: the game's own (0 = Off), else Settings'.</summary>
    public static uint? Effective(uint? perGame, uint global) => perGame switch
    {
        null => Valid(global),
        Off => null,
        _ => Valid(perGame)
    };

    /// <summary>gamescope's arguments for the cap (none for null).</summary>
    public static string GamescopeArguments(uint? fps)
        => Valid(fps) is { } cap ? "-o " + cap.ToString(CultureInfo.InvariantCulture) + " " : "";
}
