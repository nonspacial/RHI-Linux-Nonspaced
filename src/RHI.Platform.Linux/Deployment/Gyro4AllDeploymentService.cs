using System.IO.Compression;
using System.Text.Json;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Paths;

namespace RHI.Platform.Linux.Deployment;

/// <summary>A Gyro4All copy in the game folder that RHI has no record of (Manage with RHI takes it over).</summary>
public sealed record Gyro4AllManualInstall(string Name, string? Version);

/// <summary>Why Gyro4All can't apply to a game (none: it can).</summary>
public enum Gyro4AllRefusal { None, NativeLinux, AntiCheat, Architecture }

/// <summary>The game's own Visual C++ runtime files older than Gyro4All needs, and whether the prefix's own copies are newer.</summary>
public sealed record Gyro4AllRuntimeStatus(IReadOnlyList<(string Name, string Version)> Old, bool SystemOk, IReadOnlyList<string> Renamed);

/// <summary>
/// #365 (upstream 2.9.6.6 <c>Gyro4AllService</c>): Gyro4All (gfgerard/Gyro4All, MIT) per game — <c>winmm.dll</c>,
/// <c>version.dll</c> or <c>gyro4all.asi</c> (an ASI loader loads it) plus its <c>Gyro4All</c> folder beside the game's exe,
/// from the newest GitHub release checked against the release's <c>SHA256SUMS.txt</c>. Its settings (<c>gyrolib.ini</c>,
/// <c>Gyro4All.ini</c>) are never overwritten, so they survive updates. "Manage with RHI" takes over a copy installed by
/// hand. An app-local Visual C++ runtime older than 14.40 (Alan Wake 2 ships 14.34) crashes it: RHI offers to rename those
/// files (kept as <c>.gyro4all-original</c>) when the prefix's own copies are newer, and puts them back on removal. Every
/// change is one journaled operation on Gyro4All's record; a proxy name gets its per-game Wine override.
/// </summary>
public sealed class Gyro4AllDeploymentService
{
    public const string DisplayName = "Gyro4All";
    public const string DefaultName = "winmm.dll";
    public const string AlternateName = "version.dll";
    public const string AsiName = "gyro4all.asi";
    /// <summary>Every name Gyro4All can go in as, in the order the ⚙ lists them (upstream).</summary>
    public static readonly IReadOnlyList<string> InstallNames = [DefaultName, AlternateName, AsiName];
    public const string FolderName = "Gyro4All";
    public const string RepositoryUrl = "https://github.com/gfgerard/Gyro4All";
    public const string GamesUrl = "https://gfgerard.github.io/Gyro4All/GAMES.html";
    public const string ReleasesApiUrl = "https://api.github.com/repos/gfgerard/Gyro4All/releases/latest";
    private const string ZipDllEntry = "winmm.dll";
    private const string SumsAssetName = "SHA256SUMS.txt";
    /// <summary>The mod's own settings (created at runtime): never overwritten, kept on update.</summary>
    public static readonly IReadOnlyList<string> SettingsFiles = ["gyrolib.ini", "Gyro4All.ini"];
    /// <summary>The runtime files Gyro4All says to rename (its log: VCRUNTIME140 is "not known to break it").</summary>
    public static readonly IReadOnlyList<string> RuntimeDllNames = ["msvcp140.dll", "msvcp140_2.dll"];
    public const string RuntimeBackupSuffix = ".gyro4all-original";
    private static readonly Version MinRuntime = new(14, 40);

    private const string MetaName = "Gyro4All.Name";
    private const string MetaAdopted = "Gyro4All.Adopted";
    private const string MetaRuntimes = "Gyro4All.RenamedRuntimes";

    // Fixed messages (PT-BR presentation pairs in the language files).
    public const string NativeLinuxMessage = "Gyro4All is a Windows DLL; it does not apply to a native Linux game.";
    public const string AntiCheatMessage = "Blocked: this game uses anti-cheat, and Gyro4All is for offline single-player games only.";
    public const string ArchitectureMessage = "Gyro4All needs a detected 32-bit or 64-bit Windows executable.";
    public const string NoPrefixMessage = "Start the Windows game once so its Wine/Proton prefix exists before installing Gyro4All.";
    public const string NotInstalledMessage = "Gyro4All is not installed by RHI in this game.";
    public const string AlreadyInstalledMessage = "Gyro4All is already installed by RHI in this game.";
    public const string NameNotOfferedPrefix = "Gyro4All can only be installed as winmm.dll, version.dll or gyro4all.asi: ";
    public const string InTheWayPrefix = "A file RHI did not place is in the way, so nothing was changed: ";
    public const string HandInstalledPrefix = "Gyro4All is already in this game folder (installed by hand). Use Manage with RHI to take it over: ";
    public const string NoManualCopyMessage = "No Gyro4All copy was found in the game folder.";
    public const string InstalledPrefix = "Gyro4All installed: ";
    public const string UpdatedPrefix = "Gyro4All updated, with its settings kept: ";
    public const string UpToDatePrefix = "Gyro4All is up to date: ";
    public const string UpdateAvailablePrefix = "Gyro4All update available: ";
    public const string CouldNotCheckPrefix = "Gyro4All: the latest release could not be checked: ";
    public const string AdoptedPrefix = "RHI manages the Gyro4All copy that was in the game folder now; Update brings it to the newest release: ";
    public const string RemovedMessage = "Gyro4All removed.";
    public const string KeptPrefix = " Left in place (Gyro4All's own settings and logs, or files changed since): ";
    public const string ChangedPrefix = "Gyro4All was left as it is: its files changed since RHI installed them: ";
    public const string DownloadFailedPrefix = "Gyro4All download failed; nothing was changed: ";
    public const string NoChecksumMessage = "The Gyro4All release has no checksum for its zip, so the download was refused.";
    public const string DigestMismatchMessage = "GitHub's checksum for the Gyro4All zip and the release's SHA256SUMS.txt disagree, so the download was refused.";
    public const string NotGyro4AllMessage = "The Gyro4All release's DLL does not say it is Gyro4All, so it was refused.";
    public const string RuntimesRenamedPrefix = "The game's older Visual C++ runtime files were renamed so the newer ones load (they come back when you remove Gyro4All): ";
    public const string RuntimesSystemOldMessage = "The Wine prefix's own Visual C++ runtime is missing or older than 14.40, so the game's copies were left as they are. Install the Visual C++ 2015-2022 runtime in the prefix first (winetricks vcrun2022).";
    public const string NoOldRuntimesMessage = "The game has no Visual C++ runtime files older than Gyro4All needs.";
    public const string RuntimesRestoredNote = " The game's Visual C++ runtime files are back.";

    private readonly HttpClient _http;
    private readonly LinuxDeploymentRecordStore _records;
    private readonly WineDllOverrideService _overrides;
    private readonly DeploymentJournal? _journal;
    private readonly string _cacheRoot;

    public Gyro4AllDeploymentService(HttpClient http, LinuxDeploymentRecordStore records, WineDllOverrideService overrides,
        DeploymentJournal? journal = null, string? cacheRoot = null)
    {
        _http = http;
        _records = records;
        _overrides = overrides;
        _journal = journal;
        _cacheRoot = cacheRoot ?? Path.Combine(LinuxPaths.RhiCache, "gyro4all");
    }

    public LinuxDeploymentRecord? GetRecord(DetectedGame game) => _records.Find(game, ManagedComponentKind.Gyro4All);

    public string? InstalledName(DetectedGame game) => GetRecord(game)?.Metadata.GetValueOrDefault(MetaName);

    /// <summary>The file's version resource says it is Gyro4All (upstream <c>IsGyro4AllFile</c>).</summary>
    public static bool IsGyro4AllFile(string path)
        => PeVersionReader.Read(path) is { ProductName: { } product } && product.Trim().Equals("Gyro4All", StringComparison.OrdinalIgnoreCase);

    /// <summary>A Gyro4All copy beside the game's exe that RHI has no record of, or null.</summary>
    public Gyro4AllManualInstall? FindManualInstall(DetectedGame game)
    {
        if (GetRecord(game) is not null || game.BinaryDirectory is not { } dir || !Directory.Exists(dir)) return null;
        foreach (var name in InstallNames)
            if (ReShadeDeploymentService.FindFileCaseInsensitive(dir, name) is { } path && IsGyro4AllFile(path))
                return new Gyro4AllManualInstall(Path.GetFileName(path), PeVersionReader.Read(path)?.FileVersion?.Trim());
        return null;
    }

    /// <summary>Why Gyro4All cannot go into this game at all, or null.</summary>
    public static string? EligibilityRefusal(DetectedGame game) => Refusal(game) switch
    {
        Gyro4AllRefusal.NativeLinux => NativeLinuxMessage,
        Gyro4AllRefusal.AntiCheat => AntiCheatMessage,
        Gyro4AllRefusal.Architecture => ArchitectureMessage,
        _ => null,
    };

    /// <summary>Why Gyro4All can't apply to the game, as a kind (code review R8: the ⚙ reads this, never the text).</summary>
    public static Gyro4AllRefusal Refusal(DetectedGame game)
    {
        if (GameRunners.IsNativeLinux(game)) return Gyro4AllRefusal.NativeLinux;
        if (game.OnAntiCheatList) return Gyro4AllRefusal.AntiCheat; // upstream: blocked (offline single-player games only)
        if (string.IsNullOrWhiteSpace(game.BinaryDirectory) || !Directory.Exists(game.BinaryDirectory)
            || GameArchitecture.Of(game) is not (PeArchitecture.X86 or PeArchitecture.X64))
            return Gyro4AllRefusal.Architecture;
        return Gyro4AllRefusal.None;
    }

    // ── install / update ──────────────────────────────────────────────────────────────────────────────────────────

    public async Task<ComponentOperationResult> InstallAsync(DetectedGame game, string name, CancellationToken cancellationToken = default)
    {
        if (GetRecord(game) is not null) return ComponentOperationResult.Fail(AlreadyInstalledMessage);
        if (EligibilityRefusal(game) is { } refused) return ComponentOperationResult.Fail(refused);
        var chosen = InstallNames.FirstOrDefault(n => n.Equals(Path.GetFileName(name?.Trim() ?? ""), StringComparison.OrdinalIgnoreCase));
        if (chosen is null) return ComponentOperationResult.Fail(NameNotOfferedPrefix + name);
        if (ReservedDllNames.IsReserved(game.Name, chosen)) return ComponentOperationResult.Fail(UltimateAsiLoaderDeploymentService.ReservedNamePrefix + chosen); // #364
        var dir = game.BinaryDirectory!;
        var target = Path.Combine(dir, chosen);
        if (ReShadeDeploymentService.FindFileCaseInsensitive(dir, chosen) is { } existing)
            return ComponentOperationResult.Fail((IsGyro4AllFile(existing) ? HandInstalledPrefix : InTheWayPrefix) + existing);
        var proxy = chosen != AsiName;
        if (proxy && _overrides.EditRefusal(game.PrefixPath) is { } wineRunning) return ComponentOperationResult.Fail(wineRunning);
        if (proxy && (string.IsNullOrWhiteSpace(game.PrefixPath) || !Directory.Exists(game.PrefixPath)))
            return ComponentOperationResult.Fail(NoPrefixMessage);

        Staged staged;
        try { staged = await StageAsync(GameArchitecture.Of(game) == PeArchitecture.X86, cancellationToken).ConfigureAwait(false); }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or UntrustedDownloadException or JsonException)
        {
            AppLog.Warn("gyro4all", "The Gyro4All download failed", ex);
            return new ComponentOperationResult(false, DownloadFailedPrefix + ex.Message, SourceUnavailable: ex is HttpRequestException or TaskCanceledException);
        }
        try
        {
            foreach (var (relative, _) in staged.Files)
                if (!IsSettings(relative) && File.Exists(Path.Combine(dir, relative))) return ComponentOperationResult.Fail(InTheWayPrefix + Path.Combine(dir, relative));

            var (opened, journalRefusal) = await DeploymentScope.BeginAsync(_journal, "Gyro4All install: " + game.Name, game, ManagedComponentKind.Gyro4All, cancellationToken).ConfigureAwait(false);
            if (journalRefusal is not null) return ComponentOperationResult.Fail(journalRefusal);
            await using var scope = opened!;
            cancellationToken = OperationCancellation.BeginWrites(cancellationToken);
            WineOverrideRecord? wineOverride = null;
            try
            {
                var files = new List<LinuxDeployedFile>
                {
                    new() { Path = target, Sha256 = await scope.PlaceCopyAsync(staged.Dll, target, CancellationToken.None, overwrite: false).ConfigureAwait(false) }
                };
                files.AddRange(await PlaceFolderAsync(scope, staged, dir, record: null).ConfigureAwait(false));
                if (proxy)
                    wineOverride = await _overrides.EnsureNativeBuiltinAsync(scope.Operation, game.PrefixPath!, chosen, Path.GetFileName(game.ExecutablePath), CancellationToken.None).ConfigureAwait(false);
                var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [MetaName] = chosen };
                VerifiedDownload.Record(metadata, staged.ArchiveSha256, digestVerified: true);
                _records.Upsert(scope.Stamp(new LinuxDeploymentRecord
                {
                    GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.Gyro4All,
                    BinaryDirectory = dir, SourceUrl = staged.Url, Version = staged.Version, InstalledAtUtc = DateTime.UtcNow,
                    WineOverride = wineOverride, Files = files, Metadata = metadata
                }));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
            {
                var rollback = await scope.RollbackAsync().ConfigureAwait(false);
                if (rollback.Committed) return DeploymentScope.Landed(DisplayName);
                if (rollback.RolledBack) _overrides.TryRestore(game.PrefixPath, wineOverride);
                return ComponentOperationResult.Fail("Gyro4All install rolled back: " + ex.Message + DeploymentScope.RollbackNote(rollback));
            }
            await scope.CommitAsync().ConfigureAwait(false);
            return ComponentOperationResult.Ok(InstalledPrefix + staged.Version + " (" + chosen + ")", target);
        }
        finally { DeleteStaging(staged.Folder); }
    }

    public async Task<ManagedUpdateCheck> CheckUpdateAsync(DetectedGame game, CancellationToken cancellationToken = default)
    {
        if (GetRecord(game) is not { } record) return new ManagedUpdateCheck(false, false, NotInstalledMessage);
        try
        {
            var latest = (await LatestReleaseAsync(cancellationToken).ConfigureAwait(false)).Version;
            var update = !string.Equals(latest, record.Version, StringComparison.OrdinalIgnoreCase);
            return new ManagedUpdateCheck(true, update, (update ? UpdateAvailablePrefix + latest : UpToDatePrefix + record.Version), record.Version, latest);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or UntrustedDownloadException or JsonException)
        {
            return new ManagedUpdateCheck(true, false, CouldNotCheckPrefix + ex.Message, record.Version, CouldNotCheck: true);
        }
    }

    /// <summary>Brings RHI's Gyro4All to the newest release: its files replaced (one changed since refuses first), its settings kept.</summary>
    public async Task<ComponentOperationResult> UpdateAsync(DetectedGame game, CancellationToken cancellationToken = default)
    {
        if (GameRunners.IsNativeLinux(game)) return ComponentOperationResult.Fail(NativeLinuxMessage); // council r1: before any change
        if (GetRecord(game) is not { } record) return ComponentOperationResult.Fail(NotInstalledMessage);
        if (Changed(record) is { Count: > 0 } changed) return ComponentOperationResult.Fail(ChangedPrefix + string.Join(", ", changed));
        var name = record.Metadata.GetValueOrDefault(MetaName) ?? DefaultName;
        Staged staged;
        try { staged = await StageAsync(GameArchitecture.Of(game) == PeArchitecture.X86, cancellationToken).ConfigureAwait(false); }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or UntrustedDownloadException or JsonException)
        {
            return new ComponentOperationResult(false, DownloadFailedPrefix + ex.Message, SourceUnavailable: ex is HttpRequestException or TaskCanceledException);
        }
        try
        {
            if (string.Equals(staged.Version, record.Version, StringComparison.OrdinalIgnoreCase) && record.Metadata.GetValueOrDefault(MetaAdopted) != "1")
                return ComponentOperationResult.Ok(UpToDatePrefix + record.Version);
            var dir = record.BinaryDirectory;
            foreach (var (relative, _) in staged.Files)
            {
                var path = Path.Combine(dir, relative);
                if (!IsSettings(relative) && File.Exists(path) && !record.Files.Any(f => PathIdentity.AreSame(f.Path, path)))
                    return ComponentOperationResult.Fail(InTheWayPrefix + path);
            }
            var (opened, journalRefusal) = await DeploymentScope.BeginAsync(_journal, "Gyro4All update: " + game.Name, game, ManagedComponentKind.Gyro4All, cancellationToken).ConfigureAwait(false);
            if (journalRefusal is not null) return ComponentOperationResult.Fail(journalRefusal);
            await using var scope = opened!;
            cancellationToken = OperationCancellation.BeginWrites(cancellationToken);
            var updated = LinuxDeploymentRecordStore.Clone(record);
            try
            {
                var target = Path.Combine(dir, name);
                var files = new List<LinuxDeployedFile> { new() { Path = target, Sha256 = await scope.PlaceCopyAsync(staged.Dll, target, CancellationToken.None).ConfigureAwait(false) } };
                files.AddRange(await PlaceFolderAsync(scope, staged, dir, record).ConfigureAwait(false));
                // A file the new release no longer has goes (it held RHI's bytes: checked above).
                foreach (var old in record.Files.Where(f => !files.Any(n => PathIdentity.AreSame(n.Path, f.Path))))
                    await scope.DeleteAsync(old.Path, CancellationToken.None).ConfigureAwait(false);
                updated.Files = files;
                updated.Version = staged.Version;
                updated.SourceUrl = staged.Url;
                updated.Metadata.Remove(MetaAdopted);
                VerifiedDownload.Record(updated.Metadata, staged.ArchiveSha256, digestVerified: true);
                _records.Upsert(scope.Stamp(updated));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
            {
                var rollback = await scope.RollbackAsync().ConfigureAwait(false);
                if (rollback.Committed) return DeploymentScope.Landed(DisplayName);
                return ComponentOperationResult.Fail("Gyro4All update rolled back: " + ex.Message + DeploymentScope.RollbackNote(rollback));
            }
            await scope.CommitAsync().ConfigureAwait(false);
            return ComponentOperationResult.Ok(UpdatedPrefix + staged.Version);
        }
        finally { DeleteStaging(staged.Folder); }
    }

    // ── Manage with RHI ───────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Takes over a Gyro4All copy installed by hand (upstream "Manage with RHI"): its DLL and the files in its Gyro4All
    /// folder (not its settings) are listed as RHI's, so Update brings it to the newest release and Remove takes it out.
    /// </summary>
    public async Task<ComponentOperationResult> AdoptAsync(DetectedGame game, CancellationToken cancellationToken = default)
    {
        if (FindManualInstall(game) is not { } found) return ComponentOperationResult.Fail(NoManualCopyMessage);
        var dir = game.BinaryDirectory!;
        var files = new List<LinuxDeployedFile>();
        var dll = Path.Combine(dir, found.Name);
        files.Add(new LinuxDeployedFile { Path = dll, Sha256 = await FileHash.Sha256HexAsync(dll, cancellationToken).ConfigureAwait(false) });
        var folder = Path.Combine(dir, FolderName);
        if (Directory.Exists(folder))
            foreach (var file in SafeFileEnumeration.Files(folder, "*", ignoreInaccessible: true).Where(f => !IsSettings(Path.GetRelativePath(dir, f)) && !f.EndsWith(".log", StringComparison.OrdinalIgnoreCase)))
                files.Add(new LinuxDeployedFile { Path = file, Sha256 = await FileHash.Sha256HexAsync(file, cancellationToken).ConfigureAwait(false) });
        var (opened, journalRefusal) = await DeploymentScope.BeginAsync(_journal, "Gyro4All take-over: " + game.Name, game, ManagedComponentKind.Gyro4All, cancellationToken).ConfigureAwait(false);
        if (journalRefusal is not null) return ComponentOperationResult.Fail(journalRefusal);
        await using var scope = opened!;
        _records.Upsert(scope.Stamp(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.Gyro4All,
            BinaryDirectory = dir, Version = string.IsNullOrWhiteSpace(found.Version) ? "?" : found.Version!, InstalledAtUtc = DateTime.UtcNow,
            Files = files, Metadata = new(StringComparer.OrdinalIgnoreCase) { [MetaName] = found.Name, [MetaAdopted] = "1" }
        }));
        await scope.CommitAsync().ConfigureAwait(false);
        return ComponentOperationResult.Ok(AdoptedPrefix + found.Name);
    }

    // ── remove ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Removes RHI's Gyro4All files (and its Wine override), puts back the Visual C++ runtime files it renamed, and leaves
    /// Gyro4All's own settings and logs (named). A file RHI placed that changed since refuses the removal.
    /// </summary>
    public async Task<ComponentOperationResult> RemoveAsync(DetectedGame game, CancellationToken cancellationToken = default)
    {
        if (GetRecord(game) is not { } record) return ComponentOperationResult.Fail(NotInstalledMessage);
        if (Changed(record) is { Count: > 0 } changed) return ComponentOperationResult.Fail(ChangedPrefix + string.Join(", ", changed));
        if (record.WineOverride is not null && _overrides.EditRefusal(game.PrefixPath) is { } wineRunning) return ComponentOperationResult.Fail(wineRunning);
        var (opened, refusal) = await DeploymentScope.BeginRemovalAsync(_journal, _records, "Gyro4All removal: " + game.Name, game, ManagedComponentKind.Gyro4All, cancellationToken).ConfigureAwait(false);
        if (refusal is not null) return ComponentOperationResult.Fail(refusal);
        await using var scope = opened!;
        _ = OperationCancellation.BeginWrites(cancellationToken);
        var restored = false;
        try
        {
            foreach (var file in record.Files) await scope.DeleteAsync(file.Path, CancellationToken.None).ConfigureAwait(false);
            restored = await RestoreRuntimesAsync(scope, record).ConfigureAwait(false);
            if (record.WineOverride is not null)
                await _overrides.RestoreAsync(scope.Operation, game.PrefixPath!, record.WineOverride, CancellationToken.None).ConfigureAwait(false);
            _records.Remove(game, ManagedComponentKind.Gyro4All); // the commit point
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            var rollback = await scope.RollbackRemovalAsync(_records, game, record, "gyro4all").ConfigureAwait(false);
            if (rollback.Committed) return DeploymentScope.Landed(DisplayName, removal: true);
            return ComponentOperationResult.Fail("Gyro4All removal rolled back: " + ex.Message + DeploymentScope.RollbackNote(rollback));
        }
        await scope.CommitAsync().ConfigureAwait(false);
        var folder = Path.Combine(record.BinaryDirectory, FolderName);
        foreach (var sub in record.Files.Select(f => Path.GetDirectoryName(f.Path)!).Where(d => d.StartsWith(folder, StringComparison.Ordinal)).Distinct().OrderByDescending(d => d.Length))
            FileCleanup.TryDeleteEmptyDirectory(sub);
        FileCleanup.TryDeleteEmptyDirectory(folder);
        var kept = Directory.Exists(folder) ? SafeFileEnumeration.Files(folder, "*", ignoreInaccessible: true).ToList() : [];
        return ComponentOperationResult.Ok(RemovedMessage + (restored ? RuntimesRestoredNote : "") + (kept.Count > 0 ? KeptPrefix + string.Join(", ", kept) : ""));
    }

    // ── the game's own Visual C++ runtime ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The game's <c>msvcp140.dll</c> / <c>msvcp140_2.dll</c> beside its exe that are older than 14.40, and whether the Wine
    /// prefix's own copies (system32 for a 64-bit game, syswow64 for a 32-bit one) are 14.40 or newer, so renaming the
    /// game's lets those load (upstream checks Windows' System32 / SysWOW64).
    /// </summary>
    public Gyro4AllRuntimeStatus CheckRuntimes(DetectedGame game)
    {
        var old = new List<(string, string)>();
        if (game.BinaryDirectory is { } dir && Directory.Exists(dir))
            foreach (var name in RuntimeDllNames)
                if (ReShadeDeploymentService.FindFileCaseInsensitive(dir, name) is { } path && RuntimeVersion(path) is { } version && version < MinRuntime)
                    old.Add((Path.GetFileName(path), version.ToString()));
        var systemOk = false;
        if (!string.IsNullOrWhiteSpace(game.PrefixPath))
        {
            var system = Path.Combine(game.PrefixPath, "drive_c", "windows", GameArchitecture.Of(game) == PeArchitecture.X86 ? "syswow64" : "system32");
            systemOk = RuntimeDllNames.All(name => ReShadeDeploymentService.FindFileCaseInsensitive(system, name) is { } path
                                                   && RuntimeVersion(path) is { } version && version >= MinRuntime);
        }
        var renamed = (GetRecord(game)?.Metadata.GetValueOrDefault(MetaRuntimes) ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries);
        return new Gyro4AllRuntimeStatus(old, systemOk, renamed);
    }

    private static Version? RuntimeVersion(string path)
        => PeVersionReader.Read(path)?.FixedFileVersion is { } v && (v.Major != 0 || v.Minor != 0) ? new Version(v.Major, v.Minor) : null;

    /// <summary>Renames the game's old runtime files to <c>.gyro4all-original</c> (Gyro4All's record lists them, so removal puts them back).</summary>
    public async Task<ComponentOperationResult> RenameOldRuntimesAsync(DetectedGame game, CancellationToken cancellationToken = default)
    {
        if (GetRecord(game) is not { } record) return ComponentOperationResult.Fail(NotInstalledMessage);
        var status = CheckRuntimes(game);
        if (status.Old.Count == 0) return ComponentOperationResult.Ok(NoOldRuntimesMessage);
        if (!status.SystemOk) return ComponentOperationResult.Fail(RuntimesSystemOldMessage);
        var (opened, journalRefusal) = await DeploymentScope.BeginAsync(_journal, "Gyro4All runtimes: " + game.Name, game, ManagedComponentKind.Gyro4All, cancellationToken).ConfigureAwait(false);
        if (journalRefusal is not null) return ComponentOperationResult.Fail(journalRefusal);
        await using var scope = opened!;
        cancellationToken = OperationCancellation.BeginWrites(cancellationToken);
        var updated = LinuxDeploymentRecordStore.Clone(record);
        var renamed = status.Renamed.ToList();
        try
        {
            foreach (var (name, _) in status.Old)
            {
                var path = Path.Combine(record.BinaryDirectory, name);
                var backup = path + RuntimeBackupSuffix;
                if (File.Exists(backup)) throw new IOException(InTheWayPrefix + backup);
                await scope.TrackAsync(path, CancellationToken.None).ConfigureAwait(false);
                await scope.TrackAsync(backup, CancellationToken.None).ConfigureAwait(false);
                await scope.DeclareWriteAsync(backup, scope.Files.Find(path)!.PreSha256!, CancellationToken.None).ConfigureAwait(false);
                AtomicFile.Rename(path, backup);
                renamed.Add(name);
            }
            updated.Metadata[MetaRuntimes] = string.Join("|", renamed.Distinct(StringComparer.OrdinalIgnoreCase));
            _records.Upsert(scope.Stamp(updated));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            var rollback = await scope.RollbackAsync().ConfigureAwait(false);
            if (rollback.Committed) return DeploymentScope.Landed(DisplayName);
            return ComponentOperationResult.Fail(ex.Message + DeploymentScope.RollbackNote(rollback));
        }
        await scope.CommitAsync().ConfigureAwait(false);
        return ComponentOperationResult.Ok(RuntimesRenamedPrefix + string.Join(", ", status.Old.Select(o => o.Name)));
    }

    // The renamed runtime files go back over their names (a file the game put there since is kept and the backup stays).
    private static async Task<bool> RestoreRuntimesAsync(DeploymentScope scope, LinuxDeploymentRecord record)
    {
        var any = false;
        foreach (var name in (record.Metadata.GetValueOrDefault(MetaRuntimes) ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            var path = Path.Combine(record.BinaryDirectory, name);
            var backup = path + RuntimeBackupSuffix;
            if (!File.Exists(backup) || File.Exists(path)) continue;
            await scope.TrackAsync(backup, CancellationToken.None).ConfigureAwait(false);
            await scope.TrackAsync(path, CancellationToken.None).ConfigureAwait(false);
            await scope.DeclareWriteAsync(path, scope.Files.Find(backup)!.PreSha256!, CancellationToken.None).ConfigureAwait(false);
            AtomicFile.Rename(backup, path);
            any = true;
        }
        return any;
    }

    // ── helpers ───────────────────────────────────────────────────────────────────────────────────────────────────

    private static bool IsSettings(string relative)
        => SettingsFiles.Any(s => relative.Replace('\\', '/').Equals(FolderName + "/" + s, StringComparison.OrdinalIgnoreCase));

    // RHI's files (not the mod's settings) that no longer hold what RHI placed.
    private static List<string> Changed(LinuxDeploymentRecord record)
        => record.Files.Where(f => File.Exists(f.Path) && f.Sha256 is { Length: > 0 } sha && !FileHash.HexEquals(FileHash.Sha256Hex(f.Path), sha))
            .Select(f => f.Path).ToList();

    private static async Task<List<LinuxDeployedFile>> PlaceFolderAsync(DeploymentScope scope, Staged staged, string dir, LinuxDeploymentRecord? record)
    {
        var placed = new List<LinuxDeployedFile>();
        foreach (var (relative, source) in staged.Files)
        {
            var target = Path.Combine(dir, relative.Replace('/', Path.DirectorySeparatorChar));
            if (IsSettings(relative) && File.Exists(target)) continue; // the player's settings stay
            await scope.CreateFoldersAsync(Path.GetDirectoryName(target)!, CancellationToken.None).ConfigureAwait(false);
            var ours = record?.Files.Any(f => PathIdentity.AreSame(f.Path, target)) == true;
            var sha = await scope.PlaceCopyAsync(source, target, CancellationToken.None, overwrite: ours).ConfigureAwait(false);
            if (!IsSettings(relative)) placed.Add(new LinuxDeployedFile { Path = target, Sha256 = sha });
        }
        return placed;
    }

    private sealed record Staged(string Folder, string Dll, IReadOnlyList<(string Relative, string Source)> Files, string Version, string Url, string ArchiveSha256);

    private sealed record Release(string Version, Dictionary<string, string> Assets, Dictionary<string, string> Digests);

    private async Task<Release> LatestReleaseAsync(CancellationToken cancellationToken)
    {
        var json = await TrustedDownload.GetStringAsync(_http, ReleasesApiUrl, DownloadSources.GitHubApi, accept: "application/vnd.github+json",
            cancellationToken: cancellationToken).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var version = (root.TryGetProperty("tag_name", out var tag) ? tag.GetString() : null)?.Trim().TrimStart('v', 'V');
        if (string.IsNullOrWhiteSpace(version) || version.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')))
            throw new InvalidDataException("The Gyro4All release has no usable version.");
        var assets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var digests = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // Sol r1 S7: GitHub's sha256 per asset
        if (root.TryGetProperty("assets", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var asset in list.EnumerateArray())
                if (asset.TryGetProperty("name", out var n) && n.GetString() is { } name && asset.TryGetProperty("browser_download_url", out var u) && u.GetString() is { } url)
                {
                    assets[name] = url;
                    if (asset.TryGetProperty("digest", out var d) && d.GetString() is { } digest && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                        digests[name] = digest["sha256:".Length..].Trim();
                }
        return new Release(version, assets, digests);
    }

    /// <summary>The release's zip for the game's bitness, checked against the release's SHA256SUMS.txt, its files staged fresh.</summary>
    private async Task<Staged> StageAsync(bool is32Bit, CancellationToken cancellationToken)
    {
        var release = await LatestReleaseAsync(cancellationToken).ConfigureAwait(false);
        var zipName = $"Gyro4All-v{release.Version}{(is32Bit ? "-x86" : "")}.zip";
        if (!release.Assets.TryGetValue(zipName, out var zipUrl) || !release.Assets.TryGetValue(SumsAssetName, out var sumsUrl))
            throw new InvalidDataException(NoChecksumMessage);
        var sums = await TrustedDownload.GetStringAsync(_http, sumsUrl, DownloadSources.Gyro4All, cancellationToken: cancellationToken).ConfigureAwait(false);
        var expected = FindHash(sums, zipName) ?? throw new InvalidDataException(NoChecksumMessage);
        // Sol r1 S7: GitHub's digest, when the release has one, must name the same bytes as the sums line (the download is
        // then checked against both).
        if (release.Digests.TryGetValue(zipName, out var digest) && !FileHash.HexEquals(digest, expected))
            throw new InvalidDataException(DigestMismatchMessage);
        var entry = Path.Combine(_cacheRoot, release.Version, zipName);
        var verified = await TrustedDownload.EnsureVerifiedAsync(_http, zipUrl, entry, DownloadSources.Gyro4All, release.Version, expected,
            validate: ReShadeArchiveExtractor.RequireReadableZip, cancellationToken: cancellationToken).ConfigureAwait(false);
        var staging = Path.Combine(_cacheRoot, "staged-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            string? dll = null;
            var files = new List<(string, string)>();
            using (var zip = ZipFile.OpenRead(verified.Path))
                foreach (var zipEntry in zip.Entries.Where(e => e.Name.Length > 0))
                {
                    var name = zipEntry.FullName.Replace('\\', '/');
                    if (name.Contains("..", StringComparison.Ordinal) || name.StartsWith('/')) continue;
                    var isDll = name.Equals(ZipDllEntry, StringComparison.OrdinalIgnoreCase);
                    if (!isDll && !name.StartsWith(FolderName + "/", StringComparison.OrdinalIgnoreCase)) continue; // only the DLL and its folder
                    var target = Path.Combine(staging, name.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await ReShadeArchiveExtractor.ExtractEntryOrThrowAsync(zipEntry, target, DownloadSources.Gyro4All.MaxBytes, cancellationToken).ConfigureAwait(false);
                    if (isDll) dll = target; else files.Add((name, target));
                }
            if (dll is null) throw new InvalidDataException($"{ZipDllEntry} is not inside {zipName}.");
            if (!IsGyro4AllFile(dll)) throw new InvalidDataException(NotGyro4AllMessage); // its version resource says Gyro4All
            return new Staged(staging, dll, files, release.Version, zipUrl, verified.Sha256);
        }
        catch
        {
            DeleteStaging(staging);
            throw;
        }
    }

    private static void DeleteStaging(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("gyro4all", $"Could not remove the staging folder {folder}", ex); }
    }

    /// <summary>The hash for <paramref name="fileName"/> in a SHA256SUMS file (<c>&lt;hex&gt;  &lt;name&gt;</c> lines), or null (upstream's rule).</summary>
    internal static string? FindHash(string sums, string fileName)
    {
        foreach (var raw in sums.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length < 66 || line.IndexOf(' ') != 64 || !line[..64].All(Uri.IsHexDigit)) continue;
            if (line[65..].Trim().TrimStart('*').Equals(fileName, StringComparison.OrdinalIgnoreCase)) return line[..64];
        }
        return null;
    }
}
