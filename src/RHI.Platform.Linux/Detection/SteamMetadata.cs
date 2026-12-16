using System.Text;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Detection;

/// <summary>
/// Steam's text KeyValues (<c>config.vdf</c>, <c>appmanifest_*.acf</c>): quoted or bare tokens, nested
/// <c>{ }</c> blocks, <c>//</c> comments. Keys are case-insensitive, as Steam treats them.
/// </summary>
internal sealed class SteamKeyValues
{
    public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, SteamKeyValues> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

    public SteamKeyValues? Child(params string[] path)
    {
        var current = this;
        foreach (var key in path)
            if (!current.Children.TryGetValue(key, out current!)) return null;
        return current;
    }

    public string? Value(string key) => Values.TryGetValue(key, out var value) ? value : null;

    public static SteamKeyValues Parse(string text)
    {
        var root = new SteamKeyValues();
        var stack = new Stack<SteamKeyValues>();
        stack.Push(root);
        string? pendingKey = null;
        var i = 0;
        while (true)
        {
            var token = NextToken(text, ref i, out var quoted);
            if (token is null) break;
            if (!quoted && token == "{")
            {
                var child = new SteamKeyValues();
                if (pendingKey is not null) stack.Peek().Children[pendingKey] = child;
                stack.Push(child);
                pendingKey = null;
            }
            else if (!quoted && token == "}")
            {
                if (stack.Count > 1) stack.Pop();
                pendingKey = null;
            }
            else if (pendingKey is null)
            {
                pendingKey = token;
            }
            else
            {
                stack.Peek().Values[pendingKey] = token;
                pendingKey = null;
            }
        }
        return root;
    }

    private static string? NextToken(string text, ref int i, out bool quoted)
    {
        quoted = false;
        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i])) { i++; continue; }
            if (text[i] == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                while (i < text.Length && text[i] != '\n') i++;
                continue;
            }
            break;
        }
        if (i >= text.Length) return null;
        if (text[i] is '{' or '}') return text[i++].ToString();

        var builder = new StringBuilder();
        if (text[i] == '"')
        {
            quoted = true;
            i++;
            while (i < text.Length && text[i] != '"')
            {
                if (text[i] == '\\' && i + 1 < text.Length)
                {
                    i++;
                    builder.Append(text[i] switch { 'n' => '\n', 't' => '\t', _ => text[i] });
                }
                else builder.Append(text[i]);
                i++;
            }
            i++; // closing quote
            return builder.ToString();
        }
        while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] is not ('{' or '}' or '"'))
            builder.Append(text[i++]);
        return builder.ToString();
    }
}

/// <summary>
/// The parts of Steam's binary <c>appcache/appinfo.vdf</c> that classify an installed app: its type
/// (Game, Tool, Application, Config, DLC…), the platforms it ships for, its name and (#353, upstream 2.9.6.6
/// <c>SteamAppInfoReader</c>) whether Valve Anti-Cheat protects it (<c>common/category/category_8</c>, Steam's store category
/// 8 = "Valve Anti-Cheat enabled"). Supports magic 0x07564427,
/// 0x07564428 and 0x07564429 (formats 39–41; 41 stores keys in a string table at the end of the file). Unknown versions or a
/// damaged file yield nothing, and callers fall back to manifest-only rules. #386: current clients write 256 shards
/// (format 42) instead; <see cref="SteamAppInfoCache"/> reads both layouts.
/// </summary>
internal static class SteamAppInfo
{
    /// <param name="Name">The app's name (#346: stands in for a manifest's placeholder name).</param>
    /// <param name="IsVac">#353: Valve Anti-Cheat protects the app (store category 8).</param>
    internal sealed record Entry(string? Type, string? OsList, string? Name = null, bool IsVac = false);

    /// <summary>
    /// #386: what Steam's cache says about Valve Anti-Cheat. <see cref="Unknown"/> (no cache, an unknown format, a damaged
    /// shard or entry, an app the cache lacks) is never read as <see cref="No"/>.
    /// </summary>
    internal enum VacStatus { Unknown, No, Yes }

    /// <summary>
    /// #386: the shard (<c>appinfo_XX.vdf</c>) an app id is kept in: the low byte of the MurmurHash3 32-bit finalizer of the
    /// id (xPaw/SteamAppInfo README, "Shard Files (Version 42+)").
    /// </summary>
    internal static int ShardOf(int appId)
    {
        var h = unchecked((uint)appId);
        h ^= h >> 16;
        h = unchecked(h * 0x85EBCA6B);
        h ^= h >> 13;
        h = unchecked(h * 0xC2B2AE35);
        h ^= h >> 16;
        return (int)(h & 0xFF);
    }

    private const uint V27 = 0x07564427, V28 = 0x07564428, V29 = 0x07564429;

    // #386 round 2: what one app cache file may claim before RHI reads it (shared with SteamAppInfoCache). Real entries and
    // keys are far smaller (no real cache was measured; none can be read here); anything past them is unknown, not read.
    internal const int MaxEntryBytes = 8 << 20;
    internal const int MaxKeyBytes = 1024;
    internal const int MaxStringBytes = 1 << 20;
    // appinfo.vdf's one key table serves every app Steam knows, so it may be larger than a shard's.
    internal const int MaxLegacyKeys = 1 << 20;
    internal const int MaxLegacyKeyTableBytes = 32 << 20;

    private const int Sha1Size = 20;

    public static IReadOnlyDictionary<int, Entry> Read(string path, IReadOnlySet<int> appIds)
    {
        var result = new Dictionary<int, Entry>();
        if (appIds.Count == 0 || !File.Exists(path)) return result;
        try
        {
            using var stream = File.OpenRead(path);
            using var reader = new BinaryReader(stream, Encoding.UTF8);
            var magic = reader.ReadUInt32();
            if (magic is not (V27 or V28 or V29)) return result;
            reader.ReadUInt32(); // universe
            string[]? strings = null;
            if (magic == V29)
            {
                var tableOffset = reader.ReadInt64();
                var entriesStart = stream.Position;
                if (tableOffset < entriesStart || tableOffset > stream.Length - 4)
                    throw new InvalidDataException("string table offset outside the file");
                stream.Position = tableOffset;
                var count = reader.ReadUInt32();
                var tableBytes = stream.Length - stream.Position;
                if (count > MaxLegacyKeys || tableBytes > MaxLegacyKeyTableBytes)
                {
                    DetectorDiagnostics.Warn($"Steam appinfo {path} claims {count} keys in {tableBytes} bytes, more than any Steam writes; its apps are unknown");
                    return result;
                }
                strings = ReadKeyTable(reader, (int)count, (int)tableBytes);
                stream.Position = entriesStart;
            }

            // infoState, lastUpdated, picsToken, text SHA-1, changeNumber, then (0x07564428+) the binary KeyValues' SHA-1.
            const int fixedFields = 4 + 4 + 8 + 20 + 4;
            var hashed = magic != V27;
            var keyValuesStart = fixedFields + (hashed ? Sha1Size : 0);
            while (result.Count < appIds.Count)
            {
                var appId = reader.ReadUInt32();
                if (appId == 0) break;
                var size = reader.ReadUInt32();
                var end = stream.Position + size;
                if (end > stream.Length) break;
                if (appIds.Contains((int)appId) && size > MaxEntryBytes)
                {
                    DetectorDiagnostics.Warn($"Steam appinfo entry {appId} in {path} is too large ({size} bytes); unknown");
                }
                else if (appIds.Contains((int)appId))
                {
                    try
                    {
                        if (size < keyValuesStart) throw new InvalidDataException("shorter than its fixed fields");
                        var bytes = new byte[size];
                        stream.ReadExactly(bytes);
                        // #386 round 2: the binary SHA-1 covers the KeyValues as stored (key indexes in format 41), as
                        // Steam-Metadata-Editor writes it and Steam accepts; a mismatch is a changed entry, unknown.
                        if (hashed && !System.Security.Cryptography.SHA1.HashData(bytes.AsSpan(keyValuesStart)).AsSpan()
                                .SequenceEqual(bytes.AsSpan(fixedFields, Sha1Size)))
                        {
                            DetectorDiagnostics.Warn($"Steam appinfo entry {appId} in {path} does not match its SHA-1; unknown");
                        }
                        else
                        {
                            using var entryReader = new BinaryReader(new MemoryStream(bytes, keyValuesStart, bytes.Length - keyValuesStart), Encoding.UTF8);
                            // #386 round 1: the whole entry is one closed document, or it is unreadable (unknown, never "not VAC").
                            var root = ReadObject(entryReader, strings, entryReader.BaseStream.Length, 0);
                            if (entryReader.BaseStream.Position != entryReader.BaseStream.Length)
                                throw new InvalidDataException($"{entryReader.BaseStream.Length - entryReader.BaseStream.Position} bytes after the KeyValues");
                            if (EntryFrom(root) is { } entry) result[(int)appId] = entry;
                        }
                    }
                    catch (Exception ex) when (IsDamage(ex))
                    {
                        // The entry's bounds are known: one bad entry loses only that app's classification.
                        DetectorDiagnostics.Warn($"Steam appinfo entry {appId} in {path} unreadable; unknown, classified by its manifest alone", ex);
                    }
                }
                stream.Position = end;
            }
        }
        catch (Exception ex) when (IsDamage(ex) || ex is UnauthorizedAccessException)
        {
            // A damaged or newer cache only loses the extra classification; keep what was read.
            DetectorDiagnostics.Warn($"Steam appinfo {path} not fully read ({result.Count} of {appIds.Count} apps); the rest are classified by their manifests", ex);
        }
        return result;
    }

    /// <summary><paramref name="count"/> NUL-terminated keys in the next <paramref name="bytes"/> bytes, none longer than <see cref="MaxKeyBytes"/>.</summary>
    private static string[] ReadKeyTable(BinaryReader reader, int count, int bytes)
    {
        var table = new byte[bytes];
        reader.BaseStream.ReadExactly(table);
        var strings = new string[count];
        var pos = 0;
        for (var n = 0; n < count; n++)
        {
            var end = Array.IndexOf(table, (byte)0, pos);
            if (end < 0) throw new InvalidDataException("key table cut short");
            if (end - pos > MaxKeyBytes) throw new InvalidDataException("a key longer than any Steam writes");
            strings[n] = Encoding.UTF8.GetString(table, pos, end - pos);
            pos = end + 1;
        }
        return strings;
    }

    /// <summary>
    /// The entry in one app's parsed KeyValues (<c>appinfo/common</c>); null when it has no <c>common</c> section (Steam's
    /// "no info" apps), which callers treat like an app the cache lacks.
    /// </summary>
    internal static Entry? EntryFrom(Dictionary<string, object> root)
    {
        var common = Find(root, "appinfo", "common");
        if (common is null) return null;
        return new Entry(
            common.GetValueOrDefault("type") as string,
            common.GetValueOrDefault("oslist") as string,
            common.GetValueOrDefault("name") as string,
            IsVacCategory((common.GetValueOrDefault("category") as Dictionary<string, object>)?.GetValueOrDefault("category_8")));
    }

    // Upstream's rule: category_8 is "1" (a string, as Steam writes it) or a non-zero int.
    private static bool IsVacCategory(object? value) => value switch
    {
        string text => text.Trim() == "1",
        int number => number != 0,
        long number => number != 0,
        _ => false,
    };

    internal static bool IsDamage(Exception ex)
        => ex is IOException or InvalidDataException or IndexOutOfRangeException or ArgumentOutOfRangeException or OverflowException;

    /// <summary>#386: <c>appinfo/appid</c> in one app's parsed KeyValues (an int, as Steam writes it), or null.</summary>
    internal static long? AppIdOf(Dictionary<string, object> root)
        => (root.GetValueOrDefault("appinfo") as Dictionary<string, object>)?.GetValueOrDefault("appid") switch
        {
            int number => number,
            long number => number,
            string text when long.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) => number,
            _ => null,
        };

    private static Dictionary<string, object>? Find(Dictionary<string, object> root, params string[] path)
    {
        var current = root;
        foreach (var key in path)
            if (current.GetValueOrDefault(key) is not Dictionary<string, object> next) return null;
            else current = next;
        return current;
    }

    // Real appinfo nests a handful of levels; a crafted file must not recurse until the stack overflows.
    private const int MaxDepth = 64;

    /// <summary>
    /// One binary KeyValues object up to its closing byte, within <paramref name="end"/>. An object still open at
    /// <paramref name="end"/> or a value running past it is damage (#386 round 1): a partial object would read as
    /// "not VAC".
    /// </summary>
    internal static Dictionary<string, object> ReadObject(BinaryReader reader, string[]? strings, long end, int depth)
    {
        if (depth > MaxDepth) throw new InvalidDataException($"appinfo nesting deeper than {MaxDepth}");
        var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        while (reader.BaseStream.Position < end)
        {
            var type = reader.ReadByte();
            if (type is 0x08 or 0x0B) return result;
            var key = strings is null ? ReadCString(reader, end) : strings[reader.ReadInt32()];
            object value = type switch
            {
                0x00 => ReadObject(reader, strings, end, depth + 1),
                0x01 => ReadCString(reader, end),
                0x02 or 0x03 or 0x04 or 0x06 => reader.ReadInt32(),
                0x07 or 0x0A => reader.ReadInt64(),
                _ => throw new InvalidDataException($"appinfo value type {type}")
            };
            if (reader.BaseStream.Position > end) throw new InvalidDataException("appinfo value runs past its entry");
            result[key] = value;
        }
        throw new InvalidDataException("appinfo object not closed before the end of its entry");
    }

    /// <summary>A NUL-terminated string within <paramref name="end"/>, of at most <see cref="MaxStringBytes"/> bytes (#386 round 2).</summary>
    private static string ReadCString(BinaryReader reader, long end)
    {
        var bytes = new List<byte>(32);
        while (true)
        {
            if (reader.BaseStream.Position >= end) throw new InvalidDataException("appinfo string not ended before the end of its entry");
            var b = reader.ReadByte();
            if (b == 0) break;
            if (bytes.Count == MaxStringBytes) throw new InvalidDataException($"an appinfo string longer than {MaxStringBytes} bytes");
            bytes.Add(b);
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }
}
