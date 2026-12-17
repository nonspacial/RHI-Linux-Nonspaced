using System.IO.Compression;
using System.Text.Json;
using RHI.Core.Deployment;
using RHI.Core.Services;
using RHI.Platform.Linux.Paths;

using RHI.Platform.Linux.Deployment;

namespace RHI.Platform.Linux.Backup;

/// <summary>Why a restore did not happen (None: it did).</summary>
public enum RestoreProblem { None, NotABackup, Damaged, Newer, DirectoryLink, Failed }

/// <summary>#322 S8: what a start does about an unfinished restore: go on, or open no store (the recovery window).</summary>
public enum StartupRestoreStep { Continue, Blocked }

/// <summary>#322 S9: why a restore's recovery can't finish on its own.</summary>
public enum RecoveryKind { None, Incomplete, RecordUnreadable }

/// <summary>#322 S9: the recovery window's facts: what is wrong (named), and whether Finish the restore can run.</summary>
/// <param name="Version">The record as the window saw it (a hash of its bytes; null when there is none): a choice acts only
/// while the record is still that one (S13).</param>
public sealed record RecoveryReport(RecoveryKind Kind, IReadOnlyList<string> Problems, string? Version);

/// <summary>
/// What a recovery choice did: Settled (RHI can open), Failed (nothing settled; the problem stands), Changed (the record
/// changed or went since the window looked, in another window: nothing was done, look again), Busy (another window is acting
/// on it right now).
/// </summary>
public enum RecoveryOutcome { Settled, Failed, Changed, Busy }

public sealed record RestoreResult(RestoreProblem Problem, RestorePlan? Plan = null, string? Detail = null)
{
    public bool Restored => Problem == RestoreProblem.None;
}

/// <summary>
/// #322 (upstream 2.9.5 <c>BackupArchive.ApplyData</c> and <c>BackupRestoreHelper</c>): puts a backup's RHI data back. Settings
/// stages the backup (<see cref="Stage"/>) and restarts RHI; the next start applies it (<see cref="ApplyPending"/>) before any
/// store is read, once the RHI that staged it has closed, so nothing running writes over the restored files. Then, once the
/// games are found, the restore review installs what was in each game again (<see cref="LoadPlan"/>).
/// <para>A restore is a data-loss path, so it is one recorded transaction:</para>
/// <list type="number">
/// <item>Every entry is read and checked first (only <see cref="BackupStores.Included"/> stores and games' settings files;
/// anything else, a planted install record or token included, is ignored) and written to a staging folder. Folders that are
/// not on this PC are left out of the stores that name them (<see cref="RestorePaths"/>). Nothing of RHI's changes yet.</item>
/// <item>Every file it will replace is copied to <c>state/before-restore/&lt;time&gt;</c> (kept: the user's copy).</item>
/// <item>The record (<c>state/restore-transaction.json</c>) names each target and whether it existed, before any is changed.</item>
/// <item>Each file is replaced atomically (a store write: beside it, then renamed). A failure puts every target back from
/// the copy (or removes the ones that were new) and the old data is as it was; a crash is put back the same way at the next
/// start (<see cref="RecoverAtStartup"/>).</item>
/// <item>The review plan goes in, and removing the record is the commit point.</item>
/// </list>
/// Install records are never restored: the plan lists what was installed and the review installs it again through the normal
/// install code, so a record only ever stands for files RHI placed and finds (start-up recovery's and Shift + Refresh's rule).
/// </summary>
public sealed class RhiRestore
{
    public const string PendingName = "restore-pending.rhibackup";
    public const string PidName = "restore-pending.pid";
    public const string RecordName = "restore-transaction.json";
    public const string PlanFolderName = "restore";
    public const string KeepFolderName = "before-restore";
    private const string Incoming = ".restore-incoming-";
    /// <summary>How many earlier restores' copies of the replaced data are kept.</summary>
    public const int KeptCopies = 3;
    /// <summary>Council r2 (blocker 5): the writer's own size policy (<see cref="BackupSizePolicy.Default"/>).</summary>
    internal BackupSizePolicy SizePolicy { get; init; } = BackupSizePolicy.Default;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly RhiFolders _folders;
    private readonly Func<string, bool> _folderExists;

    /// <param name="folderExists">Whether a folder is on this PC (test seam: another PC's folders).</param>
    public RhiRestore(RhiFolders? folders = null, Func<string, bool>? folderExists = null)
    {
        _folders = folders ?? RhiFolders.Current;
        _folderExists = folderExists ?? Directory.Exists;
    }

    public string PendingPath => Path.Combine(_folders.State, PendingName);
    private string PidPath => Path.Combine(_folders.State, PidName);
    private string RecordPath => Path.Combine(_folders.State, RecordName);
    public string PlanFolder => Path.Combine(_folders.State, PlanFolderName);
    private string PlanPath => Path.Combine(PlanFolder, "plan.json");

    /// <summary>Test seam: runs before the commit writes target <c>i</c> (a test fails or "crashes" it there).</summary>
    internal Action<int>? CommitStepForTesting { get; set; }

    // ── Staging (Settings) ─────────────────────────────────────────────────────────

    /// <summary>
    /// Settings › Restore from a backup…: checks the backup, then copies it (verified) to be applied at the next start, noting
    /// this RHI's process. Throws <see cref="InvalidDataException"/> for a file that isn't a backup this RHI can restore.
    /// </summary>
    public BackupManifest Stage(string backupPath, int processId)
    {
        var manifest = BackupArchive.ReadManifest(backupPath);
        Directory.CreateDirectory(_folders.State);
        AtomicFile.Copy(backupPath, PendingPath);
        AtomicFile.WriteStoreFile(PidPath, System.Text.Encoding.UTF8.GetBytes(processId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        AppLog.Current?.Write("backup", $"restore staged for the next start ({manifest.Games.Count} games, made {manifest.CreatedUtc:u})");
        return manifest;
    }

    public bool HasPending => File.Exists(PendingPath);

    /// <summary>The RHI that staged the restore (it must close first), or null.</summary>
    public int? PendingProcess
    {
        get
        {
            try { return int.TryParse(File.ReadAllText(PidPath).Trim(), out var pid) ? pid : null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
    }

    /// <summary>
    /// Start-up: applies the staged restore (the caller made sure no other RHI uses these folders). The staged file is removed
    /// either way: a backup that could not be restored is said once, not at every start.
    /// </summary>
    public RestoreResult? ApplyPending()
    {
        if (!HasPending) return null;
        try { return Apply(PendingPath); }
        finally
        {
            FileCleanup.TryDelete(PendingPath);
            FileCleanup.TryDelete(PidPath);
        }
    }

    // ── The transaction ────────────────────────────────────────────────────────────

    /// <param name="RestoredSha256">What the commit writes there: rollback puts back only a target that still holds it.</param>
    /// <param name="KeptSha256">The copy of what was there (null when there was nothing).</param>
    private sealed record Target(BackupRoot Root, string Path, bool Existed, string RestoredSha256, string? KeptSha256);

    // Council r2 (blocker 1): a program under RHI's Custom folder (a custom DLL, a Custom Addon, any .dll, .asi, .addon32 or
    // .addon64 there): its path under data/Custom; (Opus 3, Astra 3) any file of a custom OptiScaler build's build folder, its
    // companion programs too: its path under data (RestoredCustomDlls.OptiScalerSource). Else null.
    private static string? CustomProgram(BackupRoot root, string rel)
    {
        if (root != BackupRoot.Data) return null;
        if (rel.StartsWith("Custom/", StringComparison.Ordinal)) return RestoredCustomDlls.IsProgram(rel) ? rel["Custom/".Length..] : null;
        return rel.Split('/') is [RestoredCustomDlls.OptiScalerFolder, { Length: > 0 }, OptiScalerCustomBuildStore.BuildFolderName, _, ..] ? rel : null;
    }

    /// <param name="Problems">S9: why the last rollback couldn't finish (the recovery window names them).</param>
    private sealed record Record(string Id, string KeepFolder, List<Target> Targets, List<string>? Problems = null);

    /// <summary>S10: how long the Tune merge waits for Tune's own lock (another window's Tune) before it leaves the store out.</summary>
    internal TimeSpan MergeLockWait { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Test seam: runs before the rollback puts target <c>rel</c> back (a test fails it there).</summary>
    internal Action<string>? RollbackStepForTesting { get; set; }

    /// <summary>Restores RHI's data from <paramref name="zipPath"/> (see the class notes). Never leaves half a restore.</summary>
    public RestoreResult Apply(string zipPath)
    {
        // An earlier restore a crash cut short is put back first; while it can't be, nothing more is restored.
        if (!RecoverAtStartup()) return new RestoreResult(RestoreProblem.Failed);
        BackupManifest manifest;
        try { manifest = BackupArchive.ReadManifest(zipPath); }
        catch (InvalidDataException ex)
        {
            return new RestoreResult(BackupArchive.ProblemOf(ex));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("backup", "the backup could not be read", ex);
            return new RestoreResult(RestoreProblem.NotABackup);
        }

        var id = DateTime.UtcNow.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N")[..8];
        var stage = Path.Combine(_folders.State, Incoming + id);
        var staged = new List<(BackupRoot Root, string Path, string Staged, string Sha256)>();
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        var unverified = new SortedSet<string>(StringComparer.Ordinal);
        var refused = new SortedSet<string>(StringComparer.Ordinal);
        var launchCommands = new List<RestoredLaunchCommand>();
        Record? record = null;
        var locks = new List<IDisposable>();
        try
        {
            // 1. Read and check every entry; stage what a restore may write.
            Directory.CreateDirectory(stage);
            long total = 0;
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                var configFolders = manifest.Games.Select((game, index) => (game, index)).ToDictionary(g => $"games/{g.index}", g => g.index, StringComparer.Ordinal);
                var presets = Presets(zip); // S6: the presets a backed-up ReShade.ini names
                foreach (var entry in zip.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue; // a folder entry
                    var name = entry.FullName;
                    if (name == BackupArchive.ManifestEntry) continue;
                    if (!SafeRelative(name))
                    {
                        AppLog.Warn("backup", $"restore: skipped an entry with an unsafe name ({name})");
                        continue;
                    }
                    if (BackupStores.StoreOf(name) is { } store)
                    {
                        var rel = name[("rhi/" + BackupStores.RootName(store.Root) + "/").Length..];
                        var rhiFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_folders.Of(store.Root)));
                        if (BackupArchive.Inside(rhiFolder, Path.Combine(rhiFolder, rel)) is null) continue; // never outside RHI's folder
                        // S1: the whole target path, the leaf included: a folder link refuses the restore, a file link this entry.
                        switch (TargetProblem(rhiFolder, rel))
                        {
                            case (true, var link):
                                return Abandon(stage, new RestoreResult(RestoreProblem.DirectoryLink, Detail: link));
                            case (false, { }):
                                refused.Add(BackupStores.RootName(store.Root) + "/" + rel);
                                AppLog.Warn("backup", $"restore: {rel} is a link or not a file; left as it is");
                                continue;
                        }
                        var bytes = Read(entry, ref total, SizePolicy);
                        var mine = Path.Combine(rhiFolder, rel);
                        if (store.KeepFromThisPc is not null)
                        {
                            // #347 S10: under the store's own lock (Tune's flock, held to the end of the restore), this PC's
                            // tuned games go into the backup's file; a damaged payload, or a file here that can't be read, leaves
                            // the store as it is.
                            var held = StoreLock(mine);
                            byte[]? merged = null;
                            if (held is not null)
                            {
                                locks.Add(held);
                                merged = RestorePaths.KeepThisPcs(store, bytes, File.Exists(mine) ? File.ReadAllBytes(mine) : null, RestoreLoadChecks.For(store));
                            }
                            if (merged is null)
                            {
                                refused.Add(BackupStores.RootName(store.Root) + "/" + rel);
                                AppLog.Warn("backup", $"restore: {rel} left as it is ({(held is null ? "its lock is held" : "damaged, here or in the backup")})");
                                continue;
                            }
                            bytes = merged;
                        }
                        var current = File.Exists(mine) ? File.ReadAllBytes(mine) : null;
                        if (store.HasPaths)
                        {
                            // Council r2 (Astra 1): a store that names folders or launch commands and can't be checked is refused
                            if (RestorePaths.Keep(store, bytes, _folderExists, missing, current, unverified, launchCommands) is not { } kept)
                            {
                                refused.Add(BackupStores.RootName(store.Root) + "/" + rel);
                                AppLog.Warn("backup", $"restore: {rel} left as it is (the backup's copy can't be checked)");
                                continue;
                            }
                            bytes = kept;
                        }
                        var path = Path.Combine(stage, BackupStores.RootName(store.Root), rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        AtomicFile.WriteNew(path, bytes);
                        staged.Add((store.Root, rel, path, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))));
                    }
                    else if (name.StartsWith("games/", StringComparison.Ordinal) && name.Split('/') is { Length: >= 3 } parts
                             && configFolders.ContainsKey(parts[0] + "/" + parts[1])
                             && (BackupArchive.IsConfigName(string.Join('/', parts[2..])) || presets.Contains(name)))
                    {
                        var bytes = Read(entry, ref total, SizePolicy);
                        if (bytes.LongLength > BackupArchive.MaxConfigFileBytes) continue;
                        var path = Path.Combine(stage, "plan", name);
                        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        AtomicFile.WriteNew(path, bytes);
                    }
                    else AppLog.Current?.Write("backup", $"restore: {name} is not something a backup carries; ignored");
                }
            }
            var plan = new RestorePlan
            {
                BackupCreatedUtc = manifest.CreatedUtc, RhiVersion = manifest.RhiVersion, Games = manifest.Games, MissingFolders = [.. missing],
                Unverified = [.. unverified], RefusedFiles = [.. refused], LaunchCommands = launchCommands,
            };
            Directory.CreateDirectory(Path.Combine(stage, "plan"));
            AtomicFile.WriteNew(Path.Combine(stage, "plan", "plan.json"), JsonSerializer.SerializeToUtf8Bytes(plan, JsonOptions));

            // 2. Copies of what will be replaced.
            var keepName = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + id[^8..];
            var keep = Path.Combine(_folders.State, KeepFolderName, keepName);
            var targets = new List<Target>();
            foreach (var (root, rel, _, sha) in staged)
            {
                var target = Path.Combine(_folders.Of(root), rel);
                var existed = File.Exists(target);
                string? kept = null;
                if (existed)
                {
                    var copy = Path.Combine(keep, BackupStores.RootName(root), rel);
                    AtomicFile.CreateDirectoryDurable(Path.GetDirectoryName(copy)!);
                    kept = AtomicFile.Copy(target, copy).ToUpperInvariant();
                }
                targets.Add(new Target(root, rel, existed, sha, kept));
            }

            // Council r1 (blocker 3), r2 (blockers 1 and 3): programs the backup brings into RHI's Custom folder (new bytes there)
            // are held out of every game until the review approves them; written down before any of them lands, next to every
            // hold already there (a list that can't be read refuses the restore).
            var holds = RestoredCustomDlls.ForFolders(_folders);
            var programs = staged
                .Where(s => CustomProgram(s.Root, s.Path) is not null)
                .Where(s => targets.First(t => t.Root == s.Root && t.Path == s.Path) is var t && !(t.Existed && t.KeptSha256 == s.Sha256))
                .Select(s => (Source: CustomProgram(s.Root, s.Path)!, s.Sha256, Target: Path.Combine(_folders.Of(s.Root), s.Path))).ToList();
            holds.Mark(programs.Select(p => (p.Source, p.Sha256)).ToList());

            // 3. The record, before anything of RHI's changes.
            record = new Record(id, keepName, targets);
            AtomicFile.WriteStoreFile(RecordPath, JsonSerializer.SerializeToUtf8Bytes(record, JsonOptions));

            // 4. Each file replaced atomically (a rename: a link is never written through), checked again right before.
            for (var i = 0; i < staged.Count; i++)
            {
                CommitStepForTesting?.Invoke(i);
                var (root, rel, path, _) = staged[i];
                var rhiFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_folders.Of(root)));
                WriteTarget(rhiFolder, rel, File.ReadAllBytes(path));
            }

            // 5. The review plan, then the commit point.
            if (Directory.Exists(PlanFolder)) Directory.Delete(PlanFolder, recursive: true);
            Directory.Move(Path.Combine(stage, "plan"), PlanFolder);
            AtomicFile.Delete(RecordPath);
            record = null;
            // Committed: the older holds of each restored program go once its file is checked to hold what was written.
            holds.Settle(programs.Where(p => Holds(p.Target, p.Sha256)).Select(p => (p.Source, p.Sha256)).ToList());
            FolderOps.TryDeleteTree(stage, "backup");
            PruneCopies();
            AppLog.Current?.Write("backup", $"restored {staged.Count} file(s) from a backup made {manifest.CreatedUtc:u} by RHI {manifest.RhiVersion}"
                                            + (missing.Count + unverified.Count + refused.Count > 0
                                                ? $"; left out: {missing.Count} folder(s) not here, {unverified.Count} not verified, {refused.Count} link(s)" : ""));
            return new RestoreResult(RestoreProblem.None, plan);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            AppLog.Warn("backup", "the restore failed; RHI's data is put back as it was", ex);
            // Round 3: nothing staged outlives a failed restore (the backup file, restored again, is checked afresh).
            if (record is not null) RollBack(record);
            FolderOps.TryDeleteTree(stage, "backup");
            return new RestoreResult(RestoreProblem.Failed);
        }
        finally
        {
            foreach (var held in locks) held.Dispose();
        }
    }

    // Whether the file holds these bytes now (a file that can't be read doesn't).
    private static bool Holds(string path, string sha256)
    {
        try { return File.Exists(path) && FileHash.HexEquals(FileHash.Sha256Hex(path), sha256); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    // S10: a store's own lock (<file>.lock, an exclusive flock, as TunePresetFile takes it), or null when it can't be had in time.
    private IDisposable? StoreLock(string target)
    {
        var path = Path.GetFullPath(target) + ".lock";
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (waited.Elapsed < MergeLockWait) { Thread.Sleep(50); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("backup", $"{path} could not be taken", ex);
                return null;
            }
        }
    }

    // S1/S7/S12: writes a target by a rename. The root and every level already there are checked first (a link or a file
    // refuses it before anything is made); a missing level is made one at a time (durably) and looked at again (lstat) before
    // the next; then the whole path is checked once more. Another process of the same user racing these checks is outside
    // what a restore defends against: it could rewrite RHI's folders directly.
    internal static void WriteTarget(string rhiFolder, string rel, byte[] bytes)
    {
        Level(rhiFolder);
        var dir = rhiFolder;
        var parts = rel.Split('/');
        for (var i = 0; i < parts.Length - 1; i++)
        {
            dir = Path.Combine(dir, parts[i]);
            Level(dir);
        }
        if (TargetProblem(rhiFolder, rel) is (_, { } problem)) throw new IOException($"{rel}: {problem}");
        AtomicFile.WriteAllBytes(Path.Combine(rhiFolder, rel), bytes);

        static void Level(string dir)
        {
            var problem = LevelProblem(dir);
            if (problem == MissingLevel)
            {
                AtomicFile.CreateDirectoryDurable(dir); // its parent is a checked folder: this makes the one level
                problem = LevelProblem(dir);
            }
            if (problem is not null) throw new IOException(problem);
        }
    }

    private const string MissingLevel = "missing";

    // Null for a real folder (never followed through a link), MissingLevel when nothing is there, or what is there instead.
    private static string? LevelProblem(string dir)
    {
        var info = new FileInfo(dir);
        if (info.LinkTarget is not null) return $"{dir} is a link";
        if (Directory.Exists(dir)) return null;
        return info.Exists ? $"{dir} is not a folder" : MissingLevel;
    }

    private RestoreResult Abandon(string stage, RestoreResult result)
    {
        FolderOps.TryDeleteTree(stage, "backup");
        return result;
    }

    // S6: each game's presets its backed-up ReShade.ini names ([GENERAL] PresetPath, relative, inside the game's folder), as
    // entry names ("games/0/Binaries/Presets/Mine.ini").
    private static HashSet<string> Presets(ZipArchive zip)
    {
        var presets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName;
            if (!name.StartsWith("games/", StringComparison.Ordinal) || !SafeRelative(name) || name.Split('/').Length < 3
                || !string.Equals(Path.GetFileName(name), "ReShade.ini", StringComparison.OrdinalIgnoreCase) || entry.Length > BackupArchive.MaxConfigFileBytes)
                continue;
            using var reader = new StreamReader(entry.Open());
            if (BackupArchive.PresetOf(reader.ReadToEnd()) is not { } preset) continue;
            var parts = name.Split('/');
            var folder = string.Join('/', parts[..^1]);
            var full = folder + "/" + preset;
            if (SafeRelative(full) && full.StartsWith(parts[0] + "/" + parts[1] + "/", StringComparison.Ordinal)) presets.Add(full);
        }
        return presets;
    }

    /// <summary>Whether a restore's record is on disk (a restore running, or one that couldn't be put back yet).</summary>
    public bool HasUnfinished => File.Exists(RecordPath);

    /// <summary>
    /// S8: the start's restore step, before this RHI registers or opens any store. An unfinished restore is put back first;
    /// while that can't finish, the start is blocked (the recovery window, no service), whatever another RHI's registration
    /// says: a window at its own recovery window is not a running RHI.
    /// </summary>
    public StartupRestoreStep StartupStep(bool otherRhiRunning)
    {
        if (!HasUnfinished) return StartupRestoreStep.Continue;
        AppLog.Current?.Write("backup", $"an unfinished restore at start-up (another RHI {(otherRhiRunning ? "is" : "isn't")} registered)");
        return RecoverAtStartup() ? StartupRestoreStep.Continue : StartupRestoreStep.Blocked;
    }

    /// <summary>
    /// Start-up (before any store is read): a restore a crash or a failure cut short is put back as it was, from its record.
    /// False while that can't be finished (a target that can't be written, a copy that is gone, a record that can't be read):
    /// the record and the copies stay, and RHI must not open its stores.
    /// </summary>
    public bool RecoverAtStartup()
    {
        var complete = true;
        if (File.Exists(RecordPath))
        {
            if (LoadRecord() is { } record)
            {
                AppLog.Warn("backup", "a restore was cut short; RHI's data is put back as it was before it");
                complete = RollBack(record);
            }
            else complete = false;
        }
        if (complete) DeleteIncoming();
        return complete;
    }

    private Record? LoadRecord()
    {
        try
        {
            var record = JsonSerializer.Deserialize<Record>(File.ReadAllBytes(RecordPath));
            return record is { Id: { Length: > 0 }, KeepFolder: { Length: > 0 }, Targets: not null } ? record : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLog.Warn("backup", "an unfinished restore's record could not be read", ex);
            return null;
        }
    }

    private void DeleteIncoming()
    {
        if (!Directory.Exists(_folders.State)) return;
        foreach (var dir in Directory.EnumerateDirectories(_folders.State, Incoming + "*"))
            FolderOps.TryDeleteTree(dir, "backup");
    }

    // ── S9/S13: the recovery window's choices ─────────────────────────────────────

    /// <summary>How long a recovery choice waits for the start-up barrier (another window's choice, or a start).</summary>
    internal TimeSpan RecoveryBarrierWait { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>What is wrong with the unfinished restore, named, and the record it was read from.</summary>
    public RecoveryReport InspectRecovery()
    {
        var version = RecordVersion();
        if (version is null) return new RecoveryReport(RecoveryKind.None, [], null);
        if (LoadRecord() is not { } record)
            return new RecoveryReport(RecoveryKind.RecordUnreadable, [RecordName + " can't be read"], version);
        return new RecoveryReport(RecoveryKind.Incomplete, record.Problems is { Count: > 0 } p ? p : ["the restore was cut short"], version);
    }

    // The record's bytes, hashed (null when there is none). A record that is there but can't be read has a version too.
    private string? RecordVersion()
    {
        try { return File.Exists(RecordPath) ? FileHash.Sha256Hex(RecordPath).ToUpperInvariant() : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "unreadable"; }
    }

    /// <summary>Try again: the rollback once more, while the record is still the one the window showed.</summary>
    public RecoveryOutcome TryAgain(string? seen)
        => UnderBarrier(seen, "Try again", () => RecoverAtStartup() ? RecoveryOutcome.Settled : RecoveryOutcome.Failed);

    /// <summary>
    /// Keep things as they are now (after the user confirmed): the record goes (checked: S15), then what was staged; the copies
    /// in before-restore stay. Nothing is settled while the record is still there.
    /// </summary>
    public RecoveryOutcome KeepAsNow(string? seen)
        => UnderBarrier(seen, "Keep things as they are now (the copies stay in " + KeepFolderName + ")", () =>
        {
            if (!FileCleanup.TryDelete(RecordPath, out var error) || File.Exists(RecordPath))
            {
                AppLog.Warn("backup", "recovery: the restore's record could not be removed; nothing is settled", error);
                return RecoveryOutcome.Failed;
            }
            DeleteIncoming();
            return RecoveryOutcome.Settled;
        });

    // S13: every choice holds the start-up barrier (no start reads a store meanwhile, no other window acts at once) and reads
    // the record again under it: one that changed or went since the window looked is shown, not acted on.
    private RecoveryOutcome UnderBarrier(string? seen, string choice, Func<RecoveryOutcome> act)
    {
        using var barrier = RestoreStartupBarrier.Enter(_folders.State, RecoveryBarrierWait);
        if (barrier is null) return RecoveryOutcome.Busy;
        if (seen is null || RecordVersion() != seen)
        {
            AppLog.Current?.Write("backup", $"recovery: {choice}: the restore changed in another window; shown again");
            return RecoveryOutcome.Changed;
        }
        AppLog.Current?.Write("backup", "recovery: " + choice);
        return act();
    }

    private void SaveRecord(Record record)
    {
        try { AtomicFile.WriteStoreFile(RecordPath, JsonSerializer.SerializeToUtf8Bytes(record, JsonOptions)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("backup", "the restore record was not updated; it is kept as it was", ex); }
    }

    // S2: every target back as it was. A target that still holds what the restore wrote gets its copy back (or goes, when the
    // restore added it); one that holds anything else (never reached, already back, or changed by the user since) is left
    // as it is. A target that can't be put back keeps the record (every target, and why: S9) and the copies; true when none.
    private bool RollBack(Record record)
    {
        var keep = Path.Combine(_folders.State, KeepFolderName, Path.GetFileName(record.KeepFolder));
        var problems = new List<string>();
        foreach (var target in record.Targets)
        {
            if (target is null || !SafeRelative(target.Path) || !Enum.IsDefined(target.Root)) continue; // never a path the record names outside RHI's folders
            var rhiFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_folders.Of(target.Root)));
            var path = Path.Combine(rhiFolder, target.Path);
            try
            {
                RollbackStepForTesting?.Invoke(target.Path);
                if (TargetProblem(rhiFolder, target.Path) is (_, { } problem)) throw new IOException($"{target.Path}: {problem}");
                var now = File.Exists(path) ? FileHash.Sha256Hex(path).ToUpperInvariant() : null;
                if (!string.Equals(now, target.RestoredSha256, StringComparison.OrdinalIgnoreCase)) continue; // not the restore's: kept
                if (target.Existed)
                {
                    var copy = Path.Combine(keep, BackupStores.RootName(target.Root), target.Path);
                    if (!File.Exists(copy)) throw new IOException($"the copy of {target.Path} is gone");
                    var bytes = File.ReadAllBytes(copy);
                    if (target.KeptSha256 is { } sha && !string.Equals(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), sha, StringComparison.OrdinalIgnoreCase))
                        throw new IOException($"the copy of {target.Path} doesn't match what was there");
                    WriteTarget(rhiFolder, target.Path, bytes);
                }
                else if (!FileCleanup.TryDelete(path, out var error)) throw error ?? new IOException($"{target.Path} was not removed");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("backup", $"{target.Path} could not be put back yet (its copy is in {keep})", ex);
                problems.Add(ex.Message.StartsWith("the copy", StringComparison.Ordinal) ? ex.Message : $"{target.Path}: could not be written");
            }
        }
        if (problems.Count > 0)
        {
            SaveRecord(record with { Problems = problems });
            return false;
        }
        return FileCleanup.TryDelete(RecordPath);
    }

    private void PruneCopies()
    {
        var dir = Path.Combine(_folders.State, KeepFolderName);
        if (!Directory.Exists(dir)) return;
        foreach (var old in Directory.EnumerateDirectories(dir).Order(StringComparer.Ordinal).Reverse().Skip(KeptCopies))
            FolderOps.TryDeleteTree(old, "backup");
    }

    private static byte[] Read(ZipArchiveEntry entry, ref long total, BackupSizePolicy policy)
    {
        if (entry.Length > policy.MaxEntryBytes || (total += entry.Length) > policy.MaxTotalBytes) throw new InvalidDataException(BackupArchive.Damaged);
        using var input = entry.Open();
        using var buffer = new MemoryStream((int)Math.Min(entry.Length, int.MaxValue));
        input.CopyTo(buffer);
        if (buffer.Length != entry.Length) throw new InvalidDataException(BackupArchive.Damaged);
        return buffer.ToArray();
    }

    /// <summary>A relative entry name with '/' between parts, none empty, "." or "..", no backslash and nothing rooted.</summary>
    internal static bool SafeRelative(string name)
        => !string.IsNullOrWhiteSpace(name) && !name.Contains('\\') && !name.Contains('\0') && !name.StartsWith('/')
           && name.Split('/').All(part => part.Length > 0 && part != "." && part != "..");

    /// <summary>
    /// S1: what stops a write at <paramref name="rel"/> under <paramref name="root"/>, or (false, null) when nothing does:
    /// (true, folder) for a folder link on the way (the root included: the whole restore is refused), (false, reason) for a
    /// leaf that is a link (to anything, anywhere) or not a regular file, or a path that resolves outside the root.
    /// </summary>
    internal static (bool Folder, string? Problem) TargetProblem(string root, string rel)
    {
        if (new DirectoryInfo(root).LinkTarget is not null) return (true, root);
        var parts = rel.Split('/');
        var dir = root;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            dir = Path.Combine(dir, parts[i]);
            var info = new DirectoryInfo(dir);
            if (info.LinkTarget is not null) return (true, dir);
            if (File.Exists(dir)) return (false, dir + " is a file");
        }
        var leaf = Path.Combine(root, rel);
        if (BackupArchive.Inside(root, leaf) is null) return (false, "outside RHI's folder");
        var file = new FileInfo(leaf);
        if (file.LinkTarget is not null) return (false, "a link");
        if (Directory.Exists(leaf)) return (false, "a folder");
        if (file.Exists && (file.Attributes & FileAttributes.Device) != 0) return (false, "not a regular file");
        return (false, null);
    }

    // ── The review plan ────────────────────────────────────────────────────────────

    /// <summary>The restore waiting for its review, or null.</summary>
    public RestorePlan? LoadPlan()
    {
        if (!File.Exists(PlanPath)) return null;
        try { return JsonSerializer.Deserialize<RestorePlan>(File.ReadAllBytes(PlanPath)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLog.Warn("backup", "the restore review's plan could not be read", ex);
            return null;
        }
    }

    /// <summary>The review is done (or declined): the plan and the games' settings files go.</summary>
    public void ClearPlan() => FolderOps.TryDeleteTree(PlanFolder, "backup");

    /// <summary>
    /// Puts a game's backed-up settings files into its folder, except the ones that were there before the review's installs
    /// (<paramref name="preExisting"/>: the user's current files are kept, as upstream). Each is written atomically; the
    /// count written.
    /// </summary>
    public int RestoreGameConfigs(BackupGame game, string installPath, ISet<string> preExisting)
    {
        var written = 0;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installPath));
        foreach (var rel in game.ConfigFiles)
        {
            // Only what staging checked and kept (S6: the named settings files, the preset ReShade.ini names) is in the plan folder.
            if (!SafeRelative(rel) || !SafeRelative(game.ConfigFolder) || preExisting.Contains(rel)) continue;
            var source = Path.Combine(PlanFolder, game.ConfigFolder, rel);
            if (!File.Exists(source) || BackupArchive.Inside(root, Path.Combine(root, rel)) is not { } target) continue;
            if (TargetProblem(root, rel) is (_, { })) continue; // never through a link in the game's folder
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                AtomicFile.WriteAllBytes(target, File.ReadAllBytes(source));
                written++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("backup", $"{game.Name}: {rel} was not put back", ex);
            }
        }
        return written;
    }

    /// <summary>Which of a game's backed-up settings files are in its folder now.</summary>
    public static HashSet<string> ExistingConfigs(BackupGame game, string installPath)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rel in game.ConfigFiles)
            if (SafeRelative(rel) && File.Exists(Path.Combine(installPath, rel))) set.Add(rel);
        return set;
    }
}
