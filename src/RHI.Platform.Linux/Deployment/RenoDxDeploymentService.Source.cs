using System.Text.Json;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// #286, the Linux route (<see cref="RenoDxSourceSetup"/>): what RenoDX's install and removal do for the Source engine mod
/// besides the add-on. Everything is in RenoDX's own journaled operation and on its record: the second build's ReShade and
/// add-on (Garry's Mod) as recorded files, reshade.ini's <c>[GENERAL] Disable=1</c> as an owned key, and the configs RHI
/// creates (ReShade2.ini, the second build's reshade.ini) and the dxvk.conf lines in <see cref="SourceSetupMetadataKey"/>.
/// </summary>
public sealed partial class RenoDxDeploymentService
{
    internal const string SourceDisableMetadataKey = "RenoDX.Source.Disable";
    internal const string SourceSetupMetadataKey = "RenoDX.Source.Setup";
    /// <summary>Sol r2 S7 / r3 S11: "1" while the <c>-insecure</c> in the game's launch options is the one RHI added, "pending"
    /// while RHI is adding it (<see cref="LinuxManagedComponentService.SourceLaunchArgState"/>).</summary>
    internal const string SourceLaunchArgMetadataKey = "RenoDX.Source.LaunchArgAdded";

    /// <summary>
    /// ReShade's DLL for the other build of a Source game (Garry's Mod): the staged ReShade of that bitness (AppComposition:
    /// ReShade's own staging). Null = not wired; such a game is then refused before any download.
    /// </summary>
    public Func<PeArchitecture, CancellationToken, Task<string>>? SourceReShadeDll { get; set; }

    /// <summary>What the Source setup keeps on RenoDX's record (besides the second build's recorded files).</summary>
    internal sealed record SourceSetupState
    {
        /// <summary>dxvk.conf in the game's main folder, and whether RHI created it.</summary>
        public string? DxvkConf { get; init; }
        public bool DxvkConfCreated { get; init; }
        /// <summary>Each deferSurfaceCreation key's line from before RHI's (null = there was none).</summary>
        public Dictionary<string, string?> DxvkConfPrevious { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>The configs RHI created (ReShade2.ini, the second build's reshade.ini / ReShade2.ini): removal deletes them, as upstream.</summary>
        public List<string> Created { get; init; } = [];
        /// <summary>Sol r2 S8: the SHA-256 RHI wrote to each created config; one that differs now is the user's (removal keeps it).</summary>
        public Dictionary<string, string> CreatedSha256 { get; init; } = new(StringComparer.Ordinal);
    }

    internal static SourceSetupState? ReadSourceSetup(LinuxDeploymentRecord? record)
    {
        if (record?.Metadata.GetValueOrDefault(SourceSetupMetadataKey) is not { Length: > 0 } json) return null;
        try { return JsonSerializer.Deserialize<SourceSetupState>(json); }
        catch (JsonException) { return null; }
    }

    /// <summary>A second folder for the game's other build (Garry's Mod's 32-bit bin beside its 64-bit bin/win64).</summary>
    internal sealed record SourceSecondInstall(string Dir, PeArchitecture Architecture)
    {
        public string AddonName => Architecture == PeArchitecture.X64 ? RenoDxSourceEngine.AddonName64 : RenoDxSourceEngine.AddonName32;
        public string AddonUrl => Architecture == PeArchitecture.X64 ? RenoDxSourceEngine.AddonUrl64 : RenoDxSourceEngine.AddonUrl32;
    }

    /// <summary>
    /// Why the Source mod cannot go in now, before anything is downloaded: no DXVK in the runner, DX9 HDR on the game's
    /// d3d9.dll, RHI's ReShade not the game's d3d9.dll, or no reshade.ini. Null = go on.
    /// </summary>
    private string? SourceRefusal(DetectedGame game)
    {
        if (RenoDxSourceSetup.DxvkRefusal(game) is { } dxvk) return dxvk;
        if (_records.Find(game, ManagedComponentKind.DxvkHdr) is not null) return RenoDxSourceSetup.DxvkHdrMessage;
        var reShade = _records.Find(game, ManagedComponentKind.ReShade);
        var payload = ReShadeVulkanLayer.IsLayerRecord(reShade) ? null : ProxyPayloadLocator.ReShadePayload(reShade);
        var d3d9 = Path.Combine(game.BinaryDirectory!, RenoDxSourceSetup.ReShadeDll);
        if (payload is null || !PathsEqual(payload.Path, d3d9))
            return RenoDxSourceSetup.NeedsReShadeAsD3d9Prefix
                   + (ReShadeVulkanLayer.IsLayerRecord(reShade) ? "Vulkan layer" : payload is null ? "-" : Path.GetFileName(payload.Path));
        return RenoDxIniOverrideManager.ResolveIniPath(game.BinaryDirectory!) is null ? RenoDxSourceSetup.NoReShadeIniMessage : null;
    }

    /// <summary>
    /// Upstream's second targets (<see cref="RenoDxSourceEngine.DetectTargets"/>): the folders of the game's other build,
    /// with their refusal (a file RHI did not place where one of them goes, or no DXVK for that build).
    /// </summary>
    private (IReadOnlyList<SourceSecondInstall> Installs, string? Refusal) PlanSourceSecond(DetectedGame game, PeArchitecture architecture,
        LinuxDeploymentRecord? existing)
    {
        var main = Path.GetFullPath(game.BinaryDirectory!);
        var previous = ReadSourceSetup(existing);
        var installs = RenoDxSourceEngine.DetectTargets(game.InstallPath)
            .Where(target => (target.Is64Bit ? PeArchitecture.X64 : PeArchitecture.X86) != architecture && !PathsEqual(target.Dir, main))
            .Select(target => new SourceSecondInstall(target.Dir, target.Is64Bit ? PeArchitecture.X64 : PeArchitecture.X86))
            .ToList();
        foreach (var install in installs)
        {
            if (RenoDxSourceSetup.PrefixD3d9(game, install.Architecture) is not { } d3d9 || !RenoDxSourceSetup.LooksLikeDxvk(d3d9))
                return ([], RenoDxSourceSetup.NoDxvkMessage);
            foreach (var name in new[] { RenoDxSourceSetup.ReShadeDll, install.AddonName, "reshade.ini", RenoDxSourceSetup.SecondRuntimeIni })
            {
                if (ReShadeDeploymentService.FindFileCaseInsensitive(install.Dir, name) is not { } there) continue;
                var ours = existing?.Files.Any(file => PathsEqual(file.Path, there)) == true
                           || previous?.Created.Any(path => PathsEqual(path, there)) == true;
                if (!ours) return ([], RenoDxSourceSetup.SecondFolderTakenPrefix + there);
            }
        }
        return (installs, null);
    }

    /// <summary>The second builds' ReShade and add-on, downloaded before the write gate (throws on a failure).</summary>
    private async Task<IReadOnlyList<(SourceSecondInstall Install, string ReShade, string Addon)>> StageSourceSecondAsync(
        IReadOnlyList<SourceSecondInstall> installs, CancellationToken cancellationToken)
    {
        var staged = new List<(SourceSecondInstall, string, string)>();
        foreach (var install in installs)
        {
            if (SourceReShadeDll is null) throw new InvalidOperationException("ReShade for the game's other build is not available.");
            var reShade = await SourceReShadeDll(install.Architecture, cancellationToken).ConfigureAwait(false);
            var (addon, _) = await DownloadAsync(install.AddonUrl, install.AddonName, cancellationToken).ConfigureAwait(false);
            staged.Add((install, reShade, addon));
        }
        return staged;
    }

    /// <summary>
    /// The configs, inside the install's operation, after the add-on and the recorded files are placed: reshade.ini's
    /// <c>Disable=1</c> (an owned key), ReShade2.ini, dxvk.conf in the main folder, and each second build's configs.
    /// Returns the Disable state and the setup state for the record.
    /// </summary>
    private static async Task<(RenoDxIniOverrideState? Disable, SourceSetupState Setup)> ApplySourceSetupAsync(DeploymentScope scope,
        DetectedGame game, LinuxDeploymentRecord? existing, IReadOnlyList<SourceSecondInstall> seconds)
    {
        var previous = ReadSourceSetup(existing);
        var created = new List<string>(previous?.Created.Where(File.Exists) ?? []);
        var createdSha = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in created)
            if (previous!.CreatedSha256.TryGetValue(path, out var sha)) createdSha[path] = sha;
        var main = game.BinaryDirectory!;
        var disable = RenoDxIniOverrideManager.ApplySourceDisable(main,
            RenoDxIniOverrideManager.Deserialize(existing?.Metadata.GetValueOrDefault(SourceDisableMetadataKey)), game.InstallPath);
        var mainIni = RenoDxIniOverrideManager.ResolveIniPath(main)!;
        var mainText = await File.ReadAllTextAsync(mainIni).ConfigureAwait(false);
        await CreateConfigAsync(scope, Path.Combine(main, RenoDxSourceSetup.SecondRuntimeIni), RenoDxSourceSetup.SecondRuntimeText(mainText), created, createdSha).ConfigureAwait(false);

        foreach (var second in seconds)
        {
            var rel = Path.GetRelativePath(second.Dir, main);
            var ini = RenoDxSourceSetup.ShareShaderPaths(RenoDxSourceSetup.WithFirstRuntimeOff(mainText), rel);
            await CreateConfigAsync(scope, Path.Combine(second.Dir, "reshade.ini"), ini, created, createdSha).ConfigureAwait(false);
            await CreateConfigAsync(scope, Path.Combine(second.Dir, RenoDxSourceSetup.SecondRuntimeIni), RenoDxSourceSetup.SecondRuntimeText(ini), created, createdSha).ConfigureAwait(false);
        }

        // dxvk.conf beside the game's executable, where DXVK reads it (upstream: the main folder).
        var root = Path.GetDirectoryName(game.ExecutablePath) ?? game.InstallPath;
        var conf = previous?.DxvkConf ?? ReShadeDeploymentService.FindFileCaseInsensitive(root, RenoDxSourceSetup.DxvkConfName)
                   ?? Path.Combine(root, RenoDxSourceSetup.DxvkConfName);
        var confExisted = File.Exists(conf);
        var before = new Dictionary<string, string?>(previous?.DxvkConfPrevious ?? [], StringComparer.OrdinalIgnoreCase);
        var current = confExisted ? await File.ReadAllTextAsync(conf).ConfigureAwait(false) : null;
        var written = RenoDxSourceSetup.WithDxvkConf(current, before);
        if (written != current) await RecordedFileSteps.WriteUserTextAsync(scope, conf, written).ConfigureAwait(false);
        return (disable, new SourceSetupState
        {
            DxvkConf = conf,
            DxvkConfCreated = previous?.DxvkConfCreated ?? !confExisted,
            DxvkConfPrevious = before,
            Created = created,
            CreatedSha256 = createdSha,
        });
    }

    // A config RHI creates when it is not there (one there is kept, as upstream: the user's or RHI's earlier one).
    private static async Task CreateConfigAsync(DeploymentScope scope, string path, string text, List<string> created, Dictionary<string, string> createdSha)
    {
        if (ReShadeDeploymentService.FindFileCaseInsensitive(Path.GetDirectoryName(path)!, Path.GetFileName(path)) is not null) return;
        await RecordedFileSteps.WriteUserTextAsync(scope, path, text).ConfigureAwait(false);
        created.Add(path);
        createdSha[path] = FileHash.Sha256HexOf(RenoDxSourceSetup.Utf8(text));
    }

    /// <summary>The configs and lines the Source setup takes back on removal (inside the removal's operation).</summary>
    private static async Task RemoveSourceSetupAsync(DeploymentScope scope, LinuxDeploymentRecord record, string? gameRoot)
    {
        RenoDxIniOverrideManager.CleanupSourceDisable(SourceDisableState(record), gameRoot, ReadOnlyUserFile.WriteKeepingLock);
        if (ReadSourceSetup(record) is not { } setup) return;
        // Sol r2 S8 (the AllowUserChanges rule): a config the user changed since RHI wrote it stays.
        foreach (var path in setup.Created.Where(File.Exists))
            if (setup.CreatedSha256.TryGetValue(path, out var written) && !await RecordedFileSteps.ChangedSinceAsync(path, written))
                await scope.DeleteAsync(path, CancellationToken.None).ConfigureAwait(false);
        if (setup.DxvkConf is { } conf && File.Exists(conf))
        {
            var left = RenoDxSourceSetup.WithoutDxvkConf(await File.ReadAllTextAsync(conf).ConfigureAwait(false), setup.DxvkConfPrevious);
            if (left is null && setup.DxvkConfCreated) await scope.DeleteAsync(conf, CancellationToken.None).ConfigureAwait(false);
            else if (left is not null && left != await File.ReadAllTextAsync(conf).ConfigureAwait(false))
                await RecordedFileSteps.WriteUserTextAsync(scope, conf, left).ConfigureAwait(false);
            else if (left is null) await RecordedFileSteps.WriteUserTextAsync(scope, conf, "").ConfigureAwait(false);
        }
    }

    /// <summary>The ReShade.ini whose Disable=1 removal takes out (for the removal's tracking and its link check).</summary>
    private static RenoDxIniOverrideState? SourceDisableState(LinuxDeploymentRecord record)
        => RenoDxIniOverrideManager.Deserialize(record.Metadata.GetValueOrDefault(SourceDisableMetadataKey));
}
