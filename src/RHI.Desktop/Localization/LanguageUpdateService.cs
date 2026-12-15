// #328 (upstream RHI 2.9.6.7 LanguageUpdateService.cs): keeps the language files up to date without a new RHI build.
// Upstream lists the files to fetch in its manifest's "languages"; RHI Linux's language files differ from upstream's (our
// own strings, our pt-BR), so the list is our repo's src/RHI.Desktop/Languages/languages.json and the files come from
// the same folder on GitHub main (raw.githubusercontent.com: no API request). Each is kept in the cache folder
// (Language.DownloadedFolder) with its ETag, so an unchanged file costs a 304; a failed or unusable download keeps the
// copy RHI already has, as RHI's other fetched lists. Language lays a downloaded file over the copy built into RHI (a
// translator's drop-in file still wins over both). A new language is listed in Settings at once; the active language
// is chosen at start-up, so changes to it are used from the next start.

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using RHI.Core;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;

namespace RHI.Desktop.Localization;

public static class LanguageUpdateService
{
    public const string BaseUrl = "https://raw.githubusercontent.com/nonspacial/RHI-Linux-Nonspaced/main/src/RHI.Desktop/Languages/";
    public const string IndexName = "languages.json";
    private const int MaxLanguages = 40;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Reads the list, downloads the listed languages that changed and deletes downloaded ones no longer listed.
    /// A list that can't be fetched or read changes nothing (the copies already here stay). Never throws but for
    /// cancellation.</summary>
    public static async Task SyncAsync(HttpClient http, CancellationToken ct = default)
    {
        if (!await Gate.WaitAsync(0, ct).ConfigureAwait(false)) return; // a sync is already running
        try
        {
            var folder = Language.DownloadedFolder;
            Directory.CreateDirectory(folder);
            var index = await DownloadAsync(http, folder, IndexName, ct).ConfigureAwait(false);
            if (index.Bytes is null && !File.Exists(Path.Combine(folder, IndexName))) return;
            var codes = ReadIndex(index.Bytes ?? await File.ReadAllBytesAsync(Path.Combine(folder, IndexName), ct).ConfigureAwait(false));
            if (codes is null) return;
            // The list only removes files when it was fetched now: an old saved copy never deletes a newer download.
            if (index.Bytes is not null || index.NotModified) RemoveUnlisted(folder, codes);
            var updated = 0;
            foreach (var code in codes)
            {
                ct.ThrowIfCancellationRequested();
                if ((await DownloadAsync(http, folder, code + ".json", ct).ConfigureAwait(false)).Bytes is not null) updated++;
            }
            if (updated > 0) AppLog.Warn("languages", $"{codes.Count} language(s) listed, {updated} updated");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("languages", "Language folder error", ex);
        }
        finally { Gate.Release(); }
    }

    /// <summary>The codes in languages.json ({"languages": ["de", "pt-BR"]}), without English, at most 40; null when it isn't
    /// such a file or any entry isn't a language code (review S3: a malformed list is never saved and prunes nothing).</summary>
    internal static IReadOnlyList<string>? ReadIndex(byte[] json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || doc.RootElement.EnumerateObject().Count(p => p.Name == "languages") != 1 // review S13: exactly one list
                || !doc.RootElement.TryGetProperty("languages", out var list) || list.ValueKind != JsonValueKind.Array) return null;
            var entries = list.EnumerateArray().ToList();
            if (entries.Any(v => v.ValueKind != JsonValueKind.String || !Language.IsLanguageCode(v.GetString()!.Trim()))) return null;
            return entries.Select(v => v.GetString()!.Trim())
                .Where(c => !c.Equals(Language.English, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxLanguages).ToList();
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The new bytes when a new copy was saved; NotModified on a 304.</summary>
    private static async Task<(byte[]? Bytes, bool NotModified)> DownloadAsync(HttpClient http, string folder, string name, CancellationToken ct)
    {
        var path = Path.Combine(folder, name);
        var etagPath = path + ".etag";
        var policy = DownloadSources.LanguageFiles;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, policy.Validate(BaseUrl + Uri.EscapeDataString(Path.GetFileNameWithoutExtension(name)) + ".json"));
            req.Headers.UserAgent.ParseAdd(RhiProductInfo.UserAgent);
            if (File.Exists(path) && File.Exists(etagPath) && EntityTagHeaderValue.TryParse((await File.ReadAllTextAsync(etagPath, ct).ConfigureAwait(false)).Trim(), out var etag))
                req.Headers.IfNoneMatch.Add(etag);
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.NotModified) return (null, true);
            if (!resp.IsSuccessStatusCode)
            {
                AppLog.Warn("languages", $"{name}: HTTP {(int)resp.StatusCode}; keeping the current copy");
                return (null, false);
            }
            if (resp.RequestMessage?.RequestUri is { } final && !policy.Allows(final))
            {
                AppLog.Warn("languages", $"{name}: redirected off {policy.HostDescription}; ignored");
                return (null, false);
            }
            if (resp.Content.Headers.ContentLength > policy.MaxBytes) return (null, false);
            var bytes = await ReadCappedAsync(resp.Content, policy.MaxBytes, ct).ConfigureAwait(false);
            if (bytes is null)
            {
                AppLog.Warn("languages", $"{name} is too large; skipped");
                return (null, false);
            }
            // Only a usable file replaces the saved copy: the list, or a language file with its name and at least one
            // translation RHI can show (review S2), saved without the entries whose placeholders don't fit (review S1).
            if (name != IndexName)
                bytes = UsableLanguageFile(bytes, name);
            var usable = bytes is not null && (name != IndexName || ReadIndex(bytes) is not null);
            if (!usable || bytes is null)
            {
                AppLog.Warn("languages", $"{name} isn't usable; keeping the current copy");
                return (null, false);
            }
            await RHI.Core.Deployment.AtomicFile.WriteAllBytesAsync(path, bytes, ct).ConfigureAwait(false);
            if (resp.Headers.ETag?.ToString() is { } newTag) await File.WriteAllTextAsync(etagPath, newTag, ct).ConfigureAwait(false);
            else if (File.Exists(etagPath)) File.Delete(etagPath);
            // The language in use keeps the strings it started with (review S5); Settings lists a new language at once.
            return (bytes, false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or UriFormatException or InvalidOperationException)
        {
            AppLog.Warn("languages", $"{name} failed; keeping the current copy", ex);
            return (null, false);
        }
    }

    /// <summary>The file as RHI saves it: its name, translators and the entries <see cref="Language.Sanitize"/> keeps; null
    /// when it has no name or no translation for a string RHI has.</summary>
    internal static byte[]? UsableLanguageFile(byte[] bytes, string name)
    {
        if (Language.Parse(Encoding.UTF8.GetString(bytes), "downloaded " + name) is not { Name: { } language } parsed) return null;
        var file = Language.Sanitize(parsed, "downloaded " + name);
        var template = Language.Template();
        if (!file.Strings.Keys.Any(template.ContainsKey)) return null;
        var output = new Dictionary<string, object> { ["_language"] = language, ["_translators"] = file.Translators };
        foreach (var (key, value) in file.Strings) output[key] = value;
        return JsonSerializer.SerializeToUtf8Bytes(output, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
    }

    private static async Task<byte[]?> ReadCappedAsync(HttpContent content, long max, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > max) return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    private static void RemoveUnlisted(string folder, IReadOnlyCollection<string> wanted)
    {
        foreach (var f in Directory.EnumerateFiles(folder, "*.json"))
        {
            var code = Path.GetFileNameWithoutExtension(f);
            if (Path.GetFileName(f) == IndexName || wanted.Contains(code, StringComparer.OrdinalIgnoreCase)) continue;
            try
            {
                File.Delete(f);
                if (File.Exists(f + ".etag")) File.Delete(f + ".etag");
                AppLog.Warn("languages", $"Removed downloaded {code}.json (no longer listed)");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("languages", $"Couldn't remove downloaded {code}.json", ex);
            }
        }
    }
}
