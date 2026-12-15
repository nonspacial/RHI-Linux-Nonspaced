using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.Localization;

/// <summary>
/// The desktop's UI text by key, over the language files (<see cref="Language"/>, #328). Code and AXAML ask for a code key
/// (<c>T("Ui.Refresh")</c>, <c>{DynamicResource Ui.Refresh}</c>, <c>{l:T Win.Close}</c>); en.json holds it as
/// <c>"Ui.Refresh|Refresh"</c>, or under upstream RHI's own key when the English is the same string
/// (<see cref="SharedKeys"/>), so upstream's translations apply. A key that is not a code key is looked up as it is
/// (an upstream key, <c>Text("Updates")</c>). <c>language</c> arguments take a language code ("de", "pt-BR"), "en-US" or
/// "" for the system language.
/// </summary>
public static class UiLocalizationService
{
    private static readonly ConcurrentDictionary<string, string> ResolvedCodes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The UI language: "en-US" for English, else the language file's code ("pt-BR", "de").</summary>
    public static string CurrentLanguage { get; private set; } = LinuxAppSettings.EnglishUiLanguage;

    private static IReadOnlyDictionary<string, string>? _codeKeys;

    /// <summary>Code key → key in the language files: en.json's "Code.Key|English" keys plus <see cref="SharedKeys"/>.
    /// A code key in both throws here, so the duplicate fails every test instead of shadowing a translation.</summary>
    private static IReadOnlyDictionary<string, string> CodeKeys => _codeKeys ??= BuildCodeKeys();

    private static Dictionary<string, string> BuildCodeKeys()
    {
        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in Language.Template().Keys)
        {
            var bar = key.IndexOf('|');
            if (bar > 0 && Language.KeyPrefix().IsMatch(key) && !key.StartsWith("platform", StringComparison.Ordinal))
                keys.Add(key[..bar], key);
        }
        foreach (var (code, upstream) in SharedKeys.Rows) keys.Add(code, upstream);
        return keys;
    }

    /// <summary>Every code key.</summary>
    public static IReadOnlyCollection<string> Keys => CodeKeys.Keys.ToArray();

    /// <summary>The language-file key a code key reads (the key itself when it is not a code key).</summary>
    internal static string FileKey(string key) => CodeKeys.TryGetValue(key, out var fileKey) ? fileKey : key;

    /// <summary>Code keys whose language-file key is missing from en.json, or that pt-BR (complete since the fork's start)
    /// does not translate. Must be empty.</summary>
    public static IReadOnlyList<string> KeysMissingAPair
    {
        get
        {
            var template = Language.Template();
            var pt = Language.Strings("pt-BR");
            return CodeKeys.Where(kv => !template.ContainsKey(kv.Value) || !pt.TryGetValue(kv.Value, out var t) || t.Length == 0)
                .Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        }
    }

    public static bool HasKeyParity => KeysMissingAPair.Count == 0;

    /// <summary>The language file for a UI language value: "en" for English, "" / null for the system's language.</summary>
    public static string LanguageCode(string? language)
    {
        Fresh();
        // "" follows the system language, read each time (the environment decides it). A code is resolved once when RHI
        // has its language; one that fell back is asked again, so a language downloaded meanwhile is found.
        if (string.IsNullOrWhiteSpace(language)) return Language.Resolve("");
        var value = language.Trim();
        if (ResolvedCodes.TryGetValue(value, out var known)) return known;
        var code = Language.Resolve(value);
        if (LinuxAppSettings.IsEnglishUiLanguage(value) || code.Split('-')[0].Equals(value.Split('-')[0], StringComparison.OrdinalIgnoreCase))
            ResolvedCodes[value] = code;
        return code;
    }

    private static int _generation;

    /// <summary>Drops what was worked out from the language files once they are read again (<see cref="Language.Forget"/>).</summary>
    private static void Fresh()
    {
        if (_generation == Language.Generation) return;
        ResolvedCodes.Clear();
        TemplatesByLanguage.Clear();
        _exact = _fragments = null;
        _exactRows = null;
        _ptOnly = null;
        _byEnglish = _byPortuguese = null;
        _generation = Language.Generation;
    }

    public static string Text(string key) => TextFor(CurrentLanguage, key);

    public static string TextFor(string? language, string key) => Language.TextIn(LanguageCode(language), FileKey(key));

    public static string Format(string key, params object?[] args)
        => FormatFor(CurrentLanguage, key, args);

    public static string FormatFor(string? language, string key, params object?[] args)
        => Language.Format(FileKey(key), TextFor(language, key), args, Culture(language));

    /// <summary><see cref="FormatFor"/> with the invariant culture (counts and names in status lines): a translation whose
    /// placeholders don't fit falls back to the English, never throws (review S1). Never string.Format a translated text.</summary>
    public static string FormatInvariantFor(string? language, string key, params object?[] args)
        => Language.Format(FileKey(key), TextFor(language, key), args, CultureInfo.InvariantCulture);

    /// <summary>Numbers and dates follow the chosen UI language, not the system locale.</summary>
    public static CultureInfo CultureFor(string? language) => Culture(language);

    private static CultureInfo Culture(string? language)
    {
        var code = LanguageCode(language);
        if (code is Language.English or Language.Pseudo) return CultureInfo.GetCultureInfo(LinuxAppSettings.EnglishUiLanguage);
        try { return CultureInfo.GetCultureInfo(code); }
        catch (CultureNotFoundException) { return CultureInfo.InvariantCulture; }
    }

    /// <summary>Update All status line built from the result's counts, so it never depends on parsing English text.</summary>
    public static string UpdateAllSummary(RHI.Platform.Linux.Deployment.LinuxUpdateAllResult result)
        => UpdateAllSummaryFor(CurrentLanguage, result);

    public static string UpdateAllSummaryFor(string? language, RHI.Platform.Linux.Deployment.LinuxUpdateAllResult result)
    {
        if (result.Items.Count == 0) return TextFor(language, "Ui.UpdateAllNone");
        var text = FormatInvariantFor(language, "Ui.UpdateAllSummary",
            result.ChangedCount, result.CurrentCount, result.DeferredCount, result.FailedCount);
        if (result.UncheckedCount > 0)
            text += FormatInvariantFor(language, "Ui.UpdateAllUnchecked", result.UncheckedCount);
        // w3/parity (#96): held by NR Cost Scaler; #170: add-ons turned off for ReShade No Addons, counted apart.
        var heldOff = result.Items.Count(item => item.HeldBy == RHI.Platform.Linux.Deployment.LinuxManagedComponentService.ReShadeNoAddonsName);
        if (result.HeldCount - heldOff > 0)
            text += FormatInvariantFor(language, "Parity.UpdateAllHeld", result.HeldCount - heldOff);
        if (heldOff > 0)
            text += FormatInvariantFor(language, "Parity.UpdateAllHeldNoAddons", heldOff);
        if (result.ExcludedCount - result.ExcludedUnreadableCount > 0) // w5/update-policy (#178)
            text += FormatInvariantFor(language, "Upd.UpdateAllExcluded", result.ExcludedCount - result.ExcludedUnreadableCount);
        if (result.ExcludedUnreadableCount > 0) // #178: the inclusion file cannot be read, so everything was left out
            text += FormatInvariantFor(language, "Upd.UpdateAllExcludedUnreadable", result.ExcludedUnreadableCount);
        text += ".";
        // w8 final review 1: the games whose update was written although the save reported an error, named last, as batches do.
        var landed = RHI.Desktop.ViewModels.LandedLine.BatchNote(language, result.LandedGames);
        // Name the first failure and its reason (the status-bar tooltip shows the whole line); per-item detail is #113.
        var notChecked = NotCheckedNote(language, result);
        var failed = result.FailedItems;
        if (failed.Count == 0) return text + notChecked + landed;
        var first = failed[0];
        var reason = first.Blocked
            ? TextFor(language, "Ui.UpdateAllBlocked")
            : PresentFor(language, first.Message).TrimEnd().TrimEnd('.');
        text += FormatInvariantFor(language, "Ui.UpdateAllFirstFailure",
            first.GameName, RHI.Platform.Linux.Deployment.LinuxManagedComponentService.DisplayDependencyName(first.Component), reason);
        if (failed.Count > 1)
            text += FormatInvariantFor(language, "Ui.UpdateAllMoreFailures", failed.Count - 1);
        return text + "." + notChecked + landed;
    }

    // #243: every item that could not be checked for a reason on this machine, named as failures are (game, component,
    // reason); one that could not reach its source stays in the count only.
    private static string NotCheckedNote(string? language, RHI.Platform.Linux.Deployment.LinuxUpdateAllResult result)
        => string.Concat(result.LocalUncheckedItems.Select(item => FormatInvariantFor(language, "Ua.UpdateAllNotChecked", item.GameName,
            RHI.Platform.Linux.Deployment.LinuxManagedComponentService.DisplayDependencyName(item.Component),
            PresentFor(language, item.Message).TrimEnd().TrimEnd('.'))));

    /// <summary>The Shaders/Add-ons manager's success line; keeps ReShade's "cached copy used" note (#132).</summary>
    public static string ShaderAddonAppliedFor(string? language, int shaderPacks, int addons, bool reShadeFromCache)
        => FormatInvariantFor(language, "Ui.ShaderAddonApplied", shaderPacks, addons)
           + (reShadeFromCache ? TextFor(language, "Ui.ReShadeCachedCopyUsed") : "");

    // ── Platform messages ───────────────────────────────────────────────────────────
    // RHI.Platform.Linux has no UI dependency: it returns English status text (a few older messages still Portuguese).
    // Its translations are en.json keys of their own: "platform.exact|" (the whole message), "platform|" (a fragment,
    // replaced inside a longer message) and "platform.pt|" (a message the service writes in Portuguese; pt-BR.json has
    // that Portuguese with {n} holes, en.json the English). The language files' text is read the same way as the rest.

    private const string ExactPrefix = "platform.exact|";
    private const string FragmentPrefix = "platform|";
    private const string PortugueseOnlyPrefix = "platform.pt|";

    // The Portuguese a service writes is matched on the copy built into RHI (review S4): a drop-in or downloaded pt-BR
    // changes what pt-BR shows, never which messages are recognised.
    private static IEnumerable<(string Key, string En, string Pt)> PlatformRows(string prefix)
    {
        var pt = Language.EmbeddedStrings("pt-BR");
        foreach (var (key, en) in Language.Template())
            if (key.StartsWith(prefix, StringComparison.Ordinal))
                yield return (key, en, pt.TryGetValue(key, out var p) && p.Length > 0 ? p : en);
    }

    /// <summary>The whole-message rows, read once (review D5).</summary>
    private static (string Key, string En, string Pt)[] ExactRows => _exactRows ??= PlatformRows(ExactPrefix).ToArray();
    private static (string Key, string En, string Pt)[]? _exactRows;

    /// <summary>Whole platform messages and their pt-BR text (en.json "platform.exact|").</summary>
    internal static (string En, string Pt)[] ExactPresentationPairs => _exact ??= ExactRows.Select(r => (r.En, r.Pt)).ToArray();
    private static (string En, string Pt)[]? _exact;

    /// <summary>Platform message fragments and their pt-BR text (en.json "platform|").</summary>
    internal static (string En, string Pt)[] PresentationPairs => _fragments ??= PlatformRows(FragmentPrefix).Select(r => (r.En, r.Pt)).ToArray();
    private static (string En, string Pt)[]? _fragments;

    /// <summary>Messages the services still write in Portuguese, and their English (en.json "platform.pt|").</summary>
    internal static (string PtBr, string EnUs)[] PortugueseOnlyMessages => _ptOnly ??= PlatformRows(PortugueseOnlyPrefix).Select(r => (r.Pt, r.En)).ToArray();
    private static (string PtBr, string EnUs)[]? _ptOnly;

    public static string Present(string? value)
        => PresentFor(CurrentLanguage, value);

    /// <summary>A platform message in <paramref name="language"/>: Portuguese-only messages become English first (for any
    /// language but pt-BR), then the English is translated where the language file has it (English otherwise).</summary>
    public static string PresentFor(string? language, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return value ?? string.Empty;
        var code = LanguageCode(language);
        var ptBr = code.Equals("pt-BR", StringComparison.OrdinalIgnoreCase);
        var english = code == Language.English;
        var strings = Language.Strings(code);
        string Translated(string key, string en) => strings.TryGetValue(key, out var t) && t.Length > 0 ? t : en;

        if (!ptBr)
        {
            value = TranslatePortugueseOnly(value, code);
            foreach (var row in ExactRows)
                if (value.Equals(row.Pt, StringComparison.Ordinal))
                {
                    value = row.En;
                    if (english) return value;
                    break;
                }
        }
        if (!english)
            foreach (var row in ExactRows)
                if (value.Equals(row.En, StringComparison.Ordinal) && Translated(row.Key, "") is { Length: > 0 } exact)
                    return exact;

        var result = value;
        if (!ptBr)
        {
            // PT→EN runs over English text that may hold a game name or path: a fragment is rewritten only where it
            // stands as words of its own, never glued inside a path segment or a word (Refs #149).
            foreach (var row in FragmentsByPortugueseLength)
                result = ReplaceAnchored(result, row.Pt, row.En);
        }
        if (!english)
            foreach (var row in FragmentsByEnglishLength)
                if (Translated(row.Key, "") is { Length: > 0 } translation)
                    result = result.Replace(row.En, translation, StringComparison.Ordinal);

        // Never leak a clearly opposite-language backend sentence into the selected UI: pt-BR translates every platform
        // message, so English there is unmapped text; Portuguese is never right in another language. The real text goes
        // to the error log once, so "see the logs" is true. Other languages show English for what they don't translate.
        if (LooksLikeOppositeLanguage(ptBr, result))
        {
            LogUntranslatedOnce(code, value);
            return UnlocalizedFallbackFor(language);
        }

        return result;
    }

    private static (string Key, string En, string Pt)[] FragmentsByEnglishLength
        => _byEnglish ??= PlatformRows(FragmentPrefix).OrderByDescending(r => r.En.Length).ToArray();
    private static (string Key, string En, string Pt)[]? _byEnglish;

    private static (string Key, string En, string Pt)[] FragmentsByPortugueseLength
        => _byPortuguese ??= PlatformRows(FragmentPrefix).Where(r => !r.Pt.Equals(r.En, StringComparison.Ordinal)).OrderByDescending(r => r.Pt.Length).ToArray();
    private static (string Key, string En, string Pt)[]? _byPortuguese;

    /// <summary>
    /// Replaces each occurrence of <paramref name="fragment"/> that is not glued to what surrounds it: when the fragment
    /// starts with a letter or digit, the character before it must not be a letter, digit or path separator ("/", "\"),
    /// and when it ends with one, the character after it must not be a letter or digit. A folder named after a message
    /// ("/mnt/Jogos/A pasta não existe: x") is therefore left as it is.
    /// </summary>
    internal static string ReplaceAnchored(string text, string fragment, string replacement)
    {
        if (fragment.Length == 0 || !text.Contains(fragment, StringComparison.Ordinal)) return text;
        var checkStart = char.IsLetterOrDigit(fragment[0]);
        var checkEnd = char.IsLetterOrDigit(fragment[^1]);
        var builder = new StringBuilder(text.Length);
        var from = 0;
        while (true)
        {
            var at = text.IndexOf(fragment, from, StringComparison.Ordinal);
            if (at < 0) break;
            var end = at + fragment.Length;
            var gluedBefore = checkStart && at > 0 && (char.IsLetterOrDigit(text[at - 1]) || text[at - 1] is '/' or '\\');
            var gluedAfter = checkEnd && end < text.Length && char.IsLetterOrDigit(text[end]);
            builder.Append(text, from, at - from);
            builder.Append(gluedBefore || gluedAfter ? fragment : replacement);
            from = end;
        }
        builder.Append(text, from, text.Length - from);
        return builder.ToString();
    }

    /// <summary>
    /// What <see cref="PresentFor"/> shows for a platform message with no presentation in <paramref name="language"/>:
    /// a generic line naming the app log, where <see cref="LogUntranslatedOnce"/> wrote the original text.
    /// </summary>
    public static string UnlocalizedFallbackFor(string? language)
        => FormatFor(language, "Ui.UnlocalizedPlatformMessage", RHI.Desktop.Diagnostics.UiExceptionGuard.Log.FilePath);

    /// <summary>English marker words left in <paramref name="value"/> (tests: a PT-BR presentation must have none).</summary>
    internal static IReadOnlyList<string> EnglishMarkersIn(string value)
        => Tokens(ProductNames.Aggregate(value, (text, name) => text.Replace(name, " ", StringComparison.Ordinal)).Replace('\'', ' '))
            .Where(EnglishMarkers.Contains).ToArray();

    // Product names Portuguese text keeps in English ("Pastas do Xbox / Game Pass"): not untranslated words.
    private static readonly string[] ProductNames = ["Game Pass"];

    private sealed record PortugueseOnlyTemplate(string Anchor, Regex Pattern, string Replacement, int LiteralLength);

    // A template matches only a whole message or sentence (review m3): it starts at the start of the text, a line, or
    // after a sentence/clause break (". ", ": ", "; ", "! ", "? ", "— "), and ends at the end of the text or before
    // whitespace. A game name or path that merely contains a template's words ("Jogo 'Atualização disponível: …'") is
    // therefore left alone. The input can carry exception text, so every match is time-limited.
    private const string MessageStart = @"(?<=^|\n|[.:;!?—–]\s)";
    private const string MessageEnd = @"(?=$|\s)";
    internal static readonly TimeSpan TemplateMatchTimeout = TimeSpan.FromMilliseconds(200);

    // Longest literal text first, so a message that embeds another (": {2}") is matched by its own row before the
    // embedded message's row rewrites the inside. One set per language: the replacement is that language's text.
    private static readonly ConcurrentDictionary<string, PortugueseOnlyTemplate[]> TemplatesByLanguage = new(StringComparer.OrdinalIgnoreCase);

    private static PortugueseOnlyTemplate[] PortugueseOnlyTemplates(string code)
    {
        Fresh();
        return TemplatesByLanguage.GetOrAdd(code, BuildTemplates);
    }

    private static PortugueseOnlyTemplate[] BuildTemplates(string c)
    {
        var strings = Language.Strings(c);
        return PlatformRows(PortugueseOnlyPrefix)
            .Where(r => !r.Pt.Equals(r.En, StringComparison.Ordinal))
            .Select(r => BuildTemplate(r.Pt, strings.TryGetValue(r.Key, out var t) && t.Length > 0 ? t : r.En))
            .OrderByDescending(t => t.LiteralLength)
            .ToArray();
    }

    /// <summary>Match timeouts of the PT-only templates (tests: none may run unbounded).</summary>
    internal static IEnumerable<TimeSpan> PortugueseOnlyTemplateTimeouts => PortugueseOnlyTemplates(Language.English).Select(t => t.Pattern.MatchTimeout);

    private static PortugueseOnlyTemplate BuildTemplate(string ptBr, string target)
    {
        var parts = Regex.Split(ptBr, @"\{(\d+)\}");
        var pattern = new StringBuilder(MessageStart);
        for (var i = 0; i < parts.Length; i++)
        {
            if (i % 2 == 0) { pattern.Append(Regex.Escape(parts[i])); continue; }
            var last = i == parts.Length - 2 && parts[^1].Length == 0;
            pattern.Append("(?<g").Append(parts[i]).Append(last ? ">.+)" : ">.+?)");
        }
        pattern.Append(MessageEnd);
        var literals = parts.Where((_, i) => i % 2 == 0).ToArray();
        var replacement = Regex.Replace(target.Replace("$", "$$"), @"\{(\d+)\}", "${g$1}");
        return new PortugueseOnlyTemplate(literals.OrderByDescending(p => p.Length).First(),
            new Regex(pattern.ToString(), RegexOptions.Singleline | RegexOptions.CultureInvariant, TemplateMatchTimeout),
            replacement, literals.Sum(p => p.Length));
    }

    private static string TranslatePortugueseOnly(string value, string code)
    {
        var templates = PortugueseOnlyTemplates(code);
        // A second pass translates a message nested in a hole of the same row (one pass never re-reads its own output).
        for (var pass = 0; pass < 3; pass++)
        {
            var before = value;
            foreach (var template in templates)
            {
                if (!value.Contains(template.Anchor, StringComparison.Ordinal)) continue;
                try { value = template.Pattern.Replace(value, template.Replacement); }
                catch (RegexMatchTimeoutException)
                {
                    // Leave the text as it is; the opposite-language check below still keeps PT prose out of the UI.
                    RHI.Desktop.Diagnostics.UiExceptionGuard.Log.TryWrite("translation-timeout", template.Pattern.ToString());
                }
            }
            if (ReferenceEquals(before, value) || before == value) break;
        }
        return value;
    }

    private static readonly HashSet<string> LoggedUntranslated = new(StringComparer.Ordinal);

    private static void LogUntranslatedOnce(string language, string value)
    {
        lock (LoggedUntranslated)
        {
            if (LoggedUntranslated.Count >= 256 || !LoggedUntranslated.Add(value)) return;
        }
        RHI.Desktop.Diagnostics.UiExceptionGuard.Log.TryWrite($"untranslated-message ({language})", value);
    }

    private static bool LooksLikeOppositeLanguage(bool ptBr, string value)
    {
        if (value.Length < 24) return false;
        var tokens = Tokens(value);
        if (tokens.Length < 4) return false;

        var english = CountMarkers(tokens, EnglishMarkers);
        var portuguese = CountMarkers(tokens, PortugueseMarkers);
        return ptBr
            ? english >= 3 && english > portuguese + 1
            : portuguese >= 3 && portuguese > english + 1;
    }

    private static string[] Tokens(string value)
        => value.Split(new[] { ' ', '\t', '\r', '\n', '.', ',', ';', ':', '!', '?', '(', ')', '[', ']', '{', '}', '/', '\\', '-', '—', '_' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static int CountMarkers(IEnumerable<string> tokens, HashSet<string> markers)
        => tokens.Count(token => markers.Contains(token));

    private static readonly HashSet<string> EnglishMarkers = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "this", "that", "is", "are", "was", "were", "not", "no", "before", "after",
        "first", "game", "games", "directory", "file", "files", "detected", "managed", "requires",
        "install", "installed", "remove", "removed", "update", "failed", "available", "missing",
        "prefix", "executable", "target", "external", "preserve", "preserved", "restore", "restored",
        "cannot", "could", "will", "only", "with", "without", "from", "into", "current"
    };

    private static readonly HashSet<string> PortugueseMarkers = new(StringComparer.OrdinalIgnoreCase)
    {
        "o", "a", "os", "as", "este", "esta", "isso", "não", "antes", "depois", "primeiro",
        "jogo", "jogos", "diretório", "arquivo", "arquivos", "detectado", "detectada", "gerenciado",
        "gerenciada", "exige", "instalar", "instalado", "instalada", "remover", "removido", "removida",
        "atualizar", "atualização", "falha", "disponível", "ausente", "prefixo", "executável", "alvo",
        "externo", "externa", "preservar", "preservado", "preservada", "restaurar", "restaurado",
        "restaurada", "somente", "com", "sem", "para", "atual"
    };

    /// <summary>The language file RHI started in ("en" for English); null before <see cref="ApplyAtStartup"/>. Settings
    /// offers a restart when another language is picked (upstream: the new language shows after a restart).</summary>
    public static string? StartupLanguage { get; internal set; }

    /// <summary>#328: <paramref name="setting"/> resolves to another language than the one RHI started in, so a restart
    /// shows all of it (Settings' Restart now; rhi-cli's <c>restartRequired</c>, #329 S34).</summary>
    public static bool NeedsRestartFor(string? setting)
        => StartupLanguage is { } started && !string.Equals(LanguageCode(setting), started, StringComparison.OrdinalIgnoreCase);

    /// <summary>The setting last applied and the language it resolved to.</summary>
    private static (string Setting, string Code)? _applied;

    /// <summary>The start-up language: the saved setting, or the system language when none was picked ("").</summary>
    public static void ApplyAtStartup(string? language)
    {
        Apply(language);
        StartupLanguage = Language.Current;
    }

    /// <summary>Makes <paramref name="language"/> the UI language and puts every code key's text in the app resources for
    /// <c>{DynamicResource}</c>, so the main window follows a change made in Settings at once (as RHI Linux always did);
    /// text built before the change follows after a restart (Settings offers one, as upstream).</summary>
    public static void Apply(string? language)
    {
        // Review S14: while the saved setting is unchanged the UI keeps the language it resolved to (saving another setting
        // re-applies it): a language downloaded meanwhile ("" now matching the system) is listed, and used from the next start.
        var setting = language?.Trim() ?? "";
        if (_applied is { } last && last.Setting == setting && last.Code == Language.Current) return;
        var code = LanguageCode(language);
        Language.Use(code);
        _applied = (setting, Language.Current);
        CurrentLanguage = LinuxAppSettings.UiLanguageSetting(Language.Current);
        var resources = Application.Current?.Resources;
        if (resources is null) return;
        foreach (var (key, fileKey) in CodeKeys)
            resources[key] = Language.TextIn(Language.Current, fileKey);
    }
}
