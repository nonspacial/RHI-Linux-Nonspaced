using RHI.Core.Models;

namespace RHI.Platform.Linux.Backup;

/// <summary>
/// #322 (upstream 2.9.5 <c>BackupComponents</c>): the components a restore installs again, in the order it installs them
/// (ReShade first; DXVK before OptiScaler, which moves it aside; OptiScaler last). Stored in backups by their
/// <see cref="ManagedComponentKind"/> name: never rename one. Extras (HSF, RTX Encore, the MFG unlockers and the rest) are
/// not installed again, as upstream: their settings are restored and the user installs them from Extras.
/// </summary>
public static class BackupComponents
{
    public static readonly IReadOnlyList<ManagedComponentKind> InstallOrder =
    [
        ManagedComponentKind.ReShade, ManagedComponentKind.DxvkHdr, ManagedComponentKind.REFramework, ManagedComponentKind.RenoDX,
        ManagedComponentKind.LumaFramework, ManagedComponentKind.ReLimiter, ManagedComponentKind.DisplayCommander,
        ManagedComponentKind.DofFix, ManagedComponentKind.OptiScaler,
    ];

    public static bool IsRestorable(ManagedComponentKind kind) => InstallOrder.Contains(kind);

    public static int OrderOf(ManagedComponentKind kind)
    {
        var index = InstallOrder.ToList().IndexOf(kind);
        return index < 0 ? InstallOrder.Count : index;
    }

    /// <summary>The kind a backup names, or null for a name this build doesn't know (a newer RHI's).</summary>
    public static ManagedComponentKind? Parse(string? id)
        => Enum.TryParse<ManagedComponentKind>(id, ignoreCase: false, out var kind) && Enum.IsDefined(kind) && IsRestorable(kind) ? kind : null;
}

/// <summary>backup.json inside a .rhibackup: what the backup holds and the PC's games it came from.</summary>
public sealed class BackupManifest
{
    public const int CurrentFormat = 1;

    public int Format { get; set; } = CurrentFormat;
    public string RhiVersion { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public List<BackupGame> Games { get; set; } = [];
}

/// <summary>One game with something of RHI's in it.</summary>
public sealed class BackupGame
{
    public string Name { get; set; } = "";
    /// <summary>The store it came from ("Steam", "Heroic", "Lutris", "Manual"…).</summary>
    public string Store { get; set; } = "";
    /// <summary>Its library key on the PC it came from (a Steam or Heroic key is the same on every PC).</summary>
    public string Key { get; set; } = "";
    public int? SteamAppId { get; set; }
    public string? HeroicAppName { get; set; }
    /// <summary>Where it was on the PC it came from (shown only; never used to find it, and never written into a record).</summary>
    public string InstallPath { get; set; } = "";
    public List<BackupComponent> Components { get; set; } = [];
    /// <summary>The game's own settings files kept, relative to its install folder.</summary>
    public List<string> ConfigFiles { get; set; } = [];
    /// <summary>The folder inside the backup holding them ("games/3").</summary>
    public string ConfigFolder { get; set; } = "";
}

public sealed class BackupComponent
{
    /// <summary>The <see cref="ManagedComponentKind"/> name.</summary>
    public string Id { get; set; } = "";
    /// <summary>What was installed, for the review only (the version).</summary>
    public string? Detail { get; set; }
}

/// <summary>A restore waiting for its review after the first scan (<c>state/restore/plan.json</c>).</summary>
public sealed class RestorePlan
{
    public DateTime BackupCreatedUtc { get; set; }
    public string RhiVersion { get; set; } = "";
    public List<BackupGame> Games { get; set; } = [];
    /// <summary>Folders the backup named that are not on this PC, left out of the restored data (shown in the review).</summary>
    public List<string> MissingFolders { get; set; } = [];
    /// <summary>S5: game folders the backup named that are on this PC but that this PC's library doesn't know for that game:
    /// left out (shown in the review), as "what: folder".</summary>
    public List<string> Unverified { get; set; } = [];
    /// <summary>S1: stores that are links or not files here ("config/settings.json"): left as they are.</summary>
    public List<string> RefusedFiles { get; set; } = [];
    /// <summary>
    /// Council r2 (blocker 2): the launch commands the backup had that this PC's library doesn't (a command runs through the
    /// login shell at Play): held out of the restored library, each applied only once the review approves it.
    /// </summary>
    public List<RestoredLaunchCommand> LaunchCommands { get; set; } = [];
}

/// <summary>
/// Council r2 (blocker 2): a launch command from the backup, held for the review. <paramref name="Key"/> is the Edit game
/// entry's key (an Edit game command), or the hand-added game's name, folder and executable (<paramref name="Manual"/>).
/// </summary>
public sealed record RestoredLaunchCommand(string Key, string Name, string Command, bool Manual = false, string? InstallPath = null, string? ExecutablePath = null);

/// <summary>One game of this PC, as the backup writer and the restore review see it.</summary>
/// <param name="Folders">Where RHI installed its components (the records' folders): the game's settings files sit beside them.</param>
public sealed record BackupLibraryGame(DetectedGame Game, string Key, IReadOnlyList<BackupComponent> Components, IReadOnlyList<string>? Folders = null);
