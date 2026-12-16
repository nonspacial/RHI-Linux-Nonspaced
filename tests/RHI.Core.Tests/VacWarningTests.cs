using System.Text;
using RHI.Core.Models;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Detection;

namespace RHI.Core.Tests;

/// <summary>
/// #353 (upstream 2.9.6.6 <c>SteamAppInfoReader</c> + <c>ConfirmVacAsync</c>): Steam games Valve Anti-Cheat protects are
/// read offline from Steam's appinfo.vdf (<c>common/category/category_8</c>), and installing into one asks first —
/// Continue / Cancel / "Don't show this again for this game" — until that box is ticked with Continue.
/// </summary>
public sealed class VacWarningTests
{
    // A v29 appinfo.vdf (key names in a string table at the end) with each app's category_8 as Steam writes it ("1").
    private static byte[] AppInfo(params (int AppId, object? Category8)[] apps)
    {
        var strings = new List<string> { "appinfo", "common", "type", "category", "category_8", "category_2" };
        using var body = new MemoryStream();
        using var w = new BinaryWriter(body, Encoding.UTF8);
        foreach (var (appId, vac) in apps)
        {
            using var entry = new MemoryStream();
            using var e = new BinaryWriter(entry, Encoding.UTF8);
            void Str(string s) { e.Write(Encoding.UTF8.GetBytes(s)); e.Write((byte)0); }
            e.Write((byte)0); e.Write(strings.IndexOf("appinfo"));
            e.Write((byte)0); e.Write(strings.IndexOf("common"));
            e.Write((byte)1); e.Write(strings.IndexOf("type")); Str("Game");
            e.Write((byte)0); e.Write(strings.IndexOf("category"));
            e.Write((byte)1); e.Write(strings.IndexOf("category_2")); Str("1"); // another store category
            switch (vac)
            {
                case string text: e.Write((byte)1); e.Write(strings.IndexOf("category_8")); Str(text); break;
                case int number: e.Write((byte)2); e.Write(strings.IndexOf("category_8")); e.Write(number); break;
            }
            e.Write((byte)8); e.Write((byte)8); e.Write((byte)8); e.Write((byte)8);
            e.Flush();
            // info state … change number, then (format 40+) the SHA-1 of the binary KeyValues, as Steam writes it (#386
            // checks it), then the KeyValues (SteamAppClassificationTests.AppInfoV29).
            var kv = entry.ToArray();
            byte[] full = [.. new byte[4 + 4 + 8 + 20 + 4], .. System.Security.Cryptography.SHA1.HashData(kv), .. kv];
            w.Write((uint)appId);
            w.Write((uint)full.Length);
            w.Write(full);
        }
        w.Write(0u);
        w.Flush();
        using var file = new MemoryStream();
        using var f = new BinaryWriter(file, Encoding.UTF8);
        f.Write(0x07564429u);
        f.Write(1u);
        f.Write(4L + 4 + 8 + body.Length);
        f.Write(body.ToArray());
        f.Write((uint)strings.Count);
        foreach (var s in strings) { f.Write(Encoding.UTF8.GetBytes(s)); f.Write((byte)0); }
        f.Flush();
        return file.ToArray();
    }

    [Fact]
    public void AppInfo_Category8_MarksValveAntiCheatGames()
    {
        using var tree = new DetectionTestTree();
        var path = tree.Bytes(AppInfo((730, "1"), (440, 1), (570, null), (620, "0")), "appinfo.vdf");

        var read = SteamAppInfo.Read(path, new HashSet<int> { 730, 440, 570, 620 });

        Assert.True(read[730].IsVac);  // Steam's string "1"
        Assert.True(read[440].IsVac);  // an int, as upstream also accepts
        Assert.False(read[570].IsVac); // no category 8
        Assert.False(read[620].IsVac);
        Assert.Equal("Game", read[730].Type);
    }

    // #353 × #386: Yes and No from Steam's cache; an app the cache can't answer for is Unknown while a cache is there.
    [Theory]
    [InlineData(false)] // the single appcache/appinfo.vdf of older clients
    [InlineData(true)]  // the appcache/appinfo/appinfo_XX.vdf shards of current ones (one present is enough)
    public void SteamScan_ReadsTheVacStatus_FromTheCache(bool shards)
    {
        using var steam = new SteamAppClassificationTests.SteamFixture();
        steam.App(730, "VAC Game", "VacGame");
        steam.App(570, "Plain Game", "PlainGame");
        steam.App(999, "Unlisted Game", "UnlistedGame");
        if (shards)
        {
            steam.Tree.Bytes(AppInfo((730, "1"), (570, null)), "Steam", "appcache", "appinfo.vdf");
            steam.Tree.Bytes([0, 0, 0, 0], "Steam", "appcache", "appinfo", "appinfo_00.vdf"); // a shard RHI can't read
            Assert.True(SteamAppInfoCache.Present(steam.Root));
        }
        else steam.Tree.Bytes(AppInfo((730, "1"), (570, null)), "Steam", "appcache", "appinfo.vdf");

        var games = steam.Detect().ToDictionary(g => g.SteamAppId!.Value);

        Assert.Equal(GameVacStatus.Yes, games[730].Vac);
        if (!shards) Assert.Equal(GameVacStatus.No, games[570].Vac); // (the shards, newer, are read first and answer nothing)
        Assert.Equal(GameVacStatus.Unknown, games[999].Vac); // the cache is there but has no entry for it
    }

    [Fact]
    public void SteamScan_WithNoAppCacheAtAll_ReadsNothing()
    {
        using var steam = new SteamAppClassificationTests.SteamFixture();
        steam.App(730, "VAC Game", "VacGame");
        steam.Tree.Dir("Steam", "appcache", "appinfo"); // the folder alone, no shard: still no cache

        Assert.False(SteamAppInfoCache.Present(steam.Root));
        Assert.Equal(GameVacStatus.NotRead, Assert.Single(steam.Detect()).Vac);
    }

    [Theory]
    [InlineData(GameVacStatus.Yes, GameVacStatus.No, GameVacStatus.Yes)]
    [InlineData(GameVacStatus.No, GameVacStatus.Unknown, GameVacStatus.Unknown)]
    [InlineData(GameVacStatus.NotRead, GameVacStatus.No, GameVacStatus.No)]
    [InlineData(GameVacStatus.Unknown, GameVacStatus.Yes, GameVacStatus.Yes)]
    public void TwoLibraryEntries_KeepTheOneThatWarnsMore(GameVacStatus a, GameVacStatus b, GameVacStatus merged)
    {
        Assert.Equal(merged, a.Merge(b));
        Assert.Equal(merged, b.Merge(a));
    }

    private static DetectedGame Game(string name, GameVacStatus vac = GameVacStatus.Yes) => new()
    {
        Name = name, InstallPath = "/nonexistent/" + name, Source = "Steam", SteamAppId = Math.Abs(name.GetHashCode()) % 100000 + 1, Vac = vac,
    };

    // The four cases: Yes asks "uses VAC"; Unknown (a cache that can't tell) asks "may use VAC" with the same choices and
    // the same per-game box; No and NotRead (no cache at all, as upstream) ask nothing.
    [Fact]
    public async Task TheVacQuestion_ForEachStatus()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var asked = new List<DismissibleNotice>();
        fx.Vm.ConfirmDismissibleAsync = notice => { asked.Add(notice); return Task.FromResult(new DismissibleNoticeAnswer(false, false)); };

        Assert.False(await fx.Vm.InstallNotices.ConfirmBeforeInstallAsync(Game("Known", GameVacStatus.Yes), ManagedComponentKind.ReShade, "ReShade"));
        Assert.Equal("Known uses Valve Anti-Cheat (VAC).", asked[^1].Paragraphs[0]);

        var maybe = Game("Unreadable", GameVacStatus.Unknown);
        Assert.False(await fx.Vm.InstallNotices.ConfirmBeforeInstallAsync(maybe, ManagedComponentKind.ReShade, "ReShade"));
        var notice = asked[^1];
        Assert.Equal(InstallNoticePresenter.VacKey(maybe), notice.Key);
        Assert.Equal("Valve Anti-Cheat (VAC)", notice.Title);
        Assert.StartsWith("RHI couldn't read whether Unreadable uses Valve Anti-Cheat (VAC)", notice.Paragraphs[0]);
        Assert.Equal(asked[0].Paragraphs[1], notice.Paragraphs[1]); // the same warning
        Assert.Equal("Don't show this again for this game", notice.DontShowText);
        Assert.Equal(asked[0].AcceptText, notice.AcceptText);
        Assert.Equal(2, asked.Count);

        Assert.True(await fx.Vm.InstallNotices.ConfirmBeforeInstallAsync(Game("Not VAC", GameVacStatus.No), ManagedComponentKind.ReShade, "ReShade"));
        Assert.True(await fx.Vm.InstallNotices.ConfirmBeforeInstallAsync(Game("No cache", GameVacStatus.NotRead), ManagedComponentKind.ReShade, "ReShade"));
        Assert.Equal(2, asked.Count);
    }

    [Fact]
    public async Task InstallingIntoAVacGame_AsksEachTime_UntilDontShowIsTickedWithContinue_PerGame()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var asked = new List<DismissibleNotice>();
        var answer = new DismissibleNoticeAnswer(false, true); // Cancel with the box ticked: not remembered (upstream)
        fx.Vm.ConfirmDismissibleAsync = notice => { asked.Add(notice); return Task.FromResult(answer); };
        var cs = Game("Counter-Strike 2");
        var other = Game("Team Fortress 2");

        Assert.False(await fx.Vm.InstallNotices.ConfirmBeforeInstallAsync(cs, ManagedComponentKind.ReShade, "ReShade"));
        var notice = Assert.Single(asked);
        Assert.Equal(InstallNoticePresenter.VacKey(cs), notice.Key);
        Assert.Equal("Valve Anti-Cheat (VAC)", notice.Title);
        Assert.Equal("Counter-Strike 2 uses Valve Anti-Cheat (VAC).", notice.Paragraphs[0]);
        Assert.Equal("Don't show this again for this game", notice.DontShowText);

        answer = new DismissibleNoticeAnswer(true, false); // Continue: goes on, asked again next time
        Assert.True(await fx.Vm.InstallNotices.ConfirmBeforeInstallAsync(cs, ManagedComponentKind.RenoDX, "RenoDX"));
        answer = new DismissibleNoticeAnswer(true, true); // Continue with the box ticked: never again for this game
        Assert.True(await fx.Vm.InstallNotices.ConfirmBeforeInstallAsync(cs, ManagedComponentKind.RenoDX, "RenoDX"));
        Assert.Equal(3, asked.Count);

        Assert.True(await fx.Vm.InstallNotices.ConfirmBeforeInstallAsync(cs, ManagedComponentKind.ReLimiter, "ReLimiter"));
        Assert.Equal(3, asked.Count);
        Assert.True(fx.Vm.InstallNotices.IsDismissed(InstallNoticePresenter.VacKey(cs)));

        answer = new DismissibleNoticeAnswer(false, false);
        Assert.False(await fx.Vm.InstallNotices.ConfirmBeforeInstallAsync(other, ManagedComponentKind.ReShade, "ReShade")); // another game still asks
        Assert.Equal(4, asked.Count);
        Assert.True(await fx.Vm.InstallNotices.ConfirmBeforeInstallAsync(Game("No VAC", vac: GameVacStatus.No), ManagedComponentKind.ReShade, "ReShade"));
        Assert.Equal(4, asked.Count);
    }
}
