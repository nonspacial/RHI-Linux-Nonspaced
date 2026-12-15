using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using RHI.Core.Services;
using RHI.Platform.Linux.Paths;

namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// #324 (upstream 2.9.6.4 <c>ReleaseVersions</c>): orders two release names ("v2.5.0", "2.4.0", "FrameWarp-2.5.0",
/// "0.9.8-beta2") so an update check can tell newer from older. Null when the order is unknown (a hash, a date against a
/// version, two different pre-release suffixes): an unknown order never holds an update back.
/// </summary>
public static class ReleaseVersions
{
    private static readonly Regex Prefix = new(@"^[A-Za-z][A-Za-z _\-]*?(?=\d)|^(?=\d)", RegexOptions.CultureInvariant);
    private static readonly Regex Number = new(@"^(\d+(?:\.\d+)*)(?:[-+_ ](.*))?$", RegexOptions.CultureInvariant);

    /// <summary>Negative when <paramref name="a"/> is older, 0 the same release, positive newer, null when it cannot tell.</summary>
    public static int? Compare(string? a, string? b)
    {
        if (!TryParse(a, out var pa, out var sa) || !TryParse(b, out var pb, out var sb)) return null;
        var n = Math.Max(pa.Length, pb.Length);
        for (var i = 0; i < n; i++)
        {
            long x = i < pa.Length ? pa[i] : 0, y = i < pb.Length ? pb[i] : 0;
            if (x != y) return x < y ? -1 : 1;
        }
        if (sa.Length == 0 && sb.Length == 0) return 0;
        if (sa.Length == 0) return 1; // "2.5.0" is newer than "2.5.0-beta1"
        if (sb.Length == 0) return -1;
        return string.Equals(sa, sb, StringComparison.OrdinalIgnoreCase) ? 0 : null;
    }

    /// <summary>True only when <paramref name="candidate"/> is known to be older than <paramref name="current"/>.</summary>
    public static bool IsOlder(string? candidate, string? current) => Compare(candidate, current) is < 0;

    internal static bool TryParse(string? text, out long[] parts, out string suffix)
    {
        parts = [];
        suffix = "";
        if (string.IsNullOrWhiteSpace(text)) return false;
        var trimmed = text.Trim();
        var prefix = Prefix.Match(trimmed);
        if (!prefix.Success) return false;
        var match = Number.Match(trimmed[prefix.Length..]);
        if (!match.Success) return false;
        var numbers = match.Groups[1].Value.Split('.');
        parts = new long[numbers.Length];
        for (var i = 0; i < numbers.Length; i++)
            if (!long.TryParse(numbers[i], NumberStyles.None, CultureInfo.InvariantCulture, out parts[i])) return false;
        suffix = match.Groups[2].Success ? match.Groups[2].Value.Trim() : "";
        return true;
    }
}

/// <summary>A release its author pulled: <see cref="Current"/> is what the game has, <see cref="Latest"/> the older one now called latest.</summary>
public sealed record PulledRelease(string Component, string Current, string Latest, DateTimeOffset DetectedUtc);

/// <summary>
/// #324 (upstream 2.9.6.4 <c>PulledReleases</c>): update checks never move a component to an older release on their own.
/// When an author pulls a release (deletes it or turns it into a pre-release) the source's "latest" goes back to the one
/// before, and a check comparing "different" would "update" games to the older build (FrameWarp 2.5.0 → 2.4.0 upstream).
/// <see cref="Holds"/> is asked before such an update: while the latest is older and the user has not chosen
/// <see cref="RollBack"/>, the component stays where it is and the pull is listed (Component Updates, with Roll back and
/// Keep). Keep hides it until the author's latest changes. Decisions are kept in <c>pulled-releases.json</c>. Linux: a pull
/// is listed per component and installed version (each game keeps its own version), not per component alone.
/// </summary>
public sealed class PulledReleases
{
    /// <summary>What the user chose for a pull (saved by name in pulled-releases.json).</summary>
    public enum PullDecision { RollBack, Keep }

    private sealed record Decision(PullDecision Kind, string Component, string Current, string Latest);

    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new() { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    private readonly object _gate = new();
    private readonly Dictionary<string, PulledRelease> _active = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _path;
    private readonly Func<DateTimeOffset> _now;
    private Dictionary<string, Decision>? _decisions;

    /// <param name="path">Where decisions are saved (default: the config folder); null keeps them in memory (tests).</param>
    public PulledReleases(string? path, Func<DateTimeOffset>? now = null)
    {
        _path = path;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>The app's store, in RHI's config folder.</summary>
    public static PulledReleases CreateDefault() => new(DefaultPath);

    public static string DefaultPath => Path.Combine(LinuxPaths.RhiConfig, "pulled-releases.json");

    /// <summary>The list changed (found, rolled back, kept or gone). Any thread, outside the lock.</summary>
    public event Action? Changed;

    /// <summary>A pull the user has not been told about yet (the status bar says so). Any thread.</summary>
    public event Action<PulledRelease>? Detected;

    /// <summary>The user chose Roll back: an update pass should run so the older release goes in. Any thread.</summary>
    public event Action<PulledRelease>? RollBackRequested;

    /// <summary>Pulls waiting for the user's answer, newest first.</summary>
    public IReadOnlyList<PulledRelease> Active
    {
        get { lock (_gate) return _active.Values.OrderByDescending(pull => pull.DetectedUtc).ToList(); }
    }

    private static string Key(string component, string current) => component + "|" + current;

    /// <summary>
    /// True when the check must NOT move <paramref name="component"/> from <paramref name="current"/> to
    /// <paramref name="latest"/>: the latest is older and the user has not chosen Roll back to it. Unknown order never holds.
    /// </summary>
    public bool Holds(string component, string? current, string? latest)
    {
        if (string.IsNullOrWhiteSpace(current) || string.IsNullOrWhiteSpace(latest)) return false;
        current = current.Trim();
        latest = latest.Trim();
        var older = ReleaseVersions.IsOlder(latest, current);
        var key = Key(component, current);
        PulledRelease? found = null;
        var changed = false;
        lock (_gate)
        {
            var decisions = LoadLocked();
            if (!older)
            {
                // The latest caught up or moved on: the notice and any decision for this version are finished.
                changed = _active.Remove(key);
                if (decisions.Remove(key))
                {
                    SaveLocked();
                    changed = true;
                }
            }
            else if (decisions.TryGetValue(key, out var decision) && decision.Latest.Equals(latest, StringComparison.OrdinalIgnoreCase))
            {
                return decision.Kind != PullDecision.RollBack; // Roll back lets the older release in; Keep stays, without a notice
            }
            else if (!_active.TryGetValue(key, out var listed) || !listed.Latest.Equals(latest, StringComparison.OrdinalIgnoreCase))
            {
                found = new PulledRelease(component, current, latest, _now());
                _active[key] = found;
                changed = true;
            }
        }
        if (found is not null)
        {
            AppLog.Warn("update", $"{component}: the author's latest is {latest}, older than {current}; staying on {current} until the user decides");
            Raise(() => Detected?.Invoke(found));
        }
        if (changed) Raise(() => Changed?.Invoke());
        return older;
    }

    /// <summary>Roll back to the author's latest: the next update goes to the older release.</summary>
    public void RollBack(PulledRelease pull) => Decide(pull, PullDecision.RollBack);

    /// <summary>Keep the one you have: no update, no notice until the author's latest changes.</summary>
    public void Keep(PulledRelease pull) => Decide(pull, PullDecision.Keep);

    private void Decide(PulledRelease pull, PullDecision kind)
    {
        lock (_gate)
        {
            if (!_active.Remove(Key(pull.Component, pull.Current), out var listed)) return;
            LoadLocked()[Key(pull.Component, pull.Current)] = new Decision(kind, listed.Component, listed.Current, listed.Latest);
            SaveLocked();
        }
        Raise(() => Changed?.Invoke());
        if (kind == PullDecision.RollBack) Raise(() => RollBackRequested?.Invoke(pull));
    }

    private static void Raise(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { AppLog.Warn("update", "A pulled-release handler failed", ex); }
    }

    private Dictionary<string, Decision> LoadLocked()
    {
        if (_decisions is not null) return _decisions;
        _decisions = new Dictionary<string, Decision>(StringComparer.OrdinalIgnoreCase);
        if (_path is null || !File.Exists(_path)) return _decisions;
        try
        {
            foreach (var decision in JsonSerializer.Deserialize<List<Decision>>(File.ReadAllText(_path), JsonOptions) ?? [])
                if (decision is { Component.Length: > 0, Current.Length: > 0, Latest.Length: > 0 } && Enum.IsDefined(decision.Kind))
                    _decisions[Key(decision.Component, decision.Current)] = decision;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLog.Warn("update", $"Could not read {_path}; pulled-release choices start empty", ex);
        }
        return _decisions;
    }

    private void SaveLocked()
    {
        if (_path is null || _decisions is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            RHI.Core.Deployment.AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(_decisions.Values.ToList(), JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("update", $"Could not save {_path}", ex);
        }
    }
}
