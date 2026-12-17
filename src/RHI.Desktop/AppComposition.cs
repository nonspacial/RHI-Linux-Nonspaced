using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Detection;
using RHI.Platform.Linux.Launch;
using RHI.Platform.Linux.Network;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Persistence;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop;

/// <summary>
/// The app's service graph: every store, detector and deployment service, and the view model over them. Built by
/// <see cref="App"/> once start-up recovery has run (it owns the ledger, the Wine override service and the journal it
/// hands in). Kept apart from Avalonia start-up so tests walk the real composition, not a copy of it
/// (<c>RepairStoreWiringTests</c>: every per-game store the app constructs must be in Repair after move's set).
/// </summary>
internal sealed class AppComposition
{
    public required GameLibraryScanner Scanner { get; init; }
    public required LinuxGameLauncher Launcher { get; init; }
    public required LinuxGameRuntimeProbe RuntimeProbe { get; init; }
    public required DlssManagerService Dlss { get; init; }
    public required LinuxManagedComponentService ManagedComponents { get; init; }
    public required GraphicsApiOverrideStore ApiOverrideStore { get; init; }
    public required OptiScalerVariantPreferenceStore OptiScalerVariantStore { get; init; }
    public required LinuxSettingsStore SettingsStore { get; init; }
    public required LinuxUpdateAllService UpdateAll { get; init; }
    public required LinuxDlssDefaultsService DlssDefaults { get; init; }
    public required LinuxGameLibraryStore LibraryStore { get; init; }
    public required LinuxDeploymentRecordStore Records { get; init; }
    public required ComponentUpdateLogStore UpdateLog { get; init; }
    public required RenoDxCatalogService RenoDxCatalog { get; init; }
    public required LumaCatalogService LumaCatalog { get; init; }
    public required UpstreamRhiManifestService UpstreamManifest { get; init; }
    // w3/sync rows
    /// <summary>RHI Unity database for the Available mods list (#126); the RenoDX installer keeps its own instance (same disk cache, ETag revalidated).</summary>
    public RenoDxUnityDatabaseService? RenoDxUnityDatabase { get; init; }
    // w3/journal rows
    // w3/scan rows
    /// <summary>The "Xbox / Game Pass folders" setting the Xbox detector reads (Settings hosts it through <see cref="ViewModels.XboxFoldersPresenter"/>).</summary>
    public RHI.Platform.Linux.Detection.Xbox.XboxFolderStore XboxFolders { get; init; } = new();
    // w3/parity rows
    public ParityFeatures? Parity { get; init; }
    // w3/vmsplit rows
    // w3/dllnames rows
    public required DllNamePreferenceStore DllNames { get; init; }
    // w5/update-policy rows
    /// <summary>#177 Follow newest DLSS / Streamline; handed to the view model by <see cref="CreateViewModel"/>.</summary>
    public UpdatePolicyFeatures? UpdatePolicy { get; init; }
    // w5/catalogue-info rows
    /// <summary>#184/#197: RHI's UE-Extended database (ⓘ notes, Available mods rows); one instance, one 1 h cache.</summary>
    public RenoDxUnrealDatabaseService? RenoDxUnrealDatabase { get; init; }
    /// <summary>#197/#256/#257: the Available mods list (RenoDX database incl. Nexus/Discord-only mods, UE-Extended, Unity, Source, Luma, Ultra+).</summary>
    public AvailableHdrModsCatalog? HdrModsCatalog { get; init; }
    /// <summary>#185: the lists the "New mods" notice compares with the seen sets.</summary>
    public NewModsSources? NewModsSources { get; init; }
    // w5/ini-presets rows
    // w5/shell-launch rows
    /// <summary>
    /// #191: switches the display around a direct launch (kscreen-doctor / wlr-randr). Only the app passes one to
    /// <see cref="Create"/>; without it (tests, the harness) the view model never switches, queries or recovers the display.
    /// </summary>
    public RHI.Platform.Linux.Hdr.DisplayModeSwitcher? DisplayModes { get; init; }
    // w5/reshade-core rows
    // w7/smalls rows
    // w7/reshade rows
    // w7/shader-sets rows
    // w7/nvapi-launch rows
    // w7/dxvk-hdr rows
    // w8/reshade-ini rows
    // w8/renodx rows
    // w8/commit-point rows
    // w10/dlss-presets rows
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
    /// <summary>The app's HttpClient total timeout (payloads; GitHub API requests have their own 30 s, #244).</summary>
    internal static readonly TimeSpan HttpTimeout = TimeSpan.FromMinutes(5);

    /// <summary>
    /// #244: the app's one <see cref="HttpClient"/>: the GitHub API cache (answers saved in <paramref name="store"/>, default
    /// <c>~/.cache/rhi-linux/github-api-cache.json</c>; overlapping lookups shared; 30 s per API request) in front of
    /// <paramref name="inner"/> (the app: the token handler, so a token is added after the cache and never reaches it).
    /// </summary>
    internal static (HttpClient Http, GitHubConditionalCacheHandler GitHubCache) CreateHttpClient(HttpMessageHandler inner, GitHubApiCacheStore? store = null)
    {
        // #324: api.github.com answers come compressed (unpacked below the cache, so it keeps plain JSON).
        var cache = new GitHubConditionalCacheHandler(new GitHubApiCompressionHandler(inner), store: store ?? new GitHubApiCacheStore());
        return (new HttpClient(cache) { Timeout = HttpTimeout }, cache);
    }
    // w12/luma rows
    // w12/epic rows
    // w12/nr-logs rows
    // w12/pins rows
    // w12/hdr-wsi rows
    /// <summary>#251: whether a game can use HDR (curated list, PCGamingWiki, the Microsoft Store record); the HDR section follows it.</summary>
    public RHI.Platform.Linux.Hdr.HdrSupportService? HdrSupport { get; init; }
    // w14/optiscaler rows
    /// <summary>#269: the recommended OptiScaler presets (upstream's optiscaler_presets.json).</summary>
    public OptiScalerRecommendedPresets? OptiScalerRecommendedPresets { get; init; }
    /// <summary>#293: PCGamingWiki's data, whose page titles name the games found in custom game folders.</summary>
    public PcgwCentralDataService? PcgwData { get; init; }
    // w14/optiscaler-2 rows
    /// <summary>#271: the app's download client, for custom OptiScaler builds added from a link.</summary>
    public HttpClient? Http { get; init; }
    // w15/library rows
    /// <summary>#342: safe mode launches (RHI's mods set aside for one launch, journaled).</summary>
    public SafeModeService? SafeMode { get; init; }

    public MainWindowViewModel CreateViewModel()
    {
        var vm = new MainWindowViewModel(Scanner, Launcher, RuntimeProbe, Dlss, ManagedComponents, ApiOverrideStore, OptiScalerVariantStore, SettingsStore,
            UpdateAll, DlssDefaults, LibraryStore, Records, operations: new OperationCoordinator());
        vm.Settings.UseXboxFolders(XboxFolders); // w3/scan Settings row (#90): the one store the detectors read
        vm.Resolution.Switcher = DisplayModes; // #191: also puts back a display switch an earlier run left behind
        vm.UpdatePolicy = UpdatePolicy; // w5/update-policy hook (#177)
        vm.Runtime.HdrSupport = HdrSupport; // w12/hdr-wsi hook (#251)
        if (OptiScalerRecommendedPresets is { } presets) // w14/optiscaler hook (#269): read the newest list in the background
        {
            vm.OptiScalerPresets.RecommendedSource = presets;
            RHI.Desktop.Diagnostics.UiExceptionGuard.Forget(Task.Run(() => presets.RefreshAsync()), "optiscaler-presets");
        }
        if (PcgwData is { } pcgw) vm.CustomFolderTitleLookup = name => pcgw.Current?.TryLookup(name, null)?.PageTitle; // #293
        vm.SafeMode = SafeMode; // w15/library hook (#342)
        vm.OptiScalerCustomBuilds.Http = Http; // w14/optiscaler-2 hook (#271): custom builds added from a link
        vm.UseSpotlightServices(Http, PcgwData); // w14/layouts-b hook (#305): Spotlight's artwork and SteamGridDB
        // w15/spotlight hook (#338): Time to beat over the app's client; Steam's public pages over a client without cookies.
        vm.UseSpotlightCards(Http, new HttpClient(new SocketsHttpHandler { UseCookies = false }) { Timeout = TimeSpan.FromSeconds(30) }, UpdateLog);
        // w14/optiscaler-2 hook (#271): the manifest's OptiScaler forks replace the built-in four once it is read.
        RHI.Desktop.Diagnostics.UiExceptionGuard.Forget(Task.Run(() => UpstreamManifest.RefreshOsForksAsync()), "optiscaler-forks");
        return vm;
    }

    /// <summary>The Wine override service every registry edit goes through, and the deployment journal over it.</summary>
    internal sealed record WineRecovery(WineDllOverrideService Overrides, DeploymentJournal Journal);

    /// <summary>
    /// The app's Wine override service and deployment journal (built before start-up recovery, which uses both). A
    /// registry edit started on the UI thread never waits long for another RHI's lock (w2 wine review, nit 9), and the
    /// journal sees the ledger, so a deferred override undo can tell a later install that depends on it (major 1).
    /// </summary>
    /// <param name="isUiThread">Whether the calling thread is the UI thread (default: Avalonia's dispatcher).</param>
    /// <param name="journalDirectory">Test seam (default: the app's journal folder).</param>
    /// <param name="isPrefixInUse">Test seam (default: a wineserver runs for the prefix).</param>
    /// <param name="lockTimeout">Test seam (default: the editor's lock wait).</param>
    public static WineRecovery CreateWineRecovery(
        LinuxDeploymentRecordStore records, Func<bool>? isUiThread = null, string? journalDirectory = null,
        Func<string, bool>? isPrefixInUse = null, TimeSpan? lockTimeout = null)
    {
        isUiThread ??= () => Avalonia.Threading.Dispatcher.UIThread.CheckAccess();
        var overrides = new WineDllOverrideService(new WineRegistryEditor(isPrefixInUse, lockTimeout, mayBlock: () => !isUiThread()));
        return new WineRecovery(overrides, LinuxDeploymentRecovery.CreateJournal(overrides, journalDirectory, isPrefixInUse, records));
    }

    /// <summary>
    /// w15/library (#342, review round 1 M5): safe mode, with the sessions start-up recovery kept (a game still running when
    /// RHI started again keeps its mods aside until it closes) brought back. Start-up recovery has run before this.
    /// </summary>
    internal static SafeModeService CreateSafeMode(DeploymentJournal journal, LinuxDeploymentRecordStore records)
    {
        var service = new SafeModeService(journal, records);
        service.ResumeKept();
        return service;
    }

    /// <summary>
    /// #245: the Nexus update check over the connected account's key; w12 follow-up (re-review luma N3): a key Nexus refused
    /// is remembered until the account is connected again (a key saved).
    /// </summary>
    internal static NexusModUpdateCheck NexusUpdatesFor(NexusApiClient api, NexusAccountPresenter account)
    {
        var check = new NexusModUpdateCheck(api, account.UsableKey);
        account.KeyChanged += (_, _) => check.ForgetRefusedKey();
        return check;
    }

    /// <param name="displayModes">#191: the display switcher the app runs with; null (tests) = the display is never touched.</param>
    public static AppComposition Create(HttpClient http, LinuxDeploymentRecordStore records, WineDllOverrideService wineOverrides, DeploymentJournal journal,
        RHI.Platform.Linux.Hdr.DisplayModeSwitcher? displayModes = null)
    {
        var libraryStore = new LinuxGameLibraryStore();
        // w3/scan hook: one "Xbox / Game Pass folders" store for Settings, the Xbox detector and the Wine detector (Refs #90).
        var xboxFolders = new RHI.Platform.Linux.Detection.Xbox.XboxFolderStore();
        var detectors = new IGameDetector[]
        {
            new SteamGameDetector(),
            new HeroicGameDetector(),
            new LutrisGameDetector(),
            new FaugusGameDetector(), // GitHub #8 (pedroribeiro1718)
            new WinePrefixDetector(xboxFolders), // w3/scan hook: installer-app instances' prefixes are the installer app's
            new ItchGameDetector(), // the native itch app's games (Refs #90)
            new ManualGameDetector(libraryStore),
            // w3/scan rows (new store detectors)
            new RHI.Platform.Linux.Detection.Xbox.XboxGameDetector(xboxFolders),
        };
        var upstreamManifest = new UpstreamRhiManifestService(http);
        var pcgwData = new PcgwCentralDataService(http);
        var renodxSourceDatabase = new RenoDxSourceDatabaseService(http); // #286: Source games install where their engine is
        var libraryPolicy = new UpstreamGameLibraryPolicyService(upstreamManifest, pcgwData, renodxSourceDatabase);
        var scanner = new GameLibraryScanner(detectors, [libraryPolicy]);
        var launcher = new LinuxGameLauncher();
        var deployment = new TransactionalFileDeploymentService(journal);
        var pcgwGraphics = new PcGamingWikiGraphicsApiService(http);
        var runtimeProbe = new LinuxGameRuntimeProbe(upstreamManifest, pcgwGraphics, pcgwData);
        var reshadeExtractor = new ReShadeArchiveExtractor();
        // w3/parity hook (#93): the one shader-pack service, shared with the shader-profile export (same cache dir as before).
        var shaderPacks = new ReShadeShaderPackService(http, Path.Combine(LinuxPaths.RhiCache, "reshade", "shader-packs"), upstreamManifest);
        var reshade = new ReShadeDeploymentService(http, deployment, records, wineOverrides, reshadeExtractor, shaderPacks: shaderPacks, upstreamManifest: upstreamManifest, journal: journal);
        var addonManager = new ReShadeAddonManagerService(http, upstreamManifest, records: records, journal: journal) // #168: state in the ledger
        {
            Restored = RHI.Platform.Linux.Backup.RestoredCustomDlls.ForFolders(RHI.Platform.Linux.Backup.RhiFolders.Current), // council r2 (blocker 1)
        };
        var renodxCatalog = new RenoDxCatalogService(http, upstreamManifest);
        var dlss = new DlssManagerService(http, deployment, LinuxPaths.RhiCache);
        var renodx = new RenoDxDeploymentService(http, records, renodxCatalog, upstreamManifest: upstreamManifest,
            unityDatabase: new RenoDxUnityDatabaseService(http),
            controlUe: new ControlUePostInstallService(deployment, dlss), journal: journal) // w8/renodx (#205): journaled
        {
            // #357: Batman: Arkham City's helper gets the newest DLSS (DLAA), as upstream's EnsureNewestDlssCachedAsync.
            NewestDlss = ct => dlss.EnsureCachedVersionAsync(DlssComponentKind.SuperResolution, null, ct),
            // #286: Garry's Mod's other build gets its own ReShade beside its engine.
            SourceReShadeDll = reshade.StagedLatestDllAsync,
        };
        var renodxUpgrade = new RenoDxUpgradeDeploymentService(http, records, upstreamManifest, journal: journal);
        var relimiter = new GitHubReShadeAddonDeploymentService(http, records, journal: journal, definition: new GitHubReShadeAddonDefinition(
            ManagedComponentKind.ReLimiter,
            "ReLimiter",
            "https://api.github.com/repos/RankFTW/ReLimiter/releases/latest",
            "relimiter.addon64",
            "relimiter.addon32",
            100 * 1024,
            ManagedComponentKind.DisplayCommander));
        var displayCommander = new GitHubReShadeAddonDeploymentService(http, records, journal: journal, definition: new GitHubReShadeAddonDefinition(
            ManagedComponentKind.DisplayCommander,
            "Display Commander",
            "https://api.github.com/repos/pmnoxx/display-commander/releases/tags/latest",
            "zzz_display_commander.addon64",
            "zzz_display_commander.addon32",
            500 * 1024,
            ManagedComponentKind.ReLimiter,
            @"Version in binaries\*\*:\s*([0-9.]+)"));
        var mfgAdaUnlock = new UpstreamRhiAddonDeploymentService(http, records, upstreamManifest, journal: journal, options: new UpstreamRhiAddonDeploymentOptions(
            ManagedComponentKind.MfgAdaUnlock,
            "mfgunlock",
            "MFG Unlock",
            "https://api.github.com/repos/mavismmg/MFGAdaUnlock-RenoDx/releases?per_page=1",
            128 * 1024,
            ExactAssetName64: "renodx-mfgunlock.addon64",
            DeployFileName64: "renodx-mfgunlock.addon64",
            X64Only: true,
            KeepDisplayName: true)); // #279: shown as MFG Unlock
        var dlssg2030Preferences = new Dlssg2030PreferenceStore();
        var dlssg2030 = new Dlssg2030UnlockDeploymentService(http, records, wineOverrides, dlssg2030Preferences, journal: journal);
        var dlssEnablerPreferences = new StandaloneDlssEnablerPreferenceStore();
        var dlssEnablerStandalone = new StandaloneDlssEnablerDeploymentService(http, records, wineOverrides, dlssEnablerPreferences, journal: journal);
        var rtx40MfgPreferences = new Rtx40MfgPreferenceStore();
        var intelXess = new IntelXessFiles(http); // w14/extras-fg: Intel's XeSS files for Universal MFG Unlocker, MFG Unlock and RTX Encore
        var rtx40Mfg = new Rtx40MfgStandaloneDeploymentService(http, records, wineOverrides, rtx40MfgPreferences, journal: journal) { Xess = intelXess }; // #278
        var dlss5Bridge = new UpstreamRhiAddonDeploymentService(http, records, upstreamManifest, journal: journal, options: new UpstreamRhiAddonDeploymentOptions(
            ManagedComponentKind.Dlss5Dx11Bridge,
            "dlss5-dx11-bridge",
            "DLSS5 DX11 Bridge",
            "https://api.github.com/repos/NIGos/dlss5-bridge/releases?per_page=1",
            128 * 1024,
            ExactAssetName64: "dlss5-bridge.addon64",
            DeployFileName64: "dlss5-bridge.addon64",
            X64Only: true));
        var dlss5FeederAddonOnly = new UpstreamRhiAddonDeploymentService(http, records, upstreamManifest, journal: journal, options: new UpstreamRhiAddonDeploymentOptions(
            ManagedComponentKind.Dlss5Feeder,
            "dlss5-feed",
            "DLSS5 Feeder",
            "https://api.github.com/repos/jlrouzies-fr/DLSS5-Feeder/releases?per_page=1",
            64 * 1024,
            AssetNamePattern64: @"^DLSS5-Feeder-.*\.zip$",
            AssetNamePattern32: @"^DLSS5-Feeder-.*\.zip$",
            DeployFileName64: "dlss5-feed.addon64",
            DeployFileName32: "dlss5-feed.addon32"));
        var d3dCompilerTools = new D3DCompilerToolInstaller(wineOverrides);
        var dgVoodoo = new DgVoodooDeploymentService(http);
        var dx9ReShade = new Dx9TranslationReShadeCoordinator(records, wineOverrides, journal);
        var dlss5Feeder = new Dlss5FeederFullDeploymentService(http, records, dlss, dlss5FeederAddonOnly, overrides: wineOverrides, reShade: reshade, dgVoodoo: dgVoodoo, dx9ReShade: dx9ReShade, journal: journal);
        var optiExtractor = new OptiScalerArchiveExtractor();
        var optiPackages = new OptiScalerPackageProvider(http, optiExtractor)
        {
            Restored = RHI.Platform.Linux.Backup.RestoredCustomDlls.ForFolders(RHI.Platform.Linux.Backup.RhiFolders.Current), // council r2 (Opus 3, Astra 3)
        };
        var optiscaler = new OptiScalerDeploymentService(deployment, records, wineOverrides, optiPackages, dlss, dlssEnablerStandalone, journal,
            optiPatcher: new OptiPatcherProvider(http, Path.Combine(LinuxPaths.RhiCache, "optipatcher"))); // w3/dllnames hook (#98)
        optiscaler.AnrFg = new AnrFgProvider(http, optiExtractor); // w14/optiscaler-2 hook (#272)
        var ultimateAsiLoader = new UltimateAsiLoaderDeploymentService(http, records, wineOverrides, journal: journal);
        var shortFuse = new ShortFuseDeploymentService(http, deployment, records, wineOverrides, ultimateAsiLoader, dlss, journal: journal);
        var dofFix = new DofFixDeploymentService(http, records, upstreamManifest, journal: journal);
        var reFramework = new REFrameworkDeploymentService(http, records, wineOverrides, journal: journal);
        var lumaCatalog = new LumaCatalogService(http, upstreamManifest);
        var apiOverrideStore = new GraphicsApiOverrideStore();
        var optiScalerVariantStore = new OptiScalerVariantPreferenceStore();
        var neuralAddonVersionStore = new NeuralAddonVersionPreferenceStore();
        var settingsStore = new LinuxSettingsStore();
        optiscaler.IniTemplates = new OptiScalerIniTemplates(Path.Combine(settingsStore.ConfigRoot, "inis"), // w3/dllnames hook (#97)
            () => OptiScalerIniTemplates.ChoiceFrom(settingsStore.Load()));
        var lumaModeStore = new LumaModePreferenceStore();
        var lumaPolicy = new LumaPolicyService(upstreamManifest, lumaModeStore);
        var lumaFramework = new LumaFrameworkDeploymentService(http, records, catalog: lumaCatalog, policy: lumaPolicy, manifest: upstreamManifest, dgVoodoo: dgVoodoo, dx9ReShade: dx9ReShade, journal: journal) // #169
        {
            // #355: standalone Luma's own dxgi override, Settings › Luma, and peak brightness (shared with RenoDX).
            Overrides = wineOverrides,
            InstallReShadeWithLuma = () => settingsStore.Load().LumaInstallsReShade,
            MenuKey = () => settingsStore.Load().LumaMenuKey,
            PeakNits = () => PeakNitsSettings.From(settingsStore.Load()) is { Enabled: true, Nits: > 0 } peak ? peak.Nits : 0,
        };
        var updateLog = new ComponentUpdateLogStore();
        var nrCostScaler = new NrCostScalerService(http, records, journal); // w3/parity hook (#96)
        // w5 lane rows: services LinuxManagedComponentService takes (named args below)
        // w5/update-policy rows
        var updateInclusion = new UpdateInclusionStore(globalSkips: () => UpdateInclusionStore.GlobalSkipsFrom(settingsStore.Load()), // #178
            followChoice: () => DlssFollowChoice.From(settingsStore.Load()));
        var dlssFollowStore = new DlssAutoFollowStore(); // #177: per-game holds move with the game
        // w5/catalogue-info rows
        // w5/ini-presets rows
        // #181: the user's INI templates (beside the OptiScaler ones) feed ReShade.ini, relimiter.ini and DisplayCommander.ini at install.
        var userIniTemplates = new UserIniTemplates(Path.Combine(settingsStore.ConfigRoot, "inis"));
        reshade.NoAddonDefaults = new NoAddonReShadeDefaults(); // #350: manifest noAddonReShadeGames, once per game
        reshade.IniDefaults = (game, vulkan) => ReShadeGlobalSettingsApplier.InstallDefaults(settingsStore.Load(), game, userIniTemplates, vulkan);
        relimiter.IniTemplates = userIniTemplates;
        // #359: a new ReLimiter install (and a v3 ↔ v4 change) gets the template without the other version's keys, plus
        // Settings' ReLimiter values (upstream UlIniTextFor); the old file is kept beside it as relimiter.ini.v<N>-backup.
        relimiter.AuxiliaryContent = (template, version) => ReLimiterIniSeed.Bytes(template, version, settingsStore.Load());
        relimiter.ResetAuxiliaryOnMajorChange = true;
        displayCommander.IniTemplates = userIniTemplates;
        renodx.PeakNits = () => PeakNitsSettings.From(settingsStore.Load()); // #182: peak brightness into RenoDX presets at install
        // w5/shell-launch rows
        // w5/reshade-core rows
        // w7 lane rows: services LinuxManagedComponentService takes (named args below)
        // w7/smalls rows
        // w7/reshade rows
        // w7/shader-sets rows
        var shaderSets = new GlobalShaderAddonStore(records); // #179: global shader/add-on sets, per-game Global / Select / Off
        shaderPacks.Sets = shaderSets; // ReShade's install and update read the game's effective packs from it
        try { shaderSets.AdoptFromLedger(addonManager); } // #179 migration: saved per-game selections become Select, unchanged (the Addon Manager's older copy reconciled first)
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("shader-sets", "Could not save the shader and add-on choices taken from the deployment records", ex); }
        // w7/nvapi-launch rows
        // w7/dxvk-hdr rows
        // #200 DX9 HDR: DXVK HDR beside DirectX 9 games (the view model points its row note at the in-memory library).
        var dxvkHdr = new DxvkHdrDeploymentService(http, records, wineOverrides, reshade, journal);
        // w8 lane rows: services LinuxManagedComponentService takes (named args below)
        // w8/reshade-ini rows
        // w8/renodx rows
        // w8/commit-point rows
        // w10 lane rows: services LinuxManagedComponentService takes (named args below)
        // w10/dlss-presets rows
        // w10/archives rows
        // w10/journal-holds rows
        // w11 lane rows: services LinuxManagedComponentService takes (named args below)
        // w11/download-idle rows
        // w11/nr-gpu rows
        // w11/nightly-switch rows
        // w11/nr-check rows
        // w12 lane rows: services LinuxManagedComponentService takes (named args below)
        // w12/mfg rows
        // w12/shaders rows
        // w12/update-all rows
        // w12/github-cache rows
        // w12/luma rows
        // w12/epic rows
        // w12/nr-logs rows
        // w12/pins rows
        // w12/hdr-wsi rows
        var managedComponents = new LinuxManagedComponentService(
            records, reshade, addonManager, renodx, renodxUpgrade, optiscaler, relimiter, displayCommander,
            mfgAdaUnlock, dlssg2030, dlssEnablerStandalone, rtx40Mfg, dlss5Feeder, dlss5Bridge, d3dCompilerTools, ultimateAsiLoader, shortFuse, dofFix, reFramework, lumaFramework, lumaPolicy, neuralAddonVersionStore,
            updateLog, nrCostScaler: nrCostScaler, // w3/parity hook (#96): named argument
            rtxEncore: new RtxEncoreDeploymentService(http, records, wineOverrides, reshade.DllNames, dlss, journal: journal) { Xess = intelXess } // w4/encore (#158); #280: Intel XeSS files
            // w5 lane rows: named arguments, each line starting with a comma
            // w5/update-policy rows
            , updateInclusion: updateInclusion
            , dlssFollow: dlssFollowStore
            // w5/catalogue-info rows
            // w5/ini-presets rows
            // w5/shell-launch rows
            // w5/reshade-core rows
            // w7 lane rows: named arguments, each line starting with a comma
            // w7/smalls rows
            // w7/reshade rows
            // w7/shader-sets rows
            // w7/nvapi-launch rows
            // w7/dxvk-hdr rows
            , dxvkHdr: dxvkHdr // #200 DX9 HDR
            // w8 lane rows: named arguments, each line starting with a comma
            // w8/reshade-ini rows
            // w8/renodx rows
            // w8/commit-point rows
            // w10 lane rows: named arguments, each line starting with a comma
            // w10/dlss-presets rows
            // w10/archives rows
            // w10/journal-holds rows
            // w11 lane rows: named arguments, each line starting with a comma
            // w11/download-idle rows
            // w11/nr-gpu rows
            // w11/nightly-switch rows
            // w11/nr-check rows
            // w12 lane rows: named arguments, each line starting with a comma
            // w12/mfg rows
            // w12/shaders rows
            // w12/update-all rows
            // w12/github-cache rows
            // w12/luma rows
            // w12/epic rows
            // w12/nr-logs rows
            // w12/pins rows
            // w12/hdr-wsi rows
            );
        // w14/optiscaler rows
        // #270 Remove old Nightly builds (off by default): after a Nightly download, keep the newest and the builds games use.
        optiPackages.NightlyCleanupKeep = () => settingsStore.Load().OptiScalerRemoveOldNightlyBuilds ? managedComponents.OptiScalerNightlyBuildsInUse() : null;

        // w14 lane rows: services set on LinuxManagedComponentService after construction (one statement each)
        // w14/nr rows
        // #274: GITC Uplift (a Neural Rendering method) with iMMERSE Launchpad, a service the HSF lane (#277) shares; the NR
        // on/off key comes from Settings at install time.
        managedComponents.GitcUplift = new GitcUpliftDeploymentService(http, records, dlss, new ImmerseLaunchpadService(http), journal: journal);
        managedComponents.GitcUpliftEnableKey = () => settingsStore.Load().UpliftEnableKey;
        managedComponents.MfgUnlockFiles = new MfgUnlockFiles(intelXess, records, journal); // w14/extras-fg (#279)
        // w14/display-modes rows
        managedComponents.DisplayModeFiles = new RHI.Platform.Linux.DisplayModes.DisplayModeGameFiles(records, journal, managedComponents.IniWriteRefusal); // #311
        // w14/nr-2 rows
        // #317/#276: the DLSS5 Tool Neural Rendering method (stock or Foveated build; with the DX11 Bridge row: DLSS5 Tool + DX11 Bridge).
        managedComponents.Dlss5Tool = new Dlss5ToolDeploymentService(http, records, dlss, journal: journal);
        // w15/nr-optiscaler (#369): DLSS 5 Neural Sliders, a GitHub ReShade add-on beside the Neural Rendering method.
        managedComponents.NeuralSliders = new GitHubReShadeAddonDeploymentService(http, records, LinuxManagedComponentService.NeuralSlidersDefinition,
            journal: journal);
        // w15/relimiter (#360): BFI Presenter's DX add-on, per game from Extras › Motion Clarity.
        managedComponents.BfiPresenter = new GitHubReShadeAddonDeploymentService(http, records, LinuxManagedComponentService.BfiPresenterDefinition,
            journal: journal);
        // w3/sync rows
        var renodxUnityDatabase = new RenoDxUnityDatabaseService(http);
        // w3/journal rows
        // w3/scan rows
        // w3/parity rows
        var accounts = new AccountsPreferenceStore();
        var nexusApi = NexusApiClient.CreateDefault(); // its own client: never follows a redirect with the key
        var nexusAccount = new NexusAccountPresenter(new SecretFileStore(NexusAccountPresenter.DefaultKeyPath, "nexus"), nexusApi, accounts,
            new NxmHandlerRegistration(), ssoSlug: NexusApplication.SsoSlug);
        var parity = new ParityFeatures
        {
            NexusAccount = nexusAccount,
            ShaderProfiles = new ShaderProfilePresenter(new ShaderSelectionProfileStore(), shaderPacks),
            NrCostScaler = new NrCostScalerPresenter(managedComponents),
            Hsf = new HsfPresenter(managedComponents), // w14/extras-addons (#277)
            GameLinks = new GameLinksPresenter(nexusAccount, nexusApi, new NexusDownloadService(http, nexusApi), new NexusGameCatalogue(http)),
            AppUpdate = new AppUpdatePresenter(new AppUpdateCheckService(http), accounts,
                updater: new AppSelfUpdater(http, AppInstallation.Current, RHI.Core.RhiProductInfo.Version)), // #323
            Shortcuts = new GameShortcutPresenter(new DesktopShortcutService()),
            GitHubToken = new GitHubTokenPresenter(new GitHubTokenSettingsService(
                new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, new SecretFileStore(GitHubTokenSettingsService.DefaultTokenPath, "github-token"))),
        };
        // w3/vmsplit rows
        // w3/dllnames rows
        // w5/update-policy rows
        var updatePolicy = new UpdatePolicyFeatures( // #177: the same history store the components write; #178 the same inclusion store
            new DlssAutoFollowService(dlss, new LinuxDlssDefaultsService(dlss, records), records, dlssFollowStore, updateLog,
                updateInclusion: updateInclusion), updateInclusion);
        // w5/catalogue-info rows
        // #183: the card menu's web pages (PCGamingWiki shares the graphics-API lookup's request gate).
        parity.GameLinks.Links = new GameLinkCatalogue(http, pcgwData: pcgwData, pcgwSearch: pcgwGraphics,
            policy: async ct => await upstreamManifest.FetchLibraryPolicyAsync(ct).ConfigureAwait(false));
        parity.GameLinks.RenoDx = renodxCatalog;
        // #184: the component rows' ⓘ dialogs.
        var renodxUnrealDatabase = new RenoDxUnrealDatabaseService(http);
        parity.ComponentInfo = new ComponentInfoPresenter(new ComponentInfoCatalogue(http, upstreamManifest, renodxCatalog, lumaCatalog,
            new OptiScalerWikiCatalogue(http), renodxUnrealDatabase, renodxUnityDatabase, parity.GameLinks.Links));
        // w5/ini-presets rows
        managedComponents.UserIni = new UserIniService(userIniTemplates, records, managedComponents.IniWriteRefusal, journal) { RunningProbe = new LinuxGameRunningProbe() }; // #181: deploys journaled; #349: write-to-all skips running games
        managedComponents.ReShadePresets = new ReShadePresetService(records, journal, managedComponents.IniWriteRefusal); // #180
        managedComponents.FolderMoveJournal = journal; // #293 install folder moves are journaled
        managedComponents.LumaSettings = new LumaSettingsService(records, journal, managedComponents.IniWriteRefusal); // #189
        managedComponents.DisplayCommanderSettings = new DisplayCommanderSettingsService(records, journal, managedComponents.IniWriteRefusal); // #282
        managedComponents.Hsf = new HsfDeploymentService(http, records, journal, new ImmerseLaunchpadService(http)); // #277; w14/nr-2: the shared Launchpad
        managedComponents.Gyro4All = new Gyro4AllDeploymentService(http, records, wineOverrides, journal); // #365
        var displayVendors = new Lazy<IReadOnlyList<string>>(() => RHI.Platform.Linux.Hdr.NvidiaGpuProbe.DisplayVendors());
        managedComponents.Urti = new UrtiDeploymentService(http, records, journal: journal) { DisplayVendors = () => displayVendors.Value }; // #367
        managedComponents.Crcgi = new CrcgiDeploymentService(http, records, journal: journal); // #367
        managedComponents.CustomDlls = new CustomDllDeploymentService(records, wineOverrides, journal: journal,
            restored: RHI.Platform.Linux.Backup.RestoredCustomDlls.ForFolders(RHI.Platform.Linux.Backup.RhiFolders.Current)); // w15/tune (#348)
        managedComponents.RenoDxPeakNits = new RenoDxPeakNits(records, journal, managedComponents.IniWriteRefusal); // #182
        _ = managedComponents.RefreshLumaStandaloneFlagAsync(upstreamManifest); // r1 C6: the Luma card's manifest flag, in the background
        // w5/shell-launch rows
        // w5/reshade-core rows
        // w7/smalls rows
        // w7/reshade rows
        // w7/shader-sets rows
        managedComponents.ShaderSets = shaderSets; // #179 (the Addon Manager reads it through the managed service)
        // w7/nvapi-launch rows
        // w7/dxvk-hdr rows
        // w8/reshade-ini rows
        reshade.IniDefaults = ReShadePresetService.KeepingSelection(reshade.IniDefaults, records); // #206: a regenerated ReShade.ini keeps RHI's preset
        // w8/renodx rows
        renodx.UnrealDatabase = renodxUnrealDatabase; // #218: UE-Extended's install settings (Method, Upgrades)
        renodxCatalog.UnrealDatabase = renodxUnrealDatabase; // #287: a game in it gets the Unreal mod when the scan missed the engine
        renodxCatalog.SourceDatabase = renodxSourceDatabase; // #286: Source games get CommandGenius's Source engine mod
        // w8/commit-point rows
        // w10/dlss-presets rows
        // w10/archives rows
        // #216: archive folders a closed (crashed or killed) RHI left in the cache go at start (another running RHI's stay).
        DroppedArchiveExtractor.SweepLeftovers(managedComponents.DroppedArchiveRoot);
        // w10/journal-holds rows
        // w11/download-idle rows
        // w11/nr-gpu rows
        // #229/#231: the host's NVIDIA facts (read-only /proc, read once per run: the card and the loaded module do not change
        // under a running session); the DLSS service's NR lists and "Latest" follow the same answer.
        var nvidiaGpu = new Lazy<RHI.Platform.Linux.Hdr.NvidiaGpuFacts>(RHI.Platform.Linux.Hdr.NvidiaGpuProbe.Read);
        managedComponents.NvidiaGpu = () => nvidiaGpu.Value;
        // w11/nightly-switch rows
        // w11/nr-check rows
        // w12/mfg rows
        // w12/shaders rows
        // w12/update-all rows
        // w12/github-cache rows
        // w12/luma rows
        lumaFramework.NexusUpdates = NexusUpdatesFor(nexusApi, nexusAccount); // #245: Nexus-only Luma mods are checked on Nexus (account key only)
        // w12/epic rows
        // w12/nr-logs rows
        // w12/pins rows
        // w12/hdr-wsi rows
        var hdrSupport = new RHI.Platform.Linux.Hdr.HdrSupportService(pcgwGraphics, pcgwData); // #251: shares PCGW's request gate
        return new AppComposition
        {
            Scanner = scanner,
            Launcher = launcher,
            RuntimeProbe = runtimeProbe,
            Dlss = dlss,
            ManagedComponents = managedComponents,
            ApiOverrideStore = apiOverrideStore,
            OptiScalerVariantStore = optiScalerVariantStore,
            OptiScalerRecommendedPresets = new OptiScalerRecommendedPresets(http), // w14/optiscaler (#269)
            Http = http, // w14/optiscaler-2 (#271)
            SafeMode = CreateSafeMode(journal, records), // w15/library (#342)
            SettingsStore = settingsStore,
            UpdateAll = new LinuxUpdateAllService(records, managedComponents),
            DlssDefaults = new LinuxDlssDefaultsService(dlss, records) { History = new ComponentHistory(updateLog) }, // #289
            LibraryStore = libraryStore,
            Records = records,
            UpdateLog = updateLog,
            RenoDxCatalog = renodxCatalog,
            LumaCatalog = lumaCatalog,
            UpstreamManifest = upstreamManifest,
            // w3/sync rows
            RenoDxUnityDatabase = renodxUnityDatabase,
            // w3/journal rows
            // w3/scan rows
            XboxFolders = xboxFolders,
            // w3/parity rows
            Parity = parity,
            // w3/vmsplit rows
            // w3/dllnames rows
            DllNames = reshade.DllNames,
            // w5/update-policy rows
            UpdatePolicy = updatePolicy,
            // w5/catalogue-info rows
            RenoDxUnrealDatabase = renodxUnrealDatabase,
            // #256/#257: Available mods adds the Ultra+ list the card links read and RenoDX's Source engine database.
            HdrModsCatalog = new AvailableHdrModsCatalog(renodxCatalog, lumaCatalog, renodxUnityDatabase, renodxUnrealDatabase,
                renodxSourceDatabase, parity.GameLinks.Links.UltraPlusGamesAsync,
                // #356: the manifest's Unity link and the name lists that map several games to one wiki entry.
                async ct => new AvailableModsManifestNames(
                    await renodxCatalog.UnityUrlsAsync(ct).ConfigureAwait(false),
                    (await upstreamManifest.FetchLibraryPolicyAsync(ct).ConfigureAwait(false)).WikiNameOverrides,
                    await upstreamManifest.FetchLumaNameOverridesAsync(ct).ConfigureAwait(false))),
            NewModsSources = new NewModsSources(new SeenModsStore(),
                async ct => (await renodxCatalog.FetchListingAsync(ct).ConfigureAwait(false))
                    .Where(mod => mod.SnapshotUrl64 is not null || mod.SnapshotUrl32 is not null || mod.NexusUrl is not null).Select(mod => mod.Name).ToArray(),
                async ct => (await lumaCatalog.FetchAsync(ct).ConfigureAwait(false)).Select(mod => mod.Name).ToArray(),
                async _ =>
                {
                    await parity.GameLinks.Links!.LoadAsync().ConfigureAwait(false);
                    return parity.GameLinks.Links.UltraPlusGames.Select(game => game.Name).ToArray();
                }),
            // w5/ini-presets rows
            // w5/shell-launch rows
            DisplayModes = displayModes,
            // w5/reshade-core rows
            // w7/smalls rows
            // w7/reshade rows
            // w7/shader-sets rows
            // w7/nvapi-launch rows
            // w7/dxvk-hdr rows
            // w8/reshade-ini rows
            // w8/renodx rows
            // w8/commit-point rows
            // w10/dlss-presets rows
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
            HdrSupport = hdrSupport,
            PcgwData = pcgwData, // #293
        };
    }
}
