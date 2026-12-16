using System.Text;
using System.Text.Json;
using RHI.Core.Deployment;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Paths;

namespace RHI.Platform.Linux.UltraPlus;

/// <summary>
/// w15/overlay (#404, upstream <c>UltraPlusData</c>): display data for Ultra+ settings from Ultra+ Manager's repository
/// (readable names, descriptions, categories, the performance cost per value). Not shipped with RHI: fetched only while
/// unlock_extra.txt exists, through <see cref="DownloadSources.UltraPlusManagerData"/> (gitlab.com, the four JSON files, a
/// small cap, each checked to be JSON before it replaces the last good copy, kept in RHI's cache for offline use). Without
/// it the overlay shows the raw keys and the mod's own descriptions.
/// </summary>
public static class UltraPlusData
{
    public const string BasePath = "/ultra-plus/ultraplus-manager/-/raw/main/src/Data/";
    public const string BaseUrl = "https://gitlab.com" + BasePath;
    private const string NamesFile = "UltraPlusSettings_name_overrides.json";
    private const string DescriptionsFile = "UltraPlusSettings_description_overrides.json";
    private const string CategoriesFile = "UltraPlusSettings_UI.json";
    private const string CostsFile = "UltraPlusSettings_performance.json";
    /// <summary>The four files fetched (the download policy allows only these paths, fix round 1, C13).</summary>
    internal static readonly string[] Files = [NamesFile, DescriptionsFile, CategoriesFile, CostsFile];

    private static string? _cacheDir;
    public static string CacheDir => _cacheDir ?? Path.Combine(LinuxPaths.RhiCache, "ultraplus");

    private static readonly JsonSerializerOptions Json = new() { AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip };
    private static readonly object Gate = new();
    // UPM's files have keys that differ only by case (RTSkyLight / RTSkylight), which UPM treats as different settings: the
    // exact key first, then a case-insensitive fallback (the first one wins) — upstream.
    private static Lookup _names = new(null);
    private static Lookup _descriptions = new(null);
    private static List<(string Name, List<string> Keys)> _categories = [];
    private static Dictionary<string, Dictionary<string, string>> _costs = new(StringComparer.Ordinal);
    private static bool _loaded;

    /// <summary>Tests: another cache folder (null = RHI's).</summary>
    internal static void UseCacheDir(string? folder)
    {
        lock (Gate) { _cacheDir = folder; _loaded = false; }
    }

    /// <summary>Downloads the four files (a file that fails keeps its cached copy) and loads them. Nothing without unlock_extra.txt.</summary>
    public static async Task FetchAsync(HttpClient http, CancellationToken ct = default)
    {
        if (!DevUnlock.IsExtraUnlocked) return;
        int ok = 0;
        foreach (var file in Files)
        {
            try
            {
                var text = await TrustedDownload.GetStringAsync(http, BaseUrl + file, DownloadSources.UltraPlusManagerData, cancellationToken: ct).ConfigureAwait(false);
                using (JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })) { }
                AtomicFile.WriteStoreFile(Path.Combine(CacheDir, file), Encoding.UTF8.GetBytes(text));
                ok++;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
            {
                AppLog.Warn("ultraplus", $"{file}: not downloaded, keeping the cached copy", ex);
            }
        }
        AppLog.Warn("ultraplus", $"{ok} of {Files.Length} Ultra+ Manager data files updated");
        Load(force: true);
    }

    /// <summary>Loads the cached files (once, unless forced). Missing or broken files leave that data empty.</summary>
    public static void Load(bool force = false)
    {
        lock (Gate)
        {
            if (_loaded && !force) return;
            try { LoadCore(); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or JsonException or NotSupportedException)
            {
                AppLog.Warn("ultraplus", "Ultra+ Manager data not usable: plain names", ex);
                _names = new(null); _descriptions = new(null); _costs = new(StringComparer.Ordinal); _categories = [];
            }
            _loaded = true;
        }
    }

    private static void LoadCore()
    {
        _names = new Lookup(Read<Dictionary<string, string>>(NamesFile));
        _descriptions = new Lookup(Read<Dictionary<string, string>>(DescriptionsFile));
        _costs = new(StringComparer.Ordinal);
        foreach (var kv in Read<Dictionary<string, Dictionary<string, string>>>(CostsFile) ?? [])
        {
            var byValue = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in kv.Value) byValue.TryAdd(v.Key, v.Value);
            _costs[kv.Key] = byValue;
        }
        _categories = [];
        // The file's order is the display order
        if (ReadText(CategoriesFile) is { } catText)
        {
            try
            {
                using var doc = JsonDocument.Parse(catText, new JsonDocumentOptions { AllowTrailingCommas = true });
                foreach (var prop in doc.RootElement.EnumerateObject())
                    if (prop.Value.ValueKind == JsonValueKind.Array)
                        _categories.Add((prop.Name, prop.Value.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String)
                            .Select(e => e.GetString() ?? "").Where(s => s.Length > 0).ToList()));
            }
            catch (JsonException ex) { AppLog.Warn("ultraplus", CategoriesFile + " not usable", ex); }
        }
    }

    /// <summary>The readable name, else the key.</summary>
    public static string NameOf(string key) { Load(); lock (Gate) return _names.Get(key) is { } n && !string.IsNullOrWhiteSpace(n) ? n : key; }

    /// <summary>The description to show: the mod's when it asks for that (or there's no other), else UPM's.</summary>
    public static string? DescriptionOf(UltraPlusSetting s)
    {
        Load();
        if (s.PreferModDescription) return s.ModDescription;
        lock (Gate) return _descriptions.Get(s.Key) is { } d && !string.IsNullOrWhiteSpace(d) ? d : s.ModDescription;
    }

    /// <summary>"none" / "low" / "medium" / "high" … for a value, or null when unknown.</summary>
    public static string? CostOf(string key, string value)
    {
        Load();
        lock (Gate)
        {
            if (!_costs.TryGetValue(key, out var byValue))
                byValue = _costs.FirstOrDefault(kv => kv.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;
            return byValue is not null && byValue.TryGetValue(value, out var c) ? c : null;
        }
    }

    /// <summary>Category names in display order, each with its keys; settings in none go to "Other" (the caller adds it).</summary>
    public static IReadOnlyList<(string Name, List<string> Keys)> Categories { get { Load(); lock (Gate) return _categories.ToList(); } }

    public static bool HasData { get { Load(); lock (Gate) return _names.Count > 0 || _categories.Count > 0; } }

    /// <summary>Exact key first, then the first entry whose key matches ignoring case.</summary>
    internal sealed class Lookup
    {
        private readonly Dictionary<string, string> _exact = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _folded = new(StringComparer.OrdinalIgnoreCase);

        public Lookup(Dictionary<string, string>? source)
        {
            foreach (var kv in source ?? [])
            {
                _exact[kv.Key] = kv.Value;
                _folded.TryAdd(kv.Key, kv.Value);
            }
        }

        public int Count => _exact.Count;

        public string? Get(string key) => _exact.TryGetValue(key, out var v) ? v : _folded.TryGetValue(key, out var f) ? f : null;
    }

    private static string? ReadText(string file)
    {
        try { var p = Path.Combine(CacheDir, file); return File.Exists(p) ? File.ReadAllText(p) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("ultraplus", file + " not read", ex); return null; }
    }

    private static T? Read<T>(string file) where T : class
    {
        if (ReadText(file) is not { } text) return null;
        try { return JsonSerializer.Deserialize<T>(text, Json); }
        catch (JsonException ex) { AppLog.Warn("ultraplus", file + " not usable", ex); return null; }
    }
}
