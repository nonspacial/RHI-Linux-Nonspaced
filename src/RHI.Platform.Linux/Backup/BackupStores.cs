using RHI.Platform.Linux.Paths;

namespace RHI.Platform.Linux.Backup;

/// <summary>The RHI folder a store lives in (<see cref="LinuxPaths.RhiConfig"/>, <see cref="LinuxPaths.RhiData"/>, <see cref="LinuxPaths.RhiState"/>).</summary>
public enum BackupRoot { Config, Data, State }

/// <summary>One store a backup carries: a file, or a folder with everything in it.</summary>
/// <param name="Path">Relative to its root, with '/' between folders.</param>
/// <param name="Folder">A folder: every file under it (links are never followed or carried).</param>
/// <param name="HasPaths">The store names folders on this PC: a restore keeps only the ones that exist here
/// (<see cref="RestorePaths"/>).</param>
/// <param name="KeepFromThisPc">Top-level JSON fields that describe this PC's game files now (Tune's tuned games): a restore
/// keeps this PC's value of each, never the backup's (<see cref="RestorePaths.KeepThisPcs"/>).</param>
public sealed record BackupStore(BackupRoot Root, string Path, bool Folder = false, bool HasPaths = false, string[]? KeepFromThisPc = null)
{
    /// <summary>The entry name inside the backup ("rhi/config/settings.json").</summary>
    public string Entry => $"rhi/{BackupStores.RootName(Root)}/{Path}";
}

/// <summary>
/// #322 (upstream 2.9.5 <c>BackupArchive.DataFiles</c> / <c>DataFolders</c>): every RHI store, and whether a backup carries
/// it. A store is either <see cref="Included"/> or <see cref="Excluded"/> with the reason; <c>BackupStoreCatalogueTests</c>
/// reads every store path the source builds from RHI's folders and fails on one in neither list, so a new store (another
/// lane's Tune presets, say) is added here, in one line, before it ships.
/// <para>Never carried: a Wine prefix or a game folder (they are not RHI's folders; a backup holds a game's own settings
/// files only, <see cref="BackupArchive.GameConfigNames"/>), downloads and caches (<see cref="LinuxPaths.RhiCache"/>: RHI
/// fetches them again), secrets, and install records (a backup lists what was installed and the restore installs it again,
/// so no record ever stands for files that are not there).</para>
/// </summary>
public static class BackupStores
{
    public static string RootName(BackupRoot root) => root switch
    {
        BackupRoot.Config => "config",
        BackupRoot.Data => "data",
        _ => "state",
    };

    public static string RootFolder(BackupRoot root) => RhiFolders.Current.Of(root);

    /// <summary>What a backup carries: RHI's settings, every per-game choice, presets, custom builds, chosen artwork and notes.</summary>
    public static readonly IReadOnlyList<BackupStore> Included =
    [
        // Settings and per-game choices (config)
        new(BackupRoot.Config, "settings.json", HasPaths: true),
        new(BackupRoot.Config, "accounts.json"),
        new(BackupRoot.Config, "dismissed-notices.json"),
        new(BackupRoot.Config, "display-layouts.json"),
        new(BackupRoot.Config, "display-modes.json"),
        new(BackupRoot.Config, "dll-names.json"),
        new(BackupRoot.Config, "dlss-enabler-standalone-preferences.json"),
        new(BackupRoot.Config, "dlssg2030-preferences.json"),
        new(BackupRoot.Config, "game-api-overrides.json"),
        new(BackupRoot.Config, "luma-mode.json"),
        new(BackupRoot.Config, "neural-addon-version-pins.json"),
        new(BackupRoot.Config, "optiscaler-ini-choices.json"),
        new(BackupRoot.Config, "optiscaler-presets.json"),
        new(BackupRoot.Config, "optiscaler-variants.json"),
        new(BackupRoot.Config, "pulled-releases.json"),
        new(BackupRoot.Config, "rtx40-mfg-standalone-preferences.json"),
        new(BackupRoot.Config, "screenshot_folders.json", HasPaths: true),
        new(BackupRoot.Config, "shader-addon-sets.json"),
        new(BackupRoot.Config, "shader-profiles.json"),
        new(BackupRoot.Config, "shortfuse-settings.json"),
        new(BackupRoot.Config, "ui-settings.json"),
        new(BackupRoot.Config, "update-inclusion.json"),
        new(BackupRoot.Config, "xbox-folders.json", HasPaths: true),
        new(BackupRoot.Config, "inis", Folder: true), // ini templates and your own ReShade.ini files
        // #347 Tune: the presets come back; the tuned games stay this PC's (their pre-Tune copies are in data/tune-backups)
        new(BackupRoot.Config, "tune-presets.json", KeepFromThisPc: ["Games"]),
        new(BackupRoot.Config, "extras-view.json"), // #365: the Extras view (Detailed / Compact and the rest)
        new(BackupRoot.Config, "rtx-encore-presets.json"), // #364: RTX Encore presets
        new(BackupRoot.Config, "unlock_extra.txt"), // w15/overlay (#404): the user's own gate for upstream's developer-only Ultra+ settings
        // The library, notes, play time, presets, custom builds and artwork (data)
        new(BackupRoot.Data, "game-library.json", HasPaths: true), // favourites, hidden, collections, edits, launch arguments, FPS limits
        new(BackupRoot.Data, "game_notes.json"),
        new(BackupRoot.Data, "game_changes.json"),
        new(BackupRoot.Data, "play_sessions.json"),
        new(BackupRoot.Data, "seen-mods.json"),
        new(BackupRoot.Data, "Custom", Folder: true), // your own shaders and add-ons
        new(BackupRoot.Data, "artwork/custom", Folder: true), // the artwork you chose
        new(BackupRoot.Data, "optiscaler/saved-inis", Folder: true),
        new(BackupRoot.Data, "optiscaler-custom", Folder: true), // OptiScaler custom builds
        new(BackupRoot.Data, "Shader profiles", Folder: true),
        new(BackupRoot.Data, "Languages", Folder: true), // language files you added
        new(BackupRoot.Data, "inis/reshade-inis", Folder: true), // #349: your own ReShade.ini files (Select ReShade.ini)
        new(BackupRoot.State, "last-played.json"),
    ];

    /// <summary>Every other RHI store, and why a backup leaves it out.</summary>
    public static readonly IReadOnlyDictionary<string, string> Excluded = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["config/github_api.txt"] = "a secret (upstream: the GitHub token is not in backups)",
        ["config/nexus_api.txt"] = "a secret (an API key)",
        ["config/steamgriddb_api.txt"] = "a secret (an API key)",
        ["config/github-token-notice.txt"] = "about this PC's token",
        ["config/backup.json"] = "where this PC keeps its backups; a new PC chooses its own folder",
        ["config/motd-state.json"] = "which message of the day this PC showed",
        ["config/steam-update-blocks.json"] = "the Steam files RHI changed on this PC (the change itself is not in a backup)",
        ["config/launcher-options.json"] = "the launcher files RHI changed on this PC; the launch arguments themselves are in the library",
        // Council r2 (blocker 1): the Addon Manager's copy of its ledger records for older builds; a fresh PC would import it
        ["config/addon-manager.json"] = "install records: the Addon Manager's copy of what it placed in each game on this PC",
        ["data/deployments.json"] = "install records: a backup lists what was installed and the restore installs it again",
        ["data/game-locks"] = "the per-game holds RHI windows on this PC take while one switches ReLimiter (#359; empty lock files)",
        ["data/tune-backups"] = "Tune's copies of this PC's game files from before a Tune; a restore keeps this PC's tuned games, so Untune finds them",
        ["data/journal"] = "RHI's unfinished operations on this PC",
        ["data/instances"] = "the RHI windows running now",
        ["data/dlss-follow.json"] = "the DLSS files in this PC's games",
        ["data/update-check.json"] = "when this PC last checked",
        ["data/update-log.json"] = "this PC's update history",
        ["data/whats-new"] = "a copy of the notes this RHI ran with",
        ["data/launcher-options"] = "copies of this PC's launcher files",
        ["data/optiscaler/ini-reference"] = "a downloaded reference copy",
        ["data/optiscaler-ini-backups"] = "copies of this PC's game files",
        ["state/logs"] = "logs",
        ["state/no-addon-reshade.json"] = "which of this PC's games the No Addons pass changed or was declined for (#349); a restore installs again through the review",
        ["state/display-mode.json"] = "the display mode to put back on this PC",
        ["state/display-layout.json"] = "the display layout to put back on this PC",
        ["state/monitor-change"] = "this PC's monitors",
        ["state/support"] = "support reports",
        ["state/restore"] = "a restore waiting for its review (RHI's own)",
        ["state/restore-pending.rhibackup"] = "a restore waiting for the next start (RHI's own)",
        ["state/restore-transaction.json"] = "a restore being applied (RHI's own)",
        ["state/before-restore"] = "RHI's copy of the data a restore replaced",
        ["state/custom-dlls-restored.json"] = "which restored custom DLLs this PC's games were approved for (council r1); this PC's own review",
        // w15/overlay (#315): a pause record names game processes RHI froze on this PC in one run; a restore must never bring
        // one back (the next start would take it for a game to resume)
        ["state/overlay-pauses"] = "the overlay's pause records: this PC's frozen game processes, for this run's recovery only",
        ["state/overlay-paused.txt"] = "the overlay's pause record in its first form: this PC's frozen game processes, this run only",
        ["config/kwin-scripts"] = "the KWin scripts this PC's desktop session has loaded (only without a runtime folder)",
    };

    /// <summary>The store <paramref name="entry"/> belongs to ("rhi/config/inis/x.ini" → inis), or null when a backup never carries it.</summary>
    public static BackupStore? StoreOf(string entry)
    {
        foreach (var store in Included)
        {
            if (store.Folder ? entry.StartsWith(store.Entry + "/", StringComparison.Ordinal) && entry.Length > store.Entry.Length + 1
                    : string.Equals(entry, store.Entry, StringComparison.Ordinal))
                return store;
        }
        return null;
    }

    /// <summary>
    /// Whether a store path (root name + '/' + its path, "data/optiscaler/saved-inis") is classified: included or excluded,
    /// itself, under a classified folder, or a folder that only holds classified stores ("data/optiscaler").
    /// </summary>
    public static bool IsClassified(string rootAndPath)
    {
        static bool Covers(string known, string path)
            => path == known || path.StartsWith(known + "/", StringComparison.Ordinal) || known.StartsWith(path + "/", StringComparison.Ordinal);
        return Included.Any(store => Covers(RootName(store.Root) + "/" + store.Path, rootAndPath))
               || Excluded.Keys.Any(known => Covers(known, rootAndPath));
    }
}
