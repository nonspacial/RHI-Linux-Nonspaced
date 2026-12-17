using RHI.Core.Services;

namespace RHI.Core.Tests;

/// <summary>#301: upstream 2.9.3 colour themes — the colour mapping, presets and the saved Custom string (upstream ThemePaletteTests at RHI-2.9.4, ported).</summary>
public sealed class ThemePaletteTests
{
    private static ThemeColor H(string hex) => ThemePalette.Hex(hex);

    [Fact]
    public void Custom_string_round_trips()
    {
        var p = ThemePresets.Find("Kiro")!.Palette;
        var back = ThemePalette.ParseCustom(p.ToCustomString(), ThemePalette.Default);
        foreach (var (key, _) in ThemePalette.CustomKeys)
            Assert.Equal(p.Get(key), back.Get(key));
    }

    [Fact]
    public void Saved_violet_opens_as_kiro()
    {
        Assert.Equal("Kiro", ThemePresets.Find("Violet")!.Id);
        Assert.Equal(ThemePresets.Find("Kiro")!.Palette, ThemePresets.Resolve("Violet", null));
    }

    [Fact]
    public void Custom_string_ignores_bad_parts()
    {
        var p = ThemePalette.ParseCustom("Background=#000000;Nonsense=#FFFFFF;Text=notacolour;Accent", ThemePalette.Default);
        Assert.Equal(H("#000000"), p.Background);
        Assert.Equal(ThemePalette.Default.Text, p.Text);
        Assert.Equal(ThemePalette.Default.Accent, p.Accent);
    }

    [Fact]
    public void Resolve_unknown_or_empty_falls_back_to_default()
    {
        Assert.Equal(ThemePalette.Default, ThemePresets.Resolve("NoSuchTheme", null));
        Assert.Equal(ThemePalette.Default, ThemePresets.Resolve(null, null));
        Assert.Equal(ThemePalette.Default, ThemePresets.Resolve("Custom", ""));
    }

    [Fact]
    public void Presets_have_unique_ids_and_readable_text()
    {
        Assert.Equal(ThemePresets.All.Count, ThemePresets.All.Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var p in ThemePresets.All)
            Assert.True(ThemeColorMapper.Contrast(p.Palette.Text, p.Palette.Background) >= 7, p.Id);
    }
}
