using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Deployment;

/// <summary>What the ReLimiter ⚙ › Version needs to show for a game (#359).</summary>
/// <param name="Releases">ReLimiter's releases with a build for the game's bitness, newest first; null when GitHub couldn't be read.</param>
public sealed record ReLimiterVersionState(string? Pin, string? MajorChoice, ReLimiterV4Verdict Verdict, IReadOnlyList<string>? Releases,
    bool HasV4, string? InstalledVersion, bool Is32Bit);

/// <summary>
/// #359 (upstream 2.9.5–2.9.6.10 <c>MainViewModel.ReLimiterV4</c>, the ⚙'s Version section): which ReLimiter each game
/// gets. Per game, a picked release (a pin: left out of update checks and Update All) or a major choice (Automatic, v3, v4).
/// Automatic gives every game on an NVIDIA card v4 (the latest release) and other cards the last v3 release; the v4 verdict
/// comes from what RHI already knows about the game (its API, bitness, DX9 HDR's DXVK, the last ReShade.log) and the
/// graphics card (<see cref="NvidiaGpu"/>, RHI's one GPU probe). Moving between v3 and v4 sets relimiter.ini up again from
/// the user's template (the add-on service's <c>ResetAuxiliaryOnMajorChange</c>).
/// </summary>
public sealed partial class LinuxManagedComponentService
{
    /// <summary>ReLimiter's release list (the add-on's own GitHub repository).</summary>
    public const string ReLimiterReleaseListUrl = "https://api.github.com/repos/RankFTW/ReLimiter/releases";

    /// <summary>Upstream's sentence when a game needs the last v3 release and the list can't be read.</summary>
    public const string ReLimiterV3NotFoundMessage = "Couldn't find the last ReLimiter v3 release on GitHub. Try again later.";

    /// <summary>The release list's source (test seam); null = GitHub through the add-on's resolver.</summary>
    public Func<CancellationToken, Task<IReadOnlyList<GitHubReleaseAssets>>>? ReLimiterReleaseSource { get; set; }

    private IReadOnlyList<GitHubReleaseAssets>? _relimiterReleases;
    private readonly SemaphoreSlim _relimiterReleasesGate = new(1, 1);

    /// <summary>
    /// ReLimiter's releases (newest first), read once a session (<paramref name="refresh"/> reads them again); null when
    /// they can't be read. Never throws for a network or parse failure.
    /// </summary>
    public async Task<IReadOnlyList<GitHubReleaseAssets>?> ReLimiterReleasesAsync(bool refresh = false, CancellationToken cancellationToken = default)
    {
        if (!refresh && _relimiterReleases is { } known) return known;
        await _relimiterReleasesGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!refresh && _relimiterReleases is { } cached) return cached;
            var source = ReLimiterReleaseSource ?? (token => _relimiter.ListReleaseAssetsAsync(ReLimiterReleaseListUrl, token));
            _relimiterReleases = await source(cancellationToken).ConfigureAwait(false);
            return _relimiterReleases;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException or IOException
                                       || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            AppLog.Warn("relimiter", "ReLimiter's release list could not be read", ex);
            return _relimiterReleases;
        }
        finally { _relimiterReleasesGate.Release(); }
    }

    /// <summary>The release asset a game of this bitness installs.</summary>
    public static string ReLimiterAssetName(bool is32Bit) => is32Bit ? "relimiter.addon32" : "relimiter.addon64";

    /// <summary>The tags with a build for this bitness, newest first (32-bit builds start at v3.3.1).</summary>
    public static IReadOnlyList<string> ReLimiterTagsFor(IEnumerable<GitHubReleaseAssets> releases, bool is32Bit)
    {
        var asset = ReLimiterAssetName(is32Bit);
        return releases.Where(r => !r.Prerelease && r.AssetNames.Contains(asset, StringComparer.OrdinalIgnoreCase)).Select(r => r.Tag).ToList();
    }

    // ── Per-game choice ────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// #359 (upstream <c>InstalledMfgModsForUl</c>): the Extras frame generation mods RHI installed in the game that
    /// ReLimiter v4 isn't guaranteed to work with (Universal MFG Unlocker, MFG Ada Unlock, 20/30 FG Unlock, DLSS Enabler).
    /// </summary>
    public IReadOnlyList<ManagedComponentKind> ReLimiterV4MfgMods(DetectedGame game)
        => new[] { ManagedComponentKind.Rtx40MfgStandalone, ManagedComponentKind.MfgAdaUnlock, ManagedComponentKind.Dlssg2030Unlock,
                ManagedComponentKind.DlssEnablerStandalone }
            .Where(kind => _records.Find(game, kind) is not null).ToList();

    /// <summary>The version of RHI's ReLimiter in the game (its record), or null.</summary>
    public string? ReLimiterInstalledVersion(DetectedGame game) => _records.Find(game, ManagedComponentKind.ReLimiter)?.Version;

    /// <summary>The game's picked ReLimiter release (a pin), or null for Latest / Automatic.</summary>
    public string? GetReLimiterPin(DetectedGame game) => _neuralVersionPins.Get(game, ManagedComponentKind.ReLimiter);

    /// <summary>The game's ReLimiter major choice: "3", "4", or null = Automatic.</summary>
    public string? GetReLimiterMajorChoice(DetectedGame game) => _neuralVersionPins.GetReLimiterMajorChoice(game);

    /// <summary>Saves the game's choice: a pin (null = none) and a major choice (null = Automatic). Throws when it can't be saved.</summary>
    public void SetReLimiterVersion(DetectedGame game, string? majorChoice, string? pin)
    {
        _neuralVersionPins.SetReLimiterMajorChoice(game, ReLimiterV4Rules.NormalizeChoice(majorChoice));
        _neuralVersionPins.Set(game, ManagedComponentKind.ReLimiter, pin);
    }

    // ── The verdict ────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The graphics card as RHI's one NVIDIA probe saw it.</summary>
    public ReLimiterGpu ReLimiterGpuNow() => _nvidiaGpu().Present ? ReLimiterGpu.Nvidia : ReLimiterGpu.NotNvidia;

    /// <summary>The ReLimiter v4 verdict for a game (touches the disk: the exe header and ReShade.log). Call off the UI thread.</summary>
    public ReLimiterV4Verdict ReLimiterV4VerdictFor(DetectedGame game)
    {
        var log = ReShadeLogApi(game);
        var dx12 = ReLimiterDx12For(game, log);
        var api = game.EffectiveGraphicsApi;
        var openGl = api == GraphicsApi.OpenGL && dx12 != ReLimiterDx12.Yes;
        var vulkan = api == GraphicsApi.Vulkan || log == ReLimiterLogApi.Vulkan;
        // Upstream's "DXVK" is a DXVK the user put in the game; RHI's is DX9 HDR's d3d9.dll (#200).
        var dxvk = _records.Find(game, ManagedComponentKind.DxvkHdr) is not null;
        var is32 = GameArchitecture.Is32Bit(game);
        return ReLimiterV4Rules.Check(is32, vulkan, dxvk, openGl, ReLimiterGpuNow(), dx12);
    }

    /// <summary>
    /// Whether the game runs DirectX 12 (upstream <c>UlDx12For</c>): the user's API choice; the manifest's API override;
    /// RHI's scan (DX12 alone = yes, older APIs alone = no; DX12 among older APIs is decided by the log); then the API the
    /// last ReShade.log shows. Linux: no PCGamingWiki step (RHI Linux has no PCGW API data).
    /// </summary>
    public static ReLimiterDx12 ReLimiterDx12For(DetectedGame game, ReLimiterLogApi? log)
    {
        if (game.EffectiveGraphicsApi == GraphicsApi.Vulkan) return ReLimiterDx12.No;
        if (game.HasExplicitGraphicsApiOverride) return game.UserGraphicsApiOverride == GraphicsApi.DirectX12 ? ReLimiterDx12.Yes : ReLimiterDx12.No;
        var apis = game.EffectiveGraphicsApis;
        var scanDx12 = apis.Contains(GraphicsApi.DirectX12);
        if (game.ManifestGraphicsApiOverride is not null) return scanDx12 ? ReLimiterDx12.Yes : ReLimiterDx12.No;
        if (scanDx12)
        {
            if (!apis.Any(a => a is GraphicsApi.DirectX8 or GraphicsApi.DirectX9 or GraphicsApi.DirectX10 or GraphicsApi.DirectX11 or GraphicsApi.OpenGL))
                return ReLimiterDx12.Yes;
        }
        else if (apis.Any(a => a != GraphicsApi.Unknown)) return ReLimiterDx12.No;
        return log switch
        {
            ReLimiterLogApi.Dx12 => ReLimiterDx12.Yes,
            ReLimiterLogApi.Older or ReLimiterLogApi.Vulkan => ReLimiterDx12.No,
            _ => ReLimiterDx12.Unknown
        };
    }

    /// <summary>The API the game's ReShade.log shows (the first 4 MiB, read shared), or null.</summary>
    private static ReLimiterLogApi? ReShadeLogApi(DetectedGame game)
    {
        if (game.BinaryDirectory is not { } bin || !Directory.Exists(bin)) return null;
        try
        {
            var path = Directory.EnumerateFiles(bin, "*", SearchOption.TopDirectoryOnly)
                .FirstOrDefault(p => Path.GetFileName(p).Equals("ReShade.log", StringComparison.OrdinalIgnoreCase));
            if (path is null || new FileInfo(path).LinkTarget is not null) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[(int)Math.Min(stream.Length, 4 * 1024 * 1024)];
            var read = 0;
            int n;
            while (read < buffer.Length && (n = stream.Read(buffer, read, buffer.Length - read)) > 0) read += n;
            return ReLimiterV4Rules.ApiFromReShadeLog(System.Text.Encoding.UTF8.GetString(buffer, 0, read));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("relimiter", "ReShade.log could not be read", ex);
            return null;
        }
    }

    // ── Which release an install uses ──────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The release tag installing ReLimiter in <paramref name="game"/> uses now (upstream <c>InstallUlCoreAsync</c>'s order):
    /// the pinned release; else, once ReLimiter has a v4 release, the last v3 for a game that shouldn't get v4; else null (the
    /// latest release). <c>Refusal</c> when the game needs v3 and the list can't be read. Off the UI thread.
    /// </summary>
    public async Task<(string? Tag, string? Refusal)> ReLimiterInstallTagAsync(DetectedGame game, CancellationToken cancellationToken = default)
    {
        if (GetReLimiterPin(game) is { } pin) return (pin, null);
        var verdict = ReLimiterV4VerdictFor(game);
        if (ReLimiterV4Rules.WantsV4(GetReLimiterMajorChoice(game), verdict)) return (null, null);
        var is32 = GameArchitecture.Is32Bit(game);
        if (await ReLimiterReleasesAsync(cancellationToken: cancellationToken).ConfigureAwait(false) is not { } releases)
            return (null, ReLimiterV3NotFoundMessage);
        var tags = ReLimiterTagsFor(releases, is32);
        if (tags.Select(ReLimiterV4Rules.MajorOf).Max() is not >= ReLimiterV4Rules.V4Major) return (null, null); // no v4 yet: Latest
        return ReLimiterV4Rules.NewestTagWithMajor(tags, 3) is { } v3 ? (v3, null) : (null, ReLimiterV3NotFoundMessage);
    }

    /// <summary>
    /// True when installing ReLimiter in this game now puts v4 there (upstream <c>UlInstallWillBeV4Async</c>); false when
    /// it doesn't or that can't be told. Off the UI thread.
    /// </summary>
    public async Task<bool> ReLimiterInstallWillBeV4Async(DetectedGame game, CancellationToken cancellationToken = default)
    {
        var (tag, refusal) = await ReLimiterInstallTagAsync(game, cancellationToken).ConfigureAwait(false);
        if (refusal is not null) return false;
        if (tag is not null) return ReLimiterV4Rules.MajorOf(tag) >= ReLimiterV4Rules.V4Major;
        var releases = await ReLimiterReleasesAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        var is32 = GameArchitecture.Is32Bit(game);
        return releases is not null && ReLimiterTagsFor(releases, is32).FirstOrDefault() is { } latest
                                    && ReLimiterV4Rules.MajorOf(latest) >= ReLimiterV4Rules.V4Major;
    }

    /// <summary>What the ⚙'s Version section shows (reads GitHub once a session, the disk for the verdict). Off the UI thread.</summary>
    public async Task<ReLimiterVersionState> ReLimiterVersionStateAsync(DetectedGame game, CancellationToken cancellationToken = default)
    {
        var is32 = GameArchitecture.Is32Bit(game);
        var releases = await ReLimiterReleasesAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        var tags = releases is null ? null : ReLimiterTagsFor(releases, is32);
        return new ReLimiterVersionState(GetReLimiterPin(game), GetReLimiterMajorChoice(game), ReLimiterV4VerdictFor(game), tags,
            tags?.Any(t => ReLimiterV4Rules.MajorOf(t) >= ReLimiterV4Rules.V4Major) == true,
            _records.Find(game, ManagedComponentKind.ReLimiter)?.Version, is32);
    }

    private async Task<ComponentOperationResult> InstallReLimiterAsync(DetectedGame game, bool update, CancellationToken cancellationToken)
    {
        var (tag, refusal) = await ReLimiterInstallTagAsync(game, cancellationToken).ConfigureAwait(false);
        if (refusal is not null) return ComponentOperationResult.Fail(refusal);
        return update
            ? await _relimiter.UpdateAsync(game, tag, cancellationToken).ConfigureAwait(false)
            : await _relimiter.InstallAsync(game, tag, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The ReLimiter update check: a pinned game is never offered an update (upstream: pinned games are skipped by the
    /// update check, Update All and automatic updates); a game held on v3 is checked against the last v3 release.
    /// </summary>
    private async Task<ManagedUpdateCheck> CheckReLimiterUpdateAsync(DetectedGame game, CancellationToken cancellationToken)
    {
        var record = _records.Find(game, ManagedComponentKind.ReLimiter);
        if (GetReLimiterPin(game) is { } pin)
            return new ManagedUpdateCheck(true, false, ReLimiterPinnedPrefix + pin, record?.Version, record?.Version);
        // A reason on this machine (no exe, unknown bitness, a file the user removed) is the add-on check's own, said first.
        if (string.IsNullOrWhiteSpace(game.ExecutablePath) || !File.Exists(game.ExecutablePath)
            || GameArchitecture.Of(game) is PeArchitecture.Unknown or PeArchitecture.Arm64)
            return await _relimiter.CheckUpdateAsync(game, cancellationToken).ConfigureAwait(false);
        var (tag, refusal) = await ReLimiterInstallTagAsync(game, cancellationToken).ConfigureAwait(false);
        if (refusal is not null) return new ManagedUpdateCheck(true, false, refusal, record?.Version, CouldNotCheck: true);
        return await _relimiter.CheckUpdateAsync(game, tag, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The update check's message for a pinned game (then the tag).</summary>
    public const string ReLimiterPinnedPrefix = "ReLimiter is on a picked version for this game, so updates skip it: ";

    /// <summary>
    /// The ⚙'s Version change on a game with RHI's ReLimiter: installs the release the game's (already saved) choice gives
    /// straight away, through the same guard and history as the row's install (upstream <c>SwitchUlVersionAsync</c>).
    /// </summary>
    public Task<ComponentOperationResult> SwitchReLimiterVersionAsync(DetectedGame game, CancellationToken cancellationToken = default)
        => InstallGuard(game) is { } guard ? Task.FromResult(guard)
            : Track(game, ManagedComponentKind.ReLimiter, ComponentUpdateAction.Update, () => InstallReLimiterAsync(game, update: false, cancellationToken));
}
