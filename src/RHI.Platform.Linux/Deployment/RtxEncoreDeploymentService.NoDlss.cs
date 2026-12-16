using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// #363 (upstream 2.9.6.x RtxEncoreService.NoDlssRuntimes): the NVIDIA files RTX Encore 2.x needs in a game that ships no
/// DLSS, placed beside the game's exe inside RTX Encore's own install:
/// <list type="bullet">
/// <item>upscaling: <c>nvngx_dlss.dll</c> 310.9.16 (RTX Encore takes 310.9.x by version, NVIDIA's own build), only when the
/// game has no DLSS of its own;</item>
/// <item>frame generation: Streamline 2.14.16 (<c>sl.interposer / common / dlss / dlss_g / reflex / pcl</c>) and
/// <c>nvngx_dlssg.dll</c> 310.9.16, each checked against the SHA-256 builds RTX Encore accepts, only when the game has no
/// DLSS Frame Generation and no Streamline of its own, and not beside RHI's HSF (it brings DLSS-G itself).</item>
/// </list>
/// Nothing beside RHI's OptiScaler, and never over a file already in the game folder. The files are in RTX Encore's record
/// (listed in <see cref="MetaNoDlss"/>), so the DLSS section, Quick Apply and batch leave them alone and removal takes
/// them; a file the game replaced since (an update that brought its own) is not RHI's any more and stays.
/// </summary>
public sealed partial class RtxEncoreDeploymentService
{
    public const string NoDlssDlssVersion = "310.9.16";
    public const string NoDlssDlssgVersion = "310.9.16";
    public const string NoDlssStreamlineVersion = "2.14.16.0";
    public const string UpscalingFile = "nvngx_dlss.dll";
    public const string DlssgFile = "nvngx_dlssg.dll";
    /// <summary>Record metadata: the names RHI placed for a game without DLSS, '|'-separated.</summary>
    public const string MetaNoDlss = "RTXEncore.NoDlss";

    /// <summary>Frame generation files and the SHA-256 builds RTX Encore accepts for each (upstream's table, from the mod's own).</summary>
    public static readonly IReadOnlyList<(string File, string[] Sha256)> AcceptedFrameGenBuilds =
    [
        (DlssgFile, ["cadee1aa6db3907babdc3285da2aebc4553d92b89c38ba3eae8abd8bba1bea72", "8d59d49b36410dd6b62fef2503a5871d347415bd85d943fa0848563a95dd50c7"]),
        ("sl.interposer.dll", ["b050969a123dcafa0e40ad64cbe8b2e6dc21e38b58b0efb7e0d79b8875509d20", "b1d7395aebd7b9722841d64dcf7433680020b6a8e421f851c16d5ba0c2182edf"]),
        ("sl.common.dll", ["38eea3b4209afc455636ea372b5933d65fcc13becec6c84d101dcfc4d8648f75"]),
        ("sl.dlss_g.dll", ["3ed9538df724993bea8a050195a6a78b9c8c8a566d5b05ade477aab3c390e90f"]),
        ("sl.reflex.dll", ["443577e869352436ff7ec8f4d9c90418d3e95368436ce219261e0f4f07a38122"]),
        ("sl.pcl.dll", ["5698c38e722318681f215c9fe68e45b9bedd51378acc699d8eee26e961e57770"]),
        ("sl.dlss.dll", ["18871eea87c90345da97d8109faa81ea7d5840e8d99b51b55b0e46cfa177f84e"]),
    ];

    /// <summary>Test seam: the accepted builds (tests serve their own bytes).</summary>
    internal IReadOnlyList<(string File, string[] Sha256)> FrameGenBuilds { get; set; } = AcceptedFrameGenBuilds;

    // Fixed messages (PT-BR presentation pairs in the language files).
    public const string NoDlssRowNote = "This game has no DLSS of its own: installing RTX Encore adds NVIDIA's DLSS files for it.";
    public const string NoDlssUpscalingAddedNote = " NVIDIA's DLSS 310.9.16 file was added, as the game has no DLSS of its own.";
    public const string NoDlssFrameGenAddedNote = " NVIDIA's frame generation files were added (Streamline 2.14.16 and DLSS-G 310.9.16).";
    public const string NoDlssUpscalingSkippedPrefix = " NVIDIA's DLSS file was not added: ";
    public const string NoDlssFrameGenSkippedPrefix = " NVIDIA's frame generation files were not added: ";
    public const string NoDlssReasonOptiScaler = "OptiScaler is installed.";
    public const string NoDlssReasonHsf = "HSF is installed.";
    public const string NoDlssReasonDownload = "the download failed.";
    public const string NoDlssReasonBadBuild = "the files didn't match the versions RTX Encore accepts.";
    public const string NoDlssReasonTakenPrefix = "a file with the same name is already there: ";

    public const string DlssFgReShadeDxgiNote = " RHI installed the NVIDIA DLSS frame generation files RTX Encore uses to add frame generation to this game. "
        + "With ReShade installed as dxgi.dll, RTX Encore's added DLSS-FG can still run, but RTX Encore's in-game menu may not open: set it up in RTX Encore's settings in RHI instead. "
        + "In games with their own FSR frame generation, choosing DLSS-FG with ReShade as dxgi.dll currently makes the game crash at startup; without ReShade it works. "
        + "If the game crashes after choosing DLSS-FG, set Engine to XeFG or Game in RTX Encore's settings in RHI.";

    public const string NoDlssFrameGenTakenOutNote = " RTX Encore's NVIDIA frame generation files were taken out: HSF or OptiScaler brings its own.";
    public const string NoDlssUpscalingTakenOutNote = " RTX Encore's NVIDIA DLSS file was taken out: OptiScaler brings its own.";

    /// <summary>
    /// Sol r1 S3 (upstream <c>ReconcileNoDlssRuntimesAsync</c>): after HSF or OptiScaler is installed, or the game got its own
    /// DLSS or frame generation, RHI's NVIDIA files for RTX Encore that no longer belong go — the frame generation set
    /// beside HSF, OptiScaler or the game's own; the upscaling file beside OptiScaler or the game's own DLSS. Only RHI's
    /// unchanged copies are deleted (one the game replaced is its own now and stays); the record follows, in one journaled
    /// operation. Returns the note to add to the message ("" when nothing changed).
    /// </summary>
    private async Task<string> ReconcileNoDlssCoreAsync(DetectedGame game, CancellationToken cancellationToken = default)
    {
        if (GetRecord(game) is not { } record) return "";
        var names = NoDlssNames(record);
        if (names.Count == 0) return "";
        var optiScaler = _records.Find(game, ManagedComponentKind.OptiScaler) is not null;
        var hsf = _records.Find(game, ManagedComponentKind.Hsf) is not null;
        var ours = record.Files.Where(file => IsNoDlssFile(record, file)).Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
        var root = !string.IsNullOrWhiteSpace(game.InstallPath) && Directory.Exists(game.InstallPath) ? game.InstallPath : record.BinaryDirectory;
        var index = GameFileIndexer.Build(root, 8).Where(path => !ours.Contains(path)).ToArray(); // the game's own, not RHI's
        var upscalingOut = names.Contains(UpscalingFile, StringComparer.OrdinalIgnoreCase) && (optiScaler || DlssManagerService.ShipsOwnDlss(root, index));
        var frameGenOut = names.Any(name => !name.Equals(UpscalingFile, StringComparison.OrdinalIgnoreCase)) && (optiScaler || hsf || ShipsOwnFrameGeneration(root, index));
        if (!upscalingOut && !frameGenOut) return "";
        bool Leaves(LinuxDeployedFile file) => IsNoDlssFile(record, file)
            && (Path.GetFileName(file.Path).Equals(UpscalingFile, StringComparison.OrdinalIgnoreCase) ? upscalingOut : frameGenOut);

        var (opened, refusal) = await DeploymentScope.BeginAsync(_journal, "RTX Encore NVIDIA files: " + game.Name, game, ManagedComponentKind.RtxEncore, cancellationToken).ConfigureAwait(false);
        if (refusal is not null) return "";
        await using var scope = opened!;
        cancellationToken = OperationCancellation.BeginWrites(cancellationToken);
        try
        {
            var updated = LinuxDeploymentRecordStore.Clone(record);
            foreach (var file in updated.Files.Where(Leaves).ToArray())
            {
                if (await IsUnchangedAsync(file, CancellationToken.None).ConfigureAwait(false))
                    await scope.DeleteAsync(file.Path, CancellationToken.None).ConfigureAwait(false);
                updated.Files.Remove(file);
            }
            var left = updated.Files.Where(file => IsNoDlssFile(record, file)).Select(file => Path.GetFileName(file.Path)).ToArray();
            if (left.Length > 0) updated.Metadata[MetaNoDlss] = string.Join('|', left); else updated.Metadata.Remove(MetaNoDlss);
            _records.Upsert(scope.Stamp(updated));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("rtx-encore", "RTX Encore's NVIDIA files could not be taken out", ex);
            await scope.RollbackAsync().ConfigureAwait(false);
            return "";
        }
        await scope.CommitAsync().ConfigureAwait(false);
        return (frameGenOut ? NoDlssFrameGenTakenOutNote : "") + (upscalingOut ? NoDlssUpscalingTakenOutNote : "");
    }

    /// <summary>What the ⚙ says about the files RHI placed for a game without DLSS: each unit listed, and still all there.</summary>
    public sealed record NoDlssStatus(bool UpscalingListed, bool UpscalingPresent, bool FrameGenListed, bool FrameGenPresent);

    public NoDlssStatus? ReadNoDlssStatus(DetectedGame game)
    {
        if (GetRecord(game) is not { } record) return null;
        var listed = NoDlssNames(record);
        bool Present(string name) => File.Exists(Path.Combine(record.BinaryDirectory, name));
        var upscaling = listed.Contains(UpscalingFile, StringComparer.OrdinalIgnoreCase);
        var frameGen = listed.Where(name => !name.Equals(UpscalingFile, StringComparison.OrdinalIgnoreCase)).ToArray();
        return new(upscaling, upscaling && Present(UpscalingFile), frameGen.Length > 0, frameGen.Length > 0 && frameGen.All(Present));
    }

    /// <summary>Whether RHI's ReShade in the game is dxgi.dll (RTX Encore's added DLSS-FG crashes at startup with it, RTX Encore #133).</summary>
    public bool ReShadeIsDxgi(DetectedGame game)
        => _records.Find(game, ManagedComponentKind.ReShade) is { } reshade
           && reshade.Files.Any(file => Path.GetFileName(file.Path).Equals("dxgi.dll", StringComparison.OrdinalIgnoreCase));

    /// <summary>What a game without its own DLSS / frame generation gets, decided and downloaded before anything changes.</summary>
    internal sealed record NoDlssPlan(IReadOnlyList<(string Name, string Source)> Files, string Notes);

    /// <summary>Whether the game ships DLSS Frame Generation or Streamline (an <c>OptiScaler/</c> folder's copies do not count).</summary>
    internal static bool ShipsOwnFrameGeneration(string root, IEnumerable<string> indexedFiles)
        => indexedFiles.Any(path => (Path.GetFileName(path).Equals(DlssgFile, StringComparison.OrdinalIgnoreCase)
                                     || Path.GetFileName(path).Equals("sl.interposer.dll", StringComparison.OrdinalIgnoreCase))
                                    && !DlssManagerService.IsUnderOptiScalerFolder(root, path));

    /// <summary>The names in <paramref name="record"/> RHI placed for a game without DLSS.</summary>
    public static IReadOnlyList<string> NoDlssNames(LinuxDeploymentRecord? record)
        => (record?.Metadata.GetValueOrDefault(MetaNoDlss) ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries);

    private static bool IsNoDlssFile(LinuxDeploymentRecord record, LinuxDeployedFile file)
        => NoDlssNames(record).Contains(Path.GetFileName(file.Path), StringComparer.OrdinalIgnoreCase);

    internal async Task<NoDlssPlan> PlanNoDlssAsync(DetectedGame game, string binaryDir, CancellationToken cancellationToken)
    {
        var root = !string.IsNullOrWhiteSpace(game.InstallPath) && Directory.Exists(game.InstallPath) ? game.InstallPath : binaryDir;
        var index = GameFileIndexer.Build(root, 8);
        var gameHasDlss = DlssManagerService.ShipsOwnDlss(root, index);
        var gameHasFg = ShipsOwnFrameGeneration(root, index);
        if (gameHasDlss && gameHasFg) return new([], "");
        var optiScaler = _records.Find(game, ManagedComponentKind.OptiScaler) is not null;
        var hsf = _records.Find(game, ManagedComponentKind.Hsf) is not null;
        string? Taken(IEnumerable<string> names)
            => names.Select(name => ExistingSlot(binaryDir, name)).FirstOrDefault(path => path is not null) is { } path ? NoDlssReasonTakenPrefix + path : null;

        var files = new List<(string, string)>();
        var notes = "";
        if (!gameHasDlss)
        {
            var reason = optiScaler ? NoDlssReasonOptiScaler : Taken([UpscalingFile]);
            if (reason is null)
            {
                try
                {
                    var cached = _dlss is null ? null : await _dlss.EnsureCachedVersionAsync(DlssComponentKind.SuperResolution, NoDlssDlssVersion, cancellationToken).ConfigureAwait(false);
                    if (cached is not { } c || !string.Equals(c.Version, NoDlssDlssVersion, StringComparison.OrdinalIgnoreCase)) reason = NoDlssReasonDownload;
                    else if (!IsAcceptedDlssBuild(c.Path)) reason = NoDlssReasonBadBuild;
                    else files.Add((UpscalingFile, c.Path));
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested && IsDownloadFailure(ex))
                {
                    AppLog.Warn("rtx-encore", "NVIDIA's DLSS file for a game without DLSS could not be downloaded", ex);
                    reason = NoDlssReasonDownload;
                }
            }
            notes += reason is null ? NoDlssUpscalingAddedNote : NoDlssUpscalingSkippedPrefix + reason;
        }
        if (!gameHasFg)
        {
            var reason = optiScaler ? NoDlssReasonOptiScaler : hsf ? NoDlssReasonHsf : Taken(FrameGenBuilds.Select(b => b.File));
            var sources = new List<(string, string)>();
            if (reason is null)
            {
                try
                {
                    var dlssg = _dlss is null ? null : await _dlss.EnsureCachedVersionAsync(DlssComponentKind.FrameGeneration, NoDlssDlssgVersion, cancellationToken).ConfigureAwait(false);
                    var streamline = _dlss is null ? null : await _dlss.EnsureStreamlineCachedAsync(NoDlssStreamlineVersion, cancellationToken).ConfigureAwait(false);
                    if (dlssg is not { } g || !string.Equals(g.Version, NoDlssDlssgVersion, StringComparison.OrdinalIgnoreCase) || streamline is null) reason = NoDlssReasonDownload;
                    else
                    {
                        foreach (var (name, accepted) in FrameGenBuilds)
                        {
                            var source = name.Equals(DlssgFile, StringComparison.OrdinalIgnoreCase) ? g.Path : Path.Combine(streamline, name);
                            var sha = File.Exists(source) ? await FileHash.Sha256HexAsync(source, cancellationToken).ConfigureAwait(false) : null;
                            if (sha is null || !accepted.Any(build => build.Equals(sha, StringComparison.OrdinalIgnoreCase)))
                            {
                                AppLog.Warn("rtx-encore", $"{source} is not a build RTX Encore accepts; frame generation files not added");
                                reason = NoDlssReasonBadBuild;
                                break;
                            }
                            sources.Add((name, source));
                        }
                    }
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested && IsDownloadFailure(ex))
                {
                    AppLog.Warn("rtx-encore", "NVIDIA's frame generation files for a game without them could not be downloaded", ex);
                    reason = NoDlssReasonDownload;
                }
            }
            if (reason is null) files.AddRange(sources);
            // A game with its own DLSS but no frame generation gets the files quietly; a skip is said only where it matters.
            if (reason is null) notes += NoDlssFrameGenAddedNote;
            else if (!gameHasDlss || reason != NoDlssReasonOptiScaler) notes += NoDlssFrameGenSkippedPrefix + reason;
        }
        return new(files, notes);
    }

    private static async Task<bool> IsUnchangedAsync(LinuxDeployedFile file, CancellationToken cancellationToken)
        => File.Exists(file.Path) && file.Sha256 is { Length: > 0 }
           && FileHash.HexEquals(await FileHash.Sha256HexAsync(file.Path, cancellationToken).ConfigureAwait(false), file.Sha256);

    private static bool IsDownloadFailure(Exception ex)
        => ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or TaskCanceledException or UntrustedDownloadException;

    /// <summary>nvngx_dlss.dll: RTX Encore takes 310.9.x by version, NVIDIA's own build.</summary>
    private static bool IsAcceptedDlssBuild(string path)
        => PeVersionReader.Read(path) is { FixedFileVersion: { Major: 310, Minor: 9 } } info
           && string.Equals(info.CompanyName?.Trim(), "NVIDIA", StringComparison.OrdinalIgnoreCase);

    /// <summary>Places the planned files inside the install's scope (never over a file) and lists them in <paramref name="metadata"/>.</summary>
    private static async Task<IReadOnlyList<LinuxDeployedFile>> PlaceNoDlssAsync(DeploymentScope scope, NoDlssPlan plan, string binaryDir,
        IDictionary<string, string> metadata, CancellationToken cancellationToken)
    {
        var placed = new List<LinuxDeployedFile>();
        foreach (var (name, source) in plan.Files)
        {
            var target = Path.Combine(binaryDir, name);
            var sha = await scope.PlaceCopyAsync(source, target, cancellationToken, overwrite: false).ConfigureAwait(false);
            placed.Add(new LinuxDeployedFile { Path = target, ExistedBeforeInstall = false, Sha256 = sha, AllowUserChanges = false });
        }
        if (placed.Count > 0) metadata[MetaNoDlss] = string.Join('|', placed.Select(f => Path.GetFileName(f.Path)));
        return placed;
    }
}
