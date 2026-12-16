using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using RHI.Core.Deployment;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Paths;

namespace RHI.Platform.Linux.Spotlight;

/// <summary>Average times in minutes (0 = not known), and how many players they come from (upstream 2.9.6.10 TimeToBeat).</summary>
public sealed record TimeToBeat(string Name, int Main, int Extras, int Complete, int Players, string Slug)
{
    /// <summary>The game's IGDB page, when its slug is plain letters, digits and dashes.</summary>
    public string? Url => Slug.Length > 0 && Slug.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ? "https://www.igdb.com/games/" + Slug : null;
}

/// <summary>
/// #338 (upstream 2.9.6.10 TimeToBeatService): how long a game takes, from IGDB players' own submissions, for Spotlight's
/// Time to beat card. One file for everyone, upstream's <c>database/time_to_beat.json</c>, fetched at runtime as
/// <c>pcgw_data.json</c> is (<see cref="Detection.PcgwCentralDataService"/>): a copy in RHI's cache folder is used straight away;
/// once it is a day old it is revalidated with its ETag (an unchanged file costs one 304); a failed check is tried again after
/// 30 minutes and the copy on disk stays in use. Download policy <see cref="DownloadSources.TimeToBeatData"/>.
/// </summary>
public sealed class TimeToBeatService
{
    public const string DataUrl = "https://raw.githubusercontent.com/RankFTW/RHI/main/database/time_to_beat.json";
    public static readonly TimeSpan CheckEvery = TimeSpan.FromHours(24), RetryAfter = TimeSpan.FromMinutes(30);

    private readonly HttpClient _http;
    private readonly string _cachePath;
    private readonly string _etagPath;
    private readonly string _url;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private TimeToBeatData? _data;
    private DateTimeOffset _nextCheck = DateTimeOffset.MinValue;

    public TimeToBeatService(HttpClient http, string? cachePath = null, string? url = null, TimeProvider? time = null)
    {
        _http = http;
        _cachePath = cachePath ?? Path.Combine(LinuxPaths.RhiCache, "time_to_beat.json");
        _etagPath = _cachePath + ".etag";
        _url = url ?? DataUrl;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The file: the copy on disk at once, after a look for a newer one when that is due. Null = none yet.</summary>
    public async Task<TimeToBeatData?> GetAsync(CancellationToken cancellationToken)
    {
        if (_data is not null && _time.GetUtcNow() < _nextCheck) return _data;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_data is null) ReadCache();
            if (_time.GetUtcNow() < _nextCheck) return _data;
            _nextCheck = _time.GetUtcNow() + (await DownloadAsync(cancellationToken).ConfigureAwait(false) ? CheckEvery : RetryAfter);
            return _data;
        }
        finally { _gate.Release(); }
    }

    private void ReadCache()
    {
        try
        {
            if (!File.Exists(_cachePath)) return;
            using (var file = File.OpenRead(_cachePath)) _data = TimeToBeatData.Parse(file);
            // Checked within the last day (a check touches the file): no need to ask again after a restart.
            var due = new DateTimeOffset(File.GetLastWriteTimeUtc(_cachePath), TimeSpan.Zero) + CheckEvery;
            if (due > _nextCheck && due <= _time.GetUtcNow() + CheckEvery) _nextCheck = due;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            AppLog.Warn("time-to-beat", $"Cached copy unusable: {_cachePath}", ex);
        }
    }

    private async Task<bool> DownloadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var uri = TrustedDownload.Validate(_url, DownloadSources.TimeToBeatData);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd(RHI.Core.RhiProductInfo.UserAgent);
            if (_data is not null && File.Exists(_etagPath))
                request.Headers.TryAddWithoutValidation("If-None-Match", (await File.ReadAllTextAsync(_etagPath, cancellationToken).ConfigureAwait(false)).Trim());
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(60));
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                File.SetLastWriteTimeUtc(_cachePath, _time.GetUtcNow().UtcDateTime);
                return true;
            }
            if (!response.IsSuccessStatusCode)
            {
                AppLog.Warn("time-to-beat", $"HTTP {(int)response.StatusCode} from {_url}");
                return false;
            }
            DownloadSources.TimeToBeatData.ValidateFinal(response, _url);
            var bytes = await ReadCappedAsync(response, DownloadSources.TimeToBeatData.MaxBytes, limit.Token).ConfigureAwait(false);
            var data = TimeToBeatData.Parse(new MemoryStream(bytes));
            if (data.Count == 0) throw new InvalidDataException("time_to_beat.json lists no games.");
            _data = data;
            Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
            AtomicFile.WriteStoreFile(_cachePath, bytes);
            if (response.Headers.ETag?.Tag is { } etag) AtomicFile.WriteStoreFile(_etagPath, Encoding.UTF8.GetBytes(etag));
            else if (File.Exists(_etagPath)) File.Delete(_etagPath);
            AppLog.Current?.Write("time-to-beat", $"time_to_beat.json: {data.Count} games");
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException
                                      or JsonException or InvalidOperationException or KeyNotFoundException or FormatException or UntrustedDownloadException
                                      or InvalidDataException)
        {
            AppLog.Warn("time-to-beat", $"time_to_beat.json not downloaded from {_url}", ex);
            return false;
        }
    }

    private static async Task<byte[]> ReadCappedAsync(HttpResponseMessage response, long max, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength > max) throw new InvalidDataException($"time_to_beat.json is larger than {max} bytes.");
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > max) throw new InvalidDataException($"time_to_beat.json is larger than {max} bytes.");
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    /// <summary>Letters and digits only, without accents, so "ABZÛ" and "Abzu™" match (upstream Key).</summary>
    public static string Key(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var c in name.Normalize(NormalizationForm.FormD))
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    /// <summary>Minutes as "45 min", "4.5 h" or "38 h" (an average, so no more exact than that): the number and whether it is hours.</summary>
    public static (string Number, bool Hours) Format(int minutes) => minutes < 60
        ? (minutes.ToString(CultureInfo.CurrentCulture), false)
        : (minutes < 600
            ? (Math.Round(minutes / 30.0, MidpointRounding.AwayFromZero) / 2).ToString("0.#", CultureInfo.CurrentCulture)
            : Math.Round(minutes / 60.0, MidpointRounding.AwayFromZero).ToString("N0", CultureInfo.CurrentCulture), true);
}

/// <summary>The parsed <c>time_to_beat.json</c>, looked up by Steam AppID or name (upstream TimeToBeatService.Data).</summary>
public sealed class TimeToBeatData
{
    private readonly Dictionary<int, TimeToBeat> _byApp = new();
    private readonly Dictionary<string, (TimeToBeat Times, bool HasApp)> _byName = new(StringComparer.Ordinal);

    public int Count { get; private set; }

    /// <summary>
    /// The times for a game, or null. With an AppID the file doesn't know, a same-named game that is on Steam under another
    /// AppID isn't used: it's a different one (Prey 2006 / 2017). Names are tried as they are, then without what stores add
    /// (" - Windows", editions, demos).
    /// </summary>
    public TimeToBeat? Find(string name, int? appId)
    {
        if (appId is int id && _byApp.TryGetValue(id, out var byApp)) return byApp;
        var plain = StoreNameSuffix.StripPlatform(name);
        foreach (var n in new[] { name, plain, StoreNameSuffix.StripEdition(plain ?? name), StoreNameSuffix.StripTrial(name) })
            if (n is not null && TimeToBeatService.Key(n) is { Length: > 0 } key && _byName.TryGetValue(key, out var hit) && (appId is not > 0 || !hit.HasApp))
                return hit.Times;
        return null;
    }

    /// <summary>Reads the file: <c>{"games":[[name, main, extras, complete, players, [Steam AppIDs], IGDB slug], …]}</c>.</summary>
    public static TimeToBeatData Parse(Stream json)
    {
        var data = new TimeToBeatData();
        using var doc = JsonDocument.Parse(json);
        foreach (var g in doc.RootElement.GetProperty("games").EnumerateArray())
        {
            if (g.ValueKind != JsonValueKind.Array || g.GetArrayLength() < 6) continue;
            var times = new TimeToBeat(g[0].GetString() ?? "", g[1].GetInt32(), g[2].GetInt32(), g[3].GetInt32(), g[4].GetInt32(),
                g.GetArrayLength() > 6 ? g[6].GetString() ?? "" : "");
            if (times is { Main: <= 0, Extras: <= 0, Complete: <= 0 }) continue;
            data.Count++;
            foreach (var app in g[5].EnumerateArray()) data._byApp.TryAdd(app.GetInt32(), times);
            var key = TimeToBeatService.Key(times.Name);
            if (key.Length > 0 && (!data._byName.TryGetValue(key, out var other) || times.Players > other.Times.Players))
                data._byName[key] = (times, g[5].GetArrayLength() > 0);
        }
        return data;
    }
}
