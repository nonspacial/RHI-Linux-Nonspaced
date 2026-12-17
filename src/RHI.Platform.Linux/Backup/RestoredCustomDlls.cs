using System.Text.Json;
using RHI.Core.Deployment;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Backup;

/// <summary>
/// Council r1 (blocker 3), council r2 (blockers 1 and 3): the program files a restore wrote under RHI's Custom folder
/// (<c>data/Custom</c>: custom DLLs, Custom Addons, any <c>.dll</c>, <c>.asi</c>, <c>.addon32</c> or <c>.addon64</c>), each
/// by its path under that folder and the hash the restore wrote, with the games the user approved those exact bytes for in
/// the restore review. A backup is untrusted input, so until a game is approved neither the custom DLL updater nor the Addon
/// Manager puts those bytes into it (at start-up, on the folder watcher, in a background update, after "Don't restore" or
/// "Later", after a restart: the list is a file). Bytes the user puts in the folder afterwards (another hash) are theirs
/// and update as before. A list that can't be read holds every update back, and is never written over.
/// <para>Each hold is a (path, hash) pair: a second restore adds its own and drops the older ones of the same file only once
/// its commit is verified (<see cref="Settle"/>), so a restore that fails and rolls back leaves the earlier bytes held.</para>
/// </summary>
public sealed class RestoredCustomDlls(string path)
{
    public const string FileName = "custom-dlls-restored.json";

    /// <summary>Where the restore and the updaters keep it: RHI's state folder.</summary>
    public static RestoredCustomDlls ForFolders(RhiFolders folders) => new(Path.Combine(folders.State, FileName));

    /// <summary>The key of a custom DLL folder file (<c>data/Custom/DLLs/&lt;name&gt;</c>).</summary>
    public static string DllSource(string fileName) => "DLLs/" + fileName;

    /// <summary>The key of a Custom Addons file (<c>data/Custom/Addons/&lt;name&gt;</c>).</summary>
    public static string AddonSource(string fileName) => "Addons/" + fileName;

    /// <summary>Whether a file under <c>data/Custom</c> (its path there, '/' between folders) is a program a game could load.</summary>
    public static bool IsProgram(string pathUnderCustom)
        => Path.GetExtension(pathUnderCustom).ToLowerInvariant() is ".dll" or ".asi" or ".addon32" or ".addon64";

    /// <param name="Source">The file's path under <c>data/Custom</c> ("DLLs/SpecialK64.dll", "Addons/Mine.addon64").</param>
    public sealed record Entry(string Source, string Sha256, List<string> ApprovedGames);

    /// <summary>One held file as the review shows it: its key and the exact bytes (hash) an approval stands for.</summary>
    public sealed record Held(string Source, string Sha256)
    {
        public string Name => System.IO.Path.GetFileName(Source);
    }

    private static readonly object Sync = new();

    public string FilePath { get; } = path;

    /// <summary>The restored files, or null when the list is there but can't be read (then nothing restored is trusted).</summary>
    public List<Entry>? Load()
    {
        lock (Sync)
        {
            if (!File.Exists(FilePath)) return [];
            try
            {
                return JsonSerializer.Deserialize<List<Entry>>(File.ReadAllBytes(FilePath))?
                    .Where(e => e is { Source: not null, Sha256: not null }).Select(e => e with { ApprovedGames = e.ApprovedGames ?? [] }).ToList() ?? [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                AppLog.Warn("custom-dll", $"{FilePath} can't be read; no custom DLL or add-on is updated until it can", ex);
                return null;
            }
        }
    }

    private void Save(List<Entry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        AtomicFile.WriteStoreFile(FilePath, JsonSerializer.SerializeToUtf8Bytes(entries));
    }

    /// <summary>
    /// The restore is about to write these (path, hash): none of them is approved for any game. Every hold already there stays
    /// (an earlier restore's bytes are still held if this one rolls back). Throws when the list can't be read or written: the
    /// restore then doesn't happen.
    /// </summary>
    public void Mark(IReadOnlyCollection<(string Source, string Sha256)> restored)
    {
        if (restored.Count == 0) return;
        lock (Sync)
        {
            var entries = Load() ?? throw new IOException($"{FilePath} can't be read; it is not written over");
            foreach (var (source, sha) in restored)
                if (!entries.Any(e => Same(e, source, sha))) entries.Add(new Entry(source, sha, []));
            Save(entries);
        }
    }

    /// <summary>
    /// After a verified commit: each of <paramref name="committed"/> is what its file holds now, so the older holds of the same
    /// files (other hashes) go. A list that can't be read or saved keeps every hold.
    /// </summary>
    public void Settle(IReadOnlyCollection<(string Source, string Sha256)> committed)
    {
        if (committed.Count == 0) return;
        lock (Sync)
        {
            if (Load() is not { } entries) return;
            var removed = entries.RemoveAll(e => committed.Any(c => e.Source.Equals(c.Source, StringComparison.OrdinalIgnoreCase) && !FileHash.HexEquals(e.Sha256, c.Sha256)));
            if (removed == 0) return;
            try { Save(entries); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("custom-dll", $"{FilePath} couldn't be saved; the older restored files stay held too", ex);
            }
        }
    }

    private static bool Same(Entry e, string source, string sha)
        => e.Source.Equals(source, StringComparison.OrdinalIgnoreCase) && FileHash.HexEquals(e.Sha256, sha);

    /// <summary>Whether <paramref name="sha256"/> of <paramref name="source"/> came from a restore and <paramref name="gameKey"/> hasn't approved it.</summary>
    public bool Holds(string gameKey, string source, string sha256)
    {
        if (Load() is not { } entries) return true;
        return entries.Any(e => Same(e, source, sha256) && !e.ApprovedGames.Contains(gameKey, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The review's approval: <paramref name="gameKey"/> takes exactly the bytes it was shown (<paramref name="held"/>: path and
    /// hash). Bytes that came in since (another hash) stay held. False when it couldn't be saved.
    /// </summary>
    public bool Approve(string gameKey, IEnumerable<Held> held)
    {
        lock (Sync)
        {
            if (Load() is not { } entries) return false;
            var shown = held.ToList();
            foreach (var entry in entries.Where(e => shown.Any(h => Same(e, h.Source, h.Sha256)) && !e.ApprovedGames.Contains(gameKey, StringComparer.OrdinalIgnoreCase)))
                entry.ApprovedGames.Add(gameKey);
            try
            {
                Save(entries);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("custom-dll", $"{FilePath} couldn't be saved; the restored files stay held", ex);
                return false;
            }
        }
    }
}
