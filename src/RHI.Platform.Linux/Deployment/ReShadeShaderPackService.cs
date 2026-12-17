using System.IO.Compression;
using System.Text.Json;
using RHI.Core;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Persistence;
using RHI.Platform.Linux.Settings;

namespace RHI.Platform.Linux.Deployment;

public sealed record ReShadeShaderPackInfo(
    string Id,
    string DisplayName,
    string Description,
    string Category = "Extra",
    IReadOnlyList<string>? Requires = null,
    bool IsCustom = false,
    // #351 (upstream 2.9.6.6): the pack's repository page for the Shader Picker's Details link (null: none).
    string? RepositoryUrl = null);

public sealed record ReShadeShaderPackFileInfo(
    string PackId,
    string Selector,
    string DisplayPath,
    bool IsTexture,
    bool IsExcluded);

internal sealed record ReShadeShaderSyncResult(
    string RootDirectory,
    IReadOnlyList<string> EffectSearchPaths,
    IReadOnlyList<string> TextureSearchPaths,
    IReadOnlyList<string> PackIds);

/// <summary>
/// Linux-native shader pack manager aligned with upstream RHI behavior.
/// Managed files are isolated under reshade-shaders/RHI and guarded by SHA-256.
/// The built-in catalog mirrors upstream's DefaultPacks and can be remotely amended
/// by manifest.shaderPacks. Local custom shaders live under XDG_DATA_HOME.
/// </summary>
public sealed partial class ReShadeShaderPackService
{
    /// <summary>A sync staged and validated by <see cref="PrepareSyncAsync"/>, applied by <see cref="ApplySync"/>.</summary>
    internal sealed record PreparedShaderSync(
        string Root,
        string ManifestPath,
        Manifest Previous,
        string[] Normalized,
        Dictionary<string, string> StagedById,
        Dictionary<string, HashSet<string>> ExclusionsById,
        bool NeedsCoreHeaders,
        string? CoreHeadersStaged);

    internal sealed class Manifest
    {
        public int Schema { get; set; } = 2;
        public List<string> PackIds { get; set; } = [];
        public List<ManifestFile> Files { get; set; } = [];
    }

    internal sealed class ManifestFile
    {
        public string RelativePath { get; set; } = "";
        public string Sha256 { get; set; } = "";
    }

    private sealed class PackSettings
    {
        public int Schema { get; set; } = 1;
        public Dictionary<string, List<string>> ExcludedFiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }


    private static readonly ReShadeShaderPackDefinition CoreHeadersPack = new(
        "ReShadeCoreHeaders",
        "ReShade core headers",
        "Hidden dependency for third-party shader packs.",
        ReShadeShaderPackSourceKind.DirectUrl,
        "https://github.com/crosire/reshade-shaders/archive/refs/heads/slim.zip");

    private static readonly string[] CoreHeaderNames = ["ReShade.fxh", "ReShadeUI.fxh"];

    /// <summary>RHI's folder for ReShade's core headers, beside the packs (#239).</summary>
    private const string CoreFolder = "_Core";

    /// <summary>
    /// Fixed text before the path of a file in RHI's shader folder that is not RHI's as recorded (PT-BR pair). Review F3 (owner
    /// wording rule): what happened, then the way out, the path last; the sync is still refused (never discarded).
    /// </summary>
    public const string ProtectedShaderFilePrefix =
        "A shader file in RHI's folder is not the one RHI placed (it was changed or added outside RHI), so RHI left it alone. Move or delete it, or untick its pack in Shaders/Add-ons, then try again: ";

    /// <summary>
    /// w12 follow-up (re-review shaders N2): the same refusal for one of ReShade's core headers in <c>_Core</c>. The headers go
    /// with every pack, so unticking a pack cannot clear it: move or delete it is the only way out. The path follows.
    /// </summary>
    public const string ProtectedCoreHeaderPrefix =
        "A ReShade core header in RHI's folder is not the one RHI placed (it was changed or added outside RHI), so RHI left it alone. Move or delete it, then try again: ";

    /// <summary>
    /// w12 follow-up (re-review shaders N3): two catalogue packs whose ids give the same folder name would place the same file.
    /// RHI's own catalogue clash, never a file of the user's; nothing is changed. w12 final review nit 4: the two packs follow,
    /// named as Shaders/Add-ons lists them (<c>_Core</c> for ReShade's core headers), then " — " and the path.
    /// </summary>
    public const string PackFolderClashPrefix =
        "Two shader packs in RHI's catalogue would place the same file, so RHI changed nothing. This clash is RHI's, not a file of yours; tick only one of those packs in Shaders/Add-ons: ";

    /// <summary>#240/#241: fixed text before the path when a folder or file inside RHI's shader folder is a link (PT-BR pair; review F4).</summary>
    public const string LinkedShaderFolderPrefix = "A folder or file inside RHI's shader folder is a link, so RHI does not write through it: ";

    // Mirrors upstream ShaderPackService.ExcludedShaderFiles.
    private static readonly HashSet<string> GloballyExcludedShaderFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "BX_XIV_ChromakeyPlus.fx",
        "GrainSpread.fx",
        "NTSCCustom.fx",
        "NTSC_XOT.fx",
    };

    private readonly HttpClient _http;
    private readonly UpstreamRhiManifestService? _manifest;
    private readonly string _cacheDir;
    private readonly string _settingsPath;
    private readonly JsonFileStore<PackSettings> _settingsFile;
    private readonly string _customRoot;
    private readonly SemaphoreSlim _settingsLock = new(1, 1);
    private readonly SemaphoreSlim _catalogLock = new(1, 1);
    private IReadOnlyList<ReShadeShaderPackDefinition> _packs;

    public ReShadeShaderPackService(
        HttpClient http,
        string? cacheDir = null,
        UpstreamRhiManifestService? manifest = null,
        string? customRoot = null)
    {
        _http = http;
        _manifest = manifest;
        _cacheDir = cacheDir ?? Path.Combine(LinuxPaths.RhiCache, "reshade-shaders");
        _settingsPath = Path.Combine(_cacheDir, ".pack-settings.json");
        _settingsFile = new JsonFileStore<PackSettings>(_settingsPath);
        _customRoot = customRoot ?? Path.Combine(LinuxPaths.RhiData, "Custom", "Shaders");
        _packs = BuildDefaultCatalog(_customRoot);
        EnsureCustomDirectories();
    }

    public string CustomRoot => _customRoot;

    private HttpClient? _patreonHttp;

    /// <summary>
    /// #265: the client for Patreon-hosted packs (<see cref="DownloadSources.ShaderPackPatreon"/>): it follows no redirect
    /// itself (each one is checked before it is requested) and keeps no cookies. Tests hand in one over recorded answers.
    /// </summary>
    internal HttpClient PatreonHttp
    {
        get => _patreonHttp ??= new HttpClient(PatreonHandler()) { Timeout = _http.Timeout };
        set => _patreonHttp = value;
    }

    /// <summary>The Patreon client's handler: no automatic redirect, no cookie jar.</summary>
    internal static SocketsHttpHandler PatreonHandler() => new() { AllowAutoRedirect = false, UseCookies = false };

    private static bool IsPatreonFile(string url) => DownloadSources.ShaderPackPatreon.IsTrusted(url)
        && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IdnHost.Equals("www.patreon.com", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<ReShadeShaderPackInfo> AvailablePacks =>
        _packs
            .OrderBy(p => p.Category)
            .ThenBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(p => new ReShadeShaderPackInfo(
                p.Id,
                p.DisplayName,
                p.Description,
                p.Category.ToString(),
                p.Requires ?? Array.Empty<string>(),
                p.IsCustom,
                p.IsCustom ? null : DeriveRepoUrl(p.Url)))
            .ToArray();

    /// <summary>A pack's name as Shaders/Add-ons lists it (its id when the catalogue no longer has it).</summary>
    private string PackDisplayName(string packId)
        => _packs.FirstOrDefault(p => p.Id.Equals(packId, StringComparison.OrdinalIgnoreCase))?.DisplayName is { Length: > 0 } name ? name : packId;

    /// <summary>Test seam: the catalogue a test's packs come from (the built-in one otherwise).</summary>
    internal IReadOnlyList<ReShadeShaderPackDefinition> CatalogForTesting { set => _packs = value; }

    /// <summary>#329 (rhi-cli shaders list) / #351 (Details): the pack's repository page, or null.</summary>
    public string? PackRepoUrl(string packId)
        => DeriveRepoUrl(_packs.FirstOrDefault(p => p.Id.Equals(packId, StringComparison.OrdinalIgnoreCase))?.Url);

    /// <summary>
    /// #351 (upstream 2.9.6.6 <c>ShaderPackService.DeriveRepoUrl</c>): a browsable repository page from a pack's download
    /// or GitHub Releases API URL: GitHub and GitLab over https only, anything else null.
    /// </summary>
    public static string? DeriveRepoUrl(string? downloadUrl)
    {
        if (string.IsNullOrWhiteSpace(downloadUrl)
            || !Uri.TryCreate(downloadUrl, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps)
            return null;
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) && segments.Length >= 2)
            return $"https://github.com/{segments[0]}/{segments[1]}";
        if (uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase) && segments.Length >= 3
            && segments[0].Equals("repos", StringComparison.OrdinalIgnoreCase))
            return $"https://github.com/{segments[1]}/{segments[2]}";
        if (uri.Host.Equals("gitlab.com", StringComparison.OrdinalIgnoreCase) && segments.Length >= 2)
        {
            var dash = Array.IndexOf(segments, "-");
            var repo = dash >= 2 ? segments[..dash] : segments[..2];
            return $"https://gitlab.com/{string.Join("/", repo)}";
        }
        return null;
    }

    /// <summary>#329 (rhi-cli shaders list): the pack is in RHI's cache, so an install needs no download.</summary>
    public bool IsPackCached(string packId) => Directory.Exists(Path.Combine(_cacheDir, SafePackDirectoryName(packId), "extracted"));

    public string[] GetRequiredPacks(string packId) =>
        _packs.FirstOrDefault(p => p.Id.Equals(packId, StringComparison.OrdinalIgnoreCase))?.Requires?.ToArray()
        ?? Array.Empty<string>();

    public async Task<IReadOnlyList<ReShadeShaderPackInfo>> RefreshCatalogAsync(
        CancellationToken cancellationToken = default)
    {
        await _catalogLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var merged = BuildDefaultCatalog(_customRoot).ToList();
            if (_manifest is not null)
            {
                try
                {
                    var overrides = await _manifest.FetchShaderPacksAsync(cancellationToken).ConfigureAwait(false);
                    ApplyManifestOverrides(merged, overrides);
                }
                catch when (!cancellationToken.IsCancellationRequested)
                {
                    // Keep the accepted built-in catalog if the live manifest is unavailable.
                }
            }
            _packs = merged;
            return AvailablePacks;
        }
        finally
        {
            _catalogLock.Release();
        }
    }

    /// <summary>Returns the persisted filename exclusions for one shader pack.</summary>
    public IReadOnlySet<string> GetExcludedFiles(string packId)
    {
        if (string.IsNullOrWhiteSpace(packId))
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        _settingsLock.Wait();
        try
        {
            var settings = LoadPackSettings();
            if (!settings.ExcludedFiles.TryGetValue(packId, out var files))
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            _settingsLock.Release();
        }
    }

    public void SetExcludedFiles(string packId, IEnumerable<string> excluded)
    {
        if (string.IsNullOrWhiteSpace(packId))
            throw new ArgumentException("Shader pack id is required.", nameof(packId));

        var normalized = excluded
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(NormalizeFileSelector)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _settingsLock.Wait();
        try
        {
            var settings = LoadPackSettings();
            if (normalized.Count == 0) settings.ExcludedFiles.Remove(packId);
            else settings.ExcludedFiles[packId] = normalized;
            SavePackSettings(settings);
        }
        finally
        {
            _settingsLock.Release();
        }
    }

    public async Task<IReadOnlyList<ReShadeShaderPackFileInfo>> ListPackFilesAsync(
        string packId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(packId))
            throw new ArgumentException("Shader pack id is required.", nameof(packId));

        await RefreshCatalogAsync(cancellationToken).ConfigureAwait(false);
        var pack = _packs.FirstOrDefault(p => p.Id.Equals(packId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Unknown ReShade shader pack id: {packId}");
        var staged = pack.IsCustom
            ? EnsureCustomPack()
            : await EnsurePackAsync(pack, cancellationToken).ConfigureAwait(false);
        var excluded = new HashSet<string>(GetExcludedFiles(pack.Id), StringComparer.OrdinalIgnoreCase);
        if (!pack.IsCustom) excluded.UnionWith(GloballyExcludedShaderFiles);

        var result = new List<ReShadeShaderPackFileInfo>();
        AddPackFileInfos(result, pack.Id, staged, "Shaders", isTexture: false, excluded);
        AddPackFileInfos(result, pack.Id, staged, "Textures", isTexture: true, excluded);
        return result
            .OrderBy(x => x.IsTexture)
            .ThenBy(x => x.DisplayPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    internal async Task<ReShadeShaderSyncResult> SyncAsync(
        string gameDirectory,
        IReadOnlyList<string> selectedPackIds,
        CancellationToken cancellationToken = default)
    {
        var prepared = await PrepareSyncAsync(gameDirectory, selectedPackIds, cancellationToken).ConfigureAwait(false);
        return await ApplySyncAsync(prepared, operation: null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// w3/parity hook (#93, shader-profile zip export; read-only): the files a sync of <paramref name="packId"/> would
    /// deploy — its staged <c>Shaders/…</c> and <c>Textures/…</c> files minus the user's and the global exclusions — with
    /// the path of each staged copy. Stages the pack first, as <see cref="ListPackFilesAsync"/> does.
    /// </summary>
    public async Task<IReadOnlyList<(string Selector, string StagedPath)>> ListDeployedPackFilesAsync(
        string packId,
        CancellationToken cancellationToken = default)
    {
        await RefreshCatalogAsync(cancellationToken).ConfigureAwait(false);
        var pack = _packs.FirstOrDefault(p => p.Id.Equals(packId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Unknown ReShade shader pack id: {packId}");
        var staged = pack.IsCustom ? EnsureCustomPack() : await EnsurePackAsync(pack, cancellationToken).ConfigureAwait(false);
        var excluded = new HashSet<string>(GetExcludedFiles(pack.Id), StringComparer.OrdinalIgnoreCase);
        if (!pack.IsCustom) excluded.UnionWith(GloballyExcludedShaderFiles);
        var result = new List<(string, string)>();
        foreach (var category in new[] { "Shaders", "Textures" })
        {
            var root = Path.Combine(staged, category);
            if (!Directory.Exists(root)) continue;
            foreach (var file in SafeFileEnumeration.Files(root))
                if (!IsExcluded(excluded, category, root, file))
                    result.Add(($"{category}/{Path.GetRelativePath(root, file).Replace('\\', '/')}", file));
        }
        return result;
    }

    /// <summary>
    /// Everything a sync needs from the network (catalogue, packs, core headers), staged and checked against the game
    /// folder, with nothing in it changed: a deployment prepares the sync before its write gate and applies it with
    /// <see cref="ApplySync"/> after (w2 merge review, minor 1: the packs used to download after ReShade was copied).
    /// </summary>
    internal async Task<PreparedShaderSync> PrepareSyncAsync(
        string gameDirectory,
        IReadOnlyList<string> selectedPackIds,
        CancellationToken cancellationToken = default)
    {
        await RefreshCatalogAsync(cancellationToken).ConfigureAwait(false);

        var expanded = ExpandDependencies(selectedPackIds, _packs);
        var unknown = expanded
            .Where(id => !_packs.Any(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (unknown.Length > 0)
            throw new InvalidOperationException($"Unknown ReShade shader pack id(s): {string.Join(", ", unknown)}");

        var normalized = expanded
            .Select(id => _packs.First(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).Id)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        // #239 (upstream EnsureReShadeHeaders): ReShade.fxh/ReShadeUI.fxh go with every sync that deploys a pack — most
        // packs include them and ship no copy (Prod80 failed to compile without them); owned through the manifest like a
        // pack file, so they leave with the last RHI pack.
        var needsCoreHeaders = normalized.Length > 0;

        var root = Path.Combine(gameDirectory, "reshade-shaders", "RHI");
        var manifestPath = Path.Combine(root, ".rhi-manifest.json");
        var previous = LoadManifest(manifestPath);
        var exclusionsById = normalized.ToDictionary(
            id => id,
            id =>
            {
                var set = new HashSet<string>(GetExcludedFiles(id), StringComparer.OrdinalIgnoreCase);
                set.UnionWith(GloballyExcludedShaderFiles);
                return set;
            },
            StringComparer.OrdinalIgnoreCase);

        // Stage everything before touching the game directory.
        var stagedById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in normalized)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pack = _packs.First(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            stagedById[id] = pack.IsCustom
                ? EnsureCustomPack()
                : await EnsurePackAsync(pack, cancellationToken).ConfigureAwait(false);
        }

        string? coreHeadersStaged = null;
        if (needsCoreHeaders)
        {
            try
            {
                var staged = await EnsurePackAsync(CoreHeadersPack, cancellationToken).ConfigureAwait(false);
                EnsureCoreHeadersPresent(staged);
                coreHeadersStaged = staged;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // As upstream (a header missing from its staging folder is skipped): the packs still go in — a local custom
                // pack works offline — and the next sync that can stage the headers brings them.
                AppLog.Warn("shaders", "ReShade's core headers (ReShade.fxh, ReShadeUI.fxh) could not be staged; the shader packs are deployed without them", ex);
            }
        }

        var previousByPath = previous.Files.ToDictionary(f => f.RelativePath, StringComparer.OrdinalIgnoreCase);
        foreach (var id in normalized)
        {
            var staged = stagedById[id];
            var targetPackRoot = Path.Combine(root, SafePackDirectoryName(id));
            ValidateDestinationTree(
                Path.Combine(staged, "Shaders"),
                Path.Combine(targetPackRoot, "Shaders"),
                root,
                previousByPath,
                exclusionsById[id],
                "Shaders");
            ValidateDestinationTree(
                Path.Combine(staged, "Textures"),
                Path.Combine(targetPackRoot, "Textures"),
                root,
                previousByPath,
                exclusionsById[id],
                "Textures");
        }

        if (coreHeadersStaged is not null)
        {
            var targetCoreRoot = Path.Combine(root, "_Core", "Shaders");
            foreach (var header in CoreHeaderNames)
                ValidateDestinationFile(
                    Path.Combine(coreHeadersStaged!, "Shaders", header),
                    Path.Combine(targetCoreRoot, header),
                    root,
                    previousByPath);
        }

        return new PreparedShaderSync(root, manifestPath, previous, normalized, stagedById, exclusionsById, needsCoreHeaders, coreHeadersStaged);
    }

    /// <summary>
    /// The game-folder half of a sync <see cref="PrepareSyncAsync"/> prepared: no network. #241 (upstream f32704c,
    /// <c>ShaderPackService.Mirror</c>): the RHI folder is brought to the plan file by file — a file whose content already
    /// equals its staged copy (size and SHA-256, and still what the manifest recorded) is left untouched and never
    /// journaled, a changed one is replaced, a new one placed, one no longer planned deleted — so a sync that changes nothing
    /// writes nothing and a running game keeps its shaders. With <paramref name="operation"/> (#169) every file it replaces,
    /// places or deletes, every folder it creates and the manifest are journaled first, so a failure — or a crash, at the
    /// next start — puts the folder back as it was; folders emptied are pruned after the commit (#240).
    /// </summary>
    internal async Task<ReShadeShaderSyncResult> ApplySyncAsync(PreparedShaderSync prepared, DeploymentOperation? operation, CancellationToken cancellationToken = default)
    {
        var (root, manifestPath, previous, normalized, _, _, _, _) = prepared;
        // Everything is staged and validated: from the first change in the game folder on, the sync runs to the end
        // (a cancel half-way used to leave copied packs that no manifest owns).
        cancellationToken = OperationCancellation.BeginWrites(cancellationToken);
        var plan = PlanMirror(prepared, PackDisplayName);
        var wanted = plan.Select(file => file.RelativePath).ToHashSet(StringComparer.Ordinal);
        await RemoveManifestFilesAsync(root, new Manifest { Files = previous.Files.Where(file => !wanted.Contains(file.RelativePath)).ToList() },
            operation).ConfigureAwait(false);
        if (normalized.Length == 0)
        {
            if (operation is not null && File.Exists(manifestPath))
                await operation.TrackFileAsync(manifestPath, CancellationToken.None, includeBackup: false).ConfigureAwait(false);
            if (!FileCleanup.TryDelete(manifestPath, out var manifestError))
                AppLog.Warn("shaders", $"Could not remove the shader manifest {manifestPath}", manifestError);
            PruneOwnedFolders(root, [], includeRoot: true, operation, PackFolderNames()); // #240: RHI's folder goes with its last file
            return new(root, [], [], []);
        }

        await EnsureFolderAsync(root, root, operation).ConfigureAwait(false);
        var previousByPath = new Dictionary<string, ManifestFile>(StringComparer.Ordinal);
        foreach (var file in previous.Files) previousByPath[file.RelativePath] = file;
        var outputManifest = new Manifest { PackIds = normalized.ToList() };
        foreach (var file in plan)
            if (await MirrorFileAsync(root, file, previousByPath, operation).ConfigureAwait(false) is { } sha)
                outputManifest.Files.Add(new ManifestFile { RelativePath = file.RelativePath, Sha256 = sha });
        // A stable order, so the manifest of a sync that changed nothing is byte for byte the one on disk (not rewritten).
        outputManifest.Files.Sort((a, b) => string.CompareOrdinal(a.RelativePath, b.RelativePath));

        var effectPaths = new List<string>();
        var texturePaths = new List<string>();
        bool Deploys(string folder) => outputManifest.Files.Any(file => file.RelativePath.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal));
        foreach (var safeId in normalized.Select(SafePackDirectoryName))
        {
            if (Deploys(Path.Combine(safeId, "Shaders"))) effectPaths.Add($@".\reshade-shaders\RHI\{safeId}\Shaders\**");
            if (Deploys(Path.Combine(safeId, "Textures"))) texturePaths.Add($@".\reshade-shaders\RHI\{safeId}\Textures\**");
        }
        if (Deploys(Path.Combine(CoreFolder, "Shaders"))) effectPaths.Add($@".\reshade-shaders\RHI\{CoreFolder}\Shaders\**");

        // #240: empty pack folders an older build (or a crash before the prune) left — only of packs no longer selected (review
        // F2): an empty folder the user made inside a selected pack's folder or _Core (headers go with every pack) is theirs.
        var selectedFolders = normalized.Select(SafePackDirectoryName).Append(CoreFolder).ToHashSet(StringComparer.Ordinal);
        PruneOwnedFolders(root, [], includeRoot: false, operation, PackFolderNames().Where(name => !selectedFolders.Contains(name)).ToArray());
        var manifestFile = new JsonFileStore<Manifest>(manifestPath);
        var staged = manifestFile.Stage(_ => outputManifest)!;
        if (staged.Before is { } before && before.AsSpan().SequenceEqual(staged.After))
            return new(root, effectPaths, texturePaths, normalized); // #241: unchanged, not rewritten
        if (operation is null) AtomicFile.WriteStoreFile(manifestPath, staged.After);
        else
        {
            // Declared BEFORE the write (w6/crash review 3): a crash right after it rolls the manifest back with the pack
            // files; declared after, recovery would keep the new manifest as user content over the restored packs.
            await operation.TrackFileAsync(manifestPath, CancellationToken.None, includeBackup: false).ConfigureAwait(false);
            await operation.RecordWriteAsync(manifestPath, FileHash.Sha256HexOf(staged.After), CancellationToken.None).ConfigureAwait(false);
            AtomicFile.WriteStoreFile(manifestPath, staged.After);
            ManifestWrittenForTesting?.Invoke(manifestPath); // straight after the write: a crash test here fails if the declaration moves after it
        }
        return new(root, effectPaths, texturePaths, normalized);
    }

    /// <summary>#241: one file the sync wants in RHI's folder; <see cref="Source"/> null = keep RHI's copy as it is.</summary>
    private sealed record MirrorFile(string RelativePath, string Destination, string? Source);

    /// <summary>
    /// #241: every file the prepared sync deploys (pack files minus exclusions, then the core headers), relative to RHI's
    /// folder. Core headers that could not be staged this time keep the copy a previous sync placed (never removed for
    /// being unavailable offline).
    /// </summary>
    private static List<MirrorFile> PlanMirror(PreparedShaderSync prepared, Func<string, string> packName)
    {
        var (root, _, previous, normalized, stagedById, exclusionsById, needsCoreHeaders, coreHeadersStaged) = prepared;
        var rootWithSep = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var plan = new List<MirrorFile>();
        // Nit 4 (w12 final review): which pack placed each file, so a clash names both packs.
        var placedBy = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string destination, string? source, string placer)
        {
            destination = Path.GetFullPath(destination);
            if (!destination.StartsWith(rootWithSep, StringComparison.Ordinal))
                throw new InvalidOperationException($"Shader path escapes managed root: {destination}");
            var relative = Path.GetRelativePath(root, destination);
            if (!placedBy.TryAdd(relative, placer))
                throw new IOException(PackFolderClashPrefix + placedBy[relative] + ", " + placer + " — " + destination);
            plan.Add(new MirrorFile(relative, destination, source));
        }

        foreach (var id in normalized)
            foreach (var category in new[] { "Shaders", "Textures" })
            {
                var sourceRoot = Path.Combine(stagedById[id], category);
                if (!Directory.Exists(sourceRoot)) continue;
                foreach (var source in SafeFileEnumeration.Files(sourceRoot))
                    if (!IsExcluded(exclusionsById[id], category, sourceRoot, source))
                        Add(Path.Combine(root, SafePackDirectoryName(id), category, Path.GetRelativePath(sourceRoot, source)), source, packName(id));
            }

        foreach (var header in CoreHeaderNames)
        {
            var destination = Path.Combine(root, CoreFolder, "Shaders", header);
            if (coreHeadersStaged is not null) Add(destination, Path.Combine(coreHeadersStaged, "Shaders", header), CoreFolder);
            else if (needsCoreHeaders && previous.Files.Any(file => file.RelativePath == Path.GetRelativePath(root, destination)))
                Add(destination, null, CoreFolder);
        }
        return plan;
    }

    /// <summary>
    /// #241: brings one planned file to its staged content. Unchanged (size and SHA-256 equal to the staged copy, still the
    /// manifest's hash) → untouched, not journaled; RHI's copy with other content → replaced (journaled); missing → placed.
    /// A file there that the manifest does not describe, or one behind a folder link, is refused (never overwritten).
    /// Returns the hash of what is now RHI's there, or null for a header to keep that is no longer RHI's.
    /// </summary>
    private static async Task<string?> MirrorFileAsync(string root, MirrorFile file, IReadOnlyDictionary<string, ManifestFile> previousByPath,
        DeploymentOperation? operation)
    {
        var destination = file.Destination;
        if (IsLinkedBelow(root, destination)) throw new IOException(LinkedShaderFolderPrefix + destination);
        if (File.Exists(destination))
        {
            var current = await FileHash.Sha256HexAsync(destination, CancellationToken.None).ConfigureAwait(false);
            var owned = previousByPath.TryGetValue(file.RelativePath, out var old) && FileHash.HexEquals(current, old.Sha256);
            if (file.Source is null) return owned ? current : null;
            if (!owned) throw new IOException(ProtectedFileMessage(root, destination));
            var stagedSha = await FileHash.Sha256HexAsync(file.Source, CancellationToken.None).ConfigureAwait(false);
            if (new FileInfo(destination).Length == new FileInfo(file.Source).Length && FileHash.HexEquals(current, stagedSha))
                return current; // unchanged: no write, no journal step
            if (operation is null) return AtomicFile.Copy(file.Source, destination, overwrite: true);
            await operation.TrackFileAsync(destination, CancellationToken.None, includeBackup: false).ConfigureAwait(false);
            await operation.RecordWriteAsync(destination, stagedSha, CancellationToken.None).ConfigureAwait(false);
            return await AtomicFile.CopyAsync(file.Source, destination, stagedSha, CancellationToken.None, overwrite: true).ConfigureAwait(false);
        }
        if (file.Source is null) return null;
        await EnsureFolderAsync(root, Path.GetDirectoryName(destination)!, operation).ConfigureAwait(false);
        return await PlaceAsync(file.Source, destination, operation).ConfigureAwait(false);
    }

    /// <summary>
    /// Creates <paramref name="folder"/> and the missing folders above it (up to the game folder holding
    /// <c>reshade-shaders</c>), outermost first; inside <paramref name="operation"/> each is journaled before it is made, so
    /// a rollback or a crash before the commit removes it again once its files are gone.
    /// </summary>
    private static async Task EnsureFolderAsync(string root, string folder, DeploymentOperation? operation)
    {
        if (Directory.Exists(folder)) return;
        var gameFolder = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar))!)!;
        var missing = new Stack<string>();
        for (var current = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
             current.Length > gameFolder.Length && !Directory.Exists(current);
             current = Path.GetDirectoryName(current)!)
            missing.Push(current);
        while (missing.TryPop(out var created))
        {
            if (operation is not null)
                await operation.AddCompensationAsync(CreatedDirectoryCompensator.KindName, CreatedDirectoryCompensator.Describe(created), CancellationToken.None).ConfigureAwait(false);
            AtomicFile.CreateDirectoryDurable(created);
        }
    }

    /// <summary>
    /// Removes RHI's shader packs and their manifest from the game; inside <paramref name="operation"/> (#169) each file
    /// and the manifest are tracked first, so a rollback (or the next start after a crash) puts them back.
    /// </summary>
    internal async Task CleanupAsync(string gameDirectory, DeploymentOperation? operation)
    {
        var root = Path.Combine(gameDirectory, "reshade-shaders", "RHI");
        var manifestPath = Path.Combine(root, ".rhi-manifest.json");
        if (File.Exists(manifestPath))
        {
            var manifest = LoadManifest(manifestPath);
            await RemoveManifestFilesAsync(root, manifest, operation).ConfigureAwait(false);
            if (operation is not null) await operation.TrackFileAsync(manifestPath, CancellationToken.None, includeBackup: false).ConfigureAwait(false);
            if (!FileCleanup.TryDelete(manifestPath, out var removeError))
                AppLog.Warn("shaders", $"Could not remove the shader manifest {manifestPath}", removeError);
        }
        // #240: RHI's folder goes with its last file. Also without a manifest (review F1): a crash between a sync's commit and
        // its after-commit prune leaves RHI's empty pack folders and no manifest, and with ReShade gone no later sync tidies.
        PruneOwnedFolders(root, [], includeRoot: true, operation, PackFolderNames());
    }

    internal static IReadOnlyList<string> ExpandDependencies(
        IEnumerable<string> selected,
        IReadOnlyList<ReShadeShaderPackDefinition> catalog)
    {
        var byId = catalog.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Visit(string id, bool explicitlySelected)
        {
            // Never pull the user's local custom shaders in as a dependency (upstream 2.7.9):
            // they deploy only when ticked explicitly, whatever a remote manifest declares.
            if (!explicitlySelected && byId.TryGetValue(id, out var candidate) && candidate.IsCustom) return;
            if (!visited.Add(id)) return;
            if (byId.TryGetValue(id, out var pack))
            {
                foreach (var dependency in pack.Requires ?? Array.Empty<string>())
                    Visit(dependency, explicitlySelected: false);
                result.Add(pack.Id);
            }
            else
            {
                result.Add(id);
            }
        }

        foreach (var id in selected.Where(x => !string.IsNullOrWhiteSpace(x)))
            Visit(id.Trim(), explicitlySelected: true);

        return result;
    }

    /// <summary>
    /// #179: the pack ids a sync of <paramref name="ids"/> deploys (dependencies added) in <paramref name="catalog"/>, so
    /// two selections that deploy the same packs compare equal (a record holds the expanded list).
    /// </summary>
    public static IReadOnlySet<string> DeployedPackIds(IEnumerable<string> ids, IReadOnlyList<ReShadeShaderPackInfo> catalog)
    {
        var definitions = catalog.Select(pack => new ReShadeShaderPackDefinition(pack.Id, pack.DisplayName, pack.Description,
            ReShadeShaderPackSourceKind.DirectUrl, "", Requires: pack.Requires, IsCustom: pack.IsCustom)).ToList();
        return ExpandDependencies(ids, definitions).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    internal static IReadOnlyList<ReShadeShaderPackDefinition> MergeManifestOverridesForTest(
        IReadOnlyDictionary<string, UpstreamShaderPackDefinition> overrides)
    {
        var merged = BuildDefaultCatalog().ToList();
        ApplyManifestOverrides(merged, overrides);
        return merged;
    }

    private static List<ReShadeShaderPackDefinition> BuildDefaultCatalog(string? customRoot = null)
    {
        var result = ReShadeShaderPackCatalog.DefaultPacks.ToList();
        customRoot ??= Path.Combine(LinuxPaths.RhiData, "Custom", "Shaders");
        result.Add(ReShadeShaderPackCatalog.CustomPack(customRoot));
        return result;
    }

    private static void ApplyManifestOverrides(
        List<ReShadeShaderPackDefinition> merged,
        IReadOnlyDictionary<string, UpstreamShaderPackDefinition> overrides)
    {
        foreach (var (id, entry) in overrides)
        {
            if (entry.Disabled)
            {
                merged.RemoveAll(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                continue;
            }

            var existingIndex = merged.FindIndex(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (existingIndex >= 0)
            {
                var existing = merged[existingIndex];
                merged[existingIndex] = existing with
                {
                    DisplayName = string.IsNullOrWhiteSpace(entry.DisplayName) ? existing.DisplayName : entry.DisplayName!,
                    Description = string.IsNullOrWhiteSpace(entry.Description) ? existing.Description : entry.Description!,
                    SourceKind = ParseSourceKind(entry.Kind) ?? existing.SourceKind,
                    Url = string.IsNullOrWhiteSpace(entry.Url) ? existing.Url : entry.Url!,
                    IsMinimum = entry.IsMinimum ?? existing.IsMinimum,
                    AssetExt = entry.AssetExt ?? existing.AssetExt,
                    Category = ParseCategory(entry.Category) ?? existing.Category,
                    Requires = entry.Requires.Count > 0 ? entry.Requires : existing.Requires
                };
                continue;
            }

            var kind = ParseSourceKind(entry.Kind);
            if (kind is null || string.IsNullOrWhiteSpace(entry.Url))
                continue;

            merged.Add(new ReShadeShaderPackDefinition(
                id,
                string.IsNullOrWhiteSpace(entry.DisplayName) ? id : entry.DisplayName!,
                entry.Description ?? "",
                kind.Value,
                entry.Url!,
                entry.IsMinimum ?? false,
                entry.AssetExt,
                ParseCategory(entry.Category) ?? ReShadeShaderPackCategory.Extra,
                entry.Requires));
        }
    }

    private static ReShadeShaderPackSourceKind? ParseSourceKind(string? value) => value switch
    {
        "GhRelease" => ReShadeShaderPackSourceKind.GhRelease,
        "DirectUrl" => ReShadeShaderPackSourceKind.DirectUrl,
        _ => null
    };

    private static ReShadeShaderPackCategory? ParseCategory(string? value) => value switch
    {
        "Essential" => ReShadeShaderPackCategory.Essential,
        "Recommended" => ReShadeShaderPackCategory.Recommended,
        "Extra" => ReShadeShaderPackCategory.Extra,
        "Custom" => ReShadeShaderPackCategory.Custom,
        _ => null
    };

    // One pack cache writer at a time (#194): the start-up prefetch and an install's staging never build the same entry
    // together (one would delete the other's freshly moved tree).
    private readonly SemaphoreSlim _packGate = new(1, 1);

    /// <summary>Test seam: runs straight after a journaled sync wrote the game's shader-pack manifest (inside the journaled branch).</summary>
    internal Action<string>? ManifestWrittenForTesting { get; set; }

    /// <summary>Test seam: runs in the prefetch right before it waits for the pack cache gate.</summary>
    internal Func<ReShadeShaderPackDefinition, Task>? BeforePrefetchGateForTesting { get; set; }

    /// <summary>
    /// #179: the global shader set and each game's Global / Select / Off choice. Null (tests, a service built without it):
    /// every install keeps the packs its caller asked for, as before.
    /// </summary>
    public GlobalShaderAddonStore? Sets { get; set; }

    /// <summary>
    /// #179, the one answer to "which shader packs does this game get": Off → none; Select → the game's own list; Global →
    /// the global set (upstream's global Off is an empty set, its Custom mode the set holding only the local custom
    /// folder). Null when no store is attached or its file cannot be read (the caller's list stands).
    /// </summary>
    public IReadOnlyList<string>? EffectivePackIds(DetectedGame game)
        => Sets is { } sets && sets.ChoiceFor(game) is { } choice ? EffectivePackIds(choice, sets.GlobalShaderPackIds) : null;

    internal static IReadOnlyList<string> EffectivePackIds(ShaderAddonGameChoice choice, IReadOnlyList<string> globalSet)
        => choice.ShaderMode switch
        {
            ShaderAddonMode.Off => [],
            ShaderAddonMode.Select => choice.ShaderPackIds,
            ShaderAddonMode.GlobalSelect => Union(globalSet, choice.ShaderPackIds),
            _ => globalSet,
        };

    /// <summary>#349: the global set, then the game's extras that are not in it (upstream <c>ReShadeModes.Union</c>).</summary>
    internal static IReadOnlyList<string> Union(IEnumerable<string> first, IEnumerable<string> second)
        => first.Concat(second).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>
    /// #179 hook for ReShade's install and update (every path: the ReShade row, a dependency install, profile Apply,
    /// Update All): the packs become the game's effective set, and a game seen for the first time has its choice saved
    /// first (so the record this install writes is never taken for an older build's selection). Unchanged without a
    /// readable store.
    /// </summary>
    public ReShadeInstallOptions WithEffectiveSelection(DetectedGame game, ReShadeInstallOptions options)
    {
        if (Sets is not { } sets) return options;
        sets.Pin(game);
        if (EffectivePackIds(game) is not { } packs) return options;
        // Review major 2: a set this game cannot compile (no native D3DCompiler_47 beside it or in its prefix, none chosen,
        // not the Vulkan layer) keeps the caller's own list, so ReShade itself still installs; the managed paths try to get
        // the compiler first and say why the packs are missing.
        if (packs.Count > 0 && !options.VulkanLayer && string.IsNullOrWhiteSpace(options.D3DCompiler47Path) && !HasNativeCompiler(game))
            return options;
        options.ShaderPackIds = packs.ToArray();
        return options;
    }

    private static bool HasNativeCompiler(DetectedGame game)
        => GameArchitecture.Of(game) is var architecture and (PeArchitecture.X86 or PeArchitecture.X64)
           && ReShadeDeploymentService.FindNativeD3DCompilerForGame(game, architecture) is not null;

    internal async Task<string> EnsurePackAsync(
        ReShadeShaderPackDefinition pack,
        CancellationToken cancellationToken)
    {
        await _packGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await EnsurePackCoreAsync(pack, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _packGate.Release();
        }
    }

    /// <summary>
    /// #194 (upstream 2.8.7 <c>CacheAllShaders</c>, parity T-19): stages every pack the catalogue offers (and the core
    /// headers) that has no cache entry yet, so a later install needs no download. An entry already there is left as it
    /// is (an install refreshes it on demand), so this never replaces a tree an install may be copying from: the check
    /// is made under the pack cache gate (w6/crash review 4), so an install that staged the pack while the prefetch
    /// waited is seen. Cache only: nothing in any game changes. A pack that fails is logged and skipped. Returns how many
    /// packs it staged.
    /// </summary>
    public async Task<int> PrefetchMissingAsync(CancellationToken cancellationToken = default)
    {
        await RefreshCatalogAsync(cancellationToken).ConfigureAwait(false);
        // #179: the global set's packs first, so a game that follows it finds them staged soonest.
        IReadOnlyList<string> first = Sets is { } sets ? sets.GlobalShaderPackIds : [];
        var fetched = 0;
        foreach (var pack in _packs.Where(pack => !pack.IsCustom)
                     .OrderBy(pack => first.Contains(pack.Id, StringComparer.OrdinalIgnoreCase) ? 0 : 1)
                     .Append(CoreHeadersPack).ToArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (await EnsurePackIfMissingAsync(pack, cancellationToken).ConfigureAwait(false)) fetched++;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                AppLog.Warn("shaders", $"Could not stage the shader pack {pack.DisplayName} at start-up", ex);
            }
        }
        return fetched;
    }

    /// <summary>
    /// #267 (upstream 2.8.9 <c>EnsureDownloadedPacksAsync</c>) and #265 (upstream 2.9.4 <c>EnsureManifestPacksAsync</c>): at
    /// start-up every pack already downloaded is checked for a newer build and staged again when there is one, whether or
    /// not a game uses it and whatever "Download all shaders" says; packs never downloaded stay on demand. The catalogue is
    /// refreshed first, so packs the upstream manifest adds are checked like the built-in ones. Cache only: games get the
    /// new files with their next shader sync (an install, an update, Shaders/Add-ons). Returns how many packs it re-staged.
    /// </summary>
    public async Task<int> RefreshDownloadedAsync(CancellationToken cancellationToken = default)
    {
        await RefreshCatalogAsync(cancellationToken).ConfigureAwait(false);
        var refreshed = 0;
        foreach (var pack in _packs.Where(pack => !pack.IsCustom).Append(CoreHeadersPack).ToArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (await RefreshIfStagedAsync(pack, cancellationToken).ConfigureAwait(false)) refreshed++;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                AppLog.Warn("shaders", $"Could not check the shader pack {pack.DisplayName} for updates at start-up", ex);
            }
        }
        return refreshed;
    }

    private async Task<bool> RefreshIfStagedAsync(ReShadeShaderPackDefinition pack, CancellationToken cancellationToken)
    {
        await _packGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var packDir = Path.Combine(_cacheDir, SafePackDirectoryName(pack.Id));
            if (!Directory.Exists(Path.Combine(packDir, "extracted"))) return false;
            var marker = Path.Combine(packDir, ".complete");
            var before = File.Exists(marker) ? File.ReadAllText(marker) : null;
            await EnsurePackCoreAsync(pack, cancellationToken).ConfigureAwait(false);
            return !string.Equals(before, File.Exists(marker) ? File.ReadAllText(marker) : null, StringComparison.Ordinal);
        }
        finally
        {
            _packGate.Release();
        }
    }

    /// <summary>Stages <paramref name="pack"/> only when it has no cache entry, checked under the pack cache gate.</summary>
    private async Task<bool> EnsurePackIfMissingAsync(ReShadeShaderPackDefinition pack, CancellationToken cancellationToken)
    {
        if (BeforePrefetchGateForTesting is { } beforeGate) await beforeGate(pack).ConfigureAwait(false);
        await _packGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Directory.Exists(Path.Combine(_cacheDir, SafePackDirectoryName(pack.Id), "extracted"))) return false;
            await EnsurePackCoreAsync(pack, cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _packGate.Release();
        }
    }

    private async Task<string> EnsurePackCoreAsync(
        ReShadeShaderPackDefinition pack,
        CancellationToken cancellationToken)
    {
        var packDir = Path.Combine(_cacheDir, SafePackDirectoryName(pack.Id));
        var extracted = Path.Combine(packDir, "extracted");
        var marker = Path.Combine(packDir, ".complete");
        var sourceMarker = Path.Combine(packDir, ".source");

        // #265: a Patreon file link names one file (a new version gets a new link), so the link is its identity; no HEAD
        // (it would only reach a freshly signed link).
        var patreon = pack.SourceKind == ReShadeShaderPackSourceKind.DirectUrl && IsPatreonFile(pack.Url);
        var (downloadUrl, sourceIdentity) = pack.SourceKind == ReShadeShaderPackSourceKind.GhRelease
            ? await ResolveGitHubReleaseAssetAsync(pack.Url, pack.AssetExt ?? ".zip", cancellationToken).ConfigureAwait(false)
            : (pack.Url, patreon ? pack.Url : await DirectUrlIdentityAsync(pack.Url, cancellationToken).ConfigureAwait(false));
        // #265/#267: a branch archive whose server could not be asked (offline, no validator) keeps the copy staged from it.
        if (sourceIdentity == pack.Url && File.Exists(sourceMarker) && IsIdentityOf(File.ReadAllText(sourceMarker), pack.Url))
            sourceIdentity = File.ReadAllText(sourceMarker);

        if (File.Exists(marker) && File.Exists(sourceMarker) && Directory.Exists(extracted) &&
            SafeFileEnumeration.Files(extracted).Any() &&
            string.Equals(File.ReadAllText(sourceMarker), sourceIdentity, StringComparison.Ordinal) &&
            // The markers name the source; the stamp proves the tree is still what this service
            // extracted from it (#142).
            CacheStamp.IsValid(extracted, downloadUrl, sourceIdentity))
            return extracted;
        CacheStamp.Invalidate(extracted);

        Directory.CreateDirectory(packDir);
        var extension = Path.GetExtension(new Uri(downloadUrl).AbsolutePath);
        if (string.IsNullOrWhiteSpace(extension) && !string.IsNullOrWhiteSpace(pack.AssetExt))
            extension = pack.AssetExt;
        if (extension.Equals(".gz", StringComparison.OrdinalIgnoreCase) &&
            downloadUrl.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
            extension = ".tar.gz";

        var raw = Path.Combine(packDir, "raw-" + Guid.NewGuid().ToString("N"));
        // Shader-pack host policy (GitHub, codeload.github.com, GitLab) on the link and every redirect, size cap (#42);
        // #265: a Patreon file link under its own policy, each redirect checked before it is followed, no cookies.
        var target = Path.Combine(packDir, "download" + (string.IsNullOrWhiteSpace(extension) ? "" : extension));
        using var download = patreon
            ? await TrustedDownload.DownloadCheckingEachHopAsync(PatreonHttp, downloadUrl, target, DownloadSources.ShaderPackPatreon, cancellationToken).ConfigureAwait(false)
            : await TrustedDownload.DownloadToTempAsync(_http, downloadUrl, target, DownloadSources.ShaderPacks, cancellationToken: cancellationToken).ConfigureAwait(false);
        var temp = download.Path;

        try
        {
            if (new FileInfo(temp).Length < 512)
                throw new InvalidOperationException($"Shader pack {pack.DisplayName} download is unexpectedly small.");

            Directory.CreateDirectory(raw);
            if (downloadUrl.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                (pack.AssetExt?.Equals(".zip", StringComparison.OrdinalIgnoreCase) ?? false) ||
                (string.IsNullOrWhiteSpace(extension) && StartsLikeZip(temp))) // #265: a link without a name (Patreon's /file)
            {
                await ExtractZipSafelyAsync(temp, raw, cancellationToken).ConfigureAwait(false);
            }
            else if (downloadUrl.EndsWith(".7z", StringComparison.OrdinalIgnoreCase) ||
                     (pack.AssetExt?.Equals(".7z", StringComparison.OrdinalIgnoreCase) ?? false))
            {
                // Host tool through the shared runner: time limit, process-tree kill, link check (#37).
                await ExternalArchiveRunner.ExtractAsync(temp, raw, cancellationToken).ConfigureAwait(false);
            }
            else if (extension.Equals(".fx", StringComparison.OrdinalIgnoreCase) || extension.Equals(".fxh", StringComparison.OrdinalIgnoreCase))
            {
                // #265: a pack that is one shader file (UltrawideSideGlass, a GitHub release asset; upstream copies it as is).
                var name = Path.GetFileName(new Uri(downloadUrl).AbsolutePath);
                if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                    || !Path.GetExtension(name).Equals(extension, StringComparison.OrdinalIgnoreCase))
                    name = SafePackDirectoryName(pack.Id) + extension;
                Directory.CreateDirectory(Path.Combine(raw, "Shaders"));
                AtomicFile.Copy(temp, Path.Combine(raw, "Shaders", name));
            }
            else
            {
                throw new NotSupportedException($"Shader archive format is not supported on Linux yet: {downloadUrl}");
            }

            var normalized = Path.Combine(packDir, "normalized-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(normalized);
            var extractedCount = NormalizeExtractedShaderTree(raw, normalized);
            if (extractedCount == 0)
                throw new InvalidDataException($"Shader pack {pack.DisplayName} contained no usable Shaders/Textures files.");

            if (Directory.Exists(extracted)) Directory.Delete(extracted, true);
            Directory.Move(normalized, extracted);
            AtomicFile.WriteAllText(sourceMarker, sourceIdentity);
            AtomicFile.WriteAllText(marker, DateTime.UtcNow.ToString("O"));
            CacheStamp.Write(extracted, downloadUrl, sourceIdentity);
            return extracted;
        }
        finally
        {
            try { if (Directory.Exists(raw)) Directory.Delete(raw, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("shaders", $"Could not remove the extraction folder {raw}", ex);
            }
        }
    }

    private string EnsureCustomPack()
    {
        EnsureCustomDirectories();
        foreach (var link in LinkedFoldersNotDeployed(_customRoot))
            AppLog.Warn("shaders", $"{link} is a folder symlink in the custom shader folder; its files are not deployed (links are never followed into a game). Copy the files in instead.");
        return _customRoot;
    }

    /// <summary>
    /// Folder symlinks inside the custom shader folder. Deployment never walks a directory link (it could
    /// lead anywhere, / included), so the shaders behind one are not copied; the user is told which.
    /// </summary>
    internal static IReadOnlyList<string> LinkedFoldersNotDeployed(string customRoot)
    {
        if (!Directory.Exists(customRoot)) return [];
        try
        {
            return SafeFileEnumeration.Entries(customRoot, ignoreInaccessible: true)
                .Where(entry => entry.LinkTarget is not null && Directory.Exists(entry.FullName))
                .Select(entry => entry.FullName)
                .Order(StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("shaders", $"custom shader folder {customRoot} not fully readable", ex);
            return [];
        }
    }

    private void EnsureCustomDirectories()
    {
        try
        {
            Directory.CreateDirectory(Path.Combine(_customRoot, "Shaders"));
            Directory.CreateDirectory(Path.Combine(_customRoot, "Textures"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("shaders", $"Could not create the custom shader folders under {_customRoot}", ex);
        }
    }

    /// <summary>
    /// #265/#267 (upstream <c>ResolveDirectUrlVersion</c>): a branch archive or other direct link is rebuilt under the same
    /// link, so its version is the server's ETag, else its Last-Modified, asked with a HEAD under the shader-pack policy.
    /// The link alone when the server cannot be asked or sends neither (the staged copy is then kept).
    /// </summary>
    private async Task<string> DirectUrlIdentityAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var response = await TrustedDownload.HeadAsync(_http, url, DownloadSources.ShaderPacks, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return url;
            var validator = response.Headers.ETag?.Tag ?? response.Content.Headers.LastModified?.UtcDateTime.ToString("O");
            return string.IsNullOrWhiteSpace(validator) ? url : url + "|" + validator;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            return url;
        }
    }

    private static bool StartsLikeZip(string path)
    {
        Span<byte> head = stackalloc byte[4];
        using var stream = File.OpenRead(path);
        return stream.ReadAtLeast(head, 4, throwOnEndOfStream: false) == 4 && head[0] == (byte)'P' && head[1] == (byte)'K' && head[2] == 3 && head[3] == 4;
    }

    private static bool IsIdentityOf(string identity, string url)
        => identity == url || identity.StartsWith(url + "|", StringComparison.Ordinal);

    private async Task<(string DownloadUrl, string SourceIdentity)> ResolveGitHubReleaseAssetAsync(
        string apiUrl,
        string assetExtension,
        CancellationToken cancellationToken)
    {
        var json = await TrustedDownload.GetStringAsync(_http, apiUrl, DownloadSources.GitHubApi, "application/vnd.github+json", cancellationToken).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() ?? "unknown" : "unknown";
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nameElement) ? nameElement.GetString() ?? "" : "";
                if (!name.EndsWith(assetExtension, StringComparison.OrdinalIgnoreCase)) continue;
                var url = asset.TryGetProperty("browser_download_url", out var urlElement) ? urlElement.GetString() : null;
                if (!string.IsNullOrWhiteSpace(url))
                    return (url!, $"{tag}|{name}|{url}");
            }

        // GitHub #1 (pedroribeiro1718), as upstream 2.9.6.10 (ShaderPackService.Download.cs ResolveGhRelease): a release with no
        // such asset is taken as its source archive. PumboAutoHDR publishes none (v4.2: no assets), so its pack never
        // installed and the all-or-nothing shader batch failed with it. Upstream takes the API's zipball_url; RHI takes the
        // same tag's archive on github.com, which the shader-pack host policy allows (it redirects to codeload.github.com).
        if (assetExtension.Equals(".zip", StringComparison.OrdinalIgnoreCase) && tag != "unknown"
            && GitHubReleaseApi().Match(apiUrl) is { Success: true } repo)
        {
            var archive = $"https://github.com/{repo.Groups["owner"].Value}/{repo.Groups["repo"].Value}/archive/refs/tags/{Uri.EscapeDataString(tag)}.zip";
            return (archive, $"{tag}|source|{archive}");
        }

        throw new InvalidDataException($"GitHub release has no {assetExtension} asset: {apiUrl}");
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^https://api\.github\.com/repos/(?<owner>[A-Za-z0-9._-]+)/(?<repo>[A-Za-z0-9._-]+)/releases(?:/|$)", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex GitHubReleaseApi();

    private static async Task ExtractZipSafelyAsync(string archivePath, string outputRoot, CancellationToken cancellationToken)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        var allowed = Path.GetFullPath(outputRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;

            // Reject traversal syntax itself, even when normalization would happen
            // to land back inside outputRoot (for example: repo/Shaders/../../evil.fx).
            // This keeps archive semantics conservative and makes the extraction
            // contract independent from the surrounding directory depth.
            var segments = entry.FullName
                .Replace('\\', '/')
                .Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Any(segment => segment == ".."))
                throw new InvalidDataException($"Shader archive entry contains path traversal: {entry.FullName}");

            var relative = entry.FullName.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            var destination = Path.GetFullPath(Path.Combine(outputRoot, relative));
            if (!destination.StartsWith(allowed, StringComparison.Ordinal))
                throw new InvalidDataException($"Shader archive entry escapes staging directory: {entry.FullName}");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            // Checked extraction (declared-size cap, fixed mode, length + CRC-32, atomic rename); never ExtractToFile (#42).
            await ReShadeArchiveExtractor.ExtractEntryOrThrowAsync(entry, destination, TrustedDownloadPolicy.AddonMaxBytes, cancellationToken).ConfigureAwait(false);
        }
    }

    private static int NormalizeExtractedShaderTree(string rawRoot, string outputRoot)
    {
        var count = 0;
        foreach (var file in SafeFileEnumeration.Files(rawRoot))
        {
            var segments = Path.GetRelativePath(rawRoot, file)
                .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var shaderIndex = Array.FindIndex(segments, s => s.Equals("Shaders", StringComparison.OrdinalIgnoreCase));
            var textureIndex = Array.FindIndex(segments, s => s.Equals("Textures", StringComparison.OrdinalIgnoreCase));

            string? category = null;
            string relative;
            if (shaderIndex >= 0)
            {
                category = "Shaders";
                relative = shaderIndex + 1 < segments.Length
                    ? Path.Combine(segments[(shaderIndex + 1)..])
                    : Path.GetFileName(file);
            }
            else if (textureIndex >= 0)
            {
                category = "Textures";
                relative = textureIndex + 1 < segments.Length
                    ? Path.Combine(segments[(textureIndex + 1)..])
                    : Path.GetFileName(file);
            }
            else
            {
                var ext = Path.GetExtension(file);
                if (ext.Equals(".fx", StringComparison.OrdinalIgnoreCase) || ext.Equals(".fxh", StringComparison.OrdinalIgnoreCase))
                    category = "Shaders";
                else if (new[] { ".png", ".jpg", ".jpeg", ".dds", ".bmp", ".tga" }.Contains(ext, StringComparer.OrdinalIgnoreCase))
                    category = "Textures";
                else
                    continue;
                relative = Path.GetFileName(file);
            }

            if (category == "Shaders" && GloballyExcludedShaderFiles.Contains(Path.GetFileName(file)))
                continue;

            var destination = Path.Combine(outputRoot, category, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            // Verified, durable copy (#31): the normalised tree becomes the cached pack every install copies from.
            AtomicFile.Copy(file, destination);
            count++;
        }
        return count;
    }

    private static string SafePackDirectoryName(string id)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var chars = id.Select(c => invalid.Contains(c) || c is '/' or '\\' ? '_' : c).ToArray();
        return new string(chars);
    }

    private static void EnsureCoreHeadersPresent(string staged)
    {
        foreach (var header in CoreHeaderNames)
        {
            var path = Path.Combine(staged, "Shaders", header);
            if (!File.Exists(path) || new FileInfo(path).Length < 256)
                throw new InvalidDataException($"ReShade core dependency is missing or invalid: {header}");
        }
    }

    private static void ValidateDestinationFile(
        string source,
        string destination,
        string managedRoot,
        IReadOnlyDictionary<string, ManifestFile> previousByPath)
    {
        if (!File.Exists(source))
            throw new InvalidDataException($"Required staged shader dependency is missing: {source}");
        if (IsLinkedBelow(managedRoot, destination)) throw new IOException(LinkedShaderFolderPrefix + destination);
        if (!File.Exists(destination)) return;
        var manifestRelative = Path.GetRelativePath(managedRoot, destination);
        if (!previousByPath.TryGetValue(manifestRelative, out var old) ||
            !string.Equals(FileHash.Sha256Hex(destination), old.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new IOException(ProtectedFileMessage(managedRoot, destination));
    }

    /// <summary>The refusal for a file in RHI's folder that is not RHI's: the core-header line inside <c>_Core</c> (re-review N2).</summary>
    private static string ProtectedFileMessage(string root, string destination)
        => (Path.GetRelativePath(root, destination).StartsWith(CoreFolder + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? ProtectedCoreHeaderPrefix
            : ProtectedShaderFilePrefix) + destination;

    /// <summary>
    /// One verified copy into the game's shader folder; inside <paramref name="operation"/> the target is tracked and the
    /// content declared first (#169). Never replaces a file that appeared meanwhile. Returns the placed content's SHA-256.
    /// </summary>
    private static async Task<string> PlaceAsync(string source, string destination, DeploymentOperation? operation)
    {
        if (operation is null) return AtomicFile.Copy(source, destination, overwrite: false);
        var sha = await FileHash.Sha256HexAsync(source, CancellationToken.None).ConfigureAwait(false);
        await operation.TrackFileAsync(destination, CancellationToken.None, includeBackup: false).ConfigureAwait(false);
        await operation.RecordWriteAsync(destination, sha, CancellationToken.None).ConfigureAwait(false);
        return await AtomicFile.CopyAsync(source, destination, sha, CancellationToken.None, overwrite: false).ConfigureAwait(false);
    }

    private static void ValidateDestinationTree(
        string sourceRoot,
        string destinationRoot,
        string managedRoot,
        IReadOnlyDictionary<string, ManifestFile> previousByPath,
        IReadOnlySet<string>? excludedFileNames,
        string category)
    {
        if (!Directory.Exists(sourceRoot)) return;
        foreach (var source in SafeFileEnumeration.Files(sourceRoot))
        {
            if (IsExcluded(excludedFileNames, category, sourceRoot, source)) continue;
            var relative = Path.GetRelativePath(sourceRoot, source);
            var destination = Path.GetFullPath(Path.Combine(destinationRoot, relative));
            // #240/#241: refused before any change, never written through (a link leads out of RHI's folder).
            if (IsLinkedBelow(managedRoot, destination)) throw new IOException(LinkedShaderFolderPrefix + destination);
            if (!File.Exists(destination)) continue;
            var manifestRelative = Path.GetRelativePath(managedRoot, destination);
            if (!previousByPath.TryGetValue(manifestRelative, out var old) ||
                !string.Equals(FileHash.Sha256Hex(destination), old.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException(ProtectedFileMessage(managedRoot, destination));
        }
    }

    private static void AddPackFileInfos(
        ICollection<ReShadeShaderPackFileInfo> output,
        string packId,
        string stagedRoot,
        string category,
        bool isTexture,
        IReadOnlySet<string> excluded)
    {
        var root = Path.Combine(stagedRoot, category);
        if (!Directory.Exists(root)) return;
        foreach (var file in SafeFileEnumeration.Files(root))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            var selector = $"{category}/{relative}";
            output.Add(new ReShadeShaderPackFileInfo(
                packId,
                selector,
                selector,
                isTexture,
                IsExcluded(excluded, category, root, file)));
        }
    }

    private static bool IsExcluded(
        IReadOnlySet<string>? exclusions,
        string category,
        string sourceRoot,
        string sourcePath)
    {
        if (exclusions is null || exclusions.Count == 0) return false;
        var relative = Path.GetRelativePath(sourceRoot, sourcePath).Replace('\\', '/');
        var selector = $"{category}/{relative}";
        return exclusions.Contains(selector) || exclusions.Contains(Path.GetFileName(sourcePath));
    }

    private static string NormalizeFileSelector(string value)
    {
        var normalized = value.Trim().Replace('\\', '/').Trim('/');
        if (string.IsNullOrWhiteSpace(normalized)) return "";
        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(segment => segment is "." or ".."))
            throw new ArgumentException($"Shader selector contains an unsafe path segment: {value}", nameof(value));

        if (segments.Length >= 2 &&
            (segments[0].Equals("Shaders", StringComparison.OrdinalIgnoreCase) ||
             segments[0].Equals("Textures", StringComparison.OrdinalIgnoreCase)))
        {
            var category = segments[0].Equals("Textures", StringComparison.OrdinalIgnoreCase) ? "Textures" : "Shaders";
            return category + "/" + string.Join('/', segments.Skip(1));
        }

        // Compatibility with schema-1 settings: historic exclusions were stored as basenames.
        return segments[^1];
    }

    // The exclusions are the user's choices; an unreadable file is copied aside and kept.
    private PackSettings LoadPackSettings()
    {
        var settings = _settingsFile.Load().Value ?? new PackSettings();
        settings.ExcludedFiles = JsonStoreMaps.CaseInsensitive(settings.ExcludedFiles);
        return settings;
    }

    private void SavePackSettings(PackSettings settings) => _settingsFile.Save(settings);

    /// <summary>
    /// Loads a game's ownership manifest. Missing means nothing is owned yet; an unreadable one is
    /// copied aside and throws, so no sync or cleanup can treat owned files as foreign or rewrite
    /// the manifest without them.
    /// </summary>
    private static Manifest LoadManifest(string path)
    {
        var file = new JsonFileStore<Manifest>(path);
        var load = file.Load();
        if (load.IsUnreadable)
            throw new JsonStoreUnavailableException(Path.GetFullPath(path), load.QuarantinePath);
        return load.Value ?? new Manifest();
    }

    /// <summary>Throws <see cref="JsonStoreUnavailableException"/> when the game's shader-pack manifest is unreadable.</summary>
    internal static void EnsureManifestReadable(string gameDirectory)
        => LoadManifest(Path.Combine(gameDirectory, "reshade-shaders", "RHI", ".rhi-manifest.json"));

    // Inside an operation each file is tracked (verified copy) before it goes, so a rollback puts it back (#169).
    private static async Task RemoveManifestFilesAsync(string root, Manifest manifest, DeploymentOperation? operation)
    {
        foreach (var file in manifest.Files.OrderByDescending(f => f.RelativePath.Length))
        {
            try
            {
                var path = Path.GetFullPath(Path.Combine(root, file.RelativePath));
                var rootWithSep = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (!path.StartsWith(rootWithSep, StringComparison.Ordinal) || !File.Exists(path)) continue;
                // #240: never through a folder link (it leads out of RHI's tree), never a link RHI did not place.
                if (IsLinkedBelow(root, path)) continue;
                if (!string.Equals(FileHash.Sha256Hex(path), file.Sha256, StringComparison.OrdinalIgnoreCase)) continue;
                if (operation is not null) await operation.TrackFileAsync(path, CancellationToken.None, includeBackup: false).ConfigureAwait(false);
                AtomicFile.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                if (operation is not null) throw; // journaled: a file that cannot be tracked or removed fails the install (rolled back)
                AppLog.Warn("shaders", $"Could not remove the managed shader file {file.RelativePath}", ex);
            }
        }

        PruneOwnedFolders(root, manifest.Files.Select(f => f.RelativePath), includeRoot: false, operation);
    }

    /// <summary>
    /// #240: removes the folders under <paramref name="root"/> (<c>reshade-shaders/RHI</c>) that held RHI's files
    /// <paramref name="relativeFiles"/> and are now empty, deepest first (and <paramref name="root"/> itself with
    /// <paramref name="includeRoot"/>). Never a folder holding anything (a user's file keeps its folder), never one behind or
    /// itself a folder link, never anything outside the root. Inside <paramref name="operation"/> this waits until it
    /// committed: the journal's copy of each removed file sits beside it until then, and a rollback needs the folder.
    /// </summary>
    private static void PruneOwnedFolders(string root, IEnumerable<string> relativeFiles, bool includeRoot, DeploymentOperation? operation,
        IReadOnlyCollection<string>? packFolders = null)
    {
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        var rootWithSep = rootFull + Path.DirectorySeparatorChar;
        var folders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var relative in relativeFiles)
        {
            string? folder;
            try { folder = Path.GetDirectoryName(Path.GetFullPath(Path.Combine(rootFull, relative))); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            for (; folder is not null && folder.StartsWith(rootWithSep, StringComparison.Ordinal); folder = Path.GetDirectoryName(folder))
                folders.Add(folder);
        }
        var ordered = folders.OrderByDescending(path => path.Length).ToList();
        if (includeRoot) ordered.Add(rootFull);

        void Prune()
        {
            // w12 follow-up (re-review shaders M1): when reshade-shaders/RHI itself, or reshade-shaders, is a link, every folder
            // under it lives where the link points (the user's own place): nothing there is pruned, not even an empty folder.
            if (IsLink(rootFull) || (Path.GetDirectoryName(rootFull) is { } shaders && IsLink(shaders))) return;
            // An empty pack folder of RHI's (named after a catalogue pack, or _Core) that an older build left behind: its
            // prune ran while the journal's copies still filled it, and its manifest no longer lists it.
            foreach (var name in packFolders ?? [])
            {
                var packFolder = Path.Combine(rootFull, name);
                if (!Directory.Exists(packFolder) || IsLink(packFolder)) continue;
                try { ordered.AddRange(SafeFileEnumeration.Directories(packFolder).Append(packFolder)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("shaders", $"Could not list {packFolder}", ex); }
            }
            ordered = ordered.Distinct(StringComparer.Ordinal).OrderByDescending(path => path.Length).ThenBy(path => path == rootFull ? 1 : 0).ToList();
            foreach (var folder in ordered)
            {
                if (IsLinkedBelow(rootFull, folder) || (folder == rootFull && IsLink(rootFull))) continue;
                if (!FileCleanup.TryDeleteEmptyDirectory(folder))
                    AppLog.Warn("shaders", $"Could not remove the empty shader folder {folder}");
            }
        }

        if (operation is null) Prune();
        else operation.AfterCommit("remove the empty shader-pack folders", Prune);
    }

    /// <summary>The names RHI gives its pack folders under <c>reshade-shaders/RHI</c> (every catalogue pack, and <c>_Core</c>).</summary>
    private IReadOnlyCollection<string> PackFolderNames()
        => _packs.Select(pack => SafePackDirectoryName(pack.Id)).Append("_Core").Distinct(StringComparer.Ordinal).ToArray();

    /// <summary>True when <paramref name="path"/> or a folder between it and <paramref name="root"/> is a symlink (or cannot be told).</summary>
    private static bool IsLinkedBelow(string root, string path)
    {
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        for (var current = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
             current.Length > rootFull.Length && current.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.Ordinal);
             current = Path.GetDirectoryName(current)!)
            if (IsLink(current)) return true;
        return false;
    }

    private static bool IsLink(string path)
    {
        try { return new FileInfo(path).LinkTarget is not null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; } // cannot vouch for it: treated as a link
    }
}
