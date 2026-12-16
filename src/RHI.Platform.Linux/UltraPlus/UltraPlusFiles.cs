using System.Text;
using RHI.Core.Deployment;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Paths;

namespace RHI.Platform.Linux.UltraPlus;

/// <summary>
/// What a write to UltraPlusConfig.ini did (fix round 1, S9): the settings file replaced, and Ultra+'s <c>config_modified</c>
/// reload flag written. The file replaced without the flag is a change Ultra+ only picks up on F12 or the next start.
/// </summary>
public sealed record UltraPlusWriteResult(bool ConfigWritten, bool FlagWritten)
{
    /// <summary>Nothing to change: the file already had the values.</summary>
    public static readonly UltraPlusWriteResult NothingToDo = new(true, true);

    public bool LiveChangeIncomplete => ConfigWritten && !FlagWritten;
}

/// <summary>Everything the overlay needs about one game's Ultra+ install, read at one moment (upstream <c>UltraPlusState</c>).</summary>
public sealed record UltraPlusState(
    string DataDir,
    string ConfigPath,
    string? Version,
    IReadOnlyList<UltraPlusSetting> Settings,
    IReadOnlyDictionary<string, string> Values,
    IReadOnlyDictionary<string, string> Defaults,
    IReadOnlyList<UltraPlusPreset> Presets)
{
    /// <summary>The setting's current value as shown (file value, else the schema default), normalised.</summary>
    public string ValueOf(UltraPlusSetting s) => UltraPlusConfig.Normalize(s, Values.TryGetValue(s.Key, out var v) ? v : s.Default);

    /// <summary>The value Restore defaults uses: UltraPlusConfig.default, else the schema default.</summary>
    public string DefaultOf(UltraPlusSetting s) => UltraPlusConfig.Normalize(s, Defaults.TryGetValue(s.Key, out var v) ? v : s.Default);

    public bool AutoApplyOn => Values.TryGetValue(UltraPlusConfig.AutoApplyKey, out var v) && v.Equals("on", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// w15/overlay (#404, upstream <c>UltraPlusFiles</c>): a game's Ultra+ files, read and written safely. Upstream's rules: only the
/// changed Key=value lines of UltraPlusConfig.ini change (every other byte kept: read and written as Latin-1), the first RHI
/// write keeps a backup (<c>.rhi-backup</c>), Ultra+'s <c>config_modified</c> flag is written after each save for its live
/// reload, and a write is tried for about a second while the game holds the file, then refused (the row says "Not
/// applied"). Linux: every write goes through RHI's <see cref="AtomicFile"/> (a whole new file renamed over the old one, never a
/// half-written settings file), folder names are matched without regard to case (Windows installs spell ue4ss and UE4SS both
/// ways), and the only files RHI writes there are UltraPlusConfig.ini (the values the user changes), its backup, the flag
/// and the user's own presets: a preset Ultra+ shipped is never overwritten or deleted.
/// </summary>
public static class UltraPlusFiles
{
    public const string BackupSuffix = ".rhi-backup";

    /// <summary>
    /// The Ultra+ config folder (schema, presets, defaults) and the UltraPlusConfig.ini in use for a game folder, or null when
    /// the game has no Ultra+. Looks in the UE4SS folder beside the exe (ue4ss/Mods/… or Mods/…); a legacy install keeps its
    /// UltraPlusConfig.ini next to the exe with the UE4SS folder's other files.
    /// </summary>
    public static (string DataDir, string ConfigPath)? Find(string? installPath)
    {
        if (string.IsNullOrEmpty(installPath) || !Directory.Exists(installPath)) return null;
        try
        {
            string? dataDir = null;
            foreach (var root in new[] { Child(installPath, "ue4ss"), installPath })
            {
                if (root is null) continue;
                var dir = UltraPlusConfig.ConfigRelativeSegments.Aggregate<string, string?>(root, (at, segment) => at is null ? null : Child(at, segment));
                if (dir is null) continue;
                if (FileIn(dir, UltraPlusConfig.SchemaFileName) is not null || FileIn(dir, UltraPlusConfig.ConfigFileName) is not null) { dataDir = dir; break; }
            }
            if (dataDir is null) return null;
            var config = FileIn(dataDir, UltraPlusConfig.ConfigFileName) ?? FileIn(installPath, UltraPlusConfig.ConfigFileName);
            return config is null ? null : (dataDir, config);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            AppLog.Warn("ultraplus", $"Ultra+ not looked for in '{installPath}'", ex);
            return null;
        }
    }

    // A child folder by name, its case ignored (no recursion: one folder's entries).
    private static string? Child(string folder, string name)
    {
        var exact = Path.Combine(folder, name);
        if (Directory.Exists(exact)) return exact;
        return Directory.EnumerateDirectories(folder).FirstOrDefault(d => Path.GetFileName(d).Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    private static string? FileIn(string folder, string name)
    {
        var exact = Path.Combine(folder, name);
        if (File.Exists(exact)) return exact;
        return Directory.EnumerateFiles(folder).FirstOrDefault(f => Path.GetFileName(f).Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Reads schema, values, defaults, version and presets. Null when the game has no Ultra+ or nothing could be read.</summary>
    public static UltraPlusState? Load(string? installPath)
    {
        if (Find(installPath) is not { } where) return null;
        try
        {
            var schema = UltraPlusConfig.ParseSchema(ReadShared(FileIn(where.DataDir, UltraPlusConfig.SchemaFileName)));
            var values = UltraPlusConfig.ParseValues(ReadShared(where.ConfigPath));
            var defaults = UltraPlusConfig.ParseValues(ReadShared(FileIn(where.DataDir, UltraPlusConfig.DefaultsFileName)));
            var version = ReadShared(FileIn(where.DataDir, UltraPlusConfig.VersionFileName))?.Trim();
            // Older Ultra+ without a schema: the settings in the file as plain text values
            if (schema.Count == 0) schema = values.Keys.Select(k => new UltraPlusSetting { Key = k, Type = "enum" }).ToList();
            var presets = new List<UltraPlusPreset>();
            foreach (var file in Directory.EnumerateFiles(where.DataDir, "preset_*.ini"))
            {
                if (UltraPlusConfig.PresetStorageName(Path.GetFileName(file)) is not { } storage) continue;
                presets.Add(UltraPlusConfig.ParsePreset(storage, ReadShared(file)));
            }
            presets.Sort((a, b) =>
            {
                int r = UltraPlusConfig.PresetRank(a).CompareTo(UltraPlusConfig.PresetRank(b));
                return r != 0 ? r : string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase);
            });
            return new UltraPlusState(where.DataDir, where.ConfigPath, string.IsNullOrEmpty(version) ? null : version, schema, values, defaults, presets);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("ultraplus", $"Ultra+ files not read: '{where.ConfigPath}'", ex);
            return null;
        }
    }

    private static readonly object ChainGate = new();
    private static readonly Dictionary<string, Task<UltraPlusWriteResult>> Chains = new(StringComparer.Ordinal);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> PathGates = new(StringComparer.Ordinal);

    /// <summary>
    /// <see cref="Write"/> off the UI thread, queued per config file (fix round 1, S5): writes to one UltraPlusConfig.ini — by
    /// any spelling of its path — run one at a time in the order they were asked for, so two quick changes to one setting end
    /// with the second.
    /// </summary>
    public static Task<UltraPlusWriteResult> WriteAsync(string configPath, IReadOnlyDictionary<string, string> changes, string? gameFolder = null)
    {
        var key = PathIdentity.Canonicalize(configPath);
        lock (ChainGate)
        {
            var previous = Chains.TryGetValue(key, out var p) ? p : Task.FromResult(UltraPlusWriteResult.NothingToDo);
            var next = previous.ContinueWith(_ => Write(configPath, changes, gameFolder), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default);
            Chains[key] = next;
            next.ContinueWith(_ =>
            {
                lock (ChainGate) if (Chains.TryGetValue(key, out var last) && last == next) Chains.Remove(key);
            }, TaskScheduler.Default);
            return next;
        }
    }

    /// <summary>
    /// Writes changed values into UltraPlusConfig.ini (only those lines change), then writes config_modified so Ultra+ reloads
    /// live (with AutoApplyConfig=on). Fix round 1: the read, merge, backup and replace run under one lock per config file
    /// (S5); the replace is <see cref="AtomicFile.ReplaceUserFile"/>, which refuses a read-only file and any symlink except
    /// one to a file of the same name inside the game's folder, and that refusal is checked before the first backup is made
    /// (S6); the config and the flag are told apart (S9): the flag is tried again on its own once the config is replaced. The
    /// first RHI write keeps a backup. Retries for about a second while the game holds the file.
    /// </summary>
    /// <param name="gameFolder">The game's install folder: a symlinked config may point inside it (null: its own folder).</param>
    public static UltraPlusWriteResult Write(string configPath, IReadOnlyDictionary<string, string> changes, string? gameFolder = null, Action<int>? wait = null)
    {
        if (changes.Count == 0) return UltraPlusWriteResult.NothingToDo;
        wait ??= Thread.Sleep;
        var policy = new UserFileLinkPolicy(Path.GetFileName(configPath), [gameFolder ?? Path.GetDirectoryName(configPath)!], IniLines.LinkRefusalPrefix);
        lock (PathGates.GetOrAdd(PathIdentity.Canonicalize(configPath), _ => new object()))
        {
            var configWritten = false;
            for (int attempt = 1; !configWritten; attempt++)
            {
                try
                {
                    if (AtomicFile.UserFileWriteRefusal(configPath, policy) is { } refusal) throw new IOException(refusal);
                    // Latin-1 maps every byte to one char and back, so lines RHI doesn't change keep their exact bytes whatever
                    // the file's encoding (UTF-8 with or without BOM, ANSI); the values written are ASCII (upstream).
                    var bytes = File.ReadAllBytes(configPath);
                    var text = Encoding.Latin1.GetString(bytes);
                    var updated = UltraPlusConfig.SetValues(text, changes);
                    if (updated == text) return UltraPlusWriteResult.NothingToDo;
                    var backup = configPath + BackupSuffix;
                    if (!File.Exists(backup)) AtomicFile.WriteNew(backup, bytes);
                    AtomicFile.ReplaceUserFile(configPath, Encoding.Latin1.GetBytes(updated), policy);
                    configWritten = true;
                    AppLog.Warn("ultraplus", $"{string.Join(", ", changes.Select(c => $"{c.Key}={c.Value}"))} written to '{configPath}'");
                }
                catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 5 && !IsRefusal(ex))
                {
                    wait(200);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppLog.Warn("ultraplus", $"Ultra+'s settings not written: '{configPath}'", ex);
                    return new UltraPlusWriteResult(false, false);
                }
            }
            var flag = Path.Combine(Path.GetDirectoryName(configPath)!, UltraPlusConfig.ModifiedFlagFileName);
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    AtomicFile.WriteAllBytes(flag, []);
                    return new UltraPlusWriteResult(true, true);
                }
                catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 5)
                {
                    wait(200);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppLog.Warn("ultraplus", $"Ultra+'s settings written, but its reload flag not: '{flag}'", ex);
                    return new UltraPlusWriteResult(true, false);
                }
            }
        }
    }

    // A refusal (read-only, a link not followed, no folder) won't change in a second: not retried.
    private static bool IsRefusal(Exception ex)
        => new[] { AtomicFile.ReadOnlyRefusalPrefix, IniLines.LinkRefusalPrefix, AtomicFile.LinkRefusalPrefix, AtomicFile.FolderNotWritablePrefix, AtomicFile.NoFolderPrefix }
            .Any(prefix => ex.Message.StartsWith(prefix, StringComparison.Ordinal));

    /// <summary>Why a preset was refused (the overlay shows the matching text).</summary>
    public enum PresetRefusal { None, BadName, ShippedByUltraPlus, NotWritten }

    /// <summary>Saves the user's own preset (preset_&lt;name&gt;.ini, UPM's format). Never over a preset Ultra+ shipped.</summary>
    public static PresetRefusal SavePreset(string dataDir, string name, string? description, IEnumerable<KeyValuePair<string, string>> values)
    {
        if (UltraPlusConfig.SafePresetName(name) is not { } safe) return PresetRefusal.BadName;
        var path = Path.Combine(dataDir, $"preset_{safe}.ini");
        try
        {
            if (File.Exists(path) && !UltraPlusConfig.ParsePreset(safe, File.ReadAllText(path)).IsCustom) return PresetRefusal.ShippedByUltraPlus;
            AtomicFile.WriteAllBytes(path, new UTF8Encoding(false).GetBytes(UltraPlusConfig.BuildCustomPreset(description, values)));
            AppLog.Warn("ultraplus", $"Preset saved: '{path}'");
            return PresetRefusal.None;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("ultraplus", $"Preset not saved: '{path}'", ex);
            return PresetRefusal.NotWritten;
        }
    }

    /// <summary>Deletes the user's own preset. Presets Ultra+ shipped are never deleted.</summary>
    public static bool DeletePreset(string dataDir, string storageName)
    {
        if (UltraPlusConfig.SafePresetName(storageName) is not { } safe) return false;
        var path = Path.Combine(dataDir, $"preset_{safe}.ini");
        try
        {
            if (!File.Exists(path) || !UltraPlusConfig.ParsePreset(safe, File.ReadAllText(path)).IsCustom) return false;
            File.Delete(path);
            AppLog.Warn("ultraplus", $"Preset deleted: '{path}'");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("ultraplus", $"Preset not deleted: '{path}'", ex);
            return false;
        }
    }

    /// <summary>Reads a file the game may have open. Null when it doesn't exist.</summary>
    private static string? ReadShared(string? path)
    {
        if (path is null || !File.Exists(path)) return null;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs);
        return sr.ReadToEnd();
    }
}

/// <summary>
/// w15/overlay (#404, upstream <c>DevUnlockService.IsExtraUnlocked</c>): Ultra+ settings in the overlay are upstream's
/// developer-only feature, shown only while <c>unlock_extra.txt</c> exists in RHI's own folder (upstream:
/// %LocalAppData%\RHI; RHI Linux: its config folder, <see cref="LinuxPaths.RhiConfig"/>). Read once per run, as upstream.
/// </summary>
public static class DevUnlock
{
    private static bool? _extra;

    public static string ExtraUnlockPath => Path.Combine(LinuxPaths.RhiConfig, "unlock_extra.txt");

    public static bool IsExtraUnlocked => _extra ??= File.Exists(ExtraUnlockPath);

    /// <summary>Tests: read the file again.</summary>
    internal static void Forget() => _extra = null;
}
