using CommunityToolkit.Mvvm.ComponentModel;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Hdr;
using RHI.Platform.Linux.Launch;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.ViewModels;

/// <summary>
/// The runtime rows of the "Execution / game" section (epic #89 unit 6): detected graphics API and its evidence, the
/// per-game API override, the OptiScaler variant preference, the Luma mode, the HDR launch profile and the neural
/// rendering recommendation. Dropdowns hold <c>{Value, Display}</c> option items (UI-12/20): the selection is the
/// stored value's item, and a language change relabels the items in place instead of rebuilding the lists.
/// </summary>
public sealed partial class RuntimePanelViewModel : PanelViewModel
{
    private readonly LinuxManagedComponentService _managedComponents;
    private readonly GraphicsApiOverrideStore _apiOverrideStore;
    private readonly OptiScalerVariantPreferenceStore _optiScalerVariantStore;
    private readonly LinuxHdrLaunchProfileService _hdrProfiles;

    internal RuntimePanelViewModel(IPanelHost host, LinuxManagedComponentService managedComponents, GraphicsApiOverrideStore apiOverrideStore,
        OptiScalerVariantPreferenceStore optiScalerVariantStore, LinuxHdrLaunchProfileService hdrProfiles) : base(host)
    {
        _managedComponents = managedComponents;
        _apiOverrideStore = apiOverrideStore;
        _optiScalerVariantStore = optiScalerVariantStore;
        _hdrProfiles = hdrProfiles;
        SelectedGraphicsApiOverride = FormatGraphicsApiOverride(null);
        SelectedOptiScalerVariant = FormatOptiScalerVariant(OptiScalerVariant.Stable);
        SelectedLumaModePreference = FormatLumaModePreference(LumaModePreference.Auto);
        SelectedHdrMode = FormatHdrMode(LinuxHdrModes.Off);
        Nvidia = new NvidiaSettingsPresenter(this);
    }

    /// <summary>#211: the per-game NVIDIA settings (shown in the DLSS section, saved with this panel's launch profile).</summary>
    public NvidiaSettingsPresenter Nvidia { get; }

    /// <summary>#211: the selected game, for the NVIDIA settings' wording.</summary>
    internal DetectedGame? SelectedGameForNvidia => SelectedGame;

    /// <summary>
    /// #211: the DLSS features the selected game ships, from its published analysis (null while it is worked out: a
    /// saved NVIDIA choice then applies as it is, but the settings are not offered).
    /// </summary>
    private NvidiaDlssFamilies? NvidiaFamilies()
        => CurrentAnalysis?.Dlss is { } dlss ? LinuxDlssDefaultsService.Families(dlss) : null;

    /// <summary>#215: the host the NVIDIA settings are planned for (the same for every game; never probed here).</summary>
    internal LinuxHdrHostSnapshot NvidiaHost => HdrHost;

    /// <summary>
    /// #215: changes the NVIDIA settings of each of <paramref name="games"/> (any game, not only the selected one) in the
    /// launch profiles, in one library write: <paramref name="change"/> gets a game's saved settings (null = none) and
    /// returns the new ones (null = none). A game whose settings come back unchanged is left alone. The selected game's
    /// controls follow. <see cref="NvidiaSettingsWrite.Refused"/> says why nothing was written (library writes wait) or
    /// why the save was refused (the change is then kept for this session, as every launch-profile change).
    /// </summary>
    internal NvidiaSettingsWrite WriteNvidiaSettings(IReadOnlyList<DetectedGame> games, Func<DetectedGame, NvidiaGameSettings?, NvidiaGameSettings?> change)
    {
        if (games.Count == 0) return new(0, null);
        if (Host.LibraryWritesPaused()) return new(0, StatusText);
        // A restored library file becomes the in-memory state here: the selected game's controls reload from it even when
        // that game is not among the written ones, or its next control change would save the stand-in over its
        // restored profile (w10 review 1, Refs #149).
        Host.AdoptRestoredLibraryFile(reloadHdrControls: true);
        var changed = 0;
        foreach (var game in games)
        {
            var key = LinuxGameLibraryStore.GameKey(game);
            Host.LibraryState.HdrProfiles.TryGetValue(key, out var saved);
            var before = saved?.Nvidia?.Copy().Normalize() is { } b && !b.IsDefault() ? b : null;
            var after = change(game, before?.Copy())?.Copy().Normalize() is { } a && !a.IsDefault() ? a : null;
            if (SameNvidia(before, after)) continue;
            // The stored profile is changed in place: its other settings (and any a later build adds) stay as they are.
            var profile = saved ?? new LinuxHdrGameProfile();
            profile.Nvidia = after;
            profile.Normalize();
            if (profile.IsDefault()) Host.LibraryState.HdrProfiles.Remove(key);
            else Host.LibraryState.HdrProfiles[key] = profile;
            changed++;
        }
        if (changed == 0) return new(0, null);
        var refused = Host.PersistLibraryState("Ui.WhatHdrProfile");
        if (SelectedGame is { } selected && games.Any(game => LinuxGameLibraryStore.GameKey(game) == LinuxGameLibraryStore.GameKey(selected)))
            LoadHdrProfile(selected);
        return new(changed, refused);
    }

    private static bool SameNvidia(NvidiaGameSettings? a, NvidiaGameSettings? b)
        => a is null || b is null
            ? a is null && b is null
            : System.Text.Json.JsonSerializer.Serialize(a) == System.Text.Json.JsonSerializer.Serialize(b);

    /// <summary>
    /// #211: a NVIDIA settings control changed (<paramref name="change"/>): save it with the launch profile. After a
    /// restored library file only that change is applied to the restored settings (the others stay as restored).
    /// </summary>
    internal void SaveNvidiaSettings(Action<NvidiaGameSettings> change)
    {
        if (SelectedGame is { } game)
            SaveHdrProfile(game, HdrControl.Nvidia, restored =>
            {
                var merged = restored?.Copy() ?? new NvidiaGameSettings();
                change(merged);
                return merged.Normalize();
            });
    }

    /// <summary>
    /// #211: Restore all in the DLSS section: every NVIDIA setting of <paramref name="game"/> back to Default (as
    /// upstream's Restore all clears its preset overrides). False when nothing was chosen or library writes wait.
    /// </summary>
    /// <param name="refused">S3: the save's refusal (the change lasts for this session only), null when it was saved.</param>
    internal bool ResetNvidiaSettings(DetectedGame game, out string? refused)
    {
        refused = null;
        if (!ReferenceEquals(game, SelectedGame) || !Nvidia.HasChoices || Host.LibraryWritesPaused()) return false;
        Nvidia.Load(null);
        refused = SaveHdrProfile(game, HdrControl.Nvidia, _ => null);
        return true;
    }

    /// <summary>
    /// #346 (upstream 2.9.6.10 Reset this game's settings: the HDR and RES buttons follow Settings again): the game's HDR on
    /// launch mode and its resolution switch go back to off, each saved as its control saves it. The size picked and the
    /// legacy WSI choice stay (upstream's reset keeps the resolution it would switch to); the NVIDIA settings are their own step.
    /// </summary>
    /// <param name="refused">S3: the first save's refusal (the change lasts for this session only), null when both were saved.</param>
    internal bool ResetLaunchToggles(DetectedGame game, out string? refused)
    {
        refused = null;
        if (!ReferenceEquals(game, SelectedGame) || Host.LibraryWritesPaused()) return false;
        _hdrSaveRefusal = null;
        var changed = false;
        if (ParseHdrMode(SelectedHdrMode) != LinuxHdrModes.Off)
        {
            SelectedHdrMode = FormatHdrMode(LinuxHdrModes.Off);
            changed = true;
        }
        if (ResolutionToggle)
        {
            ResolutionToggle = false;
            changed = true;
        }
        refused = _hdrSaveRefusal; // the controls' own saves (their change handlers) set it
        _hdrSaveRefusal = null;
        return changed;
    }

    // S3: the first refusal of the HDR profile saves a reset makes through the controls, for the reset's status line.
    private string? _hdrSaveRefusal;

    /// <summary>
    /// #211 (shell hook): the status line of a launch RHI applies a profile to — the HDR mode's, or the NVIDIA settings'
    /// when HDR is Off.
    /// </summary>
    internal string ProfileLaunchLine(DetectedGame game, LinuxHdrLaunchPlan plan)
        => plan.Enabled ? TF("Vm.LaunchingHDRProfile", game.Name, SelectedHdrMode.Display)
            : plan.Nvidia.HasVariables ? NvidiaLaunchText.Launching(game) : FrameRateLimitText.Launching(game, plan.FrameRate.Limit); // #310

    /// <summary>#211: a status line from the NVIDIA settings (Copy launch options).</summary>
    internal void ReportNvidiaStatus(string text) => StatusText = text;

    /// <summary>
    /// The OptiScaler ⚙ "Nightly build" row (sync #156): follows this panel's OptiScaler channel; one instance per shell.
    /// </summary>
    public OptiScalerNightlyBuildPresenter OptiScalerNightlyBuild
        => OptiScalerNightlyBuildPresenter.For(Shell, this, _managedComponents, Host.TryPersist);

    /// <summary>A game was selected (or none): the rows show its saved preferences.</summary>
    internal void OnSelectionChanged(DetectedGame? value)
    {
        if (value is null)
        {
            ResetGraphicsApiOverride();
            ResetOptiScalerVariant();
            ResetHdrProfile();
            LoadHdrSupport(null); // #251
            return;
        }
        LoadGraphicsApiOverride(value);
        LoadOptiScalerVariant(value);
        LoadLumaModePreference(value);
        LoadHdrProfile(value);
        LoadHdrSupport(value); // #251
    }

    /// <summary>The selection, its analysis or the language changed: every derived row.</summary>
    internal void NotifySection()
    {
        OnPropertyChanged(nameof(SelectedApi));
        OnPropertyChanged(nameof(SelectedApiEvidence));
        OnPropertyChanged(nameof(CanSelectGraphicsApiOverride));
        OnPropertyChanged(nameof(GraphicsApiOverrideHint));
        OnPropertyChanged(nameof(CanSelectLumaMode));
        OnPropertyChanged(nameof(LumaPolicyText));
        OnPropertyChanged(nameof(LumaCoexistenceText));
        OnPropertyChanged(nameof(SelectedEngineHint));
        OnPropertyChanged(nameof(ResolutionRowLabel)); // w12/hdr-wsi: follows the UI language
        NotifyHdrProfile();
    }

    internal void NotifyBusy()
    {
        NotifyHdrProfile();
        OnPropertyChanged(nameof(CanSelectGraphicsApiOverride));
        OnPropertyChanged(nameof(CanSelectLumaMode));
    }

    internal void NotifyProbeBusy() => OnPropertyChanged(nameof(CanSelectLumaMode));

    internal void NotifyNeuralRecommendation() => OnPropertyChanged(nameof(NeuralRenderingRecommendation));

    /// <summary>The UI language changed: the dropdowns' labels follow, their selections (values) stay.</summary>
    internal void RefreshLocalized()
    {
        GraphicsApiOverrideOptions.Relabel();
        OptiScalerVariantOptions.Relabel();
        HdrModeOptions.Relabel();
        LumaModeOptions.Relabel();
        Nvidia.RefreshLocalized(); // #211
    }

    public OptionItems<GraphicsApi?> GraphicsApiOverrideOptions { get; } = OptionLists.GraphicsApiOverride.Options();

    /// <summary>
    /// #271: the OptiScaler versions (built-ins, manifest forks, custom builds). Rebuilt by <see cref="RefreshOptiScalerVersions"/>
    /// when a game is shown and when the ⚙ opens, because the manifest and Settings › Components change the list.
    /// </summary>
    [ObservableProperty] private OptionItems<OptiScalerVariant> optiScalerVariantOptions = OptionLists.OptiScalerVariant.Options();

    /// <summary>The same versions under the same labels keep the same items (a bound selection stays the same instance).</summary>
    private void UseOptiScalerVersions(OptionList<OptiScalerVariant> list)
    {
        if (list.Values.SequenceEqual(OptiScalerVariantOptions.Select(item => item.Value))
            && list.Items.SequenceEqual(OptiScalerVariantOptions.Select(item => item.Display), StringComparer.Ordinal)) return;
        OptiScalerVariantOptions = list.Options();
    }

    /// <summary>#271: rebuilds the version list, keeping the selected version (also one that is no longer listed).</summary>
    internal void RefreshOptiScalerVersions()
    {
        var selected = SelectedOptiScalerVariant?.Value ?? OptiScalerVariant.Stable;
        var wasLoading = _loadingOptiScalerVariant;
        _loadingOptiScalerVariant = true;
        try
        {
            UseOptiScalerVersions(OptionLists.OptiScalerVariantsWith(selected));
            SelectedOptiScalerVariant = OptiScalerVariantOptions.For(selected);
        }
        finally { _loadingOptiScalerVariant = wasLoading; }
    }

    /// <summary>
    /// What an OptiScaler channel is, in plain words (#174): the dropdown's per-channel 2 s tooltip and the line under it
    /// that names the chosen channel, so F5 DLSSNR (and the others) are visible without opening the list.
    /// </summary>
    public static string OptiScalerChannelText(OptiScalerVariant variant)
    {
        if (variant == OptiScalerVariant.Nightly) return UiLocalizationService.Text("Win.OptiScalerChannelNightly");
        if (variant == OptiScalerVariant.DlssNr) return UiLocalizationService.Text("Win.OptiScalerChannelDlssNr");
        if (variant == OptiScalerVariant.F5) return UiLocalizationService.Text("Win.OptiScalerChannelF5");
        if (variant.IsFork)
        {
            // #271: the four forks RHI knew before the manifest list keep their translated text; others show the manifest's.
            var key = variant.Key switch { "venom" => "Osf.Venom", "nr-presr-mfg" => "Osf.NrPreSrMfg", "feeder-nr" => "Osf.FeederNr", "opennr" => "Osf.OpenNr", _ => null };
            if (key is not null) return UiLocalizationService.Text(key);
            return OptiScalerForks.Get(variant) is { } fork
                ? UiLocalizationService.Format("Osf.ManifestFork", fork.Label, fork.Description)
                : UiLocalizationService.Text("Osf.RemovedFork");
        }
        if (variant.IsCustom)
            return OptiScalerCustomBuilds.Get(variant) is { } build
                ? UiLocalizationService.Format("Osc.CustomTip", build.Name, build.Origin)
                : UiLocalizationService.Text("Osc.CustomRemovedTip");
        return UiLocalizationService.Text("Win.OptiScalerChannelStable");
    }

    public OptionItems<LumaModePreference> LumaModeOptions { get; } = OptionLists.LumaMode.Options();

    public OptionItems<string> HdrModeOptions { get; } = OptionLists.HdrMode.Options();

    private bool _loadingGraphicsApiOverride;

    private bool _loadingOptiScalerVariant;

    private bool _loadingLumaModePreference;

    private bool _loadingHdrProfile;

    private LinuxHdrHostSnapshot? _lastHdrHost;

    /// <summary>The start-up HDR host probe, then each published analysis's (the plan is built for it).</summary>
    internal LinuxHdrHostSnapshot? LastHdrHost
    {
        get => _lastHdrHost;
        set => _lastHdrHost = value;
    }

    [ObservableProperty] private OptionItem<GraphicsApi?> selectedGraphicsApiOverride = null!;

    [ObservableProperty] private OptionItem<OptiScalerVariant> selectedOptiScalerVariant = null!;

    [ObservableProperty] private OptionItem<LumaModePreference> selectedLumaModePreference = null!;

    [ObservableProperty] private OptionItem<string> selectedHdrMode = null!;

    [ObservableProperty] private bool hdrLegacyWsi;

    // #191 resolution auto-toggle (per game, saved with the HDR profile).
    [ObservableProperty] private bool resolutionToggle;

    [ObservableProperty] private OptionItem<string> selectedResolution = OptionLists.GameResolution.Options().For(OptionLists.GameResolution.Fallback);

    /// <summary>The sizes offered: the display's own once its tool listed them (<see cref="UseDisplayResolutions"/>), else a fixed list.</summary>
    public OptionItems<string> ResolutionOptions { get; private set; } = OptionLists.GameResolution.Options();

    private OptionList<string> _resolutionList = OptionLists.GameResolution;
    private IReadOnlyList<string>? _displaySizes;

    /// <summary>
    /// #191: the display's tool listed its sizes: offer those (the saved choice of the selected game stays in the list
    /// even when the display lacks it). The shown choice is kept; nothing is saved.
    /// </summary>
    internal void UseDisplayResolutions(IReadOnlyList<DisplayResolution> sizes)
    {
        _displaySizes = sizes.Select(size => size.ToString()).ToArray();
        RebuildResolutionOptions(SavedResolution());
    }

    /// <summary>The selected game's saved resolution, or null.</summary>
    private string? SavedResolution()
        => SelectedGame is { } game && Host.LibraryState.HdrProfiles.TryGetValue(LinuxGameLibraryStore.GameKey(game), out var saved)
            ? saved.Normalize().Resolution
            : null;

    /// <summary>
    /// Rebuilds the list from the display's sizes plus <paramref name="keep"/> (callers rebuild only when keep is missing or
    /// the sizes are new) and selects keep, else the shown choice when still offered, else the list's fallback; nothing is saved.
    /// </summary>
    private void RebuildResolutionOptions(string? keep)
    {
        if (_displaySizes is null) return;
        var list = OptionLists.GameResolutionFrom(_displaySizes, keep);
        var shown = keep ?? (SelectedResolution?.Value is { } current && list.Values.Contains(current, StringComparer.OrdinalIgnoreCase) ? current : list.Fallback);
        var loading = _loadingHdrProfile;
        _loadingHdrProfile = true;
        try
        {
            _resolutionList = list;
            ResolutionOptions = list.Options();
            OnPropertyChanged(nameof(ResolutionOptions));
            SelectedResolution = ResolutionOptions.For(shown);
        }
        finally { _loadingHdrProfile = loading; }
        RaiseHdrPlanChanged();
    }

    /// <summary>
    /// #191: the toggle shows only where a plan could ever apply on this card and desktop (owner rule: hide, not disable).
    /// w12/hdr-wsi (#251 correction F1): it has its own row and stays when the HDR row is hidden, wherever a plan with HDR
    /// Off can apply — a desktop switch around a game RHI starts. Gamescope (and so a store hand-off, whose size travels
    /// only in gamescope's launch options) needs the HDR row, so with that row hidden it no longer counts.
    /// </summary>
    public bool ShowResolutionToggle => SelectedGame is { } game && DisplayModeSwitcher.CanEverApply(game, HdrHost)
                                        && (ShowHdrSection || CanSwitchDesktop(game, HdrHost));

    /// <summary>
    /// A display switch with HDR Off: a game RHI starts, on a probed desktop whose tool is installed (an unprobed host has no
    /// desktop or tool to read, so a hidden-HDR game shows the toggle once the probe says it can apply).
    /// </summary>
    private static bool CanSwitchDesktop(DetectedGame game, LinuxHdrHostSnapshot host)
        => !LaunchHandoffClassifier.IsHandoff(game) && DisplayModeSwitcher.AvailableTool(host) != DisplayTool.None;

    /// <summary>w12/hdr-wsi (#251 correction): the label of the resolution toggle's own row.</summary>
    public string ResolutionRowLabel => T("Hw.ResolutionRow");

    /// <summary>
    /// #250: the Legacy HDR WSI tick shows only where the probed host needs the layer (NVIDIA driver older than 595);
    /// hidden, not disabled, elsewhere and until the host is probed. Hidden, it keeps the saved value: <see cref="HdrLegacyWsi"/>
    /// still holds the profile's tick, so a save from another HDR control never turns it off (the plan leaves it out).
    /// </summary>
    public bool ShowHdrLegacyWsi => SelectedGame is not null && LinuxHdrLaunchProfileService.OffersLegacyWsi(HdrHost);

    /// <summary>
    /// #251: the profile a launch uses. While the HDR section is hidden (RHI's data says the game has no HDR and no HDR mod
    /// is installed) its saved HDR mode is kept but not used: HDR Off — no HDR variables, no wrapper, nothing to paste.
    /// The resolution toggle is not HDR (coordinator, correction round 1): it applies as for any HDR-Off game (a desktop
    /// switch around a direct start; a hand-off keeps its own rule). The NVIDIA settings (DLSS section) still apply.
    /// </summary>
    private LinuxHdrGameProfile PlannedProfile()
    {
        var profile = ShownProfile();
        if (!ShowHdrSection) profile.Mode = LinuxHdrModes.Off;
        return profile;
    }

    /// <summary>The profile the controls show (HDR mode, legacy WSI, resolution toggle and size).</summary>
    private LinuxHdrGameProfile ShownProfile() => new LinuxHdrGameProfile
    {
        Mode = ParseHdrMode(SelectedHdrMode), EnableLegacyWsi = HdrLegacyWsi,
        ResolutionToggle = ResolutionToggle, Resolution = SelectedResolution?.Value,
        Nvidia = Nvidia?.Shown // #211 (null only while the constructor runs)
    }.Normalize();

    /// <summary>#191: what happens to the display when Play starts the selected game.</summary>
    public ResolutionPlan SelectedResolutionPlan => SelectedGame is null
        ? ResolutionPlan.Off
        : DisplayModeSwitcher.Plan(SelectedGame, PlannedProfile(), SelectedHdrPlan, HdrHost);

    /// <summary>#191: the plain line under the resolution controls (hidden while the toggle is off).</summary>
    public string ResolutionHint => ResolutionText.Hint(SelectedResolutionPlan, SelectedGame);

    public string SelectedApi
    {
        get
        {
            if (SelectedGame is null) return T("Vm.Unknown");
            if (SelectedGame.UserGraphicsApiOverride is GraphicsApi explicitApi && explicitApi != GraphicsApi.Unknown)
            {
                var detected = IsSelectionProbeBusy
                    ? T("Vm.DetectorStillRunning")
                    : SelectedGame.GraphicsApi != GraphicsApi.Unknown
                        ? TF("Vm.Detected", FormatApi(SelectedGame.GraphicsApi))
                        : T("Vm.DetectedAPIUnknown");
                return TF("Vm.ExplicitOverride", FormatApi(explicitApi), detected);
            }
            if (SelectedGame.ManifestGraphicsApiOverride is GraphicsApi manifestApi && manifestApi != GraphicsApi.Unknown)
            {
                var detected = IsSelectionProbeBusy
                    ? T("Vm.DetectorStillRunning")
                    : SelectedGame.GraphicsApi != GraphicsApi.Unknown
                        ? TF("Vm.Detected", FormatApi(SelectedGame.GraphicsApi))
                        : T("Vm.DetectedAPIUnknown");
                var manifestApis = SelectedGame.ManifestGraphicsApis.Count > 0
                    ? string.Join(" / ", SelectedGame.ManifestGraphicsApis.Select(FormatApi))
                    : FormatApi(manifestApi);
                return TF("Vm.UpstreamRHICompatibilityData", manifestApis, detected);
            }
            if (IsSelectionProbeBusy) return T("Vm.Detecting");
            if (SelectedGame.GraphicsApi != GraphicsApi.Unknown)
                return $"{FormatApi(SelectedGame.GraphicsApi)} · {FormatGraphicsApiConfidence(SelectedGame.GraphicsApiConfidence)}";
            return SelectedGame.GraphicsApis.Count > 0
                ? $"{string.Join(" / ", SelectedGame.GraphicsApis.Select(FormatApi))} · {FormatGraphicsApiConfidence(SelectedGame.GraphicsApiConfidence)}"
                : T("Vm.Unknown");
        }
    }

    public string SelectedApiEvidence
    {
        get
        {
            if (SelectedGame is null) return T("Vm.NoReliableGraphicsAPISignatureWas");
            var detected = IsSelectionProbeBusy
                ? T("Vm.AnalyzingExecutableEngineConfigurationLocalRunti")
                : PresentOr(SelectedGame.GraphicsApiEvidence, T("Vm.NoReliableGraphicsAPISignatureWas"));
            if (SelectedGame.UserGraphicsApiOverride is GraphicsApi explicitApi && explicitApi != GraphicsApi.Unknown)
                return TF("Vm.ExplicitPerGameAuthorityDetectorEvidence", FormatApi(explicitApi), detected);
            if (SelectedGame.ManifestGraphicsApiOverride is GraphicsApi manifestApi && manifestApi != GraphicsApi.Unknown)
            {
                var manifestApis = SelectedGame.ManifestGraphicsApis.Count > 0
                    ? string.Join(" / ", SelectedGame.ManifestGraphicsApis.Select(FormatApi))
                    : FormatApi(manifestApi);
                return TF("Vm.UpstreamRHICompatibilityLocalDetectionPreserved", manifestApis, detected);
            }
            return detected;
        }
    }

    public bool CanSelectGraphicsApiOverride => SelectedGame is not null
        && HasConfirmedPatchTarget
        && !IsBusy
        && !string.Equals(SelectedGame.Runner, "Native Linux", StringComparison.OrdinalIgnoreCase);

    public string GraphicsApiOverrideHint
    {
        get
        {
            if (SelectedGame is null) return T("Vm.SelectWindowsGame");
            if (string.Equals(SelectedGame.Runner, "Native Linux", StringComparison.OrdinalIgnoreCase))
                return T("Vm.NativeLinuxTargetsDoNotUse");
            if (SelectedGame.UserGraphicsApiOverride == GraphicsApi.DirectX11 &&
                SelectedGame.EngineHint?.Contains("Unreal", StringComparison.OrdinalIgnoreCase) == true)
                return SelectedGame.EngineHint.Contains("Unreal Engine 5", StringComparison.OrdinalIgnoreCase)
                    ? T("Vm.ExplicitDX11AuthorityEnablesUpstreamGeneric")
                    : T("Vm.ExplicitDX11AuthorityCanEnableGeneric");
            if (SelectedGame.HasExplicitGraphicsApiOverride)
                return T("Vm.ExplicitUserOverrideTakesPriorityComponent");
            if (SelectedGame.ManifestGraphicsApiOverride is GraphicsApi manifestApi)
            {
                var manifestApis = SelectedGame.ManifestGraphicsApis.Count > 0
                    ? string.Join(" / ", SelectedGame.ManifestGraphicsApis.Select(FormatApi))
                    : FormatApi(manifestApi);
                return TF("Vm.AutomaticUsesUpstreamRHICompatibilityData", manifestApis);
            }
            return T("Vm.AutomaticUsesRuntimeFileDetectionUpstream");
        }
    }

    public bool CanSelectLumaMode => SelectedGame is not null && HasConfirmedPatchTarget && !IsBusy && !IsSelectionProbeBusy
        && !string.Equals(SelectedGame.Runner, "Native Linux", StringComparison.OrdinalIgnoreCase);

    public string LumaPolicyText
    {
        get
        {
            if (SelectedGame is null) return T("Vm.SelectWindowsGame");
            return Facts is { } facts ? UiLocalizationService.Present(facts.LumaPolicy.Summary) : "";
        }
    }

    public string LumaCoexistenceText
    {
        get
        {
            if (SelectedGame is null || Facts is not { } facts) return "";
            return facts.LumaPolicy.RenoDxCompatible
                ? T("Vm.UpstreamRHICompatibilityDataAllowsRenoDX")
                : T("Vm.RenoDXLumaRemainMutuallyExclusiveUnless");
        }
    }

    public bool CanEditHdrProfile => SelectedGame is not null && !IsBusy;

    // ---- #251: the HDR launch section only for games that can use HDR -------------------------------------------------

    private HdrSupportService? _hdrSupport;
    private HdrSupportEvidence? _hdrSupportEvidence;
    private DetectedGame? _hdrSupportFor;
    private CancellationTokenSource? _hdrSupportCancel;
    // w12 follow-up (re-review hdr-wsi n4): each selection's source is disposed once its lookup has ended — by the lookup
    // itself when the user has already left, else by the next selection (which cancels it first).
    private readonly object _hdrSupportGate = new();
    private bool _hdrSupportLookupEnded;

    /// <summary>#251: the HDR support resolver (wired by <c>AppComposition</c>); null = nothing known, the section always shows.</summary>
    internal HdrSupportService? HdrSupport
    {
        get => _hdrSupport;
        set
        {
            _hdrSupport = value;
            LoadHdrSupport(SelectedGame);
        }
    }

    /// <summary>#251: the lookup started for the selected game (tests await it); null when none was needed.</summary>
    internal Task? HdrSupportLookup { get; private set; }

    /// <summary>#251: what RHI's data says about the selected game's HDR (null while not known).</summary>
    internal HdrSupportEvidence? HdrSupportKnown => _hdrSupportEvidence;

    /// <summary>The HDR mod RHI installed on the selected game, from its analysis; null when none (or not analysed yet).</summary>
    private ManagedComponent? InstalledHdrMod => CurrentAnalysis is { } analysis ? HdrSupportRule.InstalledHdrMod(analysis.Components) : null;

    /// <summary>
    /// #251 (owner rule: hide what cannot apply; "safe, not sorry"): the HDR launch section shows unless RHI's data says the
    /// game has no HDR and no HDR mod RHI installed is on it. Unknown, a failed lookup and a game not analysed yet show it.
    /// </summary>
    public bool ShowHdrSection => SelectedGame is null
                                  || HdrSupportRule.ShowsHdrSection(_hdrSupportEvidence, CurrentAnalysis is null ? null : InstalledHdrMod is not null);

    /// <summary>
    /// #312 (upstream 2.9.3 ShowHdrLaunchButton): the HDR row is on the page when the section applies and Settings › Display
    /// &amp; HDR does not hide it. Hiding only hides the row: the game's own HDR choice still applies at launch.
    /// </summary>
    public bool ShowHdrRow => ShowHdrSection && Host.Settings.ShowHdrLaunchButton;

    /// <summary>#312 (upstream ShowResLaunchButton): the resolution row, unless Settings hides it (the game's choice still applies).</summary>
    public bool ShowResolutionRow => ShowResolutionToggle && Host.Settings.ShowResLaunchButton;

    /// <summary>#312: Settings changed the Show / Hide choice.</summary>
    internal void NotifyLaunchButtonsShown()
    {
        OnPropertyChanged(nameof(ShowHdrRow));
        OnPropertyChanged(nameof(ShowResolutionRow));
    }
    /// <summary>#309 (upstream 2.8.9): the HDR mode list's tooltip says whether HDR is on for this game, and how.</summary>
    public string HdrModeTip => LaunchToggleTips.Hdr(ParseHdrMode(SelectedHdrMode) != LinuxHdrModes.Off, SelectedHdrMode?.Display ?? "");

    /// <summary>#309 (upstream 2.8.9): the resolution switch's tooltip says whether it is on for this game.</summary>
    public string ResolutionToggleTip => LaunchToggleTips.Resolution(ResolutionToggle);

    /// <summary>#251: why the section shows, for the ~2 s tooltip on its label (provenance only there).</summary>
    public string? HdrSectionTip
    {
        get
        {
            if (SelectedGame is null || !ShowHdrSection) return null;
            var evidence = _hdrSupportEvidence ?? HdrSupportEvidence.Unchecked;
            if (evidence.Answer != HdrSupportAnswer.Yes && InstalledHdrMod is { } mod) return TF("Hw.HdrTipMod", mod.DisplayName);
            return T(evidence.Source switch
            {
                HdrSupportSource.CuratedList => "Hw.HdrTipCurated",
                HdrSupportSource.PcGamingWiki => "Hw.HdrTipPcgw",
                HdrSupportSource.PcGamingWikiHackable => "Hw.HdrTipPcgwHackable",
                HdrSupportSource.MicrosoftStore => "Hw.HdrTipStore",
                HdrSupportSource.PcGamingWikiUnknown => "Hw.HdrTipUnknown",
                _ => "Hw.HdrTipUnchecked"
            });
        }
    }

    /// <summary>A game was selected (or none): its known answer at once, else a lookup whose answer arrives later.</summary>
    private void LoadHdrSupport(DetectedGame? game)
    {
        // Correction F6: the lookup for the game the user has left is cancelled, so arrowing through the library never
        // queues PCGamingWiki requests nobody waits for in front of the selected game's (and the graphics-API lookup's).
        CancellationTokenSource? left;
        bool leftEnded;
        lock (_hdrSupportGate)
        {
            left = _hdrSupportCancel;
            leftEnded = _hdrSupportLookupEnded;
            _hdrSupportCancel = null;
        }
        if (left is not null)
        {
            try { left.Cancel(); }
            catch (ObjectDisposedException) { } // its lookup ended (and disposed it) meanwhile: nothing left to cancel
            if (leftEnded) left.Dispose();
        }
        _hdrSupportFor = game;
        _hdrSupportEvidence = game is null ? null : _hdrSupport?.Peek(game);
        HdrSupportLookup = null;
        RaiseHdrPlanChanged();
        if (game is not null && _hdrSupportEvidence is null && _hdrSupport is { } support)
        {
            var cancel = new CancellationTokenSource();
            lock (_hdrSupportGate)
            {
                _hdrSupportCancel = cancel;
                _hdrSupportLookupEnded = false;
            }
            var lookup = ResolveHdrSupportAsync(support, game, cancel);
            HdrSupportLookup = lookup;
            UiExceptionGuard.Forget(lookup, "hdr-support");
        }
    }

    private async Task ResolveHdrSupportAsync(HdrSupportService support, DetectedGame game, CancellationTokenSource cancel)
    {
        HdrSupportEvidence evidence;
        try { evidence = await support.ResolveAsync(game, cancel.Token); }
        finally
        {
            bool disposeNow;
            lock (_hdrSupportGate)
            {
                disposeNow = !ReferenceEquals(_hdrSupportCancel, cancel);
                if (!disposeNow) _hdrSupportLookupEnded = true;
            }
            if (disposeNow) cancel.Dispose();
        }
        // An answer for a game the user has left (late, or the Unknown of a cancelled lookup) never lands on another game.
        if (!ReferenceEquals(_hdrSupportFor, game) || !ReferenceEquals(SelectedGame, game)) return;
        _hdrSupportEvidence = evidence;
        RaiseHdrPlanChanged();
    }

    public LinuxHdrLaunchPlan SelectedHdrPlan => SelectedGame is null
        ? LinuxHdrLaunchPlan.NoGame
        : _hdrProfiles.BuildPlan(SelectedGame, PlannedProfile(), HdrHost, NvidiaFamilies(),
            (Host as MainWindowViewModel)?.FrameRateLimitFor(SelectedGame), // w14/ui-logic hook (#310)
            (Host as MainWindowViewModel)?.DriverDisplays.For(SelectedGame), // w15/driver-displays (#373): Texture Filtering
            (Host as MainWindowViewModel)?.DriverDisplays.BackgroundFpsFor(SelectedGame)); // and the background FPS limit

    /// <summary>
    /// The HDR host the plan is built for: the selected game's analysis probed it off the UI thread; before the first
    /// analysis has finished, the start-up probe (<see cref="_lastHdrHost"/>). Never probed from a getter (the probe
    /// reads /proc and searches PATH): before the start-up probe lands the plan is built for
    /// <see cref="LinuxHdrHostSnapshot.NotProbed"/> and rebuilt when it lands.
    /// </summary>
    private LinuxHdrHostSnapshot HdrHost => HdrHostFor(Facts, _lastHdrHost);

    internal static LinuxHdrHostSnapshot HdrHostFor(SelectionFacts? facts, LinuxHdrHostSnapshot? startupProbe)
        => facts?.HdrHost ?? startupProbe ?? LinuxHdrHostSnapshot.NotProbed;

    public string HdrProfileHint => HdrLaunchText.Hint(SelectedHdrPlan, SelectedGame);

    public string HdrLaunchOptions => SelectedHdrPlan.LaunchOptions;

    public bool CanCopyHdrLaunchOptions => SelectedGame is not null && SelectedHdrPlan.Enabled && SelectedHdrPlan.CanApply;

    /// <summary>
    /// The launch-profile preview and its Copy button apply only with an HDR mode chosen: with HDR Off both are hidden
    /// (owner rule: hide inapplicable options; Refs #152). A blocked mode still shows them, Copy disabled, with the reason.
    /// </summary>
    public bool ShowHdrLaunchProfile => SelectedGame is not null && SelectedHdrPlan.Enabled;

    public string SelectedEngineHint
    {
        get
        {
            if (IsSelectionProbeBusy) return T("Vm.LoadingUpstreamRHICompatibilityData");
            if (SelectedGame is null) return T("Vm.NoGameSelected");

            var engine = string.IsNullOrWhiteSpace(SelectedGame.EngineHint)
                ? T("Vm.NoUpstreamEngineOverride")
                : SelectedGame.EngineHint;
            // Edit game's bitness wins over the manifest's (Refs #190), as GameArchitecture.Of reads them.
            var architecture = SelectedGame.UserArchitectureOverride switch
            {
                PeArchitecture.X64 => T("Shell.UserX64"),
                PeArchitecture.X86 => T("Shell.UserX86"),
                _ => SelectedGame.ForcedArchitecture switch
                {
                    PeArchitecture.X64 => T("Vm.ForcedX64"),
                    PeArchitecture.X86 => T("Vm.ForcedX86"),
                    _ => ""
                }
            };
            return engine + architecture;
        }
    }

    public string NeuralRenderingRecommendation
    {
        get
        {
            if (SelectedGame is null) return T("Vm.NoGameSelected");
            if (!SelectedGame.HasConfirmedPatchTarget) return T("Vm.WaitingTargetExecutableNoRecommendationWill");
            if (string.Equals(SelectedGame.Runner, "Native Linux", StringComparison.OrdinalIgnoreCase))
                return T("Vm.WindowsNeuralRenderingMethodsNotAvailable");

            if (Facts is not { } facts) return T("Vm.AnalyzingGameFilesBackground");
            var recommended = LinuxManagedComponentService.RecommendedNeuralRenderingMethod(SelectedGame, facts.HasNativeDlssForNeuralRendering);
            if (facts.Architecture == PeArchitecture.X86 && recommended == ManagedComponentKind.Dlss5Feeder)
                return T("Vm.DLSS5Feeder32BitSupportedVia");

            return recommended switch
            {
                ManagedComponentKind.ShortFuse => T("Vm.DLSSToolShortFuseRecommended64Bit"),
                ManagedComponentKind.Dlss5Dx11Bridge => T("Vm.DLSS5ToolDX11BridgeRecommendedDX11"),
                ManagedComponentKind.Dlss5Feeder => T("Vm.DLSS5FeederRecommendedWhenGameHas"),
                ManagedComponentKind.GitcUplift => T("Vm.GITCUpliftRecommended"), // w14/nr (#274)
                _ => T("Vm.NoNeuralRenderingRecommendation")
            };
        }
    }

    partial void OnSelectedGraphicsApiOverrideChanged(OptionItem<GraphicsApi?> value)
    {
        if (value is null || _loadingGraphicsApiOverride || SelectedGame is null) return;
        var api = ParseGraphicsApiOverride(value);
        var game = SelectedGame;
        if (_managedComponents.ReShadeApiSwitchRefusal(game, api) is { } reShadeFirst) { LoadGraphicsApiOverride(game); StatusText = UiLocalizationService.Present(reShadeFirst); return; } // w5/reshade-core (#92)
        // The store is the authority (it is re-read on every refresh): a refused write reverts the dropdown to the
        // saved value instead of claiming the choice holds for the session.
        if (TryPersist(() => _apiOverrideStore.Set(game, api), "Ui.WhatGamePreferences", sessionOnly: false) is { } failure)
        {
            LoadGraphicsApiOverride(game);
            StatusText = failure;
            return;
        }
        game.UserGraphicsApiOverride = api;
        ReevaluateCurrentGameForApiOverride(game);
    }

    partial void OnSelectedOptiScalerVariantChanged(OptionItem<OptiScalerVariant> value)
    {
        if (value is null || _loadingOptiScalerVariant || SelectedGame is null) return;
        var installed = _managedComponents.GetInstalledOptiScalerVariant(SelectedGame);
        if (installed is not null)
        {
            _loadingOptiScalerVariant = true;
            try { SelectedOptiScalerVariant = FormatOptiScalerVariant(installed.Value); }
            finally { _loadingOptiScalerVariant = false; }
            StatusText = T("Vm.RemoveCurrentOptiScalerBeforeSwitchingStable");
            return;
        }
        var game = SelectedGame;
        if (TryPersist(() => _optiScalerVariantStore.Set(game, ParseOptiScalerVariant(value)), "Ui.WhatGamePreferences", sessionOnly: false) is { } failure)
        {
            LoadOptiScalerVariant(game);
            return;
        }
        StatusText = TF("Vm.OptiScalerVariantSelected", value, game.Name);
    }

    partial void OnSelectedLumaModePreferenceChanged(OptionItem<LumaModePreference> value)
    {
        if (value is null || _loadingLumaModePreference || SelectedGame is null) return;
        var preference = ParseLumaModePreference(value);
        var game = SelectedGame;
        LumaPolicySnapshot? policy = null;
        if (TryPersist(() => policy = _managedComponents.SetLumaModePreference(game, preference), "Ui.WhatGamePreferences", sessionOnly: false) is { } failure)
        {
            LoadLumaModePreference(game);
            StatusText = failure;
            return;
        }
        Host.ForgetFilterFacts(game); // the Luma filter follows the new preference
        ReevaluateCurrentGameForLumaPolicy(game, policy!);
    }

    internal void RaiseHdrPlanChanged()
    {
        OnPropertyChanged(nameof(SelectedHdrPlan));
        OnPropertyChanged(nameof(HdrProfileHint));
        OnPropertyChanged(nameof(HdrLaunchOptions));
        OnPropertyChanged(nameof(CanCopyHdrLaunchOptions));
        OnPropertyChanged(nameof(ShowHdrLaunchProfile));
        OnPropertyChanged(nameof(SelectedResolutionPlan));
        OnPropertyChanged(nameof(ResolutionHint));
        OnPropertyChanged(nameof(ShowResolutionToggle));
        OnPropertyChanged(nameof(ShowHdrLegacyWsi)); // #250: follows the host snapshot
        OnPropertyChanged(nameof(ShowHdrSection)); // #251: follows the evidence and the analysis' HDR mods
        NotifyLaunchButtonsShown(); // #312
        OnPropertyChanged(nameof(HdrSectionTip));
        OnPropertyChanged(nameof(HdrModeTip)); // #309
        OnPropertyChanged(nameof(ResolutionToggleTip)); // #309
        Nvidia?.Notify(); // #211
    }

    partial void OnResolutionToggleChanged(bool value)
    {
        RaiseHdrPlanChanged();
        if (_loadingHdrProfile || SelectedGame is null) return;
        SaveHdrProfile(SelectedGame, HdrControl.Resolution);
    }

    partial void OnSelectedResolutionChanged(OptionItem<string> value)
    {
        RaiseHdrPlanChanged();
        if (value is null || _loadingHdrProfile || SelectedGame is null) return;
        SaveHdrProfile(SelectedGame, HdrControl.Resolution);
    }

    partial void OnSelectedHdrModeChanged(OptionItem<string> value)
    {
        RaiseHdrPlanChanged();
        if (value is null || _loadingHdrProfile || SelectedGame is null) return;
        SaveHdrProfile(SelectedGame, HdrControl.Mode);
    }

    partial void OnHdrLegacyWsiChanged(bool value)
    {
        OnPropertyChanged(nameof(SelectedHdrPlan));
        OnPropertyChanged(nameof(HdrProfileHint));
        OnPropertyChanged(nameof(HdrLaunchOptions));
        OnPropertyChanged(nameof(CanCopyHdrLaunchOptions));
        OnPropertyChanged(nameof(ShowHdrLaunchProfile));
        if (_loadingHdrProfile || SelectedGame is null) return;
        SaveHdrProfile(SelectedGame, HdrControl.LegacyWsi);
    }

    private void LoadGraphicsApiOverride(DetectedGame game)
    {
        _loadingGraphicsApiOverride = true;
        try
        {
            game.UserGraphicsApiOverride = _apiOverrideStore.Get(game);
            SelectedGraphicsApiOverride = FormatGraphicsApiOverride(game.UserGraphicsApiOverride);
        }
        finally { _loadingGraphicsApiOverride = false; }
    }

    private void LoadOptiScalerVariant(DetectedGame game)
    {
        _loadingOptiScalerVariant = true;
        try
        {
            // #270: a game with no choice of its own takes Settings › Components › OptiScaler › Default version.
            var variant = ResolveOptiScalerVariant(_managedComponents, _optiScalerVariantStore, Host.Settings, game);
            UseOptiScalerVersions(OptionLists.OptiScalerVariantsWith(variant)); // #271: the list as it stands now
            SelectedOptiScalerVariant = FormatOptiScalerVariant(variant);
        }
        finally { _loadingOptiScalerVariant = false; }
    }

    /// <summary>#273: after a version switch the game's choice is that version, and the ⚙ dropdown shows it.</summary>
    internal void RememberOptiScalerVariant(DetectedGame game, OptiScalerVariant variant)
    {
        TryPersist(() => _optiScalerVariantStore.Set(game, variant), "Ui.WhatGamePreferences", sessionOnly: false);
        if (ReferenceEquals(SelectedGame, game)) LoadOptiScalerVariant(game);
    }

    private void ResetOptiScalerVariant()
    {
        _loadingOptiScalerVariant = true;
        try { SelectedOptiScalerVariant = FormatOptiScalerVariant(OptiScalerVariant.Stable); }
        finally { _loadingOptiScalerVariant = false; }
    }

    /// <summary>
    /// The game's OptiScaler version: the installed one, else the game's own choice, else Settings › Components › OptiScaler
    /// › Default version (#270). #329 review r2 (S18): the row and rhi-cli both resolve it here.
    /// </summary>
    internal static OptiScalerVariant ResolveOptiScalerVariant(LinuxManagedComponentService managed, OptiScalerVariantPreferenceStore store,
        LinuxAppSettings settings, DetectedGame game)
        => managed.GetInstalledOptiScalerVariant(game) ?? store.Get(game, DefaultOptiScalerVariant(settings));

    /// <summary>#270: the Default version setting as a channel (Stable when unset or unknown).</summary>
    internal static OptiScalerVariant DefaultOptiScalerVariant(LinuxAppSettings settings)
        // #271: a custom build that was removed (or a fork RHI does not know) is no default any more.
        => OptiScalerVariant.TryParse(settings.OptiScalerDefaultVersion, out var variant) && OptiScalerVersions.IsKnown(variant) ? variant : OptiScalerVariant.Stable;

    private static OptiScalerVariant ParseOptiScalerVariant(OptionItem<OptiScalerVariant>? item) => item?.Value ?? OptionLists.OptiScalerVariant.Fallback;

    private OptionItem<OptiScalerVariant> FormatOptiScalerVariant(OptiScalerVariant variant) => OptiScalerVariantOptions.For(variant);

    private void LoadLumaModePreference(DetectedGame game)
    {
        _loadingLumaModePreference = true;
        try
        {
            SelectedLumaModePreference = FormatLumaModePreference(_managedComponents.GetLumaPolicy(game).UserPreference);
        }
        finally { _loadingLumaModePreference = false; }
    }

    private void ReevaluateCurrentGameForLumaPolicy(DetectedGame game, LumaPolicySnapshot policy)
    {
        if (!Host.Session.Recompose(game, facts => facts with { LumaPolicy = policy })) Host.NotifySelected();
        OnPropertyChanged(nameof(LumaPolicyText));
        OnPropertyChanged(nameof(LumaCoexistenceText));
        StatusText = $"{game.Name}: {UiLocalizationService.Present(policy.Summary)}.";
    }

    private static string ParseHdrMode(OptionItem<string>? item) => item?.Value ?? OptionLists.HdrMode.Fallback;

    private OptionItem<string> FormatHdrMode(string? mode) => HdrModeOptions.For(mode ?? LinuxHdrModes.Off);

    internal void LoadHdrProfile(DetectedGame game)
    {
        _loadingHdrProfile = true;
        try
        {
            var key = LinuxGameLibraryStore.GameKey(game);
            var profile = Host.LibraryState.HdrProfiles.TryGetValue(key, out var saved)
                ? saved.Normalize()
                : new LinuxHdrGameProfile();
            SelectedHdrMode = FormatHdrMode(profile.Mode);
            HdrLegacyWsi = profile.EnableLegacyWsi;
            ResolutionToggle = profile.ResolutionToggle;
            if (profile.Resolution is { } savedSize && !_resolutionList.Values.Contains(savedSize, StringComparer.OrdinalIgnoreCase))
                RebuildResolutionOptions(savedSize);
            SelectedResolution = ResolutionOptions.For(profile.Resolution ?? _resolutionList.Fallback);
            Nvidia.Load(profile.Nvidia); // #211
        }
        finally { _loadingHdrProfile = false; }
        NotifyHdrProfile();
    }

    private void ResetHdrProfile()
    {
        _loadingHdrProfile = true;
        try
        {
            SelectedHdrMode = FormatHdrMode(LinuxHdrModes.Off);
            HdrLegacyWsi = false;
            ResolutionToggle = false;
            SelectedResolution = ResolutionOptions.For(_resolutionList.Fallback);
            Nvidia.Load(null); // #211
        }
        finally { _loadingHdrProfile = false; }
        NotifyHdrProfile();
    }

    /// <param name="nvidiaChange">#211: the NVIDIA change applied to the restored settings after a restored library file.</param>
    /// <returns>Null when saved (or writes are paused, which reloads the controls); else the refusal shown on the status line.</returns>
    private string? SaveHdrProfile(DetectedGame game, HdrControl touched, Func<NvidiaGameSettings?, NvidiaGameSettings?>? nvidiaChange = null)
    {
        if (Host.LibraryWritesPaused())
        {
            LoadHdrProfile(game);
            return null;
        }
        var key = LinuxGameLibraryStore.GameKey(game);
        var shown = ShownProfile();
        // A size is saved once the toggle has been on (the dropdown shows only then); before that, the dropdown's default
        // is not a choice and a game without any HDR or resolution setting keeps no profile.
        if (!shown.ResolutionToggle && !(Host.LibraryState.HdrProfiles.TryGetValue(key, out var before) && before.Resolution is not null))
            shown.Resolution = null;
        var adopted = Host.AdoptRestoredLibraryFile(reloadHdrControls: false);
        var profile = shown;
        if (adopted)
        {
            // The controls showed the stand-in, not the restored profile: change only the control the user touched in
            // the restored profile, then show the result (Refs #149).
            var restored = Host.LibraryState.HdrProfiles.TryGetValue(key, out var saved) ? saved.Normalize() : new LinuxHdrGameProfile();
            profile = new LinuxHdrGameProfile
            {
                Mode = touched == HdrControl.Mode ? shown.Mode : restored.Mode,
                EnableLegacyWsi = touched == HdrControl.LegacyWsi ? shown.EnableLegacyWsi : restored.EnableLegacyWsi,
                ResolutionToggle = touched == HdrControl.Resolution ? shown.ResolutionToggle : restored.ResolutionToggle,
                Resolution = touched == HdrControl.Resolution ? shown.Resolution : restored.Resolution,
                // #211: only the NVIDIA member the user changed (the restored ones stay).
                Nvidia = touched == HdrControl.Nvidia ? nvidiaChange is null ? shown.Nvidia : nvidiaChange(restored.Nvidia) : restored.Nvidia
            }.Normalize();
        }
        if (profile.IsDefault()) Host.LibraryState.HdrProfiles.Remove(key);
        else Host.LibraryState.HdrProfiles[key] = profile;
        var refused = Host.PersistLibraryState("Ui.WhatHdrProfile");
        _hdrSaveRefusal ??= refused;
        if (adopted) LoadHdrProfile(game);
        else NotifyHdrProfile();
        return refused;
    }

    /// <summary>The HDR control a save comes from (<see cref="SaveHdrProfile"/>).</summary>
    private enum HdrControl { Mode, LegacyWsi, Resolution, Nvidia }

    private void NotifyHdrProfile()
    {
        OnPropertyChanged(nameof(CanEditHdrProfile));
        RaiseHdrPlanChanged();
        (Host as MainWindowViewModel)?.Dlss?.NotifyDlssDefaults(); // #211: Restore all follows the NVIDIA choices
    }

    public string GetSelectedHdrLaunchOptions() => HdrLaunchOptions;

    private void ResetGraphicsApiOverride()
    {
        _loadingGraphicsApiOverride = true;
        try { SelectedGraphicsApiOverride = FormatGraphicsApiOverride(null); }
        finally { _loadingGraphicsApiOverride = false; }
    }

    private void ReevaluateCurrentGameForApiOverride(DetectedGame game)
    {
        if (!Host.Session.Recompose(game)) Host.NotifySelected();
        StatusText = game.UserGraphicsApiOverride is null
            ? game.ManifestGraphicsApiOverride is GraphicsApi manifestApi && manifestApi != GraphicsApi.Unknown
                ? TF("Vm.ExplicitGraphicsAPIOverrideRemovedUpstream", game.Name, FormatApi(manifestApi))
                : TF("Vm.ExplicitGraphicsAPIOverrideRemovedLocal", game.Name)
            : TF("Vm.ExplicitGraphicsAPIOverrideSet", game.Name, FormatApi(game.UserGraphicsApiOverride.Value));
    }

    private static GraphicsApi? ParseGraphicsApiOverride(OptionItem<GraphicsApi?>? item) => item?.Value;

    private static string FormatGraphicsApiConfidence(GraphicsApiConfidence confidence) => confidence switch
    {
        GraphicsApiConfidence.High => T("Vm.HighConfidence"),
        GraphicsApiConfidence.Medium => T("Vm.MediumConfidence"),
        GraphicsApiConfidence.Low => T("Vm.LowConfidence"),
        _ => T("Vm.UnknownConfidence")
    };

    private OptionItem<GraphicsApi?> FormatGraphicsApiOverride(GraphicsApi? api) => GraphicsApiOverrideOptions.For(api);

    private static LumaModePreference ParseLumaModePreference(OptionItem<LumaModePreference>? item) => item?.Value ?? OptionLists.LumaMode.Fallback;

    private OptionItem<LumaModePreference> FormatLumaModePreference(LumaModePreference value) => LumaModeOptions.For(value);

    private static string FormatApi(GraphicsApi api) => api switch
    {
        GraphicsApi.DirectX12 => "DirectX 12",
        GraphicsApi.DirectX11 => "DirectX 11",
        GraphicsApi.DirectX10 => "DirectX 10",
        GraphicsApi.DirectX9 => "DirectX 9",
        GraphicsApi.DirectX8 => "DirectX 8",
        GraphicsApi.Vulkan => "Vulkan",
        GraphicsApi.OpenGL => "OpenGL",
        _ => T("Vm.Unknown")
    };
}

/// <summary>#215: games whose NVIDIA settings changed, and the line saying why they were not (all) saved, if any.</summary>
internal sealed record NvidiaSettingsWrite(int Changed, string? Refused);
