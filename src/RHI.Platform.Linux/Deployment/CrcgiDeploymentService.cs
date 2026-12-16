using System.Text.RegularExpressions;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// w15/experimental (#367): CRCGI v3 (FlibbertigibbetLollygagger/CRCGI-Compensated-Radiance-Cascade-SSGI, upstream 2.9.6.9
/// <c>CrcgiService</c>), screen-space global illumination for ReShade in two builds that share the effect's name, technique
/// and preset section, so only one goes in:
/// <list type="bullet">
/// <item><b>Compute</b>: the Compute Offload add-on (<c>CRCGI_v3_Compute.addon64</c>, 64-bit only) in ReShade's add-on
/// folder, and <c>CRCGI_v3.fx</c>, its <c>.hlsl</c> and <c>.compute.ini</c> in RHI's CRCGI shader tree (the add-on finds its
/// manifest in ReShade's effect search paths). DirectX 11, 12 and Vulkan.</item>
/// <item><b>Pixel</b>: <c>CRCGI_v3_PixelShader.fx</c> as <c>CRCGI_v3.fx</c> (the README's name), no add-on.</item>
/// </list>
/// The choice (Auto, Compute, Pixel) is the record's; Auto picks Compute for 64-bit DirectX 11, 12 and Vulkan games (upstream
/// also counts DXVK installs: ReShade then sees Vulkan, as it does with RHI Linux's Vulkan-layer ReShade). The technique is
/// switched on in the preset and Generic Depth is turned on.
/// </summary>
/// <summary>CRCGI's two builds (the record keeps the name, "Compute" / "Pixel").</summary>
public enum CrcgiBuild { Compute, Pixel }

/// <summary>The player's build choice for a game (the record keeps the name; Auto when none is saved).</summary>
public enum CrcgiChoice { Auto, Compute, Pixel }

public sealed class CrcgiDeploymentService : ExperimentalAddonDeploymentService
{
    public const string Name = "CRCGI";
    public const string RepositoryUrl = "https://github.com/FlibbertigibbetLollygagger/CRCGI-Compensated-Radiance-Cascade-SSGI";
    public const string ReadmeUrl = RepositoryUrl + "#readme";
    internal const string MetaChoice = "Crcgi.Choice";
    internal const string MetaBuild = "Crcgi.Build";
    internal const string MetaEffect = "Crcgi.Effect";
    private const string PixelPrefix = "pixel.";
    private const string ComputePrefix = "compute.";
    public const string DefinitionsKey = "PreprocessorDefinitions";

    // Fragments after the name (pt-BR in the language files).
    public const string NeedsArchitectureTail = " needs a detected 32-bit or 64-bit Windows game executable.";
    public const string HowToNote = " CRCGI's settings are in its ⚙ and in ReShade's overlay. Single player only.";
    public const string BuildSwitchedTail = ": the build was changed. ";
    public const string ComputeBuildNote = "Compute build (the Compute Offload add-on). Change it under Build in the ⚙.";
    public const string PixelBuildNote = "Pixel shader build (no add-on). Change it under Build in the ⚙.";

    /// <summary>The installed row's note for its build.</summary>
    public static string BuildNote(CrcgiBuild build) => build == CrcgiBuild.Compute ? ComputeBuildNote : PixelBuildNote;

    public CrcgiDeploymentService(HttpClient http, LinuxDeploymentRecordStore records, string? cacheRoot = null,
        DeploymentJournal? journal = null, IGameRunningProbe? running = null)
        : base(http, records, "crcgi", cacheRoot, journal, running)
    {
    }

    public override ManagedComponentKind Kind => ManagedComponentKind.Crcgi;
    public override string DisplayName => Name;
    public const string ReleasesApi = "https://api.github.com/repos/FlibbertigibbetLollygagger/CRCGI-Compensated-Radiance-Cascade-SSGI/releases?per_page=10";
    protected override string ReleasesApiUrl => ReleasesApi;
    protected override TrustedDownloadPolicy DownloadPolicy => DownloadSources.ExperimentalAddons;
    protected override string TreeName => "CRCGI";

    protected override bool IsAsset(string assetName)
        => assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && assetName.Contains("CRCGI", StringComparison.OrdinalIgnoreCase);

    /// <summary>Upstream <c>StagingTarget</c>: pixel effects (not the Tonemapper) and the compute build's add-on, effect, kernels and manifest.</summary>
    protected override string? StagedName(string entryFullName)
    {
        var parts = entryFullName.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null; // DONATIONS.txt and folders
        var name = parts[^1];
        if (!name.StartsWith("CRCGI", StringComparison.OrdinalIgnoreCase)) return null; // CTAO.fx and anything else
        if (parts[0].StartsWith("Pixel", StringComparison.OrdinalIgnoreCase))
            return name.EndsWith(".fx", StringComparison.OrdinalIgnoreCase) && !name.Contains("Tonemapper", StringComparison.OrdinalIgnoreCase)
                ? PixelPrefix + name : null;
        if (parts[0].StartsWith("Compute", StringComparison.OrdinalIgnoreCase))
            return name.EndsWith(".addon64", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".fx", StringComparison.OrdinalIgnoreCase)
                   || name.EndsWith(".hlsl", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".compute.ini", StringComparison.OrdinalIgnoreCase)
                ? ComputePrefix + name : null;
        return null;
    }

    private static IEnumerable<string> Staged(string directory, string prefix)
        => Directory.EnumerateFiles(directory).Select(Path.GetFileName).OfType<string>()
            .Where(n => n.StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal);

    /// <summary>The pixel effect is required; the compute build counts only when whole (add-on, effect, kernels, manifest).</summary>
    protected override void CheckPayload(string payloadDirectory)
    {
        if (!Staged(payloadDirectory, PixelPrefix).Any(n => n.EndsWith(".fx", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("The CRCGI release has no pixel shader effect");
        if (ComputeAddon(payloadDirectory) is { } addon) RequireX64(payloadDirectory, addon);
    }

    /// <summary>The compute build's add-on when the compute build is whole in the payload, else null.</summary>
    internal static string? ComputeAddon(string payloadDirectory)
    {
        var compute = Staged(payloadDirectory, ComputePrefix).ToList();
        bool Has(string ending) => compute.Any(n => n.EndsWith(ending, StringComparison.OrdinalIgnoreCase));
        return Has(".fx") && Has(".hlsl") && Has(".compute.ini")
            ? compute.FirstOrDefault(n => n.EndsWith(".addon64", StringComparison.OrdinalIgnoreCase))
            : null;
    }

    /// <summary>The name both builds share: the compute effect's ("CRCGI_v3.fx"), else the pixel file without "_PixelShader". Pure.</summary>
    internal static string SharedEffectName(string pixelFx, string? computeFx)
        => computeFx ?? Regex.Replace(pixelFx, @"_?PixelShaders?(?=\.fx$)", "", RegexOptions.IgnoreCase);

    /// <summary>The first technique an effect declares, as "Name@file.fx" (the file name when it declares none). Pure.</summary>
    internal static string TechniqueOf(string fxSource, string fxFile)
    {
        var m = Regex.Match(fxSource, @"^\s*technique\s+([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.Multiline);
        return $"{(m.Success ? m.Groups[1].Value : Path.GetFileNameWithoutExtension(fxFile))}@{fxFile}";
    }

    public override string? IneligibleReason(DetectedGame game)
    {
        if (CommonIneligibleReason(game) is { } common) return common;
        return GameArchitecture.Of(game) is PeArchitecture.X64 or PeArchitecture.X86 ? null : Name + NeedsArchitectureTail;
    }

    /// <summary>
    /// The build a choice gives this game (upstream <c>ResolveCrcgiBuild</c>): Compute only for a 64-bit game whose ReShade
    /// runs on DirectX 11, 12 or Vulkan and when the release has the compute build; otherwise Pixel.
    /// </summary>
    public CrcgiBuild ResolveBuild(DetectedGame game, CrcgiChoice choice, bool computeAvailable = true)
    {
        if (choice == CrcgiChoice.Pixel || !computeAvailable || GameArchitecture.Of(game) != PeArchitecture.X64) return CrcgiBuild.Pixel;
        if (choice == CrcgiChoice.Compute) return CrcgiBuild.Compute;
        var vulkanLayer = ReShadeVulkanLayer.IsLayerRecord(Records.Find(game, ManagedComponentKind.ReShade));
        return vulkanLayer || game.EffectiveGraphicsApi is GraphicsApi.DirectX11 or GraphicsApi.DirectX12 or GraphicsApi.Vulkan
            ? CrcgiBuild.Compute : CrcgiBuild.Pixel;
    }

    /// <summary>A choice read from a record (Auto for anything else).</summary>
    internal static CrcgiChoice ParseChoice(string? value)
        => Enum.TryParse<CrcgiChoice>(value, ignoreCase: false, out var choice) ? choice : CrcgiChoice.Auto;

    /// <summary>The game's saved choice (Auto when it has none).</summary>
    public CrcgiChoice ChoiceOf(DetectedGame game) => ParseChoice(GetRecord(game)?.Metadata.GetValueOrDefault(MetaChoice));

    /// <summary>The installed build, or null.</summary>
    public CrcgiBuild? BuildOf(DetectedGame game)
        => Enum.TryParse<CrcgiBuild>(GetRecord(game)?.Metadata.GetValueOrDefault(MetaBuild), ignoreCase: false, out var build) ? build : null;

    /// <summary>The effect's preset section ("CRCGI_v3.fx"), or null when RHI did not install CRCGI here.</summary>
    public string? EffectOf(DetectedGame game) => GetRecord(game)?.Metadata.GetValueOrDefault(MetaEffect);

    protected override IReadOnlyList<ExperimentalFile> Plan(DetectedGame game, ExperimentalPayload payload, IDictionary<string, string> metadata)
    {
        var choice = ParseChoice(metadata.TryGetValue(MetaChoice, out var saved) ? saved : null);
        var addon = ComputeAddon(payload.Directory);
        var build = ResolveBuild(game, choice, addon is not null);
        var pixelFx = Staged(payload.Directory, PixelPrefix).First(n => n.EndsWith(".fx", StringComparison.OrdinalIgnoreCase))[PixelPrefix.Length..];
        var computeFx = Staged(payload.Directory, ComputePrefix).FirstOrDefault(n => n.EndsWith(".fx", StringComparison.OrdinalIgnoreCase))?[ComputePrefix.Length..];
        var effect = SharedEffectName(pixelFx, computeFx);
        metadata[MetaChoice] = choice.ToString();
        metadata[MetaBuild] = build.ToString();
        metadata[MetaEffect] = effect;
        if (build == CrcgiBuild.Pixel) return [new(PixelPrefix + pixelFx, ExperimentalTarget.ShaderTree, effect)];
        var files = new List<ExperimentalFile> { new(addon!, ExperimentalTarget.AddonFolder, addon![ComputePrefix.Length..]) };
        foreach (var staged in Staged(payload.Directory, ComputePrefix).Where(n => !n.EndsWith(".addon64", StringComparison.OrdinalIgnoreCase)))
            files.Add(new(staged, ExperimentalTarget.ShaderTree, staged[ComputePrefix.Length..]));
        return files;
    }

    protected override string? TechniqueToken(ExperimentalPayload payload, IReadOnlyList<ExperimentalFile> files)
    {
        var effect = files.First(f => f.Name.EndsWith(".fx", StringComparison.OrdinalIgnoreCase));
        return TechniqueOf(File.ReadAllText(payload.File(effect.Staged)), effect.Name);
    }

    protected override string InstalledNote(DetectedGame game, IReadOnlyDictionary<string, string> metadata)
        => " (" + metadata.GetValueOrDefault(MetaBuild) + ")." + HowToNote;

    /// <summary>An update keeps the installed build: each recorded file takes its new copy from that build.</summary>
    protected override IReadOnlyList<(string RecordedPath, string SourcePath)> UpdateItems(LinuxDeploymentRecord record, ExperimentalPayload payload)
    {
        var build = record.Metadata.GetValueOrDefault(MetaBuild);
        var items = new List<(string, string)>();
        foreach (var file in record.Files.Where(f => !f.AllowUserChanges))
        {
            var name = Path.GetFileName(file.Path);
            var source = build == nameof(CrcgiBuild.Pixel)
                ? Staged(payload.Directory, PixelPrefix).FirstOrDefault(n => n.EndsWith(".fx", StringComparison.OrdinalIgnoreCase)) is { } fx ? payload.File(fx) : null
                : payload.File(ComputePrefix + name);
            if (source is not null && File.Exists(source)) items.Add((file.Path, source));
        }
        return items;
    }

    /// <summary>Installs with the game's build choice (Auto, Compute or Pixel).</summary>
    public Task<ComponentOperationResult> InstallAsync(DetectedGame game, CrcgiChoice choice, CancellationToken cancellationToken = default)
        => InstallAsync(game, new Dictionary<string, string> { [MetaChoice] = choice.ToString() }, cancellationToken);

    /// <summary>
    /// The ⚙'s Build, in place (round 1, Sol S2/S4): the other build's files of the newest release are fetched and checked
    /// first, then swapped in one journaled operation. The preset (and its values), Generic Depth and the search path stay.
    /// </summary>
    public async Task<ComponentOperationResult> SetBuildAsync(DetectedGame game, CrcgiChoice choice, CancellationToken cancellationToken = default)
    {
        if (GetRecord(game) is null) return ComponentOperationResult.Fail(Name + NotInstalledTail);
        if (ChoiceOf(game) == choice) return ComponentOperationResult.Ok(Name + UpToDateTail + BuildOf(game) + ".");
        var changed = await ReplaceFilesAsync(game, new Dictionary<string, string> { [MetaChoice] = choice.ToString() }, cancellationToken).ConfigureAwait(false);
        return changed.Success ? ComponentOperationResult.Ok(Name + BuildSwitchedTail + changed.Message) : changed;
    }

    // ── The effect's settings in the game's preset (upstream CrcgiPreset) ────────────────────────────────────────────

    /// <summary>The game's ReShade preset, or null (not installed, or named by a Windows drive path).</summary>
    public string? PresetPath(DetectedGame game)
        => GetRecord(game) is { } record ? record.Metadata.GetValueOrDefault(MetaPresetPath) is { Length: > 0 } known ? known : ReShadePresetFile.Resolve(record.BinaryDirectory) : null;

    /// <summary>A compile-time switch from the section's PreprocessorDefinitions, or null. Pure.</summary>
    public static string? GetDefine(string? text, string section, string name)
    {
        var defs = ReShadePresetText.GetKey(text, section, DefinitionsKey);
        if (string.IsNullOrEmpty(defs)) return null;
        foreach (var part in defs.Split(','))
        {
            var eq = part.IndexOf('=');
            if (eq > 0 && part[..eq].Trim().Equals(name, StringComparison.Ordinal)) return part[(eq + 1)..].Trim();
        }
        return null;
    }

    /// <summary>Sets (null removes) a compile-time switch, keeping the others in their order. Pure.</summary>
    public static string SetDefine(string? text, string section, string name, string? value)
    {
        var current = ReShadePresetText.GetKey(text, section, DefinitionsKey);
        var parts = (current ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var at = parts.FindIndex(p => { var eq = p.IndexOf('='); return (eq > 0 ? p[..eq] : p).Trim().Equals(name, StringComparison.Ordinal); });
        if (value is null) { if (at >= 0) parts.RemoveAt(at); }
        else if (at >= 0) parts[at] = $"{name}={value}";
        else parts.Add($"{name}={value}");
        return parts.Count == 0 && current is null ? text ?? "" : ReShadePresetText.SetKey(text, section, DefinitionsKey, string.Join(",", parts));
    }

    /// <summary>Applies an edit to the game's preset, journaled on CRCGI's record (ReShade.ini's link rule for the preset).</summary>
    public Task<ComponentOperationResult> EditPresetAsync(DetectedGame game, Func<string?, string> edit, CancellationToken cancellationToken = default)
    {
        if (GetRecord(game) is not { } record || PresetPath(game) is not { } preset)
            return Task.FromResult(ComponentOperationResult.Fail(Name + NotInstalledTail));
        var target = ReShadePresetFile.WriteTarget(preset, record.BinaryDirectory, game.InstallPath);
        return ComponentSettingsFile.WriteAsync(Journal, Records, game, Kind, Name, target, () =>
        {
            var text = ReShadePresetFile.Read(preset);
            var updated = edit(text);
            if (!string.Equals(updated, text, StringComparison.Ordinal)) ReShadePresetFile.Write(preset, updated, record.BinaryDirectory, game.InstallPath);
        }, cancellationToken);
    }
}
