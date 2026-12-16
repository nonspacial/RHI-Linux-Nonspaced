namespace RHI.Core.Models;

public enum ManagedComponentKind
{
    Unknown = -1,
    ReShade = 0,
    RenoDX = 1,
    RenoDXUpgrade = 2,
    ReLimiter = 3,
    DisplayCommander = 4,
    MfgAdaUnlock = 5,
    Dlss5Feeder = 6,
    Dlss5Dx11Bridge = 7,
    OptiScaler = 8,
    REFramework = 9,
    LumaFramework = 10,
    // 11 was a retired Linux translation-layer component. Keep the numeric slot unused
    // so a legacy numeric record cannot be reinterpreted as another component.
    DofFix = 12,
    Dlss = 13,
    Streamline = 14,
    UltimateAsiLoader = 15,
    ShortFuse = 16,
    Dlssg2030Unlock = 17,
    DlssEnablerStandalone = 18,
    Rtx40MfgStandalone = 19,
    // w3/parity (#96): a layer over the nvngx_dlssnr.dll owner, never an owner itself.
    NrCostScaler = 20,
    // w4/encore (#158): a proxy DLL under a chosen name; owns nvngx_dlssnr.dll only with its Neural Rendering file.
    RtxEncore = 21,
    // w6/crash (#168): the Addon Manager's per-game add-on selection (no component row; addon-manager.json is the
    // copy older builds read).
    ReShadeAddonManager = 22,
    // w7 lane rows: new component kinds (next free value 23; each row ends with a comma)
    // w7/smalls rows
    // w7/reshade rows
    // w7/shader-sets rows
    // w7/nvapi-launch rows
    // w7/dxvk-hdr rows
    // #200: DXVK HDR (EndlesslyFlowering's DXVK HDR build) as d3d9.dll + dxvk.conf beside a DirectX 9 game, opt-in per game.
    DxvkHdr = 23,
    // w14/extras-addons (#277): HSF frame generation (a ReShade add-on with its Streamline folder). 30, not the next free
    // value, so another wave-14 lane's new kind cannot take the same number unnoticed; renumber at the merge if wanted.
    Hsf = 30,

    // w14 lane rows: new component kinds. Taken: 0–27, 30 (HSF, above) and 31; the next free value is 28 (then 29, 32 on).
    // Wave 15 allocation: 26 NeuralSliders (w15/nr-optiscaler), 27 Gyro4All (w15/extras-fg), 31 CustomDll (tune lane).
    // Values are stored in records and settings, so a kind keeps its number; each row ends with a comma.
    // w14/nr rows
    // #274: GITC Uplift, a Neural Rendering method (ReShade add-on + helper, its NR DLL in a GITC-Uplift subfolder).
    GitcUplift = 24,
    // w14/nr-2 rows
    // #317: DLSS5 Tool (RenoDX's renodx-dlss5.addon64 as the Neural Rendering method; Foveated build switch #276).
    Dlss5Tool = 25,

    // w15 lane rows: new component kinds. Taken: 0–28, 30 and 31; the next free value is 29 (then 32).
    // w15/nr-optiscaler rows
    // #369: DLSS 5 Neural Sliders (renodx-dlss5sliders.addon64), a layer beside the installed Neural Rendering method.
    NeuralSliders = 26,
    // w15/extras-fg rows
    // #365: Gyro4All (gfgerard/Gyro4All) beside the game's exe, from the game's ⚙ › Controller.
    Gyro4All = 27, // 27, not 26: 26 is NeuralSliders (w15/nr-optiscaler)
    // w15/tune (#348): the user's own DLLs from RHI's custom DLL folder (one record per game, a file per DLL). 31, not the
    // next free value, so another wave-15 lane's new kind cannot take the same number unnoticed (as HSF's 30).
    CustomDll = 31,
    // w15/relimiter rows
    // #360: BFI Presenter's DX add-on (BFIPresenter.addon64/.addon32), per game from Extras › Motion Clarity.
    BfiPresenter = 28,
    // w15/experimental rows (#367): upstream 2.9.6's Experimental section. 29 is the next free value (28 is BFI Presenter on
    // w15/relimiter); 32 and 33 follow 31.
    // URTI (Skynizz/URTI): ray-traced reflections for 64-bit DirectX 12 games, a ReShade add-on with its effects.
    Urti = 29,
    // CRCGI v3 (FlibbertigibbetLollygagger): global illumination, the compute build (an add-on) or the pixel shader build.
    Crcgi = 32,
    // FrameWarp (xPoiler/XPAR): asynchronous reprojection. Listed, not installed: its presenter needs DirectComposition.
    FrameWarp = 33,
}

public enum ComponentAvailability
{
    Available,
    Installed,
    UpdateAvailable,
    Unsupported,
    Unknown
}

public sealed class ManagedComponent
{
    public required ManagedComponentKind Kind { get; init; }
    public required string DisplayName { get; set; }
    public ComponentAvailability Availability { get; set; }
    public string? InstalledVersion { get; set; }
    public string? LatestVersion { get; set; }
    public string? Note { get; set; }
    /// <summary>#355: why the row is shown in amber (a working install that may not work as expected), else null.</summary>
    public string? Caution { get; set; }
    public bool ManagedByRhi { get; set; }
    public bool ActionAllowed { get; set; }
    /// <summary>#364: the installed extra that keeps this one from being installed in the game (its Install reads "Remove X first").</summary>
    public ManagedComponentKind? ExtraBlocker { get; set; }
    /// <summary>Add-on file names the probe found on disk for this component (RenoDX HDR and Luma Framework only).</summary>
    public IReadOnlyList<string> DetectedAddonFiles { get; set; } = [];
    /// <summary>Add-on file names RHI installed for this component, read from its deployment record and limited to an
    /// installed row (and to what the probe found, when it found any); empty when RHI does not manage it.</summary>
    public IReadOnlyList<string> InstalledAddonFiles { get; set; } = [];
    /// <summary>Display-ready mod author(s) (e.g. "Musa, ShortFuse"), or null when unknown.</summary>
    public string? Author { get; set; }
    /// <summary>
    /// The game ships its own <c>nvngx_dlss.dll</c> (<see cref="Services.DlssManagerService.ShipsOwnDlss"/>: an
    /// <c>OptiScaler/</c> folder does not count). Set by the probe on the RTX Encore row, which needs the game's DLSS.
    /// </summary>
    public bool GameShipsDlss { get; set; }

    /// <summary>w5/ini-presets (#189): the game is an Unreal Engine game (manifest engine hint); set on the Luma row, whose
    /// ⚙ (HDR on first boot, TAA in Engine.ini) applies to Unreal Engine games only, as upstream.</summary>
    public bool UnrealEngine { get; set; }
    /// <summary>
    /// #178: whether Update All and the background pass leave this installed component alone, for this game (its update
    /// inclusion) or for every game (Settings); on the DLSS and Streamline rows, whether Follow newest skips this game.
    /// Set by the component service's decoration.
    /// </summary>
    public UpdateExclusion UpdateExclusion { get; set; }
}

/// <summary>#178: why Update All (and the background pass) leaves a component alone, if it does.</summary>
public enum UpdateExclusion
{
    None,
    /// <summary>Left out for this game (the game's update inclusion).</summary>
    ThisGame,
    /// <summary>Left out for every game (Settings).</summary>
    AllGames,
    /// <summary>The update-inclusion file cannot be read: everything is left out until it reads again.</summary>
    Unreadable
}
