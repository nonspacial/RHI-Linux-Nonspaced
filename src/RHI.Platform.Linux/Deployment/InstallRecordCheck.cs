using RHI.Core.Models;

namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// w15/library (#345, upstream 2.9.6.10 <c>InstallRecordCheck</c>): Shift + Refresh checks each component RHI has a record
/// for against the game's folder. A record is gone when every file RHI placed (not a config the user may edit, not a game
/// file it swapped in place) is missing while the folder it was installed in is there; an unplugged drive or a moved game
/// (its folder missing) never counts as gone. Pure; the caller drops the records.
/// </summary>
public static class InstallRecordCheck
{
    public static IReadOnlyList<LinuxDeploymentRecord> Gone(IEnumerable<LinuxDeploymentRecord> records, Func<string, bool>? fileExists = null,
        Func<string, bool>? directoryExists = null)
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
            if (placed.All(file => !fileExists(file.Path))) gone.Add(record);
        }
        return gone;
    }
}
