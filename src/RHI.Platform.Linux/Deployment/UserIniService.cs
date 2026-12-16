using RHI.Core.Deployment;
using RHI.Platform.Linux.Paths;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Settings;

namespace RHI.Platform.Linux.Deployment;

/// <summary>How a batch over the library ended: counts only (the UI words the summary), problems go to rhi.log.</summary>
public sealed record IniBatchResult(int Updated, int Refused, int Failed)
{
    public int Total => Updated + Refused + Failed;

    /// <summary>#204 (w8 follow-up C11): the games whose save reported an error after their change was written (counted as updated).</summary>
    public IReadOnlyList<string> Landed { get; init; } = [];

    // Equal by value, the landed games included (in order).
    public bool Equals(IniBatchResult? other)
        => other is not null && (Updated, Refused, Failed) == (other.Updated, other.Refused, other.Failed) && Landed.SequenceEqual(other.Landed);

    public override int GetHashCode() => HashCode.Combine(Updated, Refused, Failed, Landed.Count);
}

/// <summary>
/// INI deployment from the user's templates and Settings into games (#181; upstream 2.8.7 <c>AuxInstallService.Ini.cs</c>,
/// <c>MassDeployHandler</c>, <c>ApplyScreenshotPath_Click</c>): "Deploy ReShade.ini / relimiter.ini / DisplayCommander.ini"
/// for one game, the same for every game that has the component, and "Apply to all games" for the ReShade screenshot
/// folder, hotkeys and effect list style. Every write is one atomic user-file replace (a user's read-only lock is kept,
/// never a blocker); each game is refused, without a write, where an install would be (no confirmed patch target,
/// records left at a moved folder, an Xbox title its installer app is working on, a native Linux game).
/// </summary>
public sealed class UserIniService(UserIniTemplates templates, LinuxDeploymentRecordStore records, Func<DetectedGame, string?> writeRefusal,
    DeploymentJournal? journal = null)
{
    /// <summary>Fixed text before the game name when a game is not a Windows game (localisation key).</summary>
    public const string NativeGamePrefix = "INI files were not written: this is a native Linux game: ";

    /// <summary>#349: fixed text before the game name when "Write these to all games" skips a running game (localisation key).</summary>
    public const string RunningGamePrefix = "INI files were not written: the game is running (ReShade saves its own settings when it exits): ";

    /// <summary>#349: which games are running ("Write these to all games" skips them); null: none are checked (tests).</summary>
    public IGameRunningProbe? RunningProbe { get; set; }

    /// <summary>Fixed text before the folder when the game's binary folder is gone (localisation key).</summary>
    public const string NoFolderPrefix = "INI files were not written: the game's folder is not available: ";

    /// <summary>
    /// Fixed text before the game name when RHI did not install the component there (localisation key): a copy the user
    /// installed is theirs, so its INI is never touched (review finding 1).
    /// </summary>
    public const string NotManagedPrefix = "INI files were not written: RHI did not install this component in this game, and a copy it did not install is left alone: ";

    public UserIniTemplates Templates => templates;

    /// <summary>The file name a component's INI is deployed under (beside its add-on).</summary>
    public static string? AddonIniName(ManagedComponentKind kind) => kind switch
    {
        ManagedComponentKind.ReLimiter => UserIniTemplates.FileName(UserIniTemplate.ReLimiter),
        ManagedComponentKind.DisplayCommander => UserIniTemplates.FileName(UserIniTemplate.DisplayCommander),
        _ => null
    };

    /// <summary>
    /// "Deploy ReShade.ini" (upstream <c>MergeRsIni</c>): the template's keys and the Settings values go into the game's
    /// ReShade.ini (created from the template when there is none); every other line of the file stays. When ReShade's
    /// record manages the file, what this write did is added to it (#203: search paths the template added, keys and a file
    /// RHI created, the new hash while the file held RHI's last write), so ReShade's removal takes it back; journaled on
    /// ReShade's record.
    /// </summary>
    public async Task<ComponentOperationResult> DeployReShadeIniAsync(DetectedGame game, LinuxAppSettings settings, CancellationToken cancellationToken = default)
    {
        if (Refusal(game) is { } refused) return ComponentOperationResult.Fail(refused);
        // Find hands out a copy: the ledger changes only through the stamped Upsert below.
        if (records.Find(game, ManagedComponentKind.ReShade) is not { } record) return ComponentOperationResult.Fail(NotManagedPrefix + game.Name);
        // w5 integration: a ReShade installed as the Vulkan layer (#92) gets the Vulkan template, as its install did.
        // #208: the explicit Deploy still writes every template key (the user asked for the template); install and update
        // only fill in the keys the file lacks.
        var defaults = ReShadeGlobalSettingsApplier.InstallDefaults(settings, game, templates, vulkan: ReShadeVulkanLayer.IsLayerRecord(record))
            with { TemplateKeysWin = true };
        var iniPath = ReShadeIniManager.ResolveIniPath(game.BinaryDirectory!);
        // The file the write replaces, as for DeployAddonIniAsync: a ReShade.ini linked to the user's ReShade folder is
        // tracked at its target, so a rollback puts that file's content back and the link stays a link (w6 review 1).
        var written = ReShadeIniManager.ResolveWriteTarget(iniPath, game.BinaryDirectory!, game.InstallPath);

        var (opened, journalRefusal) = await DeploymentScope.BeginAsync(journal, $"ReShade.ini deploy: {game.Name}", game, ManagedComponentKind.ReShade, cancellationToken).ConfigureAwait(false);
        if (journalRefusal is not null) return ComponentOperationResult.Fail(journalRefusal);
        await using var scope = opened!;
        // A failure propagates as before (the batch counts it as failed); the undisposed scope rolls the file back.
        cancellationToken = OperationCancellation.BeginWrites(cancellationToken);
        ReShadeIniApplyResult result;
        try
        {
            await scope.TrackAsync(written, cancellationToken).ConfigureAwait(false);
            var hashBefore = File.Exists(written) ? FileHash.Sha256Hex(written) : null;
            result = ReShadeIniManager.Apply(game.BinaryDirectory!, [], [], defaults, game.InstallPath);
            await scope.DeclareWrittenContentAsync(written, cancellationToken).ConfigureAwait(false);
            if (ReShadeDeploymentService.RecordIniWrite(record, result, hashBefore))
                records.Upsert(scope.Stamp(record));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // #204 (w8 integration): ReShade's record landed and then the save reported an error: the deploy stands.
            var rollback = await scope.RollbackAsync().ConfigureAwait(false);
            if (rollback.Committed) return DeploymentScope.Landed("ReShade.ini", false, written);
            // Not committed: propagates as before; a rollback that could not finish, or a ledger that cannot tell (nothing
            // undone, decided before the game's next operation), is said in the message.
            if (DeploymentScope.RollbackNote(rollback) is { Length: > 0 } note) throw new IOException(ex.Message + note, ex);
            throw;
        }
        await scope.CommitAsync().ConfigureAwait(false);
        return ComponentOperationResult.Ok(DeployedPrefix + result.Path, result.Path);
    }

    // ── #349 (upstream 2.9.6.10 ReShadeIniLibrary): the user's own ReShade.ini files ─────────────────────────────────

    /// <summary>What the game's ReShade.ini it replaces is kept as, beside it (upstream's name).</summary>
    public const string ReShadeIniBackupSuffix = ".rhi-backup";

    /// <summary>The user's ReShade.ini files (any name): <c>&lt;RHI data&gt;/inis/reshade-inis</c>.</summary>
    public static string ReShadeIniLibraryFolder => Path.Combine(LinuxPaths.RhiData, "inis", "reshade-inis");

    /// <summary>Fixed text before the game name when the game runs (localisation key): ReShade would write its own file over it.</summary>
    public const string SelectRunningPrefix = "ReShade.ini was not replaced: close the game first; ReShade saves its settings when the game closes: ";

    /// <summary>Fixed text before the file name when it is not a readable file in the folder (localisation key).</summary>
    public const string SelectNotInFolderPrefix = "ReShade.ini was not replaced: this file is not in your reshade-inis folder, or it cannot be read: ";

    /// <summary>Fixed text before the file name after it replaced the game's ReShade.ini (localisation key).</summary>
    public const string SelectedPrefix = "This game's ReShade.ini is now your file; the one it replaced is kept as ReShade.ini.rhi-backup: ";

    /// <summary>The files in <paramref name="folder"/> (top level only, by name); empty when it does not exist.</summary>
    public static IReadOnlyList<string> ReShadeIniLibraryFiles(string? folder = null)
    {
        folder ??= ReShadeIniLibraryFolder;
        try
        {
            return Directory.Exists(folder)
                ? Directory.EnumerateFiles(folder).Select(path => Path.GetFileName(path)).Order(StringComparer.OrdinalIgnoreCase).ToArray()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("reshade-inis", "Could not list the ReShade.ini folder", ex);
            return [];
        }
    }

    /// <summary>
    /// ReShade ⚙ › Files › Select ReShade.ini: <paramref name="fileName"/> from <paramref name="folder"/> replaces the game's
    /// ReShade.ini as it is; the file it replaces is kept beside it as <c>ReShade.ini.rhi-backup</c> (the same file again
    /// keeps the earlier backup). Refused for a running game (ReShade writes its settings when the game closes), a name that
    /// is not a file directly in the folder, or a file over 1 MiB. Where ReShade is RHI's, one journaled operation on its
    /// record (the #203 rule for the new hash, as the Settings Apply); a ReShade RHI did not install is written unjournaled.
    /// </summary>
    public async Task<ComponentOperationResult> SelectReShadeIniAsync(DetectedGame game, string fileName, string? folder = null,
        CancellationToken cancellationToken = default)
    {
        if (Refusal(game) is { } refused) return ComponentOperationResult.Fail(refused);
        if (RunningProbe?.IsRunning(game) == true) return ComponentOperationResult.Fail(SelectRunningPrefix + game.Name);
        folder ??= ReShadeIniLibraryFolder;
        if (string.IsNullOrWhiteSpace(fileName) || Path.GetFileName(fileName) != fileName || fileName is "." or "..")
            return ComponentOperationResult.Fail(SelectNotInFolderPrefix + fileName);
        var source = Path.Combine(folder, fileName);
        byte[] bytes;
        try
        {
            var info = new FileInfo(source);
            if (!info.Exists || info.Length > UserIniTemplates.MaxTemplateBytes) return ComponentOperationResult.Fail(SelectNotInFolderPrefix + fileName);
            bytes = await File.ReadAllBytesAsync(source, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("reshade-inis", $"Could not read {source}", ex);
            return ComponentOperationResult.Fail(SelectNotInFolderPrefix + fileName);
        }

        var bin = game.BinaryDirectory!;
        var iniPath = XboxWriteGate.Checked(ReShadeIniManager.ResolveIniPath(bin));
        var target = ReShadeIniManager.ResolveWriteTarget(iniPath, bin, game.InstallPath);
        var backupPath = XboxWriteGate.Checked(iniPath + ReShadeIniBackupSuffix);
        var writes = new List<IniFileWrite>();
        if (File.Exists(target))
        {
            var current = await File.ReadAllBytesAsync(target, cancellationToken).ConfigureAwait(false);
            if (current.AsSpan().SequenceEqual(bytes)) return ComponentOperationResult.Ok(SelectedPrefix + fileName, iniPath);
            writes.Add(ReShadeIniManager.PlannedWrite(backupPath, IniLines.FromBytes(current), bin, game.InstallPath) with { Style = IniTextStyle.Of(current) });
        }
        writes.Add(ReShadeIniManager.PlannedWrite(iniPath, IniLines.FromBytes(bytes), bin, game.InstallPath) with { Style = IniTextStyle.Of(bytes) });
        var targets = writes.Select(write => AtomicFile.ResolveUserFileTarget(write.Path, write.Policy)).ToList();

        if (records.Find(game, ManagedComponentKind.ReShade) is not { } record)
        {
            _ = OperationCancellation.BeginWrites(cancellationToken);
            IniLines.WriteAll(writes);
            return ComponentOperationResult.Ok(SelectedPrefix + fileName, iniPath);
        }
        var (opened, journalRefusal) = await DeploymentScope.BeginAsync(journal, $"Select ReShade.ini: {game.Name}", game, ManagedComponentKind.ReShade, cancellationToken).ConfigureAwait(false);
        if (journalRefusal is not null) return ComponentOperationResult.Fail(journalRefusal);
        await using var scope = opened!;
        cancellationToken = OperationCancellation.BeginWrites(cancellationToken);
        try
        {
            await scope.TrackAllAsync(targets, cancellationToken).ConfigureAwait(false);
            var hashBefore = File.Exists(target) ? FileHash.Sha256Hex(target) : null;
            IniLines.WriteAll(writes);
            foreach (var written in targets.Where(File.Exists))
                await scope.DeclareWrittenContentAsync(written, cancellationToken).ConfigureAwait(false);
            ReShadeDeploymentService.RecordSettingsWrite(record, iniPath, target, hashBefore);
            records.Upsert(scope.Stamp(record));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            var rollback = await scope.RollbackAsync().ConfigureAwait(false);
            if (rollback.Committed) return DeploymentScope.Landed("ReShade.ini", false, iniPath);
            if (DeploymentScope.RollbackNote(rollback) is { Length: > 0 } note) throw new IOException(ex.Message + note, ex);
            throw;
        }
        await scope.CommitAsync().ConfigureAwait(false);
        return ComponentOperationResult.Ok(SelectedPrefix + fileName, iniPath);
    }

    /// <summary>Fixed text before the path after a deployed INI (localisation key).</summary>
    public const string DeployedPrefix = "INI deployed from your template: ";

    /// <summary>Fixed text before the backup's path after a deploy that kept the game's earlier file (localisation key).</summary>
    public const string DeployedBackupPrefix = "INI deployed from your template; the game's earlier file is kept beside it as: ";

    /// <summary>Fixed text before the path when the game's file changed since RHI wrote it and nobody confirmed (localisation key).</summary>
    public const string ChangedPrefix = "INI not written: the game's file changed since RHI wrote it (or RHI did not write it); confirm to replace it, a backup is kept: ";

    /// <summary>Fixed text before the path after a backup was put back (localisation key).</summary>
    public const string RestoredPrefix = "Your earlier INI is back: ";

    /// <summary>Fixed text before the backup's path when nothing can be restored (localisation key).</summary>
    public const string NoBackupPrefix = "No INI backup RHI kept is left to restore: ";

    /// <summary>Fixed text before the path when a restore would lose changes made since RHI wrote the file (localisation key).</summary>
    public const string RestoreChangedPrefix = "The backup was not restored: the game's file changed since RHI wrote it; the backup stays beside it: ";

    /// <summary>Component record metadata: SHA-256 of the add-on INI RHI last wrote (install or Deploy).</summary>
    public const string WrittenSha256Key = "UserIni.WrittenSha256";

    /// <summary>Component record metadata: file name of the latest backup Deploy kept beside the INI.</summary>
    public const string BackupKey = "UserIni.Backup";

    /// <summary>Component record metadata: SHA-256 of that backup.</summary>
    public const string BackupSha256Key = "UserIni.BackupSha256";

    /// <summary>Every <c>UserIni.*</c> key: an add-on update builds a fresh record and carries these over.</summary>
    public const string MetadataKeyPrefix = "UserIni.";

    /// <summary>What a Deploy of the add-on INI would replace.</summary>
    public enum AddonIniState
    {
        /// <summary>No file yet.</summary>
        Absent,
        /// <summary>The file already holds the template.</summary>
        Template,
        /// <summary>The file is what RHI last wrote (install or Deploy): nothing of the user's is lost.</summary>
        RhiCopy,
        /// <summary>The file changed since RHI wrote it, or RHI never wrote it: Deploy asks and keeps a backup.</summary>
        Changed
    }

    private static UserIniTemplate TemplateOf(ManagedComponentKind kind)
        => kind == ManagedComponentKind.ReLimiter ? UserIniTemplate.ReLimiter : UserIniTemplate.DisplayCommander;

    /// <summary>
    /// What Deploy writes: the user's template; for ReLimiter (#359 r1 R3, upstream <c>CopyUlIni(path, major)</c>) without
    /// the keys only the other major version reads, for the version RHI installed in the game.
    /// </summary>
    private List<string> DeployLines(DetectedGame game, ManagedComponentKind kind)
    {
        var lines = IniLines.FromBytes(templates.Read(TemplateOf(kind), out _));
        return kind == ManagedComponentKind.ReLimiter && ReLimiterV4Rules.MajorOf(records.Find(game, kind)?.Version) is { } major
            ? ReLimiterV4Rules.StripOtherVersionKeys(lines, major)
            : lines;
    }

    /// <summary>The add-on INI's path in the game (the existing file in any case, else the template's name).</summary>
    public static string AddonIniPath(DetectedGame game, ManagedComponentKind kind)
    {
        var name = AddonIniName(kind) ?? throw new ArgumentOutOfRangeException(nameof(kind), kind, "No INI template for this component.");
        var directory = RenoDxDeploymentService.ResolveAddonDeployPath(game.BinaryDirectory!, game.PrefixPath);
        return ExistingCaseInsensitive(directory, name) ?? Path.Combine(directory, name);
    }

    /// <summary>What a Deploy of <paramref name="kind"/>'s INI into <paramref name="game"/> would replace (review finding 2).</summary>
    public AddonIniState InspectAddonIni(DetectedGame game, ManagedComponentKind kind)
    {
        if (string.IsNullOrWhiteSpace(game.BinaryDirectory) || !Directory.Exists(game.BinaryDirectory)) return AddonIniState.Absent;
        var target = AddonIniPath(game, kind);
        if (!File.Exists(target)) return AddonIniState.Absent;
        if (IniLines.Read(target).SequenceEqual(DeployLines(game, kind), StringComparer.Ordinal))
            return AddonIniState.Template;
        var written = records.Find(game, kind)?.Metadata.GetValueOrDefault(WrittenSha256Key);
        return !string.IsNullOrWhiteSpace(written) && FileHash.HexEquals(FileHash.Sha256Hex(target), written)
            ? AddonIniState.RhiCopy
            : AddonIniState.Changed;
    }

    /// <summary>
    /// "Deploy relimiter.ini / DisplayCommander.ini" (upstream <c>CopyUlIni</c>/<c>CopyDcIni</c>): the game's file becomes a
    /// copy of the template, beside the add-on. Upstream overwrites; here the game's file is never lost (review finding 2):
    /// a file that changed since RHI wrote it (or that RHI never wrote) is replaced only with
    /// <paramref name="replaceChanged"/>, and then kept beside it as <c>&lt;name&gt;.rhi-backup-&lt;utc&gt;</c>, recorded
    /// on the component's record so <see cref="RestoreAddonIniAsync"/> can put it back. Journaled on that record: a
    /// crash before the record is saved takes the new file and the backup back.
    /// </summary>
    public async Task<ComponentOperationResult> DeployAddonIniAsync(DetectedGame game, ManagedComponentKind kind, bool replaceChanged = false, CancellationToken cancellationToken = default)
    {
        _ = AddonIniName(kind) ?? throw new ArgumentOutOfRangeException(nameof(kind), kind, "No INI template for this component.");
        if (Refusal(game) is { } refused) return ComponentOperationResult.Fail(refused);
        // Find hands out a copy: the ledger changes only through the stamped Upsert below.
        if (records.Find(game, kind) is not { } record) return ComponentOperationResult.Fail(NotManagedPrefix + game.Name);
        var lines = DeployLines(game, kind);
        var target = AddonIniPath(game, kind);
        var roots = ReShadeGlobalSettingsApplier.GameRoots(game, game.BinaryDirectory!);
        XboxWriteGate.ThrowIfRefused(target);
        var written = IniLines.ResolveTarget(target, roots); // a link is followed only to a same-named file in the game
        var state = InspectAddonIni(game, kind);
        if (state == AddonIniState.Changed && !replaceChanged) return ComponentOperationResult.Fail(ChangedPrefix + target);
        var previous = state == AddonIniState.Changed ? File.ReadAllBytes(written) : null;
        var backup = previous is null ? null : FreeBackupPath(target);

        var (opened, journalRefusal) = await DeploymentScope.BeginAsync(journal, $"{AddonIniName(kind)} deploy: {game.Name}", game, kind, cancellationToken).ConfigureAwait(false);
        if (journalRefusal is not null) return ComponentOperationResult.Fail(journalRefusal);
        await using var scope = opened!;
        try
        {
            cancellationToken = OperationCancellation.BeginWrites(cancellationToken);
            if (backup is not null)
            {
                record.Metadata[BackupSha256Key] = await scope.PlaceBytesAsync(backup, previous!, cancellationToken).ConfigureAwait(false);
                record.Metadata[BackupKey] = Path.GetFileName(backup);
            }
            await scope.TrackAsync(written, cancellationToken).ConfigureAwait(false);
            IniLines.Write(target, lines, roots);
            await scope.DeclareWrittenContentAsync(written, cancellationToken).ConfigureAwait(false);
            record.Metadata[WrittenSha256Key] = FileHash.Sha256Hex(written);
            records.Upsert(scope.Stamp(record));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            var rollback = await scope.RollbackAsync().ConfigureAwait(false);
            if (rollback.Committed) return DeploymentScope.Landed(AddonIniName(kind)!, false, target); // #204: the record landed
            return ComponentOperationResult.Fail(ex.Message + DeploymentScope.RollbackNote(rollback));
        }
        await scope.CommitAsync().ConfigureAwait(false);
        return backup is null
            ? ComponentOperationResult.Ok(DeployedPrefix + target, target)
            : ComponentOperationResult.Ok(DeployedBackupPrefix + backup, target, backup);
    }

    /// <summary>
    /// An add-on install or update builds a fresh record: the INI deploy state (<c>UserIni.*</c>) of the record it replaces
    /// is carried over, and a config the install just created from the template counts as RHI's write.
    /// </summary>
    public static void CarryMetadata(LinuxDeploymentRecord? previous, LinuxDeploymentRecord next, string? createdConfigSha256)
    {
        foreach (var (key, value) in previous?.Metadata ?? [])
            if (key.StartsWith(MetadataKeyPrefix, StringComparison.Ordinal)) next.Metadata[key] = value;
        if (!string.IsNullOrWhiteSpace(createdConfigSha256)) next.Metadata[WrittenSha256Key] = createdConfigSha256;
    }

    /// <summary>The backup Deploy kept for this game's add-on INI, while it is still there unchanged; else null.</summary>
    public string? AddonIniBackup(DetectedGame game, ManagedComponentKind kind)
    {
        if (string.IsNullOrWhiteSpace(game.BinaryDirectory) || !Directory.Exists(game.BinaryDirectory)) return null;
        var metadata = records.Find(game, kind)?.Metadata;
        if (metadata?.GetValueOrDefault(BackupKey) is not { Length: > 0 } name || name != Path.GetFileName(name)) return null;
        var path = Path.Combine(Path.GetDirectoryName(AddonIniPath(game, kind))!, name);
        return File.Exists(path) && new FileInfo(path).LinkTarget is null
               && metadata.GetValueOrDefault(BackupSha256Key) is { Length: > 0 } sha && FileHash.HexEquals(FileHash.Sha256Hex(path), sha)
            ? path
            : null;
    }

    /// <summary>
    /// Puts the backup Deploy kept back in place of the add-on INI (journaled on the component's record) and deletes
    /// the backup. Refused, with the backup kept, when the game's file changed since RHI wrote it.
    /// </summary>
    public async Task<ComponentOperationResult> RestoreAddonIniAsync(DetectedGame game, ManagedComponentKind kind, CancellationToken cancellationToken = default)
    {
        if (Refusal(game) is { } refused) return ComponentOperationResult.Fail(refused);
        if (records.Find(game, kind) is not { } record) return ComponentOperationResult.Fail(NotManagedPrefix + game.Name);
        var target = AddonIniPath(game, kind);
        if (AddonIniBackup(game, kind) is not { } backup) return ComponentOperationResult.Fail(NoBackupPrefix + target);
        var roots = ReShadeGlobalSettingsApplier.GameRoots(game, game.BinaryDirectory!);
        XboxWriteGate.ThrowIfRefused(target);
        var written = IniLines.ResolveTarget(target, roots);
        if (File.Exists(written) && InspectAddonIni(game, kind) == AddonIniState.Changed)
            return ComponentOperationResult.Fail(RestoreChangedPrefix + backup);
        var bytes = File.ReadAllBytes(backup);

        var (opened, journalRefusal) = await DeploymentScope.BeginAsync(journal, $"{AddonIniName(kind)} restore: {game.Name}", game, kind, cancellationToken).ConfigureAwait(false);
        if (journalRefusal is not null) return ComponentOperationResult.Fail(journalRefusal);
        await using var scope = opened!;
        try
        {
            cancellationToken = OperationCancellation.BeginWrites(cancellationToken);
            await scope.TrackAsync(written, cancellationToken).ConfigureAwait(false);
            IniLines.WriteBytes(target, bytes, roots);
            await scope.DeclareWrittenContentAsync(written, cancellationToken).ConfigureAwait(false);
            await scope.DeleteAsync(backup, cancellationToken).ConfigureAwait(false);
            // The file is the user's again: RHI no longer holds a write there.
            foreach (var key in new[] { WrittenSha256Key, BackupKey, BackupSha256Key }) record.Metadata.Remove(key);
            records.Upsert(scope.Stamp(record));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            var rollback = await scope.RollbackAsync().ConfigureAwait(false);
            if (rollback.Committed) return DeploymentScope.Landed(AddonIniName(kind)!, false, target); // #204: the record landed
            return ComponentOperationResult.Fail(ex.Message + DeploymentScope.RollbackNote(rollback));
        }
        await scope.CommitAsync().ConfigureAwait(false);
        return ComponentOperationResult.Ok(RestoredPrefix + target, target);
    }

    // <name>.rhi-backup-<utc>, never an existing name.
    private static string FreeBackupPath(string target)
    {
        var stem = $"{target}.rhi-backup-{DateTime.UtcNow:yyyyMMdd-HHmmss}";
        var path = stem;
        for (var n = 2; File.Exists(path) || new FileInfo(path).LinkTarget is not null; n++) path = $"{stem}-{n}";
        return path;
    }

    /// <summary>
    /// Mass INI deploy (upstream <c>MassDeployRsIni/UlIni/DcIni_Click</c>): every game where RHI manages the component.
    /// One game per unit: Cancel stops between games, a game whose write failed keeps its file. An add-on INI that
    /// changed since RHI wrote it is replaced only with <paramref name="replaceChanged"/> (the inline question names how
    /// many), and is then kept as a backup beside it (review finding 2); without it such a game is counted as skipped.
    /// </summary>
    public Task<IniBatchResult> DeployToAllAsync(IReadOnlyList<DetectedGame> games, ManagedComponentKind kind, LinuxAppSettings settings,
        bool replaceChanged = false, CancellationToken cancellationToken = default)
        => RunBatchAsync(
            DeployTargets(games, kind),
            (game, token) => kind == ManagedComponentKind.ReShade
                ? DeployReShadeIniAsync(game, settings, token)
                : DeployAddonIniAsync(game, kind, replaceChanged, token),
            "ini-deploy", cancellationToken);

    /// <summary>The games a mass deploy of <paramref name="kind"/>'s INI writes: where RHI manages the component.</summary>
    public IReadOnlyList<DetectedGame> DeployTargets(IReadOnlyList<DetectedGame> games, ManagedComponentKind kind)
        => games.Where(game => records.Find(game, kind) is not null).ToList();

    /// <summary>How many of those hold an add-on INI that changed since RHI wrote it (each kept as a backup when replaced).</summary>
    public int ChangedAddonInis(IReadOnlyList<DetectedGame> games, ManagedComponentKind kind)
        => AddonIniName(kind) is null ? 0 : DeployTargets(games, kind).Count(game => InspectAddonIni(game, kind) == AddonIniState.Changed);

    /// <summary>
    /// "Apply to all games" (upstream <c>ApplyScreenshotPath_Click</c>): screenshot folder, hotkeys, effect list style and
    /// (#349) the built-in add-ons, menu position and startup banner into every game whose ReShade RHI installed and that has a ReShade.ini (main and numbered files). A ReShade the
    /// user installed is left alone (review finding 1). Each game is one journaled operation (<see cref="ApplyReShadeSettingsAsync"/>).
    /// </summary>
    public Task<IniBatchResult> ApplyReShadeSettingsToAllAsync(IReadOnlyList<DetectedGame> games, LinuxAppSettings settings, CancellationToken cancellationToken = default)
        => RunBatchAsync(
            ReShadeSettingsTargets(games),
            // #349: a running game is skipped: ReShade writes its own ReShade.ini when the game exits.
            (game, token) => RunningProbe?.IsRunning(game) == true
                ? Task.FromResult(ComponentOperationResult.Fail(RunningGamePrefix + game.Name))
                : ApplyReShadeSettingsAsync(game, settings, token),
            "reshade-settings", cancellationToken);

    /// <summary>
    /// One game's Apply of the ReShade Settings values (one game of "Apply to all games", and Settings' "Apply to the
    /// selected game"; upstream <c>ApplyScreenshotSettingsToIni</c>): the game's ReShade.ini and numbered siblings, written
    /// whole or not at all. Where ReShade is RHI's (#206) it is one journaled operation on ReShade's record: every file is
    /// tracked at the file the write replaces (a linked shared ReShade.ini at its target, never the link) before anything
    /// is written, and the write is recorded with the #203 rule (<see cref="ReShadeDeploymentService.RecordSettingsWrite"/>:
    /// the new hash only while the file still held RHI's last write), so ReShade's removal still knows a ReShade.ini RHI
    /// created; the stamped record save is the commit point. Refused before any write (failed result) where an install
    /// would be or the journal cannot be written; an Xbox title RHI must not change or a link the rule refuses throws
    /// before any write. A failure after the first write throws and the scope puts every file back. A ReShade RHI did not
    /// install (the per-game Apply only) is written as before, unjournaled and unrecorded.
    /// </summary>
    public async Task<ComponentOperationResult> ApplyReShadeSettingsAsync(DetectedGame game, LinuxAppSettings settings, CancellationToken cancellationToken = default)
    {
        if (Refusal(game) is { } refused) return ComponentOperationResult.Fail(refused);
        var plan = ReShadeGlobalSettingsApplier.PlanForGame(settings, game);
        // Find hands out a copy: the ledger changes only through the stamped Upsert below.
        if (records.Find(game, ManagedComponentKind.ReShade) is not { } record || plan.Writes.Count == 0)
        {
            cancellationToken = OperationCancellation.BeginWrites(cancellationToken);
            plan.CreateScreenshotFolder();
            IniLines.WriteAll(plan.Writes);
            return ComponentOperationResult.Ok(plan.MainIni, plan.MainIni);
        }

        var (opened, journalRefusal) = await DeploymentScope.BeginAsync(journal, $"ReShade settings: {game.Name}", game, ManagedComponentKind.ReShade, cancellationToken).ConfigureAwait(false);
        if (journalRefusal is not null) return ComponentOperationResult.Fail(journalRefusal);
        await using var scope = opened!;
        // A failure propagates (the batch counts it as failed); the scope puts every tracked file back.
        cancellationToken = OperationCancellation.BeginWrites(cancellationToken);
        try
        {
            await scope.TrackAllAsync(plan.Targets, cancellationToken).ConfigureAwait(false);
            var mainTarget = plan.MainTarget;
            var hashBefore = File.Exists(mainTarget) ? FileHash.Sha256Hex(mainTarget) : null;
            plan.CreateScreenshotFolder();
            IniLines.WriteAll(plan.Writes);
            foreach (var target in plan.Targets.Where(File.Exists))
                await scope.DeclareWrittenContentAsync(target, cancellationToken).ConfigureAwait(false);
            if (plan.WritesMainIni) ReShadeDeploymentService.RecordSettingsWrite(record, plan.MainIni, mainTarget, hashBefore);
            records.Upsert(scope.Stamp(record));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // #204 (w8 integration): ReShade's record landed and then the save reported an error: the settings stand
            // (Apply to all counts the game as updated).
            var rollback = await scope.RollbackAsync().ConfigureAwait(false);
            if (rollback.Committed) return DeploymentScope.Landed("ReShade.ini", false, plan.MainIni);
            // Not committed: propagates as before; a rollback that could not finish, or a ledger that cannot tell (nothing
            // undone, decided before the game's next operation), is said in the message.
            if (DeploymentScope.RollbackNote(rollback) is { Length: > 0 } note) throw new IOException(ex.Message + note, ex);
            throw;
        }
        await scope.CommitAsync().ConfigureAwait(false);
        return ComponentOperationResult.Ok(plan.MainIni, plan.MainIni);
    }

    /// <summary>
    /// ReLimiter "Apply to all games" (#188; upstream <c>ApplyUlOsdHotkey_Click</c>): the four globals go into every game's
    /// relimiter.ini (beside the add-on, and RE Framework's <c>_storage_/relimiter.ini</c>) where RHI installed ReLimiter;
    /// only those keys change.
    /// </summary>
    public Task<IniBatchResult> ApplyReLimiterSettingsToAllAsync(IReadOnlyList<DetectedGame> games, ReLimiterGlobals globals, CancellationToken cancellationToken = default)
        => RunBatchAsync(
            ReLimiterSettingsTargets(games),
            (game, token) =>
            {
                if (Refusal(game) is { } refused) return Task.FromResult(ComponentOperationResult.Fail(refused));
                var inis = ReLimiterInis(game);
                var roots = ReShadeGlobalSettingsApplier.GameRoots(game, game.BinaryDirectory!);
                foreach (var ini in inis) XboxWriteGate.ThrowIfRefused(ini);
                var writes = new List<IniFileWrite>();
                // #359: the pacing preference only where the game has ReLimiter v4 (v3 doesn't read it).
                var v4 = ReLimiterV4Rules.MajorOf(records.Find(game, ManagedComponentKind.ReLimiter)?.Version) >= ReLimiterV4Rules.V4Major;
                foreach (var ini in inis)
                {
                    var lines = IniLines.Read(ini);
                    if (ReLimiterIniEditor.Apply(lines, globals, v4)) writes.Add(IniLines.PlannedWrite(ini, lines, roots));
                }
                foreach (var write in writes) IniLines.CheckLinks(write.Path, roots); // refused before anything is written
                _ = OperationCancellation.BeginWrites(token);
                // A game is updated whole or not at all: a failed write puts back the files already written (review 6).
                IniLines.WriteAll(writes);
                return Task.FromResult(ComponentOperationResult.Ok(string.Join(", ", inis)));
            },
            "relimiter-settings", cancellationToken);

    /// <summary>
    /// The globals also go into the user's relimiter.ini template (upstream updates its template), so every later
    /// ReLimiter install starts with them. Returns the template's path; throws when it cannot be written.
    /// </summary>
    public string ApplyReLimiterSettingsToTemplate(ReLimiterGlobals globals)
    {
        var path = templates.EnsureSeeded(UserIniTemplate.ReLimiter);
        var lines = IniLines.Read(path);
        // #359: the template carries the pacing preference too (seeding leaves it out of v3 games).
        if (ReLimiterIniEditor.Apply(lines, globals, v4: true)) IniLines.Write(path, lines, [templates.Directory]);
        return path;
    }

    /// <summary>
    /// #359 (upstream <c>SyncUlSettingsFromTemplate</c>): the global relimiter.ini is the source of the Settings boxes.
    /// Returns <paramref name="settings"/> with every value the template holds (OSD key, shared presets, DLSS hooks, frame
    /// rate cap, pacing preference and the five OSD keys) copied in; a key the template lacks, or can't be read, leaves the
    /// setting as it is. True in <paramref name="changed"/> when a value differed. A missing or unreadable template changes
    /// nothing.
    /// </summary>
    public LinuxAppSettings SyncReLimiterSettingsFromTemplate(LinuxAppSettings settings, out bool changed)
    {
        changed = false;
        List<string> lines;
        try
        {
            var path = Path.Combine(templates.Directory, UserIniTemplates.FileName(UserIniTemplate.ReLimiter));
            if (!File.Exists(path)) return settings;
            lines = IniLines.Read(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("relimiter", "could not read the global relimiter.ini", ex);
            return settings;
        }
        const string S = ReLimiterIniEditor.Section;
        if (IniLines.Get(lines, S, "osd_toggle_key") is { Length: > 0 } osd && ReLimiterIniEditor.TryParseHotkey(osd, out var key)
            && ReLimiterIniEditor.HotkeyName(key) is var osdName && osdName != settings.ReLimiterOsdHotkey)
        { settings.ReLimiterOsdHotkey = osdName; changed = true; }
        if (Bool(IniLines.Get(lines, S, "shared_presets")) is { } shared && shared != settings.ReLimiterSharedPresets)
        { settings.ReLimiterSharedPresets = shared; changed = true; }
        if (Bool(IniLines.Get(lines, S, "dlss_info_hooks")) is { } hooks && hooks != settings.ReLimiterDlssHooks)
        { settings.ReLimiterDlssHooks = hooks; changed = true; }
        var fpsText = IniLines.Get(lines, S, "target_fps");
        var fps = fpsText is null ? (int?)null
            : int.TryParse(fpsText, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed) && parsed >= 0
                ? ReLimiterIniEditor.NormalizeTargetFps(parsed) : null;
        if (fps is { } cap && cap != settings.ReLimiterTargetFps) { settings.ReLimiterTargetFps = cap; changed = true; }
        if (ReLimiterV4Rules.NormalizePacing(IniLines.Get(lines, S, ReLimiterV4Rules.PacingKey)) is { } pacing && pacing != settings.ReLimiterPacingPreference)
        { settings.ReLimiterPacingPreference = pacing; changed = true; }
        var keys = ReLimiterPresetKeys.Normalize(settings.ReLimiterPresetKeys);
        foreach (var (name, value) in ReLimiterPresetKeys.ReadFromGameIni(lines))
        {
            var normalized = ReLimiterPresetKeys.Normalize(new Dictionary<string, string> { [name] = value })[name];
            if (keys[name] == normalized) continue;
            keys[name] = normalized;
            changed = true;
        }
        settings.ReLimiterPresetKeys = keys;
        return settings;

        static bool? Bool(string? value) => value?.Trim().ToLowerInvariant() switch
        {
            "true" or "1" => true,
            "false" or "0" => false,
            _ => null
        };
    }

    /// <summary>The games "Apply to all games" writes ReShade settings into: RHI's ReShade, a ReShade.ini there.</summary>
    public IReadOnlyList<DetectedGame> ReShadeSettingsTargets(IReadOnlyList<DetectedGame> games)
        => games.Where(game => records.Find(game, ManagedComponentKind.ReShade) is not null && HasReShadeIni(game)).ToList();

    /// <summary>The games ReLimiter's "Apply to all games" writes into: RHI's ReLimiter, a relimiter.ini there.</summary>
    public IReadOnlyList<DetectedGame> ReLimiterSettingsTargets(IReadOnlyList<DetectedGame> games)
        => games.Where(game => records.Find(game, ManagedComponentKind.ReLimiter) is not null && ReLimiterInis(game).Count > 0).ToList();

    /// <summary>The game's relimiter.ini files: beside the ReShade add-ons, and in RE Framework's <c>_storage_</c> folder.</summary>
    public static IReadOnlyList<string> ReLimiterInis(DetectedGame game)
    {
        if (game.BinaryDirectory is not { } bin || !Directory.Exists(bin)) return [];
        var found = new List<string>();
        var name = UserIniTemplates.FileName(UserIniTemplate.ReLimiter);
        if (ExistingCaseInsensitive(RenoDxDeploymentService.ResolveAddonDeployPath(bin, game.PrefixPath), name) is { } beside) found.Add(beside);
        if (REFrameworkDeploymentService.FindStorageFolder(game) is { } storage && ExistingCaseInsensitive(storage, name) is { } stored)
            found.Add(stored);
        return found.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>Whether the game's binary folder holds a ReShade.ini (any case).</summary>
    public static bool HasReShadeIni(DetectedGame game)
        => game.BinaryDirectory is { } dir && Directory.Exists(dir) && ExistingCaseInsensitive(dir, "ReShade.ini") is not null;

    /// <summary>Why nothing may be written into this game now, or null.</summary>
    public string? Refusal(DetectedGame game)
    {
        if (string.Equals(game.Runner, "Native Linux", StringComparison.OrdinalIgnoreCase)) return NativeGamePrefix + game.Name;
        if (writeRefusal(game) is { } refused) return refused;
        if (string.IsNullOrWhiteSpace(game.BinaryDirectory) || !Directory.Exists(game.BinaryDirectory))
            return NoFolderPrefix + (game.BinaryDirectory ?? game.InstallPath);
        return null;
    }

    /// <summary>
    /// One batch over games: one <see cref="OperationCancellation"/> per game linked to the batch token (Cancel is
    /// honoured between games only), a refused game counted apart from a failed one, nothing aborted by one game's error.
    /// Each game runs off the caller's thread and is awaited (an async step never blocks a pool thread; review nit 10).
    /// </summary>
    internal static async Task<IniBatchResult> RunBatchAsync(
        IReadOnlyList<DetectedGame> games, Func<DetectedGame, CancellationToken, Task<ComponentOperationResult>> perGame, string area,
        CancellationToken cancellationToken)
    {
        int updated = 0, refused = 0, failed = 0;
        var landed = new List<string>();
        foreach (var game in games)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var unit = new OperationCancellation(cancellationToken);
            try
            {
                var result = await Task.Run(() => perGame(game, unit.Token), CancellationToken.None).ConfigureAwait(false);
                if (result.Landed) landed.Add(game.Name);
                if (result.Success) updated++;
                else
                {
                    refused++;
                    AppLog.Warn(area, $"{game.Name}: {result.Message}");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                failed++;
                AppLog.Warn(area, $"{game.Name}: {ex.Message}", ex);
            }
        }
        return new IniBatchResult(updated, refused, failed) { Landed = landed };
    }

    private static string? ExistingCaseInsensitive(string directory, string fileName)
    {
        try
        {
            return Directory.EnumerateFiles(directory)
                .FirstOrDefault(path => Path.GetFileName(path).Equals(fileName, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
