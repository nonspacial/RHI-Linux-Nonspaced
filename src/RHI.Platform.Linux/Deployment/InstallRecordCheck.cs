using RHI.Core.Deployment;
using RHI.Core.Models;

namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// w15/library (#345, upstream 2.9.6.10 <c>InstallRecordCheck</c>): Shift + Refresh checks each component RHI has a record
/// for against the game's folder. A record is gone when every file RHI placed (not a config the user may edit, not a game
/// file it swapped in place) is missing while the folder it was installed in is there; an unplugged drive or a moved game
/// (its folder missing) never counts as gone. The caller drops the records.
/// <para>Council r2 (should 8): a record also stays while anything it could still put back remains: a game file it replaced
/// that still holds RHI's bytes, a <c>.original</c> copy of a game's file, a Wine override that still holds what RHI wrote
/// (any recorded override when the prefix isn't known), or registry values RHI changed (the Vulkan layer's registration).
/// Dropping it then would leave that state with nothing to undo it.</para>
/// </summary>
public static class InstallRecordCheck
{
    /// <param name="prefixPath">The game's Wine prefix (its overrides are read there); null: any override RHI recorded keeps the record.</param>
    public static IReadOnlyList<LinuxDeploymentRecord> Gone(IEnumerable<LinuxDeploymentRecord> records, Func<string, bool>? fileExists = null,
        Func<string, bool>? directoryExists = null, string? prefixPath = null)
    {
        fileExists ??= File.Exists;
        directoryExists ??= Directory.Exists;
        var gone = new List<LinuxDeploymentRecord>();
        foreach (var record in records)
        {
            if (record.Component is ManagedComponentKind.Unknown or ManagedComponentKind.ReShadeAddonManager) continue;
            if (string.IsNullOrWhiteSpace(record.BinaryDirectory) || !directoryExists(record.BinaryDirectory)) continue;
            var placed = record.Files.Where(file => !file.AllowUserChanges && !file.ExistedBeforeInstall && !string.IsNullOrWhiteSpace(file.Path)).ToArray();
            if (placed.Length == 0) continue;
            if (!placed.All(file => !fileExists(file.Path))) continue;
            if (Reversible(record, fileExists, prefixPath)) continue;
            gone.Add(record);
        }
        return gone;
    }

    // Council r2 (should 8): what the record could still undo, there now.
    private static bool Reversible(LinuxDeploymentRecord record, Func<string, bool> fileExists, string? prefixPath)
    {
        foreach (var file in record.Files.Where(f => !string.IsNullOrWhiteSpace(f.Path)))
        {
            if (fileExists(file.Path + OwnedFileSet.BackupExtension)) return true; // a game file's copy
            if (file.ExistedBeforeInstall && fileExists(file.Path) && StillRhis(file)) return true;      // a replacement, still in
        }
        foreach (var o in record.AdditionalWineOverrides.Prepend(record.WineOverride).OfType<WineOverrideRecord>().Where(o => o.ChangedByRhi))
            if (prefixPath is null || WineDllOverrideService.HoldsWrittenValue(prefixPath, o)) return true;
        return record.RegistryValues.Any(v => v.ChangedByRhi);
    }

    // The replaced file holds what RHI placed (no hash recorded: can't tell, so it does).
    private static bool StillRhis(LinuxDeployedFile file)
    {
        if (string.IsNullOrWhiteSpace(file.Sha256)) return true;
        try { return FileHash.HexEquals(FileHash.Sha256Hex(file.Path), file.Sha256); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }
}
