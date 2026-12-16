using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Persistence;
using RHI.Platform.Linux.Settings;

namespace RHI.Platform.Linux.Deployment;

public sealed class LinuxDeploymentRecordStore
{
    private readonly string _path;

    // #375 (upstream 2.9.5 RhiInstallManifest.Update: a lock around every read-modify-write of the file). Two locks, taken
    // in this order: every store of this ledger file in the process shares one monitor (the app, Update All, DLSS
    // defaults and the Addon Manager each make a store), and every change also holds an flock on the sidecar
    // <see cref="LockFilePath"/>, because two RHI windows on one profile are two processes (InstanceHandoff). Under both,
    // a change reads the file as it is now (never the cache), so no store saves over a record another one wrote.
    private readonly string _fullPath;
    private static readonly ConcurrentDictionary<string, LedgerGate> GatesByPath = new(StringComparer.Ordinal);

    /// <summary>This ledger's gate for the current process (a test's <see cref="ProcessForTesting"/> stands for another one).</summary>
    private LedgerGate Gate => GatesByPath.GetOrAdd(ProcessForTesting.Value is { } process ? process + "|" + _fullPath : _fullPath, _ => new LedgerGate());

    /// <summary>The monitor of one ledger file in one process, and that process's hold on its flock (re-entrant).</summary>
    private sealed class LedgerGate
    {
        public FileStream? Held;
        public int Depth;
    }

    /// <summary>The sidecar a change holds an flock on (beside the ledger, so every process opening this ledger uses it).</summary>
    internal string LockFilePath => _fullPath + ".lock";

    /// <summary>How long a change waits for another process's hold on the ledger before it gives up.</summary>
    internal TimeSpan LockTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>A change waited <see cref="LockTimeout"/> for another RHI to finish with the ledger (PT-BR presentation pair).</summary>
    public const string LedgerBusyMessage = "Another RHI window kept RHI's install records busy for too long. Nothing was changed; try again.";

    /// <summary>
    /// Test seam: stores used in a flow with another value lock as another process's would (a crash test's parked thread
    /// stands for the process that died; the next start's recovery must not wait for its monitor). The flock is real.
    /// </summary>
    internal static readonly AsyncLocal<string?> ProcessForTesting = new();

    /// <summary>
    /// Test seam: what the kernel does to a process that dies — its flock on every ledger goes. Call on the dying flow (a
    /// crash seam); that flow's monitors stay held by its parked thread, as nothing of the dead process runs again.
    /// </summary>
    internal static void ReleaseFileLocksAsIfCrashed()
    {
        var prefix = ProcessForTesting.Value is { } process ? process + "|" : null;
        foreach (var (key, gate) in GatesByPath)
        {
            if (prefix is null ? key.Contains('|') : !key.StartsWith(prefix, StringComparison.Ordinal)) continue;
            gate.Held?.Dispose();
            gate.Held = null;
        }
    }

    /// <summary>Runs one read-modify-write under both locks, the ledger read fresh from the file.</summary>
    private T Change<T>(Func<T> change)
    {
        RemovalDryRun.ThrowIfActive("a change to RHI's install records"); // S10: nothing changes under a dry run
        var gate = Gate;
        lock (gate)
        {
            TakeFileLock(gate);
            try
            {
                _cached = null; // another process may have written it: the change starts from the file
                _cachedStamp = null;
                return change();
            }
            finally
            {
                ReleaseFileLock(gate);
            }
        }
    }

    private void Change(Action change) => Change(() => { change(); return 0; });

    /// <summary>Both locks for a staged write (<see cref="StagedFileCommit"/>, synchronous: taken and released on one thread).</summary>
    private IDisposable HoldForStagedWrite()
    {
        var gate = Gate;
        Monitor.Enter(gate);
        try
        {
            TakeFileLock(gate);
        }
        catch
        {
            Monitor.Exit(gate);
            throw;
        }
        return new StagedHold(this, gate);
    }

    private sealed class StagedHold(LinuxDeploymentRecordStore store, LedgerGate gate) : IDisposable
    {
        private bool _released;

        public void Dispose()
        {
            if (_released) return;
            _released = true;
            try { store.ReleaseFileLock(gate); }
            finally { Monitor.Exit(gate); }
        }
    }

    // Under the gate's monitor. The flock is per open file, so a second open fails even in this process (the other
    // identity of a test); a nested change of this flow only counts.
    private void TakeFileLock(LedgerGate gate)
    {
        if (gate.Depth++ > 0 && gate.Held is not null) return;
        try
        {
            gate.Held = OpenFileLock(LockFilePath, LockTimeout);
        }
        catch
        {
            gate.Depth--;
            throw;
        }
    }

    private void ReleaseFileLock(LedgerGate gate)
    {
        if (--gate.Depth > 0) return;
        gate.Held?.Dispose();
        gate.Held = null;
    }

    private static FileStream OpenFileLock(string path, TimeSpan timeout)
    {
        AtomicFile.CreateDirectoryDurable(Path.GetDirectoryName(path)!);
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try
            {
                // FileShare.None is an exclusive flock on Linux (.NET), held until the stream closes or the process dies.
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (waited.Elapsed < timeout)
            {
                Thread.Sleep(20);
            }
            catch (IOException ex)
            {
                throw new IOException(LedgerBusyMessage, ex);
            }
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new SafeManagedComponentKindConverter() }
    };

    // Same converters and naming as the ledger, without indentation: Clone runs on every lookup (#118).
    private static readonly JsonSerializerOptions CloneOptions = new(JsonOptions) { WriteIndented = false };

    // Read cache keyed on the file's (mtime, length). The UI evaluates dozens of record lookups
    // per selection change; without this every lookup re-read and re-parsed the file.
    // Cached instances are private: reads hand out deep copies and writes cache a copy, so a
    // caller that mutates a record and then fails to save cannot poison the next save.
    private List<LinuxDeploymentRecord>? _cached;
    // #375: with the process-wide count of landed writes (LandedWritesByPath): another store's save of the same length in
    // the same file-time tick (the kernel's coarse clock) leaves (mtime, length) as it was.
    private (DateTime Mtime, long Length, long Writes)? _cachedStamp;

    // Set when the on-disk file exists but cannot be parsed. While set, the store refuses to
    // save: silently replacing a corrupt ledger with a near-empty one orphans every game's
    // original-file backups and registry overrides at once.
    private string? _corruptQuarantinePath;

    public LinuxDeploymentRecordStore(string? path = null)
    {
        _path = path ?? Path.Combine(LinuxPaths.RhiData, "deployments.json");
        _fullPath = Path.GetFullPath(_path);
    }

    /// <summary>Non-null when the ledger on disk is unreadable; points at the quarantined copy.</summary>
    public string? CorruptLedgerPath
    {
        get { lock (Gate) { ReadUnsafe(); return _corruptQuarantinePath; } }
    }

    /// <summary>Test seam: number of record lookups served (Find, FindAll, All).</summary>
    internal int LookupsForTesting { get; private set; }

    public LinuxDeploymentRecord? Find(DetectedGame game, ManagedComponentKind component)
    {
        lock (Gate)
        {
            LookupsForTesting++;
            var record = ForGame(ReadUnsafe(), game).FirstOrDefault(r => r.Component == component);
            return record is null ? null : Clone(record);
        }
    }

    public IReadOnlyList<LinuxDeploymentRecord> FindAll(DetectedGame game)
    {
        lock (Gate)
        {
            LookupsForTesting++;
            return ForGame(ReadUnsafe(), game).Select(Clone).ToArray();
        }
    }

    /// <summary>Copies of every record in the ledger (all games): crash recovery and relocation repair.</summary>
    public IReadOnlyList<LinuxDeploymentRecord> All()
    {
        lock (Gate)
        {
            LookupsForTesting++;
            return ReadUnsafe().Where(r => !RemovalDryRun.IsHidden(r.GameKey, r.Component)).Select(Clone).ToArray();
        }
    }

    /// <summary>
    /// Re-keys records written under a key an older build used for a game (Heroic games were keyed by
    /// install path) to the game's current, relocation-tolerant key, so they keep matching after the
    /// game is moved. Run after each library scan. A component that already has a record under the
    /// current key keeps both untouched. Returns the number of records migrated (Refs #38).
    /// </summary>
    public int MigrateGameKeys(IEnumerable<DetectedGame> games)
    {
        ArgumentNullException.ThrowIfNull(games);
        return Change(() =>
        {
            // Copy: ReadUnsafe hands out the private cache, which must never be mutated in place.
            var records = new List<LinuxDeploymentRecord>(ReadUnsafe());
            if (_corruptQuarantinePath is not null) return 0;
            var migrated = 0;
            foreach (var game in games)
            {
                var legacy = GameRecordIdentity.LegacyKeys(game);
                if (legacy.Count == 0) continue;
                var key = GameKey(game);
                for (var i = 0; i < records.Count; i++)
                {
                    var record = records[i];
                    if (!legacy.Contains(record.GameKey, StringComparer.Ordinal)) continue;
                    if (records.Any(r => r.GameKey == key && r.Component == record.Component)) continue;
                    var copy = Clone(record);
                    copy.GameKey = key;
                    records[i] = copy;
                    migrated++;
                }
            }
            if (migrated > 0) SaveUnsafe(records);
            return migrated;
        });
    }

    /// <summary>
    /// Prepares the relocation repair's ledger change for <see cref="StagedFileCommit"/> (written
    /// together with the game's other stores): <paramref name="remove"/> is matched by key,
    /// component and binary directory. Writes nothing; call <see cref="InvalidateCache"/> after the
    /// commit. Throws when the ledger is unreadable or changes while it is read.
    /// </summary>
    internal StagedFileWrite StageReplace(IReadOnlyList<LinuxDeploymentRecord> remove, IReadOnlyList<LinuxDeploymentRecord> add)
    {
        return Change(() =>
        {
            var before = File.Exists(_path) ? File.ReadAllBytes(_path) : null;
            var records = new List<LinuxDeploymentRecord>(ReadUnsafe());
            EnsureWritable();
            // Written by the caller's commit, outside SaveUnsafe: counted as landing now (the conservative side, #204).
            CountLandedWrite();
            var after = File.Exists(_path) ? File.ReadAllBytes(_path) : null;
            if (!(before ?? []).AsSpan().SequenceEqual(after ?? []) || (before is null) != (after is null))
                throw new IOException($"{_path} changed while it was being read. Nothing was changed; try again.");
            records.RemoveAll(r => remove.Any(x => x.GameKey == r.GameKey && x.Component == r.Component
                                                   && string.Equals(x.BinaryDirectory, r.BinaryDirectory, StringComparison.Ordinal)));
            records.AddRange(add.Select(Clone));
            return new StagedFileWrite(_fullPath, before, JsonSerializer.SerializeToUtf8Bytes(records, JsonOptions), HoldForStagedWrite);
        });
    }

    /// <summary>Drops the read cache (the file was rewritten outside <see cref="SaveUnsafe"/>), this store's and every other's (#375).</summary>
    internal void InvalidateCache()
    {
        lock (Gate)
        {
            CountLandedWrite();
            _cached = null;
            _cachedStamp = null;
        }
    }

    // Records under the current key first, so a legacy duplicate (left by a failed migration) never wins.
    // S10: a component a removal dry run already passed is hidden (RemovalDryRun.IsHidden), as its real removal would take it.
    private static IEnumerable<LinuxDeploymentRecord> ForGame(IReadOnlyList<LinuxDeploymentRecord> records, DetectedGame game)
    {
        var key = GameKey(game);
        var current = records.Where(r => r.GameKey == key).ToList();
        var legacy = GameRecordIdentity.LegacyKeys(game);
        var all = legacy.Count == 0 ? current : current.Concat(records.Where(r => legacy.Contains(r.GameKey, StringComparer.Ordinal)
                                                                                  && current.All(c => c.Component != r.Component)));
        return RemovalDryRun.IsActive ? all.Where(r => !RemovalDryRun.IsHidden(key, r.Component)) : all;
    }

    public void Upsert(LinuxDeploymentRecord record)
    {
        Change(() =>
        {
            var records = new List<LinuxDeploymentRecord>(ReadUnsafe());
            EnsureWritable();
            var index = records.FindIndex(r => r.GameKey == record.GameKey && r.Component == record.Component);
            var copy = Clone(record);
            copy.SavedAtUtc = DateTime.UtcNow;
            KeepInstallId(copy, index >= 0 ? records[index] : null);
            if (index >= 0) records[index] = copy; else records.Add(copy);
            SaveUnsafe(records);
        });
    }

    /// <summary>
    /// Puts <paramref name="operationId"/> under <see cref="LinuxDeploymentRecovery.RemovalOperationIdMetadataKey"/> on
    /// every record <see cref="Remove"/> would remove for this game and component (the removal's commit probe: the
    /// removal is committed once no record carries it). Leaves <see cref="LinuxDeploymentRecord.SavedAtUtc"/> as it is:
    /// nothing was installed, so the Wine recovery's "later record" check must not see one. Returns how many records
    /// were stamped (0 = nothing to remove; the ledger is not written). Throws while the ledger is unreadable.
    /// </summary>
    public int StampRemoval(DetectedGame game, ManagedComponentKind component, string operationId)
    {
        ArgumentException.ThrowIfNullOrEmpty(operationId);
        return Change(() =>
        {
            var records = new List<LinuxDeploymentRecord>(ReadUnsafe());
            EnsureWritable();
            var stamped = 0;
            for (var i = 0; i < records.Count; i++)
            {
                if (!GameRecordIdentity.Matches(records[i].GameKey, game) || records[i].Component != component) continue;
                var copy = Clone(records[i]);
                copy.Metadata[LinuxDeploymentRecovery.RemovalOperationIdMetadataKey] = operationId;
                records[i] = copy;
                stamped++;
            }
            if (stamped > 0) SaveUnsafe(records);
            return stamped;
        });
    }

    /// <summary>
    /// Saves several record changes in one ledger write (all or nothing): each of <paramref name="upserts"/> replaces the
    /// record with its key and component (stamped like <see cref="Upsert"/>), each of <paramref name="removals"/> goes as
    /// <see cref="Remove"/> would take it. For operations that change two components' records at their commit point
    /// (ShortFuse renames ReShade's payload), so a crash can never leave one saved and the other not.
    /// </summary>
    public void Commit(IEnumerable<LinuxDeploymentRecord> upserts, IEnumerable<(DetectedGame Game, ManagedComponentKind Component)>? removals = null)
    {
        Change(() =>
        {
            var records = new List<LinuxDeploymentRecord>(ReadUnsafe());
            EnsureWritable();
            foreach (var (game, component) in removals ?? [])
                records.RemoveAll(r => GameRecordIdentity.Matches(r.GameKey, game) && r.Component == component);
            var now = DateTime.UtcNow;
            foreach (var record in upserts)
            {
                var copy = Clone(record);
                copy.SavedAtUtc = now;
                var index = records.FindIndex(r => r.GameKey == record.GameKey && r.Component == record.Component);
                KeepInstallId(copy, index >= 0 ? records[index] : null);
                if (index >= 0) records[index] = copy; else records.Add(copy);
            }
            SaveUnsafe(records);
        });
    }

    /// <summary>
    /// Replaces every record of <paramref name="component"/> (all games) with <paramref name="records"/> in one ledger
    /// write, each stamped like <see cref="Upsert"/>: the Addon Manager's import of the copy an older build changed (#168).
    /// </summary>
    internal void ReplaceComponent(ManagedComponentKind component, IEnumerable<LinuxDeploymentRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        Change(() =>
        {
            var all = new List<LinuxDeploymentRecord>(ReadUnsafe());
            EnsureWritable();
            all.RemoveAll(r => r.Component == component);
            var now = DateTime.UtcNow;
            foreach (var record in records)
            {
                if (record.Component != component) throw new ArgumentException($"Record of {record.Component}, not {component}.", nameof(records));
                var copy = Clone(record);
                copy.SavedAtUtc = now;
                all.Add(copy);
            }
            SaveUnsafe(all);
        });
    }

    public void Remove(DetectedGame game, ManagedComponentKind component)
    {
        Change(() =>
        {
            var records = new List<LinuxDeploymentRecord>(ReadUnsafe());
            EnsureWritable();
            records.RemoveAll(r => GameRecordIdentity.Matches(r.GameKey, game) && r.Component == component);
            SaveUnsafe(records);
        });
    }

    /// <summary>
    /// Sol r1 S5: a saved record keeps the install identity of the record it replaces (an update builds a new record), and a
    /// record with none gets one. A removal takes the identity with it.
    /// </summary>
    /// <summary>
    /// A record's install identity: the one it replaces keeps its own (an update, a repair), a record that brings one keeps
    /// it, a new record written inside <see cref="NewInstallsCarry"/> for its game takes that one (a Tune step's, chosen
    /// before it ran: Sol r2 S9), and any other new record gets a new one.
    /// </summary>
    private static void KeepInstallId(LinuxDeploymentRecord copy, LinuxDeploymentRecord? replaced)
    {
        if (replaced?.InstallId is { Length: > 0 } kept) copy.InstallId = kept;
        else if (!string.IsNullOrEmpty(copy.InstallId)) { }
        else if (NewInstallIdentity.Value is { } scope && string.Equals(scope.GameKey, copy.GameKey, StringComparison.Ordinal)) copy.InstallId = scope.Id;
        else copy.InstallId = Guid.NewGuid().ToString("N");
    }

    private static readonly AsyncLocal<(string GameKey, string Id)?> NewInstallIdentity = new();

    /// <summary>
    /// Every new record of <paramref name="game"/> written in this flow until the scope ends carries
    /// <paramref name="installId"/> (a component and what it brings, e.g. ReShade under an add-on). Records that replace
    /// one keep their own. Tune names its step's records this way, so it never needs to guess what its step installed.
    /// </summary>
    public static IDisposable NewInstallsCarry(DetectedGame game, string installId)
    {
        var outer = NewInstallIdentity.Value;
        NewInstallIdentity.Value = (GameKey(game), installId);
        return new IdentityScope(outer);
    }

    private sealed class IdentityScope((string GameKey, string Id)? outer) : IDisposable
    {
        public void Dispose() => NewInstallIdentity.Value = outer;
    }

    /// <summary>Deep copy, including files, directories, Wine overrides and metadata.</summary>
    public static LinuxDeploymentRecord Clone(LinuxDeploymentRecord record)
    {
        var copy = JsonSerializer.Deserialize<LinuxDeploymentRecord>(
            JsonSerializer.SerializeToUtf8Bytes(record, CloneOptions), CloneOptions)!;
        copy.Metadata = record.Metadata is null
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(record.Metadata, StringComparer.OrdinalIgnoreCase);
        return copy;
    }

    /// <summary>The game's relocation-tolerant key (<see cref="GameRecordIdentity.Key"/>).</summary>
    public static string GameKey(DetectedGame game) => GameRecordIdentity.Key(game);

    /// <summary>The sidecar <see cref="TryHoldGame"/> locks for one game (a short hash of its key).</summary>
    internal string GameLockPath(DetectedGame game, string purpose)
    {
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(GameKey(game))));
        return Path.Combine(Path.GetDirectoryName(_fullPath)!, "game-locks", $"{purpose}-{key[..20].ToLowerInvariant()}.lock");
    }

    /// <summary>
    /// r2 S5: an exclusive hold on one game's <paramref name="purpose"/> across RHI windows and the CLI: an flock on a
    /// sidecar in <c>game-locks</c> beside this ledger (every process using these records opens the same file), held until
    /// disposed or the process dies. Null when another holder has it now; never waits. Other I/O failures throw.
    /// </summary>
    public IDisposable? TryHoldGame(DetectedGame game, string purpose)
    {
        var path = GameLockPath(game, purpose);
        AtomicFile.CreateDirectoryDurable(Path.GetDirectoryName(path)!);
        try
        {
            // FileShare.None is an exclusive flock (LOCK_NB) on Linux (.NET); a second open fails in this process too.
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex) when (ex.HResult == (OperatingSystem.IsWindows() ? unchecked((int)0x80070020) : 11)) // EWOULDBLOCK
        {
            return null;
        }
    }

    private void EnsureWritable()
    {
        if (_corruptQuarantinePath is not null)
            throw new InvalidOperationException(
                $"The RHI deployment ledger at {_path} is unreadable and was copied to {_corruptQuarantinePath}. " +
                "Repair or remove it before installing or removing components, otherwise existing backups would be orphaned.");
    }

    /// <summary>
    /// The parsed ledger, re-read only when the file's (mtime, length) changed. The returned list is the
    /// private cache itself: callers under the lock read it (and clone what they hand out) or copy it
    /// before changing it; it is never mutated in place (#32).
    /// </summary>
    private IReadOnlyList<LinuxDeploymentRecord> ReadUnsafe()
    {
        if (!File.Exists(_path))
        {
            _cached = null;
            _cachedStamp = null;
            _corruptQuarantinePath = null;
            return [];
        }

        var info = new FileInfo(_path);
        var stamp = (info.LastWriteTimeUtc, info.Length, LandedWrites);
        if (_cached is not null && _cachedStamp == stamp)
            return _cached;

        try
        {
            var records = Parse(File.ReadAllText(_path));
            _cached = records;
            _cachedStamp = stamp;
            _corruptQuarantinePath = null;
            return records;
        }
        catch
        {
            _cached = null;
            _cachedStamp = null;
            // S13 (#341): a removal dry run reads it as unreadable (nothing listed) without copying it aside or remembering
            // that it did not: the next read outside the dry run quarantines it as always (the dry run's writes are stopped).
            if (!RemovalDryRun.IsActive) _corruptQuarantinePath ??= Quarantine();
            return [];
        }
    }

    private static List<LinuxDeploymentRecord> Parse(string json)
    {
        var records = JsonSerializer.Deserialize<List<LinuxDeploymentRecord>>(json, JsonOptions) ?? [];
        records.RemoveAll(record => record.Component == ManagedComponentKind.Unknown);
        foreach (var record in records)
        {
            record.Metadata = record.Metadata is null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : JsonStoreMaps.CaseInsensitive(record.Metadata);
        }
        return records;
    }

    /// <summary>
    /// The ledger as the FILE holds it now, read past the cache and without touching it (#204: after a save that failed,
    /// the commit decision must see a write that landed even when the save threw before the store took it in — a failed
    /// directory fsync). Empty when there is no file; null when it cannot be read (permission, I/O error) or parsed.
    /// Never throws.
    /// </summary>
    internal IReadOnlyList<LinuxDeploymentRecord>? ReadFileFresh()
    {
        byte[] bytes;
        try
        {
            if (!File.Exists(_path)) return [];
            bytes = File.ReadAllBytes(_path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        try
        {
            // Decoded as File.ReadAllText does (byte-order marks honoured), as the cached read sees it.
            using var reader = new StreamReader(new MemoryStream(bytes), detectEncodingFromByteOrderMarks: true);
            return Parse(reader.ReadToEnd());
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    // Per ledger file (full path), for every store of this process: how many writes of it reached the rename.
    private static readonly ConcurrentDictionary<string, long> LandedWritesByPath = new(StringComparer.Ordinal);

    /// <summary>
    /// How many writes of this ledger file, by any store of this process, have been renamed into place (#204, review w8
    /// finding 1). Only this process writes an operation's id into the ledger, so while this count has not moved since an
    /// operation began, no write of that operation can be in the file — whatever made the file unreadable (damage,
    /// permission, an I/O error): a save the store refused, or one that failed before its rename, changed nothing.
    /// </summary>
    internal long LandedWrites => LandedWritesByPath.GetValueOrDefault(_fullPath);

    private void CountLandedWrite() => LandedWritesByPath.AddOrUpdate(_fullPath, 1, (_, n) => n + 1);

    private string? Quarantine()
    {
        try
        {
            var target = _path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
            if (!File.Exists(target)) AtomicFile.Copy(_path, target);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The copy failed; the ledger itself is still untouched (writes are refused), so point at it.
            return _path;
        }
    }

    /// <summary>
    /// Test seam: when set, every save asks it first and fails with the exception it returns, before anything is written
    /// (null = this save goes through, so a test can fail the n-th save).
    /// </summary>
    internal Func<Exception?>? SaveFaultForTesting { get; set; }

    /// <summary>
    /// Test seam: when set, every save asks it once the ledger has been replaced and fails with the exception it returns
    /// (a write that landed and then reported failure, e.g. the directory fsync); null = this save succeeds.
    /// </summary>
    internal Func<Exception?>? SaveWrittenFaultForTesting { get; set; }

    /// <summary>
    /// Test seam (#204): when set, every save asks it right after the new ledger was renamed into place and BEFORE the
    /// store takes it in (cache and its stamp still hold the previous ledger), and fails with the exception it returns —
    /// the shape of a real failure inside <see cref="AtomicFile.WriteStoreFile"/> (the directory fsync after the rename).
    /// A decision that trusted the cache would see the old ledger here; null = this save succeeds.
    /// </summary>
    internal Func<Exception?>? SaveInsideWriteFaultForTesting { get; set; }

    private void SaveUnsafe(List<LinuxDeploymentRecord> records)
    {
        if (SaveFaultForTesting?.Invoke() is { } fault) throw fault;
        // The store-file writer (#31, #57): unique temp, fsync, full verify, rename, directory fsync; a symlinked
        // deployments.json stays a link (its target is replaced) and keeps its mode, as every other store does.
        AtomicFile.WriteStoreFile(_path, JsonSerializer.SerializeToUtf8Bytes(records, JsonOptions), mode: null, renamed: CountLandedWrite);
        if (SaveInsideWriteFaultForTesting?.Invoke() is { } inside) throw inside;
        _cached = records;
        var info = new FileInfo(_path);
        _cachedStamp = (info.LastWriteTimeUtc, info.Length, LandedWrites);
        if (SaveWrittenFaultForTesting?.Invoke() is { } written) throw written;
    }
}

internal sealed class SafeManagedComponentKindConverter : JsonConverter<ManagedComponentKind>
{
    public override ManagedComponentKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var text = reader.GetString();
            return Enum.TryParse<ManagedComponentKind>(text, ignoreCase: true, out var value)
                ? value
                : ManagedComponentKind.Unknown;
        }
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var numeric) &&
            Enum.IsDefined(typeof(ManagedComponentKind), numeric))
            return (ManagedComponentKind)numeric;
        return ManagedComponentKind.Unknown;
    }

    public override void Write(Utf8JsonWriter writer, ManagedComponentKind value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToString());
}
