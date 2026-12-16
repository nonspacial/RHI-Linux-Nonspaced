# Download trust: host policy and digest rule per source

Every payload RHI Linux downloads goes through `RHI.Core.Deployment.TrustedDownload` with a named
`TrustedDownloadPolicy` (`RHI.Platform.Linux.Deployment.DownloadSources`, plus the core policies for RenoDX, ReShade
add-ons and DLSS). A policy allows HTTPS on the default port to its listed hosts only, and is checked on the link and
on the final link after redirects; it also caps the size. Cached payloads are reused only through `CacheStamp`
(source URL, version, published digest and the SHA-256 of what was stored, re-hashed on every reuse).

**Digest rule (#26).** Upstream RHI 2.8.5 verifies no digest anywhere. RHI Linux:

- verifies a digest whenever the publisher announces one; a mismatch is refused and nothing is placed or stamped;
- without one, follows upstream and accepts the payload on HTTPS + host policy (**fail-open**), but records its
  SHA-256 in the cache stamp and writes one `download-integrity` line to `rhi.log`;
- names every download a deployment record is made from in that record, the same way in every service
  (`VerifiedDownload.Record`): `Download.Sha256` and `Download.Integrity` (`published-digest` / `recorded-only`) for the
  main payload, `Download.<part>.Sha256` / `Download.<part>.Integrity` for each further one (Luma and the Feeder:
  `dgVoodoo`; the Feeder: `Consumer` (RenoDX DLSS5), `Lumenite`, `ReShadeHeaders`, `FeederShader` (raw fallback);
  RTX 20 FG Unlock: `Ini`; OptiScaler's FG stack: `DlssEnabler`; OptiScaler's OptiPatcher: `OptiPatcher`; RTX Encore: `NeuralRendering`; ReShade's Vulkan layer: `VulkanLoader`). The SHA-256 is that of the verified cache entry the
  deployment came from: the downloaded file, or, where RHI keeps only the file it extracted from the download
  (UAL, ShortFuse, DLSS Enabler, Universal MFG), that file. An update rewrites the keys; a local package (Luma, Deep
  Fried Chicken) is not a download and has none. Streamline and `nvngx_*` DLLs from the DLSS manifest are outside
  these policies and are not named;
- is **fail-closed** only where the fork already was and the publisher always ships an authority: Universal MFG and
  RTX Encore refuse a release with neither a GitHub digest nor a SHA256SUMS file, and check both when present.

| Source | Policy (`DownloadSources.*`) | Hosts | Digest authority | Without one |
|---|---|---|---|---|
| ReShade stable/legacy setup | `ReShadeSetup` | reshade.me | none published; upstream pins none | fail-open, SHA-256 stamped |
| ReShade nightly | `ReShadeNightly` | nightly.link, `productionresultssa<n>.blob.core.windows.net` | GitHub Actions artifact `digest` (API) for the newest successful `build.yml` run that crosire/reshade built from its own `main` on a `push` or `schedule` event (as nightly.link's branch link chooses; pull-request runs, including a fork's branch named `main`, are never used); the zip is fetched by that run's nightly.link URL | API unavailable: upstream's branch link, fail-open, never reused, identity = zip SHA-256 |
| GitHub API metadata | `GitHubApi` | api.github.com | n/a (16 MiB cap; ETag revalidation, #35) | n/a |
| ReLimiter, Display Commander, other GitHub add-ons | `GitHubAddonRelease` | GitHub release hosts | GitHub asset `digest` | fail-open |
| OptiScaler (stable, nightly, DLSS-NR) | `OptiScaler` | GitHub release hosts | GitHub asset `digest` | fail-open |
| OptiPatcher (rolling release, #98) | `OptiPatcher` | GitHub release hosts, 256 MiB | GitHub asset `digest`; cached per build commit, must be a 64-bit PE | fail-open |
| Luma Framework | `Luma` | GitHub release hosts (Filoppi namespace checked separately) | GitHub asset `digest` | fail-open; catalogue links without a version are fetched every time |
| REFramework | `REFramework` | GitHub release hosts | GitHub asset `digest` | fail-open |
| Ultimate ASI Loader | `UltimateAsiLoader` | GitHub release hosts | GitHub asset `digest` | fail-open |
| HSF (#277, Capt-Hunter/HSF) | `Hsf` | GitHub release hosts, 128 MiB | GitHub asset `digest` (published for every release since 0.9.8); the zip must hold the add-ons, HSF.ini, HSF.fx and HSF_streamline's Streamline, DLSS-G and helper files | fail-open |
| iMMERSE Launchpad for HSF (#277) | `ImmerseLaunchpad` | GitHub release hosts, codeload.github.com, 64 MiB | none (branch archive); only Launchpad's effect, includes and texture are taken from it (the same download and shared tree as the iMMERSE Launchpad row below) | fail-open |
| ShortFuse, DLSS Enabler, RenoDX DLSS5 consumer, DLSS5 Tool (#317) (RankFTW/rhi-repo) | `RhiRepository` | GitHub release hosts | GitHub asset `digest`; DLSS5 Tool: exactly one `renodx-dlss5.addon64` in the zip, a 64-bit PE, cached per version with a download stamp | fail-open |
| FoveatedDLSS5 (#276, maximedgoulet; the DLSS5 Tool's Foveated build) | `FoveatedDlss5` | GitHub release hosts, 256 MiB | the `renodx-dlss5.addon64.sha256` published beside the add-on (read on every resolve; the add-on must match it, and GitHub's asset `digest` too when there is one); releases without the `.sha256` are not offered; a 64-bit PE | **fail-closed** (release left out / download refused) |
| Universal MFG (RTX40MFG-Unlock) | `UniversalMfg` | GitHub release hosts | GitHub asset `digest` and/or `SHA256SUMS.txt` | **fail-closed** (release refused) |
| RTX Encore (#158) | `RtxEncore` | GitHub release hosts, 512 MiB | GitHub asset `digest` and/or `SHA256SUMS`; the DLL must carry RTX Encore's version resource. Its optional `nvngx_dlssnr.dll` (record part `NeuralRendering`) comes from the DLSS manifest and must match a pinned SHA-256 (NVIDIA 310.8.0) | **fail-closed** (release refused) |
| Intel XeSS SDK files (w14/extras-fg: Universal MFG Unlocker, MFG Unlock, RTX Encore) | `IntelXess` | raw.githubusercontent.com, 128 MiB | none published by Intel; RHI pins the SHA-256 of each file at SDK tag `v3.0.2` (`libxess.dll`, `libxess_fg.dll`, `libxell.dll`, `LICENSE.txt`; upstream pins them for RTX Encore only), and the DLLs must be 64-bit PEs. Each component records the files it placed in its record (`<prefix>.IntelXess`) | **fail-closed** (a file that does not match its pin is refused) |
| Vulkan runtime (Khronos loader for ReShade's Vulkan layer, #92) | `LunarGVulkanRuntime` | sdk.lunarg.com (zip), vulkan.lunarg.com (version list), 128 MiB | none published; the extracted `vulkan-1.dll` must be a PE of the game's bitness whose version resource says "Vulkan Loader" (record part `VulkanLoader`) | fail-open, SHA-256 stamped |
| Nexus Mods game list (#174, card menu's Nexus page) | `NexusGameList` | data.nexusmods.com, 16 MiB | none (metadata, parsed before use; 24 h cache, last good copy kept) | n/a (nothing is installed from it) |
| DLSSG 20/30 unlock | `Dlssg2030` | raw.githubusercontent.com | git blob id from the contents API at the resolved commit (#41) | refused if GitHub reports no blob id |
| dgVoodoo2 | `DgVoodoo` | GitHub release hosts | GitHub asset `digest`; manifest links carry none | fail-open |
| DLSS5 Feeder (release zip, tagged shader, branch archives) | `Dlss5Feeder` | GitHub release hosts, raw.githubusercontent.com, codeload.github.com | GitHub asset `digest` for the release zip; branch archives have none | fail-open; branch archives are fetched per install |
| ReShade shader packs | `ShaderPacks` | GitHub release hosts, codeload.github.com, gitlab.com (upstream manifest's UltraShade) | none for branch archives | fail-open |
| ReShade shader packs on Patreon (#265, upstream manifest's Zenteon+) | `ShaderPackPatreon` | `www.patreon.com` path `/file` only, redirecting to `c<digits>.patreonusercontent.com`; 64 MiB | none published (a free post file); each redirect checked before it is followed (at most 3), no cookies or tokens sent, the signed query string never logged; the link is the version | fail-open, SHA-256 stamped |
| Upstream Engine.ini templates (`engineIniFiles`, RenoDX installs) | `EngineIniTemplates` | raw.githubusercontent.com, 256 KiB | none (text template, parsed before use; last-known-good cache when unreachable) | fail-open |
| UI language files and their list (#328, `LanguageUpdateService`) | `LanguageFiles` | raw.githubusercontent.com (`nonspacial/RHI-Linux-Nonspaced` main, `src/RHI.Desktop/Languages/`), 8 MiB, the final URL after redirects too | none (text, never executed). The list is refused whole if any entry isn't a language code; a language file needs `_language` and at least one translation for a string RHI has, and loses every entry whose `{0}` placeholders differ from the English before it is saved. ETag revalidation; the files built into RHI underneath | the last good copy is kept (a failed, oversized, off-host or unusable download replaces nothing and removes nothing) |
| NVIDIA's newest Linux driver version (#374, Settings › Driver Settings › Driver updates) | `NvidiaLinuxDriverVersion` | download.nvidia.com, 4 KiB | none (one line, `latest.txt`; parsed as a version before use; nothing is installed from it) | n/a |
| Universal UE DOF Fix | core `GitHub` | GitHub release hosts, raw.githubusercontent.com | GitHub asset `digest`; a manifest `ueDofFix` override names another file, so the digest does not apply | fail-open |
| RenoDX add-ons | core `RenoDxAddons` | GitHub, `<author>.github.io`, renodx.com | none (snapshots are rebuilt in place) | fail-open; ETag/Last-Modified/size stamp for update checks; when a link cannot be reached, the same file's other links are tried in order, each under this policy (`RenoDxDownloadFallback`, #268/#287); the generic Unity link may be moved by the manifest's `componentUrls.unity64`/`unity32`, only to a link this policy allows |
| OptiScaler pinned releases (#270: Stable, DLSS NR, F5 by tag) | `OptiScaler` / `OptiScalerF5`, release list and tag lookup through `GitHubApi` | GitHub release hosts, 512 MiB | GitHub asset `digest`; tags limited to letters, digits and `. _ + -` before RHI asks for them | fail-open, cached and stamped per tag |
| OptiScaler recommended forks (#271: upstream manifest `osForks`; Venom, NR PreSR MFG, Feeder NR, OpenNR built in as the fallback) | `OptiScaler`, release list and tag lookup through `GitHubApi` | GitHub release hosts, 512 MiB; the asset link must be under `https://github.com/<fork repo>/releases/download/`; the manifest's repository must be a GitHub `owner/name` | GitHub asset `digest` | fail-open, cached and stamped per tag |
| Custom OptiScaler builds from a link (#271, Settings › Custom OptiScaler builds) | `OptiScalerCustomBuild` (one policy per link: `OptiScalerCustomBuildFor`) | HTTPS on the host of the link the user pasted, or the GitHub release hosts its link redirects to; 512 MB | none exists; the user's own choice, shown with a trust warning. A web page instead of a file is refused; OptiScaler.dll must be a Windows DLL; archives go through the host extractor's limits | the copy in RHI's data folder; never updated |
| ANR FG (#272, the OptiScaler ANR FG preset: apex-compute/ANR's newest release, `*-addon.zip` only) | `AnrFg` (zip and SHA256SUMS.txt), release lookup through `GitHubApi` | GitHub release hosts, 512 MiB; every asset link must be under `https://github.com/apex-compute/ANR/releases/download/` | GitHub asset `digest` **and** the release's `SHA256SUMS.txt` line: at least one must exist, and they must agree with each other and the bytes | refused (Linux; upstream accepts a release without SHA256SUMS), cached and stamped per tag |
| Recommended OptiScaler presets (#269, upstream `optiscaler_presets.json`) | `ComponentNotes` | raw.githubusercontent.com, 64 KiB | none (settings data, parsed before use; nothing installed from it; last good copy cached, built-in copies otherwise) | n/a |
| GITC Uplift (#274) | `GitcUplift` | GitHub release hosts, 64 MiB | GitHub asset `digest` and the release's `SHA256SUMS.txt` (the zip, and each file taken out of it against its own line); releases with neither are not offered; the add-ons and helper must be PEs of their bitness | **fail-closed** (release left out) |
| DLSS 5 Neural Sliders (#369, speedlemur/dlss5-neural-sliders: the newest release from `api.github.com/repos/speedlemur/dlss5-neural-sliders/releases?per_page=1`, its `renodx-dlss5sliders.addon64` only) | `GitHubAddonRelease`, release lookup through `GitHubApi` | GitHub release hosts | GitHub asset `digest`; a 64-bit PE of at least 16 KiB, cached and stamped per release | fail-open |
| iMMERSE Launchpad (#274, shared with HSF #277) | `ImmerseLaunchpad` | GitHub release hosts, codeload.github.com, 64 MiB | none (the martymcmodding/iMMERSE `main` branch archive; only Launchpad, its `MartysMods` includes and its texture are taken; record part `Launchpad`) | fail-open, SHA-256 recorded; fetched per install |
| Spotlight Steam artwork (#305: banner `library_hero`, cover `library_600x900`, store-API hashed paths) and Steam achievement icons (#307) | `SteamArtwork` | cdn.cloudflare.steamstatic.com, shared.akamai.steamstatic.com, cdn.akamai.steamstatic.com, shared.cloudflare.steamstatic.com, shared.fastly.steamstatic.com, steamcdn-a.akamaihd.net; 16 MiB | none published; the answer must be `image/*` and start like a JPEG / PNG / WebP / GIF / BMP; downloaded only while Spotlight shows, a miss remembered 7 days; Steam's own `appcache/librarycache` copy is used first | n/a (pictures, never run or placed in a game folder) |
| Steam Web API metadata (#305 `IStoreBrowseService/GetItems` asset paths; #307 `GetGlobalAchievementPercentagesForApp` rarity; #338 the News card's `ISteamNews/GetNewsForApp`), no key | `SteamWebApi` | api.steampowered.com, 4 MiB | none (JSON, parsed before use; rarity cached a day, news an hour, older copies offline; after a 429 nothing is asked for 5 minutes) | n/a |
| SteamGridDB API (#305, Spotlight › Artwork; the user's own key, sent only here) | `SteamGridDbApi` | www.steamgriddb.com, 4 MiB | none (JSON, parsed; lists cached 24 h; images off SteamGridDB's servers are left out) | n/a |
| SteamGridDB images (#305 thumbnails and picked covers / banners; never sent the key) | `SteamGridDbImages` | cdn2.steamgriddb.com, cdn.steamgriddb.com; 32 MiB | none published; the bytes must start like an image; copied in as the game's custom art, or (#340) kept as the fill-in art of a game Steam has none for (a SteamGridDB miss remembered 7 days) | n/a |
| Time to beat data (#338, upstream's `database/time_to_beat.json`, IGDB players' averages) | `TimeToBeatData` | raw.githubusercontent.com (`RankFTW/RHI` main), 8 MiB, the final URL after redirects too | none (data, parsed before use; never run or placed in a game). Fetched at runtime as `pcgw_data.json` is: the copy in RHI's cache folder is used at once; once a day old it is revalidated with its ETag (a 304 counts as checked); a failed check is tried again after 30 minutes | the last good copy stays in use; nothing is saved from an oversized, off-host or unusable download |
| Steam store details (#338 About the game: `api/appdetails`, `appreviewhistogram`; the AppID search `api/storesearch` for games from other stores), no key, no cookies | `SteamStoreInfo` | store.steampowered.com, 4 MiB | none (JSON, parsed before use; details a week, a search miss a week; sends the AppID, or the game's title for the search, and RHI's language; its own client keeps no cookies) | n/a (text shown on the card) |
| RHI Linux's own update (#323: the release's AppImage or `.tar.gz` for this installation, this project's releases and pre-releases) | `GitHubReleases`, release list through `GitHubApi` | GitHub release hosts; the file link must be under `https://github.com/nonspacial/RHI-Linux-Nonspaced/releases/download/` | GitHub asset `digest`, which the release's `SHA256SUMS` must agree with when it lists the file; `SHA256SUMS` alone when there is no digest. The `.tar.gz` may hold only files and folders inside its own folder. Never a version older than the running one unless the user chose Back to stable; `.deb`/`.rpm` installs are never replaced | **fail-closed** (no checksum: nothing is downloaded; a mismatch or disagreement: deleted, nothing installed) |
| ReShade Addon Manager | core `ReShadeAddons` | GitHub, `<author>.github.io`, raw.githubusercontent.com (Addons.ini) | none checked | fail-open |

**Stalled downloads (#233).** Every body `TrustedDownload` reads (payloads and metadata) gives up when no byte arrives
for `TrustedDownload.IdleLimit` (60 s; each read has its own timer, so a slow but steady download still finishes) with
`DownloadStalledException` ("The download stopped: no data arrived for 60 seconds. Source: <policy name>"), a network
failure, never a Cancel: the temp file is removed and nothing is placed or stamped. GitHub API answers that
`GitHubConditionalCacheHandler` (below) reads inside `SendAsync` are read under the same limit (it holds at most 8 MiB +
1 byte; a longer answer is passed on whole and not cached). The Luma wiki page, the GitHub token check and Nexus Mods
API answers read under the same limit too. Not covered: the wait for the response headers, bounded by the client's
`HttpClient.Timeout` (app: 5 min; token check and Nexus Mods: 30 s), which on `TrustedDownload` paths and the Nexus Mods
client reads "The server took too long to answer: RHI stopped waiting after <timeout> seconds. Source: <policy name>" —
300 seconds on the app's client, "30 seconds. Source: Nexus Mods API" on the Nexus Mods client
(`DownloadTimedOutException`, EN + PT-BR; the Nexus Mods client's 15-s connect limit reads "Nexus Mods could not be
reached." instead); bodies read under a whole-body timeout token or buffered by `HttpClient`
(reshade.me, RenoDX catalogue, MOTD: its 5-min total) are listed in `UPSTREAM.md`. The limit is per gap, never a total
deadline: a server sending a byte every 59 s is not stopped by it (the manual Cancel works; a throughput floor is #235).

**Release lookups (#35, #244).** GitHub API GETs pass through `GitHubConditionalCacheHandler` on the app's `HttpClient`
(upstream's `GitHubETagCache`): answers are revalidated with `If-None-Match`/`If-Modified-Since`; a 304
(which costs no rate limit) returns the cached body; when GitHub refuses (403/429, or 5xx) an answer it confirmed
this session is served and, until an advertised rate-limit reset, not asked again. Since #244 the answers are kept
between launches in `~/.cache/rhi-linux/github-api-cache.json` (URL, Accept, validators, body, time GitHub last
confirmed it; never a header or token; 30-day expiry; at most 512 answers of up to 8 MiB) and a saved answer is used
only after GitHub confirms it (304) or while GitHub's advertised rate-limit window runs; any other error at the next
start reads as could not check. Overlapping identical lookups share one request, an answer GitHub confirmed is reused for 60 s
without asking, and every api.github.com request gives up after 30 s (`DownloadTimedOutException`, "… 30 seconds.
Source: GitHub API": could not check, never a Cancel). Requests carrying their own Authorization header, other
methods and payload hosts are never cached; payloads keep the app's 5-minute total and the idle limit. Since #324 a
`GitHubApiCompressionHandler` below the cache asks api.github.com (only) for gzip or Brotli and unpacks the answer
before the cache reads it, so the cache keeps plain JSON; payload hosts are never asked for compression, so release
files arrive byte for byte as published and their digests still apply.

**Archives (#37).** ZIP members are taken out only through `ReShadeArchiveExtractor.ExtractEntryAsync` (declared-size
cap, fixed mode, length + CRC-32, atomic rename). 7z/encrypted archives go through `ExternalArchiveRunner` (one
runner: time limit, process-tree kill, password on stdin) and are refused when anything extracted is a symbolic link.
