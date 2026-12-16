using RHI.Core.Models;

namespace RHI.Core.Services;

/// <summary>
/// w15/library (#342, upstream 2.9.6.10 <c>SafeModeService.ShouldSkip</c>): the folders of games whose mods are set aside
/// for a safe mode launch (their install folder and binary folder, by filesystem identity: symlinks resolved). While a
/// game is here, RHI changes nothing of it: <see cref="XboxWriteGate.Refusal(DetectedGame)"/>, which every write asks
/// first, and (review round 1, M1) the path checks every file write runs (<see cref="XboxWriteGate.Refusal(string)"/>,
/// <see cref="XboxWriteGate.ThrowIfRefused"/>: DLSS / Streamline swaps and restores, deploys, INI writes) answer
/// <see cref="Message"/> for any path inside them, however it is spelled. Only the put-back itself writes there: it renames
/// through <c>AtomicFile</c>, which asks the package protection only.
/// </summary>
public static class SafeModeGate
{
    /// <summary>The refusal (fixed English; PT-BR in the language files).</summary>
    public const string Message = "This game's mods are set aside for a safe mode launch. Close the game, or click Put mods back, then try again.";

    private static readonly object Lock = new();
    private static readonly HashSet<string> Aside = new(StringComparer.Ordinal);

    public static void Enter(IEnumerable<string> folders)
    {
        lock (Lock)
            foreach (var folder in folders.Select(Normalize).OfType<string>().Distinct(StringComparer.Ordinal))
                Aside.Add(folder);
    }

    public static void Leave(IEnumerable<string> folders)
    {
        lock (Lock)
            foreach (var folder in folders.Select(Normalize).OfType<string>().Distinct(StringComparer.Ordinal))
                Aside.Remove(folder);
    }

    public static bool IsActive(DetectedGame game)
        => PathRefusal(game.InstallPath) is not null || PathRefusal(game.BinaryDirectory) is not null;

    public static string? Refusal(DetectedGame game) => IsActive(game) ? Message : null;

    /// <summary><see cref="Message"/> when <paramref name="path"/> is (inside) a folder of a game in safe mode, else null.</summary>
    public static string? PathRefusal(string? path)
    {
        string[] folders;
        lock (Lock)
        {
            if (Aside.Count == 0) return null;
            folders = Aside.ToArray();
        }
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)) return null;
        var canonical = PathIdentity.Canonicalize(path);
        foreach (var folder in folders)
            if (canonical == folder || canonical.StartsWith(folder + "/", StringComparison.Ordinal)) return Message;
        return null;
    }

    /// <summary>Tests: forgets every game.</summary>
    internal static void ClearForTesting()
    {
        lock (Lock) Aside.Clear();
    }

    private static string? Normalize(string? path)
        => string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path) ? null : PathIdentity.Canonicalize(path);
}
