using System.Globalization;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// w15/experimental (#367): URTI (Skynizz/URTI, upstream 2.9.6 <c>UrtiService</c>), ray-traced reflections (DXR 1.1 inline
/// ray queries) for 64-bit DirectX 12 games, as a ReShade add-on. Release zip <c>URTI.zip</c>:
/// <c>URTI/urti.addon64</c> and <c>URTI/urti.ini</c> (the author's Red Dead Redemption 2 profile) go in ReShade's add-on
/// folder; <c>urti.fx</c>, <c>urti_depth.fx</c> and the two ReShade headers they include go in RHI's URTI shader tree. An
/// existing urti.ini is the player's and is kept. The "URTI" technique is switched on in the preset (it is the switch that
/// draws the reflections) and Generic Depth is turned on. Linux: the newest release that has URTI.zip is used (v109,
/// 2026-12-01, holds only URTI's Unreal Engine build, a different package upstream 2.9.6.10 doesn't install).
/// </summary>
public sealed class UrtiDeploymentService : ExperimentalAddonDeploymentService
{
    public const string Name = "URTI";
    public const string RepositoryUrl = "https://github.com/Skynizz/URTI";
    public const string Addon64 = "urti.addon64";
    public const string IniName = "urti.ini";
    public const string LogName = "urti_log.txt";
    public const string Technique = "URTI@urti.fx";
    public const string AssetName = "URTI.zip";
    internal static readonly string[] Effects = ["urti.fx", "urti_depth.fx", "ReShade.fxh", "ReShadeUI.fxh"];

    // Fragments after the name (pt-BR in the language files).
    public const string Needs64BitTail = " is a 64-bit add-on: it works in 64-bit DirectX 12 games only.";
    public const string NeedsDx12Tail = " works in DirectX 12 games only. If this game runs DirectX 12, set it in the game's ⚙ › Graphics API.";
    public const string HowToNote = " F7 turns URTI on and off in the game. Single player only.";
    public const string HsfClashNote = " URTI doesn't draw its reflections while HSF is installed in the same game: remove HSF to use URTI.";
    /// <summary>Round 1 (review C5): upstream's refusal for a card without ray tracing, and the line where RHI can't read the card.</summary>
    public const string NoRayTracingPrefix = "URTI needs a graphics card with DirectX 12 ray tracing (DXR 1.1): NVIDIA RTX 20 or newer, or AMD RX 6000 or newer. This PC has ";
    public const string CardUnknownNote = " RHI can't read whether this graphics card has ray tracing (it reads NVIDIA cards only): URTI needs NVIDIA RTX 20 or newer, or AMD RX 6000 or newer.";

    /// <summary>The host's NVIDIA facts (the component service passes its own; none by default).</summary>
    public Func<RHI.Platform.Linux.Hdr.NvidiaGpuFacts> Gpu { get; set; } = static () => RHI.Platform.Linux.Hdr.NvidiaGpuFacts.None;

    /// <summary>
    /// Round 2 (Sol S8): the vendor ids of every display controller in the machine (<see cref="Hdr.NvidiaGpuProbe.DisplayVendors"/>);
    /// empty = unknown, as by default.
    /// </summary>
    public Func<IReadOnlyList<string>> DisplayVendors { get; set; } = static () => [];

    /// <summary>
    /// What URTI's install asks in the one confirmation (after VAC and the manifest's warnings): HSF in the game (URTI
    /// doesn't draw beside it), and a card RHI can't read. Empty: nothing to ask.
    /// </summary>
    public IReadOnlyList<string> ConfirmNotes(DetectedGame game)
    {
        var notes = new List<string>();
        if (Records.Find(game, ManagedComponentKind.Hsf) is not null) notes.Add(HsfClashNote.Trim());
        if (!KnownToHaveRayTracing(Gpu(), DisplayVendors())) notes.Add(CardUnknownNote.Trim());
        return notes;
    }

    public const string OldReShadeNote = " URTI needs ReShade 6.8 or newer (with add-on support): update ReShade if it doesn't start.";

    public UrtiDeploymentService(HttpClient http, LinuxDeploymentRecordStore records, string? cacheRoot = null,
        DeploymentJournal? journal = null, IGameRunningProbe? running = null)
        : base(http, records, "urti", cacheRoot, journal, running)
    {
    }

    public override ManagedComponentKind Kind => ManagedComponentKind.Urti;
    public override string DisplayName => Name;
    public const string ReleasesApi = "https://api.github.com/repos/Skynizz/URTI/releases?per_page=10";
    protected override string ReleasesApiUrl => ReleasesApi;
    protected override TrustedDownloadPolicy DownloadPolicy => DownloadSources.ExperimentalAddons;
    protected override string TreeName => "URTI";

    protected override bool IsAsset(string assetName) => assetName.Equals(AssetName, StringComparison.OrdinalIgnoreCase);

    protected override string? StagedName(string entryFullName)
    {
        var name = Path.GetFileName(entryFullName);
        return name.Equals(Addon64, StringComparison.OrdinalIgnoreCase) || name.Equals(IniName, StringComparison.OrdinalIgnoreCase)
               || Effects.Contains(name, StringComparer.OrdinalIgnoreCase)
            ? Effects.FirstOrDefault(e => e.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name.ToLowerInvariant()
            : null;
    }

    protected override void CheckPayload(string payloadDirectory)
    {
        RequireFiles(payloadDirectory, [Addon64, IniName, .. Effects]);
        RequireX64(payloadDirectory, Addon64);
    }

    /// <summary>Upstream <c>UrtiBlock</c>: a Windows 64-bit DirectX 12 game, not on the anti-cheat list.</summary>
    public override string? IneligibleReason(DetectedGame game)
    {
        if (CommonIneligibleReason(game) is { } common) return common;
        if (GameArchitecture.Of(game) != PeArchitecture.X64) return Name + Needs64BitTail;
        if (!IsDx12(game)) return Name + NeedsDx12Tail;
        return OnlyCardsWithoutRayTracing(Gpu(), DisplayVendors()) is { } card ? NoRayTracingPrefix + card + "." : null;
    }

    /// <summary>
    /// Round 1 (review C5, upstream UrtiBlock's GpuFamily.NotRtx): the NVIDIA card RHI reads (its driver's model name) when it
    /// is one without DirectX 12 ray tracing (a GTX, a Quadro before RTX); null for an RTX, or for a card RHI can't read.
    /// </summary>
    internal static string? KnownWithoutRayTracing(RHI.Platform.Linux.Hdr.NvidiaGpuFacts gpu)
        => gpu.Present && gpu.Generation == RtxGeneration.Unknown && gpu.Model is { Length: > 0 } model
           && !model.Contains("RTX", StringComparison.OrdinalIgnoreCase) ? model : null;

    /// <summary>
    /// Round 2 (Sol S8): the refusal's card, only when every display controller RHI sees is NVIDIA and the NVIDIA driver
    /// names a card without ray tracing; null when another GPU is present (it may render the game) or the PCI tree is unknown.
    /// </summary>
    internal static string? OnlyCardsWithoutRayTracing(RHI.Platform.Linux.Hdr.NvidiaGpuFacts gpu, IReadOnlyList<string> vendors)
        => vendors.Count > 0 && vendors.All(v => v.Equals(RHI.Platform.Linux.Hdr.NvidiaGpuProbe.NvidiaVendorId, StringComparison.OrdinalIgnoreCase))
            ? KnownWithoutRayTracing(gpu) : null;

    /// <summary>RHI knows the game's card has ray tracing: every display controller is NVIDIA and one is an RTX.</summary>
    internal static bool KnownToHaveRayTracing(RHI.Platform.Linux.Hdr.NvidiaGpuFacts gpu, IReadOnlyList<string> vendors)
        => gpu.Present && gpu.Generation != RtxGeneration.Unknown && vendors.Count > 0
           && vendors.All(v => v.Equals(RHI.Platform.Linux.Hdr.NvidiaGpuProbe.NvidiaVendorId, StringComparison.OrdinalIgnoreCase));

    /// <summary>The game runs DirectX 12 as far as RHI knows (its Graphics API override, else the detected APIs).</summary>
    public static bool IsDx12(DetectedGame game)
        => game.EffectiveGraphicsApi == GraphicsApi.DirectX12 || game.EffectiveGraphicsApis.Contains(GraphicsApi.DirectX12);

    protected override IReadOnlyList<ExperimentalFile> Plan(DetectedGame game, ExperimentalPayload payload, IDictionary<string, string> metadata)
        => [
            new(Addon64, ExperimentalTarget.AddonFolder, Addon64),
            new(IniName, ExperimentalTarget.AddonFolder, IniName, Settings: true),
            .. Effects.Select(effect => new ExperimentalFile(effect, ExperimentalTarget.ShaderTree, effect))
        ];

    protected override string? TechniqueToken(ExperimentalPayload payload, IReadOnlyList<ExperimentalFile> files) => Technique;

    protected override string InstalledNote(DetectedGame game, IReadOnlyDictionary<string, string> metadata)
        => HowToNote // HSF and an unknown card were asked before the install (ConfirmNotes), not repeated here
           + (IsOlderThan68(Records.Find(game, ManagedComponentKind.ReShade)?.Version) ? OldReShadeNote : "");

    /// <summary>A ReShade version below 6.8 (URTI's minimum); false when the version is unknown.</summary>
    internal static bool IsOlderThan68(string? version)
        => !string.IsNullOrWhiteSpace(version)
           && Version.TryParse(new string(version.TakeWhile(c => char.IsDigit(c) || c == '.').ToArray()).TrimEnd('.'), out var v)
           && v < new Version(6, 8);

    /// <summary>URTI's log goes with it (upstream).</summary>
    protected override IEnumerable<string> ExtraFilesToDelete(LinuxDeploymentRecord record)
        => record.Files.Where(f => Path.GetFileName(f.Path).Equals(Addon64, StringComparison.OrdinalIgnoreCase))
            .Select(f => Path.Combine(Path.GetDirectoryName(f.Path)!, LogName));

    // ── urti.ini (key=value lines, no sections; upstream UrtiService.GetValueFromText / SetValueInText) ───────────────

    /// <summary>The game's urti.ini (beside the add-on RHI placed), or null when RHI did not install URTI here.</summary>
    public string? IniPath(DetectedGame game)
        => GetRecord(game)?.Files.FirstOrDefault(f => Path.GetFileName(f.Path).Equals(Addon64, StringComparison.OrdinalIgnoreCase)) is { } addon
            ? Path.Combine(Path.GetDirectoryName(addon.Path)!, IniName)
            : null;

    /// <summary>The value of the first <c>key=</c> line (as URTI reads it), or null when absent.</summary>
    public static string? GetValue(string text, string key)
    {
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r', ' ', '\t');
            if (line.StartsWith(key + "=", StringComparison.Ordinal)) return line[(key.Length + 1)..];
        }
        return null;
    }

    /// <summary>
    /// <paramref name="key"/> set to <paramref name="value"/>: the first line replaced (later duplicates removed) or one added
    /// at the end; null removes the key (URTI uses its default). Line endings and every other line are kept.
    /// </summary>
    public static string SetValue(string text, string key, string? value)
    {
        var nl = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.Length == 0 ? [] : text.Split(nl).ToList();
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        var done = false;
        for (var i = 0; i < lines.Count; i++)
        {
            if (!lines[i].StartsWith(key + "=", StringComparison.Ordinal)) continue;
            if (done || value is null) { lines.RemoveAt(i--); continue; }
            lines[i] = $"{key}={value}";
            done = true;
        }
        if (!done && value is not null) lines.Add($"{key}={value}");
        return string.Join(nl, lines) + (lines.Count > 0 ? nl : "");
    }

    /// <summary>A key in the game's urti.ini, or null (missing key or file).</summary>
    public string? GetSetting(DetectedGame game, string key)
        => IniPath(game) is { } path && File.Exists(path) ? GetValue(File.ReadAllText(path), key) : null;

    /// <summary>Writes one key into the game's urti.ini (null removes it), journaled on URTI's record.</summary>
    public Task<ComponentOperationResult> SetSettingAsync(DetectedGame game, string key, string? value, CancellationToken cancellationToken = default)
        => SetSettingsAsync(game, [(key, value)], cancellationToken);

    /// <summary>Writes several keys at once (Use RHI's profile), one journaled write.</summary>
    public Task<ComponentOperationResult> SetSettingsAsync(DetectedGame game, IReadOnlyList<(string Key, string? Value)> values, CancellationToken cancellationToken = default)
    {
        if (IniPath(game) is not { } path || !File.Exists(path) || GetRecord(game) is not { } record)
            return Task.FromResult(ComponentOperationResult.Fail(Name + NotInstalledTail));
        // Round 1 (review C3): urti.ini is written under ReShade.ini's link rule: a link is followed only to a same-name file
        // in the game or the user's ReShade folder (the journal tracks that file), any other link is refused.
        var policy = ReShadeIniManager.LinkPolicy(path, record.BinaryDirectory, game.InstallPath);
        string target;
        try { target = AtomicFile.ResolveUserFileTarget(path, policy); }
        catch (IOException ex) { return Task.FromResult(ComponentOperationResult.Fail(ex.Message)); }
        return ComponentSettingsFile.WriteAsync(Journal, Records, game, Kind, Name, target, () =>
        {
            var text = File.ReadAllText(path);
            var updated = values.Aggregate(text, (current, kv) => SetValue(current, kv.Key, kv.Value));
            if (!string.Equals(updated, text, StringComparison.Ordinal))
                AtomicFile.ReplaceUserFile(path, new System.Text.UTF8Encoding(false).GetBytes(updated), policy, readOnly: ReadOnlyUserFile.WriteKeepingLock);
        }, cancellationToken);
    }

    /// <summary>A key's value in the release's urti.ini (the profile RHI installs: "Use RHI's profile"), or null.</summary>
    public static string? ProfileValue(string profileText, string key) => GetValue(profileText, key);

    /// <summary>The urti.ini of the release RHI installed here (from the cache), or null when it is not cached.</summary>
    public string? CachedProfile(DetectedGame game)
        => GetRecord(game)?.Version is { } version && CacheFile(version, IniName) is { } path && File.Exists(path) ? File.ReadAllText(path) : null;

    /// <summary>UI zone: "x0,y0,x1,y1" fractions of the screen, left / top below right / bottom; "" = none. Null when invalid.</summary>
    public static string? NormalizeZone(string text)
    {
        var t = text.Trim();
        if (t.Length == 0) return "";
        var parts = t.Split(',');
        if (parts.Length != 4) return null;
        var v = new double[4];
        for (var i = 0; i < 4; i++)
            if (!double.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || v[i] < 0 || v[i] > 1) return null;
        return v[0] >= v[2] || v[1] >= v[3] ? null : string.Join(",", v.Select(x => x.ToString("0.###", CultureInfo.InvariantCulture)));
    }
}
