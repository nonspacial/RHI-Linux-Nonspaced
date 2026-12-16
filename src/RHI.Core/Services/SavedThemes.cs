// #332 (upstream 2.9.6.3 Services/SavedThemes.cs, ported): the user's saved colour themes (Settings › General › Language and
// appearance › Saved themes): named copies of Custom's colours, saved by hand (Save theme…) or when a theme code is imported.
// Pure logic so it can be tested; the desktop's ThemeSettingsPresenter is the UI's side.

namespace RHI.Core.Services;

/// <summary>A saved theme: its name and colours in <see cref="ThemePalette.ToCustomString"/> form.</summary>
public sealed class SavedTheme
{
    public string Name { get; set; } = "";
    public string Colors { get; set; } = "";
}

public static class SavedThemes
{
    public const int MaxNameLength = 40;

    /// <summary>Nameless or colourless entries and later duplicates of a name (case ignored) dropped; names cleaned (upstream Parse).</summary>
    public static List<SavedTheme> Normalize(IEnumerable<SavedTheme?>? themes)
    {
        var result = new List<SavedTheme>();
        foreach (var t in themes ?? [])
        {
            var name = CleanName(t?.Name);
            if (name.Length == 0 || string.IsNullOrWhiteSpace(t!.Colors) || Find(result, name) != null) continue;
            result.Add(new SavedTheme { Name = name, Colors = t.Colors.Trim() });
        }
        return result;
    }

    /// <summary>Trimmed, inner whitespace runs collapsed to one space, at most <see cref="MaxNameLength"/> characters.</summary>
    public static string CleanName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var clean = string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return clean.Length > MaxNameLength ? clean[..MaxNameLength].TrimEnd() : clean;
    }

    public static SavedTheme? Find(IEnumerable<SavedTheme> themes, string? name) =>
        themes.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary><paramref name="baseName"/>, or "baseName 2", "baseName 3", … when that name is taken.</summary>
    public static string UniqueName(IEnumerable<SavedTheme> themes, string baseName, string fallback = "My theme")
    {
        var list = themes as IList<SavedTheme> ?? themes.ToList();
        baseName = CleanName(baseName);
        if (baseName.Length == 0) baseName = CleanName(fallback);
        if (Find(list, baseName) == null) return baseName;
        for (var n = 2; ; n++)
        {
            var suffix = " " + n;
            var stem = baseName.Length + suffix.Length > MaxNameLength ? baseName[..(MaxNameLength - suffix.Length)].TrimEnd() : baseName;
            var candidate = stem + suffix;
            if (Find(list, candidate) == null) return candidate;
        }
    }

    /// <summary>Adds a theme, or replaces the colours of the one with the same name (keeping its place in the list).</summary>
    public static SavedTheme AddOrReplace(List<SavedTheme> themes, string name, ThemePalette palette)
    {
        name = CleanName(name);
        if (name.Length == 0) throw new ArgumentException("A saved theme needs a name", nameof(name));
        if (Find(themes, name) is { } existing)
        {
            existing.Colors = palette.ToCustomString();
            return existing;
        }
        var theme = new SavedTheme { Name = name, Colors = palette.ToCustomString() };
        themes.Add(theme);
        return theme;
    }

    /// <summary>False when the new name is empty or another saved theme already has it (a change of case alone is allowed).</summary>
    public static bool TryRename(List<SavedTheme> themes, SavedTheme theme, string newName)
    {
        newName = CleanName(newName);
        if (newName.Length == 0) return false;
        var other = Find(themes, newName);
        if (other != null && !ReferenceEquals(other, theme)) return false;
        theme.Name = newName;
        return true;
    }

    public static ThemePalette PaletteOf(SavedTheme theme) => ThemePalette.ParseCustom(theme.Colors, ThemePalette.Default);

    /// <summary>True when the saved theme has exactly these colours (compared in saved form, so key order and case don't matter).</summary>
    public static bool Matches(SavedTheme theme, string? customColours) =>
        !string.IsNullOrWhiteSpace(customColours)
        && string.Equals(PaletteOf(theme).ToCustomString(),
            ThemePalette.ParseCustom(customColours, ThemePalette.Default).ToCustomString(), StringComparison.OrdinalIgnoreCase);

    /// <summary>A copy of the list (the settings in use are never changed in place).</summary>
    public static List<SavedTheme> Copy(IEnumerable<SavedTheme> themes) => themes.Select(t => new SavedTheme { Name = t.Name, Colors = t.Colors }).ToList();
}
