using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Settings_ = RHI.Platform.Linux.Settings;

namespace RHI.Platform.Linux.Backup;

/// <summary>
/// #322: a restore never points RHI at a folder that isn't on this PC. The stores that name folders
/// (<see cref="BackupStore.HasPaths"/>) keep only the folders that exist here; the rest of each store comes back as it was.
/// A backup made on another PC (another user name, a games drive mounted elsewhere) so brings back every choice, and no
/// record or setting names a missing folder. Games are found again by their store and name (<see cref="BackupMatching"/>).
/// <list type="bullet">
/// <item>settings.json: the screenshot folder and the add-on watch folder go back to none.</item>
/// <item>game-library.json: a game added by hand, and a game's Edit game folders (root, executable, binaries), come back
/// only when this PC's library has the same ones (S5: a folder that exists here may hold another game); otherwise they are
/// left out (its names, bitness, launch command and the rest stay) and the review lists them. Custom game folders and
/// ignored folders that are missing are left out.</item>
/// <item>xbox-folders.json and screenshot_folders.json: missing folders are left out.</item>
/// <item>Council r2 (blocker 2): game-library.json keeps this PC's launch commands (Edit game's and a hand-added game's); a
/// command only the backup has is held out (<paramref name="launchCommands"/> of <see cref="Keep"/>) for the review, which
/// applies one only once the user approves it.</item>
/// </list>
/// Unknown fields are kept as they are (a newer RHI's).
/// </summary>
public static class RestorePaths
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>
    /// The store's content with the folders <paramref name="exists"/> doesn't find left out; the folders left out are added to
    /// <paramref name="missing"/>. Council r2 (Astra 1): both files are read the way the store reads them (a UTF-8 BOM is
    /// skipped); content that can't be checked (not a JSON object, or a field given twice, which the store would read as
    /// the last one) gives null: the store is refused and this PC's file stays. Blank content is the store's "none".
    /// </summary>
    /// <param name="current">This PC's file now (null when there is none).</param>
    /// <param name="unverified">S5: game folders that exist here but that this PC's library doesn't have for that game, as
    /// "what: folder" lines for the review.</param>
    /// <param name="launchCommands">Council r2 (blocker 2): the backup's launch commands this PC's library doesn't have, held out.</param>
    public static byte[]? Keep(BackupStore store, byte[] content, Func<string, bool> exists, ICollection<string> missing,
        byte[]? current = null, ICollection<string>? unverified = null, ICollection<RestoredLaunchCommand>? launchCommands = null)
    {
        unverified ??= new List<string>();
        launchCommands ??= new List<RestoredLaunchCommand>();
        if (!store.HasPaths) return content;
        if (IsBlank(WithoutBom(content))) return content;
        if (Parse(content) is not { } obj) return null;
        var changed = store.Path switch
        {
            "settings.json" => Settings(obj, exists, missing),
            "game-library.json" => Library(obj, exists, missing, Parse(current), unverified) | LaunchCommands(obj, Parse(current), launchCommands)
                                   | KeepInsecure(obj, Parse(current)),
            "xbox-folders.json" => FolderList(obj, "Folders", exists, missing),
            "screenshot_folders.json" => FolderMap(obj, exists, missing),
            _ => false,
        };
        return changed ? Encoding.UTF8.GetBytes(obj.ToJsonString(Indented)) : content;
    }

    /// <summary>
    /// The backup's content with each of <paramref name="store"/>'s <see cref="BackupStore.KeepFromThisPc"/> fields taken from
    /// this PC's file (<paramref name="current"/>, null when there is none): Tune's tuned games describe this PC's game files
    /// and the pre-Tune copies Untune puts back, which a backup never carries. A current file that can't be read gives none
    /// (no tuned game), never the backup's. Content that isn't a JSON object is returned unchanged.
    /// </summary>
    /// <param name="canLoad">The store's own loader (<see cref="RestoreLoadChecks"/>); null refuses the store.</param>
    public static byte[]? KeepThisPcs(BackupStore store, byte[] content, byte[]? current, Func<byte[], bool>? canLoad)
    {
        if (store.KeepFromThisPc is not { Length: > 0 } fields) return content;
        // S10/S16: a payload the store's own loader doesn't take is refused (null: the store is left as it is), and so is a
        // file here it doesn't take, and a merge of the two it doesn't take: every accepted replacement holds this PC's own
        // value of each field, and loads.
        if (canLoad is null || !Loads(canLoad, content) || Parse(content) is not { } obj) return null;
        JsonObject? mine = null;
        if (current is not null && (!Loads(canLoad, current) || (mine = Parse(current)) is null)) return null;
        foreach (var field in fields)
        {
            if (mine?[field] is { } value) obj[field] = value.DeepClone();
            else obj.Remove(field);
        }
        var merged = Encoding.UTF8.GetBytes(obj.ToJsonString(Indented));
        return Loads(canLoad, merged) ? merged : null;
    }

    private static bool Loads(Func<byte[], bool> canLoad, byte[] bytes)
    {
        try { return canLoad(bytes); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    private static bool Missing(string? folder, Func<string, bool> exists)
        => !string.IsNullOrWhiteSpace(folder) && !exists(folder);

    private static bool Settings(JsonObject obj, Func<string, bool> exists, ICollection<string> missing)
    {
        var changed = false;
        foreach (var name in new[] { "ScreenshotPath", "AddonWatchFolder" })
        {
            if (obj[name] is JsonValue value && value.TryGetValue<string>(out var folder) && Missing(folder, exists))
            {
                missing.Add(folder);
                obj[name] = "";
                changed = true;
            }
        }
        return changed;
    }

    // As the stores read a file (JsonFileStore): a UTF-8 BOM skipped. A field given twice is refused (the store's reader would
    // take the last one, this check the first).
    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false };
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    private static ReadOnlyMemory<byte> WithoutBom(byte[] bytes)
        => bytes.AsSpan().StartsWith(Utf8Bom) ? bytes.AsMemory(Utf8Bom.Length) : bytes;

    private static bool IsBlank(ReadOnlyMemory<byte> bytes)
    {
        foreach (var b in bytes.Span)
            if (b is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
                return false;
        return true;
    }

    private static JsonObject? Parse(byte[]? bytes)
    {
        if (bytes is null) return null;
        try { return JsonNode.Parse(WithoutBom(bytes).Span, documentOptions: Strict) as JsonObject; }
        catch (JsonException) { return null; }
    }

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;

    // S5: existence is not identity. A game added by hand, or a game's Edit game folders (root, binaries, executable), come
    // back only when this PC's library has the same ones (the same PC); a folder that isn't here is a missing one, and one that
    // is here but this PC's library doesn't have is not taken as that game: left out and listed for the review.
    private static bool Library(JsonObject obj, Func<string, bool> exists, ICollection<string> missing, JsonObject? mine, ICollection<string> unverified)
    {
        var changed = false;
        // S5: a hand-added game is this PC's when this PC's library has one with the same name, folder and executable (two
        // games can share a folder).
        static string Identity(JsonObject m) => $"{Text(m["Name"])?.Trim().ToLowerInvariant()}\n{Text(m["InstallPath"])}\n{Text(m["ExecutablePath"])}";
        var mineManual = (mine?["ManualGames"] as JsonArray)?.OfType<JsonObject>().Select(Identity).ToHashSet(StringComparer.Ordinal) ?? [];
        if (obj["ManualGames"] is JsonArray manual)
        {
            foreach (var entry in manual.OfType<JsonObject>().ToList())
            {
                var folder = Text(entry["InstallPath"]);
                if (folder is not null && mineManual.Contains(Identity(entry)) && exists(folder)) continue;
                if (folder is not null && exists(folder)) unverified.Add($"{Text(entry["Name"]) ?? "?"}: {folder}");
                else missing.Add(folder ?? "");
                manual.Remove(entry);
                changed = true;
            }
        }
        if (obj["GameEdits"] is JsonObject edits)
        {
            var mineEdits = mine?["GameEdits"] as JsonObject;
            foreach (var (key, node) in edits.ToList())
            {
                if (node is not JsonObject edit || Text(edit["GameRootPath"]) is not { } folder) continue;
                var same = mineEdits?[key] is JsonObject m && new[] { "GameRootPath", "BinaryDirectory", "PatchExecutablePath" }
                    .All(field => Text(m[field]) == Text(edit[field]));
                if (same && exists(folder)) continue;
                if (exists(folder)) unverified.Add($"{key}: {folder}");
                else missing.Add(folder);
                foreach (var name in new[] { "GameRootPath", "BinaryDirectory", "PatchExecutablePath" }) edit[name] = null;
                changed = true;
            }
        }
        changed |= FolderList(obj, "CustomGameFolders", exists, missing);
        changed |= FolderList(obj, "IgnoredCustomGameFolders", exists, missing);
        return changed;
    }

    private static string? Command(JsonNode? node) => Settings_.LinuxGameEditOverride.NormalizeLaunchCommand(Text(node));

    // Council r2 (blocker 2): a launch command is a program to run (Play runs it through the login shell), so the restored
    // library keeps this PC's: an Edit game command and a kept hand-added game's command come from this PC's file, and the
    // backup's, when it is another, is held out for the review. A command this PC has for a game the backup doesn't edit
    // stays too.
    private static bool LaunchCommands(JsonObject obj, JsonObject? mine, ICollection<RestoredLaunchCommand> held)
    {
        var changed = false;
        var mineEdits = mine?["GameEdits"] as JsonObject;
        var edits = obj["GameEdits"] as JsonObject;
        if (edits is not null)
        {
            foreach (var (key, node) in edits.ToList())
            {
                if (node is not JsonObject edit) continue;
                var theirs = Command(edit["LaunchCommand"]);
                var ours = Command(mineEdits?[key]?["LaunchCommand"]);
                if (theirs == ours) continue;
                if (theirs is not null) held.Add(new RestoredLaunchCommand(key, Text(edit["DisplayName"]) ?? key, theirs));
                if (ours is null) edit.Remove("LaunchCommand");
                else edit["LaunchCommand"] = ours;
                changed = true;
            }
        }
        foreach (var (key, node) in mineEdits?.ToList() ?? [])
        {
            if (Command(node?["LaunchCommand"]) is not { } ours || edits?[key] is JsonObject) continue;
            edits ??= (JsonObject)(obj["GameEdits"] = new JsonObject());
            edits[key] = new JsonObject { ["LaunchCommand"] = ours };
            changed = true;
        }
        if (obj["ManualGames"] is JsonArray manual)
        {
            static string Identity(JsonObject m) => $"{Text(m["Name"])?.Trim().ToLowerInvariant()}\n{Text(m["InstallPath"])}\n{Text(m["ExecutablePath"])}";
            var mineManual = (mine?["ManualGames"] as JsonArray)?.OfType<JsonObject>().GroupBy(Identity).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal) ?? [];
            foreach (var entry in manual.OfType<JsonObject>())
            {
                var theirs = Command(entry["LaunchCommand"]);
                var ours = mineManual.TryGetValue(Identity(entry), out var m) ? Command(m["LaunchCommand"]) : null;
                if (theirs == ours) continue;
                if (theirs is not null)
                    held.Add(new RestoredLaunchCommand(Identity(entry), Text(entry["Name"]) ?? "?", theirs, Manual: true, Text(entry["InstallPath"]), Text(entry["ExecutablePath"])));
                entry["LaunchCommand"] = ours;
                changed = true;
            }
        }
        return changed;
    }

    // Council r2 (Astra 5): RenoDX's Source setup puts -insecure in a Source game's launch arguments, so VAC stays off while
    // the add-on loads. A backup never takes this PC's -insecure away (keeping it only ever keeps VAC off): the backup's
    // arguments for that game get it added, under every spelling of the key the library would read.
    private static bool KeepInsecure(JsonObject obj, JsonObject? mine)
    {
        if (mine?["LaunchArguments"] is not JsonObject ours) return false;
        var changed = false;
        foreach (var (key, node) in ours)
        {
            if (!Deployment.RenoDxSourceSetup.HasLaunchArg(Text(node))) continue;
            if (obj["LaunchArguments"] is not JsonObject theirs) obj["LaunchArguments"] = theirs = new JsonObject();
            var matching = theirs.Select(p => p.Key).Where(k => k.Equals(key, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matching.Count == 0) matching.Add(key);
            foreach (var k in matching)
            {
                var args = Text(theirs[k]);
                if (Deployment.RenoDxSourceSetup.HasLaunchArg(args)) continue;
                theirs[k] = Deployment.RenoDxSourceSetup.AddLaunchArg(args);
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>
    /// Council r2 (blocker 2): the launch commands the review approved, each exactly as it showed it: an Edit game command under
    /// its key, a hand-added game's on the entry with the same name, folder and executable (none: nothing).
    /// </summary>
    public static void ApplyLaunchCommands(Settings_.LinuxGameLibraryState state, IEnumerable<RestoredLaunchCommand> commands)
    {
        foreach (var command in commands)
        {
            if (Settings_.LinuxGameEditOverride.NormalizeLaunchCommand(command.Command) is not { } text) continue;
            if (command.Manual)
            {
                foreach (var entry in state.ManualGames.Where(m => string.Equals(m.Name.Trim(), command.Name.Trim(), StringComparison.OrdinalIgnoreCase)
                                                                   && m.InstallPath == command.InstallPath && m.ExecutablePath == command.ExecutablePath))
                    entry.LaunchCommand = text;
                continue;
            }
            if (!state.GameEdits.TryGetValue(command.Key, out var edit)) state.GameEdits[command.Key] = edit = new Settings_.LinuxGameEditOverride();
            edit.LaunchCommand = text;
        }
    }

    private static bool FolderList(JsonObject obj, string name, Func<string, bool> exists, ICollection<string> missing)
    {
        if (obj[name] is not JsonArray list) return false;
        var changed = false;
        foreach (var node in list.ToList())
        {
            if (node is JsonValue v && v.TryGetValue<string>(out var folder) && Missing(folder, exists))
            {
                missing.Add(folder);
                list.Remove(node);
                changed = true;
            }
        }
        return changed;
    }

    private static bool FolderMap(JsonObject obj, Func<string, bool> exists, ICollection<string> missing)
    {
        var changed = false;
        foreach (var (key, node) in obj.ToList())
        {
            if (node is JsonValue v && v.TryGetValue<string>(out var folder) && Missing(folder, exists))
            {
                missing.Add(folder);
                obj.Remove(key);
                changed = true;
            }
        }
        return changed;
    }
}
