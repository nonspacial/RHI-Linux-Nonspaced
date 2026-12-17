using System.Collections.ObjectModel;
using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Hdr;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.ViewModels;

/// <summary>
/// One option of a dropdown: the value RHI stores, and its label — a <see cref="UiStrings"/> key (localised) or a fixed
/// label (product names, "DirectX 11"). <paramref name="Aliases"/> are labels older builds showed or stored.
/// </summary>
public sealed record OptionEntry<T>(T Value, string? TextKey = null, string? FixedLabel = null, params string[] Aliases);

/// <summary>
/// The single display↔value mapping of one option list (UI-20, Refs #87). Labels are read in the current UI language;
/// a label is read back in either language (a dialog or dropdown can outlive a language switch), as the stored value
/// itself, or as an older label. Anything else reads as the fallback value.
/// </summary>
public sealed class OptionList<T>
{
    private readonly OptionEntry<T>[] _entries;
    private readonly IEqualityComparer<T> _comparer;

    public OptionList(T fallback, IEqualityComparer<T>? comparer, params OptionEntry<T>[] entries)
    {
        if (entries.Length == 0) throw new ArgumentException("An option list needs options.", nameof(entries));
        _entries = entries;
        _comparer = comparer ?? EqualityComparer<T>.Default;
        Fallback = fallback;
        if (!entries.Any(e => _comparer.Equals(e.Value, fallback)))
            throw new ArgumentException("The fallback must be one of the options.", nameof(fallback));
    }

    public T Fallback { get; }

    /// <summary>The stored values, in display order.</summary>
    public IReadOnlyList<T> Values => _entries.Select(e => e.Value).ToArray();

    /// <summary>The labels in the current UI language, in display order.</summary>
    public IReadOnlyList<string> Items => _entries.Select(Label).ToArray();

    /// <summary>The label of <paramref name="value"/> in the current UI language (the fallback's for an unknown value).</summary>
    public string Display(T value) => Label(Find(value) ?? Find(Fallback)!);

    /// <summary>The value behind <paramref name="display"/> (see the class summary); the fallback when nothing matches.</summary>
    public T Value(string? display)
    {
        if (string.IsNullOrWhiteSpace(display)) return Fallback;
        var text = display.Trim();
        foreach (var entry in _entries)
            if (Labels(entry).Any(label => string.Equals(label, text, StringComparison.OrdinalIgnoreCase)))
                return entry.Value;
        return Fallback;
    }

    /// <summary>Every label <paramref name="entry"/> is read back from (both languages, the value, aliases).</summary>
    internal IEnumerable<string> Labels(OptionEntry<T> entry)
    {
        yield return Label(entry);
        if (entry.TextKey is { } key)
            foreach (var language in OptionLists.Languages)
                yield return UiLocalizationService.TextFor(language, key);
        if (entry.Value?.ToString() is { Length: > 0 } stored) yield return stored;
        foreach (var alias in entry.Aliases) yield return alias;
    }

    internal IReadOnlyList<OptionEntry<T>> Entries => _entries;

    /// <summary>
    /// The options as <c>{Value, Display}</c> items for a dropdown bound to values (UI-12/20, Refs #89 unit 6): the
    /// selection is the item, never its label, and a language change relabels the same items in place.
    /// </summary>
    public OptionItems<T> Options() => new(_entries.Select(entry => new OptionItem<T>(this, entry.Value)).ToArray(), _comparer, this);

    /// <summary>Replaces <paramref name="target"/>'s items with the labels in the current UI language.</summary>
    public void Fill(ObservableCollection<string> target)
    {
        target.Clear();
        foreach (var item in Items) target.Add(item);
    }

    private OptionEntry<T>? Find(T value) => _entries.FirstOrDefault(e => _comparer.Equals(e.Value, value));

    private static string Label(OptionEntry<T> entry)
        => entry.TextKey is { } key ? UiLocalizationService.Text(key) : entry.FixedLabel ?? entry.Value?.ToString() ?? "";
}

/// <summary>A dropdown option as the view sees it: its label in the current UI language (item templates bind this).</summary>
public abstract class OptionItem : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    public abstract string Display { get; }

    /// <summary>The UI language changed: the bound label follows.</summary>
    internal void Relabel() => OnPropertyChanged(nameof(Display));

    public override string ToString() => Display;
}

/// <summary>One dropdown option: its stored value and its label in the current UI language.</summary>
public sealed class OptionItem<T> : OptionItem
{
    private readonly OptionList<T> _list;

    internal OptionItem(OptionList<T> list, T value)
    {
        _list = list;
        Value = value;
    }

    public T Value { get; }

    public override string Display => _list.Display(Value);
}

/// <summary>A list's <see cref="OptionItem{T}"/>s, created once; look one up by value or by any of its labels.</summary>
public sealed class OptionItems<T> : System.Collections.ObjectModel.ReadOnlyCollection<OptionItem<T>>
{
    private readonly IEqualityComparer<T> _comparer;
    private readonly OptionList<T> _list;

    internal OptionItems(IList<OptionItem<T>> items, IEqualityComparer<T> comparer, OptionList<T> list) : base(items)
    {
        _comparer = comparer;
        _list = list;
    }

    /// <summary>The item holding <paramref name="value"/>, or the list's fallback item.</summary>
    public OptionItem<T> For(T value)
        => this.FirstOrDefault(item => _comparer.Equals(item.Value, value)) ?? this.First(item => _comparer.Equals(item.Value, _list.Fallback));

    /// <summary>The item a label (either language, stored value or an old alias) stands for.</summary>
    public OptionItem<T> ForDisplay(string? display) => For(_list.Value(display));

    /// <summary>The UI language changed: every item's label follows (the same items stay selected).</summary>
    public void Relabel()
    {
        foreach (var item in this) item.Relabel();
    }
}

/// <summary>
/// Every option list the main window and its dialogs show, each with its one display↔value mapping (UI-20, Refs #87).
/// The view model and the Settings / Edit game dialogs read labels and values only through these.
/// </summary>
public static class OptionLists
{
    /// <summary>The UI languages a label is read back in: the one in use (#328: any language file), and pt-BR and English,
    /// which older saved labels were written in.</summary>
    internal static IEnumerable<string> Languages => new[] { UiLocalizationService.CurrentLanguage, "pt-BR", RHI.Platform.Linux.Settings.LinuxAppSettings.EnglishUiLanguage }.Distinct(StringComparer.OrdinalIgnoreCase);

    public static readonly OptionList<string> ReShadeChannel = new("Stable", StringComparer.OrdinalIgnoreCase,
        new("Stable", "Ui.OptionStable"),
        new("Nightly", "Ui.OptionNightly", null, "Desenvolvimento", "Desenvolvimento (Nightly)"),
        new("Legacy", "Ui.OptionLegacy", null, "Legado"),
        new("Custom", "Ui.OptionCustom", null, "Personalizado"),
        new("NoAddons", "Names.OptionNoAddons", null, "No Addons", "Sem add-ons")); // w3/dllnames (#91)

    /// <summary>#350's value for upstream 2.9.6.3's "Legacy No Addons…" (a game's ReShade ⚙ only; Settings' default has none).</summary>
    public const string LegacyNoAddonsChannel = "LegacyNoAddons";

    /// <summary>The game's ReShade ⚙ › Setup › ReShade channel: Settings' channels, then Legacy No Addons… (upstream's order).</summary>
    public static readonly OptionList<string> ReShadeGameChannel = new("Stable", StringComparer.OrdinalIgnoreCase,
        [.. ReShadeChannel.Entries, new OptionEntry<string>(LegacyNoAddonsChannel, "Ui.OptionLegacyNoAddons")]);

    /// <summary>w3/dllnames (#97): the GPU an OptiScaler INI template is for; brand names, not translated (upstream's list).</summary>
    public static readonly OptionList<string> OptiScalerGpuType = new("NVIDIA", StringComparer.OrdinalIgnoreCase,
        new("NVIDIA", null, "NVIDIA"),
        new("AMD", null, "AMD"),
        new("Intel", null, "Intel"));

    /// <summary>w3/dllnames (#97): OptiScaler "DLSS inputs" for AMD/Intel templates (Yes first, upstream's order).</summary>
    public static readonly OptionList<bool> OptiScalerDlssInputs = new(true, null,
        new(true, "Names.Yes"),
        new(false, "Names.No"));

    public static readonly OptionList<string> ViewMode = new("Detail", StringComparer.OrdinalIgnoreCase,
        new("Detail", "Win.Detailed"),
        new("Compact", "Win.Compact"));

    /// <summary>
    /// #271: every OptiScaler version as it stands now (upstream <c>OsVariants.All</c>): the built-ins, the recommended forks
    /// (manifest <c>osForks</c>, by label) and the custom builds (by name). Built when read: the manifest and Settings ›
    /// Components change the list while RHI runs.
    /// </summary>
    public static OptionList<OptiScalerVariant> OptiScalerVariant => OptiScalerVariantsWith(null);

    /// <summary>
    /// <see cref="OptiScalerVariant"/>, plus <paramref name="saved"/> when it is a version no longer listed (a removed custom
    /// build or a dropped fork a game still has), labelled as upstream does ("Custom build (removed)").
    /// </summary>
    public static OptionList<OptiScalerVariant> OptiScalerVariantsWith(OptiScalerVariant? saved)
    {
        var entries = new List<OptionEntry<OptiScalerVariant>>
        {
            new(Platform.Linux.Deployment.OptiScalerVariant.Stable, "Ui.OptionStable"),
            new(Platform.Linux.Deployment.OptiScalerVariant.Nightly, "Ui.OptionNightly", null, "Desenvolvimento", "Desenvolvimento (Nightly)"),
            new(Platform.Linux.Deployment.OptiScalerVariant.DlssNr, null, "DLSS NR"),
            new(Platform.Linux.Deployment.OptiScalerVariant.F5, null, "F5 DLSSNR"), // w3/sync #157
        };
        // #271: the recommended forks after the built-ins, by their manifest names; the old enum names read back too.
        foreach (var fork in OptiScalerForks.All)
            entries.Add(new(fork.Variant, null, fork.Label, LegacyForkName(fork.Id)));
        foreach (var build in OptiScalerCustomBuilds.All)
            entries.Add(CustomEntry(build.Variant, build.Name));
        if (saved is { } extra && entries.All(entry => entry.Value != extra))
            entries.Add(extra.IsCustom
                ? new(extra, "Osc.CustomRemoved")
                : new(extra, null, OptiScalerVersions.Label(extra)));
        return new(Platform.Linux.Deployment.OptiScalerVariant.Stable, null, [.. entries]);
    }

    private static OptionEntry<OptiScalerVariant> CustomEntry(OptiScalerVariant variant, string name)
        => new(variant, null, UiLocalizationService.Format("Osc.CustomLabel", name),
            [.. Languages.Select(language => UiLocalizationService.FormatFor(language, "Osc.CustomLabel", name))]);

    private static string LegacyForkName(string id) => id switch
    {
        "venom" => "Venom",
        "nr-presr-mfg" => "NrPreSrMfg",
        "feeder-nr" => "FeederNr",
        "opennr" => "OpenNr",
        _ => id
    };

    public static readonly OptionList<LumaModePreference> LumaMode = new(LumaModePreference.Auto, null,
        new(LumaModePreference.Auto, "Ui.OptionAutomatic"),
        new(LumaModePreference.Enabled, "Ui.OptionEnabled", null, "Ativado"),
        new(LumaModePreference.Disabled, "Ui.OptionDisabled", null, "Desativado"));

    public static readonly OptionList<string> HdrMode = new(LinuxHdrModes.Off, StringComparer.OrdinalIgnoreCase,
        new(LinuxHdrModes.Off, "Ui.HdrOff"),
        new(LinuxHdrModes.NativeWayland, "Ui.HdrNativeWayland"),
        new(LinuxHdrModes.Gamescope, "Ui.HdrGamescope"));

    /// <summary>null is "Automatic" (no override).</summary>
    public static readonly OptionList<GraphicsApi?> GraphicsApiOverride = new(null, null,
        new(null, "Ui.OptionAutomatic"),
        new(GraphicsApi.DirectX8, null, "DirectX 8"),
        new(GraphicsApi.DirectX9, null, "DirectX 9"),
        new(GraphicsApi.DirectX10, null, "DirectX 10"),
        new(GraphicsApi.DirectX11, null, "DirectX 11"),
        new(GraphicsApi.DirectX12, null, "DirectX 12"),
        new(GraphicsApi.Vulkan, null, "Vulkan"),
        new(GraphicsApi.OpenGL, null, "OpenGL"));

    /// <summary>Library filter names (the chips pass the stored value; the game count shows the label).</summary>
    public static readonly OptionList<string> LibraryFilter = new("All Games", StringComparer.OrdinalIgnoreCase,
        new("All Games", "Ui.All"),
        new("Favourites", "Ui.Favourites"),
        new("Installed", "Ui.Installed"),
        new("Unreal", null, "Unreal"),
        new("Unity", null, "Unity"),
        new("Other", "Ui.Other"),
        new("RenoDX", null, "RenoDX"),
        new("Luma", null, "Luma"),
        new("Hidden", "Ui.Hidden"));

    /// <summary>Edit game's launcher badge: stored tokens stay canonical (PT-BR "Automático"/"Outro" in older files).</summary>
    public static readonly OptionList<string> LaunchProvider = new(LinuxGameIdentityService.AutomaticLaunchProvider, StringComparer.OrdinalIgnoreCase,
        LinuxGameIdentityService.LaunchProviderOptions.Select(value =>
            value == LinuxGameIdentityService.AutomaticLaunchProvider ? new OptionEntry<string>(value, "Ui.OptionAutomatic", null, "Automatic")
            : value == LinuxGameIdentityService.OtherLaunchProvider ? new OptionEntry<string>(value, "Win.ProviderOther", null, "Other")
            : new OptionEntry<string>(value, null, value)).ToArray());

    // w5/update-policy rows
    // w5/catalogue-info rows
    // w5/ini-presets rows
    /// <summary>#181: ReShade's effect list style ([OVERLAY] VariableListUseTabs): Tabs (upstream default) or Tree.</summary>
    public static readonly OptionList<bool> ReShadeEffectListStyle = new(true, null,
        new(true, "Ini.EffectListTabs"),
        new(false, "Ini.EffectListTree"));
    /// <summary>#349: ReShade's built-in add-ons (Generic Depth, Effect Runtime Sync): Disabled (RHI default) or Enabled.</summary>
    public static readonly OptionList<bool> ReShadeBuiltInAddons = new(false, null,
        new(false, "Ui.OptionDisabled"),
        new(true, "Ui.OptionEnabled"));
    /// <summary>#349: the side ReShade's menu is docked on (upstream 2.9.6.3).</summary>
    public static readonly OptionList<ReShadeMenuPosition> ReShadeMenuPositions = new(ReShadeMenuPosition.Default, null,
        new(ReShadeMenuPosition.Default, "Ini.MenuPositionDefault"),
        new(ReShadeMenuPosition.Left, "Ini.MenuPositionLeft"),
        new(ReShadeMenuPosition.Right, "Ini.MenuPositionRight"));
    /// <summary>#349: ReShade 6.9's startup banner: Shown or Hidden (upstream 2.9.6.10).</summary>
    public static readonly OptionList<bool> ReShadeStartupBanner = new(false, null,
        new(false, "Ini.BannerShown"),
        new(true, "Ui.Hidden"));
    /// <summary>#189: Luma's HDR on first boot: Default (Luma decides), Off, On.</summary>
    public static readonly OptionList<LumaHdrMode> LumaHdrMode = new(RHI.Platform.Linux.Deployment.LumaHdrMode.Default, null,
        new(RHI.Platform.Linux.Deployment.LumaHdrMode.Default, "Ini.LumaHdrDefault"),
        new(RHI.Platform.Linux.Deployment.LumaHdrMode.Off, "Ini.Off"),
        new(RHI.Platform.Linux.Deployment.LumaHdrMode.On, "Ini.On"));
    /// <summary>GitHub #5: the Vulkan loader ReShade's layer uses on a game that ships its own (false = the game's).</summary>
    public static readonly OptionList<bool> VulkanLoader = new(false, null,
        new(false, "Ini.VulkanLoaderGame"),
        new(true, "Ini.VulkanLoaderRhi"));
    /// <summary>#188: Off / On (ReLimiter's shared presets and DLSS info on the display).</summary>
    public static readonly OptionList<bool> OffOn = new(false, null,
        new(false, "Ini.Off"),
        new(true, "Ini.On"));
    /// <summary>#188: the Custom entry of <see cref="ReLimiterTargetFps"/> (its value comes from the box beside it).</summary>
    public const int CustomTargetFps = -1;
    /// <summary>
    /// #188: ReLimiter's global FPS cap: Auto VRR (#359, upstream 2.9.6.10: 0 leaves the cap to ReLimiter, which follows
    /// the display's VRR range since 4.0.4), upstream's VRR presets for the nominal rates, Custom.
    /// </summary>
    public static readonly OptionList<int> ReLimiterTargetFps = ReLimiterTargetFpsFor([]);

    /// <summary>#359 (upstream UlV4Rules.PacingLabels): ReLimiter v4's pacing preference.</summary>
    public static readonly OptionList<string> ReLimiterPacing = new(ReLimiterV4Rules.DefaultPacingPreference, StringComparer.OrdinalIgnoreCase,
        new("latency", "Rl.PacingLatency"), new("balanced", "Rl.PacingBalanced"), new("smooth", "Rl.PacingSmooth"));

    /// <summary>#359 (upstream 2.9.6.3): Driver FPS limit on install: Turn off (true, the default) or Leave alone.</summary>
    public static readonly OptionList<bool> LimiterDriverFps = new(true, null,
        new(true, "Rl.DriverFpsTurnOff"), new(false, "Rl.DriverFpsLeaveAlone"));

    /// <summary>#359: <see cref="ReLimiterTargetFps"/> with the VRR caps worked out from the displays' exact refresh rates.</summary>
    public static OptionList<int> ReLimiterTargetFpsFor(IEnumerable<double> displayRates) => new(0, null,
        [new OptionEntry<int>(0, "Ini.ReLimiterAutoVrr"),
         .. VrrCaps.Presets(displayRates).Select(p => new OptionEntry<int>(p.Fps, null, $"{p.Fps} FPS · {p.Hz} Hz VRR")),
         new OptionEntry<int>(CustomTargetFps, "Win.Custom")]);
    // w5/shell-launch rows
    /// <summary>Edit game's bitness (Refs #190): null is "Automatic" (the manifest's override, else the exe header).</summary>
    public static readonly OptionList<PeArchitecture?> Bitness = new(null, null,
        new(null, "Ui.OptionAutomatic"),
        new(PeArchitecture.X86, "Shell.Bitness32"),
        new(PeArchitecture.X64, "Shell.Bitness64"));

    /// <summary>#191: the game resolutions offered for the resolution auto-toggle (common 16:9, 16:10 and 21:9 sizes).</summary>
    public static readonly OptionList<string> GameResolution = new("1920x1080", StringComparer.OrdinalIgnoreCase,
        new[] { "1280x720", "1280x800", "1366x768", "1600x900", "1680x1050", "1920x1080", "1920x1200", "2560x1080",
                "2560x1440", "2560x1600", "3440x1440", "3840x1600", "3840x2160", "5120x1440" }
            .Select(size => new OptionEntry<string>(size, null, size.Replace("x", " × ", StringComparison.Ordinal))).ToArray());

    /// <summary>
    /// #191: the resolution list from the display's own sizes (largest first, as listed) plus <paramref name="keep"/> (a
    /// saved choice the display does not offer stays visible and selectable); 1920x1080 is the fallback where offered,
    /// else the largest size.
    /// </summary>
    public static OptionList<string> GameResolutionFrom(IEnumerable<string> displaySizes, string? keep)
    {
        var sizes = displaySizes.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!string.IsNullOrWhiteSpace(keep) && !sizes.Contains(keep, StringComparer.OrdinalIgnoreCase)) sizes.Add(keep);
        if (sizes.Count == 0) return GameResolution;
        var fallback = sizes.Contains(GameResolution.Fallback, StringComparer.OrdinalIgnoreCase) ? GameResolution.Fallback : sizes[0];
        return new OptionList<string>(fallback, StringComparer.OrdinalIgnoreCase,
            sizes.Select(size => new OptionEntry<string>(size, null, size.Replace("x", " × ", StringComparison.Ordinal))).ToArray());
    }

    /// <summary>
    /// #187: the global OptiScaler overlay key: "" keeps each INI template's own key (default), then OptiScaler's Auto,
    /// upstream's keys (virtual-key codes) and Disabled.
    /// </summary>
    public static readonly OptionList<string> OptiScalerMenuKey = new("", StringComparer.OrdinalIgnoreCase,
        [
            new("", "Shell.MenuKeyTemplate"),
            .. OptiScalerDeploymentService.MenuKeyOptions.Select(option => option.Value switch
            {
                "auto" => new OptionEntry<string>("auto", "Shell.MenuKeyAuto"),
                "-1" => new OptionEntry<string>("-1", "Ui.OptionDisabled"),
                _ => new OptionEntry<string>(option.Value, null, option.Name)
            })
        ]);
    // w5/reshade-core rows
    // w7/smalls rows
    // w7/reshade rows
    // w7/shader-sets rows
    // w7/nvapi-launch rows
    /// <summary>#211: the "Custom" entry of the render-scale and target-frame-rate lists (the value comes from the box beside it).</summary>
    public const uint NvidiaCustom = uint.MaxValue;
    /// <summary>#211: a DLSS preset list (manifest-driven): Default and NVIDIA Recommended translated, preset names as upstream lists them.</summary>
    public static OptionList<uint> DlssPresets(IReadOnlyList<DlssPreset> presets)
        => new(DlssPresetCatalogue.Default, null, presets.Select(p => p.Value == DlssPresetCatalogue.Default ? new OptionEntry<uint>(p.Value, "Ini.LumaHdrDefault")
            : string.Equals(p.Name, "NVIDIA Recommended", StringComparison.OrdinalIgnoreCase) ? new OptionEntry<uint>(p.Value, "Nv.PresetRecommended", null, p.Name)
            : new OptionEntry<uint>(p.Value, null, p.Name)).DistinctBy(e => e.Value).ToArray());
    /// <summary>#211: the lists before the manifest is read (round-trip tests; the panel builds its own from the catalogue).</summary>
    public static readonly OptionList<uint> NvidiaSrPreset = DlssPresets(DlssPresetCatalogue.Fallback.SuperResolution);
    public static readonly OptionList<uint> NvidiaRrPreset = DlssPresets(DlssPresetCatalogue.Fallback.RayReconstruction);
    public static readonly OptionList<uint> NvidiaFgPreset = DlssPresets(DlssPresetCatalogue.Fallback.FrameGeneration);
    /// <summary>#211: upstream's render-scale list (<c>DlssPresetService.RenderScaleOptions</c>): Off = the game decides; Custom 33–100.</summary>
    public static readonly OptionList<uint> NvidiaRenderScale = new(0, null,
        new(0, "Ini.Off"), new(100, null, "100% DLAA"), new(99, "Nv.Scale99"), new(88, "Nv.Scale88"), new(77, "Nv.Scale77"),
        new(75, "Nv.Scale75"), new(67, "Nv.Scale67"), new(58, "Nv.Scale58"), new(50, "Nv.Scale50"), new(45, "Nv.Scale45"),
        new(33, "Nv.Scale33"), new(NvidiaCustom, "Win.Custom"));
    /// <summary>#211: upstream's MFG dialog "FG Mode".</summary>
    public static readonly OptionList<string> NvidiaFrameGenerationMode = new(NvidiaFrameGenerationModes.Default, StringComparer.OrdinalIgnoreCase,
        new(NvidiaFrameGenerationModes.Default, "Ini.LumaHdrDefault"),
        new(NvidiaFrameGenerationModes.Fixed, "Nv.FgFixed"),
        new(NvidiaFrameGenerationModes.Dynamic, "Nv.FgDynamic"));
    /// <summary>#211: Fixed mode's frame count (driver value 1–5 = 2×–6×); Default leaves it to the game.</summary>
    public static readonly OptionList<uint> NvidiaFixedFrameCount = new(0, null,
        [new OptionEntry<uint>(0, "Ini.LumaHdrDefault"), .. Enumerable.Range(1, 5).Select(n => new OptionEntry<uint>((uint)n, null, $"{n + 1}×"))]);
    /// <summary>#211: Dynamic mode's most frames (driver value 1–5 = up to 2×–6×); Default leaves it to the driver.</summary>
    public static readonly OptionList<uint> NvidiaDynamicFrameCount = new(0, null,
        new(0, "Ini.LumaHdrDefault"), new(1, "Nv.UpTo2x"), new(2, "Nv.UpTo3x"), new(3, "Nv.UpTo4x"), new(4, "Nv.UpTo5x"), new(5, "Nv.UpTo6x"));
    /// <summary>#211: Dynamic mode's target: Off, max refresh rate, upstream's VRR caps, Custom 20–1000 FPS.</summary>
    public static readonly OptionList<uint> NvidiaTargetFrameRate = new(0, null,
        [new OptionEntry<uint>(0, "Ini.Off"),
         new OptionEntry<uint>(NvidiaGameSettings.TargetFrameRateMaxRefresh, "Nv.MaxRefreshRate"),
         .. ReLimiterIniEditor.TargetFpsPresets.Select(p => new OptionEntry<uint>((uint)p.Fps, null, $"{p.Fps} FPS · {p.Hz} Hz VRR")),
         new OptionEntry<uint>(NvidiaCustom, "Win.Custom")]);
    // w7/dxvk-hdr rows
    /// <summary>#200: DX9 HDR's dxvk.conf presets (upstream's six tiers, safest first; plain labels, the value is the tier).</summary>
    public static readonly OptionList<int> DxvkHdrPreset = new(DxvkHdrPresets.Default, null,
        new(0, "Dxvk.Preset0", null, DxvkHdrPresets.For(0).Name),
        new(1, "Dxvk.Preset1", null, DxvkHdrPresets.For(1).Name),
        new(2, "Dxvk.Preset2", null, DxvkHdrPresets.For(2).Name),
        new(3, "Dxvk.Preset3", null, DxvkHdrPresets.For(3).Name),
        new(4, "Dxvk.Preset4", null, DxvkHdrPresets.For(4).Name),
        new(5, null, "Experimental", DxvkHdrPresets.For(5).Name)); // the same word in both languages
    // w8/reshade-ini rows
    // w8/renodx rows
    // w8/commit-point rows
    // w10/dlss-presets rows
    /// <summary>
    /// #211/#215: a preset list that keeps <paramref name="saved"/> visible and selectable when the manifest no longer
    /// lists it (never silently dropped; shown by its number, before "NVIDIA Recommended").
    /// </summary>
    public static OptionList<uint> DlssPresetsWithSaved(IReadOnlyList<DlssPreset> presets, uint saved)
    {
        if (saved == DlssPresetCatalogue.Default || presets.Any(p => p.Value == saved)) return DlssPresets(presets);
        var list = presets.ToList();
        list.Insert(Math.Max(1, list.Count - 1), new DlssPreset(NvidiaLaunchSettings.Format(saved), saved));
        return DlssPresets(list);
    }

    /// <summary>
    /// #215: the Settings and DLSS-batch preset dropdowns — the same entries and labels as <see cref="DlssPresets"/>
    /// (with <paramref name="saved"/> kept), headed by "Do not change" (null) when <paramref name="doNotChange"/>.
    /// </summary>
    public static OptionList<uint?> DlssPresetChoices(IReadOnlyList<DlssPreset> presets, uint saved, bool doNotChange)
    {
        var entries = DlssPresetsWithSaved(presets, saved).Entries
            .Select(e => new OptionEntry<uint?>(e.Value, e.TextKey, e.FixedLabel, e.Aliases));
        return doNotChange
            ? new(null, null, [new OptionEntry<uint?>(null, "Win.DoNotChange"), .. entries])
            : new(DlssPresetCatalogue.Default, null, [.. entries]);
    }
    // w10/archives rows
    // w10/journal-holds rows
    // w11/download-idle rows
    // w11/nr-gpu rows
    // w11/nightly-switch rows
    // w11/nr-check rows
    // w12/mfg rows
    // w12/shaders rows
    // w12/update-all rows
    // w12/github-cache rows
    // w12/luma rows
    // w12/epic rows
    // w12/nr-logs rows
    // w12/pins rows
    // w12/hdr-wsi rows

    /// <summary>The "Latest" entry heading every version list.</summary>
    public static string LatestDisplay() => UiLocalizationService.Text("Ui.OptionLatest");

    /// <summary>True for the "Latest" entry in either language (a list can outlive a language switch).</summary>
    public static bool IsLatest(string? value) => IsKeyText(value, "Ui.OptionLatest");

    /// <summary>The "Do not change" entry of the DLSS default-version lists.</summary>
    public static string DoNotChangeDisplay() => UiLocalizationService.Text("Win.DoNotChange");

    /// <summary>True for the "Do not change" entry in either language.</summary>
    public static bool IsDoNotChange(string? value) => IsKeyText(value, "Win.DoNotChange");

    private static bool IsKeyText(string? value, string key)
        => !string.IsNullOrWhiteSpace(value) &&
           OptionLists.Languages.Any(language =>
               string.Equals(value.Trim(), UiLocalizationService.TextFor(language, key), StringComparison.OrdinalIgnoreCase));
}
