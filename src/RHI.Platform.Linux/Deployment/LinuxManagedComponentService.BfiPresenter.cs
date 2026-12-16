using RHI.Core.Models;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// #360 (upstream 2.9.5 / 2.9.6.2 <c>BfiPresenterService</c>, Extras › Motion Clarity): BFI Presenter by artzox, black
/// frame insertion clocked by the display, installed per game (never for every game: it flickers by design). Upstream has
/// two routes; Linux has the first:
/// <list type="bullet">
/// <item>The DX add-on (<c>BFIPresenter.addon64</c> / <c>.addon32</c> from the release's <c>BFIPresenter-DX-v*.zip</c>),
/// a ReShade add-on for Direct3D 12, 11 and 9 and OpenGL games, beside ReShade (its add-on folder). Under Wine/Proton
/// ReShade hooks the game's Direct3D above DXVK / VKD3D-Proton, so the add-on sees the game's own API.</item>
/// <item>Not ported: the Vulkan layer (<c>BFIPresenterVK.dll</c>, for Vulkan games and DXVK installs). It is a Windows PE
/// DLL registered with the Windows Vulkan loader; Proton's <c>vulkan-1.dll</c> is Wine's own forwarder to the host
/// loader (it imports only kernel32 and user32 and loads no layers), and the host loader loads only Linux layers. A game
/// that needs the layer (a Vulkan game, or DX9 HDR's DXVK in this one) is refused with that reason.</item>
/// </list>
/// The add-on is a <see cref="GitHubReShadeAddonDeploymentService"/> under kind <see cref="ManagedComponentKind.BfiPresenter"/>
/// (journaled install, update and removal; its record lists only the add-on, so the BFIPresenter.ini it writes on first
/// start stays with the user's settings).
/// </summary>
public sealed partial class LinuxManagedComponentService
{
    public const string BfiPresenterDisplayName = "BFI Presenter";
    public const string BfiPresenterReleasesApi = "https://api.github.com/repos/artzox/BFI-Presenter/releases/latest";
    public const string BfiPresenterRepositoryUrl = "https://github.com/artzox/BFI-Presenter";
    public const string BfiPresenterIniName = "BFIPresenter.ini";

    /// <summary>The BFI Presenter add-on service (null in builds and tests constructed without it).</summary>
    public GitHubReShadeAddonDeploymentService? BfiPresenter { get; set; }

    /// <summary>The DX add-on as RHI Linux deploys it: the add-on of the game's bitness from the release's DX zip.</summary>
    public static GitHubReShadeAddonDefinition BfiPresenterDefinition => new(
        ManagedComponentKind.BfiPresenter, BfiPresenterDisplayName, BfiPresenterReleasesApi,
        AssetName64: null, AssetName32: null, MinimumSize: 256 * 1024,
        AssetNamePattern64: @"^BFIPresenter-DX-v[0-9.]+\.zip$", AssetNamePattern32: @"^BFIPresenter-DX-v[0-9.]+\.zip$",
        DeployFileName64: "BFIPresenter.addon64", DeployFileName32: "BFIPresenter.addon32");

    // Refusals (platform messages, PT-BR in pt-BR.json; upstream's sentences where it has one).
    public const string BfiPresenterVulkanMessage =
        "This is a Vulkan game. BFI Presenter's Vulkan layer is a Windows DLL that Proton's Vulkan loader doesn't load, so it isn't offered on Linux.";
    public const string BfiPresenterDxvkHdrMessage =
        "DX9 HDR runs this game through DXVK, where BFI Presenter needs its Vulkan layer, which Proton doesn't load. Remove DX9 HDR to use the DX add-on.";
    public const string BfiPresenterDx8Message =
        "DirectX 8 games need crosire's d3d8to9 first (the game then runs as DirectX 9 with ReShade as d3d9.dll), or DXVK.";
    public const string BfiPresenterDx10Message =
        "The DX add-on covers Direct3D 12, 11 and 9 and OpenGL. DirectX 10 games aren't covered on Linux (upstream uses the Vulkan layer through DXVK).";
    public const string BfiPresenterOpenGlMessage =
        "OpenGL games need an NVIDIA graphics card (BFI Presenter shares their frames through WGL_NV_DX_interop2).";
    public const string BfiPresenterNativeMessage = "BFI Presenter is a Windows ReShade add-on and is not deployed to native Linux games.";

    /// <summary>
    /// Why BFI Presenter can't go into <paramref name="game"/> now (upstream <c>BfiRouteFor</c> for the DX route), or null.
    /// ReShade itself, its No Addons build and its version are checked by the install (ReShade is installed first when RHI
    /// manages none).
    /// </summary>
    public string? BfiPresenterRefusal(DetectedGame game)
    {
        if (GameRunners.IsNativeLinux(game)) return BfiPresenterNativeMessage;
        if (_records.Find(game, ManagedComponentKind.DxvkHdr) is not null) return BfiPresenterDxvkHdrMessage;
        return game.EffectiveGraphicsApi switch
        {
            GraphicsApi.Vulkan => BfiPresenterVulkanMessage,
            GraphicsApi.DirectX8 => BfiPresenterDx8Message,
            GraphicsApi.DirectX10 => BfiPresenterDx10Message,
            GraphicsApi.OpenGL when !_nvidiaGpu().Present => BfiPresenterOpenGlMessage,
            _ => null
        };
    }

    /// <summary>The version of RHI's BFI Presenter in the game (its record), or null when RHI didn't install it.</summary>
    public string? BfiPresenterInstalledVersion(DetectedGame game) => _records.Find(game, ManagedComponentKind.BfiPresenter)?.Version;

    /// <summary>The game's BFIPresenter.ini beside the add-on (it may not exist yet: the add-on writes it on first start), or null.</summary>
    public string? BfiPresenterIniPath(DetectedGame game)
        => _records.Find(game, ManagedComponentKind.BfiPresenter)?.Files.FirstOrDefault() is { Path: { Length: > 0 } addon }
            ? Path.Combine(Path.GetDirectoryName(addon)!, BfiPresenterIniName)
            : null;

    /// <summary>
    /// r1 S4: a game that no longer qualifies (its API now DirectX 10 or Vulkan, DX9 HDR added) is not checked: the check
    /// names the reason on this machine, so Update All and the background pass leave the game alone.
    /// </summary>
    private async Task<ManagedUpdateCheck> CheckBfiPresenterUpdateAsync(DetectedGame game, CancellationToken cancellationToken)
        => BfiPresenterRefusal(game) is { } refused
            ? new ManagedUpdateCheck(true, false, refused, BfiPresenterInstalledVersion(game), CouldNotCheck: true, LocalReason: true)
            : await BfiPresenter!.CheckUpdateAsync(game, cancellationToken).ConfigureAwait(false);

    /// <summary>r1 S4: the update is refused before its first write in a game that no longer qualifies.</summary>
    private Task<ComponentOperationResult> UpdateBfiPresenterAsync(DetectedGame game, CancellationToken cancellationToken)
        => BfiPresenterRefusal(game) is { } refused ? Task.FromResult(ComponentOperationResult.Fail(refused))
            : BfiPresenter!.UpdateAsync(game, cancellationToken);

    private Task<ComponentOperationResult> InstallBfiPresenterAsync(DetectedGame game, CancellationToken cancellationToken)
        => BfiPresenter is null ? Task.FromResult(ComponentOperationResult.Fail($"{BfiPresenterDisplayName} is not available in this build."))
            : BfiPresenterRefusal(game) is { } refused ? Task.FromResult(ComponentOperationResult.Fail(refused))
            : BfiPresenter.InstallAsync(game, cancellationToken);
}
