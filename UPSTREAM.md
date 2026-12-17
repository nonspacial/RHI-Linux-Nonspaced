# Upstream policy

RHI Linux targets functional parity with [RankFTW/RHI](https://github.com/RankFTW/RHI) for Windows games running through Wine and Proton.

The wizardkof RHI Linux v0.9.23.4-beta.1 release this fork started from was synchronized through the upstream RHI 2.7.5 line; this fork's release `2.9.6.10` is synchronized through the upstream RHI 2.9.6.10 release (tag `RHI-2.9.6.10`, commit `7df364e`), skipping the separate 2.9.5–2.9.6.9 releases (wave 15); release `2.9.4` was synchronized through the upstream RHI 2.9.4 release (tag `RHI-2.9.4`, commit `e8a8f85`), skipping the separate 2.8.9–2.9.3 releases (wave 14); release `2.8.8` was synchronized through the upstream RHI 2.8.8 release (tag `RHI-2.8.8`, commit `3689428`); its unpublished `2.8.8-beta.1` builds were synchronized through the v2.8.8 Beta notes, up to commit `c1076d3`. The notes below describe each ported feature and its Linux adaptation.

Functional parity is the goal; source-code or platform-implementation parity is not. When upstream provides a feature that can function under Wine/Proton, RHI Linux should expose the same capability and workflow, adapting the implementation where Linux requires it. A feature may remain unavailable when its required runtime behavior genuinely cannot function on the target Linux/Wine/Proton configuration.

Platform adaptations include:

- Avalonia instead of WinUI / Windows App SDK;
- Steam, Heroic, Lutris and standalone Wine discovery;
- Wine/Proton prefix registry handling and per-game DLL overrides;
- DXVK/VKD3D-Proton integration through the selected runner rather than Windows-native management;
- Windows driver APIs are adapted only where a functional Linux/Wine/Proton path exists;
- native Linux games are not targets for Windows DLL injection components.

RHI Linux remains a GPLv3 derivative of the upstream project.

## Parity notes (upstream 2.7.6–2.7.9)

### #10/#19 — Neural Rendering add-on versions, in-place swap and NR DLL version (2.7.6/2.7.9)

- Version lists (Feeder, DX11 Bridge, ShortFuse) are sorted newest first by version, then by rc number, so `rc10` lists above `rc5` and a stable release above any rc. ShortFuse "Latest" uses the same order; it previously fell back to GitHub's API order for every `-rcN` tag.
- Full Refresh re-fetches the NR version lists and the ShortFuse latest version. Linux had no 1-hour TTL; the lists were cached for the whole session.
- Update All and the background pass now include DLSS5 Feeder, DX11 Bridge and ShortFuse. With Latest selected they move to the newest release; a pinned tag is respected. Only the add-on file is replaced in place (Feeder: `dlss5-feed.addon64/.addon32`, plus `host64/dlss5-feed-host64.exe` on 32-bit games because it ships in the same archive). Upstream's `rhi_install.txt` ownership check has no Linux equivalent: Linux deployment records already own these files.
- The Feeder, DX11 Bridge and ShortFuse version dropdowns stay enabled while the add-on is installed. Changing one saves the pin and swaps only the add-on file in place; the record gets the new version and hash. If the swap fails, the file, record, pin and dropdown go back to the previous version. If the previous file itself cannot be put back, its `.rhi-swap-old` backup is kept beside it and the status line names it; the record still describes the previous file. ShortFuse is located through its record, so the ZZZ load-order name (`zzz_renodx-dlss.addon64`) is swapped in place and keeps its name.
- New per-game "NR DLL" dropdown (Latest + DLSS manifest NR versions). ShortFuse and DLSS5 Feeder Full install that `nvngx_dlssnr.dll` version; while either is installed, changing it swaps only that DLL in place. Their records keep owning the DLL, so removal still restores the original. A version no longer in the manifest falls back to the newest, as upstream does; the status line and record name the version actually installed.
- Linux deviations: Linux has three NR methods (no standalone DLSS5 Tool), so the "all four methods" note maps to ShortFuse and Feeder. The DX11 Bridge owns no NR DLL on Linux; a game's own `nvngx_dlssnr.dll` stays under the regular DLSS swap row. The Feeder's neural consumer (RenoDX DLSS5 / Deep Fried Chicken) has no separate version selector on Linux, so it is not swapped. Upstream skipped the swap for 32-bit Feeder; Linux swaps `dlss5-feed.addon32` and `host64/dlss5-feed-host64.exe` together from the same release archive.

### #11 — Available HDR mods, collapsed-section summaries, DLL-naming dropdowns (2.7.6)

- **Available HDR mods** (**Available mods** since #256). Toolbar button next to Quick start opens a searchable list of every game in the RenoDX and Luma catalogues (not only the library, as upstream), with ✓ / 🔨 (work in progress) / ✗ per mod and a link (RenoDX first, else Luma). Rows are joined by the normalised name both catalogues already use rather than upstream's exact name. Since #197 the RenoDX column holds every named mod of the RHI database, also those with only a Nexus Mods or Discord link (the row links there), and the games of upstream's UE-Extended database (`RenoDXdb-unreal.json`). Linux deviation: Luma rows have no Nexus fallback link (the Luma catalogue the installer uses has none). Only http(s) links are offered to the desktop opener. If one catalogue cannot be loaded the dialog says so and shows the other. Since upstream 2.8.8 (#256, #257, see the 2.8.8 release notes below) the dialog is **Available mods**: an Ultra+ column, Source engine games in the RenoDX column, every tick a link to that mod's page instead of the link column, per-mod counts and mod filters in the search box.
- **Collapsed-section summaries.** A collapsed section shows one line under its title: Managed components lists installed components with versions (upstream "Components"), Extras shows ASI Loader and ShortFuse with its version, Runtime shows a forced graphics API (`API: DX11`, upstream "Game Overrides"). The DLSS / Streamline header already shows its summary line at all times; ReShade profile has no upstream counterpart. Upstream's Neural Rendering section and RS channel / launch-argument overrides have no matching Linux section.
- **DLL-naming dropdowns: not ported.** No Linux deployment service consumes a DLL name override: ReShade picks its proxy from the graphics API (`dxgi.dll`, `d3d9.dll`, `opengl32.dll`, or `ReShade64.dll` beside OptiScaler), OptiScaler always deploys as `dxgi.dll`, and Display Commander is a ReShade add-on on Linux, not a proxy DLL. The manifest fields `ReShadeDllNameOverride` / `DisplayCommanderDllNameOverride` / `OptiScalerDllNameOverride` are parsed but unused. Offering a dropdown needs name-aware install, update, uninstall, Wine override and coexistence logic first; tracked on the ticket.

### #12 — PCGamingWiki single-file data (2.7.6/2.7.7)

- **PCGamingWiki data (upstream 2.7.6/2.7.7).** Graphics API and engine hints come from upstream's single `database/pcgw_data.json` (about 55k games) instead of per-game PCGW requests. Lookup order matches upstream: `name_overrides`, exact page title, Steam AppID, then straight/curly apostrophe and ™/®/© normalisation. The engine fills `EngineHint` only when the manifest and local detection found none; a PE-scan DirectX 9 result is corrected when PCGW lists only DX11/DX12/Vulkan (log and config evidence is never overridden). Linux decision: the file is **fetched at runtime, not bundled** in the AppImage (it changes several times a week and is about 5 MB). It is cached at `~/.cache/rhi-linux/pcgw_data.json`, used without a request for 12 hours, then revalidated with its ETag; failures fall back to the last good copy, then to the copy pinned at RHI 2.7.9. Games missing from the file still use the live PCGW page lookup, which is serialised at one request per second and pauses on 429/503 for the server's `Retry-After` (clamped to 10 s–15 min; 5 min after a timeout or network error), then resumes on its own. Not ported: PCGW config-file paths for Engine.ini placement (the Linux port never consumed them). The PCGW link on game cards came with #183 (card menu → Web pages).

### #13 — OptiScaler FG Nvngx Combo and RR Preset F (2.7.6)

- 2.7.6 OptiScaler: FG Nvngx override offers `Combo` (`[FrameGen] FGNvngxReplacement=Combo`) and the DLSS RR preset list adds Preset F. Deviation: Linux writes `[DLSSD] RenderPresetForAll=6` for F, following OptiScaler's documented numbering (0 = Default, 1 = A); upstream writes `5`, which OptiScaler reads as E.

### #14 — RenoDX Unity add-on URL and download cache (2.7.6)

- 2.7.6 RenoDX Unity add-on: any `renodx-unityengine.addon64/32` URL (manifest, RHI database or wiki, including the old `notvoosh.github.io` Pages links) is resolved to the `NotVoosh/renodx-unity` GitHub Releases snapshot. Downloads are cached in `~/.cache/rhi-linux/renodx/` and reused while the remote matches (upstream 2.7.9 rule: a failed HEAD or a server sending no validators keeps the cache). Linux addition: a `.source` sidecar ties each cached file to its URL and to the ETag/Last-Modified/size it was served with, so a same-named add-on from another repository, or a same-size snapshot rebuild, is never served from cache (#107; upstream compares size only). A URL-only sidecar from an older build is refreshed once. Host allow-listing for catalogue URLs remains DEP-06.

### #15 — Unity per-game INI settings from the RHI database (2.7.9)

- Ported. `RenoDXdb-unity.json` is fetched from the URL upstream reads (`RankFTW/rhi-repo` `main`, `database/`), HTTPS on `raw.githubusercontent.com` only. Upstream keeps an in-memory ETag per session; Linux keeps the parsed file for 1 hour in memory, stores the last good copy and its ETag at `~/.cache/rhi-linux/renodx/RenoDXdb-unity.json` and revalidates with `If-None-Match`. If the live file fails, the cached copy is used, then the copy pinned at RHI 2.7.9. A database failure never blocks the add-on install.
- When RenoDX is installed or updated on a Unity game (engine hint says Unity, or `UnityPlayer.dll` is present, which is how upstream sets that hint), the game's `Upgrades` keys are written to `[renodx]` in its ReShade.ini. The game is looked up by name, ignoring case, then with ™/®/© removed. Token parsing is upstream's: `Output Size`/`Output Ratio`/`Any Size` become 1/2/3, `0`/`1`/`2` are kept as written, and a key with no value is written empty. Upstream writes the database keys before the manifest `renodxIniOverrides`, so the manifest wins on a shared key. Nothing is written when the game has no ReShade.ini.
- Linux deviations: the keys go through the same ownership state as the manifest overrides, unlike upstream, which force-writes them every time. A key the user changes after install is kept on update. A key first applied on a later update replaces the current value until removal: on games where RenoDX was installed before this port, the database keys are new to the ownership state on their first update, so a value the user set by hand earlier (e.g. `Use_Swapchain_Proxy=0`) is overwritten, as upstream's force-write and the manifest overrides do; it is recorded as the previous value and put back when RenoDX is removed. Remove puts back each value RHI replaced and deletes the keys it added. Keys that are not plain `[A-Za-z0-9_]` names are dropped, so the remote file cannot inject INI lines. Not ported in this ticket: upstream's empty Unity placeholder keys, the Unity keys in the RenoDX ⚙ compatibility settings (Swapchain Proxy/Encoding, Tonemap/Scaling Offset and so on), Unity `Comments` in the info dialog, the Unity status icons and the Available HDR Mods rows.

### #16 — Control Ultimate Edition RR automation (2.7.9)

- Installing RenoDX on Control Ultimate Edition first shows upstream's confirmation (not an HDR mod; the two RR strategies; DLSS, RT and SSAO must be on — that line is from upstream 2.8.1, `e10099f`). When the catalogue resolves `renodx-control-rr.addon64`, the install then puts the newest DLSS manifest `nvngx_dlss.dll` and `nvngx_dlssd.dll` in the game folder and sets `"m_eHDRPreset": 2` in `renderer.ini`. As upstream, each step stands alone: a failed download or a missing `renderer.ini` (the game writes it on first launch) is reported and the other steps still run.
- Location: on Steam, Epic and GOG, `renderer.ini` sits in the game folder next to the executable (PCGamingWiki; upstream also patches it in the install folder), not in the Wine prefix. RHI Linux checks the binary folder, then the install root; it never edits the prefix.
- Linux deviations: upstream does not undo these steps on uninstall; RHI Linux records them on the RenoDX record and removing RenoDX undoes them. DLLs go through the usual `.original` replace. If `.original` already existed from an earlier DLSS swap, the DLL present at install time is kept as `<dll>.rhi-control-previous` and put back on removal. `renderer.ini` keeps its exact pre-edit bytes in the record. If the game has rewritten the file since, only the preset goes back, and only while it is still 2. A DLL changed outside RHI is left alone, and so is its `.rhi-control-previous` copy (deleted only when the DLL or its `.original` already holds the same bytes; the note says where it is); an install never overwrites a copy left there and says so. An update or reinstall puts the old state back first, then applies the step again, so the restore point stays the pre-RHI state for every file RHI still owns. Unlike upstream, which re-runs every step on each install, a DLL or HDR preset the user changed since the install is left as they set it and is not applied again (#124); RHI no longer owns it, so removal leaves it too. The step re-runs on update only for installs that already carry it. It also requires the game title, not just the add-on name.
- Not ported: clearing the DLSS SR preset in the NVIDIA driver profile (there is no driver profile under Wine/Proton; the result says so). Since #211 a per-game DLSS preset is RHI's own launch setting (DLSS section → NVIDIA settings), which the Control install leaves as the user chose it. Upstream's drag-and-drop and watch-folder triggers: since #195 a dropped or watched Control add-on is refused with a pointer to the RenoDX row's Install, which runs these steps.

### #17 — DLSS Tool (ShortFuse) ZZZ load order (2.7.9)

- **DLSS Tool (ShortFuse) ZZZ load order (2.7.9)** — ported. Per-game toggle deploys or renames the add-on to `zzz_renodx-dlss.addon64`; install, remove, probe and the DLSS5 Feeder conflict guard recognise both names. Applies under Wine/Proton because ReShade loads add-ons in directory-iteration order and Wine's ntdll sorts directory listings case-insensitively, as NTFS does. Linux deviations: the rename is refused (rather than forced) when the add-on was modified outside RHI, the other name is already taken or the deployment ledger is unreadable, and a failed record write after the rename undoes the rename (or, if that fails too, reports which name the file and the record each hold); a reinstall honours the preference; any in-place update or version swap locates the add-on by the path recorded in its ownership record, never by the fixed `renodx-dlss.addon64` name, so both names keep working. The swap does not follow the other name when a rename was cut short and the record lags: it refuses with "Managed file is missing: … Reinstall the component instead" and changes nothing. Toggling the ZZZ setting repairs the record (it follows the add-on to the name on disk and saves that path), after which the swap works. The settings toggle shows the name actually on disk for an installed add-on.

### #18 — Component update history (2.7.9)

- **2.7.9 component update history (#18).** The "Updates" toolbar button opens a dated log (Today / Yesterday / full date, old → new version, clearable). Linux deviation: upstream logs global payload downloads; RHI Linux has no global staging, so it logs each per-game install, update and removal of RHI-managed components (manual actions, Update all and the background pass), including managed dependencies and failures. DLSS/Streamline DLL swaps, shader-pack catalogue refreshes and add-on selection changes are not recorded. Neural Rendering in-place swaps are recorded (#112): add-on version swaps from the dropdowns and Update All with old → new version, and the NR DLL swap as "<method> (nvngx_dlssnr.dll)" with the old → new NR DLL version; a failed swap is logged as a failure. Stored in `~/.local/share/rhi-linux/update-log.json` (newest 200 events, atomic writes; an unreadable file is copied aside and recording pauses until the history is cleared).

### #20/#21 — Shaders and ReShade channel (2.7.9)

- **Shaders (2.7.9):** upstream's fix (a global shader "Off" no longer overrides a game's own Select) is ported with the global shader set in wave 7 (#179, see below): a game on its own list or None keeps it whatever the global set holds. The custom-folder auto-tick fix is ported: dependency expansion never pulls in the local Custom Shaders pack; it deploys only when ticked explicitly.
- **ReShade (2.7.9):** the Custom-channel false update does not apply: the channel is stored on the ReShade record and rewritten by the apply that changes it, so the update check never sees a stale channel. Covered by tests.

### #22 — Launch working directory (2.7.9)

Direct launches (standalone Wine prefixes and manual games) start in the launch executable's folder, falling back to the game folder, as upstream's exe-override and auto-detected-exe launches do. Steam, Heroic and Lutris hand-offs keep the store client's own working directory, matching upstream's protocol launches. Upstream's per-game launch exe override and manifest `launchExeOverrides` as a *launch* target are not ported: Linux launches run the stored launch command, and the manifest override only selects the patch target.

## Parity notes (upstream 2.8.0–2.8.5)

### #129 — RenoDX updates: rebuilt snapshots, Update All only installs real updates (2.8.0)

- Update All (manual and background) checks each RHI-managed RenoDX mod before touching it and reinstalls only when the remote add-on changed; an unchanged mod is reported as current with no download, no file write and no history entry. Other families keep the manual refresh until #113 (`LinuxUpdateAllService.CheckedInManualMode`).
- Detection: upstream flags a rebuilt snapshot from its size (HEAD `Content-Length`) or, for `/snapshot/` and `*.github.io` URLs, by downloading the file and comparing hashes. Linux records the ETag, Last-Modified and size the add-on was served with in the RenoDX record and compares them with a HEAD of the same URL (ETag first, then Last-Modified, then size). Both hosts (GitHub Releases and GitHub Pages/renodx.com) send ETag and Last-Modified, so same-size rebuilds are seen without a download. A changed catalogue URL or mod name still counts as an update.
- A failed or refused HEAD, or a server sending no validators, is never an update: the item is counted as "could not be checked" in the Update All summary. A managed add-on modified outside RHI is still never overwritten (the update fails and the file is kept). A managed mod on a game without a confirmed patch target is counted as failed (updates are blocked until Edit game confirms the executable), never as current. The Update All summary, including "could not be checked", is shown in PT-BR and EN; when items failed it names the first one and its reason (a blocked game says so) and counts the rest (per-item detail is #113).
- Records installed before this change carry no stamp: a remote Last-Modified newer than the install time counts as an update, otherwise the remote size is compared with the installed file (upstream's legacy rule). Residual gap, dev builds only: the size-only download cache (never in a tagged release) could install a stale same-size file after a rebuild; such a record reads as current on every check until the snapshot is rebuilt again upstream or the mod is reinstalled, which records a stamp.

### #130 — Update history logs RenoDX with the add-on's own version (2.8.0)

- Every RenoDX install, update and removal through RHI (detail panel, Update All, background pass, installs pulled in as a dependency) is logged as `old → new` using the add-on file's version, so a same-name snapshot rebuild now writes an Update entry. A failed update is logged as failed with the version it kept.
- Version, as upstream `ReadInstalledVersion`: PE ProductVersion, else FileVersion; RenoDX's `0.YYYY.MMDD.HHMM` is shown as `YY.MMDD.HHMM` (`0.2026.0325.2215` → `26.0325.2215`); no version resource → file time in the same shape. Linux reads the PE `VS_VERSIONINFO` itself (`PeVersionReader`, bounded reads; `FileVersionInfo` does not read PE resources on Linux) and also accepts the fixed `VS_FIXEDFILEINFO` number before falling back to the file time. The cached download keeps the snapshot's Last-Modified as its file time, so a version-less add-on keeps one version across re-downloads.
- The version is stored in the RenoDX record metadata; the record's `Version` stays the catalogue mod name (used to spot a catalogue change). Records from older builds are read from the installed file the first time.
- Since #195 a dropped or watched RenoDX add-on installs into a game (see #195 below); its update-history entry is an Install with the file's own version.

### #131 — Manifest install warnings (2.8.0)

Ported. Before a user-initiated install, the manifest's `installWarnings[<game>][<component>]` text is shown with Continue / Cancel for every component the install adds: the one the user asked for (ReShade, RenoDX, Luma, OptiScaler, REFramework, ReLimiter or Display Commander) and each managed dependency Linux installs automatically with it — ReShade under RenoDX, ReLimiter, Display Commander, Luma, ShortFuse, DLSS5 Feeder and the other ReShade add-ons, and REFramework under ReShade on RE Engine. Upstream has no automatic dependencies (add-ons stay greyed until the user installs ReShade, RE Engine ReShade asks for REFramework first), so there each warning comes from its own install click; Linux shows them together in one dialog, one section per component in install order, each naming its component when more than one is shown. Cancel stops before any file is touched. The list of added components comes from the same dependency plan the install executes (computed off the UI thread), so a refused install (broken managed dependency, conflicting component) shows no dependency warning. Covered paths: the component row's Install, ShortFuse install, applying a ReShade profile (when ReShade is absent or its state is unknown, and for any dependency it would add), the Shaders/Add-ons manager's Apply when RHI does not manage ReShade yet, and a dropped or watched local Luma package. Update All and the background pass never prompt. The game is matched by its canonical manifest name (the library policy pass), and only when that name was reached from the game's own title: a manifest title found only in the folder path attaches no warning (upstream matches the card title). The text itself is upstream English; the title, section headings and buttons are localised. Links: every http(s) URL in the text becomes a button under it (a trailing URL moves out of the text, as upstream; a closing bracket that pairs with one inside the URL stays part of it); buttons open through the desktop handler (`LinuxDesktopOpener`, http(s) only). Linux deviations: upstream links only a trailing URL (GTA V Enhanced's inline DirectStorageFix link is clickable here too); upstream warns again on every ReShade reinstall/update click, Linux only on the first install. The `dxvk` key is DX9 HDR's (#200), shown before its install.

### #132 — ReShade when reshade.me answers HTTP 5xx (2.8.3)

- Ported: the stable-channel page fetch reads the body of a 5xx answer and uses it only when it carries the add-on download link; the setup exe it points to still needs a success status and passes the PE check. 4xx and other statuses stay failures.
- Linux addition: when reshade.me is down (5xx without the link, unreachable or timed out), a fresh stable install falls back to the newest stable copy already in the ReShade cache and says so; with no cached copy it fails with "try again later" before touching any game file. The fallback never replaces a newer installed ReShade with an older cached one. An update (Update All, managed update) uses the cache only when the cached copy is newer than the installed version; otherwise it fails before touching any file with "ReShade server unavailable; installed version kept; try again later" and is flagged as source-unavailable: Update All counts it as "could not be checked" (neither an update nor a failure). An explicit profile Apply may re-use the cached copy, because it applies the changed settings, and says so (the Shaders/Add-ons manager's result line too). The update check reports the outage as "could not be checked", keeps the installed ReShade and waits for the next check. The same holds when the page answers but the setup download then fails with 5xx, a network error or a timeout. A 404 never falls back. The page's download version must be a plain dotted number before it names a cache folder.

### #133 — Revoked GitHub token falls back to anonymous access (2.8.3/2.8.4)

Upstream validates its stored OAuth token against `/user` at start-up and, on 401, strips it from the shared client and clears it from settings. The fork has no sign-in (#134 is parked); the token is the user's own `~/.config/rhi-linux/github_api.txt`, attached per request to `api.github.com` only, so there is no start-up race to fix. `GitHubApiTokenHandler` instead treats any 401 on a request that carried that token as a rejection: GET/HEAD requests without a body are replayed once anonymously, later requests go anonymous for the session, and 403/429 rate-limit responses keep the token. The file is not deleted; rewriting it (new mtime) re-enables the token. The user gets one localised status notice per rejected file version. While an operation (library scan, game analysis, component action) is running, the notice is appended to each of its status lines, so the progress lines that follow do not hide it and the operation's final result line carries it; it is dropped once that line is left on screen with no operation running. The notice is appended to the line on screen, never shown in its place (a result line stays readable); one raised while nothing is running is also appended to the next status line, and a new notice raised just as an operation ends is kept. The token is never logged or shown. The file must be private (mode 0600): when group or other users can access it, RHI restricts it to 0600 before using the token and says so once per file version; if it cannot (e.g. the file belongs to another user) the token is ignored and the notice says to run `chmod 600` on it (#36).

### #135 — OptiScaler FG: nvngx_dlssg.dll in the Streamline stack; Reflex settings (2.8.1)

- Enabling Streamline / DLSS Enabler (OptiScaler Nightly/DLSS NR) also deploys the newest DLSS manifest `nvngx_dlssg.dll` to `OptiScaler/Streamline/`, from the existing DLSS cache. As upstream, it is best effort: when the manifest has no FG build or its download fails, Streamline and DLSS Enabler still deploy and the status line says `nvngx_dlssg.dll` was not deployed. Unlike upstream's fire-and-forget copy, the DLL joins the transactional, record-owned FG stack (hash, `OptiScaler.DlssgVersion`), so disabling the stack or removing OptiScaler deletes it.
- A foreign file already at any FG stack target is no longer refused: it is kept as `<name>.original`, marked pre-existing in the record and restored on disable or OptiScaler removal (an identical file is left alone and unowned, even next to an existing `.original`; otherwise an existing `.original` blocks the deploy). A failed deploy restores it before reporting. OptiScaler removal hash-checks kept files too, so it never restores an `.original` over a file the user replaced, and both disable and removal save their progress when they fail part-way, so a retry completes (also when the retry finds OptiScaler's `dxgi.dll` already gone and moves a coexisting ReShade back; once ReShade has moved, the step is no longer cancellable, so its record always follows the file). Files an older build's Quick Apply / Batch Deploy / panel Streamline swap replaced inside `OptiScaler/` are given back on disable, redeploy, update or removal when their `.original` is exactly RHI's recorded file; any other mismatch is still refused.
- The direct DLSS flows (per-game swap/restore, Quick Apply, Batch Deploy, Restore All) never target the `OptiScaler/` folder or any file in the managed OptiScaler record (incl. the FG stack and the DLSS NR runtime); a Streamline folder holding a record-owned `sl.*` is skipped as a whole. Upstream treats OptiScaler-folder copies as a fallback only; on Linux a swap there would break OptiScaler's ownership hashes or consume the `.original` it restores on removal. The DLSS panel therefore no longer lists those files as the game's, and neither does the Streamline component row: RHI's `OptiScaler/Streamline/sl.*` stack is not the game's Streamline, so it no longer marks Streamline as detected or satisfies MFG Ada Unlock's "game with Streamline frame generation" requirement. The panel takes its swap/restore targets from the same service (`LinuxDlssDefaultsService.TryPanelTargets`), re-filtered at action time.
- Stacks deployed before this change get `nvngx_dlssg.dll` the next time the stack is redeployed (toggle it or change the Streamline version); Update All does not add it.
- The managed stack's `OptiScaler/Streamline/nvngx_dlssg.dll` does not count as the game's own Streamline FG integration for Universal MFG eligibility; the managed stack still qualifies only through FG Output = DLSSG + Enabler.
- Advanced settings (Nightly/DLSS NR only, after FG Nvngx Replacement, as upstream's Nightly FG cog): **Force Reflex** writes `[fakenvapi] ForceReflex` and **Use game's Reflex markers** writes `[DLSSG] UseGamesReflexMarkers`. Linux keeps OptiScaler's own `auto` as a choice next to upstream's 0/1/2 and true/false: an explicit 0 would defeat OptiScaler forcing Reflex off for DLSSG `OverrideForceDMFG`. Force Reflex only acts through OptiScaler's bundled fakenvapi; Proton's own NVAPI is not touched.
- Upstream's new "FG Enabled" row already existed on Linux (`FrameGenEnabled`). The 2.8.3 OptiScaler presets carrying these keys are not ported (Linux has no OptiScaler presets).
- The setting ids are public constants (`DeployStreamlineDlssEnablerSettingId`, `ForceReflexSettingId`, `UseGamesReflexMarkersSettingId`) for the Control UE one-click FG setup (#136).

### #138 — Donate dialog (2.8.2)

- Toolbar **Donate** button after Links / MOTD / Updates (Linux has no Help button); like every right-end button it moves into the `…` menu at narrow widths.
- The dialog lists upstream's built-in authors (the 9 hard-coded in 2.8.5) merged with every manifest `donationUrls` author, as upstream merges them: a manifest link replaces the built-in one, a built-in author the manifest omits stays, and a case-only name clash keeps the first spelling. Each row shows the `authorRoles` entry and a link button ("Ko-fi" for ko-fi.com links, otherwise the site's host; URL in a 2 s tooltip), sorted case-insensitively, under upstream's intro and "link Discord to Ko-fi before donating" warning; the count reads "1 author" / "N authors". Data comes from the shared manifest service, so new authors show after a library Refresh or restart without an app update.
- Offline: the last-known-good manifest copy, else the pinned manifest — itself a remote URL, so it only covers a broken live URL (it predates `authorRoles`: names and links only). A fully offline first run with no cached copy shows the built-in list without roles, with a note giving the load error. Closing the dialog mid-load cancels the fetch.
- Only absolute https links without credentials are offered, built-in and manifest alike; a manifest entry with any other link drops that author rather than reviving the built-in link. Links open through `LinuxDesktopOpener.TryOpenUri` (argument list, no shell); a failure shows in the dialog's status line.
- Not ported: the `authorDisplayNames` mapping (it maps wiki maintainer handles for card badges, not donation keys). The list is upstream's authors only, with no RHI-Linux / fork-maintainer entry (owner decision).

### #139 — Installed RenoDX/Luma add-on file names and mod authors (2.8.1)

- Ported as a secondary line under the RenoDX HDR and Luma Framework rows of Managed components, e.g. `renodx-hogwartslegacy.addon64 · by Marat` and `Luma-Prey.addon · by Ersh, Pumbo`. Upstream puts the file names in the card badge row and prefixes the author badges with `RenoDX:` / `Luma:`; on Linux the row names already say which mod is which, and the header layout is owner-defined. The line stays on one row; a line wider than the row is shortened in the middle (file name start … author end) with the full text in a 2 s tooltip. It is hidden when there is nothing to show.
- File names come from the deployment record (what RHI wrote, so renamed add-ons show their real names), only on an Installed / Update-available row RHI manages, and only names the probe still finds on disk when it finds any (a stale record shows none). It refreshes after install/remove/update because those re-probe the game.
- RenoDX author, in upstream's order: Marat for the UE-Extended build; else the mod's maintainer — the RHI database `author` (kept when a manifest `snapshotOverrides` entry replaces the download, e.g. CODE VEIN II, Days Gone, RoboCop: Rogue City, Routine), or ShortFuse / Voosh for a generic Unreal / Unity fallback, as upstream's fallback mods carry them; else the manifest `authorOverrides` entry; else ShortFuse / Voosh when the add-on is the generic engine build. Upstream credits Marat from its UE-Extended toggle; Linux credits the add-on it actually installs, so the UE-Extended and generic checks read the download URL.
- Luma author: the author stored on the Luma record, else the named catalogue match, else Pumbo for the generic framework package. Dropped local packages, external installs, unsupported titles and not-installed rows of a game whose patch target is unconfirmed get no credit (RHI installs nothing there). The credit pass runs on the UI thread, so it never reads the game's files: it uses the RenoDX/Luma records the component pass already loaded (the record store re-reads `deployments.json` only when its mtime or size changed), the catalogue caches and what the probe found.
- Multi-author fields are split on `&` and `and`, as upstream does (`Marat + Ritsu` and `Ritsu/marat569` stay one name); a comma left before a separator (`Ritsu, & ShortFuse`) is dropped rather than shown. `OopyDoopy` shows as `Jon`, upstream's built-in alias; the manifest `authorDisplayNames` list is not read (it currently holds only that entry).
- Not ported: donation links on author badges (upstream `donationUrls`); the authors' donation links are in the toolbar Donate dialog instead (#138).

### #140 — Available HDR Mods header and ✗ legibility (2.8.5)

- Ported: column headers and ✗ marks use the theme's secondary text colour (`RhiSecondaryTextBrush`, #A0AABB) instead of 70 % opacity text and the muted grey. Measured on the #121518 dialog in the headless render: ✗ 4.19:1 → 7.82:1; headers 8.03:1 → 7.82:1 (already legible on Linux; now on the theme colour like the rest of the app).

### #136 — Control UE: OptiScaler frame generation and "Using HDR?" (2.8.1, pinned build 2.8.7)

- Ported: the Control UE RenoDX confirmation has upstream's two choices under the text, **Install OptiScaler FG** (No/Yes) and **Using HDR?** (open only with FG = Yes, back to No when FG goes to No), in English and Portuguese. FG = Yes runs after the RenoDX install succeeded: OptiScaler Nightly pinned to build `20261004` (upstream 2.8.7 `049077c`: newer nightlies break FG in Control) through the #156 pin, installed as `winmm.dll` with a `winmm` `native,builtin` Wine override, its Streamline + `nvngx_dlssg.dll` + DLSS Enabler stack, and upstream's INI keys (`[Upscalers] Dx12Upscaler=dlss`, `[FrameGen] Enabled=true FGInput=upscaler FGOutput=dlssg FGNvngxReplacement=None`, `[fakenvapi] ForceReflex=2`, `[DLSSG] UseGamesReflexMarkers=false`). The record keeps `Version = 20261004`, so the card shows that build and Update All reports it current, pinned. Then `FgSlHdr10=1|0` under `[renodx-preset1]` in `reshade.ini`, written through RenoDX's owned-key state (kept on the RenoDX record across updates; removal puts the earlier value back unless the user changed it).
- Each step stands alone, as upstream: a failed OptiScaler download or install, stack or INI step is named in the status line after the RenoDX result and never fails or undoes the RenoDX install; the HDR key is written whatever the OptiScaler step did.
- Linux differences: OptiScaler stays a normally managed component (Update All, removal of its files and override; RenoDX removal leaves it, as upstream). An OptiScaler RHI already manages under another build or DLL name is left as it is and the step says to remove it first (upstream reinstalls over it). RHI does not rename an installed ReShade to `dxgi.dll` (no in-place rename since #120); ReShade on DX11/DX12 is `dxgi.dll` by default, and another name is reported in the line. Upstream also excludes ReShade from Update All on that card; not ported: a ReShade update keeps its recorded name on Linux, so nothing can move it.
- An OptiScaler RHI did not install already beside the game under any of upstream's `SupportedDllNames` (the user's own, usually `dxgi.dll`) makes the step refuse, naming the file, before anything is downloaded: two OptiScaler proxies would both load. Upstream installs the second one anyway; RHI Linux keeps the refusal (never take over or double up on content RHI did not install). The same refusal covers every OptiScaler install, and the component scan recognises OptiScaler under all eight names (`d3d11.dll` was missing).
- `FgSlHdr10` is journaled: `reshade.ini` is tracked before the edit and the RenoDX record that owns the key is the commit point, so a crash in between puts `reshade.ini` back at the next start.
- Known limit, kept: the step runs after RenoDX's install has passed its write gate, so its downloads (pinned nightly, Streamline, DLSS Enabler) show no Cancel. Each step is its own journaled unit and RenoDX is already committed, so the result is always consistent; a cancellable second unit needs coordinator support and is ticket-worthy only if a long download proves a problem.
- Checked under Wine: real OptiScaler 0.9.4 as `winmm.dll` beside a test exe that imports winmm loads with the `AppDefaults\<exe>\DllOverrides winmm=native,builtin` value RHI writes (GE-Proton10-18 loads its builtin winmm without it; Wine 11.19 loads the game's copy either way).

## Parity notes (upstream 2.8.6–2.8.7)

### #153 — GitHub release lookups honour /releases/latest (2.8.6)

- Untagged release lookups now ask exactly the endpoint they are given, as upstream `2bfb083`: `/releases/latest` is GitHub's "Latest" release. The fork used to rewrite it to `/releases?per_page=1` (newest by creation date), which hands back an older build when a repo marks an earlier-created release as Latest (live 2026-10-14: discord-fix Latest v1.03, list head v1.0.2). This covers every resolver consumer: ReLimiter, MFG Ada Unlock, DLSS5 Bridge/Feeder, RE Framework, Luma, dgVoodoo (Feeder staging).
- Prerelease-only repos opt in to the list endpoint explicitly, as upstream's manifest does (`e9eef5d`): the offline fallbacks for MFG Ada Unlock, DLSS5 DX11 Bridge and the DLSS5 Feeder (add-on and full stack) now say `/releases?per_page=1`.
- The pinned fallback manifest moved from the 2.7.5 commit `a94a574` to the `RHI-2.8.7` tag commit `4bb5e5c`, so a broken live manifest URL falls back to the same `?per_page=1` URLs instead of the old `/latest` ones.

### #154 — OptiScaler identified by its version resource (2.8.6/2.8.7)

- A DLL counts as OptiScaler when its PE version resource says `FileDescription = OptiScaler` and `CompanyName = nitec` (both fields, as upstream `7920ae6`); a file whose resource names any other tool is not OptiScaler, whatever strings it carries (`5031d97`). RTX Encore's proxies (SilyNoMeta, they mention "OptiScaler") no longer show the OptiScaler badge, and installing over one gives the foreign-DLL refusal instead of "OptiScaler occupies dxgi.dll". Checked on real builds: OptiScaler 0.9.4 and F5 DLSSNR 0.1.30 = OptiScaler, RTX Encore 1.0.0-rc.2 = not.
- Only a file without a version resource is read for strings, and only for OptiScaler's own (`optiscaler/OptiScaler`, `OptiScaler_DontLoad`), never the bare name. Upstream also matches `optiscaler.dll` case-sensitively; the fork's string search ignores ASCII case, which would turn it into the common `OptiScaler.dll`, so it is left out.
- A file with OptiScaler's version resource is never read as ReShade: OptiScaler's own DLL contains "ReShade", which used to send an external OptiScaler down the "ReShade is already present" refusal and blocked ReShade (`ReShade64.dll`) beside an RHI-managed OptiScaler with a real OptiScaler build.
- Protection is unchanged: a DLL that is neither is still refused as foreign by every install path.

### #155 — Manifest DLSS/Streamline folder overrides (2.8.6)

- Manifest `dlssPathOverrides` and `streamlinePathOverrides` (game → folder relative to the game root) are read, as upstream `881a98c`/`cac10d7`. Example: The Sinking City 2 keeps DLSS and Streamline 9 folders down under `Engine/Plugins/…/Win64`, past the 8-level walk, so its DLSS section was empty.
- When the DLSS folder exists, only that folder is read: no walk, as upstream's exact-path detection. Streamline is read from the Streamline folder, or from the DLSS folder when no Streamline override is given; `nvngx_dlssg.dll` is also looked for in the Streamline folder (`7d500b0`). File names match ignoring case. A missing folder falls back to the normal walk, and `dlssSkipGames` still wins.
- The paths are kept relative on the game and resolved at detection time. A path that is absolute or leaves the game root (`..`, or a symlink pointing out, checked with symlinks resolved) is ignored. Files other components own are dropped as usual, so swap/restore ownership rules are unchanged.
- Every DLSS flow (panel, Quick Apply, Batch Deploy, Restore All) goes through these targets, and so does ShortFuse's "no stacking over direct swaps" check, which now also sees `.original` files in the manifest folder. Other file-index consumers (component badges) are unchanged, as upstream.

### Rolling back to a build older than wave 3 (F5 DLSSNR, nightly pins)

**Before going back to an older RHI Linux build, remove OptiScaler F5 DLSSNR from every game that has it and set every
pinned OptiScaler Nightly game back to "Latest (auto-update)".** An older build does not know either:

- it reads an F5 DLSSNR install as OptiScaler **Stable** (unknown channel names fall back to Stable), so its update check
  and Update All would replace the F5 build with Stable, and it does not count F5 as the `nvngx_dlssnr.dll` owner;
- it ignores the per-game nightly pin, so the next update moves a pinned game to the newest nightly.

Removing F5 and unpinning first leaves nothing the older build would misread; reinstall them after coming back to this
build.

### #156 — OptiScaler Nightly: pin a game to a nightly build (2.8.6)

- The OptiScaler ⚙ dialog has a **Nightly build** row, shown only for the Nightly channel: "Latest (auto-update)" plus the 30 newest builds, shown as dates (`2026-10-04`), as upstream `2975485`. A pinned game installs exactly that build; Latest keeps following the newest build.
- The choice is saved per game, in the same file as the Neural Rendering version pins, so it follows the game through "Repair after move". The build is downloaded when OptiScaler is installed (asked by its tag `nightly-YYYYMMDD`, so builds older than the listed 30 still install), cached per tag behind its cache stamp, and recorded in the deployment record (`OptiScaler.NightlyBuild`).
- While OptiScaler Nightly is installed the row stays live and an **Apply** button changes the installed build in place (wave 11, #232; it was locked until removal before). If the list cannot be loaded, the row offers Latest and the saved build and says so.
- A pinned game stays on its build: the update check reports "pinned and current" without asking GitHub (never "could not check", never an update); Update All (manual and background) counts it current; a direct update leaves it unchanged.
- Service API for Control UE (#136): `OptiScalerDeploymentService.InstallPinnedNightlyAsync(game, "20261004")`, or `LinuxManagedComponentService.InstallOptiScalerAsync(game, OptiScalerVariant.Nightly, "20261004")`.
- Not ported: upstream's pre-staging when a build is picked (Linux downloads at install, so browsing the list downloads nothing).

### #157 — OptiScaler F5 DLSSNR variant (2.8.7)

- New channel **F5 DLSSNR** in the OptiScaler ⚙ dialog, beside Stable, Nightly and DLSS NR (upstream `d4aac04`). It installs janblade's multi-pass NR fork from `janblade/OptiScaler-F5-DLSSNR-Multipass` `/releases/latest`, using only the `OptiScaler-DLSSNR-F5-*.zip` asset; the release's "Optional-Vendor-Neutral-DLSS5-Forwarder.zip" companion is never taken (`8dcf55c`, `4f28876`). Downloads go through their own GitHub-only host policy.
- The OptiScaler ⚙ channel row names every channel in its label ("Channel: Stable, Nightly, DLSS NR or F5 DLSSNR", #174), each entry has a 2 s tooltip saying what it is, and a line under the list describes the chosen one.
- F5 is treated exactly like DLSS NR. It deploys its bundled forwarder `nvngx.dll_dlssnr.dll` plus the manifest's `nvngx_dlssnr.dll` (the update check also compares that NR version), gets the Nightly-style frame-generation rows and the Streamline stack, and owns `nvngx_dlssnr.dll` under the one-owner rule below. Like every OptiScaler channel it auto-updates and is logged in the update history.
- The F5 zip is made on Windows and names entries with backslashes (`OptiScaler\libxess.dll`); 7-Zip and bsdtar on Linux extract those as flat file names. RHI moves them to the folders the names mean, as Windows extracts them. A name with `..`, an empty part, or one that collides with another entry refuses the archive (checked on the real 0.1.30 zip: 70 entries).
- Package files copied into the game now follow upstream's install step: top-level `.bat .sh .ps1 .txt .md .exe .pdb`, `LICENSE`, `!!…`, and the `docs/` and `redist/` folders stay out of the game folder; DLLs, INIs, `OptiScaler/` and `D3D12_Optiscaler/` are copied. This applies to every channel (Stable used to copy its `!! README … .txt`; F5 would otherwise copy its docs).
- Not ported: upstream's three `OptiScaler_f5.*.ini` templates (Linux deploys the package's own `OptiScaler.ini`) and the info/version links to the fork (PAR-D97).
- Since #231 (w11): before an F5 install RHI checks the NVIDIA driver and the NR DLL F5 will load, and asks to confirm
  below Linux driver 615.71.09 or with a 310.8.0.x NR DLL on a 615+ driver (never a refusal); the package must also hold a
  real Windows-DLL forwarder and its `OptiScaler/` folder. Upstream RankFTW 2.8.7 does not check either.

**`nvngx_dlssnr.dll` sharing rule** (`NeuralRenderingRuntimeOwnership`; the NR Cost Scaler #96 and RTX Encore #158 adopt it):
1. One owner per game: ShortFuse, DLSS5 Feeder (any record), OptiScaler DLSS NR or OptiScaler F5 DLSSNR. OptiScaler Stable/Nightly are no owners.
2. Installing an owner while another is recorded is refused before any download or change, naming the owner ("nvngx_dlssnr.dll already belongs to another RHI component for this game; remove it first: DLSS5 Feeder"). There is no co-ownership.
3. Only the owner's record (path + hash) governs updating, NR-version swaps and removal of the file.
4. Layers are not owners. A wrapper such as the Cost Scaler needs an owner; it refuses when the owner's file no longer matches the owner's hash, keeps the moved original (`nvngx_dlssnr_real.dll`) under its own record, and must be removed before the owner updates, swaps or removes the runtime. Removing the layer restores the owner's file byte for byte.

### #159 — RE Framework: delete the _storage_ cache folder (2.8.6)

- Ported: the RE Framework row has a ⚙ while RE Framework is installed (upstream enables its cog only then); it opens a dialog with "Delete _storage_ folder" and a line with the folder's path, or "No _storage_ folder in the game folder." with the button off. The path is one line with a middle ellipsis and the full path in a 2 s tooltip. No confirmation step, as upstream (the folder is REF's cache, rebuilt at every launch).
- Linux differences: the folder is looked for beside the game executable first (where REF's dinput8.dll lives), then in the game root where upstream looks. A `_storage_` that is a link, or whose real place is outside the game folder (an executable folder reached through a link), is refused and left as it is; a link inside the folder is removed as a link, its target untouched. The delete is refused while the game's Wine prefix runs, goes through the patch-target guard like every other change, and runs under the busy gate. Once started it runs to the end; anything it could not delete is listed in rhi.log and the status line says the folder was only partly deleted.

### #163 — Settings: paste, check and clear a GitHub token (2.8.6)

- Settings → **Accounts & updates** → GitHub token: paste a token, **Check and save**. As upstream `128bc14` (validate before apply), RHI asks GitHub once (`GET https://api.github.com/rate_limit` under the GitHub API host policy) and saves only when GitHub accepts the token; a refused (401), malformed (blank, over 512 characters, whitespace inside), unreachable or rate-limited check saves nothing and keeps the token already saved. The status line shows the hourly limit and what is left of it, never the token; the box masks it and is emptied once saved.
- Saved to the same `~/.config/rhi-linux/github_api.txt` the app already reads (#36/#133), atomically at mode 0600 (the temporary file is created 0600, so the token is never readable by other users, even briefly); a symlinked token file stays a link and the file it points at is replaced. **Check saved token** re-checks the saved file; **Clear token** deletes the file (a symlink is removed, not the file it points at) and the app goes back to anonymous access at once (the handler sees the file gone).
- The check runs on its own HTTP client, outside the session's ETag cache (a cached answer must never vouch for another token) and outside the token handler (it sends the candidate, not the saved token). Upstream's classic-PAT advice is kept in the note ("no scopes"); any GitHub token format is accepted. The device-flow sign-in stays parked (#134).
- The token file rule (what counts as a token) is now one rule for the handler and the Settings field (`SecretFileStore.IsWellFormed`), the 0600 store the Nexus Mods key uses too (#99).

### #162 — Desktop / applications-menu shortcut that starts a game through RHI (2.8.6)

- Right-click a library card → **Create shortcut** → **On the desktop** or **In the applications menu**. Each place is written only on its own explicit choice (owner decision); nothing is ever created automatically. Upstream writes a `.lnk` running `RHI.exe --launch "<game name>"`; Linux writes a freedesktop desktop entry running `<RHI> --launch <GameKey>`. The menu item is one line in the card menu (#161, vmsplit): `GameShortcutMenu.Create(vm, row.Game)`.
- The key is the library key (`steam:<AppID>`, `heroic:<app>`, else `folder:<source>|<path>`), not the name: it survives moving a Steam/Heroic game to another library or drive (#147); a key of a card merged into another still finds it. A folder-keyed game that is moved gets a new key: its old shortcut then says "no longer in the library; create the shortcut again" instead of starting something else.
- Starting: a running RHI receives the request through the single-instance hand-off (below) and starts the game through its normal Play path — the game is selected, its analysis awaited and Play run, so the per-game HDR launch profile applies exactly as with the button (a refused HDR profile refuses, as Play does). With no RHI running, the shortcut starts RHI, which does the same once its library has loaded. Every outcome goes to the status line.
- Exec: the AppImage (`$APPIMAGE`) when RHI runs from one, else this process's executable (the extracted AppImage tree's `usr/bin/RHI`, `install-user.sh`'s install); every argument quoted per the Desktop Entry Specification (`"`, `` ` ``, `$` and `\` take the Exec rule's backslash, written doubled because the string unescape runs first — `\\$` in the file, a backslash as four — and `%` doubled) — the same rule as `install-user.sh`; a single backslash before `"`/`` ` ``/`$` is not a valid string escape and GLib refuses the whole Exec (KDE kept it). Checked by a GLib-strict spec reader, the host's real GLib (`g_key_file_get_string` + `g_shell_parse_argv`) and `desktop-file-validate`. Keys with control characters are refused.
- Files: `rhi-linux-game-<name>-<8 hex of the key>.desktop` with an `X-RHI-Linux-GameKey` line; creating it again rewrites RHI's own file, and a same-named file without that line is left alone. Desktop folder from `xdg-user-dir DESKTOP` (else `user-dirs.dirs`, else `~/Desktop`); when it names the home folder itself there is no desktop and RHI says so. The desktop copy is mode 0755 (KDE/GNOME only offer to run executable launchers; GNOME may still ask once to "Allow launching"), the menu copy 0644 in `$XDG_DATA_HOME/applications`. Atomic writes (`AtomicFile`).
- Icon: the game's Steam library art when Steam has it (`appcache/librarycache/<AppID>/<sha1>.jpg`, the older `<AppID>_icon.jpg`, else the header), copied into `$XDG_DATA_HOME/rhi-linux/shortcut-icons/` so it outlives Steam's cache; otherwise RHI's own icon (`rhi-linux`). Since #202 the game exe's own icon comes first (see #202 below).
- Single-instance hand-off (shared with nxm:// links, #99): a second RHI started with `--launch`/an nxm link passes it to the running one over a Unix socket in `$XDG_RUNTIME_DIR/rhi-linux` (refused unless the folder is the user's own, mode 0700, not a link; the sender's uid is checked with `SO_PEERCRED`; one JSON line, 8 KiB cap, 3 s timeouts; a stale socket from a crash is replaced) and exits without a window. What arrives is untrusted: the key is only looked up in the library. A plain second start is unchanged — several RHI windows may still run, as before (upstream instead brings the running window forward; question to the owner).

### #161 — Library card right-click menu (PAR-D74a; upstream `6cc2b2d`, `27c66b7`, `f63579f`, `f38fb34`)
- Ported: right-click (or the menu key / Shift+F10) on a library card selects it and opens Open folder, Favourite/Unfavourite, Hide/Show and, when the game has a note, View notes — the same commands as the detail header, no new behaviour. Every entry is listed only where it applies to the card (owner rule: inapplicable options are hidden, not disabled): Open folder only once the game folder is confirmed (not for a folder-missing or not-allowed entry, nor a card still waiting for its target in Edit game), View notes only with a note.
- View notes shows the upstream manifest's `gameNotes` entry for the game (upstream's card notes come from the same entry, plus the RenoDX wiki note, which the fork does not keep per card), with its link button when the entry has one.
- Not ported here: "Discussion / Instructions" (upstream `NameUrl`; no fork data) and "Create Desktop Shortcut" (#162, parity lane: one entry in the menu's named slot in `MainWindowViewModel.CardMenuFor`).

### #160 — Control UE dialog: full list of required in-game settings (2.8.6)

- Ported (`ae5603c`): the Control Ultimate Edition RenoDX confirmation lists the required in-game settings under its own heading: DLSS on, SSAO on, post-processing High, screen-space reflections High (turn ray tracing off briefly to change it, or pick the High/Ultra render preset), RT reflections on, RT indirect diffuse on, render resolution in even numbers (can be set in `renderer.ini`). Upstream's 2.8.1 DLSS/RT/SSAO line stays. The text comes from `ControlUeInstallDialogModel` (EN + PT-BR), which a dialog template can bind; the shell shows its message in the existing confirmation, which scrolls when the window is small.
- Linux wording: the closing note says removal restores the previous DLLs and `renderer.ini` except what the user changed after the install (#124); upstream says its extra changes are not reverted. Upstream's OptiScaler FG and "Using HDR?" lines arrive with #136.

## Parity notes (feature-parity backlog)

### #126 — Available HDR mods: RHI Unity database games (2.7.9 parity)

- The Available HDR mods list now also lists the games in the RHI Unity database (`RenoDXdb-unity.json`, the same file the RenoDX installer reads, #15) in the RenoDX column, as upstream's `GetAllHdrMods` adds `_dbUnityEntries`. They show ✓, or 🔨 when their `Status` is `WIP`. A named RenoDX mod for the same game (joined by the normalised name, e.g. `Hades™ II` = `Hades II`) keeps its own row, status and link; Luma merges into a Unity row like any other.
- Unity rows have no RenoDX link, as upstream (`RenoDXUrl: null`; the generic Unity add-on is installed by RHI, not downloaded from this list); their Download button offers the Luma link when there is one. The ticket text says "linked to the Unity add-on snapshot, as upstream does", but upstream gives no link, so upstream's behaviour was kept.
- A database that cannot be loaded leaves those rows out (reason in the log); the list's sources are now each logged when they fail instead of being skipped silently. Upstream's UE-Extended database rows and Nexus/Discord-only RenoDX mods came with #197.

### #90 — Xbox / Game Pass games in the library
- Upstream (`GameDetectionService.Xbox.cs`) finds Xbox installs through Windows' package manager, `.GamingRoot` files and the registry; none exist on Linux, which has no official client. The fork reads Xodus-format package folders instead (owner, 2026-10-14): `.xodus-streaming.msixvc` or an Appx record plus `MicrosoftGame.config`/`appxmanifest.xml`, under `~/Games` and a configurable list of Xbox game folders (Settings). [Xodus](https://github.com/xodus-gaming/xodus) is a Linux Game Pass client still in development; RHI is ready to list the games it installs but does not rely on it working today. Upstream's `MicrosoftGame.config` test (GDK) is kept, case-insensitively.
- Cards are listed straight away; unfinished downloads are hidden. Play hands the game to the app that installed it (argument vector, no shell: that app's normal launch path with licensing, saves and cloud); the card menu can also show the game in that app. When RHI finds no way to start the owning app, Play is disabled with a 2 s tooltip. RHI never runs the game's executable or `xodus-cli run`.
- MSIXVC exes are encrypted on disk, so RHI cannot read their bitness: the card claims none and installs refuse with the plain reason until #167 reads it from the package (`ProcessorArchitecture`). One write gate (`XboxWriteGate`) refuses any change while the owning app is still downloading or updating the title, or when RHI cannot tell whether it is (every entry point: components, DLSS/Streamline swaps, DLSS defaults, ReShade settings, Repair after move), and the shared write primitives never write the encrypted exes, the msixvc, the package config/manifest, the owning app's markers or the DXVK/VKD3D/NVAPI DLLs it places in a title prefix.
- Cards carry the name of the installed product (#175): the payload folder's product record, then the catalogue index, then the newest job for that product, before the package names; a product name that only adds "Standard Edition" keeps the package name (mod lists match plain names). Control Ultimate Edition installs the shared "Control Standard Edition" package, and its card (and the Control UE features keyed on that name) now reads Control Ultimate Edition.
- On a system without Xodus or another Xbox installer app, Xbox detection is silent (no cards, scan warnings, log lines or menu items); the Settings tab **Xbox / Game Pass folders** still shows, with a one-line Xodus note and link.

### #90 — EA app, Ubisoft Connect, Battle.net, Rockstar and itch.io libraries
- Upstream detects EA app, Ubisoft Connect, Battle.net and Rockstar games on Windows from their registry keys and files (itch.io appears only in its README). The fork reads the launchers' records inside each Wine prefix, read-only: Ubisoft `Launcher\Installs` keys, Battle.net `product.db` plus its uninstall `--uid=`, EA `installerdata.xml` and Origin/publisher keys, Rockstar uninstall and `Rockstar Games\<title>` keys, itch's `butler.db` (with its write-ahead log) and `.itch/receipt.json.gz`. Windows paths are mapped through the prefix's drive links; folders go through the root-folder guard.
- Linux difference: upstream's Play runs the detected game exe. The fork starts the store client with the game's own start argument (`uplay://`, `--exec="launch …"`, `origin2://`, `-launchTitleInFolder`, `itch://games/<id>`), as Lutris's store services do; HDR profiles cannot be applied through it and the notice says so. Standalone Wine prefixes use the launcher exe in that prefix; Lutris prefixes the store's own client config, else the parent launcher; Heroic only the store's own sideloaded client, else no command (Edit game).
- Not in upstream: games of the itch.io app for Linux (native or Flatpak) are listed from its `butler.db`; Play opens the game in the itch app.

### #100 — App update check (notify only; updated by #323)

- Upstream's `UpdateService` checks RankFTW/RHI's `/releases/latest` (then legacy tags, beta for opt-ins) at start-up and offers to download and run its Windows installer. RHI-Linux checks **its own** releases instead. Until wave 15 it only told the user; since #323 the AppImage and the .tar.gz folder can update themselves (see the 2.9.5–2.9.6.10 notes, lane platform).
- Repository: `nonspacial/RHI-Linux-Nonspaced` only (owner decision 2026-10-27: releases are published as they happen; no other repository is asked, also when this one publishes nothing or does not exist — the check then reports that there is no published release). RHI reads `releases?per_page=20` rather than `/releases/latest` (GitHub's "latest" never names a pre-release) under the GitHub API host policy (ETag cache and token apply) and skips drafts. Since #323 pre-releases (betas) count only with **Get beta updates** on (off by default, as upstream), whatever the running build is. Versions compare as SemVer over up to four numbers (`0.9.23.4-beta.1` < `-beta.2` < `-beta.10` < `0.9.23.4` < `0.9.24-beta.1` < `2.8.7` < `2.8.7.1` < `2.8.8-beta.1` < `2.8.8`).
- Start-up: after the library has loaded, one check (Settings › General › Updates › "Look for a newer version at start-up", on by default as upstream). A newer release asks Update Now / Later when this installation can replace itself (#323); otherwise it adds one line to the status bar. Up to date, offline or no releases stay quiet. The Updates card shows the result of the last check, **Check now**, Get beta updates, Back to stable (betas on and running a beta), **Update Now** and **Open the release page** (only when a newer one was found; it opens the release's github.com page in the browser — a page link GitHub returns off github.com/<repo>/releases/ is replaced by the tag's page).
- The start-up choice and Get beta updates live in `accounts.json` in RHI's config folder (not `settings.json`, which the Settings dialog rewrites from its controls on Save).

### #99 — Nexus Mods: account (API key), nxm:// links, game pages

- Upstream ships its Nexus integration behind a feature flag the live manifest keeps off (`featureFlags.nexusMods: false`, dev-unlock only); RHI-Linux ships it (owner decision: build it).
- **Account** (Settings → Accounts & updates → Nexus Mods account; owner decision: API key only): one obvious **Connect Nexus account** button opens Nexus's API-key page (`https://www.nexusmods.com/users/myaccount?tab=api`) in the browser and shows the paste box (when the browser cannot be opened, the box still shows and the line names the page); **Check and save** sends `GET https://api.nexusmods.com/v1/users/validate.json` with `apikey`, `Application-Name: RHI-Linux`, `Application-Version` and saves only when Nexus knows the key. The key is stored in `~/.config/rhi-linux/nexus_api.txt` through the 0600 secret-file store (#163); the account name and Premium/Free tier in `accounts.json`; **Disconnect** deletes both. API calls use their own HTTP client that never follows a redirect (`apikey` is a custom header .NET would carry to the next host) and read at most 16 MiB per answer, announced or not.
- **SSO (upstream's "log in with Nexus" window) is dormant**, waiting on #171: it needs Nexus to register RHI-Linux as an application (Nexus issues each application its own slug; registration is a finalisation task, possibly done by the upstream fork). Upstream's slug `rhi` is upstream's identity and is never borrowed. The SSO client (`NexusSsoClient`: `wss://sso.nexusmods.com`, handshake `{id, token: null, protocol: 2}`, browser page `https://www.nexusmods.com/sso?id=…&application=<slug>`, key over the socket, 30 s pings, 5 min limit, cancellable) and its window stay in the code, unreachable: `NexusApplication.RegisteredSsoSlug` is null, there is no override, and no control opens the window. #171 sets the constant and adds the button back.
- **nxm:// links** ("Mod Manager Download"): **Open these links in RHI** writes a hidden `~/.local/share/applications/rhi-linux-nxm.desktop` (`MimeType=x-scheme-handler/nxm;`, `Exec="<this RHI>" "--nxm" %u`) and makes it the default with `xdg-mime default`; when another program (Vortex, MO2…) is the default RHI asks first, as upstream does; **Stop opening them in RHI** deletes RHI's entry only (marked with `X-RHI-Linux-Nxm=true`; a same-named file RHI did not write is never overwritten or deleted). The main menu entry (`packaging/rhi-linux.desktop`, `install-user.sh`, the AppImage) now also declares `MimeType=x-scheme-handler/nxm;` with `%u`, so a desktop with no other handler may pick RHI by itself — harmless, because every link is confirmed in RHI.
- A link is a trust boundary: parsed strictly (`nxm://<game>/mods/<n>/files/<n>`, lower-case game domain, no user info/port/fragment, only `key`/`expires`/`user_id` in their own character sets, key needs expiry, 2 KiB cap), passed to a running RHI through the single-instance hand-off (#162), and **always confirmed**: the dialog names the file (from the mod's file list), the mod, its game and the library game whose Nexus page matches, with the mod page as a link. Only then RHI asks Nexus for the download link (the link's key + expiry; Premium accounts also without), downloads it through `TrustedDownload` under the Nexus file policy (one label under `nexus-cdn.com`, 1 GiB cap; the API key goes to api.nexusmods.com only) into `~/.cache/rhi-linux/nexus/<game>-<mod>-<file>/`, records its SHA-256 in rhi.log, and offers what it can install through the prompts a dropped file gets: a ReShade add-on → import into Custom Add-ons; a Luma package → install into the matching (then selected) game; add-ons inside a zip are taken out by name only (no folders), capped and CRC-checked. Upstream instead copies the first `renodx-*.addon64` straight into the matched game as its RenoDX mod; on Linux nothing reaches a game folder without the existing confirmed install path. Anything else (7z/rar, no add-on) stays in the cache folder and the status line says where.
- **Game pages** (#174): right-click a card → **Nexus Mods page**, next to Create shortcut (#162), for every game Nexus has a page for; no account is needed to open it. Found as upstream `NexusModsService`: the manifest's `nexusUrlOverrides` first, then Nexus's public game list (`https://data.nexusmods.com/file/nexus-data/games.json`, ~2 MB, cached 24 h in `~/.cache/rhi-linux/nexus_games.json`, last good copy kept, own data.nexusmods.com host policy) by upstream's normalised name. Linux addition: a built-in table for store names Nexus spells differently (Steam's "The Elder Scrolls V: Skyrim Special Edition" is Nexus's "Skyrim Special Edition"; by Steam app ID or name, e.g. Skyrim/Oblivion/Morrowind/Fallout 3 GOTY/Metro Exodus Enhanced/Dark Souls II–III/RE2–RE3 remakes), checked before the list, and a store name's trailing "(year)" is tried without it. Until the list has loaded (it starts at start-up, never blocks the menu) only the manifest and the table answer. Only https pages on nexusmods.com one path segment deep are used.
- Not ported: Nexus mod update tracking (`NexusUpdateService`: GraphQL `legacyModsByDomain` baselines) and the Premium one-click "install latest MAIN file" from a card — both act on per-mod Nexus URLs (RenoDX wiki `nexusUrl`), which the fork's RenoDX catalogue does not read; the manifest's overrides are game pages. Questions for the owner.

### #94 — Luma mods built in a release but not on the wiki yet

- As upstream 2.7.6 (`748ab76`): the Luma catalogue also reads Filoppi's release list (`api.github.com/repos/Filoppi/Luma-Framework/releases?per_page=5`, GitHub API host policy) and takes the newest release's `Luma-<Game_Name>[-x32|-x64].zip` assets (`-Test`/`-Dev` builds skipped, `_` → space, `.` → apostrophe, the generic/developer packages excluded, one per name). Merge, wiki wins: a wiki row keeps its link; a wiki row without a link takes the asset's; a mod only in the release is added (no author, status ✅). Names match through the catalogue's own normalisation, as every other Luma lookup.
- A release-only mod installs like a wiki one: its link is a Filoppi release asset, so the install resolves it through the release's tag (published digest checked) under the Filoppi namespace rule. Upstream's matching manifest install warnings ("work in progress") arrive through the live manifest (#131).
- The release list is an enrichment: when it cannot be read the wiki alone is used (logged); the wiki is still required, as before.

### #93 — Named shader-selection profiles with zip export

- Shaders/Add-ons dialog → Shader packs tab, new **Shader profiles** panel at the top (upstream's shader-picker profile panel): pick a profile → **Load** (ticks its packs and restores each pack's file choices from **Files**; nothing reaches the game until the dialog's Apply) / **Delete**; type a name → **Save profile** (an existing name is updated in its saved spelling; blank updates the picked profile or creates "Profile N") / **Rename** the picked one; **Export zip**; **Import zip**. Buttons that do not apply are hidden.
- Profiles are global, as upstream's (`~/.config/rhi-linux/shader-profiles.json`, upstream's JSON shape `Name` / `SelectedPacks` / `FileExclusions`; unreadable file copied aside and never saved over). File choices are per pack and global in both apps, so loading a profile sets them for those packs. A pack the catalogue no longer has is skipped with a count in the status line.
- Export: upstream's zip layout (`Shaders/<pack>/…`, `Textures/<pack>/…`, `shader_import.json`) with each pack's files as a sync would deploy them (the user's and the global exclusions left out), written with `AtomicFile` into `~/.local/share/rhi-linux/Shader profiles/` (never into a game) as `RHI_Shaders_<profile>_<time>.zip`; the folder then opens. Upstream copies the zip to the clipboard to paste into Discord; on Linux "share" = the opened folder. Upstream also adds the `ReShade.fxh`/`ReShadeUI.fxh` headers; RHI-Linux deploys them itself with every pack (#239), so they are not in the zip.
- Import reads only `shader_import.json` (a profile named like an existing one becomes "Name (2)"). Upstream also unpacks the zip's shader files into its cache for packs it has not downloaded; RHI-Linux does not: packs come from their catalogue sources with their recorded hashes when applied, never from files someone sent (the cache-stamp rule). A zip without a profile is refused.
- The panel's packs and files come through the one shader-pack service, now constructed once in `AppComposition` and shared with ReShade's deployment (same cache folder as before).

### #96 — NR Cost Scaler

- Upstream (`DlssNrCostScalerService`, xenmods/DLSSNR-Cost-Scaler): a proxy `nvngx_dlssnr.dll` that runs Neural Rendering at a reduced scale (75 % by default, `nvngx_dlssnr.ini`) over the real runtime moved to `nvngx_dlssnr_real.dll`, plus `dlssnr-companion.addon64`. Upstream deploys it right after an NR method install when the per-game toggle is on, and removes it before that method uninstalls.
- Linux: Neural Rendering versions box → **NR Cost Scaler** row (shown only when the game has a Neural Rendering method RHI installed, or the scaler): **Install** / **Remove**, through the operation gate and the update history like every component. It follows sync's one-owner `nvngx_dlssnr.dll` rule (#157): a **layer, never an owner** — it needs an owner (ShortFuse, DLSS5 Feeder, OptiScaler DLSS NR; F5 DLSSNR joins with sync's rule), refuses when the owner's file no longer matches the owner's record, moves that file to `_real` unchanged and records it under its own record (`ManagedComponentKind.NrCostScaler`), and while it is installed the owner's install/reinstall, update, NR DLL swap and removal are refused ("Remove NR Cost Scaler first…"). Removal puts the owner's file back byte for byte (so the owner's hash check passes again) and removes the INI even if the user changed the scale; a proxy or add-on that changed since install is left alone and the removal refused.
- Download: the latest release under its own GitHub host policy, the zip checked against GitHub's published digest and cached through `CacheStamp`; the three files extracted capped and CRC-checked into a fresh staging folder, all before the write gate. Install and removal are journaled (every file tracked, writes declared, `BeginWrites` before the first change) and roll back as a whole (tested with a failed record save after the files moved and Cancel pressed).
- Library moves: "Repair after move" is layer-aware — while a scaler record lists the owner's `nvngx_dlssnr.dll`, the owner's file is checked under `nvngx_dlssnr_real.dll` (`NrCostScalerService.ContentPath`), so both records are rebased and the scaler can still be removed afterwards. Removal commits in one ledger write (scaler record out, owner record stamped with the removal), so a crash never leaves files without a record. Update All: an owner's update found while the scaler is installed is reported as "held by NR Cost Scaler", not attempted and not a failure.
- Deviation, safe and reversible: the scaler is installed on its own button after the method instead of "toggle first, then install the method" (the layer rule makes the order explicit and needs no change in each owner's install path). Since #199 Update All and the background pass update it (see #199 below).

### #158 — RTX Encore (Beta) (2.8.6)

- As upstream: SilyNoMeta's RTX Encore from its newest non-draft GitHub release (every release so far is a prerelease), installed under a DLL name chosen per game (`version.dll` by default), optionally with NVIDIA's Neural Rendering file; Check/Update in its ⚙ dialog and in Update All, update history.
- Checks: the zip against GitHub's digest and the release's SHA256SUMS, the DLL by RTX Encore's own version resource; the Neural Rendering file is NVIDIA's exact 310.8.0 (pinned SHA-256) from the DLSS list. A file RTX Encore's resource identifies is never read as ReShade or OptiScaler.
- Linux adaptation: install, update and removal are journaled with a per-game Wine `native,builtin` override; a foreign file under the chosen name is kept as `<name>.original` and put back. Names the game's API cannot load, Bink names and names another RHI component holds are not offered; `rtx-encore.asi` only beside an RHI ASI Loader. With its Neural Rendering file RTX Encore owns `nvngx_dlssnr.dll` under the one-owner rule (ShortFuse, DLSS5 Feeder and OptiScaler DLSS NR/F5 refuse; the NR Cost Scaler refuses and hides), and the DLSS panel, Quick Apply, batch and Restore leave its files alone.
- The row is shown only where it can apply (a 64-bit DirectX 11/12 or Vulkan game that ships its own DLSS, with a confirmed patch target); an RTX Encore RHI installed stays listed. Every note says it is not yet confirmed on Linux: frame generation and Neural Rendering may work through Proton's DLSS, Smooth Motion cannot (it needs the Windows driver).
- Rollback: a build older than wave 4 forgets RTX Encore's saved name and Neural Rendering choice (and the saved OptiScaler DLL name) for games where it is not installed the first time it saves a ReShade DLL name; it cannot update or remove RTX Encore and drops RTX Encore's install record the first time it saves any record, after which even this build cannot remove it (the `.original` and Wine override are left behind). Remove RTX Encore and switch No Addons games back to Stable or Nightly before rolling back.

### #91 — ReShade "No Addons" channel

- Ported (upstream `NormalReShadeUpdateService`, per-game channel "No Addons"): the ReShade profile's channel list has **No Addons**, the newest reshade.me build without add-on support (`/downloads/ReShade_Setup_<v>.exe`, the link without `_Addon`). It is staged, stamped and cached apart from the add-on build (`reshade/noaddons/<v>`), so an outage fallback or a cache reuse never mixes the two; Check Update and Update All compare it with the No Addons link on reshade.me. The setup is extracted like the add-on setup and accepted on the same reshade.me host policy (reshade.me publishes no digest; RHI records the SHA-256).
- As upstream, ReShade add-ons are not offered for a No Addons game: RenoDX, ReLimiter, Display Commander, DOF Fix, Luma, ShortFuse, the DLSS5/MFG add-ons and the Addon Manager selection are refused with a plain reason and their install buttons are disabled with that note (upstream greys them out).
- A game can switch to No Addons with add-ons still installed (as upstream). Linux difference (owner decision #170): the switch turns them **off** — each add-on file RHI installed (component add-ons and the Addon Manager's) is renamed in place to `<name>.rhi-off`, kept byte for byte, never loaded or deleted; the add-on records name the renamed files, saved in the same ledger write as ReShade's record and journaled with ReShade's install (a failure or crash puts them back). Switching back to a channel with add-on support turns exactly those back on. The status line says how many were turned off or on; a file already holding the other name refuses the switch before anything changes. While off, an add-on's row says so, it is not updated or reinstalled (Update All lists it as held by ReShade No Addons), and Remove still deletes it (both ShortFuse Remove buttons). A version-pin swap (Feeder, DX11 Bridge, ShortFuse) and ShortFuse's ZZZ load-order toggle are refused while it is off, with the same plain reason, so nothing puts a loadable copy back. If the Addon Manager's saved list cannot be read during a switch to or from No Addons, its add-ons are left as they are and the status line says so. Upstream leaves them in place to stop loading silently. The channel can also be the Settings default, like the other channels (`LinuxAppSettings.Normalize` keeps it).

### #172 — OptiScaler DLL name (upstream DLL-name dropdowns)

- OptiScaler's ⚙ settings have a **DLL name** dropdown, like ReShade's (#120): **Automatic (dxgi.dll)** by default, or any of upstream's `SupportedDllNames` (dxgi, winmm, d3d11, d3d12, dbghelp, version, wininet, winhttp). Names a file of another RHI component already uses on the game are left out (RHI's own ReShade is not: it moves aside to `ReShade64.dll` for OptiScaler as before), and a saved name that became taken is skipped for the automatic name, which the install result says in a plain sentence naming the component that holds it. Automatic stands for dxgi.dll, or for the first free name while another RHI component holds dxgi.dll (the dropdown shows that name). Saved per game in `dll-names.json` beside ReShade's choice; the install takes it and records it, update and removal follow the record; while OptiScaler is installed a choice renames it in place (#196). Control UE's frame generation still installs it as `winmm.dll` (#136).

### #120 — Per-game proxy DLL name for ReShade (upstream DLL-name dropdowns, 2.7.6)

- Ported for ReShade (phase A): the ReShade profile has a **DLL name** dropdown with upstream's list (`dxgi`, `d3d9`, `d3d10`, `d3d11`, `d3d12`, `opengl32`, `dinput8`, `version`, `winmm`, `ddraw`, `xinput1_3`, `msvcp140`, `bink2w64`, `ReShade64`, `ReShade32` `.dll`; the other bitness's ReShade name and `bink2w64.dll` are hidden for 32-bit games). **Automatic** is the default and shows the name it stands for. The choice is per game (`~/.config/rhi-linux/dll-names.json`, follows the game through Repair after move) and only offered names are ever stored or used.
- Install uses the name, records it with the payload's hash and gives it its own Wine `native,builtin` override (none for `ReShade64/32.dll`, which only another mod such as OptiScaler loads). An existing file under that name is protected as before (refused unless it is RHI's or the OptiScaler coexistence case; a name another RHI component holds, such as RE Framework's `dinput8.dll`, is refused naming that component). Never a second ReShade: with no RHI ReShade on the game, ReShade not installed by RHI under any offered name (any spelling) refuses every install path (profile Apply, the Luma/ShortFuse dependency, a manifest name) before any download; RHI's own ReShade keeps its recorded name. Linux deviation: upstream adopts a ReShade it finds already installed under another name; RHI Linux refuses instead (the fork's rule never to take over or discard content RHI did not install, and two ReShades would load twice), says nothing changed and names the file with the two choices (remove it, or keep using it). Keep this refusal when syncing upstream. `ReShade64.dll` chosen with RHI's OptiScaler installed is the coexistence case (OptiScaler's `LoadReshade` on, off again on removal). Update keeps the recorded name; removal deletes it and restores its override; a changed payload blocks both.
- Every consumer that looked for ReShade by fixed names finds it under any name: ShortFuse's payload move, the RenoDX / add-on / Addon Manager "ReShade present" checks, the component scan (another offered name counts only with ReShade's signature and without OptiScaler's, since OptiScaler mentions ReShade), Repair after move and its guard, and Update All's fingerprint. Luma still skips the ReShade a package bundles and refuses a package file with ReShade's chosen name; the DX9/dgVoodoo2 move still needs ReShade at `d3d9.dll` and refuses otherwise, changing nothing, with a plain next step (remove ReShade, set its DLL name to d3d9.dll, install it again).
- Manifest `dllNameOverrides` (`reshade`) take effect as upstream: the next install uses the manifest's name unless the user chose one. Linux deviation: a manifest name the game's graphics API would not load is not used (upstream sets `dxgi.dll` for the DX9 titles Medal of Honor: Airborne, The Witcher 2 and Vanquish, which it runs through dgVoodoo2; RHI Linux moves ReShade to `dxgi.dll` only when Luma or the DLSS5 Feeder installs dgVoodoo2); the tooltip says so. `dc` names do not apply (Display Commander is a ReShade add-on on Linux).
- In-place rename and Reset DLL names: ported in wave 7, see #196. Not ported: the automatic rename of installed files when the manifest changes (an installed ReShade keeps its name until the user picks another).
- Phase B, OptiScaler: installable under upstream's `SupportedDllNames` (`dxgi`, `winmm`, `d3d11`, `d3d12`, `dbghelp`, `version`, `wininet`, `winhttp` `.dll`) with that name's Wine `native,builtin` override; the name is recorded (`OptiScaler.ProxyName`; older records = `dxgi.dll`) and update/removal follow it; RHI's ReShade at that name is chained as `ReShade64.dll` and moved back to it on removal; a name another RHI component holds is refused naming it. Used by Control UE frame generation (`winmm.dll`, #136). The OptiScaler DLL-name dropdown (upstream's Game Overrides "OS DLL" row) landed in wave 4, see #172.

### #97 — OptiScaler per-GPU INI templates (feature-parity backlog)

- Ported: Settings → DLSS has upstream's **GPU type** (NVIDIA / AMD / Intel) and **DLSS inputs** (Yes / No, shown for AMD and Intel only; defaults NVIDIA / Yes, as upstream). A new OptiScaler install deploys, as the game's `OptiScaler.ini`, the user's template for its channel and GPU setup from RHI's INIs folder (`~/.config/rhi-linux/inis/`), named as upstream: `OptiScaler[_nightly|_dlssnr|_f5].{nvidia|amd-dlss|amd-nodlss}.ini` (Intel uses the AMD files, as upstream). A template is created from upstream 2.8.7's own file the first time it is needed and never overwritten, so the user's edits apply to every later install; **Open INI templates folder** creates any missing ones and opens the folder (upstream seeds all twelve at start-up; RHI writes nothing until an install or that button needs it). The 12 upstream files are 7 distinct ones; RHI ships those 7 (GPL-3, as this project) and maps the names.
- Unchanged: `OptiScaler.ini` stays the user's file on the record (never overwritten by Update All), a game's own `OptiScaler.ini` is kept as `.original` and put back on removal, and LoadReshade (chain) / LoadAsiPlugins are still set on the deployed copy: `LoadAsiPlugins=true` wins over a template that sets it false, and the Settings note on templates says so (#173). A template that cannot be prepared (folder unwritable) falls back to the package's `OptiScaler.ini`, and the install line says so.
- Hotkey row: ported in wave 5 (#187) — Settings → DLSS/Streamline → **OptiScaler menu key** sets `[Menu] ShortcutKey` in every template and new install, and **Apply to all games** in every game with RHI's OptiScaler; see #187 below.

### #98 — OptiPatcher auto-deploy (feature-parity backlog)

- Ported: every OptiScaler install also puts the newest OptiPatcher (`optiscaler/OptiPatcher`, `rolling` release, its single `OptiPatcher.asi`) into `plugins/` beside the game exe, as upstream 2.8.7 (install step 7). Every install sets `[Plugins] LoadAsiPlugins=true` in `OptiScaler.ini`, as upstream, also when OptiPatcher was not deployed (unreachable, or a `plugins/OptiPatcher.asi` of the user's own, which then loads). The build is the release notes' "Build commit" (upstream's version key); the file is cached per build through the stamped cache with GitHub's published SHA-256 checked, must be a 64-bit Windows DLL, and is downloaded under its own `DownloadSources.OptiPatcher` policy (GitHub release hosts). It is part of the OptiScaler record (`OptiScaler.OptiPatcherVersion`, `Download.OptiPatcher.*`): removed with OptiScaler, journaled with it.
- OptiPatcher being unreachable never fails OptiScaler (upstream logs and skips it); the install line says it was not deployed. A `plugins/OptiPatcher.asi` RHI does not own is left as it is.
- "Auto-updates silently": upstream re-copies a newer rolling build into every game that has it. On Linux a newer build makes OptiScaler's update check report an update (`OptiPatcher update available: old → new`; the check reads the release's build and digest only, never the file, as upstream `CheckOptiPatcherUpdateAsync`), so Update All and the opt-in background component updates refresh it; an install that has no OptiPatcher (before #98) does not gain one on update (upstream only refreshes existing copies). A pinned nightly (#156, Control UE FG) stays as it is, OptiPatcher included, and is never asked about.

## Parity notes (upstream 2.8.7 residuals)

<!-- w5/update-policy notes -->

### #177 — Follow newest DLSS / Streamline (upstream `RunDlssAutoUpdateAsync`, `AutoUpdateDlss`/`AutoUpdateStreamline`)

- Upstream: after each background scan, compares the newest DLSS and Streamline version in the DLSS manifest with `LastKnownNewest*`; the first run only seeds it; when the newest changed, every game whose SR/RR/FG DLL (or Streamline interposer) is exactly the previous newest is swapped to the new newest, games on any other version (picked by hand, the game's own, 1.x) are left alone. Two Settings combos, both Off.
- Linux: Settings → DLSS/Streamline → **Follow newest DLSS (SR/RR/FG)** and **Follow newest Streamline**, both off by default. A pass runs after start-up, every Full Refresh and every background pass (the background loop now runs while component updates or either toggle is on; turning a toggle on runs one at once, which seeds). Its manifest check runs without the busy gate; only a pass that found a newer version takes the gate (a background operation, Cancel between games) and swaps files. Each swap is one automatic Updates entry ("DLSS SR (nvngx_dlss.dll) 310.4.0 → 310.5.2"; Streamline one entry per folder).
- Differences, all deliberate: one baseline per family (SR, RR, FG, Streamline) in its own file `~/.local/share/rhi-linux/dlss-follow.json`, never in settings.json — the manifest's SR/RR/FG lists do not always share their newest version (RR lacks 310.8.0), and upstream's single DLSS baseline would then ask RR for a version its list does not have. A baseline moves only after a fetch the network answered (a download or a 304): a cached copy used offline never moves it. Targets are the Quick Apply set (manifest path overrides, `dlssSkipGames`, no `OptiScaler/` folder, no ShortFuse/DLSS5 Feeder Full stack) minus every file any RHI record of the game lists; versions are read from the DLL's own version resource and compared part by part (the manifest's `310.9.16` = the DLL's `310,9,16,0`); NR stays out (one owner per game; upstream has it behind a developer flag). The newest only moves forward: a manifest whose newest is older than the baseline (a release pulled, a stale or reordered list) moves nothing (upstream follows any change). A game a pass skips — running, an Xbox title its installer app is busy with, or the newest DLL could not be downloaded — is held under its own record key: the next pass follows that game alone from the version its file was on, never another game's file that merely sits on that old version (a version picked by hand, a game added later); a skip that repeats for the same reason is reported once (the status line names why; a failed download writes one Updates entry). A swap that fails keeps the game's file, is logged once (status line, rhi.log, Updates) and the baseline still advances (upstream). Turning a toggle off forgets its baseline, so turning it on later seeds afresh instead of following from a version that was newest long ago. Every payload is downloaded before the first game file changes.

### #178 — Update inclusion, per game and for every game (upstream `ExcludeFromUpdateAll*`, `GlobalSkip*Updates`, `UpdateInclusionHelper`)

- Upstream: Settings → **Update Inclusion** (Global Update Inclusion dialog: ReShade, RenoDX, ReLimiter, Display Commander, OptiScaler, RE Framework) skips a component in Update All; per game, the overrides panel's **Update Inclusion** dialog excludes RS/RDX/RL/DC/OS (+ DXVK, REF where they apply) from Update All and the silent auto-update. A component's own Update/Install button is not affected.
- Linux: Settings → Maintenance → **Update All includes** (the same six, ticked = included, all ticked by default; settings.json `GlobalSkip*Updates`). Per game: card right-click → **Choose what Update All changes…** (#209; upstream: Update inclusion…; only where it would offer a box), one box per installed RHI component Update All takes part in (every Update All family, not only upstream's five), plus **DLSS (follow newest)** / **Streamline (follow newest)** while that Follow newest toggle is on (#177) and the game has a DLSS / Streamline file Follow newest could move (known once the game has been analysed, i.e. selected); components Settings already leaves out for every game are named in a note instead of shown. Choices live in `~/.config/rhi-linux/update-inclusion.json` under the game's record key (Repair after move carries them; names a newer build wrote are kept). Update All and the background pass neither check nor update a left-out component: the summary counts it as "left out", never "current" or "could not be checked"; a running game whose components are all left out is not "deferred". The component row says why ("Left out of Update All in this game." / "… in every game (Settings)."). Install / Remove are never affected (as upstream).
- Differences: the global skip applies to the background pass too (upstream's auto-update reads only the per-game flags); upstream's side use of the ReShade exclusion (it also lets RenoDX install over a ReShade the user manages) is not needed: the fork's add-ons already accept a ReShade RHI did not install (Luma and ShortFuse keep needing RHI's own, as before). An unreadable inclusion file leaves every component out until it reads again (it was copied aside and the notice says so): updating what the user chose to keep is worse than updating nothing. The dialog then says the file cannot be read (boxes cleared and disabled, only Close), the rows say "the update-inclusion file cannot be read", and the Update All summary counts those apart from the user's own choices.

<!-- w5/catalogue-info notes -->

### #183 — Card links: PCGamingWiki, Ultra+, ultrawide fix, HDR Gaming Database, discussion page

- Upstream shows PCGW / UW Fix / Ultra+ buttons in the detail header and "Discussion / Instructions" in the card menu. The fork puts all of them in the card's right-click menu: **Discussion / instructions** (the matched RenoDX mod's `discussionUrl` in the RHI database, or the wiki row's name link), then a **Web pages** submenu with **PCGamingWiki page**, **Ultra+ page**, **Ultrawide fix** and **HDR Gaming Database page**. Each entry is listed only when the game has that page (owner rule: hidden, never disabled); its tooltip is the link. Only https links are handed to the browser.
- Sources and order are upstream's: the manifest's `pcgwUrlOverrides` / `ultraPlusUrlOverrides` / `uwFixUrlOverrides` first; Ultra+ from the theultraplace.com games page; ultrawide fixes from Lyall's Codeberg repositories (API, first 50, as upstream), then RoseTheFlower's and p1xel8ted's README indexes; the HDR Gaming Database from KoKlusz's README (name without ™/®/© and with straight quotes). Names are matched by upstream's normalisation. Every list has its own download policy (theultraplace.com, codeberg.org, raw.githubusercontent.com) with a 4 MB cap, loads in the background, is kept 24 h under `~/.cache/rhi-linux/links/` and is never waited for: until it has loaded, only the manifest answers. A failed load keeps the last good copy and is retried after 5 minutes.
- PCGamingWiki: manifest page, then `pcgw_data.json` (by name, the manifest's Steam AppID or the card's), then pages found earlier. A game none of them knows is looked up in the background when its menu opens (the entry then shows the next time): Steam AppID from the manifest, the card, a cached lookup, `steam_appid.txt` in the game folder, else Steam's store search (one request a second, `store.steampowered.com` only); with an AppID, `pcgw_data.json` again, then PCGW's `appid.php` redirect when the manifest's `pcgwUseAppId` is on, else PCGW's own search. PCGW requests share the graphics-API lookup's gate (one a second, pause on 429/503). Found pages, Steam AppIDs and definite misses (kept 7 days) live in `~/.cache/rhi-linux/links/pcgw-links.json`; a manifest `pcgwUrlCacheVersion` above the stored one drops found pages and misses, as upstream. Linux difference: upstream resolves up to 15 unknown games after every library build; the fork asks only for a game whose menu is opened.
- Linux difference: each kind of link opens only its own sites (https, exact host): PCGamingWiki pages on pcgamingwiki.com, Ultra+ on theultraplace.com, ultrawide fixes on Codeberg, GitHub or Nexus Mods, HDR Gaming Database threads and discussion pages on GitHub. A manifest override, a community README, a cached list file or a database field naming any other site is left out (upstream opens any https link). Full Refresh downloads these lists again, even when their 24 h copy is still fresh (upstream reads them once per session).

### #184 — Component ⓘ dialogs

- Component rows for RenoDX, Luma, OptiScaler, ReLimiter, Display Commander, REFramework and ReShade get an **ⓘ** button (not on a row that does not apply to the game). It opens a small dialog with that component's notes for the selected game, in upstream's order: the manifest's per-game note for the component (`gameNotes` for RenoDX, `lumaGameInfo`, `optiScalerGameInfo`, `relimiterGameInfo`, `displayCommanderGameInfo`, `reframeworkGameInfo`), then the game's wiki or database content, then RHI's short description of the component. Links open in the browser (https only; each link in a 2 s tooltip). `reshadeGameInfo` is not bound here (#186).
- RenoDX: the matched mod's notes and discussion page from the RHI database, plus the game's comment from the UE-Extended database (`RenoDXdb-unreal.json`, now read, 1 h cache) or the Unity database; a native-HDR UE-Extended game gets upstream's UE-Extended note instead of the wiki's technical notes; a mod published only on Nexus Mods shows its Nexus summary (Nexus's public GraphQL query, no account) and its page, a Discord-only mod its Discord. RenoDX and Luma link the game's HDR Gaming Database analysis (#183's list).
- Luma: the Luma wiki's special and feature notes and the manifest's `lumaGameNotes` with its link. OptiScaler: the wiki's Compatibility list (and FSR4 list, which the wiki has since merged into the main one) for the game's wiki name — the manifest's `optiScalerWikiNames`, else the name without ™/®/© — with status, upscaler inputs, notes and its wiki page. Linux difference: columns are found by their headings; upstream reads fixed column numbers, which on today's wiki (an OptiPatcher column was added) show the OptiPatcher column as upscaler inputs. Pages are read as text only (no scripts or images), capped at 8 MB, kept 24 h.
- ReLimiter and Display Commander: the three change-log entries from the installed version (`CHANGELOG.md` on GitHub, as upstream) and the releases page.
- Since #210 the ⓘ is highlighted when its dialog has something for the game (see #210 below); upstream's arrow on the install button is not ported. Every remote source is optional: one that cannot be read within 15 s is left out and the dialog still opens.
- The dialog opens at once with "Loading notes…" and fills in when the sources answer (upstream reads data it already loaded and fetches only a Nexus summary before showing it); while it is open a further ⓘ click brings it forward instead of opening a second one. The RHI database's `nexusUrl` also holds GameBanana pages, so that button is named after the site it opens ("Mod page on GameBanana" / "Mod page on Nexus Mods"; upstream always says Nexus). Mod-page, Discord, release and manifest-note links keep to their sites as in #183 (note links: the community sites the manifest uses today — Nexus Mods, Codeberg, GitHub, Ultra+, PCGamingWiki, GameBanana, Discord and the Steam store). Full Refresh also downloads the OptiScaler wiki and UE-Extended database again and forgets the session's change logs.

### #197 — Available HDR mods: UE-Extended rows and Nexus/Discord-only RenoDX mods

- The RenoDX column now lists every named mod of the RHI database (`RenoDXdb.json`), also the ones RHI cannot download because their author publishes them only on Nexus Mods or Discord; their row's Download button opens that page (upstream: download, else Nexus, else Discord). Only https links are offered.
- Games of RHI's UE-Extended database (`RenoDXdb-unreal.json`, RankFTW/rhi-repo, read under the component-notes download policy, 1 h cache, last good copy offline) join the RenoDX column with ✓ or 🔨 by their `Status` and no link, as upstream; a named mod for the same game keeps its own row. Order as upstream: named mods, UE-Extended, Unity, then Luma merged in by name. The list itself is built once by the app (`AppComposition.HdrModsCatalog`) and shares the UE-Extended database instance with the ⓘ dialogs. Since #256 (upstream 2.8.8) the Download button is gone: the RenoDX ✓/🔨 opens the mod's own link, and a UE-Extended, Unity or Source row's tick opens the RenoDX wiki's mod list; #257 adds the Source engine database's games after the Unity ones.

### #185 — "New mods" notice

- A **New mods** button appears at the left of the toolbar's right-hand group (where upstream puts "New Mods Available") when the RenoDX database (mods with a download or a Nexus Mods page, as upstream), the Luma wiki or the Ultra+ games list (#183's list) has mods the user has not marked as seen; with nothing new it is not in the toolbar at all, nor in the '…' menu (owner rule: hidden, never disabled). It joins the toolbar's overflow like every other button when the row is full. Its tooltip gives the count.
- The button opens the list: one section per catalogue (RenoDX, Ultra+, Luma, as upstream), at most 30 names each and "… and N more". **Mark as seen** remembers every listed mod and hides the button; **Close** keeps it, as upstream's Dismiss / Close.
- The seen sets live in one file, `~/.local/share/rhi-linux/seen-mods.json` (upstream keeps three). The first time a list is read it is only remembered, so the first start shows no notice; a list that cannot be read (offline) is skipped and never remembered empty; an unreadable file is kept aside and no notice is shown that session. The check runs once after the library has loaded (upstream also re-checks on its background refresh; the lists behind it are refreshed at most daily).

<!-- w5/ini-presets notes -->

### #181 — INI templates, apply to all games, effect list style

- Ported: RHI's INIs folder (`~/.config/rhi-linux/inis/`, beside the OptiScaler templates) holds upstream's `reshade.ini`, `reshade.rdr2.ini`, `reshade.vulkan.ini`, `relimiter.ini` and `DisplayCommander.ini`, created from upstream 2.8.7's files the first time they are needed and never overwritten. A ReShade install with "Manage ReShade.ini" on merges the template into the game's ReShade.ini: a new file is a copy of the template (as upstream `MergeRsIni`); into an existing file it adds only the keys the file lacks, so the game's own values stay (#208, owner decision; upstream replaces every template key), and every other key stays. The ⚙ **Deploy ReShade.ini** still writes every template key over the game's value, as upstream (the user asked for the template). Red Dead Redemption 2 and Max Payne 3 use `reshade.rdr2.ini` (End opens the overlay) without its Vulkan depth `PreprocessorDefinitions` on a DirectX install. The install also writes the screenshot folder (when set) and the overlay / screenshot hotkeys when they differ from Home / Print Screen, as upstream. A new ReLimiter / Display Commander install copies its template. The ReShade, ReLimiter and Display Commander rows get a ⚙ with **Deploy ReShade.ini / relimiter.ini / DisplayCommander.ini** and the INIs folder; Settings → ReShade has the mass deploy for the three files (every game where RHI manages the component, asked once with the count), **Effect list style** (Tabs / Tree, `[OVERLAY] VariableListUseTabs`, default Tabs) and **Apply to all games** (screenshot folder, both hotkeys and the effect list style into every game's ReShade.ini and its numbered `ReShade2.ini`…, RDR2 / Max Payne 3 keep their End key; settings saved first, as upstream).
- Linux deviations: edits keep every comment, blank line and duplicate key (upstream re-serialises the file). The two shader search-path lists are merged entry by entry instead of being replaced, and RHI records what the template added, so removing ReShade takes back exactly that; the game's own `PreprocessorDefinitions` is never stripped (upstream strips every such line). A Tree effect list is also written at install (upstream applies the style only through "Apply to all games", so a new install got the template's Tabs). A user-locked (read-only) INI is written and stays locked; a symlinked one is followed only to a same-named file inside the game's folders (for ReShade.ini also `~/.config/ReShade`, one rule for every path that writes it). The files of one game are written whole or not at all (a failed write puts back the ones already written). Numbered INIs are `ReShade<N>.ini` only (upstream's `reshade*.ini` pattern also rewrote `ReShadePreset.ini`). Each game is refused where an install would be (no confirmed target, a moved game, an Xbox title its installer app is busy with, a native Linux game); a batch is cancellable between games and reports updated / skipped / failed counts, details in `rhi.log`. Mass deploy, the ⚙ and Apply to all games cover only games where RHI installed the component (upstream: wherever it was detected); a copy the user installed is left alone. Deploy relimiter.ini / DisplayCommander.ini never loses the game's file (upstream overwrites it): a file that changed since RHI wrote it is replaced only after an inline yes (the mass deploy's question counts them) and is kept beside it as `<name>.rhi-backup-<utc>`, which the ⚙'s **Restore earlier <file>** puts back; deploy and restore are journaled on the component's record. Apply to all games asks inline with the number of games first (upstream writes at once).
- Not ported: upstream's per-game "keep ReShade.ini updated" lock (no Linux row yet).

### #188 — ReLimiter global settings

- Ported: Settings → Shaders/Add-ons → ReLimiter has upstream's four globals: **On-screen display key** (default F12; picked with the same key editor as ReShade's hotkeys and stored in ReLimiter's own `Ctrl+Alt+Shift+Key` form), **Shared presets** and **DLSS info on the display** (Off / On, default Off), **FPS cap** (Off, upstream's 14 VRR presets 59–431 FPS, or Custom 20–1000; the value box shows only for Custom). **Apply to all games** saves them and writes `[FrameLimiter] osd_toggle_key`, `shared_presets`, `dlss_info_hooks` and `target_fps` (removed when Off) into every game's `relimiter.ini` beside the add-on and RE Framework's `_storage_/relimiter.ini`, then into the user's `relimiter.ini` template so later installs start with them, as upstream.
- Linux deviations: only those four keys change (comments and every other key stay); only games where RHI installed ReLimiter are written, after an inline question with their number; each game is refused where an install would be, a game with a `relimiter.ini` link leading out of the game is skipped whole (a failed write puts back the game's files already written), a batch is cancellable between games and reports counts. Upstream saves each dropdown the moment it changes; here they are saved with Settings → Save or Apply to all games.
- Not ported: the per-game FPS cap and DLSS info overrides of upstream's ReLimiter ⚙ (the ⚙ here deploys the template).

### #180 — ReShade presets

- Ported: presets live in `~/.config/rhi-linux/inis/reshade-presets/` (upstream's `inis/reshade-presets`). The ReShade row's ⚙ installs one into the game (copied beside ReShade and selected with `[GENERAL] PresetPath=.\<name>`), opens the folder and lists the presets RHI installed there with Remove. A preset `.ini` dropped on RHI is checked (upstream `PresetValidator`: a `Techniques=` line with at least one `name@file.fx`) and installed into a game the user picks (the selected game first); it is kept in the folder once Install is chosen (Cancel keeps nothing). "Also add the shader packs it needs" (on by default) reads every `Techniques=` line (upstream `TechniquesParser`), matches the effect files against each shader pack's files (upstream `ShaderResolver`, any case; a pack not downloaded yet is fetched for its list) and ticks the matched packs for the game through the Shaders/Add-ons apply (dependencies follow as there); effects no pack has are named. Settings → ReShade → ReShade presets installs one preset into every game whose ReShade RHI manages, with the same option (upstream `MassPresetInstall`), asked once with the count.
- Linux deviations: presets go only into games whose ReShade RHI manages (the preset list is kept on ReShade's record, so ReShade updates keep it and the copy is journaled: a crash or a failed save takes the copy and the ReShade.ini change back; a ReShade.ini linked to the user's shared `~/.config/ReShade` file is journaled at that file, so the link stays a link and the shared file comes back byte for byte, #213). A preset already in the presets folder under the same name (any case) is never overwritten by a drop (upstream overwrites; ReShade names every preset `ReShadePreset.ini`): the same content is reused, other content is kept as `Name (2).ini`… and the line says so. A game file of the same name (any case, as Wine looks names up) that RHI did not write, or that the user changed after RHI put it there (ReShade saves overlay tweaks into the preset), is never overwritten (upstream overwrites); Remove deletes only an unchanged copy and clears `PresetPath` only while it still names that preset. Removing ReShade leaves installed presets in place (they hold the user's settings). Upstream's per-game shader mode switch to "Select" maps to the game's own pack selection, which the fork already keeps per game.

### #189 — Luma settings (HDR on first boot, TAA)

- Ported: the Luma row of an Unreal Engine game (manifest engine hint) whose Luma RHI installed gets upstream's ⚙: **HDR on first boot** — Default removes `[Luma] EnableHDR` and `DisplayMode` from ReShade.ini so Luma decides, Off writes both as 0, On as 1 (what the install writes, as upstream: the install's values are unchanged) — and **TAA** — On writes `r.DefaultFeature.AntiAliasing=2` and `r.PostProcessAAQuality=4` under `[SystemSettings]` in Engine.ini where they are missing (upstream `ApplyEngineIniCustomKeys`), Off takes them out. The ⚙ is hidden for other Luma games (upstream shows an empty dialog there), and TAA is hidden when no Engine.ini location can be found for the game.
- Linux deviations: both settings are kept on Luma's record, journaled with the file edits (a linked ReShade.ini or Engine.ini at the file the link leads to, never the link, #213): a Luma update keeps the choice (Default stays Default; TAA keys are not reconciled away with the wiki keys), and removing Luma puts back the `[Luma]` values from before RHI and removes the TAA keys RHI wrote. Off removes only TAA keys RHI wrote that still hold its value (upstream removes them whoever wrote them); the result line says when keys from before RHI stay. Engine.ini goes through `WriteUserEngineIni` (a user's read-only lock is kept). TAA state is read from the files and the record, not from a separate per-game list.

### #182 — Peak brightness, RenoDX settings parity

- Ported: Settings → ReShade → RenoDX peak brightness: **Peak brightness (nits)** (0 = not set), **Auto**, **Write when RenoDX is installed** (Off / On, default On, upstream "Auto-apply peak nits on deploy") into presets 1–3 (default all three; the boxes show only while it is on) and **Apply to all games**. A RenoDX install or update writes `ToneMapPeakNits` into the chosen `[renodx-presetN]` sections (created when missing, as upstream `ApplyPeakNits`); Apply to all games writes it into every game whose RenoDX RHI installed. The RenoDX ⚙ gets **Maximum nits in this game** (upstream "Set Maximum Nits": every `[renodx-presetN]` in the file, or preset 1) and, for Unreal Engine games the manifest does not bar, the **UE-Extended** switch (upstream `ToggleUeExtended`): RenoDX is reinstalled through the normal update path with the choice, which that update's own record keeps (a failed reinstall changes nothing) (UE-Extended = upstream's default `marat569.github.io/renodx/renodx-ue-extended.addon64`); updates keep the choice and do not report the catalogue's pick as an update.
- Auto on Linux: Windows' `DisplayMonitor.MaxLuminanceInNits` has no direct equivalent, so RHI reads each connected monitor's EDID (`/sys/class/drm/card*-*/edid`, read-only: the CTA-861 HDR Static Metadata block's desired content max luminance, `50·2^(CV/32)` nits) and prefers the peak brightness the user set for that very monitor in KDE's display settings (`~/.config/kwinoutputconfig.json` `maxPeakBrightnessOverride`, matched by the EDID's MD5 as KWin keys it): many TVs declare HDR without a luminance. Several monitors show a picker; none says so. Values are capped at 10000 nits, the box's limit.
- Linux deviations: every write is owned through RenoDX's per-key state on its record (one state per preset section), so removing RenoDX puts back the value from before RHI; an install or update does not overwrite a value changed in RenoDX's overlay since RHI wrote it (upstream overwrites at every ReShade.ini merge), while Apply to all games (asked inline with the number of games) and Set are explicit and write it whatever is there. Upstream also writes the global value into ReShade.ini at a ReShade install whether or not RenoDX is there; RHI writes it with RenoDX. The UE-Extended switch Off swaps a UE-Extended pick for the generic Unreal add-on (upstream restores the card's previous mod; the fork's catalogue picks UE-Extended only from a manifest override). Batches are cancellable between games and report counts.
- Not ported: manifest `componentUrls.ueExtended` (not in the fork's manifest policy; the default URL is used). Upstream's RTX HDR rows in the RenoDX ⚙ (NVIDIA driver feature, not on Linux). UE-Extended's own `[renodx]` native-HDR keys and Engine.ini HDR keys at install, with the ⚙ HDR row: ported in wave 8 (see #218 below).

<!-- w5/shell-launch notes -->

### #190 — Edit game: name, wiki mod name, bitness

- Ported: Edit game has a **Name and bitness** block (upstream's Game Overrides name/wiki/bitness rows): **Game name** (what the card, the details header, search and sorting show; search still finds the detected name), **Wiki mod name** (the name RenoDX wiki lookups use; wins over the manifest's `wikiNameOverrides`, and clearing it brings the manifest's back) and **Bitness** (Automatic / 32-bit / 64-bit). All three are library-state edits (`game-library.json` `GameEdits`), kept across rescans and Repair after move, cleared by Restore automatic detection. Bitness precedence is upstream's `ResolveIs32Bit`: the user's choice, then the manifest's override, then the exe header (`GameArchitecture.Of`; the user's choice is never stored in the manifest field).
- Linux deviations: the display name is presentation only — library keys, desktop shortcuts, launch-by-key, status lines and catalogue lookups keep the detected name (upstream renames the game everywhere and its lookups then use the new name; here the wiki name field is the lookup override). A bitness change that moves the game's effective bitness is refused while RHI components are installed (upstream uninstalls every component first; the fork never removes components as a side effect, as for a patch-target change); choosing the bitness the game already has is always allowed. The Luma lookup does not read the wiki name yet (it matches by name as before).

### #193 — Saved custom filters

- Ported: while the search box holds a search, **+ Save as filter** under the filter tabs saves it under a name (the search is the suggested name; a name is required and unique in any case, as upstream). Each saved filter is a chip there: clicking applies its search on top of the filter tab and the search box (upstream's independent second pass), clicking the active chip turns it off, and its context menu (also the menu key or Shift+F10) deletes it. Saving clears the search box and turns the new chip on, as upstream. The game count line names the active filter. Filters live in the library file (`game-library.json` `CustomFilters`, absent while there are none); which chip is on is kept for the session only. Saves follow the library-write rules (refused during Repair after move, adopted only once on disk).

### #192 — Logs, game report, help and What's new

- Ported: Settings → **Support** has **Copy logs** (upstream `CopyLogsArchive_Click`: every RHI log — `rhi.log` and its rotations, `recovery.log`, the newest 20 per-launch logs, the newest 4 MiB of each — zipped with personal details masked), **Open logs folder** and **Export game data** (upstream `ExportGameData_Click`: schema "1" JSON of every library game — folder name, exe relative to it, API and all APIs, bitness, engine, store ids, PCGW/Engine.ini overrides — zipped). The library card menu has **Copy game report** (upstream `GameReportEncoder`: upstream's "correct values first" gate as one line, an optional note, a markdown report of the game info, the corrections made in Edit game and RHI's components). **Quick start** opens **Help**: getting started, questions, credits and licences (upstream's About credits that apply on Linux, plus the Linux port and the UI toolkit; Donate is unchanged, upstream's authors only) and **What's new**, which shows the fork's own `CHANGELOG.md` (embedded at build time); clicking the version in the status bar opens it too, as upstream's patch notes.
- Masking (upstream `CrashReporter.SanitisePath`, Linux form): the home folder becomes `~`, the user name `[user]`, Steam `userdata/<id>` and SteamID64s placeholders, token-shaped strings `[token]`, and the private Xbox installer app's name a neutral placeholder; an Xbox card's report leaves its launch command out.
- Linux deviations: files are written whole as new files (never replacing one, mode 0600) into RHI's support folder `$XDG_STATE_HOME/rhi-linux/support/`, never into a game folder; upstream puts the file itself on the clipboard, RHI-Linux puts the file's path there (a report: its text), and when the session has no clipboard the line says where the file was saved. The report itself is in English, as upstream, for the people who read it.

### #187 — OptiScaler presets and the global menu key

- Ported: the OptiScaler ⚙ has upstream's **Presets** row (four global slots in `~/.config/rhi-linux/optiscaler-presets.json`; first run offers upstream's "DLSS Enabler" slot — FG input = upscaler, FG output = DLSSG, Nvngx replacement = Enabler, Streamline / DLSS Enabler on — and writes nothing until a slot is saved). Per slot: a name, **Save** (captures every ⚙ setting of this game except the menu key) and the slot's button, which applies it through the ⚙'s own setting path, the Streamline / DLSS Enabler stack and its version first; the ⚙ reopens to show the result. Shown where upstream shows it (Nightly, DLSS NR and F5 channels). Settings → DLSS/Streamline → **OptiScaler menu key** (upstream's hotkey row: Insert, Delete, Home, End, Page Up/Down, F1–F12 as virtual-key codes, plus OptiScaler's Automatic and Disabled): the key every INI template and new install carries; **Apply to all games** saves it and writes it into every template and every game's RHI-managed `OptiScaler.ini` (one game per unit, Cancel between games, a refused or unwritable game keeps its file and is counted). The ⚙'s per-game menu key lists the same keys.
- Linux deviations: the default is **As in the INI template** (nothing is rewritten until the user picks a key; upstream defaults to Insert, which is what the shipped templates' `auto` means anyway). A preset does not carry the channel (changing it reinstalls OptiScaler on Linux; choose the channel first) nor the DLSS NR runtime fields (the fork's NR settings live outside the ⚙); a captured setting the game's ⚙ does not offer, or a value it does not list, is left out and counted. A template the user locked read-only gets the key and stays locked (the user-locked INI rule); a locked game `OptiScaler.ini` is refused and counted, as for any ⚙ change.

### #191 — Resolution auto-toggle

- Ported: the HDR row has **Change resolution while playing** and a resolution (upstream's per-game RES toggle; off by default, saved with the game's HDR profile in `game-library.json`, follows Repair after move). A direct launch from Play switches the primary output to that size before the game starts and back when its launch command ends; with Gamescope chosen in HDR the size goes to gamescope as `-W/-H` and the desktop is not touched; a store hand-off (Steam, Heroic, Lutris, the Xbox app…) is never switched around, because RHI does not see the game close — the line under the toggle says so and points to Gamescope, whose launch options carry the size.
- Linux form: upstream calls Windows' `ChangeDisplaySettingsEx` on the primary display. RHI-Linux uses the desktop's own tool: `kscreen-doctor` on KDE Plasma (the primary output by its priority) or `wlr-randr` on wlroots compositors (sway, Hyprland, river, Wayfire, labwc…; the first enabled output), at the current refresh rate when that size offers it, else its highest. The size list is the display's own sizes as that tool lists them at start-up (upstream lists the display's modes too); a size saved earlier that the display lacks stays in the list; without the tool's list a fixed list is shown. The toggle is hidden where it can never apply: a store hand-off card without gamescope installed, or a desktop with neither a usable display tool nor gamescope (GNOME and other desktops; X11 outside KDE is not switched, no `xrandr`).
- Going back: the mode to go back to is written to `$XDG_STATE_HOME/rhi-linux/display-mode.json` before anything changes (no record, no switch), by resolution and refresh rate (kscreen-doctor's own `W`x`H`@`refresh` mode name, never its mode number, which can name another mode after a reboot or a monitor change). The launch shell that runs the game puts that mode back itself as soon as the game's command ends, so the display goes back even when RHI was closed meanwhile; RHI then only checks it is back and removes the record. A switch that fails or times out tries to go back at once and keeps the record unless that worked; a failed restore keeps it. A second switch is never stacked on one not yet put back. If RHI crashed and the shell's restore did not happen, the next start puts the mode back once the recorded game process has ended (a process whose start time could not be recorded is never waited on, so a reused process number cannot hold it back). Output names and modes from the tool, and every record read back, must be in the shapes RHI writes; anything else is never run, and an unreadable record is set aside (copy kept, plain status line) instead of blocking later switches.
- Limit (differs from upstream): upstream follows the game process that survives when the started program exits (`MonitorProcess`). RHI-Linux puts the display back when the launch command ends, so a game whose launcher stub starts the real game and exits at once (or a wrapper that daemonises) gets its display back early; such games can use Gamescope in HDR, which carries the size without switching the desktop.

<!-- w5/reshade-core notes -->

### #92 — ReShade for Vulkan games (implicit layer)

- Ported, adapted to Wine/Proton (spike: Wine's own `vulkan-1.dll` loads no Windows layers; the Khronos loader reads
  implicit layers only from HKEY_LOCAL_MACHINE under Wine, never HKEY_CURRENT_USER; Proton's DXVK and vkd3d-proton load
  `winevulkan.dll` directly, so DirectX games never see the layer — except with DX9 HDR (#200), whose DXVK HDR build asks
  for `vulkan-1.dll` first). Upstream registers one global layer for the whole
  PC; RHI Linux sets it up per game: the Khronos Vulkan loader (`vulkan-1.dll`, newest from LunarG's Vulkan runtime)
  beside the executable with a per-executable `vulkan-1=native,builtin` Wine override, the layer (`ReShade64.dll`/
  `ReShade32.dll` and upstream's `ReShade64.json` manifest) in the prefix's `C:\ProgramData\RHI-Linux\ReShadeVulkan\<game>\`,
  registered under `HKLM\Software\Khronos\Vulkan\ImplicitLayers` (`Wow6432Node` for 32-bit games) in the prefix's
  `system.reg`, and `ReShade.ini` beside the game, merged from the user's `reshade.vulkan.ini` template (#181, depth
  settings kept), as upstream's Vulkan install does; Deploy ReShade.ini on such a game uses that template too. The registration is visible to the whole prefix, but only a program
  that loads a native Khronos loader can see it: the game RHI set up, or (rare, in a shared Heroic/Lutris prefix) another
  game there that ships its own `vulkan-1.dll` with a native override. Games using Wine's own loader, DXVK or
  vkd3d-proton never load it.
- Offered only for a Windows game whose graphics API is Vulkan (Vulkan alone found in the executable, or the user's own
  API override set to Vulkan): the ReShade row then reads "ReShade · Vulkan" and its Install (or the ReShade profile's
  Apply) is the explicit choice. A multi-renderer game stays DirectX first; a component that needs ReShade (RenoDX, Luma
  …) never installs the layer by itself. Refused with a plain reason on Proton/Wine older than 8, an unknown runner, a
  prefix never started, or a game with its own `vulkan-1.dll` that is not a LunarG loader of its bitness (GitHub #5: one
  that is, such as The Surge 2's, is kept and used; see the lane gh-prs note). One ReShade per game: the layer is refused while a DLL
  ReShade is installed; ShortFuse (which moves ReShade's DLL) is refused while the layer is installed; OptiScaler goes in beside it (GitHub #7).
- Update swaps the ReShade DLL; the loader only when LunarG lists a newer version (offline: kept, and the line says so).
  Update All never switches a game between the DLL and the layer. Removal takes away the loader, the layer files, the
  registration (only while it still holds RHI's value) and the Wine override, all journaled; the shared
  `ProgramData\RHI-Linux\ReShadeVulkan` folders and the `ImplicitLayers` key go with the prefix's last layer. As for
  `user.reg`, editing `system.reg` leaves `system.reg.rhi-lock` and up to three `system.reg.rhi-backup-<time>` copies in
  the prefix after removal. An update also puts back a loader that was deleted. Repair after move keeps working because
  the registration names a `C:\` path inside the prefix.
- A 32-bit game in a 32-bit-only prefix (`#arch=win32`, older Wine/Lutris prefixes; never Proton) is refused with a
  plain reason: a 32-bit game's loader reads the layer from `Wow6432Node`, which such a prefix does not have. On a Vulkan
  game without ReShade the add-on rows say ReShade is installed only on request; ShortFuse is not offered there.
- Changed from upstream (PAR-D07, `e8cdedf`): changing the graphics-API override to or from Vulkan while ReShade is
  installed is refused until ReShade is removed (upstream uninstalls ReShade on the switch; RHI never removes a
  component the user did not ask to remove). Changes within DirectX are not affected.
- Not ported: upstream's global layer for every game and its footprint marker (`RDXC_VULKAN_FOOTPRINT`; the record owns
  the files, and a layer whose record is gone is recognised by the game's own layer folder in the prefix next to the
  loader and `ReShade.ini`). Native Linux Vulkan games are out of scope (vkBasalt is a different tool).

### #186 — Legacy ReShade version list and manifest pins

- Ported: the ReShade profile's Legacy version is a dropdown of the RHI manifest's `legacyReShadeAvailable` (newest
  first, as upstream's "Legacy..." picker; 6.4.1 alone while the manifest is unread or lists none) instead of a free-text
  box. A version the profile shows that the list lacks (an installed legacy ReShade, a pin) stays offered.
- Ported: `legacyReShadeVersions` (Max Payne 3 → 6.4.1): a fresh ReShade install on that game, from its row, from a
  component that needs ReShade (RenoDX) or from the profile, uses that version; the profile starts on Legacy at it and
  the user may choose another channel. An installed ReShade is never changed by a pin (its own profile is re-applied).
- Ported: `reshadeGameInfo`: the manifest's ReShade note for the game is shown in the ReShade profile, with its link
  when the manifest gives one (https, on the sites manifest notes use, as the ⓘ dialog's note links), and is the text of
  ReShade's ⓘ dialog (#184).
- Changed from upstream: upstream stores the pin as a per-game channel override when it first sees the game; RHI Linux
  has no per-game channel setting outside the installed profile, so the pin applies to each fresh install instead.

## Parity notes (upstream 2.8.7, wave 7 owner decisions)

<!-- w7/smalls notes -->

### #209 — Card-menu label "Choose what Update All changes…"

- Upstream calls the per-game dialog **Update Inclusion**. Owner choice: the card-menu entry reads **Choose what Update All changes…** (PT-BR "Escolher o que Atualizar tudo muda…"); the dialog title ("Choose what Update All changes — <game>"), the saved line ("Saved what Update All changes for <game>."), the Settings → Maintenance note that points at the entry and the Update All summary part (" · N left out (your choice)") follow. Behaviour is unchanged (#178).

### #210 — Highlighted ⓘ when there are notes for the game

- Upstream (`HasRealInfoContent`, `AddonInfoResolver.GetSourceType`): per-game content = the manifest's note for that component, or the game's wiki/database entry (RenoDX: the matched mod's notes, discussion page or wiki status; Luma: wiki notes or `lumaGameNotes`; OptiScaler: the compatibility wiki row; RenoDX/Luma also an HDR Gaming Database page; native-HDR UE-Extended games); ReLimiter and Display Commander always count (change log). In 2.8.7 every clickable ⓘ is blue and the game-specific signal is a ◄ arrow on the install button.
- Linux (owner choice: highlight the ⓘ itself): the ⓘ of a row with such content gets the accent border on the pressed-state surface (existing theme brushes), and its 2 s tooltip says why ("Notes for this game about <component>…", or for ReLimiter / Display Commander "What is new in <component> from the installed version…"); other rows keep the plain ⓘ and the general tooltip (not muted: it still opens the general text). Worked out in the background from the lists the dialog reads (manifest, RenoDX/Luma catalogues, OptiScaler wiki, HDR Gaming Database; never a per-game request such as a Nexus Mods summary or a change log), so a game whose lists are still loading shows the plain ⓘ and it turns highlighted when they arrive (within the dialog's 15 s source limit) while the game stays selected; the answer is kept for the session and worked out again after a Full Refresh. A RenoDX mod published only on Nexus Mods is not highlighted (upstream's highlight does not read the Nexus summary either).
- Not built: the ◄ arrow on the install button (the highlighted ⓘ carries the same signal, and the row's Install/Remove button already sits beside up to two other buttons at 640 px).

### #202 — Shortcut icon from the game exe

- Upstream (`ShortcutService`): Steam and other games point the `.lnk` icon at the game exe (Windows draws its icon); Xbox games download store or Steam art; RHI's own icon last. Owner decision: the exe icon yes; bringing a running RHI forward on a second plain start no (not built; unreliable on KDE Wayland).
- Linux: a desktop entry cannot point into an exe, so RHI reads it (`PeIconReader`, RHI.Core): the exe's `RT_GROUP_ICON` (first group) → its largest `RT_ICON` (side, then colour depth, then size; the next one is tried when one cannot be read), PNG-format icons kept as stored, BMP icons (1/4/8/24/32 bits per pixel, uncompressed) converted to PNG with their alpha, or the AND mask as transparency when there is none (own small PNG encoder; no new package). Bounded: headers, section table, three directory levels and one icon of at most 4 MB, DIB sides up to 1024; an exe that is not a readable PE (an encrypted Game Pass exe, a native Linux binary, a malformed resource) gives nothing and the next icon is used silently. Order: exe icon, then the Steam library art (as before), then RHI's icon. The icon is written as `$XDG_DATA_HOME/rhi-linux/shortcut-icons/<shortcut name>.png` (one per game, shared by the desktop and menu entry, atomic write) and rewritten every time the shortcut is created; the older Steam-art copy of the same shortcut is removed when the exe icon takes over.
- RHI has no "remove shortcut" action (the user deletes the file): RHI's icon files whose shortcut is in neither the desktop nor the applications folder are removed the next time any shortcut is created (skipped while the desktop folder is unknown; only RHI's own `rhi-linux-game-*` files in its icon folder).

### #199 — NR Cost Scaler in Update All

- Upstream (`DlssNrCostScalerService.CheckForUpdateAsync` + `MainViewModel.BackgroundScan`/`Update`): after each background scan and on Update All, the latest xenmods/DLSSNR-Cost-Scaler release is compared with the staged one and, when newer, re-staged and copied over every game that has the scaler (proxy, INI and add-on overwritten).
- Linux: NR Cost Scaler is an Update All family (manual and background, after the methods it wraps). Check: the latest release's tag against the version RHI recorded; a release list that cannot be read is "could not be checked", never "current". Update: the proxy and the companion add-on are swapped in place for the release's (journaled, the download and checks before the first change, a failed save rolls the swap back as a whole; record, download digest and update history as every family); the owner's runtime `nvngx_dlssnr_real.dll` is never touched and the owner stays held by the scaler (#96). A proxy or add-on that changed since RHI wrote it refuses the update before anything changes; a release that no longer ships the add-on takes RHI's copy away. The per-game "Choose what Update All changes…" dialog offers it like every family (upstream has no global skip for it, so Settings does not list it).
- Difference: the INI is replaced only while it still holds what RHI wrote; a scale the user set is kept (upstream overwrites it) and the result line says so.

### #195 — Dropped or watched RenoDX add-on installs into the matched game

- Upstream (`DragDropHandler.ProcessDroppedAddon`, `AddonFileWatcher`): a dropped `.addon64`/`.addon32` (or one the downloads watcher finds) is offered for a game picked in a list — pre-selected by the add-on name (a game of two or more words with a word longer than three letters in the file name), else the selected game — then confirmed (file, game, path, the RenoDX add-on it replaces), copied into the game, recorded, and a watched file in the watch folder is deleted afterwards (`deleteSourceAfterInstall`).
- Which files get the game install follows upstream, with one difference: upstream counts any name starting `renodx` (no hyphen) as a RenoDX add-on, so a dropped `renodxfoo.addon64` replaces the game's RenoDX there; the fork needs the `renodx-` prefix and installs such a file beside RenoDX instead. Dropped: every `.addon64`, `.addon32` and `.addon` except `renodx-dlss5*` and `renodx-dlss.*` (a Luma add-on keeps the Luma install). Watched: only a `renodx-*.addon64|.addon32` game add-on (not `renodx-universal_ue`, `-devkit`, `-dlssfix`, `-upgrade`, `-mfgunlock`, `-dlss5`, `-dlss.`). Where upstream has no game install for a file, it keeps the Custom Add-ons import (#130): every other watched add-on, the two DLSS names above, and an add-on downloaded through an nxm link (#99). A dropped add-on whose name belongs to one of RHI's own component rows (RenoDX Upgrade, MFG Unlock, the devkit, DoF Fix, ReLimiter, Display Commander, DLSS5's) or a plain `.addon` that is not RenoDX's also keeps the import, which says why (RHI's row installs it; Custom Add-ons needs the bitness in the name).
- Linux, a RenoDX game add-on (`renodx-` name, as upstream's watcher) opens **Install RenoDX add-on**: the file, a list of the library games that can take it (native Linux games are left out) pre-selected by the RenoDX catalogue's add-on file for the game, then the game's whole name in the file name (the longest such name), then upstream's word match, then the selected game (otherwise nothing is pre-selected and Install is disabled, its 2 s tooltip pointing at the list), the folder it goes into, the RHI RenoDX add-on it replaces, and a note that the row's Remove takes it out and Update All cannot check it. Install goes through the operation gate, the install guards (patch target, Xbox write gate, an add-on turned off for No Addons) and the update history, into `RenoDxDeploymentService` as a local package: the RenoDX record (`Version` = the file name, `RenoDX.LocalPackage`), so Remove and Repair after move know it, and Update All counts it as "could not be checked". Refusals as a catalogue install (no ReShade, unknown bitness, a RenoDX add-on or same-named file RHI does not own, a changed RHI file, unreadable deployment records) plus the add-on's own bitness from its PE header (a file without an x86/x64 header — a saved web page, a cut-off download — is not an add-on): a 32-bit add-on for a 64-bit game or the reverse is refused with a plain reason. Only the add-on file is written, and on an Unreal game RenoDX's Engine.ini colour-grading line (#217, as upstream's drop; no `[renodx]`, Engine.ini template or Control UE step — Control's add-on is refused with a pointer to the row's Install); RHI's earlier RenoDX add-on of another name is removed in the same journaled operation (#205), before the record is saved: any failure before the save, or a crash, puts both files back.
- Linux, any other dropped add-on opens **Install add-on** (same matching and folder line; the list holds only games with ReShade with add-on support in their folder, and with none the status line says so and nothing is copied): upstream copies it into the game beside RenoDX; Linux imports it into Custom Add-ons (never over a different file) and adds it to the game's Shaders/Add-ons selection, whose journaled apply places and records it, and unticking it there takes it out. RenoDX is left alone. Its bitness must fit the game (plain reason).
- Linux (wave-7 integration with #179): the add-on is added to the game's own list. The add-ons the game gets now (from
  the global set, its own list or none) plus the dropped one become its **Choose for this game** list, so a later global
  change or Update All does not take it out again; the global set itself is never edited.
- A watched file directly in the watch folder is removed after a successful install, as upstream (the status line says so), but only while it still has the bytes RHI copied (a newer download under the same name stays); a dropped file is never touched.
- Since #216 (wave 10) a dropped or watched archive (`.zip`, `.7z`, `.rar`) offers the `renodx-`/Luma add-on inside for this same confirmed install: see #216 below.

<!-- w7/reshade notes -->

### #208 — The ReShade.ini template only fills in missing keys

- Owner decision, deliberately unlike upstream (`AuxInstallService.MergeRsIni` replaces the game's value of every key the template names): a ReShade install or update (DirectX proxy and the Vulkan layer) adds a template key only when the game's ReShade.ini lacks that key in that section, so a value the user changed (in ReShade's overlay or by hand) survives every update. A new ReShade.ini still starts as a copy of the template. The two shader search-path lists keep their entry-by-entry handling (RHI adds and takes back its own entries). The Settings values (screenshot folder, overlay / screenshot hotkeys, effect list style) are not template keys and are written as before. The explicit ⚙ **Deploy ReShade.ini** still writes every template key over the game's value (as upstream): it is the user asking for the template.

### #196 — Rename an installed ReShade / OptiScaler DLL in place; Reset DLL names

- Ported (upstream `DllOverrideService.UpdateDllOverrideNames`, Reset DLL Names): while RHI's ReShade (or OptiScaler, in its ⚙) is installed, its DLL-name dropdown stays enabled and offers Automatic and every free name; choosing one renames the installed DLL in place. The file, its per-game Wine `native,builtin` override (the new name's set, the old one restored while it still holds RHI's value; none for `ReShade64/32.dll`), the saved choice and the component's record change in ONE journaled operation, committed by the stamped record save: a failure or a crash before it puts the old name, override, choice and record back. ReShade.ini, D3DCompiler_47 and OptiScaler's other files stay where they are. **Reset DLL names** (beside ReShade's dropdown, wrapping below it at narrow widths; shown only when a ReShade / OptiScaler name of the game is saved or an installed one is not at its automatic name) puts both choices back to Automatic and renames installed DLLs back to their automatic names the same way (OptiScaler first, as upstream). RTX Encore's name is not part of it (upstream's Reset covers ReShade, Display Commander and OptiScaler; Display Commander is a ReShade add-on on Linux).
- Linux deviations (refused with a plain reason, nothing changed, where upstream renames or overwrites): a name another file or another RHI component already uses (upstream deletes the file in the way); a DLL that changed since RHI installed it; a DLL whose name RHI keeps the game's own original under (`.original`); while Wine runs for the prefix; an Xbox title its installer app is busy with. Names that cannot be taken are left out of the dropdown. The name stays (dropdown locked, reason in its tooltip) while another component decides it: ReShade chained to RHI's OptiScaler as `ReShade64.dll`, ShortFuse's `ReShade64.asi`, the DirectX 9 translation's move to `dxgi.dll`; remove and reinstall to change those. Reset DLL names is not shown for such a name (only a saved choice counts there, and Reset then clears that choice alone).
- OptiScaler renames freely while RHI's ReShade is chained to it as `ReShade64.dll` (as upstream; OptiScaler loads it by that name whatever its own). The rename also records on ReShade's record the name ReShade had when the chain was made, in the same journaled write; removing OptiScaler then moves ReShade back under that name with its own Wine override (as upstream restores ReShade's own name), never under OptiScaler's new one (`wininet.dll`, `winhttp.dll` and `dbghelp.dll` are not names ReShade loads under). Linux deviation: when another file has taken that name meanwhile, OptiScaler's removal is refused with a plain reason (remove ReShade first, or free the name) where upstream leaves ReShade as `ReShade64.dll`, which nothing loads once OptiScaler is gone. Upstream's Reset moves a ReShade that holds OptiScaler's default name aside to `ReShade64.dll`; RHI's automatic OptiScaler name already skips a name another RHI component holds (#172), so Reset never needs that move (RHI makes the chain only on install, with OptiScaler.ini's `LoadReshade`).

### #201 — ReShade for XNA games through the prefix's .NET assembly folder (Terraria)

- Ported (upstream `AuxInstallService.GacSymlink`, manifest `gacSymlinkGames`): on a game the RHI manifest lists (Terraria), ReShade's normal install takes this path: the 32-bit ReShade (`GAC_32`) goes into the game folder as `d3d9.dll` with ReShade.ini, and the DLL and ini are also placed in the listed folder (`C:\Windows\Microsoft.NET\assembly\GAC_32\Microsoft.Xna.Framework.Graphics\v4.0_…`) inside the game's own Wine/Proton prefix, where XNA loads `d3d9.dll` from; that ini copy carries `[INSTALL] BasePath`, the game folder as the game sees it (`Z:\…`), so ReShade takes its shaders and presets from the game folder. The game folder's own ReShade.ini never gets the key (it may be the user's shared `~/.config/ReShade` file, read by every game). The game's exe gets the per-game `d3d9=native,builtin` override (journaled, restored on removal). The template rules of #208 apply to that ReShade.ini. Update swaps both DLL copies; removal deletes what RHI placed and leaves the prefix (`user.reg`, `system.reg`, the assembly folder) as it was. The DLL-name dropdown is hidden on these games (XNA loads only `d3d9.dll`).
- Linux deviations: copies instead of upstream's symbolic links (a headless Wine check showed Wine and Proton load either the same way, but a journaled rollback restores a tracked path as a plain file, so RHI could not put a link back after a failure or crash; copies also survive a library move). Repair after move re-points the GAC copies with the game folder, and also when the prefix moved on its own or apart from the game folder (a custom, Heroic or Lutris prefix), and then rewrites the GAC ReShade.ini's BasePath to the game's new folder while that copy is still RHI's (#214); until then the game counts as moved and installing, updating or removing any component on it is refused. The GAC copies count as moved only when they left the recorded folder and the prefix the game uses now holds them (RHI's bytes, checked against the record's SHA-256, not just a `d3d9.dll` of that name): a game switched to another prefix (the old one still there), a remote-list change naming another folder, or the same prefix reached through a symlink is not a move. When the game folder moved too, the old prefix is gone and the prefix in use holds a `d3d9.dll` RHI did not place, Repair after move changes nothing and says what to do (move that file out, copy the game folder's `d3d9.dll` in its place, Repair again); when that folder has no `d3d9.dll` (a fresh prefix), it says to copy the game folder's `d3d9.dll` there and Repair again. A GAC `ReShade.ini` that changed since RHI copied it is kept on update and removal (never discard). Refused with a plain reason, nothing changed: a `d3d9.dll`/`ReShade.ini` RHI did not place in that folder (upstream deletes it), RHI's copy changed since, the prefix not set up or the folder missing ("start the game once"), a manifest path that would lead outside the game's prefix, Wine running for the prefix. Upstream needs Windows admin rights for the links; not on Linux. A native Linux build of a listed game gets no XNA path (Terraria's native Linux build is not XNA); its ReShade row says so.

<!-- w7/shader-sets notes -->

### #179 — Global shader and add-on sets, per game Global / Select / Off

- Ported (upstream `SelectedShaderPacks`, `GlobalShadersOff`/`UseCustomShaders`, `EnabledGlobalAddons`,
  `PerGameShaderMode`/`PerGameAddonMode`): a global shader set and global add-ons, and per game a choice for shaders and
  for add-ons. Layout (owner's pick, B): no new controls in the game's panel; the game's **Shaders/Add-ons** dialog starts
  each tab with **Use the global set / Choose for this game / None** (upstream Global / Select / Off; since w15 #349 the row uses upstream's names, Global / Select / Global + Select / Off), the list below can
  be ticked only for Choose (it shows the global set, or nothing, otherwise); Settings → ReShade → **Global
  shaders and add-ons…** (under "Manage ReShade.ini search paths") opens the same dialog for the global set (Save global
  set), with its own Cancel while the Save brings the games up to date (the main window's busy overlay is behind
  Settings). The add-on choice is not shown while ReShade is the No Addons build (its add-ons are held). Upstream's
  global shader mode is the global list itself: nothing ticked = Off, only "Custom Shaders (local)" ticked = Custom.
- One answer per game: ReShade's install and update (the ReShade row, profile Apply, ReShade installed for another
  component, Update All), the Shaders/Add-ons dialog, Update All's Addon Manager family (#194) and the start-up shader
  prefetch (the global set's packs first) all read the game's effective set. Every one of those ReShade paths gets a
  native D3DCompiler_47 for that set first (Protontricks/Winetricks, as profile Apply); when none can be had ReShade still
  installs, without the packs, and says why. A ReShade install on a game that has no Addon Manager add-ons yet also
  applies its effective add-ons (upstream deploys add-ons after ReShade); if that fails, ReShade stays installed and the
  message says why.
- A shader change (a game's choice, the global set) changes only the pack files, ReShade.ini's search paths and the
  record's pack list, in one journaled operation on ReShade's record — never ReShade itself (upstream likewise only
  re-copies shaders; review of decision 9). It is logged in the update history as "ReShade (reshade-shaders)". Add-on
  changes go through one Addon Manager operation each.
- Saving the global set brings every game with RHI's ReShade that uses it up to date, one game at a time; a game on its
  own list or None is never touched, nor a game left out of Update All for ReShade (shaders) or the Addon Manager
  (add-ons); a running game is skipped and named, Cancel stops between games, a game that fails keeps its files, and the
  status line counts the outcomes. Save also catches up games a cancelled or skipped run left behind; the game's dialog
  says when its files do not follow its choice yet.
- Ticking a different list in a game's dialog (Choose), ReShade profile Apply or a preset with its shaders makes the
  game use its own list (upstream); applying the list the game already gets keeps it on the global set.
- Migration (owner decision): a game's saved shader packs (its ReShade record) and Addon Manager add-ons become its own
  list ("Choose for this game") with exactly the same contents; a game without a saved selection uses the global set.
  The Addon Manager's older-build copy is brought into the ledger first. Stored in
  `~/.config/rhi-linux/shader-addon-sets.json` (keyed like the ledger, moved by Repair after move; unreadable = copied
  aside, never saved over, and every install keeps what the records say; nothing is saved while the ledger itself is
  unreadable).
- Linux differences: the global set starts **empty** (upstream: Lilium). Under Wine/Proton every shader pack needs a
  native D3DCompiler_47, so a Lilium default would make every ReShade install run Protontricks; a game without a saved
  selection deploys what it did before (nothing). Upstream's per-game **Custom** mode is covered by Choose (tick "Custom
  Shaders (local)"). Upstream re-syncs every game at each start; RHI Linux changes game files only when the user changes
  a choice, installs or updates. Switching shaders to the global set forgets the game's own pack list (upstream);
  switching add-ons keeps it for a later Choose (upstream).
- Older builds ignore the new file and keep using the records as before; a selection an older build changes after the
  migration is replaced by this build's saved choice at the next apply.

- Linux (wave-7 integration with #201 and #207): the shaders-only sync also rewrites RHI's ReShade.ini copy in an XNA
  game's .NET assembly folder (the game's ini plus `[INSTALL] BasePath`, kept when the user changed it), and writes a
  ReShade.ini linked to the shared `~/.config/ReShade` file through the link, journaled at the shared file; a link to a
  file outside the allowed folders is refused with "The shader packs were not changed: …".

<!-- w7/nvapi-launch notes -->

### #211 — NVIDIA DLSS presets, render scale and RTX 50 frame generation through launch variables

- Ported as a Linux route: upstream writes these per-game settings into the NVIDIA driver profile (NvAPI DRS); under Proton the same settings reach the game through dxvk-nvapi, which answers the game's DRS queries from `DXVK_NVAPI_DRS_<NAME>` variables. RHI keeps the per-game choice in its own launch profile (`game-library.json`, the game's HDR profile entry; moves and key changes carry it) and adds the variables when the game starts — for every HDR mode, Off included. RHI writes no driver profile, prefix registry or game file; `DXVK_NVAPI_SET_NGX_DEBUG_OPTIONS` (writes the prefix registry) is never set.
- Mapping (values are numbers, which every dxvk-nvapi with DRS variables reads): SR/RR/FG preset → `NGX_DLSS_SR|RR|FG_OVERRIDE_RENDER_PRESET_SELECTION`; SR/RR render scale (33–100 %) → `NGX_DLSS_SR|RR_MODE=6` (custom) + `NGX_DLSS_SR|RR_OVERRIDE_SCALING_RATIO`; frame generation (RTX 50) Fixed → `NGX_DLSSG_MODE=2` + `NGX_DLSSG_MULTI_FRAME_COUNT`, Dynamic → `NGX_DLSSG_MODE=4` + `NGX_DLSSG_DYNAMIC_MULTI_FRAME_COUNT_MAX` + `NGX_DLSSG_DYNAMIC_TARGET_FRAME_RATE` (all prefixed `DXVK_NVAPI_DRS_`). Names older dxvk-nvapi builds do not know (v0.9.0, the first with DRS variables: both scaling ratios; Proton 10's build: the FG preset, the DLSSG mode and the dynamic settings) are also written by id in `DXVK_NVAPI_DRS_SETTINGS=0x<id>=<value>,…`, so Proton 10 or newer applies every setting; a direct launch keeps a user's own `DXVK_NVAPI_DRS_SETTINGS` in front of RHI's entries. Upstream's "NVIDIA Override" (driver's newest DLL) becomes one per-game **Newest DLSS from NVIDIA** setting: `PROTON_ENABLE_NGX_UPDATER=1` (the driver's NGX updater for Proton downloads NVIDIA's newest DLSS files into the game's prefix; RHI downloads nothing; some games may fail to start with it, which its tooltip says) plus `NGX_DLSS_SR|RR|FG_OVERRIDE=1` for the features the game ships.
- Lists: upstream 2.8.7's built-in preset lists merged with the manifest's `dlssPresets` exactly as upstream merges them (new names alphabetically before NVIDIA Recommended, `disabled` removes); before a manifest is read, the lists include the manifest entries at the wave-7 sync (SR E/F - CNN, RR F - TF2, FG C from main `d1c39d0`). A saved preset the manifest no longer lists stays shown and selected. Render-scale and frame-generation lists are upstream's (`RenderScaleOptions`, MFG dialog: 2×–6×, up to 2×–6×, Off / max refresh rate / VRR caps / custom 20–1000 FPS).
- Placement (owner's layout B): one **NVIDIA settings…** button beside Apply defaults / Restore all in the DLSS section opens one dialog with every setting (one label + control per row, Close), instead of upstream's rows and separate MFG dialog. Shown only where it can apply: NVIDIA's own driver with an NVIDIA GPU (read-only `/proc/driver/nvidia/gpus/*/information`, else a PCI display device of vendor 0x10de while `/proc/driver/nvidia/version` exists; nouveau/NVK have no DLSS; RHI never runs `nvidia-smi`), a Windows game, a DLSS file of that feature in the game; the Frame Generation preset only on an RTX 40 or newer, multi frame generation only on an RTX 50 (driver model name), both with a frame-generation file. Hidden for standalone Wine-prefix entries (started with the runner's `wine`, not the `proton` script, so Proton's NVAPI layer is not set up) and for launchers that take no variables (store clients, the app that installed an Xbox title).
- Restore all in the DLSS section also sets the game's NVIDIA settings back to Default (as upstream's Restore All clears its preset overrides), and is offered when only NVIDIA settings are chosen.
- Store hand-offs (Steam, Heroic, Lutris, other launchers): RHI applies nothing; the dialog says where to paste the launch options or variables and has a Copy button, as HDR does; RHI never edits a launcher's configuration.
- Not ported: the SR "preset override mode" companion setting 0x00634291 (not in NVIDIA's public settings header nor in NVIDIA's or dxvk-nvapi's Linux recipe), the developer-only NR presets and `dlssPresetsDev`, ReBAR, the FPS limiter and the other driver-profile pages (no launch-variable route). Global default presets (upstream Settings → DLSS defaults, written by Apply defaults): built in wave 10 (#215, below).

<!-- w7/dxvk-hdr notes -->

### #200 — DX9 HDR (DXVK HDR for DirectX 9 games)

- Ported as an opt-in per game (owner decision 2026-10-20: "the point of mods is to mod"; the fork's "Proton owns DXVK"
  rule does not apply to it). Upstream's DXVK "Lilium HDR" variant in DX9 direct mode: EndlesslyFlowering's DXVK HDR
  build (latest GitHub release, the non-gplasync `.7z`, GitHub's digest checked, extracted by the host 7-Zip/bsdtar) as
  the game's `d3d9.dll` beside the executable, upstream's DX9 preset as `dxvk.conf` beside it (six tiers, Safest by
  default, chosen in the row's ⚙; changing it rewrites the file as upstream does), and — Linux only — a per-executable
  `d3d9=native,builtin` Wine override (GE-Proton10-18 and Proton Experimental skip a game-folder `d3d9.dll` without it;
  Proton's own `d3d9=n` for its DXVK lets the game-folder copy win anyway; `PROTON_USE_WINED3D=1` defeats it:
  `reviews/w7-dxvk-hdr-wine.md`). Offered only for Windows DirectX 9 games (detected or the user's/manifest's override),
  not native, not Xbox / Game Pass; DirectX 8 is left out (upstream places only `d3d9.dll`, which a DirectX 8 game does
  not load). A `d3d9.dll` or `dxvk.conf` RHI did not write refuses the install; removal gives everything back and keeps a
  `dxvk.conf` the user changed. Update All swaps `d3d9.dll` only; the manifest's `dxvk` install warning is shown first.
- Linux deviations: the preset files leave out upstream's two async lines (`dxvk.enableAsync`, `dxvk.gplAsyncCache`:
  gplasync builds only; DXVK HDR's own presets say "only enable these on Windows"). Upstream's NVIDIA present-method
  profile step is Windows-only and not ported. HDR output needs the game's own HDR launch setting on (the row says so
  while it is Off).
- ReShade: as upstream, an RHI ReShade installed as `d3d9.dll` moves to ReShade's Vulkan layer (#92, here per game: the
  Khronos loader beside the exe, `vulkan-1=native,builtin`, the layer registered in `system.reg`) in the same journaled
  operation — the install's confirmation says so first — and goes back to `d3d9.dll` when DX9 HDR is removed (both
  records saved in one ledger write each way). DXVK HDR's `d3d9.dll` asks for `vulkan-1.dll` before `winevulkan.dll`, so
  it reaches the per-game loader (LoadLibrary-level check; the overlay itself is the owner game test). Installing ReShade
  later on a DX9 HDR game takes the layer path; removing DX9 HDR then gives it the `d3d9.dll` name. A ReShade under
  another DLL name, one loaded through ShortFuse, or one that replaced a pre-existing `d3d9.dll` is refused with what to
  do.
- Linux additions (wave-7 review): RHI's record keeps the row's Remove whatever is left on disk (a `d3d9.dll` the user
  deleted, a game no longer DirectX 9), and Remove takes back `dxvk.conf`, the override and ReShade's move. The row notes
  when the game's launch command turns on `PROTON_USE_WINED3D` (DX9 HDR then has no effect; Steam's own launch
  options are not read). DX9 HDR and Luma Framework's / DLSS5 Feeder's DirectX 9 translation (dgVoodoo2) both need
  `d3d9.dll`: each refuses while the other is installed and names what to remove. The `d3d9.dll` taken from the archive
  is capped at 64 MiB before 7-Zip extracts it (the archive's listed size) and again after.
- Linux additions (wave-7 integration): DX9 HDR is not offered on a game the RHI manifest lists as XNA (#201): XNA's
  graphics assembly loads `d3d9.dll` only from the prefix's .NET assembly folder, so a game-folder `d3d9.dll` is never
  loaded. An XNA (GAC) ReShade is never moved to the Vulkan layer, even once the manifest no longer lists the game, and a
  listed XNA game's ReShade row keeps the GAC path beside an older DX9 HDR record. A ReShade DX9 HDR moved to its layer
  has no DLL name to change (#196): the locked dropdown says to remove DX9 HDR first.

## Parity notes (wave 8: RenoDX Engine.ini parity, journaling follow-ups)

<!-- w8/reshade-ini notes -->

### #213 — Presets and the Luma ⚙ journal a linked ReShade.ini at its target

- Fork-only (journaling; upstream has none). A preset's install and removal and the Luma ⚙ "HDR on first boot" journal
  the file a ReShade.ini write through a link replaces (the user's shared `~/.config/ReShade/…` file, under the one
  ReShade.ini link rule), and the Luma ⚙ TAA the file a linked Engine.ini leads to (same prefix or UE project), never the
  link: a failed save or a crash keeps the link a link and puts the shared file back byte for byte. A preset install into
  a game whose ReShade.ini links somewhere RHI does not write is refused before anything changes; a preset removal there
  still takes the preset out and leaves that file alone.

### #206 — Apply to all games and presets record RHI's ReShade.ini writes

- Fork-only (journaling and ownership; upstream records nothing). Where RHI installed ReShade, each game of **Apply to
  all games**, Settings' **Apply to the selected game** (the same method) and a preset's install and removal is one
  journaled operation on ReShade's record: every file (ReShade.ini and its numbered siblings) is tracked at the file the
  write replaces before anything is written, and the write is recorded as Deploy ReShade.ini's is (#203): the file's new
  hash counts as RHI's only while the file still held RHI's last write. So removing ReShade still deletes a ReShade.ini
  RHI created that nobody changed since (before, an Apply or a preset made RHI keep it as the user's), keeps one the user
  changed, and from a ReShade.ini that was there before RHI (or the user's shared `~/.config/ReShade` file) takes only
  RHI's search paths back: the screenshot folder, hotkeys and effect list style the user applied stay, as after Deploy
  ReShade.ini. An update or shader change that regenerates RHI's unchanged file from the template keeps the preset RHI
  selected (kept on ReShade's record). A crash before a game's record is saved puts that game's files and record back;
  one after it keeps both. Cancel stops between games; a game whose journal cannot be written is counted as skipped.

### #214 — XNA GAC ReShade.ini BasePath follows a library move

- Fork-only (upstream links the GAC files and has no Repair after move). Right after Repair after move re-points an XNA
  game's records, RHI's ReShade.ini copy in the prefix's .NET assembly folder gets `[INSTALL] BasePath` set to the game's
  new folder as the game sees it (the install's own mapping), journaled on ReShade's record with the new hash, so ReShade
  keeps finding its shaders, presets and settings after a library move without an update. Only while that copy still
  holds RHI's last write: a copy the user (or ReShade) changed is kept, and the Repair line names that file and says to
  set BasePath in it to the new folder (ticket option 2 named "update ReShade", which leaves a changed copy as it is).
  While Wine runs for the prefix the rewrite (not the repair) is skipped and the line says to use Apply / Update in the
  ReShade section once the game is closed; a copy that cannot be read or rewritten gets the same advice with the reason.
  The repair itself is never undone: these notes ride the app's "records now point to the new folder" line and go to
  `rhi.log`. A crash during the rewrite leaves the old or the new file and a record that agrees.

<!-- w8/renodx notes -->

### #205 — RenoDX install, update, local drop and removal are journaled

- Fork-only (upstream writes RenoDX's files without a journal). The RenoDX install and update (Update All's included), the local drop (#195) and the removal each run as one journaled operation on RenoDX's record, like every other component since wave 3: the add-on (verified copy), its `[renodx]` keys and peak brightness in ReShade.ini, the upstream Engine.ini template, RHI's earlier add-on under another name (now removed before the record is saved, so a failure brings it back) and the Control UE steps (DLSS DLL swaps with their `.original` and earlier copies, renderer.ini's HDR preset). The saved record is the commit point (for a removal: the record leaving the ledger). A failure before it puts every file back in process; a crash puts them back at the next start. The in-process byte snapshots and their `restore-snapshots` cache folder are gone (one undo, not two).
- A ReShade.ini that links to the user's shared file (`~/.config/ReShade/…`) is journaled at the shared file, never the link (the one link rule): a rollback keeps the link and puts the shared file back byte for byte. RenoDX peak brightness (⚙ "Set maximum nits", Apply to all games) does the same (#213 audit).
- A read-only Engine.ini keeps its lock through a rollback or crash recovery: the journal puts the file's mode back after its bytes, but only while the file holds its bytes from before the operation (a file changed after a crash keeps its own mode).
- A Control UE file that cannot be put back during removal (a locked renderer.ini) now undoes the whole removal: RenoDX stays installed with every file as it was (earlier builds kept the files already restored and narrowed the record), and a retry finishes once the file can be written.
- The ⚙'s own RenoDX settings (`SetCompatibilitySetting`: the `[renodx]` values chosen from the dialog's dropdowns) stay the user's writes and are not journaled: they never change a key RHI owns as such (a key RHI wrote and the user then changes is the user's from then on, and removal keeps it).

### #217 — Engine.ini colour-grading line for RenoDX on Unreal games

- Ported (upstream `AuxInstallService.ApplyEngineIniLutSetting` / `RemoveEngineIniLutSetting`, the RenoDX ⚙ "LUT Update Every Frame"): RenoDX's install, update (Update All's too) and a dropped add-on write `r.LUT.UpdateEveryFrame=1` under `[/Script/Engine.RendererSettings]` in an Unreal game's Engine.ini (manifest engine hint), unless the manifest's `ueExtendedCompatibility` says `lut: false`, a custom Engine.ini file (`engineIniFiles`) manages Engine.ini, or the user turned it off. The RenoDX ⚙ has **Fix colour grading updates (Unreal)** (Off / On, default On; the key only in its ~2 s tooltip), shown only where the line applies: Off takes RHI's line out, On puts it back, and updates follow the choice (kept on RenoDX's record). As upstream, Engine.ini is made read-only once RHI's line is in, so the game cannot rewrite it on launch.
- Linux deviations: the line is owned per key on RenoDX's record inside RenoDX's journaled operation (#205): a line the file already has (any value, any section, as upstream checks) is the user's — never changed, never removed, and the file is not locked for it (upstream locks the file anyway); removal and Off take out only RHI's line, and only while it still holds RHI's value, and put back the lock state the file had before (a file the user had locked stays locked; one RHI locked is unlocked; an Engine.ini RHI created and left empty is deleted, as upstream). Upstream's Engine.ini resolver creates `%LOCALAPPDATA%\<Project>\Saved\Config\Windows` when nothing exists yet; Linux writes only where an Engine.ini location is proven (an existing `Saved/Config/<platform>` folder in the prefix's `AppData/Local/<project>` or `Documents/My Games/<game name>` — as upstream, for UE4 games such as Borderlands 3 — or in the game folder, or the manifest's project override once the game has created that folder), the same resolver as the Engine.ini template (which therefore now also finds `My Games` configs) — otherwise nothing is written and the ⚙ row is hidden until the game has run once. A dropped add-on follows the user's ⚙ choice and the manifest too (upstream's drop writes the line on every Unreal game). As upstream, the line is optional: an Engine.ini RHI cannot follow (a link outside the prefix), read or write never fails RenoDX's install, update or drop — RenoDX goes in, Engine.ini is left as it was, the result says the line was not written and why, and rhi.log has it (upstream only logs it); such a file hides the ⚙ row unless RHI's line is in it. Removal and Off give the file back byte for byte: only RHI's lines come out, a section header (and the blank line before it) only where RHI added it, and the file's line endings, encoding and a missing final newline are kept (upstream drops every empty section header, trims trailing blank lines and rewrites the file with Windows line endings).

### #218 — UE-Extended: native-HDR keys, Engine.ini HDR keys and the ⚙ HDR row

- Ported (upstream `ApplyRenoDxNativeHdrSettings`, `ApplyEngineIniHdrSettings`, their removals, `RenoDXDbUnrealEntry.Method`/`Upgrades`, the ⚙ "Engine.ini HDR"): a UE-Extended RenoDX install or update fills in UE-Extended's `[renodx]` keys in ReShade.ini (`DumpLUTShaders`, `ForceBorderless`, `FxUpgradeRender`, `PreventFullscreen`, `SettingsMode`, `Set_Path` and the empty `Upgrade_*` keys) where the section lacks them; `Set_Path` is 1 (SDR path) when upstream's UE-Extended database (`RenoDXdb-unreal.json`) has no method or `upgrade` for the game, 0 for `native`/`ini`, and without an entry 1 on Unreal Engine 4, 0 otherwise; an `upgrade` entry's key (`Upgrade_<format>` = 1/2/3 for Output size/ratio/Any size) is written whatever is there. Where the entry says `ini` — without an entry where the manifest's `ueExtendedCompatibility[game].hdr` says so, else on every game but Unreal Engine 4 — and no custom Engine.ini file is used, Engine.ini gets `r.AllowHDR=1`, `r.HDR.EnableHDROutput=1`, `r.HDR.Display.OutputDevice=3`, `r.HDR.Display.ColorGamut=2`, `r.HDR.UI.CompositeMode=1` under `[SystemSettings]` (missing ones only), and the RenoDX ⚙ gets **Turn on the game's HDR output (UE-Extended)** (Off / On, default On; the keys only in the ~2 s tooltip), shown only on such games. Switching UE-Extended off in the ⚙ takes its keys out again (upstream does the same on its toggle).
- Linux deviations: every key is owned per key on RenoDX's record inside RenoDX's journaled operation (#205): removal, Off and switching UE-Extended off take out only keys RHI added and that still hold RHI's value (upstream removes the whole `[renodx]` section and every HDR key, whoever wrote them), and the Engine.ini lock state is put back as for #217 (upstream leaves the file writable after its HDR removal). `r.LUT.UpdateEveryFrame`, part of upstream's HDR list, is #217's own line and setting here, so HDR Off leaves it. The database is read like the ⓘ dialog's (cached, last good copy; an unreadable database falls back to the manifest / engine rule); upstream's developer-only "database source" setting is not ported (the database is always used). The ⚙ row reflects the last install's decision (a database change shows after the next update).

<!-- w8/commit-point notes -->

### #204 — A ledger write that lands and then reports an error is finished, not undone
- Fork-only crash safety (upstream has no journal). When the save that commits an install, update, change or removal
  reaches disk and then reports an error (e.g. the folder sync after the new `deployments.json` is in place), RHI reads
  the ledger file again — never its cache — with the rule start-up recovery uses: if the save landed, the operation is
  finished as committed (nothing is rolled back: files, Wine overrides, DLL renames, ReShade's DX9 translation and the
  second record of a two-record save all stay) and the result reads "Done; the deployment ledger reported an error after
  the change was written, so nothing was undone: <component>" (or "Removed; …"); if it did not land, everything is rolled
  back as before. If the ledger cannot be read (damaged, no permission, a disk error): when no save of the operation got
  as far as replacing the file, it is rolled back at once as before; otherwise nothing is undone now and the change waits
  — RHI finishes or undoes it before the next install, update or removal on that game in the same session (as soon as the
  ledger reads again; until then that game's next change is refused: "RHI has not yet finished or undone an earlier change
  to this game… Restart RHI to finish it, then try again." — #221), or at the next start. The row, Update All and the update history then match the ledger (a DX9
  Feeder/Luma install used to leave ReShade's record naming `dxgi.dll` while ReShade was back at `d3d9.dll`, so every
  later removal failed).

### #213 — Luma and DLSS5 Feeder journal the file behind a linked ReShade.ini
- Luma Framework's install and removal and the DLSS5 Feeder's install and removal journal the file a ReShade.ini link
  leads to (the user's shared file in `~/.config/ReShade`), never the link: a failed or interrupted install keeps the link
  a link and puts the shared file back byte for byte. Luma's own ReShade.ini write and the Feeder's preset edit still
  refuse a linked ReShade.ini (unchanged), so such an install fails and is rolled back cleanly; the Feeder's rollback used
  to replace the link with a plain copy and leave its search paths in the shared file.

<!-- w8 integration notes -->

### #204 / #213 — integration of the wave-8 lanes
- Every journaled operation the other wave-8 lanes added or changed follows #204: RenoDX install, update, dropped add-on,
  removal, ⚙ colour-grading and HDR switches and peak brightness, RenoDX Upgrade, Control UE's `FgSlHdr10`, ReShade
  presets, the per-game Apply and **Apply to all games**, Deploy ReShade.ini and add-on INIs, the XNA GAC ReShade.ini
  rewrite after a move and the Luma ⚙. A commit write that lands and then reports an error is reported as done.
- The Luma ⚙ TAA switch tracks `Engine.ini` through RenoDX's tracker (one resolver; the file's Unix mode and any folder the
  write creates are journaled), so a rolled-back change keeps a read-only `Engine.ini` read-only.
- DX9 HDR's ReShade.ini write (when the game has none) tracks the link-rule target like every other ReShade.ini writer.
  The audit's narrow case (a dangling link to a shared file not made yet) does not occur: .NET counts a dangling link as
  an existing file, so no ReShade.ini is written there.

## Parity notes (wave 10: DLSS default presets, archive offer, journal holds)

<!-- w10/dlss-presets notes -->
### #215 — Global default DLSS presets (Settings → DLSS/Streamline, Apply defaults, DLSS batch)
- Upstream (RHI-2.8.7): `DlssDefaultsDialog` holds `DefaultSrPreset/DefaultRrPreset/DefaultFgPreset` beside the version
  defaults; Apply defaults (`DetailPanelBuilder.Overrides.NvidiaProfile.cs`) writes them into the game's driver profile
  after the DLL swaps (SR not for a DLSS 1.x `nvngx_dlss.dll`, RR likewise for `nvngx_dlssd.dll`, FG when the game ships
  dlssg); `hasDefaults` also counts a non-Default preset; the Settings summary names them; `MassDlssDeployDialog` puts
  three preset dropdowns (None + the lists, pre-filled from the defaults) under the versions after a divider; its
  Restore resets the three presets to Default and clears the NVIDIA driver override on every ticked game.
- Linux (owner decision 2026-10-21: upstream's way): Settings → DLSS/Streamline shows a "Default presets" group with the
  three lists (the NVIDIA settings' own lists and labels, Default first; a saved value the manifest no longer lists stays
  shown). Apply defaults copies each non-Default default into the selected game's own NVIDIA settings (the per-game
  launch profile of #211), only into a row that game's NVIDIA settings… dialog shows (`NvidiaLaunchPlan.PresetRows`: NVIDIA
  GPU, a launch RHI or the store passes variables to, the feature's file, FG preset on an RTX 40 or newer) and never over a
  DLSS 1.x file (`LinuxDlssDefaultsService.NvidiaPresetRowsFor`, read from the DLL's version resource). A copied preset
  replaces the game's own (upstream sets it unconditionally); a Default default writes nothing. Apply defaults is offered
  when only preset defaults are set (upstream `hasDefaults`). The status line names what was set and what was not, and why.
- DLSS batch: three preset dropdowns ("Do not change" first, pre-filled from the defaults) under the versions after a
  1 px divider; Apply copies them into every ticked game (also games other than the selected one) by the same row rule,
  in upstream's order: game by game, that game's DLL swaps, then its presets. Cancel stops between games (a game whose
  swaps ran gets its presets too; games not reached keep theirs) and the line names the games that got presets. The
  line counts the games set and those skipped, by reason (row not offered / DLSS 1.x file). Restore selected follows
  upstream's mass restore, game by game: that game's DLLs back, then its three presets back to Default and "Newest DLSS
  from the driver" (upstream's NVIDIA Override) off; render scale and frame-generation settings stay.
- Restore all (one game) already set every NVIDIA setting of the game back to Default (#211) and so clears the copied presets.
- Not ported: a launch-time fallback (owner rejected option 2: a game whose preset is Default never picks up a global
  default); upstream's NR preset default (developer-only list), the render-scale and driver-override defaults (no
  Settings rows on Linux yet), the batch's "Auto-create NVIDIA profiles" box (no driver profile under Proton).
- Also fixed: the DLSS 1.x guard of the Super Resolution swap (Apply defaults, batch) read the version through
  `FileVersionInfo`, which reads no PE resource on Linux, so it never fired; it now reads the version resource.

<!-- w10/archives notes -->

### #216 — Dropped or watched archives: the add-on inside is offered for the same confirmed install

- Upstream (`DragDropHandler.ProcessDroppedArchive`, `AddonFileWatcher`, `MainWindow.HandleArchiveFile`): a dropped
  archive (and a watched `.zip`/`.7z`/`.rar` whose name holds `renodx` or `luma`) is extracted whole by 7-Zip into a temp
  folder (60 s limit); the `.addon64`/`.addon32`/`.addon` files whose name starts `renodx-` or holds `Luma` are the
  candidates; none → "No Addon Found"; several → a picker; a Luma one sends the original archive to the Luma package
  install on a Luma-capable game, anything else goes to the dropped-add-on install. The temp folder is deleted
  afterwards. A watched Luma archive is deleted from the watch folder; other archives are kept.
- Linux, inspect before anything is extracted (fork-only safety): RHI copies the archive into a private mode-0700 folder
  under its cache (`~/.cache/rhi-linux/dropped-archives/<id>`, never the watch folder or beside the archive), hashing it
  as it copies (1 GiB cap); everything later reads that copy. The copy is listed — a `.zip` by RHI itself, a `.7z`/`.rar`
  by the host 7-Zip (`l -slt`) or bsdtar (`-tvf`), read strictly — and the whole archive is refused, before anything is
  extracted, when any member has an absolute path, a `..` or empty part, is listed twice, is a link or a device, has a
  name with control characters, or when an add-on lists more than 256 MiB, all members together more than 2 GiB, or more
  than 100 times the archive's own size above 16 MiB (a zip bomb). Backslash names are read as folders
  (`OptiScalerPackageProvider.NormalizeBackslashEntries`' rules). Nested archives are never opened. Only the add-on chosen
  for the install is extracted (a zip entry through the bounded, CRC-checked `ReShadeArchiveExtractor.ExtractEntryAsync`;
  a 7-Zip/bsdtar member by its literal name), and it must come out as exactly one plain file of the size the archive
  listed (a header can lie). What 7-Zip or bsdtar may write is bounded while it runs (#216 review): every file by a
  file-size limit the kernel enforces (`ulimit -f` in a `/bin/sh` that `exec`s the tool), all of them together by a
  watcher that stops the tool's process tree; the bound is the size the listing gives, so an archive that unpacks to more
  (a gzip stream behind a `.7z` name lists its trailer's size) is stopped there and refused, never after it has filled
  the cache. Every other host-tool extraction gets a 2 GiB bound. A zip entry is never read past its listed size. A file
  that changes while RHI copies it (a download still being written) is refused. The private folder is deleted after
  the install, a refusal, a failure or Cancel; folders a crashed or killed RHI left are removed at the next start (each
  folder names its process and that process's start time, so another running RHI's folder stays).
- Linux, candidates as upstream through the dropped-file rules: a RenoDX game add-on becomes the game's RenoDX mod
  (`InstallLocalRenoDxAddonAsync`), another `renodx-` add-on a dropped file would install goes in beside it through
  Shaders/Add-ons (`InstallDroppedAddonForGameAsync`, the #179 choice rules included), a Luma add-on sends the whole
  package to the Luma package install (the same install warnings as a dropped Luma package): RHI's copy of a `.zip`, or
  a `.7z`/`.rar` taken out whole with the same checks and caps and zipped again inside RHI's private folder (the Luma
  install reads a `.zip`; the user's file is never touched); what comes out must be exactly the files the listing gives.
  Names a dropped file would only import into Custom Add-ons are not offered; an archive with no add-on keeps a status
  line that says so and nothing is imported. Every refusal of the dropped-file path is unchanged and is asked before
  anything is extracted; extraction happens inside the operation, before its first game write, so Cancel stops it and
  leaves the game as it was.
- Linux, one dialog: the existing drop dialog names the archive and the add-on; with two or more add-ons an **Add-on**
  dropdown sits above the game dropdown (upstream shows a separate picker first). Each add-on keeps its own game list and
  match (its file name, then the archive's name, then the selected game).
- Linux deviations: a `.zip` named for Luma, dropped or watched, goes through the same offer and dialog as every
  archive (one dialog for every dropped or watched archive; upstream likewise routes it through `ProcessDroppedArchive`);
  a Luma `.zip` downloaded through Nexus keeps the Luma package prompt for the selected game (#227). The watcher raises a file only once its size and change time have stayed the
  same for about a second (a download still being written is never offered or removed). A watched archive directly in the watch folder is removed after a
  successful install, but only while it still holds the bytes RHI read (SHA-256 of RHI's copy against the file right
  before the removal; a newer download under the same name stays and the status line says so); upstream keeps renodx
  archives and deletes Luma ones. A dropped archive is never removed. Without 7-Zip or bsdtar a `.7z`/`.rar` is refused
  with the existing "needs 7-Zip or bsdtar" line (upstream ships 7-Zip); a `.zip` needs neither.

<!-- w10/journal-holds notes -->

### #221 — The unreadable-ledger hold says plainly to restart RHI
- Fork-only wording (behaviour unchanged since #204): while the deployment ledger cannot be read after a change failed,
  that game's next change is still refused and other games carry on. The refusal now leads with the restart — "…Nothing
  was changed. Restart RHI to finish it, then try again." — and the note a failed change adds says "…so nothing was undone
  now. Restart RHI to finish it." (PT-BR: "Reinicie o RHI para concluir."). The old "Repair the ledger" advice is gone.

### #220 — A game whose undo could not be finished is held until the undo succeeds
- Fork-only crash safety. When RHI cannot finish undoing a failed or interrupted change (the game's folder or a file is
  not writable, say), the journal entry is kept for the next start as before, and now that game is held: in the same
  session (the failed undo of a change that just failed) and after every start (start-up recovery's undo failed), the
  game's next install, update or removal first tries the undo again; while it still fails the change is refused before
  anything changes — "RHI could not finish undoing an earlier change to this game, so it makes no new change here.
  Nothing was changed. Restart RHI to finish it (first check that RHI can write to the game's folders and files; rhi.log
  names the file that failed), then try again." Other games carry on. The hold lifts as soon as the undo succeeds (at
  that next change or at a restart). A retry used to go ahead and commit, and the start that finally finished the old
  undo then put the files back under the retry's record.
- A change whose undo of a Wine setting was deferred (Wine was running) also retries it before the game's next change;
  it is never refused for it (the next start finishes it, as before). A plain file change that names no game holds up no
  game.
- Only a failure a retry can fix holds the game. When RHI's saved copy of an earlier file is gone (deleted, or the game
  was reinstalled), no restart can put it back: the change is closed and the status line says which file RHI could not
  put back, why, and to check that game's mods (Remove, then Install again). A step this build does not know (written by
  a newer RHI) is left in the journal untouched for that build, logged, and holds nothing. While a copy cannot even be
  looked for (a folder refuses RHI), the game stays held.
- A refusal gives the true reason: when RHI cannot read or update its own note of the earlier change (its data folder),
  it says so instead of blaming the ledger; such a note holds only its own game when that is known, else none.

### #222 — The "saved, but the save reported an error" note on the last few lines
- Fork-only (follows #204's landed note). A preset installed into every game together with its shader packs names a game
  whose preset save reported an error after it was written, whether the packs then fail or go in. When ReShade's install
  applies the game's add-ons after it (the ReShade row, Shaders/Add-ons Apply on a game where RHI does not manage ReShade
  yet, a preset with its packs on such a game) and the add-ons' save reports such an error, the line says so too. A
  "Shaders applied, but the add-ons failed" line keeps the note of a shader-pack change or ReShade install that was saved
  with an error.

## Parity notes (wave 11: wizardkof v0.9.25 — NR DLL per card generation, F5 driver warning, Nightly switch, download idle timeout, NR check)

<!-- w11/download-idle notes -->
### #233 — A download that stops sending data gives up after an idle time

- Source: wizardkof/RHI-Linux v0.9.25.0-beta.1 (`26e5259`, PAR-D111): its OptiScaler package provider gives each
  download a 5-minute total deadline and serialises stagings with a per-provider lock. Ported behaviourally, with an
  IDLE limit instead of a total deadline: a big file on a slow but steady link still finishes.
- Every HTTP body RHI reads through `TrustedDownload` (payloads via `DownloadToTempAsync`/`EnsureVerifiedAsync`, metadata
  via `GetStringAsync`/`GetBytesAsync`/`PostJsonAsync`) is wrapped in `IdleTimeoutStream`: each read has its own timer of
  `TrustedDownload.IdleLimit` (60 s with no byte received). A stall throws `DownloadStalledException`, an
  `HttpRequestException` (never an `OperationCanceledException`), so every existing "could not reach" rule treats it as a
  network failure: an Update All check reads "could not be checked", an update fails for that game and the pass moves
  on; the user's Cancel still reads "Operation cancelled.". Message, EN and PT-BR: "The download stopped: no data arrived
  for 60 seconds. Source: OptiScaler" / "O download parou: nenhum dado chegou durante 60 segundos. Origem: OptiScaler".
- GitHub API answers: the app's `HttpClient` has `GitHubConditionalCacheHandler` (#35) in front, which reads every
  api.github.com answer that carries an ETag or Last-Modified (GitHub always sends one) inside `SendAsync`, before
  `TrustedDownload` sees it. That read is itself under the same idle limit (correction round): a stalled release lookup
  gives up after 60 s with the message above ("Source: GitHub API"). The handler holds at most 8 MiB + 1 byte; a longer
  answer is not cached and reaches the caller whole, still under the limit.
- A stalled download's temp file is removed and no cache entry or stamp is written; downloads stay before the write gate,
  so nothing reaches a game folder.
- Per gap, never a total deadline (owner rule): a server that keeps sending a byte every 59 s is never stopped by the
  idle limit (a payload then runs until its size cap). The manual Cancel works throughout the download. A
  minimum-throughput floor is follow-up #235 (no milestone).
- Not covered by the idle limit: the wait for the response headers, bounded by `HttpClient.Timeout` (the app's client:
  5 min; the GitHub token check and Nexus Mods clients: 30 s), and a GitHub API answer that keeps trickling for longer than
  that 5 min in all. On `TrustedDownload` paths and the Nexus Mods client that timeout reads "The server took too long to
  answer: RHI stopped waiting after <timeout> seconds. Source: <policy name>" — "… after 300 seconds. Source: GitHub API" /
  "O servidor demorou demais para responder: o RHI parou de esperar após 300 segundos. Origem: GitHub API" on the app's
  client, "… after 30 seconds. Source: Nexus Mods API" on the Nexus Mods client (`DownloadTimedOutException`, a network
  failure), never .NET's "The request was canceled due to the configured HttpClient.Timeout …"; the token check shows its
  "could not check" line. The Nexus Mods client's 15-s connect limit arrives in the same shape but reads "Nexus Mods could
  not be reached." (w11 follow-up E1: the host was never reached, so the client's 30 s are not the time waited).
- Other body readers: the Luma wiki page, the GitHub token check and the Nexus Mods API answers now read under the same
  idle limit (they had no bound on the body); the RenoDX Unity list (30 s), upstream manifest (15 s), PCGW central data
  (60 s), DLSS manifest (15 s) and PCGW API reads run under a timeout token for the whole body instead; reshade.me's page,
  the RenoDX catalogue and the MOTD are buffered inside `HttpClient`, so only its 5-minute total timeout bounds them
  (reshade.me reports "did not answer in time"; the catalogue and MOTD fall back quietly).
- Two stagings of one OptiScaler package cannot run at once: a manual install and the background pass take the same busy
  gate. A second copy would also be harmless in `TrustedDownload` (unique temp names, atomic rename, stamp written from
  the file in place), so no cache-entry lock was added (wizardkof's provider lock is not ported).

<!-- w11/nr-gpu notes -->

### #229 — "Latest" Neural Rendering DLL = the newest one made for your card generation
- Source: wizardkof/RHI-Linux v0.9.25.0-beta.1 (`26e5259`, `DlssNrGpuPackagePolicy`), re-implemented under the owner's
  decision of 2026-10-22; upstream RankFTW 2.8.7 always takes the manifest's first NR entry.
- RHI reads the card from the NVIDIA driver's model names under `/proc/driver/nvidia/gpus/*/information` (read-only):
  GeForce RTX by number, workstation cards by family (Turing "Quadro RTX"/"TITAN RTX" = 20, Ampere "RTX A…" = 30, "Ada"
  = 40, "Blackwell" = 50); two GeForce cards by their chip (RTX 2050 = Ampere = 30, RTX 3050 A Laptop = Ada = 40). One
  card's unreadable information file leaves out that card only. With several NVIDIA cards the newest generation counts. No NVIDIA driver, no model, a card
  from before RTX or a name RHI does not know = unknown. Never `nvidia-smi` (wizardkof) and never the DLL's CUDA fatbin
  list (the real `310.8.3 (50xx)` DLL lists sm_75/86/89/120, so a fatbin check passes the wrong file).
- A manifest NR entry fits the generations its label names (`(50xx)`, `(20/30/40/50)`, `(RTX 40 Series)`…); an entry
  without a label RHI can read fits every card (it cannot be judged, so it is never hidden — wizardkof never offers it).
  "Latest" = the first fitting entry in manifest order (the manifest lists NR newest first).
- Every NR list shows only the fitting entries: the NR DLL dropdown, the DLSS panel's NR swap list, Settings → DLSS
  defaults, the DLSS batch. Every "Latest" install follows it: OptiScaler DLSS NR / F5, ShortFuse, DLSS5 Feeder, the NR
  DLL swap with no pin, and a pin no longer published. An unknown card lists everything, newest first, as upstream (never
  blocked, unlike wizardkof), and the NR DLL dropdown's tooltip says RHI could not tell the card.
- A hand-picked per-game NR pin stays selected and is installed as chosen even when hidden from the list (#230 adds its
  row note). A saved NR default (Settings) or a DLSS batch NR choice made for another card is skipped for that game with
  a line, before any file changes; its other DLSS steps still run (wizardkof refuses the whole game).
- RTX Encore keeps its own fixed 310.8.0 runtime whatever the card.
- The NVIDIA driver version is now read by the same probe (moved from the HDR service); it also reads the open kernel
  module's line (`NVIDIA UNIX Open Kernel Module for x86_64  615.78.08 …`), which the old pattern missed.

### #230 — Update All moves "Latest" Neural Rendering installs onto the DLL made for your card
- Source: wizardkof/RHI-Linux v0.9.25.0-beta.1's NR update check (`26e5259`), re-implemented under the owner's decision
  of 2026-10-22 (item 2); fork-specific because the fork has per-game NR pins.
- ShortFuse and DLSS5 Feeder Full: with no NR pin, the update check reports an update when the installed
  `nvngx_dlssnr.dll` is not "Latest" made for the card, and the update swaps only that DLL in place through the existing
  journaled NR swap (logged in the update history as "… (nvngx_dlssnr.dll)"); the add-on part of the check and update works
  as before. Their earlier update path never touched the NR DLL (it swaps the add-on only). OptiScaler DLSS NR / F5 keep
  their own runtime step (its check already compares the installed runtime with "Latest", now the one for the card).
- Which version is installed: the record's own note (`NeuralRendering.DllVersion`, now written by every ShortFuse and
  Feeder install; OptiScaler's runtime-version key); for older records (Borderlands 3's) the record's SHA-256 of the file
  matched against RHI's stamped NR cache entries, else the DLL's PE version mapped to exactly one manifest entry. None or
  several = "could not be checked", never "current", never a blind swap. Before a move RHI checks the file on disk still
  has the record's SHA-256 (behind the NR Cost Scaler: `nvngx_dlssnr_real.dll`): a DLL the user replaced or removed by hand
  is "could not be checked" with its own line and left as it is, never an update the swap would refuse on every run. The
  update history's "from" of an older record is the version told at swap time.
- A version picked by hand is never changed; when it is made for another card generation the component row says so.
  Unknown card: nothing moves because of the card. Update All exclusions, the NR Cost Scaler hold ("held", never a
  failure), ReShade No Addons holds, journal holds and the "modified outside RHI" refusal of the swap all still apply.
- The NR DLL swap (by hand or by Update All) now says so when its record save reported an error after the write landed.

### #231 — OptiScaler F5 DLSSNR: warn and ask below Linux driver 615.71.09 or with a 310.8.0 NR DLL; two package checks
- Source: wizardkof/RHI-Linux v0.9.25.0-beta.1 (`26e5259`: `OptiScalerF5DriverPolicy`, a hard refusal below 616.56 read
  through `nvidia-smi`; `OptiScalerPackageProvider.ValidatePackageRoot`). Re-implemented under the owner's decision of
  2026-10-22: warn and ask to confirm, never refuse.
- Threshold: Linux NVIDIA driver **615.71.09**, the first Linux driver of NVIDIA's R615 branch and the Linux equivalent of
  F5's Windows minimum **616.56** (coordinator decision 2026-10-22 from `reviews/nvidia-driver-numbering.md`): Linux and
  Windows share the branch, not the minor numbers, so wizardkof's literal 616.56 would refuse every Linux driver released
  so far (the owner's 615.78.08 included); 610.57.04's NGX core has no DLSSNR, 615.71.09's has. Compared number by number
  (`major.minor.patch`). The version comes from `/proc/driver/nvidia/version` (one reader, `NvidiaGpuProbe`), never
  `nvidia-smi`.
- Every user-started F5 install (a reinstall too) shows the existing confirm dialog when the driver is below 615.71.09,
  unreadable, or NVIDIA's driver is not loaded — naming both numbers ("615.71.09 or newer on Linux (616.56 on Windows)") and
  the version found — with "Install anyway" and Cancel; at or above it there is no dialog. Declined: nothing changes and the
  status line says the install was cancelled. Other OptiScaler channels never ask.
- Second warning, same dialog: the `nvngx_dlssnr.dll` F5 will stage is 310.8.0.x on a 615-or-newer driver (it crashes
  there; 310.8.2 or newer is needed) — read from the cached DLL's version resource, else the manifest label. The same note
  shows on the row of any NR owner (ShortFuse, DLSS5 Feeder, OptiScaler DLSS NR / F5) whose installed NR DLL is 310.8.0.x
  on such a driver.
- Update All (manual and background) never asks and never refuses; when it took an F5 install in while the driver is below
  615.71.09 or unreadable, its status line says so.
- F5 package checks: `nvngx.dll_dlssnr.dll` must be a Windows DLL (MZ and a PE header), and the package must hold its
  `OptiScaler/` helper folder (after the backslash names are rebuilt); otherwise it is refused before any game file changes.

<!-- w11/nightly-switch notes -->

### #232 — OptiScaler Nightly: change an installed Nightly's build in place

Source: wizardkof v0.9.25.0-beta.1 (`26e5259`) "Apply selected build now" (inventory PAR-D109), and upstream RankFTW 2.8.7
`MainWindow.Events.Components.cs:2677-2696` (the build dropdown stays enabled while Nightly is installed).

- The OptiScaler ⚙ **Nightly build** dropdown stays enabled while OptiScaler Nightly is installed. Choosing a build saves
  the choice (as before); while it differs from the installed build an **Apply** button sits beside the dropdown (under it,
  right-aligned, when the dialog is narrow) and the note line says which build is installed. Apply runs under the busy
  gate, with its own Cancel while the build is still downloading (the main window's Cancel is behind the dialog); the
  outcome shows on the status line and under the row.
- The switch is OptiScaler's own update transaction with the chosen package (`OptiScalerDeploymentService.SwitchNightlyBuildAsync`,
  `LinuxManagedComponentService.ApplyOptiScalerNightlyBuildAsync`): the same "modified outside RHI" refusal before any
  download, the same journal and rollback, the same DLL name, `OptiScaler.ini` (never overwritten), OptiPatcher and
  Streamline stack handling. Switching to a date pins the game (`OptiScaler.NightlyBuild`); switching to Latest drops the
  pin, so Update All follows the newest build again. It is logged in the update history.
- The record's pin, the files and the saved choice always end on the same build: the choice is put back on the installed
  build before anything is downloaded and written with the new record (tracked by the journal, before the commit
  point), so a refusal, a failed download, a failed save, a Cancel or a crash leaves the installed build with the choice
  back on it (as the ticket asks; upstream keeps the new choice and stages it for the next install).
- Update All is unchanged: a pinned Nightly stays on its build, and a Latest Nightly updates to the newest build, never to
  the saved choice.
- Control Ultimate Edition's frame-generation install (Nightly `20261004` as `winmm.dll`, #136) keeps its build: on that
  game the dropdown stays locked with a note saying why, there is no Apply, and the service refuses the switch.
- Differences: wizardkof applies on top of its Update path and refuses while the game runs; here, as for the fork's other
  single-game installs, updates and renames, there is no running-game check (Update All still skips running games). Files
  the old build had and the new build lacks stay, owned by the record, as after any OptiScaler update.

### Wave 11 integration — held games on the new update paths

- The w10 rule "a service that checks the game's files before its journaled operation asks the hold first" now also
  covers OptiScaler's update transaction (Update All and the in-place Nightly switch, #232), the shared in-place file
  swap (an NR version swap, add-on version swaps) and Update All's NR move (#230): a game held after an undo RHI could
  not finish gets the restart text, never "modified outside RHI" or "changed outside RHI" for RHI's own half-undone
  file. Before asking, the hold is settled (the undo is retried); an undo that now finishes puts RHI's file back, so the
  NR move checks the file again.
- Follow-up: OptiScaler's removal asks the hold too, before its own files' and the chained `ReShade64.dll`'s hash checks
  (a held game got "Managed ReShade64.dll was modified outside RHI"; pre-existing since wave 3).
- A stalled download (#233) inside the NR move or a Nightly switch happens before the first write: that game's line is
  the stall message, and the DLL, the record and the saved choice stay as they were. A Nightly owns no NR DLL, so the NR
  move and the switch never touch each other's files.

<!-- w11/nr-check notes -->

### #234 — Check Neural Rendering: a read-only page per game

Source: wizardkof v0.9.25.0-beta.1 (`26e5259`) DLSS5 trial advisor (`Dlss5TrialAdvisor.cs`, `MainWindow.Dlss5Trial.cs`;
inventory PAR-D108), which credits Mhsbrian/DLSS5oneclick-forlinux (MIT). Behavioural port; no code taken.

- Owner pick (2026-10-22): **both** entry points open one page — a **Check…** button right after the detail panel's
  Neural rendering recommendation (it wraps under the text when the line is narrow) and **Check Neural Rendering…** as
  the card menu's last item. Both are hidden where the page has nothing to show: no NVIDIA card, a native Linux game, no
  confirmed executable, or neither a Neural Rendering DLL nor a Neural Rendering method (ShortFuse, DLSS5 Feeder, DLSS5
  DX11 Bridge, OptiScaler DLSS NR / F5 DLSSNR, RTX Encore with its NR file) in the game.
- The page (label/value rows, amber warnings, Close only): **Graphics card** (model and RTX generation from #229's
  `NvidiaGpuProbe` facts), **Neural Rendering DLL** (its manifest version through #230's one helper,
  `NeuralRenderingInstalledVersion`, so it agrees with Update All; whether #229's policy says it is made for this card; who
  put it there; a version picked by hand; the 310.8.0.x-on-R615 crash note of #231; "Latest" made for this card and where
  to choose it), **Recommended method** (`RecommendedNeuralRenderingMethod`, as on the panel) and the methods in use,
  **Anti-cheat folders** (wizardkof's list, information only — never a block), **Log findings** from `ReShade.log`,
  `OptiScaler.log` and `dlss5-feed.log` beside the executable: wizardkof's signatures (the RenoDX NR skip, `0xBAD00001`
  FeatureNotSupported, HLSL `E5017`/`E5005`/`fastopt`, `0xC0000005`/device lost) plus two the DLSS5 Feeder add-on itself
  names (`error X3506` for a compiler too old for `cs_5_1`, "device was removed"); short codes match as whole words. Each
  finding names the log, the line and a fix that points at a real control (the NR DLL list under NR versions, the DLSS
  section's Neural rendering line with Apply, the D3DCompiler 47 line's Protontricks / Winetricks / Browse, a component
  row's Remove); paths and the matching text sit in ~2 s tooltips.
- Reads only, never writes (game folder, prefix, RHI's data — a test snapshots all three byte for byte) and never
  fetches the DLSS manifest. Logs: one non-blocking open of a regular file, refused when a link on the path leaves the
  game folder or its prefix, at most the last 2 MiB (line numbers only when the whole file was read); a FIFO, a folder or
  an unreadable file is a line on the page, never an error.
- Not ported: wizardkof's "Install recommended setup (trial)" button (owner decision: read-only page, no install
  wording), its CUDA-fatbin model check (passes the wrong DLL on real files; #229 judges by the manifest label) and its
  `nvidia-smi` compute-capability query (the fork never runs `nvidia-smi`).

## Parity notes (upstream 2.8.8)

<!-- w12/mfg notes -->

### #236 — Universal MFG accepts MFG Unlocker releases

Behavioural port of upstream `bb9b2fd` (`Rtx40MfgService.ReleaseDllNames`) and the Rtx40Mfg part of `1b51cb2`. The
publisher renamed the project (`dashdogy/RTX40MFG-Unlock` → `dashdogy/MFG-Unlocker`; the old API URL answers 301): from
v1.5.0 the release ships `MFGUnlocker-v<ver>.zip` holding `MFGUnlocker.dll`, so every release since v1.5.0 was refused.
RHI now asks the new repository, takes the `MFGUnlocker-*.zip` asset first and `RTXMFG-*.zip` second (exactly one zip of
the chosen naming), and inside it `MFGUnlocker.dll` first, `RTXMFG.dll` second (exactly one entry of the chosen name).
The fail-closed SHA rule (GitHub digest or `SHA256SUMS.txt`), PE x64, size and the per-release cache stamp are
unchanged. A v1.4.x install updates in place under its proxy name through the journaled update (history
`1.4.2 → 1.7.0`). Upstream's staging-format bump fixes a bug the fork never had (the cache stamp is written only after a
verified extraction). Upstream pushes these at start and compares file contents (`IsOutdatedIn`); the fork keeps its one
rule (owner decision D1 = No): Update All, and the background pass when automatic updates are on, with a game that was
running caught up at the next pass. Fork-only: the check reports a proxy removed outside RHI (never put back), changed
outside RHI, or recorded without its hash or proxy name as "could not be checked" with a line saying why (a record
without its proxy name: one line for Universal MFG, DLSSG 20/30, the ASI Loader and DLSS Enabler Standalone, ending
"Remove it, then Install it again", in the check and the update); a game held by its own failed undo reads the hold's
restart text first, before any file is read; and the row keeps Remove and notes the removed proxy (no note on a game
moved after the install, where Remove waits for Repair after move). Remove follows that line through (w12 final review
M1): for a record without its proxy name it deletes only the listed files that still hold RHI's bytes, restores the
recorded Wine override, drops the record and names every file it left (missing, without a hash or changed outside RHI;
the ASI Loader puts a chained original back over its proxy while the original exists, else leaves the proxy), so Install
works again.

### #237 — MFG Ada Unlock updates

Behavioural port of upstream `abf18c7` (`AddonPackService.RedeployToTrackedGames`, `UntrackAddonDeployment`) and the
add-on part of `49d4473`. MFG Ada Unlock is an Update All family (after the other add-ons), with exclusions and No
Addons holds as every family; a game held by its own failed undo reads the hold's restart text in the check and in a
direct Update (both before the manifest or any file is read; offline too, as does an add-on removed outside RHI), never
"changed outside RHI" about RHI's own half-undone add-on. Upstream's "removed copies reinstalled" bug was latent here
(the generic add-on update re-ran the install): an update of any GitHub add-on (ReLimiter, Display Commander, MFG Ada
Unlock, the DLSS5 DX11 Bridge's version switch) never re-creates a file removed outside RHI; only Remove, then Install,
puts it back. No start-up push (D1 = No).

### #238 — DLSSG 20/30 Unlock and Ultimate ASI Loader in Update All

Behavioural port of upstream `bb9b2fd` (DLSSG 20/30 deployed at start) and `a1a4e48` (ASI Loader updates reach games). Both are
Update All families with their existing checks adapted (could not check when the lookup fails, the game is held by a failed
undo, or the record lacks its proxy name or hash; never a swap over a file removed or changed outside RHI), proxy names kept. The
ASI Loader updates only for the bitness it was installed for: once the game's executable reads as the other one (a game patch,
or Edit game pointing at another exe) the check could not check and the update refuses (Remove, then Install, picks the right
loader); never an unattended cross-bitness swap, and the Extras section's ASI Loader check says the same (never "Update
available" for an update that would refuse). Upstream's "x64 re-downloaded at every launch, x86 never updated" never
existed here (per-architecture stamped cache); tests pin it. No start-up push (D1 = No).

<!-- w12/shaders notes -->

### #239 — ReShade core headers with every shader pack

- Ported (upstream `ShaderPackService.Deploy.cs` `EnsureReShadeHeaders`, `ShaderPackService.Mirror.cs` `AddPackFiles`, origin/main `c1076d3`): `ReShade.fxh` and `ReShadeUI.fxh` go into the game with every sync that deploys at least one shader pack (ReShade install and update, the shaders-only sync, the Vulkan layer and XNA paths, which all use the one prepared sync). Before, only ClshortfuseShaders and MaxG2DSimpleHDR brought them, so packs that include them without shipping a copy (Prod80 and many others) failed to compile ("could not open included file 'ReShade.fxh'").
- Linux layout: the headers sit in RHI's own `reshade-shaders/RHI/_Core/Shaders` with that folder on ReShade.ini's `EffectSearchPaths` (each pack keeps its own folder; upstream copies everything into one `reshade-shaders/Shaders`). They are listed in `.rhi-manifest.json` like pack files, stay while one RHI pack remains and go with the last; a `ReShade.fxh` of the user's elsewhere is never touched. As upstream (a header missing from staging is skipped), headers that cannot be fetched never stop the packs (a local custom pack still works offline).

### #240 — Shader sync leaves no empty pack folders

- Fork bug (owner's Borderlands 3: empty `reshade-shaders/RHI/Prod80/{Shaders,Textures}` after Prod80 was turned off). Inside a journaled sync or ReShade removal the journal keeps its copy of each removed file beside it until the commit, so the folders were never empty when the sync tried to prune them. The folders that held RHI's files are now pruned after the commit (`DeploymentOperation.AfterCommit`), deepest first and only when empty; `reshade-shaders/RHI` itself goes with RHI's last file. A folder holding anything of the user's stays, a folder outside RHI's pack folders (the user's own, even empty) stays, nothing is followed through or removed as a folder link (when `reshade-shaders/RHI` or `reshade-shaders` itself is a link, no folder at all is pruned: they all live where the link points), and nothing outside `reshade-shaders/RHI` is touched. A failure or crash before the commit puts every file back in its folder. Upstream's mirror prunes every empty sub-folder of its whole managed `reshade-shaders` folder (it treats everything there as its own); RHI keeps to the folders its manifest listed. The pruning runs while the operation still holds its journal lock. Empty folders of packs no longer selected that no manifest lists (named after a catalogue pack — the owner's Prod80 leftovers from an older build, or from a crash between the commit and the pruning) are pruned by the next sync, by ReShade's removal (also when no manifest is left) or, after a crash during that removal, by the next ReShade install; put plainly: an empty folder the user made inside the folder of a pack that is no longer ticked goes with that pack's folder; an empty folder inside a pack that is still ticked (the user's, or one RHI left there before this build or after a crash) stays until that pack is unticked; `_Core` (it goes with every pack) and folders with other names stay.

### #241 — Shader sync mirrors RHI's shader folder

- Ported (upstream v2.8.8 Beta `f32704c`, `ShaderPackService.Mirror.cs` `MirrorManagedFolder`): a shader sync no longer deletes every RHI shader file and copies everything back. Per file: same size and SHA-256 as the staged copy (and still the hash RHI recorded) → left untouched and not journaled; RHI's copy with other content → replaced; new → placed; no longer selected → deleted. The manifest lists exactly what is deployed and is not rewritten when nothing changed, so applying the same shaders (Shaders/Add-ons Apply, Update All, a ReShade update) writes nothing in the game and a running game keeps its shaders. Every path mirrors: the shaders-only sync, ReShade's install and update (DX proxy and Vulkan layer, which no longer clean the packs out before the prepared sync), XNA. The core headers (#239) are mirrored like pack files; when they cannot be fetched this time, the copy RHI placed before stays.
- Linux deviations: upstream tells a changed file by size, then bytes only when the staged copy is newer (`IsFileStale`); RHI compares size and SHA-256 every time. Upstream deletes anything in its managed folder that is not planned; RHI deletes only files its manifest lists with their recorded hash (a file the user changed or added stays), and a planned path holding a file that is not RHI's still refuses the sync before any change, with a message that says how to go on (move or delete the file, or untick its pack in Shaders/Add-ons; for a core header in `_Core`, which goes with every pack, move or delete it only). Two catalogue packs whose ids would give one folder name refuse the sync with their own line (RHI's own clash, never "changed outside RHI"). Folders the mirror creates are journaled (a rollback or a crash before the commit removes them again). A pack folder or file that is a link refuses the sync before any change (RHI never writes through it). Upstream's sync at every launch never existed here (no start-up sync).

<!-- w12/update-all notes -->

### #242 — A game deferred because it was running is updated soon after it closes
- Upstream `79f5680` (`AutoUpdateService.EnqueueRetry`, `RetryPassAsync`): Automatic Updates queue the running games and a 60 s
  timer updates each one alone once it is no longer running.
- Linux: the background pass reports the games it deferred (`LinuxUpdateAllResult.RunningGames`); the loop keeps them in
  `DeferredGameRetry` and, every 60 s while any is left and "Automatically update RHI-managed components" is on, asks the
  existing running-game probe (`/proc`, no process started) about each. A game that has closed gets a pass of its own with
  the background pass's rules (update inclusion, holds, families, check first), once the busy gate is free. A game that
  runs again before its pass waits for the next poll; one whose pass ran is done (a failure is left to the next scheduled
  pass, as upstream drops it). Turning automatic updates off, or any change that restarts the loop, forgets the list (the
  restarted loop's first pass defers them again). A probe error is logged once and only means "ask again next poll"; every
  poll waits the full minute first. A pass that changed something writes "Deferred updates ran after the game closed:
  <game>." followed by the usual Update All counts. Manual Update All is unchanged: a running game is reported as
  deferred. Difference: upstream queues only games whose update check found something; Linux defers before checking (as
  before), so the closed game's pass does the check.

### #243 — Update All: a Custom-channel ReShade whose source DLL is gone is reported, not failed
- Upstream `49d4473` (`UpdateOrchestrationService.UpdateAllReShade`): a `FileNotFoundException` from a Custom-channel game
  whose DLL was removed from the Custom folder is caught; the card says "ReShade DLL not found — see Custom ReShade folder"
  and no crash report is written.
- Linux: manual Update All re-deploys ReShade without a check (#113), so such a game counted as a failed update. A
  ReShade on the Custom channel is now checked first (`ILinuxManagedUpdateBackend.ChecksBeforeManualRefresh`; the check is
  local: the chosen DLL is still there, and its hash): a source that is gone reads "could not be checked" and nothing is
  touched. The Update All line names it as it names a failure, after the counts: "Not checked: <game> (ReShade) —
  Custom ReShade source file is unavailable; installed DLL remains untouched." (PT-BR too; every such game is named
  wherever that line shows, so a background pass names it when it writes its line). Only a check whose reason is local is
  named this way (`LinuxUpdateItemResult.LocalReason`): a check made first because it is local (`ChecksBeforeManualRefresh`),
  or a check that says so itself (`ManagedUpdateCheck.LocalReason`: the MFG families' and GitHub add-ons' game held by its
  own failed undo, file removed or changed outside RHI, record without its file's hash or proxy name, game whose bitness
  changed; the GitHub add-ons' and RenoDX's missing or unreadable game executable, and a RenoDX installed from a local
  file); a source that could not be reached (a reshade.me or GitHub outage) stays in the
  "could not be checked" count. Difference: upstream writes its note on the game's card; the Linux card has no note
  line, so the reason shows in the Update All line (its tooltip holds the whole line) and in the ReShade section's
  update-check line. A source still there is refreshed as before. Stable, Nightly, No Addons and Legacy still refresh
  unchecked on every manual Update All.

<!-- w12/github-cache notes -->

### #244 — GitHub API cache: keep answers between launches, share overlapping requests, 30 s API timeout

- Ported from upstream `feb126c` (`GitHubETagCache` saved to `github_etag_cache.json`, 30-day `MaxAge`, saves batched
  2 s, `ApiTimeout` 30 s) and `1b51cb2` (overlapping calls share one request, `FreshFor` 60 s, rate-limit flag for
  api.github.com only). `GitHubConditionalCacheHandler` (#35) is still the one place: every service's api.github.com
  GET goes through it, so no per-service change was needed (upstream moved six checks onto its cache in `1b51cb2`).
- Kept between launches in `~/.cache/rhi-linux/github-api-cache.json` (`GitHubApiCacheStore`, `JsonFileStore` cache
  kind: an unreadable file is copied aside to `.corrupt-<utc>` and rebuilt). Each entry: URL + Accept, ETag /
  Last-Modified, content type, body, and when GitHub last confirmed it (a 200 or a 304; upstream only counts the 200).
  Dropped on load after 30 days, or when invalid or dated more than a day ahead. Limits as before: 512 answers, 8 MiB
  each; a body that is not UTF-8 text stays for the session only. Saves wait 2 s after the last change and are flushed
  when RHI exits. Never a request header: the token is added by `GitHubApiTokenHandler` behind the cache, and a request
  that carries its own Authorization header is neither cached, shared nor saved.
- Linux difference: a saved answer is only used once GitHub answered 304 this session (or, as before, while GitHub's
  advertised rate-limit window runs); it is never treated as current without asking. A 5xx, or a 403 that is no rate
  limit (GitHub's secondary limit in a start-up burst looks like one), at the next start reads as could not check;
  upstream serves its saved body on any error. An answer GitHub confirmed this session still stands in for such an
  error (#35). Upstream's 60 s reuse follows the same rule (it starts empty each launch).
- Linux difference: a request that times out reads as could not check ("The server took too long to answer: RHI
  stopped waiting after 30 seconds. Source: GitHub API", EN + PT-BR), even when an answer is cached; upstream hands
  back the stale cached body, which an update check would read as "current". The user's Cancel stays a Cancel, and a
  caller's Cancel ends only its own wait for a shared request. The 30 s covers the request and the body the cache reads;
  `HttpClient.Timeout` (5 min) stays for payloads, and the 60 s idle limit (#233) is unchanged.
- An answer that ended on another host after a redirect is not kept. `rhi.log` (`[github-cache]`) names how many saved
  answers were loaded at start and each one GitHub confirmed unchanged (304).

<!-- w12/luma notes -->

### #245 — Luma: Nexus-only mods are checked on Nexus, never updated from a GitHub build
- Upstream 2.8.8 Beta `20d3297` (`UpdateOrchestrationService` leaves Nexus-only Luma mods out of the GitHub build check
  and clears the stale badge; `MainViewModel.CheckLumaNexusUpdatesAsync` compares Nexus with a baseline). Behavioural
  port: the wiki's Download Link cell gives a download link, a Nexus Mods link, or both, in either order; a Nexus link is
  the mod's page, never its download (`LumaCatalogEntry.NexusUrl`, `IsNexusOnly`), and the release merge never fills a
  Nexus-only row from a same-named GitHub build. Before this the fork took the first link as the download, so a
  Nexus-only mod could never be checked (could not check, forever) and a GitHub mod listed Nexus-first was unusable.
- The check (`Network/NexusModUpdateCheck`, the one Nexus "newer file" check; #198 reuses it) uses the connected
  account's API key only (owner rule; upstream asks the anonymous GraphQL API), Nexus's v1 file list, and compares the
  newest MAIN/UPDATE file's upload time with the install time (upstream's baseline; no Luma install records a Nexus file
  id). No account / Nexus error / rate limit / a refused key = could not check. Only a 401 is a refused key (coordinator
  ruling in the w12 follow-up): its line names Settings → Accounts & updates → Disconnect, then Connect Nexus account,
  and that key is not asked with again this session until a key is saved (the account connected again). A 403 (a mod
  Nexus hides or removed) reads "Nexus Mods would not show this mod's files …" and never advises disconnecting a key
  that works. One file list per mod is kept for an hour; after a 429 Nexus is left alone for 5 minutes (the limit is
  the account's).
- Update never downloads it: Update All and the background pass count it as could not be checked (never failed). The
  fork's rows have no per-row Update button, so the Luma row has a Nexus button in its own column, first among the row's
  buttons (Nexus → ⚙ → Install/Remove → ⓘ; an Unreal game's Luma Engine.ini ⚙, #189, stays beside it). Every other
  row keeps the ⚙ → Install/Remove → ⓘ order and layout it had before: only the Nexus column takes no place while its
  button is hidden (`ResponsiveRow.SkipEmptyColumns="3"`, a column list read once when set; an entry that is not a
  column number is ignored). "Update on Nexus" (opens the page through
  `LinkHosts.NexusMod`) when Nexus has a newer file; "Open on Nexus" when no account is connected or Nexus refused the
  key (the 2 s tooltip names the control that fixes it) and, without asking Nexus, when RHI has not installed the mod
  (upstream's card links these mods' Nexus page; download it there and drop the file on RHI). Hidden otherwise.
- Pins gap 2 (upstream `b8094e6`, `SafeCombine` on Luma uninstall): Luma removal and update delete a recorded file or
  folder only inside the game folder, its binary folder or ReShade's `AddonPath` (where Luma's add-on goes); a ledger
  entry naming anything else is left in place and never blocks the removal; removal and update each log one line per
  such entry (an update also leaves it out of the new record).

### #246 — Luma mode: no manifest default (upstream removed lumaDefaultGames)
- Upstream 2.8.8 Beta `230ac6a` removed `lumaDefaultGames` from `manifest.json` (no upstream consumer since at least
  2.7.5). The fork still read it, so with the live manifest (no key) no game defaulted to Luma mode while the pinned 2.8.7
  fallback (offline) turned it on for 35 games. Now `LumaPolicyService` reads only `lumaRenodxCompat`: Luma mode is on
  only where the user chose Enabled, off for Disabled and Automatic, whichever manifest answers; saved choices are kept.
  The Luma library filter still lists games with RHI's Luma installed (record) or Luma mode turned on by the user.

<!-- w12/epic notes -->

### #247 — Epic Games Launcher in a Wine/Lutris prefix (classic manifests and the new launcher)
- Upstream (`c1076d3`, `GameDetectionService.Epic.cs`; classic manifests since before 2.8.5) reads the classic launcher's `ProgramData\Epic\EpicGamesLauncher\Data\Manifests\*.item` and the new launcher's (`com.epicgames.eglv2`) `%LOCALAPPDATA%\com.epicgames.eglv2\installations.jsonl` (last entry per installationId wins, only `complete: true`), naming its games from `HKCU\…\Uninstall\EpicGames-<artifactId>`, then the migrated `import-scan\v1-items\<installationId>.item`; uninstall entries the log does not mention are listed too; de-duplicated by path. The fork reads the same records inside every Wine prefix (standalone, Lutris, Heroic, Steam non-Steam shortcut), read-only, through the #90 store-launcher reader: `user.reg` only where the prefix holds Epic data; regular files only, opened without blocking, capped (manifest 4 MiB, log 32 MiB); a malformed log line is skipped with one scan warning per file; folders go through the prefix's drive links and the root-folder guard.
- Launch: upstream starts `com.epicgames.launcher://apps/<AppName>?action=launch&silent=true` (AppName = the new launcher's artifactId). The fork hands that URI to the launcher exe in the prefix (the `com.epicgames.launcher` URL handler's program from the registry, else the classic launcher's default places, then the new launcher's per-user `AppData\Local\Epic Games\Launcher\EpicGamesLauncher.exe`), with the #90 parent rules (Lutris: the game's own Lutris store entry, else the launcher's own config, else the prefix's parent launcher; Steam shortcut to the launcher: started through Steam; Heroic: its sideloaded launcher, else no command). A store id that is not plain letters/digits/`_ . -` never reaches the command (the launcher only opens).
- Lutris store services (fork only; w12 correction): Lutris' Epic Games Store, Ubisoft Connect, EA app and Battle.net services write one config per game — a copy of the client's config plus that game's start argument (`-com.epicgames.launcher://apps/<AppName>?action=launch`, `uplay://launch/<id>`, `origin2://game/launch?offerIds=<id>`, `--exec="launch <code>"`). Such an entry is its own game's Play and is not listed again as a card at the client's folder; an entry that starts another game is never a game's Play or a prefix's parent launcher (before, the first such entry in file-name order started every game of that store in the prefix). The dashed Lutris form of the Epic URI counts as a store hand-off.
- A prefix whose only store entries start one game each (no entry for the client itself, e.g. a per-game installer put the client into the game's prefix, or the client's own entry was removed from Lutris): every other game recorded there, and every store-library game found by folder layout, is still listed — with the prefix's runner and Wine fields but no launch command and no parent launcher (Play says to set one in Edit game), plus one log line per prefix. The scan notice counts them on their own line ("Lutris: N game(s) listed without a launch command — set one in Edit game", EN + PT-BR), never as skipped items; Wine prefixes whose runtime markers cannot be read report their games the same way. A prefix where only games share (no store entry at all) lists no extra games, as before.
- A per-game store entry that becomes its game's card moves from the client's folder to the game's folder, so its library key changes: favourite/hidden marks and Edit-game changes saved on the old card (keyed by the Lutris config file) do not follow it and must be set again. Not migrated.
- Uninstall entries (`EpicGames-<artifactId>`) the log does not mention are listed wherever the prefix holds Epic data (classic manifests or the new launcher's data folder), as upstream lists them whether or not its data folder is found.
- Ubisoft: Lutris names a game by its launch id, Ubisoft's record by its install id; where the two differ, the game keeps its card (Play through the client) at its real folder and its per-game Lutris entry stays a second card at the client's folder (no wrong game, nothing dropped; the same as before #247).
- Differences, all small: a game with no name anywhere keeps its folder name (upstream skips it); a DLC's classic manifest never names its game's card; upstream's `HKCU\Software\Epic Games\EpicGamesLauncher\AppDataPath` data-folder override is not read (only the launchers' default places; a relocated data folder inside a prefix is not found); a folder another store's record names keeps that store's hand-off.
- Not covered: the new launcher's native Linux build (`~/.local/share/com.epicgames.eglv2`, Proton-run Windows games) is not read; Epic games installed through Heroic/Legendary are unchanged.

<!-- w12/nr-logs notes -->
### #248 — Check Neural Rendering: three DLSS5 Feeder failures in plain words

Fork-only (owner-reported, Borderlands 3 `dlss5-feed.log`; no upstream commit in `b057033..c1076d3`). Extends #234's
**Log findings** (same rows: log, line, plain headline, a "Fix:" line; the matching text and path in the ~2 s tooltip).

- `0xBAD00012` (NotImplemented) for the Feeder's NGX "feature 18" requirements query: the driver did not confirm Neural
  Rendering support. The line proves only that (the DLSS5 Feeder's README records the same answer on a driver where the
  neural pass ran), so the row is worded that way and does not contradict the page's recommended method: nothing to
  change in RHI or the game; if the picture shows no neural effect, this driver and Proton (dxvk-nvapi) do not run it
  yet; DLSS Super Resolution still works. The same code for another feature is no finding, even on a line that mentions
  neural rendering. #248 also asked to name a method that works without Neural Rendering: every RHI Neural Rendering
  method needs it, so the row names none; DLSS Super Resolution (the game's own DLSS) is what keeps working.
- The Feeder's depth probe "depth is FLAT while the scene moves": a setting in ReShade's in-game overlay (Add-ons tab →
  Generic Depth → the buffer that moves with the scene), stated plainly as not an RHI control. Its "sampled depth is
  flat" line (a still scene or a menu) is no finding.
- The Feeder's "stopped: the DLSS evaluate crashed" after a change of the game's picture (swapchain colour space,
  ReShade's effect runtime made again, the feature rebuilt) that no delivered frame has come through yet, since the
  feature was ready in that run. A frame delivered while a rebuild for the change is announced ("holding the feature
  (re)build", "building:") but not ready yet is the old feature's and settles nothing; a change the feature survives
  without a rebuild (an alt-tab or effect reload on a D3D12 game, per the Feeder's README) is settled by the next
  delivered frame, so a later crash gets the generic row. The Feeder writes "frame N delivered" only for its first
  `log_frames` frames and then every 1800 frames, so after such a change a crash before the next delivered line (up to
  about 30 s at 60 fps) still gets this row; no other Feeder line proves a frame was delivered (its STALL lines also
  appear while a rebuild is held), and the row's last sentence covers that case. Then: restart the game with its final
  display mode (HDR, resolution) set in the game's own options; if the Feeder stops again, turn HDR off in the game's
  options (the Feeder's README records the same evaluate fault inside NGX with the DLSS 5 add-on, which a restart may
  not cure). This row replaces the generic `0xC0000005` row of the same crash (the evaluate lines right after the
  stopped line included, whichever the Feeder writes first); the generic row ("remove the method") stays for every other
  crash, including a Feeder crash on its first build, and a stopped line in a run with no other crash line is that run's
  generic row (never "No known errors").
- Every hint is a plain step (no RHI control named). Reads stay bounded; nothing is written.

<!-- w12/pins notes -->

### #249 — Regression pins for upstream 2.8.8 bugs that never existed here

Upstream v2.8.8 Beta fixed these in `713c222`, `d61a696`, `e634e52`, `79f5680`, `feb126c`, `49d4473`, `abf18c7`,
`a1a4e48`, `b8094e6`, `1b51cb2`, `f170aa6`/`865f784`. The rewrite never had them; tests (`Upstream288Pins*.cs`, plus the
existing tests named in the lane's report) pin today's behaviour, each proved by a mutant of the line it guards: numeric
DLSS version equality and the DLSS section re-read after a swap; a failed swap rolled back and the DLSS batch carrying
on past a failing game; OptiScaler Stable / DLSS NR / F5 updates keeping their variant, reporting the new version and
landing in Update History, as Luma updates do; the ReShade nightly reused for an unchanged Actions run; unchanged RenoDX
snapshots judged by HEAD validators; concurrent ledger writes; Luma TAA kept across a display-name change; the GitHub
token only on `https://api.github.com` and not carried through a redirect to `codeload.github.com`; Luma and shader
archive members with `..` or an absolute path refused; Luma removal deleting only its recorded files; the Ultimate ASI
Loader cache per architecture; Follow newest and the Streamline dropdown with `2.14.16.0-v2`. Two pins found real gaps,
both fixed in this wave. The DLSS result line (batch apply and restore, Apply defaults, Restore all) now names each
failed game with its reason after the counts ("Failed: N game(s) • <game>: <reason>", EN + PT-BR), as upstream `d61a696`
does in its mass-deploy summary, and its counts now follow the UI language (they were English in PT-BR) (pins
correction). Follow-up: the reasons a swap gives without one of its own ("Could not apply <component> <version>.", the
two Streamline refusals) are Portuguese in PT-BR too; games are told apart by library key, so the same game on two
stores is two entries; the platform's English-only count summary is gone; on a DLSS batch dialog narrower than 700 px
the line has its own row above the buttons (wide dialogs unchanged). Luma removal's inside-the-game check on the paths
its record lists (upstream `b8094e6`, `SafeCombine` on uninstall) is fixed and pinned in lane w12/luma. The default 3 s
wait for `pcgw_data.json` during a selection is pinned with its literal value.

<!-- w12/hdr-wsi notes -->

### #250 — Legacy HDR WSI: the tick only where the host needs it

Fork-only fix (owner report, no upstream commit; upstream RHI is Windows-only and has no HDR WSI layer). The per-game
"Legacy WSI" tick shows only when the HDR host probe says the layer is needed (an NVIDIA driver older than 595); it is
hidden on newer drivers, without a readable NVIDIA driver and until the host is probed. `ENABLE_HDR_WSI=1` goes into a
launch plan only on such a host (`LinuxHdrLaunchProfileService.OffersLegacyWsi`), so a tick saved earlier is left out of
the launch line RHI shows for pasting into Steam or into the app that installed an Xbox game, the Heroic/Lutris steps
and a game RHI starts directly — and stays saved (it applies again on an older driver; `game-library.json` is not
rewritten). The plan's note then says the saved tick is not used with this driver; with nothing saved it says nothing
about Legacy WSI there (no sentence about a control that is not shown). HDR Off is unchanged (no variables).

### #251 — HDR launch section only for games that can use HDR

Fork-only (owner decision; upstream RHI has no Linux HDR launch section). The HDR launch section shows unless RHI's data
says the game has no HDR and RHI installed no HDR mod on it (RenoDX, RenoDX Upgrade, Luma Framework, DX9 HDR); unknown,
offline, a rate limit or a failed lookup show it ("safe, not sorry"). `HdrSupportService` answers, first decisive source
wins: RHI's curated list (embedded `Hdr/hdr-support-overrides.json`, keyed `steam:`/`heroic:`/`xbox:`/`name:`), the
PCGamingWiki page's `hdr` field (page found as the graphics-API lookup finds it — manifest page URL, pcgw_data.json title,
Steam AppID, PCGW search — and read as wikitext through `action=parse`, sharing that lookup's request gate; `true`,
`hackable`, `limited`, `always on` → Yes, `false` → No, anything else → Unknown; an AppID PCGW does not know answers its
`Special:IdLookup` page, which falls back to the name search). For a game the app that installed it keeps a Microsoft
Store record for (the instance's `catalogue/products/<id>.json`, the file RHI reads the card's name from), that record's
`CapabilityHDR` attribute on PC turns a PCGW `false` or unknown into Yes (the publisher's own listing; the curated list
still wins). Answers are cached in `~/.cache/rhi-linux/pcgw_hdr_cache.json` with page and fetch time, asked again only
after a full Refresh or Settings → Clear cache; the lookup of a game the user has left is cancelled. A hidden section's
saved HDR mode stays in `game-library.json` but is not applied at a direct launch nor offered as launch text (HDR Off).
"Change resolution while playing" is not HDR: it has its own row below; when the HDR row is hidden it stays wherever a
desktop switch can apply (a game RHI starts, the desktop's tool installed) and switches the resolution around a direct
start; gamescope-only cases (store hand-offs, no desktop tool) need the HDR row and hide with it. Provenance is only in the
section label's 2 s tooltip (EN + PT-BR).

## Parity notes (upstream 2.8.8 release)

Wave 13 ports the upstream delta from the 2.8.8 beta sync point (`c1076d3`) to the 2.8.8 release (tag `RHI-2.8.8`,
`3689428`).

<!-- w13/addonpath notes -->

### #255 — ReShade add-ons follow reshade.ini AddonPath everywhere

Behavioural port of upstream `54ec8f2` (`AddonPackService.DeployAddonsForGame`, `DetailPanelBuilder.Extras.Unlocks`).
Upstream fixed two writers that ignored `[ADDON] AddonPath`: the add-on picker and MFG Ada Unlock from Extras. On Linux
both already resolved the folder through `RenoDxDeploymentService.ResolveAddonDeployPath` (the Addon Manager, and every
GitHub add-on: MFG Ada Unlock, ReLimiter, Display Commander, the DLSS5 DX11 Bridge), as did RenoDX, the RenoDX Upgrade,
ShortFuse, Luma, the DLSS5 Feeder and dropped add-ons. Two writers still put their add-on beside the executable and now
follow AddonPath (relative to the binary folder, or absolute): the Universal UE DOF Fix and NR Cost Scaler's
`dlssnr-companion.addon64` (its proxy, its INI and the owner's runtime stay beside `nvngx_dlssnr.dll`). Upstream 2.8.8
still puts these two in the game folder.

When AddonPath is set or changed after an install, the next install or update (Update All included) moves RHI's copy
from the path in its record to the AddonPath folder in the same journaled operation, and the record follows; upstream
deletes the game-folder copy its tracker lists. RHI's copy is deleted only while it still holds the bytes RHI placed; a
copy changed since is kept and the update refused, as before. A same-named file in the game folder that RHI does not own
is left, and the result line names it ("Not RHI's, so left in the game folder …", EN + PT-BR). Remove follows the record
wherever the file is. The component rows also look in the AddonPath folder when it lies outside the game tree
(upstream's MFG Ada Unlock check reads the AddonPath folder; the Linux file index already covered an AddonPath inside
the game). An AddonPath outside the game folder is used, as before (Luma relies on it); it is not refused.

<!-- w13/available-mods notes -->

### #256 — Available HDR mods becomes Available mods: Ultra+ column, ticks link to mod pages, counts, mod filters

Behavioural port of upstream `54ec8f2` (`MainWindow.Events.Settings.cs`, `Models/HdrModEntry.cs`,
`MainViewModel.GetAllHdrMods`). The toolbar button, dialog title, tooltip and localisation keys say **Available mods**
(`Ui.AvailableMods`, `Win.RHILinuxAvailableMods`; PT-BR "Mods disponíveis"). Columns: Game, RenoDX, Luma, **Ultra+**.
Ultra+ rows come from the theultraplace.com games list the card links already read (#183,
`~/.cache/rhi-linux/links/ultraplus-games.json`, 24 h); the dialog waits for that list only, not the ultrawide or HDR
lists. A game's Ultra+ page is the manifest's `ultraPlusUrlOverrides` entry for its name when that page is on
theultraplace.com (upstream `UltraPlusService.ResolveUrl`), else the list's. Rows are joined by the dialog's normalised
name (as RenoDX and Luma already are; upstream also normalises for Ultra+), the first Ultra+ entry for a name wins, and
a game with only an Ultra+ mod gets its own row.

Every ✓ or 🔨 with a page is a button that opens it; ✗ is plain text. The separate Download column is gone. RenoDX opens
the mod's own link (download, else Nexus Mods, else Discord, #197), and a game covered only by a generic add-on
(UE-Extended, Unity, Source) opens the RenoDX wiki's mod list (`github.com/clshortfuse/renodx/wiki/Mods`), as upstream;
Luma opens its download link; Ultra+ its game page. Link checks are unchanged per site: RenoDX and Luma links must be
http(s), Ultra+ pages https on theultraplace.com. The top line reads "{n} RenoDX mods, {n} Luma mods, {n} Ultra+ mods"
(upstream's counts), then which source could not be loaded (RenoDX or Luma catalogue as before, the Source database, the
Ultra+ list); the other columns still show. Search: a leading `renodx`, `luma` or `ultra+` (also `ultra` and
`ultraplus`, upstream's tokens), any case, keeps only games with that mod, and the rest of the text narrows by name
(`luma dead`); any other first word is a plain name search. Linux deviation kept from #11: the list covers the
catalogues, not only the library, so the counts are catalogue-wide.

### #257 — Available mods: Source engine games from the RenoDX Source database

Behavioural port of upstream `698956d` (`Models/RenoDXDbSourceEntry.cs`, `RenoDXDbService.FetchSourceEntriesAsync`) for
the database upstream `f5678e0` adds to its editor. `RenoDXdb-source.json` is read from RankFTW/rhi-repo `main` as the
Unity database is (#15; the loader is now shared): HTTPS on raw.githubusercontent.com only, 8 MB cap, kept 1 h in
memory, revalidated with its ETag, the last good copy and its ETag in `~/.cache/rhi-linux/renodx/`, then the copy pinned
at RHI 2.8.8 (rhi-repo `9a9cf39`, the file's only commit, 13 games). Its games join the RenoDX column after the Unity
ones (upstream's order), ✓ or 🔨 by `Status`, never over a named mod's row; Luma and Ultra+ merge into them by name.
`Bitness` is not read (upstream ignores it as well). A database that cannot be loaded leaves those rows out and the
dialog says so. Installing the Source add-on from RHI is not part of this (upstream added it in 2.9.3).

<!-- w13/manifest notes -->

### #258 — Manifest-only and Windows-only commits of the 2.8.8 release

Nothing to port in code; each reaches Linux through the fetched manifest or does not apply. Pinned by
`UpstreamManifest288ReleaseTests` with the entries copied from upstream's `manifest.json` at `RHI-2.8.8`.

- `e40845a` Portal `installPathOverrides` → `bin`: applied by `UpstreamGameLibraryPolicyService` as every install path
  override (inside the game root only, #45), so Portal's mods go into `bin`.
- `2281a09`, `d4dba12` engine versions (DAEMON X MACHINA Unreal Engine 4.20.3, Phantom Blade Zero Unreal Engine 5.7.4):
  `engineHintOverrides` become the game's engine hint, which the UE rules read (neither is in the DOF Fix range, UE
  5.0–5.6).
- `fc63285` Metro 2033 Redux `profileNameOverrides` and `cc08885` (manifest profile overrides win over upstream's cached
  NVIDIA profile matches): not applicable. There is no NVIDIA driver profile under Wine/Proton (#16, #211: the DLSS
  preset is RHI's own launch setting), and nothing in the fork reads `profileNameOverrides` or `profileExeExclusions`.
- `b1f3396` (one commit after the tag, upstream's DLSS manifest): the Streamline entry's label is now `2.14.16.0`
  instead of `2.14.16.0-v2` (same archive). The fork reads `dlss_manifest.json` from upstream's `main` and shows each
  entry's `version` as its label, so the list shows `2.14.16.0` with no change here; the package is cached once more
  under the new label.
- `698956d`, `be3bee9` notes: upstream now tells users to add a GitHub Personal Access Token rather than "Sign in with
  GitHub". The fork never had the sign-in (#163, #134 parked); the Settings note now says the token is recommended (it
  was "Optional"), why (almost every download comes from GitHub; 60 requests an hour without it, 5,000 with it) and how
  (github.com/settings/tokens → Generate new token (classic), any name and expiry, no scopes), as does the README.
- `e97d1a5`, `7d9a715`, `edeafed`, `3689428` `pcgw_data.json` updates: fetched at runtime (#12), nothing to port.

## Parity notes (fixes from upstream 2.8.9–2.9.3 sources)

### #262 — HDR Gaming Database links read the README's HTML table (#183 follow-up)

Upstream 2.9.3 `3d99906`. KoKlusz's README moved its games index from a Markdown list to an HTML `<table>` in November
2026, so the list (#183) parsed no game and the HDR Gaming Database link was gone from every card menu and ⓘ dialog.
`GameLinkCatalogue.ParseHdrDatabase` now reads each `<a href="…/HDR-Gaming-Database/discussions/N">Game</a>` and still
the old `* [Game](…/discussions/N)` lines. Names are HTML-decoded (`Ratchet &amp; Clank`), as upstream, then matched by
#183's rule (no ™/®/©, straight quotes, ignoring case); only https discussion threads of that repository are taken. A
non-empty README in which no game is recognised already kept the last good cached copy (and a loaded copy through Full
Refresh); tests now pin that for this list, so a further format change leaves the links as they were instead of removing
them. The README as served on 2026-11-16 (138 games) is a test fixture.

### #260 — OptiScaler F5 DLSSNR takes the renamed release zip (#157 follow-up)

Upstream 2.9.1 `1f8a32e`. Since v0.1.37 janblade's F5 release names its package `v0.1.37-Optiscaler-F5.zip` instead of
`OptiScaler-DLSSNR-F5-*.zip`, so the #157 rule above (that prefix only) found no package and every F5 install and update
failed. Upstream now takes the first zip whose name contains "OptiScaler" and does not start with "Optional". RHI takes
the one `.zip` whose name has "OptiScaler" and "F5" as a word of its own, does not start with "Optional" and is no
forwarder, debug, symbol or source build (`OptiScalerPackageProvider.SelectF5AssetName`), so both name shapes install
and the companions ("Optional-Vendor-Neutral-DLSS5-Forwarder.zip", "Optional-F5Low-Update-….zip", the troubleshooting
`.md`) are never taken. Linux deviation: a release with two such packages (v0.1.28 published a test build beside the
package) is refused and both names are shown; upstream takes whichever GitHub lists first. The asset list of v0.1.38
(`/releases/latest` on 2026-11-16) is a test fixture; the lists of v0.1.37.2, v0.1.36, v0.1.30 and v0.1.28 are pinned in
the tests.

Not ported: `1f8a32e` also treats a game as Unreal when the scan says Unknown or UE3 but the game is listed in the
UE-Extended database or its manifest entry carries a UE4/UE5 engine hint (Phantom Blade Zero). That half is deferred to
Forgejo issue #287 (wave 14).

### #261 — DLSSG 20/30 FG Unlock installs the 0.4.x release package (#238 follow-up)

Upstream 2.8.9 `68856af` (its ⚙ settings dialog is a separate item and not ported here). Since 0.4.0
sdli1995/dlssg_for_sm86 ships as a release package (`dlssg-release-0.4.2-x64.zip`): one proxy DLL, `dlssg_sm86.ini` and
the `dlssg_sm86/` folder (backend, kernel packs, bundled DLSS-G runtime, XeSS-FG, SR). RHI still deployed only
`version.dll` from the repository tree (#238), so frame generation never started. `Dlssg2030UnlockDeploymentService` now
takes GitHub's latest release: the version is the tag, the package is the one `dlssg-release-<tag>-x64.zip` asset (none
or a second one refuses; upstream takes the first `dlssg-release-*-x64.zip`), downloaded under the GitHub release hosts,
checked against the digest GitHub publishes, cached and stamped like every release payload, and extracted with the
checked extractor (no `..`, no rooted or duplicate names; a package without `version.dll`, the INI or the backend,
kernel and runtime DLLs is refused). Only what a game needs goes in: the proxy, the INI and `dlssg_sm86/` without its
logs or Markdown; readmes, manuals, `docs/` and the manifest stay out.

Each DLL name installs the mod's own build for that name (`version.dll` from the package root, the others from
`alternatives/`), never a renamed copy, in the mod's order: version, winmm, dbghelp, dinput8, then dxgi or d3d12.
`winhttp.dll` is no longer offered; an install on it is moved to `version.dll` by Update (old proxy and its Wine
override out, `version.dll` and its override in; refused with a line saying what to do when `version.dll` is taken).
Every package file is recorded with its hash. Remove deletes those that still hold RHI's bytes and the mod's own
`dlssg_sm86/logs/*.log` (upstream deletes the whole folder), names any file changed outside RHI and leaves it, and
prunes the empty folders after the commit point; folders an install creates are journaled, so a crash before the record
is saved removes them again. The INI is written as the release ships it (no `Router=` any more: 0.4 picks the RTX 20 /
30 kernels itself).

Repair of old installs: a record from the single-DLL path (no release tag; commit, router and blob-hash keys) or under
`winhttp.dll` reads as an update in the check and in Update All ("… (single DLL, before the release package) → 0.4.2"),
and Update brings it to the package: the proxy's build, the whole folder, new files placed, files the release dropped
deleted, the old metadata dropped. Linux deviations: an INI still holding RHI's bytes is replaced by the release's, one
the user changed is kept as it is (upstream rewrites it, keeping six known keys); a package file changed outside RHI
makes the check could-not-check and the update refuse, as for the proxy (#238). The repair runs through Update All and
Automatic Updates, not as a start-up push (D1 = No). Unchanged: new installs stay RTX 20 only (RTX 30 uses Universal
MFG) and the GPU-generation choice stays in the ⚙ dialog but no longer changes the INI. Pinned in the tests: the 0.4.2
release JSON, the package's entry list and its `dlssg_sm86.ini` (2026-11-14).

## Parity notes (upstream 2.8.9–2.9.4, lane renodx-reshade)

### #268 — Generic Unity add-on from its new location; manifest `componentUrls.unity64` / `unity32`

Upstream 2.9.5 beta `a593a09` (ported ahead of the 2.9.5 release, as the triage asks). Voosh moved the generic Unity
add-on to GitHub Pages: the 64-bit link is now `https://notvoosh.github.io/renodx/renodx-unityengine.addon64`; 32-bit
stays on his `renodx-unity` release, as upstream does (its new Pages copy returned 404 on 15 Nov 2026; on 16 Nov it
serves, and upstream's manifest still points 32-bit at the release). The manifest's `componentUrls.unity64` / `unity32`
move either link without an app update (`GenericUnityAddonUrls`); upstream's manifest on 16 Nov 2026 (`7e234dc`) sets
both, and that `componentUrls` block is a test fixture. The add-on is recognised by file name, so the older links in
the database, the wiki, manifest snapshot overrides and install records all follow the current one: a game with the
add-on from the old release link shows an update, which installs from the new link. Checked on 16 Nov 2026: the old
release links still serve the 14 Oct build, so nothing breaks before the move; the new links serve the 16 Nov build.

When a link cannot be reached, the download tries the add-on's other links in upstream's order (new Pages, old
release, old Pages, ShortFuse's Pages); the record keeps the catalogue's link and the failure names every link tried.
Linux deviations: a manifest link is taken only when the RenoDX download policy allows it (HTTPS, a trusted host) and
it names a 64- or 32-bit add-on to match its key; anything else keeps the built-in link (upstream takes any http(s)
link). Each fallback link passes the same policy. A copy downloaded from a fallback link is not reused from the cache
for the catalogue's link, so it is downloaded again while that link stays unreachable. Not ported from `a593a09`: the
Built-in add-ons setting (Generic Depth / Effect Runtime Sync), which belongs to the ReShade settings lanes.

Wave 15 (lane renodx-luma): upstream 2.9.6.10's manifest (`5c64d61d`) moves the 32-bit add-on to Voosh's Pages too; RHI
Linux takes it through `componentUrls.unity32` (built-in link unchanged, as upstream). Checked 2026-12-16: the Pages
`addon32` serves the 10 Dec build (155 MB, under the 256 MiB add-on cap); the old release link still serves the 14 Oct
build. Pinned with the 2.9.6.10 `componentUrls` fixture.

### #267 / #265 — Shader packs you downloaded are checked for updates at every start, manifest packs included

Upstream 2.8.9 `b59a60f` (`EnsureDownloadedPacksAsync`) and 2.9.4 `73af594` (`EnsureManifestPacksAsync`). RHI Linux had
no start-up check for staged packs at all: with "Download all shaders" on, start-up staged only the packs missing from
the cache (#194), and an install refreshed only the packs that game uses. Now every start checks each pack already in
the cache, whatever the setting and whether or not a game uses it, and stages it again when its source has a newer
build (`ReShadeShaderPackService.RefreshDownloadedAsync`); packs never downloaded stay on demand. The catalogue is
refreshed from the manifest first, so the packs it adds (SD Shaders, UltrawideSideGlass, BaBa Shaders…) are checked
with the built-in ones in one pass; upstream needs a second pass because its start-up check runs before the manifest
loads. Games get the new files with their next shader sync (ReShade install or update, Shaders/Add-ons, Update All of
ReShade), as before.

Two Linux gaps closed on the way. A branch-archive pack (`DirectUrl`, most packs) was keyed by its link alone, so it
never updated once staged; its version is now the server's ETag, else its Last-Modified, asked with a HEAD under the
shader-pack policy (upstream `ResolveDirectUrlVersion`). Each pack staged by an older build is therefore downloaded
once more after the upgrade. A pack that is one `.fx` / `.fxh` file (UltrawideSideGlass's release asset) was refused
("format is not supported"); it is now staged in the pack's `Shaders` folder, as upstream copies it. Upstream's
second 2.8.9 fix (shaders a pack removed or renamed staying behind) never applied here: each build of a pack replaces
the whole staged tree.

Linux deviations: when the server cannot be asked or sends no validator, the staged copy is kept (upstream downloads
it again on every check). The refresh runs under the pack cache gate; a ReShade install that staged a pack just
before could see it replaced before it copies it, as two installs at once already could, and its journaled sync then
fails and is undone rather than deploying a mix.

Zenteon+ (w14 last fixes): upstream 2.9.4's manifest lists "Zenteon+ Shaders by Zenteon" as a `DirectUrl` pack whose
link is a free Patreon file (`https://www.patreon.com/file?h=…&m=…`, no login), which answers 302 to a signed link on
`c<digits>.patreonusercontent.com` serving the zip (checked by hand 2026-11-17). It now downloads under its own policy,
`DownloadSources.ShaderPackPatreon`: HTTPS only, `www.patreon.com` with the path `/file` only (a new path rule in
`TrustedDownloadPolicy.HostPaths`), redirects only to `c<digits>.patreonusercontent.com`, 64 MiB. The other shader packs
keep the GitHub / GitLab policy, which still refuses Patreon. The download uses a client that follows no redirect and
keeps no cookies (`TrustedDownload.DownloadCheckingEachHopAsync`): every redirect target is checked before it is
requested (at most 3), requests carry the user agent only (no cookie, no token), and a refused link is reported without
its query string, so the signed `token-hash` never reaches a message or `rhi.log`. The link names one file (a new
version gets a new link), so it is the pack's identity: no HEAD, and the staged copy is kept until the manifest's link
changes. A download whose link has no file name is extracted as a zip when it starts like one.

### #287 — RenoDX: GitHub fallback for modder-hosted add-ons, second-download names, Unreal mod for known UE4/UE5 games

- **GitHub fallback** (upstream 2.8.9 `ef62d59`). An add-on at `<owner>.github.io/<repo>/<file>` (Marat's UE-Extended and
  other modders' sites) that cannot be reached is downloaded from `github.com/<owner>/<repo>/releases/download/snapshot/<file>`,
  then from ShortFuse's snapshot release; the generic Unreal add-on falls back to ShortFuse's release and Pages, as
  upstream. The same candidate list carries #268's Unity links (`RenoDxDownloadFallback`). Only network failures
  (unreachable, timeout, an HTTP error) move on to the next link; every link passes the RenoDX download policy, and a file
  that is not a PE add-on still fails the install. The record keeps the catalogue's link, so the update check asks that
  link; while it stays unreachable the check says it could not check.
- **Second-download names** (upstream 2.9.3 `870f4a9`, `AddonFileNames`, same pattern: ` (1)`, `(2)`, ` - Copy`,
  ` - Copy (2)`). A dropped or watched `renodx-x (1).addon64` installs as `renodx-x.addon64` and is recorded under that
  name. An install or update that finds a second download of the add-on it is placing no longer refuses it as a foreign
  RenoDX add-on. Linux deviation: upstream deletes such copies; RHI never deletes a user's file, so it renames each to
  `<name>.rhi-duplicate` (ReShade loads only `.addon`, `.addon32` and `.addon64`) inside the install's journaled
  operation (a failed install puts it back), names it in the result and keeps the list on the RenoDX record
  (`RenoDX.DuplicatesSetAside`). Removing RenoDX leaves those copies as they are. A second download of another mod is
  still refused as a foreign add-on. Not applicable: upstream's "Download from Discord" state for an unrecognised
  add-on (and its clearing after uninstall) never existed here; the Linux probe already counted any `renodx*` add-on as
  RenoDX, second downloads included.
- **Unreal mod for known UE4/UE5 games** (upstream 2.9.1 `1f8a32e`, the half #260 above deferred). When no named mod
  matches and the game's files do not look like Unreal, the generic Unreal mod is still offered when RHI's data says
  UE4/UE5: the manifest's engine hint, or the game's own engine hint (`Unreal Engine 4…` / `Unreal Engine 5…`; `Unreal
  Engine 3` does not count), or an entry in the UE-Extended database (`RenoDXdb-unreal.json`). A Unity game stays
  Unity, as upstream. Linux deviation: upstream also changes the engine tag to Unreal; here only the RenoDX choice
  changes. A game known only from the UE-Extended database keeps its engine hint, so the Unreal-only extras that read
  the hint (RenoDX's Engine.ini line, the UE-Extended switch) stay off until a manifest or scan hint says Unreal.
- **Unreal warnings in Info** (2.8.9): not applicable; the Linux Info dialog never showed upstream's "Common Unreal
  Engine mod warnings" block.

### #288 — Vulkan ReShade follows the chosen channel and version; update badge and Legacy for Vulkan games

Upstream 2.9.3 `badb2d9`. Upstream installs one Vulkan layer for the whole PC (`VulkanLayerService`); its three bugs
came from that shared copy: a Vulkan game kept the build the layer had (6.7.3 after 6.8.0), showed no ReShade update,
switched Nightly/Stable unreliably (it compared the layer DLL by size), and ignored a Legacy choice. Upstream now brings
the shared layer to the game's channel on install, resolves one channel for all Vulkan games (an explicit Stable never
hides another game's Nightly or Legacy) and asks to apply a Legacy version to all Vulkan games.

RHI Linux has never shared the layer: since #92 each Vulkan game has its own layer in the prefix, installed from the
channel and version that game chose, recorded on its ReShade record and checked by the same update check as the DLL
ReShade. So nothing was broken here; the three upstream cases are pinned as tests
(`ReShadeChannelTests.VulkanChannel.cs`): a layer on an older Stable shows the update and the update installs the newer
build; Nightly and Stable swap the layer DLL even when both builds are the same size (compared by content); a Legacy
version installs into the layer and stays pinned. Linux deviation: no "apply to all Vulkan games" question, because a
channel or version choice is that game's own and changes no other game's layer.

### #286 — RenoDX Source engine one-click install (partial: matching and folder rules; the DXVK chain waits for a game test)

Upstream 2.9.3 `870f4a9` / `3da42bc` (`SourceEngineSetup.cs`, `MainViewModel.SourceEngine.cs`): for the games of
`RenoDXdb-source.json`, ReShade as `d3d9.dll` beside the engine (bin for 32-bit games, the main folder for 64-bit,
Garry's Mod both), stable DXVK's `d3d9.dll` as `dxgi_dxvk.dll` loaded through ReShade's `[PROXY]`, `[GENERAL]
Disable=1`, a pre-made `ReShade2.ini`, `dxvk.conf` with the two `deferSurfaceCreation` lines, `-insecure` in RHI's launch
options with a VAC warning, a Source Engine badge, and update and uninstall for all of it.

Linux design (comment on #286, 2026-11-16). The chain's point is ReShade's second, Vulkan runtime on DXVK's device
(`Disable=1` turns the DirectX 9 one off). Under Wine, stable DXVK asks for `winevulkan.dll` before `vulkan-1.dll`
(found for #200), so ReShade most likely never gets that runtime and the game would be left with none; the runner's own
DXVK has the same problem. The route that reaches the same runtime is #200's: a DXVK build that asks for
`vulkan-1.dll` first (DX9 HDR's) as the game's `d3d9.dll` and ReShade on this game's Vulkan layer (#92). That needs a
game run to confirm, so this wave does not install the mod.

Ported now:
- Matching (`RenoDxSourceEngine`, upstream `GetDbSourceEntry` / `MakeGenericSourceFor`): a game the Source database lists
  (exact name, then ignoring punctuation and spacing) gets "Generic Source Engine", CommandGenius's add-on
  (`CommandGenius/renodx` snapshot release, 64- and 32-bit), with the database's comment as its note and WIP status, when
  no named RenoDX mod matches. The catalogue and Available mods share one database loader.
- Upstream's folder rules (`DetectTargets`, `PrimarySubfolder`), pinned with upstream's test layouts; Linux matches the
  `bin` / `win64` folders and engine DLLs ignoring case. Not used yet: the install folder change belongs with the
  one-click install and the install-folder work (#293).
- Installing the Source add-on is refused before any download with a plain EN/PT-BR reason that points to the RenoDX
  wiki's manual steps, so the add-on is never placed without the chain it needs.

Deferred to the owner test: the DXVK chain (above), `dxvk.conf`, the `ReShade2.ini` and `Disable=1` handling (not needed
on the layer route), Garry's Mod's second install, moving a 32-bit main-folder ReShade to bin, the Source Engine badge,
update and uninstall. `-insecure`: RHI Linux hands Steam, Heroic and Lutris games to their client, whose launch options
RHI does not edit, so the one-click install will say to add it there (upstream's own advice for Steam starts).

## Parity notes (upstream 2.8.9–2.9.4, lane library-updates)

### #266 — The app update check never says "up to date" when GitHub refused it (2.9.4)

Upstream 2.9.4 fixed its update check reading GitHub's hourly-limit refusal as "no newer version". Here the check
already told a refusal apart, but the GitHub API cache (#35/#244) answers a refused or rate-limited request with the
release list it holds (confirmed this session, or saved by an earlier launch while GitHub's advertised rate-limit window
runs), and the check read that older list as current, so RHI-Linux said "You have the newest version" when a newer
release might be out. The cache now marks every answer it stands in with (`X-RHI-GitHub-Stand-In: rate-limit` or
`refused`), and the app update check refuses such an answer: it says GitHub's hourly request limit is reached (and that a
token raises it) or that it could not check, and offers no release page. An answer GitHub confirmed less than a minute
earlier (the cache's ordinary reuse) still counts. Every other caller of the cache keeps the stand-in answers as before.
The start-up check stays quiet unless a newer release is found, as upstream. Not part of this lane: upstream 2.9.4's
handling of an expired or revoked token.

### #291 — Hidden games are left out of library-wide changes (2.8.9)

As upstream 2.8.9: a hidden game is never changed by anything that runs over the whole library. Left out are Update
All (and its availability: the button is off when only hidden games have RHI components), the automatic component pass
and its after-the-game-closed pass (#242; a game hidden while it waited is dropped), Follow newest DLSS / Streamline
(#177, the Linux form of upstream's automatic DLSS / Streamline updates), and every Settings "Apply to all games" or
"Deploy to all" button: ReShade settings, ReLimiter settings, peak brightness, the INI mass deploy (and the counts their
questions name) and the OptiScaler overlay key. The game's own buttons still work. One rule
(`GameLibraryFilter.Unattended`) decides it for every caller. Linux deviation: upstream's Update All already skipped
hidden games; here it did not, so it changes with this port. Not changed: games set to the global shader / add-on set
still follow it when the global set is saved (a choice the game itself made, not an apply-to-all), and the DLSS batch
dialog lists every game because the user ticks each one.

### #292 — Update cadence across restarts, hourly with a token, link lists every 4 h, Refresh rescans (2.8.9–2.9.3)

- **Cadence.** The automatic pass (component updates and Follow newest DLSS / Streamline) runs every 4 hours, every
  hour while a GitHub token is in use (upstream 2.9.2; the interval is read before each wait, so adding or removing a
  token changes the next one). The time of the last pass that ran to the end is kept in
  `~/.local/share/rhi-linux/update-check.json` (a cache: unreadable means "never", and it is replaced). A start waits
  what is left of the interval since that pass, or runs at once when it is over (upstream 2.8.9: "at least every 4
  hours, even if you restart RHI"). Linux difference: before this, every start ran a pass at once and any Settings save
  with automatic updates on ran another; now only turning automatic updates or a Follow toggle on runs one at once.
  A manual Update All counts as a pass and restarts the countdown, as upstream's manual check does. The hidden
  `UpdateCheckIntervalHours` setting (always 4) is no longer read. A token GitHub rejected counts as no token.
  Upstream's floor of 5 minutes before the first periodic check has no counterpart: its launch check runs separately,
  here the first pass is that check.
- **Ultra+ and ultrawide fix lists** are kept 4 hours instead of a day, and a list loaded earlier in the session is
  asked again once it is older than that (the copy in use stays until the new one is in; a list that cannot be fetched
  is asked again after 5 minutes). The HDR Gaming Database list stays at a day. Full Refresh already downloaded every
  list again (#174), as upstream 2.8.9 now does.
- **Refresh rescans the selected game** (upstream 2.9.3 `5b0054b`): Refresh here was always the full refresh (every
  detector, every cached analysis dropped), so DLSS a game update added or removed already showed at once. Pinned by a
  test, no code change.

### #289 — Update History records every component (2.9.3)

Upstream 2.9.3 (`487b4fc`) added Update History entries for components its own update paths missed. Here every
install, update and removal through the managed component path (Install, Update, Update All, the automatic pass,
dependencies installed on the way) was already recorded by diffing the deployment ledger (#18/#112), today's
list (Universal MFG, DLSS Enabler, NR Cost Scaler, Ultimate ASI Loader, RE Framework, UE DOF Fix, ReShade on either
channel, the Addon Manager) and the NR DLL swap. DLSS5 Feeder and DX11 Bridge are listed under their own names
(pinned). The gap was DLSS and Streamline files outside Follow newest: the DLSS batch, the DLSS defaults and the DLSS
panel's swap and restore wrote nothing. They now record one entry per DLL family ("DLSS SR (nvngx_dlss.dll)",
"Streamline (sl.*.dll)") with the version before and after (read from the DLL), and a failed swap with its reason.

One generic hook, `ComponentHistory.Record(game, component, action, from, to, …)`, keyed by `ManagedComponentKind`,
writes for any change made outside the managed path; an update is written only when the version changed (upstream
`ShouldRecord`), a failure always. A new component recorded through the managed path needs nothing but its name in
`LinuxManagedComponentService.DisplayDependencyName` (or `ComponentHistory.NameFor`). Not applicable: DXVK (the runner's,
never RHI's here). Nexus Mods files reach RHI as dropped add-ons or Luma packages and are recorded on those paths.

### #295 — ⚙ and Settings saving fixes from 2.8.9, checked one by one

- **Add-on watch folder that does not exist** (fixed): Settings saved any typed folder and the watcher then said it
  could not open it. Save now keeps the previous folder, saves the rest and says the folder does not exist. An empty
  box (Downloads) and an unchanged folder are saved as before.
- **Invalid ReLimiter custom FPS** (fixed): an empty or out-of-range custom box was saved as "no cap" without a word.
  It now keeps the saved cap and the line says the value must be a whole number from 20 to 1000.
- **Keys saved on press, typed folders and peak brightness saved on blur** (Linux deviation, not ported here): the
  Linux Settings dialog saves everything with its Save button, so no typed value is lost to a missing Enter. Save on
  change comes with the Settings restyle (phase 2 of wave 14). The overlay, screenshot and ReLimiter OSD key editors
  hand their value to that Save.
- **A failed ⚙ save reverts and says why** (already so): the ⚙ presenters save through `ParityPersistence.TryPersist` or
  the operation result; a refused save puts the control back to the saved value and shows the reason.
- **"Deploy dxvk.conf" reporting success after a failed copy** (not applicable): Linux has no separate dxvk.conf deploy
  button; DXVK HDR writes `dxvk.conf` journaled and its failure is the operation's failed result.
- **Addon Manager switching an add-on back off silently after a failed download** (not verified in this lane): the
  Addon Manager's update path reports a failed download as could-not-check; the selection-apply path was not traced to
  the end. Left open on #295.
- **RE Framework "Delete _storage_" stuck on "Deleting…"** (already so): the button is restored in a `finally` and the
  result line is shown.
- **ReShade hotkey "Applied!" with no reshade.ini** (not applicable): Linux has no per-game hotkey Apply button; keys
  reach games through "Apply to all games", whose line counts only the ReShade.ini files it wrote.
- **ReLimiter ⚙ with a separate add-on folder** (already so since #255): the ⚙ finds relimiter.ini in the AddonPath
  folder.

### #294 — Detection fixes (2.8.9–2.9.3)

- **Helper libraries and exes made games look DX12** (fixed; upstream 2.9.2 `93d0fcb`): the graphics-API detector's
  last step reads nearby binaries, and FFmpeg (`avutil`, `avcodec`, …), Qt 5/6, SDL 2/3, CEF, ANGLE (`libEGL`,
  `libGLESv2`) and `d3dcompiler` name D3D11/D3D12 whatever the game renders with (OpenMW, an OpenGL game, read as DX12).
  They are skipped there now, with upstream's list, and so are RHI's own helper exes (`gitc-uplift-helper64.exe`,
  `dlss5-feed-host64.exe`) and crash reporters / uninstallers.
- **GOG games read as 32-bit from the uninstaller** (already so; upstream 2.9.3 `870f4a9`): upstream took the biggest
  exe in the folder for bitness. Here bitness comes from the chosen game exe, and the chooser has always skipped
  uninstallers, redistributables and crash handlers by name (`unins000.exe`, `UnityCrashHandler64.exe`). Pinned with
  Ghost Song's layout (a 3 MB 32-bit uninstaller beside a 650 KB 64-bit game exe).
- **Running-game tracking following the crash reporter** (already so; upstream 2.9.3 `2984022`): the running probe
  matches the chosen exe's full path in `/proc/<pid>/cmdline`, and the chooser never picks `CrashReportClient.exe`
  (pinned with Phantom Blade Zero's layout).
- **DLSS / Streamline for Unreal games outside `Binaries`** (already so): DLSS detection reads the game's whole file
  index (depth 8 from the install root), not only the exe's folder, and manifest `dlssPathOverrides` /
  `streamlinePathOverrides` (#155) reach deeper layouts such as Mafia: The Old Country's.
- **Config button and UE-Extended Engine.ini with several PCGW config paths** (not applicable): RHI Linux never used
  PCGamingWiki's config paths (see #12); the Engine.ini RenoDX writes (#217/#218) has its own lookup, which this lane
  did not change.

### #290 — Block Steam updates (2.9.4)

Upstream 2.9.4 adds "Block Steam updates" to the Game settings cog beside a Steam game's title: the game's Steam app
manifest is made read-only so Steam cannot update the game, and turning it off lets Steam update again. Ported as a
header action beside Favourite / Hide ("Block Steam updates" / "Allow Steam updates"), shown only for a Steam game whose
manifest RHI finds; Linux has no Game settings cog yet (the header is restyled in phase 2 of wave 14). The tooltip says
what it does to the user's Steam: Steam may show the game as needing an update, or report a disk write error, while it
is blocked.

Linux details: the manifest is `steamapps/appmanifest_<appid>.acf` in the game's own Steam library (the parent of
`steamapps/common/<installdir>`), so native and Flatpak Steam libraries (`~/.var/app/com.valvesoftware.Steam/…`, a real
folder on the host) and extra library folders all work. RHI checks that the manifest's `appid` and `installdir` are this
game's, and that the path is a regular file and not a link, before touching it. Blocking is refused while Steam is
updating the game (`StateFlags` update running, started or paused); an update that is only queued can be blocked, which
is the point. Not journaled: nothing in the game folder changes, and the change is undone by the same switch.

Why read-only is not enough here (w14 final review, checked 2026-11-17 against the Steam client on the owner's machine):
Steam writes per-app files by writing `<name>.tmp` beside them and renaming it into place — `linux64/steamclient.so`
carries the formats `%s/%s.tmp` and `%s/%s_%u.acf` and the log line `[AppID %u] Failed to rename temp file for '%s' from
'%s' to '%s'`, and every app manifest in that library has the mode a newly created file gets. On Linux `rename(2)` onto a
file needs write access to the folder, not the file, so a read-only manifest is simply replaced the next time Steam
writes it. On Windows (upstream) that replace is refused, which is why the block holds there.

So the Linux port matches upstream's function (Steam can't update the game) in three steps (w14 last fixes):

1. `AutoUpdateBehavior` in the manifest is set to `"1"` (Steam's "Wait until I launch the game"), editing only
   that value in place (a missing line is added beside its neighbours, same indentation and separator).
2. The manifest is made read-only (upstream's step).
3. It is made immutable: `pkexec <chattr> +i <manifest>`, the exact path as its own argv entry, never through a shell,
   with the desktop's polkit password prompt. Before running it RHI checks that `pkexec` and `chattr` are on PATH, that
   the file system has inode flags (`FS_IOC_GETFLAGS` on the open file, as `lsattr` reads it) and that Steam is still not
   updating the game; afterwards it reads the flag back. An immutable file can be neither written nor replaced by a
   rename, so Steam cannot record or apply an update.

The ⚙ panel says "Blocked" only when the flag is confirmed. Where step 3 cannot happen — no `pkexec` or `chattr`, a file
system without the flag, the prompt cancelled or authentication refused (pkexec exit 126/127), chattr failing, or the flag
not reading as set — steps 1 and 2 stay, the switch stays on, and the status says "Partly blocked": Steam may still
update the game when it is launched, with the reason; turning the switch off and on again retries the lock. The
originals (the manifest's mode and its `AutoUpdateBehavior`, or that it had none) are recorded before anything changes, in
`~/.config/rhi-linux/steam-update-blocks.json` keyed by the manifest path; a retry keeps the first record. Turning it off
runs `pkexec chattr -i` first (a cancelled prompt changes nothing and says the manifest stays locked), then puts back the
original `AutoUpdateBehavior` and mode (with the owner's write bit). The tooltip says Steam may show an update or disk
write error while the manifest is locked. The privileged step is `IPrivilegedRunner` and the flag read `IFileFlagsReader`,
both injected in `SteamUpdateBlockService`; tests use a fake and never run `pkexec`.

Known gap: if Steam rewrites a launch-only (not immutable) manifest while it is running, it writes its own copy of the
manifest and can put back its `AutoUpdateBehavior`; the switch then reads off and the recorded originals stay until the
next block.

### #293 — Game folders: Remove from RHI and Removed games (2.9.0–2.9.3; partial)

- **Remove from RHI** (ported): a header action beside Hide for every detected game. The game is gone from every list,
  Hidden included, and a scan does not bring it back: the library file keeps it under `RemovedGames` by its library key
  (omitted while empty, so the file keeps the shape older builds wrote). Upstream places the button in Management;
  Linux has no Management section yet, so it sits with Favourite / Hide (restyle in phase 2). A game the user added is
  removed with the existing "Remove manual game", as upstream deletes it. Uninstalling the game's components at the
  same time: see the library-folders lane below.
- **Settings → Removed games** (ported, as its own Settings tab; upstream Tools & Maintenance › Troubleshooting): every
  removed game, newest first, with Restore, which drops it from the list and rescans so the game comes back.
- **Reset install folder** (by design here): Linux's Edit game keeps one install-folder override per game; clearing it
  goes back to the folder the scan found, so upstream's "goes back to an earlier pick" bug has no counterpart.
- **"Folder moved → offer Refresh instead of a folder browser"** (not applicable): RHI Linux never opens a folder
  browser for a missing game folder; it says the folder is missing and offers Refresh and Repair after move (#38).
- **Custom game folders and install-folder migration:** see the library-folders lane below.

## Parity notes (upstream 2.8.9–2.9.4, lane extras-addons)

### #283 — Load ReShade as ASI (2.8.9)

Upstream 2.8.9 `fdcc5b4` (`MainViewModel.ReShadeAsi`). ReShade's ⚙ has a "Loading" section with **Load ReShade as ASI**
(Off / On). On renames RHI's ReShade to `ReShade64.asi` (`ReShade32.asi` on 32-bit games) for an ASI loader; RHI does
not install a loader (ASI Loader in Extras, or the user's own). Installs and updates keep the name: the setting wins
over the user's DLL name and the manifest's, and an installed ReShade keeps its recorded name on update. Off renames it
back to the user's DLL name, else the automatic one (manifest, then the graphics API's). While it is on, the DLL-name
dropdown is locked to the `.asi` name and says where to turn it off, as upstream greys it. Not offered for Vulkan games
(ReShade runs there as a layer). The setting is stored per game beside the DLL-name choices (`dll-names.json`,
`reshadeAsi`).

Linux adaptation: an `.asi` gets no Wine DLL override (only an ASI loader loads it); the rename goes through the #196
in-place rename, so the file, the Wine override (the old name's restored, none for the `.asi`), the saved setting and
ReShade's record move in one journaled operation, and a refused or failed rename leaves the setting as it was.
Deviations: upstream backs up a game file already at the target name as `.original` and renames over it; RHI Linux
refuses and names the file (game files are never overwritten by a rename). The switch is refused, with the reason,
while another component decides ReShade's name (the OptiScaler chain's `ReShade64.dll`, ShortFuse, the DirectX 9
translation, DX9 HDR, the XNA GAC install). Without ReShade installed the ⚙ is not shown on Linux (the ⚙ is for an
RHI-managed ReShade); the setting can still be saved through the service, and the DLL-name dropdown then shows the
`.asi` name the install will use.

### #284 — ASI Loader: Hooked names for extras, names in use greyed, renames followed (2.9.0)

Upstream 2.9.0 `a54bb3e` (`HookedDllNames`, `MainViewModel.UalHooked`, `DetailPanelBuilder.Extras.DllNames`). With RHI's
ASI Loader installed as X.dll, the DLL-name lists of 20/30 FG Unlock (RTX 20 FG Unlock on Linux), Universal MFG,
RTX Encore and DLSS Enabler offer XHooked.dll right after X.dll, marked "loaded by ASI Loader": ASI Loader loads it as
the real X.dll, so the extra runs alongside it. 20/30 FG Unlock copies its X.dll build under the Hooked name; RTX
Encore offers no Hooked name for its Bink names (they already use Hooked for the game's own Bink file). Names another
RHI component's file uses in the game folder are greyed with that component ("in use by …") and cannot be chosen; a
Hooked name the game's own DLL already sits under is greyed as the game's. Installing ASI Loader under an extra's name
moves the extra to XHooked.dll and its record (file and recorded name) follows, in the same journaled operation and
ledger write as ASI Loader's install; the install says which extra moved. Removing ASI Loader moves it back to X.dll.
An existing Hooked file stops the install, as before. Reinstalling ASI Loader never chains its own file (Linux: an
installed ASI Loader is updated in place; Install refuses while it is installed).

Linux adaptation: Wine overrides follow each rename. The extra's own `native,builtin` override for X.dll goes back first
and ASI Loader sets its own; XHooked.dll needs none (Wine loads a DLL it does not ship from the game folder); on removal
ASI Loader's override goes back and the extra gets X.dll's override again. A crash in between is rolled back by the
journal (the extra back under X.dll with its override). Deviations: a Hooked name is refused at install unless ASI Loader
is installed under the name it stands in for (upstream relies on the list only offering it then); RTX Encore's Hooked
name is offered, but the component scan that finds a user-installed RTX Encore still looks under its documented names
only. Upstream also moves RHI's `.original` sentinel with the file; Linux records own the files, so there is no sentinel.

### #282 — Display Commander: main settings in its ⚙; a fresh install writes DisplayCommander.ini (2.8.9/2.9.3)

Upstream 2.8.9 `8c89336` (`DcCogButton_Click`) and 2.9.3 `eacc622`. Display Commander's ⚙ has its main settings, under
Display Commander's own names, written at once to the game's `DisplayCommander.ini` (`[DisplayCommander]`, beside the
add-on, ReShade's AddonPath honoured): **Frame Rate** — FPS Limit (No limit, upstream's VRR presets 59–431, or Custom…,
20–1000 with up to three decimals, `fps_limit`), FPS Limiter Mode (DC's fps limiter / NVIDIA Reflex,
`fps_limiter_mode`), Inject Reflex (`inject_reflex`), Window Mode (No changes, Borderless fullscreen, Borderless
windowed, No exclusive fullscreen, `WindowMode`); **Reflex** — Auto Configure Reflex, Enable Reflex Sleep Mode, Use
Reflex Markers, Generate Reflex Markers (`Reflex*`); **Other** — Win+Up grace time (Off, 1, 2, 5, 10 seconds, Always;
a value set by hand is shown as it is), and Open DisplayCommander.ini. Absent keys read as Display Commander's defaults.
Only these keys and values are written (anything else is refused and changes nothing); every other line of the file is
kept. "Deploy DisplayCommander.ini" stays in the ⚙ as before (#181). The DC menu names are kept in English in both
languages, as they appear in Display Commander's own menu.

Linux adaptation: each change is journaled on Display Commander's record (a crash before the record is saved puts the
file back), goes through the one user-INI write path (a read-only lock is kept, a link is followed only to a same-named
file in the game) and is refused while RHI's patch-target guard refuses INI writes. NVIDIA Reflex under Proton needs
NVAPI enabled (the tooltip says so); Win+Up may be taken by the desktop before the game sees it (the tooltip says so).
Upstream's running-game warning is the intro line's "change these with the game closed".

Fresh install: upstream 2.9.3 fixed a Windows packaging bug (the template was looked up beside RHI.exe and missing from
the single-file build). RHI Linux was not affected: a new Display Commander install already creates `DisplayCommander.ini`
from the user's template, or RHI's shipped one (`[DisplayCommander]`, the same as upstream's file at `RHI-2.9.4`), when
absent; `GitHubReShadeAddonDeploymentServiceTests` pins it.

### #277 — HSF frame generation (2.9.3; HSF 0.9.8)

Upstream 2.9.3 `e5075bd` / `7211cc9` (`HsfService`, `DetailPanelBuilder.Extras.Hsf`, `GpuInfoService`), unlocked for
everyone in 2.9.4. HSF (Hunter's Sloppy Frames, Capt-Hunter/HSF) is a ReShade add-on that adds DLSS frame generation,
up to 6x, to DirectX 9, 11, 12 and Vulkan games (Vulkan: 64-bit). One click installs the add-on for the game's bitness,
`HSF_streamline/` (Streamline, `nvngx_dlssg.dll`, the 64-bit helper, with `LICENSE.txt`, `README.txt` and `licenses/`
inside it), `HSF.ini` beside the add-on (ReShade's AddonPath honoured), `HSF.fx` in the game's `reshade-shaders/Shaders`
and iMMERSE Launchpad (unless its box is unticked). The release list is read (pre-releases included, drafts skipped);
the zip goes through the trusted-download policy (`DownloadSources.Hsf`, GitHub hosts, 128 MiB) and GitHub's published
digest; a release without the files RHI knows is refused before anything changes. DirectX 12 games get HSF's D3D12 route
in HSF.ini before the first launch (`InGameDlssg=2` with the game's own Streamline, else `SlBringIn=2`), following the
Rendering API override; a route HSF or the player set is never changed. Update brings the release's clean HSF.ini with
the player's settings carried over (upstream's merge: `Dx9ExRun`, `Presenter`, `Generated`, `Pacing` dropped, other
sections kept) and is part of Update All. The ⚙ shows the installed version, the DirectX 12 mode (HSF decides, the
game's own Streamline, HSF's own; "HSF decides" is remembered so RHI never pre-sets it) and turns Launchpad off for
LumeniteFX or the game's own motion; opening it moves Launchpad to the top of the game's ReShade preset where HSF listed
it lower down (only the order changes). On RTX 20/30/40 cards the row offers Universal MFG Unlocker after the install
(from RHI's existing NVIDIA probe, `/proc/driver/nvidia` model names; not on RTX 50 or an unknown card). For Vulkan games
the row warns when a DirectX ReShade (`dxgi.dll`) in the game folder keeps the Vulkan layer out. The row shows the
anti-cheat warning before an install. Real data pinned in the tests: the release list (2026-11-16), the HSF-0.9.8.8.zip
entry list and its HSF.ini.

Linux adaptation: every install, update, removal and ⚙ change is journaled on HSF's record. Files RHI did not place are
never overwritten: a hand-installed `hsf.addon64/32`, an `HSF_streamline` folder or an `HSF.fx` already there refuses the
install; an `HSF.ini` already there is kept as it is (and not pre-set); a Launchpad file a user's own iMMERSE pack placed is
left and never recorded. Removal takes RHI's files and the logs HSF writes (beside the add-on and in `HSF_streamline`);
HSF's camera profiles (`HSF_profiles/`) and anything else stay and are named (upstream deletes the folders whole). A file
RHI placed that changed since refuses update and removal.

Deviations and partial items:
- Placement: Linux lists Universal MFG and the other unlocks as component rows, so there is no "MFG Unlocks" group yet; HSF
  is a row in Extras (below ShortFuse) until the Phase 2 lanes restyle the page (#296/#297).
- ReShade: HSF needs RHI's ReShade installed first (the row says so); it does not install ReShade as a dependency.
- iMMERSE Launchpad: the nr lane's reusable Launchpad service (#274) was not on `forge/w14/nr` yet, so a minimal step
  (`ILaunchpadStep` / `ImmerseLaunchpadStep`) takes Launchpad's effect, includes and blue-noise texture from the iMMERSE
  branch archive (`DownloadSources.ShaderPacks`, no digest published) and HSF records them. To unify at the merge.
  Upstream moves Launchpad first whenever the game is not running; Linux does it when the ⚙ opens and after an update.
- Universal MFG with HSF: the offer calls Universal MFG's own install unchanged (#278 owns it); upstream's 32-bit
  placement in HSF's folder and the install without the RTXMFG-XeSS folder are not done here (64-bit games only), for
  #278 to add.
- D3D12 route: a game's Streamline is found by `sl.interposer.dll` under its folder (8 levels); its version is not read,
  so a Streamline 1.x game gets `InGameDlssg=2` (HSF's value 2 lets HSF fall back by itself).
- The ManagedComponentKind value is 30 (a gap, not the next free number) so another wave-14 lane's new kind cannot take it
  unnoticed; it may be renumbered at the merge before release.

## Parity notes (upstream 2.8.9–2.9.4, lane optiscaler)

### #264 — OptiPatcher reads its build commit again (2.9.3)

Upstream 2.9.3 `487b4fc`. Since November 2026 the OptiPatcher rolling release notes read `**Build commit:** ^G<sha>`
(a literal caret and G before the commit). RHI's pattern wanted the commit right after the label, found none and fell
back to the asset digest (`sha256-…`), so the card and the update log showed a digest instead of a build. Updates were
still detected (the digest changes with every build), but each build was cached and named by digest. RHI now takes
upstream's pattern: after `Build commit:` and its bold markers, a `^` and any one character are skipped, then anything
that is not hex or a line break, and the commit is 7–40 hex digits (`OptiPatcherProvider.ParseBuildCommit`). A real
control character (BEL) before the commit is read too. A release that names no commit still falls back to the asset
digest; upstream keeps the previous version string. The release as served on 2026-11-16 is a test fixture
(`optipatcher-rolling-2026-11.json`), with upstream's `OptiPatcherVersionTests` cases.

### #273 — OptiScaler fixes from 2.8.9–2.9.3

Each upstream fix was checked against the fork. One was a real bug here; the others never existed on Linux and are
pinned by tests.

- **OptiPatcher where OptiScaler 10 builds read it (2.8.9), fixed.** RHI put `OptiPatcher.asi` in `<game>/plugins`,
  which only the 0.9 stable build reads. Nightly, DLSS NR, F5 and the forks bring an `OptiScaler/` folder and read
  `OptiScaler/plugins`, so OptiPatcher never loaded with them. As upstream's `GetPluginsDir`, OptiPatcher now goes to
  `OptiScaler/plugins` when the package has that folder, else to `<game>/plugins`. Installs made before this are
  repaired through the update check: an OptiPatcher RHI recorded in `<game>/plugins` beside an `OptiScaler/` folder
  reads as an update ("OptiPatcher is in the game's plugins folder …"), and Update moves it, journaled, with the newest
  build or, when that cannot be downloaded now, with its own bytes. The old `plugins` folder is removed only when RHI
  created it and it is empty; a game's own plugins stay. Linux deviation: upstream moves the file for every game at
  start-up; RHI does it through Update and Update All, like every other repair of a game folder. When a file RHI does
  not own already sits at the new place, OptiPatcher stays where it is.
- **Updates keep `plugins/` and the custom provider folder (2.8.9, 2.9.3), never existed.** Upstream's update emptied
  the `OptiScaler/` folder except `plugins` and `custom`. RHI's update replaces only the files its record owns and never
  deletes a folder, so `OptiScaler/plugins`, `OptiScaler/custom` (custom upscalers and FG providers such as ANR FG) and
  `<game>/plugins` keep their files. Pinned by a test.
- **FG Nvngx Override greyed with "DLSSG via Nvngx" (2.9.3), never existed.** The Linux ⚙ greys no row; the override
  is offered, written and read back with that FG input. Pinned.
- **Upscaler API changing the upscaler (2.8.9), not applicable.** The Linux ⚙ has no Upscaler API selector: DirectX
  11, DirectX 12 and Vulkan each have their own upscaler row. A test pins that changing one leaves the others alone.
  The ⚙ restyle to upstream's layout (phase 2) brings the selector; this test then covers it.
- **F5 showing the Stable version (2.9.2), never existed.** The version shown is the record's, which is the F5 release
  installed. Pinned in the F5 install test.
- **Vulkan DLL-name reset to winmm.dll (2.8.9), ported with GitHub #7.** OptiScaler installs on Vulkan games as
  upstream 2.9.6.10 does: Automatic stands for winmm.dll there (dxgi.dll does not load), and a reset to Automatic goes
  back to winmm.dll; see the lane gh-prs note.
- **A preset saved on F5 switching the game to F5 (2.8.9), Linux deviation kept.** Presets on Linux do not carry the
  channel (#187): changing it reinstalls OptiScaler, which the ⚙ does not do while it is installed. Applying a preset
  never changes the channel. Revisited with the presets panel (#269).
- **Replace OptiScaler.ini using the NVIDIA template (2.8.9)** is part of "Replace with a fresh copy" (#269).

### #270 — OptiScaler versions: Default version, DXGI Spoofing, installed vs latest, Release pin, Remove old Nightly builds (2.9.0–2.9.3)

- **Default version (2.9.0).** Settings, beside OptiScaler's GPU Type and DLSS Inputs: Stable, Nightly, DLSS NR or F5
  DLSSNR. A game with no version chosen in its ⚙ takes it; a game with OptiScaler installed shows the version it has.
  The per-game choice now stores Stable too (it used to remove the entry), so Stable picked by hand is never replaced
  by the default. Linux deviation: a game whose Stable choice was saved before this build has no entry and takes the
  default. Forks and custom builds join the list with #271.
- **DXGI Spoofing (2.9.0).** In the ⚙ on every version, after the frame-rate limit: Auto (Default), True or False,
  written to `[Spoofing] Dxgi`. Presets capture it like every other ⚙ setting.
- **Installed vs latest, Check now, Update (2.9.2).** A line at the top of the ⚙: "Installed: x · Latest: y (state)".
  Installed games use the same check as Update All (a pinned build or release reads "pinned to …, so it isn't updated");
  a game without OptiScaler shows the newest release the install would take, or its pin. Check now asks GitHub again
  (RHI's GitHub answers are revalidated with their ETag on every request, so there is no cache to clear); Update shows
  only when an update applies and runs the component row's update, journaled as always. When GitHub cannot be asked the
  line says so and points to the GitHub token, as upstream.
- **Release (2.9.2).** A Release row in the ⚙ for Stable, DLSS NR and F5: "Latest (auto-update)" or one of the
  channel's releases (GitHub's newest 30, newest first; Stable without prereleases; only releases that publish a package
  RHI installs, so the display-filter tool in the DLSS NR repository and F5 v0.1.28's double package are not offered).
  As upstream, it can be changed only while RHI's OptiScaler is not installed; the next install takes that release by
  its tag (never "latest"), records it, and Update / Update All leave the game on it. Nightly keeps its own Nightly
  build row (#156/#232). Linux deviations: upstream stores one per-game value for the Nightly build and the release; RHI
  keeps the one per-game slot but saves a release with its channel (`F5+v0.1.29`), so a pin made for one channel never
  applies to another. Tags are limited to letters, digits and `. _ + -` before RHI asks GitHub for them. Pinned
  releases come from the same GitHub release hosts, digests and size checks as the latest ones.
- **Remove old Nightly builds (2.9.2).** Settings, beside the Default version; off by default. After a Nightly
  download RHI deletes the cached Nightly builds except the newest, the one just downloaded and every build a game uses
  (installed Nightly pins and saved Nightly build choices). Only RHI's own `~/.cache/rhi-linux/optiscaler/nightly/
  nightly-YYYYMMDD` folders are touched; a folder that cannot be deleted is logged and kept. Linux deviation: upstream
  skips folders still unpacking; RHI's cache entries are stamped, and a deleted build is downloaded again when needed.
- **Newer release before a cached copy (2.9.2), never existed.** RHI asks GitHub for the newest release on every
  install and update and keeps each release in its own stamped cache folder, so an older cached build is never taken for
  the latest. Pinned by a provider test.
- The release lists of Stable, DLSS NR and F5 as served on 2026-11-16 are test fixtures.

### #269 — OptiScaler ⚙ Presets panel: recommended presets, slots dropdown, Replace with a fresh copy (2.8.9)

- **Every version.** The Presets panel shows for every OptiScaler RHI manages, Stable included, and now sits near the top
  of the ⚙, above the OptiScaler.ini settings (upstream opens the ⚙ on it). A preset setting the ⚙ does not offer on
  that version (Stable has no Streamline row) is counted as not offered, as before.
- **Recommended presets.** One button per preset with its description as the tooltip; the one matching the game's
  current settings is ticked (every setting it sets that the ⚙ offers has that value, and Universal MFG Unlocker is
  installed when the preset installs it). The list is upstream's `optiscaler_presets.json` (RankFTW/RHI `main`), read
  in the background at start from raw.githubusercontent.com (64 KiB cap, `docs/download-trust.md`), cached at
  `~/.cache/rhi-linux/optiscaler_presets.json`; until it is read once, and whenever it cannot be read, upstream's
  built-in copies are used, so new presets arrive without an app update. Upstream field names map to the Linux ⚙
  setting ids (`deployStreamline`/`deployDlssEnabler` → the Streamline / DLSS Enabler row, `streamlineVersion: latest`
  → the newest Streamline the row offers, `fgEnabled`, `fgInput`, `fgOutput`, `fgNvngxReplacement`, `hudFix`,
  `forceReflex`, `useGamesReflexMarkers`, `dxgiSpoofing`); unknown fields are ignored. A preset applies through the ⚙'s
  own setting path, the stack first, and stops at the first setting that fails. UMFG XeFG then installs Universal MFG
  Unlocker when the game lacks it, through that component's own install (its service is unchanged here). Linux
  deviation: the ANR FG preset (2.9.3) is left out until RHI installs ANR FG (#272).
- **Your presets.** The four slots are one dropdown with Apply, Save current (Overwrite for a slot in use) and a "…"
  button to rename or clear the slot. Presets still carry no channel (#187, #273).
- **Replace with a fresh copy….** At the bottom of the ⚙; asks first. The game's OptiScaler.ini becomes the template a
  fresh install of its version takes (the user's template for its channel, GPU type and DLSS Inputs, #97), which is
  upstream's 2.8.9 fix, then LoadAsiPlugins is turned on and, while RHI's ReShade is chained as ReShade64.dll,
  LoadReshade, as the install does. Journaled; the record takes the new file's hash. Linux addition: the previous file
  is copied to `~/.local/share/rhi-linux/optiscaler-ini-backups/` first. Upstream's mass "Deploy OptiScaler.ini" to
  every game has no Linux counterpart and is not added.
- Upstream's `optiscaler_presets.json` as published with RHI 2.9.4 is a test fixture.

### #271 — OptiScaler forks (manifest `osForks`); custom builds deferred (2.9.2/2.9.3)

**Forks, ported.** Venom, NR PreSR MFG, Feeder NR and OpenNR sit after Stable, Nightly, DLSS NR and F5 DLSSNR in the
⚙ version list and in the Default version setting, each with its manifest description as its tooltip and line. Each is
installed, updated, pinned (#270 Release row) and removed like the built-ins:

- Releases come from the fork's own GitHub repository only: newest by publish date with prereleases (upstream lists
  them for forks, so Venom's dated nightlies count as its newest), drafts skipped; the asset is the best by upstream's
  `ScoreAsset` (.7z or .zip; not "Optional-…", forwarder, troubleshooting, source, symbol or checksum files;
  "optiscaler" in the name and .7z win), ties to the newest upload. The asset link must lie under
  `https://github.com/<repo>/releases/download/`, else the release is refused. Downloads use the OptiScaler host policy,
  GitHub's published digest and the per-tag stamped cache (`docs/download-trust.md`).
- Every fork is an OptiScaler 10 build: the ⚙ gets the Streamline / DLSS Enabler and Reflex rows, OptiPatcher goes
  to `OptiScaler/plugins` (#273) and a new install takes the Nightly INI template, as upstream.
- NR PreSR MFG and Feeder NR are marked `needsNrDll` in the manifest: NVIDIA's `nvngx_dlssnr.dll` from the DLSS
  manifest goes beside them under the one-owner rule (#157), like DLSS NR and F5. They do not need F5's forwarder.
  OpenNR ships its own NR runtime and gets none.
- Linux deviation: the fork list is upstream's manifest `osForks` as of RHI 2.9.4, built in, because the version list,
  the per-game choice and the install records name each version by a fixed value. A fork upstream adds to its manifest
  later needs an RHI Linux update; a fork removed upstream stays installable here. Upstream's `assetPattern`,
  `includePrereleases` and `disabled` fields are unused (no current fork sets them).
- The release lists of the four repositories as served on 2026-11-16 are test fixtures, with upstream's
  `OsForkTests` asset cases.

**Custom OptiScaler builds: deferred.** Settings › Components › Custom OptiScaler builds (add from a link, a zip, 7z
or rar, a folder or an OptiScaler.dll, also by drag and drop; Replace, Rename, Remove; the "DLSS NR DLL" tick; never
auto-updated; Replace offers to redeploy the games using it) is not in this wave. It needs version values that are not
fixed at build time (the version list, per-game choice, Default version and install records), an import path through
the archive checks for user-supplied files and links (a trust warning for links outside the download policy), and new
Settings rows. Tracked on #271.

### #272 — OptiScaler custom FG providers in FG Nvngx Override (2.9.3); All Settings, saved inis and ANR FG deferred

- **Custom FG providers, ported.** FG Nvngx Override (the ⚙'s FG Nvngx Replacement row) lists, after OptiScaler's own
  choices, every custom frame generation provider in OptiScaler's custom folder by name: a folder in
  `OptiScaler/custom` (OptiScaler 10 builds, else `custom` beside OptiScaler) holding a `dlssg` folder with a DLL, as
  upstream's `FindCustomFgProviders`. The name is written as `FGNvngxReplacement`. Linux addition: a folder name with a
  line break, `=`, `[` or `]` is not offered, so it cannot break the INI. Updates keep that folder (#273).
- **Deferred to a later wave (tracked on #272):** the All Settings section (every OptiScaler.ini setting with the
  options the installed build's own ini lists, search, Apply with a backup, changes re-applied after reinstall, update or
  version switch); Save ini / Load saved ini; and the ANR FG preset (Apex Compute's closed-source DLL, verified against
  its published hashes, `nr_fg.ini` kept, the closed-source notice first; #285's shared notice is in the extras lane).
  Until RHI installs ANR FG, the recommended presets leave the ANR FG preset out (#269).

## Parity notes (upstream 2.8.9–2.9.4, lane nr)

### #275 — DLSS5 Feeder 2.0: built-in motion vectors, added to the preset, matching add-on/host pair (2.9.3)

Upstream 2.9.3 `cdff33f` (`FeederPreset.cs`, following Feeder 2.0.0's own `Install-DLSS5Feeder.ps1`). Ported as
`FeederPreset` and `ReShadePresetText` (pure text edits; upstream's `FeederPresetTests` run here unchanged) and
`ReShadePresetFile` (which preset a game uses: `[GENERAL] PresetPath` in ReShade.ini relative to the game's binary
folder, else `ReShadePreset.ini` there, any case).

- **Motion vectors.** A new install reads the game's preset and the release's `DLSS5_Feed.fx`: a preset that already
  names a provider keeps it; otherwise `DLSS5_MV_PROVIDER=5` (the estimator built into the shader since 2.0.0, found by
  `float4 BaseLevel(` as Feeder's installer does), or 3 (LumeniteFX Kernel) with an older shader. LumeniteFX is
  downloaded, placed and recorded only for providers 3 and 4. The provider is written in the preset's
  `[DLSS5_Feed.fx] PreprocessorDefinitions`, never in ReShade.ini (Linux never wrote it there; upstream's clean-up of
  its old global entry, `RemoveGlobalProvider`, is ported for completeness but has nothing to remove on Linux).
  Existing installs keep their LumeniteFX stack; Feeder's own menu (Alt+C) can switch them.
- **Added to the preset, not replacing it.** Before this, Linux wrote its own `RHI-DLSS5-Feeder.ini` and pointed
  `PresetPath` at it, so the game's own preset stopped being used while Feeder was installed. Now Feeder's techniques
  are merged into the preset the game already uses (only Techniques, TechniqueSorting and the one definition change;
  with the built-in provider a LumeniteFX flow effect that was there only for the feed is switched off, as upstream);
  `PresetPath` is not touched. The write is journaled (the previous bytes come back on a rollback or a crash) and goes
  through ReShade.ini's link rule. A preset that did not exist is created and owned by the record (removed with Feeder
  while unchanged, kept when the user changed it).
- **Removal never deletes a preset that was there before Feeder.** Linux goes further than upstream, which leaves the
  merged techniques in the preset: the record keeps what the install changed, and removal takes exactly that out again
  (entries it added, a flow effect it switched off back on, the provider definition back to its previous value while it
  still holds the value the install wrote). A preset nobody changed since comes back byte for byte; the user's later
  edits stay. Installs from before this change still remove as before (their own preset file and `PresetPath` value).
- **Matching add-on/host pair (32-bit).** Feeder 2.0 add-ons and `host64\dlss5-feed-host64.exe` refuse another
  release's (IPC v12). Upstream fixed a shared staging copy that a pinned version could overwrite; Linux never shared
  one: install and the version swap take `dlss5-feed.addon32` and the host from the same release zip and swap them
  together. A test pins that one archive serves both.
- **Status and description.** The Feeder row's "Managed by RHI Linux" note names the motion vectors — "Built-in motion
  vectors" or "LumeniteFX motion vectors" — read from the preset, so a switch made in Feeder's menu shows (upstream's NR
  status tag). The row's description before install says Feeder 2.0 has its own motion vectors and an in-game menu
  (Alt+C). Linux has no Neural Rendering section text to change (the method rows are in Managed components).
- **Check Neural Rendering (#248).** Every Feeder log signature the page reads (`feature 18` with `0xBAD00012`, the
  depth probe's "depth is FLAT while the scene moves", "stopped: the DLSS evaluate crashed", `frame N delivered`,
  `building:`, `holding the feature (re)build`, `swapchain colour space:`, `effect runtime … initialised`) is still in
  the format strings of the 2.0.0 add-on (checked against `DLSS5-Feeder-2.0.0.zip`, commit `9bd0af3`).
- Linux deviations: a `PresetPath` given as a Windows drive path (`C:\…`) refuses the install with a line saying so
  (upstream writes wherever it points); upstream also sets `PresetPath=.\ReShadePreset.ini` when it is missing, Linux
  relies on ReShade's own default for the same file.

### #274 — GITC Uplift as a Neural Rendering method, to its 2.0 behaviour (2.9.2/2.9.3)

Upstream 2.9.2 `93d0fcb`, `d5b2df4`, `18088a3`; 2.9.3 `5f409de`, `7748d10`, `71af41e` (`UpliftService`,
`MainViewModel.Uplift`, `SettingsHandler.UpliftKey`); ported to the 2.9.4 end state. `GitcUpliftDeploymentService`
(new component kind `GitcUplift`), `ImmerseLaunchpadService` (shared with HSF, #277), `LinuxManagedComponentService.GitcUplift`.

- **Install** (the GITC Uplift row in Managed components; ReShade is installed first when missing, as for every ReShade
  add-on): `gitc-uplift.addon64` (`.addon32` on 32-bit games) and `gitc-uplift-helper64.exe` in ReShade's add-on folder
  (the binary folder, or reshade.ini's `AddonPath`), the NR DLL in its `GITC-Uplift` subfolder, `Uplift.fx` and
  `UpliftMask.fx` in RHI's shader tree `reshade-shaders/RHI/GITC-Uplift` (added to ReShade.ini's search paths; upstream
  copies them into `reshade-shaders\Shaders` through its shader sync). An `nvngx_dlssnr.dll` the user already put in
  `GITC-Uplift` is kept and not owned (upstream). A manual Uplift already in the game is refused, never overwritten.
  Everything is one journaled operation; the record is the commit point. Supports DX9–12, Vulkan and OpenGL, 32 and
  64-bit, as upstream (Vulkan through RHI's Vulkan ReShade layer).
- **Downloads**: the releases of `ghostinthecamera/GITC-Uplift` (full releases only, as upstream), the zip checked against
  GitHub's digest and the release's `SHA256SUMS.txt`, and each file taken out of the zip against its own line there;
  fail-closed (a release with neither is not offered; upstream continues without a check). Cached per version with a
  download stamp. Pinned in the tests: the release listing (2026-11-16), the 2.0.0 zip's entry names and `SHA256SUMS.txt`.
- **Uplift Version** (upstream's Neural Rendering "Uplift Version"): a list beside Feeder / DX11 Bridge / ShortFuse under
  NR versions. Latest follows new releases through Update All and the background pass; a picked version stays. Changing it
  while installed swaps the add-on, helper and effects together. A pin no longer published installs Latest and says so.
- **Add-on and helper always together** (2.9.3 fix): every update or version change replaces the add-on, the helper and
  the effects from one release in one journaled swap, all or nothing; a file changed outside RHI refuses the whole swap.
  Linux equivalent of upstream's "file in use" probe: never while the game runs (Update All already skips running games;
  a direct change says to close the game).
- **NR on/off key**: Settings › DLSS/Streamline, a "GITC Uplift" card right after the OptiScaler key (upstream:
  Settings › Components, after the ReLimiter and OptiScaler card): "NR on/off key" and "Write key to all Uplift games"
  (hidden games skipped). Install writes `[Uplift] EnableKey` (decimal virtual-key code) into the game's ReShade.ini when a
  key is set; None leaves each game's own key. Removal puts back the value it replaced while the key still holds RHI's.
  Linux deviation: the key is picked from a list (F1–F12, Insert, Delete, Home, End, Page Up/Down, Pause, Scroll Lock,
  Numpad 0–9) as the OptiScaler key here, instead of being pressed into a box. Upstream's removed "Start with NR on" is not
  ported (2.9.4 end state).
- **iMMERSE Launchpad** (motion vectors): placed from the `martymcmodding/iMMERSE` archive (only `MartysMods_LAUNCHPAD.fx`,
  its `MartysMods/*.fxh` includes and `iMMERSE_bluenoise_opt.png`) into `reshade-shaders/RHI/iMMERSE-Launchpad`, switched
  on in the preset right above the Uplift technique and moved to the top. On by default in games without DLSS; an
  "iMMERSE Launchpad" check box under NR versions changes it per game (applied at once when Uplift is installed, saved for
  the install otherwise). Off takes out only a technique RHI switched on. The Launchpad files are shared: a component that
  finds them listed by another record lists them too, and removal deletes them only when no other record still does
  (`ImmerseLaunchpadService`, for HSF).
- **Kept first**: at start and with each background pass, Launchpad goes back to the top of each Uplift game's preset when
  ReShade or HSF put it lower, only while the game is not running (Linux running-game probe), journaled on Uplift's record,
  nothing else changed (upstream: launch, the 4-hour refresh and the toggle).
- **OpenGL MSAA set-up**: on OpenGL games the `Uplift@Uplift.fx` technique is switched on first in the preset at install,
  so NR runs on ReShade's resolved single-sampled copy (upstream `EnsureTechniqueFor`). A technique the user already had on
  stays on after removal. Upstream also re-detects OpenGL games once that its older builds saw as DX12 because of the
  helper; Linux never counted the helper.
- **Default method**: the Neural Rendering recommendation names GITC Uplift only where DLSS5 Feeder was the default and
  all of Uplift works — 64-bit DX11 / DX12 / Vulkan games without DLSS; 32-bit, OpenGL and DX9 keep Feeder; games with DLSS
  keep the DX11 Bridge / ShortFuse. Linux has no automatic method choice: games keep whatever is installed. Installing
  Uplift removes the other RHI Neural Rendering method first (and the others remove Uplift), as upstream's method switch.
  OptiScaler DLSS NR / F5 keep refusing a second NR owner.
- **Link**: a "GITC Uplift" button under NR versions opens the project page with its guide (upstream: the links at the
  bottom of the Neural Rendering section).
- **Elsewhere**: the NR DLL list swaps Uplift's own DLL in place; Check Neural Rendering lists Uplift among the methods in
  use; Update All and the update history name it "GITC Uplift". The NR Cost Scaler stays off for Uplift (upstream hides it:
  the DLL is not beside the executable).
- Linux deviations, in short: RHI shader trees instead of the shared shader folder; fail-closed download checks; key list
  instead of key capture; the card under DLSS/Streamline until the Settings restyle (C1, #296) brings the Components
  section; no automatic method choice.

### #276 — Foveated DLSS5 Tool switch (2.9.3): not ported yet (owner decision)

Upstream 2.9.3 `77cd3f7` offers the switch only for its "DLSS5 Tool" and "DLSS5 Tool + DX11 Bridge" methods.
FoveatedDLSS5 (maximedgoulet) is a build of the DLSS5 Tool's `renodx-dlss5.addon64`, published as pre-releases with a
`.sha256` beside the add-on. RHI Linux has no DLSS5 Tool method: its DX11 Bridge row deploys only
`dlss5-dx11-bridge.addon64`, and `renodx-dlss5.addon64` is deployed only as the DLSS5 Feeder's consumer, where upstream
offers no Foveated switch. The switch waits for the owner's choice on the tracker: port the DLSS5 Tool methods first, or
use another mapping.

## Parity notes (upstream 2.8.9–2.9.4, lane extras-fg)

### #285 — Closed-source notice for RTX Encore, 20/30 FG Unlock and ANR FG (2.9.3)

- Before the first install of RTX Encore or 20/30 FG Unlock (the row's Install; never on update), RHI shows upstream's
  notice: "<mod> is closed source: <author> publishes only the finished DLL, not its code …", Install / Cancel and
  **Don't show this again**. As upstream, a tick is saved whatever the answer and is kept per mod (upstream's
  `RtxEncoreClosedSourceDismissed`, `Dlssg2030ClosedSourceDismissed`, `AnrFgClosedSourceDismissed`).
- The notice is a reusable confirm (`InstallNoticePresenter.ConfirmAsync`): the Universal MFG ReShade warning (#278)
  uses it, and the OptiScaler lane calls `ConfirmClosedSourceAsync(ClosedSourceMod.AnrFg)` before an ANR FG preset
  install; ANR FG has no row, so its notice carries its GitHub page as a link, as upstream.
- The ⓘ button of the RTX Encore, 20/30 FG Unlock, Universal MFG Unlocker and MFG Unlock rows opens the mod's GitHub
  page (upstream's Info buttons) instead of a notes dialog.
- Linux deviations: the dismissals live in `~/.config/rhi-linux/dismissed-notices.json`, not in the main settings file,
  so Settings → Reset does not bring the notices back. A dismissal that cannot be saved (an unreadable file) is reported
  on the status line and the notice shows again next time. Without a window (tests, headless runs) every notice is
  accepted.

### Shared: Intel XeSS files for the frame-generation mods (2.8.9–2.9.3)

- One service (`IntelXessFiles`) downloads and places Intel's XeSS SDK files for Universal MFG Unlocker (#278), MFG
  Unlock (#279) and RTX Encore (#280), from upstream's source (`intel/xess` at tag `v3.0.2` on
  raw.githubusercontent.com, policy `IntelXess` in [`docs/download-trust.md`](docs/download-trust.md)).
- Linux deviation: every file is checked against a pinned SHA-256 (upstream pins them for RTX Encore only and accepts any
  `MZ` file of at least 1 KiB for the other two mods), and a DLL must be a 64-bit PE. A file that does not match is
  refused.
- The moves run inside the component's own journaled operation, so a failure or a crash undoes them with the rest.
  A step either adds a file the folder lacks (a file RHI did not place is left alone) or replaces the game's own copy in
  place after copying it to a backup name. Unlike upstream, an existing backup is never overwritten: that file is
  skipped and named. Removal deletes an added file, or puts the game's copy back from its backup, only while the file
  still holds RHI's bytes; a file changed since is left, with its backup, and named.
- Linux deviation: installs from before get the files through Update / Update All, not at start-up (the check plans it
  even without a new release), as for the 20/30 FG Unlock package repair (#261, D1 = No).

### #278 — Universal MFG Unlocker: rename, RTX 30 and XeMFG, Intel files, OptiScaler-plugin mode, ReShade warning (2.8.9)

- The row is **Universal MFG Unlocker** (internal key and records unchanged) and its ⓘ opens
  `github.com/dashdogy/MFG-Unlocker`.
- The GPU-generation dropdown is gone, as upstream. Linux kept a stricter API rule for a saved "RTX 30" choice (DX12
  only); it now applies one rule to every card: DirectX 12, Vulkan experimental. A saved generation is kept in the
  record but no longer read. The proxy-name dropdown stays in the ⚙ (upstream asks for the name in a picker at install).
- Intel files: `libxess_fg.dll` and `libxell.dll` go in `RTXMFG-XeSS` beside the proxy (the binary folder; upstream uses
  its install folder, which is the same place for the games it supports). A download that fails does not stop the
  install (upstream); the message says so and Update adds them.
- OptiScaler-plugin mode: with RHI's OptiScaler Nightly, F5 DLSSNR or DLSS NR (an `OptiScaler` folder beside the game)
  the mod is placed as `OptiScaler/plugins/MFGUnlocker.asi`, with no Wine override and no Intel files. Installing such an
  OptiScaler moves an existing proxy install in (proxy, Wine override and Intel files removed); removing RHI's OptiScaler
  first moves it back beside the game under the name it came from, else version.dll, winmm.dll, dinput8.dll or the next
  free proxy name, never over an existing file, and puts the Intel files back. OptiScaler keeps `LoadAsiPlugins=true`,
  which it already sets on every install. Stable OptiScaler is not a host. Linux deviations: upstream also reconciles
  every game at start-up; RHI Linux moves only through these OptiScaler installs and removals, so an install made before
  this build stays a proxy until OptiScaler is installed again or the mod is reinstalled. A move that cannot be made (a
  file changed outside RHI, Wine running) is named in OptiScaler's message and never fails OptiScaler's own result.
- ReShade warning: before a user-started install beside a ReShade (RHI's or the user's; not for a Vulkan game, whose
  ReShade is the layer, and not for a plugin install), upstream's "XeMFG and ReShade" notice with Continue / Cancel and
  **Don't show this again** (key `UmfgReShadeWarningDismissed`, through the #285 confirm).
- ⚙: upstream's text (Backspace menu and its modes, preset B above 2x), the "Loaded by OptiScaler" section for a plugin
  install, the XeMFG section with "XeSS files: installed / missing", and the ReShade-as-dxgi.dll warning at 5x/6x
  (Linux wording points at installing ReShade under another DLL name instead of upstream's DLL naming overrides).
  Upstream's "Open GitHub page" button is the row's ⓘ.

### #279 — MFG Unlock (formerly MFG Ada Unlock): rename, frame-generation method, XeSS files with backup, DX11 warning (2.8.9/2.9.2)

- The row, its ⚙ and RHI's own messages say **MFG Unlock**; the component key, records and the add-on file
  (`renodx-mfgunlock.addon64`) are unchanged, and the upstream manifest's `packageName` ("MFG Ada Unlock") is no longer
  shown (`KeepDisplayName`). The ⓘ opens the mod's GitHub page (#285).
- New ⚙ (upstream's `BuildMfgAdaCogContent`): **Frame generation method** writes `[Backend] Selected` (`DLSSG`/`XeMFG`)
  and `[DLSSG] XmxGenerator` (`0`/`1`) to `MFGAdaUnlock.ini` in the game's executable folder (the mod reads it from
  there, not from the add-on folder); **DLSS-SR input (experimental)** writes `[Adapters] DlssSr` and is greyed out
  unless the method is Intel XeMFG (CUDA). A missing file reads as the mod's defaults and a change creates it; other
  lines and comments are kept. The help texts sit under each row, as upstream. **Open MFGAdaUnlock.ini** is greyed out
  while the file does not exist.
- Intel XeSS files (shared service above): `libxess_fg.dll` and `libxell.dll` go in the game's executable folder; a game
  copy of another build is kept as `<file>.mfgada-original` and put back on removal; an identical copy is left alone.
  The step runs as its own journaled operation after the add-on's install or update, with MFG Unlock's record as its
  commit point (the add-on's update keeps the list when it rebuilds the record). Removal puts the game's copies back
  first and refuses, removing nothing, when that cannot be done. Linux deviation: a download that fails never fails the
  add-on's install; the message says so and Update adds the files.
- ⚙ status: "ready", "missing (…)" or "a version MFG Unlock doesn't accept (…)", judged by RHI's pinned file or upstream's
  accepted versions (libxess_fg 1.3.1.78, libxell 1.3.2.10 / 1.3.0.5) read from the PE version resource.
- API warning, as upstream (only in the ⚙): any DirectX 12 among the game's APIs is fine; Vulkan gets the "experimental"
  text; DirectX 8–11 or OpenGL get "won't work here". Linux reads the effective API list (manifest or detection).

### #281 — DLSSG 20/30 FG Unlock ⚙ settings (2.8.9)

- The ⚙ shows upstream's six settings as dropdowns of valid values only, in upstream's order and with its help text
  under each: Frame Generation (`[General] Enabled` 1/0), Engine (`[FrameGeneration] Engine` DLSS/XeSS), Max Frames
  (`MaxGeneratedFrames` 1–5, "Game decides" 0), Preset (`[DLSSG] Preset` A/B/C), Speed Tier (`[DLSSG] Optimized` 0–3)
  and Super Resolution (`[SuperResolution] Mode` Off/M-INT8/L-INT8/M-FP16/L-FP16). Upstream's Engine/Max Frames rule is
  kept: XeSS at 5X/6X moves Max Frames to 4X, and 5X/6X are refused under XeSS. Until the mod is installed the rows are
  greyed out with upstream's warning. **Open dlssg_sm86.ini** and **Open log** (`dlssg_sm86/logs/dlssg_sm86.log`) are
  greyed out while the file does not exist. The values are pinned against the 0.4.2 package's INI fixture.
- Kept on update, as upstream: a change made in the ⚙ keeps RHI's ownership of the INI (the record takes the new hash),
  so Update puts the new release's INI in place and writes the six values back into it, and Remove deletes it. Linux
  deviation (unchanged from #261): an INI changed outside RHI is the user's and is kept whole on update and removal.
- Linux deviation: a missing Speed Tier reads as 1, the mod's documented default (upstream's fallback reads 0 while its
  label marks 1 as the default).
- The GPU-generation dropdown is gone, as upstream; the intro now describes the mod (RTX 20 and 30, DirectX 12,
  driver R580+) instead of "Legacy SM75 path" (EN and PT-BR), and the dialog title is "20/30 FG Unlock". A saved
  generation is not asked for any more; the preference store already reads an old "RTX 30" choice as RTX 20.

### #280 — RTX Encore: ⚙ settings, XeSS files in place, NR DLL 310.9.16, Bink names, .asi build, DLL-name recommendation (2.8.9–2.9.3)

- The row is **RTX Encore** (no "Beta").
- ⚙ settings: upstream's sections and settings, with its keys and values (`renderingEngines.frameGenerationEngine`,
  `frameGeneration.mode`/`multiplier`/`dynamicTargetFrameRate`/…, `xefg.*`, `imageQuality.*`, `hudUi.*`, upscaling,
  `neuralRendering/core.nrEnabled` and the NR presets, `general.gpuSeries`, `compatibility.*`,
  `nativeMenuFeatures.hairEnabled`), written at once into `rtx-encore.jsonc` beside RTX Encore by a port of upstream's
  line editor (`RtxEncoreConfig`): only the value token changes, comments and newline style are kept, a missing key or
  section is inserted, and a missing file is created with just that setting. Upstream's dependencies grey rows out
  (Multiplier in Fixed mode, the dynamic rows in Dynamic mode, the XeFG engine rows with XeFG, XeSS on Tensor Cores with
  the XeSS upscaler, custom scale with Custom). Number boxes check their range and go back to the saved value when it is
  out of range. Greyed out until RHI's RTX Encore is installed. Pinned against upstream's own editor tests.
  Linux deviations: Smooth Motion is left out (it needs NVIDIA's Windows driver and does not run under Wine/Proton);
  the rows have labels but not upstream's long per-row tooltips yet; the "game is running" warning came with lane extras-fg-2.
- Intel XeSS files (shared service above): the game's own `libxess.dll`, `libxess_fg.dll` and `libxell.dll` (any
  folder under the game, Intel's version resource, links, `OptiScaler.ini` folders, `rtx-encore-runtimes`,
  `RTXMFG-XeSS` and files another RHI component placed skipped; at most 16 levels and 20 000 folders) are replaced in
  place, each kept as `<file>.encore-original`; the others and Intel's licence (`license.txt`) go in
  `rtx-encore-runtimes/intel` beside RTX Encore. All in RTX Encore's own journaled install, removal or update. The ⚙
  says whether they are installed and how many replace the game's copies.
- Neural Rendering file 310.9.16 (`nvngx_dlssnr.dll`, pinned SHA-256 `CDFA6C1E…FEABF3ED`, from the DLSS list's
  "310.9.16 (20/30/40/50)" entry). An RHI copy of 310.8.0 is replaced by Update, while it still holds RHI's bytes.
- Bink names: `binkw64.dll` / `bink2w64.dll` are offered; the game's own Bink DLL is kept as `<stem>Hooked.dll` (where
  RTX Encore loads it) and put back on removal. Linux deviation: a `…Hooked.dll` RHI did not record is never adopted,
  so the install is refused with the file named instead of being treated as already set up.
- `.asi`: the separate ASI build (`alternative-proxies/rtx-encore.asi`; the DLL when a release has none, as upstream)
  replaces the renamed DLL; an .asi install from an older build is corrected by Update. Linux deviation: the `.asi`
  stays beside the game's executable next to its Neural Rendering file, where RHI Linux has always put it (Ultimate ASI
  Loader reads that folder), so upstream's move to `plugins/` is not needed.
- Recommended DLL name: the manifest's `rtxEncoreDllNames` (Euro Truck Simulator 2: `winmm.dll`) is read into the game
  and, when it is one of RTX Encore's DLL names, listed first and used as the default; the user's own choice wins; the
  ⚙ names it.
- Extras summary (upstream 2.9.4 fix): on Linux the RTX Encore row is in Managed components, whose collapsed summary
  already lists it.
- Linux deviation: installs from before get the XeSS files, 310.9.16 and the ASI build through Update / Update All (the
  check plans it), not at start-up. A failed XeSS download does not stop an install (upstream); the message says so.

## Parity notes (upstream 2.8.9–2.9.4, lane library-folders)

These notes finish #293. They supersede the "deferred" bullet and the "components stay installed" deviation of the
library-updates lane's #293 section above.

### #293 — Custom game folders (2.9.0)

- **Settings → Custom game folders** (ported; upstream Settings › Tools & Maintenance › Custom game folders): a Settings
  tab beside Removed games until phase 2 restyles Settings. It lists the folders with Remove, then Add folder, Scan now,
  Review N new games (while games wait) and Forget ignored games (N), with upstream's texts. The folders and the ignored
  list live in the library file (`game-library.json` `CustomGameFolders`, `IgnoredCustomGameFolders`, absent while empty;
  upstream: settings.json).
- **Scan** (ported): at start, after Refresh and with Scan now, off the UI thread. Each direct subfolder of a custom folder
  is a game, or the folder itself when it is one game (store or engine markers, or its own exe and at most one game-like
  subfolder). A folder already in the library (any source, by path in either direction), ignored, or named like a listed
  or removed game, or without an exe, is not offered. The exe ranking, the folder-name cleaner and the "Check the exe"
  margin (top two within 15 points) are upstream's code, pinned by upstream's test fixtures: installers, redistributables,
  anti-cheat and crash reporters are skipped, launchers and helper-like names rank lower, Unreal shipping exes, Binaries
  folders, Unity players, graphics imports and a name like the folder's rank higher. Found games are never added on their
  own: the status line shows "N new games found in your custom folders · Review"; Not now hides it until the next scan
  finds something. Scan now opens the review straight away, as upstream.
- **Review** (ported): one row per game with the name to fix, the exe to choose and "Check the exe: more than one looks
  like the game.". Add selected, Ignore selected and Not now as upstream. Added games are manual games (Add game's checks,
  one save and one refresh for all of them) with the chosen exe as their executable. Ignore selected, and removing a game
  added from a custom folder, keep its folder from being offered again; Forget ignored games undoes both.
- **Linux additions**: each row also has Add game's Wine/Proton prefix (with Browse; a prefix makes the runner "Manual
  Wine", none "Manual Windows") and optional launch command, so a custom-folder game launches like any manual game. An
  exe named `.EXE` counts (Linux filesystems are case sensitive). Paths compare as the library does (symlinks resolved,
  case sensitive), and a symlinked game folder inside a custom folder is a candidate (upstream skips junctions).
- **Linux deviations**: the canonical name comes from PCGamingWiki's page titles only (upstream also matches the RenoDX
  wiki's mod names first). Folders refused as custom folders are the Linux ones: the filesystem root, system folders and
  whole drives, the home folder itself, a whole Wine prefix or its `drive_c` (`drive_c/Games` is fine), and any path
  through `steamapps` (upstream: Windows, WindowsApps, Program Files, the user profile, steamapps). The engine shown in the
  review is read from the folder's layout (Unreal, Unity, RE Engine) rather than upstream's engine detector.

### #293 — Remove from RHI offers to uninstall (2.9.0)

- Ported: Remove from RHI asks first ("Remove <game> from RHI?", how to undo it) and, when RHI installed components in the
  game, lists them with "Also uninstall all RHI-managed components from game folder" (off by default). Ticked, every
  component goes through its own journaled removal, layers and add-ons before what they sit on, and a component refused
  because another depends on it is tried again once the rest is gone. As upstream, the game is removed either way.
- Linux deviation: upstream only logs a component that could not be uninstalled; here the status line names it with the
  reason ("Still installed (they come back with the game on Restore): …"). DLSS/Streamline swaps are not components and
  stay, as upstream.

### #293 — Install folder migration (2.9.2) and Reset install folder (2.9.2/2.9.3)

- **Change install folder** is Edit game's patch target on Linux. Saving a new binaries folder while RHI has installs in
  the old one asks "Move the game's mods?" (what is installed, the old and the new folder). Yes moves them and saves the
  new target in the same commit; No changes nothing. Linux deviation: upstream changes the folder and leaves the mods
  behind on No; here records left in a folder the game no longer uses would block its components, so the folder stays.
  A change that keeps the folder (another exe or root only) still asks to remove the components first.
- **Reset install folder** is Restore automatic detection. The detected folder is only known once the game is analysed
  without its edit, so the reset is saved, the game analysed, and the move offered; declined (or a move that cannot run)
  the edit is put back and the game keeps the chosen folder and its installs. Upstream's "Reset goes back to an earlier
  pick" bug has no counterpart (one override per game).
- **Automatic move** (ported): when the manifest moved the game's folder (`installPathOverrides`, or the new
  `installPathMigrations`, which wins over it, pinned with upstream's Phantom Blade Zero entry) and the user picked none,
  installs RHI made in another folder of the game move there on their own after the game's analysis (at start, on
  Refresh or on selection), with "Moved <game>'s mods to <folder>". A `splitGames` child is left alone (it shares
  its store's record key and root with its siblings, whose installs are not its own). Never while the game runs: the status line says the
  mods stay until the game is closed, and the next analysis tries again.
- **What moves** (Linux): what the deployment records list, not an inventory rebuilt per component. Every record whose
  binary directory is the old folder moves with its files under it, its folders RHI created and the ReShade presets its
  record lists. Settings files the component owns move as they are, the user's changes included. A file RHI did not place
  (it was there before the install and has no `.original` copy beside it: a game or user file RHI edited in place, such
  as Control's `renderer.ini`) stays where it is; so do files outside the old folder (AddonPath folders, the prefix).
- **How it moves**: each file is copied to the new folder, verified against its hash, and only then removed. A game file
  of the same name in the new folder is kept as `.original` (as an install would), and the game's own file RHI kept as
  `.original` in the old folder is put back. Every step is journaled (start-up recovery undoes a crash) and any failure
  rolls back the whole move. The re-pointed records (re-keyed when the game's key changed: a folder-keyed game whose root
  changed) and the game's per-game settings are written in one staged commit, which is the move's commit point. Folders
  RHI had created in the old folder go once empty.
- **Never** (refused, nothing changed): while the game runs; when a file RHI owns changed since the install or is
  missing; when the new folder already has a file and its `.original` copy, or another installed component already uses a
  target name there (upstream's "new folder wins" is not ported: a user file is never overwritten); when a component's
  Wine override names another executable (Linux: remove and reinstall it); when NR Cost Scaler sits over a component
  (Linux: remove it first).
- Not ported: the RTX Encore `native:` rewrite, the DLSS search-root widening for migrated games and the DLSS skip-list
  reset (Linux's DLSS search has no skip list and already covers the game root), and upstream's per-component inventory
  (the records already list every file RHI placed).

## Parity notes (upstream 2.8.9–2.9.4, lane extras-fg-2)

**20/30 FG Unlock on RTX 30 (#281).** Upstream 2.8.9 dropped the GPU-generation setting (the mod 0.4.x finds an RTX 20
or 30 card itself) and offers the 20/30 FG Unlock, Universal MFG Unlocker and MFG Unlock rows on every card: in 2.9.4
the card (`GpuInfoService`) is read only for HSF and the BFI presenter. RHI Linux now matches. The install and the
saved preferences no longer refuse "RTX 30 Series" (they sent RTX 30 owners to Universal MFG), both generations are
accepted and narrow nothing, and the Extras rows of both unlocks are offered for RTX 20, 30, 40, 50 and non-NVIDIA
cards alike (`FgUnlockGpuGenerationTests`, one case per card through the NVIDIA facts seam). The rows' notes are
upstream 2.9.4's descriptions ("RTX 20 and 30 series GPUs"; Universal MFG "RTX 40 and RTX 30 Series GPUs (RTX 20
experimental), plus XeMFG on any GPU") with the Linux facts (Proton/VKD3D experimental, the proxy name), in EN and
PT-BR; they no longer name a card generation from a setting the ⚙ no longer has. The messages say "20/30 FG Unlock"
instead of "legacy RTX 20 FG Unlock", and so does the row (upstream's name). Linux deviation: none in behaviour; the
row notes are the Linux stand-in for upstream's tooltips. The post-2.9.4 grouping of Extras by what the game needs
(upstream `22865df`, 2.9.5) is not ported.

**RTX Encore ⚙ "game is running" warning (#280, the part extras-fg left out).** Upstream 2.9.0 warns at the top of RTX
Encore's ⚙ while the game runs ("Changes apply the next time it starts, and RTX Encore's in-game menu may overwrite
them while it's open"), after the "not installed" / "no rtx-encore.jsonc yet" notes. RHI Linux shows the same warning
in the same place, in EN and PT-BR. Linux deviation: "running" is RHI Linux's existing probe (the one Update All defers
running games with: the game's executable in a `/proc/<pid>/cmdline`), read when the ⚙ opens, not upstream's tracked
launch state; a game started outside RHI counts too. The per-row long tooltips are still not ported.

## Parity notes (upstream 2.8.9–2.9.4, lane nr-2)

### #317 — DLSS5 Tool and DLSS5 Tool + DX11 Bridge as Neural Rendering methods

Upstream RHI 2.9.4 (`Renodx5AddonService`, `DetailPanelBuilder.NeuralRendering.Install` / `.SectionUi`). This supersedes
the "no standalone DLSS5 Tool" line of #10/#19 above. New component kind `Dlss5Tool` (25), `Dlss5ToolDeploymentService`,
`LinuxManagedComponentService.Dlss5Tool`.

- **Install** (the DLSS5 Tool row in Managed components; ReShade is installed first when missing): RenoDX's
  `renodx-dlss5.addon64` in ReShade's add-on folder (the binary folder, or reshade.ini's `AddonPath`), and
  `nvngx_dlssnr.dll` (the NR DLL list's version) beside the game when the game has none (upstream
  `DeployNrDllIfAbsentAsync`); a DLL already there is the game's own and stays untouched and unowned. One journaled
  operation; the record is the commit point. Removal takes out what the install placed while it still holds RHI's bytes.
  Offered where upstream offers it: 64-bit games with native DLSS (the row says why not elsewhere). A `renodx-dlss5` or
  ShortFuse `renodx-dlss` add-on RHI did not place refuses the install (upstream deletes the other one; Linux never
  deletes a file it did not place).
- **Downloads**: RankFTW/rhi-repo's `renodx-dlss5-*` releases (ShortFuse's `renodx-dlss-SF-*` share the repository and
  are left out), the zip checked against GitHub's digest (the RHI-repository rule, fail-open without one), exactly one
  `renodx-dlss5.addon64` taken out of it, a 64-bit PE, cached per version with a download stamp. Pinned in the tests:
  the release listing (2026-11-16).
- **Version list and in-place swap (#10/#19)**: "DLSS5 Tool Version" beside Feeder / DX11 Bridge / ShortFuse / Uplift
  under NR versions, newest first (rc10 above rc5, a release above its rcs). Latest follows new releases through Update
  All and the background pass; a picked version stays. Changing it while installed swaps only the add-on, in place
  (journaled; a file changed outside RHI refuses and nothing changes).
- **NR DLL ownership (#229–#231)**: the `nvngx_dlssnr.dll` DLSS5 Tool placed makes it the game's one NR runtime owner
  (`NeuralRenderingRuntimeOwnership`): the NR DLL list swaps it in place, Update All moves a "Latest" one onto the DLL
  made for the card, the NR Cost Scaler can wrap it (and holds its changes while it does), the DLSS section's batch
  never touches it, and OptiScaler DLSS NR / F5 or RTX Encore's NR file refuse it (and it them) as for every owner.
- **DLSS5 Tool + DX11 Bridge**: the DX11 Bridge row now installs upstream's "DLSS5 Tool + DX11 Bridge": the DLSS5 Tool
  first (the bridge only mirrors the game's DLSS onto a DX12 session for it), then the bridge add-on; if the bridge
  fails, the DLSS5 Tool this install added is taken out again. Removing the bridge removes a DLSS5 Tool it installed
  with it. A bridge installed before this change (no DLSS5 Tool) says on its row that it needs DLSS5 Tool from its own
  row.
- **Method switch and defaults**: one method at a time, as upstream: installing DLSS5 Tool removes ShortFuse, DLSS5
  Feeder or GITC Uplift first, and they remove DLSS5 Tool; DLSS5 Tool and the DX11 Bridge never remove each other. The
  recommendation keeps upstream's rules next to GITC Uplift and the Feeder: games with DLSS on DX11 or Vulkan → DLSS5
  Tool + DX11 Bridge (the DX11 Bridge row), DX12 with DLSS → ShortFuse, DLSS5 Tool alone is never the default.
- **DLSS5 Feeder's consumer**: the Feeder keeps deploying its own `renodx-dlss5.addon64` as before. Its row tells them
  apart: under the Feeder's record the file is the Feeder's ("DLSS5 Feeder's neural consumer"), never an external DLSS5
  Tool, and installing DLSS5 Tool there switches the method.
- **Check Neural Rendering (#234)**: DLSS5 Tool is listed among the methods in use (and opens the page), named as the NR
  DLL's owner when it placed it, with the version picked in the NR DLL list; the fix hint points at the NR DLL list,
  which swaps its DLL in place.
- Linux deviations: upstream's DLSS5 Tool install also upgrades the game's DLSS SR / RR / FG DLLs to the newest (with
  `.original` backups); on Linux those stay with the DLSS section (Follow newest DLSS, the swap rows), which already
  owns them, so DLSS5 Tool does not take them over (the row's description says so). Upstream's per-game method dropdown
  maps to the method rows in Managed components (until the Phase 2 restyle).

### #276 — Foveated DLSS5 Tool switch (2.9.3), on the DLSS5 Tool methods

Upstream 2.9.3 `77cd3f7` (`Renodx5AddonService` Foveated parts; the switch in `SectionUi`). This supersedes the "not
ported yet" note of the nr lane above.

- **Foveated** check box under NR versions (upstream: beside the Cost Scaler, for the two DLSS5 Tool methods), per game,
  with upstream's tooltip and a link to FoveatedDLSS5. On: DLSS5 Tool installs FoveatedDLSS5 (maximedgoulet) instead of
  the stock add-on, under the same name; the version list becomes "DLSS5 Tool Version (Foveated)" with FoveatedDLSS5's
  releases (read when first needed). Every release so far is a pre-release, so pre-releases count.
- **Each download is checked against the hash published with the release**: the `renodx-dlss5.addon64.sha256` beside the
  add-on, read on every resolve, and GitHub's digest too when there is one; a release without the `.sha256` is not
  offered, a mismatch refuses before anything changes (fail-closed; `DownloadSources.FoveatedDlss5`,
  docs/download-trust.md). Pinned in the tests: the release listing and v0.4.0's `.sha256` (2026-11-16).
- **Latest keeps it current, and stock updates never replace it**: the record says which build is in the folder; the
  update check and Update All compare a Foveated install with the Foveated releases only (and a stock one with stock
  only).
- **Switching while it is installed swaps the add-on in place** (the other build's Latest; the pin starts again from
  Latest, as upstream), journaled and logged in the update history. If the swap fails, nothing changes in the game and
  the switch and the pin go back to what is installed. Not installed: the choice is saved for the install.

### #274 follow-up — GITC Uplift's NR on/off key is captured by pressing it

Upstream 2.9.3 `SettingsHandler.UpliftKey`: Settings' GITC Uplift card now has upstream's box — click it and press a
key; Backspace or ↺ sets None — instead of the list the nr lane used. One key, no modifiers (Tab, Enter and Escape keep
their job). The key is stored exactly as before (`UpliftEnableKey`, the Windows virtual-key code Uplift reads from
`[Uplift] EnableKey`), so a key saved by the nr lane's list shows by name (F9, Numpad 0, Page Up…). Avalonia's key is
mapped to the Windows code (letters, digits, F1–F24, the numpad, navigation and punctuation keys). This removes the nr
lane's "key picked from a list" deviation. As before on Linux the key is saved by the Settings dialog's Save (upstream
saves on the key press) until the Settings restyle (#296/#297).

### #277 follow-up — one iMMERSE Launchpad for HSF and GITC Uplift

The HSF lane's stand-in (`ILaunchpadStep` / `ImmerseLaunchpadStep`) is gone: HSF uses the shared
`ImmerseLaunchpadService` GITC Uplift uses.

- HSF's Launchpad goes in the shared tree (`reshade-shaders/RHI/iMMERSE-Launchpad`) with its search paths in
  ReShade.ini, the same files GITC Uplift uses: one placed by the other is listed, never placed twice, so ReShade never
  loads two Launchpads.
- **Removal deletes a shared Launchpad file only when no other component's record lists it**, and Launchpad's search
  paths go with the last component that lists Launchpad (HSF and GITC Uplift alike; before, Uplift's removal took out
  search paths HSF still needed). A file changed since RHI placed it is kept and named.
- **Kept at the top of the preset for both**: the start / background pass that keeps Launchpad first for GITC Uplift now
  does it for HSF too (when HSF's Launchpad is on, only while the game is not running), besides the ⚙ and Update. This
  removes the HSF lane's "not continuously" deviation.
- **Existing HSF installs**: an HSF record from before this change lists HSF's own Launchpad copies under
  `reshade-shaders/Shaders/iMMERSE` and `Textures/iMMERSE`. They are moved into the shared tree (a copy GITC Uplift
  already placed is shared instead), the search paths are added and the record lists the shared files — at the next
  start / background pass, ⚙, Update or Launchpad switch, journaled, never while the game runs. When one of the older
  copies is missing or was changed since RHI placed it, nothing moves: they stay HSF's and are removed with it, as
  before.
- Linux deviation (unchanged from both lanes): Launchpad lives in RHI's shader tree rather than upstream's shared
  `Shaders/iMMERSE` folder; a ReShade.ini that only Launchpad's search paths created is deleted with the last user while
  ReShade has not written to it.

### Component numbers (wave 14 check)

`ManagedComponentKind` is persisted as a number. Checked across the wave: every member has its own value, the retired 11
stays free; wave 14 adds `GitcUplift = 24` (nr), `Dlss5Tool = 25` (nr-2) and `Hsf = 30` (extras-addons, a deliberate
gap). No clash, so nothing is renumbered; 26–29 are free and nothing reads them. A test pins every value.

## Parity notes (upstream 2.8.9–2.9.4, lane optiscaler-2)

### #271 — OptiScaler version identity, manifest forks and custom builds (2.9.2–2.9.4)

- **One version list (upstream `OsVariants`).** The OptiScaler version is no longer a fixed enum value. It is an id: a built-in (`Stable`, `Nightly`, `DlssNr`, `F5`), a manifest fork (`Fork:<id>`) or a custom build (`Custom:<slug>`), as upstream stores it. Every list (the ⚙ version dropdown, Default version) shows built-ins, then forks by label, then custom builds by name, as upstream. Every store keeps its meaning: saved per-game choices, the Default version setting, install records and release pins read the old enum names and numbers, and the four fork names the first wave-14 lane appended (`Venom`, `NrPreSrMfg`, `FeederNr`, `OpenNr`) read as `Fork:venom` and so on. Linux deviation: release pins are saved as `fork.<id>+<tag>`, because the pin store takes no `:`; a fork's download cache moved to `fork-<id>` (one new download). An id is read only when its key is `[a-z0-9-]`, so a stored value can never name a folder outside RHI's own.
- **Forks from the manifest (upstream 2.9.4 `osForks`).** RHI reads `osForks` from the manifest it already loads (last good copy and pinned fallback included): label, repo, `needsNrDll`, `description`, `assetPattern`, `includePrereleases` and `disabled`, with upstream's checks (id `[a-z0-9][a-z0-9-]{0,39}`, repo `owner/name`). Until a manifest has been read, and when it lists no forks, the four forks of upstream's 2.9.4 manifest are built in. A disabled or dropped fork leaves the lists but stays known to the games that have it, so update and removal keep working. Linux deviations: upstream also keeps a dropped fork through its staged `fork.json`; RHI keeps it for the session and then through the built-in four, so a fork that is neither in the current manifest nor one of those four shows "OptiScaler fork (removed)" in a game that has it after a restart, until the manifest lists it again. Every fork is treated as an OptiScaler 10 build (upstream assumes so until a build is staged; every current fork is). An `assetPattern` that is not a valid expression falls back to upstream's score, and a pattern never selects anything but a .7z or .zip.
- **Custom OptiScaler builds (upstream 2.9.2).** Settings › DLSS/Streamline › Custom OptiScaler builds (upstream: the card at the end of Settings › Components; phase 2 moves it with the Settings layout): add from a link, a zip/7z/rar, a folder or an OptiScaler.dll, also by dropping it on the card; per build the DLSS NR DLL tick, Replace (from the link box, a file or a folder), Rename and Remove. The name prompt suggests the file, folder or link name, as upstream. Builds live in `$XDG_DATA_HOME/rhi-linux/optiscaler-custom/<slug>/` (`build/` plus `rhi_custom_build.json`, upstream's layout); the folder is the list. A build is a version like the built-ins: OptiScaler 10 rows, plugin folder and Nightly template when it has an `OptiScaler/` folder, Stable's otherwise; the DLSS NR DLL tick (set automatically when the build has the F5-style forwarder) installs `nvngx_dlssnr.dll` under the one-owner rule. Custom builds are never checked or updated (Update All and the background pass leave them, the ⚙ version line says so); Replace offers to put the new files into the games that have the build (their OptiScaler.ini and every user file stay), through the update transaction. Remove deletes RHI's copy; games keep their files, and reinstalling with a removed build says it is gone. Linux deviations: links must be HTTPS (upstream also downloads HTTP) and are capped at 512 MB, and a link that redirects to any host but its own or GitHub's release hosts is refused (`docs/download-trust.md`); OptiScaler.dll must be a Windows DLL (upstream only checks that it exists; a DLL that does not identify itself as OptiScaler is added with upstream's note); a folder larger than an OptiScaler build (512 MB or 4000 files) is refused, so picking a game folder by mistake does not copy the game; a bare OptiScaler.dll is installed with the fresh-install INI template, and refused when that template cannot be prepared; the card shows a trust warning line as well as upstream's "Only add builds from people you trust"; a Default version that names a removed build reads as Stable (upstream rewrites the setting to Stable).

### #273/#269 — Presets carry the version (owner rule 2026-11-16)

- Supersedes the deviation kept in lane optiscaler's #273 note (from #187: presets carry no channel). A preset slot keeps the OptiScaler version it was saved on (upstream `OsPreset.OsVariant`, stored as the version id). Applying it to a game on another version switches that game first: RHI asks (the switch reinstalls OptiScaler; F5 also gets its driver question), removes OptiScaler and installs it as the preset's version with the game's release pin, then puts the previous OptiScaler.ini values back for every key the new build has (keys only the old build had are dropped), and applies the preset. A copy of the previous INI goes to `~/.local/share/rhi-linux/optiscaler-ini-backups/`. If the new version cannot be installed, the previous one is installed again with the same INI values and the preset is not applied. A version that no longer exists (a removed custom build) leaves the version as it is, as upstream, and the line says so. Linux deviations: upstream changes the saved version without asking and lets the next install use it; RHI asks first because on Linux the switch happens at once. Declining applies nothing. Presets saved before this build have no version and never switch. The recommended presets carry no version, upstream's neither.

### #272 — All Settings and saved OptiScaler inis (2.9.3)

- **All Settings** (upstream `OsIniEditor` and the ⚙ section): every `key=value` of the game's OptiScaler.ini, described by the comment lines above it in the installed build's own INI (upstream's parser: the "… - Default (auto) is …" options line, numbered `0: … | 1: …` lines, `a to b` ranges, `true or false`; "auto" is always offered; keys in a row share a comment; a key is "Section|Key"). RHI keeps a copy of the package's OptiScaler.ini at each install and update (`$XDG_DATA_HOME/rhi-linux/optiscaler/ini-reference/`), so forks and custom builds describe their own options; settings the build has but the game's file lacks show as auto and are added when changed. Section picker, search over key, section and help (60 results at most), Apply (the old file is copied to `optiscaler-ini-backups/` first), Revert, Forget saved edits, Open backups. Applied edits are kept per game and written again after OptiScaler is installed there again (version switch); removing OptiScaler forgets them, as upstream. Linux deviations: the ⚙ section is the existing ⚙ dialog's (phase 2 restyles it); a value must be one line of at most 256 characters and a section or key `[A-Za-z0-9_.]`, so an edit can never add INI structure; backups are dated copies that are not pruned (upstream keeps the newest 5); a key the file lacks goes at the end of its section. On Linux an update never replaces OptiScaler.ini (it is the user's file), so the edits need no re-writing there.
- **Save ini / Load saved ini** (upstream `OsIniLibrary`): saved INIs live in `$XDG_DATA_HOME/rhi-linux/optiscaler/saved-inis/<name>.ini` (names cleaned with Windows' file-name rules, as upstream, so a name never names a path). Save ini copies the game's OptiScaler.ini there and the game uses that name; Load saved ini puts one into the game (the old file backed up, the copy journaled; LoadAsiPlugins, LoadReshade while RHI's ReShade is chained, and the global overlay key are set, as upstream); Add from file takes a text INI under 1 MB and never replaces a saved one by accident ("Name (2)"); Delete asks by a second click, as upstream. The saved INI a game uses is put back after OptiScaler is installed there again, then its applied edits. Linux deviation: the two buttons open small panels inside the ⚙ instead of upstream's flyouts.

### #272 — ANR FG preset (2.9.3)

- Upstream's recommended "ANR FG" preset (`installAnrFg`, `optiscaler_presets.json` `presetsV2`) is offered now. Applying it shows the closed-source notice first (#285, the extras-fg lane's `InstallNoticePresenter`, with ANR FG's GitHub page as its link and "Don't show this again"); declined, nothing is installed or applied. Then the game's OptiScaler DLL (RHI's install, under its DLL name) must contain OptiScaler's "Custom DLSSG" text, as upstream checks, so Nightly from 29 Oct 2026 and forks or custom builds based on it count; otherwise the line says to choose such a version. ANR FG's newest release (apex-compute/ANR `releases/latest`) gives its one `*-addon.zip`; the `Apex Neural Rendering FG` folder goes to `OptiScaler/custom/` (or `custom/` beside a flat build), where OptiScaler loads custom providers, and the preset's `FGInput=nvngxfg`, `FGNvngxReplacement=Apex Neural Rendering FG` are applied after it. A `nr_fg.ini` already there (ANR's own settings) is kept, as upstream. Linux deviations: the zip must be vouched for by GitHub's published digest or the release's `SHA256SUMS.txt` (upstream accepts a release without the checksum file) and the two must agree; every asset link must be under apex-compute/ANR's releases; the files are journaled and recorded on OptiScaler's record, so removing OptiScaler removes them and an update leaves them; a file in that folder RHI did not put there refuses the install (nothing changes); the user's `nr_fg.ini` is never recorded, so it is never removed; the zip's scripts (`install.cmd`, `install.sh`…) are not used. Upstream keeps one staged copy for all games and logs a "Frame Generation" history entry when it changes; RHI caches per tag in `~/.cache/rhi-linux/anr-fg/` and installs per game.

## Parity notes (upstream 2.8.9–2.9.4, lane ui-logic)

### #299 — Game search like Steam's (2.9.3)

- Ported from upstream's `FilterViewModel` (2.9.4) into `GameSearch` (Core): punctuation and spaces ignored, any word
  order, initials and partial initials (three or more characters anywhere in them), capital Roman numerals I–XXXIX as
  numbers (a lone "I" only at the end of a name), typos by word length (5+ letters: 2 off, 4 letters: 1 off, shorter:
  none; a word being typed is compared with the start of longer words), near misses hidden when a name or whole words
  match, and best match first (whole name, starts with, whole words, part of the name, initials, near miss, then games
  found by a tag), A to Z within each rank. Upstream's test table is pinned in `GameSearchTests`.
- Tags match whole words only (`GameSearch.TagMatches`), as upstream: store, engine, graphics API, bitness and author.
- Linux deviations: a card is found by its Edit game display name, its detected name and its manifest name (#190); the
  rank is the best of the three. Linux's extra search fields (runner, compatibility tool and layer, wiki status, the
  manifest's game note, the install, executable and prefix folders, HDR, Manual) are tags too, so they also match whole
  words only (a folder by any of its path's words). Upstream also finds a game by its RenoDX/Luma mod's name and author
  and by DLSS, UW Fix and Ultra+ badges; Linux searched none of these before and does not now (the author tag is the
  manifest's author override).
- Upstream's rules give the same near misses: "steam" also shows Stellar Blade ("stell" is two letters off), ranked
  above the Steam games found by their store.

### #300 — Game collections (2.9.2)

- Ported from upstream's `GameCollectionStore`, `MainViewModel.Collections` and `MainWindow.Collections`: create (with
  the game when made from its menu), rename (the active collection stays active), move left/right, delete (the games
  stay; the list goes back to all games), membership ticks in the game menu's **Add to collection** (under Hide, as
  upstream) with **New collection…**, and upstream's name rules (trimmed, 1–40 characters, no control characters, not
  a built-in filter's name, unique in any case). A chip shows only the collection's games, hidden ones excepted, and
  puts the filter tab back to All underneath; the search and a custom filter still narrow it; any filter tab leaves the
  collection; the active one is remembered across launches; an empty collection says why (no games yet, none match
  the search, or hidden / no longer detected).
- Storage: in the library file (`~/.local/share/rhi-linux/game-library.json`, `GameCollections` and
  `ActiveCollection`) through its store: atomic, verified writes, an unreadable file copied aside and never overwritten;
  each change saves a copy and adopts it once on disk, and nothing is written during Repair after move. Not written
  while there are none, so the file keeps its older shape.
- Linux deviations: members are kept by the game's library key (the key favourites and hidden use), not upstream's
  "GameName|Store", so an Edit game display name change needs no migration and the collections follow the game when an
  older key is adopted or Repair after move gives it a new one. The built-in names refused also cover the Linux filter
  tabs (Unreal, Unity, Other, RenoDX, Luma) and their PT-BR words. Classic layout only for now: Spotlight's placement
  beside the search box and the controller's right-stick switching come with the phase-2 layouts (#305, #308). The chip
  row is the Avalonia `CollectionsRow` under the filter tabs, above #193's saved custom filters.

### #301 — Colour themes, custom colours, share/import codes (2.9.3)

- Ported from upstream's `ThemePalette`, `ThemePresets`, `ThemeColorMapper` (Core `ThemePalette.cs`; upstream's
  `ThemePaletteTests` and `ThemeShareCodeTests` run against it unchanged but for the colour type) and its Settings card:
  the nine themes in upstream's order with its colours, applied live; Custom's nine colours (Look and Status colours),
  first use starting from the theme that was showing, Start from a theme…, Reset to default, the contrast warning
  (text under 4.5:1 on the background or the panels), Share theme / Import theme with upstream's `RHI-THEME:` code
  (nine colours in a fixed order; a pasted message around it, case, `#` and spaces are fine), "Violet" opening as Kiro.
  Settings keep `ColourTheme` and `CustomThemeColours` (upstream's format), saved when they change.
- Linux mechanism: every colour the Avalonia views use is now a named brush resource (`Theming/ThemeResources`, one
  list with the default look's colours; AXAML uses `{DynamicResource Rhi…Brush}`, code-built views use style classes
  in App.axaml or `ThemeResources.Bind`). A theme puts each brush, recoloured by upstream's mapper, into the app's
  resources, so open windows repaint at once. A test checks that no AXAML holds a literal colour and that every
  `Rhi…Brush` used exists, so the phase-2 layouts take their colours from the same keys.
- Linux deviations: none in placement since the w14 merge: the card is in Settings › General, after Windows (#296's
  layout). Custom colours are typed as `#RRGGBB` beside a live swatch: Avalonia's colour picker is a
  separate package this build does not ship (owner decision whether to add it). Import is a row under the buttons
  rather than a dialog. Fluent's own control templates (scroll bars, drop-down surfaces) keep Avalonia's dark colours,
  as upstream leaves WinUI's own resources alone. Upstream 2.9.5's theme polish is not ported: 2.9.5 is still in
  beta (latest release RHI-2.9.4 on 2026-11-16).

### #310 — Per-game FPS limit (2.8.9; owner decision 2026-11-16 for the Linux equivalent)

- Upstream sets the NVIDIA driver profile's FPS Limiter V3 (`0x10835002`) per game, with a global value on the base
  profile. There is no driver profile under Wine/Proton, so RHI sets `DXVK_FRAME_RATE` (DXVK, Direct3D 8–11) and
  `VKD3D_FRAME_RATE` (VKD3D-Proton, Direct3D 12) in the game's launch variables, both at once (each layer reads its
  own), the way #211 hands the NVIDIA settings over: in the environment of a direct launch, or in the launch options
  shown for Steam / Heroic / Lutris. Nothing is written to disk, the prefix or the game. Unlike the NVIDIA settings, it
  does not need an NVIDIA GPU or a DLSS file; it is not offered for native Linux games or for store clients and the Xbox
  app, which take no launch variables.
- Choices as upstream: Global (named with the global value), Off, upstream's VRR presets, a game's own custom value just
  above Custom…, and Custom… (20–1000; any other value is refused and nothing changes). Settings › Driver Settings has
  the global FPS Limit (Off, the presets, Custom…), saved as it changes.
- Upstream's rule that a cap turns off the ReLimiter / Display Commander per-game limit: upstream writes the driver
  limit Off into those games (on their install and whenever the global cap is set) and clears it on uninstall. Linux
  applies the same outcome when the plan is built: a game on Global with ReLimiter or Display Commander installed by RHI
  gets no cap; a value chosen for the game itself still applies, as upstream lets the user set one afterwards.
  Deviation: an explicit per-game value is never overwritten by an install or a global change (upstream's writes would
  reset it to Off).
- Storage: the per-game choice is in the library file (`FpsLimits`, by library key, following key changes and Repair
  after move; Global = no entry), the global one in settings.json (`GlobalFpsLimit`, 0 = Off).
- Placement: the per-game FPS Limit row is in the game's DLSS section beside NVIDIA settings…; the global one is in
  Settings › Driver Settings (w14 merge with #296's layout), in the Driver defaults card whose Linux note says the
  driver-profile settings become launch variables. Launch and hand-off lines say "FPS limit" when it is the only thing
  applied, and use the NVIDIA settings' wording (the pasted line then carries both) when NVIDIA settings are chosen too.

### #313 — Not applicable: Windows-only changes in upstream 2.8.9–2.9.4

These upstream changes have no Linux counterpart and are not ported. Each reason is why the feature cannot work, or has
nothing to fix, under Linux + Wine/Proton.

- **Remove NVIDIA App override limits** (2.8.9): patches the Windows NVIDIA App's files and restarts its Windows
  services. There is no NVIDIA App on Linux; DLSS overrides go through #211's launch variables.
- **Compile shaders now** (2.9.3): runs NVIDIA's Windows shader compiler (the NVIDIA App's Compile now). Linux shader
  caches belong to the driver, DXVK/VKD3D-Proton and Steam's shader pre-caching; RHI does not manage them.
- **ReBAR helper and Low Latency admin fixes** (2.8.9–2.9.3): NVIDIA driver profile settings written with admin rights
  through NVAPI. Linux has no driver profile; resizable BAR is a firmware/kernel matter and low latency belongs to the
  game, dxvk-nvapi (Reflex) and the compositor.
- **Xbox / Game Pass achievements and Game Pass folders** (2.9.2/2.9.3): read from the Windows Xbox app and its
  `XboxGames` / `WindowsApps` folders. Linux Game Pass titles come through the installer apps (#90), which keep neither.
  Steam achievements from Steam's local files are #307 (phase 2).
- **Windows App Runtime, installer and `%TEMP%` clean-up** (2.8.9/2.9.0): the Windows installer, the Windows App SDK
  runtime it installs and the .NET single-file extraction folder. RHI Linux ships as .deb, .rpm and .tar.gz builds with
  no runtime installer and nothing extracted to a temp folder.
- **Antivirus deletion handling** (2.9.0): explains Windows Defender removing freshly downloaded DLLs. Linux has no
  on-access antivirus in the default install; a missing download is already reported by the trusted-download checks.
- **DXVK / Universal MFG Unlocker downloaded only when used** (2.9.0): upstream downloads DXVK itself for its DX9 path.
  Here DXVK comes from the selected Wine/Proton runner (never downloaded by RHI), and Universal MFG Unlocker is
  downloaded only by its install, so there was nothing downloaded up front to stop.
- **Epic client launch fixes** (2.9.0/2.9.2): start the Windows Epic Games Launcher before a direct exe launch and pass
  its `namespace:item:app` id. Linux Epic games launch through Heroic, Legendary or Lutris;
  revisit `18088a3` only if RHI Linux ever launches Epic URIs itself.
- **Sign in with GitHub removal** (2.9.0): the browser sign-in was never ported; RHI Linux has always used a GitHub
  token file (`github_api.txt`), the method upstream now recommends.
- **Output colour / admin messages** (2.9.0): Windows' display colour-depth and digital vibrance settings through
  NVAPI with admin rights. Linux display colour belongs to the compositor; HDR output is #251's launch section.
- **Admin Mode cursor** (2.9.0): the busy cursor while Windows elevates RHI. RHI Linux never runs elevated.
- **Windows animation hover flash** (2.8.9/2.9.3): a WinUI hover-animation glitch with Windows' "Animation effects" off.
  Avalonia has no such animation path.
- **Light-mode headings** (2.9.2): unreadable headings with Windows' light app mode. RHI Linux is always dark
  (`RequestedThemeVariant="Dark"`); since #301 the colour themes are all dark too, as upstream's.
- **Freeze diagnostics / auto-restart while a game runs** (2.9.2/2.9.3): upstream's UI-thread watchdog takes dumps and
  restarts RHI when Windows pages it out for a memory-hungry game. RHI Linux has no watchdog, dump writer or
  self-restart, so it has nothing to hold back while a game runs.
- **RHI-Stats** (upstream's Windows usage statistics tool): not part of RHI Linux; RHI Linux sends no statistics.
- **Upstream beta channel** (`RankFTW/rhi-beta`): Linux releases follow this fork's own release policy and its own
  update check, not upstream's beta feed.
- **UE3 CPU/RAM after launch** (upstream 2.9.5 Beta 2, `539cf2f`, verified here): upstream watched a launched game by
  searching for processes under the game's folders, and for Remember Me (UE3, no project folder) its Unreal rule made
  that folder `steamapps\common`, so every Steam app counted as the game; its exit wait (`WaitForExitAsync` on
  processes RHI could not wait on) then failed at once and spun, writing hundreds of crash reports a second. Neither can
  happen here: RHI Linux waits only for the process it started itself (`LinuxGameLauncher.RunAndWatchAsync`, one
  `WaitForExitAsync` on its own child), the display-mode recovery checks one recorded PID and its start time every
  5 s (`DisplayModeSwitcher.RecoverAsync`), and Update All's running check matches the game's exact executable path in
  `/proc` (`LinuxUpdateAllService.IsRunning`), never a folder; none of them searches a store library folder or loops
  without a delay.

## Parity notes (upstream 2.8.9–2.9.4, lane ui-settings)

### #296 — Settings: eight sections, section index, Find a setting, Tabs (2.8.9/2.9.3)

- **Layout (upstream `SettingsHandler.Navigation`, MainWindow.xaml `Section:*`).** Settings is one page of upstream's eight sections in its order and with its titles: General, Accounts & Data, ReShade & RenoDX, Display & HDR, DLSS / Streamline, Driver Settings, Components, Tools & Maintenance. Each section is made of cards of one row layout (`SettingsLayout`: name on the left, control on the right, a short help line under, the full explanation as the tooltip). Booleans are Off / On dropdowns as upstream. The former tabs and every lane's row sit where upstream has them: General › Updates (RHI-Linux update check, Components to check, Automatic updates: Components, DLSS, Streamline), General › Windows (tray, language, view mode, MOTD), Accounts & Data (GitHub token, Nexus Mods), ReShade & RenoDX › Keys, screenshots and brightness and › Shaders and addons, Components › ReLimiter and OptiScaler, GITC Uplift and Custom OptiScaler builds, Tools & Maintenance › Custom game folders first, then Tools (Deploy to many games, Folders and logs) and Troubleshooting (Full refresh, Clear cache, Reset settings, Removed games).
- **Section index, last section, Find, Tabs.** The index on the left follows the scroll; Settings reopens on the section left last (`SettingsLastSection`, saved when Settings closes). Find a setting searches names first, then help lines and tooltips, one result per setting with "Section › Card › Sub-heading", at most 60; a result centres the setting and outlines it and its card for 1.5 s. The Tabs button shows one section at a time with a tab strip (`SettingsTabbed`). A window narrower than the index plus 560 px puts the search on top and drops the index, as upstream.
- **Save on change.** There is no Save button: a change is saved a moment after it is made (one save per gesture); an edit that changes no setting writes nothing. A typed folder is saved on Enter or when the box loses focus, so a half-typed path is never refused mid-word.
- **Upstream's renamed labels**: Overlay key (ReShade, ReLimiter and OptiScaler), Target FPS, DLSS hooks, DLSS inputs, Components to check, HDR brightness (RenoDX) › Peak brightness, Write these to all games / Write peak brightness to all games / Write to all ReLimiter games / Write key to all OptiScaler games.
- **Red destructive buttons** (Full refresh, Clear cache, Reset settings); each asks first, and the question's default (Enter and Esc) is Cancel.
- **Troubleshooting (w14 final review).** Full refresh is upstream's: the library's full rescan, the top bar's Refresh
  (queued behind a running operation). Upstream's **Purge staging files** deletes the cached DLSS, Streamline and component
  downloads but keeps shaders and version data; RHI Linux has one cache folder (`XDG_CACHE_HOME/rhi-linux`) and no purge
  that keeps shaders, so it has no Purge staging files. Its **Clear cache** (Linux, kept under that name) deletes the whole
  folder, shader packs included; they are downloaded again when needed, and its question says so.
- Linux deviations: Settings is a window the size of the main window rather than a page that replaces the game list (the main window's layouts are the next lane's). Left out as Windows-only (#313): Start with Windows, Recent games in tray menu, Admin Mode and Drop Helper, Mod data source (Linux reads the RHI database only), the Display card's Windows HDR / desktop resolution switch, Output colour, Digital vibrance and DLDSR, the DLSS indicator and multi frame generation defaults, every NVIDIA driver profile default and the Profiles card. Driver Settings keeps its place with one card saying where the Linux equivalents are (each game's NVIDIA settings become launch variables). Linux additions are placed where a Windows user would look: tray icon and language in General › Windows, the default ReShade channel and ReShade.ini search paths in a "ReShade defaults (Linux)" card, Xbox / Game Pass folders beside Custom game folders, settings/cache/data paths in Folders and logs. The DLSS defaults are edited in place (upstream: "Configure defaults" opens a dialog); Batch deploy opens the DLSS batch.

### #312 — Hide the HDR / Resolution buttons (2.9.3)

- Display & HDR › Display › When a game starts: "HDR button on game pages" and "Resolution button on game pages", Show / Hide (upstream `ShowHdrLaunchButton` / `ShowResLaunchButton`). Linux: the "buttons" are the HDR row and the Resolution row of the game panel (#251/#191). Hiding only hides the row (`ShowHdrRow`, `ShowResolutionRow`): the launch logic still reads `ShowHdrSection`, so a game's own HDR and resolution choice still applies when it is launched from RHI.

### #302 — Tooltips (2.8.9)

- Library filters, each game-panel section's heading and collapsed summary, the DLSS defaults summary (SR / RR / FG / NR / SL spelled out), and the Graphics API and Engine / architecture labels explain themselves (EN and PT-BR); a control that already had a tooltip keeps it. Greyed settings say why: Close to tray without a tray icon, Write these to the selected game without a game, Batch deploy without DLSS games.
- Not ported: the update-dot and Components-version tooltips of upstream's library rows — the Linux library rows carry no update dots or versions.

### #297 — One layout for every component ⚙ (2.8.9 / 2.9.0, end state 2.9.4)

- Every component ⚙ is built on one shared layout, as upstream's `CogDialog.cs`: `Views/Cog/CogDialog.cs` (the builder:
  `AddIntro` / `AddWarning` / `AddNote` / `AddEmpty` / `AddSection` / `AddRow` / `AddCombo` / `CompactCombo` /
  `AddCompactGrid` / `AddButtons` / `MakeOpenFileButton` / `SetStatus` / `SetSuccess` / `SetError` / `UseApplyButton`), its
  pieces `CogCard`, `CogRow` (name in a 170 px column, option beside it, explanation under it and as the 2 s tooltip),
  `CogCell` + `CogCompactGrid` (two per row, explanation as the tooltip), and `CogWindow` (the "<Component> Settings" heading,
  the scrolling body, an optional pinned footer, and the button bar). The AXAML ⚙s (RenoDX, OptiScaler, and the shared
  template of 20/30 FG Unlock, DLSS Enabler, Universal MFG Unlocker, RTX Encore and MFG Unlock) use the same pieces inside
  `CogWindow`. Colours come from App.axaml brushes through style classes (`cogCard`, `cogLabel`, `cogHelp`, `cogStatus`, …);
  new brush keys: `RhiCardBrush`, `RhiCardBorderBrush`, `RhiDialogBarBrush`, `RhiWarningTextBrush`, `RhiSuccessTextBrush`,
  `RhiDisabledForegroundBrush`, `RhiDisabledBorderBrush`.
- Two per row, as upstream: RenoDX's Compatibility card, OptiScaler's OptiScaler.ini groups (one card per group), Display
  Commander's settings and RTX Encore's sections (upstream's `AddCompactGrid` there too, 2.9.1–2.9.4).
- Results and errors show in the ⚙'s own status line (green / red / neutral in the code-built ⚙s; neutral in the AXAML ⚙s,
  whose view models report a line without a tone). The main window's status line still gets them where it did before.
- Save on change: every dropdown saves the moment it changes and goes back to the saved value when the save is refused or
  fails (the message shows inside the ⚙). The DX9 HDR preset lost its Apply button (upstream's Lilium Preset "Changing it
  rewrites dxvk.conf"); HSF's DirectX 12 mode and iMMERSE Launchpad (now an Off/On row, was a checkbox) report whether they
  were saved and go back when not. The ⚙ window has Close only; `UseApplyButton` (Apply / Cancel) exists for slider dialogs
  as upstream's RTX HDR / Auto HDR, which Linux does not have, so no ⚙ uses it today. Kept actions that are not settings:
  "Deploy X.ini", "Restore backup", typed values with a Set button (Display Commander's custom FPS, RenoDX's maximum nits —
  upstream's typed rows also have Set / Enter), OptiScaler's All Settings Apply (upstream 2.9.3 has it), and the OptiScaler
  Nightly build row's Apply (it reinstalls a different build; see owner decision 3).
- "Nothing to set": an empty ⚙ says "This component has no settings." (upstream `AddEmpty`). DOF Fix's row gets that ⚙
  (column 4, as upstream's DOF Fix cog). Luma's ⚙ now shows on every game RHI installed Luma on; on a game that is not Unreal
  Engine it says "Luma's settings are for Unreal Engine games. This game has nothing to set here." (upstream's text).
- Open buttons, as upstream: Open ReShade.ini and Open ReShade.log (ReShade's Files card), Open relimiter.ini and Open
  ReLimiter log (the newest `relimiter_*.log` beside the add-on; upstream takes the first one in the game folder), Open
  DisplayCommander.ini, Open OptiScaler.ini (OptiScaler.ini card), Open HSF.ini and Open helper log
  (`HSF_streamline/hsf_dlssg.log`), plus the existing Open dlssg_sm86.ini / log, MFGAdaUnlock.ini and rtx-encore.jsonc. A
  missing file's button is disabled (its path is the tooltip); a failing desktop opener says so inside the ⚙.
- GITC Uplift's NR on/off key has no ⚙ (upstream keeps it in Settings › Components); its save-on-press is the Settings
  lane's (w14/ui-settings `0f6ebadb`), so nothing changed here.
- #302 (tooltips, done with the ⚙ work): RTX Encore's ⚙ rows carry upstream's per-setting explanations (2.9.4
  `DetailPanelBuilder.Extras.RtxEncoreSettings`; Smooth Motion's mention dropped from Engine's, as Linux leaves Smooth
  Motion out; "Press Enter or click away" reads "Click away", the box saves on losing focus). A greyed ⚙ control says why
  on the control itself (tooltip shown on disabled controls), the reason first, then the explanation: RTX Encore's
  Multiplier (Fixed mode only), Dynamic target / up to 6x (Dynamic only), the XeFG engine rows (XeFG only), XeSS on Tensor
  Cores (Upscaler XeSS only), Custom render scale (Custom only), every row before RTX Encore is installed; MFG Unlock's
  DLSS-SR input (XeMFG CUDA only) and its rows before install; 20/30 FG Unlock's rows before install; the FG unlocks' /
  DLSS Enabler's GPU generation and DLL name while installed ("Locked while installed: remove and reinstall to change it").
  OptiScaler's channel, release and DLL name already said why in their tooltips.

Linux deviations:

- The ⚙ is a separate modal window (Avalonia), not a ContentDialog, and not embedded in Spotlight's side panel or under the
  row in Tabs (upstream 2.9.x `EmbeddedShow`): the fork has no Spotlight / Tabs layouts.
- OptiScaler's footer (Open OptiScaler.ini, Replace with a fresh copy…, Save ini / Load saved ini) is the last card of the
  scrolling body, not pinned under it: the OptiScaler ⚙ is an AXAML view inside `CogWindow`'s scroll. "Replace with a fresh
  copy…" asks inline (upstream: a flyout).
- The status line of the AXAML ⚙s has no green / red tone (their view models' lines carry no success flag).
- Sections follow the fork's content where it differs from upstream (content parity is other issues): ReShade's ⚙ has
  Loading, Files and the fork's Presets (no Hotkeys / "Keep ReShade.ini Updated" card); ReLimiter's has Files only (its
  frame-limiter rows are in Settings); RenoDX's first card is UE-Extended, maximum nits, the Engine.ini rows, then
  Compatibility (no Presets export / import, no RTX HDR / Auto HDR cards); DLSS Enabler keeps its DLL name and Check /
  Update (upstream: no settings); ASI Loader has no ⚙ (it is an Extras row here, its DLL name is in the row); the RenoDX
  maximum-nits row has no "Auto" (Windows reads the monitor's peak luminance).
- Section names are upstream's where they exist: Files, Loading, Frame Rate, Reflex, Other, Unreal Engine, Compatibility,
  This game / DirectX 12 / Motion (HSF), DXVK (DX9 HDR's preset), Version (OptiScaler).

### #298 — Status bar: background activity, last and next update check (2.9.2)

Upstream's bottom-left status text shows, in order, a short-lived message, loading progress, the newest background
activity ("Checking for updates...", "Updating DLSS to …", "Checking custom game folders..."), offline/error lines, and
otherwise "Last checked: 18m ago · Next check in 2h 41m"; the Settings page has a countdown panel. Ported as
`StatusBarPresenter` over the #292 cadence (`UpdatesViewModel.LastPass` / `NextPass`: 4 h without a GitHub token, 1 h
with one, counted across restarts) with upstream's formatting (`StatusBarText`: "Just now", "18m ago", "1h 18m ago",
"2d 3h ago", "Not yet"; "under a minute", "2h 41m"; Settings' "2h 41m 20s" / "Any moment" / "After startup"), EN and
PT-BR. Activities (`BackgroundActivity`, newest still running wins): Refresh's library scan ("Scanning your games..."),
the automatic update pass ("Checking for updates..."), Follow newest's manifest check and its swap ("Checking for newer
DLSS and Streamline..." / "Updating DLSS and Streamline to the newest...") and the custom game folders scan.
Linux deviations: RHI's status lines stay on the bar for 10 s (`MessageDuration`, upstream's messages last 2–30 s) and
the last one stays readable in the bar's tooltip ("Last message: …"), because Linux status lines cannot be told apart
into upstream's kept "offline"/"Error" kinds; an activity outranks the stale status line of a background pass holding
the busy gate; the bar refreshes every second while the window is shown (upstream: every 15 s plus a refresh at each
message's end); there is no "Minimal" background-check mode on Linux, so the idle line never says "Last full check";
while automatic updates are off (no pass scheduled) the line has no "Next check in" part. Upstream's Settings countdown
panel is Settings › General › Updates › "Next check in" / "Last checked" (ticking once a second while Settings is open),
from the same clock and stamps (`StatusBarText.Countdown`, `StatusBarText.LastChecked`).

### #309 — Small UI parity (2.8.9–2.9.2)

- **Quick Start rewritten** (2.8.9): Help's Quick Start is upstream's guide in upstream's order and layout (a round
  badge and title per step, the text, a tip box): welcome with the GitHub token first, select a game, ReShade, RenoDX
  and Luma, shaders, DOF Fix and frame limiters, DLSS / Streamline, Neural Rendering (DLSS 5), OptiScaler, frame
  generation unlocks and Extras, HDR and resolution on launch, adding games, updating, troubleshooting
  (`QuickStartGuide.Steps`). Every step names this app's own buttons and sections as they are after wave 14: ☰ Library,
  the Classic+ | Tabs | Spotlight switch, the game page's sections (Components, Game Overrides with its ReShade card,
  Neural Rendering, DLSS / Streamline, Driver Settings, Management, Extras), Available Mods and Shaders & Addons on the
  top bar, NVIDIA settings…, Copy launch profile, Repair after move, Management › Change install folder / Remove from
  RHI / Copy Report; a Settings place is the full path on the Settings page (e.g. Settings › Accounts & Data › GitHub
  token, Settings › Components › ReLimiter and OptiScaler, Settings › Tools & Maintenance › Folders and logs), checked by
  `SettingsPathsTests`. The Portuguese guide uses the labels the Portuguese interface shows (Estável, Desenvolvimento,
  Legado, Sem add-ons; Super-resolução, Reconstrução de raios, …). Left out or said the Linux way: upstream's NVIDIA
  driver profile and Admin Mode (Linux sets driver options as launch options), Windows HDR (Linux: the HDR mode,
  Gamescope or native Wayland), the global Vulkan layer in ProgramData (each Vulkan game has its own), the system
  tray's jump list, VSync/ReBAR, dgVoodoo2 and DXVK (Proton's).
- **Message of the day links** (2.9.0): Markdown `[text](url)` links and bare web addresses in the message are
  clickable, opened by the desktop opener (`MotdText`, `MotdView`). Only absolute http/https links without credentials
  become links; any other target (file:, javascript:, relative) shows as its text only. Upstream renders the whole
  message as Markdown; Linux keeps the message plain text (no emphasis, lists or headings) and only adds the links,
  and keeps single line breaks as upstream does.
- **What's New** (2.9.2): a version list down the left with a small search box above it, an arrow that hides both to
  widen the notes, and + / − for the text size (10–20), both remembered (settings `WhatsNewNavHidden`,
  `WhatsNewFontSize`). The search narrows the list to the versions that mention the text, shows each one's hit count
  and every matching line under its `###` heading, capped at 400 lines (upstream's `MatchingLines`); Esc clears it,
  Enter searches at once, otherwise 250 ms after typing stops. Linux: the notes are this project's CHANGELOG.md, one
  entry per `##` section (a wave or release, the list shows the heading up to its dash or colon), and the text above
  the first section is shown above the newest one, as upstream's preamble; no controller focus behaviour.
- **Support the Mod Authors: Ko-fi and Patreon** (2.9.2): the manifest's `patreonUrls` is read (added to the manifest
  document beside `donationUrls`); an author gets a Ko-fi button and a Patreon button, Ko-fi first, and one Patreon
  button when the donation link is a Patreon already (RoseTheFlower). An author with only a Patreon is listed with it.
  Links go through the same https-only filter as the donation links (a bad Patreon link is left out, the author keeps
  Ko-fi). "Patreon" now labels patreon.com links (it was the host). Pinned with upstream 2.9.4's manifest entries
  (Lazorr, SammiLucia, RoseTheFlower). The dialog keeps its one-column list (upstream: two cards across).
- **Store badge opens the Steam Community page** (2.8.9): a left click on the game header's store badge opens
  `steamcommunity.com/app/<id>` through the desktop opener, with the hand cursor and a tooltip line saying so. The id
  is the manifest's `steamAppIdOverrides` first, then the Steam library's app id, as upstream; upstream's third source
  (PCGamingWiki's central data) is not kept on Linux, so a non-Steam game the manifest doesn't map has no link.
- **Greyed names mean no ReShade** (2.8.9): a library name is greyed when ReShade isn't installed for that game (an RHI
  ReShade record, or a ReShade.ini beside the confirmed game: the Installed filter's ReShade) and the card's tooltip says
  so. The fact is worked out off the UI thread with the other library facts (after a scan and after every operation);
  until it is known the name is not greyed. Upstream's running-game green background is not ported here.
- **Author badge "RenoDX: Marat"** (2.8.9): the RenoDX and Luma rows' credit reads "RenoDX: Marat" / "Luma: Pumbo"
  instead of "by Marat" (another credited row would use its own name).
- **A game added by hand opens straight away** (2.9.0): after Add game (or dropping its exe, which opens Add game), the
  game is selected; the search box, the active saved filter and the filter tab are cleared only when they would hide it,
  in that order. Before, Add game always reset the filter tab to All and saved that. The custom game folders' review
  (several games at once) keeps its own behaviour.
- **HDR / RES tooltips** (2.8.9): hovering the HDR mode list and the "Change resolution while playing" switch says
  whether each is on for the game ("HDR on launch: On, Gamescope (set for this game)…"). Linux keeps both per game only
  (there is no global HDR or resolution setting), so upstream's "following Settings › Display & HDR" never applies;
  the resolution tooltip keeps the existing explanation (Gamescope included) in the middle.
- **Quieter Favourite** (2.8.9): the header's Favourite button reads "★ Favourited" in amber once on, with the same
  quiet border as the buttons beside it, and upstream's two tooltips. Colours are App.axaml brushes
  (`RhiFavouriteBrush`, `RhiLibraryNameBrush`, `RhiLibraryNameDimBrush`) for the colour-theme lane.

### Game settings ⚙ (2.9.4) — Block Steam updates (#290) and Remove from RHI (#293)

Upstream 2.9.4 puts "Block Steam updates" in the Game settings cog beside a Steam game's title (its 2.9.4 source is
not published at the tag; the cog's layout follows 2.9.3's `DetailLayoutHost.GameSettings`: a title, "Settings … that
apply to this game only", one row each with a label, a one-line description and the control on the right). Ported as
a ⚙ button beside the title in the game header, opening a panel (an Avalonia flyout) with the Block Steam updates
switch (On/Off; a refused change, e.g. while Steam updates the game, springs back and the status line says why).
The header actions "Block Steam updates" / "Allow Steam updates" beside Favourite / Hide are gone. The ⚙ shows when a
row applies; a game added by hand has none (it keeps Remove manual game in the header).
Remove from RHI: upstream's Classic+ keeps it in the **Management** section (`DetailPanelBuilder.Overrides.Dxvk.cs`
`BuildManagementSection`, the non-Tabs branch, beside Change install folder, Reset install folder, Reset Overrides and
Copy Report) — Management is not Tabs-only. Linux has no Management section yet, so until it is ported Remove from RHI
is the second row of the ⚙ panel (a red "Remove from RHI…" button that closes the panel and asks with the existing
confirmation and uninstall offer), rather than staying a header action beside Favourite / Hide, which upstream never
had. Upstream 2.9.3's RHI overlay row came with lane overlay (#315, first in Overlay and display); its Display modes row came
with #311 (lane display-modes).

### #317 follow-up — a DLSS5 Tool install brings the game's DLSS to the newest

Upstream's DLSS5 Tool install (and DLSS5 Tool + DX11 Bridge) also deploys the newest DLSS SR/RR/FG (and NR) DLLs with
`.original` sentinels and records them as DLSS5 Tool's shared files, restoring them on removal. Linux: after the add-on
is in place, the install asks the DLSS / Streamline section's own swap service (`LinuxDlssDefaultsService
.ApplyNewestDlssAsync`: Quick Apply with SR/RR/FG set to the section's "Latest"; the shell's instance, with its Update
History), so DLSS5 Tool never owns those files: the swapped files keep `.original` backups that the DLSS section's
Restore puts back, each swap is a DLSS Update History entry, the writes are the section's journaled transactional
swaps, the ownership exclusions hold (OptiScaler, a Neural Rendering owner, ShortFuse / DLSS5 Feeder Full stacks), DLSS
1.x is never replaced, and a running game is left for later. The install's message names the families changed ("SR,
FG"). Deviations: only DLSS files the game already has are upgraded (the DLSS section never invents a target; upstream
places missing ones); Streamline and the NR DLL are not part of this step (the NR DLL stays DLSS5 Tool's own rule);
removing DLSS5 Tool leaves the upgraded DLSS files (restore them in the DLSS section), where upstream restores them;
a game whose update inclusion leaves DLSS out (#178) keeps its DLSS files, as Follow newest does (taken as the
"pinned choice" the DLSS section respects; "hidden" versions are respected by using the section's "Latest"); a failure
of this step never fails the install. The DLSS5 Tool row's note now says the install does this, instead of "for the
newest DLSS use the DLSS section".

## Parity notes (upstream 2.8.9–2.9.4, lane display-modes)

### #311 — Display modes (Monitor / TV / Custom per game) (2.9.3)

Ported from upstream's 2.9.4 end state (`0d9b39f`, `0002440`, `5f409de`, `0e75521`; no later change to the feature).

- **What carries through.** Settings › Display & HDR › Display modes: Show on game pages (Off / On, off by default), the
  modes (Monitor and TV to start, up to six; Edit… / Rename / Move up / Move down / Delete; Add mode; names up to 24
  characters, "Custom" reserved, no duplicates) and Switch all games (a mode, or Off last). A mode's Edit… lists the
  items in upstream's groups and order; a value applies to every game switched to that mode, and anything set in any
  mode is swapped by every game. The switch: one button per mode beside the HDR and resolution rows (the game's own
  highlighted; clicking it again turns the mode off), one "Display mode: …" button with a menu above four modes, and a
  ⚙ with the game's display mode settings (current mode; Custom mode: create, tick what it changes and set values,
  delete). The game menu has a Display mode submenu under Add to collection (Off, the modes, Display mode settings…),
  and the game's ⚙ beside the title a Display modes row (Choose…). Upstream's rules: switching remembers a game's values
  from before modes when it leaves Off; a mode without a value gives the normal value (the global setting, else the
  value from before modes) and never inherits the previous mode's; Off writes the normal values; a game that is running
  is refused ("Close … first"); Switch all skips hidden and running games; deleting a mode turns its games off.
- **The swap on Linux.** RenoDX peak / game / UI brightness: every `[renodx-preset*]` section of ReShade.ini, both
  spellings (`toneMapPeakNits` / `ToneMapPeakNits`) as upstream's Beta 3 fix. ReShade preset (`PresetPath`), overlay and
  screenshot keys and `GamepadNavigation`: ReShade.ini (keys into every `ReShade*.ini`). ReLimiter `target_fps` /
  `osd_toggle_key`: relimiter.ini beside the add-on and RE Framework's `_storage_` copy (0 removes `target_fps`, as
  ReLimiter's Apply to all does). Display Commander `fps_limit`: DisplayCommander.ini. A missing ini is "no value",
  not 0. The NVIDIA driver FPS limit maps to the per-game FPS limit (#310: `DXVK_FRAME_RATE` / `VKD3D_FRAME_RATE`;
  Follow global = no limit of its own; the list is upstream's driver caps plus #310's VRR presets). DLSS frame
  generation (Off, 2x–6x, Dynamic), the SR / RR presets and render scales: the game's NVIDIA settings (#211,
  dxvk-nvapi launch variables).
  Windows HDR on launch: the game's HDR launch mode (Off / Gamescope / Native Wayland, #250/#251); resolution on launch:
  the resolution switch (#191; Off, On with the game's size, or a size).
- **Linux deviations.** RTX HDR peak brightness is not offered: RTX HDR is a Windows driver feature with no Wine/Proton
  equivalent. The HDR display choice is not offered: RHI does not choose which display gets HDR (gamescope and the
  Wayland session decide). Per-mode launch arguments are not ported yet: Linux has no per-game launch arguments to
  replace (a direct launch runs the stored launch command; store clients take their own launch options), and appending
  arguments to an arbitrary launch command is not safe; owner decision on #311. Upstream treats HDR and resolution as
  launch-time values that the HDR / RES buttons show; on Linux a switch writes them into the game's launch settings in
  the library file (as the page's own HDR and resolution rows do), so the page, the launch and the copied launch options
  all show the mode's value, and Off puts back the game's own, size included. Only components RHI installed are written
  (a ReShade, ReLimiter, Display Commander or RenoDX the user installed is left alone, as the INI ⚙ and the
  "write to all" buttons do); an item that cannot be used for a game is skipped and the ⚙ says why. The FPS limit and
  NVIDIA items need what the page needs for them (a launcher that takes variables; an NVIDIA GPU). Every ini change is
  one journaled write on the owning component's record (RenoDX, ReShade, ReLimiter or Display Commander): a crash
  before the record is saved puts the file back. A value the game already has is not written again (upstream rewrites
  it; the file ends the same).
- **Upstream's keep rule.** While a game is in a mode, ReShade / RenoDX / ReLimiter / Display Commander installs and
  updates (every install and update path goes through one hook) and the Settings "write to all games" buttons (peak
  brightness, ReShade settings, ReLimiter settings, INI deploys) read the game's swapped values first and write them
  back afterwards; a fresh ini (ReLimiter installed while in a mode) gets the mode's value.
- **Store.** `~/.config/rhi-linux/display-modes.json` (atomic JSON store; an unreadable file is set aside and never
  saved over): the on/off switch, the modes and each game's state by its library key. Upstream keeps them in
  settings.json. The ReShade.ini "keep updated" lock that upstream checks for global values has no Linux counterpart.
- **Page layouts** (merged with lane layouts-a, #303/#304). Upstream 2.9.3/2.9.4 puts the switch beside the HDR and
  resolution buttons in Classic+, Tabs and Spotlight. Classic+: the Game Overrides section, the row under the
  resolution row. Tabs: the game header, after HDR on launch and the resolution switch. The switch is one reusable view
  (`DisplayModeSwitchView`, attached with `MainWindow.AttachDisplayModeSwitch`; the window's hosts are
  `MainWindow.SwitchHosts`) over `DisplayModesPresenter`; Spotlight (#305) hosts it the same way. Remove from RHI left
  the game's ⚙ for Management (#304), so the ⚙'s Display modes row shows while display modes are on, or in a ⚙ that
  shows anyway (Block Steam updates); with modes off a game without a Steam manifest has no ⚙.

## Parity notes (upstream 2.8.9–2.9.4, lane layouts-a)

### #303 — Shared top bar and Classic+ (2.9.0)

- **Top bar, every layout** (upstream `MainWindow.TabsChrome.BuildTabsTopBar`). Left: the brand, then Available Mods (opens the new mods first while the green **New** tag shows, else the whole list, as upstream) and Shaders & Addons (a menu: Global Shaders, Global Addons; Linux opens the global set dialog on that tab). Right: "Checked … ago" (upstream's `Ago`: just now / 18m ago / 2h 5m ago / 3d ago, ticking every 30 s), Refresh as an icon, Update All, the layout switch, Help and Settings as an icon (lit while Settings is open). Upstream's names and order. The Help menu has upstream's entries and groups: Quick Start, Guide, Discord | RenoDX Wiki, Luma Wiki, RHI GitHub, ReLimiter GitHub | Patch notes, Message of the day, Update log, About, Donate (`TopBarPresenter.HelpMenu`, pinned in `LayoutsTests`). **Linux addition:** "RHI Linux GitHub" (this port's repository) sits before "RHI GitHub" in the links group: bugs in this port are reported there, not upstream. Moved there from the old toolbar: Quick start, Links, MOTD, Updates and Donate. Batch DLSS left the toolbar (Settings › DLSS / Streamline › Batch deploy, #296); Add game is the green + beside the search box (upstream). The old Compact view toggle and Settings' View mode row are gone (the switch replaced them, as upstream's removed views); a saved Compact view opens Classic+.
- **Layout switch** (`GameLayoutPresenter`, setting `MainLayout`, upstream's values `Classic` / `Tabs` / `Spotlight`; unknown values open Classic+). Classic+ is the default. **Spotlight is a disabled placeholder** ("Spotlight comes in a later update of RHI Linux.") until the layouts-b lane (#305) sets `GameLayoutPresenter.SpotlightAvailable`; a saved Spotlight choice opens Classic+ meanwhile and is kept.
- **Update All count.** Upstream counts the games whose cards show an update; RHI Linux checks a game's components when its page opens (and Update All checks everything), so the count is the games RHI has seen an update for this session (each analysis, `TopBarPresenter.NoteGame`), hidden games left out, and starts again after Update All. Linux deviation: the button never says "All up to date", because RHI Linux has not checked games you have not opened; it says "Update All" with no count instead. Owner decision below.
- **Game list (Classic+ and Tabs).** Upstream 2.9.0's sidebar: the search box with the green + (Manually add a game), All | Installed | Favourites | Hidden as one segmented switch (upstream's order; it was All, Favourites, Installed), your collections under it (#300), and a **Filters** button beside the counts that shows the Unreal, Unity, Other, RenoDX and Luma filters ("Filters (1)" while one is on). Linux deviations: Linux's library filter is one mode at a time, so an engine / mod filter replaces the main filter (no segment is lit while one is on) instead of narrowing it; the saved search chips (#193) stay under the collections, always visible, where upstream keeps them behind Filters (the chip that saves a search is upstream's second +). The "LIBRARY" caption left the counts row.
- **Dark navy look** (upstream 2.9.0 "Tooltips everywhere", "Every other pop-up"): the top bar, the game list, tooltips, the top bar's menus and every dialog and ⚙ window use upstream's mockup A navy (`RhiNavy…Brush`, 32 theme keys; every colour themes like the rest). The Classic+ game page keeps its look, as upstream (only Tabs restyles the page).
- Patch notes (version list and search) were done by #309 (ui-settings); Help › Patch notes opens them.

### #304 — Tabs layout and Classic+'s sections (2.9.0)

- **Sections.** The game page now has upstream's seven sections with upstream's names, in Classic+'s default order: Components, Game Overrides, Neural Rendering, DLSS / Streamline, Driver Settings, Management, Extras (`DetailSectionLayoutStore.DefaultSectionOrder`). Where the Linux page's content went: Launch / Game became **Game Overrides** (the launch facts and the per-game overrides: forced API, Luma mode, HDR, resolution) and took the ReShade profile's ReShade rows as upstream's **ReShade** card (channel, legacy version, custom DLL, the manifest note, DLL names, D3DCompiler 47, quick packages); the rest of the ReShade profile section (the recommended method and Check…, Feeder consumer, NR versions, NR DLL, Cost Scaler, Foveated, Launchpad) became **Neural Rendering**; the FPS limit (#310) left DLSS / Streamline for **Driver Settings**, with a line saying where the Linux equivalents are; **Management** is new. NVIDIA settings… (the DLSS presets and render scale, upstream's DLSS / Streamline contents) stays in DLSS / Streamline. A saved order is kept (the old ReShade profile section's place goes to Neural Rendering; a new section goes after the nearest one upstream's order puts before it); an order never dragged (the old default) opens in upstream's order.
- **Tabs** (upstream `DetailLayoutHost`, mockup A tokens from `docs/layouts-plan-2.9.0.md`). Header: the name in large type with the favourite star (amber, `RhiFavouriteBrush`), Hide and the Game settings ⚙; quiet tags (store, runner, graphics API, engine, mod author); the install path with Open folder and Open prefix; the game's links (Nexus Mods page and #183's web pages); a large ▶ Launch with its menu (executable and launch command → Edit game, Copy launch profile, Create shortcut); HDR on launch (the HDR mode) and the resolution switch. Tab strip in upstream's fixed order: Overview, Game Overrides, Extras, DLSS / Streamline, Driver Settings, Neural Rendering, Management (`GamePageSections.TabOrder`), separate from Classic+'s drag order. RHI remembers the tab (`DetailSelectedTab`). Overview: each component as a card (the Components rows reshaped, so every button keeps its rules, as upstream copies its rows) and an **At a glance** tile for every other tab with its summary; a tile opens its tab. Management shows tiles with a line each (upstream's Tabs tiles); Classic+ shows the same actions in one row. Section headers (≡, title, arrow) are hidden in Tabs and nothing is collapsed. Switching layout or tab only changes what shows; nothing is rebuilt (upstream's rule).
- **The ⚙ on the page.** In Tabs a component ⚙ opens on the page under the component cards (Extras ⚙s under Extras) instead of in a window; the same ⚙ again, its Close or ✕ closes it (`CogHostWindow`: the window's content moves onto the page and its Opened / Closed events still run). Classic+ keeps the window, as upstream. Linux deviation: under the cards, not directly under the clicked card (the cards flow in a grid).
- Linux deviations: Config folder becomes Open prefix (the game's configuration lives in its Wine prefix); the Launch menu has Edit game (exe, arguments and launch command), Copy launch profile and Create shortcut; HDR on launch is the HDR mode dropdown (Linux has HDR modes, not an on/off Windows switch).
- Linux sections with no upstream counterpart: none left as their own section. The Linux-only rows went where they fit best: D3DCompiler 47 and the ReShade.ini quick packages in Game Overrides' ReShade card (they are ReShade's), Feeder consumer in Neural Rendering (it is the Feeder's), the launch facts (launcher, prefix, executable, API evidence) at the top of Game Overrides.

### Management (upstream 2.9.0 `BuildManagementSection`)

- Upstream's Classic+ order: Change install folder, Reset install folder, Remove from RHI, Reset Overrides, Copy Report; Tabs' tiles: Change install folder, Reset Overrides, Copy Report, Reset install folder (detected games only), Remove from RHI. Upstream's tooltips and tile lines.
- **Change install folder** opens Edit game (folders, executable and launch command); a changed folder offers the #293 install move. **Reset install folder** is upstream's: only for a detected game whose folders you changed (greyed with the reason otherwise), it restores the detected folder and offers to move the installs (#293's `ResetSelectedGameEditAsync`). **Remove from RHI** works for every game: a detected game goes on the removed list (#293), a game you added is removed (its entry); it left the Game settings ⚙, where Block Steam updates stays (upstream 2.9.4), and the header's Remove manual entry button. **Copy Report** is the card menu's Copy game report.
- **Reset Overrides** (upstream `ResetAction`): asks first, then puts back the forced graphics API, Luma mode, DLL names (#196 Reset DLL names, which renames installed files through its own journaled path), the Update All inclusion (#178) and the NVIDIA settings (DLSS presets, render scale, frame generation; #211); the status line says what was reset. HDR and resolution on launch stayed, as in upstream before 2.9.6.10; since #346 (lane library) they are reset too. Linux deviations: no name / wiki match, shader / add-on modes, bitness, DXVK or launch exe / arguments to reset (Linux keeps those as Edit game's choices, cleared by Reset install folder, or has no per-game override for them); the ReShade channel is the ReShade card's, applied with its Apply, so it is not reinstalled here.

### #306 — Interface size, top bar and game list sizes (2.9.0–2.9.3)

- Interface size 50–200% in 5% steps (`InterfaceSize`, settings `UiScale`), in Settings › General › Windows and with Ctrl + mouse wheel anywhere in the window (one step; a dragged size between steps goes to the next one, as upstream); the status bar says "Interface size N%". The window's content is laid out at window size ÷ size and scaled (Avalonia `LayoutTransformControl`; upstream scales a Canvas child), so the narrow-window rules follow the size.
- Top bar size and Game list size (`TopBarScale`, `GameListScale`), in the same card and by dragging the top bar's bottom edge or the game list's right edge (the list's width follows, 300 px at 100%; the page keeps 360 px); double-click an edge to reset. Saved on their own, so a Settings save keeps them.
- Linux deviations: Settings, the ⚙ windows and other dialogs keep the normal size (upstream's Settings is a page inside the scaled window; here they are windows, like upstream's pop-ups, which keep the Windows size). The rows sit at the top of Settings › General › Windows (upstream: under Start with Windows, which Linux does not have).

### Smaller items

- **ASI Loader ⚙** (#297 owner decision): upstream's empty ⚙ ("This component has no settings."), between Install and Remove.
- **Colour picker** (#301 owner decision): `Avalonia.Controls.ColorPicker` 12.1.2 (the repo's Avalonia version; lock files updated). Each Custom colour has a picker beside its hex box; a drag is applied and saved once the picker has been still for 250 ms (upstream applies without logging while dragging).
- **Favourite amber** (`RhiFavouriteBrush`, tint and border too): upstream's FavLook colours. Upstream maps them through its theme mapper like every colour, so they follow the theme's Warning colour; they stay #F0C35A in every built-in theme whose Warning is the default amber (Default, OLED Black, Midnight Blue, Forest, Slate) and change in Ember, Kiro, High Contrast and Colour-blind Friendly, whose Warning differs (pinned in `ColourThemeTests`).
- **No literal colours in code-built views**: the OptiScaler custom builds trust warning and status line, OptiScaler All Settings' error line (style classes `warningText` / `errorText`) and the theme swatch's outline (`RhiSwatchBorderBrush`). `ColourThemeTests` now fails on `Color.Parse` / `Color.From…`, `Colors.X`, `Brushes.X` (Transparent excepted) or a hex literal anywhere in RHI.Desktop's C#, the theme palette definitions excepted.

## Parity notes (upstream 2.8.9–2.9.4, lane layouts-c)

These notes supersede three Linux deviations above: layouts-a's Update All count ("never says All up to date") and its
"under the cards, not directly under the clicked card", and display-modes' "Per-mode launch arguments are not ported
yet".

### #304 — Per-game launch arguments (2.9.0, Game Overrides since 2.8.9)

- **Where** (upstream `LaunchArgsOverrides`, Game Overrides' Launch arguments box beside the executable, Reset launch
  options; Tabs' Launch ▾ menu: Executable, Launch arguments..., Create desktop shortcut). Game Overrides has a Launch
  arguments row (Classic+ and the Tabs tab, the same section) with Reset launch options beside the box; the text is
  saved on focus lost, as upstream, and on Enter. Launch ▾ lists Executable: <file> (Linux: opens Edit game, where the
  executable and the launch command are chosen), Launch arguments... (the Game Overrides tab with the box focused), then
  the Linux-only Copy launch profile and Create shortcut. A shortcut launches through RHI, so it gets the arguments too.
- **Storage.** `game-library.json` `LaunchArguments`, by library key (absent while no game has any; trimmed, line breaks
  as spaces, at most 4096 characters, a NUL refused). They follow the game to a new key (older keys, merged duplicates)
  and move with an install-folder move, as the per-game FPS limit (#310) does. Upstream keeps them in settings.json by
  game name.
- **How they reach the game on Linux** (`LaunchArguments`). Upstream passes the text as the Windows command line of the
  exe it starts, or after `steam.exe -applaunch <id>`. RHI Linux splits the text by the Windows rules
  (CommandLineToArgvW: quotes group, `""` and backslashes as the C runtime reads them), so it means what it means on
  Windows, and then:
  - a command RHI built itself (a standalone Wine prefix game: one program call, no launcher in front) gets each
    argument shell-quoted after the program, so `$`, quotes and spaces reach the game as typed (Wine rebuilds the
    Windows command line from them); behind a wrapper (gamescope, HDR) the whole command, arguments included, runs in
    the child shell;
  - a Steam game starts with `steam -applaunch <appid> <args>` (or the Flatpak client's), as upstream; the `steam://`
    link RHI uses when no `steam` program is on PATH cannot carry arguments, so then the row says to put them in Steam's
    launch options (upstream falls back to the link the same way). Without arguments the usual hand-off is unchanged,
    and the hand-off keeps Steam's own working directory either way;
  - a launch command typed in Add game or Edit game is never changed (manual and custom-folder games launch only through
    such a command on Linux); the row says to put the arguments in that command;
  - Heroic, Lutris, a store client's start, a launcher that only opens (the user starts the game there), the Xbox app
    and non-Steam shortcuts are left alone, and the row says where to add them in that launcher (as the HDR profile and
    the FPS limit lines do). Upstream's Epic note (arguments disable the protocol launch) has no Linux counterpart: Epic
    games start through Heroic or Wine here.
- The status line says which arguments a launch passed, or that they were not added and where to put them.
- **Reset launch options** (upstream: clears the launch executable and the arguments). Linux: the arguments, and the
  launch command typed in Edit game for a detected game (its detected command comes back; the rest of the edit stays). A
  game added by hand keeps its command, since it is how RHI starts it. **Management › Reset Overrides** clears the
  arguments too, as upstream's ResetAction does (Linux leaves the launch command to Reset launch options and Reset
  install folder).

### #311 — Display modes swap the launch arguments (2.9.3)

- Upstream's `LaunchArgs` item (Launch group, after Resolution on launch, a text that may be empty: no arguments in that
  mode) is in a mode's Edit… and the game's Custom mode; Set with an empty box saves "none in this mode", Clear "not
  set".
- As the HDR and resolution items do on Linux, a switch writes the mode's arguments into the game's own (the Game
  Overrides box shows them and the launch uses them), remembers the game's own from before modes ("" when it had none)
  and Off puts them back. Upstream keeps the game's own and uses the mode's at launch; the launch ends the same. An edit
  in the box while in a mode is that mode's value until the mode is left.
- Greyed for a game whose arguments RHI does not pass (a typed command, another launcher), with the reason.

### #303 — Update All (N) or All up to date (2.9.0)

- **The check-only pass** (`LinuxUpdateAllService.CheckOnlyAsync`, upstream counts the games whose cards show an
  update): each game Update All covers (hidden games left out, #291) is checked with the same per-component check Update
  All runs first; components the update inclusion leaves out (#178) are skipped, a held update (NR Cost Scaler, No
  Addons) is not one, and nothing is updated, installed or written. A game whose every answer was "could not check"
  keeps what was known. Release lookups go through the app's one HttpClient, so they share the GitHub API cache (ETags,
  the 60 s reuse, joined requests, #244).
- **When.** At start and then every 4 hours, hourly with a GitHub token (#292's cadence, on its own clock), whether or
  not automatic updates are on, and again after Update All or a background pass that updated something. It waits for
  running operations and does not hold the busy gate, so the page stays usable. "Checked … ago" counts it.
- **GitHub's rate limit.** Before each game the pass asks the API cache whether GitHub's advertised limit window is open
  (`RateLimitedNow`) and stops there; the status line and the button's tooltip say how many games were not checked and
  that a GitHub token raises the limit. The count then covers the games checked, and the next pass carries on.
- **The button.** "Update All" with the count while games have updates; "✓ All up to date", disabled, as upstream, once
  every game Update All covers has been checked and none has an update; plain "Update All" while some game is unknown
  (added since, or not reached). A game's own analysis still updates its entry; Update All starts the count again and
  asks for a pass.
- **The game list.** A game with an update has the update colour on its dot and outline (upstream's sidebar dot;
  Spotlight's covers, #305, read the same `GameRowViewModel.HasUpdate`).

### #304 — A component's ⚙ opens right under it in Tabs (2.9.0)

- Upstream's `ShowCogInPlace`: the ⚙ opens right under the row, or the line of Overview cards, whose ⚙ was clicked. The
  cards flow in an `AutoFitPanel`; it now shows the ⚙ across the width right under the line that holds the clicked card,
  and the lines after it move down. A ⚙ in a row of a vertical list at least 400 px wide (Extras) opens right after that
  row, as upstream; anything else at the end of its section, as before. The same ⚙ again, Close or ✕ closes it.
- Linux deviation: when the cards are rebuilt while a ⚙ is open, it stays open under the last line (upstream moves it
  under the rebuilt row, found by the ⚙'s tooltip, or closes it).

## Parity notes (upstream 2.8.9–2.9.4, lane layouts-b)

### #305 — Spotlight (2.9.0–2.9.4; SteamGridDB from 2.9.5 beta)

- **Layout.** Spotlight is the switch's third choice (`GameLayoutPresenter.SpotlightAvailable` is on). The game list becomes a full-width strip above the page (upstream mockup D): the search box and the green +, the Filters icon left of All | Installed | Favourites | Hidden (2.9.2), your collections beside them, the counts and the strip's ⚙; behind Filters the engine / mod filters and the saved searches (#193, where upstream keeps them); then a row of game covers showing the same filtered list as the game list. The strip's ⚙ has upstream's two choices, **Covers below the game page** (the strip mirrored: covers next to the page) and **No background** (page colour), saved as `SpotlightShelfAtBottom` / `SpotlightShelfPlain`.
- **Covers.** The game's own cover, else Steam's `library_600x900`, else its name on a plain tile; a purple outline and **Update** tag while RHI knows of an update for the game (the top bar's count, #303); the selected cover has the accent outline. The mouse wheel and dragging (past 6 px; a plain click still picks the game) scroll them; they centre when they all fit. Drag the strip's edge facing the page to resize them (0.6–2.0 × 120 × 180, `SpotlightCoverScale`); double-click resets.
- **Banner.** The Tabs header (#304) sits in a banner over the game's Steam hero art (any store, when the game is also on Steam) or its own banner, with fades so the text stays readable; a plain banner otherwise. It keeps the art's shape (3840 × 1240) between 340 and 500 px, or the height its bottom edge was dragged to (200–900, `SpotlightHeroHeight`; double-click: automatic). Right-click it for the game menu. The display mode switch (#311) is in the header beside HDR on launch and the resolution switch, as in Tabs.
- **Page.** "What's installed": a tile per component (dot, name, status; ReLimiter and Display Commander share upstream's Frame limiter tile); a click opens the component cards in the side panel. "Tune this game": the At a glance tiles (#304), up to three a row; a click opens that section in the side panel.
- **Side panel.** Slides in from the right over the page (62% of the width, 560–980 px); a click on the dimmed page, ✕ or Esc closes it. It holds a section as Tabs arranges it — the section itself is moved into it while it is open, so every row keeps its rules — the component cards, Screenshots, Achievements (#307), Game settings (the Linux Game settings ⚙'s rows) or Artwork. A component's ⚙ clicked in the panel opens in the panel with a back button to the section (upstream `ShowCogInPanel`); elsewhere it opens as before.
- **Artwork.** The game menu has upstream's **Artwork** submenu in Spotlight: Set custom cover…, Set custom banner…, Browse covers…, Browse banners…, and Use Steam cover / Use Steam banner once a custom one is set. The picked file is copied into RHI's data folder (`~/.local/share/rhi-linux/artwork/custom/`; the user's file is only read; JPEG, PNG, WebP or BMP checked by their first bytes, 32 MB at most). Steam art comes from Steam's CDN, then from the store API's hashed paths (`IStoreBrowseService/GetItems`, no key; pinned real answer in the tests), cached in `~/.cache/rhi-linux/artwork/{appid}/`, downloaded only while Spotlight shows; a miss is remembered for a week. The AppID: the manifest's override, the Steam library's, then PCGamingWiki's data by name with upstream's store-suffix rules (" - Windows", "(PC)", "for Windows", bare " PC", editions, the year PCGamingWiki adds, demos and playtests use the full game's; `StoreNameSuffix`, `PcgwCentralData.TryLookup` steps 6–8, also for the store badge and graphics data). Linux addition: Steam's own library cache (`appcache/librarycache`, native or Flatpak Steam) is used before any download.
- **SteamGridDB** (upstream 853c16f, 2.9.5 beta, pulled into this wave as asked): Spotlight › Artwork shows Cover | Banner, the game's Steam art first (picking it goes back to Steam's), then SteamGridDB's static, safe images page by page (by Steam AppID, else a name search; lists cached a day; thumbnails cached; the full image only when picked). Settings › Accounts & Data › **SteamGridDB API key**: paste a free key (checked with SteamGridDB before it is saved), Get a free API key, Remove. Linux deviations: the key is a 0600 secret file (`~/.config/rhi-linux/steamgriddb_api.txt`, as the GitHub token) and is masked in support bundles; it is sent only to www.steamgriddb.com, never to the image servers; WebP needs no conversion (Avalonia shows it).
- **Screenshots** (upstream 2.9.3, the picture button beside the Game settings ⚙): the game's ReShade screenshots, newest first, 30 at a time; folder from ReShade.ini's `[SCREENSHOT] SavePath` (beside the executable here), else Settings › ReShade › Screenshot folder (per game when that is on), else the game folder; a shared folder shows only files named after the game's executable. Linux: a Windows SavePath is mapped (`Z:\…` to `/…`, `C:\…` to the prefix's drive). Click opens the file in the desktop's viewer; right-click: Open, Set as banner (not for .jxr), Copy to clipboard (the picture and the file), Show in folder (the file manager's ShowItems call, else the folder), **Delete (to the Trash)**: the freedesktop.org Trash specification 1.0 — the home trash, or on another drive that drive's `.Trash/$uid` (sticky) or `.Trash-$uid`, with its `.trashinfo`; never copied across drives, never deleted outright. HDR .jxr files show their type instead of a picture (no decoder).
- Linux deviations: the hero holds the Linux Tabs header (Open prefix for Config folder, the HDR mode dropdown, #304's notes); Game settings is the Linux ⚙'s rows (Block Steam updates, display modes, and since lane overlay the RHI overlay row, #315); the side panel is not a WinUI pane transition but a short slide and fade.
- Download policies (docs/download-trust.md): `SteamArtwork`, `SteamWebApi`, `SteamGridDbApi`, `SteamGridDbImages`.

### #307 — Steam achievements (2.9.2 / 2.9.3)

- Settings › **Achievements** (a section of its own, before Tools & Maintenance, upstream's place): **Steam** (off by default) and **Show hidden**; saved at once.
- Spotlight shows the selected Steam game's achievements: a strip under Launch (progress "12 of 20 · 60%", the latest unlock with its date, the five newest with their icons); a click opens the full list in the side panel — unlocked first, newest first, with the date; locked in the game's order; rarity from Steam's public, keyless `GetGlobalAchievementPercentagesForApp` (upstream's call; one request a day, cached, an older copy offline); icons; search; locked hidden ones masked ("Hidden achievement") until Show hidden. While shown, Steam's files are checked every 5 s and the strip and list refresh after a new unlock (upstream's live refresh).
- Linux: read from `appcache/stats/UserGameStatsSchema_<appid>.bin` and `UserGameStats_<account>_<appid>.bin` (binary KeyValues, upstream's reader) under native Steam (`~/.local/share/Steam`, `~/.steam/steam`, `~/.steam/root`) or Flatpak Steam (`~/.var/app/com.valvesoftware.Steam/…`), whichever has the game's schema (the newest). The account and Steam's language come from `registry.vdf` (upstream: the Windows registry), else `config/loginusers.vdf`'s most recent user. Icons from Steam's library cache when it has them, else Steam's CDN. Steam games only; Xbox / Game Pass achievements are not applicable (#313). Tests pin a real schema (The Jackbox Party Pack 2), a stats file in Steam's layout and Steam's real percentages answer.

### #308 — Controller support in Spotlight (2.9.0 / 2.9.2)

- Upstream's button map: D-pad / left stick move, A select, B back (menu, the ⚙ in the panel, the panel, then the covers), Y Launch, X game menu, LB / RB previous / next game (in the side panel: the section), LT / RT ten games back / on (held: repeats), View Filters, Menu Settings, left stick click All / Installed / Favourites, **right stick click: the next collection**, then all games again, otherwise back to the selected cover (upstream's Home; w14 controller fixes below), right stick scrolls. Upstream's repeat timings; a button held when RHI becomes active does nothing until released. Movement goes row by row (straight up / down first) with a blue focus ring; on the covers the focus is the selection. Open menus and drop-downs get the arrow, Enter and Esc keys. The footer shows contextual hints in the pad's names (Xbox letters, PlayStation shapes).
- Active only while Spotlight shows, an RHI window is the active one (the main window, Settings or an RHI dialog) and Settings › General › Windows › **Controller support** is on (default on, upstream's).
- Linux: SDL2's game controller API through Silk.NET.SDL 2.23.0 (NuGet, maintained; carries its own SDL2; lock files updated) instead of XInput and upstream's own HID readers. It covers Xbox-style pads, DualShock 4 / DualSense / DualSense Edge over USB or Bluetooth (SDL's HIDAPI drivers) and the Steam Controller (SDL's HIDAPI driver, or the virtual pad Steam Input makes). **When Steam runs, Steam Input may take the controller** (it grabs the hidraw device and offers its own virtual pad): leave Steam Input on for RHI in Steam › Settings › Controller (its "Desktop layout" off), or add RHI to Steam as a non-Steam game so Steam gives it the controller; the virtual pad works the same in RHI. Without SDL (an unusual system) the controller is simply off and the reason is logged once.
- **Back to RHI after a game**: once a game started from RHI has run and closed (the running probe; Steam / Lutris / Heroic hand-offs included, the game must appear within 3 minutes), RHI asks to come to the front, as upstream. Wayland limit: the compositor decides (focus stealing prevention); GNOME and KDE usually only flag RHI as needing attention, X11 raises it.
- **w14 controller fixes** (the owner's Xbox Elite Series 2 test): the **right stick click** is now upstream 2.9.4's full Home — on the covers with collections and no panel open, the next collection (after the last one, the All games filter); otherwise, from anywhere, back to the selected game's cover (the ⚙ and the side panel close, Settings closes). The **left stick click** is upstream's cycle exactly: All → Installed → Favourites → All (Hidden and the engine filters are not in it; from a collection the first press goes to All). The **controller reaches whichever RHI window is active**, and nothing while another app is: the main window, **Settings** (a window here, upstream a page) and RHI's other dialog windows (⚙ dialogs, confirmations; upstream's popups). In Settings, Menu and B close it, back to the main window's selected cover; LB / RB jump between sections (stopping at the ends); opened with the controller it starts on the section list; the D-pad moves row by row; a drop-down opens on its current choice, A picks, B closes it unchanged; the right stick scrolls. In a dialog the D-pad moves, A presses, B closes (as Cancel). **Linux addition:** on the covers the right stick's left / right also scrolls the shelf sideways (the same dead zone and speed as up / down; upstream scrolls up / down only).
- **The controller takes control back after the mouse** (upstream MainWindow.Controller.Pointer): using the mouse hides the hints; the next controller input takes control back straight away — a see-through layer over the window stops a resting pointer hovering (and opening tooltips), and the focus goes back to what the controller last focused when it is still there, otherwise the selected cover (the side panel's first control while it is open; Settings' section list). The cause of the owner's "the pad stops until I switch layouts": Avalonia raises `Activated` before `IsActive` turns true, so the old start / stop check there stopped the controller after any switch away and back (a dialog, Settings, a popup opened with the mouse). The poll now keeps running while Spotlight and the setting are on, and checks every time which RHI window is active (polled slowly while none is, as upstream).
- **Xbox Elite Series 2**: SDL maps it as a standard Xbox controller (Xbox names in the hints). Only upstream's 14 XInput buttons are read: the back paddles (SDL's Paddle1–4, extra buttons), the Share / Misc1 button, the Guide button and a PlayStation touchpad click do nothing, as upstream. A paddle the controller itself maps to A, B, … (an Elite profile) arrives as that button and works as it.

## Parity notes (upstream 2.8.9–2.9.4, lane launcher-options)

### #318 — Launch arguments into the launcher's own launch options (a Linux addition)

Upstream passes per-game launch arguments only on its own launches (2.9.0+ `LaunchArgsOverrides`, see lane layouts-c
above); it has no counterpart for this. On Linux many games are started from Steam, Lutris or Heroic rather than from
RHI, so the owner asked for a button that puts the arguments where those launchers read them (2026-11-17).

- **Where.** Game Overrides › Launch arguments: a button beside Reset launch options, shown for a game whose launcher
  RHI writes to once the game has arguments (or a launcher copy): **Add to Steam launch options**, **Add to Lutris
  arguments**, **Add to Heroic game arguments** (each launcher's own name for the setting), then **Remove from …**. The
  Tabs Launch ▾ menu has the same entry after Launch arguments.... A second line under the box shows the launcher's
  copy ("Also in Steam launch options: …"), or that RHI is waiting for the launcher to close.
- **The files** (`RHI.Platform.Linux.Launch.LauncherOptions`):
  - Steam: `<steam>/userdata/<account>/config/localconfig.vdf`, `UserLocalConfigStore › Software › Valve › Steam ›
    apps › <appid> › LaunchOptions` (WebStorage's own `apps` block is never touched). The Steam the game's launch uses
    (Flatpak Steam for `flatpak run com.valvesoftware.Steam`, else native); every account that lists the app, else
    `config/loginusers.vdf`'s MostRecent account, else the only account. The value is edited in place (only its quoted
    token, or one added or removed line; bytes as bytes, values UTF-8, backslashes and quotes escaped as Steam escapes
    them); a game the file does not list yet gets its block.
  - Lutris: the game's own `games/<slug>-<id>.yml` (native or Flatpak folders; the slug from `lutris:rungame/<slug>`,
    `pga.db` for the stem; two entries with one slug: none is guessed), top-level `game: args:` only (an installer
    `script:` repeats it), written as one single-quoted YAML line where PyYAML's sorted keys put a new one. A game
    started through a store client's entry in a launcher's prefix is not offered (the entry starts the client).
  - Heroic: `GamesConfig/<appName>.json` (native or Flatpak), `<appName> › launcherArgs`, checked against Heroic v2.22.4
    (tag commit `5b0c5ac`: `src/backend/game_config.ts`, `src/common/types.ts`, the GOG / sideload / Legendary launches
    that split it with `shlex`), written as Heroic does (`JSON.stringify(config, null, 2)`). Without the file (the game's
    settings never saved in Heroic) the row says to open them in Heroic once.
  - Bottles, itch, a store client in a prefix, the Xbox app, non-Steam shortcuts and a command typed in Edit game keep
    layouts-c's "add them in …" line.
- **The text.** RHI's arguments (Windows rules, `LaunchArguments.Split`) become one POSIX shell line, each word quoted
  only when it needs it (`%` included, so Steam never substitutes an argument). The user's options are kept: for Steam
  RHI's part goes right after the first `%command%` (`gamemoderun %command% -dx11`, `VAR=1 %command% -dx11 | tee log`),
  otherwise at the end; arguments already there as whole words are not added again (RHI then adds nothing).
- **The record** (`~/.config/rhi-linux/launcher-options.json`, atomic JSON store, by library key): per file the options
  before (or "no such key"), exactly what RHI wrote and exactly the part RHI added; the arguments it came from; the
  journaled write that made it (its commit point).
- **Removal** (Remove from …, Reset launch options, Management › Reset Overrides, a cleared box): when the launcher still
  holds what RHI wrote, the original options come back (the file byte for byte for Steam and Heroic; Lutris' own line
  folding is not kept); when the user changed them since, only RHI's part is taken out; when that part is gone too, the
  options are left as they are.
- **Updates.** An edit of the box and a display mode switch (#311: a switch, Off, Switch all) update the launcher's copy
  of a game whose arguments are in it (RHI's previous part out, the new one in); a game without a launcher copy is never
  written to. A mode without arguments takes RHI's part out but keeps the link, so the copy comes back
  with the next arguments (Off, another mode); Reset launch options then drops the link. While the launcher holds the
  game's current arguments, RHI's own Launch passes none (Steam's `-applaunch` would add them twice; Lutris and Heroic
  add their own) and its status line says where they come from; display modes offer the launch arguments item for such
  a game as well.
- **Never while the launcher runs** (`/proc`: `steam`, `lutris` or Python running the `lutris` script, `heroic`; native
  and Flatpak): Steam writes its in-memory copy of localconfig.vdf back when it exits, and Lutris and Heroic save a
  game's whole settings file from what they loaded. RHI changes nothing, says so and makes the change once the launcher
  has closed (checked every 3 s while RHI is open), unless Stop waiting is clicked. The check runs again right before the
  first file is replaced.
- **Journal.** Before a file changes, a byte-exact copy goes to `~/.local/share/rhi-linux/launcher-options/backups/`
  (the newest 40 kept) and an entry naming each file, its SHA-256 before and after and the copy is saved (fsync) in
  `…/launcher-options/journal/`; files are replaced through `AtomicFile.ReplaceUserFile` (temp, fsync, read-back, rename;
  the file keeps its mode). A failure before the record is saved puts the files back. At start an entry whose record was
  never saved has each file that still holds RHI's write put back from its copy; a file the launcher or the user changed
  since is left alone and logged.
- **A new key.** The record follows the game when its library key changes (w14 last fixes): an install folder move and
  Repair after move stage `launcher-options.json` with their commit (an `IGameStateStore`, as display-modes.json), and a
  scan moves a record from the keys the game had before (older builds, merged duplicates, another spelling of its
  folder), so Remove from the new key finds it. A record already under the new key stays, and the older one is kept.
- **Linux deviations / limits.** A Lutris entry is rewritten with RHI's single quoted line, not Lutris' own wrapping
  (Lutris rewrites it its way on its next save).

## Parity notes (upstream 2.9.5–2.9.6.10, lane i18n)

### #328 — Translations: upstream's language files, languages that download themselves, Language in Settings (2.9.6.4–2.9.6.10)

What you get:

- RHI Linux's text uses upstream's translation system: one JSON file per language in upstream's format and layout (`src/RHI.Desktop/Languages/`: `en.json`, `glossary.txt`, `STATUS.md`), with upstream's German, French, Scots, Russian, Simplified Chinese and Brazilian Portuguese.
- **Settings › General › Language and appearance** lists English and every language file by its own name ("Deutsch (22%)" when partial). A pick is saved at once; RHI then offers **Restart now**, which starts it again on Settings › General.
- If you never picked a language, RHI follows the system language. Anything a language doesn't translate shows in English, per string.
- Languages download themselves from GitHub: a new one is listed at once, changes to the one in use show from the next start.
- A file in the data folder's `Languages` folder is used instead of the built-in one, so translators can try their work. Help › Credits names each language's translators (upstream: a Translations card in About).
- `tools/i18n.py` (check, sync, missing, status, import-upstream) and `docs/translating.md` are upstream's, adapted. `LanguageFilesTests` runs the same checks on every file: every key in `en.json`, placeholders as the English, product names from `glossary.txt` kept, `_language`, duplicates.

Keys and translations:

- Where RHI Linux's English is the same string as upstream's, it uses upstream's key (830 keys): upstream's translations apply as they are, pt-BR included, and `tools/i18n.py import-upstream` brings upstream's newer ones in each wave.
- RHI Linux's own text has keys of the form `Code.Key|English` (upstream's `context|English` form, so they never clash with upstream's keys). They stay English in the languages upstream translated; pt-BR keeps RHI Linux's own translation of them, so it still covers every string.
- pt-BR credits upstream's translator (Lagarto) and wizardkof: the Portuguese of RHI Linux's own keys comes from wizardkof's RHI Linux v0.9.23.4-beta.1, the first commit of this fork (`f00fef4d`).
- The code keeps asking for its keys (`T("Ui.Refresh")`, `{DynamicResource …}`); `UiLocalizationService` reads them from the files, so no call site changed. Status messages from RHI.Platform.Linux (no UI dependency, returns English) are translated by `platform|` keys, matched on the Portuguese built into RHI.

A file can't break RHI (download and drop-in alike):

- An entry whose `{0}` placeholders differ from the English is left out (its English shows); blank values count as missing; every translated text is formatted through the formatter that falls back to English, never `string.Format`.
- A download replaces the saved copy only when it has `_language` and at least one translation for a string RHI has; the list is refused whole when any entry isn't a language code, so it never prunes by mistake. A failed or unusable download keeps the last good copy (`docs/download-trust.md`).

Linux deviations:

- The default language comes from the locale as gettext reads it (`LANGUAGE`, then `LC_ALL`, `LC_MESSAGES`, `LANG`; `pt_BR.UTF-8` is `pt-BR`) instead of the Windows display language, with upstream's matching (exact, Chinese by script, the plain language, then any region).
- A saved language is matched the same way when its exact file is missing (`pt-PT` uses `pt-BR`; upstream falls back to the Windows language): on Linux the locale is `de_DE` or `pt_PT`, so family matching is what makes the default work.
- The drop-in folder is `~/.local/share/rhi-linux/Languages` (`$XDG_DATA_HOME`) instead of `%LocalAppData%\RHI\Languages`. Downloads are fetched data, so they live in `~/.cache/rhi-linux/languages` with their ETags, as RHI Linux's other fetched lists.
- The list of languages to download is our repo's `src/RHI.Desktop/Languages/languages.json` on `raw.githubusercontent.com/nonspacial/RHI-Linux-Nonspaced/main`, through its own download policy. Upstream lists them in its manifest's `languages`, but our files differ from upstream's (our own strings).
- A change in Settings already applies to the main window, as RHI Linux always did; text built before it follows after the restart, which Settings offers as upstream. Restart now waits for the language to be saved and for this RHI to close (the single-instance hand-off), and never repeats a `--launch`.
- The pseudo-language for spotting untranslated text is `RHI_PSEUDO_LANGUAGE=1` instead of upstream's unlock file.
- `glossary.txt` adds the Linux names (Wine, Proton, Heroic, Lutris…), and `Name ! Key` lets a key leave a name out where it is a word, not the product: the Settings card "Windows" is the app's windows ("Janelas"), and pt-BR's Xbox package message says "pacote do Xbox".

Not ported here:

- The language picker on upstream's first-run window: RHI Linux has no first-run window yet. #335 brings upstream's one-page welcome and uses `LanguageChoices` for it; until then a first start follows the system language.
- Upstream's GitHub workflow that rewrites `en.json` from the code's `L("…")` calls (RHI Linux's `en.json` is the list itself, and the check runs as tests), and upstream's `LocalizationXaml` tree walk (RHI Linux's AXAML already asks for keys).
- The card's description names sizes, as upstream's; the size rows move into it with #332.

## Parity notes (upstream 2.9.5–2.9.6.10, lane platform)

### #324 — Update checks: one at a time, what a slow one waits for, pulled releases, compressed answers, expired token (2.9.6, 2.9.6.3, 2.9.6.4)

- As upstream, only one update check runs at a time. Update All (manual, the hourly background pass, a deferred game's retry) and the library check pass behind the top bar's count share one gate in `LinuxUpdateAllService`; the later one waits its turn, and a second check pass joins the running one.
- Refresh is RHI-Linux's Check for updates (its tip says "Check for updates and rescan your games", as upstream 2.9.6's Refresh). After the rescan it asks for a check. When a check was already running at the click, it says "Already checking for updates. The status bar shows what it's waiting for." and starts no second one, even if the first ends during the rescan.
- While a check downloads, the status bar says what for, in upstream's words ("Checking for updates: downloading renodx-ue-extended.addon64 (12 of 65 MB)", "… and 2 more"), under the release file's own name, never the asset CDN's. Linux: every payload a check downloads through `TrustedDownload` reports, not only RenoDX add-ons.
- A release its author pulled never moves a game to an older version. When a component's latest release is older than the installed one, Update All, the background pass and the top bar's count leave it as it is, the status bar says so, and Component Updates lists it under "Releases pulled by their authors" with Roll back to … and Keep …. The hold also applies where manual Update All otherwise puts ReShade in again regardless (Stable, No Addons); when its lookup fails there, the game is left as it is (could not check), since the refresh could otherwise put an older release in.
- Linux deviations: Component Updates is Help › Update log (upstream: Updates, bottom right). A pull is listed per component and installed version, since each game keeps its own version. Roll back runs the background pass at once when automatic updates are on; otherwise it says that Update All now puts the older release in. A component's own Update button on its card is the user's choice and is not held.
- GitHub API answers are asked for gzip or Brotli and unpacked before the API cache. Only api.github.com is asked: release files are never touched, so their bytes and SHA-256 checks stay as published. Unchanged releases already cost no request (the ETag cache of #35/#244).
- When GitHub rejects the saved token (401), a pop-up says so once per token ("Your GitHub token has expired", with Make a new token, Open Settings and Later). The token is remembered as a short one-way tag in `github-token-notice.txt`, never the token itself.
- Not ported: upstream's dev demo file; Luma's newest-release-only list request (no Luma code in this lane).

### #326 — What's New starts with what changed since your version (2.9.6)

- As upstream: RHI keeps a copy of the notes it last ran with. On the first start of a newer beta, What's New starts with "Changed since <version>": the lines the earlier copy did not have, under the heading they sit in. Rewordings and split bullets are skipped (upstream's 30% three-word-phrase rule), and the full notes follow below a rule.
- As upstream, the block shows only when the running build is a beta. A full release shows only its notes, even to someone coming from one of its betas (upstream's user decision).
- Linux deviations: the notes are this project's CHANGELOG.md, compared as a whole. What's New opens by itself on the first start after an update, and the status bar says "Updated to RHI <version>." (upstream 2.9.6.3). It does not open after a fresh install, which the first-run welcome (#335) will greet.

### #323 — RHI updates: beta channel, Back to stable, checksum check, quiet update, never downgrade (2.9.5, 2.9.6.3, 2.9.6.10)

- As upstream, Settings › General › Updates has Get beta updates (off by default; turning it on looks for a beta at once; turning it off takes back an offered beta and drops a check answer that was for the other channel; a channel change during a check queues one check for the new channel, so the status never stays on "Checking"), with upstream's help text. Back to stable sits below it while betas are on and this is a beta.
- Update Now shows a small progress window that cannot be closed while it downloads; then RHI reopens and says it was updated. When nothing was installed it says why, with Open GitHub page and Close. The start-up check asks Update Now / Later (upstream's dialog) when this installation can replace itself.
- Every update is checked against GitHub's SHA-256 before anything is put in place. No checksum means no install; a mismatch deletes the download (fail-closed; see `docs/download-trust.md`). A beta user moves to the full release when it is out. Turning betas off never downgrades, and only Back to stable installs an older version, because the user asked.
- Linux deviation: the beta channel is this project's GitHub pre-releases (tags with a `-`, which `.github/workflows/linux-build.yml` already marks `--prerelease`), not a separate repository like RankFTW/rhi-beta. Only the newest release with a file for this kind of installation is offered for Update Now, so a beta published without a `.tar.gz` never hides a newer full release that has one.
- Linux deviation: the checksum is the `digest` GitHub publishes for every release file (checked on v2.9.4, v2.8.8 and v2.8.7.1: every asset carries `sha256:…`). The release's `SHA256SUMS` must agree with it when it lists the file. The workflow now also writes a `SHA256SUMS` for betas (the AppImage only).
- Linux deviation: the AppImage (`$APPIMAGE`) is replaced in place by one rename beside it, so its path and shortcuts stay.
- Linux deviation: the `.tar.gz` folder (marked by a new `rhi-install-kind` file) is extracted beside itself and exchanged with the installation's folder in one atomic step (`renameat2(RENAME_EXCHANGE)`), so a crash sees either the old folder or the new one, both launchable. Its Data folder and `portable.mode` (#321) then come across. RHI's log is held in memory from before the exchange until then, so nothing creates `Data/state/logs` at the new path first; a `Data` already in the new folder is a collision, set aside (kept) as `Data.from-update-<stage>`, never taken for the carry. The stage holding the old folder, and so the original Data, is kept until the carry is confirmed. RHI's start-up (`Main`) finishes a swap a crash cut short, from the exact stage the swap marker names, and deletes this installation's other abandoned stages. A file system that cannot exchange (errno, nothing changed) is an install failure with its reason. Archives holding links or paths outside their folder are refused.
- Linux deviation: an update and the start-up recovery of one installation share a lock (`.rhi-update-<key>.lock` beside it), so a second RHI never touches a running update. A placing failure is reported as an install failure, not a download failure. When the Data folder cannot come across, the new build is still installed, RHI says so and reopens, and the next start moves it.
- Linux deviation: RHI reopens through a small `sh` that waits for the old process to exit, so the new one is not handed over to the old one as a second instance.
- Linux deviation: `.deb`/`.rpm` installs (`/opt/rhi-linux`, marked `package`) are never replaced. They get the notice, a line naming the package manager, and the release page. Builds from source get the notice only.
- Not ported: upstream's installer arguments and Windows elevation (Linux has neither).

### #321 — Data location: user folders or a Data folder beside RHI (2.9.6.6)

- As upstream: Settings › Tools & Maintenance › Data location shows where RHI keeps its settings, logs, caches and downloaded mods, with Open data folder, and moves them either way. The confirmation shows from where, to where and how much, and offers Delete the old folder after moving. When the destination has data, it offers upstream's two choices: Copy current data there (overwrite existing files; files only there are kept), or Switch without copying (use the data already there). A progress window ("Copying 12 of 340…") follows, then RHI restarts in the new place. Nothing the user didn't ask to delete is deleted.
- Linux equivalent: the user folders are the XDG folders (`~/.config/rhi-linux`, `~/.local/share/rhi-linux`, `~/.cache/rhi-linux`, `~/.local/state/rhi-linux`, as before). Self-contained mode keeps the four as `config`, `data`, `cache` and `state` in a `Data` folder beside the AppImage or inside the `.tar.gz` folder, turned on by `portable.mode` there (upstream's own marker name).
- Every RHI path starts from `LinuxPaths.RhiConfig`, `RhiData`, `RhiCache` or `RhiState`, which one resolver in `RhiDataLocation` works out, and a test fails on any other path built from an XDG home plus `rhi-linux`. The XDG homes stay the user's: Steam, Heroic and Lutris are still found there.
- The move is one recorded transaction (`.rhi-data-move.json` beside the app), written before anything changes, and follows five rules:
  - The destination is never changed in place: each destination folder's result is built beside it in an "incoming" folder (with "Copy current data there": its own files, then the current ones over them) and swapped in at the commit by an atomic exchange. Until then both sides stay exactly as they were, and an unfinished move is swapped back at the next start.
  - Nothing is deleted automatically but the move's own incoming folders. The old folders the user chose to delete go only after the next successful start in the new place (the library loaded, shortcut icons moved out first), and only when each is still the folder recorded before the copy (same device and inode); otherwise it is kept and the log says why. A second XDG profile at the next start is therefore never touched.
  - What it does not handle it refuses with the reason: a game running (asked again right before the switch), another RHI open on either side (two RHI windows can share one profile: reproduced in the nested session on 2026-12-15, two processes and two instance files), or a link to a folder anywhere in either tree.
  - The commit is durable: the swapped folders' parents are synced and every swapped-in folder checked (it carries the move's own marker) before `portable.mode` is written or removed, the one atomic step that switches.
  - Recovery acts only on what the record names: its folders are worked out again from its direction, never read as paths, and only folders carrying the move's own marker are touched. An unreadable record is left alone. Every file is checked by content (SHA-256 as copied) and links by their target.
- RHI's instance files and start-up lock are not data and are never copied. The move holds RHI's operation gate from before the copy until the restart, writes the GitHub API cache to disk first, and refuses Play and shortcut launches meanwhile. The free space asked for depends on the choice: none for "Switch without copying".
- The move is refused while any game in the library runs (the running probe Update All uses), because a game's mods may read RHI's files. That is wider than "a game RHI launched" on purpose.
- Shortcut icons now live in a desktop-integration folder (`$XDG_DATA_HOME/icons/rhi-linux-shortcuts`), since shortcuts name their icon by absolute path. RHI's own shortcuts made before this wave are pointed there at start-up (their `Icon=` decoded as the Desktop Entry spec escapes it), before any old data folder can be deleted, so a move never breaks their icon.
- `.deb`/`.rpm` installs keep their data in the user folders (`/opt` belongs to root): the card says so and has no switch.
- Not ported here: the first-run choice (#335); upstream's Program Files and Admin Mode notes (Windows only).

### Known limits (lane platform)

- S4: when writing or removing `portable.mode` fails after the folders were swapped in, the move says it failed while the destination holds the new copy until the next start swaps it back.
- S17-reverse: a move from the Data folder to the user folders under one HOME, finished by a start under another HOME that has its own RHI folders, deletes the Data folder (the data is in the first HOME's user folders).
- S21: the switch's durability rests on syncing the folders' parents; a file system that ignores the sync can lose a just-made switch in a power cut, and RHI then stays on the old place.
- S24: when a shortcut's icon cannot be copied to the stable icon folder, a later "Delete the old folder" can remove the old one, and that shortcut shows RHI's icon.
- S25: an `XDG_DATA_HOME` inside RHI's own Data folder is not refused.

## Parity notes (upstream 2.9.5–2.9.6.10, lane cli)

### #329 — RHI.Cli and its MCP server: scripts and AI agents (2.9.6.6–2.9.6.10)

- **What you get.** `rhi-cli`, shipped beside RHI in the AppImage, the `.tar.gz`, the `.deb` and the `.rpm`, drives the running RHI the way upstream's `RHI.Cli.exe` does: one request, one JSON reply, the same commands, options, error codes and exit codes (0 ok, 1 error, 2 usage, 3 not running, 4 timeout, 5 busy / loading), and replies with upstream's field names, types and nesting (checked against fixtures written from upstream's code, `tests/RHI.Core.Tests/Fixtures/cli-contract`), so upstream's docs and agent skill carry over. RHI does the work through the code its buttons run (the component rows' questions, install and removal steps, Play, Remove from RHI, Edit game, Clear cache), behind the same operation gate (one change at a time; a second gets `busy`, and `ping` says what is running). `--start` starts RHI minimised (`RHI --minimized`) and waits until its game list is ready; `rhi-cli mcp --start` is the stdio MCP server with upstream's 54 tools under upstream's names and schemas; `rhi-cli skill --install` writes the agent skill (`skills/rhi-cli/SKILL.md`, stamped with the version and the command) to `~/.agents/skills` and, when they exist, Claude Code's (`$CLAUDE_CONFIG_DIR` or `~/.claude`), GitHub Copilot's (`~/.copilot`) and Cursor's (`~/.cursor`) skills folders, the same folders upstream uses (home-folder dotfolders on Linux too); `--uninstall` removes only a file whose front matter says `name: rhi-cli`. Settings › General › **RHI.Cli (scripts and agents)** (upstream's Off / On row, under Controller support) is on by default as upstream; Off stops the socket at once, and a request still waiting for RHI's window then never runs.
- **What runs.** `ping`, `describe`, `list`, `status`, `report`; `install` / `uninstall` of upstream's components (reshade, renodx, luma, relimiter, display-commander, optiscaler, re-framework, dof-fix) and Extras (ultimate-asi-loader, hsf, rtx-encore, dlss-enabler, universal-mfg-unlocker, mfg-unlock, 20-30-fg-unlock) under upstream's names, plus RHI Linux's renodx-upgrade and dx9-hdr rows; `neural-rendering` with `--method` (gitc-uplift by default, shortfuse-dlss-tool, dlss5-tool, dlss5-feeder), one method at a time (see the deviations below); `bulk-install` / `bulk-uninstall` (a name that matches no game is one failed entry; the rest still run); `launch` (the Play button's own path: the reply says whether the game started; Play waits while rhi-cli is changing that game's files); `check-updates`, `update <game>`, `update --all` (hidden games left out, as Update All); `dlss versions | status | swap | quick-apply | restore | batch-deploy` (`latest` is the manifest's newest, Streamline's too; every version is checked before any file changes); `shaders list | select | deploy | remove`; `display-mode list | set | enable | disable | options | add | edit | rename | move | delete | custom` (2.9.6.3's "switch display modes from a script": one game or every game, `Off` included; an edit is checked whole before anything changes); `settings` and `settings set --language / --default-dlss-sr|rr|fg / --restart`; `game hide | unhide | pin | unpin | launch-args | add | size | remove | set-folder | reset-folder`; `refresh`; `cache clear staging`. As upstream, a bulk changed entry is the game, its store and the status (a component install adds its version and file). `game reset-folder` resets only the folder and patch target Edit game set (the launch command, name, wiki name and bitness stay; a game without a folder change is `changed: false`). `game remove --uninstall-components` refuses a running game, and when a removal is refused or fails the game stays in the library, the reply names what is left, and `uninstalled` lists only what was removed. Installs ask what the row asks first, for the OptiScaler version the row would install (the game's choice, else Settings › Components › OptiScaler › Default version) (manifest warnings, install notices, the DX9 HDR, F5 and Control UE confirmations, one shared step with the row): without `--force` the request replies `needs_confirmation` with RHI's question and nothing changes; with `--force` it goes ahead. No dialog opens for a request, and a click in RHI's window at the same moment still gets its own dialog (the request's answer is async-local). A component that is installed and current runs nothing (`changed: false`); one with an update is updated. Flags are `true` or `false` and nothing else (`usage`; the MCP server checks every argument against the tool's schema first and answers a wrong type with a JSON-RPC error, then carries on). Names match upstream's rule (case and anything that isn't a letter or digit ignored), and a game name must be the one RHI shows: a partial name is never acted on, the hint lists close names, and two stores need `--store`.
- **Linux deviations.** Transport: a Unix domain socket `$XDG_RUNTIME_DIR/rhi-linux/control.sock` where upstream has a named pipe restricted to the Windows account. `$XDG_RUNTIME_DIR` must be set, ours and closed to everyone else (systemd's `/run/user/<uid>`, mode 0700), and the control folder exactly mode 0700; without such a folder RHI doesn't listen (the Settings row says why) and rhi-cli says why: no fallback to a persistent folder. The socket is mode 0600; both ends check the uid at the other end with `SO_PEERCRED`, so RHI serves only its own user and rhi-cli talks only to its own user's RHI (upstream's `PipeOptions.CurrentUserOnly`); a refused peer gets no reply at all. The listening RHI holds `control.lock` (flock) from before it binds until it has removed the socket: whoever holds it is the live listener, a socket nobody holds it for is stale and replaced, and a live RHI whose connection queue is full is `busy` (exit 5), as upstream's pipe with every instance taken. Upstream's other limits stay: a request is at most 64 KiB, read within 5 s, replies are written under their own timeout, at most 4 requests run at once (more get `busy`), and only one RHI per user listens. The reason the Settings row gives when RHI can't listen is shown in RHI's language (its phrases are `platform|` lines in the language files; the path stays as it is); rhi-cli prints it in English. Commands can't start programs (launch goes through the game's own Play path; `--start` starts only the RHI that ships with this rhi-cli: from an AppImage the image whose FUSE mount rhi-cli runs from, checked against the mount and its running runtime, otherwise the `RHI` beside rhi-cli, never an inherited path; changing rhi-cli's environment or `PATH` already takes running as this user, who can start any program anyway, so that is outside what this guards), and they only write into game folders and RHI's own data, through the same code as the buttons; `game add` and `game set-folder` take a game folder or `.exe` and refuse `$HOME`, `/` and the other roots Add game and Edit game refuse. `skill --install` writes through a randomly named temporary file created exclusively (O_EXCL), then renames it. `access_denied` means the socket isn't private (upstream: Admin Mode; RHI Linux never runs elevated). The executable is `rhi-cli` (`/usr/bin/rhi-cli` from the `.deb` / `.rpm`, `~/.local/bin/rhi-cli` from `install-user.sh`, `rhi-cli` in the `.tar.gz` folder, `RHI-Linux-….AppImage --cli` or a symlink to the AppImage named `rhi-cli`); `--start` from an AppImage starts the AppImage itself, since its mount goes away when rhi-cli exits. The skill's "finding the CLI" section and examples are Linux's (no PowerShell or registry). `report` returns RHI Linux's masked Markdown report in `report` (with `format: "markdown"`), where upstream returns its report as JSON. `dlss status` reports the game's DLSS presets from its own NVIDIA settings (RHI Linux passes them as launch variables), with `nvapiSupported: false` (no driver profile under Wine/Proton), and `dlss restore` leaves them as chosen (`presetsReset: false`). `settings` answers null for the settings RHI Linux doesn't have (beta updates, driver branch, default render scales; ReShade's startup banner answers since #349, Components to check's DXVK and Luma since #325), and `selfContainedData` says whether this RHI keeps its data in the Data folder beside it (#321); `status` says whether the game is in safe mode now (`safeMode`, #342); `settings` reports the language in use; `settings set --language` takes a language file's code first (so a drop-in `pt.json` is `pt`), English by any of its codes (`en`, `en-US`), then upstream's names. A language that isn't the one RHI started in needs a restart, as Settings' Restart now says (`restartRequired: true`), and `--restart` then starts RHI again once the reply is sent (`restarting: true`), but never while an operation or an rhi-cli launch is running: then `restarting: false`, `problems` says what is running, and the saved language shows at the next start; the other settings apply at once and need none. `game set-folder` moves RHI's installed mods with the game only with `--move-mods`, as Edit game asks; RHI Linux can't leave them behind, so a game with RHI components needs it. `cache clear staging` empties RHI's download cache (Settings › Folders and logs › Clear cache). RHI's messages in replies are English, whatever language RHI's window uses, as upstream's CLI output.
- **Linux deviations in what a request does** (review round 4: simpler and safe where upstream's behaviour needs undo RHI Linux can't give).
  - *An Extra already installed.* Upstream's `install <extra>` reinstalls an Extra that is already in the game (`reinstalled: true`), and `bulk-install --reinstall` does too. RHI Linux leaves an Extra its record says it installed exactly as it is and answers `changed: false` (bulk: `unchanged`); `update` updates it. Why: RHI Linux's Extras (HSF, RenoDX Upgrade, Ultimate ASI Loader, DLSS Enabler, RTX Encore, Universal MFG Unlocker and the others) have no in-place reinstall that is safe for every one of them, and a remove-then-install loses the Extra and its settings when the download then fails.
  - *Switching Neural Rendering method.* Upstream's `install neural-rendering --method X` removes the installed method and installs X. RHI Linux answers `usage` while another method is installed (a DX11 Bridge installed on its own counts), names it and says to run `uninstall neural-rendering` first, and changes nothing; `uninstall neural-rendering` removes the method and what came with it (the DLSS5 Tool's DX11 Bridge). Why: the switch needs a removal that can't be undone if the new method's install then fails. The window's Neural Rendering section is unchanged.
  - *Launches.* Upstream starts each `launch` as it comes. RHI Linux runs rhi-cli's launches one at a time: a second waits until the first has started (or failed), then finds its game in the library again (`not_found` if it was removed meanwhile). Why: a launch can switch the display (the resolution toggle), and two preparing at once would each record and put back the other's mode. Play in the window is unchanged.
  - *Deleting the Custom mode a game is in.* Upstream turns the game's mode off, then deletes its Custom mode and saves. RHI Linux saves display-modes.json first, as it will be without the mode, and only then turns the mode off and puts the game's settings back (in rhi-cli and in the game's ⚙ alike). If that save fails, the request fails and nothing has changed, in RHI or on disk. Why: a turn-off that ran before a failed save left the game's settings changed while the file still said it was in Custom.
- **Linux additions in replies** (the contract test allows only these): `status` and each `list` entry add `nativeLinux` (a game that runs natively gets no Windows component: `refused`); `describe` adds `notAvailable` (the targets and commands below, with why) and `platform` ("linux"); `settings` adds `languages`, `reshadeChannel` and `configFolder`; `settings set --restart` adds a `note`, and `problems` when it didn't restart because something was running; `display-mode custom --delete` adds `restored` (false when the game was in its Custom mode and not every normal value could be written back, or they couldn't be saved in game-library.json, the reason then in `problems`: they stay pending, as in the window, and Off writes them again).
- **Not available, answered under upstream's name** (error `not_available`, exit 1; `describe` lists them). Not on Linux: `driver-settings --reset` (there is no NVIDIA driver profile under Wine/Proton; RHI sets each game's NVIDIA settings as launch variables, #211) and its `--vsync`, `--low-latency`, `--power` and `--smooth-motion` (NVIDIA driver profile settings, #373), and `settings set --driver-branch` (the Linux driver comes from the distribution's packages); the `dxvk` Extra (Wine and Proton already run Direct3D 8–11 through DXVK; DX9 HDR is the DXVK HDR build); `zerohook` and `ultraplus-manager` (neither starts under Wine or Proton, #368). Not yet in 2.9.6.10: `app-update` (#323: Settings › General › Updates does it), `game times | activity | changes | news | about | notes` (#338: Spotlight's cards), `reshade-settings` and `addons` (#387; #349 routed `reshade-write-all` and `settings set --reshade-banner`), `optiscaler-settings` (#370: OptiScaler's ⚙), `game overrides` (#331: the game's ⚙), `dlss preset` and the batch's `--sr-preset` / `--rr-preset` / `--fg-preset` (DLSS presets are each game's NVIDIA settings in its ⚙), `cache clear nvidia-shaders`, the `dgvoodoo2` target, and `settings set` options other than `--language`, the default DLSS versions, `--global-bg-fps`, `--reshade-banner`, `--check-dxvk`, `--check-luma` and `--restart`. `gyro4all` (#365), the `bfi-presenter` target (#360), `neural-sliders` and `install neural-rendering --addon-version / --nr-dll-version` (#369) run. `component-config` too: RHI Linux's ⚙ dialogs change those settings files one setting at a time, each with its own checks and journaled write, and have no Section.Key editor to share; a generic one would skip their checks. A change that ports one removes its line from `ControlAvailability` and routes the command in `MainWindowViewModel.RunControlRequestCoreAsync`.

## Parity notes (upstream 2.9.5–2.9.6.10, lane settings-ui)

### #330 — Settings reorganised as 2.9.6.4 (Launch & presets, Displays, ReShade, RenoDX & Luma, More folds, two columns, ⋯ menus)

What you get:

- Settings has upstream 2.9.6.10's sections in its order and with its names: General, Accounts & Data, **ReShade, RenoDX & Luma**, **Displays**, **Launch & presets** (new), DLSS / Streamline, Driver Settings, Components, **Overlay & Achievements**, Tools & Maintenance. The keys are upstream's (`Launch`, `RhiOverlay`), so a saved last section opens the same place; the old `Tune` and `Achievements` keys open Launch & presets and Overlay & Achievements, as upstream's `FindSection` does.
- Cards in upstream's order (source: `MainWindow.xaml` plus the order `SettingsHandler.Navigation.OnSettingsPageOpened` inserts the C# cards, as `.kiro/steering/rhi-ui.md` "Settings Page Layout" writes it down; `SettingsUi29610Tests` holds the list): General › Updates, Windows, Language and appearance (Language and the colour theme on the left, Interface / Top bar / Game list size on the right); Accounts & Data › Accounts and mod data (GitHub token | Nexus Mods), Artwork (Sources: Use my Steam library artwork, Fill in missing artwork from SteamGridDB | the SteamGridDB key); ReShade, RenoDX & Luma › Keys, screenshots and brightness, Shaders and addons; Launch & presets › When a game starts (the HDR and Resolution Show / Hide rows), Display modes; DLSS / Streamline › Defaults, **Updates and options** (Batch deploy; Follow newest DLSS / Streamline moved here from General › Updates, as upstream 2.9.6.4); Driver Settings › Driver defaults; Components › ReLimiter and OptiScaler (OptiScaler's **Custom builds** now under its defaults, upstream 2.9.6.4), GITC Uplift; Overlay & Achievements › Achievements; Tools & Maintenance › **Game library** (Custom game folders and the Xbox app folders | Removed games, out of Troubleshooting), Tools, Troubleshooting.
- Long explanations fold behind **More** under a card's short line (upstream's `MakeCardHead`): the Display modes card and the Driver defaults note so far. The folded text is its card's description for Find a setting, so search still finds it; Less folds it again.
- Cards use upstream's two columns with a divider (`SettingsColumns`); below 640 px of card width they stack.
- Display modes rows show **Edit…** and a **⋯** menu (Rename, Move up, Move down, then a red Delete after a separator) instead of five buttons; OptiScaler custom builds show their DLSS NR DLL box and a ⋯ menu (Replace from the link box / a file / a folder, Rename, red Remove). The menu runs through the card's own busy guard and status line.

Linux deviations:

- **Displays** has no card on Linux yet, so the section is left out of the page and the index; it shows by itself once a card goes in it. Upstream's cards there are NVIDIA Control Panel / Windows display settings: Monitors (resolution, refresh, HDR per monitor through the Windows display APIs), Colour (NVIDIA output colour and digital vibrance), DLDSR and RTX Video (NVAPI). None has a Wine/Proton path; a Linux Monitors card (kscreen-doctor / wlr-randr, which RHI already drives for the resolution switch) is platform work, not this lane.
- **Windows** keeps its Linux name: upstream's "Windows and Admin Mode" holds Admin Mode, Start with Windows and the Drop Helper, which Linux doesn't have (wave 14 notes). The **GITC Uplift and HSF keys** card has upstream's name since lane extras-fg (#361) put HSF's keys in it.
- **ReShade defaults (Linux)** (the default ReShade channel and Manage ReShade.ini) stays after Shaders and addons, where upstream's Luma card goes: upstream keeps the channel per game only.
- When a game starts holds only the Show / Hide rows: on Linux HDR and resolution are chosen per game (the game's ⚙ › Launching and beside Launch), and its help line says so.
- A setting row whose control is too wide for a half-width column (the hotkey editors) puts the control under its name instead of squeezing the name; upstream's rows have a fixed 210 px control column.
- The ⋯ menu's Delete / Remove uses the colour theme's destructive colour (RHI Linux's red buttons), as upstream's AccentRed.

Not ported (Windows-only, or a later lane):

- Upstream's Windows HDR / Change resolution rows of When a game starts (Windows display APIs; its Minimise while a game runs came with lane settings-ui-rest, #336, and Display layout with lane driver-displays, #372), Driver updates and Profiles (NVIDIA's Windows driver installer and NVAPI profiles), ZeroHook (a Windows PowerShell tool) and Data location (the platform lane, #321–#326); the RHI overlay card came with lane overlay (#315). Each has its place in the table below.

Where cards from other lanes go (so they slot in when they merge):

| Card or row | Lane | Section › place |
| --- | --- | --- |
| RHI.Cli (scripts and agents) row | CLI (#329) | General › Windows, right column, under Controller support (upstream `SettingsHandler.ControlPipe`: the row under Controller support) — merged |
| Update rows (Get beta updates, Back to stable, Update Now, install note) | platform (#323) | General › Updates, left column, in the RHI-Linux updates block — merged |
| Saved themes, Save theme… (and the import's name / Add to saved themes) | settings-ui-rest (#332) | General › Language and appearance, left column: Save theme… after Reset to default; Saved themes under the theme buttons (upstream `SettingsHandler.ThemeSaved`) — merged |
| Ctrl + mouse wheel help, Reset all sizes | settings-ui-rest (#332) | General › Language and appearance, right column, under Game list size (upstream `AddSectionSizesHelp`) — merged |
| Minimise while a game runs | settings-ui-rest (#336) | Launch & presets › When a game starts, right column under "RHI's window" (upstream `SettingsHandler.MinimiseForGame`) — merged |
| Data location | platform (#321) | Tools & Maintenance, after Game library, before Tools, in two columns as upstream — merged |
| Backup and restore | platform-rest (#322) | Tools & Maintenance, after Game library, before Data location — merged |
| ZeroHook | — | Not ported (#368, lane experimental): it doesn't start under Wine or Proton (upstream: Tools & Maintenance, after Backup and restore) |
| Monitors / Colour / DLDSR / RTX Video | platform | Displays, in that order (the section then shows) |
| Tune presets | tune (#347) | Launch & presets, after Display modes — merged |
| Custom DLLs (opens the custom DLL folder) | tune (#348) | Tools & Maintenance › Tools, after Open data — merged |
| Driver updates / Profiles | — | Driver Settings, before / after Driver defaults |
| RHI overlay | overlay (#315) | Overlay & Achievements, before Achievements — merged |
| Luma (Install ReShade with Luma, menu key) | — | ReShade, RenoDX & Luma, last (after ReShade defaults (Linux)) |
| Runner, Wine DLL overrides, launch variables | per game | the game's ⚙ › Launching (#331), never Settings |
| Steam / Heroic / Lutris library folders, Xbox folders | — | Tools & Maintenance › Game library, left column |
| Artwork Sources (Use my Steam library artwork, Fill in missing artwork from SteamGridDB) | spotlight (#340) | Accounts & Data › Artwork, left column (upstream `SettingsHandler.SteamGridDb`: Sources, then the SteamGridDB key on the right) |
| ReLimiter: Previous / Next OSD preset, Move OSD, Blackout other monitors, OLED Care | relimiter (#359) | Components › ReLimiter and OptiScaler, left column, under Overlay key (upstream `SettingsHandler.ReLimiterKeys`) |
| ReLimiter: Pacing preference (v4), Driver FPS limit on install | relimiter (#359) | Components › ReLimiter and OptiScaler, left column, under DLSS hooks, in that order (upstream `ReLimiterPacing`, `LimiterDriverFps`) |
| ReLimiter: Save to global relimiter.ini | relimiter (#359) | Components › ReLimiter and OptiScaler, beside Write to all ReLimiter games (upstream `ReLimiterTemplate`) |
| BFI Presenter row (per game) | relimiter (#360) | the game's Extras › Motion Clarity, after the frame generation rows, before Custom DLLs (upstream `DetailPanelBuilder.Extras`), never Settings |

### #331 — Game Overrides removed: every setting lives in the game's ⚙ or its component's ⚙ (2.9.6, 2.9.6.3)

What you get:

- The Game Overrides section is gone from every layout (Classic+, Tabs, Spotlight); a saved section order or collapsed list that names it drops it, as upstream drops its saved GameOverrides keys. The Tabs order is upstream 2.9.6.10's: Overview, Extras, DLSS / Streamline, Driver Settings, Neural Rendering, Management.
- Every game has the **⚙** beside its name (Classic+ flyout, Tabs flyout, Spotlight side panel), in upstream's groups:
  - **Game**: Game name, Bitness, Graphics API (the detected API, the forced API and why), and on Linux Luma's mode next to it.
  - **Launching**: **Install folder** with Change and Reset (moved from Management, upstream 2.9.6.4), Launch executable, Launch arguments (saved on Enter or leaving the box) with Reset launch options and the launcher button (#318), and on Linux the Wine prefix, target executable and patch folder, HDR on launch (the mode, Legacy WSI, Copy launch profile) and the resolution switch; Block Steam updates last.
  - **Overlay and display**: Display modes (Choose…).
  - **Reset**: Reset this game's settings (upstream's Reset Overrides, red, with its confirmation).
- The Tabs Launch menu's Executable and Launch arguments… open the game's ⚙ (the box focused), as upstream 2.9.6.3.
- The **ReShade ⚙** holds Game Overrides' ReShade card in upstream's groups: Setup (Check update / Apply, ReShade channel with its legacy version or Custom DLL, the manifest's note, ReShade DLL name, Load ReShade as ASI; Linux: D3DCompiler 47 with Protontricks / Winetricks / Browse), Shaders and addons (the game's shader packs, the full shader and add-on manager, Select ReShade Preset), Updates (Update All; Linux: Manage ReShade.ini), Files. It is there before ReShade is installed, so the channel and DLL name are chosen first.
- An **Update All** row (Include / Exclude, greyed with the reason when Settings leaves the component out for every game) in the ⚙ of ReShade, RenoDX, ReLimiter, Display Commander, OptiScaler, RE Framework, Luma and DXVK HDR: the card menu's Update inclusion… store (#178), per component.
- The **RenoDX ⚙** has **Mod matching** with the Wiki mod name, saved on Enter or leaving the box (Edit game's wiki mod name, #190).
- A component's overrides show in brackets after its version on its row (the DLL name ReShade / OptiScaler is installed as, a ReShade channel other than Settings' default, "not in Update All"); a forced Graphics API is the header's API tag marked "(override)", and a **Launch args** tag shows while launch arguments are set.
- Management holds upstream 2.9.6.10's two actions: Remove from RHI, Copy Report (Copy Report first in the Tabs tiles). Classic+ shows HDR on launch, the resolution switch and the display mode switch in a row under its header, as the Tabs header does beside Launch.

Linux deviations:

- Game name and Launch executable show their value with **Change**, which opens Edit game: RHI Linux edits the name, wiki name, folders, executable and launch command in that one dialog (with its folder-move and validation), rather than a box per row.
- **Bitness** is upstream's Automatic / 32-bit / 64-bit choice with "Detected: …" under it, saved as Edit game's bitness. A pick that moves the game's bitness is refused while RHI components are installed (RHI Linux's Edit game rule: their files were picked for the old bitness) instead of upstream's uninstalling every component.
- Luma mode, the Wine prefix, target executable, patch folder, HDR on launch and the resolution switch are Linux-only rows; they go where a Windows user looks for launch settings.
- Launch variables (checked for review R5): RHI Linux has no free-form per-game launch variables. The ones it sets come from three places, each already where upstream has its counterpart: the HDR launch profile (the ⚙ › Launching › HDR on launch row above), the game's NVIDIA settings (#211, `NvidiaSettingsPresenter`: DLSS presets, render scale, indicator, RTX 50 frame generation, opened from the game's DLSS / Streamline section, upstream's DLSS / Streamline and Driver Settings sections) and the FPS limit (#310, `FrameRateLimitPresenter`, the game's Driver Settings section, upstream's Driver Settings › FPS Limit). `LinuxGameLauncher` adds only those and an Xbox package's own `LaunchEnvironment`. The runner is what the game's store reports (read only, shown in the header's tags) and each Wine DLL override is written by the install of the component it belongs to; neither has a per-game setting to move. When such rows come, they go in Launching.
- The Update All rows cover the components RHI Linux's Update All updates (`LinuxUpdateAllService.SupportedComponents`).

Not ported:

- Upstream's **Wiki lookup** (Use wiki / Ignore wiki) in Mod matching: RHI Linux has no per-game wiki exclusion to show. Checked: a game's saved edit (`LinuxGameEditOverride`) holds launcher, patch target, launch command, display name, wiki name and bitness, nothing that skips the wikis, and the only exclusion RHI Linux reads is the upstream manifest's `wikiUnlinks` (`UpstreamRhiManifestPolicy`), which applies to every user. A later ticket.
- Upstream's **DLSS indicator** and **Dynamic multi frame generation (RTX 50)** (DLSS / Streamline › Updates and options, left column): they set NVIDIA's global driver profile, which has no Wine/Proton equivalent (no NVIDIA driver profile under Wine; checked: RHI Linux writes NVIDIA settings only as DXVK-NVAPI launch variables per game). Each game's NVIDIA settings (#211) have the indicator and RTX 50 frame generation per game. On Linux the card is upstream's right column: Automatic updates, then Batch deploy.
- **Display Commander's DLL name**: on Linux Display Commander is a ReShade add-on (`.addon64` beside ReShade), not a proxy DLL, so there is no name to pick (checked: `DisplayCommanderDllNameOverride` is parsed from the manifest and used by nothing). OptiScaler's ⚙ already had its DLL name.
- The ReShade ⚙'s per-game Hotkeys group: RHI Linux sets ReShade's keys in Settings for every game only.
- The RHI overlay row in Overlay and display is on Linux since lane overlay (#315). Upstream's Controller group (Gyro4All) is, since lane extras-fg (#365).

## Parity notes (upstream 2.9.5–2.9.6.10, lane driver-displays)

Upstream's Monitors, Display layout, G-SYNC per monitor and Texture Filtering use the Windows display APIs and the NVIDIA
driver profile (NVAPI); neither exists under Wine/Proton. On Linux they go through KDE Plasma's `kscreen-doctor` and DXVK.
Every `kscreen-doctor` flag RHI runs was checked against kscreen-doctor 6.8.4's `--help` and libkscreen's parser
(`doctor.cpp`): `mode`, `hdr`, `iccprofile` / `hdrIccProfile`, `colorProfileSource` / `hdrColorProfileSource`, `vrrpolicy`,
`enable`, `disable`, `mirror` and `position`. Each runs as an argument vector, never through a shell. Mirror, disable,
enable and position were also run in a nested virtual KWin with two outputs (its own D-Bus, never the desktop's).
Output names and mode ids from its answer are checked before they are passed back. RHI changes displays only on KDE
Plasma with kscreen-doctor; elsewhere the cards and rows say so.

### #371 — Monitors in Settings › Displays (2.9.6.2, 2.9.6.5)

- **What you get.** Settings › Displays now shows, with **Monitors** first. Every connected monitor is listed: the main
  display marked, then Resolution, Refresh rate (the exact rate, e.g. 143.988 Hz), HDR (Off / On, greyed with "not
  supported") and Colour profile. Under them is "Now W x H at R Hz, HDR on/off." A resolution or refresh change waits for
  **Keep**, with a countdown and **Revert**. Without Keep it goes back by itself after 15 seconds (upstream's
  `MonRevertSeconds`). One change waits at a time, and it goes back by mode id.
  - The revert outlives RHI (review r1–r2).
    - Each change has its own id and folder, `monitor-change/<id>/` in RHI's state folder, holding `record.json` (the
      output, and the old and new modes by id, size and refresh rate).
    - Before the change is applied, a detached watchdog starts. It is RHI itself, as `RHI --monitor-watchdog <folder>`
      (the AppImage when RHI runs from one), under `setsid`. It writes its pid and start time to the folder, waits for the
      deadline, and puts the mode back unless the change was kept. It touches only its own folder.
    - **Keep** claims the change, kills its watchdog (only a process whose `/proc/<pid>/cmdline` names this folder, at the
      recorded start time), writes `kept` and deletes the folder.
    - Whoever puts the mode back (RHI's timer, Revert, start-up recovery or the watchdog) first claims it.
      - The claim, `restoring`, holds its pid and start time. It is written whole to a temporary file, then `link(2)`ed
        into place, so it is never seen without its owner.
      - Every claim and takeover runs under the change's `claim.lock` (an exclusive flock, released by the kernel if its
        holder dies), and a stale claim is re-read just before it is removed.
      - A claim is taken over only when its owner is gone; never while it runs, and never when it can't be read.
      - A retry first removes the earlier `failed` (and checks it is gone), then publishes its claim, so a retry that
        dies at any point is finished at the next start.
    - Whoever finds the restore claimed by another process stays until it ends. The watchdog waits with no time limit
      for as long as that process lives (a hung RHI force-quit later is still covered); RHI's own wait gives up after
      2 minutes. If that process dies first, it takes the claim and puts the mode back itself. If that process finished, the
      outputs are read back, and only the previous mode on screen raises the "went back" notice.
    - The old mode is found again by size and refresh rate (±0.5 Hz), using the saved id only when all three still match,
      so ids that change after a reboot are fine. After kscreen-doctor runs, the outputs are read again, and only that
      mode on screen counts as restored. A refusal that exits 0, a missing output or a time-out writes `failed` with the
      reason.
    - `kept`, `restored`, `restoring` and `failed` are separate durable states, so a crash mid-restore is finished at the
      next start, never taken for Keep.
    - A new change is refused while any change folder exists. A failed change shows Revert (retry) and Forget (after a
      confirmation; the monitor stays as it is).
- **Colour profile** lists the choices for the monitor's current mode, as upstream lists SDR or HDR profiles:
  - SDR: None (sRGB), Built-in (EDID), and the `.icc` / `.icm` files in `$XDG_DATA_HOME/icc` and each
    `$XDG_DATA_DIRS/color/icc` (folders read, never walked below).
  - HDR: Built-in (EDID) and the files.
  - Switching applies at once (`iccprofile` + `colorProfileSource`, or the `hdr…` pair).
  - The current source is read from `kscreen-doctor -o`, because its JSON leaves the source out.
  - A path with dots (`~/.local/share/icc/x.icc`) passes whole: kscreen-doctor splits each argument on `.` but joins
    everything after `iccprofile` / `hdrIccProfile` back with `.` (libkscreen 6.8 `doctor.cpp`).
- **Linux deviations.**
  - Upstream's *Windows HDR Calibration* and *Display colour calibration* buttons are one **Display settings** button. It
    opens KDE's Display Configuration (`systemsettings kcm_kscreen`), which has KDE's HDR calibration and colour settings.
  - Off KDE Plasma (or without kscreen-doctor) the card lists the monitors read only, with the main display and the
    current mode, and says to change them in the desktop's own settings. GNOME on Wayland: Mutter's
    `org.gnome.Mutter.DisplayConfig.GetCurrentState` on the session bus (through `busctl --user --json=short`). wlroots:
    `wlr-randr --json`. An X11 session: `xrandr --query`. `rhi-cli monitor list` gives the same list (no colour profiles
    to switch). The xrandr parser is tested on output recorded in the nested KWin's Xwayland; the Mutter one on an answer
    written from Mutter's D-Bus interface (there is no GNOME here to record it).
  - Not proven on real hardware: the real-app proof ran in the nested virtual KWin, whose virtual outputs have no HDR, VRR
    or ICC capability and one mode each. HDR, adaptive sync, colour profile and resolution changes (and the 15-second
    revert) are proven against recorded `kscreen-doctor` output in tests.
- **Not ported (still Windows-only in this section):** Colour (NVIDIA output colour and digital vibrance), DLDSR and RTX
  Video are NVIDIA driver settings. The Linux driver has no output-colour or vibrance control RHI could set per monitor,
  and has neither DLDSR nor RTX Video (see #374).
- `rhi-cli monitor list | color-profile "<monitor>" "<profile>"` (command `monitors`) has upstream's reply. `display` is
  the KScreen output name (upstream: the Windows device name). Profiles are named `sRGB`, `EDID` or the file's name.

### #372 — Display layout on launch (2.9.6.4)

- **What you get.** The choices are Don't change, **Extend all displays**, **Duplicate all displays**, **Only
  &lt;output&gt;** or a saved layout. They appear in:
  - Settings › Launch & presets › When a game starts › **Display layout**. **Save current layout** names and saves the
    layout KDE has now, and makes it the default, as upstream.
  - The game's ⚙ › Launching, after the resolution switch, with Follow Settings by default.
  - Display modes, as the `DisplayLayout` item (upstream's key), in the Launch group.

  The values are upstream's (`Off`, `Extend`, `Clone`, `Only|…`, `Saved|…`).
- **Order.** Play changes the layout before the resolution switch (so the resolution goes to the display that is on).
  When the game's command ends it puts the resolution back, then the layout. The exact layout from before (outputs on or
  off, positions, mirrors) is recorded in `display-layout.json` in RHI's state folder before anything changes.
  - The launch shell runs the restore itself after the game, in the same `kscreen-doctor` call as the resolution's, so
    the layout comes back even when RHI was closed.
  - A record left behind is put back at the next start, once the recorded game has ended.
  - A failed switch puts the layout back at once. A failed or stopped launch puts both back.
  - Two changes never stack.
- **Linux deviations.**
  - **Only** names a KScreen output (its connector, e.g. `HDMI-A-1`, stable across reboots), where upstream uses the
    monitor device path.
  - **Extend** places every output side by side in its current order, at its scaled width, where Windows restores its
    own extend topology.
  - Saved layouts are `display-layouts.json` in RHI's config folder.
  - Like the resolution switch, a game a store client starts (Steam, Heroic, Lutris, Xbox) gets no layout change. RHI
    doesn't see it close, so it couldn't put the layout back; the ⚙ says so. Upstream watches the game process. Off KDE
    Plasma the rows say why and nothing runs.
- `rhi-cli display-layout list | default | game | save | rename | delete` has upstream's replies. `from` is "set for this
  game" or "Settings": a display mode writes the game's own value on Linux.

### #373 — Driver Settings: Texture Filtering, groups side by side, G-SYNC per monitor, background FPS limit (2.9.6, 2.9.6.3, 2.9.6.8)

- **Texture Filtering**, per game in its Driver Settings section:
  - **LOD Bias** runs from Default through −2.000 to +1.000 in eighths, with upstream's starting values marked (DLSS
    Quality −0.625, Balanced −0.750, Performance −1.000, Ultra Performance −1.625).
  - **Anisotropic Filtering** is App Controlled, 2x, 4x, 8x or 16x.
  - Both go to DXVK at launch as `DXVK_CONFIG` (`d3d9.samplerLodBias` / `d3d11.samplerLodBias`, `d3d9.samplerAnisotropy`
    / `d3d11.samplerAnisotropy`), the way the FPS limit goes through `DXVK_FRAME_RATE` (#310). For a store hand-off they
    are in the launch options line.
  - DXVK reads `DXVK_CONFIG` after (and over) a dxvk.conf, so DX9 HDR's dxvk.conf keeps its own keys. A `DXVK_CONFIG` of
    the user's own stays, in front of RHI's entries.
  - Default writes nothing. Reset this game's settings clears the group, with the background FPS limit and the layout.
- **Linux deviations (Texture Filtering).**
  - DXVK's range is −2.0 to 1.0 (upstream's driver bias goes to −3.0). DXVK adds the value to the game's own bias, where
    the NVIDIA setting replaces it. Upstream's transparency supersampling and negative-bias switches have no DXVK key and
    aren't needed.
  - **Quality** shows, greyed, as "Default (the driver's)": DXVK has no texture filtering quality setting.
  - DirectX 12 games are not covered: VKD3D-Proton's README lists no sampler or LOD option. Native Linux games and
    launchers that take no launch variables don't show the group.
- **Five groups side by side.** Upstream's VSync and latency, ReBAR and Smooth Motion are NVIDIA driver profile settings
  with no Wine/Proton equivalent. Linux shows the other two side by side, in upstream's order: Texture Filtering, then
  Power, G-Sync and FPS (FPS Limit with its ⚙).
- **G-SYNC per monitor.** Settings › Driver Settings › Driver defaults has **G-Sync** with a ⚙. It lists each monitor
  with KWin's Adaptive Sync policy (Never / Automatic / Always, `vrrpolicy`), greyed where KDE says the monitor can't.
  Changes apply at once. There is no driver restart, so upstream's warnings about one don't apply.
- **Background FPS limit.** The ⚙ beside FPS Limit sets it globally (Settings) and per game (Follow Settings, Off, 5–60
  presets, or a value up to 1000 from rhi-cli). The game's ⚙ is there for every game, native ones included, as rhi-cli
  takes it for any game; FPS Limit and Texture Filtering show only for games DXVK / VKD3D-Proton render.
  - Checked once each: DXVK's dxvk.conf has only `maxFrameRate` and `d3d9.deviceLossOnFocusLoss`, VKD3D-Proton only
    `VKD3D_FRAME_RATE`, and neither caps a game that isn't in front.
  - gamescope 3.17 has `-o` / `--nested-unfocused-refresh` ("game refresh rate when unfocused"). So the limit applies to
    games RHI starts in gamescope (HDR on launch › Gamescope) and is not ported for any other launch. The ⚙ says so.
- `rhi-cli driver-settings "<game>"` takes `--fps`, `--bg-fps`, and upstream's Multi Frame Gen options with upstream's
  checks (`ParseMfg`): `--fg-mode`, `--fg-count 2x..6x|app` (Fixed), `--fg-max 3x..6x|global` and `--fg-target
  max|20-1000|global` (Dynamic). The reply names them as upstream (`App-controlled`, `Follow global`, `Max refresh rate`).
  `settings set --global-bg-fps` sets the global limit, and `settings` shows it.
  - `--vsync`, `--low-latency`, `--power` and `--smooth-motion` answer `not_available` (NVIDIA driver profile settings,
    no Wine/Proton equivalent), and the reply holds `null` for them.

### #374 — NVIDIA driver updates, RTX HDR / RTX Video, DLDSR (2.9.6, 2.9.6.2, 2.9.6.4, 2.9.6.8)

- **What you get.** Settings › Driver Settings starts with **Driver updates**. It shows the loaded driver
  (`/proc/driver/nvidia/version`), NVIDIA's newest Linux driver, **Check now**, **Driver notes** (NVIDIA's README for that
  version) and **OK** (that version isn't mentioned again).
  - RHI checks once at start, and the status bar says when NVIDIA's driver is newer than the loaded one.
  - The source is `https://download.nvidia.com/XFree86/Linux-x86_64/latest.txt`: anonymous, one line, 55 bytes, and on
    NVIDIA's download server for years. It is read through the `NvidiaLinuxDriverVersion` download policy
    (download.nvidia.com only, 4 KiB).
  - A driver newer than NVIDIA's production line (a beta or new feature branch) counts as up to date. Nothing is asked
    without an NVIDIA driver loaded.
  - `rhi-cli driver status | check` has upstream's reply, with `branch: "Linux"` and `released: null` (the file has no
    date).
- **Not ported.**
  - Downloading and installing a driver: on Linux the driver comes from the distribution's packages (and needs root and a
    kernel module), so RHI only gives notice. The Driver only / Choose components / Full installer options and the
    profile backup go with it.
  - **RTX HDR** without the NVIDIA App, **RTX Video** (Super Resolution, HDR): NVIDIA's Linux driver has neither.
  - **DLDSR** and its overclock warnings: the Linux driver has no DL-DSR. Its DSR-like scaling isn't exposed per mode
    through a setting RHI could change.

## Parity notes (upstream 2.9.5–2.9.6.10, lane fixes-general)

### #375 — General fixes: two installs at once, withdrawn releases, logs that name the user (2.9.5–2.9.6.10)

- **What you get.** Every upstream fix in the ticket was checked against RHI Linux with a test through the code path the app uses. Three reproduced here and are fixed. *Two installs at once* (2.9.5): RHI Linux keeps what it installed in one ledger (`deployments.json`), and the app, Update All, DLSS defaults and the Addon Manager each open their own store of it. Each store had its own lock and a read cache keyed on the file's time and size, so two stores saving at once lost records: 40 of 80 were left in the test. Two RHI windows on one profile are two processes and write the same ledger too. Every change to the ledger now runs under two locks: one shared by every store of the file in the process, and an `flock` on the sidecar `deployments.json.lock`, which the kernel drops if RHI dies. Under both, the change reads the ledger from the file, never from a cache, so no store or window saves over a record another one wrote. A staged multi-file commit (Repair after move, Change install folder) holds the same locks from its check that nothing changed until it has written. A window that keeps the ledger more than 30 s makes the other's change stop with "Another RHI window kept RHI's install records busy for too long. Nothing was changed; try again." (`DeploymentRecordStoreConcurrencyTests`: two stores, two process identities, a real `flock(1)` process, the time-out, and a change made from the file when time, size and write count are as before). *Withdrawn releases* (2.9.5, upstream `GitHubETagCache`): a 404 or 410 from the GitHub API now drops the saved answer. A withdrawn release was already never served while GitHub answered 404, but a later rate limit brought its saved answer back as a stand-in (`WithdrawnRelease_404_DropsTheCachedAnswer_SoARateLimitNeverBringsItBack`). *Crash reports and logs naming the user* (2.9.6.10, upstream `CrashReporter.SanitisePath`): RHI Linux's crash report is `rhi.log`, which holds every exception the UI guard catches, with its stack. That file and `recovery.log` are reachable with Settings › Support › Open logs folder and get shared as they are. Both are now written as upstream masks its logs. The home folder becomes `~` and the user name, where it is a folder in a path (a Wine prefix's `drive_c/users/<name>`, a home folder elsewhere), becomes `[user]`, one-letter names included. Steam's `userdata/<id>` becomes `userdata/[userid]` and a SteamID64 `[steamid]`. The computer in a network path becomes `[pc]`. A path that ends a sentence (`… /home/<name>.`) is masked too. These are the placeholders Copy logs already used, and Copy logs now uses the same Steam id and network-host masking, after its saved-secret masking (`LogPrivacyTests`, `Mask_HidesTheComputerInNetworkPaths_AsRhiLogIsWritten`).
- **Linux deviations.** RHI Linux never wrote the machine name: there is no `Machine:` line to remove, and no code reads the host name. The user name is masked only as a folder in a path, never as a word in a sentence, because a user named `root` would otherwise turn every "game root" in the log into `[user]`. Upstream also masks profile folders only. Upstream's account ids are Windows SIDs, which don't exist on Linux; the Linux account id in Steam's files is the SteamID64, masked instead. Upstream's `\\pc\share` network path is, on Linux, a GVFS mount (`smb-share:server=<pc>`) or an `smb://<pc>/` link, and the computer in either is masked. Upstream's shortened Xbox package names (`WindowsApps`) have no Linux path; Copy logs keeps masking the private Xbox installer app's name. The per-launch logs (`logs/launch/*.log`) are the game's own output, written by the launch shell and not by RHI, so they stay raw on disk. Copy logs masks them as before.
- **Checked, does not apply here** (the reason and the evidence for each):
  - *Interrupted download installed* (2.9.5) and *Nexus download cut short* (2.9.6.4): every payload download goes through `TrustedDownload.DownloadToTempAsync`, which writes a temporary file beside the target and deletes it on any failure. Only a complete, verified file is moved into place. Over a real socket, .NET reports a body that ends before its `Content-Length` as `HttpIOException` ("The response ended prematurely"). That was checked with a loopback server, and `Download_CutShort_IsRefused_AndLeavesNoFileToInstall` covers it. *Nexus file name from the server:* RHI Linux names a download from Nexus's file metadata or the link's own file name, through `NexusDownloadService.SafeFileName`, in a folder per mod and file. It never uses `Content-Disposition`. *Nexus keys in the log:* nothing in RHI Linux logs the download-link request or its URL.
  - *Notes, playtime, shader profiles and OptiScaler preset slots wiped by a bad read* (2.9.5): these stores go through `JsonFileStore`, which refuses to save over user data it cannot read (`APresetSaveThatIsRefused_ChangesNoSlot_AndALaterSaveDoesNotCarryIt`). The overlay's notes and playtime (#315, #403) are the same stores: its notes are Spotlight's (`GameNotesStore`, a `JsonFileStore`), and its playtime is `PlaySessionStore`'s.
  - *SharpCompress ≥ 1.0* (2.9.6.4, security): RHI Linux has no SharpCompress (checked in every `packages.lock.json`). Archives are opened with the host's 7-Zip or bsdtar through `ExternalArchiveRunner`, which bounds what the tool may write and refuses any link the extraction made. `.zip` files use .NET's `System.IO.Compression`, each entry name checked by its caller.
  - *Automatic updates installing the same updates again after a quick restart* (2.9.5): upstream restored a saved "update available" snapshot. RHI Linux saves none. Every Update All pass and background pass checks the installed payload against the latest release.
  - *Atomic writes* (2.9.6.3) and *a game's file lost when its backup fails* (2.9.6.3): every write goes through `AtomicFile` (the raw-write contract tests enforce it). Every change to a game file first takes a verified copy into the operation's journal (`DeploymentJournal.TrackFileAsync`), and the write does not run when that copy fails.
  - *Controllers searched for every few seconds* (2.9.6.10): SDL learns of controllers from udev hotplug events, with inotify as its fallback. `SDL_NumJoysticks`, called at most once a second while no controller is open, reads SDL's own list and enumerates no devices.
  - *Very high CPU after launching some UE3 games* (2.9.5): upstream counted every process under `steamapps/common` as the game. RHI Linux's running-game probe matches the game's own executable path in `/proc/<pid>/cmdline`, and display-mode restores match a recorded pid and start time. No folder is ever the match. The crash-report flood that came with upstream's bug is throttled here by `UiExceptionGuard`: the same failure is logged once a minute, and after 20 failures in 10 seconds they are only logged, no longer shown.
  - *Updates waiting for a game to close never finishing, or bringing back a removed mod, after a refresh* (2.9.6.10), and *no update checks when a game ran at RHI start* (2.9.6.10): the deferred retry (#242) looks the game up again by its key before its pass and runs a fresh check. A game that is no longer in the library gets no pass. The background loop starts whatever runs, and only the running game is deferred (`DeferredRunningGameTests`).
  - *DXVK: wrong variant when two updates ran together, a failed update shown as done, the Lilium preset changed by an update* (2.9.6.10), and *DXVK, dgVoodoo2 and OptiScaler overwriting each other's files* (2.9.5): RHI Linux's only DXVK is DX9 HDR, one build and no variants. Its update replaces `d3d9.dll` alone, and the preset's `dxvk.conf` is left as it is. A failed update returns its reason, and Update All counts a game as updated only when its payload changed. DX9 HDR refuses a `d3d9.dll` that another RHI component or the DirectX 9 translation (dgVoodoo2) holds.

## Parity notes (upstream 2.9.5–2.9.6.10, lane library)

### #346 — Detection fixes: Steam's appid_ names; helper exes, two-store copies and renames checked (2.9.5–2.9.6.10)

- **What you get.** *Steam games named `appid_244160`* (2.9.5, upstream b3bc5a8): Steam writes `appid_<id>`, or no name at all, into a game's `appmanifest` when it installs the game before it has the app's details. RHI Linux listed that name, and skipped a manifest without one. It now takes the name from `appcache/appinfo.vdf`, which RHI Linux already read for the app's type and platforms. A placeholder with no name in `appinfo.vdf` stays, as upstream. A manifest without a name and without an entry gets its install folder's name. Library state is keyed by `steam:<AppID>`, so nothing saved for such a game is lost when its name changes (`PlaceholderNames_AreReplacedByTheNameInAppInfo`).
- **Checked, does not apply here:**
  - *32-bit games staying 64-bit when first seen while downloading* (2.9.6.10): RHI Linux keeps no bitness cache. The exe's PE header is read whenever the bitness is needed, so it reads Unknown (installs refuse and say why) and becomes right once the exe is there (`AGameSeenWhileDownloading_IsNotTakenFor64Bit_AndIsRightOnceItsExeArrives`).
  - *An uninstaller, anti-cheat installer or other helper taken for the game* (2.9.6.10): `DetectionHelpers.FindLikelyExecutable` already leaves out uninstallers, setups, redists, crash handlers and anti-cheat by name, and ranks launchers and helpers low. Upstream's own case passes with every helper much larger than the game (`HelperProgramsLargerThanTheGame_AreNeverPickedAsItsExe`, `OnlyAnUninstaller_IsNoGameExe`).
  - *Settings applied to the other copy of a game owned in two stores, renaming one copy renaming the other, renames going back after a refresh (Unreal games, picked folders)* (2.9.6.10): upstream keyed renames and per-game settings by name and store. RHI Linux keys a game's library state, its edits (name, bitness, launch, folder) and every per-game store by its store id (`steam:<AppID>`, `heroic:<app>`), else by its source and library folder. The name and the exe's subfolder are never part of the key (`RenamingOneStoresCopy_LeavesTheOtherCopy_AndSurvivesTheNextScan`).
  - *Install status wrong when changed during a scan* (2.9.6.10): a scan doesn't carry install status. The selected game's status is probed from the ledger and its files, every operation reprobes it afterwards, and a probe that started before an invalidation is discarded (`StaleProbe_FinishingAfterTheSelectionMoved_IsDiscarded`).
  - *A record kept for the old folder after a game moved* (2.9.6.7): records are keyed by the game, not its folder. Repair after move and Change install folder carry them over (`GameRecordRelocationTests`), and RHI Linux never copies a component back in from files at launch.
  - *Battle.net's version folders listed as games* (2.9.6.4): a Battle.net folder with its own launcher exe is one launcher entry, and its version folders are never read as games (`BattleNetVersionFolders_AreNeverListedAsGames`).
- **What you get (Reset).** *Reset this game's settings leaving settings* (2.9.6.10, upstream fe2d754): the game ⚙ › Reset (settings-ui's place for upstream's Reset, #331) now also turns the game's HDR on launch mode and its resolution switch off. Those are RHI Linux's HDR and RES buttons; there is no Settings-wide default for them to follow again, as upstream's do. Each is saved as its own control saves it, and the status line names "HDR and resolution on launch". When the library file can't be saved, the line lists it, and the NVIDIA settings likewise, under "could not reset" with the save's own reason and "The change only lasts until RHI is closed.", never as reset (`ResetThisGamesSettings_WhenTheHdrProfileCannotBeSaved_SaysSo_AndThatItLastsForThisSession`). DLSS › Restore all says the same for its NVIDIA settings. The resolution size picked and the legacy WSI choice stay, as upstream keeps them. RE Framework's Update All choice was already cleared: it is one of the Update All exclusions the reset removes. Upstream's Neural Rendering preset does not exist on Linux, where the NVIDIA settings hold the SR, RR and FG presets only; those are reset with the NVIDIA settings (`ResetThisGamesSettings_PutsTheHdrAndResButtons_AndReFrameworksUpdateAllChoice_Back`).

### #341 — Uninstall game… (2.9.6.10)

Lane `w15/library` (#341–#345). Code: `MainWindowViewModel.{Library,SafeMode,UninstallGame,GameRefresh}.cs`,
`MainWindow.Library.cs`, `ManageCollectionsViewModel.cs`, `RHI.Core/Services/{GameSort,SafeModeGate}.cs`,
`RHI.Platform.Linux/Deployment/{SafeModeService,InstallRecordCheck,LinuxManagedComponentService.RemovalCheck}.cs`,
`RHI.Platform.Linux/Launch/{GameUninstallService,GameLastPlayed}.cs`.

What you get:

- The game's right-click menu ends with **Uninstall game…** (upstream's last entry). The dialog says what happens, when
  RHI's components go, the folder that goes to the Trash, and that RHI's settings and notes are kept.
- **The store first, the mods once the game is gone** (upstream: "Once the game is gone, RHI also uninstalls {0}"): Steam's
  own uninstall, Heroic, Lutris and the game's own uninstaller act first; RHI waits (every 5 s, up to 30 min, as upstream;
  the menu entry turns into **Stop waiting for the uninstall**) and only once the store no longer has the game removes its
  components (each through its own journaled removal) and moves what's left of the folder to the freedesktop Trash.
  Cancelled there, stopped waiting or timed out: nothing changes, mods included.
- **Where RHI does it all** (Steam closed, or no store and no uninstaller) every component is checked first, and the
  folder too (`FolderProblem`); anything in the way refuses before anything changes. Then the components go, then the
  folder. The component check (`RemovalBlockersAsync`) asks each component's own removal, in the order and with the
  retries the real one uses, as a dry run (`RemovalDryRun`): the remover makes all of its own checks (hashes, a file the
  game had there before such as RTX Encore under a Bink name, the Wine prefix, the write gates, a moved game, an earlier
  change still held) and is stopped at its first write (the start of its writes, a tracked file, any `AtomicFile` or
  `FileCleanup` write, a journal entry, a ledger change). A component that got that far is hidden from the ledger for the
  rest of the check, as the real removal would take it, so ReShade under its add-ons is not a refusal. A busy Wine
  prefix also refuses when RHI's Wine settings would have to be undone. Every remover makes all of its refusal checks
  before its first write, so the dry run reaches them: MFG Unlock checks its add-on before putting the game's XeSS files
  back, OptiScaler checks itself before moving Universal MFG Unlocker out of its plugins folder (both through the
  remover's own checks-only mode), and ShortFuse saves a repaired add-on path only after its ReShade and loader checks.
  What a passed component would put back is read by the later checks: NR Cost Scaler puts the owner's runtime back from
  `nvngx_dlssnr_real.dll` (`RemovalDryRun.PlanRestore`, read through by `FileHash`), so ShortFuse under it is not refused.
  The check is one pass in removal order with no retries, as the real removal stops at the first refusal, and a remover
  whose checks throw (a file it can't read) is a blocker. The removers also check, before their first write: Luma
  Framework and the DLSS5 Feeder, that ReShade can come back from its DirectX 9 translation (the translated `dxgi.dll`
  there and unchanged, ReShade's record, the prefix; their own dgVoodoo2 wrapper at `d3d9.dll` is allowed, as they delete
  it first); every ReShade.ini, preset, Engine.ini and renderer.ini they edit, resolved with the link policy their write
  uses and in a folder that takes a new file (RenoDX, Luma, the Feeder, GITC Uplift, HSF and Launchpad's search paths,
  ShortFuse, ReShade in OptiScaler's chain); the shader-pack manifest (ReShade); the prefix and `user.reg` an override
  needs (OptiScaler, Ultimate ASI Loader). Removal-time INI writes keep a user's lock and write through the link they
  tracked. The refusal paths of every remover, before or after its first write, are tabled in the round-4 report.
  RHI's install records that can't be read list no mods, which is not "none": Uninstall game then changes nothing
  (nothing removed, nothing trashed), and after a store uninstall the line says the mods were not removed. An Engine.ini
  Luma created that its removal empties goes only when it is not a link the user made since (a link is written through
  and stays). Only a removal writes Control UE's renderer.ini back through a user's lock; an update leaves a locked
  renderer.ini as the user locked it.
- **A refusal part-way** (the pre-check passed, a real removal still refuses) stops the uninstall at once: nothing more
  is tried, the folder is never moved to the Trash, and the status line names what was removed and what is still
  installed, with the reason.
- **Block Steam updates** is turned off first (`SteamUpdateBlockService.SetAsync(..., false)`, upstream
  `SteamUpdateBlocker.SetBlocked`): neither Steam nor the Trash can take a locked appmanifest. A lock that can't be lifted
  (the password prompt dismissed) changes nothing.
- The game leaves the list; its library state (favourite, hidden, edits, collections) stays.

Linux deviations:

- **Steam.** With Steam closed RHI does it itself: the folder, `steamapps/appmanifest_<id>.acf` and Steam's caches of the
  game (`steamapps/shadercache|downloading|temp/<id>`, upstream `ForgetGame`; never through a link) go to the Trash. Steam
  is asked again right before RHI acts: opened meanwhile, the uninstall is Steam's own. With Steam open, or with **Let
  Steam uninstall it instead**, RHI opens `steam://uninstall/<appid>` and Steam asks to confirm; RHI waits until the
  appmanifest is gone. RHI never closes the user's Steam to do it (upstream closes and reopens Steam): on a Steam Deck or
  in a gamescope session Steam is the session, and only a Steam running under RHI's own HOME counts. Checked: Valve's
  protocol page refuses scripted reads (HTTP 403); the Steam client's `steamui.so` carries
  `Installs.RegisterForShowConfirmUninstall` and the uninstall wizard, which `steam://uninstall/<id>` opens.
- **Heroic and Lutris** have no uninstall link or command, so RHI opens the launcher (`xdg-open heroic://ping`;
  `lutris`, or `flatpak run net.lutris.Lutris` when the game's own launch uses Flatpak Lutris) and the user removes the
  game there; RHI waits until that store's scan no longer finds the game. A scan that failed or skipped something (its
  detector's error or warnings) never counts as "gone": RHI keeps waiting and, at the limit, says it couldn't tell.
  Checked on this machine: Heroic 2.22.4's `handleProtocol` (main.js in its app.asar) knows only `ping` and `launch`;
  Lutris 0.5.23's `parse_installer_url` and `application.py` know `rungame`, `rungameid` and `install` and its command
  line has `--uninstall-runner` only. RHI never runs legendary / gogdl / nile behind Heroic's back.
- **Wine and manually added games**: the game's own `unins*.exe` / `uninstall*.exe` / `uninst*.exe` (top of its folder)
  runs in its prefix with its Wine (`WINEPREFIX`, the game's detected Wine, else `wine` on PATH). An Inno Setup
  `unins###.exe` with its `.dat` beside it runs quietly with upstream's `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART`, and
  the dialog says "RHI runs the game's uninstaller, which doesn't ask again."; any other opens and the dialog says "The
  game's uninstaller opens. If you cancel there, nothing changes." When it ends and the game's exe is gone the mods and
  the rest go; else RHI says it was cancelled and nothing changed.
- **No uninstaller: the folder goes to the Trash.** Upstream refuses a game it finds no uninstaller for; RHI Linux moves
  the folder of a Wine or manually added game without one to the Trash (restorable from the file manager), because on
  Linux many such games are a plain folder with no uninstaller at all. A manual entry is taken out of the library with
  it (its edits stay).
- **The Wine prefix is never deleted.** A folder is trashed only when `GameUninstallService.FolderProblem` lets it, by
  filesystem identity (symlinks resolved, `PathIdentity`): never a drive, the home folder or one of its containers, a
  system folder, a Steam library folder (`GameRootGuard`); never a folder that is or holds the game's prefix or another
  game's folder or prefix, or sits inside another game's folder. Then its whole subtree is scanned without following
  links (`SafeFileEnumeration`): a prefix (`drive_c`, `pfx`, `system.reg`, `user.reg`) or a Steam library (`steamapps`,
  `libraryfolders.vdf`) anywhere in it refuses, and so does a scan that can't finish.
- Upstream's **Epic / EA / Ubisoft / Battle.net / Rockstar** uninstallers are the Heroic and Wine routes here; **Xbox**
  and **itch** games have no route (uninstall them in the installer app / the itch app): RHI says so (upstream's "RHI
  couldn't find an uninstaller for this game…") and changes nothing.
- rhi-cli: `game uninstall "<game>" [--keep-folder] [--ask-in-steam] [--force]` is routed as upstream: without
  `--force` it answers `needs_confirmation` with what would happen. `--keep-folder` on a game with no store or
  uninstaller is refused (it would only be Remove from RHI: `game remove`). Upstream's `uninstall-components` belongs to
  `game remove` (`game remove "<game>" --uninstall-components`), which #329 already routes.

Not ported:

- Upstream's "Delete what's left in the game folder" box in the dialog: on Linux the leftovers always go to the Trash,
  which keeps them restorable (the dialog says so); rhi-cli's `--keep-folder` keeps them in place.

### #342 — Launch in safe mode (no mods), Put mods back (2.9.6.10)

What you get:

- **Launch in safe mode (no mods)** is first in the Tabs Launch drop-down (then a line) and in the game's right-click
  menu above Create shortcut, as upstream. RHI's mods are set aside, the game starts, and they come back by themselves
  once it closes. A game that never shows up (3 minutes, the controller's return-after-game wait) keeps them aside, and
  the bar at the bottom ("… is in safe mode: its mods come back when it closes") has **Put mods back**.
- What is set aside comes from RHI's deployment records only: every loadable file RHI placed (`.dll`, `.asi`,
  `.addon`, `.addon32`, `.addon64`; ReShade's `vulkan-1.dll` too, which turns its Vulkan layer off for this game). A game
  file RHI replaced and kept as `.original` goes back in its place meanwhile. Shaders, presets and configs stay. Mods
  RHI didn't install stay and the status line names them ("Not from RHI, so still active: …").
- While a game's mods are aside RHI changes nothing of it: `SafeModeGate`, asked by `XboxWriteGate.Refusal(game)` and
  by the path checks every file write runs (`XboxWriteGate.Refusal(path)`, `Refusal(paths)`, `ThrowIfRefused`), for any
  path inside the game's folders however it is spelled: installs, updates, removals, DLSS / Streamline swaps and
  restores, shader and INI writes. Shift + Refresh, Uninstall game and a data move are refused too. Only the put-back
  writes there (its renames go through `AtomicFile`, which asks the package protection only).
- One safe-mode change per game at a time: a launch takes the game's transition and the operation gate before its
  first await and holds them while the folder is read and the files move; a second launch (the menu and rhi-cli at
  once) is refused and touches nothing. Put mods back and the close watch take the same transition.
- A file that took a mod's name meanwhile (a game update) is kept as `<name>.during-safemode` (then `-2`, `-3`…), never
  overwritten or deleted.

Linux deviations:

- **Crash-safe through the deployment journal**, not upstream's `safe_mode.json`: the set-aside is one journal
  operation whose undo step (`safe-mode-set-aside`, `SafeModeCompensator`, holding the game and every rename) is
  written before the first rename. Putting the mods back rolls the operation back; when RHI dies meanwhile, start-up
  recovery rolls it back the same way (its recovery notice names "Safe mode launch: <game>"). A game that is still
  running at that start keeps its mods aside: the step is deferred, the session (bar, refusal, Put mods back) comes
  back (`SafeModeService.ResumeKept`), and the mods go back once the game has closed.
- A put-back that fails (a file in use, a folder that can't be written) keeps the session and the refusal; Put mods
  back retries the kept journal entry (`DeploymentJournal.RetryKeptAsync`), and the entry holds only its own game
  meanwhile (`LedgerCommitCheck.HoldsUp` knows safe-mode probes).
- **Launch variables**: the safe mode launch skips RHI's HDR plan, resolution switch, NVIDIA settings and launch
  arguments. A launch RHI starts itself gets RHI's Wine DLL overrides as builtin (`WINEDLLOVERRIDES=<dlls>=b`, after the
  user's own), except where the game's own copy is back in place. A store hand-off (Steam, Heroic, Lutris) can't take
  variables: with RHI's files aside its overrides find no native DLL and Wine loads its own anyway. Launch options the
  user or RHI saved in the store itself (Steam's launch options, #318) are the store's and stay.
- rhi-cli: `launch "<game>" --safe-mode` and `game mods-back ["<game>"]` are routed (out of `ControlAvailability`).

### #343 — Sort the game list, Last played headings, search by installed component, "star" (2.9.6.5, 2.9.6.6, 2.9.6.10)

What you get:

- The sort button right of the search box (Classic+ / Tabs sidebar and Spotlight's search row) cycles **A-Z → Last
  played → Platform**, saved as `GameSortOrder`; its tooltip is upstream's "Game order: {0}. Click for {1}." A search
  still shows the best match first.
- **Last played** is the newest of Steam's `LastPlayed` (every account's `userdata/<id>/config/localconfig.vdf`, each
  app's own value, read only when the file changed) and RHI's own record (`<state>/last-played.json`: a launch from RHI,
  and the close of a safe mode launch). Read off the UI thread when the order is picked, after a launch and when RHI's
  window comes to the front (at most every 30 s).
- Spotlight's covers get upstream's headings in Last played order: Played today, this week (7 days), this month (30
  days), earlier, Never played; covers after a group's first keep an empty line so the row stays level.
- **Platform** sorts by store A to Z (Steam, Heroic/Epic, Heroic/GOG, Lutris, Wine, Manual…), games without one last.
- Typing an installed component or extra finds the games that have it, as whole words like the other tags
  (OptiScaler, ReShade, RenoDX, Luma, ReLimiter, Display Commander, DOF Fix, RE Framework, DXVK, Neural Rendering /
  DLSS 5, MFG Unlock, Universal MFG, RTX Encore, DLSS Enabler, 20/30 FG, ASI Loader, ShortFuse, HSF…), from RHI's ledger;
  a saved custom filter does the same.
- Fixed as upstream: "star" keeps Starfield beside Star Wars Outlaws (a name with a word that starts with the search
  stays next to whole-word matches; the middle of a word, "Kickstarter", still drops).

Linux deviations:

- "Counted playtime": RHI Linux has no playtime counter (upstream's overlay counts the minutes a game is in front), so
  RHI's own record is launches from RHI and the close of a game RHI watched. Heroic's and Lutris' own last played times
  are not read (upstream reads Steam's only).
- The headings are Spotlight's only, as upstream; the sidebar list is not split.

Not ported:

- Upstream's `dgVoodoo2` words: dgVoodoo2 is not in RHI Linux. Council r1: `Tuned` (from the Tune ledger, launch-only
  presets included, read each time so an Untune elsewhere takes it away at once), `Gyro4All` and `BFI` are found now.

### #344 — Manage collections, Ctrl / Shift multi-select (2.9.5)

What you get:

- **Manage** beside "+ Collection" (and **Manage collections…** in a chip's menu, the game menu's Add to collection
  and the bulk menu) opens upstream's window: COLLECTIONS on the left with New, Rename, Move up, Move down and Delete
  (inline name box, "Collection 1" offered; inline delete confirmation), the picked collection on the right with
  **In collection | All games**, a search, a tick per game, **Add all (n)** / **Add all matching (n)** and **Remove all**
  (a second click confirms), "Show more" past 200 rows. Members RHI no longer finds are listed as "not detected".
- The sidebar list (Classic+ and Tabs share it) takes Ctrl / Shift click; right-click on one of several picked games
  opens upstream's bulk menu: Add to collection (each collection, New collection…), Remove from collection (the ones
  that hold any of them), Manage collections….

Linux deviations:

- A missing member's name comes from its library key (a folder game's folder name, a Heroic app name, "Steam app <id>"):
  the key holds no name. The window is an Avalonia window over `ManageCollectionsView`; controller navigation is the
  window's own Tab / arrow focus, not upstream's pad-specific focus code.

### #345 — Shift + Refresh: a full refresh of one game (2.9.6.10)

What you get:

- Select a game, hold **Shift** and click Refresh (or press it with Shift held): after upstream's question RHI forgets
  what it cached for that game (its analysis: engine, graphics API, DLSS / Streamline files; its list facts), finds it
  again with its own store's detector only, swaps that one game in, and drops each component record whose files RHI
  placed are all gone from a folder that is there. Nothing is uninstalled; the game's settings stay; other games keep
  their instances, analyses and records. The status line says what is no longer installed and what was found.
- rhi-cli: `refresh "<game>" [--full]` runs the same and replies with `noLongerInstalled` and `found`.

Linux deviations:

- A record is only dropped when its folder is there (an unplugged drive or a moved game is never "gone"; a moved game
  is Repair after move's) and only for files RHI placed (a game file it swapped in place, or a config, never counts).
- Upstream's "Puts back any of its shaders and addons that are missing" is not part of it: RHI Linux's shader and add-on
  deploys are their own journaled operations and the game's ReShade row offers them.

## Parity notes (upstream 2.9.5–2.9.6.10, lane fixes-components)

Upstream's ReShade, RenoDX/Luma and Extras bug fixes from 2.9.5 to 2.9.6.10, each checked against RHI Linux with a test through the component's install, update or removal. Fixed where the bug reproduced; otherwise the reason it does not apply is below, and the test that pins it is named.

### #354 — ReShade fixes (2.9.5–2.9.6.10)

- **DOOM Eternal (Vulkan), fixed** (2.9.5 `f49c08a7`). The layer manifest names `DISABLE_VK_LAYER_reshade_2` as its off-switch, as upstream and crosire do, instead of ReShade's `_1`, which DOOM Eternal sets to keep ReShade out. It applies under Wine: the game loads the Windows Khronos loader RHI installs beside it, which reads the game's environment as on Windows. Linux deviation: upstream rewrites an installed manifest at every start; RHI Linux writes the new manifest at the layer's next install or update (also DX9 HDR's layer). Tests: `ReShadeChannelTests.VulkanLayer_Manifest_NamesAnOffSwitchDoomEternalDoesNotSet`, `VulkanLayer_Update_RewritesAStockOffSwitch`.
- **Keys that differ only in case, and peak brightness in the mod's spelling, fixed** (2.9.6 `ce1819b9`, 2.9.6.5 `de8af598`). Keys of `[renodx-preset*]` sections are matched case-sensitively (`IniLines.KeyComparison`, also in `RenoDxIniOverrideManager`), so a reshade.ini template with both `toneMapPeakNits` and `ToneMapPeakNits` keeps both through an install and Deploy ReShade.ini. It reproduced worse than upstream: RHI Linux found a Unity mod's `toneMapPeakNits` case-insensitively and rewrote the line as `ToneMapPeakNits`, which the mod does not read, and its removal put the old value back under the wrong spelling. Peak brightness (install, the RenoDX ⚙, Write peak brightness to all games) now reads the spelling from the bytes of the add-on on RenoDX's record (checked on the real add-ons on 2026-12-15: both Unity builds, `renodx-unityengine.addon64` and `.addon32`, hold only `toneMapPeakNits`; `renodx-ue-extended.addon64` and the generic `renodx-unrealengine.addon64` only `ToneMapPeakNits`) (upstream's `SpellingsForMod`; upstream reads every `renodx-*.addon*` beside reshade.ini), writes only that spelling, and when no spelling can be told, the spellings the section has, or both in a new section (upstream). A line of the other spelling that RHI added goes; one that an older RHI Linux re-spelled gets the mod's spelling back and keeps its restore point. Linux deviation: a line of the other spelling the user wrote is kept (upstream deletes it). Tests: `RenoDxInstallTests.TemplateWithBothSpellings_KeepsBoth_InANewFileAndInAMergeIntoAnExistingOne`, `PeakBrightness_UnityMod_WritesItsOwnSpelling_AndRemovalPutsTheModsLineBack`, `PeakBrightness_UeMod_InANewSection_WritesOnlyItsSpelling`, `PeakBrightness_ModOfUnknownSpelling_…`, `PeakBrightness_RepairsALineAnOlderBuildRespelled_…`, `PeakBrightness_UnityMod_LeavesAnOtherSpellingLineRhiDidNotWrite`, `KeySpellings_ComeFromTheAddonsBytes`.
- **Does not apply, the user's own reshade-shaders deleted** (2.9.5 `5ab5bea9`). RHI Linux's packs live in `reshade-shaders/RHI`, owned file by file through its manifest; files there it did not place are refused, and the user's own `reshade-shaders` files are never moved, mirrored or deleted. Test: `ReShadeChannelTests.UsersOwnReShadeShaders_SurviveInstallUpdateAndRemoval`.
- **Does not apply, uninstall deleting ReShadePreset.ini and a locked reshade.ini** (2.9.5). Removal deletes only the files on ReShade's record; ReShade.ini goes only when RHI created it and it is unchanged since, and ReShadePreset.ini and ReShade2.ini are never RHI's. Upstream's lock is the per-game "Keep ReShade.ini updated" switch, which RHI Linux does not have (not ported since 2.8.7, see the 2.8.7 residual notes). Test: `Remove_KeepsReShadePresetIni_ReShade2Ini_AndAReShadeIniTheUserChanged`.
- **Does not apply, installing under opengl32, d3d12, version, winmm or .asi replacing another mod's file** (2.9.5). Every name RHI installs ReShade under is refused while a file it did not place is there ("Foreign DLL protection"). Linux deviation: upstream now asks and keeps a backup; RHI Linux keeps refusing (choose another name, or move the file). Test: `Install_UnderAnyName_NeverReplacesAnotherModsFile` (five names).
- **Does not apply, Deploy ReShade.ini touching locked and hidden games** (2.9.5). The mass deploy runs over the library without hidden games (`HiddenGamesUnattendedTests.ApplyToAll_SkipsHiddenGames_AndTheQuestionCountsOnlyTheOthers`) and only where RHI installed ReShade; there is no per-game lock switch to honour (above). A read-only ReShade.ini is still written and stays read-only, the existing owner rule.
- **Does not apply, ReShade.fxh missing** (2.9.6.3 `875c3856`). Every sync with a pack stages ReShade's core headers from their own pack (#239), whatever packs were downloaded before (`ShaderPackCoreHeadersTests`, `ReShadeChannelTests.CoreHeaders`); DLSS5 Feeder checks its own headers.
- **Does not apply, reinstall under a new name deleting a non-ReShade file at the old name** (2.9.6.5). A reinstall keeps the recorded name and checks RHI's hash there; a rename checks it too. Test: `Reinstall_AfterTheNameChanged_NeverDeletesAnotherModsFileAtTheOldName`.
- **Does not apply, ReShade renamed back and forth at start** (2.9.6.2 `edb78946`). RHI Linux never renames ReShade at start or on a cache load: only the DLL-name picker and Reset DLL names rename it, and an installed ReShade keeps its recorded name (`DllNameTests.Update_KeepsTheRecordedName_EvenAfterTheChoiceChanged_AndRemovalTakesItBack`).
- **Does not apply, removing ReShade while the game runs** (2.9.6.3 `c2dc256a`). While Wine runs in the prefix the removal is refused before its first change, and ReShade's removal is refused while an add-on that needs it is installed, so nothing is taken out first. Tests: `Remove_WhileTheGameRuns_LeavesTheShaderPacksAndEverythingElse`, `InstallAndRemove_WhileWineRunsInThePrefix_AreRefusedBeforeAnyChange`.

### #358 — RenoDX and Luma fixes (2.9.5–2.9.6.10)

- **Luma mods with their own dgVoodoo2, fixed** (2.9.6.10 `354dc4a8`). A Luma zip with `dgVoodoo.conf` had its `D3D9.dll` and `dgVoodoo.conf` skipped as proxy files, so it installed without its wrapper. On a DirectX 9 game it now takes RHI's DX9 dgVoodoo2 path with the package's own wrapper and config (journaled; ReShade moves to dxgi.dll and back on removal; no dgVoodoo2 download), dropped or installed from the Luma row. Linux deviations: the wrapper must be a PE of the game's bitness. A package whose dgVoodoo2 RHI cannot set up this way (the game is not DirectX 9, or it brings only dgVoodoo2's DirectX 8 `D3D8.dll`, which upstream also keeps) is refused before any change with the reason, since RHI Linux has no DX8 translation path. A package's own dgVoodoo2 also wins on a game the manifest lists as needing RHI's (upstream: RHI's is skipped when the archive brings one). An update of such a Luma keeps the dgVoodoo2 already in the game, also on a game the manifest does not list. Before anything changes, every name the translation writes (`D3D9.dll`, `dgVoodoo.conf`, `dxgi.dll`) is checked ignoring case: on Linux another mod's `D3D9.dll` can sit beside RHI's `d3d9.dll`, so any file there but RHI's verified ReShade refuses the install, and the wrapper and config are never copied over a file. This applies to RHI's own dgVoodoo2 too. Tests: `LumaFrameworkDeploymentServiceTests.DroppedLumaWithItsOwnDgVoodoo_OnADx9Game_InstallsItsWrapper_AndRemovalPutsReShadeBack`, `DroppedLumaWithItsOwnDgVoodoo_ItCannotUse_IsRefusedBeforeAnyChange`, `Dx9Translation_AnotherModsFileUnderANameItWrites_AnyCase_IsRefusedAndLeftAlone`, `DownloadedPackageWithItsOwnDgVoodoo_OnAListedGame_WinsOverRhisDgVoodoo`, `BundleInstalledLuma_OnAnUnlistedGame_UpdatesFromADownload`.
- **UE-Extended database keys, ported** (2.9.6.10 `ef394419`, Maintenance). `RenoDxUnrealDbEntry.ParsedUpgrades` reads an entry's `Upgrades` as upstream does, for any `Method` (`Proxy_Revert_State`, `Upgrade_…`, upstream's other direct `[renodx]` keys; a bare format gets `Upgrade_`); the UE-Extended install writes them over the value there, as upstream's forced write. Linux deviations: only plain INI pairs are written, and the keys are owned on the record, so removing RenoDX puts back what was there. Not ported: upstream also added `Proxy_Revert_State` to the empty `[renodx]` placeholder keys it writes for the generic Unreal add-on (`ApplyRenodxKeyPlaceholders`). RHI Linux writes no placeholder keys for the generic Unreal or Unity add-ons (not ported since #15), and the add-on fills in its own defaults on first launch, so there is no list to add it to. Tests: `RenoDxUeExtendedHdrTests.DatabaseUpgrades_ProxyRevertStateAndOtherKeys_…`, `ParsedUpgrades_ReadsUpstreamsTokens`.
- **Control (Epic), fixed** (2.9.6.4 `d511cc9b`). Epic's copy is "Control", which upstream's manifest maps to the wiki name "Control Ultimate Edition"; it got the mod but not the install question or the DLSS and renderer.ini steps. The game is now Control UE when its name, manifest name or wiki name is. Linux deviation: upstream keys the question on the mod's add-on as well; RHI Linux keeps the title rule (its post-install also requires the add-on). Tests: `ControlUePostInstallTests.EpicControl_…`.
- **UE games on two stores, fixed** (2.9.5 `36edb205`, issue #138). The Engine.ini platform folder follows the copy's store: an Xbox install WinGDK only, other stores Windows, WindowsNoEditor, then WinGDK (the My Games lookup too). Under Wine the two copies usually live in separate prefixes, so this matters where both ran in one prefix. Tests: `EngineIniStoreFolderTests`.
- **Does not apply, games sharing a RenoDX mod getting each other's link** (2.9.6.10 `37ffd42c`). RHI Linux's catalogue entries are immutable records (`RenoDxModEntry`); a per-game change (manifest snapshot override, Unity links) is a copy made with `with`, never a change to the shared entry.
- **Does not apply, Source engine mod shown installed when its DXVK copy failed** (2.9.6.10 `94711a73`). RHI Linux does not install the Source engine mod yet: its DXVK chain is not set up on Linux (#286), and the install is refused with that reason.
- **Does not apply, RenoDX record left when the name differs only in case** (2.9.6.3 `176ee511`). Records are keyed by store id or install path (`GameRecordKey`), never by name, and found and removed through the same key.
- **Does not apply, releases-only Luma mods unmatched after the first background check** (2.9.6.3 `176ee511`). There is one Luma catalogue fetch, which always merges the release assets with the wiki (`LumaCatalogService.FetchAsync`); no background path reads the wiki alone.
- **Does not apply, Luma replacing OptiScaler, DXVK, Special K or ENB without warning** (2.9.5). Luma's proxy, ReShade and DLSS files are skipped, and a package file over a file RHI did not place refuses the install ("Foreign Luma protection"). Tests: `Install_LeavesAnotherModsProxyUntouched_AndRemoval_KeepsTheUsersShadersAndReShadeIni` (dxgi, d3d11, d3d9), `Install_ProtectsExternalPackageTargetWithoutMutatingIni`.
- **Does not apply, Luma off deleting the user's shaders** (2.9.5). Removing Luma deletes only the files on its record, and the package's ReShade.ini is never placed. Tests: as above, and `Upstream288Pins.Pin288_Remove_DeletesOnlyTheRecordedFiles`.

### #366 — Extras fixes (2.9.5–2.9.6.10)

- **Does not apply, DLSS Enabler detected as OptiScaler** (2.9.5 `ce84be25`). Upstream took DLSS Enabler's own OptiScaler.ini as a sign of OptiScaler; RHI Linux identifies OptiScaler only by its DLL's version resource (#154). Test: `DlssEnablerNotOptiScalerTests`.
- **Does not apply, RE Framework, ASI Loader and other dinput8 mods overwriting each other** (2.9.5). ASI Loader refuses a name another RHI component holds, and RE Framework refuses a dinput8.dll it did not place. The name pickers show which names are taken, as upstream: the extras' pickers list a taken name greyed with the component that holds it (#284). Linux deviation: ReShade's DLL-name picker leaves a taken name out of its list instead of greying it. Tests: `UltimateAsiLoaderDeploymentServiceTests.Install_AsDinput8_WhereRhisReFrameworkIs_IsRefusedAndChangesNothing`, `REFrameworkDeploymentServiceTests.Install_ProtectsExternalDinput8BeforeNetwork`, `DllNameRenameTests.RenameOptions_HideTakenNames_AndARefusalLocksTheName`.
- **Does not apply, removing ASI Loader deleting the chained mod's ini** (2.9.6.3 `6b8c50a7`). RHI Linux's ASI Loader owns only its proxy and never deletes `<name>.ini`. Test: `Remove_AfterChainingSpecialK_KeepsItsIni_AndPutsItsDllBack`.
- **Does not apply, DLSS Enabler replacing a game file without backup** (2.9.5). An existing DLL under the chosen name refuses the install before any download (`StandaloneDlssEnablerDeploymentServiceTests.Install_BlocksExternalProxyBeforeNetwork`).
- **Does not apply, Universal MFG Unlocker as bink*.dll replacing the game's video DLL** (2.9.5 `eda3607f`). The Bink names are not offered on Linux (`Rtx40MfgStandaloneDeploymentService.SelectableProxyNames`); RTX Encore keeps the game's Bink DLL as `*Hooked.dll` (#280).
- **Does not apply, 20/30 FG Unlock losing XeSS and log settings, and an old install's update replacing another mod's version.dll** (2.9.5). An update keeps the user's `dlssg_sm86.ini` and carries the ⚙'s settings into a new release's file; moving a retired name to version.dll is refused when version.dll is taken (`Dlssg2030UnlockDeploymentServiceTests.Update_PlacesNewPackageFiles_DropsTheOnesTheReleaseNoLongerShips_AndKeepsTheUsersIni`, `OldSingleDllInstall_WithTheUsersIni_KeepsIt`, `SettingsWritten_AreCarriedIntoTheNewReleasesIni_AndRemovalTakesIt`, `OldInstallUpdate_WhereAnotherModHoldsVersionDll_IsRefusedAndLeavesIt`).
- **Does not apply, uninstall leaving mods from older RHI versions** (2.9.5). A record without its proxy name is removed with every file it owns (`ProxylessRecordRemoval`, w12; `RecordWithoutProxyName_Remove_AlsoTakesThePackageFiles`).
- **Does not apply, RTX Encore replacing the game's XeSS files at every start** (2.9.6.3 `2d253edc`). RHI Linux places Intel's files only at install and update, and never overwrites a backup it already holds, so a game file put back is left alone. Not ported in this lane: the RTX Encore ⚙'s new **Game's Intel files** (Replace / Keep) choice and Wuthering Waves' Keep default, a feature that came with the fix; #363 ports it.
- **Does not apply, DLSS Fix removing other early-load add-ons** (2.9.5 `eda3607f`). RHI Linux has no DLSS Fix installer, and its `LoadFromDllMain` editor (`ReShadeIniTokenEditor`) adds and removes only its own entry.

## Parity notes (upstream 2.9.5–2.9.6.10, lane extras-fg)

### #361 — HSF: XeMFG engine, keys, test builds, HSF 0.12, OpenGL, Generic Depth (2.9.6–2.9.6.10)

- **Frame generation engine** (2.9.6.2 `bb4658b8`): HSF's ⚙ has DLSS-G / XeMFG when the installed build offers XeMFG
  (its HSF.ini template carries `FgEngine=xemfg`). The choice is written into the game's HSF.ini, journaled.
- **HSF keys** (2.9.6.2 `cfa0793b`, 2.9.6.4 `92a6cb54`): frame generation on/off, multiplier (F7 when unset, as HSF), OSD
  and Overlay corner. Settings › Components › **GITC Uplift and HSF keys** (upstream's card name) holds the keys for every
  game: a new HSF.ini gets them at install, and **Write keys to all** puts them in every HSF game. HSF's ⚙ sets them per
  game. A key taken by another HSF key is cleared, as upstream.
- **Test builds by drag and drop** (2.9.6.2): an HSF zip dropped on RHI with a game selected installs (or replaces RHI's
  HSF) as a test build. Update leaves it alone until HSF publishes a release newer than the one out when it was dropped,
  then puts the release in; the game's HSF.ini settings are kept. A zip that isn't an HSF build is refused. As upstream's
  `BetaPathFor`, a build's own DLLs at the zip's top level (XeMFG's `libxess_fg.dll`, `libxell.dll`) go beside HSF.ini. A
  game's own copy of one is kept as `<name>.hsf-game-copy` and comes back on removal, and when a release replaces the
  build. The test-build label is written in the same record write that commits the files.
- **HSF 0.12** (2.9.6.10 `b2e1cc3c`): HSF 0.12 and newer unlock RTX 20 / 30 / 40 themselves. Upstream's end state offers
  Universal MFG Unlocker with HSF on no card and for no HSF version, so the HSF row's offer is gone. Before 0.12 the mod
  is added from its own row.
- **OpenGL** (2.9.6.10 `cec12c90`): an OpenGL game takes HSF only from a build that has OpenGL support (its add-on
  imports `glImportMemoryWin32HandleEXT`). An older build is refused with that reason, at install and when a release or
  a dropped build would replace the installed HSF.
- **Generic Depth and HSF_safe_try.ini** (2.9.6.3 `75d17058`): HSF reports PROBLEM without ReShade's Generic Depth
  add-on, which RHI Linux's ReShade.ini turns off by default (`DisabledAddons=Generic Depth,Effect Runtime Sync`). Install
  and update take Generic Depth out of `DisabledAddons`; removal puts RHI's default back. A ReShade.ini that is a link
  is edited, and rolled back, at its target, under ReShade.ini's one link rule: a same-name file in the game or in the
  user's ReShade config folder. Any other link refuses the removal before anything changes. Removal also deletes
  `HSF_safe_try.ini`.
- Linux: OpenGL support is read from the downloaded build, so an older build is refused after the download, where
  upstream greys the button out first. Settings uses press-a-key boxes; HSF's ⚙ uses a list of keys.
- **HSF Monitor** (2.9.6.10): while this game's `HSF_streamline\hsf-monitor.exe` runs, removing HSF and dropping a test
  build stop with upstream's "close HSF Monitor" before anything changes. RHI Linux finds it among the user's processes
  in `/proc`: an argument naming `hsf-monitor.exe` is resolved as Wine would (a drive path through the game's prefix,
  `dosdevices` links and `drive_c` for C:; a Unix path; a path relative to the process's working folder) and compared
  with this game's monitor by canonical path. Install and update carry on, as upstream. Linux: Windows locks a running exe; Linux doesn't, so deleting would not fail. But the monitor would go on
  running on files that are gone, and could write `HSF_streamline` back.

### #362 — Universal MFG Unlocker 1.7.1, MFG Unlock 1.10, 20/30 FG Unlock 0.4.2/0.4.3, DLSS Enabler settings (2.9.5–2.9.6.10)

- **RTX Hair** (Universal MFG Unlocker 1.7.1): in DirectX 12 games on an RTX 30 or RTX 40 card, or a card RHI can't read,
  the install also places Microsoft's `dxcompiler.dll` and `dxil.dll` beside the exe, from the latest
  microsoft/DirectXShaderCompiler release (`dxc_*.zip`, `bin/x64`). They're in the mod's record, so removal takes them.
  The game's own copies are never replaced or removed. An install from before gets them with its next Update. The ⚙'s
  RTX Hair section says which files are there and why, and RTX Hair On/Off writes `Universal=0` under `[RtxHair]` in
  `RTXMFG.RtxHair.ini` (journaled; an update keeps it). The card comes from RHI's NVIDIA detection.
- Linux: the zip must match the SHA-256 digest GitHub publishes for it (upstream checks none). Without a digest the
  files are not placed, and the mod installs without them, saying why. A newer Microsoft release is not pulled into
  existing installs (upstream refreshes RHI's copies at start); reinstall to get it.
- **MFG Unlock 1.10** (2.9.6.6): method names DLSS-G / XeMFG / XeMFG DLSS-G, the **Add frame generation** setting
  (`[DLSSG] AddFrameGeneration`), and a 32-bit game refused with upstream's reason (the mod is 64-bit only).
- **20/30 FG Unlock 0.4.2 / 0.4.3**: Super Resolution gets Auto-PERF, Auto-INT8, M-PERF and L-PERF; new Ray
  Reconstruction and Log detail settings. All of them are written to `dlssg_sm86.ini` and carried into a new release's
  file on update.
- **DLSS Enabler ⚙** (2.9.5 `ce84be25`): frame generation and overlay settings in `dlss-enabler.ini` (upstream's
  4.10.0.23 template, UTF-8 without BOM, CRLF), journaled. Linux: the file is created at the first change, not at
  install.
- **Used with HSF** (2.9.6.10 `b2e1cc3c`): with RHI's HSF in the game, Universal MFG Unlocker's ⚙ says HSF is there (pick
  the multiplier in HSF's tab), that HSF 0.12 and newer unlock RTX 20 / 30 / 40 by themselves and step aside while the
  unlocker is installed, and, in a 64-bit game, that in DirectX 12 games with HSF it only loads as version.dll.
  Linux: upstream's "No RTXMFG-XeSS folder" note is left out, because RHI Linux keeps the XeSS files beside HSF. RHI
  Linux's Universal MFG Unlocker is 64-bit only, so upstream's 32-bit `HSF_streamline\mods` placement has no case here.
- Not ported, **DLSS 5 sections** (MFG Unlock 1.12, Universal MFG Unlocker): upstream puts `nvngx_dlssnr.dll` beside the
  exe for the mod, shared with other components. RHI Linux keeps one owner per `nvngx_dlssnr.dll` (#157), so the mod's
  DLSS 5 tab gets the DLL from a Neural Rendering method instead.

- **OptiScaler notes** (2.9.6.x): beside RHI's stable OptiScaler (0.9), a proxy install's ⚙ warns that the mod doesn't
  support it. As an OptiScaler plugin it says that a recent OptiScaler nightly shows the mod's DLSS presets and DLSS 5
  in an "MFG Unlocker" tab. Moving into OptiScaler's plugins folder and back keeps the RTX Hair files owned. The move
  out never takes a name kept free in the game (Cyberpunk 2077: version.dll, winmm.dll).
- Linux, **DirectX 11**: refused. Upstream installs the mod in DirectX 11 games, where only its menu and DLSS 5 tab run.
  With the DLSS 5 sections not ported (above), the mod would do nothing there.
- Bink names: upstream's bink*.dll routes keep the game's Bink DLL as `<name>Hooked.dll`. RHI Linux doesn't offer the
  Bink names for Universal MFG Unlocker (see #366, "Universal MFG Unlocker as bink*.dll"); RTX Encore keeps the game's
  Bink DLL that way (#280).

### #363 — RTX Encore: presets, games without DLSS, the game's Intel files, NR 310.9.16, dxgi.dll warning (2.9.6–2.9.6.10)

- **Presets** (2.9.6.3): six named slots at the top of RTX Encore's ⚙, shared by every game: Apply, Save current or
  Overwrite, and rename or clear. Stored per user in `rtx-encore-presets.json` under RHI's config folder. Apply writes
  every saved setting into the game's `rtx-encore.jsonc` in one journaled write.
- **Games without DLSS** (2.9.6.x, RTX Encore 2.x): RTX Encore is no longer refused in a game without DLSS of its own
  (the #158 rule). Its install adds NVIDIA's `nvngx_dlss.dll` 310.9.16 where the game has no DLSS. Where it has no DLSS
  frame generation and no Streamline, it also adds Streamline 2.14.16 and `nvngx_dlssg.dll` 310.9.16, each checked
  against the SHA-256 builds RTX Encore accepts. Never over a file already there. Nothing beside RHI's OptiScaler, and no
  frame generation files beside RHI's HSF. The files are in RTX Encore's record, so the DLSS section, Quick Apply and
  batch leave them alone and removal takes them; one the game replaced since stays. The ⚙ gets upstream's **Games
  without DLSS** section: Upscaling (None / DLSS / XeSS / NIS / FSR 1), Output, Motion estimation and Frame generation.
  It also says which NVIDIA files RHI added. Presets carry these settings.
- Installing or updating HSF or OptiScaler after RTX Encore takes out RTX Encore's files that would now sit beside their
  own: frame generation beside HSF or OptiScaler, upscaling beside OptiScaler, either beside the game's own. This is
  upstream's reconcile, so the order of installs doesn't matter. Only RHI's unchanged copies go, journaled on RTX
  Encore's record. Linux: upstream also re-checks at start (a game update that brings its own DLSS); RHI Linux does it
  when HSF or OptiScaler changes, and a copy the game replaced is the game's from then on.
- **dxgi.dll warning** (RTX Encore #133): with ReShade as dxgi.dll and the frame generation files in, the install message
  and the ⚙ warn that DLSS-FG can crash at startup. It's a warning, not a block, as upstream.
  Linux: the warning is in the install message, not a dialog with "Don't show this again".
- **Game's Intel files** (2.9.6.3 `2d253edc`): Replace (default) or Keep, per game. Keep puts the game's own XeSS files
  back from their backups and leaves them alone. The manifest's `encoreKeepGameIntelFiles` games default to Keep.
- RTX Encore's changes to its files and record run one at a time: install, update, removal, the game's Intel files, the
  Neural Rendering file, presets, ⚙ settings and the NVIDIA files' reconcile. A ⚙ setting chosen while another change is
  under way (the Intel files wait for Intel's SDK download) doesn't freeze the window: its row is greyed out until the
  write lands. Presets' Save current / Overwrite is greyed out meanwhile too, and reads the settings in that same queue,
  so a preset saved right after a change holds the new value.
- **Neural Rendering 310.9.16**: the file is NVIDIA's own 310.9.16 (SHA-256 `2BC19BC0…E28789F`, checked against the
  download from rhi-repo `dlssnr-310.9.16-nvidia`). An install with RHI's earlier 310.8.0 or the modified 310.9.16 copy
  is upgraded at its next Update.

### #364 — Extras grouped, conflicts, anti-cheat, Detailed/Compact, Hide, mod-bundled ASI Loaders, Cyberpunk names (2.9.5–2.9.6.10)

- **Grouped by what the game needs**: HSF and RTX Encore under "Frame generation in any game". DLSS Enabler, Universal
  MFG Unlocker, MFG Unlock and 20/30 FG Unlock under "Games with DLSS frame generation". Each row says which GPU, game and
  API it needs.
- **Conflicts blocked**: upstream's 14 pairs. A row whose partner is installed says "Remove X first" instead of Install,
  with upstream's tooltip ("… is installed in this game and can't be used together with …"). Every install path
  refuses with the name of the component to remove: OptiScaler's (Control Ultimate Edition's route too) and HSF's.
  As upstream reads the game folder, an extra put there by hand counts too, looked for only where it loads from and for
  the game's bitness: MFG Unlock and HSF as add-ons in ReShade's active add-on folder (`AddonPath` included); OptiScaler,
  RTX Encore and 20/30 FG Unlock under their DLL names beside the exe, and RTX Encore also as `rtx-encore.asi` in an ASI
  loader's `plugins/` or `scripts/` folder. A backup copy elsewhere in the game blocks
  nothing, and the refusal names the file put there by hand, so it can be removed.
- Linux: DLSS Enabler and Universal MFG Unlocker have no detection of a copy installed by hand, so only RHI's count.
- **Anti-cheat warning**: for a game on the manifest's anti-cheat list, Universal MFG Unlocker, MFG Unlock and 20/30 FG
  Unlock ask before they install. Each mod has its own "don't ask again" (upstream's design), not one per game.
- **Detailed / Compact** and **Hide this component**: per user, in `extras-view.json` under RHI's config folder. Hidden
  rows go behind "Show hidden (n)" and come back with Show again.
- **ASI Loaders that come with mods**: a mod's own Ultimate ASI Loader is taken over when you install ASI Loader. The
  mod's copy is kept as `<name>.original` and comes back when you remove it. A newer bundled loader than RHI's is left
  alone.
- **Cyberpunk 2077**: `version.dll` (Cyber Engine Tweaks) and `winmm.dll` (RED4ext) are never offered or used by RHI's
  proxies. A component whose saved or default name is one of them moves to a free one and says so.
- Detailed / Compact is in the Tabs and Spotlight layouts, as upstream.
- Linux: the ASI Loader row and the ⚙ dialogs have no Hide. A hidden row keeps its buttons while shown. OptiScaler stays
  in Components. A bundled loader is taken over when you press Install, not in the background.

### #365 — Gyro4All in the game ⚙ › Controller (2.9.6.6–2.9.6.10)

- **What you get**: the game ⚙ has upstream's Controller group with Gyro4All (gfgerard/Gyro4All). Install as winmm.dll,
  version.dll or gyro4all.asi (with an ASI loader), Update, Remove, Manage with RHI (takes over a copy installed by
  hand), and a link to the games list. The game's Visual C++ runtime files older than 14.40 (which turn the gyro off) can
  be renamed so the Wine prefix's newer ones load; they come back on removal. Gyro4All's own settings (`gyrolib.ini`,
  `Gyro4All.ini`) are never overwritten and stay after removal. Refused for native Linux games, games on the anti-cheat
  list and unknown architectures. rhi-cli `gyro4all status|install|adopt|uninstall|fix-runtimes` works (no longer
  `not_available`), with upstream's reply.
- Linux: the zip must match the release's `SHA256SUMS.txt` and GitHub's digest when published (the two must agree), and
  the DLL must say it is Gyro4All. Proxy names get a Wine
  `native,builtin` override. The runtime check reads the prefix's `system32` / `syswow64`.
- Linux, **Steam Input**: for a Steam game the group says whether Steam Input may already take the controller's gyro,
  read from the game's `UseSteamControllerConfig` in Steam's `localconfig.vdf` ("0" = off). Not checked against a live
  Steam client.
- Not ported: the controller icon in the game header. ~~rhi-cli's VAC confirmation: RHI Linux doesn't detect VAC; games
  on the anti-cheat list are refused instead.~~ Superseded (council r2): since council r1 the first Gyro4All install asks
  the window's VAC question too, and rhi-cli answers `needs_confirmation` until `--force`.

## Parity notes (upstream 2.9.5–2.9.6.10, lane tune)

### #347 — Tune presets: Tune / Tuned, the plan preview, RHI Tuned, Settings › Tune presets (2.9.6.3, 2.9.6.6, 2.9.6.10)

- **What you get.** A **Tune** button after the game's ⚙ beside its name in Classic+, Tabs and Spotlight (upstream's
  place; blue, **Tuned** purple as upstream's TunedLook). One preset shown: Tune plans with it; several: a menu with each
  preset and **Edit presets...** (Settings › Launch & presets). The button shows while Show on game pages is on and a
  preset is shown, or the game is tuned; never for a native Linux game.
- **The plan preview** (upstream's `TunePlanner`, same order: ReShade, HDR mod, limiter, DOF Fix, API wrappers,
  OptiScaler, the other Extras, Neural Rendering, DLSS / Streamline files, NVIDIA settings) lists **Changes** and
  **Skipped** with why: already installed, the row's own reason (no RenoDX mod, anti-cheat, API, bitness...), Luma /
  RenoDX or ReLimiter / Display Commander already in, no such DLSS file, DLSS 1, already that version, the NVIDIA
  Override on, a setting the game's launch doesn't take. Nothing runs before **Tune** is pressed; the summary lists
  Done, Didn't work and Skipped. Nothing changed = the game isn't marked tuned.
- **Tune installs through each component's own step**: `ConfirmComponentInstallAsync` and `InstallComponentAsync` /
  `RemoveComponentAsync` in `MainWindowViewModel.ComponentActions.cs`, the ones the rows and rhi-cli use, so the
  manifest warnings, the install notices, the DX9 HDR / F5 / Control UE questions and every refusal apply (with the
  VAC notice since w15/reshade: each Tune step asks it, unless "Don't show this again for this game" was ticked). In
  the window each install asks as its row does; rhi-cli settles them all before anything changes (`needs_confirmation`,
  or `--force`). Tune never writes a component's files itself. DLSS / Streamline files go through Quick Apply
  (`LinuxDlssDefaultsService.ApplyDefaultsAsync`, one slot at a time) with its owner and stack rules.
- **Tuned / Untune** removes only what Tune added and puts back what it changed, as upstream: components newest first
  (what an install brought with it too, e.g. the ReShade an add-on needed), each DLSS / Streamline file Tune swapped,
  the launch settings' values before. What stays, and says so: a component installed before Tune (skipped as Already
  installed), one removed and installed again since, a DLSS file or a setting changed since tuning, a different Neural
  Rendering method, ReShade in a Vulkan game (shared, as upstream).
- **The record is a durable per-step ledger** (RHI Linux; upstream saves one summary at the end). In tune-presets.json each
  step is written before it runs, with exactly what it will own, and marked done once it lands. A component step saves
  the install identity its records will carry (`InstallId` in deployments.json; every new record the install writes for
  the game carries it, ReShade under an add-on too; updates keep it, a remove and install again gets a new one). A DLSS /
  Streamline swap saves every target's exact path, the hash it had, a copy of its bytes in RHI's data folder
  (`tune-backups`), and the digest of the staged payload it is about to write. So a step RHI stopped in is recovered by
  matching, never by timing: records carrying its identity are Tune's (one entry each, saved before Untune undoes them),
  a file is Tune's only while it holds the digest Tune wrote or staged (a user's build, even of the same version, stays).
  An entry without an identity never removes a record. Tune refuses before any change when the file can't be read or
  written. Untune works through the ledger newest first: an entry put back, or kept on purpose because the user changed
  it, leaves the ledger; one that failed stays with why, the game stays Tuned, and the next Untune finishes it. The
  summary always shows. Two RHI windows on one profile: every save and each whole Tune or Untune hold an flock on
  `tune-presets.json.lock`, the ledger is read again under it, and a save changes only its own games' entries. A Tune
  asks all its installs' questions first, with nothing held, each against the game as the plan's earlier steps will
  leave it (ReShade, then Universal MFG's ReShade warning); it then waits for the hold without blocking (Cancel stops
  it) and checks what the answers covered again: if anything changed meanwhile (another window, the game) it lets go,
  plans again and asks again before changing anything. The user's own answers are no change: a step they said no to
  stays declined for the whole run (shown under Skipped), and "Don't show this again" ticked on one of the questions
  doesn't count as one. A save from the window (a preset edit) never waits: while
  another window has the ledger it says so, and nothing changes. Pre-Tune copies: made before their entry is saved, they go again on a failure or a cancel; at start, copies
  no entry names are deleted. A copy an entry names, and its entry, only go through Untune or an explicit removal: a
  game folder that isn't there may be on an unplugged drive. Remove from RHI keeps the ledger and its copies (the game
  can come back); with "Also uninstall" (and rhi-cli's `--uninstall-components`) the game is untuned first. Uninstall
  game (#341) untunes first too: before anything changes it refuses when Untune would (the ledger can't be read or
  another window has it, whether this window saw the game tuned or not; where RHI does it all, a file Tune must put back
  whose own copy is missing or changed), RHI runs Untune (on the ledger read again under its hold) before the mods go
  and never trashes the folder while anything stays tuned; where the store or the game's uninstaller goes first,
  Untune runs once the game is gone, the copies of its gone files go with their entries, and an Untune that can't
  finish stops the uninstall there (the folder and the game's entry stay, to try again).
- **Upstream 2.9.6.10's fix**: Untune turns the NVIDIA Override off again when Tune turned it on (tested).
- **RHI Tuned** is upstream's: ReShade, RenoDX, ReLimiter, DOF Fix (eligible UE games), the newest DLSS SR / RR / FG and
  Streamline, presets M (SR), F (RR), B (FG). It can't be deleted; Reset puts its settings back (name, place and
  hidden state kept).
- **Settings › Launch & presets › Tune presets** (after Display modes, the placement table above): Show on game pages
  (Off / On), each preset with its step count, hidden and tuned-games marks and a tooltip of what it does, **Edit...**
  and a **⋯** menu (Rename, Move up, Move down, Hide / Show, then red Reset for RHI Tuned or Delete), **Add preset** (up
  to 10, names up to 24 characters, copied from RHI Tuned). The editor is a ⚙ on the shared layout, two per row, every
  choice saved at once (upstream's sections: Components, OptiScaler, More Extras, Neural Rendering, DLSS and
  Streamline files, DLSS presets, DLSS render scale, Multi Frame Generation (RTX 50), Driver settings).
- **What a preset holds** keeps upstream's fields and stored values (`TunePreset`, `TuneItemKeys`), so the words are
  the same in rhi-cli: ReShade, HdrMod (RenoDX, Luma, RenoDX else Luma), FrameLimiter, DofFix, OptiScaler with its DLL
  name, Extras by upstream's ids with an option, NrMethod (Auto = GITC Uplift, RHI Linux's pick for every game),
  DlssSr / DlssRr / DlssFg / Streamline (Leave, Newest, a version, NVIDIA Override), and the NVIDIA items. Extras come
  from rhi-cli's target table, so an Extra a later lane gives a component kind is offered without a change here; an id
  or key this build doesn't know is kept and skipped with why.
- Saved as `tune-presets.json` in RHI's config folder (upstream: settings.json "TunePresets"), through the atomic JSON
  store; an unreadable file is copied aside and never written over. A file an older build wrote loads (tested with
  2.9.6.3's shape, a retired NR method and keys from later builds). Tuned records are by library key and follow a game
  whose key an older build wrote.
- `rhi-cli tune list | options | game <game> [--preset] [--dry-run] [--force]`, `untune <game> [--dry-run]` and
  `tune preset add | edit | rename | move | hide | show | reset | delete` have upstream's replies (`changed`, `tuned`,
  `plan`, `skipped`, `done`, `failed`, `putBack`, `left`, `preset`). `tune options` adds `notOnLinux`.
- **Linux deviations.**
  - *Driver settings are the game's launch settings* (lane driver-displays' verdicts): DLSS presets, render scales and
    RTX 50 Multi Frame Generation (FG Mode, Frame Count, Dynamic Max Frame Count, Dynamic Target Frame Rate) are the
    game's NVIDIA settings handed over as DXVK-NVAPI variables (#211); FPS limit is the per-game FPS limit
    (`DXVK_FRAME_RATE` / `VKD3D_FRAME_RATE`, #310); LOD bias and anisotropic filtering are Texture Filtering
    (`DXVK_CONFIG`, #373; DXVK's −2.000 to +1.000). Each is skipped, with why, where the game's page doesn't offer it
    (no NVIDIA card or a launch that takes no variables, no frame-generation file, MFG off RTX 50, DirectX 12 for
    texture filtering). A frame generation mode keeps only its own values (as the game's dialog), so the plan skips a
    Frame Count without Fixed and a Dynamic value without Dynamic, and Tune saves and puts back the four MFG values
    together.
  - *NVIDIA Override* is the game's "newest DLSS from the driver" setting, one switch for every DLSS file (upstream: one
    per file). Tune turns it on for any file set to NVIDIA Override; Untune turns it off.
  - *Untune leaves a value changed since tuning* (the value Tune wrote is recorded), where upstream writes back over it.
  - *Custom* DLSS / Streamline files: RHI Linux has no Custom DLSS folder, so the plan skips them, saying so.
  - *Neural Rendering version pins* in a preset: RHI Linux installs the latest add-on and NR DLL (rhi-cli has no pins
    either, lane cli); a preset with a pin skips the step and says so.
  - *Extras' DLL names*: the ASI Loader, RTX Encore, DLSS Enabler, Universal MFG Unlocker and 20/30 FG Unlock take one
    (set through each row's own setter before the install, put back on Untune while the Extra isn't in the game).
- **Not ported (no Wine/Proton equivalent; checked: RHI Linux writes NVIDIA settings only as DXVK-NVAPI launch variables
  and has no NVIDIA driver profile, UPSTREAM lane driver-displays #373):** VSync, tear control, low latency, Smooth
  Motion with its APIs and flip pacing, power mode, per-game G-SYNC, ReBAR with its mode and size, and texture
  filtering quality. The editor doesn't offer them; a preset that holds one skips it ("An NVIDIA driver profile
  setting; there is none under Wine/Proton") and rhi-cli refuses to set one. DXVK, dgVoodoo2 and BFI Presenter
  Extras follow rhi-cli's targets (not on Linux / not yet) and are named in the editor's note.
- Depends on lanes still in flight (the preset fields carry through as they land): ReShade channels and the add-on
  picker (#349–#353: the ReShade step uses the game's channel), Extras and frame generation (#361–#365: BFI Presenter,
  dgVoodoo2, Gyro4All), Neural Rendering and OptiScaler (#369 #370: NR methods and pins, Neural Sliders), Uninstall game
  (#341).

### #348 — Custom DLLs: your own DLLs in games, under a name you pick (2.9.6.3)

- **What you get.** Settings › Tools & Maintenance › Tools has **Custom DLLs** after the folder buttons; it opens the
  custom DLL folder (`Custom/DLLs` in RHI's data folder; upstream: `%LocalAppData%\RHI\Custom\DLLs`). Extras ends
  with the **Custom DLLs** row: **Info** opens the folder, **Install / Manage** opens the picker (each DLL of the
  game's bitness with a tick and an **Install as** name: upstream's standard proxy names, then ASI Loader's, without
  names another RHI component holds), **⚙** shows each DLL's state (up to date, a newer file waiting, gone from the
  folder, changed outside RHI, gone from the game) with Remove and Open folder, and **✕** removes them all.
- Several per game. The game's own file under the name is kept as `<name>.original` and put back on removal; a name
  whose file and `.original` are both there is refused. A copy changed by hand is the user's: its removal leaves it
  (and its override) and says so.
- **No component overwrites a custom DLL**: they are files of the game's ledger record (`CustomDll`, one record per
  game), so every component's "held by another RHI component" check refuses the name (tested with DLSS Enabler's
  version.dll), and a custom DLL can't take another component's name.
- **Updates**: a newer file of the same name in the folder is copied to every game that has it, at start and about two
  seconds after the folder changes (hidden games left out, running games next time; while another operation runs, the
  pass waits for it and then runs once). A copy replaced by hand is left alone; a deleted one isn't put back (dropped, and
  the game's own file returns). Each pass first copies the folder's file to a staging copy, checks that copy whole (PE
  header, optional header of its machine, every section inside the file) and that the file didn't change while it was
  copied, then puts those same bytes in every game, and never into a game of the other bitness. A file still being copied
  into the folder is left for the next pass.
- Remove from RHI › Also uninstall takes custom DLLs out with the rest (the record is a removable component).
- `rhi-cli custom-dll list [<game>]`, `custom-dll install <dll> <game> [--as dxgi.dll]` and `custom-dll uninstall
  <dll>|all <game>` have upstream's replies (`folder`, `dlls`, `installed` with `state`, `targetNames`, `note`).
- **Linux deviations.**
  - Each `.dll` name gets the per-game Wine override `native,builtin` (the AppDefaults section of the game's
    executable), journaled with the install and restored when the DLL goes, while it still holds RHI's value; an `.asi`
    name gets none (ASI Loader loads it).
  - Files go beside the game's executable (the folder Wine loads proxies from), as RHI Linux's other proxy Extras do.
  - Every write is a journaled `DeploymentScope` step placed with `AtomicFile` (upstream copies and moves the file).
  - Native Linux games get no row.
- Upstream's VAC / anti-cheat notice before a game's first custom DLL (`ConfirmAntiCheatAsync`, "A custom DLL"): since
  w15/reshade the picker and rhi-cli `custom-dll-install` ask it through `ConfirmUserInstallAsync`, only while the game
  has no custom DLL yet, as upstream.

## Parity notes (upstream 2.9.5–2.9.6.10, lane spotlight)

### #337 — Spotlight: Edit layout (2.9.6.10)

What you get:

- The games list's ⚙ › **Edit layout** (with a game selected): every section — the banner, What's installed, Tune this
  game and each card — gets a cover with its name. Drag a cover to move the section: above or below another, beside
  just that one (left / right part), a column of its own from top to bottom, or free space; a line or an area shows
  where it goes. Drag the lines beside and under sections to resize them (Shift: only that part of a line); a scrolling
  card's or the banner's height line and the page's edges reset to automatic on a double-click. ✕ hides a section
  (a card is turned off; the banner can't be hidden, it has Launch); **Add section** brings it back ("(turned off in
  Settings)" when it can't show). **Undo** takes back one change, **Reset layout** puts every section back at automatic
  sizes (the cards on show stay), **Done** ends editing. Opening the side panel ends editing too.
- Keyboard: Enter / Space picks a section up and puts it down at the shown place, the arrows choose the place (or the
  next section, then the bar), Delete hides, Ctrl+Z undoes, Esc puts a picked-up section back or ends editing.
  Controller: A, the D-pad, X (hide), View (Undo), B.
- One layout for every game, saved in RHI's settings file (`~/.config/rhi-linux/settings.json`, upstream's keys
  `SpotlightPageLayout`, `SpotlightPageWidth`, `SpotlightHeroHeight`) as each change is made; RHI's own layout is saved
  as "" so a later default applies. Layouts are upstream's text, so the same string reads the same in both.
- Upstream's sums are ported as they are: `SpotlightPageLayout` and `SpotlightBlockMath` live in RHI.Core
  (`Services/Spotlight`), upstream's tests with them (`SpotlightPageLayoutTests`, its FsCheck properties as 200 seeded
  runs). The page is `SpotlightPagePanel` (upstream's BlockPanel): 96 steps wide, sections stacked as upstream, long
  lists use the room down to the window's bottom, cards reach down to the section below. The page is 1600 wide, all
  the room with cards on it, or its dragged width.

Linux deviations:

- The covers, grips and drop line are an Avalonia canvas over the page, not WinUI's. The edit bar sits over the bottom
  of the page, with room left under the page so it can scroll clear of the last section; drag it off what it covers
  (upstream's MakeBarMovable: kept 8 px inside the sides and under the top).
- Upstream 2.9.6.10 Beta 4's older layout text (`page=` / `side=`) is read by the ported `FromOld`, but RHI Linux never
  wrote it, so nothing converts it.

### #338 — Spotlight cards (2.9.6.10)

What you get: the games list's ⚙ › **Cards** (upstream's order and names), each with ✕ to turn it off:

- **Time to beat**: Main story, Main + extras and 100% (IGDB players' averages), "You've played …" with a bar to the
  next one, "Average of N players on IGDB" (the IGDB page) and Look up on HowLongToBeat. The times are upstream's
  `database/time_to_beat.json`, matched by Steam AppID, then by name (letters and digits; store suffixes, editions and
  demos dropped; a same-named game with another AppID is not used: Prey 2006 / 2017). Downloaded as `pcgw_data.json`
  is (`TimeToBeatService`): the copy in `~/.cache/rhi-linux/time_to_beat.json` is used at once, revalidated with its
  ETag once a day, a failure tried again after 30 minutes (docs/download-trust.md, `TimeToBeatData`).
- **Play activity**: Last played, In total, Last 30 days, a 30 days | 12 months chart and the last sessions; Steam's
  totals fill in time played while RHI wasn't running ("From Steam"). Sessions are saved in
  `~/.local/share/rhi-linux/play_sessions.json` (user data: an unreadable file is kept, never written over).
- **Screenshots**: the newest twelve (open, right-click: copy, set as banner, show in folder, delete to the Trash), More
  opens the side panel; **Choose folder…** per game, Use default in the panel.
- **News** (the game's Steam announcements, patch notes marked, All news on Steam) and **About the game** (description,
  release date, developer, publisher, genres, Steam reviews, Metacritic, Steam page, website), also for a game from
  another store that's on Steam (AppID from what RHI knows, else Steam's store search by name, remembered).
- **Notes**: saved as you type (0.8 s after the last key), on leaving the box, on another game and when RHI closes
  (`~/.local/share/rhi-linux/game_notes.json`). What waits is kept per game: a save that fails is tried again every 5 s
  for the game it was typed for, and a card built again (hidden and added back, Spotlight left and shown again) shows the
  note, never an empty box to save over it. A notes file that can't be read (also two keys that differ only by case) is
  kept as it is: the card says so and is read-only.
- **Recent changes**: RHI's own installs, updates and removals (its update history) with what RHI noticed otherwise
  (a component that appeared, changed or went, the game's own update), by day; a change in both is shown once.
- **Achievements**: the side panel's list on the page, with its search; the pin beside the banner's achievements turns
  it on and off; the strip then goes to the card.

Linux deviations:

- **Play activity records games RHI starts (any store) and Steam games it sees running.** A game started from RHI is
  watched with the running probe until it closes (three minutes to show up); a Steam game counts while Steam's reaper
  runs it: `…/ubuntu12_32/reaper SteamLaunch AppId=<id> --` in `/proc/<pid>/cmdline` (checked in Steam's own
  `logs/console_log.txt` on this PC, which logs that command for every launch; only the first three arguments are
  compared, so a shell whose text mentions it never counts). One game gets each minute, as upstream counts
  one a tick: upstream picks the game in front (the Windows foreground window), but Wayland tells no app which window has
  the focus, so **the game started last among those running** gets it (RHI's launch time, or the reaper's start from
  `/proc/<pid>/stat` and `/proc/stat`'s `btime`). Games started from Heroic or Lutris outside RHI aren't seen. Steam's
  totals are written only when they change.
- Steam's playtime and last played come from `userdata/<account>/config/localconfig.vdf` (native or Flatpak Steam).
- **Screenshots**: ReShade's folder (as #305) **and Steam's Linux screenshot folder**
  `userdata/<account>/760/remote/<appid>/screenshots` for a Steam game, together; a folder picked with Choose folder…
  replaces both for that game (saved in `~/.config/rhi-linux/screenshot_folders.json`).
- **News and About** are anonymous: Steam's public pages, no key, no account, their own HTTP client without cookies;
  what's sent is the AppID, or the game's title for the search, and RHI's language. One request at a time per page,
  news kept an hour and details a week (older copies offline), nothing asked for 5 minutes after Steam answers 429
  (docs/download-trust.md, `SteamWebApi`, `SteamStoreInfo`). The news posts' pictures are not shown (text only).
- **Recent changes**: the game's own update is read as upstream does from the game's files: Steam's
  `appmanifest_<id>.acf` build id, else from the install folder up GOG's `goggame-<id>.info` / `.id` (`buildId`; Heroic's
  GOG installs have it too) and an Xbox package's `appxmanifest.xml` / `MicrosoftGame.config`. Epic's builds are not
  read: upstream reads them from the Epic launcher's ProgramData manifests, which only exist on Windows.
- Recent changes looks at every game once a minute, as upstream, in the background with Play activity's minute: what RHI
  installed comes from its deployment records (one cached file), the games' builds are read every tenth minute (they
  list folders), and only games that changed are written. The shown game's DLSS / Streamline files are noted when it is
  shown. The same look is used both ways, so they never disagree.
- Notes are RHI Linux's own store, which the RHI overlay shares as upstream (lane overlay, #403).

### #339 — Spotlight list on any side, cover size, Last played headings, the side panel, Filters (2.9.6 / 2.9.6.10)

What you get:

- The games list's ⚙ in upstream's order: **Games list** (Above / Below / Left / Right of the game page; the older
  "Covers below the game page" reads as Below), **Game page** (Centred / On the left / On the right, with the list at a
  side), **Cover size** (Small 0.75, Medium (default), Large 1.5), **Slide-out panel** (From the left / From the right),
  **Cards**, **Edit layout**, then No background. Saved as upstream's `SpotlightListPosition`, `SpotlightPageAlign`,
  `SpotlightListColumns`, `SpotlightPanelLeft`.
- A list at the side is a whole number of columns (upstream's `SpotlightListLayout`, ported with its tests); drag its
  edge facing the page for more or fewer covers side by side (double-click: 3). The search row stacks to the list's
  width there.
- **Last played headings** (Played today / this week / this month / earlier / Never played): the library lane's sort
  button and last-played source (#343, `GameLastPlayed`, merged into this lane); Spotlight's strip makes room for the
  heading line and a side list starts each heading's games on a new row.
- The side panel: **previous / next arrows** (their tooltips name the section: Components, then Tune this game's
  sections, round), **drag its page-side edge** to resize it (420–1600, double-click: automatic, upstream's 62 % between
  560 and 980; `SpotlightPanelWidth`), and it slides in from its own side.
- **Filters** opens the engine, mod and saved-search filters in a pop-up beside the button (the window's layout no
  longer changes).
- What's installed and Tune this game tiles (#305) now have names for screen readers (they read as "Grid" before).

Linux deviations:

- A list at the side isn't virtualised (an Avalonia wrap of the covers: every shown cover loads at once); upstream's
  grid ListView is.
- "What's installed in green" and Tune this game's six tiles, three a row (2.9.6 / 2.9.6.3) were already the case from
  #305 / #330 (the tiles fall to two a row on a narrow page, as AutoFitPanel does).

### #340 — Artwork: Steam library art and SteamGridDB fill-in (2.9.5 / 2.9.6)

What you get:

- Spotlight shows the covers and banners set in the user's Steam library, also for non-Steam shortcuts (matched by the
  shortcut's executable inside the game's folder, else by name); art picked in RHI still comes first. With a
  SteamGridDB key, a game Steam has no art for gets SteamGridDB's top-rated one (a miss is asked again after a week).
- Settings › Accounts & Data › **Artwork**: Sources (**Use my Steam library artwork**, **Fill in missing artwork from
  SteamGridDB**, both on, saved at once) beside the SteamGridDB API key (#305).
- The order (`ArtworkResolver`, upstream's `TryResolveNow` / `ResolveAsync`): RHI's pick, the Steam library's, Steam's
  store art, then SteamGridDB's only where Steam has none.

Linux deviations:

- Steam's library art is read from `~/.local/share/Steam/userdata/<account>/config/grid/` (or Flatpak Steam's), the
  account from `registry.vdf` / `loginusers.vdf` as #307; `shortcuts.vdf` (binary KeyValues) for non-Steam shortcuts,
  whose `Exe` is a Linux path here. Read only, again only when the folder or the file changes.
- The SteamGridDB key is still only sent to www.steamgriddb.com (#305); the fill-in images are kept in RHI's cache
  folder (`artwork/sgdb/auto`).

## Parity notes (upstream 2.9.5–2.9.6.10, lane nr-optiscaler)

### #369 — Neural Rendering: GITC Uplift the default, DX11 Bridge retired, DLSS 5 Neural Sliders, the redesigned section (2.9.6.4–2.9.6.10)

- **Default method** (2.9.6.4 `c988a673`, `AutoNrMethod`). The section shows the method picked for the game (a card's Select, saved per game in `neural-addon-version-pins.json` under `|NeuralRenderingMethod`), else the one RHI installed, else GITC Uplift, for every game: DLSS or not, 32- or 64-bit, DirectX 9–12, Vulkan, OpenGL. Checked: RHI Linux's Uplift install refuses only an unknown bitness (`GitcUpliftDeploymentService.IneligibleReason`; Uplift 2.x covers DX9–12, Vulkan and OpenGL, 32 and 64-bit). A saved DX11 Bridge with no Bridge installed falls back as upstream. The At a glance tile says the method and whether it is installed ("GITC Uplift · not installed"), in place of the old recommendation line. Tests: `NeuralRenderingMethodTests.GitcUplift_IsTheMethod_WhereNothingIsChosenOrInstalled_AndFirstInTheList`, `AMethodChosenOrInstalled_IsKept_AndAChoiceWinsOverTheInstalledOne`, `NeuralRenderingSwitchTests.Recommendation_IsGitcUplift_ForEveryGame`.
- **DLSS5 Tool + DX11 Bridge retired** (2.9.6.4 `dd763b40`). Not offered for a new install: its install is refused with upstream's reason (window and rhi-cli), its Managed components row and its version box show only where it is installed, and it is listed as a fifth method card only then. An installed Bridge still removes cleanly (and takes the DLSS5 Tool installed with it, as since #317). Not ported: the manifest's `featureFlags.dx11Bridge` that brings it back upstream; RHI Linux reads no manifest feature flags, so the Bridge stays retired. Tests: `TheDx11Bridge_IsNotOffered_ItsInstallIsRefused_AndItsRowIsHidden`, `AnInstalledDx11Bridge_IsStillListedAndShown_AndItsRemovalLeavesNothingBehind`.
- **DLSS 5 Neural Sliders** (2.9.6.6 `0469eed7`, `NeuralSlidersService`). speedlemur's `renodx-dlss5sliders.addon64` goes beside ReShade (its add-on folder) as a recorded component (`ManagedComponentKind.NeuralSliders` = 26), on or off from the section once a 64-bit method (GITC Uplift, ShortFuse, DLSS5 Tool, DLSS5 Feeder, an installed Bridge) is in the game; greyed with upstream's reasons otherwise. It goes beside ReShade however RHI installed it: as a DLL, as `ReShade64.asi` / `ReShade32.asi` (Load ReShade as ASI, ShortFuse's auto-config) or as RHI's Vulkan layer (whose ReShade.ini, and so the add-on folder, is beside the game), told apart by ReShade's signature; RHI's No Addons build refuses it with the reason. Update All and the update check keep it on the newest release; removing or switching the method takes it out first, as upstream's removal does. Checked on 2026-12-15: release v0.2 publishes only `renodx-dlss5sliders.addon64` (the asset upstream's resolver takes). Linux deviations: upstream reads `releases/latest` and copies over whatever is there; RHI Linux reads the release list (newest first) through its add-on resolver, verifies the file, refuses a copy it did not install, and removes only an unchanged copy. Updates come with Update All like every add-on, not silently at launch. The ReShade Addon Manager leaves the file to the section (`ReShadeAddonManagerService` reserves the name and id, upstream's `AddonPackService` skip). Tests: `NeuralSliders_OnAndOff_BesideEvery64BitMethod_LeavesTheFolderAsItWas` (five methods), `NeuralSliders_IsRefusedOnA32BitGame`, `NeuralSliders_IsUpdatedByUpdateAll_AndGoesFirstWhenTheMethodIsRemoved`, `NeuralSliders_TheReShadeAddonManager_LeavesItToTheNeuralRenderingSection`, `DllNameRenameTests.NeuralSliders_InstallsBesideAReShadeLoadedAsAsi`, `NeuralSliders_IsRefusedOverTheNoAddonsBuild`, `ReShadeChannelTests.NeuralSliders_InstallsBesideTheVulkanLayer`, `NeuralRenderingMethodTests.AMethodsRemoval_WhoseNeuralSlidersRecordSurvives_IsRefusedOnce`.
- **The section** (2.9.6.6 `ArrangeNeuralRendering`). 2×2 method cards (name, upstream's one-line description, Select / Selected; the selected card has the accent border, the installed one a green Installed badge, a card that can't go into the game is dimmed with its row's reason), then **Setup**: status pills (✓/✗ ReShade, the method and its version, NR DLL, Neural Sliders), Install Neural Rendering or Remove for the selected method (the method row's own step, so its questions and the switch-removal are the same), Check…, the guide callout (upstream's description of the method, with its link), DLSS5 Feeder's consumer while Feeder is selected, then the selected method's version box and the NR DLL. Then **Add-ons & Options**: Neural Sliders first (title, GitHub link, subtitle, Installed, switch), GITC Uplift's Launchpad, the NR Cost Scaler, DLSS5 Tool's Foveated, each with upstream's subtitle. Linux deviations: one arrangement in every layout (upstream keeps the Method dropdown in Classic+ and draws cards in Tabs / Spotlight); the method rows stay in Managed components too (they have been there since #274/#317, and the CLI and Check Neural Rendering name them); a selected method that is installed offers Remove, not upstream's Reinstall (Update All and the version boxes update it); ShortFuse's and DLSS5 Tool's guides have no link (upstream links Discord channels); ShortFuse's ZZZ load order stays on its Extras row. Tests: `NeuralRenderingPanelTests.TheSection_IsMethodCardsTwoByTwo_ThenSetup_ThenAddOnsAndOptionsWithNeuralSlidersFirst`, `Cards_PutGitcUpliftFirstAndSelected_TheInstalledBadgeFollowsTheGame_AndSelectOnlyPicks`.
- **rhi-cli** (lane cli's not_available entries routed). `install` / `uninstall neural-sliders` are the section's switch, with upstream's reply (`id`, `changed`, `installed`, `blocked`) and upstream's refusal wording; `status` reports the sliders. `install neural-rendering --addon-version <tag|latest>` and `--nr-dll-version <version|latest>` save the game's pins (a tag is checked for safe characters, an NR DLL version against the DLSS manifest's list) and install with them, or swap them in place when that method is installed; a pin whose step does not land (refused, failed or cancelled) is put back, each on its own, as the section's boxes put theirs back, so a retry tries again; no `--method` installs the section's method. Kept from lane cli: a request for another method while one is installed answers "uninstall it first". Tests: `Cli_NeuralSliders_IsRefusedWithoutAMethod_InstallsAndUninstallsBesideOne`, `Cli_NeuralRenderingVersionPins_AreChecked_AndAFailedInstallPutsThemBack`, `Cli_APinForARefusedInstall_IsPutBack`, `Cli_APinWhoseSwapFails_IsPutBack_SoARetrySwapsAgain`, `Cli_APinWhoseSwapIsCancelled_IsPutBack`, `Cli_BothPins_WhenTheAddonSwapFails_NeitherIsKept`.
- **Does not apply, the section emptied after a component ⚙ change** (2.9.6.10 `0797a593`). Upstream cleared its panel and skipped the rebuild while a dialog was open. RHI Linux's section is bound to its view model, which works itself out again on every selection, analysis and operation end; nothing is cleared. Test: the ⚙ step in `Cards_PutGitcUpliftFirstAndSelected_…` (RenoDX's Update All row, then the new analysis).
- **Does not apply, DLSS5 add-ons picked in an older version coming back** (2.9.6.10 `0bc6a3b4`). RHI Linux's Addon Manager never took the Neural Rendering add-ons: it refuses the component rows' ids and file names (`ComponentManagedIds`, `IsReservedCustomFileName`, since #194), now Neural Sliders' too.
- **Does not apply, Feeder back to Latest doing nothing** (2.9.6.10 `2c9d1081`, an unregistered service upstream). RHI Linux has no service container; Latest swaps in place (`NeuralAddonVersionSwapTests.FeederSwap_…`).
- **Does not apply, nvngx_dlssnr.dll removed while another component uses it** (2.9.6 `513b25f0`). RHI Linux gives the file one owner per game (`NeuralRenderingRuntimeOwnership`, #157): a second owner is refused before anything changes, and only the owner's record removes the file (`OptiScalerDeploymentServiceTests.SwitchToDlssNr_WhileDlss5FeederOwnsTheNrDll_IsRefusedBeforeRemoving`).
- ~~**Not ported: Tune presets' automatic method** (2.9.6.4): RHI Linux has no Tune presets yet (lane settings-ui).~~
  Superseded (council r2): Tune presets came with #347 (lane tune, below).

### #370 — OptiScaler: Install / Uninstall in its ⚙, Load as ASI, old nightly pins, the DLSS NR asset, a download in progress, fixes (2.9.5–2.9.6.10)

- **Install / Reinstall and Uninstall in the ⚙** (2.9.6.4 `3bbe3271`), at the top beside Check now (Install hidden while Update shows, as upstream). Install runs the row's own install (its questions, the chosen version and DLL name); Reinstall installs the same version again through the version switch's steps (`ReinstallOptiScalerAsync`: nothing is removed until the package is in hand, OptiScaler.ini values come back, a failure puts the previous files back); Uninstall is the row's removal. The ⚙ closes for the step and opens again afterwards only while the same game is selected (2.9.6.10: never over another game picked meanwhile). Linux deviation: upstream's Reinstall installs over the current files; RHI Linux removes and installs (its install refuses an installed OptiScaler). Tests: `OptiScalerCogActionsTests.TheVersionCard_HasInstallThenUninstallAfterCheckNow_AndInstallRunsTheRowsStep_ReopeningOnlyForTheSameGame`, `OptiScalerCustomBuildTests.Reinstall_InstallsTheSameVersionAgain_PuttingBackAMissingFile_AndKeepsTheUsersIniValues`, `Reinstall_WithoutRhisOptiScaler_SaysSoAndChangesNothing`.
- **Load as ASI** (2.9.6.4 `110ea974`). An Off / On row after the DLL name. On renames an installed OptiScaler to `OptiScaler.asi` in one journaled rename (`ProxyRename`) and saves the choice with it; while it is not installed only the choice is saved and the install takes the name. Linux: the rename drops OptiScaler's own `dxgi` (or other) `native,builtin` override, and the .asi takes none (`ProxyDllNames.NeedsWineOverride` is false for an .asi): Wine loads the ASI loader's DLL by its own override, and the loader loads OptiScaler.asi. Installs and updates keep the name, the DLL name is greyed out showing OptiScaler.asi, Reset DLL names leaves it, the result warns while the game has no ASI loader RHI installed (its ASI Loader, also one adopted from a mod, or ShortFuse's): "RHI didn't find an ASI loader it installed …, or your own", and notes ReShade loaded as ASI too, as upstream. Linux deviation: a loader the user put there by hand is not recognised (RHI has no reliable content check for Ultimate ASI Loader), hence the wording. The ⚙'s tooltip says what Linux does (OptiScaler's Wine override goes; Off goes back to the saved name or Automatic). A DLL-name file RHI can't read gives a fixed sentence; the exception goes to rhi.log (`LoadAsAsiAndRename_WithAnUnreadableDllNameFile_SayAFixedSentence`). An OptiScaler.asi RHI did not install refuses a second OptiScaler, and the game scan finds OptiScaler under that name. Off goes back to the saved DLL name while it is free, else Automatic (upstream: the API default, else the first free name). Tests: `OptiScalerDeploymentServiceTests.LoadAsAsi_On_RenamesToOptiScalerAsi_DropsTheDxgiOverride_AndOffPutsBothBack`, `LoadAsAsi_SavedBeforeInstall_InstallsAsOptiScalerAsiWithNoOverride_KeepsItOnUpdate_AndRemovesCleanly`, `AnOptiScalerAsiRhiDidNotInstall_RefusesASecondOptiScaler`, `OptiScalerCogActionsTests.LoadAsAsi_On_SavesIt_AndGreysTheDllNameOutOnOptiScalerAsi_OffGivesTheNamesBack`.
- **Nightly pins older than the newest 30** (2.9.6.4 `3bbe3271`). RHI Linux already asked a pinned build by its tag (#156) and listed a pin missing from the 30 as itself; now pinned by a test with Control's 4 October 2026 build: `OptiScalerPackageProviderTests.ANightlyPinOlderThanTheNewest30_DownloadsByItsTag_AndTheBuildListShowsIt_NotLatest`.
- **DLSS NR's asset** (2.9.6.3 `1c03d498`). Checked on 2026-12-15: v0.10.3.3 lists `display-filter-v0.10.3.3.zip` (1.13 GB) first, then `OptiScaler-NR-v0.10.3.3-rtx40-mfg.zip`, the SHA256SUMS file and `OptiScaler-NR-v0.10.3.3.zip`. RHI Linux never took the preview (only assets named like OptiScaler are packages) but chose between the two OptiScaler zips by size; it now takes `-rtx40-mfg` by name, as upstream. Does not apply, the game list waiting for DLSS NR / F5 downloads at launch: RHI Linux downloads them only when a game installs, updates or checks one. Test: `DlssNr_ARelease_WithA1GbPreviewZip_DownloadsTheRtx40MfgOptiScalerBuild_AndNeverThePreview`.
- **An install during a download waits for it** (2.9.6.3 `1c03d498`). One download and extraction per release folder at a time (`OptiScalerPackageProvider`): an install while the update check is downloading the same ~1 GB package waits, then finds it stamped and uses it. Before, the second caller downloaded again and could extract over the first. Test: `TwoRequestsForTheSameRelease_TheSecondWaitsForTheDownload_AndUsesIt`.
- **2.9.5 OptiScaler fixes** (`5ab5bea9`), checked one by one:
  - *Deleting or replacing the game's own DLSS files without a backup*: does not apply. Every OptiScaler file over a game file is kept as `.original` and put back at removal (`OptiScalerFgStackDlssgTests.EnableFgStack_KeepsForeignDlssgAsOriginalAndDisableRestoresIt`, `DlssSwapRestoreAndBatch_LeaveTheOptiScalerStackItsHashesAndOriginalsUntouched`).
  - *Updates deleting saved inis*: does not apply. Saved inis live in RHI's data folder, not the game's (`SavedInis_SaveFromAGame_LoadIntoAnother_AndAreWrittenAgainAfterAReinstall`).
  - *OptiScaler and DXVK overwriting each other*: does not apply (lane fixes-general: RHI Linux's only DXVK is DX9 HDR).
  - *Uninstall deleting the backup of a Special K or ENB file*: does not apply. A foreign DLL under OptiScaler's name refuses the install, so there is no backup of it to delete (`Install_ProtectsUnknownForeignDxgiWithoutChangingRegistry`).
  - *Installing OptiScaler making RHI forget other mods*: does not apply, pinned (`InstallAndRemoval_KeepEveryOtherModsRecordInTheGame`).
  - *Installing older DLSS*: does not apply. RHI Linux's OptiScaler places no DLSS SR file; its NR DLL and Streamline come from the DLSS manifest's newest (or the card's) version.
  - *Leftovers after switching versions*: does not apply. A switch is a recorded removal and install (`SwitchVersion_*` tests).
  - *DLSS Enabler shown as OptiScaler*: lane fixes-components (#366).
  - *Install failing when a newer release couldn't be downloaded*: Linux deviation, kept. Upstream installs the build it staged before; RHI Linux installs only the release it just resolved and verified, and changes nothing when GitHub can't be reached (`SwitchVersion_WithGitHubUnreachable_RemovesNothing`).
- **Does not apply, Refresh deleting RHI's backups in OptiScaler games** (2.9.6.10). Refresh rescans; a `.original` backup is removed only by its component's own removal.

## Parity notes (upstream 2.9.5–2.9.6.10, lane relimiter)

### #359 — ReLimiter v4: default on NVIDIA, Version picker, template ini, Pacing, Save to global, Auto VRR, OSD keys (2.9.5–2.9.6.2)

- **Which ReLimiter a game gets** (upstream `UlV4Rules`, `MainViewModel.ReLimiterV4`). A picked release (the ⚙'s pin)
  wins; else v4 (the latest release) where the game wants it, else the newest v3 release with a build for the game's
  bitness. v4 is Automatic on an NVIDIA card in every API; v3 is the only choice without one. Notes as upstream: untested
  in 32-bit, Vulkan, DXVK, OpenGL; built for DirectX 12. Upstream's "couldn't detect your graphics card" note is left
  out: RHI's probe always answers NVIDIA or not. A pinned game is offered no update (check, Update All, the
  background pass). A game that needs v3 while GitHub's release list can't be read is refused with upstream's sentence.
  - The GPU comes from RHI's one probe (`NvidiaGpuProbe`, through `LinuxManagedComponentService.NvidiaGpu`); no second
    probe. It answers NVIDIA or not, so upstream's "couldn't detect your graphics card" state doesn't occur.
  - DirectX 12 is read as upstream: the user's API choice, the manifest's override, RHI's scan, then the API in the
    game's `ReShade.log` (ReLimiter's own `api=` line first). Linux deviation: no PCGamingWiki step (RHI Linux has no
    PCGW API data). Upstream's "DXVK" (a DXVK the user put in the game) is DX9 HDR's d3d9.dll here.
  - The installed version is the record's (RHI's install), where upstream reads the add-on's FileVersion.
- **⚙ › Version** first in the ReLimiter ⚙, as upstream: Automatic, v4 (latest), v3 (final) (once a v4 release
  exists; Latest before), then every release with a build for the game's bitness (32-bit from v3.3.1). Picking one in a
  game with RHI's ReLimiter installs it at once (journaled, under the operation gate); a failed install puts the choice
  back. A v4 game without an NVIDIA card shows upstream's warning and **Switch to v3**; DMFG shows its warning. Stored in
  `neural-addon-version-pins.json` (`|ReLimiter` pin, `|ReLimiterMajor` choice), which follows the game's key.
  Deviation: a pick for a game without ReLimiter is saved and downloaded at install (upstream downloads it at once).
- **relimiter.ini per major version** (upstream `BuildSeededIni`, `ResetUlIniForMajorChange`). A new install writes the
  user's template without the other version's keys (upstream's lists), adding the OSD key when the template has none,
  shared presets, DLSS hooks and the cap when on, and v4's pacing preference. A move between majors (decided from the
  installed and the new major) copies every existing relimiter.ini, beside the add-on and RE Framework's `_storage_`
  copy (also when the one beside the add-on is gone), to a backup and writes a fresh one; all writes are in the install's
  journal, so a failed install puts them back. A file, or a `_storage_` folder, that is a link is left alone.
  - Deviation: the backup is `relimiter.ini.v<old>-backup` as upstream, but never overwritten. A later switch takes
    `…-backup-2`, `-3` and so on, so the user's first edits survive any number of switches (upstream overwrites).
  - r2 S5, r3 S7: one switch per game at a time across RHI windows and rhi-cli, an flock on a sidecar in `game-locks/`
    beside the install records. It is taken once the payload is downloaded (another window is never refused for a
    download) and held to the commit; under it the record is read again and the file guards and the backup-name check
    run again, so a switch another window made meanwhile is planned from (v4 already: no second reset) and a refusal
    keeps the payload cached. A second one while the hold is taken is refused before it changes anything
    (`SwitchBusyMessage`), also when its early checks saw that switch half done. Each backup is written new-file-only and tracked only after, so a rollback never removes a
    file another writer put under that name; a failed switch removes its own backups while they hold its bytes. The
    names stop at `-100`; with none left the switch is refused before any change (`BackupNamesUsedUpMessage`). Tests:
    `ReLimiter_SwitchRollingBack_AfterABackupNameCollision_LeavesTheOtherBackupAlone`, `…_RemovesOnlyTheBackupItWrote`,
    `ReLimiter_SecondSwitchWhileOneRuns_IsRefused_AndChangesNothing`, `ReLimiter_Switch_WhileAnotherProcessHoldsTheGame_IsRefused`
    (flock(1)), `ReLimiter_Switch_WithEveryBackupNameTaken_IsRefused_BeforeAnyFileChanges`, `BackupNames_AreBounded_…`.
    r3 S7: `ReLimiter_SecondWindowSwitching_WhileTheFirstDownloads_GoesAhead_AndTheFirstReplans`,
    `ReLimiter_AddOnChangedWhileDownloading_IsRefusedUnderTheHold_AndThePayloadStaysCached`,
    `ReLimiter_BackupNamesFillingWhileDownloading_IsRefusedUnderTheHold`.
  - r4 S8: the add-on placed is held to the bytes this install verified. The download cache is shared with other
    windows, so `DownloadAsync` hands back the payload's digest (the asset's for a direct add-on, the extracted file's
    for an archive, the stamp re-verified on reuse) and the copy is staged, checked against it, then renamed in; a
    mismatch (the asset republished under the same name and downloaded again meanwhile) refuses with
    `PayloadChangedMessage` and the rollback leaves the game as it was. Tests:
    `ReLimiter_CachedPayloadReplacedBeforeTheHold_IsRefused_AndTheGameIsUnchanged`,
    `BfiPresenter_ExtractedPayloadReplacedBeforeInstalling_IsRefused_AndTheGameIsUnchanged`,
    `BfiPresenter_ReinstallFromTheExtractedCache_PlacesThePayload_AndASwapThereIsRefused`.
- **Deploy relimiter.ini** (upstream `CopyUlIni(path, major)`): the template without the other version's keys, for the
  version RHI installed in that game; the "is this the template?" check behind the ⚙'s question compares with the same.
- **Settings › Components › ReLimiter** in upstream's order: Overlay key, the five keys (Previous / Next OSD preset,
  Move OSD, Blackout other monitors, OLED Care), Target FPS, Shared presets, DLSS hooks, Pacing preference (v4), Driver
  FPS limit on install, then Write to all ReLimiter games | Save to global relimiter.ini. Each time Settings opens the
  rows take every value the global relimiter.ini holds (upstream `SyncUlSettingsFromTemplate`). Write to all writes the
  pacing preference into v4 games only, and the keys into every game.
  - **Auto VRR** replaces Off (ReLimiter 4.0.4: target_fps absent = its VRR cap). The VRR presets are ReLimiter's own
    formula on the displays' exact refresh rates (`VrrCaps`; the rates from KScreen or the read-only monitor list, #371).
    The driver FPS limit's presets are unchanged.
  - Key names are ReLimiter's (`Keypad2`, `UpArrow`, `Semicolon`, hex where it has no name), upstream's fix; the names
    RHI Linux wrote before still read back.
  - **Linux deviation, the keys' storage.** Upstream shows and saves the five keys in ReLimiter's shared presets file
    (`%LocalAppData%\RHI\ReLimiter_Presets\presets.ini`, checked in ReLimiter's `config.cpp`: `SHGetFolderPathA
    (CSIDL_LOCAL_APPDATA)`). Under Wine that path is in each game's prefix, so there is no one file. RHI keeps them in its
    settings and the global relimiter.ini, and Write to all puts them in each game's relimiter.ini. A game with Shared
    presets on reads them from its prefix's presets.ini, which RHI doesn't write (the tooltip says so).
  - **Driver FPS limit on install** (upstream 2.9.6.3): Linux's FPS limit is `DXVK_FRAME_RATE` / `VKD3D_FRAME_RATE` at
    launch (#310). Turn off (default) keeps the rule that a game with ReLimiter or Display Commander gets no global cap;
    Leave alone gives it the global cap. A per-game value applies either way.
  - **Deviation (#310's owner decision of 2026-11-16):** upstream's Turn off also writes the game's own driver FPS
    limit Off on install and clears it on removal. RHI Linux never overwrites a cap the user chose for the game, so
    there is nothing to put back on removal (`FrameRateLimitTests.TurnOff_KeepsTheGamesOwnLimit_WithReLimiterInstalled`).
- **Install notices** (upstream `ConfirmUlV4WarningsAsync`): before an install that puts v4 in the game, the DMFG warning
  (Install anyway / Cancel, every time) when its Multi Frame Gen is Dynamic (Linux: the game's DXVK-NVAPI FG mode), then
  one notice (Don't show this again) when RHI installed Universal MFG Unlocker, MFG Unlock, 20/30 FG Unlock or DLSS
  Enabler there. A v3 install asks nothing. The same step serves the row, rhi-cli, Tune and the ⚙'s Version change
  (r1 S3: a pick that moves the game to v4 asks them first; Cancel keeps the previous choice and changes nothing;
  through the one install confirmation, w15/reshade S2: Valve Anti-Cheat, then the v4 notices, each once; no ReLimiter
  manifest warning, as upstream's binaryOnly `SwitchUlVersionAsync`).
- **Not ported.**
  - **PC Latency (PCL)**: the permission button and native_pcl_enabled. ReLimiter v4 reads PCL through an ETW session
    (`native_pcl_etw_session.cpp`: StartTraceW, OpenTraceW, ProcessTrace on NVIDIA's display-driver provider) after
    Windows' Performance Log Users right. Wine has no such group, and its ETW functions are stubs.
  - **Turning NVIDIA Low Latency off on install**: there is no per-game low-latency setting under Wine/Proton (lane
    driver-displays: `--low-latency` is `not_available`).
  - The ⚙'s per-game Frame Limiter and Compatibility rows (Target FPS, DLSS hooks) stay not ported, as in #188.

### #360 — BFI Presenter per game, Extras › Motion Clarity (2.9.5, 2.9.6.2)

- **What you get.** Extras › Motion Clarity has BFI Presenter's row (Install / Check / Update / ⚙ / Remove) for the
  selected game. It installs the DX route: `BFIPresenter.addon64` / `.addon32` (the game's bitness) from the release's
  `BFIPresenter-DX-v<version>.zip`, beside ReShade in its add-on folder. It goes through the shared install step (the
  row, rhi-cli `install "<game>" bfi-presenter` and Tune presets), which installs ReShade first where RHI has none.
  Update All and the background pass keep it current. A copy RHI didn't place is never overwritten.
  - Kind 28 (`ManagedComponentKind.BfiPresenter`), in the removal order with the add-ons before ReShade; Uninstall
    game's dry run stops a changed add-on before anything is removed (`GameUninstallBfiPresenterTests`).
  - rhi-cli and Tune read its state from RHI's record (as HSF and the ASI Loader: it has no component row), and a game
    it can't go into is refused with the row's reason before ReShade is installed for it.
  - The add-on writes `BFIPresenter.ini` on its first start. The record lists only the add-on, so removal keeps the
    user's ini (upstream deletes it and its shader cache).
  - The Shaders and add-ons list no longer offers `bfi-presenter` (upstream hides it from the picker); a game whose list
    already has it keeps it.
  - The ⚙: Setup (the game's FPS limit, with **Fix** setting it Off for the selected game; ReLimiter or Display
    Commander installed; KWin's Adaptive Sync policy of the monitors that are on, from kscreen-doctor: the ones not on
    Never are named, and off KDE Plasma or before the outputs were read it says to check it, never that it's fine;
    r2 S6: read again when the ⚙ opens, "check it yourself" until that read is in or when it fails, never the outputs
    read at start-up: `BfiCog_AdaptiveSync_FollowsAFreshRead_NotTheOutputsReadAtStartUp`, `…_WhenTheFreshReadFails_…`),
    Update All, Files (Open BFIPresenter.ini, the project page). BFI Presenter's own settings are in the ReShade overlay.
  - Before every install, upstream's notes (never dismissed): flicker and Ctrl+Shift+B, anti-cheat, where it goes,
    borderless or windowed for DirectX 11 and 9, and what every game needs. Upstream's NVIDIA profile ticks have no
    Wine/Proton equivalent; its brightness and LCD ticks are the strobe settings not ported yet.
  - A game that no longer qualifies (now DirectX 10 or Vulkan, DX9 HDR added) is neither checked nor updated: the check
    gives the reason as a local reason, so Update All and the background pass leave the game alone.
  - The release tag `v.1.0.71` reads as 1.0.71; only a `v.` prefix is new, every other component's tags read as before.
  - Placement with extras-fg's Extras list (#364): the row sits after "Games With DLSS Frame Gen", before Custom DLLs,
    under its own "Motion Clarity" heading. Not yet: Hide this component and Compact view for this row (it isn't one of
    the list's component rows).
- **Not ported: the Vulkan layer** (upstream's route for Vulkan games and DXVK installs). Checked on this machine:
  `BFIPresenterVK.dll` (v1.0.71) is a PE32+ DLL whose manifest points at `.\BFIPresenterVK.dll`. Proton Experimental's
  and Wine 11.23's `vulkan-1.dll` import only kernel32 and user32 and forward every call to winevulkan, which calls the
  host loader. That loader loads only Linux `.so` layers, so no implicit layer manifest (`VK_ADD_LAYER_PATH` /
  `VK_INSTANCE_LAYERS`, per-game or not) can load it. Vulkan games, DX9 HDR games (DXVK) and DirectX 10 (upstream: the
  layer through DXVK) are refused with the reason. DirectX 8 and OpenGL without an NVIDIA card keep upstream's refusals.
  Nothing is installed system- or user-wide.
- **Not ported:** realtime GPU priority (2.9.6.2): a Windows account right (SeIncreaseBasePriorityPrivilege), no
  Wine equivalent. The NVIDIA profile fixes (G-SYNC off per game, VSync Force on, maximum performance) have no Wine/
  Proton equivalent (lane driver-displays); G-SYNC is KWin's per-monitor Adaptive Sync. The tested-games notes and the
  ⚙'s strobe settings aren't ported yet. DirectX 9 needs ReShade 6.8 or newer; RHI installs the current ReShade, so that
  check isn't repeated.
- **Not proven:** BFI Presenter running under Proton. No game was started (no GPU work on this machine). What was
  checked: the DX add-on imports d3d12, dxgi, kernel32, user32, advapi32 and version, and looks up
  `D3DKMTOpenAdapterFromLuid` and `D3DKMTQueryVideoMemoryInfo`, which Proton Experimental's gdi32 exports (forwarded to
  win32u). Whether its vblank-clocked strobe holds under Wine's display timing is open.


## Parity notes (upstream 2.9.5–2.9.6.10, lane settings-ui-rest)

### #332 — Saved themes, per-part sizing (Ctrl + wheel), Reset all sizes, Component Updates follows the theme (2.9.6.3, 2.9.6.10)

What you get:

- **Saved themes** (2.9.6.3 `715b6aea`, `SavedThemes` ported to RHI.Core): Custom shows **Save theme...** after Reset to default; it names the colours ("My theme", or the saved theme showing) and warns when a name replaces one. Imported codes are saved too, under the name typed in the import row (blank: "Imported theme", a taken name gets a number), unless **Add to saved themes** is unticked. Saved themes come after the built-in ones in the Theme list (a saved theme shows by name while Custom has exactly its colours) and after a line in Start from a theme.... **Saved themes** under the buttons lists each one with a strip of its colours, Use, Rename (refuses another theme's name, case aside) and Delete (the colours showing stay). Setting `SavedThemes`, normalised as upstream's `Parse` (nameless, colourless and later duplicate names dropped).
- **Per-part sizing** (2.9.6.10 `5fc9d956`, `SectionScales` ported): Ctrl + mouse wheel sizes only the part under the pointer: the top bar and the Classic+ / Tabs game list (their older settings), Spotlight's covers (`List.Spotlight`), the game page per layout (`Page.<layout>`), Spotlight's slide-out panel, each Spotlight card (`Card.<key>`), the bottom bar and Settings; Ctrl + Shift + wheel sizes the whole window (Interface size); Ctrl + 0 puts the part under the mouse back to 100%, Ctrl + Shift + 0 the whole window; AltGr (Ctrl + Alt) is typing. The status line says "Bottom bar size: 110%". Settings › General › Language and appearance has upstream's help line and **Reset all sizes**. Setting `SectionScales` ("key=percent;…", parts at 100% not kept).
- Settings' save copy (`SettingsDialogViewModel.Read`) keeps `SavedThemes`, `SectionScales` and `MinimiseWhileGameRuns`, which `SettingsLayoutParityTests` and `SettingsSnapshotRoundTripTests` cover.

Linux deviations:

- Settings is its own window on Linux: its part is the window's content in a scale box of its own, sized on top of the interface size (upstream's Settings page is inside the window, under the interface size), and Ctrl + wheel / Ctrl + 0 work inside that window.
- Upstream's achievements card beside the game page and the panel side come with the same upstream commit; on Linux they are lane spotlight's (#339), not this one.
- X11 sends Shift + wheel as a horizontal wheel on some systems: Ctrl + Shift + wheel reads either direction.

Already so on Linux:

- **Component Updates follows the colour theme** (2.9.6.10 `ba7fbc16`): upstream's window was drawn in fixed dark colours. RHI Linux's Component Updates is built from the theme's brushes only (the Window and Button styles in App.axaml, no colour in code), which `ColourThemeTests.NoCodeBuiltView_HoldsALiteralColour` keeps so. Shown in the nested-KWin proof under a custom theme (Help › Update log is a menu item, which Avalonia exposes to AT-SPI without an action, so a proof-only build opened it at start).

### #333 — Back / Forward, Esc out of the page's layers, mouse Back closes dialogs (2.9.6.6)

What you get:

- **Back / Forward** (2.9.6.6 `aa4763d8`, `6cc72d83`, issue #208): the mouse's Back / Forward buttons and Alt + Left / Alt + Right move through games, Tabs tabs and Spotlight panels (`NavigationHistory`: up to 50 steps; arrowing through the games list with the keyboard within 600 ms replaces the step instead of adding one, mouse clicks always add one; a new step after Back drops Forward; a game that is gone or filtered out is skipped; the artwork picker is never a step). Back first closes a ⚙ shown on the page or in the side panel, or the artwork picker; opening one drops Forward, so Back and then Forward never jump to an older game.
- **Settings sections**: Back / Forward (mouse buttons, Alt + arrows) step through the sections jumped to (the index, the tabs, a search result); Back past the first one closes Settings, as upstream's Back goes from the Settings page to the games.
- **Esc** (2.9.6.6 `940a268a`, `EscapeOrder`): one layer per press: Spotlight's Edit layout, a ⚙ on the page (Tabs; focus goes back to the ⚙ button), a ⚙ in Spotlight's side panel, the side panel. Only an Esc nothing else used (an open drop-down closes itself).
- **Left / Right** step between Spotlight's panel sections while one is open and the focus isn't in a text box, slider, scroll bar, drop-down or number box.
- **Mouse Back closes a dialog** (`DialogDismiss`): every dialog the main window opens closes on the mouse's Back button anywhere in it, unless the dialog used the press (Settings stepping a section). A dialog that must stay open (a data move in progress) already refuses to close.
- The controller (wave 14) keeps working: its B goes through the same closer as Esc (`CloseInPageLayer`), in the same order, then back to the covers as before. A click right after an arrow key is a Back step of its own (only arrowing within 600 ms replaces the step).

Linux deviations:

- Mouse buttons 8 / 9 (X11 and Wayland's Back / Forward) are Avalonia's XButton1 / XButton2.
- **Not ported: click outside a dialog to close it.** Upstream's dialogs sit inside its window over a dimmed page; RHI Linux's are windows of their own. A click on RHI's window behind one goes to the desktop (KWin raises the dialog), and Avalonia reports it only to its own code: checked in Avalonia 12.1.2's API, `IWindowImpl.GotInputWhenDisabled` is internal and `Window.OnGotInputWhenDisabled` is private (neither is in `Avalonia.Controls.xml`'s public members). Mouse Back and each dialog's own Close cover it.
- Settings has its own section history (upstream's one history covers the Settings page as a page).

#389 — a component ⚙ opened by a screen reader or AT-SPI in Tabs appeared on Overview:

- The ⚙ on the page now goes by the ⚙ button whose own **Click** opened it (`InvokedButtons`: class handlers on `Button.Click` and `MenuItem.Click`, which run before the control's own handlers and its command, for a pointer, Enter / Space, the controller, and an automation peer's Invoke; `CogOpenerTracker`: only a ⚙ button's click is kept, and any other button or menu item click forgets it). The last pointer or key press is no longer used, in Tabs or in Spotlight's side panel. With no ⚙ button to go by (a menu item, another button clicked first), the ⚙ opens at the end of Components with the Overview tab shown first. Tests: `NavigationTests.AButtonInvokedByAScreenReader_IsReported_BeforeItsOwnClickHandlersRun`, `AGearOpenedFromAMenu_AfterAnotherButtonWasClicked_GoesToOverview_NotUnderThatButton`, `AGearWithNoButtonToGoBy_OpensOnTheOverviewTab`.

### #334 — Game header and top bar: tidier header, game folder size, framed links, narrow window, Tabs default (2.9.6.4–2.9.6.10)

What you get:

- **The Tabs / Spotlight header** (2.9.6.10 `2f66f8b6`), one thing per line: the name with the star and the game's ⚙; the tags; **Tune game** (Tuned / Working once it is) and Spotlight's **Screenshots**, in the tags' size; the install path and the whole game folder's size; Open game folder and Open prefix as links; the site links. The Launch split button, HDR, resolution and display modes stay on the right. **Hide** left the header: it is in the game's right-click menu (as upstream). Every control of the header kept its place in upstream's order: Tune after the ⚙ (lane tune), Uninstall game and safe mode in the right-click and Launch menus (lane library), sort in the games list (lane library).
- **Game folder size** (`GameFolderSize`, ported): measured 400 ms after a game is shown, stopped when another is, kept for 10 minutes; "  ·  12.3 GB" after the path with "Size of the whole game folder: …" as its tooltip. Classic+ shows no header line, so it reads nothing there. rhi-cli's `game size` now measures the same way.
- **Top bar** (2.9.6.5 `f3880d11`): Available Mods and Shaders & Addons are framed like the buttons beside them.
- **Narrow window** (2.9.6.5 `ad95a7fa`): the last-checked time and the RHI subtitle go first, then the links (Available Mods, Shaders & Addons) move into the … menu from the right end (listed first there), and only then the buttons on the right (Refresh, Update All, the layout switch, Help).
- **New installs start in Tabs** (2.9.6.6): the welcome (#335) writes it; existing installs keep their layout (`MainLayout`'s default stays Classic+, as a settings file without the key is an existing user's).

Not ported:

- **ZeroHook and Ultra+ Mod Manager in the top bar**, and the divider before them (2.9.6.5 `5fa9a4f4`, `23f4c0b6`; 2.9.6.6 `c9850b0d`): neither runs under Wine or Proton, see #368 (lane experimental checked both: ZeroHook needs Windows PowerShell 5.1, and Ultra+ Manager's WinUI 3 app aborts on a missing `ntdll.NtCreateWaitCompletionPacket`). With no tools after it, the divider is left out too; the header has no slot for them either.

Linux deviations:

- Upstream's "Open config folder" (the game's AppData) is Open prefix on Linux (the game's Wine prefix, where its config lives).
- The header's Screenshots and Tune game are Avalonia buttons in the tags' size (`headerChip`), not upstream's TabsTheme looks.

### #335 — The first-run welcome on one page (2.9.5, 2.9.6.4, 2.9.6.6)

What you get:

- A first run (no settings file at all; an unreadable one is an existing user's, never overwritten) opens the welcome before the main window: **Welcome to RHI** with the language beside it (when RHI has more than English; picking one builds the page again in it, keeping what was entered, and the main window opens in it), **How should RHI handle ReShade?** (Manage it for me, recommended / I'll manage it myself), **Where should RHI store its data?**, **Add a GitHub token** (the steps, Make a token on GitHub, the box and Check and save: GitHub checks it, and it is saved when finishing, into the folder chosen), **Coming from another PC, or a reformat?** (Restore from a backup), and a footer with Get started that stays in view while the page scrolls. The window is resizable and never taller than the screen.
- I'll manage it myself turns off ReShade updates and the shader cache (upstream's GlobalSkipRsUpdates and CacheAllShaders); upstream's GlobalShadersOff is already so on Linux, whose global shader list starts empty (nothing ticked = Off).
- New installs start in the Tabs layout.

- **Restore from a backup** is w15/platform-rest's restore (#322, `WelcomeBackupRestore`): the card picks a .rhibackup file and says when it was made and what it holds, as Settings › Backup and restore does; a file this RHI can't restore is said so and not kept. With a backup chosen, the ReShade card is greyed (the backup brings that choice back) and Get started reads Restore and get started. The backup is then restored the way Settings restores one: staged (`RhiRestore.Stage`) in the place chosen, under the restore's start-up barrier, and RHI starts again; that start applies it before any store opens, and once the games are found it lists the installs to restore. The welcome writes no settings then. A staged restore in either place counts as not a first run.

Linux deviations:

- **Data location** (lane platform #321's two places): "User folders" (the XDG folders' rhi-linux) or "Data folder beside RHI", offered only where RHI can keep one (the AppImage's or the .tar.gz's folder; a package has none, as Settings › Data location). RHI resolves its folders once a run, so the Data folder beside RHI takes one restart: the welcome writes `portable.mode` (written aside and moved in, as the data move) and the choices into the Data folder, then starts RHI again; this first run's log stays in the user folders.
- The token is checked with a call that saves nothing (`GitHubTokenSettingsService.CheckOnlyAsync`) and written into the chosen config folder at the end, as upstream's ValidateOnlyAsync and SaveToken.
- **One first-run lock** (`FirstRunLock`: `$XDG_CONFIG_HOME/rhi-linux/first-run.lock`, the same file for a desktop or an SSH session; never the runtime folder, never the place being chosen; its folder made 0700 when missing). The welcome's Get started and every start take it around the whole setup: portable.mode written or taken away, the look for settings or a staged restore in either place, the settings published or the backup staged, and the restart decided. It is always the outer lock: a start takes it before the restore's start-up barrier and gives it back once the start is decided, and nothing takes it while holding the barrier. The welcome holds it only while it finishes, never while it waits for the user. Under it RHI looks again: when another window finished first, its choices stay, nothing of this window's is written, and RHI starts again in that window's place when it differs from the one this start resolved (before any service opens; the status line says so after a welcome). A lock not free within two minutes is a refusal: the start says so, writes nothing and ends with exit code 75. Where the file system has no hard links (a Data folder on FAT / exFAT, FUSE) the settings file is written aside and renamed in (renameat2 RENAME_NOREPLACE, else a plain rename under the lock), so a start never reads it partial.
- **A first run's restore that fails** (the staged backup can't be read at the start, and the restore is put back): with no settings and nothing staged left in either place, RHI shows the welcome again with the reason instead of a main window on no settings; finishing it starts RHI again.
- With a backup restored from the welcome, RHI uses the backup's settings as they are, its language included: a language picked on the welcome is used on the welcome only (upstream's picked language wins), since the restore runs at the next start. A token checked on the welcome is still saved, as backups never hold secrets.
- The welcome is skipped when RHI is started minimised (rhi-cli `--start`) or handed a link by another RHI; that first run starts in Tabs too. A first run is no settings file in either place RHI can keep one (the user folders, and the Data folder beside RHI when it has one); settings found where the welcome finishes (a Data folder whose `portable.mode` went missing, another RHI that finished its own welcome) are kept, never replaced. The data choice starts on the folders this run uses; choosing the user folders takes `portable.mode` away, and any change from this run's folders takes the one restart. A token whose box changed while GitHub answered is dropped.

### #336 — Minimise while a game runs (2.9.6.3)

What you get:

- Settings › Launch & presets › When a game starts, right column, **RHI's window › Minimise while a game runs** (Off / On, upstream's tooltip; saved with the page). On: a launch from RHI minimises it, and it comes back as it was (normal or maximised) when the last game it launched closes (`MinimiseForGame`, counting launches as upstream). Left alone when RHI was in the tray or minimised already, or the user brought it back or closed it to the tray meanwhile.
- One coordinator for every return after a game: Minimise while a game runs, and Spotlight's controller bringing RHI to the front (its own exit watcher is gone), so neither comes back while another watched game runs, and a minimised RHI comes back maximised when it was. Only launches made while one of the two is on are watched, each until its own end. Each launch is followed with `LaunchedGameWatch` (w15/platform-rest's watch for Defer while gaming) by its rules: from the launch until the game closes, or until it hasn't shown up within three minutes; a relaunch of the same game is followed as the newer launch.

Linux deviations:

- **gamescope**: never minimised under gamescope (its own session, or a Steam Deck's Game Mode), where a window can't be minimised. Checked: `/usr/bin/gamescope` names `GAMESCOPE_WAYLAND_DISPLAY` (set for the programs it runs) and `XDG_CURRENT_DESKTOP`; RHI reads both. The row says so there.
- **A launch whose game doesn't show up within three minutes** (Steam still preparing, a launcher's update): the watch forgets it, as Defer while gaming does; RHI says so in the status line and stays minimised (bring it back from the taskbar or the tray). RHI comes back only when a game it saw running closes; a launch that failed is never watched. Upstream restores at once on the watch's end and brings RHI to the front.
- X11 and KWin Wayland (through XWayland) accept Avalonia's `WindowState.Minimized`; the state RHI comes back to is the one Avalonia reported when it minimised.
## Parity notes (upstream 2.9.5–2.9.6.10, lane renodx-luma)

### #355 — Luma's standalone builds, Luma without ReShade first, peak brightness for Luma, the Luma card (2.9.6.4)

Upstream `7a33fcd3` ("Luma 2"). Code: `LumaFrameworkDeploymentService.Standalone.cs`, the install and removal in
`LumaFrameworkDeploymentService.cs`, `LumaSettingsCard.cs`.

- **The format is read from each package** (upstream `LumaPackage.Detect`): a root add-on, or a root `dxgi.dll` that is
  ReShade, is the add-on format; a root `dxgi.dll` that is not ReShade is the standalone format. Every Luma release so far
  is the add-on format, so nothing changes for them; a standalone build is recognised from the row and from a dropped zip.
- **Standalone install.** Luma's `dxgi.dll` goes into the game. RHI's ReShade at `dxgi.dll` moves beside it as
  `ReShade64.dll` (`ReShade32.dll` in a 32-bit game) in the same journaled operation, and its `dxgi` Wine override passes to
  Luma's record (the OptiScaler chain's rule). Without ReShade, Luma gets its own `dxgi=native,builtin` override; the
  moved ReShade needs none (Luma loads it by path). Luma's settings go in `Luma.toml` (`Luma/Luma.toml` when Luma 2 made
  it): `DisplayMode = 1`, the menu key and peak brightness, never ReShade.ini's `[Luma]`. A `Luma.toml` RHI created is on
  the record as Luma's to change: removal deletes it only while unchanged.
- **Updates move a game between the kinds.** To standalone: the old `Luma-*.addon` files go, ReShade moves, the `[Luma]`
  keys RHI wrote go back. Back to the add-on format: Luma's `dxgi.dll` goes and ReShade comes back to `dxgi.dll` with the
  override. **Removal** puts ReShade back under `dxgi.dll` with its override, or gives Luma's own override back.
- **ReShade beside Luma.** While standalone Luma is the game's `dxgi.dll`, ReShade installs as `ReShade64.dll` /
  `ReShade32.dll` (upstream `LumaHostsReShadeResolver`), its DLL name cannot be changed, and ReShade can be removed with
  Luma still there (standalone Luma does not need it). Other components keep off `dxgi.dll` (r1 C2): Luma's record owns
  it, so OptiScaler's Automatic name and the ASI Loader, the extras with a DLL name, RTX Encore and Custom DLLs take another
  name or refuse it; Display Commander is only a ReShade add-on on Linux, and the DirectX 9 translation and DX9 HDR never
  move into `dxgi.dll` (`LumaStandaloneTests.Neighbours`).
- **A `dxgi.dll` RHI did not place** (r1 C1, upstream's behaviour) is kept as `dxgi.dll.original` and put back on removal
  and on an update back to the add-on format. Every case variant is checked (`DXGI.dll` beside `dxgi.dll` on a
  case-sensitive disk), Luma's file goes in without overwriting, and a `.original` already there refuses with both kept.
- **Luma without ReShade first** (2.9.6.6): Luma already installs ReShade before itself (#178's dependency planner).
  With Settings › Luma › **Install ReShade with Luma** off, a standalone build goes in alone; an add-on build still gets
  ReShade first (Luma answers that it needs it and the normal path runs, the download reused).
- **RenoDX beside standalone Luma**: RenoDX stays installed, and its row's status turns amber with the reason as tooltip.
- **Peak brightness** (Settings › ReShade, RenoDX & Luma): a Luma install writes it (add-on format: ReShade.ini `[Luma]
  ScenePeakWhite`, owned, so removal puts the earlier value back; standalone: `Luma.toml`). **Write peak brightness to all
  games** also writes every game where RHI installed Luma, running games skipped; its question counts those games too.
  Every `Luma.toml` write (peak brightness, the menu key) is journaled, and a `Luma.toml` it creates goes on Luma's record
  (r1 C9). A dropped standalone package honours **Install ReShade with Luma** off too (r1 S2).
- **The Luma card** (upstream `SettingsHandler.Luma`), last in ReShade, RenoDX & Luma (after ReShade defaults (Linux), the
  placement table's row), shown with the manifest's `featureFlags.lumaStandalone` (r1 C6, upstream `FeatureFlags.LumaStandalone`)
  or once a game has RHI's standalone Luma: Install ReShade with Luma (Off / On, default On),
  Luma menu key and **Write key to all Luma games** (`Luma.toml [Luma] OverlayKey`; Default removes RHI's key; hidden and
  running games skipped).

Linux deviations:
- The kept `dxgi.dll.original` is not asked about first (upstream asks); the install keeps it and removal puts it back.
- RHI's ReShade under another name than `dxgi.dll` (d3d11.dll, the Vulkan layer…) refuses with the reason and the name
  (upstream reinstalls it beside Luma). Set ReShade's DLL name to dxgi.dll or remove it first.
- A standalone build on a game that needs the DirectX 9 translation is refused: both need `dxgi.dll`.
- The Luma menu key is picked from a list (Default (Insert), Home, End, Page Up/Down, Delete, Pause, Scroll Lock, F1–F12),
  as the OptiScaler overlay key row; upstream captures a key press. Its tooltip is RHI Linux's own for that reason.
- Not ported: the dev unlock (upstream also shows the card with it) and its Luma test repository (`luma_repo.txt`).

### #382 — A failed Luma release lookup is no longer kept for the session

`LumaCatalogService.FetchAsync` cached the wiki-only list when the release list could not be read (offline, GitHub's
hourly limit), so release-only Luma mods stayed unmatched until RHI restarted. The list is cached only when complete; a
match made without it is provisional (the row shows it). r1 S4: after a failed lookup the provisional list is kept for
10 minutes (or until GitHub's rate-limit reset, from `Retry-After` / `X-RateLimit-Reset`), and every caller in that time
shares it and the one retry, so 20 games make one request per interval; the next lookup after it recovers. The release list asks for the
newest release only (upstream 2.9.6.3 `bfc99256`: `per_page=1`). A wiki name with a bracketed suffix takes the
release build named without it ("Metro Redux (2033 and Last Light)" and `Luma-Metro_Redux.zip`, upstream 2.9.6.10
`MergeLumaMods`), so that build is not a second, release-only row (found in the real-app proof's Available Mods).

### #356 — Available Mods: direct downloads, multi-game mods, list page links; Discord links in the Discord app

- **Direct downloads** (2.9.6.10 `0bc6a3b4`): a tick whose mod has a file opens that file (the browser downloads it):
  a named mod's add-on (64-bit, else 32-bit), UE-Extended's add-on, the current generic Unity link (the manifest's when it
  moves it, #268), the Source engine add-on. A page link opens the page. The tooltip says Click to download / Click to
  open its page. Luma rows link their Nexus Mods page when there is no download (the earlier "no Nexus fallback" deviation
  is gone: the catalogue has the link since #245).
- **Multi-game mods** (2.9.6.10 `5c774325`): a wiki entry the manifest maps two or more games to (`wikiNameOverrides` for
  RenoDX, `lumaNameOverrides` for Luma; Metro Redux, Borderlands 2 & The Pre-Sequel) shows under each game. Spellings of
  one game and edition aliases (one name starting the other) stay one row, as upstream.
- **List pages**: the counts at the top (N RenoDX Mods · N Luma Mods · N Ultra+ Mods) open the RenoDX Mods wiki, the Luma
  Framework wiki and theultraplace.com/games/; a source that could not be loaded is still named after them.
- **Discord links in the Discord app** (2.9.6.6 `3423d2cd`, 2.9.6.10 `500d731f`). Upstream reads the `discord` URL
  protocol from the registry; RHI Linux asks the desktop for an `x-scheme-handler/discord` default (`xdg-mime query
  default`, and the named .desktop file must exist in the XDG data folders). Then a Discord channel, thread or invite link
  opens as `discord://-/…` through xdg-open (a handler that exits non-zero falls back to the web link); otherwise the web
  link opens in the browser. Every link RHI opens goes through this (`LinuxDesktopOpener.TryOpenUri`); the `xdg-mime` query
  and the handler wait run in the background, never on the UI thread (r1 C3). Checked on
  2026-12-16: the official Discord package registers `discord.desktop` (`MimeType=x-scheme-handler/discord`, `Exec=discord
  --url -- %u`); with no handler `xdg-mime` prints nothing.
- **Luma wiki mods on Discord** (2.9.6.6): the wiki shares 11 Luma mods on Discord only (Dead Space 1–3, the Yakuza
  remasters, Resident Evil 4 (2005)…, 16 Dec 2026). RHI Linux took those links for downloads and the install failed on the
  Luma trust policy. They are now Discord links: the install says where to get the mod, and the Luma row's button reads
  **Get on Discord** (the Nexus-only button's place). A same-named release build still fills the row, as upstream.
- **Help › Discord** is the ultraplace invite (2.9.5 `05573b93`, issue #130): a channel link shows an empty server to
  anyone not already in it.

### #357 — Batman: Arkham City RenoDX mod (2.9.5)

Upstream `77fba310`. boostedwarr's mod is `renodx-batmanac.zip` in RHI's database (the 32-bit add-on, a 64-bit DLAA / FSR
helper and its PhysX shader cache).
- **Zip packages**: a database snapshot that is a `.zip` installs the add-on inside it with its runtime files beside it,
  each on RenoDX's record (upstream lists them in a `.rhi-package.txt`). It must hold the one add-on it names, of the game's
  bitness; a file there that RHI did not place refuses the install. The wiki's links stay add-ons only.
- **DLSS and FSR files**: the newest DLSS (`nvngx_dlss.dll`, from the DLSS manifest) and AMD FidelityFX SDK v2.4.0's loader,
  upscaler and licence (upstream's pins, `DownloadSources.AmdFidelityFx`, fail-closed; checked again 2026-12-16) beside
  the helper. A file there that is not RHI's is kept, and one the user changes later (a DLSS picked in the DLSS panel) is
  theirs: removal leaves it and does not refuse over it. Without DLSS the mod falls back to FSR; without AMD's files it
  installs and says FSR is not available. No Wine overrides: these are not proxies (checked: Proton Experimental and the
  system Wine have no builtin `nvngx*` or `amd_fidelityfx*`).
- **Launcher options**: BmLauncher's settings the mod's README asks for (DirectX 11, MSAA and FXAA off, Depth of Field on)
  are written into `UserEngine.ini` and `BmEngine.ini` `[SystemSettings]` in the prefix's
  `drive_c/users/<user>/Documents/WB Games/Batman Arkham City GOTY/BmGame/Config` (Proton's `steamuser` first), UTF-16
  kept, line by line, inside the install's journaled operation: the new bytes are declared before they are written, so a
  crash in between is undone at the next start (r1 S3). A file is decoded strictly (UTF-16 with its mark, else UTF-8) and
  written back only when that round trip gives its bytes back; one in another encoding (Windows-1252…) is left byte for
  byte, with a note (r1 S6). A read-only file is
  left alone; a game that never started has no config yet, and the result says to start it once and reinstall. These are
  the launcher's settings, not command-line launch options, so Steam's and RHI's launch options are not touched.
- **The pop-up** before the install: upstream's text (what Install also does, what to do in the game), asked inside
  ReShade's one install confirmation (w15/reshade's `ConfirmUserInstallAsync`, after the manifest's warnings and the VAC
  notice) for the row, rhi-cli and Tune; a dropped add-on is not the database's zip and does not ask it.

Linux deviations: the zip's `renodx-batmanac-physx-host64.cache` is placed (the README's step 1; upstream's extension list
leaves it out). A package with files in subfolders is refused (none has any). Removal puts the launcher files' bytes from
before back (kept on RenoDX's record, the earliest across updates), unless the user changed a file since or locked it; the
result names a file it left. A change the user made between two installs stays theirs too: the reinstall marks the file,
and removal leaves it (Sol r2 C5: their Bloom edit is never lost to the earliest snapshot) (r1 C5; upstream leaves the launcher options as the mod set them). The AMD files are named on
the record as downloads of it (`Download.AmdLoader` / `AmdUpscaler` / `AmdLicense`, r1 C7), and when they cannot be had
the result says so in a fixed sentence, the reason in RHI's log (r1 C8). A reinstall reuses the cached zip (r1 S5).

### #286 — RenoDX for Source engine: one-click install (2.9.3), by the Linux route

Upstream `870f4a9` / 2.9.6.10 `SourceEngineSetup`, `MainViewModel.SourceEngine`. Code: `RenoDxSourceSetup.cs`,
`RenoDxDeploymentService.Source.cs`, `UpstreamGameLibraryPolicyService.ApplySourceEngine`.

- **Where it goes** (upstream `ApplySourceEngineFolders`): a game of RenoDX's Source engine database installs where its
  engine is: `bin` for a 32-bit game, `bin/win64` for Garry's Mod (and `bin` for its 32-bit build), the main folder for
  other 64-bit games. It applies while the game's patch target is automatic; a manifest install folder or Edit game wins.
  The folder move after the analysis (#293) takes what RHI installed in the main folder there (a 32-bit ReShade). That
  move is RHI's own decision, so a file RHI did not place where one of its files goes (a `bin/d3d9.dll`) refuses it: both
  stay, and the status line says why (Sol r2 S9; a manifest folder move keeps the game's file as `.original`, as before).
- **ReShade as `d3d9.dll`**: a Source game's ReShade installs as `d3d9.dll` (its own `d3d9=native,builtin` override)
  unless the user or the manifest chose a name. RenoDX's install refuses, with what to do, when RHI's ReShade is under
  another name or is the Vulkan layer (upstream reinstalls ReShade as `d3d9.dll` itself).
- **No DXVK of RHI's own**: upstream puts stable DXVK's `d3d9.dll` beside ReShade as `dxgi_dxvk.dll` and loads it through
  ReShade's `[PROXY]`. Under Proton the prefix's own `d3d9.dll` is DXVK already, and ReShade as the game's `d3d9.dll`
  loads it, so RHI Linux installs no DXVK and writes no `[PROXY]`. A runner without DXVK (the prefix's `d3d9.dll` is
  Wine's own, read from `syswow64` for a 32-bit game, `system32` otherwise and in a 32-bit-only `#arch=win32` prefix) or a
  launch command with `PROTON_USE_WINED3D` is
  refused with the reason; so is DX9 HDR on the game (it is the game's `d3d9.dll`).
- **reshade.ini as upstream**: `[GENERAL] Disable=1` (owned by RenoDX's record; removal takes it out), and `ReShade2.ini`
  written from reshade.ini before the first start without that line, for the runtime under DXVK that draws (one there is
  kept). A config RHI wrote that the user changed since stays on removal (Sol r2 S8; upstream deletes it). **dxvk.conf** in the game's main folder, beside its executable where DXVK reads it: the two `deferSurfaceCreation`
  lines (the user's other lines kept, the lines from before put back on removal, a file RHI created removed).
- **Garry's Mod's other build** gets its own ReShade (the staged one of that bitness), the add-on of that bitness, a
  reshade.ini copied from the main one with `Disable=1`, and `ReShade2.ini`; their shader paths point at the main install's
  shaders. A file RHI did not place there refuses the install before any download.
- **`-insecure`** goes into the game's launch options in RHI after the install, and comes out after RenoDX's removal
  (the row, rhi-cli, Tune and Uninstall game) only when this install added it: one the user had stays (Sol r2 S7; RenoDX's
  record notes RHI's addition, kept across updates). The note is an intent marker written before the launch option
  (pending, then added; Sol r3 S11): after a crash between the two writes, the next install, update or removal resolves a
  pending marker from the launch options, so RHI's -insecure still goes and the user's never does.
- **The notice** before the mod's first install: upstream's text (VAC and -insecure, HDR Full in the game), with what RHI
  sets up said the Linux way. It is part of ReShade's one install confirmation and takes the VAC notice's place there, with
  the game's VAC line first, so VAC is asked once; once it is dismissed, the usual VAC question is back.
- **Update and removal**: an update applies it all again and changes nothing more; removal (and Uninstall game's dry run,
  which changes nothing) takes it all out in RenoDX's one journaled operation. ReShade stays (its own row removes it).

Linux deviations: no DXVK download and no `[PROXY]` (above); Garry's Mod's other build gets no Wine override of its own
(DXVK's own `d3d9` override covers it under Proton and with Wine's DXVK setup); the notice is shown for a game of the
Source database whether or not a named RenoDX mod would win. **Not proven in a running game**: the install, the files and
the removal are tested and shown in the real app with a Source game's folder layout, but no Source game was started (wave
15 starts nothing that uses the GPU). That ReShade's Vulkan runtime draws the add-on over Proton's DXVK needs an owner test.

## Parity notes (upstream 2.9.5–2.9.6.10, lane platform-rest)

### #322 — Backup and restore (2.9.5)

What you get, as upstream:

- Settings › Tools & Maintenance › **Backup and restore**, after Game library and before Data location, in two columns:
  Backup folder with Choose folder…, Automatic backups (Off / On) and the last backup's line on the left; Back up now,
  Restore from a backup… and Open folder, and what they did, on the right. Upstream's words and tips.
- Choosing the first folder turns automatic backups on and makes a backup. Automatic backups run after the first scan
  of a start, at most once a day and only when something changed (a fingerprint of the stores' sizes and times, the
  games, what is installed in them and their settings files), and keep the newest 5 `RHI-backup-*.rhibackup`.
- A backup (a zip: `backup.json`, `rhi/<config|data|state>/…`, `games/<n>/…`) holds RHI's settings, every per-game
  choice, presets, custom builds, chosen artwork, notes and play time, what RHI installed in each game, and the
  games' own settings files (ReShade.ini and the preset it names, ReShade2.ini, relimiter.ini, DisplayCommander.ini,
  OptiScaler.ini, HSF.ini, dxvk.conf; Linux adds Luma.toml). It is written beside its name and renamed into place.
- Restore from a backup… checks the file, says when it was made and what is in it, and on Restore and restart RHI
  restarts and applies it before reading any setting. After the first scan the review lists each game in the backup
  with what was installed (ticked when the game is here and it isn't installed now), its settings files, and the games
  not found; Restore installs the ticked ones game by game in upstream's order, then puts the settings files back,
  keeping the ones already in the folder; Don't restore keeps the settings; Later asks at the next start. Extras are
  not installed again, as upstream.

Linux deviations:

- **Every RHI store is listed** (`BackupStores`): included, or excluded with its reason (secrets, `backup.json`, caches,
  logs, this PC's launcher and Steam file changes, journal, instances, install records). `BackupRestoreTests`
  reads every store path the source builds from RHI's config, data and state folders and fails on one in neither list,
  so every store is in one of them (Tune presets, your own ReShade.ini files, the Extras view, Spotlight's layout and notes
  included), and a store added later goes into one, one line, before it ships.
- **Never in a backup:** a Wine prefix or any game file (a game's settings files only, by name, at most 1 MB, never
  through a link; tested on a library with prefixes, DLLs, exes and paks), downloads and caches (`RhiCache`), and install
  records. Upstream never restores install records either: the review installs again through the normal install code, so
  a record only ever stands for files RHI placed and finds (start-up recovery's and Shift + Refresh's rule, #345).
- **A restore is one recorded transaction** (`RhiRestore`), and a backup is untrusted input: every entry is checked and
  staged first (a planted token, install record or path outside RHI's folders is ignored), the files it replaces are
  copied to `state/before-restore/<time>` (the newest 3 kept; upstream: `Backups\before-restore-<time>`), a record names
  each target with the hash of what the restore writes and of its copy before anything changes, each file is replaced
  atomically by a rename (never written through a link; a folder this PC doesn't have yet, such as `data/` on a new PC,
  is made one level at a time and synced, after the root and every level already there are checked, and each new level
  is looked at again before the next), and a failure or a crash halfway puts every target back (the next start does it
  before reading any store). Threat model: a backup file is untrusted; another process of the same user racing these
  checks is not defended against, since it could rewrite `~/.config/rhi-linux` directly (no descriptor-relative writes).
- **Restored executable content reaches no game until the user approves it** (council r1): a restore that brings new bytes
  for a custom DLL in `data/Custom/DLLs` writes them down first (`state/custom-dlls-restored.json`: the file name and the
  hash the restore wrote). The custom DLL updater (at start-up and on the folder watcher) never puts those bytes into a
  game until the restore review's "Custom DLLs from the backup" box for that game is ticked and Restore chosen; each box is
  unticked at first and names the game and the files. Don't restore, Later and a restart leave every game as it was; a
  file the user puts in the folder afterwards (other bytes) updates as before. Upstream has no custom DLL updater.
- **Links:** the whole target path is checked, the leaf included, at staging, right before each write and in the
  rollback. A folder link inside RHI's folders refuses the restore; a store that is a link here (a settings.json kept in a
  dotfiles repository) is left as it is, never written through, and the review lists it.
- **A rollback that can't finish keeps its record and its copies**, with what is left, and RHI then opens no store
  (what it staged is dropped: nothing days old is ever applied). Every start checks for the record before it registers
  as RHI's instance or opens its control socket, so a second launch (or rhi-cli's) stops at the same place. It shows a
  small window that names the problem (a folder it can't write, a copy that's gone, a record it can't read) and offers
  **Try again** and **Keep things as they are now** (asked once more; the record goes, checked, and the copies stay in
  `before-restore`); for the backup's state the user restores the backup file again, which checks it afresh. Each choice
  takes the start-up barrier and reads the record again under it: one another window changed or settled meanwhile is
  shown, not acted on, and no start reads a store while a choice runs. Each choice is logged. A target is put back only
  while it still holds what the restore wrote, so a file the user changed since (to fix the folder, say) is kept.
- **A start-up barrier** (`state/restore-startup.lock`, a flock) is taken by every starting RHI before it opens any store
  and held across the restore's recovery and apply, so a second window never reads a store halfway through a restore. A
  start that can't take it within 3 minutes doesn't start and says why.
- **Another PC's folders:** the stores that name folders (settings.json, game-library.json, xbox-folders.json,
  screenshot_folders.json) keep only the folders that exist here. Existence is not identity: a hand-added game and a
  game's Edit game folders (root, binaries, executable) come back only when this PC's library has the same ones; one
  whose folder is missing, or is here but this PC's library doesn't have it for that game (it may hold another game), is
  left out (its name, bitness and the rest stay) and the review lists it to set again. A hand-added game counts as this
  PC's only when this PC has one with the same name, folder and executable: two games in one folder stay two games.
  Games are matched by their store's id first (a Steam AppID or Heroic app name is the same on every PC), then by name
  and store, then by a name only one game has; never by folder.
- **Refusals:** while a game runs (any game in the library, safe mode included: wider than upstream, as the data move,
  #321), while RHI is busy (the operation gate), asked again after the confirmation. From the moment it takes the gate,
  before it copies the backup, until the restart RHI starts no game (Play, rhi-cli launch, shortcuts, safe mode say why);
  a staging that fails gives the gate and launches back. With another RHI window open the
  start keeps the restore for later and says so.
- A game's settings files are only the named ones (at the depth they live, OptiScaler.ini in its `OptiScaler` folder,
  Gyro4All's `gyrolib.ini` and `Gyro4All.ini` in `Gyro4All`, and `dlss-enabler.ini`), and the preset a backed-up
  ReShade.ini names, inside the game's folder; any other `.ini` in a backup is ignored.
- The review installs through rhi-cli's install path (#329), finding each game again by its library key, and never answers a question for the user: an install that
  would ask (a manifest warning, a notice) is listed as not installed, with the question. DXVK in a backup is RHI
  Linux's DXVK HDR build.
- The backup folder, automatic backups and the last backup are in `backup.json` (not settings.json, which the Settings
  page rebuilds), and never in a backup: a new PC chooses its own folder. Upstream warns about a folder on the Windows
  drive; RHI Linux warns about one inside RHI's own data.
- Tune (#347): `tune-presets.json` is backed up, and a restore brings its presets back but keeps this PC's tuned games
  (`KeepFromThisPc`): a tuned game names pre-Tune copies of this PC's game files (`data/tune-backups`, never in a backup),
  so a tuned game from a backup would send Untune and Uninstall game looking for copies that aren't there. On a new PC no
  game is tuned; on the same PC the games tuned now stay tuned, with their copies. The merge runs under Tune's own lock
  (`tune-presets.json.lock`), so Tune can't write between the read and the restore. A damaged Tune file, in the backup or
  here (`[]`, cut-off JSON, or anything Tune's own loader refuses, such as `"Presets":42`), or a lock Tune keeps, leaves
  this PC's file as it is, and the review lists it. The backup's file, this PC's and the merge are each loaded through
  Tune's loader (`TunePresetFile.CanLoad`, registered with `RestoreLoadChecks` at start); a merged store with no loader
  registered is refused. The Extras view (extras-view.json) and
  RTX Encore presets are backed up, and so are your own ReShade.ini files (`data/inis/reshade-inis`, #349); the No
  Addons pass's per-game marks (`state/no-addon-reshade.json`) stay this PC's; HSF's keys are in each game's HSF.ini; Spotlight's notes (game_notes.json) and layout,
  the collections (game-library.json) and the sort order (settings.json) were already in.

Not ported:

- NVIDIA driver settings: there is no NVIDIA driver profile under Wine/Proton; each game's NVIDIA settings are RHI's own
  launch-variable settings (#211, #373), in the library and settings, so they come back with the per-game choices.

### #325 — Update All: what it will update, what it didn't, DXVK and Luma, Defer while gaming (2.9.6.7, 2.9.6.10)

- As upstream, pointing at Update All lists each game and its updates ("Lies of P: ReShade, RenoDX", by name, 20 games
  then "…and N more") under the count. The library check pass now checks every component of a game (it stopped at the
  first update), and a game's own analysis fills its line too.
- After a manual Update All, "Some updates weren't installed" lists each update that failed, was deferred because the
  game runs, or is held by another mod, with the reason. What the update inclusion leaves out and what could not be
  checked are not in it (no update is known for those); rhi-cli's `update` already lists `notUpdated`.
- Settings › General › Updates › **Components to check** is upstream's two lists of four, with **DXVK** and **Luma**.
  Off: never checked or updated in any game; the DXVK HDR and Luma ⚙s have the per-game Update All row (#331).
  rhi-cli: `settings set --check-dxvk` / `--check-luma`, and `settings get` answers `checkDxvkUpdates` /
  `checkLumaUpdates`. Linux deviation: RHI Linux's DXVK is its DXVK HDR build (Wine and Proton run Direct3D through their
  own DXVK). `game overrides --exclude-updates` stays not_available with the rest of `game overrides` (#331).
- **Defer while gaming** (Automatic updates, off by default): the background component pass (with Follow newest and the
  Launchpad order) and the library check loop wait while a game RHI launched runs, and run once it closes, or at once when
  the setting is turned off; a held pass doesn't move "Last checked". Checks the user asks for (Update All, Refresh) are
  never held. Linux deviation: RHI Linux often hands a launch to Steam, Heroic or Lutris, so "a game launched through
  RHI" is watched with the running probe Update All uses (the executable on a process's command line), from the launch
  until it closes, or until it hasn't shown up within three minutes (`LaunchedGameWatch`, as Play activity; a relaunch
  while it looks keeps its own start). A hold lasts at most 6 hours a game session: a game RHI never sees close never
  stops updates for ever. After the cap RHI keeps watching until that session ends, so the next game session is held
  again. RHI Linux's
  own update check and the NVIDIA driver check run at start only, so there is nothing periodic of theirs to hold.

### #327 — Speed-ups (2.9.6.3, 2.9.6.4, 2.9.6.6)

Measured on the nested virtual KWin (Mesa llvmpipe, isolated HOME, 120 Steam games with covers), the build before these
items and after, the same steps (`.scratch/w15/platform-rest/proof/measure.sh`):

| | Before | After |
| --- | --- | --- |
| Start to game list (log line) | 5407, 5510 ms | 5079 ms |
| Game switch (5 games) | 1027–1064 ms | 1023–1060 ms |
| RSS after 10 minutes (Classic) | 537 MB | 529 MB |
| GitHub cache on disk | 3,891,289 bytes | 297,937 bytes |

The switch is almost all one wait: those test games have no PE imports, so each waits the PCGamingWiki fallback's
1 s selection budget (#102; the log's stage timings: probe 1002 ms, everything else under 70 ms). Real games whose
executable says its API don't take that path. Start and memory are within run-to-run noise.

Ported:

- **GitHub cache compressed on disk** (upstream 2.9.6.6): `github-api-cache.json` is gzip (JsonFileStore's compressed
  option); a plain file an older build wrote still reads, and the next save compresses it.
- **120 covers kept** (upstream 2.9.6.3): Spotlight's shelf keeps the covers it showed last, at most 120, instead of every
  cover it decoded (they already load off the UI thread).
- **Timings in the log:** "library listed N ms after start" at every start, and with verbose logging each analysis's
  time by stage (index, probe, prepare, derive), so these can be measured again.

Already so on Linux (checked): the game list appears without reading any game's component files (DLSS files, ReLimiter,
DOF Fix, config folders: read for the selected game only, off the UI thread, by its analysis); the catalogues load once
(the upstream manifest fetched once per run, pcgw_data.json one shared background load, the RenoDX databases cached); the game list's search waits for a pause in typing; covers decode in the background;
DLL identity checks stream the file (#34); a game's file index is built once per selection and shared by every
consumer;
the component rows are rebuilt once per published analysis; the GitHub API answers are batched to disk (#244) and
asked compressed (#324).

Not ported:

- DLSS scans skipping asset folders: upstream prunes them in its own DLSS walk. RHI Linux has no separate DLSS walk: one
  file index serves every detector, and some read those folders (ReShade's `reshade-shaders`, `Saved` configs), so
  pruning it would change detection.
- Update checks several at a time: #324 keeps one update check at a time on Linux, and a pass checks its components in
  order through backends that share the GitHub cache and the pulled-release holds; running them together needs those
  made safe for it first. A later ticket.
- Upstream's packaging (ReadyToRun without single-file extraction), NVAPI profile lookups, WMI, the Task Scheduler and
  Windows registry items: Windows-only. Settings › Displays reading the monitors in the background is the driver-displays
  lane's (#371).
- Hidden Tabs / Spotlight sections built when opened: on Linux each section is a part of the window, shown or hidden, and
  its content comes from the selected game's analysis, which every layout shares. A switch measured above spends under
  70 ms outside the wiki wait, so building sections later wouldn't make it faster; not changed.

## Parity notes (upstream 2.9.5–2.9.6.10, lane reshade)

### #349 — Global + Select, your own ReShade.ini files, startup banner, menu position, built-in add-ons (2.9.5, 2.9.6.3, 2.9.6.10)

What you get:

- **Global + Select** (upstream 2.9.6.10 `ReShadeModes.GlobalSelect`) for shaders and for add-ons, in the ReShade ⚙ ›
  Shaders and addons manager, under upstream's names and in its order: Global, Select, **Global + Select**, Off (the
  row's labels since this lane; they were "Use the global set / Choose for this game / None"). The global packs and
  add-ons show ticked and greyed; the game's own ticks are its extras. The game's own picks are saved, not the global
  ones, so a later change to the global set reaches the game: the global set's batch updates Global and Global + Select
  games alike. A game's effective set is the global set, then its own picks (`Union`, no duplicates).
- **Select ReShade.ini** in the ReShade ⚙ › Files (upstream's place, 2.9.6.10 `ReShadeIniLibrary`): any file in
  `inis/reshade-inis` in RHI's data folder (`LinuxPaths.RhiData`, so a Data folder beside RHI holds it too) replaces the
  game's ReShade.ini as it is, line endings included; the one it replaces is kept beside it as `ReShade.ini.rhi-backup`
  (the same file again keeps the earlier backup, as upstream). A game in a display mode keeps that mode's values.
  **Open the reshade-inis folder** beside it creates and opens the folder. Refused, changing nothing, for a running game
  (upstream's "Close the game first"), a name outside the folder, or a file over 1 MiB.
- Settings › ReShade, RenoDX & Luma › Keys, screenshots and brightness, under Effect list style in upstream's order:
  **Built-in add-ons** (Disabled / Enabled, 2.9.5), **ReShade menu position** (ReShade default / Left / Right, 2.9.6.3)
  and **Startup banner** (Shown / Hidden, 2.9.6.10), with upstream's tooltips. A new install's ReShade.ini gets them
  (the templates turn the add-ons off and show the banner, so an install writes only a change); **Write these to all
  games** writes them both ways (the menu side only when Left or Right) into ReShade.ini and its numbered
  `ReShadeN.ini` files, never `ReShadePreset.ini` (upstream 2.9.6.3's fix; RHI Linux never wrote presets there).
- The keys: the banner is `[OVERLAY] TutorialProgress=5` (4 is "tutorial finished"; Shown only undoes 5 or more, a
  tutorial part way through stays). Checked in ReShade's own source (`source/runtime_gui.cpp`, main branch):
  `show_spinner = … || _tutorial_index >= 5`, and the banner's text is drawn only when `!show_spinner`; ReShade 6.8.0,
  the newest tag, doesn't have it, so older versions still show the banner, as upstream's tooltip says. Built-in add-ons
  edit only the two names in `[ADDON] DisabledAddons`. The menu position turns round ReShade's plain left / right
  dock split in `[OVERLAY] Docking` (or writes ReShade's own default layout the other way round for a file without one);
  a layout the user arranged another way is left alone (upstream `ReShadeOverlayDock`).
- rhi-cli: `settings` reports `reshadeStartupBanner` (`shown` / `hidden`), `settings set --reshade-banner shown|hidden`
  saves it, and `reshade-write-all` runs Write these to all games and answers `written` (games written).

Linux deviations:

- The choice is a row of upstream's names at the top of each tab of the game's Shaders/Add-ons manager (RHI Linux's
  layout B, #179), opened from the ReShade ⚙ › Shaders and addons, where upstream has two dropdowns in the ⚙ that open
  the picker: **Global, Select, Global + Select, Off** for both shaders and add-ons. Upstream's shader dropdown also has
  **Custom** (only the user's own shader folder) between Global and Select; on Linux that is the global list's
  "Custom Shaders (local)" entry (#179's layout B: the global list itself is upstream's global Off / Custom), so the
  shader row has one choice fewer. Upstream's add-on dropdown is the same four.
- A game's own pick that later becomes part of the global set stays the game's own in Global + Select (shown ticked
  and greyed with the global ones), so taking it out of the global set again leaves it in the game. Upstream's
  `Extras` drops such a pick when the game is saved again.
- Upstream keeps the two DLSS 5 tools apart in Global + Select (`GlobalAddonsBeside`). On Linux the DLSS5 Tool and
  ShortFuse are Neural Rendering components, never Addon Manager entries, so there is no pair to keep apart.
- Write these to all games also skips a running game (counted as skipped): ReShade writes its own ReShade.ini when the
  game exits, which would undo it (upstream asks you to close games first). "Locked" games are the ones RHI may not
  write into now (no confirmed patch target, an Xbox title its installer is working on, records at a moved folder),
  as for every INI write; upstream's per-game "Keep ReShade.ini updated" lock is still not ported (no Linux row, see
  #181's notes). Hidden games are left out, as upstream.
- Select ReShade.ini is journaled on ReShade's record where RHI installed ReShade (a rollback puts both files back), and
  a ReShade.ini linked to `~/.config/ReShade` is written at its target under the one ReShade.ini link rule.
- Upstream's fixes "Addons Off getting the global addons back at each start or Refresh" and "the DLL naming switch shown
  off at startup" don't apply: RHI Linux has no start-up add-on sync outside the effective set (#179), which returns
  none for Off, and its DLL name is a dropdown read from the record.

Not ported:

- rhi-cli `reshade-settings` (a game's channel, DLL name, shaders, presets and ReShade.ini) and `addons` (a game's
  add-on mode and selection): upstream drives them through its ⚙'s shared methods; RHI Linux's ReShade ⚙ has no such
  shared entry points yet, so they stay `not_available` with that reason. Follow-up: #387.

### #350 — Legacy No Addons channel, add-on-free ReShade for anti-cheat games, ReShade 6.8.0 (2.9.6.2, 2.9.6.3, 2.9.6.10)

What you get:

- **Legacy No Addons…** last in the ReShade ⚙ › Setup › ReShade channel list (upstream's place; not in Settings' default
  channel, as upstream keeps it per game): pick a version from the same legacy list and Apply. RHI downloads reshade.me's
  `ReShade_Setup_<version>.exe` (the build without add-on support) into its own cache folder and keeps the game on it:
  the update check says it is pinned and Update All leaves it, like Legacy. As with No Addons, the add-ons that need
  add-on support (RenoDX, ReLimiter, Display Commander, Addon Manager add-ons) are switched off. Refused for the Vulkan
  layer with upstream's reason.
- **Anti-cheat games** (manifest `noAddonReShadeGames`, HELLDIVERS 2): once per game, at start after the first scan, an
  add-on (Stable) ReShade RHI put there is reinstalled as No Addons (the add-ons go off with it) and the status line
  says so; a game without RHI's ReShade gets No Addons when ReShade is installed (the ⚙ shows No Addons first); a game
  on another channel, on the Vulkan layer, or not listed is only marked. A running game is tried again at the next
  start. A channel you then pick in the ReShade ⚙ stays: the pass never touches a marked game again.
- The Shaders/Add-ons manager's install on such a game without RHI's ReShade installs No Addons too (it starts from the
  game's fresh-install options, as the ReShade row does).
- **ReShade 6.8.0** in the Legacy list: it comes from upstream's manifest `legacyReShadeAvailable` (checked: 2.9.6.10's
  manifest lists 6.8.0 last), which RHI Linux already reads (#186).

Linux deviations:

- Legacy No Addons is stored as the No Addons channel with a pinned version (one record shape), so every existing No
  Addons rule applies to it unchanged; upstream writes the channel as "6.3.3 (No Addons)".
- The swap's add-ons are switched off and kept (`.rhi-off`), as RHI Linux's No Addons switch always does (#91/#170),
  where upstream removes RenoDX, ReLimiter and Display Commander.
- The once-per-game marks are `no-addon-reshade.json` in RHI's state folder (applied / declined per game, keyed like the
  ledger); upstream keeps `ManifestNoAddonApplied` in its name mappings. The pass runs as one operation and waits for the
  next start when another operation is running.

### #351 — Add-on lists like the Shader Picker; 23 new shader packs with Details links (2.9.6.6, 2.9.6.8)

What you get:

- The ReShade add-ons tab (the game's picker and the global one from Settings) as upstream 2.9.6.8's `AddonPickerUi`:
  a toolbar that stays above the scrolling cards with **Search addons...**, **Open Custom Folder**, filter pills (All,
  Enabled (n), then each category: HDR & Display, Shader Toggling (REST), Capture & Screenshots, 3D, VR & Depth,
  Utilities & Input, Custom Addons, by upstream's rule) and "n of m enabled"; cards by category ("HDR & Display (1 / 4)"),
  enabled first, in up to two columns of at least 350 px (upstream's `AutoFitGrid` 350 / 2), each with its switch,
  version badge, architectures, description and Details link. The global set's ⚙ and the game's share it.
- **REST Enhanced** by Pav-Osmolski comes from upstream's manifest `addonPacks` (where upstream put it), which the Addon
  Manager already merges.
- **23 new shader packs**: upstream hard-codes them in `ShaderPackService` (not the manifest), so they are in RHI Linux's
  built-in catalogue with upstream's ids, names, descriptions and download links (Shades by JakobPCoder requires
  iMMERSE, as upstream). Every pack has a **Details** link to its repository, by upstream's `DeriveRepoUrl` (GitHub and
  GitLab over https; rhi-cli's `shaders list` `repoUrl` uses the same rule now). QD-OLED APL Fixer moves to Recommended
  (upstream 2.9.6.6's manifest note; SD Shaders comes from the manifest already).

Linux deviations:

- Version badges show the release a pinned download names (REST Enhanced's `v1.7.8.680`) and "Local" for custom
  add-ons; RHI Linux keeps no version cache for add-ons it hasn't downloaded yet, where upstream shows its staged
  version.
- The Custom folder button sits in the add-ons toolbar (upstream's place); the dialog's bottom row keeps Open Custom
  Shaders only.

### #352 — Prerequisites install themselves (2.9.6.4, 2.9.6.6)

What you get:

- Installing RenoDX HDR, ReLimiter, Display Commander, DOF Fix, MFG Unlock or Luma installs ReShade first, and RE
  Framework before ReShade on RE Engine games (on Linux since #212, `ManagedDependencyPlanner`); the install-note dialog
  names each component added on the way, and rhi-cli installs read the same plan through the shared confirmation step.
  This lane adds tests of the order and corrects the FAQ line that said a component waits for ReShade.

Linux deviations:

- An external ReShade the user installed satisfies the ordinary add-ons and is never adopted; Luma and ShortFuse need
  RHI's own ReShade (kept from #212).
- On a game whose new ReShade would be the build without add-on support (#350's anti-cheat games), an add-on is refused
  while planning, with the reason and the way out (choose Stable in the ReShade ⚙ first), and nothing is installed.
  Upstream installs ReShade first and then finds the add-on can't load.

### #353 — Valve Anti-Cheat warning before installing into a VAC game (2.9.6.6)

What you get:

- Steam's app cache is read offline for `appinfo › common › category › category_8` ("1", or a non-zero number: Steam's
  store category 8, Valve Anti-Cheat), by the reader the library lane already has (`SteamAppInfo`, appinfo.vdf versions
  27–29, and since #386 the `appinfo_XX.vdf` shards), not a second parser; the game carries `Vac`: `Yes`, `No`,
  `Unknown` (Steam's app cache is there but has no readable entry for the game) or `NotRead` (no app cache at all).
- Before RHI changes such a game's files at the user's request, upstream's **Valve Anti-Cheat (VAC)** notice asks
  first: Continue / Cancel and **Don't show this again for this game**, remembered per game (keyed like the ledger) only
  with Continue, as upstream. Every user-started install goes through the one confirmation (`ConfirmUserInstallAsync`:
  the manifest's warnings, then this notice and the other pre-install notices): a component's row, the ReShade ⚙'s
  Apply, the Shaders/Add-ons manager's install and Apply, ShortFuse, Luma, and every dropped or watched file (a RenoDX
  or Luma package from an archive or alone, any other add-on). rhi-cli installs answer `needs_confirmation` for it
  unless `--force`.
- **Path of Exile 2** warns before ReShade is installed (upstream 2.9.6.10's manifest `installWarnings`: "You'll
  probably get banned by installing this."), through the same confirmation, also when another component installs
  ReShade on the way.

Linux deviations:

- Upstream asks before an install; RHI Linux also asks before the Shaders/Add-ons manager's Apply on a game that
  already has RHI's ReShade, since that writes into the game folder too.
- Current Steam clients write 256 shards `appcache/appinfo/appinfo_00.vdf` … `appinfo_ff.vdf` (magic `0x0756442A`)
  instead of `appcache/appinfo.vdf`; upstream 2.9.6.10 reads only the old file, RHI Linux reads both (#386).
- **Unknown asks too** (upstream has no unknown: an unreadable `appinfo.vdf` is "not VAC" there): when the game's Steam
  has an app cache (`appinfo.vdf` or a shard) but RHI can't read an answer for the game from it, the same notice asks
  with the same choices and the same per-game box, saying "RHI couldn't read whether {game} uses Valve Anti-Cheat
  (VAC)…". With no app cache at all, nothing asks, as upstream. Two library entries for one game keep the one that
  warns more.

## Parity notes (upstream 2.9.5–2.9.6.10, lane steam-appinfo)

### #386 — Steam's sharded app cache, `appcache/appinfo/appinfo_XX.vdf` (format 42, magic 0x0756442A)

- **What the user gets.** On Steam clients from November 2026 (Steam converts `appcache/appinfo.vdf` into 256 shards and
  deletes it), RHI reads the shards, so its uses of Steam's app cache work again: the real name of an `appid_…` game
  (#346), Steam's tools, runtimes and DLC kept out of the list, and native-or-Proton detection from `oslist`. Older
  clients' single file (magic 0x07564427–0x07564429, formats 39–41) is read as before; the shards are format 42.
- **Ahead of upstream.** RHI 2.9.6.10's `SteamAppInfoReader` reads only `appinfo.vdf` versions 0x27–0x29 (checked with
  `git show RHI-2.9.6.10:RenoDXCommander/Services/SteamAppInfoReader.cs`), so upstream has the same blind spot on
  Windows. Nothing in the UI changes.
- **Where the layout comes from** (fetched 2026-12-16; no real Steam folder was read):
  - xPaw/SteamAppInfo, README "Shard Files (Version 42+)" and `SteamAppInfoParser/AppInfo.cs` `ReadShard`: file names,
    the shard hash, the header, index and data layout;
  - protontricks, `src/protontricks/steam.py` `_iter_v42_appinfo_dir`: the same header and index, read independently;
  - Bridgeplay PR #4177 (raymondchins/Bridgeplay): each entry's SHA-1 matched its KeyValues on a real beta cache
    (1,387 records), and the newer layout wins when both exist;
  - tralph3/Steam-Metadata-Editor, `src/appinfo.py` (`update_app`, `get_binary_checksum`): in `appinfo.vdf` the binary
    SHA-1 (magic 0x07564428 and 0x07564429) is taken over the KeyValues as stored, key indexes included in 0x07564429.
    Its README says Steam accepts the files it writes.
- **The layout** (all little-endian). A 44-byte header of eleven uint32: magic, universe, shard index, shard count, app
  count, index size, string count, string table size, data size, index CRC, header CRC. Then the index: per app
  `appid, data offset, data size, summary size` and a summary of that many bytes (change number, PICS token, type flag
  and so on, values copied from the KeyValues). Then the shard's string table: NUL-terminated key names with no count.
  Then the data: per app a 20-byte SHA-1 of its binary KeyValues and the KeyValues, whose keys are int32 indexes into
  that shard's string table (as in format 41, magic 0x07564429). The string table is **not** at the end of the file,
  as the ticket guessed.
- **Reading only what the library needs** (`SteamAppInfoCache`):
  - An app is looked for in the shard its id hashes to: the low byte of the MurmurHash3 32-bit finalizer of the app id
    (xPaw's README). An app that isn't there is looked for in the other shards' indexes before it counts as unknown,
    so a wrong hash would cost one read of every index but lose nothing.
  - Only wanted entries are parsed. A shard's key table is read the first time one of its entries is wanted. Only
    `appcache/appinfo/appinfo_XX.vdf` names are read, in that folder only (no recursion).
  - Each file is cached until it changes: by its size, modification time, device and inode, and change time (statx,
    through RHI's `FileIdentity` and `FileChangeTime`), so a rewrite to the same size with the modification time put
    back is still seen. A rescan with nothing changed opens no file, and a changed shard is the only one read again.
    Before #386 the single file was read again on every scan.
  - The key table is read in the same visit as the entries it serves and never kept. A file whose stamp changed while
    it was read is read once more; if it changes again its apps are unknown for that scan, so old keys are never
    paired with new data.
- **Both layouts present.** The newer one is read first (the newest shard against `appinfo.vdf`), and the other only
  fills in apps the first one lacks. That covers a client moved back from the beta, which writes the single file again.
- **Fail safe.** Anything below leaves those apps out of the result with a detector warning; nothing throws out of the
  Steam scan, and nothing is allocated past the caps:
  - a shard with an unknown magic, header sizes that don't fit the file, or a cut-short index or key table;
  - a header claiming more than 65,536 apps, 8 MiB of index, 262,144 keys or 8 MiB of key table, or a key longer
    than 1,024 bytes (refused before the index or table is read);
  - an entry larger than 8 MiB (refused while the index is read, before any allocation);
  - an entry whose SHA-1 doesn't match its KeyValues, whose `appinfo/appid` isn't the app the index named, or whose
    KeyValues don't parse, aren't closed before the entry's end or have bytes after them;
  - in `appinfo.vdf` the same, without the app id check (the id sits in the entry itself): the binary SHA-1 is checked
    for 0x07564428 and 0x07564429 (0x07564427 has none), an entry over 8 MiB or a string over 1 MiB is refused, and the
    one key table may hold at most 1,048,576 keys in 32 MiB (refused before it is read), none over 1,024 bytes;
  - a file that keeps changing while it is read.

  An app the cache lacks is left out too. Left out means unknown: `SteamAppClassifier.Vac` answers `Unknown`, never
  `No`, and type and platform fall back to the manifest rules, as for a missing file.
- **The caps** are not measured on real shards, because none can be read here. A shard holds about 1/256 of the apps
  Steam knows (hundreds), and an index entry is about 80 bytes. Every cap sits far above that and still keeps a hostile
  file cheap to refuse.
- **No recorded real shard.** The fixtures are synthetic, written byte by byte from the sources above. A shareable real
  shard can't be made without reading the owner's Steam folder, which this work doesn't do.
- **Not checked: the two CRC fields.** The CRC variant hasn't been confirmed on a real shard, and a wrong guess would
  make every real shard look damaged. The SHA-1 of each entry RHI reads covers the data it uses.
- **Flatpak Steam.** No special case: the app cache is read under each Steam root `LinuxPaths.SteamRoots` finds,
  including `~/.var/app/com.valvesoftware.Steam/.local/share/Steam` (`FlatpakSteam_ShardsAreReadFromItsOwnRoot`).
- **VAC (#353, lane reshade).** The reader takes `common/category/category_8` as upstream does. The fork had no
  "unknown" before #386: upstream 2.9.6.10 and w15/reshade both treat an unreadable `appinfo.vdf` as not VAC, so no
  notice shows. This lane reports `Yes` / `No` / `Unknown`. Merged into w15/reshade: `Unknown` with an app cache
  present asks a "may use Valve Anti-Cheat" notice; with no app cache at all, nothing (see #353).

## Parity notes (upstream 2.9.5–2.9.6.10, lane experimental)

### #367 — Experimental section: URTI, CRCGI v3, FrameWarp (2.9.6–2.9.6.9)

- **Section** (2.9.6 `16730f0f`): Experimental, with upstream's notice and groups (Ray Tracing: URTI, Global
  Illumination: CRCGI, Reprojection: FrameWarp), in every layout. Classic+: just before Management by default; a saved
  order without it gets it just before Management (upstream `DetailSectionOrderTests`). Tabs: between Neural Rendering
  and Management (upstream's `FixedTabOrder`). Spotlight's Tune: six tiles, three per row (2.9.6.3). Collapsed header
  and At a glance list each installed item with its version. The rows use the Components row (Install / Remove, ⓘ to the
  GitHub page, ⚙), kinds URTI 29, CRCGI 32, FrameWarp 33; Update All keeps URTI and CRCGI current (upstream's refresh at
  launch).
- **URTI** (2.9.6 `16730f0f`, `451f0a6a`): `urti.addon64` and `urti.ini` in ReShade's add-on folder (an existing
  urti.ini is the player's and stays), `urti.fx`, `urti_depth.fx` and the two ReShade headers in RHI's tree
  `reshade-shaders/RHI/URTI/Shaders` (added to EffectSearchPaths), the URTI technique switched on in the preset, and
  Generic Depth on. Removal takes `urti_log.txt` too. Refused, as upstream's `UrtiBlock`: not 64-bit, not DirectX 12,
  anti-cheat list. The install says when HSF is in the game, and when ReShade is older than 6.8. ⚙: upstream's settings
  (Start on, Shadow rays, Calibration, Capture length, Reflection F0, Jitter correction, UI snapshot, Measure sunlight,
  UI zone) and Use RHI's profile, each write journaled on URTI's record.
- Linux, **URTI's release**: upstream reads `releases/latest` for `URTI.zip`. Since v109 (2026-12-01) the latest holds
  only `URTI-Unreal.zip` (URTI's Unreal Engine build, another layout with no effects), so upstream 2.9.6.10 finds
  nothing. RHI Linux takes the newest full release with `URTI.zip` (v108, SHA-256 `32ffaed7…3279b5` = GitHub's digest).
- **URTI with HSF**, and **one confirmation**: the rows ask through w15/reshade's `ConfirmUserInstallAsync` (the
  manifest's warnings, then the VAC notice and the anti-cheat notice), and URTI's own notes are asked in that same step
  after VAC: HSF in the game (upstream's Install anyway / Cancel) and a card RHI can't read. Continue installs, Cancel
  installs nothing, and nothing is asked twice (the install message no longer repeats them).
- Linux, **rhi-cli `--force`** (round 3, Sol S9): what a forced install accepted (the manifest's warnings, the VAC and
  other notices, a component's own notes) comes back in the success reply's `warnings` (a Linux addition; in bulk
  replies on each game's entry), so nothing it agreed to is lost. URTI and CRCGI have no rhi-cli target, upstream's
  surface has none either; their notes reach `warnings` if one is added.
- Linux, **URTI ⚙**: Calibration, Capture length and Reflection F0 are lists of values (upstream: text boxes); a value
  set by hand is listed too.
- **Ray tracing card** (upstream `UrtiBlock`, `GpuFamily.NotRtx`): RHI reads NVIDIA cards (the driver gives the model,
  as for RTX Hair's files, #362) and every display controller's PCI vendor. URTI is refused, with upstream's line and
  the model, only when every display controller is NVIDIA and the driver names a card without DirectX 12 ray tracing (a
  GTX). Linux: with any other GPU in the machine (an AMD card beside a GTX), with no NVIDIA driver, or when the PCI tree
  can't be read, RHI can't tell which card renders the game: URTI installs, and its confirmation says RHI can't read
  whether the card has ray tracing.
- **CRCGI v3** (2.9.6.9 `cb4ec497`, `082f9da8`): the zip's pixel effect (`CRCGI_v3_PixelShader.fx` as `CRCGI_v3.fx`) or
  the compute build (`CRCGI_v3_Compute.addon64` in the add-on folder; `CRCGI_v3.fx`, `.hlsl`, `.compute.ini` in
  `reshade-shaders/RHI/CRCGI/Shaders`), the technique read from the effect (`CRCGI_v3@CRCGI_v3.fx`) switched on, Generic
  Depth on. Auto picks Compute for a 64-bit game whose ReShade runs on DirectX 11, 12 or Vulkan (or RHI's Vulkan-layer
  ReShade), Pixel otherwise; Compute is 64-bit only. ⚙: Build (Auto / Compute / Pixel shader), upstream's Light and
  Quality settings in the preset's `[CRCGI_v3.fx]` section (Effect resolution and Cascades as
  `PreprocessorDefinitions`), Reset to CRCGI's defaults, Open ReShade preset. An update keeps the build.
- Linux: upstream counts RHI's DXVK installs as Vulkan for Auto. Under Proton every DirectX 9–11 game runs on DXVK, but
  ReShade sits on the game's own API (a DirectX 9 game's ReShade is a DirectX 9 one), so the game's API decides.
- **Build switch**, in place as upstream's `Apply`: the newest release's other build is fetched and checked first (a
  failed download changes nothing), then the old build's files go and the new ones come in one journaled operation whose
  commit point is the record (one Update entry); an interrupted switch puts the old build back. The preset and every
  value the ⚙ wrote in it, Generic Depth and the search path stay.
- **Generic Depth** (RHI's ReShade.ini turns it off): HSF, URTI and CRCGI read depth through it. Whether RHI turned it
  on is one fact of the game, kept on each of their records (`GenericDepth.RhiTurnedOn`; `GenericDepth.UserHadItOn` when
  the player had it on; HSF's and the first build's older keys still read): an install that finds it off turns it on,
  one that finds it on takes the fact from the others; the last one out turns it off only when RHI turned it on. Every
  order of the three in and out ends where it started.
- **Removal** is planned before its first write, so Uninstall game's dry run sees every refusal: a changed add-on or
  effect, a file it hashes or snapshots that it can't read (the deletions, the preset it edits, the ReShade.ini it
  resolves to), a folder it must write in that can't take a new file, a preset or ReShade.ini link RHI may not write
  through, the game running. A preset RHI created goes only when it still holds RHI's bytes; one that stays (another
  add-on's technique, the player's edits) loses only the technique RHI switched on, and a technique the player had on
  stays on. Order: after Gyro4All, before the ReShade-family add-ons and ReShade.
- Not ported: **parallel update checks** (upstream 2.9.6.10 notes: GITC Uplift, HSF, URTI, CRCGI and FrameWarp checked
  several at a time). RHI Linux's update checks run one at a time (#324, as lane platform-rest notes).
- **Not ported: FrameWarp's install** (2.9.6 `2cba6d27`, `f507eaee`). The row stays, with why, and Install is greyed
  out. FrameWarp's add-on hands every frame to `FrameWarpPresenter.exe`, which presents through a composition swap
  chain: `renderer.cpp` (v2.4.0) calls `CreateSwapChainForComposition`, then `DCompositionCreateDevice`, and ends with
  "DirectComposition setup" when either fails (no fallback). Checked 2026-12-16: a test program calling
  `DCompositionCreateDevice` in a throwaway GE-Proton11-18 prefix gets `0x80004001` (E_NOTIMPL, Wine's
  `fixme:dcomp:DCompositionCreateDevice`); Proton Experimental 11.0-20261112's and system Wine 11.23's `dcomp.dll` are
  the same stub. The presenter's imports confirm it (`dcomp.dll!DCompositionCreateDevice`, `d3d12.dll`, `dxgi.dll`). So
  the Engine.ini cvar, the UE launch options and NVIDIA Latewarp are not ported either; a lane ports them when Wine has
  DirectComposition.
- **Not proven in a game**: no URTI or CRCGI run in a real game under Proton (this lane may not use the GPU). Checked
  instead: URTI's add-on imports only `d3d12`, `dxgi`, `dbghelp`, `user32`, `kernel32` and the VC++ runtime (no
  Windows-only API; DXR 1.1 under vkd3d-proton needs an RT card); CRCGI's compute add-on imports only `kernel32` (it
  reaches the GPU through ReShade's API).

### #368 — ZeroHook and Ultra+ Mod Manager in the top bar (2.9.6.3–2.9.6.8)

Both tested 2026-12-16 in a throwaway prefix (GE-Proton11-18's Wine, with its wine-mono) inside a nested virtual KWin on
llvmpipe, isolated HOME, no Vulkan driver; downloads checked against their publishers' hashes. Neither is ported, so
#334's top bar gets no slot for them; rhi-cli's `zerohook` and `ultraplus-manager` answer `not_available` with "not
available on Linux" and why.

- **Not ported: ZeroHook** (v1.4.1, `ZeroHook.exe` 5469184 bytes, SHA-256 `a91c5a5b…0f590` = GitHub's digest). It is a
  .NET Framework 4 launcher that hosts Windows PowerShell 5.1 and runs the embedded `ZeroHook.ps1`. Run: "ZeroHook
  failed to start: Could not load file or assembly 'System.Management.Automation, Version=3.0.0.0 …'" (Wine has no
  Windows PowerShell). What it does, read from the script, has no Linux meaning even if it started: deny read/execute
  ACLs on overlay DLLs for INTERACTIVE / Everyone, scheduled tasks run as SYSTEM (`ZeroHook_AutoBlock`), HKLM policy
  values, Windows services, Core Isolation and CFG. Linux overlays (Steam's, through `LD_PRELOAD`; Vulkan layers such as
  MangoHud) are outside the prefix.
- **Not ported: Ultra+ Mod Manager** (2.1.1.0, `UltraPlusManager-Setup-2.1.1.0.exe` 28954419 bytes, SHA-256
  `2b122b4e…e1e06e` = its `version.json`). The Inno Setup installer works (`/VERYSILENT`: "Installation process
  succeeded"). The manager, a self-contained .NET 8 WinUI 3 app, aborts at start: "unimplemented function
  ntdll.dll.NtCreateWaitCompletionPacket" from `CoreMessagingXP.dll`. No `ntdll.dll` here has that function (system Wine
  11.23, GE-Proton11-18, Proton Experimental 11.0-20261112). "Open in this game's prefix" waits until Wine has it.
- The Ultra+ mod pages (Available Mods' count, the game's Ultra+ link) are unchanged.

## Parity notes (upstream 2.9.5–2.9.6.10, lane overlay)

The RHI overlay (upstream 2.9.3 and later, as 2.9.6.10 has it: `RenoDXCommander/Overlay/*`, `MainWindow.Overlay.cs`,
`MainWindow.Overlay.Passthrough.cs`, `SettingsHandler.Overlay.cs`), parked on 2026-11-16 and ported in full now. Earlier
notes that said "not ported (no overlay here)" (lanes settings-ui, spotlight and #311's ⚙ row) are superseded below.
Each Linux fact was checked against the source of the version on the owner's machine (xdg-desktop-portal 1.22.1,
xdg-desktop-portal-kde 6.8.4, KWin 6.8.4, kglobalacceld 6.8.4, gamescope 3.17.0) and, where it can be, run in a nested
virtual KWin on llvmpipe with its own D-Bus (proof in `.scratch/w15/proof/overlay/`, never the desktop's session).

### #315 — the overlay's shell: the window over the game, the key, the controller, the game, Settings, pause, passthrough

What you get (upstream's behaviour and names):

- **Opening it.** The key chosen in Settings (default Ctrl + Alt + G, a Linux deviation below) or holding
  **View + Menu** on a controller for half a second opens RHI full screen over the game being played; the same key,
  Esc, B or Back to game closes it, and so do the
  game closing and clicking another window (then the game isn't brought back). It opens only over a game in RHI's
  library, never over RHI itself or another program. Top bar: RHI OVERLAY, the game, its store, the clock, Back to game;
  the hint line says the key (or the controller's buttons once the pad is used).
- **Settings › Overlay & Achievements › RHI overlay**, first in the section before Achievements (the placement table's
  row): RHI overlay Off / On and Controller (hold View + Menu) on the left, Hotkey (click, then press the key with Ctrl or
  Alt, or Shift with an F key; Backspace puts back the default) and Pause the game while open on the right, and upstream's
  status line. Saved as upstream's `RhiOverlayOn`, `RhiOverlayHotkey` ("vk,ctrl,shift,alt"), `RhiOverlayController`,
  `RhiOverlayPauseGame`, with upstream's defaults (off; controller on; pause off) except the key. Reset settings puts them
  back.
- **The game's ⚙ › Overlay and display › RHI overlay** On / Off, the group's first row as upstream. Off: the key and the
  chord don't open it there, and the key goes to the game (passthrough). Kept in the library file by the game's key
  (`OverlayDisabledGames`), so it follows the game when it moves, like favourite and hidden. Reset this game's settings
  turns it back on ("RHI overlay (on again)").
- **Pause the game while open** (upstream `GamePauser`): the game freezes while the overlay is open and runs again on
  every way out. Upstream's notes carry through in the tooltip (online games may lose their connection, anti-cheat may
  object, single-player games only).

Linux design (what was checked, per part):

- **The window over the game.** An Avalonia window with no decorations, keep-above (`Topmost`), full screen on the
  game's monitor (the X screen the game's window is on, from its geometry), not in the taskbar, then activated. Checked
  in KWin 6.8.4's `Window::belongsToLayer()` / `isActiveFullScreen()`: a fullscreen window sits in ActiveLayer, above
  every keep-above window (AboveLayer), only while it is the active window or the active window is on another output;
  so keep-above alone leaves the overlay under a fullscreen game, and the overlay must become active, after which the game
  drops to NormalLayer. KWin doesn't minimise it. When KWin's focus stealing prevention keeps RHI's own activation out
  (nothing was pressed in RHI), RHI asks KWin by a one-line script (org.kde.kwin.Scripting `loadScript` / `run`) to
  activate the window of RHI's process with the overlay's caption (upstream taps Alt for the same reason). Run in the
  nested KWin: the overlay opened over a fullscreen XWayland stand-in game (`_NET_WM_STATE_FULLSCREEN`, focused), became
  `_NET_ACTIVE_WINDOW`, the game stayed full screen under it, and Back to game made the game's window active again.
- **gamescope.** The window also gets `GAMESCOPE_EXTERNAL_OVERLAY` = 1 (a cardinal on its X window, as MangoApp's).
  Checked in gamescope 3.17.0's `steamcompmgr.cpp`: such windows are painted over the focused app with their own opacity
  and their app id cleared, but input focus stays on the focus window (or a `STEAM_OVERLAY` with `STEAM_INPUT_FOCUS`, which
  is Steam's own), so in gamescope the keyboard and mouse stay with the game: the controller drives the overlay there.
  gamescope has no GlobalShortcuts portal or KGlobalAccel, so the key is refused there with that reason. Not run
  (gamescope's headless backend crashes on this NVIDIA machine, and this lane may not use the GPU).
- **Other desktops.** Keep-above and full screen are asked for; EWMH lets a focused fullscreen window stay above
  keep-above ones, so whether the overlay comes over a fullscreen game is the window manager's call. Not run.
- **The key.** Through the XDG desktop portal's GlobalShortcuts first, KGlobalAccel second, else refused with a reason.
  - On this machine the portal is there at version 2 (`busctl get-property … GlobalShortcuts version` → 2).
  - xdg-desktop-portal 1.22.1 refuses a session without an app id ("An app id is required"). A host app has one from its
    systemd scope (`app-<id>-….scope` with that desktop file) or by calling `org.freedesktop.host.portal.Registry.Register`
    first on its connection ("Registered too late" otherwise) with an id that has a desktop file. RHI registers
    `rhi-linux` (packaging/rhi-linux.desktop, which install-user.sh and the packages install) on a private connection
    (Avalonia's own connection has already talked to the portal). Run: "Registered with the desktop portal as
    'rhi-linux'".
  - xdg-desktop-portal-kde 6.8.4 asks the user the first time ("RHI Linux wants to register the following shortcut:
    Open the RHI overlay — Alt+`"); later binds keep the key the desktop stored (`preferred_trigger` is only a
    suggestion), so after the first time the key is the desktop's: the status line shows the desktop's key and
    **Desktop shortcut settings…** opens it (`ConfigureShortcuts`, portal version 2). Run: OK gave "held through the
    portal (version 2): Ctrl+Alt+O"; Cancel gave "the desktop's dialog was declined" and the Settings line says so.
  - **Never another program's key.** The dialog marks a key another program holds but its OK stays enabled (checked
    through AT-SPI in the nested session; the QML binding meant to disable it doesn't take), and kglobalacceld 6.8.4's
    `setShortcutKeys` doesn't refuse a key another component holds (it only logs that it "may not be triggered"): the
    other program keeps it and RHI's would never fire. So RHI asks KGlobalAccel `isGlobalShortcutAvailable` itself, before
    offering a key to the portal and again for the key the dialog left, and before taking one through KGlobalAccel; a held
    key is refused ("Another program is using {0}. Pick a different key."). **Upstream's default Alt + ` is KWin's "Walk
    Through Windows of Current Application"** on Plasma (checked read-only on this machine: `isGlobalShortcutAvailable`
    → false, `action` → kwin), so on Plasma upstream's default would be refused.
  - **Linux deviation: the default key is Ctrl + Alt + G** ("71,1,0,1" in upstream's format; KGlobalAccel's `Ctrl+Alt+G`,
    the portal's trigger `CTRL+ALT+g`), the owner's decision on 2026-12-16. Upstream's Alt + ` is KDE's (above), and the
    backtick key moves around on non-US layouts; Ctrl + Alt + G is free in the shipped defaults of Plasma 6, GNOME
    46–48, Cinnamon, XFCE, MATE, Budgie, COSMIC, Hyprland, Sway and i3 and of Steam's, MangoHud's, ReShade's and
    vkBasalt's keys (sources: kwin's and plasma-workspace's default shortcuts, MangoHud's `src/overlay_params.cpp`,
    vkBasalt's `toggleKey`, this machine's `kglobalshortcutsrc`; `.scratch/w15/overlay-key-research.md`). Any key can be picked,
    Alt + ` too, in upstream's format. No released RHI Linux build stored the key, so nothing is migrated.
  - KGlobalAccel (Plasma 6.8 runs it inside KWin) is used when the portal can't open a session (RHI's desktop file not
    installed): `doRegister`, the availability check, `setShortcut` with SetPresent | NoAutoloading, and
    `globalShortcutPressed` on RHI's component; `setInactive` lets the key go.
  - Neither there (gamescope, GNOME before 48, X11 window managers): refused with "This desktop gives RHI no key that
    works in every program…"; the controller chord still opens the overlay.
  - **Passthrough** (upstream: RegisterHotKey takes the key from every program, so it is let go while a game with the
    overlay off is in front, and taken back otherwise): the portal session is closed or KGlobalAccel's action set
    inactive while such a game's window is in front, and the key bound again when another window comes to the front.
    The window in front is looked at every 300 ms while the overlay is on and a game has it off (upstream: a WinEvent
    hook); RHI's own windows change nothing. Council r1: it is read as the resolver reads it, the X11 window (XWayland)
    when there is one, else KWin's active window, so a native Wayland game with the overlay off passes the key too.
    KWin's answer comes from one script loaded while the passthrough runs (`KWinActiveWindowWatch`: the active window's
    pid now and at every `windowActivated`), never a script per check; unloaded when it stops or RHI closes.
- **The controller chord.** RHI's SDL reader (wave 14) opens SDL with `SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS=1`, and SDL's
  Linux joystick code reads the device itself (evdev / hidraw), not through a window, so the pad is read while the game
  has the focus. The overlay reads it on its own timer (upstream: 100 ms idle, 16 ms while open, 500 ms without a pad),
  separate from Spotlight's controller code, which keeps the pad while an RHI window is active; Spotlight's code no
  longer counts the overlay as one of RHI's windows. While it's open: D-pad / left stick move, A selects, B goes back,
  LB / RB jump between columns (screenshots in the viewer), right stick scrolls, View and Menu do nothing alone. Not
  proven with a real pad (none in the nested session; a virtual uinput pad would be seen by the user's own programs).
- **The game being played.** Upstream takes the foreground window's process and matches its exe against each game's
  folders. On Linux the window in front is EWMH's `_NET_ACTIVE_WINDOW` on the X root (Proton games are XWayland windows,
  so this sees them on Plasma's Wayland session too), and its process from `_NET_WM_PID` (Wine sets it) or, without it,
  the X server's own record (X-Resource `XResQueryClientIds`, which Xwayland has: checked with `xdpyinfo`). That process,
  or one it runs under, belongs to a game when an argument names the game's executable (its Linux path, or Wine's `Z:`
  path) or a file in the game's folder, the deepest folder winning as upstream. No X11 window active (a Wayland app in
  front): KWin is asked for its active window's process (a one-off script that calls back to RHI's own bus name; only an
  answer from KWin's bus name counts) and that is matched the same way. Where nothing says (gamescope, a compositor that
  isn't KWin) it is the game RHI launched that still runs (`LaunchedGameWatch`, newest launch first). Launched games are
  told apart by their library key (`GameKey`), so a library reload during play keeps pause on.
- **Pause.** SIGSTOP and SIGCONT instead of NtSuspendProcess / NtResumeProcess, on the game's processes only: inside the
  launch's own tree (what RHI started, and Steam's reaper for the game's AppID), those whose arguments name the game's
  executable, the deepest of them (a Proton launch nests the runtime's entry point, Proton's script and its steam.exe
  wrapper above the game) with everything under it; never RHI or what RHI runs under, `wineserver` (shared by the
  prefix), zombies, or a process outside the launch that names the same file. Only a game RHI launched and still sees
  running is paused (upstream pauses any library game in front); another game in front opens the overlay without
  pausing. Each signal goes through a pidfd (`pidfd_open`, `pidfd_send_signal`) opened first and checked against the
  process's start time (`/proc/<pid>/stat` field 22), so a number the kernel gave to another program is never
  signalled. Every way out resumes it: the key, Esc, B, Back to game, clicking away, the game closing, RHI quitting
  (`ProcessExit`, and the main window closing), an exception that ends RHI (UiExceptionGuard's one hook, now with a
  `Terminating` event), and a kill or crash RHI can't run code for: each pause writes its own record before the first
  SIGSTOP (`overlay-pauses/<pid>-<id>.txt` in RHI's state folder, mode 600: the RHI that paused by pid, start time and
  id, then each process), and a watchdog started with the pause (RHI's own binary with `--rhi-overlay-watchdog
  <record>`, waiting on a pidfd of its RHI) resumes that record's processes, if they are still the same and stopped, as
  soon as that RHI is gone. The next start of any RHI reads the records of RHIs that are gone (another running RHI's are
  its own). A process whose SIGCONT failed stays paused and in its record: every later resume (the next close, RHI's
  exit hooks, the next pause), the watchdog and the next start try it again. A process that is gone, reused or already
  running again counts as resolved, and then the next pause goes ahead; while one is really still stopped, no new pause
  replaces that record or its watchdog, and the overlay says the game isn't paused and why. A record that can't be written stops nothing. Upstream's line
  "If RHI is ended in Task Manager while the game is paused, the game stays frozen" becomes "the game runs again within a
  second (or when RHI next starts)". Run in the nested KWin: the stand-in was `T` while the overlay was open and `S`
  after Back to game; with RHI killed by SIGKILL while it was paused, the watchdog had it running again within 3 s and
  removed the record.

Not ported / not proven:

- A real Proton game on the GPU (window stacking over a Vulkan fullscreen swapchain, Steam's overlay beside it, a game
  that minimises itself on focus loss): not run, this lane may not use the GPU. The owner's test.
- gamescope and desktops other than Plasma: read from source only (above).
- Esc and B in the real app: the nested session takes no keyboard or pad input (AT-SPI clicks only). Both run the same
  GoBack → Close → Resume as Back to game, which was run. The controller chord and pad navigation likewise (no pad; a
  virtual uinput pad would reach the user's own programs).

Found in the nested KWin and handled:

- RHI's own activation was kept out by focus stealing prevention when the key opened the overlay; the KWin script
  fallback made it active ("The overlay did not get the focus: asking KWin"). Each such script has its own plugin name
  and is unloaded when it has run; while loaded it has a record file of its own (its RHI's pid and start time) in
  `$XDG_RUNTIME_DIR/rhi-linux/kwin-scripts/`, and a start unloads only the plugins whose RHI is gone.
- kglobalacceld 6.8.4's `isGlobalShortcutAvailable` counts the asking component's own actions too
  (`Component::isShortcutAvailable` checks the component's own context), so after passthrough RHI's own earlier binding
  read as taken. RHI now asks `action(key)` who holds it, and RHI's own `rhi-linux / rhi-overlay` counts as free.
- Passthrough run: the overlay switched off in the game's ⚙ → `OverlayDisabledGames` in the library file; with that game in
  front "key passed to the game" and the pressed key opened nothing; switched on → "Key back" and held again.
- A kill -9 or crash of RHI left KGlobalAccel holding the key (its component active, the key grabbed: KGlobalAccel has no
  watch on its clients). Each start of RHI now lets go of a key an earlier one left held (`setInactive` on rhi-linux /
  rhi-overlay, only when the component is still active, before the first bind); a bind that fails halfway lets go of it
  again. The action is the desktop session's, not one install's (a portable copy has its own data folder, a copy started
  without XDG_RUNTIME_DIR is still on the same bus), so the session bus decides: the RHI holding the key, through either
  backend, owns the well-known name `io.github.nonspacial.RhiLinux.OverlayKey` (asked for with DO_NOT_QUEUE; the bus frees
  it when that RHI dies). Another RHI neither binds the key nor runs the clean-up while the name is owned ("Another RHI in
  this desktop session holds the overlay key"), and the clean-up runs only while owning it, checked with the bus right
  before it acts. A dropped connection or NameLost ends the ownership at once: that RHI lets go of the key and connects
  again on its next try. Run: after kill -9 the key stayed grabbed until RHI started again, then the
  component was inactive. Between the crash and that start the key stays with the dead RHI. Through the portal the key
  goes with the session, which closes when RHI's bus connection does. Cancelling a bind (the overlay turned off while
  the portal's dialog is open) closes the portal's request and the session it asked for, and KGlobalAccel isn't tried.
- Opening the overlay closes the main window's open flyouts, menus and drop-downs (upstream's are light-dismiss and
  close when the main window loses the focus); on X11 they are windows of their own and stayed above the overlay.
- Pause, every way out run: Back to game, clicking away, the game closing, RHI ended by SIGTERM, RHI killed (the watchdog),
  RHI and the watchdog both killed (the next start: "Resumed 1 game process(es) RHI left paused when it closed
  unexpectedly").

### #403 — the overlay's panels: session, playtime, HDR, battery, achievements, screenshots, This game, notes, links, backdrop

What you get (upstream's dashboard: columns that adapt to the width — three from 1350 layout units, two from 860 — each
scrolling on its own, rebuilt each time the overlay opens):

- **Home**: Session (time played and since when), Total playtime, HDR, Battery, as tiles.
- **Achievements**: progress, Search achievements, Show hidden (Spotlight's setting), then Locked (most earned first when
  rarity is known) and Unlocked rows with icons, descriptions, rarity and unlock dates, added in chunks.
- **Screenshots**: the count, the folder, Open folder, thumbnails in the monitor's shape, Show more; the large view with
  Back to screenshots, Previous, Next, Copy, Delete (click again), Open and Show in folder; new screenshots appear while it
  is open.
- **This game**: what RHI installed, then DLSS and Streamline with versions, presets and render scale, values wrapping as
  whole parts so no line starts with "·" (upstream #195).
- **Info and links**: Your notes (saved as you type and when the overlay closes), Mod notes, and the Links card (upstream
  20a4fee3). A link closes the overlay and opens the browser.

Each panel reuses what RHI Linux already has, never a second copy:

- Total playtime: Steam's own total as Spotlight's Play activity last read it from Steam's `localconfig.vdf` ("On Steam,
  not counting this session"), else what RHI itself counted while the game ran ("Counted by RHI while the game runs,
  since …"; upstream counts while the game is in front).
- Achievements: Spotlight's `SteamAchievementService` and Settings › Overlay & Achievements › Achievements (Steam, Show
  hidden). Steam games only: Xbox achievements don't apply on Linux (#313), so the messages name Steam only.
- Screenshots: Spotlight's Screenshots panel's listing (`FindScreenshots`: the per-game ReShade folder, Steam's, or the
  folder chosen with Choose folder), decoded at the thumbnail's width (`Bitmap.DecodeToWidth`, upstream 6ba5d913's fix:
  never every full screenshot in memory); Delete goes to the Trash and Copy puts the picture and the file on the
  clipboard, as Spotlight's.
- This game: the install records (`LinuxDeploymentRecordStore`, upstream's Installed / Update rows; the Update available
  pill is left out: RHI Linux checks updates on the game page, not per record), the DLSS / Streamline section's file
  search (`DetectTargets`, with the game page's file index when there is one) and the files' PE versions
  (`PeVersionReader`), and the game's own NVIDIA settings (#211) for presets and render scale. Upstream reads the
  presets from the game's NVIDIA driver profile; there is none under Wine/Proton, and RHI's own settings are what the game
  gets at launch through Proton's NVAPI, so the note says so.
- Notes: Spotlight's notes (`GameNotesStore`, the same key), so the overlay and Spotlight's Notes card show the same text;
  what waits in Spotlight's box is saved first. The overlay's box saves only text typed into it (`OverlayNotesEditor`), so
  a box left as it was never puts an older text back over a newer Spotlight edit, and each box shows the other's saves
  while nothing is typed in it (`NotesChanged`). Closed, the box is let go and never saves again.
- Mod notes: RenoDX's notes and, in Luma mode, Luma's, as their ⓘ dialogs find them (`ComponentInfoCatalogue`: the
  manifest's note, else the wiki's; only the shared lists, no per-game request while the game runs), each under its own
  heading when both are there, as upstream.
- Links, in upstream's order and with its labels: PCGamingWiki, Nexus Mods, Steam Community, Ultrawide fix, Ultra+, Mod
  notes (RenoDX notes in Luma mode), Luma notes, Discord; each only where the game has it, https only. The pages come
  from `GameLinksPresenter`, the note pages and Discord from the Mod notes' ⓘ data.

Linux deviations:

- **HDR**: upstream asks Windows for the window's advanced-colour info. On Linux it is KDE Plasma's output under the
  overlay, read as Settings › Displays › Monitors reads it (kscreen-doctor through `MonitorService`): On / Off and
  "HDR is on on DP-1", "HDR is off on …" or "… can't show HDR". No peak brightness (kscreen-doctor's output has none to
  read). No tile where the outputs can't be read (other desktops; it also crashed with exit code 134 in the nested
  llvmpipe KWin, so the tile is proven by tests only).
- **Battery**: UPower's display device on the system bus (`IsPresent`, `Type` battery, `Percentage`, `State` charging)
  instead of GetSystemPowerStatus; no tile without one.
- **Backdrop** (upstream `OverlayBackdrop`: Windows' thin acrylic with a faint tint under a page dimmed at 0x40): two
  layers as upstream. The page keeps its 0x40 dim; under it the backdrop is about 0x52 while the game is blurred
  (standing in for acrylic's tint and luminosity), else opaque. Linux deviation: upstream's 0xB0 fallback (about 0xC4
  with the page) left the game's own header text readable through RHI's in the nested KWin, so without a blur the page
  is opaque. Avalonia asks for the compositor's blur behind the window (on KWin X11,
  `_KDE_NET_WM_BLUR_BEHIND_REGION`) and reports Blur whenever KWin offers it, even with its blur effect off, so blurred
  means both: Avalonia's level is Blur and KWin says the effect is loaded (`org.kde.kwin.Effects
  isEffectLoaded("blur")`); the colours are worked out again when the level changes. Checked: loaded on the owner's
  Plasma 6.8.4; supported but not loaded in the nested KWin on llvmpipe.

Proven in the nested KWin (`.scratch/w15/proof/overlay/p1/`): over a fullscreen stand-in for a Steam game (app 331670
with RHI's achievement test fixtures, three Steam screenshots), the overlay showed Session, This game, Your notes, Links
(PCGamingWiki page, Steam Community), 3 screenshots and Achievements (3 of 20, 15%, locked sorted by rarity, icons);
a note typed through AT-SPI was in `game_notes.json` a moment later; a thumbnail opened the large view.

### #404 — Ultra+ settings in the overlay (2.9.4 and later, developer-only)

What you get (upstream's, behind upstream's `unlock_extra.txt`): **Ultra+ settings** in This game for a game with Ultra+
(UE4SS's UltraPlusExtensions) turns the overlay into a panel on the right of the game's monitor, the game running (and
resumed if paused) beside it so changes show live: search, the category list (All settings, Changed from default,
Ultra+ Manager's groups with counts), Descriptions and Numbers (Slider / List) switches, Apply a preset (Ultra+'s presets,
then yours), Save as preset, Restore defaults with Undo, and per setting a slider or list, Game default, Reset, the
performance cost and the in-game key. Full overlay / Esc / B go back to the dashboard. AutoApplyConfig is turned on when
it is off (Ultra+ only reloads live with it). Changes made to the file outside RHI show while the panel is open.
Upstream fc2b2a07 carries through: closing the overlay from the panel leaves its content in place, the next open puts the
dashboard back (or comes back to the panel for the same game), and RHI stays running.

RHI Linux had no Ultra+ settings code (only the Ultra+ pages: card menu, Available mods), so upstream's
`Services/UltraPlus` is ported into `RHI.Platform.Linux/UltraPlus/`, with upstream's (Ultra+ Manager's) file rules:

- `UltraPlusConfig`: as upstream (schema, values, presets, numbers, the text edit that changes only the matching
  Key=value lines and keeps inline comments). Preset names keep Windows' file name rules (the game reads the folder
  through Wine; .NET's Linux rules forbid only `/` and NUL).
- `UltraPlusFiles`: UltraPlusConfig.ini is replaced through `AtomicFile.ReplaceUserFile` (a whole new file renamed over
  the old one, never a half-written settings file): a file the user made read-only is refused, and a symlink is followed
  only to a file of the same name inside the game's folder; that refusal is checked before the first backup is made. The
  backup once with `WriteNew`; Latin-1 so every byte RHI doesn't change stays. Writes to one file run one at a time in the
  order they were made (one queue per file, whatever the path's spelling), each reading, merging, backing up and
  replacing inside it. A write that fails is tried five times 200 ms apart (a refusal isn't), then nothing changed and the
  row says Not applied. The panel keeps what the file holds apart from the changes still waiting in the queue
  (`UltraPlusEdits`): a write that fails drops only its own change, so the rows never show a value that was not saved.
  The writes' results are applied in the order the writes were made, whatever order they reach the panel in. The `config_modified` flag is tried on its own after the file is replaced; without it the panel
  says the change is saved but Ultra+ wasn't told to reload it. Every read or write that finishes after the panel was
  left, or for another open or config file, is dropped. The only files RHI writes there are UltraPlusConfig.ini (the values the user changes), its
  `.rhi-backup`, Ultra+'s `config_modified` flag and the user's own presets (`;custom_preset`, UPM's format); a preset
  Ultra+ shipped is never overwritten or deleted. Folder names are matched without regard to case (Windows installs spell
  `ue4ss` / `UE4SS`, `scripts` / `Scripts` both ways).
- `UltraPlusData`: Ultra+ Manager's names, descriptions, categories and costs from its GitLab repository, fetched at start
  only with unlock_extra.txt, through a new download policy (`UltraPlusManagerData`: gitlab.com, only the four files'
  exact paths, 2 MiB, JSON checked
  before it replaces the cached copy in `~/.cache/rhi-linux/ultraplus/`; docs/download-trust.md).
- `DevUnlock.IsExtraUnlocked`: `unlock_extra.txt` in RHI's config folder (`~/.config/rhi-linux/`; upstream:
  %LocalAppData%\RHI). The panel's own view choices (`ui.json`) are in that cache folder.

Linux deviation: the panel is placed after the window has left full screen (KWin puts back the size and place it had
before full screen once the state changes; placing it in the same step left it on the left in the nested KWin).

Proven in the nested KWin (f3, f4): the panel on the right with the game running beside it, AutoApplyConfig turned on,
Restore defaults (only the two changed lines rewritten, backup and flag made) and Undo, closing from the panel with RHI
running, reopening into it. Not proven: a real Ultra+ install in a real game (the files were made for the test).

Proof write-up for the whole lane: `.scratch/w15/proof/overlay/proof.md`.

## Parity notes (upstream 2.9.5–2.9.6.10, lane council-r1)

Wave 15's council, round 1 (Opus 8.0, Astra 7.8), and two findings from the owner's real-game test.

### #321 — data location

- Switch without copying clears and greys out Delete the old folder, as upstream (`SettingsHandler.DataLocation.cs`:
  `deleteOld = shouldCopy && …`). The move record never keeps DeleteOld then, and the clean-up after the next start
  deletes an old folder only when the record says it was copied, so a record an older build wrote keeps it.
- A folder holding only coordination files (the first-run lock, the overlay's records, instance files) has no data.
- Tune's pre-Tune copies are named relative to `tune-backups`, so they follow a move; an older absolute entry is moved
  over at the start, under the ledger's hold, only once its copy here has the hash it was taken with. One that can't be
  verified deletes nothing, and the move keeps its old folders (Linux addition: upstream's Tune keeps no copies there).

### #341 — Uninstall game and Block Steam updates

- As upstream's `finally`: Block Steam updates is turned off only after the removal blockers and the folder check, and
  on again whenever the game is still installed afterwards (a refusal, a cancel in Steam's window, the wait giving up).

### #365 — Gyro4All

- The first install from the ⚙ and from `rhi-cli gyro4all install` asks the shared install notice (Valve Anti-Cheat),
  after Gyro4All's own refusals; rhi-cli replies needs_confirmation without --force. Gyro4All's update refuses a native
  Linux game (its removal doesn't).

### #315 — the overlay

- Pause: SIGCONT goes to every recorded process still the same one, whatever state it shows (a stop still pending is
  discarded); processes stopped before the pause are in neither pass.
- The watchdog after SIGKILL on the AppImage: proven in the nested KWin, RHI killed alone and RHI with the AppImage's
  runtime (its FUSE mount gone): the game ran again within a second both times. The watchdog runs from inside the mount;
  it is left there.
- With a native Wayland window active, KWin points XWayland's `_NET_ACTIVE_WINDOW` at a window of its own (no
  `_NET_WM_PID`, no `WM_CLASS`); RHI reads that as no X11 window in front and asks KWin (seen in the nested KWin).
- Wine's NT object path (`\??\Z:\…`, and `\\?\Z:\…`) is the game's path, and an argument equal to a game's folder is in
  it (the Xbox app's launcher, from the owner's test).

### Native Linux games, rhi-cli, the runtime folder

- No Windows DLL reaches a native Linux game from the background passes either: the custom DLL update, Update All and
  its check skip one, and rhi-cli refuses every install target for one. An unknown bitness takes no custom DLL.
- rhi-cli's replies and output carry fixed sentences only; exceptions go to RHI's log.
- Every folder RHI makes in `$XDG_RUNTIME_DIR` is 0700, the session folder above KWin's records too; one already there is
  never changed (the hand-off and the control socket refuse it, and the log says to remove it).

## Parity notes (upstream 2.9.5–2.9.6.10, lane gh-prs)

Fixes and additions from pedroribeiro1718's GitHub pull requests on nonspacial/RHI-Linux-Nonspaced (#1, #3–#10). They
are RHI Linux's own; upstream has no matching change unless a note says so.

### GitHub #10 — Empire Engine isn't RE Engine

- RE Framework (and ReShade's dependency on it) needs the engine named exactly `RE Engine`, case and surrounding spaces
  aside: the `re_chunk_000.pak` signature and PCGamingWiki's `Engine:RE_Engine` both give that. A substring search took
  Anno 117's `Empire Engine` for it and held its ReShade behind RE Framework. Upstream keeps the engine as an enum
  (`EngineType.REEngine`, from the same signature file), so it never had the substring match.

### GitHub #4 — Proton-CachyOS version markers

- ReShade's Vulkan layer (#92) reads the Proton version from Proton-CachyOS's prefix marker (`config_info` line 1,
  `CachyOS-11.0-100`) and from its runner name (`proton-cachyos-10.0-…`). Before, the row said RHI could not tell the
  version. The minimum stays Proton or Wine 8. Upstream installs one Vulkan layer for the PC and has no runner rule.

### GitHub #9 — no false external ReShade for versioned proxies

- A DLL that mentions ReShade is ReShade unless its version resource says it is something else: a `CompanyName` or
  `ProductName` that is neither `crosire` nor `ReShade`. ReShade 6.8.0 writes `CompanyName = crosire` and
  `ProductName = ReShade` (`res/version.rc2`); its `FileDescription` is "crosire's ReShade post-processing injector for
  64-bit", so the PR's `FileDescription == "ReShade"` would never have matched a real build and the product name is used
  instead. A file without a version resource, or without either name, still goes by its strings.
- Upstream (`AuxInstallService.IsReShadeFileStrict`, 2.9.6.10) goes by a size match with its staged ReShade, then by
  the strings `ReShade` with `reshade.me` or `crosire`, and refuses files over 15 MB (OptiScaler); it reads no version
  resource, so SCSKiller's proxy would read as ReShade there too.

### GitHub #6 — ReShade add-ons beside the Vulkan layer

- Every GitHub ReShade add-on service (ReLimiter, Display Commander, BFI Presenter, Neural Sliders, and upstream's RHI
  add-ons such as MFG Unlock) asks one predicate, `GitHubReShadeAddonDeploymentService.ReShadeAddonHostFound`: a
  ReShade DLL under one of its names, a ReShade `.asi`, or RHI's Vulkan-layer record (its ReShade.ini, and so its add-on
  folder, is beside the game). It is the service's own check, so no service RHI builds can miss it; council r1's Neural
  Sliders hook is now this predicate. The service also refuses RHI's No Addons ReShade itself, before any download.
- The same predicate (`ReShadeDeploymentService.ReShadeAddonHostFound`) decides everywhere else an add-on goes: the
  Shaders/Add-ons manager's Apply, a dropped add-on (the drop dialog lists the game), RenoDX (its catalog and local
  add-ons) and RenoDX Upgrade, GITC Uplift, DLSS5 Tool and the experimental add-ons (fix round 1 C5; their own
  Vulkan-only checks are gone, and ReShade loaded as an .asi now counts there too). RenoDX was checked first: upstream
  2.9.6.10 counts a Vulkan card's ReShade as installed once its layer and reshade.ini are there and installs RenoDX into
  the game folder beside it, so a RenoDX add-on needs no ReShade DLL.
- Upstream installs one Vulkan layer for the PC and puts add-ons beside the game; it has no per-game layer record.

### GitHub #3 — Settings stall after automatic saves

- Settings save on every change, and each save rebuilt the selected game's component rows and raised its whole pane.
  The rows are drawn from the language and Settings' ReShade channel (a game's other channel shows in brackets after
  ReShade's version, #331), so only a change to one of those rebuilds them. The rest of a save's work is unchanged.
- Owner decision, unlike the PR: no list of setting names to keep in step; the PR's other gates (theme, layout, DLSS
  defaults, launch buttons) are not taken. Upstream saves settings the same way and has no such rebuild.

### GitHub #5 — the game's own Vulkan loader

- Owner's decision (2026-12-16): a game that ships a `vulkan-1.dll` beside its executable that is a LunarG Vulkan
  loader of the game's bitness (its version resource says "Vulkan Loader"; The Surge 2's x64 `bin/vulkan-1.dll` is
  1.1.70.0) keeps it, and ReShade's layer loads through it. RHI does not fetch, replace, record or remove that file; the
  install line says the game's own loader is used. Any other `vulkan-1.dll` is still refused with the reason.
- ReShade ⚙ › Setup › **Vulkan loader** (shown only for RHI's Vulkan layer on such a game): "The game's own" or
  "RHI's (LunarG's newest)". Switching to RHI's fetches the loader first, then keeps the game's as `vulkan-1.dll.original`
  and records RHI's loader as a file that existed before the install; switching back puts the original back and RHI's
  loader goes. Refused before the first write: a `vulkan-1.dll.original` RHI did not make, a game loader that is gone or
  not a loader, RHI's loader changed outside RHI, a missing original, the game's Wine running. Journaled; a failure
  rolls back both files and the record.
- Removing ReShade always puts the game's loader back: kept, it is left as it is; switched, it returns from
  `vulkan-1.dll.original` (the removal refuses before any write when that file is missing). Uninstall game reaches it
  through ReShade's own remover, in the same place in the removal order. An update keeps the choice (RHI's loader still
  follows LunarG's newest; the game's is never touched); a game loader that disappeared is replaced by RHI's.
- Fix rounds 1 and 2 (S2/C2, S4, S5): removal, switch-back and Update first read what is in `vulkan-1.dll` while RHI's
  loader is recorded.
  - **RHI's loader:** the game's own returns from `vulkan-1.dll.original`.
  - **The game's own again** (Steam's Verify): RHI's copy, `.original`, is deleted.
  - **A Vulkan loader of the game's bitness with a strictly newer file version than `.original`'s** (a game update): the
    file is left as it is. Switch-back and Update move the earlier loader out of `.original`, journaled, to
    `vulkan-1.dll.rhi-earlier`. That is a file of RHI's in the record, carried across updates, so a later switch to RHI's
    loader finds `.original` free. The line names the new place.
  - **Anything else** (an older loader, the same version with other bytes, a version that can't be read, or no loader at
    all): changed outside RHI. Every change is refused before the first write, the message says to put back RHI's
    loader or the game's own, and the ⚙ row reads "Changed outside RHI".
- Removal and the game's earlier loader (S4, decided): it is deleted, as RHI's own copy, both as `.rhi-earlier` and as
  `.original` when removal is the first to see the game's newer loader. The game no longer uses it, and Steam's Verify
  restores whatever the game ships. The removal line names each file deleted.
- Upstream has no per-game loader: its one global layer uses whatever loader the game loads.

### GitHub #7 — OptiScaler on Vulkan

- Done upstream's way, not the PR's (owner's decision): upstream 2.9.6.10 installs OptiScaler on Vulkan games and picks
  `winmm.dll` when the game has no DLL name set (`OptiScalerService.Install.cs`, `GetDefaultDllName`). RHI Linux now
  does the same: the OptiScaler row is installable on a Vulkan game, Automatic in its ⚙ stands for `winmm.dll` (the
  first free name when another RHI component holds it), and a chosen name still wins. The PR instead kept Vulkan
  refused until a name was chosen.
- RHI's Vulkan-layer ReShade is no reason to refuse it, and OptiScaler never chains to it: the layer's record lists a
  `ReShade64.dll` too, but in the prefix's `ProgramData\RHI-Linux\ReShadeVulkan` folder, so every chained-ReShade rule
  (moving ReShade64.dll back on removal, LoadReshade in a fresh OptiScaler.ini, the DLL-name rename) skips a layer record
  (fix round 1 C1). The layer's DLL, its manifest, ReShade's record and its `vulkan-1` override stay as they are, whichever
  is installed or removed first. ShortFuse is still refused beside the layer.
- Other APIs (DirectX 9/10, OpenGL) are refused with "OptiScaler is installed only on DirectX 11, DirectX 12 and Vulkan
  games." (the old Portuguese-only line is gone).

### GitHub #8 — Faugus Launcher

- New library source, Linux only (upstream has no Linux launchers). Checked against Faugus' own source
  (`faugus/path_manager.py`, `faugus/runner.py`): the list is `$XDG_DATA_HOME/faugus-launcher/games.json` (an older
  Faugus kept it in `$XDG_CONFIG_HOME/faugus-launcher/`), the Flatpak's under `~/.var/app/io.github.Faugus.faugus-launcher`;
  each entry has `title`, `gameid`, `path` (the executable), `prefix` and `runner`. Paths expand `~`, `$HOME` and
  `${HOME}` as Faugus does.
- A prefix Faugus has not made yet reads "Windows/Proton (prefix not created)"; once the game ran, its Proton, Wine and
  wineserver come from the prefix's `config_info`. A `Linux-Native` entry is a native Linux game (no prefix, no Windows
  DLLs); a `Steam` entry (a Steam app id) is left to Steam's detector.
- Faugus starts the game: `faugus-launcher --game <id>`, or for the Flatpak's list `flatpak run
  --command=/app/bin/faugus-launcher io.github.Faugus.faugus-launcher --game <id>` (what Faugus writes into its own
  shortcuts). That is a hand-off to another launcher, so the HDR, launch-argument and display rows say to set them in
  that launcher. Winetricks for D3DCompiler 47 uses Faugus' Proton Wine, never the system's. Uninstall game opens Faugus (it
  has no uninstall command) and waits until its list no longer has the game. The Wine scan leaves every prefix Faugus'
  list names, and anything under `~/Faugus` (its default), to Faugus.
- Not taken from the PR: listing a `Linux-Native` entry as a Windows game.

### GitHub #1 — Nexus Launcher, and two general fixes

- **PumboAutoHDR (general).** Its GitHub releases publish no asset (v4.2: none), so RHI Linux's resolver refused the pack
  and the all-or-nothing shader batch failed with it. Upstream 2.9.6.10 (`ShaderPackService.Download.cs`,
  `ResolveGhRelease`) falls back to the release's `zipball_url`; RHI Linux now does the same for any GitHub-release pack
  with no matching `.zip`, through the tag's archive on github.com (the shader-pack host policy has no api.github.com;
  the archive redirects to codeload.github.com). The version stays the tag. The PR's branch archive is not taken: it
  would follow master instead of the release.
- **The all-games Shaders/Add-ons batch (general, reproduced first).** A library card of a game not opened in RHI this
  run can have no binary folder yet, and the batch failed it with "Game binary directory is not known yet". The shader
  and add-on set steps take the folder from RHI's ReShade record when it still exists inside the game's folder.
- **AppImage variables (general).** RHI's AppRun exports nothing, but the AppImage runtime gives RHI `APPIMAGE`,
  `APPDIR`, `ARGV0` and `OWD`, and every game, launcher and store client RHI started inherited them; an AppImage-aware
  launcher reads them as its own (Nexus rewrote its game shortcut at RHI's AppImage). They are removed from every game
  launch and every launcher an uninstall opens. RHI's own helpers (rhi-cli, the overlay watchdog) keep them.
- **Nexus Launcher.** `~/.config/xodus-nexus/launcher-state.json` maps each title's payload folder to its 16-hex id and
  runtime family; the prefix is `compatdata/<id>/pfx` beside `settings.runtimeRoot`, attached only once it exists, and
  the Wine is the release `variants/<family>/current.json` names (never another release or the system's). Nexus starts
  the title (`--nexus-profile <state folder> --launch-game <id>`), found by its desktop entry (`org.xodusgaming.nexus`,
  `nexus-launcher`) or `xodus-nexus` / `nexus-launcher` on PATH; it also opens a plain Xodus install when the Xodus GUI
  is not there. The `.xodus-chain-*` copy Nexus makes while it streams a title is skipped. Winetricks for D3DCompiler 47
  uses that runtime's Wine and refuses without it. ReShade's search paths on a Nexus title are the payload's own `Z:\`
  paths, and `[ADDON] AddonPath` is set to the payload folder when the user set none.
- Not ported: a Nexus prefix in the Wine scan's own folders is not marked as Nexus' (its compatdata is outside them).

### Lutris' linux runner (owner rule, found while porting GitHub #8)

- The Lutris detector listed a game on Lutris' `linux` runner with the runner name `linux`, which is not
  `GameRunners.NativeLinux`, so the deploy paths' native-Linux refusal never saw it. It is now Native Linux, and every
  Windows component refuses it. A `linux`-runner config that names a Wine prefix (`game: prefix:`) or a Wine version
  (`wine: version:`) runs a Windows program through a script (a wrapper such as Rekordbox's) and keeps its Wine runner.

## Parity notes (upstream 2.9.5–2.9.6.10, lane council-r2)

Fixes for the wave 15 council's restarted round 1. None changes what upstream's interface shows; each is Linux RHI's own
safety rule, or a Linux equivalent of upstream's behaviour.

### #322 — Backup and restore

- **Programs a restore writes wait for the review** (blocker 1). Every `.dll`, `.asi`, `.addon32` and `.addon64` under
  `data/Custom` is held (`RestoredCustomDlls`, keyed by its path there and its SHA-256): the custom DLL updater and the
  Addon Manager (its update check says held, its update and every apply refuse before the first write) never put held
  bytes into a game. The review lists them per game, unticked; its approvals now come before its installs, so its own
  Addon Manager install takes what was approved. Upstream restores Custom Addons and uses them; Linux deviation: they wait.
- **addon-manager.json is not in backups** (blocker 1): it is the Addon Manager's copy of its install records, and a fresh
  PC imported it as ledger records. `BackupStores.Excluded`, "install records".
- **Holds by file and digest** (blocker 3): a second restore adds its holds beside the earlier ones and drops those only
  after a verified commit, so one that fails or is cut short leaves the declined bytes held; a hold list that can't be read
  refuses the restore and is never written over; an approval stands for the exact digest the review showed.
- **Launch commands** (blocker 2). A launch command runs through the login shell at Play, so `game-library.json` keeps this
  PC's (Edit game's, and a hand-added game's) and the backup's other ones go into the review plan: one row per game with the
  exact command, unticked; only a ticked one goes into the library. Don't restore drops them; Later and a restart ask again.
  Checked for other restored settings that name a program: launch arguments (the library's and display modes') are split
  into arguments and quoted (`LaunchArguments.CommandWith`), HDR and NVIDIA values are parsed or fixed, and no restored
  store names a tool path. Linux deviation: upstream restores the commands as they were.
- **A backup a restore can't take is never saved** (blocker 5). One size policy (`BackupSizePolicy`: 256 MiB a file, 4 GiB in
  all) for the writer and the restore; a store of RHI's that can't be read (at once or partway) or is over the policy
  refuses the backup; the temporary archive is read back (each entry's length and SHA-256) before it is published; the
  manifest goes last and lists only the settings files that went in. The card says which file; an automatic backup that
  fails says so in the window, keeps the fingerprint and prunes nothing.

### #321 — The user installer and self-contained data

- `install-user.sh` (and `install-user.fish`, which runs it) carries `Data` and `portable.mode` from the old install to the
  new one, the marker last, as `AppSelfUpdate.Carry` does. A carry that fails puts the old install back with its data; a
  build's own `Data` is set aside (`Data.from-build-<time>`), never the user's; an `rhi-linux.prev` that still holds data is
  kept aside (`rhi-linux.prev.kept-<time>`), never deleted (blocker 4).

### #410, #345, #348, #341, #339, #329 — the rest

- **The Vulkan layer after a store uninstall** (should 6): with the game's folder gone, a switched-in RHI loader with no
  backup has nothing to put back; Remove takes the prefix side and the record. While the folder is there it still refuses.
- **The custom DLL updater can't tell** (should 7): a game in safe mode (its gate, or a `.safemode` file after a restart), a
  game whose folder moved, a recorded folder that isn't there or can't be read, or a missing executable keep the record and
  the Wine override whole.
- **Shift + Refresh** (should 8, upstream's `InstallRecordCheck`): a record also stays while a replaced file still holds
  RHI's bytes, a `.original` is there, a Wine override still holds RHI's value (any recorded one when the prefix isn't
  known), or the Vulkan layer's registry values are recorded.
- **Faugus' uninstall** (should 9, GitHub #8 port): the plan names Faugus' list and the game's ID; the uninstall is done only
  when that list, read whole, lacks the entry. A list that is missing, unreadable or malformed can't tell.
- **A refresh during an uninstall** (should 10, upstream's `CleanUpUninstalledGameAsync`): the tidy-up looks the game up by
  its key; the folder goes to the Trash only while it is still the plan's.
- **Spotlight covers** (should 11): decoded only in or within half a view of the shelf's view, in the strip and the side
  lists' grid (which lays out every tile), released further out; at most three decode at once. Upstream's side list is a
  virtualising grid; Avalonia's `ShelfGroupPanel` lays out every tile, so the covers follow the view instead.
- **rhi-cli's DLSS batch** (should 12): planned from one look at `/proc` on the thread pool; each game is looked at again,
  off the UI thread, right before RHI writes to it.

## Parity notes (upstream 2.9.5–2.9.6.10, lane council-r3)

Fixes for the wave 15 council's round 2. None changes what upstream's interface shows; each is Linux RHI's own safety
rule, or a Linux equivalent of upstream's behaviour.

### #322 — Backup and restore

- **Custom OptiScaler builds** (Opus 3, Astra 3). Every file a restore writes under `optiscaler-custom/<slug>/build/` (the
  companion programs too) joins the same digest hold as `data/Custom` (`RestoredCustomDlls.OptiScalerSource`). The shared
  package provider (`OptiScalerPackageProvider`) gives such a build only to a game that approved those exact files
  (`GetForGameAsync` with the game's record key); a caller that names no game never gets it. The restore review's
  OptiScaler row shows the build the row's own resolution picks ("OptiScaler: Custom: <name>, from the backup"),
  unticked; a tick approves it for that game before the install. Linux deviation: upstream restores and uses the builds.
- **A restored add-on after Don't restore** (Opus F1). The user's own pick in a game's add-on list (the ⚙ dialog's
  Apply, never the global set) approves a held Custom Addon for that game once they confirm a dialog that names the file
  and says it came from a backup; with no window to ask in (rhi-cli) nothing is approved. Update All, the background
  pass and the global sets stay held. Settings › Tools & Maintenance › Backup and restore lists what still waits (custom
  DLLs, Custom Addons, a custom OptiScaler build, per game), each with its own Approve; the refusal says how to approve.
- **The review off the UI thread** (Opus F2, Astra 9). The library is copied on the UI thread; the plan, the folders, the
  records and the hashes of held files are read in `Task.Run`, in one pass over the hold list (`RestoredCustomDlls.Pass`:
  the list read once, each file hashed once, no game looked at when nothing is held).
- **A BOM** (Astra 1). The stores skip a UTF-8 BOM, so a restore reads the stores that name folders or launch commands
  the same way (the backup's and this PC's); one it can't check (not a JSON object, or a field given twice, which the
  store's reader takes as the last one) is refused: this PC's file stays and the review lists it.
- **Names that differ only in case** (Astra 2). A hold is written down and cleared by its exact path, so `DLLs/A.dll`
  and `DLLs/a.dll` (two files on Linux) keep their own holds; a check matches either spelling, which only holds more.
- **The whole manifest** (Astra 10). A game that is null, or one without its key, name, store, components, settings
  files or folder, or a component without its id, is a damaged backup ("isn't an RHI backup") in Settings' restore and
  the welcome's preview, instead of a review that throws at every start.
- **Source's -insecure** (Astra 5). RenoDX's Source setup checks for -insecure the way the launcher splits the arguments
  (`LaunchArguments.Split`, the Windows command-line rules), so one inside a quoted argument isn't taken for it, and
  taking it out keeps the user's other arguments exactly as typed (`LaunchArguments.Tokens`). A restore never takes this
  PC's -insecure away from a game (it only ever keeps VAC off): the backup's arguments for that game get it added.

### #321 — The user installer

- A move back that fails after a failed carry is a recovery failure: the data stays where it is, the staging folder is
  never cleaned up while it holds data, the installer names the folder the data is in, and it reports the old install
  as put back only once every carried item is checked to be back (Opus 4, Astra 7).

### #340, #341 — Spotlight and Uninstall game

- **Spotlight's cover pass** (Opus 6, Astra 11) runs when the shelf scrolls or its viewport or extent changes, its size or
  items change, a tile arrives or the covers change size; no longer on every layout pass. The view is found once a pass.
- **Uninstall game** (Opus 5) asks whether the game runs (a walk of `/proc`) off the UI thread, before and after its
  dialog and for rhi-cli's `game uninstall`.

## Parity notes (upstream 2.9.5–2.9.6.10, lane council-r4)

Fixes for the wave 15 council's round 3, the items the severity judge confirmed. None changes what upstream's interface
shows; each is Linux RHI's own safety rule, or upstream's behaviour where RHI Linux had drifted.

### #322 — Backup and restore

- **Custom DLLs from a backup** (A4). Every custom DLL install refuses a restore's bytes the game hasn't approved, before
  its first write (`CustomDllDeploymentService.InstallAsync`, checked again on the copy that goes in): a first tick, a new
  name and rhi-cli alike, not only the update pass. The Custom DLLs picker's Apply asks first, before anything changes
  (a new name's removal too): a dialog that names the file and says it came from a backup ("Use a custom DLL from a
  backup?"). Yes approves those exact bytes for that game; No, or an approval that couldn't be saved, leaves the game as
  it was. rhi-cli's `custom-dll install` refuses (`refused`, before a new name's removal) and never approves, as for
  add-ons. Linux deviation: upstream has no restore hold.

### #311 — Display modes

- **Source's -insecure** (A2). A mode's launch arguments, switching in and Off, never take away the -insecure RenoDX's
  Source setup put in (the same rule as a restore's): a game whose arguments have it keeps it added to the mode's. VAC
  stays off while the add-on loads. One game and Switch all games alike.
- **Switch all games** (A7) asks which games run once for the whole list (`RunningOf`, one walk of `/proc`), off the UI
  thread, instead of once per game on it.

### #329 — rhi-cli

- `status` answers `safeMode` from the safe mode launch in progress and `settings` answers `selfContainedData` from where
  this RHI keeps its data (A6); both were always false. `getBetaUpdates` stays null (RHI Linux has no beta setting).
- `display-mode set` for every game says running games were skipped (A8), as the window and upstream's log do; nothing
  switches them when they close.
