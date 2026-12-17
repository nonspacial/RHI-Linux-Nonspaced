using RHI.Core.Services.Spotlight;

namespace RHI.Core.Tests;

/// <summary>#339: upstream RHI 2.9.6.10's SpotlightListLayoutTests (the games list at the side: whole columns, controller steps).</summary>
public sealed class SpotlightListLayoutTests
{

    // 11 covers, 4 side by side: 0-3 / 4-7 / 8-10
    [Theory]
    [InlineData(0, 1, 0, 1)]
    [InlineData(3, 1, 0, null)]   // right edge
    [InlineData(4, -1, 0, null)]  // left edge
    [InlineData(10, 1, 0, null)]  // last cover
    [InlineData(1, 0, -1, null)]  // top row
    [InlineData(5, 0, -1, 1)]
    [InlineData(5, 0, 1, 9)]
    [InlineData(7, 0, 1, 10)]     // shorter last row: its last cover
    [InlineData(9, 0, 1, null)]   // bottom row
    [InlineData(-1, 1, 0, 0)]     // nothing selected
    public void Step_MovesInTheGrid(int from, int dx, int dy, int? expected) =>
        Assert.Equal(expected, SpotlightListLayout.Step(from, new[] { 11 }, 4, dx, dy));

    [Fact]
    public void Step_EmptyList_GoesNowhere() => Assert.Null(SpotlightListLayout.Step(0, new[] { 0 }, 4, 1, 0));

    // Headings, 4 side by side: 0-1 | 2 | 3-6 / 7-8 | 9-11
    private static readonly int[] Groups = { 2, 1, 6, 3 };

    [Theory]
    [InlineData(0, 1, 0, 1)]
    [InlineData(1, 1, 0, null)]   // end of a short row
    [InlineData(2, -1, 0, null)]
    [InlineData(2, 1, 0, null)]
    [InlineData(1, 0, 1, 2)]      // no cover straight below: the row's last one
    [InlineData(2, 0, 1, 3)]
    [InlineData(6, 0, 1, 8)]
    [InlineData(4, 0, 1, 8)]
    [InlineData(8, 0, 1, 10)]
    [InlineData(11, 0, 1, null)]  // bottom row
    [InlineData(11, 0, -1, 8)]
    [InlineData(9, 0, -1, 7)]
    [InlineData(7, 0, -1, 3)]
    [InlineData(6, 0, -1, 2)]
    [InlineData(2, 0, -1, 0)]
    [InlineData(1, 0, -1, null)]  // top row
    public void Step_WithHeadings(int from, int dx, int dy, int? expected) =>
        Assert.Equal(expected, SpotlightListLayout.Step(from, Groups, 4, dx, dy));

    [Theory]
    [InlineData(null, false, SpotlightListPosition.Top)]
    [InlineData(null, true, SpotlightListPosition.Bottom)] // settings from before the side positions
    [InlineData("Left", true, SpotlightListPosition.Left)]
    [InlineData("right", false, SpotlightListPosition.Right)]
    [InlineData("9", false, SpotlightListPosition.Top)]
    [InlineData("rubbish", true, SpotlightListPosition.Bottom)]
    public void Position_IsReadFromOldAndNewSettings(string? saved, bool oldBottom, SpotlightListPosition expected) =>
        Assert.Equal(expected, SpotlightListLayout.ParsePosition(saved, oldBottom));
}
