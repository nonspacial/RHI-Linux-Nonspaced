using System.Collections.Concurrent;

namespace RHI.Platform.Linux.Backup;

/// <summary>
/// #322 S16: a store's own loader, for the stores a restore merges with this PC's file (<see cref="BackupStore.KeepFromThisPc"/>).
/// The owning feature registers it (Tune: <c>TunePresetFile.CanLoad</c>, from the desktop app, which this assembly can't
/// reference). A restore refuses such a store unless its loader takes the backup's file, this PC's file and the merge of the
/// two; a store with no loader registered is refused too, never merged unchecked.
/// </summary>
public static class RestoreLoadChecks
{
    private static readonly ConcurrentDictionary<string, Func<byte[], bool>> Checks = new(StringComparer.Ordinal);

    private static string Key(BackupRoot root, string path) => BackupStores.RootName(root) + "/" + path;

    /// <summary>Registers <paramref name="canLoad"/> as the loader of <paramref name="root"/>/<paramref name="path"/> (again: replaced).</summary>
    public static void Register(BackupRoot root, string path, Func<byte[], bool> canLoad) => Checks[Key(root, path)] = canLoad;

    /// <summary>The store's loader, or null when none is registered.</summary>
    public static Func<byte[], bool>? For(BackupStore store) => Checks.GetValueOrDefault(Key(store.Root, store.Path));
}
