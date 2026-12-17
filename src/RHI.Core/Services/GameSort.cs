using RHI.Core.Models;

namespace RHI.Core.Services;

/// <summary>
/// w15/library (#343, upstream 2.9.6.5 <c>FilterViewModel.SortOrders</c>): the game list's order, picked with the button
/// beside the search box. Saved by name in the settings file.
/// </summary>
public enum GameSortOrder
{
    /// <summary>A to Z by the shown name (the default).</summary>
    Name,
    /// <summary>Newest first; games never played after them, A to Z.</summary>
    LastPlayed,
    /// <summary>By store A to Z, games without one last, A to Z within each.</summary>
    Platform
}

/// <summary>w15/library (#343, upstream 2.9.6.10 <c>LastPlayedGroups</c>): the headings of the list sorted by Last played.</summary>
public enum LastPlayedGroup { Today, Week, Month, Earlier, Never }

public static class GameSort
{
    /// <summary>The orders in the order the sort button cycles through them (upstream: A-Z → Last played → Platform).</summary>
    public static readonly IReadOnlyList<GameSortOrder> Cycle = [GameSortOrder.Name, GameSortOrder.LastPlayed, GameSortOrder.Platform];

    /// <summary>The saved order (its name, any case); anything else is A to Z.</summary>
    public static GameSortOrder Parse(string? saved)
        => Enum.TryParse<GameSortOrder>(saved, ignoreCase: true, out var order) && Enum.IsDefined(order) ? order : GameSortOrder.Name;

    /// <summary>The order after <paramref name="order"/> in <see cref="Cycle"/>.</summary>
    public static GameSortOrder Next(GameSortOrder order)
    {
        var at = Cycle.ToList().IndexOf(order);
        return Cycle[(at + 1) % Cycle.Count];
    }

    /// <summary>
    /// Orders an A-to-Z list by <paramref name="order"/>. Stable, so A to Z stays within equal keys. A search keeps its own
    /// best-match-first order and never comes here (upstream).
    /// </summary>
    public static List<DetectedGame> Apply(IReadOnlyList<DetectedGame> byName, GameSortOrder order, Func<DetectedGame, DateTime?>? lastPlayed)
    {
        return order switch
        {
            GameSortOrder.LastPlayed => byName.OrderByDescending(game => lastPlayed?.Invoke(game) ?? DateTime.MinValue).ToList(),
            GameSortOrder.Platform => byName.OrderBy(game => string.IsNullOrWhiteSpace(game.Source) ? 1 : 0)
                .ThenBy(game => game.Source ?? "", StringComparer.OrdinalIgnoreCase).ToList(),
            _ => byName.ToList()
        };
    }

    /// <summary>
    /// The heading a last played time (UTC) goes under. Today is the calendar day here; the week and the month are the
    /// last 7 and 30 days, so a Monday or the 1st doesn't empty them (upstream).
    /// </summary>
    public static LastPlayedGroup GroupFor(DateTime? playedUtc, DateTime nowLocal)
    {
        if (playedUtc is not { } utc) return LastPlayedGroup.Never;
        var daysAgo = (nowLocal.Date - DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime().Date).Days;
        return daysAgo <= 0 ? LastPlayedGroup.Today
            : daysAgo < 7 ? LastPlayedGroup.Week
            : daysAgo < 30 ? LastPlayedGroup.Month
            : LastPlayedGroup.Earlier;
    }
}

/// <summary>
/// w15/library (#343, upstream 2.9.6.6 "Search by installed component or extra"): the words a component RHI installed in a
/// game is found by in the search box (and in a saved custom filter). Whole words, like the other tags.
/// </summary>
public static class InstalledComponentTags
{
    public static IReadOnlyList<string> For(ManagedComponentKind kind) => kind switch
    {
        ManagedComponentKind.ReShade => ["ReShade"],
        ManagedComponentKind.RenoDX or ManagedComponentKind.RenoDXUpgrade => ["RenoDX"],
        ManagedComponentKind.ReLimiter => ["ReLimiter"],
        ManagedComponentKind.DisplayCommander => ["Display Commander", "DC"],
        ManagedComponentKind.MfgAdaUnlock => ["MFG Unlock", "MFG"],
        ManagedComponentKind.Rtx40MfgStandalone => ["Universal MFG", "Universal MFG Unlocker", "RTX 40 MFG", "MFG"],
        ManagedComponentKind.Dlss5Feeder or ManagedComponentKind.Dlss5Dx11Bridge or ManagedComponentKind.Dlss5Tool
            or ManagedComponentKind.GitcUplift or ManagedComponentKind.NrCostScaler => ["Neural Rendering", "DLSS 5", "DLSS5"],
        ManagedComponentKind.OptiScaler => ["OptiScaler"],
        ManagedComponentKind.REFramework => ["RE Framework", "REFramework"],
        ManagedComponentKind.LumaFramework => ["Luma"],
        ManagedComponentKind.DofFix => ["DOF Fix", "DOFFix"],
        ManagedComponentKind.UltimateAsiLoader => ["ASI Loader", "Ultimate ASI Loader"],
        ManagedComponentKind.ShortFuse => ["ShortFuse"],
        ManagedComponentKind.Dlssg2030Unlock => ["20/30 FG", "20/30 FG Unlock"],
        ManagedComponentKind.DlssEnablerStandalone => ["DLSS Enabler"],
        ManagedComponentKind.RtxEncore => ["RTX Encore"],
        ManagedComponentKind.DxvkHdr => ["DXVK", "DXVK HDR"],
        ManagedComponentKind.Hsf => ["HSF"],
        ManagedComponentKind.BfiPresenter => ["BFI", "BFI Presenter"], // #360 (upstream's search by installed extra)
        ManagedComponentKind.Gyro4All => ["Gyro4All"], // council r1 (#365)
        ManagedComponentKind.Dlss => ["DLSS"],
        ManagedComponentKind.Streamline => ["Streamline"],
        _ => []
    };

    /// <summary>Every tag of <paramref name="kinds"/>, each once.</summary>
    public static IReadOnlyList<string> ForAll(IEnumerable<ManagedComponentKind> kinds)
        => kinds.SelectMany(For).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
}
