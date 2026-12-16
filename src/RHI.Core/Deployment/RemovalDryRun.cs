using RHI.Core.Models;

namespace RHI.Core.Deployment;

/// <summary>Thrown where a removal under <see cref="RemovalDryRun"/> reaches its first write: everything before was its checks.</summary>
public sealed class RemovalDryRunStop(string what) : Exception("Dry run stopped before " + what + ".")
{
    public string What { get; } = what;
}

/// <summary>
/// w15/library review round 2 (S10, #341): "would this removal refuse?", asked of each component's own remover. Inside a
/// dry-run scope a remover runs exactly as it would (its own checks of records, hashes, the prefix, the gates) up to its
/// first write, where the write primitives stop it with <see cref="RemovalDryRunStop"/> before anything changes: opening a
/// journal operation (<see cref="DeploymentJournal.BeginAsync"/>), tracking a file (<see cref="OwnedFileSet"/>), any
/// <see cref="AtomicFile"/> write, rename or delete, <see cref="FileCleanup"/>, and the ledger and store saves (the platform
/// layer asks <see cref="ThrowIfActive"/> there too). A remover that returns a failure before that refused; one that was
/// stopped would have gone ahead. Components the dry run already passed are hidden from the ledger's lookups
/// (<see cref="IsHidden"/>), so a dependency check sees the state the real removal would leave (add-ons before ReShade).
/// The scope is ambient to the async flow only: other work in the app runs normally meanwhile.
/// </summary>
public static class RemovalDryRun
{
    private sealed class Scope
    {
        public readonly HashSet<(string GameKey, ManagedComponentKind Kind)> Hidden = [];
        public readonly Dictionary<string, string> Restored = new(StringComparer.Ordinal);
        public readonly List<(string Target, string Source)> Planned = [];
        public int Stops;
    }

    private static readonly AsyncLocal<Scope?> Current = new();

    /// <summary>A dry run is running in this async flow.</summary>
    public static bool IsActive => Current.Value is not null;

    /// <summary>Starts a dry run for this async flow (dispose to end it).</summary>
    public static IDisposable Begin()
    {
        var previous = Current.Value;
        Current.Value = new Scope();
        return new End(previous);
    }

    private sealed class End(Scope? previous) : IDisposable
    {
        public void Dispose() => Current.Value = previous;
    }

    /// <summary>How many times a write was stopped in this scope (a remover may catch the stop; it still counts).</summary>
    public static int Stops => Current.Value?.Stops ?? 0;

    /// <summary>At a write: stops it under a dry run (counted), does nothing otherwise.</summary>
    public static void ThrowIfActive(string what)
    {
        if (Current.Value is not { } scope) return;
        Interlocked.Increment(ref scope.Stops);
        throw new RemovalDryRunStop(what);
    }

    /// <summary>
    /// The dry run passed <paramref name="kind"/> of the game <paramref name="gameKey"/>: the ledger hides its record from now
    /// on, and what its removal planned to put back (<see cref="PlanRestore"/>) is what the later checks read.
    /// </summary>
    public static void Hide(string gameKey, ManagedComponentKind kind)
    {
        if (Current.Value is not { } scope) return;
        scope.Hidden.Add((gameKey, kind));
        foreach (var (target, source) in scope.Planned) scope.Restored[target] = source;
        scope.Planned.Clear();
    }

    /// <summary>A component's turn in the dry run starts: restorations planned by one that did not pass are dropped.</summary>
    public static void BeginComponent() => Current.Value?.Planned.Clear();

    /// <summary>
    /// w15/library review round 3 (S12, #341): a remover, right before its first write, says it would put
    /// <paramref name="source"/>'s content back at <paramref name="target"/> (NR Cost Scaler: the owner's runtime from
    /// <c>_real</c> over its proxy). Once the component passes, hashes of <paramref name="target"/> in the rest of the dry run
    /// read <paramref name="source"/> (<see cref="FileHash"/>), so the owner's own check sees its file as the real removal
    /// would leave it. No-op outside a dry run.
    /// </summary>
    public static void PlanRestore(string target, string source)
    {
        if (Current.Value is not { } scope) return;
        scope.Planned.Add((Path.GetFullPath(target), Path.GetFullPath(source)));
    }

    /// <summary>The file a dry run reads for <paramref name="path"/>: the source of a restoration a passed component planned, else the path itself.</summary>
    public static string ReadPath(string path)
    {
        if (Current.Value is not { Restored.Count: > 0 } scope) return path;
        var full = Path.GetFullPath(path);
        for (var hops = 0; hops < 8 && scope.Restored.TryGetValue(full, out var source); hops++) full = source;
        return full;
    }

    public static bool IsHidden(string gameKey, ManagedComponentKind kind)
        => Current.Value is { } scope && scope.Hidden.Contains((gameKey, kind));
}
