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
/// <para>Each hold is a (path, hash) pair: a second restore adds its own and drops the older ones of the same file (the exact
/// path) only once its commit is verified (<see cref="Settle"/>), so a restore that fails and rolls back leaves the earlier
/// bytes held, and files whose names differ only in case keep their own holds.</para>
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

    /// <summary>Council r2 (Opus 3, Astra 3): RHI's custom OptiScaler builds (<c>data/optiscaler-custom</c>).</summary>
    public const string OptiScalerFolder = "optiscaler-custom";

    /// <summary>
    /// The key of a file of a custom OptiScaler build: its path under RHI's data folder
    /// (<c>optiscaler-custom/&lt;slug&gt;/build/OptiScaler.dll</c>). Every file of a build is held, its companion programs too.
    /// </summary>
    public static string OptiScalerSource(string slug, string pathInBuild)
        => $"{OptiScalerFolder}/{slug}/{Deployment.OptiScalerCustomBuildStore.BuildFolderName}/{pathInBuild.Replace('\\', '/')}";

    /// <summary>Whether <paramref name="source"/> is a file of a custom OptiScaler build (<see cref="OptiScalerSource"/>).</summary>
    public static bool IsOptiScalerSource(string source) => source.StartsWith(OptiScalerFolder + "/", StringComparison.Ordinal);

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
            Interlocked.Increment(ref _loads);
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
                if (!entries.Any(e => SameFile(e, source) && FileHash.HexEquals(e.Sha256, sha))) entries.Add(new Entry(source, sha, []));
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
            var removed = entries.RemoveAll(e => committed.Any(c => SameFile(e, c.Source) && !FileHash.HexEquals(e.Sha256, c.Sha256)));
            if (removed == 0) return;
            try { Save(entries); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("custom-dll", $"{FilePath} couldn't be saved; the older restored files stay held too", ex);
            }
        }
    }

    // Council r2 (Astra 2): a hold is written down and cleared by its exact path ("DLLs/A.dll" and "DLLs/a.dll" are two files
    // here), so one file's commit never clears another's. A check matches either spelling (Same): it only ever holds more.
    private static bool SameFile(Entry e, string source) => e.Source.Equals(source, StringComparison.Ordinal);

    private static bool Same(Entry e, string source, string sha)
        => e.Source.Equals(source, StringComparison.OrdinalIgnoreCase) && FileHash.HexEquals(e.Sha256, sha);

    /// <summary>Whether <paramref name="sha256"/> of <paramref name="source"/> came from a restore and <paramref name="gameKey"/> hasn't approved it.</summary>
    public bool Holds(string gameKey, string source, string sha256) => HoldsIn(Load(), gameKey, source, sha256);

    private static bool HoldsIn(List<Entry>? entries, string gameKey, string source, string sha256)
        => entries is null || entries.Any(e => Same(e, source, sha256) && !e.ApprovedGames.Contains(gameKey, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// Council r2 (Opus 3, Astra 3): the files of custom OptiScaler build <paramref name="slug"/> (its build folder
    /// <paramref name="buildFolder"/>) that a restore wrote and <paramref name="gameKey"/> hasn't approved (null: no game, so
    /// every one), each still holding those bytes. A list that can't be read holds the whole build.
    /// </summary>
    public IReadOnlyList<Held> HeldBuild(string? gameKey, string slug, string buildFolder) => BeginPass().HeldBuild(gameKey, slug, buildFolder);

    /// <summary>Test seam: how many times the list was read.</summary>
    internal int LoadsForTesting => _loads;
    private int _loads;

    /// <summary>
    /// Council r2 (Opus F2, Astra 9): one look at the list for a whole pass over the library (the restore review): read once,
    /// each file hashed at most once, and nothing hashed at all when nothing is held.
    /// </summary>
    public Pass BeginPass() => LastPassForTesting = new(Load());

    /// <summary>Test seam: the last pass begun.</summary>
    internal Pass? LastPassForTesting { get; private set; }

    /// <summary>The list as one pass saw it (see <see cref="BeginPass"/>). Not thread-safe: one pass, one thread.</summary>
    public sealed class Pass
    {
        private readonly List<Entry>? _entries;
        private readonly Dictionary<string, string> _hashes = new(StringComparer.Ordinal);

        internal Pass(List<Entry>? entries) => _entries = entries;

        /// <summary>Nothing a restore wrote is held (a list that can't be read holds everything).</summary>
        public bool NothingHeld => _entries is { Count: 0 };

        /// <summary>Whether any bytes of <paramref name="source"/> are held at all (else its files need no hash).</summary>
        public bool MayHold(string source)
            => _entries is null || _entries.Any(e => e.Source.Equals(source, StringComparison.OrdinalIgnoreCase));

        /// <inheritdoc cref="RestoredCustomDlls.Holds"/>
        public bool Holds(string gameKey, string source, string sha256) => HoldsIn(_entries, gameKey, source, sha256);

        /// <summary>The file's SHA-256, hashed once in this pass. Throws as <see cref="FileHash.Sha256Hex(string)"/> does.</summary>
        public string Hash(string path)
        {
            if (_hashes.TryGetValue(path, out var known)) return known;
            HashedForTesting.Add(path);
            return _hashes[path] = FileHash.Sha256Hex(path);
        }

        /// <inheritdoc cref="RestoredCustomDlls.HeldBuild"/>
        public IReadOnlyList<Held> HeldBuild(string? gameKey, string slug, string buildFolder)
        {
            var prefix = OptiScalerSource(slug, "");
            if (_entries is null) return [new Held(prefix, "")];
            var held = new List<Held>();
            foreach (var entry in _entries.Where(e => e.Source.StartsWith(prefix, StringComparison.Ordinal) && e.Source.Length > prefix.Length))
            {
                if (gameKey is not null && entry.ApprovedGames.Contains(gameKey, StringComparer.OrdinalIgnoreCase)) continue;
                var path = Path.Combine(buildFolder, entry.Source[prefix.Length..]);
                try
                {
                    if (File.Exists(path) && FileHash.HexEquals(Hash(path), entry.Sha256)) held.Add(new(entry.Source, entry.Sha256));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppLog.Warn("optiscaler", "A file of a restored OptiScaler build couldn't be read; the build is held", ex);
                    held.Add(new(entry.Source, entry.Sha256));
                }
            }
            return held;
        }

        /// <summary>Test seam: each file this pass hashed, in order.</summary>
        internal List<string> HashedForTesting { get; } = [];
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
