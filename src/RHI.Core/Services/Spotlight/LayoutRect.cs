namespace RHI.Core.Services.Spotlight;

/// <summary>A rectangle for the Spotlight layout sums (upstream uses Windows.Foundation.Rect; RHI.Core has no UI types).</summary>
public readonly record struct LayoutRect(double X, double Y, double Width, double Height)
{
    public double Left => X;
    public double Top => Y;
    public double Right => X + Width;
    public double Bottom => Y + Height;
}

/// <summary>A point for the Spotlight layout sums (upstream: Windows.Foundation.Point).</summary>
public readonly record struct LayoutPoint(double X, double Y);
