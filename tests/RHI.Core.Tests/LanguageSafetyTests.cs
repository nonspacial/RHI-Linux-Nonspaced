using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.Views;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #328 review round 1: a downloaded or dropped-in language file can't break RHI. Bad placeholders never reach a format
/// call; a file with nothing usable never replaces a good copy; a malformed list never prunes; the platform messages are
/// matched on the built-in Portuguese; and the language in use keeps its strings until the next start.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class LanguageSafetyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-langsafe-{Guid.NewGuid():N}");
    private readonly IDisposable _folders;
    private readonly Fake _github = new();

    public LanguageSafetyTests()
    {
        Directory.CreateDirectory(DropIn);
        _folders = Language.UseFoldersForTests(DropIn, Downloaded);
    }

    private string DropIn => Path.Combine(_root, "drop");
    private string Downloaded => Path.Combine(_root, "dl");

    public void Dispose()
    {
        _folders.Dispose();
        Language.Use(Language.English);
        UiLocalizationService.Apply("en-US");
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private Task SyncAsync() => LanguageUpdateService.SyncAsync(new HttpClient(_github));

    private static string Json(Dictionary<string, string> strings, string name = "Deutsch")
        => JsonSerializer.Serialize(new Dictionary<string, object> { ["_language"] = name }.Concat(strings.Select(kv => KeyValuePair.Create(kv.Key, (object)kv.Value)))
            .ToDictionary(kv => kv.Key, kv => kv.Value));

    // ── S1: placeholders ──────────────────────────────────────────────────────────

    [Fact]
    public async Task ADownloadedEntryWithBadPlaceholders_IsDropped_TheRestKept()
    {
        var summary = UiLocalizationService.FileKey("Ui.UpdateAllSummary");
        _github.Files["languages.json"] = """{ "languages": ["de"] }""";
        _github.Files["de.json"] = Json(new() { [summary] = "Alles: {0} {9}", ["Language"] = "Sprache (main)" });

        await SyncAsync();

        Assert.Equal("Sprache (main)", Language.TextIn("de", "Language"));
        Assert.NotEqual("Alles: {0} {9}", Language.TextIn("de", summary)); // the bad entry never reaches the UI
        Assert.DoesNotContain("{9}", File.ReadAllText(Path.Combine(Downloaded, "de.json"))); // nor the cache
    }

    [Fact]
    public void ADropInEntryWithBadPlaceholders_ShowsTheBuiltInText()
    {
        var summary = UiLocalizationService.FileKey("Ui.UpdateAllSummary");
        File.WriteAllText(Path.Combine(DropIn, "de.json"), Json(new() { [summary] = "Alles {0", ["Language"] = "Sprache (Test)" }));
        Assert.Equal("Sprache (Test)", Language.TextIn("de", "Language"));
        Assert.DoesNotContain("Alles {0", Language.TextIn("de", summary));
    }

    [Fact]
    public async Task AHostileTranslation_NeverThrows_OnTheFormatPaths()
    {
        // Entries the loader would drop, put in directly: the format calls themselves must fall back to English.
        var keys = new[]
        {
            "Ui.UpdateAllSummary", "Ui.UpdateAllUnchecked", "Parity.UpdateAllHeld", "Parity.UpdateAllHeldNoAddons", "Upd.UpdateAllExcluded",
            "Upd.UpdateAllExcludedUnreadable", "Ui.UpdateAllFirstFailure", "Ui.UpdateAllMoreFailures", "Ua.UpdateAllNotChecked",
            "Ui.ShaderAddonApplied", "Donate.AuthorOne", "Donate.AuthorMany", "Win.OpenModPage",
        };
        var hostile = keys.ToDictionary(UiLocalizationService.FileKey, _ => "{7} {x} {");
        Language.UseForTests("xx", Language.Parse(Json(hostile, "Hostile"), "test")!);
        using var fx = await ViewModelFixture.StartAsync([]);
        var result = new LinuxUpdateAllResult(
        [
            new("Hades", ManagedComponentKind.ReShade, Success: false, Changed: false, Deferred: false, "x", Blocked: true),
            new("Tunic", ManagedComponentKind.ReShade, Success: false, Changed: false, Deferred: false, "y"),
            new("Celeste", ManagedComponentKind.ReShade, Success: true, Changed: false, Deferred: false, "z", Unchecked: true, LocalReason: true),
            new("Inside", ManagedComponentKind.ShortFuse, Success: true, Changed: false, Deferred: false, "", HeldBy: "NR Cost Scaler"),
            new("Limbo", ManagedComponentKind.ShortFuse, Success: true, Changed: false, Deferred: false, "", Excluded: true),
        ]);

        Assert.Equal(UiLocalizationService.UpdateAllSummaryFor("en-US", result), UiLocalizationService.UpdateAllSummaryFor("xx", result));
        Assert.Equal(UiLocalizationService.ShaderAddonAppliedFor("en-US", 2, 3, false), UiLocalizationService.ShaderAddonAppliedFor("xx", 2, 3, false));
        Assert.Equal("3 authors", DonateText.AuthorCount("xx", 3));
        Assert.Equal("1 author", DonateText.AuthorCount("xx", 1));
    }

    [Fact]
    public void NoDesktopCode_FormatsTranslatedTextWithStringFormat()
    {
        // The safe formatters (Format, FormatFor, FormatInvariantFor) fall back to English; string.Format throws.
        var raw = new Regex(@"string\.Format\(\s*(?:[^,()]*(?:Culture|culture)[^,()]*,\s*)?(?:T|TF|Text|TextFor|UiLocalizationService\.\w+)\(");
        var desktop = Path.Combine(LocalizationKeyUsageTests.RepoRoot(), "src", "RHI.Desktop");
        var hits = Directory.EnumerateFiles(desktop, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => raw.Matches(Regex.Replace(File.ReadAllText(f), @"\s+", " ")).Select(m => $"{Path.GetFileName(f)}: {m.Value}"))
            .ToArray();
        Assert.True(hits.Length == 0, string.Join("\n", hits));
    }

    // ── S2: a file with nothing usable, whitespace ────────────────────────────────

    [Fact]
    public async Task ADownloadWithNoUsableTranslation_NeverReplacesTheGoodCopy()
    {
        _github.Files["languages.json"] = """{ "languages": ["de"] }""";
        _github.Files["de.json"] = Json(new() { ["Language"] = "Sprache (gut)" });
        await SyncAsync();

        foreach (var empty in new[] { """{ "_language": "Deutsch" }""", Json(new() { ["Language"] = "   " }), Json(new() { ["Not a key RHI has"] = "x" }) })
        {
            _github.Files["de.json"] = empty;
            await SyncAsync();
            Assert.Contains("Sprache (gut)", File.ReadAllText(Path.Combine(Downloaded, "de.json")));
        }
    }

    [Fact]
    public void AWhitespaceOnlyValue_IsMissing_SoTheLabelIsNeverBlank()
    {
        File.WriteAllText(Path.Combine(DropIn, "de.json"), Json(new() { ["Language"] = "  \t ", ["General"] = "Allgemein (Test)" }));
        Assert.Equal("Language", Language.TextIn("de", "Language"));
        Assert.Equal("Allgemein (Test)", Language.TextIn("de", "General"));
        Language.Use("de");
        Assert.Equal("Language", Language.L("Language"));
    }

    // ── S3: a malformed list ──────────────────────────────────────────────────────

    [Theory]
    [InlineData("""{ "languages": [null] }""")]
    [InlineData("""{ "languages": ["de", 5] }""")]
    [InlineData("""{ "languages": ["../de"] }""")]
    [InlineData("""{ "languages": "de" }""")]
    [InlineData("""{ "languages": ["de"], "languages": [] }""")] // review S13
    public async Task AMalformedList_IsNotSaved_AndPrunesNothing(string index)
    {
        _github.Files["languages.json"] = """{ "languages": ["de"] }""";
        _github.Files["de.json"] = Json(new() { ["Language"] = "Sprache (main)" });
        await SyncAsync();

        _github.Files["languages.json"] = index;
        await SyncAsync();

        Assert.True(File.Exists(Path.Combine(Downloaded, "de.json")));
        Assert.Contains("\"de\"", File.ReadAllText(Path.Combine(Downloaded, "languages.json")));
    }

    // ── S4: platform messages are matched on the built-in Portuguese ──────────────

    [Fact]
    public void PlatformMessages_AreMatchedOnTheBuiltInPortuguese_AnOverrideOnlyChangesTheDisplay()
    {
        File.WriteAllText(Path.Combine(DropIn, "pt-BR.json"), Json(new()
        {
            ["platform.pt|Invalid GPU generation: {0}."] = "Geração inválida (teste): {0}.",
            ["platform.exact|Game binary directory is not known yet."] = "Pasta do jogo desconhecida (teste).",
        }, "Português (Brasil)"));
        // The service still writes its own Portuguese: English (and any other language) reads it as before.
        Assert.Equal("Invalid GPU generation: 7.", UiLocalizationService.PresentFor("en-US", "Geração de GPU inválida: 7."));
        Assert.Equal("Invalid GPU generation: 7.", UiLocalizationService.PresentFor("de", "Geração de GPU inválida: 7."));
        // The override shows in pt-BR.
        Assert.Equal("Pasta do jogo desconhecida (teste).", UiLocalizationService.PresentFor("pt-BR", "Game binary directory is not known yet."));
    }

    // ── S5: the language in use keeps its strings ─────────────────────────────────

    [Fact]
    public async Task ADownloadDuringTheRun_LeavesTheLanguageInUseAsItStarted_AndListsNewOnesAtOnce()
    {
        UiLocalizationService.Apply("de");
        Assert.Equal("Sprache", UiLocalizationService.Text("Ui.Language"));
        _github.Files["languages.json"] = """{ "languages": ["de", "es"] }""";
        _github.Files["de.json"] = Json(new() { ["Language"] = "Sprache (main)" });
        _github.Files["es.json"] = Json(new() { ["Language"] = "Idioma" }, "Español");

        await SyncAsync();

        Assert.Equal("Sprache", UiLocalizationService.Text("Ui.Language"));
        Assert.Equal("Sprache", UiLocalizationService.TextFor("de", "Ui.Language"));
        Assert.Equal("Sprache", Language.L("Language"));
        Assert.Contains(Language.Available(), l => l.Code == "es");
        // An explicit change (or the next start) reads the new copy.
        UiLocalizationService.Apply("en-US");
        UiLocalizationService.Apply("de");
        Assert.Equal("Sprache (main)", UiLocalizationService.Text("Ui.Language"));
    }

    // ── S12: a format string .NET can't parse ─────────────────────────────────────

    [Fact]
    public async Task AFormatDotNetCantParse_IsDropped_AndNeverMakesADownloadUsable()
    {
        const string bad = "{0\t} verificado"; // the same {0} as the English, but string.Format throws on it
        File.WriteAllText(Path.Combine(DropIn, "de.json"), Json(new() { ["Checked {0}"] = bad, ["Language"] = "Sprache (Test)" }));
        Assert.Equal("Checked {0}", Language.TextIn("de", "Checked {0}"));
        File.Delete(Path.Combine(DropIn, "de.json"));

        _github.Files["languages.json"] = """{ "languages": ["de"] }""";
        _github.Files["de.json"] = Json(new() { ["Language"] = "Sprache (gut)" });
        await SyncAsync();
        _github.Files["de.json"] = Json(new() { ["Checked {0}"] = bad }); // its only entry
        await SyncAsync();
        Assert.Contains("Sprache (gut)", File.ReadAllText(Path.Combine(Downloaded, "de.json")));
    }

    [Theory]
    [InlineData("Sprache {0\t}")]
    [InlineData("Sprache {")]
    [InlineData("Sprache }")]
    public async Task AFormatDotNetCantParse_IsDropped_EvenWhereTheEnglishHasNoPlaceholders(string bad)
    {
        // Review r3 S12: "Language" has no {0}, so a translation string.Format can't parse is still unusable.
        File.WriteAllText(Path.Combine(DropIn, "de.json"), Json(new() { ["Language"] = bad }));
        Assert.Equal("Language", Language.TextIn("de", "Language"));
        File.Delete(Path.Combine(DropIn, "de.json"));

        _github.Files["languages.json"] = """{ "languages": ["de"] }""";
        _github.Files["de.json"] = Json(new() { ["Language"] = "Sprache (gut)" });
        await SyncAsync();
        _github.Files["de.json"] = Json(new() { ["Language"] = bad }); // its only entry
        await SyncAsync();
        Assert.Contains("Sprache (gut)", File.ReadAllText(Path.Combine(Downloaded, "de.json")));
    }

    // ── S14: the live language while its setting is unchanged ─────────────────────

    [Fact]
    public async Task ALanguageDownloadedDuringTheRun_NeverSwitchesTheLiveUi_WhenAnotherSettingIsSaved()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var settings = fx.Vm.Settings.GetLinuxSettingsSnapshot().Settings;
        settings.UiLanguage = ""; // follow the system
        fx.Vm.Settings.SaveLinuxSettings(settings);
        using (RHI.Platform.Linux.Paths.LinuxPaths.UseEnvironmentInThisFlow(new Dictionary<string, string> { ["HOME"] = _root, ["LANG"] = "es_ES.UTF-8" }))
        {
            UiLocalizationService.ApplyAtStartup(""); // no Spanish file yet: English
            Assert.Equal("en-US", UiLocalizationService.CurrentLanguage);
            Directory.CreateDirectory(Downloaded);
            File.WriteAllText(Path.Combine(Downloaded, "es.json"), Json(new() { ["Language"] = "Idioma" }, "Español"));
            Assert.Contains(Language.Available(), l => l.Code == "es"); // the picker lists it at once

            settings = fx.Vm.Settings.GetLinuxSettingsSnapshot().Settings;
            settings.VerboseLogging = !settings.VerboseLogging;
            fx.Vm.Settings.SaveLinuxSettings(settings);

            Assert.Equal("en-US", UiLocalizationService.CurrentLanguage); // used from the next start
            Assert.Equal("Language", UiLocalizationService.Text("Ui.Language"));
        }
        UiLocalizationService.StartupLanguage = null;
    }

    // ── S10/S11: pt-BR names RHI Linux's own controls ─────────────────────────────

    [Fact]
    public void PtBr_NamesTheControlsRhiLinuxShows()
    {
        Assert.Equal("Chave removida.", UiLocalizationService.TextFor("pt-BR", "Sgdb.KeyRemoved")); // the API key, not a hotkey
        foreach (var key in new[] { "Ui.UmfgPluginText", "Ui.UmfgXessPlugin" })
        {
            Assert.Contains("Saída de FG", UiLocalizationService.TextFor("pt-BR", key)); // OptiScaler ⚙'s label here
            Assert.Contains('|', UiLocalizationService.FileKey(key)); // differs from upstream on purpose: our own key
        }
        Assert.Contains('|', UiLocalizationService.FileKey("Sgdb.KeyRemoved"));
    }

    // ── S9: glossary exemption for a platform message ─────────────────────────────

    [Fact]
    public void TheXboxPackageMessage_KeepsItsPortuguese()
    {
        var key = Language.Template().Keys.Single(k => k.StartsWith("platform|Could not determine whether the game executable is 32-bit or 64-bit", StringComparison.Ordinal));
        Assert.Contains("este pacote do Xbox o mantém", Language.Strings("pt-BR")[key]);
    }

    private sealed class Fake : HttpMessageHandler
    {
        public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var name = Path.GetFileName(request.RequestUri!.AbsolutePath);
            var response = Files.TryGetValue(name, out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8) }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }
}
