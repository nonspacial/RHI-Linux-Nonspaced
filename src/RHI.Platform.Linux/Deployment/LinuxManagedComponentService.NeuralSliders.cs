using RHI.Core.Models;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Deployment;

// w15/nr-optiscaler (#369, upstream 2.9.6.6 0469eed7 NeuralSlidersService): DLSS 5 Neural Sliders (speedlemur), one ReShade
// add-on (renodx-dlss5sliders.addon64) beside ReShade, on or off for every 64-bit Neural Rendering method once one is
// installed; Update All and the update check keep it current; removing or switching the method takes it out first. And the
// Neural Rendering section's method (upstream 2.9.6.4 c988a673 / dd763b40): GITC Uplift by default, the retired DX11 Bridge
// never offered for a new install.
public sealed partial class LinuxManagedComponentService
{
    public const string NeuralSlidersDisplayName = "DLSS 5 Neural Sliders";
    public const string NeuralSlidersAddonFileName = "renodx-dlss5sliders.addon64";
    public const string NeuralSlidersReleasesPage = "https://github.com/speedlemur/dlss5-neural-sliders";
    /// <summary>Upstream reads <c>releases/latest</c>; the release list (newest first) is the form RHI Linux's add-on resolver reads.</summary>
    public const string NeuralSlidersReleasesApi = "https://api.github.com/repos/speedlemur/dlss5-neural-sliders/releases?per_page=1";

    /// <summary>Upstream's greyed reason while no method is installed (upstream's own text).</summary>
    public const string NeuralSlidersNeedsMethodMessage = "Install a Neural Rendering method first to enable DLSS 5 Neural Sliders.";
    /// <summary>Upstream's greyed reason on a 32-bit game (upstream's own text).</summary>
    public const string NeuralSlidersNeeds64BitMessage = "Needs a 64-bit game.";
    /// <summary>The removal before a method's removal failed (PT-BR presentation pair); the reason follows.</summary>
    public const string NeuralSlidersRemoveFirstFailedPrefix =
        "DLSS 5 Neural Sliders could not be removed first, so the Neural Rendering method was left as it is: ";
    /// <summary>The service is not wired (a test or build without it; PT-BR presentation pair).</summary>
    public const string NeuralSlidersUnavailableMessage = "DLSS 5 Neural Sliders is not available in this build.";

    /// <summary>The retired method's install (PT-BR presentation pair; upstream 2.9.6.4 dd763b40's wording).</summary>
    public const string BridgeRetiredMessage =
        "DLSS5 Tool + DX11 Bridge is no longer offered: GITC Uplift does the same in DirectX 11 and Vulkan games with DLSS. Games that already have the Bridge can still remove it.";

    /// <summary>The Neural Rendering methods Neural Sliders works with (upstream: every 64-bit method RHI manages).</summary>
    public static readonly IReadOnlyList<ManagedComponentKind> NeuralRenderingMethodKinds =
    [
        ManagedComponentKind.GitcUplift, ManagedComponentKind.ShortFuse, ManagedComponentKind.Dlss5Tool,
        ManagedComponentKind.Dlss5Feeder, ManagedComponentKind.Dlss5Dx11Bridge,
    ];

    /// <summary>The methods a game can pick (upstream's Method list, GITC Uplift first; the DX11 Bridge only where installed).</summary>
    public static readonly IReadOnlyList<ManagedComponentKind> OfferedNeuralRenderingMethods =
    [
        ManagedComponentKind.GitcUplift, ManagedComponentKind.ShortFuse, ManagedComponentKind.Dlss5Tool, ManagedComponentKind.Dlss5Feeder,
    ];

    /// <summary>The add-on service (null in builds and tests constructed without it).</summary>
    public GitHubReShadeAddonDeploymentService? NeuralSliders
    {
        get => _neuralSliders;
        set
        {
            _neuralSliders = value;
            if (value is not null) value.ReShadeFound = NeuralSlidersReShadeFound; // r1 S1: the .asi and the Vulkan layer too
        }
    }
    private GitHubReShadeAddonDeploymentService? _neuralSliders;

    /// <summary>ReShade is not in the game in a form Neural Sliders loads beside (PT-BR presentation pair).</summary>
    public const string NeuralSlidersNeedsReShadeMessage = "DLSS 5 Neural Sliders is a ReShade add-on: install ReShade (with add-on support) first.";

    /// <summary>
    /// r1 S1: ReShade is in <paramref name="game"/> as an add-on host: a ReShade DLL under one of its names, a ReShade
    /// <c>ReShade64.asi</c> / <c>ReShade32.asi</c> (Load ReShade as ASI, ShortFuse's auto-config) or RHI's Vulkan layer, whose
    /// ReShade.ini (and so its add-on folder) is beside the game. Files are told apart by ReShade's signature.
    /// </summary>
    public bool NeuralSlidersReShadeFound(DetectedGame game)
    {
        if (string.IsNullOrWhiteSpace(game.BinaryDirectory) || !Directory.Exists(game.BinaryDirectory)) return false;
        if (GitHubReShadeAddonDeploymentService.HasReShade(game.BinaryDirectory)) return true;
        foreach (var asi in new[] { ProxyDllNames.AsiName(false), ProxyDllNames.AsiName(true) })
            if (ReShadeDeploymentService.FindFileCaseInsensitive(game.BinaryDirectory, asi) is { } path && BinarySignatureInspector.LooksLikeReShade(path))
                return true;
        return ReShadeVulkanLayer.IsLayerRecord(_records.Find(game, ManagedComponentKind.ReShade));
    }

    /// <summary>The Neural Sliders add-on as RHI Linux deploys it (a GitHub ReShade add-on, 64-bit only).</summary>
    public static GitHubReShadeAddonDefinition NeuralSlidersDefinition => new(
        ManagedComponentKind.NeuralSliders, NeuralSlidersDisplayName, NeuralSlidersReleasesApi,
        AssetName64: NeuralSlidersAddonFileName, AssetName32: null, MinimumSize: 16 * 1024,
        DeployFileName64: NeuralSlidersAddonFileName);

    /// <summary>The Neural Rendering method RHI installed on <paramref name="game"/> (the Bridge with its DLSS5 Tool counts as the Bridge), or null.</summary>
    public ManagedComponentKind? InstalledNeuralRenderingMethod(DetectedGame game)
        => _records.Find(game, ManagedComponentKind.Dlss5Dx11Bridge) is not null ? ManagedComponentKind.Dlss5Dx11Bridge
            : NeuralRenderingMethodKinds.Cast<ManagedComponentKind?>().FirstOrDefault(kind => _records.Find(game, kind!.Value) is not null);

    /// <summary>
    /// The method the Neural Rendering section shows for <paramref name="game"/> (upstream's <c>effectiveMethod</c>): the one
    /// picked for the game, else the one installed, else GITC Uplift (upstream 2.9.6.4: the default for every game). A saved
    /// DX11 Bridge with no Bridge installed is no longer offered and falls back the same way.
    /// </summary>
    public ManagedComponentKind SelectedNeuralRenderingMethod(DetectedGame game)
    {
        var installed = InstalledNeuralRenderingMethod(game);
        var stored = _neuralVersionPins.GetNeuralRenderingMethod(game);
        if (stored == ManagedComponentKind.Dlss5Dx11Bridge && installed != ManagedComponentKind.Dlss5Dx11Bridge) stored = null;
        return stored ?? installed ?? ManagedComponentKind.GitcUplift;
    }

    /// <summary>Saves the method picked for <paramref name="game"/> (a method card's Select). The Bridge is accepted only where installed.</summary>
    public void SetSelectedNeuralRenderingMethod(DetectedGame game, ManagedComponentKind method)
    {
        if (!OfferedNeuralRenderingMethods.Contains(method)
            && !(method == ManagedComponentKind.Dlss5Dx11Bridge && InstalledNeuralRenderingMethod(game) == ManagedComponentKind.Dlss5Dx11Bridge))
            throw new ArgumentOutOfRangeException(nameof(method), method, "Not a Neural Rendering method the game can pick.");
        _neuralVersionPins.SetNeuralRenderingMethod(game, method);
    }

    /// <summary>The methods <paramref name="game"/>'s section lists: upstream's four, then the DX11 Bridge while it is installed.</summary>
    public IReadOnlyList<ManagedComponentKind> NeuralRenderingMethodsFor(DetectedGame game)
        => InstalledNeuralRenderingMethod(game) == ManagedComponentKind.Dlss5Dx11Bridge
            ? [.. OfferedNeuralRenderingMethods, ManagedComponentKind.Dlss5Dx11Bridge]
            : OfferedNeuralRenderingMethods;

    /// <summary>Whether RHI's Neural Sliders is installed on <paramref name="game"/>.</summary>
    public bool NeuralSlidersInstalled(DetectedGame game) => _records.Find(game, ManagedComponentKind.NeuralSliders) is not null;

    /// <summary>Why Neural Sliders cannot be turned on for <paramref name="game"/> now (upstream's greyed reasons), or null.</summary>
    public string? NeuralSlidersRefusal(DetectedGame game)
    {
        if (NeuralSliders is null) return NeuralSlidersUnavailableMessage;
        if (GameArchitecture.Of(game) == PeArchitecture.X86) return NeuralSlidersNeeds64BitMessage;
        if (InstalledNeuralRenderingMethod(game) is null) return NeuralSlidersNeedsMethodMessage;
        // r1 S1: RHI's No Addons ReShade can't load it; without ReShade in any form it has nothing to load into.
        if (ReShadeDeploymentService.LacksAddonSupport(_records.Find(game, ManagedComponentKind.ReShade)))
            return ReShadeDeploymentService.NoAddonsBlocksAddonPrefix + NeuralSlidersDisplayName;
        return NeuralSlidersReShadeFound(game) ? null : NeuralSlidersNeedsReShadeMessage;
    }

    /// <summary>
    /// Turns DLSS 5 Neural Sliders on (installs the newest release beside ReShade) or off (removes RHI's copy) for
    /// <paramref name="game"/>. On is refused while the game is 32-bit or has no Neural Rendering method.
    /// </summary>
    public Task<ComponentOperationResult> SetNeuralSlidersAsync(DetectedGame game, bool on, CancellationToken cancellationToken = default)
    {
        if (PatchTargetGuard(game) is { } guard) return Task.FromResult(guard);
        if (NeuralSliders is not { } sliders) return Task.FromResult(ComponentOperationResult.Fail(NeuralSlidersUnavailableMessage));
        if (!on)
            return NeuralSlidersInstalled(game)
                ? Track(game, ManagedComponentKind.NeuralSliders, ComponentUpdateAction.Remove, () => sliders.RemoveAsync(game, cancellationToken))
                : Task.FromResult(ComponentOperationResult.Ok(NeuralSlidersDisplayName + ": " + NeuralSlidersOffMessage));
        if (NeuralSlidersRefusal(game) is { } refused) return Task.FromResult(ComponentOperationResult.Fail(refused));
        return Track(game, ManagedComponentKind.NeuralSliders, ComponentUpdateAction.Install, () => sliders.InstallAsync(game, cancellationToken));
    }

    /// <summary>r1 R5 test seam: Neural Sliders' removal step (null = the add-on service's removal).</summary>
    internal Func<DetectedGame, CancellationToken, Task<ComponentOperationResult>>? RemoveNeuralSlidersForTesting { get; set; }

    /// <summary>"Off" when nothing was installed (PT-BR presentation pair).</summary>
    public const string NeuralSlidersOffMessage = "not installed, nothing to remove.";

    /// <summary>
    /// Upstream's method removal takes Neural Sliders out first (<c>NeuralSlidersService.Uninstall</c>): before
    /// <paramref name="method"/> is removed or replaced, RHI's Neural Sliders goes; null when that is done or there was none.
    /// </summary>
    private async Task<ComponentOperationResult?> RemoveNeuralSlidersBeforeMethodAsync(DetectedGame game, ManagedComponentKind method, CancellationToken cancellationToken)
    {
        if (!NeuralRenderingMethodKinds.Contains(method) || !NeuralSlidersInstalled(game) || NeuralSliders is not { } sliders) return null;
        var removed = RemoveNeuralSlidersForTesting is { } step
            ? await step(game, cancellationToken).ConfigureAwait(false)
            : await sliders.RemoveAsync(game, cancellationToken).ConfigureAwait(false);
        // r1 R5: judged by its record, once: a removal that says it worked but left the record refuses the method's removal.
        if (!NeuralSlidersInstalled(game)) return null;
        return ComponentOperationResult.Fail(NeuralSlidersRemoveFirstFailedPrefix + (removed.Success ? NeuralSlidersRecordStayedMessage : removed.Message));
    }

    /// <summary>r1 R5: Neural Sliders' removal reported success but its record is still there (PT-BR presentation pair).</summary>
    public const string NeuralSlidersRecordStayedMessage = "its removal finished but RHI still has it recorded for this game; remove DLSS 5 Neural Sliders first, then try again.";

    /// <summary>r1 R7: before a method switch removes the installed method, Neural Sliders goes first (once).</summary>
    private Task<ComponentOperationResult?> RemoveNeuralSlidersBeforeSwitchAsync(DetectedGame game, IEnumerable<ManagedComponentKind> conflicts, CancellationToken cancellationToken)
        => conflicts.Cast<ManagedComponentKind?>().FirstOrDefault(conflict => _records.Find(game, conflict!.Value) is not null) is { } installed
            ? RemoveNeuralSlidersBeforeMethodAsync(game, installed, cancellationToken)
            : Task.FromResult<ComponentOperationResult?>(null);
}
