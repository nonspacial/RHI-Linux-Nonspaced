using Avalonia;
using Avalonia.Controls;
using RHI.Core.Services.Spotlight;

namespace RHI.Desktop.Views;

/// <summary>
/// #337 (upstream 2.9.6.10 Controls/BlockPanel, DetailLayoutHost.PageLayout): Spotlight's game page. Every section (the banner,
/// What's installed, Tune this game, the cards; a child whose <see cref="Control.Tag"/> is its key) sits at the left edge and width
/// the layout gives it, in steps of 1/96 of the page, as high as the sections before it allow
/// (<see cref="SpotlightBlockMath.Stack"/>). Long lists without a height of their own use the room that's left down to
/// <see cref="Viewport"/>; cards reach down to the section below them. Outside Spotlight (<see cref="Arranged"/> off) the shown
/// children simply stack, full width (the Tabs header). The edit layer (<see cref="Overlay"/>) is laid over the whole page.
/// </summary>
public sealed class SpotlightPagePanel : Panel
{
    public const double Gap = 18;

    /// <summary>One section to place: its key, its saved height (0 = automatic), whether it grows (and which first) and stretches.</summary>
    public sealed record Item(string Key, double Height, int Grows, bool Stretch);

    private readonly Dictionary<string, Rect> _places = new(StringComparer.Ordinal);
    private List<SpotlightBlockMath.Block> _shown = [];
    private IReadOnlyList<Item> _items = [];
    private Func<double, List<SpotlightPageLayout.Block>>? _blocks;
    private Control? _overlay;

    /// <summary>Whether the layout places the sections (Spotlight), or they stack (Tabs).</summary>
    public bool Arranged { get; private set; }

    /// <summary>What's visible of the page at once (the scroller's height without the page's padding).</summary>
    public double Viewport { get; set; }

    /// <summary>Raised after the sections were placed somewhere else (the edit layer follows).</summary>
    public event Action? Placed;

    /// <summary>The edit layer over the page (covers, grips, the drop line); null when not editing.</summary>
    public Control? Overlay
    {
        get => _overlay;
        set
        {
            if (ReferenceEquals(value, _overlay)) return;
            if (_overlay is not null) Children.Remove(_overlay);
            _overlay = value;
            if (value is not null)
            {
                value.ZIndex = 50;
                Children.Add(value);
            }
            InvalidateMeasure();
        }
    }

    /// <summary>Shows the sections: <paramref name="items"/> in the layout's order, <paramref name="blocks"/> their places at a width.</summary>
    public void Show(IReadOnlyList<Item> items, Func<double, List<SpotlightPageLayout.Block>> blocks)
    {
        _items = items;
        _blocks = blocks;
        Arranged = true;
        InvalidateMeasure();
    }

    /// <summary>The children stack again (not Spotlight).</summary>
    public void Stack()
    {
        Arranged = false;
        _items = [];
        _blocks = null;
        InvalidateMeasure();
    }

    /// <summary>The page's width in its last arrange (the width the steps are of).</summary>
    public double PageWidth { get; private set; }

    /// <summary>The sections on show and their places (panel coordinates).</summary>
    public IReadOnlyList<SpotlightBlockMath.Block> Shown => _shown;

    public Rect? PlaceOf(string key) => _places.TryGetValue(key, out var r) ? r : null;

    private Control? Child(string key)
    {
        foreach (var c in Children)
            if (!ReferenceEquals(c, _overlay) && c.Tag is string tag && tag == key) return c;
        return null;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : 1200;
        if (!Arranged || _blocks is null)
        {
            double y = 0;
            var any = false;
            foreach (var c in Children)
            {
                if (ReferenceEquals(c, _overlay)) { c.Measure(new Size(width, 0)); continue; }
                c.Measure(new Size(width, double.PositiveInfinity));
                if (!c.IsVisible) continue;
                y += (any ? Gap : 0) + c.DesiredSize.Height;
                any = true;
            }
            return new Size(width, y);
        }

        var blocks = _blocks(width);
        double step = (width + Gap) / SpotlightPageLayout.Units;
        var stacked = new List<SpotlightBlockMath.Stacked>();
        var placed = new List<(SpotlightPageLayout.Block Block, Control Child)>();
        foreach (var block in blocks)
        {
            if (Child(block.Key) is not { IsVisible: true } child) continue;
            var item = _items.FirstOrDefault(i => i.Key == block.Key);
            var w = Math.Max(0, block.W * step - Gap);
            child.Measure(new Size(w, double.PositiveInfinity));
            var natural = child.DesiredSize.Height;
            var height = item is { Height: > 0 } ? item.Height : natural;
            stacked.Add(new SpotlightBlockMath.Stacked(block.X, block.W, height, item is { Height: <= 0, Grows: > 0 } ? natural : 0, item?.Grows ?? 0, item?.Stretch ?? false));
            placed.Add((block, child));
        }
        var at = SpotlightBlockMath.Stack(stacked, Gap, Viewport);
        _places.Clear();
        var shown = new List<SpotlightBlockMath.Block>();
        double bottom = 0;
        for (var i = 0; i < placed.Count; i++)
        {
            var (block, child) = placed[i];
            var rect = new Rect(block.X * step, at[i].Top, Math.Max(0, block.W * step - Gap), Math.Max(0, at[i].Height));
            _places[block.Key] = rect;
            shown.Add(new SpotlightBlockMath.Block(block.Key, new LayoutRect(rect.X, rect.Y, rect.Width, rect.Height), block.X, block.W));
            child.Measure(rect.Size);
            bottom = Math.Max(bottom, rect.Bottom);
        }
        foreach (var c in Children)
            if (!ReferenceEquals(c, _overlay) && (c.Tag is not string key || !_places.ContainsKey(key))) c.Measure(default);
        var changed = shown.Count != _shown.Count || shown.Zip(_shown).Any(p => p.First != p.Second);
        _shown = shown;
        PageWidth = width;
        _overlay?.Measure(new Size(width, Math.Max(bottom, Viewport)));
        if (changed) Avalonia.Threading.Dispatcher.UIThread.Post(() => Placed?.Invoke(), Avalonia.Threading.DispatcherPriority.Background);
        return new Size(width, bottom);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (!Arranged || _blocks is null)
        {
            double y = 0;
            var any = false;
            foreach (var c in Children)
            {
                if (ReferenceEquals(c, _overlay)) { c.Arrange(new Rect(0, 0, finalSize.Width, finalSize.Height)); continue; }
                if (!c.IsVisible) { c.Arrange(default); continue; }
                y += any ? Gap : 0;
                c.Arrange(new Rect(0, y, finalSize.Width, c.DesiredSize.Height));
                y += c.DesiredSize.Height;
                any = true;
            }
            return finalSize;
        }
        foreach (var c in Children)
        {
            if (ReferenceEquals(c, _overlay)) { c.Arrange(new Rect(0, 0, finalSize.Width, Math.Max(finalSize.Height, Viewport))); continue; }
            c.Arrange(c.Tag is string key && _places.TryGetValue(key, out var r) ? r : default);
        }
        return finalSize;
    }
}
