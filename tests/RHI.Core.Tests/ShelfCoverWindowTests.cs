using Avalonia;
using RHI.Desktop.Views;

namespace RHI.Core.Tests;

/// <summary>
/// Council r2 (should 11): Spotlight decodes a cover only for a tile in or near the shelf's view, in every layout, and a few
/// at a time. A large synthetic library (2,000 games) laid out as the strip (one row) and as the side lists' grid: the covers
/// kept are a screenful or so, never the whole library.
/// </summary>
public sealed class ShelfCoverWindowTests
{
    private const int Games = 2000;
    private static readonly Size Tile = new(128, 226); // a cover at size 1 with its name line and heading

    private static int Kept(IEnumerable<Rect> places, Size view) => places.Count(p => ShelfCoverWindow.Wanted(p, view));

    [Theory]
    [InlineData(0)]
    [InlineData(12000)] // scrolled far down
    public void TheSideGrid_KeepsTheCoversInAndNearTheView(double scrolled)
    {
        var tiles = Enumerable.Range(0, Games).Select(i => (Tile, StartsGroup: i % 40 == 0)).ToList(); // Last played headings
        var (places, size) = ShelfCoverWindow.Grid(tiles, width: 3 * Tile.Width); // three columns at the side
        Assert.True(size.Height > 100_000);
        var view = new Size(3 * Tile.Width, 900);

        var kept = Kept(places.Select(p => p.Translate(new Vector(0, -scrolled))), view);

        var visibleRows = Math.Ceiling(view.Height / Tile.Height);
        Assert.InRange(kept, 1, (int)((visibleRows * 2 + 2) * 3)); // the view and half a view either side
    }

    [Fact]
    public void TheStrip_KeepsTheCoversInAndNearTheView()
    {
        var places = Enumerable.Range(0, Games).Select(i => new Rect(i * Tile.Width, 0, Tile.Width, Tile.Height)).ToList();
        var view = new Size(1600, Tile.Height + 58);

        var kept = Kept(places.Select(p => p.Translate(new Vector(-50_000, 0))), view);

        Assert.InRange(kept, 1, (int)Math.Ceiling(view.Width * 2 / Tile.Width) + 2);
    }

    [Fact]
    public void ATileNotLaidOutYet_DecodesNothing()
    {
        Assert.False(ShelfCoverWindow.Wanted(default, new Size(800, 600)));
        Assert.False(ShelfCoverWindow.Wanted(new Rect(0, 0, 128, 226), default));
    }

    [Fact]
    public void TheGrid_IsTheSidePanelsLayout_RowsOfWholeTiles_AndAGroupStartsARow()
    {
        var (places, _) = ShelfCoverWindow.Grid([(Tile, false), (Tile, false), (Tile, false), (Tile, true)], width: 2 * Tile.Width + 10);
        Assert.Equal([new Point(0, 0), new Point(Tile.Width, 0), new Point(0, Tile.Height), new Point(0, 2 * Tile.Height)], places.Select(p => p.Position));
    }

    [Fact]
    public async Task Decodes_RunAFewAtATime()
    {
        var gate = new CoverDecodeGate(ShelfCoverWindow.MaxDecodes);
        int running = 0, most = 0;
        var decodes = Enumerable.Range(0, 40).Select(_ => Task.Run(() => gate.RunAsync(() =>
        {
            var now = Interlocked.Increment(ref running);
            lock (gate) most = Math.Max(most, now);
            Thread.Sleep(15);
            Interlocked.Decrement(ref running);
            return now;
        }))).ToArray();
        await Task.WhenAll(decodes);
        Assert.InRange(most, 1, ShelfCoverWindow.MaxDecodes);
    }
}
