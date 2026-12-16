using System.Security.Cryptography;
using System.Text;
using RHI.Core.Services;
using RHI.Platform.Linux.Detection;

namespace RHI.Core.Tests;

/// <summary>
/// #386: current Steam clients keep appinfo in 256 shards, <c>appcache/appinfo/appinfo_XX.vdf</c> (format 42, magic
/// 0x0756442A), instead of the single <c>appcache/appinfo.vdf</c>. The fixtures are written byte by byte from the
/// published layout (xPaw/SteamAppInfo README "Shard Files (Version 42+)", protontricks <c>_iter_v42_appinfo_dir</c>):
/// a 44-byte header, the per-app index, the shard's string table, then per app a SHA-1 of its binary KeyValues and the
/// KeyValues themselves, with keys as indexes into the string table.
/// </summary>
public sealed class SteamAppInfoShardTests
{
    internal sealed record ShardApp(int AppId, string? Name = null, string? Type = "Game", string? OsList = "windows", string? Category8 = null);

    /// <summary>The shard an app id lives in (pinned against hand-computed values in <see cref="ShardIndex_IsTheMurmurFinalizersLowByte"/>).</summary>
    internal static int ShardOf(int appId) => SteamAppInfo.ShardOf(appId);

    // Each index entry this builder writes: appid, offset, size, summary size, then a 64-byte summary.
    internal const int IndexStride = 80;
    internal const int HeaderSize = 44;

    /// <summary>One shard file: header, index, string table, data, as Steam writes them.</summary>
    internal static byte[] Shard(int shardIndex, params ShardApp[] apps) => ShardWith(shardIndex, apps);

    /// <param name="seedKeys">Key names put first in the string table, in this order (the rest follow as used).</param>
    /// <param name="mangle">Changes an app's KeyValues before its SHA-1 is taken (a well-hashed but malformed payload).</param>
    internal static byte[] ShardWith(int shardIndex, ShardApp[] apps, string[]? seedKeys = null, Func<ShardApp, byte[], byte[]>? mangle = null)
    {
        var strings = new List<string>(seedKeys ?? []);
        int Key(string s)
        {
            var i = strings.IndexOf(s);
            if (i >= 0) return i;
            strings.Add(s);
            return strings.Count - 1;
        }

        var blobs = new List<byte[]>();
        foreach (var app in apps)
        {
            using var kv = new MemoryStream();
            using var k = new BinaryWriter(kv, Encoding.UTF8);
            void Str(string key, string value) { k.Write((byte)1); k.Write(Key(key)); k.Write(Encoding.UTF8.GetBytes(value)); k.Write((byte)0); }
            k.Write((byte)0); k.Write(Key("appinfo"));
            k.Write((byte)2); k.Write(Key("appid")); k.Write(app.AppId);
            k.Write((byte)0); k.Write(Key("common"));
            if (app.Name is not null) Str("name", app.Name);
            if (app.Type is not null) Str("type", app.Type);
            if (app.OsList is not null) Str("oslist", app.OsList);
            k.Write((byte)0); k.Write(Key("category"));
            Str("category_2", "1"); // another store category
            if (app.Category8 is not null) Str("category_8", app.Category8);
            k.Write((byte)8); // category
            k.Write((byte)8); // common
            k.Write((byte)8); // appinfo
            k.Write((byte)8); // root
            k.Flush();
            var bytes = mangle is null ? kv.ToArray() : mangle(app, kv.ToArray());
            blobs.Add([.. SHA1.HashData(bytes), .. bytes]);
        }

        using var index = new MemoryStream();
        using var x = new BinaryWriter(index, Encoding.UTF8);
        var offset = 0;
        for (var n = 0; n < apps.Length; n++)
        {
            x.Write((uint)apps[n].AppId);
            x.Write((uint)offset);
            x.Write((uint)blobs[n].Length);
            x.Write(64u); // summary size: the fields below
            x.Write(12345u); // change number
            x.Write(1_700_000_000u); // last updated
            x.Write(0UL); // PICS token
            x.Write((byte)0); // prerelease
            x.Write(new byte[20]); // text SHA-1
            x.Write(1u); // type flag (game)
            x.Write(0u); // parent
            x.Write((byte)0); // exfgls
            x.Write(0u); // additional content count
            x.Write(0); x.Write(0); x.Write(0); // release states
            x.Write((byte)0); // override inverse
            x.Write((byte)0); // override countries ""
            offset += blobs[n].Length;
        }
        x.Flush();

        var table = strings.SelectMany(s => Encoding.UTF8.GetBytes(s).Append((byte)0)).ToArray();
        var data = blobs.SelectMany(b => b).ToArray();

        using var file = new MemoryStream();
        using var f = new BinaryWriter(file, Encoding.UTF8);
        f.Write(0x0756442Au);
        f.Write(1u); // universe
        f.Write((uint)shardIndex);
        f.Write(256u); // shard count
        f.Write((uint)apps.Length);
        f.Write((uint)index.Length);
        f.Write((uint)strings.Count);
        f.Write((uint)table.Length);
        f.Write((uint)data.Length);
        f.Write(0u); // index CRC (not checked by the reader)
        f.Write(0u); // header CRC (not checked by the reader)
        f.Write(index.ToArray());
        f.Write(table);
        f.Write(data);
        f.Flush();
        return file.ToArray();
    }

    /// <summary>Writes each app into the shard its id hashes to (or <paramref name="forceShard"/>), under <c>appcache/appinfo</c>.</summary>
    internal static void WriteShards(DetectionTestTree tree, string[] steamRoot, IEnumerable<ShardApp> apps, int? forceShard = null)
    {
        foreach (var group in apps.GroupBy(a => forceShard ?? ShardOf(a.AppId)))
            tree.Bytes(Shard(group.Key, [.. group]), [.. steamRoot, "appcache", "appinfo", $"appinfo_{group.Key:x2}.vdf"]);
    }

    private static string AppInfoDir(string steamRoot) => Path.Combine(steamRoot, "appcache", "appinfo");

    // Two app ids in different shards, and a third that shares the first one's shard.
    private static (int A, int B, int SameShardAsA) Ids()
    {
        var a = 730;
        var b = Enumerable.Range(731, 1000).First(id => ShardOf(id) != ShardOf(a));
        var c = Enumerable.Range(10_000, 100_000).First(id => ShardOf(id) == ShardOf(a));
        return (a, b, c);
    }

    [Fact]
    public void ShardIndex_IsTheMurmurFinalizersLowByte()
    {
        // Computed by hand (a separate Python run of the formula) from xPaw/SteamAppInfo's README, "Shard Files (Version
        // 42+)": h ^= h >> 16; h *= 0x85EBCA6B; h ^= h >> 13; h *= 0xC2B2AE35; h ^= h >> 16; shard = h & 0xFF.
        // A different hash would look for apps in the wrong file.
        Assert.Equal(0x00, SteamAppInfo.ShardOf(0));
        Assert.Equal(0xb7, SteamAppInfo.ShardOf(1));
        Assert.Equal(0x20, SteamAppInfo.ShardOf(440));
        Assert.Equal(0xef, SteamAppInfo.ShardOf(570));
        Assert.Equal(0x2e, SteamAppInfo.ShardOf(730));
        Assert.Equal(0xff, SteamAppInfo.ShardOf(244160));
        Assert.Equal(0x55, SteamAppInfo.ShardOf(4_183_110));
        Assert.Equal(0xa8, SteamAppInfo.ShardOf(int.MaxValue));
    }

    [Fact]
    public void LegacySingleFile_StillReads_WhenThereAreNoShards()
    {
        using var steam = new SteamAppClassificationTests.SteamFixture();
        steam.Tree.Bytes(SteamAppClassificationTests.AppInfoV29((1, "Game", "linux"), (2, "Tool", "windows")), "Steam", "appcache", "appinfo.vdf");

        var probe = new SteamAppInfoCache.Probe();
        var cache = new SteamAppInfoCache(probe);

        var read = cache.ReadFor(steam.Root, new HashSet<int> { 1, 2 });

        Assert.Equal(new SteamAppInfo.Entry("Game", "linux", "App 1"), read[1]);
        Assert.Equal(new SteamAppInfo.Entry("Tool", "windows", "App 2"), read[2]);
        cache.ReadFor(steam.Root, new HashSet<int> { 1, 2 });
        Assert.Equal(1, probe.FilesOpened); // the unchanged file is not read again
    }

    [Fact]
    public void Shards_GiveTheGamesNameTypeAndPlatform_ThroughTheSteamScan()
    {
        using var steam = new SteamAppClassificationTests.SteamFixture();
        var (a, b, c) = Ids();
        steam.App(a, $"appid_{a}", "Sharded");        // placeholder name: the shard's name replaces it
        steam.App(b, "Shard Runtime", "ShardRuntime"); // a Tool in the shard: not a game
        steam.App(c, "Native One", "NativeOne", nativeExe: true, prefix: true);
        WriteShards(steam.Tree, ["Steam"],
        [
            new ShardApp(a, "Name From The Shard"),
            new ShardApp(b, "Shard Runtime", Type: "Tool"),
            new ShardApp(c, "Native One", OsList: "windows,linux"),
        ]);

        var games = steam.Detect().ToDictionary(g => g.SteamAppId!.Value);

        Assert.Equal("Name From The Shard", games[a].Name);
        Assert.False(games.ContainsKey(b));
        Assert.Equal("Native Linux", games[c].Runner); // oslist has linux: the native build, not the prefix
    }

    [Fact]
    public void Vac_IsReadFromTheShard_YesNoAndUnknownApart()
    {
        using var tree = new DetectionTestTree();
        var root = tree.Dir("Steam");
        var (a, b, _) = Ids();
        WriteShards(tree, ["Steam"], [new ShardApp(a, "Vac Game", Category8: "1"), new ShardApp(b, "Plain Game")]);

        var classifier = SteamAppClassifier.Load(root, [], new HashSet<int> { a, b, 999_999 }, new SteamAppInfoCache());

        Assert.Equal(SteamAppInfo.VacStatus.Yes, classifier.Vac(a));
        Assert.Equal(SteamAppInfo.VacStatus.No, classifier.Vac(b));
        Assert.Equal(SteamAppInfo.VacStatus.Unknown, classifier.Vac(999_999)); // not in Steam's cache
        Assert.Equal(SteamAppInfo.VacStatus.Unknown, classifier.Vac(null));
    }

    [Fact]
    public async Task ACorruptShard_GivesUnknown_NeverNotVac_AndTheOtherShardsStillRead()
    {
        using var tree = new DetectionTestTree();
        var root = tree.Dir("Steam");
        var (a, b, _) = Ids();
        WriteShards(tree, ["Steam"], [new ShardApp(a, "Hashed Wrong"), new ShardApp(b, "Fine", Category8: "1")]);
        // a: one letter of its name changed (still well-formed KeyValues), so only its SHA-1 shows the damage.
        var shardA = Path.Combine(AppInfoDir(root), $"appinfo_{ShardOf(a):x2}.vdf");
        var bytes = File.ReadAllBytes(shardA);
        bytes[bytes.AsSpan().IndexOf("Hashed Wrong"u8)] = (byte)'J';
        File.WriteAllBytes(shardA, bytes);
        // c: a shard of its own, cut short in the middle of its index.
        var cShard = Enumerable.Range(20_000, 100_000).First(id => ShardOf(id) != ShardOf(a) && ShardOf(id) != ShardOf(b));
        var cBytes = Shard(ShardOf(cShard), new ShardApp(cShard, "Cut Short", Category8: "0"));
        tree.Bytes(cBytes[..60], "Steam", "appcache", "appinfo", $"appinfo_{ShardOf(cShard):x2}.vdf");
        // d: a shard with a format number this reader does not know.
        var d = Enumerable.Range(40_000, 100_000).First(id => ShardOf(id) != ShardOf(a) && ShardOf(id) != ShardOf(b) && ShardOf(id) != ShardOf(cShard));
        var dBytes = Shard(ShardOf(d), new ShardApp(d, "Newer Format"));
        dBytes[0] = 0x2B;
        tree.Bytes(dBytes, "Steam", "appcache", "appinfo", $"appinfo_{ShardOf(d):x2}.vdf");

        var (classifier, warnings) = await DetectorDiagnostics.CollectAsync(() =>
            Task.FromResult(SteamAppClassifier.Load(root, [], new HashSet<int> { a, b, cShard, d }, new SteamAppInfoCache())));

        Assert.Equal(SteamAppInfo.VacStatus.Unknown, classifier.Vac(a));
        Assert.Equal(SteamAppInfo.VacStatus.Unknown, classifier.Vac(cShard));
        Assert.Equal(SteamAppInfo.VacStatus.Unknown, classifier.Vac(d));
        Assert.Equal(SteamAppInfo.VacStatus.Yes, classifier.Vac(b));
        Assert.Equal("Fine", classifier.NameFor(b, $"appid_{b}", "Fine"));
        Assert.Contains(warnings, w => w.Contains("SHA-1", StringComparison.Ordinal));
    }

    [Fact]
    public void OnlyTheWantedApps_AreParsed_AndOnlyTheirShardsOpened()
    {
        using var tree = new DetectionTestTree();
        var root = tree.Dir("Steam");
        var (a, b, c) = Ids();
        WriteShards(tree, ["Steam"], [new ShardApp(a, "Wanted"), new ShardApp(c, "Same Shard, Not Wanted"), new ShardApp(b, "Other Shard")]);
        var probe = new SteamAppInfoCache.Probe();

        var read = new SteamAppInfoCache(probe).ReadFor(root, new HashSet<int> { a });

        Assert.Equal("Wanted", Assert.Single(read).Value.Name);
        Assert.Equal(1, probe.EntriesParsed);
        Assert.Equal(1, probe.FilesOpened); // b's shard is never opened
    }

    [Fact]
    public void AnAppInAnotherShardThanItsHash_IsStillFound()
    {
        using var tree = new DetectionTestTree();
        var root = tree.Dir("Steam");
        var (a, b, _) = Ids();
        WriteShards(tree, ["Steam"], [new ShardApp(a, "Misplaced", Category8: "1")], forceShard: ShardOf(b));

        var read = new SteamAppInfoCache().ReadFor(root, new HashSet<int> { a });

        Assert.True(read[a].IsVac);
    }

    [Fact]
    public void TheCache_Hits_UntilAShardChanges()
    {
        using var tree = new DetectionTestTree();
        var root = tree.Dir("Steam");
        var (a, b, _) = Ids();
        WriteShards(tree, ["Steam"], [new ShardApp(a, "First"), new ShardApp(b, "Other")]);
        var probe = new SteamAppInfoCache.Probe();
        var cache = new SteamAppInfoCache(probe);
        var wanted = new HashSet<int> { a, b };

        cache.ReadFor(root, wanted);
        var (opened, parsed) = (probe.FilesOpened, probe.EntriesParsed);
        var again = cache.ReadFor(root, wanted);

        Assert.Equal((opened, parsed), (probe.FilesOpened, probe.EntriesParsed));
        Assert.Equal("First", again[a].Name);

        WriteShards(tree, ["Steam"], [new ShardApp(a, "Second")]); // Steam rewrote a's shard
        File.SetLastWriteTimeUtc(Path.Combine(AppInfoDir(root), $"appinfo_{ShardOf(a):x2}.vdf"), DateTime.UtcNow.AddMinutes(1));
        var changed = cache.ReadFor(root, wanted);

        Assert.Equal("Second", changed[a].Name);
        Assert.Equal("Other", changed[b].Name);
        Assert.Equal(opened + 1, probe.FilesOpened); // only the changed shard read again
    }

    [Fact]
    public void BothLayouts_TheNewerOneWins()
    {
        using var tree = new DetectionTestTree();
        var root = tree.Dir("Steam");
        var legacy = tree.Bytes(SteamAppClassificationTests.AppInfoV29((730, "Game", "windows")), "Steam", "appcache", "appinfo.vdf");
        WriteShards(tree, ["Steam"], [new ShardApp(730, "From The Shards")]);
        var shard = Path.Combine(AppInfoDir(root), $"appinfo_{ShardOf(730):x2}.vdf");
        var now = DateTime.UtcNow;

        File.SetLastWriteTimeUtc(legacy, now.AddDays(-1));
        File.SetLastWriteTimeUtc(shard, now);
        Assert.Equal("From The Shards", new SteamAppInfoCache().ReadFor(root, new HashSet<int> { 730 })[730].Name);

        File.SetLastWriteTimeUtc(legacy, now.AddDays(1)); // back on a client that writes the single file again
        Assert.Equal("App 730", new SteamAppInfoCache().ReadFor(root, new HashSet<int> { 730 })[730].Name);
    }

    [Fact]
    public void FlatpakSteam_ShardsAreReadFromItsOwnRoot()
    {
        using var tree = new DetectionTestTree();
        string[] flatpak = [".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"];
        var home = tree.Root;
        var root = LinuxPaths_SteamRootCandidates(home).Last();
        Assert.Equal(tree.Path_(flatpak), root);
        tree.File(SteamGameDetectorTests.Manifest(244160, "appid_244160", "Homeworld", "4"), [.. flatpak, "steamapps", "appmanifest_244160.acf"]);
        tree.Exe([.. flatpak, "steamapps", "common", "Homeworld", "Homeworld.exe"]);
        WriteShards(tree, flatpak, [new ShardApp(244160, "Homeworld Remastered Collection")]);

        var game = Assert.Single(SteamGameDetector.DetectIn([root], CancellationToken.None));

        Assert.Equal("Homeworld Remastered Collection", game.Name);
    }

    // ---- Round 1 (review and Sol 6.1 on d935683e): files RHI can't trust give Unknown with a warning, never No ----

    private static string ShardPath(string root, int shard) => Path.Combine(AppInfoDir(root), $"appinfo_{shard:x2}.vdf");

    private static void PatchU32(byte[] bytes, int position, uint value) => BitConverter.GetBytes(value).CopyTo(bytes, position);

    private static (SteamAppInfo.VacStatus Vac, List<string> Warnings) VacOf(string root, int appId, SteamAppInfoCache? cache = null)
    {
        var (classifier, warnings) = DetectorDiagnostics.CollectAsync(() =>
            Task.FromResult(SteamAppClassifier.Load(root, [], new HashSet<int> { appId }, cache ?? new SteamAppInfoCache()))).GetAwaiter().GetResult();
        return (classifier.Vac(appId), warnings.ToList());
    }

    [Fact]
    public async Task S1_AnOversizedEntry_IsUnknownWithAWarning_AndTheOtherAppsStillRead()
    {
        using var tree = new DetectionTestTree();
        var root = tree.Dir("Steam");
        var (a, _, c) = Ids(); // same shard
        var bytes = ShardWith(ShardOf(a), [new ShardApp(a, "Fine", Category8: "1"), new ShardApp(c, "Huge", Category8: "1")]);
        // c claims uint.MaxValue bytes of data; the header's data size and the (sparse) file are made to agree.
        PatchU32(bytes, HeaderSize + IndexStride + 4, 0);
        PatchU32(bytes, HeaderSize + IndexStride + 8, uint.MaxValue);
        PatchU32(bytes, 32, uint.MaxValue);
        var path = tree.Bytes(bytes, "Steam", "appcache", "appinfo", $"appinfo_{ShardOf(a):x2}.vdf");
        using (var grow = new FileStream(path, FileMode.Open, FileAccess.Write))
            grow.SetLength(bytes.Length + (long)uint.MaxValue); // sparse: no disk used

        var (classifier, warnings) = await DetectorDiagnostics.CollectAsync(() =>
            Task.FromResult(SteamAppClassifier.Load(root, [], new HashSet<int> { a, c }, new SteamAppInfoCache())));

        Assert.Equal(SteamAppInfo.VacStatus.Yes, classifier.Vac(a));
        Assert.Equal(SteamAppInfo.VacStatus.Unknown, classifier.Vac(c));
        Assert.Contains(warnings, w => w.Contains($"entry {c}", StringComparison.Ordinal) && w.Contains("too large", StringComparison.Ordinal));
    }

    [Fact]
    public void S2_OverCountTablesAndIndexes_AreRefusedBeforeTheyAreRead()
    {
        using var tree = new DetectionTestTree();
        var root = tree.Dir("Steam");
        var (a, b, d) = (730, Ids().B, Enumerable.Range(50_000, 100_000).First(id => ShardOf(id) != ShardOf(730) && ShardOf(id) != ShardOf(Ids().B)));

        // a: a million one-character keys (2 MB of table), more than any shard needs.
        var keys = Enumerable.Range(0, 1_000_000).Select(n => ((char)('a' + n % 26)).ToString()).ToArray();
        var withKeys = ShardWith(ShardOf(a), [new ShardApp(a, "Many Keys", Category8: "1")], seedKeys: keys);
        tree.Bytes(withKeys, "Steam", "appcache", "appinfo", $"appinfo_{ShardOf(a):x2}.vdf");

        // b: a hundred thousand index entries, each a valid 16-byte entry with no summary.
        const int count = 100_000;
        var index = new byte[count * 16];
        for (var n = 0; n < count; n++)
        {
            PatchU32(index, n * 16, (uint)(n + 1_000_000));
            PatchU32(index, n * 16 + 8, 20);
        }
        PatchU32(index, 0, (uint)b);
        var header = new byte[HeaderSize];
        PatchU32(header, 0, 0x0756442A); PatchU32(header, 4, 1); PatchU32(header, 8, (uint)ShardOf(b)); PatchU32(header, 12, 256);
        PatchU32(header, 16, count); PatchU32(header, 20, (uint)index.Length); PatchU32(header, 32, 20);
        tree.Bytes([.. header, .. index, .. new byte[20]], "Steam", "appcache", "appinfo", $"appinfo_{ShardOf(b):x2}.vdf");

        // d: a key longer than any Steam writes.
        var longKey = new string('k', 4000);
        tree.Bytes(ShardWith(ShardOf(d), [new ShardApp(d, "Long Key", Category8: "1")], seedKeys: [longKey]),
            "Steam", "appcache", "appinfo", $"appinfo_{ShardOf(d):x2}.vdf");

        foreach (var id in new[] { a, b, d })
        {
            var cache = new SteamAppInfoCache();
            var before = GC.GetAllocatedBytesForCurrentThread();
            var (vac, warnings) = VacOf(root, id, cache);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.Equal(SteamAppInfo.VacStatus.Unknown, vac);
            Assert.NotEmpty(warnings);
            Assert.True(allocated < 1_000_000, $"app {id}: {allocated} bytes allocated to refuse its shard");
        }
    }

    [Fact]
    public void S3_KeyValuesLeftOpenOrWithBytesAfterThem_AreUnknown_NeverNotVac()
    {
        using var tree = new DetectionTestTree();
        var root = tree.Dir("Steam");
        var (a, _, c) = Ids(); // same shard
        // a: cut off just before its category_8 (key 8 in this builder's order): every object is left open.
        static byte[] CutBeforeVac(byte[] kv) => kv[..kv.AsSpan().IndexOf((ReadOnlySpan<byte>)[0x01, 8, 0, 0, 0])];
        // c: a complete document without category_8, followed by a second one with it.
        static byte[] Trailing(byte[] kv) => [.. kv, 0x00, 0, 0, 0, 0, 0x08];
        WriteShardFile(tree, root, ShardWith(ShardOf(a),
            [new ShardApp(a, "Left Open", Category8: "1"), new ShardApp(c, "Trailing")],
            mangle: (app, kv) => app.AppId == a ? CutBeforeVac(kv) : Trailing(kv)), ShardOf(a));

        var (vacA, warningsA) = VacOf(root, a);
        var (vacC, warningsC) = VacOf(root, c);

        Assert.Equal(SteamAppInfo.VacStatus.Unknown, vacA);
        Assert.Equal(SteamAppInfo.VacStatus.Unknown, vacC);
        Assert.Contains(warningsA, w => w.Contains($"entry {a}", StringComparison.Ordinal));
        Assert.Contains(warningsC, w => w.Contains($"entry {c}", StringComparison.Ordinal));
    }

    /// <summary>A format-41 (0x07564429) appinfo.vdf from raw KeyValues per app, keys from <paramref name="keys"/>.</summary>
    private static byte[] LegacyV29(string[] keys, params (int AppId, byte[] KeyValues)[] apps)
        => Legacy(0x07564429, keys, [.. apps.Select(a => (a.AppId, a.KeyValues, (byte[]?)null))]);

    /// <summary>
    /// A single-file appinfo.vdf: 0x07564429 (format 41, keys from <paramref name="keys"/> in a table at the end),
    /// 0x07564428 (40, keys inline) or 0x07564427 (39, keys inline, no binary SHA-1). Each entry's binary SHA-1 is that of
    /// its KeyValues, as Steam writes it (Steam-Metadata-Editor <c>get_binary_checksum</c>), unless <c>Digest</c> is given.
    /// </summary>
    private static byte[] Legacy(uint magic, string[]? keys, params (int AppId, byte[] KeyValues, byte[]? Digest)[] apps)
    {
        using var file = new MemoryStream();
        using var f = new BinaryWriter(file, Encoding.UTF8);
        f.Write(magic);
        f.Write(1u);
        if (magic == 0x07564429) f.Write(0L); // string table offset, written below
        foreach (var (appId, kv, digest) in apps)
        {
            var hashed = magic != 0x07564427;
            f.Write((uint)appId);
            f.Write((uint)(40 + (hashed ? 20 : 0) + kv.Length));
            f.Write(new byte[40]); // info state … change number
            if (hashed) f.Write(digest ?? SHA1.HashData(kv));
            f.Write(kv);
        }
        f.Write(0u);
        var table = file.Position;
        if (magic == 0x07564429)
        {
            f.Write((uint)keys!.Length);
            foreach (var key in keys) { f.Write(Encoding.UTF8.GetBytes(key)); f.Write((byte)0); }
        }
        f.Flush();
        var bytes = file.ToArray();
        if (magic == 0x07564429) BitConverter.GetBytes(table).CopyTo(bytes, 8);
        return bytes;
    }

    /// <summary>appinfo { common { type Game  category { category_8 <paramref name="vac"/> } } }, keys inline or by index into <paramref name="keys"/>.</summary>
    private static byte[] VacKv(string[]? keys, string vac, string padding = "")
    {
        byte[] Key(string k) => keys is null ? [.. Encoding.UTF8.GetBytes(k), 0] : BitConverter.GetBytes(Array.IndexOf(keys, k));
        byte[] Str(string k, string v) => [0x01, .. Key(k), .. Encoding.UTF8.GetBytes(v), 0];
        return [0x00, .. Key("appinfo"), 0x00, .. Key("common"), .. Str("type", "Game"), .. (padding.Length > 0 ? Str("name", padding) : []),
            0x00, .. Key("category"), .. Str("category_8", vac), 0x08, 0x08, 0x08, 0x08];
    }

    private static readonly string[] VacKeys = ["appinfo", "common", "type", "name", "category", "category_8"];

    [Fact]
    public async Task S8_ALegacyEntryWhoseKeyValuesDoNotMatchItsBinarySha1_IsUnknown()
    {
        // 7 and 8: category_8 changed from 1 to 0 with the old digest left in place.
        var tamperedDigest = SHA1.HashData(VacKv(VacKeys, "1"));
        var tamperedInline = SHA1.HashData(VacKv(null, "1"));
        foreach (var (magic, keys, digest) in new[] { (0x07564429u, VacKeys, tamperedDigest), (0x07564428u, (string[]?)null, tamperedInline) })
        {
            using var tree = new DetectionTestTree();
            var root = tree.Dir("Steam");
            tree.Bytes(Legacy(magic, keys, (6, VacKv(keys, "1"), null), (7, VacKv(keys, "0"), digest)), "Steam", "appcache", "appinfo.vdf");

            var (classifier, warnings) = await DetectorDiagnostics.CollectAsync(() =>
                Task.FromResult(SteamAppClassifier.Load(root, [], new HashSet<int> { 6, 7 }, new SteamAppInfoCache())));

            Assert.Equal(SteamAppInfo.VacStatus.Yes, classifier.Vac(6));
            Assert.Equal(SteamAppInfo.VacStatus.Unknown, classifier.Vac(7));
            Assert.Contains(warnings, w => w.Contains("entry 7", StringComparison.Ordinal) && w.Contains("SHA-1", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void S8_Format39_HasNoBinarySha1_AndStillReads()
    {
        using var tree = new DetectionTestTree();
        var root = tree.Dir("Steam");
        tree.Bytes(Legacy(0x07564427, null, (9, VacKv(null, "1"), null)), "Steam", "appcache", "appinfo.vdf");

        Assert.True(new SteamAppInfoCache().ReadFor(root, new HashSet<int> { 9 })[9].IsVac);
    }

    private static (IReadOnlyDictionary<int, SteamAppInfo.Entry> Read, long Allocated, List<string> Warnings) ReadMeasured(string root, params int[] ids)
    {
        var cache = new SteamAppInfoCache();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var (read, warnings) = DetectorDiagnostics.CollectAsync(() => Task.FromResult(cache.ReadFor(root, ids.ToHashSet()))).GetAwaiter().GetResult();
        return (read, GC.GetAllocatedBytesForCurrentThread() - before, warnings.ToList());
    }

    [Fact]
    public void S9_ALegacyEntryOverTheBudget_IsUnknown_WithoutReadingIt()
    {
        using var tree = new DetectionTestTree();
        var root = tree.Dir("Steam");
        // 7 carries a 9 MiB name: past the 8 MiB an entry may take.
        tree.Bytes(Legacy(0x07564429, VacKeys, (6, VacKv(VacKeys, "1"), null), (7, VacKv(VacKeys, "1", new string('p', 9 << 20)), null)),
            "Steam", "appcache", "appinfo.vdf");

        var (read, allocated, warnings) = ReadMeasured(root, 6, 7);

        Assert.Equal([6], read.Keys);
        Assert.Contains(warnings, w => w.Contains("entry 7", StringComparison.Ordinal) && w.Contains("too large", StringComparison.Ordinal));
        Assert.True(allocated < 1_000_000, $"{allocated} bytes allocated to refuse it");
    }

    [Fact]
    public void S9_ALegacyStringOverTheBudget_IsUnknown_WithBoundedMemory()
    {
        using var tree = new DetectionTestTree();
        var root = tree.Dir("Steam");
        // A 3 MiB entry (within the entry budget) whose name alone is 3 MiB: past the 1 MiB one string may take.
        tree.Bytes(Legacy(0x07564429, VacKeys, (7, VacKv(VacKeys, "1", new string('p', 3 << 20)), null)), "Steam", "appcache", "appinfo.vdf");

        var (read, allocated, warnings) = ReadMeasured(root, 7);

        Assert.Empty(read);
        Assert.Contains(warnings, w => w.Contains("entry 7", StringComparison.Ordinal));
        Assert.True(allocated < 12_000_000, $"{allocated} bytes allocated for a 3 MiB entry");
    }

    [Fact]
    public void S9_ALegacyKeyTableOverItsBudgets_IsRefusedBeforeItIsRead()
    {
        // Two million one-letter keys (over the count budget), then a 40 MiB table (over the byte budget, sparse), then a
        // key longer than any Steam writes.
        var many = Enumerable.Range(0, 2_000_000).Select(n => ((char)('a' + n % 26)).ToString()).ToArray();
        var cases = new List<byte[]> { Legacy(0x07564429, [.. VacKeys, .. many], (7, VacKv(VacKeys, "1"), null)) };
        cases.Add(Legacy(0x07564429, VacKeys, (7, VacKv(VacKeys, "1"), null)));
        cases.Add(Legacy(0x07564429, [.. VacKeys, new string('k', 4000)], (7, VacKv(VacKeys, "1"), null)));
        foreach (var bytes in cases.Select((b, n) => (b, n)))
        {
            using var tree = new DetectionTestTree();
            var root = tree.Dir("Steam");
            var path = tree.Bytes(bytes.b, "Steam", "appcache", "appinfo.vdf");
            if (bytes.n == 1)
                using (var grow = new FileStream(path, FileMode.Open, FileAccess.Write)) grow.SetLength(bytes.b.Length + (40L << 20));

            var (read, allocated, warnings) = ReadMeasured(root, 7);

            Assert.Empty(read);
            Assert.NotEmpty(warnings);
            Assert.True(allocated < 1_000_000, $"case {bytes.n}: {allocated} bytes allocated to refuse the table");
        }
    }

    [Fact]
    public void S3_TheLegacyFile_KeyValuesLeftOpenOrWithBytesAfterThem_AreUnknownToo()
    {
        using var tree = new DetectionTestTree();
        var root = tree.Dir("Steam");
        string[] keys = ["appinfo", "common", "type", "category", "category_8"];
        byte[] Key(string k) => BitConverter.GetBytes(Array.IndexOf(keys, k));
        byte[] Str(string k, string v) => [0x01, .. Key(k), .. Encoding.UTF8.GetBytes(v), 0];
        byte[] whole = [0x00, .. Key("appinfo"), 0x00, .. Key("common"), .. Str("type", "Game"), 0x08, 0x08, 0x08];
        byte[] open = [0x00, .. Key("appinfo"), 0x00, .. Key("common"), .. Str("type", "Game")]; // category_8 never reached
        byte[] trailing = [.. whole, 0x00, .. Key("category"), .. Str("category_8", "1"), 0x08, 0x08];
        tree.Bytes(LegacyV29(keys, (6, whole), (7, open), (8, trailing)), "Steam", "appcache", "appinfo.vdf");

        var read = new SteamAppInfoCache().ReadFor(root, new HashSet<int> { 6, 7, 8 });

        Assert.Equal([6], read.Keys); // the well-formed entry reads; the other two are unknown
    }

    private static void WriteShardFile(DetectionTestTree tree, string root, byte[] bytes, int shard)
        => tree.Bytes(bytes, Path.GetRelativePath(tree.Root, ShardPath(root, shard)).Split('/'));

    [Fact]
    public void S4_AnInPlaceRewrite_WithTheSameSizeAndModificationTime_IsReadAgain()
    {
        using var tree = new DetectionTestTree();
        var root = tree.Dir("Steam");
        WriteShards(tree, ["Steam"], [new ShardApp(730, "Game", Category8: "0")]);
        var path = ShardPath(root, ShardOf(730));
        var mtime = File.GetLastWriteTimeUtc(path);
        var cache = new SteamAppInfoCache();
        Assert.Equal(SteamAppInfo.VacStatus.No, VacOf(root, 730, cache).Vac);

        var rewritten = Shard(ShardOf(730), new ShardApp(730, "Game", Category8: "1"));
        Assert.Equal(new FileInfo(path).Length, rewritten.Length);
        using (var same = new FileStream(path, FileMode.Open, FileAccess.Write)) same.Write(rewritten); // same file, same size
        File.SetLastWriteTimeUtc(path, mtime);
        Assert.Equal(mtime, File.GetLastWriteTimeUtc(path));

        Assert.Equal(SteamAppInfo.VacStatus.Yes, VacOf(root, 730, cache).Vac);
    }

    [Fact]
    public void S5_AShardRewrittenDuringARead_NeverMixesItsOldKeysWithItsNewData()
    {
        using var tree = new DetectionTestTree();
        var root = tree.Dir("Steam");
        string[] order = ["appinfo", "appid", "common", "name", "type", "oslist", "category", "category_2"];
        // Both versions say VAC; only the key order differs. Old keys with new data would read category_8 as "pad".
        // A 16 KB entry first, as in a real shard, so 730's data is past what the key table's read buffered.
        ShardApp[] apps = [new ShardApp(1_000_001, new string('f', 16_000)), new ShardApp(730, "Game", Category8: "1")];
        var before = ShardWith(ShardOf(730), apps, seedKeys: [.. order, "category_8", "pad"]);
        var after = ShardWith(ShardOf(730), apps, seedKeys: [.. order, "pad", "category_8"]);
        Assert.Equal(before.Length, after.Length);
        tree.Bytes(before, "Steam", "appcache", "appinfo", $"appinfo_{ShardOf(730):x2}.vdf");
        var probe = new SteamAppInfoCache.Probe();
        var rewrites = 0;
        probe.BeforePayloads = shard =>
        {
            if (rewrites++ > 0) return;
            using var write = new FileStream(shard, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            write.Write(after); // Steam rewriting the shard while RHI reads it
        };

        var (vac, _) = VacOf(root, 730, new SteamAppInfoCache(probe));

        Assert.True(rewrites > 0);
        Assert.NotEqual(SteamAppInfo.VacStatus.No, vac);
        Assert.Equal(SteamAppInfo.VacStatus.Yes, vac); // read again once the shard settled
    }

    [Fact]
    public async Task S5_TheLegacyFile_RewrittenDuringARead_IsUnknownThenReadAgain()
    {
        using var tree = new DetectionTestTree();
        var root = tree.Dir("Steam");
        var path = tree.Bytes(SteamAppClassificationTests.AppInfoV29((7, "Game", "windows")), "Steam", "appcache", "appinfo.vdf");
        var probe = new SteamAppInfoCache.Probe();
        var rewrites = 0;
        probe.BeforePayloads = _ => { if (rewrites++ == 0) File.WriteAllBytes(path, SteamAppClassificationTests.AppInfoV29((7, "Tool", "linux"))); };
        var cache = new SteamAppInfoCache(probe);

        var (first, warnings) = await DetectorDiagnostics.CollectAsync(() => Task.FromResult(cache.ReadFor(root, new HashSet<int> { 7 })));
        var second = cache.ReadFor(root, new HashSet<int> { 7 });

        Assert.Empty(first);
        Assert.Contains(warnings, w => w.Contains("changed while it was read", StringComparison.Ordinal));
        Assert.Equal("Tool", second[7].Type);
    }

    [Fact]
    public void S6_AnIndexEntryPointingAtAnotherAppsData_IsUnknown()
    {
        using var tree = new DetectionTestTree();
        var root = tree.Dir("Steam");
        var bytes = ShardWith(ShardOf(730), [new ShardApp(730, "Plain"), new ShardApp(731, "Protected", Category8: "1")]);
        // 730's index entry takes 731's offset and size.
        PatchU32(bytes, HeaderSize + 4, BitConverter.ToUInt32(bytes, HeaderSize + IndexStride + 4));
        PatchU32(bytes, HeaderSize + 8, BitConverter.ToUInt32(bytes, HeaderSize + IndexStride + 8));
        tree.Bytes(bytes, "Steam", "appcache", "appinfo", $"appinfo_{ShardOf(730):x2}.vdf");

        var (vac, warnings) = VacOf(root, 730);

        Assert.Equal(SteamAppInfo.VacStatus.Unknown, vac);
        Assert.Contains(warnings, w => w.Contains("731", StringComparison.Ordinal));
    }

    [Fact]
    public void S7_TenThousandMissingIds_AcrossEveryShard_AreQuick()
    {
        using var tree = new DetectionTestTree();
        var root = tree.Dir("Steam");
        for (var shard = 0; shard < 256; shard++) tree.Bytes(Shard(shard), "Steam", "appcache", "appinfo", $"appinfo_{shard:x2}.vdf");
        var missing = Enumerable.Range(5_000_000, 10_000).ToHashSet();
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var read = new SteamAppInfoCache().ReadFor(root, missing);

        Assert.Empty(read);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"took {clock.Elapsed}");
    }

    [Fact]
    public void C3_AnUnreadableShard_DuringTheSearch_DoesNotDropTheAppsStillToFind()
    {
        using var tree = new DetectionTestTree();
        var root = tree.Dir("Steam");
        // a sits in the last shard instead of its own; the first shard can't be opened.
        var a = Enumerable.Range(730, 10_000).First(id => ShardOf(id) is not (0x00 or 0xff));
        WriteShards(tree, ["Steam"], [new ShardApp(a, "Misplaced", Category8: "1")], forceShard: 0xff);
        var locked = tree.Bytes(Shard(0x00, new ShardApp(Enumerable.Range(1, 10_000).First(id => ShardOf(id) == 0), "Other")),
            "Steam", "appcache", "appinfo", "appinfo_00.vdf");
        File.SetUnixFileMode(locked, UnixFileMode.None);
        try
        {
            var (vac, warnings) = VacOf(root, a);

            Assert.Equal(SteamAppInfo.VacStatus.Yes, vac);
            Assert.Contains(warnings, w => w.Contains("appinfo_00.vdf", StringComparison.Ordinal));
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private static IEnumerable<string> LinuxPaths_SteamRootCandidates(string home)
        => RHI.Platform.Linux.Paths.LinuxPaths.SteamRootCandidates(home, Path.Combine(home, ".local", "share"));
}
