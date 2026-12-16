using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using RHI.Core.Deployment;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Detection;

/// <summary>
/// #386: Steam's app cache in either layout, read only for the app ids asked for and kept per file until the file
/// changes, so a rescan with nothing changed reads nothing.
/// <list type="bullet">
/// <item>The single <c>appcache/appinfo.vdf</c> (formats 0x27–0x29, i.e. 39–41) of older clients, through
/// <see cref="SteamAppInfo.Read"/>.</item>
/// <item>The 256 shards <c>appcache/appinfo/appinfo_00.vdf</c> … <c>appinfo_ff.vdf</c> (format 42, magic 0x0756442A) that clients
/// from November 2026 write instead. Layout, from xPaw/SteamAppInfo's README ("Shard Files (Version 42+)") and protontricks'
/// <c>_iter_v42_appinfo_dir</c>: a 44-byte header of eleven uint32 (magic, universe, shard index, shard count, app count, index
/// size, string count, string table size, data size, index CRC, header CRC); the index, per app <c>appid, data offset,
/// data size, summary size</c> and a summary of that size; the shard's string table (NUL-terminated key names, no count);
/// then the data, per app a SHA-1 of its binary KeyValues and the KeyValues, keys being indexes into the string table.</item>
/// </list>
/// An app is looked up in the shard its id hashes to (<see cref="SteamAppInfo.ShardOf"/>); one that is not there is looked
/// for in the other shards' indexes (header and index only). Each wanted entry's SHA-1 and app id are checked before it is
/// used. A file RHI can't trust — a format it does not know, sizes or counts past the caps below, a damaged entry, an entry
/// holding another app's data, a file that changed while it was read — leaves its apps out with a warning: unknown, never
/// "not VAC", never a crash, never a large allocation. When both layouts exist, the newer one (its newest file) is read
/// first and the other fills in apps it lacks.
/// </summary>
internal sealed class SteamAppInfoCache
{
    public static SteamAppInfoCache Shared { get; } = new();

    internal const uint V42 = 0x0756442A;
    private const int HeaderSize = 44;
    private const int IndexPrefix = 16; // appid, data offset, data size, summary size
    private const int Sha1Size = 20;

    // Caps on what one shard may claim (#386 round 1). A real shard holds about 1/256 of the apps Steam knows (hundreds),
    // an index entry is about 80 bytes, its keys are short names and ids. No real shard was measured (none can be read
    // here); each cap is far above the sources' layout and small enough that refusing costs nothing.
    internal const int MaxApps = 65_536;
    internal const int MaxIndexBytes = 8 << 20;
    internal const int MaxStrings = 262_144;
    internal const int MaxStringTableBytes = 8 << 20;
    internal const int MaxKeyBytes = SteamAppInfo.MaxKeyBytes;
    internal const int MaxEntryBytes = SteamAppInfo.MaxEntryBytes;

    /// <summary>Test seam: counts what was read, and a hook between a shard's key table and its entries (before the legacy file's read).</summary>
    internal sealed class Probe
    {
        public int FilesOpened { get; set; }
        public int EntriesParsed { get; set; }
        public Action<string>? BeforePayloads { get; set; }
    }

    private readonly Probe? _probe;
    private readonly object _gate = new();
    private readonly Dictionary<string, LegacyState> _legacy = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ShardState> _shards = new(StringComparer.Ordinal);

    internal SteamAppInfoCache(Probe? probe = null) => _probe = probe;

    /// <summary>
    /// What tells one version of a file from the next: size and modification time, and (statx) the file's identity and
    /// its change time, which a rewrite to the same size with the modification time put back still moves (S4).
    /// </summary>
    private readonly record struct FileStamp(long Length, DateTime ModifiedUtc, FileIdentity? Identity, DateTime? ChangedUtc);

    private sealed record LegacyState(FileStamp Stamp, IReadOnlyDictionary<int, SteamAppInfo.Entry?> Answered);

    /// <param name="TooLarge">Past <see cref="MaxEntryBytes"/>: refused while the index was read, before any allocation.</param>
    private readonly record struct Location(uint Offset, uint Size, bool TooLarge);

    /// <summary>One version of a shard: what its header and index say, and the entries read from that version.</summary>
    private sealed record ShardState(
        FileStamp Stamp,
        FrozenDictionary<int, Location> Index,
        long StringTableOffset,
        int StringCount,
        int StringTableSize,
        long DataStart,
        IReadOnlyDictionary<int, SteamAppInfo.Entry?> Parsed)
    {
        public static ShardState Broken(FileStamp stamp) => new(stamp, FrozenDictionary<int, Location>.Empty, 0, 0, 0, 0, new Dictionary<int, SteamAppInfo.Entry?>());
    }

    /// <summary>
    /// w15/reshade (#353 × #386): whether Steam under <paramref name="steamRoot"/> has an app cache at all (the files
    /// <see cref="ReadFor"/> reads: <c>appcache/appinfo.vdf</c> or an <c>appcache/appinfo/appinfo_XX.vdf</c> shard). An app
    /// it can't tell about is then Unknown ("may use VAC"); without a cache, upstream shows nothing.
    /// </summary>
    public static bool Present(string steamRoot)
    {
        var appcache = Path.Combine(steamRoot, "appcache");
        return File.Exists(Path.Combine(appcache, "appinfo.vdf")) || ListShards(Path.Combine(appcache, "appinfo")).Count > 0;
    }

    /// <summary>The entries Steam's cache under <paramref name="steamRoot"/> has for <paramref name="appIds"/>; an app left out is unknown.</summary>
    public IReadOnlyDictionary<int, SteamAppInfo.Entry> ReadFor(string steamRoot, IReadOnlySet<int> appIds)
    {
        var result = new Dictionary<int, SteamAppInfo.Entry>();
        if (appIds.Count == 0) return result;
        var appcache = Path.Combine(steamRoot, "appcache");
        var legacyPath = Path.Combine(appcache, "appinfo.vdf");
        lock (_gate)
        {
            var shards = ListShards(Path.Combine(appcache, "appinfo"));
            var legacy = Stamp(legacyPath);
            var shardsFirst = shards.Count > 0 && (legacy is null || NewestModified(shards) >= legacy.Value.ModifiedUtc);
            bool[] order = shardsFirst ? [true, false] : [false, true];
            foreach (var readShards in order)
            {
                if (readShards && shards.Count > 0) ReadShards(shards, appIds, result);
                else if (!readShards && legacy is not null) ReadLegacy(legacyPath, legacy.Value, appIds, result);
            }
        }
        return result;
    }

    private void ReadLegacy(string path, FileStamp stamp, IReadOnlySet<int> appIds, Dictionary<int, SteamAppInfo.Entry> result)
    {
        var state = _legacy.TryGetValue(path, out var cached) && cached.Stamp == stamp
            ? cached
            : new LegacyState(stamp, new Dictionary<int, SteamAppInfo.Entry?>());
        var missing = appIds.Where(id => !result.ContainsKey(id) && !state.Answered.ContainsKey(id)).ToHashSet();
        if (missing.Count > 0)
        {
            if (_probe is not null) _probe.FilesOpened++;
            _probe?.BeforePayloads?.Invoke(path);
            var read = SteamAppInfo.Read(path, missing);
            if (Stamp(path) != stamp)
            {
                // Changed while it was read: nothing from this read or the version before it is trusted; read next scan.
                _legacy.Remove(path);
                DetectorDiagnostics.Warn($"Steam appinfo {path} changed while it was read; its apps are unknown for now");
                return;
            }
            var answered = new Dictionary<int, SteamAppInfo.Entry?>(state.Answered);
            foreach (var id in missing) answered[id] = read.GetValueOrDefault(id);
            state = state with { Answered = answered };
        }
        _legacy[path] = state;
        foreach (var id in appIds)
            if (!result.ContainsKey(id) && state.Answered.GetValueOrDefault(id) is { } entry) result[id] = entry;
    }

    private void ReadShards(IReadOnlyDictionary<int, string> shards, IReadOnlySet<int> appIds, Dictionary<int, SteamAppInfo.Entry> result)
    {
        var notFound = new HashSet<int>();
        foreach (var group in appIds.Where(id => !result.ContainsKey(id)).GroupBy(SteamAppInfo.ShardOf))
        {
            if (shards.TryGetValue(group.Key, out var path)) Visit(path, [.. group], result, notFound);
            else notFound.UnionWith(group);
        }
        // Not in the shard its id hashes to: look through the other shards' indexes, in order, before calling it unknown.
        foreach (var (index, path) in shards.OrderBy(shard => shard.Key))
        {
            if (notFound.Count == 0) break;
            var here = notFound.Where(id => SteamAppInfo.ShardOf(id) != index).ToList();
            if (here.Count == 0) continue;
            var stillMissing = new HashSet<int>();
            Visit(path, here, result, stillMissing);
            foreach (var id in here)
                if (!stillMissing.Contains(id)) notFound.Remove(id);
        }
    }

    /// <summary>
    /// The wanted apps one shard holds go into <paramref name="result"/> (when readable); the rest into
    /// <paramref name="notHere"/>. A shard that changed while it was read is read once more; if it changes again, or
    /// cannot be read, its wanted apps stay in <paramref name="notHere"/> (unknown unless another shard has them).
    /// </summary>
    private void Visit(string path, IReadOnlyList<int> wanted, Dictionary<int, SteamAppInfo.Entry> result, HashSet<int> notHere)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (Stamp(path) is not { } before)
            {
                notHere.UnionWith(wanted);
                return;
            }
            ShardState state;
            try
            {
                state = VisitOnce(path, before, wanted);
            }
            catch (Exception ex) when (SteamAppInfo.IsDamage(ex) || ex is UnauthorizedAccessException)
            {
                _shards.Remove(path);
                DetectorDiagnostics.Warn($"Steam appinfo shard {path} unreadable; its apps are looked for elsewhere, else unknown", ex);
                notHere.UnionWith(wanted);
                return;
            }
            if (Stamp(path) != before)
            {
                // S5: what was read may mix two versions (old keys, new data): drop all of it.
                _shards.Remove(path);
                continue;
            }
            _shards[path] = state;
            foreach (var id in wanted)
            {
                if (!state.Index.ContainsKey(id)) notHere.Add(id);
                else if (state.Parsed.GetValueOrDefault(id) is { } entry) result[id] = entry;
            }
            return;
        }
        DetectorDiagnostics.Warn($"Steam appinfo shard {path} kept changing while it was read; its apps are unknown for now");
        notHere.UnionWith(wanted);
    }

    /// <summary>One read of a shard at <paramref name="stamp"/>: its index (cached for that version) and the wanted entries.</summary>
    private ShardState VisitOnce(string path, FileStamp stamp, IReadOnlyList<int> wanted)
    {
        FileStream? stream = null;
        try
        {
            var state = _shards.TryGetValue(path, out var cached) && cached.Stamp == stamp
                ? cached
                : ReadIndex(stream = Open(path), stamp, path);
            var need = wanted.Where(id => state.Index.ContainsKey(id) && !state.Parsed.ContainsKey(id)).ToList();
            if (need.Count == 0) return state;

            var parsed = new Dictionary<int, SteamAppInfo.Entry?>(state.Parsed);
            stream ??= Open(path);
            var strings = need.Any(id => !state.Index[id].TooLarge) ? Strings(stream, state, path) : null;
            _probe?.BeforePayloads?.Invoke(path);
            foreach (var id in need)
            {
                var location = state.Index[id];
                parsed[id] = location.TooLarge
                    ? TooLarge(path, id, location)
                    : strings is null ? null : ReadEntry(stream, state, strings, path, id, location);
            }
            return state with { Parsed = parsed };
        }
        finally
        {
            stream?.Dispose();
        }
    }

    private static SteamAppInfo.Entry? TooLarge(string path, int appId, Location location)
    {
        DetectorDiagnostics.Warn($"Steam appinfo entry {appId} in {path} is too large ({location.Size} bytes); unknown");
        return null;
    }

    private FileStream Open(string path)
    {
        if (_probe is not null) _probe.FilesOpened++;
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }

    /// <summary>Header and index. A header or index past the caps, or that does not fit the file, leaves the shard with no apps.</summary>
    private static ShardState ReadIndex(FileStream stream, FileStamp stamp, string path)
    {
        var length = stream.Length;
        if (length < HeaderSize) return Broken(stamp, path, "shorter than its header");
        var header = new byte[HeaderSize];
        stream.ReadExactly(header);
        uint Field(int n) => BitConverter.ToUInt32(header, n * 4);
        if (Field(0) != V42) return Broken(stamp, path, $"format 0x{Field(0):X8} is not one this reader knows");
        var (appCount, indexSize, stringCount, tableSize, dataSize) = (Field(4), (long)Field(5), Field(6), (long)Field(7), (long)Field(8));
        if (appCount > MaxApps || indexSize > MaxIndexBytes || stringCount > MaxStrings || tableSize > MaxStringTableBytes)
            return Broken(stamp, path, $"it claims {appCount} apps, {indexSize} index bytes, {stringCount} keys, {tableSize} key bytes");
        if (HeaderSize + indexSize + tableSize + dataSize > length || appCount * (long)IndexPrefix > indexSize)
            return Broken(stamp, path, "header sizes do not fit the file");

        var index = new byte[indexSize];
        stream.ReadExactly(index);
        var entries = new Dictionary<int, Location>((int)appCount);
        var pos = 0L;
        for (var n = 0u; n < appCount; n++)
        {
            if (pos + IndexPrefix > indexSize) return Broken(stamp, path, "index cut short");
            var appId = BitConverter.ToUInt32(index, (int)pos);
            var offset = BitConverter.ToUInt32(index, (int)pos + 4);
            var size = BitConverter.ToUInt32(index, (int)pos + 8);
            var summary = BitConverter.ToUInt32(index, (int)pos + 12);
            pos += IndexPrefix + (long)summary;
            if (pos > indexSize || size < Sha1Size || (long)offset + size > dataSize || appId > int.MaxValue)
                return Broken(stamp, path, "index entry outside the shard");
            entries[(int)appId] = new Location(offset, size, TooLarge: size > MaxEntryBytes);
        }
        return new ShardState(stamp, entries.ToFrozenDictionary(), HeaderSize + indexSize, (int)stringCount, (int)tableSize,
            HeaderSize + indexSize + tableSize, new Dictionary<int, SteamAppInfo.Entry?>());
    }

    private static ShardState Broken(FileStamp stamp, string path, string why)
    {
        DetectorDiagnostics.Warn($"Steam appinfo shard {path} unreadable ({why}); its apps are unknown");
        return ShardState.Broken(stamp);
    }

    private SteamAppInfo.Entry? ReadEntry(FileStream stream, ShardState state, string[] strings, string path, int appId, Location location)
    {
        var bytes = new byte[location.Size];
        stream.Position = state.DataStart + location.Offset;
        stream.ReadExactly(bytes);
        var keyValues = bytes.AsSpan(Sha1Size);
        if (!SHA1.HashData(keyValues).AsSpan().SequenceEqual(bytes.AsSpan(0, Sha1Size)))
        {
            DetectorDiagnostics.Warn($"Steam appinfo entry {appId} in {path} does not match its SHA-1; unknown");
            return null;
        }
        try
        {
            if (_probe is not null) _probe.EntriesParsed++;
            using var reader = new BinaryReader(new MemoryStream(bytes, Sha1Size, bytes.Length - Sha1Size), Encoding.UTF8);
            var root = SteamAppInfo.ReadObject(reader, strings, reader.BaseStream.Length, 0);
            if (reader.BaseStream.Position != reader.BaseStream.Length)
                throw new InvalidDataException($"{reader.BaseStream.Length - reader.BaseStream.Position} bytes after the KeyValues");
            // S6: the index points at this app's own data, or the entry is not this app's.
            if (SteamAppInfo.AppIdOf(root) is var held && held != appId)
            {
                DetectorDiagnostics.Warn($"Steam appinfo entry {appId} in {path} holds app {held?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "(none)"}'s data; unknown");
                return null;
            }
            return SteamAppInfo.EntryFrom(root);
        }
        catch (Exception ex) when (SteamAppInfo.IsDamage(ex))
        {
            DetectorDiagnostics.Warn($"Steam appinfo entry {appId} in {path} unreadable; unknown", ex);
            return null;
        }
    }

    /// <summary>The shard's key names, read for the entries one visit needs (never kept: S5).</summary>
    private static string[]? Strings(FileStream stream, ShardState state, string path)
    {
        var table = new byte[state.StringTableSize];
        stream.Position = state.StringTableOffset;
        stream.ReadExactly(table);
        var strings = new string[state.StringCount];
        var pos = 0;
        for (var n = 0; n < strings.Length; n++)
        {
            var end = Array.IndexOf(table, (byte)0, pos);
            if (end < 0 || end - pos > MaxKeyBytes)
            {
                DetectorDiagnostics.Warn($"Steam appinfo shard {path} has a {(end < 0 ? "cut-short key table" : "key longer than any Steam writes")}; its apps are unknown");
                return null;
            }
            strings[n] = Encoding.UTF8.GetString(table, pos, end - pos);
            pos = end + 1;
        }
        return strings;
    }

    /// <summary>The shard files in <c>appcache/appinfo</c> by index (that one folder only; other names are not Steam's).</summary>
    private static Dictionary<int, string> ListShards(string folder)
    {
        var shards = new Dictionary<int, string>();
        if (!Directory.Exists(folder)) return shards;
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "appinfo_*.vdf"))
            {
                var name = Path.GetFileName(file);
                if (name.Length == "appinfo_00.vdf".Length
                    && int.TryParse(name.AsSpan(8, 2), System.Globalization.NumberStyles.AllowHexSpecifier, null, out var index))
                    shards[index] = file;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DetectorDiagnostics.Warn($"Steam appinfo folder {folder} unreadable; its apps are unknown", ex);
        }
        return shards;
    }

    private static DateTime NewestModified(IReadOnlyDictionary<int, string> shards)
        => shards.Values.Select(Stamp).Max(stamp => stamp?.ModifiedUtc ?? DateTime.MinValue);

    private static FileStamp? Stamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return null;
            return new FileStamp(info.Length, info.LastWriteTimeUtc, FileIdentity.TryGet(path), FileChangeTime.TryGetUtc(path, followLinks: true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
