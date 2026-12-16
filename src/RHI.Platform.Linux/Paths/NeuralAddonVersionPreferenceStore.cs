using System.Text.Json;
using System.Text.RegularExpressions;
using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Persistence;
using RHI.Platform.Linux.Settings;

namespace RHI.Platform.Linux.Paths;

/// <summary>
/// Stores optional GitHub release-tag pins for Neural Rendering add-ons.
/// A missing value means Latest and preserves the upstream auto-update behaviour.
/// </summary>
public sealed class NeuralAddonVersionPreferenceStore : IGameStateStore
{
    private readonly string _path;
    private readonly JsonFileStore<Dictionary<string, string>> _file;
    private readonly object _gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public NeuralAddonVersionPreferenceStore(string? path = null)
    {
        _path = path ?? Path.Combine(LinuxPaths.RhiConfig, "neural-addon-version-pins.json");
        _file = new JsonFileStore<Dictionary<string, string>>(_path, JsonOptions);
    }

    public string? Get(DetectedGame game, ManagedComponentKind kind)
    {
        EnsureSupported(kind);
        lock (_gate)
        {
            var entries = LoadUnsafe();
            return GameRecordIdentity.TryGet(entries, game, out var tag, KindSuffix(kind)) && IsSafeTag(tag) ? tag : null;
        }
    }

    /// <summary>#270: every game's saved pin for <paramref name="kind"/> (the Nightly cache cleanup keeps those builds).</summary>
    public IReadOnlyList<string> All(ManagedComponentKind kind)
    {
        EnsureSupported(kind);
        var suffix = KindSuffix(kind);
        lock (_gate)
            return LoadUnsafe().Where(entry => entry.Key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && IsSafeTag(entry.Value))
                .Select(entry => entry.Value).ToArray();
    }

    public void Set(DetectedGame game, ManagedComponentKind kind, string? releaseTag)
    {
        EnsureSupported(kind);
        var normalized = string.IsNullOrWhiteSpace(releaseTag) ? null : releaseTag.Trim();
        if (normalized is not null && !IsSafeTag(normalized))
            throw new ArgumentException("GitHub release tag contains unsafe characters.", nameof(releaseTag));

        lock (_gate)
        {
            var entries = LoadUnsafe();
            if (normalized is null) GameRecordIdentity.Remove(entries, game, KindSuffix(kind));
            else GameRecordIdentity.Set(entries, game, normalized, KindSuffix(kind));
            SaveUnsafe(entries);
        }
    }

    /// <summary>
    /// Per-game nvngx_dlssnr.dll manifest version for the orchestrated NR methods (ShortFuse,
    /// Feeder). Null means the newest manifest entry.
    /// </summary>
    public string? GetNeuralRenderingDllVersion(DetectedGame game)
    {
        lock (_gate)
            return GameRecordIdentity.TryGet(LoadUnsafe(), game, out var version, DllSuffix) && IsSafeDllVersion(version) ? version : null;
    }

    public void SetNeuralRenderingDllVersion(DetectedGame game, string? version)
    {
        var normalized = string.IsNullOrWhiteSpace(version) ? null : version.Trim();
        if (normalized is not null && !IsSafeDllVersion(normalized))
            throw new ArgumentException("DLSS NR version label is not valid.", nameof(version));
        lock (_gate)
        {
            var entries = LoadUnsafe();
            if (normalized is null) GameRecordIdentity.Remove(entries, game, DllSuffix);
            else GameRecordIdentity.Set(entries, game, normalized, DllSuffix);
            SaveUnsafe(entries);
        }
    }

    private const string DllSuffix = "|NeuralRenderingDll";

    // w14/nr (#274): the game's iMMERSE Launchpad choice for GITC Uplift ("on"/"off"); null = the default (on without DLSS).
    private const string LaunchpadSuffix = "|GitcUpliftLaunchpad";

    public bool? GetUpliftLaunchpad(DetectedGame game)
    {
        lock (_gate)
            return GameRecordIdentity.TryGet(LoadUnsafe(), game, out var value, LaunchpadSuffix) ? value switch { "on" => true, "off" => false, _ => null } : null;
    }

    public void SetUpliftLaunchpad(DetectedGame game, bool? on)
    {
        lock (_gate)
        {
            var entries = LoadUnsafe();
            if (on is null) GameRecordIdentity.Remove(entries, game, LaunchpadSuffix);
            else GameRecordIdentity.Set(entries, game, on.Value ? "on" : "off", LaunchpadSuffix);
            SaveUnsafe(entries);
        }
    }

    // w15/nr-optiscaler (#369): the method the Neural Rendering section shows for the game (a method card's Select); absent =
    // the installed method, else GITC Uplift (upstream 2.9.6.4). Stored by the component kind's name.
    private const string MethodSuffix = "|NeuralRenderingMethod";

    public ManagedComponentKind? GetNeuralRenderingMethod(DetectedGame game)
    {
        lock (_gate)
            return GameRecordIdentity.TryGet(LoadUnsafe(), game, out var value, MethodSuffix)
                   && Enum.TryParse<ManagedComponentKind>(value, ignoreCase: false, out var kind)
                   && LinuxManagedComponentService.NeuralRenderingMethodKinds.Contains(kind)
                ? kind : null;
    }

    public void SetNeuralRenderingMethod(DetectedGame game, ManagedComponentKind? method)
    {
        if (method is { } kind && !LinuxManagedComponentService.NeuralRenderingMethodKinds.Contains(kind))
            throw new ArgumentOutOfRangeException(nameof(method), method, "Not a Neural Rendering method.");
        lock (_gate)
        {
            var entries = LoadUnsafe();
            if (method is null) GameRecordIdentity.Remove(entries, game, MethodSuffix);
            else GameRecordIdentity.Set(entries, game, method.Value.ToString(), MethodSuffix);
            SaveUnsafe(entries);
        }
    }

    // w14/nr-2 (#276): the game's DLSS5 Tool build ("foveated"; absent = stock), upstream's per-game Foveated switch.
    private const string FoveatedSuffix = "|Dlss5ToolFoveated";

    public bool GetDlss5ToolFoveated(DetectedGame game)
    {
        lock (_gate)
            return GameRecordIdentity.TryGet(LoadUnsafe(), game, out var value, FoveatedSuffix) && value == "foveated";
    }

    public void SetDlss5ToolFoveated(DetectedGame game, bool on)
    {
        lock (_gate)
        {
            var entries = LoadUnsafe();
            if (on) GameRecordIdentity.Set(entries, game, "foveated", FoveatedSuffix);
            else GameRecordIdentity.Remove(entries, game, FoveatedSuffix);
            SaveUnsafe(entries);
        }
    }

    // #359: the game's ReLimiter major choice ("3" / "4"; absent = Automatic), upstream's UlMajorChoice.
    private const string ReLimiterMajorSuffix = "|ReLimiterMajor";

    public string? GetReLimiterMajorChoice(DetectedGame game)
    {
        lock (_gate)
            return GameRecordIdentity.TryGet(LoadUnsafe(), game, out var value, ReLimiterMajorSuffix)
                ? ReLimiterV4Rules.NormalizeChoice(value) : null;
    }

    public void SetReLimiterMajorChoice(DetectedGame game, string? choice)
    {
        var normalized = ReLimiterV4Rules.NormalizeChoice(choice);
        lock (_gate)
        {
            var entries = LoadUnsafe();
            if (normalized is null) GameRecordIdentity.Remove(entries, game, ReLimiterMajorSuffix);
            else GameRecordIdentity.Set(entries, game, normalized, ReLimiterMajorSuffix);
            SaveUnsafe(entries);
        }
    }

    // Manifest labels carry spaces and brackets, e.g. "310.8.2 (20/30/40/50)"; only control characters are refused.
    private static bool IsSafeDllVersion(string value)
        => value.Length is > 0 and <= 128 && !value.Any(char.IsControl);

    private static string KindSuffix(ManagedComponentKind kind) => $"|{kind}";

    private static void EnsureSupported(ManagedComponentKind kind)
    {
        // OptiScaler: the Nightly build pin (#156), stored under its own "|OptiScaler" suffix.
        if (kind is not (ManagedComponentKind.Dlss5Feeder or ManagedComponentKind.Dlss5Dx11Bridge or ManagedComponentKind.ShortFuse or ManagedComponentKind.OptiScaler
            or ManagedComponentKind.GitcUplift // w14/nr (#274): Uplift Version
            or ManagedComponentKind.Dlss5Tool // w14/nr-2 (#317): DLSS5 Tool Version (stock or Foveated)
            or ManagedComponentKind.ReLimiter)) // #359: ReLimiter ⚙ › Version (a picked release)
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Version pins are supported only for Neural Rendering add-ons.");
    }

    public static bool IsSafeTag(string value)
        => value.Length is > 0 and <= 128
           && Regex.IsMatch(value, @"^[A-Za-z0-9][A-Za-z0-9._+-]*$", RegexOptions.CultureInvariant);

    /// <summary>"Repair after move" (Refs #38): entries under the game's old folder key follow it.</summary>
    public StagedFileWrite? StageMove(GameStateMove move)
    {
        ArgumentNullException.ThrowIfNull(move);
        lock (_gate)
            return _file.Stage(current =>
            {
                var map = JsonStoreMaps.CaseInsensitive(current);
                return move.MoveRecordEntries(map) ? map : null;
            });
    }

    /// <summary>
    /// #232: the file write that sets <paramref name="game"/>'s <paramref name="kind"/> pin to <paramref name="releaseTag"/>
    /// (null = none), staged for a journaled operation (the in-place OptiScaler Nightly switch saves the choice with its
    /// record); null when nothing would change. Nothing is written here. Throws <see cref="JsonStoreUnavailableException"/>
    /// when the file holds unreadable data.
    /// </summary>
    public StagedFileWrite? StageSet(DetectedGame game, ManagedComponentKind kind, string? releaseTag)
    {
        EnsureSupported(kind);
        var normalized = string.IsNullOrWhiteSpace(releaseTag) ? null : releaseTag.Trim();
        if (normalized is not null && !IsSafeTag(normalized))
            throw new ArgumentException("GitHub release tag contains unsafe characters.", nameof(releaseTag));
        lock (_gate)
        {
            var staged = _file.Stage(current =>
            {
                var entries = JsonStoreMaps.CaseInsensitive(current);
                if (normalized is null) GameRecordIdentity.Remove(entries, game, KindSuffix(kind));
                else GameRecordIdentity.Set(entries, game, normalized, KindSuffix(kind));
                return current is null && entries.Count == 0 ? null : entries; // no file and nothing to keep: no write
            });
            return staged is null || (staged.Before is { } before && before.AsSpan().SequenceEqual(staged.After)) ? null : staged;
        }
    }

    private Dictionary<string, string> LoadUnsafe()
        => JsonStoreMaps.CaseInsensitive(_file.Load().Value);

    private void SaveUnsafe(Dictionary<string, string> entries) => _file.Save(entries);
}
