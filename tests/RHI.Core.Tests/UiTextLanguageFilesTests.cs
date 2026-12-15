using RHI.Desktop.Localization;

namespace RHI.Core.Tests;

/// <summary>
/// #328: the desktop's code keys (T("Ui.Language"), {DynamicResource …}) read the language files: upstream's keys where the
/// English is upstream's, RHI Linux's own "Code.Key|English" keys otherwise, and the platform messages' keys, each
/// English where a language lacks it.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class UiTextLanguageFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-uitext-{Guid.NewGuid():N}");

    public void Dispose()
    {
        Language.Forget();
        UiLocalizationService.Apply("en-US");
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void MissingKey_ShowsEnglish()
    {
        using var folders = Language.UseFoldersForTests(Path.Combine(_root, "drop"), Path.Combine(_root, "dl"));
        // An RHI Linux key the German file doesn't have (Linux-only text stays English there)...
        var linuxOnly = UiLocalizationService.Keys.First(k => UiLocalizationService.FileKey(k).Contains('|')
                                                               && !Language.Strings("de").ContainsKey(UiLocalizationService.FileKey(k)));
        Assert.Equal(UiLocalizationService.TextFor("en-US", linuxOnly), UiLocalizationService.TextFor("de", linuxOnly));
        Assert.NotEqual(UiLocalizationService.TextFor("en-US", linuxOnly), UiLocalizationService.TextFor("pt-BR", linuxOnly));
        // ... an upstream key it does have ...
        Assert.Equal("Sprache", UiLocalizationService.TextFor("de", "Ui.Language"));
        // ... and a key that is in no file at all.
        Assert.Equal("Nowhere.Key", UiLocalizationService.TextFor("de", "Nowhere.Key"));
        Assert.Equal("Not in any file", UiLocalizationService.TextFor("de", "Not in any file"));
    }

    [Fact]
    public void UpstreamKeys_UseUpstreamsTranslations()
    {
        // Settings › General: our "General" is upstream's key, so every upstream language translates it.
        foreach (var (code, text) in new[] { ("de", "Allgemein"), ("pt-BR", "Geral"), ("en-US", "General") })
            Assert.Equal(text, UiLocalizationService.TextFor(code, "Set.SectionGeneral"));
        Assert.Equal("General", UiLocalizationService.FileKey("Set.SectionGeneral"));
    }

    [Fact]
    public void PlatformMessages_FollowTheLanguage_EnglishWhereAFileLacksThem()
    {
        var drop = Directory.CreateDirectory(Path.Combine(_root, "drop")).FullName;
        using var folders = Language.UseFoldersForTests(drop, Path.Combine(_root, "dl"));
        const string english = "Game binary directory is not known yet.";
        Assert.Equal("O diretório de binários do jogo ainda não é conhecido.", UiLocalizationService.PresentFor("pt-BR", english));
        Assert.Equal(english, UiLocalizationService.PresentFor("de", english)); // German has no platform text yet: English
        // A message the services still write in Portuguese is English in German too, never Portuguese.
        Assert.Equal("Invalid GPU generation: 7.", UiLocalizationService.PresentFor("de", "Geração de GPU inválida: 7."));

        // A translator's file translates it, and a fragment inside a longer line.
        File.WriteAllText(Path.Combine(drop, "de.json"), $$"""
            { "_language": "Deutsch",
              "platform.exact|{{english}}": "Der Spielordner ist noch nicht bekannt.",
              "platform.pt|Invalid GPU generation: {0}.": "Ungültige GPU-Generation: {0}." }
            """);
        Language.Forget();
        Assert.Equal("Der Spielordner ist noch nicht bekannt.", UiLocalizationService.PresentFor("de", english));
        Assert.Equal("Ungültige GPU-Generation: 7.", UiLocalizationService.PresentFor("de", "Geração de GPU inválida: 7."));
    }
}
