using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using RHI.Core.Deployment;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Paths;

namespace RHI.Platform.Linux.Spotlight;

/// <summary>One post. <c>Update</c> = its developer marked it as patch notes.</summary>
public sealed record SteamNews(string Title, string Url, DateTime Date, string Summary, string? Image, bool Update);

public sealed record SteamAbout(string Description, string ReleaseDate, IReadOnlyList<string> Developers, IReadOnlyList<string> Publishers,
    IReadOnlyList<string> Genres, int? Metacritic, string? MetacriticUrl, string? Website, int Positive, int Reviews);

/// <summary>
/// #338 (upstream 2.9.6.10 SteamGameInfoService): a game's news and store details from Steam's public pages, for Spotlight's
/// News and About the game cards. Works for a game from any store, as long as the same game is on Steam: its AppID comes from
/// what RHI already knows, else from a search by name in Steam's store (remembered; a miss for a week).
/// <para>Anonymous: no key, no account, and the client given here has no cookies (AppComposition); what is sent is the AppID,
/// or the game's title for the search, and RHI's language for the details. Rate limits: one request at a time per file, the
/// News and About cards share the AppID search, news is kept for an hour and details for a week (older copies are used when
/// Steam can't be reached), and after Steam answers 429 (too many requests) nothing is asked for 5 minutes. Cached in RHI's
/// cache folder (<c>steam_info</c>); copies unused for a month are removed. Download policies
/// <see cref="DownloadSources.SteamWebApi"/> (news) and <see cref="DownloadSources.SteamStoreInfo"/> (store pages).</para>
/// </summary>
public sealed class SteamGameInfoService
{
    public static readonly TimeSpan NewsFresh = TimeSpan.FromHours(1), AboutFresh = TimeSpan.FromDays(7), UnknownFresh = TimeSpan.FromDays(7);
    public static readonly TimeSpan TooManyWait = TimeSpan.FromMinutes(5);
    public const int NewsCount = 20;

    private readonly HttpClient _http;
    private readonly string _folder;
    private readonly Func<DateTime> _utcNow;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);
    private readonly object _idsLock = new();
    private Dictionary<string, FoundId>? _ids;
    private DateTime _waitUntilUtc = DateTime.MinValue;

    private sealed record FoundId(int Id, DateTime Utc); // Id 0 = not on Steam

    public SteamGameInfoService(HttpClient http, string? folder = null, Func<DateTime>? utcNow = null)
    {
        _http = http;
        _folder = folder ?? Path.Combine(LinuxPaths.RhiCache, "steam_info");
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    private string IdsPath => Path.Combine(_folder, "ids.json");

    // ---- which game it is ------------------------------------------------------------------------------------------

    /// <summary>The game's AppID: <paramref name="known"/>, else found by name. Null = it isn't on Steam (or Steam couldn't be asked).</summary>
    public async Task<int?> FindAppIdAsync(string name, int? known, CancellationToken cancellationToken)
    {
        if (known is > 0) return known;
        var key = TimeToBeatService.Key(name);
        if (key.Length == 0) return null;
        var gate = _gates.GetOrAdd("id " + key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await SearchAppIdAsync(name, key, cancellationToken).ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    private async Task<int?> SearchAppIdAsync(string name, string key, CancellationToken cancellationToken)
    {
        lock (_idsLock)
        {
            _ids ??= ReadIds();
            if (_ids.TryGetValue(key, out var hit) && (hit.Id > 0 || _utcNow() - hit.Utc < UnknownFresh)) return hit.Id > 0 ? hit.Id : null;
        }
        var found = 0;
        foreach (var term in Names(name))
        {
            var json = await GetAsync($"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(term)}&l=english&cc=US",
                DownloadSources.SteamStoreInfo, cancellationToken).ConfigureAwait(false);
            if (json is null) return null; // asked again next time
            if ((found = MatchSearch(json, term)) > 0) break;
        }
        lock (_idsLock)
        {
            _ids![key] = new(found, _utcNow());
            try
            {
                Directory.CreateDirectory(_folder);
                AtomicFile.WriteStoreFile(IdsPath, JsonSerializer.SerializeToUtf8Bytes(_ids));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("steam-info", "AppID list not saved", ex); }
        }
        return found > 0 ? found : null;
    }

    private Dictionary<string, FoundId> ReadIds()
    {
        try
        {
            if (File.Exists(IdsPath))
                return JsonSerializer.Deserialize<Dictionary<string, FoundId>>(File.ReadAllBytes(IdsPath)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { AppLog.Warn("steam-info", "AppID list unreadable", ex); }
        return new();
    }

    /// <summary>The name, then without what stores add to it ("- Windows", "Deluxe Edition", "Demo").</summary>
    public static List<string> Names(string name)
    {
        var plain = StoreNameSuffix.StripPlatform(name) ?? name;
        return new[] { plain, StoreNameSuffix.StripEdition(plain), StoreNameSuffix.StripTrial(plain) }
            .OfType<string>().Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The AppID of the search result with exactly this name (letters and digits compared), else 0.</summary>
    public static int MatchSearch(string json, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return 0;
            var key = TimeToBeatService.Key(name);
            foreach (var item in items.EnumerateArray())
                if (item.TryGetProperty("name", out var n) && item.TryGetProperty("id", out var id) && TimeToBeatService.Key(n.GetString() ?? "") == key
                    && (!item.TryGetProperty("type", out var type) || type.GetString() == "app"))
                    return id.GetInt32();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { AppLog.Warn("steam-info", "Store search answer unreadable", ex); }
        return 0;
    }

    // ---- news ------------------------------------------------------------------------------------------------------

    /// <summary>The game's own posts, newest first. Null = Steam couldn't be reached and there's no copy.</summary>
    public async Task<IReadOnlyList<SteamNews>?> GetNewsAsync(int appId, CancellationToken cancellationToken)
    {
        var json = await CachedAsync($"news_{appId.ToString(CultureInfo.InvariantCulture)}.json", NewsFresh,
            $"https://api.steampowered.com/ISteamNews/GetNewsForApp/v2/?appid={appId.ToString(CultureInfo.InvariantCulture)}&count={NewsCount}&maxlength=0&feeds=steam_community_announcements",
            DownloadSources.SteamWebApi, cancellationToken).ConfigureAwait(false);
        return json is null ? null : ParseNews(json);
    }

    public static List<SteamNews> ParseNews(string json)
    {
        var list = new List<SteamNews>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("appnews", out var news) || !news.TryGetProperty("newsitems", out var items)) return list;
            foreach (var n in items.EnumerateArray())
            {
                var url = Text(n, "url");
                var title = Plain(Text(n, "title"), 200);
                if (title.Length == 0 || !IsSteam(url)) continue;
                var body = Text(n, "contents");
                var update = n.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Array && tags.EnumerateArray().Any(t => t.GetString() == "patchnotes");
                var date = n.TryGetProperty("date", out var d) && d.TryGetInt64(out var seconds) ? seconds : 0;
                list.Add(new(title, url, DateTimeOffset.FromUnixTimeSeconds(date).UtcDateTime, Plain(body, 260), FirstImage(body), update));
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentOutOfRangeException) { AppLog.Warn("steam-info", "News answer unreadable", ex); }
        return list.OrderByDescending(n => n.Date).ToList();
    }

    /// <summary>Only Steam's own pages are opened from the card.</summary>
    public static bool IsSteam(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
        && (u.Host.EndsWith(".steampowered.com", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith("steamcommunity.com", StringComparison.OrdinalIgnoreCase)
            || u.Host.EndsWith(".akamaihd.net", StringComparison.OrdinalIgnoreCase));

    /// <summary>The post's first picture, when it's on Steam's own server.</summary>
    public static string? FirstImage(string body)
    {
        var m = Regex.Match(body, @"\{STEAM_CLAN_IMAGE\}/(\d+/[0-9a-f]+\.(?:jpg|jpeg|png))", RegexOptions.IgnoreCase);
        return m.Success ? "https://clan.akamai.steamstatic.com/images/" + m.Groups[1].Value : null;
    }

    /// <summary>Text without Steam's tags, HTML and line breaks, cut at a word.</summary>
    public static string Plain(string text, int most)
    {
        text = Regex.Replace(text, @"\[(img|previewyoutube|video)\b[^\]]*\].*?\[/\1\]", " ", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        text = Regex.Replace(text, @"\{STEAM_CLAN_IMAGE\}\S*", " ");
        text = Regex.Replace(text, @"\[/?[a-z*][^\]\r\n]{0,400}\]|\[\*\]", " ", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"<[^>]{1,600}>", " ");
        text = Regex.Replace(WebUtility.HtmlDecode(text).Replace("\\[", "["), @"\s+", " ").Trim();
        text = Regex.Replace(text, @" ([.,!?:;])(?=\s|$)", "$1");
        if (text.Length <= most) return text;
        var cut = text.LastIndexOf(' ', most);
        return text[..(cut > most / 2 ? cut : most)].TrimEnd(' ', ',', '.', ':', ';', '-') + "…";
    }

    // ---- about -----------------------------------------------------------------------------------------------------

    /// <summary>Store details in RHI's language. Null = not to be had (Steam couldn't be reached, or the page isn't public).</summary>
    public async Task<SteamAbout?> GetAboutAsync(int appId, string uiLanguage, CancellationToken cancellationToken)
    {
        var language = SteamLanguage(uiLanguage);
        var id = appId.ToString(CultureInfo.InvariantCulture);
        var details = CachedAsync($"about_{id}_{language}.json", AboutFresh, $"https://store.steampowered.com/api/appdetails?appids={id}&l={language}",
            DownloadSources.SteamStoreInfo, cancellationToken);
        var reviews = CachedAsync($"reviews_{id}.json", AboutFresh, $"https://store.steampowered.com/appreviewhistogram/{id}?l=english",
            DownloadSources.SteamStoreInfo, cancellationToken); // what the store page's review graph reads
        return await details.ConfigureAwait(false) is { } json ? ParseAbout(json, await reviews.ConfigureAwait(false)) : null;
    }

    /// <summary>Steam's name for RHI's language (upstream's table).</summary>
    public static string SteamLanguage(string code) => code.ToLowerInvariant() switch
    {
        "de" or "de-de" => "german", "fr" or "fr-fr" => "french", "es" => "spanish", "it" => "italian", "ru" or "ru-ru" => "russian", "pl" => "polish",
        "pt-br" => "brazilian", "pt" => "portuguese", "ja" => "japanese", "ko" => "koreana", "zh-cn" => "schinese", "zh-tw" => "tchinese",
        "tr" => "turkish", "uk" => "ukrainian", "nl" => "dutch", "cs" => "czech",
        _ => "english",
    };

    public static SteamAbout? ParseAbout(string json, string? reviews)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var app = doc.RootElement.EnumerateObject().FirstOrDefault().Value;
            if (app.ValueKind != JsonValueKind.Object || !app.TryGetProperty("data", out var d)) return null;
            static List<string> Strings(JsonElement from, string name, string? inner = null) =>
                from.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
                    ? a.EnumerateArray().Select(x => inner is null ? x.GetString() : Text(x, inner)).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!).ToList() : new();
            int? score = null;
            string? scoreUrl = null;
            if (d.TryGetProperty("metacritic", out var meta) && meta.TryGetProperty("score", out var sc) && sc.TryGetInt32(out var value))
                (score, scoreUrl) = (value, Web(Text(meta, "url")));
            var (positive, total) = ParseReviews(reviews);
            return new(Plain(Text(d, "short_description"), 600), d.TryGetProperty("release_date", out var release) ? Text(release, "date") : "",
                Strings(d, "developers"), Strings(d, "publishers"), Strings(d, "genres", "description"), score, scoreUrl, Web(Text(d, "website")), positive, total);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            AppLog.Warn("steam-info", "Store details unreadable", ex);
            return null;
        }
        static string? Web(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) ? url : null;
    }

    /// <summary>Positive reviews and all of them, summed over the graph's months. 0, 0 = not known.</summary>
    public static (int Positive, int Total) ParseReviews(string? json)
    {
        if (json is null) return default;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("results", out var r) || r.ValueKind != JsonValueKind.Object
                || !r.TryGetProperty("rollups", out var months) || months.ValueKind != JsonValueKind.Array) return default;
            int up = 0, down = 0;
            foreach (var m in months.EnumerateArray())
            {
                if (m.TryGetProperty("recommendations_up", out var u)) up += u.GetInt32();
                if (m.TryGetProperty("recommendations_down", out var dn)) down += dn.GetInt32();
            }
            return (up, up + down);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            AppLog.Warn("steam-info", "Review answer unreadable", ex);
            return default;
        }
    }

    /// <summary>How Steam sums up the reviews (upstream ReviewWord): Few, Overwhelming, VeryPositive, MostlyPositive, Mixed, MostlyNegative.</summary>
    public static string ReviewWordKey(int positive, int total)
    {
        var share = total == 0 ? 0 : 100.0 * positive / total;
        return total < 10 ? "Few"
            : share >= 95 && total >= 500 ? "Overwhelming"
            : share >= 80 ? "VeryPositive"
            : share >= 70 ? "MostlyPositive"
            : share >= 40 ? "Mixed"
            : "MostlyNegative";
    }

    public static string StorePage(int appId) => $"https://store.steampowered.com/app/{appId.ToString(CultureInfo.InvariantCulture)}";
    public static string NewsPage(int appId) => $"https://store.steampowered.com/news/app/{appId.ToString(CultureInfo.InvariantCulture)}";

    private static string Text(JsonElement from, string name) =>
        from.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    // ---- loading ---------------------------------------------------------------------------------------------------

    private async Task<string?> CachedAsync(string file, TimeSpan fresh, string url, TrustedDownloadPolicy policy, CancellationToken cancellationToken)
    {
        var path = Path.Combine(_folder, file);
        var gate = _gates.GetOrAdd(file, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string? old = null;
            if (File.Exists(path))
            {
                old = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
                if (_utcNow() - File.GetLastWriteTimeUtc(path) < fresh) return old;
            }
            var json = await GetAsync(url, policy, cancellationToken).ConfigureAwait(false);
            if (json?.TrimStart().StartsWith('{') != true) return old; // Steam sends its home page for an address it doesn't know
            Directory.CreateDirectory(_folder);
            AtomicFile.WriteStoreFile(path, System.Text.Encoding.UTF8.GetBytes(json));
            File.SetLastWriteTimeUtc(path, _utcNow());
            return json;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("steam-info", $"{file} not kept", ex);
            return null;
        }
        finally { gate.Release(); }
    }

    /// <summary>Whether a 429 holds every request back now.</summary>
    public bool Waiting => _utcNow() < _waitUntilUtc;

    private async Task<string?> GetAsync(string url, TrustedDownloadPolicy policy, CancellationToken cancellationToken)
    {
        if (Waiting) return null;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(20));
            return await TrustedDownload.GetStringAsync(_http, url, policy, "application/json", limit.Token,
                onResponse: response =>
                {
                    if (response.StatusCode == HttpStatusCode.TooManyRequests) _waitUntilUtc = _utcNow() + TooManyWait;
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidDataException or UntrustedDownloadException or IOException)
        {
            AppLog.Warn("steam-info", $"No answer from {TrustedDownload.WithoutQuery(url)}", ex);
            return null;
        }
    }

    /// <summary>Removes copies that haven't been used for a month.</summary>
    public void CleanUp()
    {
        try
        {
            if (!Directory.Exists(_folder)) return;
            foreach (var file in Directory.EnumerateFiles(_folder, "*_*.json"))
                if (_utcNow() - File.GetLastWriteTimeUtc(file) > TimeSpan.FromDays(30)) File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("steam-info", "Old copies not removed", ex); }
    }
}
