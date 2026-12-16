using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Launch;
using RHI.Platform.Linux.Launch.LauncherOptions;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// w15/library (#343, upstream 2.9.6.5 / 2.9.6.6 / 2.9.6.10): the sort button's orders (A-Z, Last played, Platform), the
/// Last played headings, Steam's LastPlayed from localconfig.vdf with RHI's own launches, the search by installed component
/// (also in a saved custom filter), and the "star" fix (Starfield no longer hidden while typing "star").
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class LibrarySortAndSearchTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-sort-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private static DetectedGame G(string name, string source = "Steam") => new() { Name = name, Source = source };

    // ── "star" (upstream 760df288) ───────────────────────────────────────────

    [Theory]
    [InlineData("Starfield", "star")]
    [InlineData("Star Wars Outlaws", "star")]
    [InlineData("Lone Starfarer", "star")]
    [InlineData("Half-Life 2", "halfli")]
    [InlineData("Resident Evil 4", "evil res")]
    public void WordStartMatches(string name, string query) => Assert.True(GameSearch.NameMatchesWordStarts(name, query));

    [Theory]
    [InlineData("PC Building Simulator", "sifu")]
    [InlineData("Kickstarter Tycoon", "star")] // the middle of a word
    [InlineData("Starfield", "star wars")]
    public void NearMissesArentWordStartMatches(string name, string query) => Assert.False(GameSearch.NameMatchesWordStarts(name, query));

    [Fact]
    public void TypingStar_KeepsStarfield_BesideStarWars_AndDropsTheMiddleOfAWord()
    {
        var games = new[] { G("Starfield"), G("Star Wars Outlaws"), G("Kickstarter Tycoon"), G("Elden Ring") };
        var shown = GameLibraryFilter.Filter(games, GameLibraryFilterMode.AllGames, "star", null).Select(g => g.Name).ToArray();
        Assert.Equal(["Star Wars Outlaws", "Starfield"], shown); // both start with "star" (same rank, A to Z); Kickstarter only has it inside a word
    }

    // ── installed components (upstream 51597fce) ─────────────────────────────

    [Fact]
    public void SearchByInstalledComponent_FindsTheGamesThatHaveIt_WholeWordsOnly_AndInACustomFilter()
    {
        var cyberpunk = G("Cyberpunk 2077");
        var elden = G("Elden Ring");
        var tags = new Dictionary<DetectedGame, IReadOnlyList<string>>
        {
            [cyberpunk] = InstalledComponentTags.ForAll([ManagedComponentKind.OptiScaler, ManagedComponentKind.ReShade]),
            [elden] = InstalledComponentTags.ForAll([ManagedComponentKind.ReLimiter]),
        };
        var options = new GameListOptions(InstalledTags: g => tags.GetValueOrDefault(g, []));
        var games = new[] { cyberpunk, elden };
        string[] Shown(string? search, string? custom = null)
            => GameLibraryFilter.Filter(games, GameLibraryFilterMode.AllGames, search, null, custom, null, options).Select(g => g.Name).ToArray();

        Assert.Equal(["Cyberpunk 2077"], Shown("OptiScaler"));
        Assert.Equal(["Elden Ring"], Shown("relimiter"));
        Assert.Empty(Shown("opti")); // a tag matches whole words, like the store and engine tags
        Assert.Equal(["Cyberpunk 2077"], Shown(null, custom: "ReShade")); // saved as a custom filter
        Assert.Empty(GameLibraryFilter.Filter(games, GameLibraryFilterMode.AllGames, "OptiScaler", null)); // without the tags: not found
    }

    [Fact]
    public void ComponentTags_CoverUpstreamsWords()
    {
        Assert.Contains("Display Commander", InstalledComponentTags.For(ManagedComponentKind.DisplayCommander));
        Assert.Contains("DLSS 5", InstalledComponentTags.For(ManagedComponentKind.Dlss5Tool));
        Assert.Contains("DXVK", InstalledComponentTags.For(ManagedComponentKind.DxvkHdr));
        Assert.Contains("ASI Loader", InstalledComponentTags.For(ManagedComponentKind.UltimateAsiLoader));
        Assert.Empty(InstalledComponentTags.For(ManagedComponentKind.ReShadeAddonManager));
    }

    // ── orders (upstream GameSortTests) ──────────────────────────────────────

    private static DetectedGame[] Cards() => [G("Alpha", "Steam"), G("Bravo", "Heroic/Epic"), G("Charlie", ""), G("Delta", "Heroic/Epic")];

    private static string[] Sorted(GameSortOrder order, Func<DetectedGame, DateTime?>? played = null, string? search = null)
        => GameLibraryFilter.Filter(Cards(), GameLibraryFilterMode.AllGames, search, null, options: new GameListOptions(Sort: order, LastPlayed: played))
            .Select(g => g.Name).ToArray();

    [Fact]
    public void Name_IsAToZ() => Assert.Equal(["Alpha", "Bravo", "Charlie", "Delta"], Sorted(GameSortOrder.Name));

    [Fact]
    public void LastPlayed_NewestFirst_NeverPlayedAfter_AToZ()
    {
        var times = new Dictionary<string, DateTime> { ["Delta"] = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), ["Bravo"] = new(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc) };
        Assert.Equal(["Bravo", "Delta", "Alpha", "Charlie"], Sorted(GameSortOrder.LastPlayed, g => times.TryGetValue(g.Name, out var t) ? t : null));
    }

    [Fact]
    public void Platform_StoreAToZ_NoStoreLast()
        => Assert.Equal(["Bravo", "Delta", "Alpha", "Charlie"], Sorted(GameSortOrder.Platform));

    [Fact]
    public void ASearch_KeepsBestMatchFirst_WhateverTheOrder()
        => Assert.Equal(["Delta"], Sorted(GameSortOrder.Platform, search: "delta"));

    [Fact]
    public void Cycle_IsAToZ_LastPlayed_Platform_AndBack()
    {
        Assert.Equal(GameSortOrder.LastPlayed, GameSort.Next(GameSortOrder.Name));
        Assert.Equal(GameSortOrder.Platform, GameSort.Next(GameSortOrder.LastPlayed));
        Assert.Equal(GameSortOrder.Name, GameSort.Next(GameSortOrder.Platform));
        Assert.Equal(GameSortOrder.Name, GameSort.Parse("nonsense"));
        Assert.Equal(GameSortOrder.LastPlayed, GameSort.Parse("lastplayed"));
    }

    // ── headings (upstream LastPlayedGroupsTests) ────────────────────────────

    [Fact]
    public void Groups_TodayWeekMonthEarlierNever()
    {
        var now = new DateTime(2026, 12, 15, 12, 0, 0, DateTimeKind.Local);
        DateTime Ago(int days) => now.AddDays(-days).ToUniversalTime();
        Assert.Equal(LastPlayedGroup.Today, GameSort.GroupFor(Ago(0), now));
        Assert.Equal(LastPlayedGroup.Week, GameSort.GroupFor(Ago(1), now));
        Assert.Equal(LastPlayedGroup.Week, GameSort.GroupFor(Ago(6), now));
        Assert.Equal(LastPlayedGroup.Month, GameSort.GroupFor(Ago(7), now));
        Assert.Equal(LastPlayedGroup.Month, GameSort.GroupFor(Ago(29), now));
        Assert.Equal(LastPlayedGroup.Earlier, GameSort.GroupFor(Ago(30), now));
        Assert.Equal(LastPlayedGroup.Never, GameSort.GroupFor(null, now));
    }

    [Fact]
    public void Headings_OnTheFirstGameOfEachGroup_OnlyInLastPlayedOrder_AndNotWhileSearching()
    {
        var library = new LibraryViewModel();
        var today = G("Today Game");
        var week = G("Week Game");
        var never1 = G("Never A");
        var never2 = G("Never B");
        library.SetGames([never2, today, never1, week]);
        var played = new Dictionary<DetectedGame, DateTime> { [today] = DateTime.UtcNow, [week] = DateTime.UtcNow.AddDays(-3) };
        var options = new GameListOptions(Sort: GameSortOrder.LastPlayed, LastPlayed: g => played.TryGetValue(g, out var t) ? t : null);

        library.ApplyFilter(GameLibraryFilterMode.AllGames, null, null, options: options);
        Assert.True(library.SortedByLastPlayed);
        Assert.Equal(["Today Game", "Week Game", "Never A", "Never B"], library.Games.Select(r => r.Name));
        Assert.Equal(["Played today", "Played this week", "Never played", null], library.Games.Select(r => r.GroupHeading));
        Assert.All(library.Games, r => Assert.True(r.ShowsHeadingSlot));

        library.ApplyFilter(GameLibraryFilterMode.AllGames, "never", null, options: options);
        Assert.False(library.SortedByLastPlayed);
        Assert.All(library.Games, r => Assert.Null(r.GroupHeading));

        library.ApplyFilter(GameLibraryFilterMode.AllGames, null, null, options: options with { Sort = GameSortOrder.Name });
        Assert.All(library.Games, r => Assert.False(r.ShowsHeadingSlot));
    }

    // ── Steam's LastPlayed and RHI's own record ──────────────────────────────

    private const string LocalConfig =
        "\"UserLocalConfigStore\"\n{\n\t\"Software\"\n\t{\n\t\t\"Valve\"\n\t\t{\n\t\t\t\"Steam\"\n\t\t\t{\n" +
        "\t\t\t\t\"apps\"\n\t\t\t\t{\n" +
        "\t\t\t\t\t\"440\"\n\t\t\t\t\t{\n\t\t\t\t\t\t\"LastPlayed\"\t\t\"1700000000\"\n\t\t\t\t\t\t\"Playtime\"\t\t\"120\"\n" +
        "\t\t\t\t\t\t\"cloud\"\n\t\t\t\t\t\t{\n\t\t\t\t\t\t\t\"LastPlayed\"\t\t\"5\"\n\t\t\t\t\t\t}\n\t\t\t\t\t}\n" +
        "\t\t\t\t\t\"570\"\n\t\t\t\t\t{\n\t\t\t\t\t\t\"Playtime\"\t\t\"3\"\n\t\t\t\t\t}\n" +
        "\t\t\t\t\t\"730\"\n\t\t\t\t\t{\n\t\t\t\t\t\t\"LastPlayed\"\t\t\"1710000000\"\n\t\t\t\t\t}\n" +
        "\t\t\t\t}\n\t\t\t\t\"LastPlayed\"\t\t\"999\"\n\t\t\t}\n\t\t}\n\t}\n}\n";

    [Fact]
    public void SteamLastPlayed_ReadsOnlyEachAppsOwnValue()
    {
        var map = SteamLocalConfig.ReadAllLastPlayed(System.Text.Encoding.UTF8.GetBytes(LocalConfig));
        Assert.Equal(2, map.Count);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000).UtcDateTime, map[440]); // not the nested "cloud" one
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1710000000).UtcDateTime, map[730]);
        Assert.False(map.ContainsKey(570));
        Assert.Empty(SteamLocalConfig.ReadAllLastPlayed("\"UserLocalConfigStore\" { }"u8.ToArray()));
    }

    [Fact]
    public void LastPlayed_IsTheNewestOfSteamAndRhi_ForSteamGamesOnly()
    {
        var steam = Path.Combine(_root, "steam");
        Directory.CreateDirectory(Path.Combine(steam, "userdata", "123", "config"));
        File.WriteAllText(Path.Combine(steam, "userdata", "123", "config", "localconfig.vdf"), LocalConfig);
        var service = new GameLastPlayed(() => [steam], Path.Combine(_root, "state", "last-played.json"));
        var tf2 = new DetectedGame { Name = "Team Fortress 2", Source = "Steam", SteamAppId = 440, InstallPath = "/games/tf2" };
        var cs = new DetectedGame { Name = "Counter-Strike", Source = "Steam", SteamAppId = 730, InstallPath = "/games/cs" };
        var wine = new DetectedGame { Name = "Wine 440", Source = "Wine", SteamAppId = 440, InstallPath = "/games/wine440" };
        service.Refresh();

        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000).UtcDateTime, service.Get(tf2));
        Assert.Null(service.Get(wine)); // Steam's time is a Steam game's only

        var launched = new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc);
        service.RecordPlayed(tf2, launched); // a launch from RHI
        service.RecordPlayed(wine, launched);
        Assert.Equal(launched, service.Get(tf2)); // newer than Steam's
        Assert.Equal(launched, service.Get(wine));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1710000000).UtcDateTime, service.Get(cs)); // Steam's is newer than none

        var again = new GameLastPlayed(() => [steam], Path.Combine(_root, "state", "last-played.json"));
        again.Refresh();
        Assert.Equal(launched, again.Get(wine)); // RHI's record is saved
    }

    // ── the shell ────────────────────────────────────────────────────────────

    [Fact]
    public async Task SortButton_CyclesTheOrders_SavesIt_AndALaunchFromRhiCountsAsPlayed()
    {
        var games = new List<DetectedGame>
        {
            new() { Name = "Alpha", Source = "Steam", SteamAppId = 1, InstallPath = Directory.CreateDirectory(Path.Combine(_root, "g", "a")).FullName },
            new() { Name = "Bravo", Source = "Lutris", InstallPath = Directory.CreateDirectory(Path.Combine(_root, "g", "b")).FullName },
            new() { Name = "Charlie", Source = "Heroic/GOG", HeroicAppName = "c", InstallPath = Directory.CreateDirectory(Path.Combine(_root, "g", "c")).FullName },
        };
        using var fx = await ViewModelFixture.StartAsync(games);
        fx.Vm.LastPlayed = new GameLastPlayed(() => [], Path.Combine(_root, "state", "last-played.json"));
        Assert.Equal("A-Z", fx.Vm.GameSortText);
        Assert.Equal("Game order: A-Z. Click for Last played.", fx.Vm.GameSortTip);

        await fx.Vm.CycleGameSortCommand.ExecuteAsync(null);
        Assert.Equal(GameSortOrder.LastPlayed, fx.Vm.GameSortOrder);
        Assert.Equal("LastPlayed", fx.Settings.Load().GameSortOrder);
        fx.Vm.LastPlayed.RecordPlayed(fx.Vm.AllLibraryGames.Single(g => g.Name == "Charlie"));
        await fx.Vm.RefreshLastPlayedAsync(force: true);
        Assert.Equal(["Charlie", "Alpha", "Bravo"], fx.Vm.Games.Select(r => r.Name));
        Assert.True(fx.Vm.SortedByLastPlayed);
        Assert.Equal("Played today", fx.Vm.Games[0].GroupHeading);

        await fx.Vm.CycleGameSortCommand.ExecuteAsync(null);
        Assert.Equal(["Charlie", "Bravo", "Alpha"], fx.Vm.Games.Select(r => r.Name)); // Heroic/GOG, Lutris, Steam
        await fx.Vm.CycleGameSortCommand.ExecuteAsync(null);
        Assert.Equal(["Alpha", "Bravo", "Charlie"], fx.Vm.Games.Select(r => r.Name));
    }

    [Fact]
    public async Task Search_FindsAnInstalledComponent_FromTheLedger()
    {
        var games = new List<DetectedGame>
        {
            new() { Name = "Cyberpunk 2077", Source = "Steam", SteamAppId = 1091500, InstallPath = Directory.CreateDirectory(Path.Combine(_root, "g", "cp")).FullName },
            new() { Name = "Elden Ring", Source = "Steam", SteamAppId = 1245620, InstallPath = Directory.CreateDirectory(Path.Combine(_root, "g", "er")).FullName },
        };
        using var fx = await ViewModelFixture.StartAsync(games);
        var cyberpunk = fx.Vm.AllLibraryGames.Single(g => g.Name == "Cyberpunk 2077");
        fx.Records.Upsert(new RHI.Platform.Linux.Deployment.LinuxDeploymentRecord
        {
            GameKey = RHI.Platform.Linux.Deployment.LinuxDeploymentRecordStore.GameKey(cyberpunk), GameName = cyberpunk.Name,
            Component = ManagedComponentKind.OptiScaler, BinaryDirectory = cyberpunk.InstallPath!,
        });
        ((IPanelHost)fx.Vm).ForgetFilterFacts(cyberpunk); // an install ends by forgetting the game's facts (here: written straight to the ledger)
        fx.Vm.SearchText = "OptiScaler";
        await fx.Vm.SearchApplied;
        Assert.Equal(["Cyberpunk 2077"], fx.Vm.Games.Select(r => r.Name));
    }
}
