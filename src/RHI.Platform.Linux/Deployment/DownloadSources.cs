using RHI.Core.Deployment;

namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// The explicit host policy of every download source the deployment services use (#42, DEP-06): one
/// named <see cref="TrustedDownloadPolicy"/> per source, checked on the requested link and on the final
/// link after redirects, with a size cap. Each policy's <see cref="TrustedDownloadPolicy.RefusalPrefix"/> has
/// one PT-BR presentation row (guarded by a test over <see cref="All"/>). The digest rule per source (#26)
/// is documented in <c>docs/download-trust.md</c>.
/// </summary>
public static class DownloadSources
{
    private static readonly string[] GitHubReleaseHosts = ["github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com"];

    /// <summary>Largest executable payload archive accepted from a release (real ones are well under 100 MB).</summary>
    public const long PayloadArchiveMaxBytes = 512L * 1024 * 1024;

    /// <summary>GitHub REST metadata (release lists, commit lookups, Actions artifact digests): api.github.com only.</summary>
    public static readonly TrustedDownloadPolicy GitHubApi = new(
        "GitHub API", "api.github.com", ["api.github.com"], maxBytes: TrustedDownload.MetadataMaxBytes);

    /// <summary>ReShade setup (stable/legacy): crosire's own site, as upstream 2.8.5 (AuxInstallService).</summary>
    public static readonly TrustedDownloadPolicy ReShadeSetup = new(
        "ReShade setup", "reshade.me", ["reshade.me"], maxBytes: 128L * 1024 * 1024);

    /// <summary>
    /// ReShade nightly: nightly.link, as upstream 2.8.5 (ReShadeNightlyService), which redirects to the GitHub
    /// Actions artifact store (<c>productionresultssa&lt;n&gt;.blob.core.windows.net</c>). The zip is checked
    /// against the digest GitHub's Actions API publishes for the artifact (#27).
    /// </summary>
    public static readonly TrustedDownloadPolicy ReShadeNightly = new(
        "ReShade nightly build", "nightly.link or GitHub Actions storage", ["nightly.link"],
        maxBytes: 128L * 1024 * 1024, hostPatterns: [@"productionresultssa[0-9]{1,3}\.blob\.core\.windows\.net"]);

    /// <summary>ReLimiter / Display Commander / other GitHub-released ReShade add-ons (GitHubReShadeAddonDeploymentService).</summary>
    public static readonly TrustedDownloadPolicy GitHubAddonRelease = new(
        "ReShade add-on release", "GitHub", GitHubReleaseHosts, maxBytes: TrustedDownloadPolicy.AddonMaxBytes);

    /// <summary>OptiScaler stable, nightly and DLSS-NR builds: GitHub releases.</summary>
    public static readonly TrustedDownloadPolicy OptiScaler = new(
        "OptiScaler", "GitHub", GitHubReleaseHosts, maxBytes: PayloadArchiveMaxBytes);

    /// <summary>Luma Framework packages and add-ons: GitHub releases (the Filoppi namespace is checked separately).</summary>
    public static readonly TrustedDownloadPolicy Luma = new(
        "Luma Framework", "GitHub", GitHubReleaseHosts, maxBytes: PayloadArchiveMaxBytes);

    /// <summary>REFramework nightly releases: GitHub.</summary>
    public static readonly TrustedDownloadPolicy REFramework = new(
        "REFramework", "GitHub", GitHubReleaseHosts, maxBytes: PayloadArchiveMaxBytes);

    /// <summary>Ultimate ASI Loader: GitHub releases.</summary>
    public static readonly TrustedDownloadPolicy UltimateAsiLoader = new(
        "Ultimate ASI Loader", "GitHub", GitHubReleaseHosts, maxBytes: TrustedDownloadPolicy.AddonMaxBytes);

    /// <summary>Upstream RHI's own payload repository (RankFTW/rhi-repo releases): ShortFuse, DLSS Enabler, DLSS5 Feeder extras.</summary>
    public static readonly TrustedDownloadPolicy RhiRepository = new(
        "RHI repository release", "GitHub", GitHubReleaseHosts, maxBytes: PayloadArchiveMaxBytes);

    /// <summary>Universal MFG (RTX40MFG-Unlock): GitHub releases and their SHA256SUMS.txt.</summary>
    public static readonly TrustedDownloadPolicy UniversalMfg = new(
        "Universal MFG Unlocker", "GitHub", GitHubReleaseHosts, maxBytes: TrustedDownloadPolicy.AddonMaxBytes);

    /// <summary>DLSSG 20/30 unlock (#261): the release package of sdli1995/dlssg_for_sm86 (about 90 MB since 0.4.2).</summary>
    public static readonly TrustedDownloadPolicy Dlssg2030 = new(
        "DLSSG 20/30 unlock", "GitHub", GitHubReleaseHosts, maxBytes: PayloadArchiveMaxBytes);

    /// <summary>dgVoodoo2: GitHub releases of dege-diosg/dgVoodoo2.</summary>
    public static readonly TrustedDownloadPolicy DgVoodoo = new(
        "dgVoodoo2", "GitHub", GitHubReleaseHosts, maxBytes: TrustedDownloadPolicy.AddonMaxBytes);

    /// <summary>
    /// DLSS5 Feeder: its GitHub release, the shader file at the release tag (raw.githubusercontent.com) and the
    /// branch archives it needs (codeload.github.com, where github.com archive links redirect).
    /// </summary>
    public static readonly TrustedDownloadPolicy Dlss5Feeder = new(
        "DLSS5 Feeder", "GitHub", [.. GitHubReleaseHosts, "raw.githubusercontent.com", "codeload.github.com"], maxBytes: PayloadArchiveMaxBytes);

    /// <summary>
    /// ReShade shader packs (built-in catalogue and the upstream manifest's <c>shaderPacks</c>): GitHub releases and
    /// branch archives (codeload.github.com) and GitLab archives, which upstream 2.8.5's manifest uses (UltraShade).
    /// </summary>
    public static readonly TrustedDownloadPolicy ShaderPacks = new(
        "ReShade shader pack", "GitHub or GitLab", [.. GitHubReleaseHosts, "codeload.github.com", "gitlab.com"], maxBytes: PayloadArchiveMaxBytes);

    /// <summary>
    /// #265: a shader pack the upstream manifest links on Patreon (2.9.4: "Zenteon+ Shaders by Zenteon", a free file, no
    /// login): <c>https://www.patreon.com/file?h=…&amp;m=…</c> only (path <c>/file</c>), which redirects (302) to a signed
    /// link on Patreon's file servers (<c>c&lt;digits&gt;.patreonusercontent.com</c>, the only redirect target allowed),
    /// HTTPS, 64 MiB. Downloaded with every redirect checked, no cookies and no token
    /// (<see cref="TrustedDownload.DownloadCheckingEachHopAsync"/>).
    /// </summary>
    public static readonly TrustedDownloadPolicy ShaderPackPatreon = new(
        "ReShade shader pack (Patreon)", "Patreon file links and Patreon's file servers", ["www.patreon.com"],
        maxBytes: 64L * 1024 * 1024, hostPatterns: [@"c[0-9]{1,4}\.patreonusercontent\.com"])
    {
        HostPaths = new Dictionary<string, IReadOnlyCollection<string>> { ["www.patreon.com"] = ["/file"] }
    };

    /// <summary>
    /// Upstream RHI's Engine.ini templates (<c>engineIniFiles</c>): text files in RankFTW/rhi-repo served by
    /// raw.githubusercontent.com, capped like the template parser (256 KiB).
    /// </summary>
    public static readonly TrustedDownloadPolicy EngineIniTemplates = new(
        "Engine.ini template", "GitHub", ["raw.githubusercontent.com"], maxBytes: 256L * 1024);

    // w3/sync rows
    /// <summary>
    /// OptiScaler F5 DLSSNR (#157): janblade's fork, GitHub releases only (checked 2026-10-14: github.com redirects the
    /// asset to release-assets.githubusercontent.com).
    /// </summary>
    public static readonly TrustedDownloadPolicy OptiScalerF5 = new(
        "OptiScaler F5 DLSSNR", "GitHub", GitHubReleaseHosts, maxBytes: PayloadArchiveMaxBytes);
    // w3/journal rows
    // w3/scan rows
    // w3/parity rows
    /// <summary>Nexus Mods API (key check, mod file lists, download links; #99): api.nexusmods.com only, metadata cap.</summary>
    public static readonly TrustedDownloadPolicy NexusApi = new(
        "Nexus Mods API", "api.nexusmods.com", ["api.nexusmods.com"], maxBytes: TrustedDownload.MetadataMaxBytes);

    /// <summary>
    /// Files from Nexus Mods download links (#99, a confirmed nxm:// link): Nexus's file CDN, one label under
    /// nexus-cdn.com (supporter-files, cf-files, premium mirrors). Capped at 1 GiB; RHI only installs add-ons and Luma
    /// packages from them, through the existing confirmed import/install paths.
    /// </summary>
    public static readonly TrustedDownloadPolicy NexusFiles = new(
        "Nexus Mods file", "Nexus Mods' file servers (nexus-cdn.com)", [], ["nexus-cdn.com"], maxBytes: 1024L * 1024 * 1024);

    /// <summary>HSF (#277): Capt-Hunter/HSF GitHub releases (a ~6 MB zip; GitHub's published digest is checked).</summary>
    public static readonly TrustedDownloadPolicy Hsf = new(
        "HSF", "GitHub", GitHubReleaseHosts, maxBytes: 128L * 1024 * 1024);

    /// <summary>
    /// Gyro4All (#365): gfgerard/Gyro4All GitHub releases — the zip for the game's bitness and the release's SHA256SUMS.txt,
    /// which must list the zip's hash (checked before anything is placed).
    /// </summary>
    public static readonly TrustedDownloadPolicy Gyro4All = new(
        "Gyro4All", "GitHub", GitHubReleaseHosts, maxBytes: 64L * 1024 * 1024);

    /// <summary>
    /// #362 (Universal MFG Unlocker 1.7.1 RTX Hair): Microsoft's DirectX Shader Compiler release zip (microsoft/DirectXShaderCompiler,
    /// dxc_*.zip, about 32 MB), checked against the SHA-256 digest GitHub publishes for it; a release without one is refused.
    /// </summary>
    public static readonly TrustedDownloadPolicy DirectXShaderCompiler = new(
        "DirectX Shader Compiler", "GitHub", GitHubReleaseHosts, maxBytes: 96L * 1024 * 1024);

    /// <summary>NR Cost Scaler (#96): xenmods/DLSSNR-Cost-Scaler GitHub releases (a small zip; its published digest is checked).</summary>
    public static readonly TrustedDownloadPolicy NrCostScaler = new(
        "NR Cost Scaler", "GitHub", GitHubReleaseHosts, maxBytes: TrustedDownloadPolicy.AddonMaxBytes);

    // w3/vmsplit rows
    // w3/dllnames rows
    /// <summary>OptiPatcher (#98): the optiscaler/OptiPatcher rolling release's single .asi (GitHub's digest is checked).</summary>
    public static readonly TrustedDownloadPolicy OptiPatcher = new(
        "OptiPatcher", "GitHub", GitHubReleaseHosts, maxBytes: TrustedDownloadPolicy.AddonMaxBytes);

    // w4/smalls rows
    /// <summary>
    /// Nexus Mods' public game list (#174, upstream's games.json: which games have a Nexus page; no account): the
    /// data.nexusmods.com file host only, metadata cap.
    /// </summary>
    public static readonly TrustedDownloadPolicy NexusGameList = new(
        "Nexus Mods game list", "data.nexusmods.com", ["data.nexusmods.com"], maxBytes: TrustedDownload.MetadataMaxBytes);

    /// <summary>RTX Encore (#158): SilyNoMeta/rtx-encore GitHub releases (a ~120 MB zip; GitHub's digest and SHA256SUMS are checked).</summary>
    public static readonly TrustedDownloadPolicy RtxEncore = new(
        "RTX Encore", "GitHub", GitHubReleaseHosts, maxBytes: PayloadArchiveMaxBytes);

    // w5/update-policy rows
    // w5/catalogue-info rows
    /// <summary>#183: the Ultra+ game list (theultraplace.com/games/, a web page read for its game links), small cap.</summary>
    public static readonly TrustedDownloadPolicy UltraPlusGameList = new(
        "Ultra+ game list", "theultraplace.com", ["theultraplace.com", "www.theultraplace.com"], maxBytes: 4L * 1024 * 1024);

    /// <summary>
    /// w15/overlay (#404, upstream UltraPlusData): Ultra+ Manager's display data for the overlay's Ultra+ settings (names,
    /// descriptions, categories, costs), four JSON files from its GitLab repository; fetched only with unlock_extra.txt.
    /// </summary>
    /// Fix round 1 (C13): only those four exact paths on gitlab.com, as <see cref="ShaderPackPatreon"/> limits Patreon's.
    public static readonly TrustedDownloadPolicy UltraPlusManagerData = new(
        "Ultra+ Manager data", "gitlab.com", ["gitlab.com"], maxBytes: 2L * 1024 * 1024)
    {
        HostPaths = new Dictionary<string, IReadOnlyCollection<string>>
        {
            ["gitlab.com"] = UltraPlus.UltraPlusData.Files.Select(f => UltraPlus.UltraPlusData.BasePath + f).ToArray(),
        }
    };

    /// <summary>#183: Lyall's ultrawide fixes (Codeberg's public repository list API), small cap.</summary>
    public static readonly TrustedDownloadPolicy UltrawideFixList = new(
        "Ultrawide fix list", "codeberg.org", ["codeberg.org"], maxBytes: 4L * 1024 * 1024);

    /// <summary>
    /// #183/#184: community game lists kept as README files on GitHub (RoseTheFlower's and p1xel8ted's ultrawide fixes,
    /// the HDR Gaming Database): raw.githubusercontent.com only, small cap.
    /// </summary>
    public static readonly TrustedDownloadPolicy CommunityGameList = new(
        "Community game list", "raw.githubusercontent.com", ["raw.githubusercontent.com"], maxBytes: 4L * 1024 * 1024);

    /// <summary>
    /// #328 (upstream 2.9.6.7): RHI Linux's language files and their list, src/RHI.Desktop/Languages on our repo's
    /// GitHub main: raw.githubusercontent.com only, 8 MiB as upstream's cap.
    /// </summary>
    public static readonly TrustedDownloadPolicy LanguageFiles = new(
        "Language file", "raw.githubusercontent.com", ["raw.githubusercontent.com"], maxBytes: 8L * 1024 * 1024);

    /// <summary>#183: Steam store search (a game's Steam AppID for its PCGamingWiki page): store.steampowered.com only.</summary>
    public static readonly TrustedDownloadPolicy SteamStoreSearch = new(
        "Steam store search", "store.steampowered.com", ["store.steampowered.com"], maxBytes: 1L * 1024 * 1024);

    /// <summary>#184: the OptiScaler wiki's compatibility pages (GitHub wiki HTML, read as text): github.com only, 8 MB cap.</summary>
    public static readonly TrustedDownloadPolicy OptiScalerWiki = new(
        "OptiScaler wiki", "github.com", ["github.com"], maxBytes: 8L * 1024 * 1024);

    /// <summary>
    /// #184: component change logs and RHI's game databases for the ⓘ dialogs (ReLimiter's and Display Commander's
    /// CHANGELOG.md, RenoDXdb-unreal.json): raw.githubusercontent.com only, small cap.
    /// </summary>
    public static readonly TrustedDownloadPolicy ComponentNotes = new(
        "Component notes", "raw.githubusercontent.com", ["raw.githubusercontent.com"], maxBytes: 4L * 1024 * 1024);

    /// <summary>
    /// #374: NVIDIA's newest Linux driver version (<c>download.nvidia.com/XFree86/Linux-x86_64/latest.txt</c>, one line,
    /// anonymous): download.nvidia.com only, 4 KiB. Read, never installed from.
    /// </summary>
    public static readonly TrustedDownloadPolicy NvidiaLinuxDriverVersion = new(
        "NVIDIA Linux driver version", "download.nvidia.com", ["download.nvidia.com"], maxBytes: 4L * 1024);
    // w5/ini-presets rows
    // w5/shell-launch rows
    // w5/reshade-core rows
    /// <summary>
    /// The Khronos Vulkan loader for ReShade's Vulkan layer (#92): LunarG's Vulkan runtime components zip from
    /// sdk.lunarg.com and its version list from vulkan.lunarg.com (~18 MB; LunarG publishes no digest).
    /// </summary>
    public static readonly TrustedDownloadPolicy LunarGVulkanRuntime = new(
        "Vulkan runtime", "LunarG", ["sdk.lunarg.com", "vulkan.lunarg.com"], maxBytes: 128L * 1024 * 1024);

    // w7/smalls rows
    // w7/reshade rows
    // w7/shader-sets rows
    // w7/nvapi-launch rows
    // w7/dxvk-hdr rows
    /// <summary>
    /// #200 DX9 HDR: EndlesslyFlowering/dxvk GitHub releases (one ~6 MB .7z per release; GitHub's published digest is
    /// checked). The asset link must also sit under that repository's release path (DxvkHdrDeploymentService).
    /// </summary>
    public static readonly TrustedDownloadPolicy DxvkHdr = new(
        "DXVK HDR", "GitHub", GitHubReleaseHosts, maxBytes: 128L * 1024 * 1024);
    // w14/nr rows
    /// <summary>#274: GITC Uplift (ghostinthecamera/GITC-Uplift) GitHub releases: the zip is checked against GitHub's digest and the release's SHA256SUMS.txt.</summary>
    public static readonly TrustedDownloadPolicy GitcUplift = new(
        "GITC Uplift", "GitHub", GitHubReleaseHosts, maxBytes: 64L * 1024 * 1024);
    /// <summary>#274/#277: iMMERSE Launchpad, from the martymcmodding/iMMERSE branch archive (codeload.github.com; no digest is published).</summary>
    public static readonly TrustedDownloadPolicy ImmerseLaunchpad = new(
        "iMMERSE Launchpad", "GitHub", [.. GitHubReleaseHosts, "codeload.github.com"], maxBytes: 64L * 1024 * 1024);
    // w15/experimental rows
    /// <summary>
    /// #367: the Experimental section's ReShade add-ons from their GitHub releases (Skynizz/URTI's URTI.zip,
    /// FlibbertigibbetLollygagger's CRCGI zip): GitHub's published digest is checked when there is one.
    /// </summary>
    public static readonly TrustedDownloadPolicy ExperimentalAddons = new(
        "Experimental add-on", "GitHub", GitHubReleaseHosts, maxBytes: 64L * 1024 * 1024);
    // w14/extras-fg rows
    /// <summary>
    /// Intel's XeSS SDK files for the frame-generation mods (Universal MFG Unlocker, MFG Unlock, RTX Encore; upstream's
    /// source): intel/xess at a pinned tag on raw.githubusercontent.com, each file checked against its pinned SHA-256.
    /// </summary>
    public static readonly TrustedDownloadPolicy IntelXess = new(
        "Intel XeSS", "raw.githubusercontent.com", ["raw.githubusercontent.com"], maxBytes: 128L * 1024 * 1024);
    /// <summary>#276: FoveatedDLSS5 (maximedgoulet), a build of the DLSS5 Tool add-on; each download is checked against the
    /// <c>renodx-dlss5.addon64.sha256</c> published beside it (fail-closed).</summary>
    public static readonly TrustedDownloadPolicy FoveatedDlss5 = new(
        "FoveatedDLSS5", "GitHub", GitHubReleaseHosts, maxBytes: TrustedDownloadPolicy.AddonMaxBytes);
    // w15/renodx-luma rows
    /// <summary>
    /// #357: AMD's FidelityFX SDK v2.4.0 FSR files for Batman: Arkham City's RenoDX mod (upstream's source): the three
    /// pinned paths of GPUOpen-LibrariesAndSDKs/FidelityFX-SDK at that tag on raw.githubusercontent.com, each file checked
    /// against its pinned SHA-256 (fail-closed), the DLLs as 64-bit Windows DLLs. 64 MiB (the upscaler is 55 MiB).
    /// </summary>
    public static readonly TrustedDownloadPolicy AmdFidelityFx = new(
        "AMD FidelityFX", "raw.githubusercontent.com (AMD's FidelityFX SDK)", ["raw.githubusercontent.com"], maxBytes: 64L * 1024 * 1024)
    {
        HostPaths = new Dictionary<string, IReadOnlyCollection<string>>
        {
            ["raw.githubusercontent.com"] = BatmanArkhamCitySetup.AmdFiles.Select(file => new Uri(file.Url).AbsolutePath).ToArray()
        }
    };
    // w14/optiscaler-2 rows
    /// <summary>
    /// #271 custom OptiScaler builds added from a link: the user's own choice of host (shown with a trust warning). HTTPS on
    /// the host the user pasted, or GitHub's release hosts its links redirect to; 512 MB cap; no digest exists. Each link
    /// gets its own policy (<see cref="OptiScalerCustomBuildFor"/>); this one names the source for the refusal text.
    /// </summary>
    public static readonly TrustedDownloadPolicy OptiScalerCustomBuild = new(
        "Custom OptiScaler build", "the link's own host or GitHub", GitHubReleaseHosts, maxBytes: PayloadArchiveMaxBytes);

    /// <summary>The policy for one custom-build link: its own host plus GitHub's release hosts (same name and refusal text).</summary>
    public static TrustedDownloadPolicy OptiScalerCustomBuildFor(Uri link)
        => OptiScalerCustomBuild with { AllowedHosts = [.. OptiScalerCustomBuild.AllowedHosts, link.IdnHost.TrimEnd('.').ToLowerInvariant()] };

    /// <summary>#272 ANR FG: Apex Compute's GitHub releases (its SHA256SUMS and GitHub's published digest are checked).</summary>
    public static readonly TrustedDownloadPolicy AnrFg = new(
        "ANR FG", "GitHub", GitHubReleaseHosts, maxBytes: PayloadArchiveMaxBytes);

    /// <summary>
    /// w14/layouts-b (#305): Spotlight's Steam artwork (banner and covers, upstream <c>SteamArtworkService</c>): Steam's image
    /// CDN hosts only, 16 MiB per image (real ones are well under 2 MiB).
    /// </summary>
    public static readonly TrustedDownloadPolicy SteamArtwork = new(
        "Steam artwork", "Steam's image servers",
        ["cdn.cloudflare.steamstatic.com", "shared.akamai.steamstatic.com", "cdn.akamai.steamstatic.com", "shared.cloudflare.steamstatic.com",
         "shared.fastly.steamstatic.com", "steamcdn-a.akamaihd.net"],
        maxBytes: 16L * 1024 * 1024);

    /// <summary>
    /// w14/layouts-b (#305, #307): Steam's public Web API, no key (IStoreBrowseService for hashed artwork paths,
    /// ISteamUserStats' global achievement percentages): api.steampowered.com only, 4 MiB.
    /// </summary>
    public static readonly TrustedDownloadPolicy SteamWebApi = new(
        "Steam Web API", "api.steampowered.com", ["api.steampowered.com"], maxBytes: 4L * 1024 * 1024);

    /// <summary>w14/layouts-b (#305, upstream 2.9.5 beta <c>SteamGridDbService</c>): SteamGridDB's API, www.steamgriddb.com only, 4 MiB.</summary>
    public static readonly TrustedDownloadPolicy SteamGridDbApi = new(
        "SteamGridDB API", "www.steamgriddb.com", ["www.steamgriddb.com"], maxBytes: 4L * 1024 * 1024);

    /// <summary>w14/layouts-b (#305): SteamGridDB's images (thumbnails and full covers / banners): its CDN only, 32 MiB.</summary>
    public static readonly TrustedDownloadPolicy SteamGridDbImages = new(
        "SteamGridDB image", "SteamGridDB's image servers", ["cdn2.steamgriddb.com", "cdn.steamgriddb.com"], maxBytes: 32L * 1024 * 1024);

    /// <summary>
    /// w15/spotlight (#338, upstream 2.9.6.10 TimeToBeatService): upstream's <c>database/time_to_beat.json</c> (IGDB averages):
    /// raw.githubusercontent.com only, 8 MiB (the file is about 650 KB). Data, parsed before use; never run or placed in a game.
    /// </summary>
    public static readonly TrustedDownloadPolicy TimeToBeatData = new(
        "Time to beat data", "raw.githubusercontent.com", ["raw.githubusercontent.com"], maxBytes: 8L * 1024 * 1024);

    /// <summary>
    /// w15/spotlight (#338, upstream 2.9.6.10 SteamGameInfoService): Steam's public store pages for a game's details, reviews and
    /// the AppID search (store.steampowered.com, no key, no cookies), 4 MiB. The news (GetNewsForApp) uses <see cref="SteamWebApi"/>.
    /// </summary>
    public static readonly TrustedDownloadPolicy SteamStoreInfo = new(
        "Steam store details", "store.steampowered.com", ["store.steampowered.com"], maxBytes: 4L * 1024 * 1024);


    /// <summary>Every policy above plus the core ones, for the localisation contract test.</summary>
    public static IReadOnlyList<TrustedDownloadPolicy> All { get; } =
    [
        GitHubApi, ReShadeSetup, ReShadeNightly, GitHubAddonRelease, OptiScaler, Luma, REFramework, UltimateAsiLoader,
        RhiRepository, UniversalMfg, Dlssg2030, DgVoodoo, Dlss5Feeder, ShaderPacks, EngineIniTemplates,
        TrustedDownloadPolicy.GitHubReleases, TrustedDownloadPolicy.GitHub, TrustedDownloadPolicy.RenoDxAddons, TrustedDownloadPolicy.ReShadeAddons,
        // w3/sync rows
        OptiScalerF5,
        // w3/journal rows
        // w3/scan rows
        // w3/parity rows
        NexusApi, NexusFiles, NrCostScaler,
        // w3/vmsplit rows
        // w3/dllnames rows
        OptiPatcher,
        // w4/smalls rows
        NexusGameList,
        RtxEncore,
        // w5/update-policy rows
        // w5/catalogue-info rows
        UltraPlusGameList, UltrawideFixList, CommunityGameList, SteamStoreSearch, OptiScalerWiki, ComponentNotes,
        LanguageFiles, // w15/i18n (#328)
        UltraPlusManagerData, // w15/overlay (#404)
        NvidiaLinuxDriverVersion, // w15/driver-displays (#374)
        // w5/ini-presets rows
        // w5/shell-launch rows
        // w5/reshade-core rows
        LunarGVulkanRuntime,
        // w7/smalls rows
        // w7/reshade rows
        // w7/shader-sets rows
        // w7/nvapi-launch rows
        // w7/dxvk-hdr rows
        DxvkHdr,
        // w14/extras-addons rows
        Hsf,

        // w14/nr rows
        GitcUplift, ImmerseLaunchpad,
        // w14/extras-fg rows
        IntelXess,
        // w14/nr-2 rows
        FoveatedDlss5,
        // w14/optiscaler-2 rows
        OptiScalerCustomBuild, AnrFg,
        // w14/layouts-b rows
        SteamArtwork, SteamWebApi, SteamGridDbApi, SteamGridDbImages,
        // w14 last fixes
        ShaderPackPatreon,
        // w15/spotlight rows
        TimeToBeatData, SteamStoreInfo,
        // w15/experimental rows
        ExperimentalAddons,
        // w15/renodx-luma rows
        AmdFidelityFx,
    ];
}
