using Avalonia;
using Avalonia.Controls;

namespace RHI.Desktop.Views.Overlay;

/// <summary>
/// w15/overlay (#403, upstream <c>SeparatedWrapPanel</c>, issue #195): text parts left to right with a separator between
/// them, a whole part moving to the next line when it doesn't fit; a separator only between two parts on the same line, so
/// a wrapped line never starts or ends with "·" ("310.9.16 · NVIDIA recommended preset" / "· 75% scale").
/// Children alternate part, separator, part (odd indexes are separators).
/// </summary>
internal sealed class SeparatedWrapPanel : Panel
{
    public double LineSpacing { get; set; } = 2;

    private readonly List<(int Index, Rect Rect)> _placed = [];

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children) child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        return Place(availableSize.Width);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Place(finalSize.Width);
        var shown = new HashSet<int>();
        foreach (var (index, rect) in _placed) { Children[index].Arrange(rect); shown.Add(index); }
        for (int i = 0; i < Children.Count; i++)
            if (!shown.Contains(i)) Children[i].Arrange(default); // a separator at a line break
        return finalSize;
    }

    /// <summary>Where every part and separator goes for this width (upstream's Layout).</summary>
    internal Size Place(double width)
    {
        _placed.Clear();
        double x = 0, y = 0, lineHeight = 0, widest = 0;
        for (int i = 0; i < Children.Count; i += 2)
        {
            var part = Children[i].DesiredSize;
            if (i > 0)
            {
                var sep = Children[i - 1].DesiredSize;
                if (x + sep.Width + part.Width <= width || double.IsInfinity(width))
                {
                    _placed.Add((i - 1, new Rect(x, y, sep.Width, sep.Height)));
                    x += sep.Width;
                }
                else
                {
                    y += lineHeight + LineSpacing;
                    x = 0;
                    lineHeight = 0;
                }
            }
            // A part wider than the line gets the whole line (its TextBlock wraps inside it)
            double w = Math.Min(part.Width, double.IsInfinity(width) ? part.Width : Math.Max(width - x, 0));
            _placed.Add((i, new Rect(x, y, w, part.Height)));
            x += w;
            lineHeight = Math.Max(lineHeight, part.Height);
            widest = Math.Max(widest, x);
        }
        return new Size(double.IsInfinity(width) ? widest : Math.Min(widest, width), y + lineHeight);
    }

    /// <summary>The children placed on the last layout (tests: no separator starts a line).</summary>
    internal IReadOnlyList<(int Index, Rect Rect)> Placed => _placed;
}
