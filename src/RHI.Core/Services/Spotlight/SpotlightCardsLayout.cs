namespace RHI.Core.Services.Spotlight;

/// <summary>Port of upstream RHI 2.9.6.10 Services/SpotlightCardsLayout.cs (#338): which of Spotlight's cards are on show.</summary>
public static class SpotlightCardsLayout
{
    /// <summary>The cards that are shown, as saved ("Achievements,TimeToBeat").</summary>
    public static List<string> Parse(string? saved) =>
        (saved ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}
