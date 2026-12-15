using RHI.Desktop.Localization;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.ViewModels;

/// <summary>One language the Language row offers: its file's code and its own name ("Deutsch (22%)"), shown as the name.
/// The row binds the choice itself, so two files with the same name still save the one picked (review S8).</summary>
public sealed record LanguageChoice(string Code, string Label)
{
    public override string ToString() => Label;

    /// <summary>The setting saved for it: the file's code, <see cref="LinuxAppSettings.EnglishUiLanguage"/> for English.</summary>
    public string Setting => LinuxAppSettings.UiLanguageSetting(Code);
}

/// <summary>
/// #328 (upstream SettingsHandler.Language): Settings › General › Language and appearance and the first-run choice list
/// English and every language file RHI has, by the language's own name, with the share translated when it is partial.
/// </summary>
public static class LanguageChoices
{
    public static IReadOnlyList<LanguageChoice> Load() => Language.Available().Select(l => new LanguageChoice(l.Code, Label(l))).ToArray();

    /// <summary>"Français (64%)"; English and complete languages without the %.</summary>
    public static string Label(Language.LanguageInfo language)
        => language.Percent is >= 0 and < 100 ? $"{language.Name} ({language.Percent}%)" : language.Name;

    /// <summary>The choice a saved setting resolves to ("" = the system language), else English.</summary>
    public static LanguageChoice ChoiceFor(IReadOnlyList<LanguageChoice> choices, string? setting)
    {
        var code = UiLocalizationService.LanguageCode(setting);
        return choices.FirstOrDefault(c => c.Code.Equals(code, StringComparison.OrdinalIgnoreCase)) ?? choices[0];
    }
}
