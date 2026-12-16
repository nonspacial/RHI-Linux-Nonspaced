using System.Globalization;
using System.Text.Json;
using RHI.Core.Services;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Persistence;

namespace RHI.Platform.Linux.Settings;

public sealed partial class LinuxAppSettings
{
    public string UiLanguage { get; set; } = DefaultUiLanguage();
    public string ReShadeChannel { get; set; } = "Stable";
    public bool ReShadeManageIni { get; set; } = true;
    public string ScreenshotPath { get; set; } = "";
    public string OverlayHotkey { get; set; } = "36,0,0,0";
    public string ScreenshotHotkey { get; set; } = "44,0,0,0";
    public bool PerGameScreenshotFolders { get; set; }
    public string AddonWatchFolder { get; set; } = "";
    public bool AddonWatcherEnabled { get; set; }
    public string ViewMode { get; set; } = "Detail";
    public bool TrayIconEnabled { get; set; }
    public bool CloseToTray { get; set; }
    public bool ShowMotdOnStartup { get; set; } = true;
    public bool CacheAllShaders { get; set; } = true;
    public bool VerboseLogging { get; set; }
    /// <summary>Opt-in silent updates for supported RHI-managed component families.</summary>
    public bool AutoUpdateComponents { get; set; }
    /// <summary>Periodic update-check cadence in hours. Normalized to the upstream-compatible 4h default when invalid.</summary>
    public int UpdateCheckIntervalHours { get; set; } = 4;

    // DLSS / Streamline defaults. Empty means upstream-compatible "Default / don't change".
    public string DefaultDlssVersion { get; set; } = "";
    public string DefaultDlssdVersion { get; set; } = "";
    public string DefaultDlssgVersion { get; set; } = "";
    public string DefaultDlssnrVersion { get; set; } = "";
    public string DefaultStreamlineVersion { get; set; } = "";

    // w3/dllnames (#97): which OptiScaler INI template a new OptiScaler install starts from (upstream 2.8.7 "GPU Type" and
    // "DLSS Inputs"; defaults NVIDIA / on, as upstream). Set by the Settings dialog's controls.
    public string OptiScalerGpuType { get; set; } = "NVIDIA";
    public bool OptiScalerDlssInputs { get; set; } = true;
    // #270 (upstream 2.9.0/2.9.2, Settings › Components › OptiScaler): the version a game without a choice of its own installs
    // (Stable, Nightly, DlssNr, F5), and "Remove old Nightly builds" (off by default; the newest and pinned builds stay).
    public string OptiScalerDefaultVersion { get; set; } = "Stable";
    public bool OptiScalerRemoveOldNightlyBuilds { get; set; }
    // w5/update-policy rows
    // #177 (upstream AutoUpdateDlss / AutoUpdateStreamline, both off by default): files on the previous newest version
    // follow the manifest's newest. The baselines live in dlss-follow.json, never here.
    public bool FollowNewestDlss { get; set; }
    public bool FollowNewestStreamline { get; set; }
    // #178 (upstream GlobalSkip*Updates): components Update All and the background pass leave alone in every game.
    public bool GlobalSkipReShadeUpdates { get; set; }
    public bool GlobalSkipRenoDxUpdates { get; set; }
    public bool GlobalSkipReLimiterUpdates { get; set; }
    public bool GlobalSkipDisplayCommanderUpdates { get; set; }
    public bool GlobalSkipOptiScalerUpdates { get; set; }
    public bool GlobalSkipReFrameworkUpdates { get; set; }
    // #325 (upstream 2.9.6.10 Components to check, two lists of four): DXVK (on Linux RHI's DXVK HDR build, DX9 HDR) and Luma.
    public bool GlobalSkipDxvkUpdates { get; set; }
    public bool GlobalSkipLumaUpdates { get; set; }
    // #325 (upstream 2.9.6.7 Defer while gaming, off by default): no background update check while a game RHI launched runs;
    // the checks it held back run once the game closes.
    public bool DeferUpdatesWhileGaming { get; set; }
    // w5/catalogue-info rows
    // w5/ini-presets rows
    // #181: ReShade's effect list as Tabs (true, upstream default) or a Tree ([OVERLAY] VariableListUseTabs).
    public bool ReShadeVariableListUseTabs { get; set; } = true;
    // #349 (upstream 2.9.5 / 2.9.6.3 / 2.9.6.10): Settings › ReShade, RenoDX & Luma › Keys, screenshots and brightness.
    /// <summary>Keep ReShade's Generic Depth and Effect Runtime Sync on (upstream "Built-in add-ons: Enabled").</summary>
    public bool ReShadeBuiltInAddonsEnabled { get; set; }
    /// <summary>ReShade menu position: Default (leave each game's layout), Left or Right.</summary>
    public string ReShadeMenuPosition { get; set; } = nameof(RHI.Platform.Linux.Deployment.ReShadeMenuPosition.Default);
    /// <summary>Hide ReShade 6.9's startup banner ([OVERLAY] TutorialProgress=5).</summary>
    public bool ReShadeStartupBannerHidden { get; set; }
    // #188: ReLimiter settings "Apply to all games" writes into every relimiter.ini and the template (upstream defaults).
    public string ReLimiterOsdHotkey { get; set; } = RHI.Platform.Linux.Deployment.ReLimiterIniEditor.DefaultOsdHotkey;
    public bool ReLimiterSharedPresets { get; set; }
    public bool ReLimiterDlssHooks { get; set; }
    public int ReLimiterTargetFps { get; set; }
    // #359 (upstream 2.9.6.10 UlPacingPreference): ReLimiter v4's pacing preference (latency | balanced | smooth).
    public string ReLimiterPacingPreference { get; set; } = RHI.Platform.Linux.Deployment.ReLimiterV4Rules.DefaultPacingPreference;
    // #359 (upstream ReLimiterPresetKeys): Previous / Next OSD preset, Move OSD, Blackout other monitors and OLED Care keys,
    // in ReLimiter's key-name form ("" = no key), by their presets.ini name.
    public Dictionary<string, string> ReLimiterPresetKeys { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    // #359 (upstream 2.9.6.3 LimiterTurnsOffDriverFps): a game with ReLimiter or Display Commander gets no global FPS
    // limit (Turn off, upstream's default); false = Leave alone.
    public bool LimiterTurnsOffDriverFps { get; set; } = true;
    // #182: peak brightness written into RenoDX presets (upstream "HDR & Peak Brightness"; 0 = not set; on; presets 1-3).
    public int PeakNits { get; set; }
    public bool PeakNitsEnabled { get; set; } = true;
    public List<int> PeakNitsPresets { get; set; } = [1, 2, 3];
    // #355 (upstream 2.9.6.4): Settings › Luma, for Luma's standalone builds: Install ReShade with Luma (default on) and the
    // Luma menu key (a Windows virtual-key code written to Luma.toml [Luma] OverlayKey; 0 = Luma's default, Insert).
    public bool LumaInstallsReShade { get; set; } = true;
    public int LumaMenuKey { get; set; }
    // w5/shell-launch rows
    /// <summary>
    /// #187: the OptiScaler overlay key for every template and install (<c>[Menu] ShortcutKey</c>, a virtual-key code such
    /// as <c>0x2D</c>, or <c>auto</c>/<c>-1</c>); empty keeps each template's own key (the default: nothing is rewritten).
    /// </summary>
    public string OptiScalerMenuKey { get; set; } = "";
    // w14/nr rows
    /// <summary>#274: GITC Uplift's NR on/off key (<c>[Uplift] EnableKey</c>, a Windows virtual-key code); 0 = none (each game keeps its own).</summary>
    public int UpliftEnableKey { get; set; }
    /// <summary>
    /// #361 (upstream 2.9.6.2 Settings › Components › GITC Uplift and HSF keys): HSF's in-game keys for every game (HSF.ini
    /// [HSF] key → Windows virtual-key code; 0 or absent = leave each game's own), written into a new HSF.ini at install
    /// and by "Write keys to all HSF games".
    /// </summary>
    public Dictionary<string, int> HsfKeys { get; set; } = [];
    // w5/reshade-core rows
    // w7/smalls rows
    // w7/reshade rows
    // w7/shader-sets rows
    // w7/nvapi-launch rows
    // w7/dxvk-hdr rows
    // w10 lane rows: settings fields (one per line; add its Normalize line below)
    // w10/dlss-presets rows
    /// <summary>#215 (upstream DefaultSrPreset/RrPreset/FgPreset): the preset Quick Apply and the DLSS batch copy into a game's NVIDIA settings; 0 = Default (copy nothing).</summary>
    public uint DefaultSrPreset { get; set; }
    public uint DefaultRrPreset { get; set; }
    public uint DefaultFgPreset { get; set; }
    // w10/archives rows
    // w10/journal-holds rows
    // w11 lane rows: settings fields (one per line; add its Normalize line below)
    // w11/download-idle rows
    // w11/nr-gpu rows
    // w11/nightly-switch rows
    // w11/nr-check rows
    // w12 lane rows: settings fields (one per line; add its Normalize line below)
    // w12/mfg rows
    // w12/shaders rows
    // w12/update-all rows
    // w12/github-cache rows
    // w12/luma rows
    // w12/epic rows
    // w12/nr-logs rows
    // w12/pins rows
    // w12/hdr-wsi rows
    // w14/ui-logic rows
    /// <summary>#301 (upstream 2.9.3 <c>ColorTheme</c>): the colour theme's id (a built-in theme or "Custom").</summary>
    public string ColourTheme { get; set; } = RHI.Core.Services.ThemePresets.DefaultId;
    /// <summary>#301 (upstream <c>CustomThemeColors</c>): Custom's colours, "Background=#RRGGBB;Panel=#RRGGBB;…"; null = none picked yet.</summary>
    public string? CustomThemeColours { get; set; }
    /// <summary>
    /// #310 (upstream 2.8.9 Settings FPS Limit): the FPS cap RHI gives every game it launches through DXVK_FRAME_RATE /
    /// VKD3D_FRAME_RATE, unless the game has its own (or ReLimiter / Display Commander). 0 = Off, else 20–1000.
    /// </summary>
    public uint GlobalFpsLimit { get; set; }
    /// <summary>
    /// #373 (upstream 2.9.6.8 Background Application Max Frame Rate): every game's frame rate while it isn't in front, for
    /// games RHI starts in gamescope (gamescope <c>-o</c>). 0 = Off, else 5–1000.
    /// </summary>
    public uint GlobalBackgroundFpsLimit { get; set; }
    /// <summary>#372 (upstream 2.9.6.4 DisplayLayoutDefault): the display layout on launch for games without their own ("Off" = don't change).</summary>
    public string DisplayLayoutDefault { get; set; } = RHI.Platform.Linux.Displays.DisplayLayouts.Off;
    /// <summary>#374: the newer NVIDIA Linux driver whose notice was dismissed (it is not shown again for that version).</summary>
    public string? NvidiaDriverNoticeDismissed { get; set; }
    // w14/ui-settings rows
    /// <summary>#296 (upstream SettingsLastSection): the Settings section left last time; Settings reopens there.</summary>
    public string SettingsLastSection { get; set; } = "";
    /// <summary>#296 (upstream 2.9.3 "Tabs"): Settings shows one section at a time with a tab strip.</summary>
    public bool SettingsTabbed { get; set; }
    /// <summary>#312 (upstream 2.9.3 ShowHdrLaunchButton): the HDR row on game pages; hidden, a game's own choice still applies at launch.</summary>
    public bool ShowHdrLaunchButton { get; set; } = true;
    /// <summary>#312 (upstream 2.9.3 ShowResLaunchButton): the resolution switch row on game pages; hidden, a game's own choice still applies.</summary>
    public bool ShowResLaunchButton { get; set; } = true;
    // w14/ui-settings (small) rows
    /// <summary>#309 (upstream 2.9.2 PatchNotesNavHidden / PatchNotesFontSize): What's New remembers whether its version list
    /// and search are hidden, and its text size (10–20, 12 by default).</summary>
    public bool WhatsNewNavHidden { get; set; }
    public double WhatsNewFontSize { get; set; } = WhatsNewDefaultFontSize;
    public const double WhatsNewMinFontSize = 10, WhatsNewMaxFontSize = 20, WhatsNewDefaultFontSize = 12;
    // w15/library rows
    /// <summary>#343 (upstream 2.9.6.5 GameSortOrder): the game list's order, "Name" (A-Z), "LastPlayed" or "Platform".</summary>
    public string GameSortOrder { get; set; } = "Name";
    // w14/layouts-a rows
    /// <summary>#303 (upstream 2.9.0 MainLayout): the game page layout, "Classic" (Classic+), "Tabs" or "Spotlight". New installs start in
    /// Tabs (#334): the welcome writes it, and a first run without the welcome sets it (NewInstallLayout).</summary>
    public string MainLayout { get; set; } = "Classic";

    /// <summary>#334 (upstream 2.9.6.6): the layout a new install starts in.</summary>
    public const string NewInstallLayout = "Tabs";
    /// <summary>#304 (upstream DetailSelectedTab): the Tabs layout's tab, remembered ("" = Overview).</summary>
    public string DetailSelectedTab { get; set; } = "";
    /// <summary>#306 (upstream 2.9.0 UiScale): the interface size in percent, 50–200 (100 = normal).</summary>
    public int UiScale { get; set; } = 100;
    /// <summary>#306 (upstream 2.9.3 TopBarScale / GameListScale): the top bar's and game list's own sizes, 50–200 %.</summary>
    public int TopBarScale { get; set; } = 100;
    public int GameListScale { get; set; } = 100;
    // w14/layouts-b rows
    /// <summary>#305 (upstream 2.9.2 SpotlightHeroHeight): the Spotlight banner's dragged height, 200–900; 0 = automatic.</summary>
    public double SpotlightHeroHeight { get; set; }
    /// <summary>#305 (upstream 2.9.2 SpotlightCoverScale): the Spotlight cover size, 0.6–2.0 (1 = 120 × 180).</summary>
    public double SpotlightCoverScale { get; set; } = 1.0;
    /// <summary>#305 (upstream 2.9.2 SpotlightShelfAtBottom): the search, filters and covers below the game page.</summary>
    public bool SpotlightShelfAtBottom { get; set; }
    /// <summary>#305 (upstream 2.9.2 SpotlightShelfPlain): the cover strip in the page colour (No background).</summary>
    public bool SpotlightShelfPlain { get; set; }
    /// <summary>#307 (upstream 2.9.2 SteamAchievements): Spotlight shows a Steam game's achievements (opt-in).</summary>
    public bool SteamAchievements { get; set; }
    /// <summary>#307 (upstream 2.9.3 AchievementsShowHidden): hidden achievements show their name and description.</summary>
    public bool AchievementsShowHidden { get; set; }
    /// <summary>#308 (upstream 2.9.0 ControllerSupport): a game controller drives Spotlight while RHI is focused (on by default).</summary>
    public bool ControllerSupport { get; set; } = true;
    /// <summary>
    /// #329 (upstream 2.9.6.6 ControlPipeEnabled): Settings › General › RHI.Cli (scripts and agents): RHI listens on its
    /// owner-only control socket for rhi-cli and its MCP server (on by default, as upstream). Off stops the socket at once.
    /// </summary>
    public bool ControlSocketEnabled { get; set; } = true;

    /// <summary>
    /// Runs on every load and save. The ReShade channel keeps only the values the channel list offers (Settings uses the
    /// same list as the ReShade profile, <c>OptionLists.ReShadeChannel</c>); a channel added there needs its row here, or
    /// the Settings default silently falls back to Stable. "NoAddons" is the w3/dllnames row (#91).
    /// </summary>
    public LinuxAppSettings Normalize()
    {
        UiLanguage = NormalizeUiLanguage(UiLanguage);
        ReShadeChannel = ReShadeChannel switch
        {
            "Nightly" => "Nightly",
            "Legacy" => "Legacy",
            "Custom" => "Custom",
            "NoAddons" => "NoAddons", // w3/dllnames (#91)
            _ => "Stable"
        };
        // #349: ReShade menu position is Default, Left or Right (anything else reads as Default, as the Settings row shows it).
        ReShadeMenuPosition = RHI.Platform.Linux.Deployment.ReShadeIniLook.ParsePosition(ReShadeMenuPosition).ToString();
        ScreenshotPath = ScreenshotPath?.Trim() ?? "";
        OverlayHotkey = NormalizeHotkey(OverlayHotkey, "36,0,0,0");
        ScreenshotHotkey = NormalizeHotkey(ScreenshotHotkey, "44,0,0,0");
        AddonWatchFolder = AddonWatchFolder?.Trim() ?? "";
        ViewMode = string.Equals(ViewMode, "Compact", StringComparison.OrdinalIgnoreCase) ? "Compact" : "Detail";
        if (!TrayIconEnabled) CloseToTray = false;
        DefaultDlssVersion = DefaultDlssVersion?.Trim() ?? "";
        DefaultDlssdVersion = DefaultDlssdVersion?.Trim() ?? "";
        DefaultDlssgVersion = DefaultDlssgVersion?.Trim() ?? "";
        DefaultDlssnrVersion = DefaultDlssnrVersion?.Trim() ?? "";
        DefaultStreamlineVersion = DefaultStreamlineVersion?.Trim() ?? "";
        if (UpdateCheckIntervalHours is < 1 or > 24) UpdateCheckIntervalHours = 4;
        // #270/#271: any version id (a custom build that is gone later falls back to Stable where the default is used);
        // the old fork enum names are rewritten as their manifest ids.
        OptiScalerDefaultVersion = RHI.Platform.Linux.Deployment.OptiScalerVariant.TryParse(OptiScalerDefaultVersion, out var defaultVersion)
            ? defaultVersion.Id
            : "Stable";
        OptiScalerGpuType = OptiScalerGpuType?.Trim().ToUpperInvariant() switch // w3/dllnames (#97)
        {
            "AMD" => "AMD",
            "INTEL" => "Intel",
            _ => "NVIDIA"
        };
        // w5/update-policy rows
        // w5/catalogue-info rows
        // w5/ini-presets rows
        ReLimiterOsdHotkey = RHI.Platform.Linux.Deployment.ReLimiterIniEditor.NormalizeHotkey(ReLimiterOsdHotkey); // #188
        ReLimiterTargetFps = RHI.Platform.Linux.Deployment.ReLimiterIniEditor.NormalizeTargetFps(ReLimiterTargetFps); // #188
        ReLimiterPacingPreference = RHI.Platform.Linux.Deployment.ReLimiterV4Rules.NormalizePacing(ReLimiterPacingPreference)
                                    ?? RHI.Platform.Linux.Deployment.ReLimiterV4Rules.DefaultPacingPreference; // #359
        ReLimiterPresetKeys = RHI.Platform.Linux.Deployment.ReLimiterPresetKeys.Normalize(ReLimiterPresetKeys); // #359
        if (PeakNits is < 1 or > RHI.Platform.Linux.Deployment.RenoDxPeakNits.MaxNits) PeakNits = 0; // #182
        if (LumaMenuKey is < 0 or > 254) LumaMenuKey = 0; // #355
        PeakNitsPresets = (PeakNitsPresets ?? [1, 2, 3]).Where(n => n is >= 1 and <= 3).Distinct().Order().ToList(); // #182
        // w5/shell-launch rows
        OptiScalerMenuKey = NormalizeOptiScalerMenuKey(OptiScalerMenuKey);
        if (UpliftEnableKey is < 0 or > 255) UpliftEnableKey = 0; // w14/nr (#274)
        HsfKeys = (HsfKeys ?? []).Where(pair => RHI.Platform.Linux.Deployment.HsfDeploymentService.Keybinds.Any(bind => bind.IniKey == pair.Key) && pair.Value is > 0 and <= 255)
            .ToDictionary(pair => pair.Key, pair => pair.Value); // #361
        SettingsLastSection = SettingsLastSection?.Trim() ?? ""; // w14/ui-settings (#296)
        // w5/reshade-core rows
        // w7/smalls rows
        // w7/reshade rows
        // w7/shader-sets rows
        // w7/nvapi-launch rows
        // w7/dxvk-hdr rows
        // w10 lane rows: Normalize
        // w10/dlss-presets rows
        DefaultSrPreset = RHI.Platform.Linux.Hdr.NvidiaGameSettings.NormalizePreset(DefaultSrPreset); // #215: a value the driver would not take → Default
        DefaultRrPreset = RHI.Platform.Linux.Hdr.NvidiaGameSettings.NormalizePreset(DefaultRrPreset);
        DefaultFgPreset = RHI.Platform.Linux.Hdr.NvidiaGameSettings.NormalizePreset(DefaultFgPreset);
        // w10/archives rows
        // w10/journal-holds rows
        // w11 lane rows: Normalize
        // w11/download-idle rows
        // w11/nr-gpu rows
        // w11/nightly-switch rows
        // w11/nr-check rows
        // w12 lane rows: Normalize
        // w12/mfg rows
        // w12/shaders rows
        // w12/update-all rows
        // w12/github-cache rows
        // w12/luma rows
        // w12/epic rows
        // w12/nr-logs rows
        // w12/pins rows
        // w12/hdr-wsi rows
        // w14/ui-logic rows
        ColourTheme = NormalizeColourTheme(ColourTheme); // #301
        CustomThemeColours = string.IsNullOrWhiteSpace(CustomThemeColours) ? null : CustomThemeColours.Trim();
        GlobalFpsLimit = RHI.Platform.Linux.Hdr.FrameRateLimit.Valid(GlobalFpsLimit) ?? 0; // #310
        GlobalBackgroundFpsLimit = RHI.Platform.Linux.Hdr.BackgroundFpsLimit.Valid(GlobalBackgroundFpsLimit) ?? 0; // #373
        DisplayLayoutDefault = RHI.Platform.Linux.Displays.DisplayLayouts.Normalize(DisplayLayoutDefault) ?? RHI.Platform.Linux.Displays.DisplayLayouts.Off; // #372
        NvidiaDriverNoticeDismissed = RHI.Platform.Linux.Hdr.NvidiaLinuxDriverUpdates.ParseLatest(NvidiaDriverNoticeDismissed); // #374
        // w14/ui-settings (small) rows
        WhatsNewFontSize = double.IsFinite(WhatsNewFontSize) ? Math.Clamp(Math.Round(WhatsNewFontSize), WhatsNewMinFontSize, WhatsNewMaxFontSize) : WhatsNewDefaultFontSize; // #309
        // w14/layouts-a rows
        MainLayout = MainLayout?.Trim() switch // #303: unknown values open Classic+
        {
            { } l when l.Equals("Tabs", StringComparison.OrdinalIgnoreCase) => "Tabs",
            { } l when l.Equals("Spotlight", StringComparison.OrdinalIgnoreCase) => "Spotlight",
            _ => "Classic"
        };
        DetailSelectedTab = DetailSelectedTab?.Trim() ?? ""; // #304
        UiScale = Math.Clamp(UiScale is 0 ? 100 : UiScale, 50, 200); // #306
        TopBarScale = Math.Clamp(TopBarScale is 0 ? 100 : TopBarScale, 50, 200);
        GameListScale = Math.Clamp(GameListScale is 0 ? 100 : GameListScale, 50, 200);
        // w14/layouts-b rows
        SpotlightHeroHeight = double.IsFinite(SpotlightHeroHeight) && SpotlightHeroHeight > 0 ? Math.Clamp(Math.Round(SpotlightHeroHeight), 200, 900) : 0; // #305
        SpotlightCoverScale = double.IsFinite(SpotlightCoverScale) && SpotlightCoverScale > 0 ? Math.Clamp(Math.Round(SpotlightCoverScale, 3), 0.6, 2.0) : 1.0;
        NormalizeSpotlight(); // w15/spotlight (#337–#340), LinuxAppSettings.Spotlight.cs
        NormalizeSettingsUiRest(); // w15/settings-ui-rest (#332, #336), LinuxAppSettings.SettingsUiRest.cs
        NormalizeOverlay(); // w15/overlay (#315), LinuxAppSettings.Overlay.cs
        return this;
    }


    /// <summary>#301: a known theme id in its own spelling ("Violet" opens as Kiro, upstream's rename), Custom, else Default.</summary>
    public static string NormalizeColourTheme(string? value)
        => string.Equals(value?.Trim(), RHI.Core.Services.ThemePresets.CustomId, StringComparison.OrdinalIgnoreCase)
            ? RHI.Core.Services.ThemePresets.CustomId
            : RHI.Core.Services.ThemePresets.Find(value?.Trim())?.Id ?? RHI.Core.Services.ThemePresets.DefaultId;

    /// <summary>An OptiScaler overlay key as stored: auto, -1 or a virtual-key code 0x01–0xFE (upper-case hex); anything else = none.</summary>
    public static string NormalizeOptiScalerMenuKey(string? value)
    {
        var key = value?.Trim() ?? "";
        if (key.Equals("auto", StringComparison.OrdinalIgnoreCase)) return "auto";
        if (key == "-1") return "-1";
        return key.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
               && int.TryParse(key[2..], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var code)
               && code is > 0 and < 0xFF
            ? $"0x{code:X2}"
            : "";
    }

    /// <summary>#328 (upstream 2.9.6.4): "" = follow the system language, until a language is picked in Settings.</summary>
    public static string DefaultUiLanguage() => "";

    /// <summary>#328: the saved setting for English (a language file's code otherwise: "de", "pt-BR").</summary>
    public const string EnglishUiLanguage = "en-US";

    /// <summary>#328: "en" or any "en-…": English, which has no language file.</summary>
    public static bool IsEnglishUiLanguage(string? code)
        => code is not null && (code.Equals("en", StringComparison.OrdinalIgnoreCase) || code.StartsWith("en-", StringComparison.OrdinalIgnoreCase));

    /// <summary>#328: the setting saved for a language file's code: <see cref="EnglishUiLanguage"/> for English.</summary>
    public static string UiLanguageSetting(string code) => IsEnglishUiLanguage(code) ? EnglishUiLanguage : code;

    /// <summary>
    /// #328 (upstream Localization.IsLanguageCode): a language code ("de", "zh-CN", "sr-Latn"): a 2-3 letter language, then
    /// optional "-" parts of 2-8 letters / digits. The one rule for saved settings, language file names and the download list.
    /// </summary>
    public static bool IsLanguageCode(string? name) => name is not null && LanguageCode().IsMatch(name);

    /// <summary>
    /// #328: the saved UI language as a language file's code ("de", "pt-BR", "zh-CN"; English is "en-US"), or "" to follow
    /// the system language. Which files exist is the desktop's business (a language may be downloaded or dropped in
    /// later), so any well-formed code is kept; "pt_BR" is "pt-BR", and anything else is "".
    /// </summary>
    public static string NormalizeUiLanguage(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return DefaultUiLanguage();
        var normalized = value.Trim().Replace('_', '-');
        if (IsEnglishUiLanguage(normalized)) return EnglishUiLanguage;
        return IsLanguageCode(normalized) ? normalized : DefaultUiLanguage();
    }

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})*$")]
    private static partial System.Text.RegularExpressions.Regex LanguageCode();

    internal static string NormalizeHotkey(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        var parts = value.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 4 || parts.Any(part => !int.TryParse(part, out _))) return fallback;
        return string.Join(",", parts);
    }
}

public sealed class LinuxSettingsStore
{
    private readonly JsonFileStore<LinuxAppSettings> _file;

    public string SettingsPath { get; }
    public string CacheRoot { get; }
    public string DataRoot { get; }
    public string ConfigRoot => Path.GetDirectoryName(SettingsPath) ?? LinuxPaths.RhiConfig;

    public LinuxSettingsStore(string? settingsPath = null, string? cacheRoot = null, string? dataRoot = null)
    {
        SettingsPath = settingsPath ?? Path.Combine(LinuxPaths.RhiConfig, "settings.json");
        CacheRoot = cacheRoot ?? LinuxPaths.RhiCache;
        DataRoot = dataRoot ?? LinuxPaths.RhiData;
        _file = new JsonFileStore<LinuxAppSettings>(SettingsPath,
            parse: text => JsonSerializer.Deserialize<LinuxAppSettings>(text)?.Normalize());
    }

    /// <summary>Never throws: missing or unreadable settings yield defaults (an unreadable file is copied aside).</summary>
    public LinuxAppSettings Load() => _file.Load().Value ?? new LinuxAppSettings();

    /// <summary>Throws <see cref="JsonStoreUnavailableException"/> while an unreadable settings file is on disk.</summary>
    public void Save(LinuxAppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Normalize();
        _file.Save(settings);
    }

    /// <summary>
    /// Round 2 (S1 / C6): a new install's settings, written only where no settings file is, in one step. True when these were
    /// written; false when settings were already there (another RHI's, an existing user's): they are kept as they are.
    /// </summary>
    public bool TryInitialize(LinuxAppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Normalize();
        return _file.TryCreate(settings);
    }

    /// <summary>
    /// Explicit user reset. An unreadable file is copied aside before it is deleted; one that cannot
    /// even be copied is renamed aside instead, and when that fails too the reset is refused
    /// (<see cref="JsonStoreUnavailableException"/>) and the file stays untouched.
    /// </summary>
    public LinuxAppSettings Reset()
    {
        _file.ResetKeepingUnreadable();
        return new LinuxAppSettings();
    }

    public int PurgeCache()
    {
        if (!Directory.Exists(CacheRoot)) return 0;
        // Recursive delete unlinks symlinks without following them; the count must not follow them either.
        var count = SafeFileEnumeration.Files(CacheRoot, ignoreInaccessible: true).Count();
        Directory.Delete(CacheRoot, recursive: true);
        return count;
    }
}
