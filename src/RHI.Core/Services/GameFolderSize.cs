using System.Collections.Concurrent;

namespace RHI.Core.Services;

/// <summary>
/// #334 (upstream 2.9.6.10 Services/GameFolderSize.cs): how big a game's folder is, for the Tabs / Spotlight header and rhi-cli's
/// game size. Adds up the files from the folder listings (nothing is opened); never walks into a symlinked folder (a Wine prefix's
/// z: points at /) and doesn't count symlinked files, which aren't the game's own bytes. Sizes are kept for 10 minutes, so going
/// back to a game doesn't read its folder again. Slow on a hard drive: never on the UI thread.
/// </summary>
public static class GameFolderSize
{
    public static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(10);
    private static readonly ConcurrentDictionary<string, (long Bytes, DateTime At)> Sizes = new(StringComparer.Ordinal);

    /// <summary>The last size measured for a folder, or null; <paramref name="fresh"/>: no need to measure it again yet.</summary>
    public static long? Known(string folder, out bool fresh, DateTime? now = null)
    {
        fresh = false;
        if (!Sizes.TryGetValue(folder, out var size)) return null;
        fresh = (now ?? DateTime.UtcNow) - size.At < FreshFor;
        return size.Bytes;
    }

    /// <summary>Adds up every file in the folder. Null when it doesn't exist; kept for <see cref="Known"/>.</summary>
    public static long? Measure(string folder, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return null;
        long total = 0;
        try
        {
            foreach (var path in SafeFileEnumeration.Files(folder, ignoreInaccessible: true))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var file = new FileInfo(path);
                    if (file.LinkTarget is null) total += file.Length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // gone or unreadable meanwhile
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("folder-size", $"'{folder}' could not be read to the end", ex);
        }
        Sizes[folder] = (total, DateTime.UtcNow);
        return total;
    }

    /// <summary>A size as upstream writes it ("12.3 GB").</summary>
    public static string Format(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return unit == 0 ? $"{bytes} B" : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{value:0.#} {units[unit]}");
    }
}
