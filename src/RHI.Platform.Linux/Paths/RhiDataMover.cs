using System.Text.Json;
using System.Text.RegularExpressions;
using RHI.Core.Deployment;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Paths;

/// <summary>What a move would copy: from and to which folders, how much, and whether the destination already has data.</summary>
public sealed record DataMovePlan(RhiDataMode From, RhiDataMode To, IReadOnlyList<string> Sources, IReadOnlyList<string> Targets,
    int Files, long Bytes, bool TargetHasData, long FreeBytes, long TargetBytes = 0)
{
    /// <summary>Room for the copy: the current data, plus the destination's own when it is copied over (it is rebuilt beside it).</summary>
    public bool EnoughSpace(DataMoveExisting existing)
        => FreeBytes < 0 || existing == DataMoveExisting.UseExisting && TargetHasData || FreeBytes > Bytes + (TargetHasData ? TargetBytes : 0);
}

/// <summary>
/// What to do with RHI data already at the destination (upstream 2.9.6.6's two choices): copy the current data over it,
/// keeping files only the destination has, or switch without copying and use what is there.
/// </summary>
public enum DataMoveExisting { CopyOver, UseExisting }

/// <summary>Why a move did not happen (None: it did; RHI restarts in the new place).</summary>
public enum DataMoveProblem
{
    None, GameRunning, OtherRhiRunning, DirectoryLink, NoAppFolder, AlreadyThere, NotWritable, NotEnoughSpace, CopyFailed, Unfinished
}

public sealed record DataMoveResult(DataMoveProblem Problem, string? Detail = null)
{
    public bool Moved => Problem == DataMoveProblem.None;
}

/// <summary>
/// #321 (upstream 2.9.6.6 <c>DataLocationMigrationService</c>): moves RHI's data between the user folders and the Data folder
/// beside the app, either way, as one recorded transaction. Its rules:
/// <list type="number">
/// <item>The destination is never changed in place. Each destination folder's result is built beside it in an "incoming"
/// folder (with "Copy current data there": the destination's own files, then the current ones over them) and is swapped in
/// at the commit. Until then both sides stay exactly as they were.</item>
/// <item>Nothing is deleted automatically but this move's own incoming folders. The folders the user chose to delete go
/// only after the next successful start in the new place, and only when each is still the folder recorded before the copy
/// (same device and inode, and same inode generation and birth time where the file system reports them: ext4 gives a
/// deleted folder's inode number to the next new one); otherwise it is kept and the log says why.</item>
/// <item>What it does not handle it refuses, with the reason: a game running, another RHI using either place, a folder link
/// anywhere in either tree.</item>
/// <item>The commit is durable: the swapped folders' parents are synced and the swapped-in folders checked before
/// portable.mode is written or removed (the one atomic step that switches).</item>
/// </list>
/// The record (<c>.rhi-data-move.json</c> beside the app) is written before anything changes; recovery acts only on what it
/// names (its folders are worked out again from its direction, never read as paths) and only on folders that carry this
/// move's own marker file.
/// </summary>
public sealed class RhiDataMover
{
    private const string Incoming = ".incoming-";
    /// <summary>The transaction record, beside the app (writable in both modes: the Data folder needs it to be).</summary>
    public const string RecordFileName = ".rhi-data-move.json";
    private const string OwnMarkerPrefix = ".rhi-data-move-";

    private static readonly Regex IdPattern = new("^[0-9]{14}-[0-9a-f]{8}$", RegexOptions.CultureInvariant);

    private readonly string _appFolder;
    private readonly Func<bool> _gameRunning;
    private readonly string? _ownInstance;

    /// <param name="appFolder">The folder the Data folder and portable.mode sit in.</param>
    /// <param name="gameRunning">Whether a game is running now (no move while one is).</param>
    /// <param name="ownInstance">This RHI's instance file (DeploymentInstanceGate): any other live one refuses the move.</param>
    public RhiDataMover(string appFolder, Func<bool> gameRunning, string? ownInstance = null)
    {
        _appFolder = appFolder;
        _gameRunning = gameRunning;
        _ownInstance = ownInstance;
    }

    private string Marker => Path.Combine(_appFolder, RhiDataLocation.MarkerFileName);
    private string RecordPath => Path.Combine(_appFolder, RecordFileName);

    /// <summary>Self-contained when portable.mode is beside the app now.</summary>
    public RhiDataMode Current => File.Exists(Marker) ? RhiDataMode.SelfContained : RhiDataMode.UserFolders;

    private IReadOnlyList<string> FoldersOf(RhiDataMode mode) => RhiDataLocation.FoldersOf(mode, _appFolder);

    private static RhiDataMode Other(RhiDataMode mode) => mode == RhiDataMode.SelfContained ? RhiDataMode.UserFolders : RhiDataMode.SelfContained;

    /// <summary>What moving to <paramref name="to"/> would copy (the confirmation's From, To, Size, files).</summary>
    public DataMovePlan Plan(RhiDataMode to)
    {
        var sources = FoldersOf(Other(to));
        var targets = FoldersOf(to);
        var (files, bytes) = Measure(sources);
        var (_, targetBytes) = Measure(targets);
        return new DataMovePlan(Other(to), to, sources, targets, files, bytes, targets.Any(HasData), FreeBytes(targets[0]), targetBytes);
    }

    private static (int Files, long Bytes) Measure(IEnumerable<string> roots)
    {
        int files = 0;
        long bytes = 0;
        foreach (var root in roots.Where(Directory.Exists))
            foreach (var file in DataFiles(root))
            {
                files++;
                bytes += new FileInfo(file).Length;
            }
        return (files, bytes);
    }

    // Council r1 (blocker 1): a place holding only coordination files (what any RHI makes there whatever its data folder: the
    // first-run lock, the overlay's records, instance files) has no data, so it is never offered as "use what is there".
    private static bool HasData(string folder) => Directory.Exists(folder) && DataFiles(folder).Any(file => !IsCoordination(folder, file));

    private static readonly string[] CoordinationFolders = ["kwin-scripts", "overlay-pauses", "instances"];

    private static bool IsCoordination(string root, string file)
    {
        var relative = Path.GetRelativePath(root, file);
        if (relative == FirstRunLock.FileName || relative == "overlay-paused.txt") return true;
        var first = relative.Split(Path.DirectorySeparatorChar)[0];
        return first != relative && CoordinationFolders.Contains(first, StringComparer.Ordinal);
    }

    // ---- the record -----------------------------------------------------------------------------------------------------

    private enum MoveState { Copying, Switching, Committed }

    /// <summary>
    /// One of the four folders: whether its destination existed, and its source's identity before the copy (device, inode,
    /// and the inode's generation and birth time where the file system reports them; a record from 2.9.6.10 has neither).
    /// </summary>
    private sealed record RootRecord(bool DestinationExisted, bool Copied, ulong? SourceDevice, ulong? SourceInode,
        uint? SourceGeneration = null, long? SourceBirth = null)
    {
        public FolderFingerprint? Source => SourceDevice is { } device && SourceInode is { } inode
            ? new FolderFingerprint(device, inode, SourceGeneration, SourceBirth) : null;
    }

    private sealed record MoveRecord(string Id, RhiDataMode To, RootRecord[] Roots, bool DeleteOld, MoveState State);

    private static readonly JsonSerializerOptions JsonOptions = new() { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    private void Save(MoveRecord record)
    {
        AtomicFile.WriteStoreFile(RecordPath, JsonSerializer.SerializeToUtf8Bytes(record, JsonOptions));
        AtomicFile.FsyncDirectory(_appFolder);
    }

    private static MoveRecord? Load(string path)
    {
        try
        {
            var record = JsonSerializer.Deserialize<MoveRecord>(File.ReadAllBytes(path), JsonOptions);
            return record is { Id: { } id, Roots.Length: 4 } && IdPattern.IsMatch(id) && Enum.IsDefined(record.To) && Enum.IsDefined(record.State)
                   && record.Roots.All(root => root is not null) ? record : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLog.Warn("data-location", $"Could not read {path}", ex);
            return null;
        }
    }

    private static string OwnMarker(string id) => OwnMarkerPrefix + id;

    private static bool CarriesOwnMarker(string folder, string id) => File.Exists(Path.Combine(folder, OwnMarker(id)));

    // ---- the move --------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Moves RHI's data to <paramref name="to"/>. <paramref name="deleteOld"/> deletes the old folders after the next successful
    /// start. <paramref name="existing"/>: what to do with data already at the destination. <paramref name="step"/> runs at each
    /// step ("copied", "switching" after each swap, "committed"); tests stop there.
    /// </summary>
    public DataMoveResult Move(RhiDataMode to, bool deleteOld, DataMoveExisting existing = DataMoveExisting.CopyOver,
        IProgress<(int Done, int Total, string File)>? progress = null, CancellationToken cancellationToken = default, Action<string>? step = null)
    {
        if (Refusal(to) is { } refused) return refused;
        if (Current == to) return new DataMoveResult(DataMoveProblem.AlreadyThere);
        if (File.Exists(RecordPath)) return new DataMoveResult(DataMoveProblem.Unfinished);
        var plan = Plan(to);
        foreach (var target in plan.Targets.Append(_appFolder))
            if (WriteProblem(target) is { } notWritable) return new DataMoveResult(DataMoveProblem.NotWritable, notWritable);
        if (!plan.EnoughSpace(existing)) return new DataMoveResult(DataMoveProblem.NotEnoughSpace, $"{plan.Bytes} > {plan.FreeBytes}");

        var useExisting = existing == DataMoveExisting.UseExisting && plan.TargetHasData;
        deleteOld &= !useExisting; // council r1 (blocker 1): switching without copying keeps the old folders, the only copy
        var id = DateTime.UtcNow.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N")[..8];
        var roots = new RootRecord[plan.Targets.Count];
        for (var i = 0; i < roots.Length; i++)
        {
            var source = FolderOps.Fingerprint(plan.Sources[i]);
            roots[i] = new RootRecord(Directory.Exists(plan.Targets[i]), !useExisting, source?.Device, source?.Inode,
                source?.Generation, source?.BirthNanoseconds);
        }
        var record = new MoveRecord(id, to, roots, deleteOld, MoveState.Copying);
        Save(record); // before anything changes
        try
        {
            if (!useExisting)
            {
                var done = 0;
                for (var i = 0; i < plan.Sources.Count; i++)
                {
                    // Rule 1: the result is built beside the destination: its own files first, then the current ones over them.
                    var incoming = plan.Targets[i] + Incoming + id;
                    Directory.CreateDirectory(incoming);
                    File.WriteAllText(Path.Combine(incoming, OwnMarker(id)), id);
                    var expected = new Dictionary<string, string>(StringComparer.Ordinal);
                    if (HasData(plan.Targets[i]))
                        foreach (var (file, sha) in CopyTree(plan.Targets[i], incoming, ref done, int.MaxValue, null, cancellationToken)) expected[file] = sha;
                    if (Directory.Exists(plan.Sources[i]))
                        foreach (var (file, sha) in CopyTree(plan.Sources[i], incoming, ref done, plan.Files, progress, cancellationToken)) expected[file] = sha;
                    if (Verify(incoming, expected) is { } mismatch) throw new IOException(mismatch);
                }
            }
            step?.Invoke("copied");
            if (Refusal(to) is { } late) // asked again right before the switch
            {
                Abandon(record);
                return late;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            AppLog.Warn("data-location", $"Copying RHI's data to the {to} folders failed; nothing was switched", ex);
            Abandon(record);
            if (ex is OperationCanceledException) throw;
            return new DataMoveResult(DataMoveProblem.CopyFailed, ex.Message);
        }

        // The switch: each built folder is swapped in (an atomic exchange where one was there, a rename where none was),
        // the parents are synced, the swapped-in folders checked, then portable.mode is written or removed (the commit).
        Save(record with { State = MoveState.Switching });
        try
        {
            if (!useExisting) SwapIn(plan, roots, id, step);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("data-location", "Swapping RHI's data in failed before the switch; putting both sides back", ex);
            FinishAtStartup(_appFolder); // portable.mode was not touched: the undo of an unfinished move
            return new DataMoveResult(DataMoveProblem.CopyFailed, ex.Message);
        }
        if (to == RhiDataMode.SelfContained)

        {
            var temp = Marker + ".tmp";
            File.WriteAllText(temp, RhiDataLocation.MarkerText);
            File.Move(temp, Marker, overwrite: true);
        }
        else File.Delete(Marker);
        AtomicFile.FsyncDirectory(_appFolder);
        step?.Invoke("committed");
        Save(record with { State = MoveState.Committed });
        AppLog.Warn("data-location", $"RHI's data moved to the {to} folders ({plan.Files} files, {plan.Bytes} bytes{(useExisting ? ", using the data there" : "")})");
        return new DataMoveResult(DataMoveProblem.None);
    }

    // Each built folder in: an atomic exchange where a folder was, a rename where none was; then the parents are synced
    // and every swapped-in folder checked (it carries this move's marker) before anything switches.
    private static void SwapIn(DataMovePlan plan, RootRecord[] roots, string id, Action<string>? step)
    {
        for (var i = 0; i < plan.Targets.Count; i++)
        {
            var incoming = plan.Targets[i] + Incoming + id;
            if (roots[i].DestinationExisted) FolderOps.Exchange(incoming, plan.Targets[i]);
            else Directory.Move(incoming, plan.Targets[i]);
            AtomicFile.FsyncDirectory(Path.GetDirectoryName(plan.Targets[i])!);
            step?.Invoke("switching");
        }
        for (var i = 0; i < plan.Targets.Count; i++)
            if (!CarriesOwnMarker(plan.Targets[i], id))
                throw new IOException($"{plan.Targets[i]} is not the copy this move built; not switching");
    }

    /// <summary>The refusals asked before the copy and again right before the switch (rule 3).</summary>
    private DataMoveResult? Refusal(RhiDataMode to)
    {
        if (_gameRunning()) return new DataMoveResult(DataMoveProblem.GameRunning);
        foreach (var mode in new[] { to, Other(to) })
            if (OtherInstance(Path.Combine(FoldersOf(mode)[1], "instances")) is { } other)
                return new DataMoveResult(DataMoveProblem.OtherRhiRunning, other);
        foreach (var root in FoldersOf(to).Concat(FoldersOf(Other(to))).Append(RhiDataLocation.PortableRootFor(_appFolder)))
            if (FolderOps.FirstDirectoryLink(root) is { } link) return new DataMoveResult(DataMoveProblem.DirectoryLink, link);
        return null;
    }

    // Another live RHI registered in this instances folder (its instance file is locked while it runs).
    private string? OtherInstance(string instances)
    {
        if (!Directory.Exists(instances)) return null;
        foreach (var path in Directory.EnumerateFiles(instances, "*.instance"))
        {
            if (_ownInstance is not null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(_ownInstance), StringComparison.Ordinal)) continue;
            try { using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
            catch (FileNotFoundException) { }
            catch (IOException) { return path; }
            catch (UnauthorizedAccessException) { return path; }
        }
        return null;
    }

    // An unfinished move's own incoming folders go; nothing else is touched.
    private void Abandon(MoveRecord record)
    {
        foreach (var target in FoldersOf(record.To))
        {
            var incoming = target + Incoming + record.Id;
            if (CarriesOwnMarker(incoming, record.Id)) FolderOps.TryDeleteTree(incoming, "data-location");
        }
        File.Delete(RecordPath);
    }

    /// <summary>
    /// First thing at start-up: an unfinished move (portable.mode never switched) is undone by its record. Swapped-in copies
    /// are swapped back, a copy renamed where nothing was is removed, and its own incoming folders go. Each acts only on
    /// a folder carrying the move's own marker file. A finished move waits for <see cref="CompleteAfterSuccessfulStart"/>.
    /// Never throws.
    /// </summary>
    public static void FinishAtStartup(string? appFolder)
    {
        if (appFolder is null) return;
        var mover = new RhiDataMover(appFolder, () => false);
        try
        {
            if (!File.Exists(mover.RecordPath)) return;
            if (Load(mover.RecordPath) is not { } record)
            {
                AppLog.Warn("data-location", $"{mover.RecordPath} cannot be read; it is left as it is and nothing is done with it");
                return;
            }
            if (mover.Current == record.To) return; // committed: finished after a successful start
            var targets = mover.FoldersOf(record.To);
            for (var i = 0; i < targets.Count; i++)
            {
                var incoming = targets[i] + Incoming + record.Id;
                if (CarriesOwnMarker(targets[i], record.Id))
                {
                    if (record.Roots[i].DestinationExisted && Directory.Exists(incoming) && !CarriesOwnMarker(incoming, record.Id))
                    {
                        FolderOps.Exchange(incoming, targets[i]); // the original back in its place
                        AtomicFile.FsyncDirectory(Path.GetDirectoryName(targets[i])!);
                    }
                    else if (!record.Roots[i].DestinationExisted)
                    {
                        FolderOps.TryDeleteTree(targets[i], "data-location"); // nothing was there: this is the move's copy
                        continue;
                    }
                }
                if (CarriesOwnMarker(incoming, record.Id)) FolderOps.TryDeleteTree(incoming, "data-location");
            }
            File.Delete(mover.RecordPath);
            AppLog.Warn("data-location", $"A data move did not finish; RHI stays on the {Other(record.To)} folders, both sides as they were");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            AppLog.Warn("data-location", "Could not finish undoing an unfinished data move; it is tried again at the next start", ex);
        }
    }

    /// <summary>
    /// After a successful start in the new place (the library loaded): this move's own folders go (the destination's
    /// previous contents, swapped out at the commit; every file of them that was not copied over is in the new folder), and,
    /// when the user chose it, the old folders, each only if it is still the folder recorded before the copy (device, inode,
    /// generation, birth time: <see cref="FolderFingerprint.IsStill"/>). The marker files go from the swapped-in folders. <paramref name="keepOld"/> (council r1, blocker 2): something
    /// in the new place still names a file in the old one (a pre-Tune copy that could not be verified), so the old folders
    /// stay whatever the user chose. Never throws.
    /// </summary>
    public static void CompleteAfterSuccessfulStart(string? appFolder, bool keepOld = false)
    {
        if (appFolder is null) return;
        var mover = new RhiDataMover(appFolder, () => false);
        try
        {
            if (!File.Exists(mover.RecordPath) || Load(mover.RecordPath) is not { } record || mover.Current != record.To) return;
            var targets = mover.FoldersOf(record.To);
            var sources = mover.FoldersOf(Other(record.To));
            if (keepOld && record.DeleteOld) AppLog.Warn("data-location", "Kept the old folders: a pre-Tune copy in them could not be verified in the new place");
            if (keepOld) record = record with { DeleteOld = false };
            for (var i = 0; i < targets.Count; i++)
            {
                var incoming = targets[i] + Incoming + record.Id;
                if (Directory.Exists(incoming) && new DirectoryInfo(incoming).LinkTarget is null) FolderOps.TryDeleteTree(incoming, "data-location");
                File.Delete(Path.Combine(targets[i], OwnMarker(record.Id)));
                if (!record.DeleteOld) continue;
                if (!record.Roots[i].Copied) // council r1 (blocker 1): nothing was copied from it, so it is the only copy
                {
                    AppLog.Warn("data-location", $"Kept {sources[i]}: the move used the data already there, so nothing was copied from it");
                    continue;
                }
                if (FolderOps.Fingerprint(sources[i]) is not { } now) continue; // already gone
                if (record.Roots[i].Source is not { } recorded || !recorded.IsStill(now) || new DirectoryInfo(sources[i]).LinkTarget is not null)
                {
                    AppLog.Warn("data-location", $"Kept {sources[i]}: it cannot be shown to be the folder the move copied (device, inode, generation or birth time changed, or not reported)");
                    continue;
                }
                FolderOps.TryDeleteTree(sources[i], "data-location");
            }
            var portableRoot = RhiDataLocation.PortableRootFor(appFolder);
            if (record.DeleteOld && record.Roots.All(root => root.Copied) && record.To == RhiDataMode.UserFolders && Directory.Exists(portableRoot) && !Directory.EnumerateFileSystemEntries(portableRoot).Any())
                Directory.Delete(portableRoot);
            File.Delete(mover.RecordPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            AppLog.Warn("data-location", "Could not finish tidying up after a data move", ex);
        }
    }

    // ---- copying -----------------------------------------------------------------------------------------------------------

    // Each file through the verified copy (read once, hashed, written durably and read back); links as links (folder links
    // are refused before). Returns relative path → SHA-256, or "link:" + target.
    private static Dictionary<string, string> CopyTree(string source, string target, ref int done, int total,
        IProgress<(int, int, string)>? progress, CancellationToken cancellationToken)
    {
        var copied = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var directory in SafeFileEnumeration.Directories(source))
            Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, directory)));
        foreach (var file in DataFiles(source))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(source, file);
            if (Path.GetFileName(relative).StartsWith(OwnMarkerPrefix, StringComparison.Ordinal)) continue;
            var destination = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            if (new FileInfo(file).LinkTarget is { } link)
            {
                if (File.Exists(destination) || new FileInfo(destination).LinkTarget is not null) File.Delete(destination);
                File.CreateSymbolicLink(destination, link);
                copied[relative] = "link:" + link;
            }
            else
            {
                if (new FileInfo(destination).LinkTarget is not null) File.Delete(destination);
                copied[relative] = AtomicFile.Copy(file, destination, overwrite: true);
                File.SetUnixFileMode(destination, File.GetUnixFileMode(file)); // the token files stay 0600
            }
            progress?.Report((++done, total, relative));
        }
        return copied;
    }

    // Every copied file has the content it was copied with (SHA-256), every link the same target.
    private static string? Verify(string copy, IReadOnlyDictionary<string, string> copied)
    {
        foreach (var (relative, expected) in copied)
        {
            var path = Path.Combine(copy, relative);
            if (expected.StartsWith("link:", StringComparison.Ordinal))
            {
                if (new FileInfo(path).LinkTarget != expected["link:".Length..]) return $"{relative}: the link was not copied as it was";
            }
            else if (!File.Exists(path) || !FileHash.HexEquals(FileHash.Sha256Hex(path), expected)) return $"{relative} was not copied as it was";
        }
        return null;
    }

    /// <summary>
    /// The files that are RHI's data: not the running instance files and start-up lock (held by RHI while it runs), the
    /// hand-off socket or temporary files.
    /// </summary>
    internal static IEnumerable<string> DataFiles(string root)
        => SafeFileEnumeration.Files(root).Where(file => // #64: never walks into a folder link
        {
            var name = Path.GetFileName(file);
            if (name.EndsWith(".tmp", StringComparison.Ordinal) || name.EndsWith(".sock", StringComparison.Ordinal)) return false;
            var folder = Path.GetFileName(Path.GetDirectoryName(file));
            if (folder == "instances" && (name.EndsWith(".instance", StringComparison.Ordinal) || name == "startup.lock")) return false;
            try { return (File.GetAttributes(file) & FileAttributes.Device) == 0; }
            catch (IOException) { return false; }
        });

    // Probed in the nearest folder that exists (nothing is created by asking).
    private static string? WriteProblem(string folder)
    {
        while (!Directory.Exists(folder) && Path.GetDirectoryName(folder) is { } parent) folder = parent;
        var probe = Path.Combine(folder, $".rhi-write-test-{Guid.NewGuid():N}");
        try
        {
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"{folder}: {ex.Message}";
        }
    }

    private static long FreeBytes(string target)
    {
        try
        {
            var existing = target;
            while (!Directory.Exists(existing) && Path.GetDirectoryName(existing) is { } parent) existing = parent;
            return new DriveInfo(existing).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return -1;
        }
    }
}
