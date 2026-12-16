using RHI.Core.Models;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Deployment;

/// <summary>w15/experimental (#367): the Experimental section's components, through the same guards and history as every component.</summary>
public sealed partial class LinuxManagedComponentService
{
    private UrtiDeploymentService? _urti;

    /// <summary>URTI (AppComposition); null in builds and tests constructed without it. It reads the card RHI reads (C5).</summary>
    public UrtiDeploymentService? Urti
    {
        get => _urti;
        set
        {
            _urti = value;
            if (value is not null) value.Gpu = () => _nvidiaGpu();
        }
    }

    /// <summary>CRCGI (AppComposition); null in builds and tests constructed without it.</summary>
    public CrcgiDeploymentService? Crcgi { get; set; }

    /// <summary>
    /// One guard for the ⚙ writes (round 1, review C7): the patch-target guard, then the service (refused as "not installed"
    /// when the build has none), then the write.
    /// </summary>
    private Task<ComponentOperationResult> Experimental<T>(DetectedGame game, T? service, string name, Func<T, Task<ComponentOperationResult>> write) where T : class
        => PatchTargetGuard(game) is { } guard ? Task.FromResult(guard)
            : service is null ? Task.FromResult(ComponentOperationResult.Fail(name + ExperimentalAddonDeploymentService.NotInstalledTail))
            : write(service);

    /// <summary>The ⚙'s urti.ini keys (one journaled write; not an update: no history entry).</summary>
    public Task<ComponentOperationResult> SetUrtiSettingsAsync(DetectedGame game, IReadOnlyList<(string Key, string? Value)> values, CancellationToken cancellationToken = default)
        => Experimental(game, Urti, UrtiDeploymentService.Name, urti => urti.SetSettingsAsync(game, values, cancellationToken));

    /// <summary>The ⚙'s CRCGI preset values (one journaled write of the game's preset).</summary>
    public Task<ComponentOperationResult> EditCrcgiPresetAsync(DetectedGame game, Func<string?, string> edit, CancellationToken cancellationToken = default)
        => Experimental(game, Crcgi, CrcgiDeploymentService.Name, crcgi => crcgi.EditPresetAsync(game, edit, cancellationToken));

    /// <summary>The ⚙'s Build: the other build's files swapped in place, logged in the update history.</summary>
    public Task<ComponentOperationResult> SetCrcgiBuildAsync(DetectedGame game, CrcgiChoice choice, CancellationToken cancellationToken = default)
        => Experimental(game, Crcgi, CrcgiDeploymentService.Name,
            crcgi => Track(game, ManagedComponentKind.Crcgi, ComponentUpdateAction.Update, () => crcgi.SetBuildAsync(game, choice, cancellationToken)));
}

public sealed partial class LinuxManagedComponentService
{
    /// <summary>The rows' notes before install (upstream's tooltips: what it does, what it needs).</summary>
    public const string UrtiAvailableNote = "URTI by Skynizz adds ray-traced reflections to DirectX 12 games that don't have them: puddles, wet streets, windows and polished floors. Needs a 64-bit DirectX 12 game, ReShade 6.8 or newer with add-on support and a ray tracing card (NVIDIA RTX 20 or newer, AMD RX 6000 or newer). Only tested in Red Dead Redemption 2 so far, and it doesn't draw while HSF is in the same game. Single player only.";
    public const string CrcgiAvailableNote = "CRCGI by FlibbertigibbetLollygagger adds global illumination: light bouncing off lit surfaces onto everything around them, and soft contact shadows. RHI picks the compute build for 64-bit DirectX 11, 12 and Vulkan games and the pixel shader build for the others (Build in its ⚙). Single player only.";
    public const string ExperimentalExternalNote = "In this game's add-on folder, but not installed by RHI: RHI leaves it as it is.";

    /// <summary>
    /// #367: the Experimental rows. RHI's record makes a row Installed (CRCGI's pixel build has no add-on on disk); a game where
    /// one cannot go says why and greys Install out; FrameWarp is listed with why it doesn't run under Proton yet.
    /// </summary>
    private void DecorateExperimentalRows(DetectedGame game, IReadOnlyList<ManagedComponent> components, IReadOnlyList<LinuxDeploymentRecord> snapshot)
    {
        foreach (var component in components)
        {
            if (component.Kind is not (ManagedComponentKind.Urti or ManagedComponentKind.Crcgi or ManagedComponentKind.FrameWarp)) continue;
            if (component.Availability == ComponentAvailability.Unsupported) continue; // native Linux: the probe's note
            if (component.Kind == ManagedComponentKind.FrameWarp)
            {
                component.ActionAllowed = false;
                component.Note = FrameWarpSupport.NotOnProtonMessage;
                continue;
            }
            if (!game.HasConfirmedPatchTarget)
            {
                component.ActionAllowed = false;
                continue; // the row decorator's patch-target note stays
            }
            var record = snapshot.FirstOrDefault(r => r.Component == component.Kind);
            ExperimentalAddonDeploymentService? service = component.Kind == ManagedComponentKind.Urti ? Urti : Crcgi;
            component.ManagedByRhi = record is not null;
            if (record is not null)
            {
                component.Availability = ComponentAvailability.Installed;
                component.InstalledVersion = record.Version;
                component.ActionAllowed = true;
                component.Note = component.Kind == ManagedComponentKind.Crcgi && Crcgi?.BuildOf(game) is { } build
                    ? CrcgiDeploymentService.BuildNote(build) : null;
                continue;
            }
            if (component.Availability == ComponentAvailability.Installed)
            {
                component.ActionAllowed = false;
                component.Note = ExperimentalExternalNote;
                continue;
            }
            if (service is null)
            {
                component.ActionAllowed = false;
                continue;
            }
            var refusal = service.IneligibleReason(game);
            component.ActionAllowed = refusal is null;
            component.Note = refusal ?? (component.Kind == ManagedComponentKind.Urti ? UrtiAvailableNote : CrcgiAvailableNote);
        }
    }
}
