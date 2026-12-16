using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Deployment;

/// <summary>A DLSS DLL that the Control UE step changed, with what is needed to put the previous state back.</summary>
internal sealed record ControlUeOwnedDll(
    string Path,
    string Version,
    string AppliedSha256,
    bool ExistedBefore,
    bool OriginalBackupCreatedByRhi,
    string? PreviousSnapshotPath);

/// <summary>renderer.ini edit: the exact pre-edit bytes plus the key value they held.</summary>
internal sealed record ControlUeRendererIniEdit(
    string Path,
    string OriginalBase64,
    string AppliedSha256,
    string PreviousValue);

internal sealed record ControlUePostInstallState(
    IReadOnlyList<ControlUeOwnedDll> Dlls,
    ControlUeRendererIniEdit? RendererIni)
{
    /// <summary>
    /// Full paths of the files the user changed after an install (a DLSS DLL, renderer.ini's HDR preset): saved with the
    /// RenoDX record and carried by every later update, so no update ever applies the step to them again; dropped on
    /// removal with the rest of the state (#124). Absent in states written before the list existed.
    /// </summary>
    public IReadOnlyList<string>? UserKept { get; init; }

    [JsonIgnore]
    public bool OwnsNothing => Dlls.Count == 0 && RendererIni is null;

    [JsonIgnore]
    public bool IsEmpty => OwnsNothing && (UserKept is null || UserKept.Count == 0);
}

internal sealed record ControlUeSources(
    (string Path, string Version)? SuperResolution,
    (string Path, string Version)? RayReconstruction,
    IReadOnlyList<string> Notes);

internal sealed record ControlUePostInstallResult(ControlUePostInstallState? State, IReadOnlyList<string> Notes);

/// <summary>
/// Restore outcome: whatever could not be put back stays owned in <see cref="Remaining"/>. <see cref="KeptUserChanges"/>
/// lists the files left alone because they were changed outside RHI since (a DLSS version or HDR preset the user chose):
/// an update must not apply the step to them again (#124).
/// </summary>
internal sealed record ControlUeRestoreResult(ControlUePostInstallState? Remaining, IReadOnlyList<string> Notes)
{
    public IReadOnlySet<string> KeptUserChanges { get; init; } = new HashSet<string>();
}

/// <summary>
/// Linux port of upstream RHI 2.7.9 <c>ControlUePostInstallService</c>. When the Control Ultimate
/// Edition RR add-on (<c>renodx-control-rr.addon64</c>) is installed, upstream also upgrades
/// <c>nvngx_dlss.dll</c>, deploys <c>nvngx_dlssd.dll</c>, sets <c>"m_eHDRPreset": 2</c> in
/// <c>renderer.ini</c> and clears the DLSS SR preset in the NVIDIA driver profile. All three
/// files live in the game folder (Steam/Epic/GOG), not in the Wine prefix. The driver-profile step
/// has no Wine/Proton equivalent and is skipped. Unlike upstream, every change is recorded on the
/// RenoDX record and undone when RenoDX is removed; files changed outside RHI since are left alone.
/// </summary>
public sealed class ControlUePostInstallService
{
    public const string MetadataKey = "ControlUe.PostInstall";
    public const string TriggerAddonFileName = "renodx-control-rr.addon64";
    public const string GameName = "Control Ultimate Edition";
    public const string RendererIniName = "renderer.ini";
    public const string HdrPresetValue = "2";
    internal const string PreviousSnapshotSuffix = ".rhi-control-previous";
    internal const string DriverProfileNote =
        "NVIDIA driver-profile SR preset step skipped: no driver profiles under Wine/Proton.";
    /// <summary>Fixed text before the path when an earlier copy blocks a DLL step (PT-BR presentation pair).</summary>
    internal const string SnapshotInTheWayPrefix =
        "an earlier copy RHI kept from a previous Control UE install is in the way; move it aside and reinstall RenoDX to update this DLL: ";
    /// <summary>Fixed text before the path when a changed DLL's earlier copy is kept (PT-BR presentation pair).</summary>
    internal const string SnapshotKeptPrefix = " The copy RHI kept from before its install stays at ";
    /// <summary>Fixed text after a file name the update leaves as the user set it (PT-BR presentation pair).</summary>
    internal const string UserChangeKeptNote = ": changed outside RHI since the install; kept, not applied again.";
    private const int MaxRendererIniBytes = 1024 * 1024;

    private static readonly Regex HdrPresetPattern = new("\"m_eHDRPreset\"\\s*:\\s*(-?\\d+)", RegexOptions.CultureInvariant);

    private readonly IFileDeploymentService _files;
    private readonly Func<DlssComponentKind, CancellationToken, Task<(string Path, string Version)?>>? _newestDll;

    public ControlUePostInstallService(IFileDeploymentService files, DlssManagerService dlss)
        : this(files, (kind, ct) => dlss.EnsureCachedVersionAsync(kind, null, ct))
    {
    }

    internal ControlUePostInstallService(
        IFileDeploymentService files,
        Func<DlssComponentKind, CancellationToken, Task<(string Path, string Version)?>>? newestDll)
    {
        _files = files;
        _newestDll = newestDll;
    }

    /// <summary>
    /// Upstream gates the confirmation dialog on the game name. #358 (upstream 2.9.6.4 <c>d511cc9b</c>): also the mod's name,
    /// the wiki name the game is matched under — Control from the Epic Games Store is "Control", which upstream's manifest
    /// maps to "Control Ultimate Edition", so it gets the same mod, question and steps as the Steam copy.
    /// </summary>
    public static bool IsControlUltimateEdition(DetectedGame game)
        => string.Equals(game.Name?.Trim(), GameName, StringComparison.OrdinalIgnoreCase)
           || string.Equals(game.CanonicalManifestName?.Trim(), GameName, StringComparison.OrdinalIgnoreCase)
           || string.Equals(game.WikiNameOverride?.Trim(), GameName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Upstream runs the post-install on the add-on name; Linux also requires the title.</summary>
    public static bool Applies(DetectedGame game, string addonFileName)
        => IsControlUltimateEdition(game) && addonFileName.Equals(TriggerAddonFileName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Downloads (or reuses) the newest SR and RR DLLs. Runs before any game file changes.</summary>
    internal async Task<ControlUeSources> PrepareAsync(CancellationToken cancellationToken)
    {
        var notes = new List<string>();
        var sr = await FetchAsync(DlssComponentKind.SuperResolution, "nvngx_dlss.dll", notes, cancellationToken).ConfigureAwait(false);
        var rr = await FetchAsync(DlssComponentKind.RayReconstruction, "nvngx_dlssd.dll", notes, cancellationToken).ConfigureAwait(false);
        return new ControlUeSources(sr, rr, notes);
    }

    private async Task<(string Path, string Version)?> FetchAsync(
        DlssComponentKind kind, string dllName, List<string> notes, CancellationToken cancellationToken)
    {
        if (_newestDll is null)
        {
            notes.Add($"{dllName} skipped: DLSS manifest unavailable.");
            return null;
        }
        try
        {
            var cached = await _newestDll(kind, cancellationToken).ConfigureAwait(false);
            if (cached is { } found && File.Exists(found.Path)) return found;
            notes.Add($"{dllName} skipped: not in the DLSS manifest.");
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            notes.Add($"{dllName} skipped: download failed ({ex.Message}).");
        }
        return null;
    }

    /// <summary>
    /// Applies the three Linux-applicable steps. Each step stands alone, as upstream: a failure is
    /// reported and the others still run. Not cancellable once started, so a step is never left half done.
    /// </summary>
    /// <param name="keepUserChanges">Files a restore just left alone because the user changed them
    /// (<see cref="ControlUeRestoreResult.KeptUserChanges"/>): the step skips them, so an update never overwrites a
    /// DLSS version or HDR preset chosen after the install (#124).</param>
    /// <param name="files">#205: the swap primitive for the DLLs; RenoDX passes an unjournaled one, because the steps run
    /// inside its own journaled operation, which tracked every file first and is their one undo (null: this service's own).</param>
    internal async Task<ControlUePostInstallResult> ApplyAsync(
        DetectedGame game, string gameDirectory, ControlUeSources sources, IReadOnlySet<string>? keepUserChanges = null,
        IFileDeploymentService? files = null)
    {
        var notes = new List<string>(sources.Notes);
        var dlls = new List<ControlUeOwnedDll>();
        bool Kept(string path) => keepUserChanges?.Contains(Path.GetFullPath(path)) == true;
        foreach (var (source, dllName) in new[] { (sources.SuperResolution, "nvngx_dlss.dll"), (sources.RayReconstruction, "nvngx_dlssd.dll") })
        {
            if (source is not { } found) continue;
            var target = ResolveExisting(gameDirectory, dllName);
            if (Kept(target))
            {
                notes.Add(dllName + UserChangeKeptNote);
                continue;
            }
            try
            {
                var owned = await DeployDllAsync(found.Path, found.Version, target, files ?? _files).ConfigureAwait(false);
                if (owned is null) notes.Add($"{dllName}: already {found.Version}.");
                else
                {
                    dlls.Add(owned);
                    notes.Add($"{dllName} → {found.Version}.");
                }
            }
            catch (Exception ex)
            {
                notes.Add($"{dllName} not changed: {ex.Message}");
            }
        }

        ControlUeRendererIniEdit? ini = null;
        try
        {
            if (ResolveRendererIni(game, gameDirectory) is { } rendererIni && Kept(rendererIni))
                notes.Add(RendererIniName + UserChangeKeptNote);
            else
                ini = PatchRendererIni(game, gameDirectory, notes);
        }
        catch (Exception ex)
        {
            notes.Add($"{RendererIniName} not changed: {ex.Message}");
        }

        notes.Add(DriverProfileNote);
        var state = new ControlUePostInstallState(dlls, ini) { UserKept = KeptList(keepUserChanges) };
        return new ControlUePostInstallResult(state.IsEmpty ? null : state, notes);
    }

    private static readonly string[] DllNames = ["nvngx_dlss.dll", "nvngx_dlssd.dll"];

    /// <summary>
    /// #205: tracks, in RenoDX's own operation, every file the Control UE restore of <paramref name="previous"/> and the apply
    /// of <paramref name="sources"/> may change (the two DLLs with their <c>.original</c>, the earlier copies beside them,
    /// renderer.ini), and declares the whole files those steps place before they are placed: a rollback, in process or at
    /// the next start, puts them back with the rest of the install as one operation. The steps' own DLL swaps then run
    /// unjournaled inside it (each swap is atomic on its own; RenoDX's operation is the one undo). Returns the tracked paths
    /// for <see cref="DeclareWrittenAsync"/>.
    /// </summary>
    internal static async Task<IReadOnlyList<string>> TrackAsync(DeploymentScope scope, DetectedGame game, string gameDirectory,
        ControlUePostInstallState? previous, ControlUeSources? sources, CancellationToken cancellationToken)
    {
        var applies = sources is not null;
        var paths = new List<string>();
        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            var full = Path.GetFullPath(path);
            if (!paths.Contains(full, StringComparer.Ordinal)) paths.Add(full);
        }
        foreach (var dll in previous?.Dlls ?? [])
        {
            Add(dll.Path);
            Add(dll.PreviousSnapshotPath);
        }
        Add(previous?.RendererIni?.Path);
        if (applies)
        {
            foreach (var name in DllNames)
            {
                var target = ResolveExisting(gameDirectory, name);
                Add(target);
                Add(target + PreviousSnapshotSuffix);
            }
            Add(ResolveRendererIni(game, gameDirectory));
        }
        foreach (var path in paths) await scope.TrackAsync(path, cancellationToken).ConfigureAwait(false);

        // What the restore puts at each DLL (its earlier copy, or .original), and what the apply places (the newest DLLs,
        // and beside a swapped DLL an earlier copy of whatever is there then).
        var restored = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        async Task Declare(string path, string sha)
        {
            await scope.DeclareWriteAsync(path, sha, cancellationToken).ConfigureAwait(false);
            if (!restored.TryGetValue(path, out var list)) restored[path] = list = [];
            list.Add(sha);
        }
        foreach (var dll in previous?.Dlls ?? [])
        {
            var full = Path.GetFullPath(dll.Path);
            if (dll.PreviousSnapshotPath is { } copy && File.Exists(copy)) await Declare(full, await FileHash.Sha256HexAsync(copy, cancellationToken).ConfigureAwait(false));
            var backup = full + TransactionalFileDeploymentService.BackupExtension;
            if (File.Exists(backup)) await Declare(full, await FileHash.Sha256HexAsync(backup, cancellationToken).ConfigureAwait(false));
        }
        if (sources is not null)
        {
            foreach (var (source, name) in new[] { (sources.SuperResolution, DllNames[0]), (sources.RayReconstruction, DllNames[1]) })
            {
                var target = Path.GetFullPath(ResolveExisting(gameDirectory, name));
                var copy = target + PreviousSnapshotSuffix;
                var before = restored.GetValueOrDefault(target)?.ToList() ?? [];
                if (File.Exists(target)) before.Add(await FileHash.Sha256HexAsync(target, cancellationToken).ConfigureAwait(false));
                foreach (var sha in before.Distinct(StringComparer.OrdinalIgnoreCase))
                    await scope.DeclareWriteAsync(copy, sha, cancellationToken).ConfigureAwait(false);
                if (source is { } found && File.Exists(found.Path))
                    await scope.DeclareWriteAsync(target, await FileHash.Sha256HexAsync(found.Path, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
            }
        }
        return paths;
    }

    /// <summary>#205: declares what each tracked path holds after the steps (renderer.ini is edited in place).</summary>
    internal static async Task DeclareWrittenAsync(DeploymentScope scope, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        foreach (var path in paths) await scope.DeclareWrittenContentAsync(path, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<ControlUeOwnedDll?> DeployDllAsync(string source, string version, string target, IFileDeploymentService files)
    {
        var existed = File.Exists(target);
        var originalBackup = target + TransactionalFileDeploymentService.BackupExtension;
        var originalExisted = File.Exists(originalBackup);
        string? snapshot = null;
        if (existed && originalExisted)
        {
            // .original already holds the true original from an earlier DLSS swap. Keep the bytes
            // present right now as well, so removal returns to exactly this state.
            if (await FileHash.Sha256HexAsync(source).ConfigureAwait(false) == await FileHash.Sha256HexAsync(target).ConfigureAwait(false))
                return null;
            snapshot = target + PreviousSnapshotSuffix;
            // Left by an earlier install whose DLL the user then changed (kept on purpose, #124): never overwritten.
            if (File.Exists(snapshot))
                throw new IOException(SnapshotInTheWayPrefix + snapshot);
            AtomicFile.Copy(target, snapshot, overwrite: false);
        }

        var result = await files.ReplaceAsync(source, target, CancellationToken.None).ConfigureAwait(false);
        if (!result.Success || !result.Changed)
        {
            if (snapshot is not null) FileCleanup.TryDelete(snapshot);
            if (!result.Success) throw new IOException(result.Error ?? "replace failed.");
            return null;
        }

        return new ControlUeOwnedDll(
            target,
            version,
            await FileHash.Sha256HexAsync(target).ConfigureAwait(false),
            existed,
            existed && !originalExisted && File.Exists(originalBackup),
            snapshot);
    }

    private static ControlUeRendererIniEdit? PatchRendererIni(DetectedGame game, string gameDirectory, List<string> notes)
    {
        var path = ResolveRendererIni(game, gameDirectory);
        if (path is null)
        {
            notes.Add($"{RendererIniName} not found in the game folder; launch the game once, then reinstall RenoDX to set the HDR preset.");
            return null;
        }
        if (new FileInfo(path).Length > MaxRendererIniBytes)
            throw new InvalidDataException("file is unexpectedly large.");

        var original = File.ReadAllBytes(path);
        var (text, bom) = Decode(original);
        var match = HdrPresetPattern.Match(text);
        if (!match.Success)
        {
            notes.Add($"{RendererIniName}: m_eHDRPreset key not found; nothing changed.");
            return null;
        }
        var previous = match.Groups[1].Value;
        if (previous == HdrPresetValue)
        {
            notes.Add($"{RendererIniName}: m_eHDRPreset already {HdrPresetValue}.");
            return null;
        }

        var patched = HdrPresetPattern.Replace(text, $"\"m_eHDRPreset\": {HdrPresetValue}");
        var bytes = Encode(patched, bom);
        AtomicFile.ReplaceUserFile(path, bytes);
        notes.Add($"{RendererIniName}: m_eHDRPreset {previous} → {HdrPresetValue}.");
        return new ControlUeRendererIniEdit(path, Convert.ToBase64String(original), FileHash.Sha256HexOf(bytes), previous);
    }

    /// <summary>
    /// Puts back what <see cref="ApplyAsync"/> changed. A file changed outside RHI since is left as
    /// it is (ownership relinquished). Never cancellable: a half-restored game must not be left behind.
    /// </summary>
    /// <param name="files">#205: as <see cref="ApplyAsync"/>'s.</param>
    /// <param name="removal">S16 (#341): true for RenoDX's removal, which writes renderer.ini back through a user's lock (a lock
    /// never blocks a removal); an update's restore refuses a locked renderer.ini, as the step it applies again refuses it, so
    /// a renderer.ini the user locked stays exactly as they locked it.</param>
    internal async Task<ControlUeRestoreResult> RestoreAsync(ControlUePostInstallState state, IFileDeploymentService? files = null, bool removal = false)
    {
        var notes = new List<string>();
        var remaining = new List<ControlUeOwnedDll>();
        // Files left to the user by an earlier update stay theirs: an update never applies the step to them again (#124).
        var keptUserChanges = new HashSet<string>(
            (state.UserKept ?? []).Where(path => !string.IsNullOrWhiteSpace(path)).Select(path => Path.GetFullPath(path)),
            StringComparer.Ordinal);
        foreach (var dll in state.Dlls.Reverse())
        {
            try
            {
                if (!await RestoreDllAsync(dll, notes, files ?? _files).ConfigureAwait(false))
                    keptUserChanges.Add(Path.GetFullPath(dll.Path));
            }
            catch (Exception ex)
            {
                remaining.Insert(0, dll);
                notes.Add($"{Path.GetFileName(dll.Path)} could not be restored: {ex.Message}");
            }
        }

        var ini = state.RendererIni;
        if (ini is not null)
        {
            try
            {
                if (!RestoreRendererIni(ini, notes, removal ? ReadOnlyUserFile.WriteKeepingLock : ReadOnlyUserFile.Refuse))
                    keptUserChanges.Add(Path.GetFullPath(ini.Path));
                ini = null;
            }
            catch (Exception ex)
            {
                notes.Add($"{RendererIniName} could not be restored: {ex.Message}");
            }
        }

        var left = new ControlUePostInstallState(remaining, ini) { UserKept = KeptList(keptUserChanges) };
        return new ControlUeRestoreResult(left.OwnsNothing ? null : left, notes) { KeptUserChanges = keptUserChanges };
    }

    private static IReadOnlyList<string>? KeptList(IReadOnlySet<string>? kept)
        => kept is null || kept.Count == 0 ? null : kept.Order(StringComparer.Ordinal).ToList();

    /// <returns>False when the DLL was changed outside RHI and was left as it is.</returns>
    private static async Task<bool> RestoreDllAsync(ControlUeOwnedDll dll, List<string> notes, IFileDeploymentService files)
    {
        var name = Path.GetFileName(dll.Path);
        var present = File.Exists(dll.Path);
        if (present)
        {
            var current = await FileHash.Sha256HexAsync(dll.Path).ConfigureAwait(false);
            if (!string.Equals(current, dll.AppliedSha256, StringComparison.OrdinalIgnoreCase))
            {
                var note = $"{name} was changed outside RHI and was left as it is.";
                // The earlier copy (the DLL in place at install time) is the only one of its bytes: it stays unless the
                // current file or the .original backup already holds exactly those bytes (#124).
                if (dll.PreviousSnapshotPath is { } snapshot && File.Exists(snapshot))
                {
                    var snapshotHash = await FileHash.Sha256HexAsync(snapshot).ConfigureAwait(false);
                    var backup = dll.Path + TransactionalFileDeploymentService.BackupExtension;
                    var redundant = string.Equals(snapshotHash, current, StringComparison.OrdinalIgnoreCase)
                                    || (File.Exists(backup) && string.Equals(snapshotHash, await FileHash.Sha256HexAsync(backup).ConfigureAwait(false), StringComparison.OrdinalIgnoreCase));
                    if (!redundant || !FileCleanup.TryDelete(snapshot, out _))
                        note += SnapshotKeptPrefix + snapshot;
                }
                notes.Add(note);
                return false;
            }
        }

        if (!dll.ExistedBefore)
        {
            if (present) AtomicFile.Delete(dll.Path);
            notes.Add($"{name}: removed.");
            return true;
        }

        if (dll.PreviousSnapshotPath is { } previous)
        {
            if (!File.Exists(previous))
            {
                notes.Add($"{name}: previous copy is missing ({previous}); left as it is.");
                return true;
            }
            AtomicFile.Rename(previous, dll.Path, overwrite: true); // toolkit: durable, Xbox write gate (w3 integration, #31 ratchet)
            notes.Add($"{name}: restored.");
            return true;
        }

        if (dll.OriginalBackupCreatedByRhi)
        {
            if (!File.Exists(dll.Path + TransactionalFileDeploymentService.BackupExtension))
            {
                notes.Add($"{name}: {TransactionalFileDeploymentService.BackupExtension} backup is missing; left as it is.");
                return true;
            }
            var restore = await files.RestoreAsync(dll.Path, CancellationToken.None).ConfigureAwait(false);
            if (!restore.Success) throw new IOException(restore.Error ?? "restore failed.");
            notes.Add($"{name}: restored.");
        }
        return true;
    }

    /// <returns>False when the user changed the HDR preset since the install and it was left as it is.</returns>
    private static bool RestoreRendererIni(ControlUeRendererIniEdit ini, List<string> notes, ReadOnlyUserFile readOnly)
    {
        if (!File.Exists(ini.Path))
        {
            notes.Add($"{RendererIniName} no longer exists; nothing to restore.");
            return true;
        }

        var current = File.ReadAllBytes(ini.Path);
        if (string.Equals(FileHash.Sha256HexOf(current), ini.AppliedSha256, StringComparison.OrdinalIgnoreCase))
        {
            AtomicFile.ReplaceUserFile(ini.Path, Convert.FromBase64String(ini.OriginalBase64), readOnly: readOnly); // S16: kept only by a removal
            notes.Add($"{RendererIniName}: restored.");
            return true;
        }

        // The game rewrites renderer.ini when settings change. Keep those changes and only put the
        // preset back, and only while it still holds the value RHI wrote.
        var (text, bom) = Decode(current);
        var match = HdrPresetPattern.Match(text);
        if (!match.Success || match.Groups[1].Value != HdrPresetValue)
        {
            notes.Add($"{RendererIniName}: m_eHDRPreset was changed outside RHI and was left as it is.");
            return false;
        }
        AtomicFile.ReplaceUserFile(ini.Path, Encode(HdrPresetPattern.Replace(text, $"\"m_eHDRPreset\": {ini.PreviousValue}"), bom), readOnly: readOnly);
        notes.Add($"{RendererIniName}: m_eHDRPreset restored to {ini.PreviousValue}; other settings kept.");
        return true;
    }

    internal static string? ResolveRendererIni(DetectedGame game, string gameDirectory)
    {
        foreach (var directory in new[] { gameDirectory, game.InstallPath })
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) continue;
            var path = ResolveExisting(directory, RendererIniName);
            if (File.Exists(path)) return path;
        }
        return null;
    }

    private static string ResolveExisting(string directory, string fileName)
    {
        var exact = Path.Combine(directory, fileName);
        if (File.Exists(exact)) return exact;
        try
        {
            return Directory.EnumerateFiles(directory)
                       .FirstOrDefault(path => Path.GetFileName(path).Equals(fileName, StringComparison.OrdinalIgnoreCase))
                   ?? exact;
        }
        catch { return exact; }
    }

    internal static string Serialize(ControlUePostInstallState state) => JsonSerializer.Serialize(state);

    /// <summary>
    /// The saved state (<see cref="MetadataKey"/>'s JSON) with every path it names passed through <paramref name="map"/>:
    /// the DLLs, their earlier copies, renderer.ini and the user-kept list (Repair after move, dllnames re-review minor 3).
    /// </summary>
    internal static string RebasePaths(string json, Func<string, string> map)
    {
        var state = JsonSerializer.Deserialize<ControlUePostInstallState>(json)
                    ?? throw new InvalidDataException("Control UE post-install state is unreadable.");
        var rebased = state with
        {
            Dlls = state.Dlls.Select(dll => dll with
            {
                Path = map(dll.Path),
                PreviousSnapshotPath = dll.PreviousSnapshotPath is null ? null : map(dll.PreviousSnapshotPath)
            }).ToList(),
            RendererIni = state.RendererIni is null ? null : state.RendererIni with { Path = map(state.RendererIni.Path) },
            UserKept = state.UserKept?.Select(map).ToList()
        };
        return Serialize(rebased);
    }

    internal static ControlUePostInstallState? Deserialize(LinuxDeploymentRecord? record)
    {
        if (record is null || !record.Metadata.TryGetValue(MetadataKey, out var json) || string.IsNullOrWhiteSpace(json))
            return null;
        return JsonSerializer.Deserialize<ControlUePostInstallState>(json)
               ?? throw new InvalidDataException("Control UE post-install state is unreadable.");
    }

    private static (string Text, bool Bom) Decode(byte[] bytes)
    {
        var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        return (new UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0)), bom);
    }

    private static byte[] Encode(string text, bool bom)
    {
        var body = new UTF8Encoding(false).GetBytes(text);
        return bom ? [0xEF, 0xBB, 0xBF, .. body] : body;
    }

}
