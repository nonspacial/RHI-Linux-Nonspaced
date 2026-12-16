using System.IO.Compression;
using System.Text.Json;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// #362 (upstream 2.9.6.x Rtx40MfgService.RtxHair, Universal MFG Unlocker 1.7.1): in DirectX 12 games with NVIDIA RTX Hair
/// the mod turns the hair strands into triangles so RTX 40 and RTX 30 get RTX Hair too. It needs Microsoft's
/// <c>dxcompiler.dll</c> and <c>dxil.dll</c> beside the game's exe. RHI takes them from Microsoft's latest DirectX Shader
/// Compiler release (<c>dxc_*.zip</c>, <c>bin/x64</c>), checked against the SHA-256 digest GitHub publishes for the zip
/// (a release without one is refused), and places them inside the mod's own install or update, in its record. Only for a
/// DirectX 12 game on an RTX 30 or RTX 40 card, or a card RHI could not read (RTX 50 has RTX Hair itself; upstream's rule,
/// the card from RHI's NVIDIA detection). A game's own copies are never replaced; removal takes RHI's copies that still
/// match. <c>RTXMFG.RtxHair.ini</c> (<c>[RtxHair] Universal=0</c> turns it off) is the player's setting file.
/// </summary>
public sealed partial class Rtx40MfgStandaloneDeploymentService
{
    public const string DxcReleasesApiUrl = "https://api.github.com/repos/microsoft/DirectXShaderCompiler/releases/latest";
    public static readonly IReadOnlyList<string> DxcFiles = ["dxcompiler.dll", "dxil.dll"];
    public const string RtxHairIniName = "RTXMFG.RtxHair.ini";
    /// <summary>Record metadata: the DirectX Shader Compiler files RHI placed ('|'-separated) and the release they came from.</summary>
    public const string MetaRtxHairFiles = "RTX40MFG.RtxHairFiles";
    public const string MetaRtxHairVersion = "RTX40MFG.RtxHairVersion";

    // Fixed messages (PT-BR presentation pairs in the language files).
    public const string RtxHairAddedPrefix = " Microsoft's DirectX Shader Compiler files for RTX Hair were added: ";
    public const string RtxHairNotAddedPrefix = " Microsoft's DirectX Shader Compiler files for RTX Hair were not added: ";
    public const string RtxHairGameCopiesKeptPrefix = " The game's own DirectX Shader Compiler files were kept: ";
    public const string RtxHairNoDigestMessage = "Microsoft's release publishes no SHA-256 for its zip, so it was refused.";
    public const string RtxHairNoAssetMessage = "Microsoft's release has no dxc_*.zip with bin/x64/dxcompiler.dll and dxil.dll.";

    /// <summary>The DirectX Shader Compiler release API (tests point it at their own server).</summary>
    internal string DxcApi { get; init; } = DxcReleasesApiUrl;

    /// <summary>The PC's NVIDIA card generation (RHI's NVIDIA detection; unknown until the composition sets it).</summary>
    public Func<RtxGeneration> CardGeneration { get; set; } = static () => RtxGeneration.Unknown;

    internal sealed record DxcRelease(string Tag, string AssetName, string Url, string Sha256);

    /// <summary>Upstream's rule: a DirectX 12 game on an RTX 30 / RTX 40 card, or a card RHI could not read.</summary>
    internal static bool RtxHairFilesWanted(DetectedGame game, RtxGeneration card)
        => game.EffectiveGraphicsApi == GraphicsApi.DirectX12 && card is RtxGeneration.Unknown or RtxGeneration.Rtx30 or RtxGeneration.Rtx40;

    public static IReadOnlyList<string> RtxHairNames(LinuxDeploymentRecord? record)
        => (record?.Metadata.GetValueOrDefault(MetaRtxHairFiles) ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries);

    private static bool IsRtxHairFile(LinuxDeploymentRecord record, LinuxDeployedFile file)
        => RtxHairNames(record).Contains(Path.GetFileName(file.Path), StringComparer.OrdinalIgnoreCase);

    internal static DxcRelease ParseDxcRelease(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
            if (string.IsNullOrWhiteSpace(tag) || !root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException(RtxHairNoAssetMessage);
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (name is null || !name.StartsWith("dxc_", StringComparison.OrdinalIgnoreCase) || !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
                if (string.IsNullOrWhiteSpace(url)) continue;
                if (digest is null || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) || digest.Length != "sha256:".Length + 64)
                    throw new InvalidDataException(RtxHairNoDigestMessage);
                return new DxcRelease(tag, name, url, digest["sha256:".Length..].ToLowerInvariant());
            }
            throw new InvalidDataException(RtxHairNoAssetMessage);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new InvalidDataException(RtxHairNoAssetMessage, ex);
        }
    }

    /// <summary>The two files from Microsoft's latest release, cached under RHI's cache (stamped per release asset).</summary>
    internal async Task<(IReadOnlyDictionary<string, string> Files, string Tag)> EnsureDxcCachedAsync(CancellationToken cancellationToken)
    {
        var json = await TrustedDownload.GetStringAsync(_http, DxcApi, DownloadSources.GitHubApi, "application/vnd.github+json", cancellationToken).ConfigureAwait(false);
        var release = ParseDxcRelease(json);
        var folder = Path.Combine(_cacheRoot, "dxc", SanitizePathSegment(release.Tag));
        var files = DxcFiles.ToDictionary(name => name, name => Path.Combine(folder, name), StringComparer.OrdinalIgnoreCase);
        if (files.Values.All(path => File.Exists(path) && CacheStamp.IsValid(path, release.Url, release.Tag, release.Sha256)))
            return (files, release.Tag);

        Directory.CreateDirectory(folder);
        foreach (var path in files.Values) { CacheStamp.Invalidate(path); FileCleanup.TryDelete(path); }
        using (var download = await TrustedDownload.DownloadToTempAsync(_http, release.Url, Path.Combine(folder, release.AssetName),
                   DownloadSources.DirectXShaderCompiler, release.Sha256, cancellationToken: cancellationToken).ConfigureAwait(false))
        using (var zip = ZipFile.OpenRead(download.Path))
        {
            foreach (var (name, path) in files)
            {
                var entries = zip.Entries.Where(e => e.FullName.Replace('\\', '/').EndsWith("bin/x64/" + name, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (entries.Length != 1) throw new InvalidDataException(RtxHairNoAssetMessage);
                // Checked extraction (declared-size cap, length + CRC-32, atomic rename).
                await ReShadeArchiveExtractor.ExtractEntryOrThrowAsync(entries[0], path, DownloadSources.DirectXShaderCompiler.MaxBytes, cancellationToken).ConfigureAwait(false);
                if (PeArchitectureDetector.Detect(path) != PeArchitecture.X64)
                {
                    FileCleanup.TryDelete(path);
                    throw new InvalidDataException(RtxHairNoAssetMessage);
                }
            }
        }
        foreach (var path in files.Values) CacheStamp.Write(path, release.Url, release.Tag, release.Sha256);
        return (files, release.Tag);
    }

    internal sealed record RtxHairPlan(IReadOnlyDictionary<string, string>? Files, string? Tag, string Notes);

    /// <summary>Decided and downloaded before any change: the files to place, or the note saying why none (nothing when not wanted).</summary>
    internal async Task<RtxHairPlan> PlanRtxHairAsync(DetectedGame game, CancellationToken cancellationToken)
    {
        if (!RtxHairFilesWanted(game, CardGeneration())) return new(null, null, "");
        try
        {
            var (files, tag) = await EnsureDxcCachedAsync(cancellationToken).ConfigureAwait(false);
            return new(files, tag, "");
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested
                                   && ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or TaskCanceledException or UntrustedDownloadException)
        {
            AppLog.Warn("universal-mfg", "Microsoft's DirectX Shader Compiler files for RTX Hair could not be downloaded", ex);
            var why = ex.Message is RtxHairNoDigestMessage or RtxHairNoAssetMessage ? ex.Message : RtxEncoreDeploymentService.NoDlssReasonDownload;
            return new(null, null, RtxHairNotAddedPrefix + why);
        }
    }

    /// <summary>Places the planned files beside the exe inside the install's or update's scope; a game's own copy stays.</summary>
    private static async Task<string> PlaceRtxHairAsync(DeploymentScope scope, RtxHairPlan plan, LinuxDeploymentRecord record, CancellationToken cancellationToken)
    {
        if (plan.Files is null) return plan.Notes;
        var placed = RtxHairNames(record).ToList();
        var kept = new List<string>();
        foreach (var (name, source) in plan.Files)
        {
            if (placed.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            var target = Path.Combine(record.BinaryDirectory, name);
            if (File.Exists(target)) { kept.Add(target); continue; } // the game's own
            var sha = await scope.PlaceCopyAsync(source, target, cancellationToken, overwrite: false).ConfigureAwait(false);
            record.Files.Add(new LinuxDeployedFile { Path = target, ExistedBeforeInstall = false, Sha256 = sha, AllowUserChanges = false });
            placed.Add(name);
        }
        if (placed.Count > 0) record.Metadata[MetaRtxHairFiles] = string.Join('|', placed);
        record.Metadata[MetaRtxHairVersion] = plan.Tag!; // decided for this install (the game's own copies count too)
        return (placed.Count > 0 ? RtxHairAddedPrefix + plan.Tag : "") + (kept.Count > 0 ? RtxHairGameCopiesKeptPrefix + string.Join(", ", kept) : "");
    }

    /// <summary>Removes RHI's copies that still match (a copy the game replaced since is its own now and stays).</summary>
    private static async Task RemoveRtxHairAsync(DeploymentScope scope, LinuxDeploymentRecord record, CancellationToken cancellationToken)
    {
        foreach (var file in record.Files.Where(file => IsRtxHairFile(record, file)).ToArray())
            if (File.Exists(file.Path) && file.Sha256 is { Length: > 0 }
                && FileHash.HexEquals(await FileHash.Sha256HexAsync(file.Path, cancellationToken).ConfigureAwait(false), file.Sha256))
                await scope.DeleteAsync(file.Path, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>An install that wants the files and has had no RTX Hair step yet (installed before #362, or the download failed).</summary>
    private bool NeedsRtxHairFiles(DetectedGame game, LinuxDeploymentRecord record)
        => !record.Metadata.ContainsKey(MetaRtxHairVersion) && RtxHairFilesWanted(game, CardGeneration());

    /// <summary>Update of an up-to-date install from before #362: only the RTX Hair files are added (journaled).</summary>
    private async Task<ComponentOperationResult> AddRtxHairFilesAsync(DetectedGame game, LinuxDeploymentRecord record, CancellationToken cancellationToken)
    {
        var plan = await PlanRtxHairAsync(game, cancellationToken).ConfigureAwait(false);
        if (plan.Files is null) return ComponentOperationResult.Fail(plan.Notes.Trim());
        var (opened, refusal) = await DeploymentScope.BeginAsync(
            _journal, "Universal MFG Unlocker RTX Hair files: " + game.Name, game, ManagedComponentKind.Rtx40MfgStandalone, cancellationToken).ConfigureAwait(false);
        if (refusal is not null) return ComponentOperationResult.Fail(refusal);
        await using var scope = opened!;
        cancellationToken = OperationCancellation.BeginWrites(cancellationToken);
        string notes;
        try
        {
            var updated = LinuxDeploymentRecordStore.Clone(record);
            notes = await PlaceRtxHairAsync(scope, plan, updated, cancellationToken).ConfigureAwait(false);
            _records.Upsert(scope.Stamp(updated));
        }
        catch (Exception ex)
        {
            var rollback = await scope.RollbackAsync().ConfigureAwait(false);
            if (rollback.Committed) return DeploymentScope.Landed(DisplayName);
            return ComponentOperationResult.Fail($"Universal MFG Unlocker update failed and was rolled back as far as possible: {ex.Message}{DeploymentScope.RollbackNote(rollback)}");
        }
        await scope.CommitAsync().ConfigureAwait(false);
        return ComponentOperationResult.Ok(RtxHairUpToDateMessage + notes);
    }

    public const string RtxHairUpToDateMessage = "Universal MFG Unlocker is up to date.";

    /// <summary>The journal the ⚙'s RTXMFG.RtxHair.ini writes go through.</summary>
    internal DeploymentJournal? Journal => _journal;

    /// <summary>What the ⚙'s RTX Hair section says.</summary>
    public sealed record RtxHairStatus(RtxGeneration Card, bool Dx12, IReadOnlyList<string> Owned, IReadOnlyList<string> Present, string? Version, bool On);

    public RtxHairStatus? ReadRtxHairStatus(DetectedGame game)
    {
        if (GetRecord(game) is not { } record) return null;
        var present = DxcFiles.Where(name => File.Exists(Path.Combine(record.BinaryDirectory, name))).ToArray();
        return new(CardGeneration(), game.EffectiveGraphicsApi == GraphicsApi.DirectX12, RtxHairNames(record), present,
            record.Metadata.GetValueOrDefault(MetaRtxHairVersion), IsRtxHairOn(record.BinaryDirectory));
    }

    // ── RTXMFG.RtxHair.ini ────────────────────────────────────────────────────

    /// <summary>True unless RTXMFG.RtxHair.ini beside the exe has <c>Universal=0</c> under <c>[RtxHair]</c> (the mod's default is on).</summary>
    public static bool IsRtxHairOn(string binaryDirectory)
        => IniLines.Get(RtxHairLines(binaryDirectory), "RtxHair", "Universal")?.Trim() != "0";

    /// <summary>On removes <c>Universal</c> from <c>[RtxHair]</c> (the mod's default is on); Off writes <c>Universal=0</c>. Other keys stay.</summary>
    public static void WriteRtxHairOn(string binaryDirectory, bool on)
    {
        var lines = RtxHairLines(binaryDirectory);
        if (on) IniLines.Remove(lines, "RtxHair", "Universal");
        else IniLines.Set(lines, "RtxHair", "Universal", "0");
        IniLines.Write(Path.Combine(binaryDirectory, RtxHairIniName), lines, [binaryDirectory]);
    }

    private static List<string> RtxHairLines(string binaryDirectory)
        => File.Exists(Path.Combine(binaryDirectory, RtxHairIniName)) ? IniLines.Read(Path.Combine(binaryDirectory, RtxHairIniName)) : [];
}
