using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Paths;

namespace RHI.Platform.Linux.Deployment;

/// <summary>A DLL in the custom DLL folder: its file name (its identity), a label, its bitness and why it can't be used.</summary>
public sealed record CustomDllSource(string FileName, string FullPath, string Label, bool Is64Bit, string? Problem)
{
    public bool Usable => Problem is null;
}

/// <summary>One custom DLL RHI put in a game: the folder file it came from and the name it went in as.</summary>
public sealed record CustomDllInstall(string Source, string InstalledAs, string Path, string? Sha256, bool KeptGameFile);

/// <summary>An installed custom DLL's state, for the ⚙ and rhi-cli (upstream's names).</summary>
public enum CustomDllState
{
    UpToDate,
    /// <summary>The folder has a newer file; the next update pass copies it.</summary>
    UpdatePending,
    SourceMissing,
    ChangedOutsideRhi,
    /// <summary>The game's copy is gone (the next update pass drops it and puts the game's own file back).</summary>
    Missing,
}

/// <summary>What one update pass did.</summary>
public sealed record CustomDllUpdateResult(int GamesChecked, int Updated, int Failed, int Dropped);

/// <summary>
/// #348 (upstream 2.9.6.3 <c>CustomDllService</c>): the user's own single-file DLLs (Special K and the like) from RHI's custom
/// DLL folder (<c>Custom/DLLs</c> in RHI's data folder), copied into a game beside its executable under a name the user picks.
/// <list type="bullet">
/// <item>One ledger record per game (<see cref="ManagedComponentKind.CustomDll"/>), one file entry per DLL, so every other
/// component sees the name is RHI's and refuses it, as it refuses any other component's file.</item>
/// <item>The game's own file under that name is kept as <c>&lt;name&gt;.original</c> and put back on removal (upstream's
/// sentinel backup). A name with its <c>.original</c> both there already is refused.</item>
/// <item>Linux: each <c>.dll</c> name gets the per-game Wine override <c>native,builtin</c> (journaled, restored on removal
/// while it still holds RHI's value).</item>
/// <item>A newer file of the same name in the folder is copied to every game that has it (<see cref="UpdateAllAsync"/>);
/// a copy replaced or deleted by hand is left alone (a deleted one is not put back).</item>
/// </list>
/// Every write is journaled through <see cref="DeploymentScope"/> and placed with <see cref="AtomicFile"/>.
/// </summary>
public sealed class CustomDllDeploymentService
{
    public const string DisplayName = "Custom DLLs";
    public const string SourceMetaPrefix = "CustomDll.Source.";
    private const int MaxDllBytes = 512 * 1024 * 1024;

    // Fixed messages (RHI.Platform.Linux returns English; the desktop presents them). Values follow the colon.
    public const string NativeLinuxMessage = "Custom DLLs are Windows DLLs; they don't apply to native Linux games.";
    public const string BinaryFolderMessage = "The game's executable folder is not known yet; confirm the game's executable in Edit game first.";
    public const string PrefixMessage = "Start the game once so its Wine/Proton prefix exists before installing a custom DLL.";
    public const string NotInFolderPrefix = "This DLL isn't in the custom DLL folder any more: ";
    public const string UnusablePrefix = "This DLL can't be used: ";
    public const string BadNamePrefix = "This isn't a name a custom DLL can go in as: ";
    public const string WrongBitnessPrefix = "This DLL's bitness doesn't match the game's: ";
    public const string UnknownBitnessMessage = "RHI can't tell whether the game is 32-bit or 64-bit; set it in Edit game first.";
    public const string NameHeldPrefix = "This name already belongs to another RHI component in this game; pick another: ";
    public const string NameTakenByCustomPrefix = "Another custom DLL already goes in under this name: ";
    public const string AlreadyInstalledPrefix = "This custom DLL is already in the game as: ";
    public const string BothThereMessage = "The game folder already has this name and its .original. RHI won't overwrite either; move one out first.";
    public const string NotInstalledMessage = "This custom DLL isn't installed in this game.";
    public const string InstalledPrefix = "Custom DLL installed as ";
    public const string RemovedMessage = "Custom DLL removed; the game's own file is back where there was one.";
    public const string ChangedKeptNote = " The game's copy was changed outside RHI, so it was left in the game folder (with its Wine override).";
    public const string GameRunningMessage = "The game is running. Close it and try again; nothing was changed.";
    /// <summary>Council r3 (A4): before the DLL's name when its bytes in the folder came from a backup and this game hasn't approved them.</summary>
    public const string RestoredHeldPrefix = "This custom DLL came from a backup and isn't approved for this game yet. Tick it in this game's Custom DLLs picker and confirm it there: ";
    public const string FailedMessage = "The custom DLL change failed and was rolled back; RHI's log has the details.";

    private readonly LinuxDeploymentRecordStore _records;
    private readonly WineDllOverrideService _overrides;
    private readonly DeploymentJournal? _journal;
    private readonly IGameRunningProbe _running;

    private readonly Backup.RestoredCustomDlls? _restored;

    /// <param name="restored">Council r1 (blocker 3): the custom DLLs a restore wrote, held out of games until approved.</param>
    public CustomDllDeploymentService(LinuxDeploymentRecordStore records, WineDllOverrideService overrides, string? folder = null,
        DeploymentJournal? journal = null, IGameRunningProbe? running = null, Backup.RestoredCustomDlls? restored = null)
    {
        _restored = restored;
        _records = records;
        _overrides = overrides;
        _journal = journal;
        _running = running ?? new LinuxGameRunningProbe();
        FolderPath = folder ?? Path.Combine(LinuxPaths.RhiData, "Custom", "DLLs");
    }

    /// <summary>The custom DLL folder (not created until <see cref="EnsureFolder"/>).</summary>
    public string FolderPath { get; }

    /// <summary>Creates the folder when it is missing (Settings › Tools › Custom DLLs and the row's ⚙ open it); its path.</summary>
    public string EnsureFolder()
    {
        try { Directory.CreateDirectory(FolderPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("custom-dll", "The custom DLL folder couldn't be created", ex); }
        return FolderPath;
    }

    /// <summary>Upstream's standard proxy names, offered first, then ASI Loader's own (Bink and chained names left out).</summary>
    public static readonly IReadOnlyList<string> StandardNames = ["dxgi.dll", "d3d11.dll", "d3d12.dll", "d3d9.dll", "dinput8.dll", "version.dll", "winmm.dll", "dbghelp.dll"];

    public static IReadOnlyList<string> TargetNames(bool is32Bit)
    {
        var list = new List<string>(StandardNames);
        foreach (var n in is32Bit ? UltimateAsiLoaderDeploymentService.Win32Names : UltimateAsiLoaderDeploymentService.Win64Names)
        {
            if (n.StartsWith("bink", StringComparison.OrdinalIgnoreCase) || n.Equals("xlive.dll", StringComparison.OrdinalIgnoreCase)
                || n.Equals("vorbisFile.dll", StringComparison.OrdinalIgnoreCase)) continue;
            if (!list.Contains(n, StringComparer.OrdinalIgnoreCase)) list.Add(n);
        }
        return list;
    }

    /// <summary>A plain .dll / .asi file name (no folders), or null.</summary>
    public static string? CleanTargetName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var n = name.Trim();
        if (n.IndexOfAny(['\\', '/', ':']) >= 0 || n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || n.StartsWith('.')) return null;
        return n.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".asi", StringComparison.OrdinalIgnoreCase) ? n : null;
    }

    // ── The folder ────────────────────────────────────────────────────────────

    /// <summary>Every *.dll at the top of the folder (never below it), with its bitness and whether it can be used.</summary>
    public IReadOnlyList<CustomDllSource> ListSources()
    {
        var result = new List<CustomDllSource>();
        if (!Directory.Exists(FolderPath)) return result;
        string[] files;
        try { files = Directory.GetFiles(FolderPath, "*", SearchOption.TopDirectoryOnly); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("custom-dll", "The custom DLL folder couldn't be listed", ex);
            return result;
        }
        foreach (var path in files.Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(path);
            var (is64, problem) = ReadPe(path);
            result.Add(new CustomDllSource(name, path, LabelFor(path, name), is64, problem));
        }
        return result;
    }

    /// <summary>
    /// Bitness of a PE DLL and why it can't be used (null = usable). The whole image is checked, not only its header (Sol r1
    /// S6): machine x86 / x64, the IMAGE_FILE_DLL flag, an optional header of the machine's kind, and every section's raw data
    /// inside the file, so a copy into the folder that hasn't finished is refused.
    /// </summary>
    public static (bool Is64Bit, string? Problem) ReadPe(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = fs.Length;
            if (length > MaxDllBytes) return (false, "too large for a DLL");
            var buf = new byte[(int)Math.Min(length, 64 * 1024)];
            var n = 0;
            while (n < buf.Length && fs.Read(buf, n, buf.Length - n) is var r and > 0) n += r;
            if (n < 0x40 || buf[0] != 'M' || buf[1] != 'Z') return (false, "not a Windows DLL (no MZ header)");
            var pe = BitConverter.ToInt32(buf, 0x3C);
            if (pe < 0 || pe + 24 > n) return (false, "not a Windows DLL (PE header out of range)");
            if (buf[pe] != 'P' || buf[pe + 1] != 'E' || buf[pe + 2] != 0 || buf[pe + 3] != 0) return (false, "not a Windows DLL (no PE header)");
            var machine = BitConverter.ToUInt16(buf, pe + 4);
            var sections = BitConverter.ToUInt16(buf, pe + 6);
            var optionalSize = BitConverter.ToUInt16(buf, pe + 20);
            var characteristics = BitConverter.ToUInt16(buf, pe + 22);
            if ((characteristics & 0x2000) == 0) return (false, "not a DLL (it's a program)");
            bool is64;
            ushort magic;
            switch (machine)
            {
                case 0x8664: is64 = true; magic = 0x20B; break;
                case 0x014C: is64 = false; magic = 0x10B; break;
                default: return (false, "unsupported machine type");
            }
            var optional = pe + 24;
            if (optionalSize < 2 || optional + optionalSize > n || BitConverter.ToUInt16(buf, optional) != magic)
                return (false, "its optional header doesn't match its machine type");
            var table = optional + optionalSize;
            if (sections is 0 or > 96 || table + sections * 40 > n) return (false, "its section table is cut off");
            for (var i = 0; i < sections; i++)
            {
                var entry = table + i * 40;
                var rawSize = BitConverter.ToUInt32(buf, entry + 16);
                var rawPointer = BitConverter.ToUInt32(buf, entry + 20);
                if (rawSize > 0 && (long)rawPointer + rawSize > length)
                    return (is64, "its sections run past the end of the file (a copy that hasn't finished?)");
            }
            return (is64, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("custom-dll", "A custom DLL couldn't be read", ex);
            return (false, "it can't be read");
        }
    }

    private static string LabelFor(string path, string fileName)
    {
        var info = PeVersionReader.Read(path);
        var version = (info?.FileVersion ?? info?.ProductVersion)?.Trim();
        return string.IsNullOrEmpty(version) ? fileName : $"{fileName} {version}";
    }

    private string? SourcePath(string source)
    {
        var name = Path.GetFileName(source ?? "");
        if (name.Length == 0 || !name.Equals(source, StringComparison.Ordinal)) return null;
        var path = Path.Combine(FolderPath, name);
        return File.Exists(path) ? path : null;
    }

    // ── What a game has ───────────────────────────────────────────────────────

    public LinuxDeploymentRecord? GetRecord(DetectedGame game) => _records.Find(game, ManagedComponentKind.CustomDll);

    public IReadOnlyList<CustomDllInstall> Installed(DetectedGame game) => GetRecord(game) is { } record ? InstallsOf(record) : [];

    private static IReadOnlyList<CustomDllInstall> InstallsOf(LinuxDeploymentRecord record)
        => record.Files.Select(file =>
        {
            var name = Path.GetFileName(file.Path);
            var source = record.Metadata.GetValueOrDefault(SourceMetaPrefix + name.ToLowerInvariant()) ?? name;
            return new CustomDllInstall(source, name, file.Path, file.Sha256, file.ExistedBeforeInstall);
        }).ToList();

    /// <summary>
    /// Council r1 (blocker 3): the custom DLLs of <paramref name="game"/> whose source in the folder is a restore's bytes it
    /// hasn't approved and doesn't have yet (what the restore review names). Hashes files: off the UI thread.
    /// </summary>
    public IReadOnlyList<Backup.RestoredCustomDlls.Held> HeldRestored(DetectedGame game)
        => _restored is null ? [] : HeldRestored(game, _restored.BeginPass());

    /// <summary>As <see cref="HeldRestored(DetectedGame)"/>, inside one pass over the library (the list read once, each file hashed once).</summary>
    public IReadOnlyList<Backup.RestoredCustomDlls.Held> HeldRestored(DetectedGame game, Backup.RestoredCustomDlls.Pass pass)
    {
        if (_restored is null || pass.NothingHeld) return [];
        var key = LinuxDeploymentRecordStore.GameKey(game);
        var held = new List<Backup.RestoredCustomDlls.Held>();
        foreach (var install in Installed(game))
        {
            try
            {
                var source = Backup.RestoredCustomDlls.DllSource(install.Source);
                if (!pass.MayHold(source) || SourcePath(install.Source) is not { } src || !File.Exists(install.Path)) continue;
                var sha = pass.Hash(src);
                if (pass.Holds(key, source, sha) && !FileHash.HexEquals(pass.Hash(install.Path), sha)) held.Add(new(source, sha));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("custom-dll", "A custom DLL couldn't be read", ex); }
        }
        return held.DistinctBy(h => h.Source, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Council r3 (A4): which of <paramref name="sources"/> (custom DLL folder files about to go into <paramref name="game"/>,
    /// a first install or a new name) hold a restore's bytes the game hasn't approved, as the folder has them now. A list that
    /// can't be read holds every one. Hashes files: off the UI thread.
    /// </summary>
    public IReadOnlyList<Backup.RestoredCustomDlls.Held> HeldToInstall(DetectedGame game, IEnumerable<string> sources)
    {
        if (_restored is null) return [];
        var pass = _restored.BeginPass();
        if (pass.NothingHeld) return [];
        var key = LinuxDeploymentRecordStore.GameKey(game);
        var held = new List<Backup.RestoredCustomDlls.Held>();
        foreach (var name in sources.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var source = Backup.RestoredCustomDlls.DllSource(name);
            if (!pass.MayHold(source) || SourcePath(name) is not { } path) continue;
            try
            {
                var sha = pass.Hash(path);
                if (pass.Holds(key, source, sha)) held.Add(new(source, sha));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("custom-dll", "A custom DLL couldn't be read; it is held", ex);
                held.Add(new(source, ""));
            }
        }
        return held;
    }

    /// <summary>
    /// The review's approval for <paramref name="game"/> of the exact bytes it showed (the next update pass puts them in).
    /// False when it couldn't be saved.
    /// </summary>
    public bool ApproveRestored(DetectedGame game, IEnumerable<Backup.RestoredCustomDlls.Held> held)
        => _restored?.Approve(LinuxDeploymentRecordStore.GameKey(game), held) ?? true;

    /// <summary>The state of each DLL in the game (hashes files: off the UI thread).</summary>
    public IReadOnlyList<(CustomDllInstall Install, CustomDllState State)> States(DetectedGame game)
        => Installed(game).Select(i => (i, StateOf(i))).ToList();

    private CustomDllState StateOf(CustomDllInstall i)
    {
        try
        {
            if (!File.Exists(i.Path)) return CustomDllState.Missing;
            var gameHash = FileHash.Sha256Hex(i.Path);
            var mine = FileHash.HexEquals(gameHash, i.Sha256);
            if (SourcePath(i.Source) is not { } src) return mine ? CustomDllState.SourceMissing : CustomDllState.ChangedOutsideRhi;
            if (FileHash.HexEquals(gameHash, FileHash.Sha256Hex(src))) return CustomDllState.UpToDate;
            return mine ? CustomDllState.UpdatePending : CustomDllState.ChangedOutsideRhi;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("custom-dll", "A custom DLL's state couldn't be read", ex);
            return CustomDllState.ChangedOutsideRhi;
        }
    }

    // A DLL of this bitness fits a game of this architecture; an unknown architecture fits neither (council r1, blocker 4).
    private static bool BitnessMatches(bool is64, PeArchitecture architecture)
        => architecture == (is64 ? PeArchitecture.X64 : PeArchitecture.X86);

    /// <summary>Why nothing can go into the game now (native, no executable folder, no prefix), or null.</summary>
    public static string? IneligibleReason(DetectedGame game)
    {
        if (GameRunners.IsNativeLinux(game)) return NativeLinuxMessage;
        if (RtxEncoreDeploymentService.ResolveBinaryDirectory(game) is null) return BinaryFolderMessage;
        if (string.IsNullOrWhiteSpace(game.PrefixPath) || !Directory.Exists(game.PrefixPath) || !WineRegistryEditor.HasUserHive(game.PrefixPath))
            return PrefixMessage;
        return null;
    }

    // File names other RHI records hold in the game's executable folder (and the game's file ASI Loader moved aside).
    private HashSet<string> HeldNames(DetectedGame game, string binaryDir)
    {
        var held = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in _records.FindAll(game))
        {
            if (record.Component == ManagedComponentKind.CustomDll) continue;
            foreach (var file in record.Files)
                if (string.Equals(Path.GetDirectoryName(Path.GetFullPath(file.Path)), binaryDir, StringComparison.Ordinal))
                    held.Add(Path.GetFileName(file.Path));
            if (UltimateAsiLoaderDeploymentService.HookedPathOf(record) is { } hooked
                && string.Equals(Path.GetDirectoryName(Path.GetFullPath(hooked)), binaryDir, StringComparison.Ordinal))
                held.Add(Path.GetFileName(hooked));
        }
        return held;
    }

    /// <summary>The names <paramref name="game"/> can take a custom DLL under now, and the RHI component holding each other one.</summary>
    public IReadOnlyList<string> FreeNames(DetectedGame game)
    {
        var binaryDir = RtxEncoreDeploymentService.ResolveBinaryDirectory(game);
        var held = binaryDir is null ? [] : HeldNames(game, binaryDir);
        return TargetNames(GameArchitecture.Of(game) == PeArchitecture.X86).Where(n => !held.Contains(n)).ToList();
    }

    // ── Install / remove ──────────────────────────────────────────────────────

    public async Task<ComponentOperationResult> InstallAsync(DetectedGame game, string source, string targetName, CancellationToken cancellationToken = default)
    {
        if (IneligibleReason(game) is { } ineligible) return ComponentOperationResult.Fail(ineligible);
        if (_running.IsRunning(game)) return ComponentOperationResult.Fail(GameRunningMessage);
        if (_overrides.EditRefusal(game.PrefixPath) is { } wineRunning) return ComponentOperationResult.Fail(wineRunning);
        if (CleanTargetName(targetName) is not { } name) return ComponentOperationResult.Fail(BadNamePrefix + targetName);
        if (SourcePath(source) is not { } sourcePath) return ComponentOperationResult.Fail(NotInFolderPrefix + source);
        var (is64, problem) = ReadPe(sourcePath);
        if (problem is not null) return ComponentOperationResult.Fail(UnusablePrefix + problem);
        var architecture = GameArchitecture.Of(game);
        if (architecture == PeArchitecture.Unknown) return ComponentOperationResult.Fail(UnknownBitnessMessage); // council r1: never assumed 64-bit
        if (!BitnessMatches(is64, architecture)) return ComponentOperationResult.Fail(WrongBitnessPrefix + (is64 ? "64-bit DLL, 32-bit game" : "32-bit DLL, 64-bit game"));

        var binaryDir = RtxEncoreDeploymentService.ResolveBinaryDirectory(game)!;
        var record = GetRecord(game);
        var installs = record is null ? [] : InstallsOf(record);
        if (installs.FirstOrDefault(i => i.Source.Equals(source, StringComparison.OrdinalIgnoreCase)) is { } already)
            return ComponentOperationResult.Fail(AlreadyInstalledPrefix + already.InstalledAs);
        if (installs.FirstOrDefault(i => i.InstalledAs.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } taken)
            return ComponentOperationResult.Fail(NameTakenByCustomPrefix + taken.Source);
        if (HeldNames(game, binaryDir).Contains(name)) return ComponentOperationResult.Fail(NameHeldPrefix + name);
        if (record is not null && !string.Equals(record.BinaryDirectory, binaryDir, StringComparison.Ordinal))
            return ComponentOperationResult.Fail(BinaryFolderMessage);
        var target = Path.Combine(binaryDir, name);
        var keep = target + OwnedFileSet.BackupExtension;
        if (File.Exists(target) && File.Exists(keep)) return ComponentOperationResult.Fail(BothThereMessage);
        var keepGameFile = File.Exists(target);
        // Council r3 (A4): a restore's bytes go in only once this game approved them (the picker's confirmation), so a first
        // tick, a new name and rhi-cli alike refuse before the first write. Checked again on the copy that goes in.
        var restoredKey = Backup.RestoredCustomDlls.DllSource(source);
        string? clearedSha = null;
        if (_restored is not null)
        {
            clearedSha = FileHash.Sha256Hex(sourcePath);
            if (_restored.Holds(LinuxDeploymentRecordStore.GameKey(game), restoredKey, clearedSha))
                return ComponentOperationResult.Fail(RestoredHeldPrefix + source);
        }

        var (opened, refusal) = await DeploymentScope.BeginAsync(_journal, "Custom DLL install: " + game.Name, game, ManagedComponentKind.CustomDll, cancellationToken).ConfigureAwait(false);
        if (refusal is not null) return ComponentOperationResult.Fail(refusal);
        await using var scope = opened!;
        WineOverrideRecord? wineOverride = null;
        string? staged = null;
        cancellationToken = OperationCancellation.BeginWrites(cancellationToken);
        try
        {
            var copy = await AtomicFile.StageCopyAsync(sourcePath, target, null, null, cancellationToken).ConfigureAwait(false);
            staged = copy.Path;
            // The snapshot is what goes in: checked whole again (the folder's file may have changed since the check above)
            var (stagedIs64, stagedProblem) = ReadPe(staged);
            if (stagedProblem is not null || !BitnessMatches(stagedIs64, architecture)) throw new InvalidDataException("The custom DLL changed while it was being copied.");
            if (_restored is not null && !FileHash.HexEquals(copy.Sha256, clearedSha)
                && _restored.Holds(LinuxDeploymentRecordStore.GameKey(game), restoredKey, copy.Sha256))
                throw new InvalidDataException("A restored custom DLL came into the folder while it was being copied.");
            if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                wineOverride = await _overrides.EnsureNativeBuiltinAsync(scope.Operation, game.PrefixPath!, name, Path.GetFileName(game.ExecutablePath), cancellationToken).ConfigureAwait(false);
            if (keepGameFile) await KeepAsync(scope, target, keep, cancellationToken).ConfigureAwait(false);
            await scope.PlaceStagedAsync(copy, target, cancellationToken, overwrite: false).ConfigureAwait(false);
            staged = null;

            var next = record is null
                ? new LinuxDeploymentRecord
                {
                    GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.CustomDll,
                    BinaryDirectory = binaryDir, Version = "custom", InstalledAtUtc = DateTime.UtcNow,
                }
                : LinuxDeploymentRecordStore.Clone(record);
            next.Files.Add(new LinuxDeployedFile { Path = target, ExistedBeforeInstall = keepGameFile, Sha256 = copy.Sha256, AllowUserChanges = false });
            next.Metadata[SourceMetaPrefix + name.ToLowerInvariant()] = source;
            if (wineOverride is not null) next.AdditionalWineOverrides.Add(wineOverride);
            _records.Upsert(scope.Stamp(next));
        }
        catch (Exception ex)
        {
            if (staged is not null) FileCleanup.TryDelete(staged);
            var rollback = await scope.RollbackAsync().ConfigureAwait(false);
            if (rollback.Committed) return DeploymentScope.Landed(DisplayName, changedFiles: target);
            if (rollback.RolledBack) _overrides.TryRestore(game.PrefixPath, wineOverride);
            AppLog.Warn("custom-dll", "A custom DLL install failed", ex);
            return ComponentOperationResult.Fail(FailedMessage + DeploymentScope.RollbackNote(rollback));
        }
        await scope.CommitAsync().ConfigureAwait(false);
        return ComponentOperationResult.Ok(InstalledPrefix + name, target);
    }

    /// <summary>Takes one custom DLL out of the game: the game's own file goes back, and the Wine override with it.</summary>
    public async Task<ComponentOperationResult> RemoveAsync(DetectedGame game, string source, CancellationToken cancellationToken = default)
    {
        var record = GetRecord(game);
        var install = record is null ? null : InstallsOf(record).FirstOrDefault(i => i.Source.Equals(source, StringComparison.OrdinalIgnoreCase));
        if (record is null || install is null) return ComponentOperationResult.Fail(NotInstalledMessage);
        if (_running.IsRunning(game)) return ComponentOperationResult.Fail(GameRunningMessage);
        if (_overrides.EditRefusal(game.PrefixPath) is { } wineRunning) return ComponentOperationResult.Fail(wineRunning);
        return await RemoveInstallAsync(game, record, install, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Every custom DLL out of the game (Remove from RHI › Also uninstall, Uninstall game).</summary>
    public async Task<ComponentOperationResult> RemoveAllAsync(DetectedGame game, CancellationToken cancellationToken = default)
    {
        if (GetRecord(game) is null) return ComponentOperationResult.Fail(NotInstalledMessage);
        var notes = new List<string>();
        foreach (var install in Installed(game))
        {
            var result = await RemoveAsync(game, install.Source, cancellationToken).ConfigureAwait(false);
            if (!result.Success) return result;
            notes.Add(result.Message);
        }
        return ComponentOperationResult.Ok(string.Join(" ", notes.Distinct()));
    }

    private async Task<ComponentOperationResult> RemoveInstallAsync(DetectedGame game, LinuxDeploymentRecord record, CustomDllInstall install, CancellationToken cancellationToken)
    {
        var last = record.Files.Count == 1;
        var (opened, refusal) = last
            ? await DeploymentScope.BeginRemovalAsync(_journal, _records, "Custom DLL removal: " + game.Name, game, ManagedComponentKind.CustomDll, cancellationToken).ConfigureAwait(false)
            : await DeploymentScope.BeginAsync(_journal, "Custom DLL removal: " + game.Name, game, ManagedComponentKind.CustomDll, cancellationToken).ConfigureAwait(false);
        if (refusal is not null) return ComponentOperationResult.Fail(refusal);
        await using var scope = opened!;
        var wineOverride = record.AdditionalWineOverrides.FirstOrDefault(o => o.DllName.Equals(Path.GetFileNameWithoutExtension(install.InstalledAs), StringComparison.OrdinalIgnoreCase));
        WineOverrideRestoreResult? restored = null;
        var note = "";
        cancellationToken = OperationCancellation.BeginWrites(cancellationToken);
        try
        {
            var keep = install.Path + OwnedFileSet.BackupExtension;
            var changedByHand = File.Exists(install.Path)
                && !FileHash.HexEquals(await FileHash.Sha256HexAsync(install.Path, cancellationToken).ConfigureAwait(false), install.Sha256);
            if (changedByHand) note = ChangedKeptNote; // the user's file now: kept, with the override it needs
            else
            {
                if (File.Exists(install.Path)) await scope.DeleteAsync(install.Path, cancellationToken).ConfigureAwait(false);
                if (install.KeptGameFile && File.Exists(keep)) await RestoreKeptAsync(scope, keep, install.Path, cancellationToken).ConfigureAwait(false);
                restored = await _overrides.RestoreAsync(scope.Operation, game.PrefixPath!, wineOverride, cancellationToken).ConfigureAwait(false);
            }
            if (last) _records.Remove(game, ManagedComponentKind.CustomDll);
            else
            {
                var next = LinuxDeploymentRecordStore.Clone(record);
                next.Files.RemoveAll(f => f.Path == install.Path);
                next.Metadata.Remove(SourceMetaPrefix + install.InstalledAs.ToLowerInvariant());
                if (wineOverride is not null) next.AdditionalWineOverrides.RemoveAll(o => o.DllName.Equals(wineOverride.DllName, StringComparison.OrdinalIgnoreCase));
                _records.Upsert(scope.Stamp(next));
            }
        }
        catch (Exception ex)
        {
            var rollback = last
                ? await scope.RollbackRemovalAsync(_records, game, record, "custom-dll").ConfigureAwait(false)
                : await scope.RollbackAsync().ConfigureAwait(false);
            if (rollback.Committed) return DeploymentScope.Landed(DisplayName, removal: true);
            if (rollback.RolledBack && restored?.Outcome == WineOverrideRestoreOutcome.Restored) _overrides.TryReapply(game.PrefixPath, wineOverride);
            AppLog.Warn("custom-dll", "A custom DLL removal failed", ex);
            return ComponentOperationResult.Fail(FailedMessage + DeploymentScope.RollbackNote(rollback));
        }
        await scope.CommitAsync().ConfigureAwait(false);
        return ComponentOperationResult.Ok(RemovedMessage + note + WineDllOverrideService.KeptValueNotes(restored));
    }

    // A file RHI did not write is renamed to <name>.original (both tracked, the kept bytes declared first).
    private static async Task KeepAsync(DeploymentScope scope, string target, string keep, CancellationToken cancellationToken)
    {
        await scope.TrackAsync(target, cancellationToken).ConfigureAwait(false);
        await scope.TrackAsync(keep, cancellationToken).ConfigureAwait(false);
        await scope.DeclareWriteAsync(keep, scope.Files.Find(target)!.PreSha256!, cancellationToken).ConfigureAwait(false);
        AtomicFile.Rename(target, keep);
    }

    private static async Task RestoreKeptAsync(DeploymentScope scope, string kept, string target, CancellationToken cancellationToken)
    {
        await scope.TrackAsync(kept, cancellationToken).ConfigureAwait(false);
        await scope.TrackAsync(target, cancellationToken).ConfigureAwait(false);
        await scope.DeclareWriteAsync(target, scope.Files.Find(kept)!.PreSha256!, cancellationToken).ConfigureAwait(false);
        AtomicFile.Rename(kept, target, overwrite: true);
    }

    // ── Updates ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Copies a newer folder file over RHI's own copy in every game of <paramref name="games"/> that has it (the caller leaves
    /// hidden games out; running games wait for the next pass). A copy changed by hand is left alone; a deleted one is not put
    /// back: it is dropped, and the game's own file returns from its .original.
    /// </summary>
    public async Task<CustomDllUpdateResult> UpdateAllAsync(IEnumerable<DetectedGame> games, CancellationToken cancellationToken = default)
    {
        int checkedGames = 0, updated = 0, failed = 0, dropped = 0;
        var snapshots = new Dictionary<string, Snapshot?>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var game in games)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Council r1 (blocker 4): a native Linux game (one switched to its native build keeps its record) gets no
                // replace, removal or Wine override change; checked before anything else
                if (GameRunners.IsNativeLinux(game) || GetRecord(game) is null || _running.IsRunning(game)) continue;
                checkedGames++;
                var architecture = GameArchitecture.Of(game); // Unknown matches neither bitness (council r1)
                foreach (var install in Installed(game))
                {
                    try
                    {
                        if (!File.Exists(install.Path))
                        {
                            if (_overrides.EditRefusal(game.PrefixPath) is not null) continue;
                            if (!DeletedByHand(game, install)) continue; // council r2 (should 7): can't tell, so the record stays whole
                            var gone = await RemoveInstallAsync(game, GetRecord(game)!, install, cancellationToken).ConfigureAwait(false);
                            if (gone.Success) dropped++; else failed++;
                            continue;
                        }
                        if (!snapshots.TryGetValue(install.Source, out var snapshot))
                            snapshots[install.Source] = snapshot = await SnapshotAsync(install.Source, cancellationToken).ConfigureAwait(false);
                        if (snapshot is null) continue; // missing, unfinished or unusable: shown in the ⚙, tried again next time
                        var gameHash = await FileHash.Sha256HexAsync(install.Path, cancellationToken).ConfigureAwait(false);
                        if (FileHash.HexEquals(gameHash, snapshot.Sha256) || !FileHash.HexEquals(gameHash, install.Sha256)) continue; // current, or changed by hand
                        if (!BitnessMatches(snapshot.Is64Bit, architecture)) { failed++; continue; } // Sol r1 S7: never the other bitness
                        if (_restored?.Holds(LinuxDeploymentRecordStore.GameKey(game), Backup.RestoredCustomDlls.DllSource(install.Source), snapshot.Sha256) == true) continue; // council r1: not approved
                        if (await UpdateInstallAsync(game, install, snapshot, cancellationToken).ConfigureAwait(false)) updated++; else failed++;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        AppLog.Warn("custom-dll", "A custom DLL update failed", ex);
                        failed++;
                    }
                }
            }
        }
        finally
        {
            foreach (var snapshot in snapshots.Values) if (snapshot is not null) FileCleanup.TryDelete(snapshot.Path);
        }
        if (updated + failed + dropped > 0)
            AppLog.Current?.Write("custom-dll", $"Update pass: {checkedGames} games checked, {updated} updated, {failed} failed, {dropped} removed by hand");
        return new CustomDllUpdateResult(checkedGames, updated, failed, dropped);
    }

    /// <summary>
    /// Council r2 (should 7): a custom DLL missing from the game was deleted by the user only when RHI can tell: the game is
    /// not in a safe mode launch (its gate, or a file set aside beside the DLL after a restart), the game is where the record
    /// says (its folder didn't move), and the recorded folder is there and readable (not a drive that isn't plugged in).
    /// </summary>
    internal static bool DeletedByHand(DetectedGame game, CustomDllInstall install)
    {
        if (SafeModeGate.IsActive(game) || SafeModeGate.PathRefusal(install.Path) is not null) return false;
        if (File.Exists(install.Path + SafeModeService.Suffix) || File.Exists(install.Path + SafeModeService.NewcomerSuffix)) return false;
        var folder = Path.GetDirectoryName(install.Path);
        if (string.IsNullOrWhiteSpace(folder) || string.IsNullOrWhiteSpace(game.BinaryDirectory)) return false;
        if (PathIdentity.Canonicalize(folder) != PathIdentity.Canonicalize(game.BinaryDirectory)) return false;
        try
        {
            if (!Directory.Exists(folder)) return false;
            using var entries = Directory.EnumerateFileSystemEntries(folder).GetEnumerator();
            _ = entries.MoveNext(); // readable
            return string.IsNullOrWhiteSpace(game.ExecutablePath) || File.Exists(game.ExecutablePath); // the game itself is there
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("custom-dll", "A game's folder couldn't be read; its custom DLLs are kept as recorded", ex);
            return false;
        }
    }

    private sealed record Snapshot(string Path, string Sha256, bool Is64Bit);

    /// <summary>
    /// Sol r1 S6: a copy of the folder's file in its staging folder, checked whole, and kept only when the file didn't change
    /// while it was copied (size and modification time before and after). Every game gets these same bytes. Null when there is
    /// no usable file now.
    /// </summary>
    private async Task<Snapshot?> SnapshotAsync(string source, CancellationToken cancellationToken)
    {
        if (SourcePath(source) is not { } path) return null;
        var before = new FileInfo(path);
        var (size, stamp) = (before.Length, before.LastWriteTimeUtc);
        var staging = Path.Combine(FolderPath, ".staging");
        Directory.CreateDirectory(staging);
        var target = Path.Combine(staging, Guid.NewGuid().ToString("N") + ".bin");
        var sha = await AtomicFile.CopyAsync(path, target, null, cancellationToken).ConfigureAwait(false);
        var after = new FileInfo(path);
        var (is64, problem) = ReadPe(target);
        if (after.Length != size || after.LastWriteTimeUtc != stamp || problem is not null)
        {
            FileCleanup.TryDelete(target);
            if (problem is not null) AppLog.Current?.Write("custom-dll", $"{source} not used yet: {problem}");
            return null;
        }
        return new Snapshot(target, sha, is64);
    }

    private async Task<bool> UpdateInstallAsync(DetectedGame game, CustomDllInstall install, Snapshot snapshot, CancellationToken cancellationToken)
    {
        var (opened, refusal) = await DeploymentScope.BeginAsync(_journal, "Custom DLL update: " + game.Name, game, ManagedComponentKind.CustomDll, cancellationToken).ConfigureAwait(false);
        if (refusal is not null) return false;
        await using var scope = opened!;
        cancellationToken = OperationCancellation.BeginWrites(cancellationToken);
        try
        {
            var sha = await scope.PlaceCopyAsync(snapshot.Path, install.Path, cancellationToken, snapshot.Sha256).ConfigureAwait(false);
            var next = LinuxDeploymentRecordStore.Clone(GetRecord(game)!);
            next.Files.First(f => f.Path == install.Path).Sha256 = sha;
            next.Metadata["CustomDll.UpdatedUtc"] = DateTime.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
            _records.Upsert(scope.Stamp(next));
        }
        catch (Exception ex)
        {
            var rollback = await scope.RollbackAsync().ConfigureAwait(false);
            AppLog.Warn("custom-dll", "A custom DLL update failed", ex);
            return rollback.Committed;
        }
        await scope.CommitAsync().ConfigureAwait(false);
        return true;
    }
}
