namespace RHI.Core.Services;

/// <summary>
/// #364 (upstream 2.9.6.3 / 2.9.6.9 <c>ReservedDllNames</c>): proxy DLL names RHI never installs anything as in a given game,
/// because another mod needs them and RHI can't see that mod's file. Cyberpunk 2077: Cyber Engine Tweaks loads as
/// <c>version.dll</c> and RED4ext as <c>winmm.dll</c>, and players who use Mod Organizer 2 have them only in MO2's virtual
/// file system, so the game folder looks free. Every DLL-name list and every name RHI picks itself checks this list.
/// </summary>
public static class ReservedDllNames
{
    private static readonly Dictionary<string, Dictionary<string, string>> ByGame = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Cyberpunk 2077"] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["version.dll"] = "Cyber Engine Tweaks",
            ["winmm.dll"] = "RED4ext",
        },
    };

    private static readonly IReadOnlyDictionary<string, string> None = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The reserved names of <paramref name="gameName"/> (name → the mod that needs it); empty for most games.</summary>
    public static IReadOnlyDictionary<string, string> For(string? gameName)
        => !string.IsNullOrWhiteSpace(gameName) && ByGame.TryGetValue(gameName.Trim(), out var names) ? names : None;

    /// <summary>The mod <paramref name="dllName"/> is kept free for in this game (file name only, any case), or null.</summary>
    public static string? ReservedBy(string? gameName, string? dllName)
        => string.IsNullOrWhiteSpace(dllName) ? null
            : For(gameName).TryGetValue(Path.GetFileName(dllName.Replace('\\', '/')), out var mod) ? mod : null;

    public static bool IsReserved(string? gameName, string? dllName) => ReservedBy(gameName, dllName) is not null;

    /// <summary><paramref name="names"/> without the ones reserved in this game, order kept.</summary>
    public static IEnumerable<string> Allowed(string? gameName, IEnumerable<string> names)
    {
        var reserved = For(gameName);
        return reserved.Count == 0 ? names : names.Where(name => !IsReserved(gameName, name));
    }

    /// <summary>
    /// The name to install under: <paramref name="chosen"/>, or, when it is reserved in this game, the first name of
    /// <paramref name="candidates"/> that is not (null when every candidate is reserved).
    /// </summary>
    public static string? Avoid(string? gameName, string chosen, IEnumerable<string> candidates)
        => !IsReserved(gameName, chosen) ? chosen : Allowed(gameName, candidates).FirstOrDefault();

    /// <summary>The start of the line a component adds when RHI moved it off a reserved name; the names follow.</summary>
    public const string MovedOffPrefix = " Cyber Engine Tweaks (version.dll) and RED4ext (winmm.dll) keep their names in Cyberpunk 2077, so it was installed as: ";

    /// <summary>The refusal when every name a component can use is reserved in this game.</summary>
    public const string NoFreeNameMessage = "Every DLL name this component can use is kept free for another mod in this game (Cyber Engine Tweaks and RED4ext in Cyberpunk 2077).";
}
