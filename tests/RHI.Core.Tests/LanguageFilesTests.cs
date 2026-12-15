using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Paths;

namespace RHI.Core.Tests;

/// <summary>
/// #328 (upstream RHI 2.9.6.4–2.9.6.10 Services/Localization.cs, RenoDXCommander.Tests/LocalizationTests.cs and the
/// checks of tools/i18n.py): one JSON file per language, per-string English fallback, placeholders, the names that are
/// never translated, drop-in and downloaded files over the embedded ones, and the system language as the default.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class LanguageFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-lang-{Guid.NewGuid():N}");

    public void Dispose()
    {
        Language.Use(Language.English);
        Language.Forget();
        UiLocalizationService.Apply("en-US");
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static string LanguagesFolder => Path.Combine(LocalizationKeyUsageTests.RepoRoot(), "src", "RHI.Desktop", "Languages");

    private static void UseJson(string code, string json)
        => Language.UseForTests(code, Language.Parse(json, "test") ?? throw new InvalidOperationException("bad test json"));

    // ── Upstream's LocalizationTests ───────────────────────────────────────────────

    [Theory]
    [InlineData("de", true)]
    [InlineData("fr", true)]
    [InlineData("zh-CN", true)]
    [InlineData("pt-BR", true)]
    [InlineData("sr-Latn", true)]
    [InlineData("de.backup-2026-12-02", false)]
    [InlineData("de (old)", false)]
    [InlineData("german", false)]
    [InlineData("de_DE", false)]
    [InlineData("", false)]
    public void IsLanguageCode_AcceptsCodesOnly(string name, bool expected) => Assert.Equal(expected, Language.IsLanguageCode(name));

    [Fact]
    public void English_ReturnsTheEnglish()
    {
        Language.Use(Language.English);
        Assert.Equal("Updates", Language.L("Updates"));
        Assert.Equal("Installed ReShade in Hades", Language.L("Installed ReShade in {0}", "Hades"));
        Assert.Equal("Refresh", Language.L("Ui.Refresh|Refresh")); // an RHI Linux key: the part after "Code.Key|"
        Assert.False(Language.IsTranslated);
    }

    [Fact]
    public void Translation_IsUsed_AndMissingOrEmptyFallBackToEnglish()
    {
        UseJson("fr", """{ "_language": "Français", "Updates": "Mises à jour", "Install": "" }""");
        Assert.Equal("Mises à jour", Language.L("Updates"));
        Assert.Equal("Install", Language.L("Install"));   // empty = not translated yet
        Assert.Equal("Remove", Language.L("Remove"));     // not in the file
        Assert.True(Language.IsTranslated);
    }

    [Fact]
    public void Placeholders_AreFilled_InTheTranslation()
    {
        UseJson("fr", """{ "Installed {0} in {1}": "{1} : {0} installé" }""");
        Assert.Equal("Hades : ReShade installé", Language.L("Installed {0} in {1}", "ReShade", "Hades"));
    }

    [Fact]
    public void BrokenTranslationPlaceholders_FallBackToEnglish()
    {
        UseJson("fr", """{ "Installed {0}": "{0} installé {1}", "Saved {0}": "Enregistré {0" }""");
        Assert.Equal("Installed ReShade", Language.L("Installed {0}", "ReShade"));
        Assert.Equal("Saved x", Language.L("Saved {0}", "x"));
    }

    [Fact]
    public void NoArgs_LeavesBracesAlone()
    {
        UseJson("fr", """{ "Use {braces}": "Utiliser {accolades}" }""");
        Assert.Equal("Utiliser {accolades}", Language.L("Use {braces}"));
    }

    [Fact]
    public void Context_UsesItsOwnKey_ElseEnglish()
    {
        UseJson("de", """{ "Off": "Aus", "shader mode|Off": "Deaktiviert" }""");
        Assert.Equal("Deaktiviert", Language.Lc("shader mode", "Off"));
        Assert.Equal("On", Language.Lc("shader mode", "On"));
        Assert.Equal("Aus", Language.L("Off"));
    }

    [Fact]
    public void Plural_PicksTheForm_AndTranslatesIt()
    {
        UseJson("fr", """{ "1 game": "1 jeu", "{0} games": "{0} jeux" }""");
        Assert.Equal("1 jeu", Language.Plural(1, "1 game", "{0} games"));
        Assert.Equal("3 jeux", Language.Plural(3, "1 game", "{0} games"));
        Language.Use(Language.English);
        Assert.Equal("0 games", Language.Plural(0, "1 game", "{0} games"));
    }

    [Fact]
    public void Parse_ReadsInfoKeys_AndIgnoresNonText()
    {
        var f = Language.Parse("""
            { "_language": " Français ", "_translators": ["Ilithy", "", 3], "_storage_ folder deleted.": "x",
              "A": "a", "B": 5, "C": null, }
            """, "test");
        Assert.NotNull(f);
        Assert.Equal("Français", f!.Name);
        Assert.Equal(["Ilithy"], f.Translators);
        // Only _language / _translators are file info: UI text can start with "_"
        Assert.Equal(["A", "_storage_ folder deleted."], f.Strings.Keys.OrderBy(k => k, StringComparer.Ordinal));
    }

    [Fact]
    public void Overlay_DownloadedWins_EmbeddedFillsGaps()
    {
        var embedded = Language.Parse("""{ "_language": "Deutsch", "_translators": ["A"], "Old": "alt", "Both": "eingebaut", "Kept": "bleibt" }""", "e")!;
        var downloaded = Language.Parse("""{ "_language": "Deutsch", "Both": "neu", "Kept": "", "New": "neu2" }""", "d")!;
        var f = Language.Overlay(embedded, downloaded)!;
        Assert.Equal("neu", f.Strings["Both"]);      // downloaded fix wins
        Assert.Equal("bleibt", f.Strings["Kept"]);   // empty download doesn't wipe a translation
        Assert.Equal("alt", f.Strings["Old"]);       // dropped on main, still used by this version
        Assert.Equal("neu2", f.Strings["New"]);
        Assert.Equal(["A"], f.Translators);          // downloaded file named nobody
        Assert.Same(embedded, Language.Overlay(embedded, null));
        Assert.Same(downloaded, Language.Overlay(null, downloaded));
    }

    [Theory]
    [InlineData("[1,2]")]
    [InlineData("{ not json")]
    public void Parse_RejectsWhatIsNotAnObject(string json) => Assert.Null(Language.Parse(json, "test"));

    [Theory]
    [InlineData("fr-FR", "fr")]
    [InlineData("fr-CA", "fr")]
    [InlineData("pt-BR", "pt-BR")]
    [InlineData("pt-PT", "pt-BR")]
    [InlineData("zh-CN", "zh-CN")]
    [InlineData("zh-Hans-CN", "zh-CN")]
    [InlineData("zh-TW", "zh-TW")]
    [InlineData("zh-HK", "zh-TW")]
    [InlineData("en-GB", null)]
    [InlineData("de-DE", null)]
    public void MatchCulture_FindsTheBestFile(string culture, string? expected)
        => Assert.Equal(expected, Language.MatchCulture(new CultureInfo(culture), ["fr", "pt-BR", "zh-CN", "zh-TW"]));

    [Fact]
    public void Pseudo_IsLonger_Accented_AndKeepsPlaceholders()
    {
        var p = Language.PseudoText("Install {0} now");
        Assert.StartsWith("[", p);
        Assert.Contains("{0}", p);
        Assert.Contains("Îñštáll", p);
        Assert.True(p.Length > "Install {0} now".Length * 1.3);
    }

    // ── The system language (LANG / LC_MESSAGES), RHI Linux's "follow Windows" ─────

    [Theory]
    [InlineData(null, null, "de_DE.UTF-8", null, "de")]
    [InlineData(null, "fr_FR.UTF-8", "de_DE.UTF-8", null, "fr")]          // LC_MESSAGES over LANG
    [InlineData("ru_RU.UTF-8", "fr_FR.UTF-8", "de_DE.UTF-8", null, "ru")] // LC_ALL over both
    [InlineData(null, null, "pt_PT.UTF-8@euro", null, "pt-BR")]           // the same language's file
    [InlineData(null, null, "zh_CN.UTF-8", null, "zh-CN")]
    [InlineData(null, null, "en_GB.UTF-8", null, "en")]                    // English is a language RHI has
    [InlineData(null, null, "de_DE.UTF-8", "en_US:de", "en")]              // ... and stops the search
    [InlineData(null, null, "de_DE.UTF-8", "fr:de", "fr")]                 // gettext's LANGUAGE list comes first
    [InlineData(null, null, "C", "fr", "en")]                              // ... but not under the C locale
    [InlineData(null, null, "ja_JP.UTF-8", null, "en")]                    // no file: English
    [InlineData(null, null, null, null, "en")]
    public void SystemLanguage_FollowsTheLocale_AsGettextReadsIt(string? lcAll, string? lcMessages, string? lang, string? language, string expected)
    {
        var env = new Dictionary<string, string> { ["HOME"] = _root };
        if (lcAll is not null) env["LC_ALL"] = lcAll;
        if (lcMessages is not null) env["LC_MESSAGES"] = lcMessages;
        if (lang is not null) env["LANG"] = lang;
        if (language is not null) env["LANGUAGE"] = language;
        using (LinuxPaths.UseEnvironmentInThisFlow(env))
            Assert.Equal(expected, Language.SystemLanguage(["de", "fr", "pt-BR", "ru", "zh-CN"]));
    }

    [Fact]
    public void Resolve_SavedLanguage_ElseTheSystemLanguage()
    {
        using var folders = Language.UseFoldersForTests(Path.Combine(_root, "drop"), Path.Combine(_root, "dl"));
        using (LinuxPaths.UseEnvironmentInThisFlow(new Dictionary<string, string> { ["HOME"] = _root, ["LANG"] = "fr_FR.UTF-8" }))
        {
            Assert.Equal("de", Language.Resolve("de"));
            Assert.Equal("pt-BR", Language.Resolve("pt-PT"));
            Assert.Equal("en", Language.Resolve("en-US"));
            Assert.Equal("fr", Language.Resolve(""));      // never chosen: the system's
            Assert.Equal("fr", Language.Resolve("xx-YY")); // a language whose file is gone: the system's
        }
    }

    // ── Files: drop-in and downloaded over embedded ───────────────────────────────

    [Fact]
    public void DropInFile_WinsOverTheEmbeddedOne_AndANewLanguageIsListedAtOnce()
    {
        var drop = Directory.CreateDirectory(Path.Combine(_root, "drop")).FullName;
        var dl = Directory.CreateDirectory(Path.Combine(_root, "dl")).FullName;
        using var folders = Language.UseFoldersForTests(drop, dl);
        Assert.DoesNotContain(Language.Available(), l => l.Code == "es");

        File.WriteAllText(Path.Combine(drop, "de.json"), """{ "_language": "Deutsch (Test)", "Language": "Sprache (Test)" }""");
        File.WriteAllText(Path.Combine(dl, "es.json"), """{ "_language": "Español", "_translators": ["Ana"], "Language": "Idioma" }""");
        File.WriteAllText(Path.Combine(drop, "de.backup.json"), "{}"); // not a language code: never listed

        var available = Language.Available();
        Assert.Contains(available, l => l.Code == "es" && l.Name == "Español");
        Assert.Contains(available, l => l.Code == "de" && l.Name == "Deutsch (Test)");
        Assert.DoesNotContain(available, l => l.Code.StartsWith("de.", StringComparison.Ordinal));
        Assert.Equal("English", available[0].Name);
        Assert.Contains(Language.Credits(), c => c.Language == "Español" && c.Translators.SequenceEqual(["Ana"]));

        Assert.Equal("Sprache (Test)", Language.TextIn("de", "Language"));
        Assert.Equal("Updates", Language.TextIn("de", "Updates")); // the drop-in replaces the file: the rest is English
        Assert.Equal("Idioma", Language.TextIn("es", "Language"));
    }

    [Fact]
    public void DownloadedFile_IsLaidOverTheEmbeddedOne()
    {
        var dl = Directory.CreateDirectory(Path.Combine(_root, "dl")).FullName;
        using var folders = Language.UseFoldersForTests(Path.Combine(_root, "drop"), dl);
        var embeddedGeneral = Language.TextIn("de", "General");
        Assert.Equal("Allgemein", embeddedGeneral);
        Language.Forget();

        File.WriteAllText(Path.Combine(dl, "de.json"), """{ "_language": "Deutsch", "Language": "Sprache (neu)" }""");
        Assert.Equal("Sprache (neu)", Language.TextIn("de", "Language"));
        Assert.Equal(embeddedGeneral, Language.TextIn("de", "General")); // the embedded copy fills what the download lacks
    }

    [Fact]
    public void PlatformConstants_HaveTheirKeysInEnJson()
    {
        // Platform messages used to be paired by constant in C#; the pairs are en.json keys now, so a renamed constant or a
        // changed text without its key goes red here.
        var template = Language.Template();
        var assembly = typeof(RHI.Platform.Linux.Settings.LinuxAppSettings).Assembly;
        var problems = new List<string>();
        foreach (var line in File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "platform-message-constants.txt")))
        {
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var value = Resolve(assembly, line) as string;
            if (value is null) problems.Add($"{line}: not found");
            else if (!template.ContainsKey("platform|" + value) && !template.ContainsKey("platform.exact|" + value)) problems.Add($"{line}: no en.json key for \"{value}\"");
        }
        Assert.Empty(problems);
    }

    /// <summary>"Namespace.Type.Field" or "Namespace.Type.Field.Property" (DownloadSources.X.RefusalPrefix): its value.</summary>
    private static object? Resolve(Assembly assembly, string path)
    {
        var parts = path.Split('.');
        for (var cut = parts.Length - 1; cut > 0; cut--)
        {
            if (assembly.GetType(string.Join('.', parts[..cut])) is not { } type) continue;
            object? value = null;
            foreach (var member in parts[cut..])
            {
                const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
                var owner = value?.GetType() ?? type;
                var target = value;
                value = owner.GetField(member, any) is { } field ? field.GetValue(target)
                    : owner.GetProperty(member, any) is { } property ? property.GetValue(target) : null;
                if (value is null) return null;
            }
            return value;
        }
        return null;
    }

    // ── tools/i18n.py's checks, over every shipped language file ──────────────────

    private static string[] ShippedCodes()
        => Directory.EnumerateFiles(LanguagesFolder, "*.json").Select(Path.GetFileNameWithoutExtension).OfType<string>()
            .Where(code => code is not ("en" or "languages")).Order(StringComparer.Ordinal).ToArray();

    public static TheoryData<string> ShippedLanguages() => new(ShippedCodes());

    [Fact]
    public void TheShippedLanguages_AreUpstreamsSix_AndTheDownloadListNamesEachOne()
    {
        var shipped = ShippedCodes();
        Assert.Equal(["de", "fr", "pt-BR", "ru", "sco", "zh-CN"], shipped);
        using var index = JsonDocument.Parse(File.ReadAllText(Path.Combine(LanguagesFolder, "languages.json")));
        var listed = index.RootElement.GetProperty("languages").EnumerateArray().Select(c => c.GetString()).ToArray();
        Assert.Equal(shipped, listed);
        // Every shipped file is built into RHI as a language (en.json as the template only).
        using var folders = Language.UseFoldersForTests(Path.Combine(Path.GetTempPath(), "rhi-no-such-" + Guid.NewGuid().ToString("N")), Path.Combine(Path.GetTempPath(), "rhi-no-such-" + Guid.NewGuid().ToString("N")));
        Assert.Equal(shipped, Language.AvailableCodes());
    }

    [Theory]
    [MemberData(nameof(ShippedLanguages))]
    public void LanguageFile_PassesUpstreamsChecks(string code) => Assert.Empty(Check(code, File.ReadAllText(Path.Combine(LanguagesFolder, code + ".json"))));

    [Fact]
    public void EnJson_IsEveryKeyWithItsOwnEnglish()
    {
        var (en, dupes) = Read(File.ReadAllText(Path.Combine(LanguagesFolder, "en.json")));
        Assert.Empty(dupes);
        Assert.Equal("", en["_language"].GetString());
        var problems = en.Where(p => p.Key is not ("_language" or "_translators"))
            .Where(p => p.Value.ValueKind != JsonValueKind.String || p.Value.GetString() != Language.EnglishOf(p.Key) || p.Value.GetString() != EnglishPart(p.Key))
            .Select(p => p.Key).ToArray();
        Assert.Empty(problems);
    }

    [Fact]
    public void PtBr_TranslatesEveryKey()
    {
        var missing = Language.Template().Keys.Where(k => !Language.Strings("pt-BR").TryGetValue(k, out var t) || t.Length == 0).ToArray();
        Assert.True(missing.Length == 0, "pt-BR lacks:\n" + string.Join("\n", missing));
    }

    /// <summary>The checks red on a file that breaks them (each rule seen to fail). TWO is an en.json key with {0} and
    /// {1}, PLAIN one without placeholders.</summary>
    [Theory]
    [InlineData("""{ "_language": "Deutsch", "Not a key RHI has": "x" }""", "isn't in en.json")]
    [InlineData("""{ "_language": "Deutsch", "TWO": "{0} installiert" }""", "keep the same {0}")]
    [InlineData("""{ "_language": "Deutsch", "PLAIN": "Aktualisierungen {0}" }""", "can't have them")]
    [InlineData("""{ "_language": "Deutsch", "TWO": "{0} in {1" }""", "a { or }")]
    [InlineData("""{ "_language": "Deutsch", "PLAIN": "Jetzt", "PLAIN": "Neustart" }""", "twice")]
    [InlineData("""{ "_language": "", "PLAIN": "Aktualisierungen" }""", "_language")]
    [InlineData("""{ "_language": "Deutsch", "_translators": "Ana" }""", "_translators")]
    [InlineData("""{ "_language": "Deutsch", "PLAIN": 5 }""", "must be text")]
    public void Check_RejectsABrokenFile(string json, string problem)
    {
        var template = Language.Template();
        var two = template.First(kv => FormatItems(kv.Value) is ["0", "1"] && !kv.Value.Contains('"')).Key;
        var plain = template.First(kv => FormatItems(kv.Value) is [] && !kv.Value.Contains('"') && !Glossary().Any(g => kv.Value.Contains(g.Term))).Key;
        json = json.Replace("\"TWO\"", JsonSerializer.Serialize(two)).Replace("\"PLAIN\"", JsonSerializer.Serialize(plain));
        Assert.Contains(Check("de", json), p => p.Contains(problem, StringComparison.Ordinal));
        // The same file with the rule kept passes (so the row above fails for its own reason only).
        Assert.Empty(Check("de", JsonSerializer.Serialize(new Dictionary<string, string> { ["_language"] = "Deutsch", [two] = "{1}: {0}", [plain] = "x" })));
    }

    [Fact]
    public void Check_RejectsATranslatedProductName_ExceptWhereTheGlossarySaysItIsAWord()
    {
        var key = Language.Template().First(kv => kv.Value.Contains("ReShade", StringComparison.Ordinal) && !kv.Key.StartsWith("platform", StringComparison.Ordinal)).Key;
        Assert.Contains(Check("de", JsonSerializer.Serialize(new Dictionary<string, string> { ["_language"] = "Deutsch", [key] = "Reschattierung" })),
            p => p.Contains("keep \"ReShade\"", StringComparison.Ordinal));
        // The Settings card "Windows" is the app's windows: pt-BR's "Janelas" is right there.
        Assert.Empty(Check("pt-BR", JsonSerializer.Serialize(new Dictionary<string, string> { ["_language"] = "Português", ["Set.CardWindows|Windows"] = "Janelas" })));
        var windows = Language.Template().First(kv => kv.Value.Contains("Windows game", StringComparison.Ordinal)).Key; // the OS there
        Assert.Contains(Check("pt-BR", JsonSerializer.Serialize(new Dictionary<string, string> { ["_language"] = "Português", [windows] = "jogo de Janelas" })),
            p => p.Contains("keep \"Windows\"", StringComparison.Ordinal));
    }

    [Fact]
    public void ImportUpstream_UpstreamsTranslationWins_OnSharedKeys_OursStaysWhereUpstreamHasNone()
    {
        // #328 review P1: "Reuse upstream's translations for shared strings" (pt-BR included), so each wave brings
        // upstream's fixes in; RHI Linux's own keys keep their text.
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"rhi-import-{Guid.NewGuid():N}")).FullName;
        try
        {
            var tools = Directory.CreateDirectory(Path.Combine(root, "tools")).FullName;
            File.Copy(Path.Combine(LocalizationKeyUsageTests.RepoRoot(), "tools", "i18n.py"), Path.Combine(tools, "i18n.py"));
            var ours = Directory.CreateDirectory(Path.Combine(root, "src", "RHI.Desktop", "Languages")).FullName;
            var up = Directory.CreateDirectory(Path.Combine(root, "up")).FullName;
            File.WriteAllText(Path.Combine(ours, "en.json"), """{ "_language": "", "_translators": [], "Settings": "Settings", "Updates": "Updates", "Ui.OpenPrefix|Open prefix": "Open prefix" }""");
            File.WriteAllText(Path.Combine(ours, "pt-BR.json"), """{ "_language": "Português (Brasil)", "_translators": ["wizardkof"], "Settings": "Configurações", "Updates": "Atualizações", "Ui.OpenPrefix|Open prefix": "Abrir prefixo" }""");
            File.WriteAllText(Path.Combine(up, "en.json"), """{ "_language": "", "Settings": "Settings", "Updates": "Updates" }""");
            File.WriteAllText(Path.Combine(up, "pt-BR.json"), """{ "_language": "Português (Brasil)", "_translators": ["Lagarto"], "Settings": "Ajustes", "Updates": "" }""");

            var start = new System.Diagnostics.ProcessStartInfo("python3") { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "-I", Path.Combine(tools, "i18n.py"), "import-upstream", up }) start.ArgumentList.Add(a);
            using (var p = System.Diagnostics.Process.Start(start)!)
            {
                var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                Assert.True(p.WaitForExit(60_000) && p.ExitCode == 0, output);
            }

            var pt = Read(File.ReadAllText(Path.Combine(ours, "pt-BR.json"))).File;
            Assert.Equal("Ajustes", pt["Settings"].GetString());            // upstream's wins on a shared key
            Assert.Equal("Atualizações", pt["Updates"].GetString());        // upstream has none: ours stays
            Assert.Equal("Abrir prefixo", pt["Ui.OpenPrefix|Open prefix"].GetString());
            Assert.Equal(["Lagarto", "wizardkof"], pt["_translators"].EnumerateArray().Select(t => t.GetString()));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>tools/i18n.py check, for one file: every key in en.json, placeholders as the English, names kept.</summary>
    private static List<string> Check(string code, string json)
    {
        var problems = new List<string>();
        (Dictionary<string, JsonElement> file, List<string> dupes) parsed;
        try { parsed = Read(json); }
        catch (JsonException ex) { return [$"{code}: not valid JSON ({ex.Message})"]; }
        var template = Language.Template();
        var terms = Glossary();
        problems.AddRange(parsed.dupes.Select(k => $"{code}: \"{k}\" is in the file twice"));
        if (!parsed.file.TryGetValue("_language", out var name) || name.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(name.GetString()))
            problems.Add($"{code}: \"_language\" must be the language's own name");
        if (parsed.file.TryGetValue("_translators", out var tr) && (tr.ValueKind != JsonValueKind.Array || tr.EnumerateArray().Any(t => t.ValueKind != JsonValueKind.String)))
            problems.Add($"{code}: \"_translators\" must be a list of names");
        foreach (var (key, value) in parsed.file)
        {
            if (key is "_language" or "_translators") continue;
            if (value.ValueKind != JsonValueKind.String) { problems.Add($"{code}: the value for \"{key}\" must be text"); continue; }
            if (!template.TryGetValue(key, out var english)) { problems.Add($"{code}: \"{key}\" isn't in en.json"); continue; }
            var text = value.GetString()!;
            if (text.Length == 0) continue;
            var enItems = FormatItems(english);
            if (enItems is { Count: > 0 })
            {
                var yours = FormatItems(text);
                if (yours is null) problems.Add($"{code}: \"{key}\": a {{ or }} that isn't part of {{0}} {{1}}...");
                else if (!yours.SequenceEqual(enItems)) problems.Add($"{code}: \"{key}\": keep the same {{0}} {{1}}... as the English");
            }
            else if (enItems is not null && FormatItems(text) is { Count: > 0 })
                problems.Add($"{code}: \"{key}\": the English has no {{0}} {{1}}..., so the translation can't have them either");
            foreach (var (term, exempt) in terms)
                if (!exempt.Any(e => Exempted(key, e))
                    && Regex.IsMatch(english, "(?<![A-Za-z])" + Regex.Escape(term) + "(?![A-Za-z])") && !text.Contains(term, StringComparison.Ordinal))
                    problems.Add($"{code}: \"{key}\": keep \"{term}\" as it is");
        }
        return problems;
    }

    /// <summary>tools/i18n.py exempted(): a code key ("Set.CardWindows") or the start of a key with its "|".</summary>
    private static bool Exempted(string key, string entry)
        => key == entry || key.StartsWith(entry + "|", StringComparison.Ordinal) || (entry.Contains('|') && key.StartsWith(entry, StringComparison.Ordinal));
    private static readonly Regex FormatItem = new(@"^(\d+)\s*(,\s*-?\d+\s*)?(:[^{}]*)?$");

    private static string EnglishPart(string key) => Language.KeyPrefix().Match(key) is { Success: true } m ? key[m.Length..] : key;

    /// <summary>The {0} / {1,5} / {0:P0} items, sorted; null when string.Format would throw (tools/i18n.py format_items).</summary>
    private static List<string>? FormatItems(string s)
    {
        var items = new List<string>();
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '{')
            {
                if (i + 1 < s.Length && s[i + 1] == '{') { i++; continue; }
                var end = s.IndexOf('}', i + 1);
                if (end < 0) return null;
                var body = s[(i + 1)..end];
                if (!FormatItem.IsMatch(body)) return null;
                items.Add(Regex.Replace(body, @"\s+", ""));
                i = end;
            }
            else if (s[i] == '}')
            {
                if (i + 1 < s.Length && s[i + 1] == '}') { i++; continue; }
                return null;
            }
        }
        items.Sort(StringComparer.Ordinal);
        return items;
    }

    private static List<(string Term, HashSet<string> Exempt)> Glossary()
        => File.ReadAllLines(Path.Combine(LanguagesFolder, "glossary.txt"), Encoding.UTF8)
            .Where(l => l.Trim().Length > 0 && !l.StartsWith('#'))
            .Select(l =>
            {
                var at = l.IndexOf(" ! ", StringComparison.Ordinal);
                return at < 0
                    ? (l.Trim(), new HashSet<string>())
                    : (l[..at].Trim(), l[(at + 3)..].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet());
            }).ToList();

    /// <summary>The file's properties as written, and the names written twice (JsonDocument keeps only one of them).</summary>
    private static (Dictionary<string, JsonElement> File, List<string> Dupes) Read(string json)
    {
        var dupes = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json), new JsonReaderOptions { AllowTrailingCommas = true });
        var depth = 0;
        while (reader.Read())
        {
            if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray) depth++;
            else if (reader.TokenType is JsonTokenType.EndObject or JsonTokenType.EndArray) depth--;
            else if (reader.TokenType == JsonTokenType.PropertyName && depth == 1 && !seen.Add(reader.GetString()!)) dupes.Add(reader.GetString()!);
        }
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("not one JSON object");
        var file = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var p in doc.RootElement.EnumerateObject()) file[p.Name] = p.Value.Clone();
        return (file, dupes);
    }
}
