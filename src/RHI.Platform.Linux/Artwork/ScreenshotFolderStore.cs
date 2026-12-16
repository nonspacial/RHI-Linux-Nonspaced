using RHI.Core.Services;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Persistence;

namespace RHI.Platform.Linux.Artwork;

/// <summary>
/// #338 (upstream 2.9.6.2): the screenshot folder the user chose for a game (Screenshots › Choose folder…), by the game's
/// library key; Use default removes it. A setting, so it lives in RHI's config folder (<c>screenshot_folders.json</c>).
/// </summary>
public sealed class ScreenshotFolderStore
{
    private readonly JsonFileStore<Dictionary<string, string>> _store;

    public ScreenshotFolderStore(string? path = null)
        => _store = new JsonFileStore<Dictionary<string, string>>(path ?? Path.Combine(LinuxPaths.RhiConfig, "screenshot_folders.json"));

    public string? Get(string gameKey)
        => _store.Load().Value is { } map && map.FirstOrDefault(p => string.Equals(p.Key, gameKey, StringComparison.OrdinalIgnoreCase)).Value is { Length: > 0 } folder
            ? folder : null;

    /// <summary>Saves a game's folder (null: Use default). False when it could not be saved.</summary>
    public bool Set(string gameKey, string? folder)
    {
        try
        {
            var load = _store.Load();
            if (load.IsUnreadable) return false;
            var map = new Dictionary<string, string>(load.Value ?? new(), StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(folder)) map.Remove(gameKey);
            else map[gameKey] = Path.GetFullPath(folder);
            _store.Save(map);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            AppLog.Warn("screenshots", "Screenshot folder not saved", ex);
            return false;
        }
    }
}
