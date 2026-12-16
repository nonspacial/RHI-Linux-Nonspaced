using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Deployment;

/// <summary>One GitHub release of an Experimental add-on: its zip and GitHub's digest (null when none is published).</summary>
public sealed record ExperimentalRelease(string Version, string Tag, string AssetName, string AssetUrl, string? Sha256);

/// <summary>A release's files, taken out of its verified zip into <see cref="Directory"/> (<c>~/.cache/rhi-linux/&lt;component&gt;/&lt;version&gt;/files</c>).</summary>
public sealed record ExperimentalPayload(ExperimentalRelease Release, string Directory, string ZipSha256, bool DigestVerified)
{
    public string File(string name) => System.IO.Path.Combine(Directory, name);

    public bool Has(string name) => System.IO.File.Exists(File(name));
}

/// <summary>Where a payload file goes: ReShade's add-on folder, or the component's own shader tree (in ReShade.ini's search paths).</summary>
public enum ExperimentalTarget { AddonFolder, ShaderTree }

/// <summary>
/// One file an install places. <paramref name="Settings"/>: the component's own settings file (URTI's urti.ini): one the game
/// already has is the player's and stays as it is; RHI's copy may be changed by the ⚙ (removal takes it while it holds what
/// RHI last wrote).
/// </summary>
public sealed record ExperimentalFile(string Staged, ExperimentalTarget Target, string Name, bool Settings = false);

/// <summary>
/// w15/experimental (#367): the shared install, update and removal of upstream 2.9.6's Experimental ReShade add-ons (URTI,
/// CRCGI; upstream <c>UrtiService</c> / <c>CrcgiService</c> and <c>MainViewModel.Urti/Crcgi</c>). Upstream copies into the
/// game and lets its shader sync carry the effects; RHI Linux puts every file through one journaled
/// <see cref="DeploymentScope"/> whose commit point is the record:
/// <list type="bullet">
/// <item>the add-on (and a settings file) in ReShade's add-on folder (the binary folder, or ReShade.ini's AddonPath);</item>
/// <item>the effects in RHI's own shader tree <c>reshade-shaders/RHI/&lt;tree&gt;/Shaders</c>, added to ReShade.ini's
/// EffectSearchPaths (upstream puts them in the game's reshade-shaders through its sync);</item>
/// <item>ReShade's Generic Depth add-on taken out of <c>[ADDON] DisabledAddons</c> (RHI's ReShade.ini turns it off; the
/// effects read depth through it), and the effect's technique switched on in the game's preset, as upstream.</item>
/// </list>
/// Removal takes out exactly what the install put in, and makes every refusal before its first write. Never while the
/// game runs, never over a file RHI did not put there.
/// </summary>
public abstract class ExperimentalAddonDeploymentService
{
    // Fragments: the component's name comes first (the same in every language); pt-BR in the language files.
    public const string NotInstalledTail = " is not installed by RHI in this game.";
    public const string AlreadyInstalledTail = " is already installed by RHI in this game.";
    public const string NativeLinuxTail = " is a Windows ReShade add-on; it does not apply to native Linux games.";
    public const string BinaryFolderTail = " needs the game's executable folder: confirm the game's executable in Edit game first.";
    public const string NeedsReShadeTail = " is a ReShade add-on: install ReShade (with add-on support) first.";
    public const string AntiCheatTail = " hooks the game's rendering, and this game is on RHI's anti-cheat list: single player only, never online.";
    public const string ExternalTail = " is already in this game but was not installed by RHI; RHI does not overwrite it: ";
    public const string DownloadFailedTail = " could not be downloaded or checked, so nothing was changed. Try again later.";
    public const string NoReleaseTail = ": no release with its download was found on GitHub. Try again later.";
    public const string FailedRolledBackTail = " could not be changed, and what was done was undone. The log has the details.";
    public const string ModifiedTail = " was not changed: a file changed since RHI put it there (left as it is): ";
    public const string RunningTail = " can't change while the game is running: close the game, then try again.";
    public const string InstalledTail = " installed: ";
    public const string RemovedTail = " removed; ReShade and the game's own files were left as they were.";
    public const string KeptTail = " Kept (changed since RHI put them there): ";
    public const string UpToDateTail = " is up to date: ";
    public const string UpdateAvailableTail = " update available: ";
    public const string CheckFailedTail = ": RHI could not check GitHub for a newer release. Try again later.";
    public const string UpdatedTail = " updated to ";
    public const string PresetUnmappedTail = " The game's ReShade preset is named by a Windows drive path, so its effect was not switched on.";

    // Record metadata.
    internal const string MetaTag = "Experimental.Tag";
    internal const string MetaTechnique = "Experimental.Technique"; // the technique RHI switched on in the preset
    internal const string MetaTechniqueWasOn = "Experimental.TechniqueWasOn"; // "1": the player had it on already (RHI leaves it)
    internal const string MetaPresetPath = "Experimental.PresetPath";
    internal const string MetaPresetCreated = "Experimental.PresetCreated";
    internal const string MetaIniPath = "Experimental.ReShadeIniPath";
    internal const string MetaIniCreated = "Experimental.ReShadeIniCreated";
    internal const string MetaIniHash = "Experimental.ReShadeIniHash";
    internal const string MetaIniEffectAdded = "Experimental.EffectPathsAdded";
    internal const string MetaIniEffectKeyCreated = "Experimental.EffectKeyCreated";

    private readonly HttpClient _http;
    protected readonly LinuxDeploymentRecordStore Records;
    protected readonly DeploymentJournal? Journal;
    private readonly IGameRunningProbe _running;
    private readonly string _cacheRoot;

    protected ExperimentalAddonDeploymentService(HttpClient http, LinuxDeploymentRecordStore records, string cacheName,
        string? cacheRoot, DeploymentJournal? journal, IGameRunningProbe? running)
    {
        _http = http;
        Records = records;
        Journal = journal;
        _running = running ?? new LinuxGameRunningProbe();
        _cacheRoot = cacheRoot ?? Path.Combine(RHI.Platform.Linux.Paths.LinuxPaths.RhiCache, cacheName);
    }

    public abstract ManagedComponentKind Kind { get; }

    /// <summary>The name the row and messages use (upstream's).</summary>
    public abstract string DisplayName { get; }

    /// <summary>The GitHub release list (newest first).</summary>
    protected abstract string ReleasesApiUrl { get; }

    protected abstract TrustedDownloadPolicy DownloadPolicy { get; }

    /// <summary>The folder name of the component's shader tree under <c>reshade-shaders/RHI</c>.</summary>
    protected abstract string TreeName { get; }

    /// <summary>The release asset RHI installs from.</summary>
    protected abstract bool IsAsset(string assetName);

    /// <summary>Where each zip entry is staged (its file name in the payload folder), or null to leave it in the zip.</summary>
    protected abstract string? StagedName(string entryFullName);

    /// <summary>The release is whole (throws <see cref="InvalidDataException"/> otherwise); PE files are checked here.</summary>
    protected abstract void CheckPayload(string payloadDirectory);

    /// <summary>Why the component can't go in this game (null when it can). Read before anything is downloaded.</summary>
    public abstract string? IneligibleReason(DetectedGame game);

    /// <summary>What an install places for this game from <paramref name="payload"/> (metadata may take the choice it made).</summary>
    protected abstract IReadOnlyList<ExperimentalFile> Plan(DetectedGame game, ExperimentalPayload payload, IDictionary<string, string> metadata);

    /// <summary>The preset technique to switch on ("Name@file.fx"), or null for none.</summary>
    protected abstract string? TechniqueToken(ExperimentalPayload payload, IReadOnlyList<ExperimentalFile> files);

    /// <summary>What the install message adds after the version (how to use it in the game, warnings).</summary>
    protected virtual string InstalledNote(DetectedGame game, IReadOnlyDictionary<string, string> metadata) => "";

    public LinuxDeploymentRecord? GetRecord(DetectedGame game) => Records.Find(game, Kind);

    /// <summary>A file of a cached release's payload (it may not be there).</summary>
    protected string CacheFile(string version, string name) => Path.Combine(_cacheRoot, version, "files", name);

    /// <summary>The game's RHI shader tree for this component's effects.</summary>
    public string TreeRoot(string binaryDirectory) => Path.Combine(binaryDirectory, "reshade-shaders", "RHI", TreeName);

    private string EffectSearchPath => @".\reshade-shaders\RHI\" + TreeName + @"\Shaders\**";

    /// <summary>The shared eligibility checks: a Windows game whose executable folder is known.</summary>
    protected string? CommonIneligibleReason(DetectedGame game)
    {
        if (string.Equals(game.Runner, "Native Linux", StringComparison.OrdinalIgnoreCase)) return DisplayName + NativeLinuxTail;
        if (string.IsNullOrWhiteSpace(game.BinaryDirectory) || !Directory.Exists(game.BinaryDirectory)) return DisplayName + BinaryFolderTail;
        return game.OnAntiCheatList ? DisplayName + AntiCheatTail : null;
    }

    // ── Releases ──────────────────────────────────────────────────────────────

    /// <summary>
    /// The newest full release (no drafts or pre-releases, upstream's <c>releases/latest</c>) with the component's asset. A
    /// release without it is skipped (URTI's v109 holds only its Unreal build; v108 is the newest with URTI.zip).
    /// </summary>
    internal ExperimentalRelease? ParseNewest(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return null;
            foreach (var release in document.RootElement.EnumerateArray())
            {
                if (release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) continue;
                if (release.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True) continue;
                var tag = release.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
                if (string.IsNullOrWhiteSpace(tag) || NormalizeVersion(tag) is not { } version) continue;
                if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) continue;
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                    var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url) || !IsAsset(name)) continue;
                    var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
                    var sha = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                        ? digest["sha256:".Length..].Trim().ToLowerInvariant() : null;
                    return new ExperimentalRelease(version, tag, name, url, sha);
                }
            }
        }
        catch (JsonException) { }
        return null;
    }

    /// <summary>"v108" → "108", "v2.4.0" → "2.4.0"; null when the tag is not a plain version (it becomes a folder name).</summary>
    internal static string? NormalizeVersion(string tag)
    {
        var value = tag.Trim();
        if (value.StartsWith('v') || value.StartsWith('V')) value = value[1..];
        return Regex.IsMatch(value, @"^[0-9]+(?:\.[0-9]+){0,3}$", RegexOptions.CultureInvariant) ? value : null;
    }

    /// <summary>The newest release, or null when none could be read (logged).</summary>
    protected async Task<ExperimentalRelease?> FetchNewestAsync(CancellationToken cancellationToken)
    {
        try
        {
            var json = await TrustedDownload.GetStringAsync(_http, ReleasesApiUrl, DownloadSources.GitHubApi, cancellationToken: cancellationToken).ConfigureAwait(false);
            var release = ParseNewest(json);
            if (release is null) AppLog.Warn(Kind.ToString(), "No release with its download in " + ReleasesApiUrl);
            return release;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            AppLog.Warn(Kind.ToString(), "The release list could not be read", ex);
            return null;
        }
    }

    /// <summary>
    /// The release's files: the zip through the cache (its stamp, and GitHub's digest when published, are checked), taken
    /// out by name into a fresh folder and checked (<see cref="CheckPayload"/>). Throws when it is not whole.
    /// </summary>
    protected async Task<ExperimentalPayload> EnsurePayloadAsync(ExperimentalRelease release, CancellationToken cancellationToken)
    {
        var versionDir = Path.Combine(_cacheRoot, release.Version);
        Directory.CreateDirectory(versionDir);
        var zip = await TrustedDownload.EnsureVerifiedAsync(_http, release.AssetUrl, Path.Combine(versionDir, release.AssetName), DownloadPolicy,
            release.Version, release.Sha256, cancellationToken: cancellationToken).ConfigureAwait(false);
        var files = Path.Combine(versionDir, "files");
        if (Directory.Exists(files)) Directory.Delete(files, recursive: true);
        Directory.CreateDirectory(files);
        using (var archive = ZipFile.OpenRead(zip.Path))
        {
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name) || StagedName(entry.FullName.Replace('\\', '/')) is not { } name) continue;
                if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or "..") continue;
                var target = Path.Combine(files, name);
                if (File.Exists(target)) continue; // the first entry of a name wins
                await ReShadeArchiveExtractor.ExtractEntryOrThrowAsync(entry, target, TrustedDownloadPolicy.AddonMaxBytes, cancellationToken).ConfigureAwait(false);
            }
        }
        CheckPayload(files);
        return new ExperimentalPayload(release, files, zip.Sha256, zip.DigestVerified);
    }

    /// <summary>A file of the payload is a 64-bit Windows program (throws otherwise).</summary>
    protected static void RequireX64(string directory, string name)
    {
        var path = Path.Combine(directory, name);
        if (!File.Exists(path) || PeArchitectureDetector.Detect(path) != PeArchitecture.X64)
            throw new InvalidDataException("Not a 64-bit Windows program in the release: " + name);
    }

    /// <summary>The payload holds each of <paramref name="names"/> (throws otherwise).</summary>
    protected static void RequireFiles(string directory, params string[] names)
    {
        foreach (var name in names)
            if (!File.Exists(Path.Combine(directory, name))) throw new InvalidDataException("The release zip does not hold " + name);
    }

    // ── Install ───────────────────────────────────────────────────────────────

    /// <summary>Downloads the newest release and installs it (refusals first; one journaled operation).</summary>
    public Task<ComponentOperationResult> InstallAsync(DetectedGame game, CancellationToken cancellationToken = default)
        => InstallAsync(game, null, cancellationToken);

    /// <param name="seed">Choices the record starts with (CRCGI's build), read by <see cref="Plan"/>.</param>
    protected async Task<ComponentOperationResult> InstallAsync(DetectedGame game, IReadOnlyDictionary<string, string>? seed, CancellationToken cancellationToken)
    {
        if (GetRecord(game) is not null) return ComponentOperationResult.Fail(DisplayName + AlreadyInstalledTail);
        if (IneligibleReason(game) is { } ineligible) return ComponentOperationResult.Fail(ineligible);
        var binaryDir = Path.GetFullPath(game.BinaryDirectory!);
        if (!GitHubReShadeAddonDeploymentService.HasReShade(binaryDir) && !VulkanReShadeInUse(game))
            return ComponentOperationResult.Fail(DisplayName + NeedsReShadeTail);
        if (_running.IsRunning(game)) return ComponentOperationResult.Fail(DisplayName + RunningTail);
        var addonFolder = AddonPathFolder.Resolve(binaryDir, game.PrefixPath);
        if (addonFolder.Refusal is not null) return ComponentOperationResult.Fail(addonFolder.Refusal);
        var addonDir = addonFolder.Folder;

        // The network half: every download and check before the first change.
        ExperimentalPayload payload;
        try
        {
            if (await FetchNewestAsync(cancellationToken).ConfigureAwait(false) is not { } release)
                return ComponentOperationResult.Fail(DisplayName + NoReleaseTail);
            payload = await EnsurePayloadAsync(release, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            AppLog.Warn(Kind.ToString(), $"{game.Name}: the download failed", ex);
            return ComponentOperationResult.Fail(DisplayName + DownloadFailedTail);
        }

        var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [MetaTag] = payload.Release.Tag };
        foreach (var (key, value) in seed ?? new Dictionary<string, string>()) metadata[key] = value;
        var plan = Plan(game, payload, metadata);
        foreach (var file in plan.Where(f => !f.Settings))
            if (ReShadeDeploymentService.FindFileCaseInsensitive(FolderOf(file, addonDir, binaryDir), file.Name) is { } existing)
                return ComponentOperationResult.Fail(DisplayName + ExternalTail + existing);
        var technique = TechniqueToken(payload, plan);

        var (opened, refusal) = await DeploymentScope.BeginAsync(Journal, DisplayName + " install: " + game.Name, game, Kind, cancellationToken).ConfigureAwait(false);
        if (refusal is not null) return ComponentOperationResult.Fail(refusal);
        await using var scope = opened!;
        cancellationToken = OperationCancellation.BeginWrites(cancellationToken);
        var created = new List<string>();
        var notes = new StringBuilder();
        var foldersAdded = new[] { TreeRoot(binaryDir) }
            .Select(folder => GitcUpliftDeploymentService.FirstMissingFolder(folder, binaryDir)).OfType<string>().ToList();
        try
        {
            var files = new List<LinuxDeployedFile>();
            await AddonPathFolder.CreateJournaledAsync(addonDir, scope.Operation, created, CancellationToken.None).ConfigureAwait(false);
            foreach (var file in plan)
            {
                var folder = FolderOf(file, addonDir, binaryDir);
                if (file.Settings && ReShadeDeploymentService.FindFileCaseInsensitive(folder, file.Name) is not null) continue; // the player's
                var target = Path.Combine(folder, file.Name);
                Directory.CreateDirectory(folder);
                var sha = await scope.PlaceCopyAsync(payload.File(file.Staged), target, CancellationToken.None, overwrite: false).ConfigureAwait(false);
                Dlss5FeederFullDeploymentService.NormalizeReadableFile(target);
                files.Add(new LinuxDeployedFile { Path = target, ExistedBeforeInstall = false, Sha256 = sha, AllowUserChanges = file.Settings });
            }
            VerifiedDownload.Record(metadata, payload.ZipSha256, payload.DigestVerified);

            // ReShade.ini: the effect tree in the search paths, Generic Depth on (tracked before, declared after).
            var iniPath = ReShadeIniManager.ResolveIniPath(binaryDir);
            var iniTarget = ReShadeIniManager.ResolveWriteTarget(iniPath, binaryDir, game.InstallPath);
            await scope.TrackAsync(iniTarget, CancellationToken.None).ConfigureAwait(false);
            var iniResult = plan.Any(f => f.Target == ExperimentalTarget.ShaderTree)
                ? ReShadeIniManager.Apply(binaryDir, [EffectSearchPath], [], gameRoot: game.InstallPath)
                : null;
            // Generic Depth on; whether RHI turned it on is one fact of the game, shared with HSF (GenericDepthOwnership, S1).
            GenericDepthOwnership.Record(metadata, EnableGenericDepth(iniPath, binaryDir, game.InstallPath), Records, game, Kind);
            if (File.Exists(iniTarget)) await scope.DeclareWrittenContentAsync(iniTarget, CancellationToken.None).ConfigureAwait(false);
            RecordIni(metadata, iniPath, iniResult);

            if (technique is not null
                && await EditPresetAsync(scope, game, binaryDir, metadata, files, text =>
                {
                    var (on, already, _) = ReShadePresetText.AddTechnique(text, technique);
                    metadata[MetaTechnique] = technique;
                    if (already) metadata[MetaTechniqueWasOn] = "1";
                    return on;
                }).ConfigureAwait(false) is false)
                notes.Append(PresetUnmappedTail);

            Records.Upsert(scope.Stamp(new LinuxDeploymentRecord
            {
                GameKey = LinuxDeploymentRecordStore.GameKey(game),
                GameName = game.Name,
                Component = Kind,
                BinaryDirectory = binaryDir,
                SourceUrl = payload.Release.AssetUrl,
                Version = payload.Release.Version,
                InstalledAtUtc = DateTime.UtcNow,
                Files = files,
                DirectoriesCreatedByRhi = [.. foldersAdded, .. created],
                Metadata = metadata
            }));
        }
        catch (Exception ex)
        {
            AppLog.Warn(Kind.ToString(), $"{game.Name}: the install failed", ex);
            var rollback = await scope.RollbackAsync().ConfigureAwait(false);
            if (rollback.Committed) return DeploymentScope.Landed(DisplayName);
            if (rollback.RolledBack) AddonPathFolder.RemoveCreated(created);
            return ComponentOperationResult.Fail(DisplayName + FailedRolledBackTail + DeploymentScope.RollbackNote(rollback));
        }
        await scope.CommitAsync().ConfigureAwait(false);
        return ComponentOperationResult.Ok(DisplayName + InstalledTail + payload.Release.Version + "." + notes + InstalledNote(game, metadata));
    }

    private string FolderOf(ExperimentalFile file, string addonDir, string binaryDir)
        => file.Target == ExperimentalTarget.AddonFolder ? addonDir : Path.Combine(TreeRoot(binaryDir), "Shaders");

    private bool VulkanReShadeInUse(DetectedGame game)
        => game.EffectiveGraphicsApi == GraphicsApi.Vulkan && Records.Find(game, ManagedComponentKind.ReShade) is not null;

    /// <summary>
    /// Takes Generic Depth out of <c>[ADDON] DisabledAddons</c> (RHI's ReShade.ini turns it off; URTI and CRCGI read depth
    /// through it). True when RHI changed the line. The caller tracks and declares the file.
    /// </summary>
    private static bool EnableGenericDepth(string iniPath, string binaryDir, string? gameRoot)
    {
        if (!File.Exists(iniPath)) return false;
        var lines = IniLines.Read(iniPath);
        if (!GenericDepthOwnership.Enable(lines)) return false;
        AtomicFile.ReplaceUserFileLines(iniPath, lines, linkPolicy: ReShadeIniManager.LinkPolicy(iniPath, binaryDir, gameRoot),
            readOnly: ReadOnlyUserFile.WriteKeepingLock);
        return true;
    }

    /// <summary>Generic Depth back off when this is the last of its users and RHI turned it on (S1).</summary>
    private void RestoreGenericDepth(string iniPath, LinuxDeploymentRecord record, DetectedGame game)
    {
        if (!GenericDepthOwnership.TurnOffAtRemoval(Records, game, record) || !File.Exists(iniPath)) return;
        var lines = IniLines.Read(iniPath);
        if (!GenericDepthOwnership.Disable(lines)) return;
        AtomicFile.ReplaceUserFileLines(iniPath, lines, linkPolicy: ReShadeIniManager.LinkPolicy(iniPath, record.BinaryDirectory, game.InstallPath),
            readOnly: ReadOnlyUserFile.WriteKeepingLock);
    }

    private static void RecordIni(Dictionary<string, string> metadata, string iniPath, ReShadeIniApplyResult? iniResult)
    {
        metadata[MetaIniPath] = iniPath;
        if (iniResult is not null)
        {
            metadata[MetaIniCreated] = iniResult.CreatedByRhi ? "1" : "0";
            metadata[MetaIniEffectKeyCreated] = iniResult.EffectKeyCreated ? "1" : "0";
            metadata[MetaIniEffectAdded] = JsonSerializer.Serialize(iniResult.AddedEffectPaths);
        }
        metadata[MetaIniHash] = File.Exists(iniPath) ? FileHash.Sha256Hex(iniPath) : "";
    }

    /// <summary>
    /// Edits the game's preset through <paramref name="scope"/> (tracked, written under ReShade.ini's link rule, declared). A
    /// preset that is not there yet is created and becomes one of the record's files. False when the preset is named by a
    /// Windows drive path RHI can't map (left alone).
    /// </summary>
    private static async Task<bool> EditPresetAsync(DeploymentScope scope, DetectedGame game, string binaryDir,
        Dictionary<string, string> metadata, List<LinuxDeployedFile> files, Func<string, string> edit)
    {
        var preset = ReShadePresetFile.Resolve(binaryDir);
        if (preset is null) return false;
        metadata[MetaPresetPath] = preset;
        var existing = ReShadePresetFile.Read(preset);
        var text = edit(existing ?? "");
        if (existing is null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(preset)!);
            var sha = await scope.PlaceBytesAsync(preset, new UTF8Encoding(false).GetBytes(text), CancellationToken.None).ConfigureAwait(false);
            metadata[MetaPresetCreated] = "1";
            files.Add(new LinuxDeployedFile { Path = preset, ExistedBeforeInstall = false, Sha256 = sha, AllowUserChanges = true });
            return true;
        }
        if (string.Equals(text, existing, StringComparison.Ordinal)) return true;
        var target = ReShadePresetFile.WriteTarget(preset, binaryDir, game.InstallPath);
        await scope.TrackAsync(target, CancellationToken.None).ConfigureAwait(false);
        ReShadePresetFile.Write(preset, text, binaryDir, game.InstallPath);
        await scope.DeclareWrittenContentAsync(target, CancellationToken.None).ConfigureAwait(false);
        return true;
    }

    // ── Remove ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Takes out what the install put in: the add-on and effects (only while they hold RHI's bytes: a changed one stops the
    /// removal before anything changes), a settings file or preset RHI created and nobody changed since, the technique and
    /// search path RHI added, and Generic Depth back off when RHI turned it on and nothing else needs it.
    /// <para>#341 and round 1 (Sol S3, S5): the whole removal is planned before its first write, so the dry run of Uninstall
    /// game sees every refusal: every file it hashes is read, every folder it writes in must take a new file, and whether a
    /// preset RHI created goes is decided first (a kept one loses only the technique RHI added).</para>
    /// </summary>
    public async Task<ComponentOperationResult> RemoveAsync(DetectedGame game, CancellationToken cancellationToken = default)
    {
        var record = GetRecord(game);
        if (record is null) return ComponentOperationResult.Fail(DisplayName + NotInstalledTail);
        if (_running.IsRunning(game)) return ComponentOperationResult.Fail(DisplayName + RunningTail);
        if (await PlanRemovalAsync(game, record, cancellationToken).ConfigureAwait(false) is not { } plan)
            return ComponentOperationResult.Fail(LinuxManagedComponentService.RemovalUnreadableMessage);
        if (plan.Refusal is not null) return ComponentOperationResult.Fail(plan.Refusal);

        var (opened, refusal) = await DeploymentScope.BeginRemovalAsync(Journal, Records, DisplayName + " removal: " + game.Name, game, Kind, cancellationToken).ConfigureAwait(false);
        if (refusal is not null) return ComponentOperationResult.Fail(refusal);
        await using var scope = opened!;
        cancellationToken = OperationCancellation.BeginWrites(cancellationToken);
        try
        {
            var binaryDir = record.BinaryDirectory;
            // The technique RHI switched on comes out of a preset that stays (one the player had on stays on).
            if (plan.TechniqueToRemove is { } token && plan.PresetPath is { } presetPath)
            {
                var text = await File.ReadAllTextAsync(presetPath, CancellationToken.None).ConfigureAwait(false);
                var (back, changed) = ReShadePresetText.RemoveTechnique(text, token);
                if (changed)
                {
                    var target = ReShadePresetFile.WriteTarget(presetPath, binaryDir, game.InstallPath);
                    await scope.TrackAsync(target, CancellationToken.None).ConfigureAwait(false);
                    ReShadePresetFile.Write(presetPath, back, binaryDir, game.InstallPath);
                    await scope.DeclareWrittenContentAsync(target, CancellationToken.None).ConfigureAwait(false);
                }
            }

            if (plan.IniPath is { } iniPath)
            {
                var iniTarget = ReShadeIniManager.ResolveWriteTarget(iniPath, binaryDir, game.InstallPath);
                await scope.TrackAsync(iniTarget, CancellationToken.None).ConfigureAwait(false);
                RestoreGenericDepth(iniPath, record, game);
                ReShadeIniManager.Cleanup(iniPath,
                    record.Metadata.GetValueOrDefault(MetaIniCreated) == "1",
                    record.Metadata.GetValueOrDefault(MetaIniHash),
                    ReadList(record.Metadata.GetValueOrDefault(MetaIniEffectAdded)), [],
                    record.Metadata.GetValueOrDefault(MetaIniEffectKeyCreated) == "1", false, game.InstallPath);
                if (File.Exists(iniTarget)) await scope.DeclareWrittenContentAsync(iniTarget, CancellationToken.None).ConfigureAwait(false);
            }

            foreach (var path in plan.Delete)
                await scope.DeleteAsync(path, CancellationToken.None).ConfigureAwait(false);
            Records.Commit([], [(game, Kind)]);
        }
        catch (Exception ex)
        {
            AppLog.Warn(Kind.ToString(), $"{game.Name}: the removal failed", ex);
            var rollback = await scope.RollbackRemovalAsync(Records, game, record, Kind.ToString()).ConfigureAwait(false);
            if (rollback.Committed) return DeploymentScope.Landed(DisplayName, removal: true);
            return ComponentOperationResult.Fail(DisplayName + FailedRolledBackTail + DeploymentScope.RollbackNote(rollback));
        }
        await scope.CommitAsync().ConfigureAwait(false);
        foreach (var directory in record.DirectoriesCreatedByRhi.OrderByDescending(d => d.Length))
            FileCleanup.TryDeleteEmptyTree(directory);
        return ComponentOperationResult.Ok(DisplayName + RemovedTail + (plan.Kept.Count == 0 ? "" : KeptTail + string.Join(", ", plan.Kept.Select(Path.GetFileName)) + "."));
    }

    /// <summary>What a removal will do, decided before its first write; <see cref="Refusal"/> when it can't go ahead.</summary>
    private sealed record RemovalPlan(string? Refusal, IReadOnlyList<string> Delete, IReadOnlyList<string> Kept, string? TechniqueToRemove,
        string? PresetPath, string? IniPath);

    /// <summary>
    /// The removal's plan: every recorded file hashed now (a changed add-on or effect refuses; a changed settings file or
    /// preset is kept), the preset's fate, and every folder it will write in checked. Null when a file can't be read.
    /// </summary>
    private async Task<RemovalPlan?> PlanRemovalAsync(DetectedGame game, LinuxDeploymentRecord record, CancellationToken cancellationToken)
    {
        RemovalPlan Refuse(string why) => new(why, [], [], null, null, null);
        var delete = new List<string>();
        var kept = new List<string>();
        try
        {
            foreach (var file in record.Files.Where(f => !f.ExistedBeforeInstall && File.Exists(f.Path)))
            {
                var same = FileHash.HexEquals(await FileHash.Sha256HexAsync(file.Path, cancellationToken).ConfigureAwait(false), file.Sha256 ?? "");
                if (same) delete.Add(file.Path);
                else if (file.AllowUserChanges) kept.Add(file.Path);
                else return Refuse(DisplayName + ModifiedTail + file.Path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn(Kind.ToString(), $"{game.Name}: a file could not be read for the removal", ex);
            return null;
        }
        delete.AddRange(ExtraFilesToDelete(record).Where(File.Exists));

        var presetPath = record.Metadata.GetValueOrDefault(MetaPresetPath) is { Length: > 0 } p && File.Exists(p) ? p : null;
        var presetGoes = presetPath is not null && delete.Any(d => PathIdentity.AreSame(d, presetPath));
        var token = record.Metadata.GetValueOrDefault(MetaTechnique);
        var playersOwn = record.Metadata.GetValueOrDefault(MetaTechniqueWasOn) == "1" || token?.StartsWith("user:", StringComparison.Ordinal) == true;
        var technique = presetPath is not null && !presetGoes && !playersOwn && !string.IsNullOrWhiteSpace(token) ? token : null;
        if (technique is not null
            && RemovalPreflight.LinkRefusal(() => ReShadePresetFile.WriteTarget(presetPath!, record.BinaryDirectory, game.InstallPath)) is { } presetRefusal)
            return Refuse(presetRefusal);
        var iniPath = record.Metadata.GetValueOrDefault(MetaIniPath) is { Length: > 0 } i && File.Exists(i) ? i : null;
        if (iniPath is not null
            && RemovalPreflight.LinkRefusal(() => ReShadeIniManager.ResolveWriteTarget(iniPath, record.BinaryDirectory, game.InstallPath)) is { } iniRefusal)
            return Refuse(iniRefusal);
        // Round 2 (Sol S7): every file the operation snapshots is read now (the deletions, the preset it edits, the
        // ReShade.ini it resolves to), so an unreadable one refuses in the dry run, not after the first write.
        var snapshots = new List<string>(delete);
        if (technique is not null) snapshots.Add(ReShadePresetFile.WriteTarget(presetPath!, record.BinaryDirectory, game.InstallPath));
        if (iniPath is not null) snapshots.Add(ReShadeIniManager.ResolveWriteTarget(iniPath, record.BinaryDirectory, game.InstallPath));
        foreach (var path in snapshots.Where(File.Exists))
            if (!Readable(path)) return null;
        // A deletion is journaled beside the file (and a preset write needs its temp file there): each folder must take a new file.
        foreach (var folder in delete.Select(Path.GetDirectoryName).OfType<string>().Distinct(StringComparer.Ordinal))
            if (Directory.Exists(folder) && !AtomicFile.CanCreateFilesIn(folder))
                return Refuse(AtomicFile.FolderNotWritablePrefix + folder);
        return new(null, delete, kept, technique, presetPath, iniPath);
    }

    /// <summary>
    /// Round 1 (Sol S2, S4): the installed component to another set of files of the newest release (CRCGI's build), in place:
    /// the release is fetched and checked first (a failure changes nothing), then the old files go and the new ones come in
    /// one journaled operation whose commit point is the record, so an interrupted change puts the old ones back. The preset
    /// (and every value the ⚙ wrote in it), the settings files, ReShade.ini and Generic Depth are left as they are.
    /// </summary>
    protected async Task<ComponentOperationResult> ReplaceFilesAsync(DetectedGame game, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken)
    {
        var record = GetRecord(game);
        if (record is null) return ComponentOperationResult.Fail(DisplayName + NotInstalledTail);
        if (_running.IsRunning(game)) return ComponentOperationResult.Fail(DisplayName + RunningTail);
        var addonFolder = AddonPathFolder.Resolve(record.BinaryDirectory, game.PrefixPath);
        if (addonFolder.Refusal is not null) return ComponentOperationResult.Fail(addonFolder.Refusal);
        ExperimentalPayload payload;
        try
        {
            if (await FetchNewestAsync(cancellationToken).ConfigureAwait(false) is not { } release)
                return ComponentOperationResult.Fail(DisplayName + NoReleaseTail);
            payload = await EnsurePayloadAsync(release, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            AppLog.Warn(Kind.ToString(), $"{game.Name}: the download failed", ex);
            return ComponentOperationResult.Fail(DisplayName + DownloadFailedTail);
        }
        var metadata = new Dictionary<string, string>(record.Metadata, StringComparer.OrdinalIgnoreCase) { [MetaTag] = payload.Release.Tag };
        foreach (var (key, value) in changes) metadata[key] = value;
        var plan = Plan(game, payload, metadata).Where(f => !f.Settings).ToList();
        var targets = plan.Select(f => Path.Combine(FolderOf(f, addonFolder.Folder, record.BinaryDirectory), f.Name)).ToList();
        var old = record.Files.Where(f => !f.AllowUserChanges).ToList();
        try
        {
            foreach (var file in old.Where(f => File.Exists(f.Path)))
                if (!FileHash.HexEquals(await FileHash.Sha256HexAsync(file.Path, cancellationToken).ConfigureAwait(false), file.Sha256 ?? ""))
                    return ComponentOperationResult.Fail(DisplayName + ModifiedTail + file.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn(Kind.ToString(), $"{game.Name}: a file could not be read for the change", ex);
            return ComponentOperationResult.Fail(LinuxManagedComponentService.RemovalUnreadableMessage);
        }
        foreach (var target in targets.Where(t => File.Exists(t) && !old.Any(f => PathIdentity.AreSame(f.Path, t))))
            return ComponentOperationResult.Fail(DisplayName + ExternalTail + target);

        var (opened, refusal) = await DeploymentScope.BeginAsync(Journal, DisplayName + " change: " + game.Name, game, Kind, cancellationToken).ConfigureAwait(false);
        if (refusal is not null) return ComponentOperationResult.Fail(refusal);
        await using var scope = opened!;
        cancellationToken = OperationCancellation.BeginWrites(cancellationToken);
        try
        {
            foreach (var file in old.Where(f => File.Exists(f.Path) && !targets.Any(t => PathIdentity.AreSame(t, f.Path))))
                await scope.DeleteAsync(file.Path, CancellationToken.None).ConfigureAwait(false);
            var files = record.Files.Where(f => f.AllowUserChanges).ToList();
            for (var i = 0; i < plan.Count; i++)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(targets[i])!);
                var sha = await scope.PlaceCopyAsync(payload.File(plan[i].Staged), targets[i], CancellationToken.None, overwrite: true).ConfigureAwait(false);
                Dlss5FeederFullDeploymentService.NormalizeReadableFile(targets[i]);
                files.Add(new LinuxDeployedFile { Path = targets[i], ExistedBeforeInstall = false, Sha256 = sha });
            }
            VerifiedDownload.Record(metadata, payload.ZipSha256, payload.DigestVerified);
            var updated = LinuxDeploymentRecordStore.Clone(record);
            updated.Files = files;
            updated.Version = payload.Release.Version;
            updated.SourceUrl = payload.Release.AssetUrl;
            updated.Metadata = metadata;
            Records.Upsert(scope.Stamp(updated));
        }
        catch (Exception ex)
        {
            AppLog.Warn(Kind.ToString(), $"{game.Name}: the change failed", ex);
            var rollback = await scope.RollbackAsync().ConfigureAwait(false);
            if (rollback.Committed) return DeploymentScope.Landed(DisplayName);
            return ComponentOperationResult.Fail(DisplayName + FailedRolledBackTail + DeploymentScope.RollbackNote(rollback));
        }
        await scope.CommitAsync().ConfigureAwait(false);
        return ComponentOperationResult.Ok(DisplayName + InstalledTail + payload.Release.Version + "." + InstalledNote(game, metadata));
    }

    /// <summary>The file opens for reading (a journal snapshot of it would work).</summary>
    private static bool Readable(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("experimental", "A file the removal would snapshot can't be read: " + path, ex);
            return false;
        }
    }

    /// <summary>Files the component writes itself that removal also takes (URTI's log, as upstream).</summary>
    protected virtual IEnumerable<string> ExtraFilesToDelete(LinuxDeploymentRecord record) => [];

    // ── Update ────────────────────────────────────────────────────────────────

    public async Task<ManagedUpdateCheck> CheckUpdateAsync(DetectedGame game, CancellationToken cancellationToken = default)
    {
        var record = GetRecord(game);
        if (record is null) return new ManagedUpdateCheck(false, false, DisplayName + NotInstalledTail);
        if (await ManagedUpdateFileGuard.HeldAsync(Journal, game, Kind, record.Version).ConfigureAwait(false) is { } held) return held;
        if (await FetchNewestAsync(cancellationToken).ConfigureAwait(false) is not { } release)
            return new ManagedUpdateCheck(true, false, DisplayName + CheckFailedTail, record.Version, CouldNotCheck: true);
        // Never back to an older release on its own (upstream PulledReleases).
        var update = ReleaseVersions.Compare(release.Version, record.Version) is > 0;
        return new ManagedUpdateCheck(true, update,
            (update ? DisplayName + UpdateAvailableTail + $"{record.Version} → {release.Version}" : DisplayName + UpToDateTail + record.Version) + ".",
            record.Version, release.Version);
    }

    /// <summary>
    /// The installed add-on and effects to the newest release, all in one journaled swap (all or none). A settings file and
    /// the preset are left as they are. Refused while the game runs and when a file changed outside RHI.
    /// </summary>
    public async Task<ComponentOperationResult> UpdateAsync(DetectedGame game, CancellationToken cancellationToken = default)
    {
        var record = GetRecord(game);
        if (record is null) return ComponentOperationResult.Fail(DisplayName + NotInstalledTail);
        if (_running.IsRunning(game)) return ComponentOperationResult.Fail(DisplayName + RunningTail);
        ExperimentalPayload payload;
        try
        {
            if (await FetchNewestAsync(cancellationToken).ConfigureAwait(false) is not { } release)
                return ComponentOperationResult.Fail(DisplayName + NoReleaseTail);
            // Never back to an older release on its own (upstream PulledReleases): an older newest one leaves the install as it is.
            if (ReleaseVersions.IsOlder(release.Version, record.Version))
                return ComponentOperationResult.Ok(DisplayName + UpToDateTail + record.Version + ".");
            payload = await EnsurePayloadAsync(release, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            AppLog.Warn(Kind.ToString(), $"{game.Name}: the update download failed", ex);
            return ComponentOperationResult.Fail(DisplayName + DownloadFailedTail);
        }
        var items = UpdateItems(record, payload);
        try
        {
            var changed = await ManagedFileSwap.ReplaceAsync(record, items, updated =>
            {
                updated.Version = payload.Release.Version;
                updated.SourceUrl = payload.Release.AssetUrl;
                updated.Metadata[MetaTag] = payload.Release.Tag;
                VerifiedDownload.Record(updated.Metadata, payload.ZipSha256, payload.DigestVerified);
                Records.Upsert(updated);
            }, cancellationToken, Journal, game).ConfigureAwait(false);
            return ComponentOperationResult.Ok(DisplayName + UpdatedTail + payload.Release.Version + ".",
                changed == 0 ? [] : items.Select(i => i.RecordedPath).ToArray());
        }
        catch (Exception ex) when (ex is ManagedFileRestoreException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            AppLog.Warn(Kind.ToString(), $"{game.Name}: the update was refused", ex);
            return ComponentOperationResult.Fail(DisplayName + ModifiedTail + record.BinaryDirectory);
        }
    }

    /// <summary>The recorded files an update replaces, each with its new source (settings files and the preset are not among them).</summary>
    protected virtual IReadOnlyList<(string RecordedPath, string SourcePath)> UpdateItems(LinuxDeploymentRecord record, ExperimentalPayload payload)
    {
        var items = new List<(string, string)>();
        foreach (var file in record.Files.Where(f => !f.AllowUserChanges))
            if (payload.Has(Path.GetFileName(file.Path)))
                items.Add((file.Path, payload.File(Path.GetFileName(file.Path))));
        return items;
    }

    private static IReadOnlyList<string> ReadList(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<string>>(json) ?? []; }
        catch (JsonException) { return []; }
    }
}
