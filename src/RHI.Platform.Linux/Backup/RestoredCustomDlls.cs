using System.Text.Json;
using RHI.Core.Deployment;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Backup;

/// <summary>
/// Council r1 (blocker 3): the custom DLLs a restore wrote into the custom DLL folder (<c>data/Custom/DLLs</c>), each by its
/// file name and the hash the restore wrote, with the games the user approved them for in the restore review. A backup is
/// untrusted input, so until a game is approved the custom DLL updater never puts those bytes into it (at start-up, on the
/// folder watcher, after "Don't restore" or "Later", after a restart: the list is a file). Bytes the user puts in the folder
/// afterwards (another hash) are theirs and update as before. A list that can't be read holds every update back.
/// </summary>
public sealed class RestoredCustomDlls(string path)
{
    public const string FileName = "custom-dlls-restored.json";

    /// <summary>Where the restore and the updater keep it: RHI's state folder.</summary>
    public static RestoredCustomDlls ForFolders(RhiFolders folders) => new(Path.Combine(folders.State, FileName));

    public sealed record Entry(string Source, string Sha256, List<string> ApprovedGames);

    private static readonly object Sync = new();

    public string FilePath { get; } = path;

    /// <summary>The restored DLLs, or null when the list is there but can't be read (then nothing restored is trusted).</summary>
    public List<Entry>? Load()
    {
        lock (Sync)
        {
            if (!File.Exists(FilePath)) return [];
            try { return JsonSerializer.Deserialize<List<Entry>>(File.ReadAllBytes(FilePath))?.Where(e => e is { Source: not null, Sha256: not null }).ToList() ?? []; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                AppLog.Warn("custom-dll", $"{FilePath} can't be read; no custom DLL is updated until it can", ex);
                return null;
            }
        }
    }

    private void Save(List<Entry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        AtomicFile.WriteStoreFile(FilePath, JsonSerializer.SerializeToUtf8Bytes(entries));
    }

    /// <summary>The restore wrote these (name, hash): none of them is approved for any game. Throws when the list can't be written.</summary>
    public void Mark(IReadOnlyCollection<(string Source, string Sha256)> restored)
    {
        if (restored.Count == 0) return;
        lock (Sync)
        {
            var entries = Load() ?? [];
            foreach (var (source, sha) in restored)
            {
                entries.RemoveAll(e => e.Source.Equals(source, StringComparison.OrdinalIgnoreCase));
                entries.Add(new Entry(source, sha, []));
            }
            Save(entries);
        }
    }

    /// <summary>Whether <paramref name="sha256"/> of <paramref name="source"/> came from a restore and <paramref name="gameKey"/> hasn't approved it.</summary>
    public bool Holds(string gameKey, string source, string sha256)
    {
        if (Load() is not { } entries) return true;
        return entries.Any(e => e.Source.Equals(source, StringComparison.OrdinalIgnoreCase) && FileHash.HexEquals(e.Sha256, sha256)
                                && !e.ApprovedGames.Contains(gameKey, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>The review's approval: <paramref name="gameKey"/> takes the restored <paramref name="sources"/>. False when it couldn't be saved.</summary>
    public bool Approve(string gameKey, IEnumerable<string> sources)
    {
        lock (Sync)
        {
            if (Load() is not { } entries) return false;
            var names = sources.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries.Where(e => names.Contains(e.Source) && !e.ApprovedGames.Contains(gameKey, StringComparer.OrdinalIgnoreCase)))
                entry.ApprovedGames.Add(gameKey);
            try
            {
                Save(entries);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("custom-dll", $"{FilePath} couldn't be saved; the restored custom DLLs stay held", ex);
                return false;
            }
        }
    }
}
