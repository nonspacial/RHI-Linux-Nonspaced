// #328 (upstream RHI 2.9.6.4–2.9.6.10 Services/Localization.cs): RHI Linux's UI language files.
// A language is one flat JSON file, Languages/<code>.json: { "_language": "Français", "_translators": [...],
// "key": "translation", ... }. Languages/en.json is the list of every UI string (embedded as the template, never a
// language). A key is upstream's English text, so upstream's language files apply as they are, or for RHI Linux's own
// text "<Code.Key>|<English>" (the code asks for Code.Key, see UiLocalizationService), or a "platform…|" key for the
// Linux services' status messages. Language files are embedded in RHI; the ones listed in our repo's
// Languages/languages.json are also downloaded from GitHub main (LanguageUpdateService, into the cache folder) and laid
// over the embedded copy, so fixes and new languages need no new build. A file with the same name in the data folder's
// Languages folder wins over both, so translators can test without building. Anything missing, empty or broken falls
// back to English, per string. Logs, Copy Report, names and internal values are never translated.
//
// Upstream calls this class Localization; here that is the namespace, so it is Language (Language.L("Updates")).

using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RHI.Core.Services;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.Localization;

public static partial class Language
{
    /// <summary>The built-in language (no file).</summary>
    public const string English = "en";

    /// <summary>Dev-only pseudo-language (RHI_PSEUDO_LANGUAGE=1): every string accented and ~35% longer, so text that is
    /// not translatable yet (plain English) and text that gets clipped both show up.</summary>
    public const string Pseudo = "qps";

    private const string ResourcePrefix = "RHI.Languages.";
    private const string TemplateName = "template";

    private static volatile IReadOnlyDictionary<string, string> _strings = new Dictionary<string, string>();
    private static readonly ConcurrentDictionary<string, byte> _formatFailures = new();
    private static readonly ConcurrentDictionary<string, LanguageFile> _loaded = new(StringComparer.OrdinalIgnoreCase);
    private static (string DropIn, string Downloaded)? _testFolders;
    private static readonly ConcurrentDictionary<string, byte> _testCodes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The active language code ("en" when no translation is used).</summary>
    public static string Current { get; private set; } = English;

    /// <summary>True while a translation (or the pseudo-language) is active.</summary>
    public static bool IsTranslated => Current != English;

    /// <summary>Drop-in language files (win over the embedded and downloaded ones): the data folder's Languages folder.</summary>
    public static string DropInFolder => _testFolders?.DropIn ?? Path.Combine(LinuxPaths.DataHome, "rhi-linux", "Languages");

    /// <summary>Language files downloaded from GitHub main (<see cref="LanguageUpdateService"/>): fetched data, so the cache
    /// folder, as RHI Linux's other downloaded lists.</summary>
    public static string DownloadedFolder => _testFolders?.Downloaded ?? Path.Combine(LinuxPaths.CacheHome, "rhi-linux", "languages");

    internal static bool PseudoUnlocked => LinuxPaths.Environment("RHI_PSEUDO_LANGUAGE") == "1";

    // ── Lookups ─────────────────────────────────────────────────────────────────────

    /// <summary>The text for <paramref name="key"/> in the active language (its English when not translated).</summary>
    public static string L(string key) => TextIn(_strings, Current, key);

    /// <summary>The text with <c>{0}</c>, <c>{1}</c>... placeholders, translated, then formatted. A translation whose
    /// placeholders don't fit is logged once and English is used instead.</summary>
    public static string L(string key, params object?[] args) => Format(key, L(key), args, CultureInfo.CurrentCulture);

    /// <summary>For English text that needs two translations ("Off" the switch vs "Off" the mode): key "context|English".</summary>
    public static string Lc(string context, string english)
    {
        if (Current == English || string.IsNullOrEmpty(english)) return english;
        if (Current == Pseudo) return PseudoText(english);
        return _strings.TryGetValue(context + "|" + english, out var t) && !string.IsNullOrWhiteSpace(t) ? t : english;
    }

    /// <summary>One / many: <c>Plural(n, "1 game", "{0} games")</c>. Both forms are translated; {0} is the number.</summary>
    public static string Plural(long count, string one, string other) => count == 1
        ? Format(one, L(one), [count], CultureInfo.CurrentCulture)
        : Format(other, L(other), [count], CultureInfo.CurrentCulture);

    /// <summary>Marks text for the translation list without translating it here (translated later through a variable).</summary>
    public static string N(string english) => english;

    /// <summary><paramref name="key"/> in language <paramref name="code"/> (any language, not only the active one).</summary>
    internal static string TextIn(string code, string key)
    {
        if (code.Equals(English, StringComparison.OrdinalIgnoreCase)) return EnglishOf(key);
        if (code.Equals(Pseudo, StringComparison.OrdinalIgnoreCase)) return PseudoText(EnglishOf(key));
        return TextIn(Strings(code), code, key);
    }

    private static string TextIn(IReadOnlyDictionary<string, string> strings, string code, string key)
    {
        if (string.IsNullOrEmpty(key)) return key;
        if (code == English) return EnglishOf(key);
        if (code == Pseudo) return PseudoText(EnglishOf(key));
        return strings.TryGetValue(key, out var t) && !string.IsNullOrWhiteSpace(t) ? t : EnglishOf(key); // blank = missing (review S2)
    }

    /// <summary>A key's English: en.json's value, else the part after a "Code.Key|" or "platform|" prefix, else the key.</summary>
    internal static string EnglishOf(string key)
    {
        if (Template().TryGetValue(key, out var english)) return english;
        var prefix = KeyPrefix().Match(key);
        return prefix.Success ? key[prefix.Length..] : key;
    }

    /// <summary>The translated strings of <paramref name="code"/> (empty for English and unknown codes); loaded once.</summary>
    internal static IReadOnlyDictionary<string, string> Strings(string code)
    {
        if (code.Equals(English, StringComparison.OrdinalIgnoreCase) || code.Equals(Pseudo, StringComparison.OrdinalIgnoreCase))
            return new Dictionary<string, string>();
        return _loaded.GetOrAdd(code, c => LoadFile(c) ?? new LanguageFile(null, [], new Dictionary<string, string>())).Strings;
    }

    internal static string Format(string key, string text, object?[] args, IFormatProvider culture)
    {
        if (args.Length == 0) return text;
        try { return string.Format(culture, text, args); }
        catch (FormatException ex)
        {
            var english = EnglishOf(key);
            if (!string.Equals(text, english, StringComparison.Ordinal) && _formatFailures.TryAdd(key, 0))
                AppLog.Warn("localization", $"Bad placeholders in the {Current} translation of '{key}'", ex);
            try { return string.Format(culture, english, args); }
            catch (FormatException) { return english; }
        }
    }

    // ── Languages ───────────────────────────────────────────────────────────────────

    /// <summary>One language RHI can show.</summary>
    /// <param name="Code">File name without .json ("fr", "zh-CN"); "en" for English.</param>
    /// <param name="Name">The language's own name ("Français").</param>
    /// <param name="Percent">Share of the English strings translated (100 for English), or -1 when unknown.</param>
    /// <param name="Translators">Names from the file's "_translators" (shown in About).</param>
    public sealed record LanguageInfo(string Code, string Name, int Percent, IReadOnlyList<string> Translators);

    /// <summary>English plus every embedded, downloaded and drop-in language file, read now (a language downloaded
    /// a moment ago is listed at once).</summary>
    public static IReadOnlyList<LanguageInfo> Available()
    {
        var list = new List<LanguageInfo> { new(English, "English", 100, []) };
        var template = Template();
        foreach (var code in AvailableCodes())
        {
            var file = LoadFile(code);
            if (file == null) continue;
            var done = file.Strings.Count(kv => kv.Value.Length > 0 && template.ContainsKey(kv.Key));
            var pct = template.Count > 0 ? (int)Math.Min(100, Math.Round(100.0 * done / template.Count)) : -1;
            list.Add(new LanguageInfo(code, file.Name ?? code, pct, file.Translators));
        }
        if (PseudoUnlocked) list.Add(new LanguageInfo(Pseudo, "Pseudo (testing)", 100, []));
        return list;
    }

    /// <summary>
    /// True for a file name that is a language code ("de", "fr", "zh-CN", "pt-BR", "sr-Latn"): a 2-3 letter language,
    /// then optional "-" parts of 2-8 letters / digits. Keeps copies and backups ("de.backup-2026-12-02", "de (old)")
    /// in the drop-in folder out of the language list.
    /// </summary>
    public static bool IsLanguageCode(string name) => LinuxAppSettings.IsLanguageCode(name);

    /// <summary>Languages that have a file (embedded, downloaded or drop-in), without English.</summary>
    public static IReadOnlyList<string> AvailableCodes()
    {
        var codes = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var res in typeof(Language).Assembly.GetManifestResourceNames())
            if (res.StartsWith(ResourcePrefix, StringComparison.Ordinal) && res.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                codes.Add(res[ResourcePrefix.Length..^5]);
        AddFolder(codes, DropInFolder, logSkipped: true);
        AddFolder(codes, DownloadedFolder, logSkipped: false);
        foreach (var code in _testCodes.Keys) codes.Add(code);
        codes.Remove(English); // en.json is the template, never a language
        codes.Remove(TemplateName);
        codes.Remove(Pseudo);
        return codes.ToList();
    }

    private static void AddFolder(SortedSet<string> codes, string folder, bool logSkipped)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (var f in Directory.EnumerateFiles(folder, "*.json"))
            {
                var name = Path.GetFileNameWithoutExtension(f);
                if (IsLanguageCode(name)) codes.Add(name);
                else if (logSkipped)
                    AppLog.Warn("localization", $"Skipped '{Path.GetFileName(f)}' in {folder}: not named like a language code (fr.json, zh-CN.json)");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("localization", $"Language folder {folder} unreadable", ex);
        }
    }

    /// <summary>The language to use for a saved setting: the setting if RHI has it (or a file for the same language,
    /// "pt-PT" → "pt-BR"), else the system language if RHI has it ("" = follow the system), else English.</summary>
    public static string Resolve(string? setting)
    {
        var codes = AvailableCodes();
        if (!string.IsNullOrWhiteSpace(setting))
        {
            var value = setting.Trim();
            if (value.Equals(Pseudo, StringComparison.OrdinalIgnoreCase)) return PseudoUnlocked ? Pseudo : English;
            if (IsEnglish(value)) return English;
            if (codes.FirstOrDefault(c => c.Equals(value, StringComparison.OrdinalIgnoreCase)) is { } hit) return hit;
            if (MatchCulture(value, codes) is { } family) return family;
            // A saved language whose file is gone: follow the system instead
        }
        return SystemLanguage(codes);
    }

    private static bool IsEnglish(string code) => LinuxAppSettings.IsEnglishUiLanguage(code);

    /// <summary>
    /// The system's language among <paramref name="codes"/> ("en" when none): the locale's message language as gettext
    /// reads it — LANGUAGE's list first (when the locale is not C/POSIX), then LC_ALL, LC_MESSAGES, LANG — where
    /// "pt_BR.UTF-8@euro" is "pt-BR". An English entry stops the search (English is a language RHI has).
    /// </summary>
    public static string SystemLanguage(IReadOnlyList<string> codes)
    {
        var locale = new[] { "LC_ALL", "LC_MESSAGES", "LANG" }.Select(LinuxPaths.Environment).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        var candidates = new List<string>();
        if (PosixName(locale) is not null && LinuxPaths.Environment("LANGUAGE") is { Length: > 0 } list)
            candidates.AddRange(list.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (locale is not null) candidates.Add(locale);
        foreach (var candidate in candidates)
        {
            if (PosixName(candidate) is not { } name) continue;
            if (IsEnglish(name)) return English;
            if (codes.FirstOrDefault(c => c.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } exact) return exact;
            if (MatchCulture(name, codes) is { } hit) return hit;
        }
        return English;
    }

    /// <summary>"pt_BR.UTF-8@euro" → "pt-BR"; null for C / POSIX / empty.</summary>
    internal static string? PosixName(string? locale)
    {
        if (string.IsNullOrWhiteSpace(locale)) return null;
        var name = locale.Trim();
        var cut = name.IndexOfAny(['.', '@']);
        if (cut >= 0) name = name[..cut];
        name = name.Replace('_', '-');
        if (name.Length == 0 || name is "C" or "POSIX") return null;
        return IsLanguageCode(name) ? name : null;
    }

    /// <summary>Picks the file for a culture: exact ("pt-BR"), then Chinese script (zh-Hans → zh-CN, zh-Hant → zh-TW),
    /// then the bare language ("fr-CA" → "fr"), then any region of it ("pt" → "pt-BR"). English is no file: null.</summary>
    public static string? MatchCulture(CultureInfo culture, IReadOnlyList<string> codes) => MatchCulture(culture.Name, codes);

    /// <inheritdoc cref="MatchCulture(CultureInfo, IReadOnlyList{string})"/>
    public static string? MatchCulture(string name, IReadOnlyList<string> codes)
    {
        string? Find(string c) => codes.FirstOrDefault(x => x.Equals(c, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(name)) return null;
        if (Find(name) is { } exact) return exact;
        var lang = name.Split('-')[0];
        if (lang.Equals("zh", StringComparison.OrdinalIgnoreCase))
        {
            var traditional = name.Contains("Hant", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith("-TW", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith("-HK", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith("-MO", StringComparison.OrdinalIgnoreCase);
            return Find(traditional ? "zh-TW" : "zh-CN") ?? Find("zh");
        }
        if (lang.Equals(English, StringComparison.OrdinalIgnoreCase)) return null;
        return Find(lang) ?? codes.FirstOrDefault(x => x.StartsWith(lang + "-", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Makes <paramref name="code"/> the active language (English, the pseudo-language or a file). UI already
    /// built keeps its text: RHI calls this at start-up, so a new choice in Settings is used after a restart. A language
    /// keeps the strings it was loaded with (a download during the run waits for the next start); changing to another
    /// language reads that one's files again (review S5).</summary>
    public static void Use(string code)
    {
        if (!string.IsNullOrWhiteSpace(code) && !code.Equals(Current, StringComparison.OrdinalIgnoreCase) && !_testCodes.ContainsKey(code))
        {
            _loaded.TryRemove(code, out _);
            Generation++;
        }
        if (string.IsNullOrWhiteSpace(code) || IsEnglish(code))
        {
            _strings = new Dictionary<string, string>();
            Current = English;
        }
        else if (code.Equals(Pseudo, StringComparison.OrdinalIgnoreCase))
        {
            _strings = new Dictionary<string, string>();
            Current = Pseudo;
        }
        else if (Strings(code) is { Count: > 0 } strings)
        {
            _strings = strings;
            Current = AvailableCodes().FirstOrDefault(c => c.Equals(code, StringComparison.OrdinalIgnoreCase)) ?? code;
        }
        else
        {
            AppLog.Warn("localization", $"No usable file for '{code}'; English");
            _strings = new Dictionary<string, string>();
            Current = English;
        }
        _formatFailures.Clear();
    }

    /// <summary>Tests: use a parsed file as language <paramref name="code"/>.</summary>
    internal static void UseForTests(string code, LanguageFile file)
    {
        _testCodes[code] = 0;
        _loaded[code] = file;
        Generation++;
        _strings = file.Strings;
        Current = code;
        _formatFailures.Clear();
    }

    /// <summary>Tests: read drop-in and downloaded files from these folders (and forget loaded files) until disposed.</summary>
    internal static IDisposable UseFoldersForTests(string dropIn, string downloaded)
    {
        var previous = _testFolders;
        _testFolders = (dropIn, downloaded);
        Forget();
        return new Restore(() => { _testFolders = previous; Forget(); });
    }

    /// <summary>Forgets the files loaded so far (a download, tests): a later lookup reads them again.</summary>
    internal static void Forget()
    {
        _loaded.Clear();
        _testCodes.Clear();
        Generation++;
    }

    /// <summary>Counts <see cref="Forget"/>s, so what is worked out from the files (UiLocalizationService) is redone.</summary>
    internal static int Generation { get; private set; }

    private sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    /// <summary>Translators of every language file, for About (language name → names).</summary>
    public static IReadOnlyList<(string Language, IReadOnlyList<string> Translators)> Credits()
    {
        var list = new List<(string Language, IReadOnlyList<string> Translators)>();
        foreach (var code in AvailableCodes())
            if (LoadFile(code) is { Translators.Count: > 0 } file)
                list.Add((file.Name ?? code, file.Translators));
        return list;
    }

    // ── Files ───────────────────────────────────────────────────────────────────────

    internal sealed record LanguageFile(string? Name, IReadOnlyList<string> Translators, IReadOnlyDictionary<string, string> Strings);

    private static LanguageFile? LoadFile(string code)
    {
        // Drop-in first (a translator's work in progress), then the downloaded copy laid over the one built into RHI
        try
        {
            var dropIn = Path.Combine(DropInFolder, code + ".json");
            if (File.Exists(dropIn) && Parse(File.ReadAllText(dropIn, Encoding.UTF8), dropIn) is { } parsed) return Sanitize(parsed, dropIn);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("localization", $"Drop-in '{code}.json' unreadable", ex);
        }
        LanguageFile? downloaded = null;
        try
        {
            var path = Path.Combine(DownloadedFolder, code + ".json");
            if (File.Exists(path) && Parse(File.ReadAllText(path, Encoding.UTF8), "downloaded " + code + ".json") is { } parsed)
                downloaded = Sanitize(parsed, "downloaded " + code + ".json");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("localization", $"Downloaded '{code}.json' unreadable", ex);
        }
        return Overlay(Embedded(code), downloaded);
    }

    private static LanguageFile? Embedded(string code)
    {
        var name = typeof(Language).Assembly.GetManifestResourceNames()
            .FirstOrDefault(r => r.Equals(ResourcePrefix + code + ".json", StringComparison.OrdinalIgnoreCase));
        if (name is null) return null;
        using var stream = typeof(Language).Assembly.GetManifestResourceStream(name);
        if (stream is null) return null;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return Parse(reader.ReadToEnd(), "embedded " + code + ".json") is { } file ? Sanitize(file, "embedded " + code + ".json") : null;
    }

    private static readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> _embeddedStrings = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The strings built into RHI for <paramref name="code"/>, whatever a drop-in or download says (review S4: the
    /// Portuguese the Linux services write is matched on these).</summary>
    internal static IReadOnlyDictionary<string, string> EmbeddedStrings(string code)
        => _embeddedStrings.GetOrAdd(code, c => Embedded(c)?.Strings ?? new Dictionary<string, string>());

    /// <summary>
    /// The entries of a language file RHI uses (review S1/S2): a text that isn't blank, and for a key in en.json the same
    /// <c>{0}</c> <c>{1}</c>… as its English. A translation that would throw in string.Format, or show a stray <c>{9}</c>, is
    /// dropped (logged) and its English shows; keys en.json doesn't have are kept for <see cref="L(string)"/>.
    /// </summary>
    internal static LanguageFile Sanitize(LanguageFile file, string source)
    {
        var template = Template();
        var kept = new Dictionary<string, string>(StringComparer.Ordinal);
        var dropped = new List<string>();
        foreach (var (key, value) in file.Strings)
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            if (template.TryGetValue(key, out var english) && !SamePlaceholders(english, value)) { dropped.Add(key); continue; }
            kept[key] = value;
        }
        if (dropped.Count > 0)
            AppLog.Warn("localization", $"{source}: {dropped.Count} translation(s) with placeholders unlike the English left out (English shown): {string.Join(" | ", dropped.Take(5))}");
        return file with { Strings = kept };
    }

    /// <summary>The same {0} {1}… as the English (tools/i18n.py check's rule): a format string's items, in any order; none
    /// for text that has none. English that isn't a format string checks nothing.</summary>
    internal static bool SamePlaceholders(string english, string translation)
    {
        if (FormatItems(english) is not { } items) return true;
        var yours = FormatItems(translation);
        // English without items: the translation must parse with none too (review r3 S12: "Sprache {" would throw).
        if (items.Count == 0) return yours is { Count: 0 };
        if (yours is null || !yours.SequenceEqual(items)) return false;
        // Review S12: and .NET must parse it ("{0\t}" has the same items but string.Format throws on it).
        try { System.Text.CompositeFormat.Parse(translation); return true; }
        catch (FormatException) { return false; }
    }

    /// <summary>The {0} / {1,5} / {0:P0} items of a .NET format string, sorted; null when string.Format would throw.</summary>
    internal static List<string>? FormatItems(string s)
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
                if (!FormatItemPattern().IsMatch(body)) return null;
                items.Add(Regex.Replace(body, " +", ""));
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

    /// <summary>The downloaded file laid over the embedded one: its non-empty strings, name and translators win; strings
    /// only the embedded copy has stay (main's file may have dropped strings this RHI version still shows).</summary>
    internal static LanguageFile? Overlay(LanguageFile? embedded, LanguageFile? downloaded)
    {
        if (downloaded == null) return embedded;
        if (embedded == null) return downloaded;
        var strings = new Dictionary<string, string>(embedded.Strings, StringComparer.Ordinal);
        foreach (var (k, v) in downloaded.Strings)
            if (v.Length > 0 || !strings.ContainsKey(k)) strings[k] = v;
        return new LanguageFile(downloaded.Name ?? embedded.Name,
            downloaded.Translators.Count > 0 ? downloaded.Translators : embedded.Translators, strings);
    }

    /// <summary>Reads a language file. "_language" and "_translators" are information about the file (only those two: UI
    /// text may itself start with "_"); anything that isn't a string value is ignored. Null (logged) when the file isn't
    /// a JSON object.</summary>
    internal static LanguageFile? Parse(string json, string source)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                AppLog.Warn("localization", $"{source} isn't a JSON object; ignored");
                return null;
            }
            string? name = null;
            var translators = new List<string>();
            var strings = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.Name == "_language" && p.Value.ValueKind == JsonValueKind.String) name = p.Value.GetString();
                else if (p.Name == "_translators" && p.Value.ValueKind == JsonValueKind.Array)
                    translators.AddRange(p.Value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String)
                        .Select(v => v.GetString()!.Trim()).Where(s => s.Length > 0));
                else if (p.Name is not ("_language" or "_translators") && p.Value.ValueKind == JsonValueKind.String)
                    strings[p.Name] = p.Value.GetString() ?? "";
            }
            return new LanguageFile(string.IsNullOrWhiteSpace(name) ? null : name.Trim(), translators, strings);
        }
        catch (JsonException ex)
        {
            AppLog.Warn("localization", $"{source} isn't valid JSON", ex);
            return null;
        }
    }

    private static IReadOnlyDictionary<string, string>? _template;

    /// <summary>en.json, embedded: every UI string and its English.</summary>
    internal static IReadOnlyDictionary<string, string> Template()
    {
        if (_template is { } t) return t;
        using var stream = typeof(Language).Assembly.GetManifestResourceStream(ResourcePrefix + TemplateName + ".json");
        var strings = new Dictionary<string, string>(StringComparer.Ordinal);
        if (stream != null)
        {
            using var reader = new StreamReader(stream, Encoding.UTF8);
            if (Parse(reader.ReadToEnd(), "template") is { } file) strings = new Dictionary<string, string>(file.Strings, StringComparer.Ordinal);
        }
        return _template = strings;
    }

    // ── Pseudo-language ─────────────────────────────────────────────────────────────

    private static readonly Dictionary<char, char> Accents = new()
    {
        ['a'] = 'á', ['e'] = 'é', ['i'] = 'î', ['o'] = 'ö', ['u'] = 'ü', ['c'] = 'ç', ['n'] = 'ñ', ['s'] = 'š', ['y'] = 'ý', ['z'] = 'ž',
        ['A'] = 'Å', ['E'] = 'É', ['I'] = 'Î', ['O'] = 'Ö', ['U'] = 'Ü', ['C'] = 'Ç', ['N'] = 'Ñ', ['S'] = 'Š', ['Y'] = 'Ý', ['Z'] = 'Ž',
    };

    /// <summary>"[Ŝéţţîñĝš ~~~]": accented, padded ~35%, placeholders like {0} left as they are.</summary>
    internal static string PseudoText(string english)
    {
        var sb = new StringBuilder(english.Length * 2);
        sb.Append('[');
        var depth = 0;
        foreach (var ch in english)
        {
            if (ch == '{') depth++;
            if (depth == 0 && Accents.TryGetValue(ch, out var a)) sb.Append(a); else sb.Append(ch);
            if (ch == '}' && depth > 0) depth--;
        }
        var pad = Math.Max(1, (int)Math.Ceiling(english.Length * 0.35));
        sb.Append(' ').Append('~', pad).Append(']');
        return sb.ToString();
    }

    [GeneratedRegex(@"^(\d+) *(, *-?\d+ *)?(:[^{}]*)?$")]
    private static partial Regex FormatItemPattern();

    /// <summary>"Ui.Refresh|" (a code key's context) or "platform|" / "platform.exact|" / "platform.pt|".</summary>
    [GeneratedRegex(@"^(?:[A-Z][A-Za-z0-9]*(?:\.[A-Za-z0-9_]+)+|platform(?:\.exact|\.pt)?)\|")]
    internal static partial Regex KeyPrefix();
}
