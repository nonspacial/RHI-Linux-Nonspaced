namespace RHI.Core.Models;

/// <summary>
/// Cross-platform evolution of RHI's original DetectedGame model.
/// The original fields are intentionally preserved; Linux-specific metadata is additive.
/// </summary>
public sealed class DetectedGame
{
    /// <summary>
    /// Shallow copy of the detector output. Detector results are cached between partial rescans
    /// and every downstream stage (policy, merge, identity, runtime probe) mutates the instance,
    /// so cached entries must never be handed out directly.
    /// </summary>
    public DetectedGame ShallowClone() => (DetectedGame)MemberwiseClone();

    public string Name { get; set; } = "";
    public string InstallPath { get; set; } = "";
    public string Source { get; set; } = "";
    public bool IsManuallyAdded { get; set; }
    /// <summary>Persisted library visibility state; not launcher metadata.</summary>
    public bool IsFavourite { get; set; }
    /// <summary>Persisted library visibility state; hidden games remain reachable through Favourites/Hidden.</summary>
    public bool IsHidden { get; set; }
    /// <summary>
    /// A saved manual entry whose folder the game-root guard refuses ($HOME, /, a whole Wine prefix…).
    /// It stays listed so the user can see and remove it, but nothing indexes or patches that folder.
    /// </summary>
    public bool GameRootNotAllowed { get; set; }
    /// <summary>
    /// A saved manual entry whose folder no longer exists (unmounted drive, moved or deleted game). It stays
    /// listed as "folder missing" so the user can remove it or point it at the new folder with Edit game;
    /// nothing is indexed, probed or patched (Refs #145).
    /// </summary>
    public bool FolderMissing { get; set; }
    /// <summary>
    /// The patch target chosen in Edit game names a folder that no longer exists (the game or its library moved). The
    /// card has no patch target — never an automatic guess in place of the user's choice — until "Repair after move"
    /// re-points the edit or Edit game sets a new one (Refs #147).
    /// </summary>
    public bool PatchTargetFolderMissing { get; set; }
    public string LibraryBadge => (IsFavourite ? "★" : "") + (IsHidden ? "◌" : "") + (GameRootNotAllowed || FolderMissing ? "⚠" : "");
    public int? SteamAppId { get; set; }

    /// <summary>w15/overlay (fix round 1, C17): the Steam AppID of a game Steam installed (Source Steam, a real AppID), else null.</summary>
    public int? SteamStoreAppId => SteamAppId is > 0 and var id && string.Equals(Source, "Steam", StringComparison.OrdinalIgnoreCase) ? id : null;
    /// <summary>Upstream Steam AppID policy metadata without changing a non-Steam launcher's identity.</summary>
    public int? ManifestSteamAppIdOverride { get; set; }
    public string? EpicCatalogNamespace { get; set; }
    public string? EpicAppName { get; set; }
    /// <summary>Heroic application id for any Heroic runner (Epic/GOG/Amazon/sideload).</summary>
    public string? HeroicAppName { get; set; }
    public string? XboxAumid { get; set; }

    // Linux additions.
    public string? PrefixPath { get; set; }

    /// <summary>
    /// Executable used as the game/runtime authority for architecture, graphics API detection and game-local deployment.
    /// For launcher-mediated entries this may intentionally be null until the user confirms a patch target.
    /// </summary>
    public string? ExecutablePath { get; set; }

    /// <summary>
    /// Original launcher/store identity path used to keep favourites and per-game overrides stable when a manual
    /// patch target points at a different game root.
    /// </summary>
    public string? LibraryIdentityPath { get; set; }

    /// <summary>
    /// The library identities of duplicates merged into this card (another launcher's entry, or the same
    /// folder spelt through a symlink). Library state (favourite, hidden, game edits, HDR profile) saved
    /// under one of those identities before the merge is adopted by this card, not silently dropped (Refs #55).
    /// </summary>
    public IReadOnlyList<LibraryEntryAlias> MergedAliases { get; set; } = [];

    /// <summary>Human-readable library/source provider used by the header badge (Steam, Heroic, Lutris, Manual/RHI, Wine).</summary>
    public string? LibraryProvider { get; set; }

    /// <summary>Executable supplied by the launcher for starting the entry. It is never used as a patch destination.</summary>
    public string? LaunchExecutablePath { get; set; }

    /// <summary>Human-readable launcher/platform provider shown by the second header badge.</summary>
    public string? LaunchProvider { get; set; }

    /// <summary>
    /// True when the discovered executable is a launcher/shared client and RHI must not deploy game-local payloads
    /// until a separate executable target is confirmed.
    /// </summary>
    public bool RequiresExplicitPatchTarget { get; set; }

    /// <summary>Automatic or Manual; presentation only, never an ownership claim.</summary>
    public string PatchTargetAuthority { get; set; } = "Automatic";

    public string? Runner { get; set; }
    public string? LaunchCommand { get; set; }
    /// <summary>
    /// The launch command the user typed in Edit game, applied by identity resolution as <see cref="LaunchCommand"/>;
    /// null when the detected command is used. Runs as a user-typed command (login shell), like an Add game command.
    /// </summary>
    public string? UserLaunchCommand { get; set; }
    /// <summary>
    /// What the detector (or the Add game entry) supplied for starting the card, captured by the first identity
    /// resolution so that an Edit game command can replace it and clearing that command brings it back.
    /// </summary>
    public DetectedLaunch? DetectedLaunch { get; set; }
    /// <summary>
    /// Set when Launch starts this launcher rather than the game (a game installed inside a launcher's
    /// prefix, e.g. Ubisoft Connect or Battle.net); the user starts the game from the launcher.
    /// </summary>
    public string? ParentLauncherName { get; set; }
    public string? CompatibilityTool { get; set; }
    /// <summary>Compatibility-layer family selected by the launcher (for example wine or proton).</summary>
    public string? CompatibilityLayerType { get; set; }
    /// <summary>Actual Wine binary used by launcher-managed prefixes. Proton entries are normalized to their embedded files/dist/bin/wine when possible.</summary>
    public string? WineBinaryPath { get; set; }
    /// <summary>Optional wineserver matching <see cref="WineBinaryPath"/>.</summary>
    public string? WineServerPath { get; set; }
    public GraphicsApi GraphicsApi { get; set; } = GraphicsApi.Unknown;
    /// <summary>Explicit per-game user authority. Null means automatic runtime/manifest detection.</summary>
    public GraphicsApi? UserGraphicsApiOverride { get; set; }
    /// <summary>Published upstream manifest primary API authority. Null means the local detector remains authoritative.</summary>
    public GraphicsApi? ManifestGraphicsApiOverride { get; set; }
    /// <summary>All APIs declared by upstream for dual/multi-API games (for example "DX12, VLK").</summary>
    public IReadOnlyList<GraphicsApi> ManifestGraphicsApis { get; set; } = [];
    /// <summary>Effective API for component eligibility; explicit user authority wins, then the upstream manifest, then local detection.</summary>
    public GraphicsApi EffectiveGraphicsApi => UserGraphicsApiOverride ?? ManifestGraphicsApiOverride ?? GraphicsApi;
    /// <summary>Effective API set for display/capability checks while preserving upstream multi-API declarations.</summary>
    public IReadOnlyList<GraphicsApi> EffectiveGraphicsApis =>
        UserGraphicsApiOverride is GraphicsApi userApi && userApi != GraphicsApi.Unknown
            ? [userApi]
            : ManifestGraphicsApis.Count > 0
                ? ManifestGraphicsApis
                : GraphicsApis.Count > 0
                    ? GraphicsApis
                    : GraphicsApi != GraphicsApi.Unknown ? [GraphicsApi] : [];
    public bool HasExplicitGraphicsApiOverride => UserGraphicsApiOverride.HasValue && UserGraphicsApiOverride.Value != GraphicsApi.Unknown;
    public IReadOnlyList<GraphicsApi> GraphicsApis { get; set; } = [];
    public GraphicsApiConfidence GraphicsApiConfidence { get; set; } = GraphicsApiConfidence.Unknown;
    public string? GraphicsApiEvidence { get; set; }
    /// <summary>Canonical title matched from the live upstream RHI manifest.</summary>
    public string? CanonicalManifestName { get; set; }
    /// <summary>Optional RenoDX wiki-name mapping supplied by the upstream manifest.</summary>
    public string? WikiNameOverride { get; set; }
    /// <summary>Original launcher/store install root before a manifest split/installPathOverride is applied.</summary>
    public string? ManifestInstallRoot { get; set; }
    /// <summary>True only for a child created from upstream splitGames; installPathOverride alone does not set this.</summary>
    public bool IsManifestSplitChild { get; set; }
    /// <summary>True when the manifest explicitly unlinks this title from RenoDX wiki matching.</summary>
    public bool WikiUnlinkedByManifest { get; set; }
    /// <summary>True when the manifest says recursive DLSS/Streamline discovery can be skipped.</summary>
    public bool DlssScanSkippedByManifest { get; set; }
    public bool UeExtendedByManifest { get; set; }
    public bool NativeHdrByManifest { get; set; }
    /// <summary>#364 (upstream <c>IsDxvkBlacklisted</c>): the game is on RHI's anti-cheat list (manifest <c>dxvkBlacklist</c>).</summary>
    public bool OnAntiCheatList { get; set; }
    /// <summary>#363 (manifest <c>encoreKeepGameIntelFiles</c>): RTX Encore keeps the game's own Intel XeSS files by default (Wuthering Waves).</summary>
    public bool RtxEncoreKeepsGameIntelByManifest { get; set; }
    public bool UeExtendedBlockedByManifest { get; set; }
    /// <summary>Nullable upstream UE-Extended compatibility overrides; null means upstream default behavior.</summary>
    public bool? UeExtendedHdrByManifest { get; set; }
    public bool? UeExtendedLutByManifest { get; set; }
    public string? ReShadeDllNameOverride { get; set; }
    public string? DisplayCommanderDllNameOverride { get; set; }
    public string? OptiScalerDllNameOverride { get; set; }
    public string? PdUpscalerArtifact { get; set; }
    public string? ManifestLaunchExecutable { get; set; }
    /// <summary>#286: the game is in RenoDX's Source engine database (upstream <c>RenoDXdb-source.json</c>); ReShade goes in as d3d9.dll.</summary>
    public bool SourceEngineByDatabase { get; set; }
    /// <summary>
    /// #286 (upstream <c>ApplySourceEngineFolders</c>): the folder RHI installs into, relative to the install path, when a
    /// Source game's engine is not beside its executable ("bin" for a 32-bit game, "bin/win64" for Garry's Mod); null for
    /// the executable's folder. Applies while the patch target is automatic; a manifest install folder wins.
    /// </summary>
    public string? SourceEngineFolder { get; set; }
    public string? ExternalModUrl { get; set; }
    public string? ExternalModLabel { get; set; }
    public string? NexusUrlOverride { get; set; }
    public string? PcgwUrlOverride { get; set; }
    public string? UwFixUrlOverride { get; set; }
    public string? UltraPlusUrlOverride { get; set; }
    public string? WikiStatusOverride { get; set; }
    public string? AuthorOverride { get; set; }
    public string? ManifestGameNote { get; set; }
    public string? ManifestGameNoteUrl { get; set; }
    public string? ManifestGameNoteUrlLabel { get; set; }
    public IReadOnlyDictionary<string, string> ManifestInstallWarnings { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    /// <summary>Optional engine hint supplied by the upstream RHI manifest.</summary>
    public string? EngineHint { get; set; }
    /// <summary>Optional upstream manifest bitness override used when a game ships ambiguous launch executables.</summary>
    public PeArchitecture? ForcedArchitecture { get; set; }
    /// <summary>Optional upstream-RHI Unreal project/config path authority for Engine.ini deployment.</summary>
    public string? EngineIniProjectOverride { get; set; }
    /// <summary>Optional upstream RHI engine-files template filename applied transactionally with UE-Extended RenoDX installs.</summary>
    public string? EngineIniFileOverride { get; set; }
    /// <summary>True when the upstream RHI manifest force-enables Universal UE DOF Fix for this title.</summary>
    public bool DofFixForcedByManifest { get; set; }
    /// <summary>True when the upstream RHI manifest suppresses Universal UE DOF Fix for this title.</summary>
    public bool DofFixSkippedByManifest { get; set; }
    public string? BinaryDirectory { get; set; }
    // w3/sync rows
    /// <summary>
    /// Manifest <c>dlssPathOverrides</c> (#155, upstream 2.8.6): the folder holding the game's DLSS DLLs, relative to
    /// <see cref="InstallPath"/> as the manifest spells it (e.g. The Sinking City 2, 9 folders deep). Resolved at detection
    /// time and only inside the game root (<see cref="RHI.Core.Services.DlssManagerService.ResolveManifestFolder"/>).
    /// </summary>
    public string? DlssPathOverride { get; set; }
    /// <summary>Manifest <c>streamlinePathOverrides</c> (#155): the Streamline folder, relative to <see cref="InstallPath"/>.</summary>
    public string? StreamlinePathOverride { get; set; }
    // w3/journal rows
    // w3/scan rows
    /// <summary>Set on an Xbox / Game Pass install (Refs #90): its store id and the app that owns it (Play opens that app).</summary>
    public XboxPackageInfo? XboxPackage { get; set; }
    // w3/parity rows
    // w3/vmsplit rows
    // w3/dllnames rows
    // w5/update-policy rows
    // w5/catalogue-info rows
    // w5/ini-presets rows
    // w5/shell-launch rows
    /// <summary>Edit game's display name (Refs #190), applied by identity resolution; null = <see cref="Name"/>. Presentation only.</summary>
    public string? UserDisplayName { get; set; }
    /// <summary>Edit game's wiki mod name (Refs #190), applied by identity resolution as <see cref="WikiNameOverride"/>.</summary>
    public string? UserWikiName { get; set; }
    /// <summary>The manifest's <see cref="WikiNameOverride"/>, captured by the first identity resolution so an Edit game wiki name can replace it and clearing that name brings it back.</summary>
    public DetectedWikiName? DetectedWikiName { get; set; }
    /// <summary>Edit game's bitness (x86/x64, Refs #190); read only through <see cref="RHI.Core.Services.GameArchitecture.Of"/>.</summary>
    public PeArchitecture? UserArchitectureOverride { get; set; }
    /// <summary>The name the card, header, search and sort show: Edit game's display name, else the detected name.</summary>
    public string DisplayName() => string.IsNullOrWhiteSpace(UserDisplayName) ? Name : UserDisplayName;
    // w5/reshade-core rows
    /// <summary>
    /// #186: manifest <c>legacyReShadeVersions</c>: the ReShade version a fresh install on this game uses (Max Payne 3 →
    /// 6.4.1, for RenoDX). Never changes an installed ReShade; the ReShade profile preselects it and the user may change it.
    /// </summary>
    public string? ManifestLegacyReShadeVersion { get; set; }
    /// <summary>
    /// #350 (upstream 2.9.6.2 manifest <c>noAddonReShadeGames</c>): the game's anti-cheat blocks add-on ReShade, so it gets
    /// ReShade without add-on support by default, once (<c>NoAddonReShadeDefaults</c>); the user's later choice stays.
    /// </summary>
    public bool ManifestNoAddonReShade { get; set; }
    /// <summary>
    /// #353 (upstream 2.9.6.6), #386: what Steam's app cache says about Valve Anti-Cheat for the game (store category 8),
    /// read offline. Installs warn first for <see cref="GameVacStatus.Yes"/> and <see cref="GameVacStatus.Unknown"/>, once
    /// per game until "Don't show this again".
    /// </summary>
    public GameVacStatus Vac { get; set; }
    /// <summary>#186: manifest <c>reshadeGameInfo</c> note, shown in the ReShade profile, with its optional link.</summary>
    public string? ManifestReShadeNote { get; set; }
    public string? ManifestReShadeNoteUrl { get; set; }
    public string? ManifestReShadeNoteUrlLabel { get; set; }
    // w7/smalls rows
    // w7/reshade rows
    /// <summary>
    /// #201: manifest <c>gacSymlinkGames</c>: the Windows folder (<c>C:\Windows\Microsoft.NET\assembly\GAC_32\…</c>)
    /// of this XNA game's graphics assembly; ReShade's install places its d3d9.dll there inside the game's prefix.
    /// </summary>
    public string? ManifestXnaGacFolder { get; set; }
    // w7/shader-sets rows
    // w7/nvapi-launch rows
    // w7/dxvk-hdr rows

    /// <summary>
    /// Game-local patch target is ready when no explicit split is required or when a real game executable has been
    /// confirmed separately from the launcher.
    /// </summary>
    public bool HasConfirmedPatchTarget =>
        !GameRootNotAllowed && !FolderMissing && (!RequiresExplicitPatchTarget ||
        (!string.IsNullOrWhiteSpace(ExecutablePath) && !string.IsNullOrWhiteSpace(BinaryDirectory)));

    public bool UsesProton => !string.IsNullOrWhiteSpace(PrefixPath) && SteamAppId.HasValue;

    public override string ToString() => $"{Name} ({Source})";
    // w14/extras-fg rows
    /// <summary>#280: the DLL name the RHI manifest recommends for RTX Encore in this game (<c>rtxEncoreDllNames</c>), or null.</summary>
    public string? RtxEncoreRecommendedDllName { get; set; }
}

/// <summary>The launch command and parent launcher a detector (or the Add game entry) supplied for a card.</summary>
public sealed record DetectedLaunch(string? Command, string? ParentLauncherName);

/// <summary>A library identity (source, identity folder, Steam AppID, Heroic app) absorbed by a merged card.</summary>
public sealed record LibraryEntryAlias(string Source, string IdentityPath, int? SteamAppId, string? HeroicAppName = null);
