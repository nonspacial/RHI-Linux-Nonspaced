using Avalonia;

namespace RHI.Desktop.Views;

/// <summary>
/// Council r2 (should 11): which of Spotlight's covers are decoded. A cover is decoded while its tile is in the shelf's view
/// or within <see cref="Overscan"/> of it, and released once it scrolls further out, in every layout (the strip's row and the
/// side lists' grid, which lays out every tile). At most <see cref="MaxDecodes"/> covers decode at once.
/// </summary>
internal static class ShelfCoverWindow
{
    /// <summary>How far past the view covers stay decoded: half the view's size on each side.</summary>
    public const double Overscan = 0.5;

    /// <summary>Covers decoding at the same time.</summary>
    public const int MaxDecodes = 3;

    /// <summary>Whether a tile at <paramref name="tile"/> (in the view's coordinates) keeps its cover in a view of <paramref name="view"/>.</summary>
    public static bool Wanted(Rect tile, Size view)
    {
        if (tile.Width <= 0 || tile.Height <= 0 || view.Width <= 0 || view.Height <= 0) return false; // not laid out yet
        var area = new Rect(view).Inflate(new Thickness(view.Width * Overscan, view.Height * Overscan));
        return tile.Intersects(area);
    }

    /// <summary>
    /// The side lists' grid (<see cref="ShelfGroupPanel"/>): each tile left to right in rows of <paramref name="width"/>; a tile
    /// that starts a group starts a new row. Their places, and the whole size.
    /// </summary>
    public static (IReadOnlyList<Rect> Places, Size Size) Grid(IReadOnlyList<(Size Size, bool StartsGroup)> tiles, double width)
    {
        double x = 0, y = 0, row = 0, widest = 0;
        var places = new List<Rect>(tiles.Count);
        for (var i = 0; i < tiles.Count; i++)
        {
            var (size, starts) = tiles[i];
            if (i > 0 && (starts || x + size.Width > width + 0.5))
            {
                y += row;
                x = 0;
                row = 0;
            }
            places.Add(new Rect(x, y, size.Width, size.Height));
            x += size.Width;
            row = Math.Max(row, size.Height);
            widest = Math.Max(widest, x);
        }
        return (places, new Size(double.IsFinite(width) ? width : widest, y + row));
    }
}

/// <summary>Council r2 (should 11): runs cover decodes, at most a given number at once.</summary>
internal sealed class CoverDecodeGate(int most)
{
    private readonly SemaphoreSlim _slots = new(most, most);

    public async Task<T> RunAsync<T>(Func<T> decode)
    {
        await _slots.WaitAsync().ConfigureAwait(false);
        try { return decode(); }
        finally { _slots.Release(); }
    }
}
