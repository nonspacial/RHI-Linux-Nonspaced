namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// #359 (upstream 2.9.6.10 <c>VrrCaps</c>): VRR frame rate cap presets worked out the way ReLimiter does, so RHI's lists
/// and ReLimiter's own "VRR Cap" pick the same number. Linux: the exact refresh rates come from the monitors RHI reads
/// (KScreen, Mutter, wlroots or xrandr; #371), where upstream asks Windows' display configuration.
/// </summary>
public static class VrrCaps
{
    /// <summary>Refresh rates offered in the VRR preset lists.</summary>
    private static readonly int[] NominalHz = [60, 75, 100, 120, 144, 165, 180, 200, 240, 280, 300, 360, 480, 500];

    /// <summary>
    /// ReLimiter's Reflex VRR cap: hz - hz²/3600, rounded down (its src/osd.cpp). ReLimiter uses the display's exact rate,
    /// so a "240 Hz" mode running at 239.96 Hz gives 223, not 224.
    /// </summary>
    public static int Cap(double hz) => hz > 1.0 ? (int)(hz - hz * hz / 3600.0) : 0;

    /// <summary>
    /// One preset per common refresh rate. Where a display runs at that rate (rounded), its exact rate is used, so the
    /// preset matches what ReLimiter works out on that display; the lowest wins when several do.
    /// </summary>
    public static IReadOnlyList<(int Fps, int Hz)> Presets(IEnumerable<double> displayRates)
    {
        var rates = displayRates.Where(rate => double.IsFinite(rate) && rate >= 1.0).ToList();
        var list = new List<(int Fps, int Hz)>(NominalHz.Length);
        foreach (var hz in NominalHz)
        {
            var exact = rates.Where(r => (int)Math.Round(r) == hz).ToList();
            var fps = exact.Count > 0 ? exact.Min(Cap) : Cap(hz);
            list.Add((fps, hz));
        }
        return list;
    }
}
