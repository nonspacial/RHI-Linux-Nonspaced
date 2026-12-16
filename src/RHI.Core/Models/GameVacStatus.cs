namespace RHI.Core.Models;

/// <summary>#353, #386: what Steam's app cache says about Valve Anti-Cheat for a game.</summary>
public enum GameVacStatus
{
    /// <summary>Not read: not a Steam game, or its Steam has no app cache at all. No notice, as upstream.</summary>
    NotRead = 0,
    /// <summary>Steam's cache lists the app without Valve Anti-Cheat. No notice.</summary>
    No,
    /// <summary>Steam's cache lists the app with Valve Anti-Cheat (store category 8): the VAC notice.</summary>
    Yes,
    /// <summary>
    /// Steam's app cache is there but has no readable entry for the app (an unknown format, a damaged shard or entry, an
    /// app it doesn't list): the "may use Valve Anti-Cheat" notice, never "not VAC".
    /// </summary>
    Unknown,
}

public static class GameVacStatusExtensions
{
    /// <summary>
    /// Two library entries for one game: the one that warns more wins (Yes, then Unknown, then No, then NotRead), so a merge
    /// never drops a warning.
    /// </summary>
    public static GameVacStatus Merge(this GameVacStatus a, GameVacStatus b) => Rank(a) >= Rank(b) ? a : b;

    private static int Rank(GameVacStatus status) => status switch
    {
        GameVacStatus.Yes => 3,
        GameVacStatus.Unknown => 2,
        GameVacStatus.No => 1,
        _ => 0,
    };
}
