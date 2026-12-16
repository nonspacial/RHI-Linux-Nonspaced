using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RHI.Core.Deployment;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Backup;

/// <summary>RHI's three data folders a backup reads from and a restore writes to (a test passes its own).</summary>
public sealed record RhiFolders(string Config, string Data, string State)
{
    public static RhiFolders Current => new(Paths.LinuxPaths.RhiConfig, Paths.LinuxPaths.RhiData, Paths.LinuxPaths.RhiState);

    public string Of(BackupRoot root) => root switch
    {
        BackupRoot.Config => Config,
        BackupRoot.Data => Data,
        _ => State,
    };
}

/// <summary>
/// #322 (upstream 2.9.5 <c>BackupArchive</c>): writes and reads .rhibackup files (a zip). Layout, as upstream:
/// <list type="bullet">
/// <item><c>backup.json</c>: <see cref="BackupManifest"/>.</item>
/// <item><c>rhi/&lt;config|data|state&gt;/&lt;path&gt;</c>: RHI's stores (<see cref="BackupStores.Included"/> only).</item>
/// <item><c>games/&lt;n&gt;/&lt;path&gt;</c>: a game's own settings files (<see cref="GameConfigNames"/>), relative to its folder.</item>
/// </list>
/// Nothing else goes in: never a Wine prefix, a game's files or a download. The file is written beside its name and renamed
/// into place, so a failed write never leaves half a backup.
/// </summary>
public static class BackupArchive
{
    public const string Extension = ".rhibackup";
    public const string ManifestEntry = "backup.json";
    /// <summary>Automatic backups' names: <c>RHI-backup-yyyyMMdd-HHmm.rhibackup</c> (the newest 5 are kept).</summary>
    public const string AutoPrefix = "RHI-backup-";

    /// <summary>A game's settings files a backup keeps, relative to its folder (matched without regard to case).</summary>
    public static readonly IReadOnlyList<string> GameConfigNames =
    [
        "ReShade.ini", "ReShade2.ini", "relimiter.ini", "DisplayCommander.ini", "OptiScaler.ini", "OptiScaler/OptiScaler.ini", "HSF.ini",
        "dxvk.conf", "Luma.toml",
        // w15/extras-fg (#362, #365): DLSS Enabler's and Gyro4All's own settings (upstream keeps Extras' settings)
        "dlss-enabler.ini", "Gyro4All/gyrolib.ini", "Gyro4All/Gyro4All.ini",
    ];

    /// <summary>A settings file larger than this is not a settings file: left out.</summary>
    public const long MaxConfigFileBytes = 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    // Fixed messages (the UI shows its own sentence for each; these go to the log).
    public const string NotABackup = "This file isn't an RHI backup.";
    public const string Damaged = "This backup is damaged.";
    public const string Newer = "This backup was made by a newer version of RHI.";

    // ── Writing ────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The store files a backup carries now: (entry name, full path). Folders are walked without following links; a linked
    /// file or anything that isn't a regular file is left out, so nothing outside RHI's folders is read.
    /// </summary>
    public static List<(string Entry, string Full)> CollectStoreFiles(RhiFolders folders)
    {
        var list = new List<(string, string)>();
        foreach (var store in BackupStores.Included)
        {
            var root = folders.Of(store.Root);
            var full = Path.Combine(root, store.Path);
            if (!store.Folder)
            {
                if (IsRegularFile(full)) list.Add((store.Entry, full));
                continue;
            }
            if (!Directory.Exists(full) || new DirectoryInfo(full).LinkTarget is not null) continue;
            foreach (var file in SafeFileEnumeration.Files(full, ignoreInaccessible: true).Order(StringComparer.Ordinal))
                if (IsRegularFile(file))
                    list.Add((store.Entry + "/" + Path.GetRelativePath(full, file).Replace('\\', '/'), file));
        }
        return list;
    }

    private static bool IsRegularFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.LinkTarget is null && (info.Attributes & (FileAttributes.Device | FileAttributes.ReparsePoint)) == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// A game's settings files (paths relative to <paramref name="installPath"/>): <see cref="GameConfigNames"/> found in the
    /// game's folder, its executable's folder or a folder RHI installed into, and the ReShade preset ReShade.ini names ([GENERAL] PresetPath) when it is
    /// inside the game's folder. Links and files over <see cref="MaxConfigFileBytes"/> are left out; nothing is searched
    /// below those folders, and nothing outside the game's folder is ever read.
    /// </summary>
    /// <param name="folders">The game's executable folder and the folders RHI installed into: searched too when inside the game's folder.</param>
    public static List<string> FindGameConfigFiles(string? installPath, params string?[] folders)
    {
        var found = new List<string>();
        if (string.IsNullOrWhiteSpace(installPath) || !Directory.Exists(installPath)) return found;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installPath));
        var dirs = new List<string> { root };
        foreach (var folder in folders)
            if (!string.IsNullOrWhiteSpace(folder) && Inside(root, folder) is { } inside && !dirs.Contains(inside) && Directory.Exists(inside)
                && !HasLinkBetween(root, Path.Combine(inside, "x")))
                dirs.Add(inside);

        void Add(string full)
        {
            if (Inside(root, full) is not { } inside || !IsRegularFile(inside)) return;
            if (new FileInfo(inside).Length > MaxConfigFileBytes) return;
            if (HasLinkBetween(root, inside)) return;
            var rel = Path.GetRelativePath(root, inside).Replace('\\', '/');
            if (!found.Contains(rel, StringComparer.Ordinal)) found.Add(rel);
        }

        foreach (var dir in dirs)
            foreach (var name in GameConfigNames)
                if (FindCaseInsensitive(dir, name) is { } file) Add(file);

        foreach (var dir in dirs)
        {
            if (FindCaseInsensitive(dir, "ReShade.ini") is not { } ini) continue;
            var preset = ReadIniValue(ini, "GENERAL", "PresetPath")?.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(preset) || preset.Contains(':')) continue; // a Windows drive path: not in the game folder
            preset = preset.Replace('\\', '/');
            if (preset.StartsWith("./", StringComparison.Ordinal)) preset = preset[2..];
            if (Path.IsPathRooted(preset)) continue;
            Add(Path.Combine(dir, preset));
        }
        return found;
    }

    // The file a relative name (one '/' allowed) names in a folder, matched without regard to case; null when there is none.
    private static string? FindCaseInsensitive(string dir, string relative)
    {
        var current = dir;
        var parts = relative.Split('/');
        for (var i = 0; i < parts.Length; i++)
        {
            string? match;
            try
            {
                match = (i == parts.Length - 1 ? Directory.EnumerateFiles(current) : Directory.EnumerateDirectories(current))
                    .FirstOrDefault(p => string.Equals(Path.GetFileName(p), parts[i], StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
            if (match is null) return null;
            current = match;
        }
        return current;
    }

    /// <summary>The full path of <paramref name="path"/> when it is inside <paramref name="root"/> (or is it), else null.</summary>
    internal static string? Inside(string root, string path)
    {
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path, root));
            return full == root || full.StartsWith(root + "/", StringComparison.Ordinal) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    // A folder link between root and path (exclusive of root): a game folder's link could point anywhere, a prefix included.
    private static bool HasLinkBetween(string root, string path)
    {
        for (var dir = Path.GetDirectoryName(path); dir is not null && dir.Length > root.Length; dir = Path.GetDirectoryName(dir))
            if (new DirectoryInfo(dir).LinkTarget is not null) return true;
        return false;
    }

    /// <summary>
    /// Writes the backup to <paramref name="zipPath"/>: beside it first, renamed into place once complete and on disk.
    /// <paramref name="gameFolders"/>: each manifest game's install folder, by index (only those games' settings files go in).
    /// </summary>
    public static void Write(string zipPath, BackupManifest manifest, RhiFolders folders, IReadOnlyDictionary<int, string> gameFolders)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var dir = Path.GetDirectoryName(Path.GetFullPath(zipPath)) ?? throw new IOException("No folder for " + zipPath);
        Directory.CreateDirectory(dir);
        var temp = AtomicFile.TempPathFor(zipPath);
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: true))
                {
                    AddText(zip, ManifestEntry, JsonSerializer.Serialize(manifest, JsonOptions));
                    foreach (var (entry, full) in CollectStoreFiles(folders)) AddFile(zip, entry, full);
                    for (var i = 0; i < manifest.Games.Count; i++)
                    {
                        if (!gameFolders.TryGetValue(i, out var installPath)) continue;
                        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installPath));
                        var game = manifest.Games[i];
                        var presets = PresetsNamedBy(root, game.ConfigFiles);
                        foreach (var rel in game.ConfigFiles)
                            if ((IsConfigName(rel) || presets.Contains(rel)) && Inside(root, Path.Combine(root, rel)) is { } full && IsRegularFile(full))
                                AddFile(zip, game.ConfigFolder + "/" + rel, full);
                    }
                }
                fs.Flush(flushToDisk: true);
            }
            AtomicFile.Rename(temp, zipPath, overwrite: false);
        }
        finally
        {
            FileCleanup.TryDelete(temp);
        }
    }

    /// <summary>
    /// S6: whether <paramref name="relative"/> is one of a game's named settings files (<see cref="GameConfigNames"/>: the
    /// file's name, and its folder's for the ones that live in a folder of their own, such as OptiScaler/OptiScaler.ini), at
    /// any depth inside the game's folder. The preset ReShade.ini names is checked apart (<see cref="PresetOf"/>).
    /// </summary>
    public static bool IsConfigName(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.Contains('\\') || relative.StartsWith('/') || relative.Split('/').Any(p => p is "" or "." or ".."))
            return false;
        var parts = relative.Split('/');
        return GameConfigNames.Any(known =>
        {
            var k = known.Split('/');
            if (k.Length > parts.Length) return false;
            for (var i = 1; i <= k.Length; i++)
                if (!string.Equals(k[^i], parts[^i], StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        });
    }

    /// <summary>The preset a ReShade.ini's text names ([GENERAL] PresetPath), relative to the ini's folder with '/'; null when
    /// it names none, a rooted path, a Windows drive or one that leaves the folder.</summary>
    public static string? PresetOf(string iniText)
    {
        var inSection = false;
        string? value = null;
        foreach (var raw in iniText.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('[')) { inSection = line.Equals("[GENERAL]", StringComparison.OrdinalIgnoreCase); continue; }
            var eq = line.IndexOf('=');
            if (inSection && eq > 0 && line[..eq].Trim().Equals("PresetPath", StringComparison.OrdinalIgnoreCase)) { value = line[(eq + 1)..].Trim().Trim('"'); break; }
        }
        if (string.IsNullOrWhiteSpace(value) || value.Contains(':')) return null;
        value = value.Replace('\\', '/');
        while (value.StartsWith("./", StringComparison.Ordinal)) value = value[2..];
        if (value.StartsWith('/') || value.Split('/').Any(p => p is "" or "." or "..") || !value.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)) return null;
        return value;
    }

    /// <summary>
    /// What a backup would hold now (store files by size and time, the games and what is in them, their settings files),
    /// so automatic backups run only when something changed.
    /// </summary>
    public static string Fingerprint(BackupManifest manifest, RhiFolders folders, IReadOnlyDictionary<int, string> gameFolders)
    {
        var sb = new StringBuilder();
        foreach (var (entry, full) in CollectStoreFiles(folders)) Stamp(sb, entry, full);
        sb.Append(JsonSerializer.Serialize(manifest.Games.Select(g => new { g.Name, g.Store, g.Key, g.Components, g.ConfigFiles }))).Append('\n');
        for (var i = 0; i < manifest.Games.Count; i++)
            if (gameFolders.TryGetValue(i, out var folder))
                foreach (var rel in manifest.Games[i].ConfigFiles) Stamp(sb, i + "/" + rel, Path.Combine(folder, rel));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    private static void Stamp(StringBuilder sb, string name, string full)
    {
        try
        {
            var info = new FileInfo(full);
            if (info.Exists) sb.Append(name).Append('|').Append(info.Length).Append('|').Append(info.LastWriteTimeUtc.Ticks).Append('\n');
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { sb.Append(name).Append("|?\n"); }
    }

    // ── Reading ────────────────────────────────────────────────────────────────────

    /// <summary>Reads backup.json. Throws <see cref="InvalidDataException"/> (with <see cref="NotABackup"/>, <see cref="Damaged"/> or
    /// <see cref="Newer"/>) when the file isn't a backup this RHI can restore.</summary>
    public static BackupManifest ReadManifest(string zipPath)
    {
        BackupManifest? manifest;
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var entry = zip.GetEntry(ManifestEntry) ?? throw new InvalidDataException(NotABackup);
            if (entry.Length > 16 * 1024 * 1024) throw new InvalidDataException(Damaged);
            using var reader = new StreamReader(entry.Open());
            manifest = JsonSerializer.Deserialize<BackupManifest>(reader.ReadToEnd());
        }
        catch (JsonException ex) { throw new InvalidDataException(Damaged, ex); }
        catch (InvalidDataException ex) when (ex.Message is not (NotABackup or Damaged)) { throw new InvalidDataException(NotABackup, ex); }
        if (manifest is null) throw new InvalidDataException(Damaged);
        if (manifest.Format > BackupManifest.CurrentFormat) throw new InvalidDataException(Newer);
        manifest.Games ??= [];
        return manifest;
    }

    // The presets the listed ReShade.ini files name, relative to the game's folder.
    private static HashSet<string> PresetsNamedBy(string root, IEnumerable<string> files)
    {
        var presets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rel in files.Where(r => string.Equals(Path.GetFileName(r), "ReShade.ini", StringComparison.OrdinalIgnoreCase)))
        {
            var full = Path.Combine(root, rel);
            if (!IsRegularFile(full) || new FileInfo(full).Length > MaxConfigFileBytes) continue;
            string text;
            try { text = File.ReadAllText(full); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (PresetOf(text) is not { } preset) continue;
            var folder = Path.GetDirectoryName(rel)?.Replace('\\', '/');
            presets.Add(string.IsNullOrEmpty(folder) ? preset : folder + "/" + preset);
        }
        return presets;
    }

    /// <summary>Which of <see cref="ReadManifest"/>'s refusals <paramref name="error"/> is (the UI says its own sentence for each).</summary>
    public static RestoreProblem ProblemOf(InvalidDataException error) => error.Message switch
    {
        Newer => RestoreProblem.Newer,
        Damaged => RestoreProblem.Damaged,
        _ => RestoreProblem.NotABackup,
    };

    // ── Helpers ────────────────────────────────────────────────────────────────────

    private static void AddText(ZipArchive zip, string entryName, string text)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    private static void AddFile(ZipArchive zip, string entryName, string full)
    {
        try
        {
            // FileShare.ReadWrite: a store or a game's ini may be open in RHI or in a running game.
            using var source = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
            entry.LastWriteTime = File.GetLastWriteTime(full);
            using var target = entry.Open();
            source.CopyTo(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("backup", $"{full} was left out of the backup", ex);
        }
    }

    /// <summary>One key of an ini section (line based, first match).</summary>
    internal static string? ReadIniValue(string iniPath, string section, string key)
    {
        try
        {
            if (new FileInfo(iniPath).Length > MaxConfigFileBytes) return null;
            var inSection = false;
            foreach (var raw in File.ReadLines(iniPath))
            {
                var line = raw.Trim();
                if (line.StartsWith('['))
                {
                    inSection = line.Equals("[" + section + "]", StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                if (!inSection) continue;
                var eq = line.IndexOf('=');
                if (eq > 0 && line[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) return line[(eq + 1)..].Trim();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("backup", $"{iniPath} not read", ex); }
        return null;
    }
}
