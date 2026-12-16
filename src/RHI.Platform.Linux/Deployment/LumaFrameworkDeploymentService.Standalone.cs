using System.IO.Compression;
using System.Text;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Deployment;

/// <summary>#355 (upstream 2.9.6.4 <c>7a33fcd3</c>, <c>LumaPackage</c>): Luma's two release formats.</summary>
public enum LumaFormat
{
    /// <summary>dxgi.dll is ReShade and Luma is a ReShade add-on (<c>Luma-&lt;Game&gt;.addon</c>): every Luma release so far.</summary>
    ReShadeAddon,
    /// <summary>Luma's standalone builds: dxgi.dll is Luma itself, which loads ReShade64.dll / ReShade32.dll from beside it.</summary>
    Standalone,
}

/// <summary>
/// #355 (upstream 2.9.6.4 <c>7a33fcd3</c>, "Luma 2"): Luma's standalone builds are the game's <c>dxgi.dll</c> and load ReShade
/// from beside them as <c>ReShade64.dll</c> / <c>ReShade32.dll</c>. RHI reads the format from each package, installs Luma's
/// dxgi.dll, moves RHI's ReShade beside it (its <c>dxgi</c> Wine override passes to Luma, as it passes to OptiScaler in its
/// chain) or installs Luma alone, writes Luma's settings in <c>Luma.toml</c>, moves a game between the two kinds on update and
/// puts ReShade back under its name on removal.
/// </summary>
public sealed partial class LumaFrameworkDeploymentService
{
    /// <summary>The record says Luma is the standalone kind (its dxgi.dll is Luma).</summary>
    internal const string MetaFormat = "LumaFramework.Format";
    internal const string StandaloneFormatValue = "standalone";

    /// <summary>Luma's own DLL in the standalone format (always this name in Luma's releases).</summary>
    public const string StandaloneDll = "dxgi.dll";

    /// <summary>#355: the game's Wine prefix override for Luma's dxgi.dll when no ReShade's override is passed to it (the app wires it).</summary>
    public WineDllOverrideService? Overrides { get; set; }

    /// <summary>#355: Settings › Luma › Install ReShade with Luma (default on).</summary>
    public Func<bool>? InstallReShadeWithLuma { get; set; }

    /// <summary>#355: Settings › Luma › Luma menu key (a Windows virtual-key code; 0 = Luma's default, Insert).</summary>
    public Func<int>? MenuKey { get; set; }

    /// <summary>#355: Settings' peak brightness when it is set and on (the value RenoDX gets), else 0.</summary>
    public Func<int>? PeakNits { get; set; }

    // Fixed messages, values last (PT-BR presentation pairs in UiLocalizationService).
    public const string NeedsReShadeMessage = "This Luma build is a ReShade add-on, so it needs RHI's ReShade in the game first.";
    public const string StandaloneDxgiTakenPrefix = "This Luma build is dxgi.dll, which another RHI component uses in this game. Remove it (or give it another DLL name) first: ";
    public const string StandaloneBackupTakenPrefix = "This Luma build is dxgi.dll. RHI keeps the game folder's own dxgi.dll as a backup while Luma is there, but a backup is already there. Move one of them out of the game folder, then install again: ";
    public const string StandaloneReShadeNamePrefix = "This Luma build loads ReShade from beside it as ReShade64.dll or ReShade32.dll, and RHI moves it there only from dxgi.dll. Set ReShade's DLL name to dxgi.dll (or remove ReShade), then install Luma again. ReShade is now: ";
    public const string StandaloneHostNameTakenPrefix = "This Luma build loads ReShade as this name, and a file RHI did not place is there. Move it away, then install again: ";
    public const string StandaloneDx9Message = "This Luma build is dxgi.dll, which the DirectX 9 translation also needs. RHI does not set both up in one game.";
    public const string StandaloneBackNameTakenPrefix = "Luma was not removed: RHI's ReShade goes back to dxgi.dll, but a file RHI did not place is there. Move it away, then remove Luma again: ";

    public static bool IsStandalone(LinuxDeploymentRecord? record)
        => record?.Metadata.TryGetValue(MetaFormat, out var value) == true && value == StandaloneFormatValue;

    /// <summary>The name ReShade has beside standalone Luma: ReShade32.dll in a 32-bit game, else ReShade64.dll (upstream <c>RsStaged64/32</c>).</summary>
    public static string ReShadeHostName(DetectedGame game) => GameArchitecture.Of(game) == PeArchitecture.X86 ? "ReShade32.dll" : "ReShade64.dll";

    /// <summary>True when RHI's standalone Luma is the game's dxgi.dll, so ReShade installs beside it under <see cref="ReShadeHostName"/>.</summary>
    public static bool HostsReShade(LinuxDeploymentRecordStore records, DetectedGame game)
        => IsStandalone(records.Find(game, ManagedComponentKind.LumaFramework));

    /// <summary>
    /// Upstream's <c>LumaPackage.Detect</c>: an add-on at the package's root, or a root dxgi.dll that is ReShade, is the add-on
    /// format; a root dxgi.dll that is not ReShade is the standalone format; nothing to go by is the add-on format.
    /// </summary>
    internal static LumaFormat DetectFormat(IEnumerable<string> rootFileNames, bool rootDxgiIsReShade)
    {
        bool hasAddon = false, hasDxgi = false;
        foreach (var name in rootFileNames)
        {
            if (IsAddonFileName(name)) hasAddon = true;
            else if (name.Equals(StandaloneDll, StringComparison.OrdinalIgnoreCase)) hasDxgi = true;
        }
        if (hasAddon) return LumaFormat.ReShadeAddon;
        return hasDxgi && !rootDxgiIsReShade ? LumaFormat.Standalone : LumaFormat.ReShadeAddon;
    }

    private static bool IsAddonFileName(string name)
        => name.EndsWith(".addon", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".addon64", StringComparison.OrdinalIgnoreCase)
           || name.EndsWith(".addon32", StringComparison.OrdinalIgnoreCase);

    /// <summary>The format of a zip package, from its root entries (a root dxgi.dll is read for ReShade's signature).</summary>
    internal static async Task<LumaFormat> DetectZipFormatAsync(ZipArchive archive, string stagingRoot, CancellationToken cancellationToken)
    {
        var rootNames = new List<string>();
        ZipArchiveEntry? dxgi = null;
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Name)) continue;
            var normalized = NormalizeArchivePath(entry.FullName);
            if (normalized.Contains('/')) continue;
            rootNames.Add(entry.Name);
            if (entry.Name.Equals(StandaloneDll, StringComparison.OrdinalIgnoreCase)) dxgi ??= entry;
        }
        var isReShade = false;
        if (dxgi is not null)
        {
            var probe = Path.Combine(stagingRoot, "format-probe", StandaloneDll);
            Directory.CreateDirectory(Path.GetDirectoryName(probe)!);
            await ReShadeArchiveExtractor.ExtractEntryOrThrowAsync(dxgi, probe, DownloadSources.PayloadArchiveMaxBytes, cancellationToken).ConfigureAwait(false);
            isReShade = BinarySignatureInspector.LooksLikeReShade(probe);
            File.Delete(probe);
        }
        return DetectFormat(rootNames, isReShade);
    }

    /// <summary>The standalone install's question about dxgi.dll and ReShade, answered before any change.</summary>
    /// <param name="ForeignToKeep">r1 C1: files RHI did not place under any case of dxgi.dll, kept as <c>&lt;name&gt;.original</c>.</param>
    /// <param name="OwnLumaDll">Luma's own dxgi.dll from an earlier standalone install (replaced in place), else null.</param>
    internal sealed record StandalonePlan(LinuxDeploymentRecord? ReShade, LinuxDeployedFile? ReShadeAtDxgi, string HostTarget, bool NeedsOwnOverride,
        IReadOnlyList<string> ForeignToKeep, string? OwnLumaDll);

    /// <summary>r1 C1: the dxgi.dll files RHI kept for standalone Luma (put back on removal), on Luma's record.</summary>
    internal const string MetaDxgiBackups = "LumaFramework.DxgiBackups";
    public const string BackupSuffix = ".original";

    /// <summary>
    /// #355 (upstream <c>PrepareStandaloneLumaAsync</c>): readies the game for standalone Luma, or says why it can't; nothing
    /// changes here. Every file named dxgi.dll in any case is looked at (r1 S1: on Linux RHI's dxgi.dll and another mod's
    /// DXGI.dll can sit side by side): Luma's own is replaced in place, RHI's ReShade moves beside Luma, another RHI component
    /// refuses, and a file RHI did not place is kept as <c>&lt;name&gt;.original</c> and put back on removal (r1 C1, upstream's
    /// SentinelBackup); a backup already there refuses. RHI's ReShade under another name refuses with the reason (Linux:
    /// upstream reinstalls it beside Luma).
    /// </summary>
    internal async Task<(StandalonePlan? Plan, string? Refusal)> PlanStandaloneAsync(
        DetectedGame game, LinuxDeploymentRecord? existingLuma, bool requiresDgVoodoo, CancellationToken cancellationToken)
    {
        if (requiresDgVoodoo) return (null, StandaloneDx9Message);
        var binary = game.BinaryDirectory!;
        var reShade = _records.Find(game, ManagedComponentKind.ReShade);
        var hostTarget = Path.Combine(binary, ReShadeHostName(game));
        LinuxDeployedFile? reShadeAtDxgi = null;
        string? ownLuma = null;
        var foreign = new List<string>();
        var others = _records.FindAll(game).Where(other => other.Component is not (ManagedComponentKind.LumaFramework or ManagedComponentKind.ReShade)).ToArray();

        foreach (var dxgi in CaseVariants(binary, StandaloneDll))
        {
            if (existingLuma?.Files.Any(file => SamePath(file.Path, dxgi)) == true) { ownLuma = dxgi; continue; }
            if (reShade?.Files.FirstOrDefault(file => SamePath(file.Path, dxgi)) is { } atDxgi)
            {
                if (await RecordedFileSteps.ChangedSinceAsync(atDxgi))
                    return (null, $"Managed ReShade was modified outside RHI and will not be moved: {dxgi}");
                reShadeAtDxgi = atDxgi;
                continue;
            }
            if (others.FirstOrDefault(other => other.Files.Any(file => SamePath(file.Path, dxgi))) is { } holder)
                return (null, StandaloneDxgiTakenPrefix + LinuxManagedComponentService.DisplayDependencyName(holder.Component));
            if (File.Exists(dxgi + BackupSuffix) || Directory.Exists(dxgi + BackupSuffix)) return (null, StandaloneBackupTakenPrefix + dxgi + BackupSuffix);
            foreign.Add(dxgi);
        }
        if (reShadeAtDxgi is not null && CaseVariants(binary, Path.GetFileName(hostTarget)).FirstOrDefault() is { } hostTaken)
            return (null, StandaloneHostNameTakenPrefix + hostTaken);
        if (reShadeAtDxgi is null && reShade is not null && !reShade.Files.Any(file => SamePath(file.Path, hostTarget)))
        {
            // RHI's ReShade is somewhere else than dxgi.dll or beside Luma (another proxy name, the Vulkan layer).
            var payload = ProxyPayloadLocator.ReShadePayload(reShade);
            return (null, StandaloneReShadeNamePrefix + (payload is null ? "ReShade" : Path.GetFileName(payload.Path)));
        }

        var ownOverride = reShadeAtDxgi is null && existingLuma?.WineOverride is null
                          && (reShade is null || reShade.WineOverride is null) && ProxyDllNames.NeedsWineOverride(StandaloneDll);
        if (ownOverride && (Overrides is null || string.IsNullOrWhiteSpace(game.PrefixPath)))
            return (null, "Luma's dxgi.dll needs a Wine DLL override, but the game's Wine prefix is not known.");
        if (ownOverride && Overrides!.EditRefusal(game.PrefixPath) is { } wineRunning) return (null, wineRunning);
        return (new StandalonePlan(reShade, reShadeAtDxgi, hostTarget, ownOverride, foreign, ownLuma), null);
    }

    /// <summary>Every file in <paramref name="folder"/> whose name is <paramref name="name"/> in any case (Linux tells them apart).</summary>
    internal static IReadOnlyList<string> CaseVariants(string folder, string name)
    {
        try
        {
            return Directory.EnumerateFiles(folder).Where(path => Path.GetFileName(path).Equals(name, StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.Ordinal).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("luma", $"Could not list {folder}", ex); return []; }
    }

    /// <summary>One file, by its exact path (Linux paths are case-sensitive: DXGI.dll is not dxgi.dll).</summary>
    private static bool SamePath(string left, string right)
        => Path.GetFullPath(left).Equals(Path.GetFullPath(right), StringComparison.Ordinal);

    /// <summary>One dxgi.dll RHI kept for standalone Luma (<see cref="MetaDxgiBackups"/>).</summary>
    internal sealed record DxgiBackup(string Path, string Backup, string Sha256);

    /// <summary>
    /// r1 C1: puts each kept dxgi.dll back under its own name (inside <paramref name="scope"/>). A backup that is gone, or whose
    /// name was taken again meanwhile, is left as it is and logged; returns the names put back.
    /// </summary>
    internal static async Task<IReadOnlyList<string>> RestoreDxgiBackupsAsync(DeploymentScope scope, IReadOnlyList<DxgiBackup> backups)
    {
        var restored = new List<string>();
        foreach (var kept in backups)
        {
            if (!File.Exists(kept.Backup) || File.Exists(kept.Path))
            {
                AppLog.Warn("luma", $"Kept dxgi.dll not put back (backup gone or name taken): {kept.Backup}");
                continue;
            }
            await RecordedFileSteps.MoveAsync(scope, new LinuxDeployedFile { Path = kept.Backup }, kept.Path).ConfigureAwait(false);
            restored.Add(kept.Path);
        }
        return restored;
    }

    internal static IReadOnlyList<DxgiBackup> ReadDxgiBackups(LinuxDeploymentRecord? record)
    {
        if (record?.Metadata.GetValueOrDefault(MetaDxgiBackups) is not { Length: > 0 } json) return [];
        try { return System.Text.Json.JsonSerializer.Deserialize<List<DxgiBackup>>(json) ?? []; }
        catch (System.Text.Json.JsonException ex) { AppLog.Warn("luma", "Luma's dxgi.dll backups could not be read", ex); return []; }
    }

    // ── Luma.toml ───────────────────────────────────────────────────────────────────────────────────────────────

    public const string LumaTomlFile = "Luma.toml";
    public const string LumaTomlSection = "Luma";
    public const string DisplayModeKey = "DisplayMode";
    public const string OverlayKeyKey = "OverlayKey";
    public const string ScenePeakWhiteKey = "ScenePeakWhite";

    /// <summary>Luma.toml for a game: <c>Luma/Luma.toml</c> when it exists (Luma 2's place), else beside Luma's dll (upstream <c>PathFor</c>).</summary>
    public static string LumaTomlPath(string binaryDirectory)
    {
        var inFolder = Path.Combine(binaryDirectory, "Luma", LumaTomlFile);
        return File.Exists(inFolder) ? inFolder : Path.Combine(binaryDirectory, LumaTomlFile);
    }

    /// <summary>
    /// The Luma.toml keys an install writes (upstream <c>ApplyStandaloneLumaSettings</c>): HDR on (<c>DisplayMode = 1</c>),
    /// the menu key from Settings when set, and Settings' peak brightness when set.
    /// </summary>
    internal IReadOnlyList<(string Key, string Value)> StandaloneSettings()
    {
        var values = new List<(string, string)> { (DisplayModeKey, "1") };
        if (MenuKey?.Invoke() is > 0 and var key) values.Add((OverlayKeyKey, key.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        if (PeakNits?.Invoke() is > 0 and var nits) values.Add((ScenePeakWhiteKey, nits.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return values;
    }

    /// <summary>Upstream's <c>LumaToml.SetValue</c>: only the key's line changes; the key is added at the end of its table, or the table at the end.</summary>
    public static string SetTomlValue(string text, string section, string key, string value)
    {
        var nl = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.Length == 0 ? new List<string>() : text.Replace("\r\n", "\n").Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        var newLine = $"{key} = {value}";
        string? current = null;
        var tableEnd = -1;
        for (var i = 0; i < lines.Count; i++)
        {
            var t = lines[i].Trim();
            if (IsTableHeader(t, out var name))
            {
                if (current == section) break;
                current = name;
                if (name == section) tableEnd = i + 1;
                continue;
            }
            if (current != section) continue;
            if (IsKeyLine(t, key)) { lines[i] = newLine; return string.Join(nl, lines) + nl; }
            if (t.Length > 0) tableEnd = i + 1;
        }
        if (tableEnd >= 0) lines.Insert(tableEnd, newLine);
        else
        {
            if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add("");
            lines.Add($"[{section}]");
            lines.Add(newLine);
        }
        return string.Join(nl, lines) + nl;
    }

    /// <summary>Upstream's <c>LumaToml.RemoveValue</c>: the key's line goes; the table header stays.</summary>
    public static string RemoveTomlValue(string text, string section, string key)
    {
        var nl = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        string? current = null;
        for (var i = 0; i < lines.Count; i++)
        {
            var t = lines[i].Trim();
            if (IsTableHeader(t, out var name)) { current = name; continue; }
            if (current == section && IsKeyLine(t, key)) { lines.RemoveAt(i); break; }
        }
        return string.Join(nl, lines).TrimEnd('\n', '\r') + nl;
    }

    public static string? GetTomlValue(string text, string section, string key)
    {
        string? current = null;
        foreach (var raw in text.Split('\n'))
        {
            var t = raw.Trim();
            if (IsTableHeader(t, out var name)) { current = name; continue; }
            if (current == section && IsKeyLine(t, key)) return t[(t.IndexOf('=') + 1)..].Trim().Trim('"');
        }
        return null;
    }

    private static bool IsTableHeader(string trimmed, out string name)
    {
        name = "";
        if (!trimmed.StartsWith('[') || trimmed.StartsWith("[[", StringComparison.Ordinal)) return false;
        var end = trimmed.IndexOf(']');
        if (end < 0) return false;
        name = trimmed[1..end].Trim().Trim('"');
        return true;
    }

    private static bool IsKeyLine(string trimmed, string key)
    {
        var eq = trimmed.IndexOf('=');
        return eq > 0 && trimmed[..eq].Trim().Trim('"').Equals(key, StringComparison.Ordinal);
    }

    /// <summary>Luma.toml's text with <paramref name="values"/> set, or null when it would not change.</summary>
    internal static string? ApplyToml(string? text, IReadOnlyList<(string Key, string Value)> values)
    {
        var updated = text ?? "";
        foreach (var (key, value) in values) updated = SetTomlValue(updated, LumaTomlSection, key, value);
        return updated == text ? null : updated;
    }

    // ── Write to all games (#355) ───────────────────────────────────────────────────────────────────────────────

    /// <summary>Running games are skipped (Luma saves its settings on exit); tests substitute it.</summary>
    internal IGameRunningProbe Running { get; set; } = new LinuxGameRunningProbe();

    public const string RunningSkippedPrefix = "Skipped because the game is running (Luma saves its settings when it closes): ";
    public const string NotManagedPrefix = "RHI did not install Luma in this game: ";

    /// <summary>The games a Luma "write to all" reaches: where RHI installed Luma (<paramref name="standaloneOnly"/>: the standalone kind).</summary>
    public IReadOnlyList<DetectedGame> WriteTargets(IReadOnlyList<DetectedGame> games, bool standaloneOnly)
        => games.Where(game => GetRecord(game) is { } record && (!standaloneOnly || IsStandalone(record))).ToList();

    /// <summary>
    /// #355 (upstream 2.9.6.4 <c>WriteLumaPeakNits</c>): Settings' peak brightness into one game's Luma: Luma.toml for the
    /// standalone kind, ReShade.ini's [Luma] <c>ScenePeakWhite</c> for the add-on kind (owned on Luma's record, so removal
    /// puts the earlier value back). One journaled operation; a running game is skipped.
    /// </summary>
    public async Task<ComponentOperationResult> SetPeakNitsAsync(DetectedGame game, int nits, CancellationToken cancellationToken = default)
    {
        var record = GetRecord(game);
        if (record is null || string.IsNullOrWhiteSpace(game.BinaryDirectory)) return ComponentOperationResult.Fail(NotManagedPrefix + game.Name);
        if (IsStandalone(record)) return await WriteSettingAsync(game, ScenePeakWhiteKey, nits, "Luma peak brightness", cancellationToken).ConfigureAwait(false);
        if (Running.IsRunning(game)) return ComponentOperationResult.Fail(RunningSkippedPrefix + game.Name);
        var value = nits.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (RenoDxIniOverrideManager.ResolveIniPath(game.BinaryDirectory) is not { } ini || !File.Exists(ini))
            return ComponentOperationResult.Fail("Luma's ReShade.ini was not found: " + game.Name);
        var target = ReShadeIniManager.ResolveWriteTarget(ini, game.BinaryDirectory, game.InstallPath);

        var (opened, journalRefusal) = await DeploymentScope.BeginAsync(_journal, $"Luma peak brightness: {game.Name}", game, ManagedComponentKind.LumaFramework, cancellationToken).ConfigureAwait(false);
        if (journalRefusal is not null) return ComponentOperationResult.Fail(journalRefusal);
        await using var scope = opened!;
        try
        {
            cancellationToken = OperationCancellation.BeginWrites(cancellationToken);
            await scope.TrackAsync(target, cancellationToken).ConfigureAwait(false);
            var previous = LumaIniOverrideManager.Deserialize(record.Metadata.GetValueOrDefault(LumaIniOverrideManager.MetadataKey));
            var state = LumaIniOverrideManager.Apply(game.BinaryDirectory, previous, new Dictionary<string, string> { [ScenePeakWhiteKey] = value });
            record.Metadata[LumaIniOverrideManager.MetadataKey] = LumaIniOverrideManager.Serialize(state);
            await scope.DeclareWrittenContentAsync(target, cancellationToken).ConfigureAwait(false);
            _records.Upsert(scope.Stamp(record));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            var rollback = await scope.RollbackAsync().ConfigureAwait(false);
            if (rollback.Committed) return DeploymentScope.Landed("Luma Framework", false, target);
            AppLog.Warn("luma", $"Luma peak brightness could not be written for {game.Name}", ex);
            return ComponentOperationResult.Fail("Luma's peak brightness could not be written: " + game.Name + DeploymentScope.RollbackNote(rollback));
        }
        await scope.CommitAsync().ConfigureAwait(false);
        return ComponentOperationResult.Ok($"Luma peak brightness set to {value} nits: {game.Name}", target);
    }

    /// <summary>"Write peak brightness to all games", Luma's part: every game where RHI installed Luma (one game per unit).</summary>
    public Task<IniBatchResult> PeakNitsToAllAsync(IReadOnlyList<DetectedGame> games, int nits, CancellationToken cancellationToken = default)
        => UserIniService.RunBatchAsync(WriteTargets(games, standaloneOnly: false), (game, token) => SetPeakNitsAsync(game, nits, token), "luma-peak-nits", cancellationToken);

    /// <summary>
    /// #355 (upstream <c>WriteLumaMenuKeyToAll</c>): Settings' Luma menu key into Luma.toml of every game where RHI installed
    /// standalone Luma (0 = Luma's default: RHI's key goes). Running games are skipped.
    /// </summary>
    public Task<IniBatchResult> MenuKeyToAllAsync(IReadOnlyList<DetectedGame> games, int key, CancellationToken cancellationToken = default)
        => UserIniService.RunBatchAsync(WriteTargets(games, standaloneOnly: true),
            (game, token) => WriteSettingAsync(game, OverlayKeyKey, key, "Luma menu key", token), "luma-menu-key", cancellationToken);

    /// <summary>
    /// #355 (upstream <c>WriteLumaPeakNits</c> / <c>WriteLumaMenuKeyToAll</c>), r1 C9: one key in the Luma.toml of a game where
    /// RHI installed standalone Luma (0 or less removes the key: Luma's default), as one journaled operation on Luma's record:
    /// the new bytes are declared before the write, and a Luma.toml it creates goes on the record as Luma's to change (removal
    /// takes it while unchanged). A running game is skipped (Luma saves its settings on exit).
    /// </summary>
    private async Task<ComponentOperationResult> WriteSettingAsync(DetectedGame game, string key, int value, string what, CancellationToken cancellationToken)
    {
        var record = GetRecord(game);
        if (!IsStandalone(record) || string.IsNullOrWhiteSpace(game.BinaryDirectory) || !Directory.Exists(game.BinaryDirectory))
            return ComponentOperationResult.Fail(NotManagedPrefix + game.Name);
        if (Running.IsRunning(game)) return ComponentOperationResult.Fail(RunningSkippedPrefix + game.Name);
        var path = LumaTomlPath(game.BinaryDirectory);
        var existed = File.Exists(path);
        var text = existed ? await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false) : "";
        var updated = value > 0
            ? SetTomlValue(text, LumaTomlSection, key, value.ToString(System.Globalization.CultureInfo.InvariantCulture))
            : RemoveTomlValue(text, LumaTomlSection, key);
        if (updated == text || (!existed && value <= 0)) return ComponentOperationResult.Ok($"{what} already set: {game.Name}");

        var (opened, journalRefusal) = await DeploymentScope.BeginAsync(_journal, $"{what}: {game.Name}", game, ManagedComponentKind.LumaFramework, cancellationToken).ConfigureAwait(false);
        if (journalRefusal is not null) return ComponentOperationResult.Fail(journalRefusal);
        await using var scope = opened!;
        try
        {
            OperationCancellation.BeginWrites(cancellationToken);
            await RecordedFileSteps.WriteUserTextAsync(scope, path, updated).ConfigureAwait(false);
            var sha = FileHash.Sha256HexOf(Encoding.UTF8.GetBytes(updated));
            if (record!.Files.FirstOrDefault(file => SamePath(file.Path, path)) is { AllowUserChanges: true } owned)
                owned.Sha256 = sha; // still RHI's file: its new bytes are what removal compares with
            else if (!existed)
                record.Files.Add(new LinuxDeployedFile { Path = Path.GetFullPath(path), Sha256 = sha, AllowUserChanges = true });
            _records.Upsert(scope.Stamp(record));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            var rollback = await scope.RollbackAsync().ConfigureAwait(false);
            if (rollback.Committed) return DeploymentScope.Landed("Luma Framework", false, path);
            AppLog.Warn("luma", $"Luma.toml could not be written for {game.Name}", ex);
            return ComponentOperationResult.Fail("Luma.toml could not be written: " + game.Name + DeploymentScope.RollbackNote(rollback));
        }
        await scope.CommitAsync().ConfigureAwait(false);
        return ComponentOperationResult.Ok($"{what} written: {game.Name}", path);
    }
}
