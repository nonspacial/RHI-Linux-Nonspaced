// TuneItems.cs -- #347 (upstream 2.9.6.10 Services/TuneItems.cs): the NVIDIA settings a Tune preset can set. Upstream writes
// the game's NVIDIA driver profile; there is no driver profile under Wine/Proton, so on Linux each item is the game's own
// launch setting that RHI already hands over at launch (the w15/driver-displays verdicts, UPSTREAM.md):
//   DLSS presets, render scales and RTX 50 Multi Frame Generation → the game's NVIDIA settings (DXVK-NVAPI DRS variables, #211);
//   FPS limit → the per-game FPS limit (DXVK_FRAME_RATE / VKD3D_FRAME_RATE, #310);
//   LOD bias and anisotropic filtering → Texture Filtering (DXVK_CONFIG, #373).
// Upstream's VSync, tear control, low latency, Smooth Motion, power mode, per-game G-SYNC, ReBAR and texture filtering
// quality have no Wine/Proton equivalent: their keys are known (a preset may hold them) and the plan skips them, saying so.
// Values use upstream's encoding, so "Default", preset letters and MFG multipliers mean the same thing on both.

using System.Globalization;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.DisplayModes;
using RHI.Platform.Linux.Hdr;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.Tune;

/// <summary>Keys of Tune's NVIDIA items (upstream's). Never rename: stored.</summary>
public static class TuneItemKeys
{
    public const string SrPreset = DisplayModeItemKeys.DlssSrPreset;
    public const string RrPreset = DisplayModeItemKeys.DlssRrPreset;
    public const string FgPreset = "DlssFgPreset";
    public const string SrScale = DisplayModeItemKeys.DlssSrScale;
    public const string RrScale = DisplayModeItemKeys.DlssRrScale;
    public const string MfgMode = "DlssMfgMode";
    public const string MfgFrameCount = "DlssMfgFrameCount";
    public const string MfgDynamicMaxCount = "DlssMfgDynamicMaxCount";
    public const string MfgDynamicTargetFps = "DlssMfgDynamicTargetFps";

    public const string VSync = "DrvVSync";
    public const string TearControl = "DrvTearControl";
    public const string LowLatency = "DrvLowLatency";
    public const string SmoothMotion = "DrvSmoothMotion";
    public const string SmoothMotionApis = "DrvSmoothMotionApis";
    public const string FlipPacing = "DrvFlipPacing";
    public const string PowerMode = "DrvPowerMode";
    public const string GSync = "DrvGSync";
    public const string FpsLimit = DisplayModeItemKeys.DriverFpsCap;
    public const string ReBar = "DrvReBar";
    public const string ReBarMode = "DrvReBarMode";
    public const string ReBarSize = "DrvReBarSize";
    public const string LodBias = "DrvLodBias";
    public const string Aniso = "DrvAniso";
    public const string TextureQuality = "DrvTextureQuality";

    /// <summary>
    /// Linux: the NVIDIA Override for DLSS (the game's "Newest DLSS from the driver" setting, one switch for every DLSS file).
    /// Not a preset item: Tune records it here when a DLL field is NVIDIA Override, so Untune turns it off again.
    /// </summary>
    public const string NvidiaOverride = "NvidiaOverride";

    /// <summary>Upstream's driver settings with no Wine/Proton equivalent (UPSTREAM.md lane tune).</summary>
    public static readonly IReadOnlyList<string> NotOnLinux =
        [VSync, TearControl, LowLatency, SmoothMotion, SmoothMotionApis, FlipPacing, PowerMode, GSync, ReBar, ReBarMode, ReBarSize, TextureQuality];

    /// <summary>Items one write can change together (a frame generation mode keeps only its own values): saved and put back as one.</summary>
    public static readonly IReadOnlyList<string> MfgItems = [MfgMode, MfgFrameCount, MfgDynamicMaxCount, MfgDynamicTargetFps];
}

public enum TuneItemGroup { DlssPresets, DlssScale, Mfg, Driver }

/// <summary>Which launch setting an item needs the game to take.</summary>
public enum TuneItemNeeds { NvidiaSettings, FrameGeneration, FrameGenerationPreset, FpsLimit, TextureFiltering }

/// <summary>One NVIDIA setting a preset can hold, read from and written to a copy of the library state.</summary>
public sealed class TuneItem
{
    public required string Key { get; init; }
    public required TuneItemGroup Group { get; init; }
    public required TuneItemNeeds Needs { get; init; }
    /// <summary>The DLSS file the item works through ("SR", "RR", "FG"), or null for the driver settings.</summary>
    public string? Slot { get; init; }
    public required Func<string> Label { get; init; }
    public required Func<string> Help { get; init; }
    public required Func<IReadOnlyList<(string Label, string Value)>> Choices { get; init; }
    public required Func<LinuxGameLibraryState, string, string> Read { get; init; }
    /// <summary>Writes a value into the state's copy (call <see cref="TuneItems.Finish"/> after the last write); null or the problem.</summary>
    public required Func<LinuxGameLibraryState, string, string, string?> Write { get; init; }

    /// <summary>The label of <paramref name="value"/>, or the value itself when it isn't one of the choices.</summary>
    public string Format(string? value)
        => Choices().FirstOrDefault(c => c.Value.Equals(value ?? "", StringComparison.OrdinalIgnoreCase)).Label ?? value ?? "";
}

public static class TuneItems
{
    private static string T(string key) => UiLocalizationService.Text(key);
    private static string L(string english) => Language.L(english);
    private static string S(uint v) => v.ToString(CultureInfo.InvariantCulture);

    private static string Bad => T("Tune.BadValue");

    public static string GroupLabel(TuneItemGroup group) => group switch
    {
        TuneItemGroup.DlssPresets => L("DLSS presets"),
        TuneItemGroup.DlssScale => L("DLSS render scale"),
        TuneItemGroup.Mfg => L("Multi Frame Generation (RTX 50)"),
        _ => L("Driver settings"),
    };

    private static IReadOnlyList<TuneItem>? _all;

    /// <summary>The Linux items in the order the editor lists them (upstream's order, without the ones not on Linux).</summary>
    public static IReadOnlyList<TuneItem> All => _all ??= Build();

    public static TuneItem? Get(string? key) => key is null ? null : All.FirstOrDefault(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    public static bool IsNotOnLinux(string key) => TuneItemKeys.NotOnLinux.Contains(key, StringComparer.OrdinalIgnoreCase);

    // ── The state the items change ────────────────────────────────────────────

    private static LinuxHdrGameProfile Profile(LinuxGameLibraryState s, string key)
    {
        if (!s.HdrProfiles.TryGetValue(key, out var profile)) s.HdrProfiles[key] = profile = new LinuxHdrGameProfile();
        return profile;
    }

    private static NvidiaGameSettings Nv(LinuxGameLibraryState s, string key) => Profile(s, key).Nvidia ??= new NvidiaGameSettings();

    private static NvidiaGameSettings NvRead(LinuxGameLibraryState s, string key)
        => s.HdrProfiles.TryGetValue(key, out var p) && p.Nvidia is { } n ? n : new NvidiaGameSettings();

    private static GameDriverDisplaySettings Driver(LinuxGameLibraryState s, string key)
    {
        s.DriverDisplay ??= new Dictionary<string, GameDriverDisplaySettings>(StringComparer.OrdinalIgnoreCase);
        if (!s.DriverDisplay.TryGetValue(key, out var d)) s.DriverDisplay[key] = d = new GameDriverDisplaySettings();
        return d;
    }

    private static GameDriverDisplaySettings DriverRead(LinuxGameLibraryState s, string key)
        => s.DriverDisplay is { } map && map.TryGetValue(key, out var d) ? d : new GameDriverDisplaySettings();

    /// <summary>After the writes: normalises the game's settings as the pages do and drops what is back to the defaults.</summary>
    public static void Finish(LinuxGameLibraryState s, string key)
    {
        if (s.HdrProfiles.TryGetValue(key, out var profile))
        {
            profile.Normalize();
            if (profile.IsDefault()) s.HdrProfiles.Remove(key);
        }
        if (s.DriverDisplay is { } map && map.TryGetValue(key, out var d) && d.Normalize().IsDefault())
        {
            map.Remove(key);
            if (map.Count == 0) s.DriverDisplay = null;
        }
        if (s.FpsLimits is { Count: 0 }) s.FpsLimits = null;
    }

    /// <summary>The NVIDIA Override (Newest DLSS from the driver): "1" or "0".</summary>
    public static string ReadOverride(LinuxGameLibraryState s, string key) => NvRead(s, key).NewestDlss ? "1" : "0";

    public static void WriteOverride(LinuxGameLibraryState s, string key, bool on) => Nv(s, key).NewestDlss = on;

    // ── Items ─────────────────────────────────────────────────────────────────

    private static IReadOnlyList<(string, string)> Presets(Func<DlssPresetLists, IReadOnlyList<DlssPreset>> pick)
        => pick(DlssPresetCatalogue.Current).Select(p => (p.Value == DlssPresetCatalogue.Default ? L("Default") : p.Name == "NVIDIA Recommended" ? L("NVIDIA Recommended") : p.Name, S(p.Value))).ToList();

    private static TuneItem Preset(string key, string slot, Func<string> label, Func<DlssPresetLists, IReadOnlyList<DlssPreset>> pick,
        Func<NvidiaGameSettings, uint> get, Action<NvidiaGameSettings, uint> set, TuneItemNeeds needs = TuneItemNeeds.NvidiaSettings) => new()
    {
        Key = key, Group = TuneItemGroup.DlssPresets, Needs = needs, Slot = slot, Label = label,
        Help = () => T("Tune.PresetHelp"),
        Choices = () => Presets(pick),
        Read = (s, k) => S(get(NvRead(s, k))),
        Write = (s, k, v) =>
        {
            if (!uint.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || NvidiaGameSettings.NormalizePreset(n) != n) return Bad;
            set(Nv(s, k), n);
            return null;
        },
    };

    private static TuneItem Scale(string key, string slot, Func<string> label, Func<NvidiaGameSettings, uint> get, Action<NvidiaGameSettings, uint> set) => new()
    {
        Key = key, Group = TuneItemGroup.DlssScale, Needs = TuneItemNeeds.NvidiaSettings, Slot = slot, Label = label,
        Help = () => T("Tune.ScaleHelp"),
        Choices = () => DisplayModeItems.RenderScaleValues.Select(v => (v == "0" ? L("Default") : v + "%", v)).ToList(),
        Read = (s, k) => S(get(NvRead(s, k))),
        Write = (s, k, v) =>
        {
            if (!uint.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || (n != 0 && NvidiaGameSettings.Scale(n) != n)) return Bad;
            set(Nv(s, k), n);
            return null;
        },
    };

    private static TuneItem Mfg(string key, Func<string> label, Func<string> help, Func<IReadOnlyList<(string, string)>> choices,
        Func<NvidiaGameSettings, uint> get, Func<NvidiaGameSettings, uint, bool> set) => new()
    {
        Key = key, Group = TuneItemGroup.Mfg, Needs = TuneItemNeeds.FrameGeneration, Slot = TuneDllSlots.Fg, Label = label, Help = help,
        Choices = choices,
        Read = (s, k) => S(get(NvRead(s, k))),
        Write = (s, k, v) => uint.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && set(Nv(s, k), n) ? null : Bad,
    };

    /// <summary>Upstream's MFG mode values (DlssPresetService.MfgModeOptions): 0 Default, 2 Fixed, 4 Dynamic.</summary>
    public const uint MfgDefault = 0, MfgFixed = 2, MfgDynamic = 4;

    public static uint MfgModeOf(NvidiaGameSettings n) => NvidiaFrameGenerationModes.Normalize(n.FrameGenerationMode) switch
    {
        NvidiaFrameGenerationModes.Fixed => MfgFixed,
        NvidiaFrameGenerationModes.Dynamic => MfgDynamic,
        _ => MfgDefault,
    };

    private static IReadOnlyList<TuneItem> Build() =>
    [
        // ── DLSS presets ──
        Preset(TuneItemKeys.SrPreset, TuneDllSlots.Sr, () => L("Super Resolution preset"), l => l.SuperResolution, n => n.SuperResolutionPreset, (n, v) => n.SuperResolutionPreset = v),
        Preset(TuneItemKeys.RrPreset, TuneDllSlots.Rr, () => L("Ray Reconstruction preset"), l => l.RayReconstruction, n => n.RayReconstructionPreset, (n, v) => n.RayReconstructionPreset = v),
        Preset(TuneItemKeys.FgPreset, TuneDllSlots.Fg, () => L("Frame Generation preset"), l => l.FrameGeneration, n => n.FrameGenerationPreset, (n, v) => n.FrameGenerationPreset = v,
            TuneItemNeeds.FrameGenerationPreset),
        // ── DLSS render scale ──
        Scale(TuneItemKeys.SrScale, TuneDllSlots.Sr, () => L("Super Resolution render scale"), n => n.SuperResolutionRenderScale, (n, v) => n.SuperResolutionRenderScale = v),
        Scale(TuneItemKeys.RrScale, TuneDllSlots.Rr, () => L("Ray Reconstruction render scale"), n => n.RayReconstructionRenderScale, (n, v) => n.RayReconstructionRenderScale = v),
        // ── Multi Frame Generation (RTX 50) ──
        Mfg(TuneItemKeys.MfgMode, () => L("FG Mode"), () => T("Tune.MfgModeHelp"),
            () => [(L("Default"), S(MfgDefault)), (L("Fixed"), S(MfgFixed)), (L("Dynamic"), S(MfgDynamic))],
            MfgModeOf,
            (n, v) =>
            {
                if (v is not (MfgDefault or MfgFixed or MfgDynamic)) return false;
                n.FrameGenerationMode = v == MfgFixed ? NvidiaFrameGenerationModes.Fixed : v == MfgDynamic ? NvidiaFrameGenerationModes.Dynamic : null;
                return true;
            }),
        Mfg(TuneItemKeys.MfgFrameCount, () => L("Frame Count (Fixed)"), () => T("Tune.MfgCountHelp"),
            () => [(L("App-controlled"), "0"), ("2x", "1"), ("3x", "2"), ("4x", "3"), ("5x", "4"), ("6x", "5")],
            n => n.FrameCount,
            (n, v) => { if (v > NvidiaGameSettings.MaxFrameCount) return false; n.FrameCount = v; return true; }),
        Mfg(TuneItemKeys.MfgDynamicMaxCount, () => L("Dynamic Max Frame Count"), () => T("Tune.MfgMaxHelp"),
            () => [(L("Follow Global"), "0"), ("3x", "2"), ("4x", "3"), ("5x", "4"), ("6x", "5")],
            n => n.DynamicMaxFrameCount,
            (n, v) => { if (v > NvidiaGameSettings.MaxFrameCount) return false; n.DynamicMaxFrameCount = v; return true; }),
        Mfg(TuneItemKeys.MfgDynamicTargetFps, () => L("Dynamic Target Frame Rate"), () => T("Tune.MfgTargetHelp"),
            () => new (string, string)[] { (L("Follow Global"), "0"), (L("Max Refresh Rate"), S(NvidiaGameSettings.TargetFrameRateMaxRefresh)) }
                .Concat(new uint[] { 60, 90, 120, 144, 165, 180, 240, 360 }.Select(f => ($"{f} FPS", S(f)))).ToList(),
            n => n.DynamicTargetFrameRate,
            (n, v) => { if (v != 0 && !NvidiaGameSettings.IsTargetFrameRate(v)) return false; n.DynamicTargetFrameRate = v; return true; }),
        // ── Driver settings (the Linux ones, in the Driver Settings section's order) ──
        new()
        {
            Key = TuneItemKeys.FpsLimit, Group = TuneItemGroup.Driver, Needs = TuneItemNeeds.FpsLimit, Label = () => L("FPS limit"),
            Help = () => T("Tune.FpsHelp"),
            Choices = () => DisplayModeItems.FpsLimitValues.Select(v => (v == DisplayModeItems.FpsGlobal ? L("Follow global") : v == "0" ? L("Off") : v + " FPS", v)).ToList(),
            Read = (s, k) => s.FpsLimits is { } l && l.TryGetValue(k, out var fps) ? S(fps) : DisplayModeItems.FpsGlobal,
            Write = (s, k, v) =>
            {
                if (v.Equals(DisplayModeItems.FpsGlobal, StringComparison.OrdinalIgnoreCase)) { s.FpsLimits?.Remove(k); return null; }
                if (!uint.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var fps) || (fps != FrameRateLimit.Off && FrameRateLimit.Valid(fps) is null)) return Bad;
                (s.FpsLimits ??= new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase))[k] = fps;
                return null;
            },
        },
        new()
        {
            Key = TuneItemKeys.LodBias, Group = TuneItemGroup.Driver, Needs = TuneItemNeeds.TextureFiltering, Label = () => L("LOD bias"),
            Help = () => T("Tune.LodHelp"),
            Choices = () => new[] { (L("Default"), "default") }
                .Concat(Enumerable.Range(TextureFiltering.MinLodBias, TextureFiltering.MaxLodBias - TextureFiltering.MinLodBias + 1)
                    .Select(e => (TextureFiltering.FormatLodBias(e), e.ToString(CultureInfo.InvariantCulture)))).ToList(),
            Read = (s, k) => DriverRead(s, k).LodBias?.ToString(CultureInfo.InvariantCulture) ?? "default",
            Write = (s, k, v) =>
            {
                if (v.Equals("default", StringComparison.OrdinalIgnoreCase)) { Driver(s, k).LodBias = null; return null; }
                if (!int.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var e)) return Bad;
                if (TextureFiltering.ValidLodBias(e) is null) return T("Tune.LodOutOfRange");
                Driver(s, k).LodBias = e;
                return null;
            },
        },
        new()
        {
            Key = TuneItemKeys.Aniso, Group = TuneItemGroup.Driver, Needs = TuneItemNeeds.TextureFiltering, Label = () => L("Anisotropic filtering"),
            Help = () => T("Tune.AnisoHelp"),
            Choices = () => TextureFiltering.AnisotropyLevels.Select(l => (l == 0 ? L("App Controlled") : $"{l}x", S(l))).ToList(),
            Read = (s, k) => S(DriverRead(s, k).Anisotropy),
            Write = (s, k, v) =>
            {
                if (!uint.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var l) || TextureFiltering.ValidAnisotropy(l) != l) return Bad;
                Driver(s, k).Anisotropy = l;
                return null;
            },
        },
    ];

    /// <summary>"DLSS Super Resolution preset", "MFG FG Mode", "FPS limit": how the plan and the undo list name an item.</summary>
    public static string PlanLabel(TuneItem item) => item.Group switch
    {
        TuneItemGroup.Driver => item.Label(),
        TuneItemGroup.Mfg => "MFG " + item.Label(),
        _ => "DLSS " + item.Label(),
    };

    /// <summary>The items saved and put back together with <paramref name="key"/> (the MFG ones go as one).</summary>
    public static IReadOnlyList<string> Linked(string key)
        => TuneItemKeys.MfgItems.Contains(key, StringComparer.OrdinalIgnoreCase) ? TuneItemKeys.MfgItems : [key];
}
