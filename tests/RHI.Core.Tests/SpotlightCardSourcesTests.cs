using System.Net;
using System.Text;
using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Artwork;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Spotlight;

namespace RHI.Core.Tests;

/// <summary>
/// #338 (upstream 2.9.6.10 Spotlight cards): where each card's data comes from, with fake files and fake HTTP: Time to beat
/// (upstream's database, fetched and revalidated like pcgw_data.json, matched by AppID then name), Play activity (sessions
/// recorded for games launched from RHI and Steam games seen running in /proc, stored in RHI's data folder), Screenshots (the
/// ReShade folder plus Steam's Linux folder, or the folder chosen for the game), Notes (saved as you type), Recent changes,
/// and News / About from Steam's public pages (anonymous, rate-limited).
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class SpotlightCardSourcesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-spot-cards-{Guid.NewGuid():N}");

    public SpotlightCardSourcesTests()
    {
        UiLocalizationService.Apply("en-US");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private sealed class Http(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var response = respond(request);
            response.RequestMessage ??= request;
            return Task.FromResult(response);
        }
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private const string TtbJson = """
        {"version":1,"generated":"2026-12-14","source":"IGDB","games":[
        ["Thief",480,1186,2122,10,[239160],"thief"],
        ["Prey",600,900,1500,40,[480490],"prey--1"],
        ["Prey",400,0,0,3,[],"prey"],
        ["ABZÛ",120,140,200,25,[],"abzu"],
        ["Nothing known",0,0,0,5,[],"nothing"]
        ]}
        """;

    private static HttpResponseMessage Json(string text, string? etag = null)
    {
        var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
        if (etag is not null) r.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue(etag);
        return r;
    }

    // ---- Time to beat ----------------------------------------------------------------------------------------------------

    [Fact]
    public void TimeToBeat_MatchesByAppId_ThenByName_ButNotAnotherSteamGameOfTheSameName()
    {
        var data = TimeToBeatData.Parse(new MemoryStream(Encoding.UTF8.GetBytes(TtbJson)));
        Assert.Equal(4, data.Count); // a game with no times at all is left out
        Assert.Equal("thief", data.Find("Anything", 239160)!.Slug);
        Assert.Equal("https://www.igdb.com/games/thief", data.Find("Thief", null)!.Url);
        Assert.Equal("abzu", data.Find("Abzu™", null)!.Slug); // letters and digits, no accents
        Assert.Equal("thief", data.Find("Thief - Windows", null)!.Slug); // what stores add is dropped
        // Prey (2017) is on Steam as 480490; a Prey with another AppID is a different game: no times
        Assert.Null(data.Find("Prey", 999));
        Assert.Equal("prey--1", data.Find("Prey", 480490)!.Slug);
        Assert.Equal("prey--1", data.Find("Prey", null)!.Slug); // the one more players timed
        Assert.Null(data.Find("Nothing known", null));
        Assert.Equal(("45", false), TimeToBeatService.Format(45));
        Assert.Equal(("4.5", true), TimeToBeatService.Format(270));
        Assert.Equal(("38", true), TimeToBeatService.Format(38 * 60 + 10));
    }

    [Fact]
    public async Task TimeToBeat_IsFetchedOnce_KeptOnDisk_RevalidatedWithItsETagADayLater_AndAFailureKeepsTheCopy()
    {
        var clock = new Clock(new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero));
        var mode = "ok";
        var handler = new Http(r =>
        {
            Assert.Equal("raw.githubusercontent.com", r.RequestUri!.Host);
            return mode switch
            {
                "ok" => Json(TtbJson, "\"v1\""),
                "304" => new HttpResponseMessage(HttpStatusCode.NotModified),
                _ => new HttpResponseMessage(HttpStatusCode.InternalServerError),
            };
        });
        var cache = Path.Combine(_root, "cache", "time_to_beat.json");
        var service = new TimeToBeatService(new HttpClient(handler), cache, time: clock);
        Assert.Equal(4, (await service.GetAsync(CancellationToken.None))!.Count);
        Assert.True(File.Exists(cache));
        Assert.Equal("\"v1\"", File.ReadAllText(cache + ".etag"));
        await service.GetAsync(CancellationToken.None);
        Assert.Single(handler.Requests); // within the day: not asked again

        // A restart within the day: the copy on disk, no request
        File.SetLastWriteTimeUtc(cache, clock.Now.UtcDateTime);
        var restarted = new TimeToBeatService(new HttpClient(handler), cache, time: clock);
        Assert.NotNull(await restarted.GetAsync(CancellationToken.None));
        Assert.Single(handler.Requests);

        clock.Now = clock.Now.AddHours(25);
        mode = "304";
        Assert.NotNull(await restarted.GetAsync(CancellationToken.None));
        Assert.Equal("\"v1\"", handler.Requests[^1].Headers.IfNoneMatch.Single().Tag); // revalidated, not downloaded again
        Assert.Equal(clock.Now.UtcDateTime, File.GetLastWriteTimeUtc(cache), TimeSpan.FromSeconds(1)); // a 304 counts as checked

        clock.Now = clock.Now.AddHours(25);
        mode = "fail";
        var asked = handler.Requests.Count;
        Assert.Equal(4, (await restarted.GetAsync(CancellationToken.None))!.Count); // the copy stays in use
        clock.Now = clock.Now.AddMinutes(10);
        await restarted.GetAsync(CancellationToken.None);
        Assert.Equal(asked + 1, handler.Requests.Count); // a failure is tried again after 30 minutes, not at once
        clock.Now = clock.Now.AddMinutes(25);
        await restarted.GetAsync(CancellationToken.None);
        Assert.Equal(asked + 2, handler.Requests.Count);
    }

    [Fact]
    public async Task TimeToBeat_OnlyFromItsTrustedHost_AndNotOverTheSizeCap()
    {
        var off = new TimeToBeatService(new HttpClient(new Http(_ => Json(TtbJson))), Path.Combine(_root, "a.json"), url: "https://example.com/time_to_beat.json");
        Assert.Null(await off.GetAsync(CancellationToken.None));
        Assert.False(File.Exists(Path.Combine(_root, "a.json")));

        var big = new string(' ', (int)DownloadSources.TimeToBeatData.MaxBytes + 10);
        var huge = new TimeToBeatService(new HttpClient(new Http(_ => Json("{\"games\":[]}" + big))), Path.Combine(_root, "b.json"));
        Assert.Null(await huge.GetAsync(CancellationToken.None));
        Assert.False(File.Exists(Path.Combine(_root, "b.json")));
    }

    // ---- Play activity -----------------------------------------------------------------------------------------------------

    private sealed class Probe : IGameRunningProbe
    {
        public HashSet<string> Running { get; } = [];
        public bool IsRunning(DetectedGame game) => Running.Contains(game.Name);
    }

    private static DetectedGame Game(string name, string source = "Heroic", int? steam = null) => new()
    {
        Name = name, Source = source, SteamAppId = steam, InstallPath = "/games/" + name, ExecutablePath = $"/games/{name}/{name}.exe",
    };

    [Fact]
    public void PlayActivity_OneGameAMinute_TheOneStartedLast_LaunchedGamesWatchedUntilTheyClose_SteamGamesSeenInProc()
    {
        var now = new DateTime(2026, 12, 15, 20, 0, 0, DateTimeKind.Utc);
        var path = Path.Combine(_root, "data", "play_sessions.json");
        var store = new PlaySessionStore(path, () => now);
        var probe = new Probe();
        var steamRunning = new Dictionary<int, DateTime>();
        var heroic = Game("Hades");
        var steam = Game("Thief", "Steam", 239160);
        var other = Game("Portal", "Steam", 400);
        var notInstalledFromSteam = Game("Other", "GOG", 239160); // same AppID, another store: not counted from /proc
        var recorder = new PlayActivityRecorder(store, () => [heroic, steam, other, notInstalledFromSteam], g => g.Name + "|" + g.Source,
            probe, () => steamRunning, utcNow: () => now);

        recorder.Launched(heroic);
        Assert.Empty(recorder.Tick()); // not running yet: waits for it
        now = now.AddMinutes(1);
        probe.Running.Add("Hades");
        Assert.Equal(["Hades|Heroic"], recorder.Tick());
        // A Steam game started from Steam after Hades: it was started last, so it gets the minute (one game a tick, upstream)
        steamRunning[239160] = now.AddSeconds(30);
        steamRunning[400] = now.AddMinutes(-30); // an older one, running too
        now = now.AddMinutes(1);
        Assert.Equal(["Thief|Steam"], recorder.Tick());
        // Thief started from RHI later still: RHI's launch time stands for it, and it is still the latest
        recorder.Launched(steam);
        probe.Running.Add("Thief");
        now = now.AddMinutes(1);
        Assert.Equal(["Thief|Steam"], recorder.Tick());
        probe.Running.Clear();
        steamRunning.Clear();
        now = now.AddMinutes(1);
        Assert.Empty(recorder.Tick()); // closed: no longer watched
        probe.Running.Add("Hades");
        now = now.AddMinutes(1);
        Assert.Empty(recorder.Tick()); // a later start not from RHI isn't counted (it isn't a Steam game)

        Assert.Equal(60, Assert.Single(new PlaySessionStore(path, () => now).Get("Hades|Heroic", null)).Seconds);
        Assert.Equal(120, Assert.Single(new PlaySessionStore(path).Get("Thief|Steam", 239160)).Seconds);
        Assert.Empty(new PlaySessionStore(path).Get("Portal|Steam", 400));
        Assert.StartsWith(Path.Combine(_root, "data"), store.FilePath);
        Assert.Empty(PlayActivityRecorder.ChooseOne(new Dictionary<string, DateTime>()));
    }

    [Fact]
    public void PlayActivity_ALaunchThatNeverShowsUp_IsDroppedAfterThreeMinutes()
    {
        var now = new DateTime(2026, 12, 15, 20, 0, 0, DateTimeKind.Utc);
        var store = new PlaySessionStore(Path.Combine(_root, "s.json"), () => now);
        var probe = new Probe();
        var game = Game("Slow");
        var recorder = new PlayActivityRecorder(store, () => [game], g => g.Name, probe, () => new Dictionary<int, DateTime>(), utcNow: () => now);
        recorder.Launched(game);
        now = now.AddMinutes(4);
        Assert.Empty(recorder.Tick());
        probe.Running.Add("Slow");
        Assert.Empty(recorder.Tick()); // no longer watched
    }

    [Fact]
    public void PlaySessions_ABreakStartsANewOne_MidnightCountsForBothDays_AndSteamsTotalsFillTheRest()
    {
        var list = new List<PlaySession>();
        var t = new DateTime(2026, 12, 14, 23, 50, 0, DateTimeKind.Utc);
        PlaySessionStore.Extend(list, t, TimeSpan.FromMinutes(1));
        PlaySessionStore.Extend(list, t.AddMinutes(10), TimeSpan.FromMinutes(1));
        Assert.Single(list);
        PlaySessionStore.Extend(list, t.AddMinutes(40), TimeSpan.FromMinutes(1));
        Assert.Equal(2, list.Count);

        var overMidnight = new PlaySession { Start = t, End = t.AddMinutes(20), Seconds = 1200 };
        var days = PlaySessionStore.PerDay([overMidnight], new DateOnly(2026, 12, 14), 2, TimeZoneInfo.Utc);
        Assert.Equal([600L, 600L], days);

        var data = new PlaySessionStore.Data();
        var apps = new Dictionary<int, SteamAppTimes> { [10] = new(100, t) };
        Assert.Equal(0, PlaySessionStore.SyncSteam(data, apps, t)); // the first look only remembers
        apps[10] = new SteamAppTimes(103, t.AddHours(1));
        Assert.Equal(0, PlaySessionStore.SyncSteam(data, apps, t.AddHours(2))); // under 5 minutes: launcher and loading
        apps[10] = new SteamAppTimes(160, t.AddHours(3));
        Assert.Equal(1, PlaySessionStore.SyncSteam(data, apps, t.AddHours(4)));
        Assert.True(data.Steam[10].Single().FromSteam);
        // RHI counted that time itself: Steam's entry is left out
        var own = new List<PlaySession> { new() { Start = t.AddHours(2).AddMinutes(30), End = t.AddHours(3), Seconds = 1800 } };
        Assert.Single(PlaySessionStore.Merge(own, data.Steam[10]));
        Assert.Single(PlaySessionStore.Merge([], data.Steam[10])); // played without RHI: Steam's entry counts
    }

    [Fact]
    public void SteamTotals_AreSavedOnlyWhenTheyChange()
    {
        var now = new DateTime(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc);
        var store = new PlaySessionStore(Path.Combine(_root, "totals.json"), () => now);
        var apps = new Dictionary<int, SteamAppTimes> { [10] = new(100, now) };
        store.SyncSteam(apps); // the first look: remembered
        Assert.Equal(1, store.Saves);
        for (var minute = 0; minute < 5; minute++) { now = now.AddMinutes(1); store.SyncSteam(apps); }
        Assert.Equal(1, store.Saves); // nothing changed: nothing written every minute
        apps[10] = new SteamAppTimes(102, now); // grew, under a session's worth
        store.SyncSteam(apps);
        Assert.Equal(2, store.Saves);
        apps[20] = new SteamAppTimes(5, now); // an app Steam didn't list before
        store.SyncSteam(apps);
        Assert.Equal(3, store.Saves);
    }

    [Fact]
    public void SteamTotals_AFailedSave_IsTriedAgainNextMinute_ThoughTheTotalsAreTheSame()
    {
        // S6
        var now = new DateTime(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc);
        var folder = Path.Combine(_root, "retry");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "play_sessions.json");
        var store = new PlaySessionStore(path, () => now);
        var apps = new Dictionary<int, SteamAppTimes> { [10] = new(100, now) };
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute); // the disk refuses the write
        try { store.SyncSteam(apps); }
        finally { File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        Assert.False(File.Exists(path));
        now = now.AddMinutes(1);
        store.SyncSteam(apps); // the same totals, the disk works again
        Assert.True(File.Exists(path));
        var data = System.Text.Json.JsonSerializer.Deserialize<PlaySessionStore.Data>(File.ReadAllText(path))!;
        Assert.Equal(100, data.SteamMinutes[10]);
    }

    [Fact]
    public void PlaySessions_AnUnreadableFile_IsNeverWrittenOver()
    {
        var path = Path.Combine(_root, "bad", "play_sessions.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ not json");
        var store = new PlaySessionStore(path);
        store.Add("Game", TimeSpan.FromMinutes(1));
        Assert.True(store.Save());
        Assert.Equal("{ not json", File.ReadAllText(path));
    }

    [Fact]
    public void SteamRunning_ReadsOnlyTheReapersFirstArguments_FromProc()
    {
        static byte[] Args(params string[] a) => Encoding.UTF8.GetBytes(string.Join('\0', a) + "\0");
        Assert.Equal(1174180, SteamRunningApps.AppIdOf(Args("/home/u/.local/share/Steam/ubuntu12_32/reaper", "SteamLaunch", "AppId=1174180", "--", "/x/proton")));
        Assert.Null(SteamRunningApps.AppIdOf(Args("/usr/bin/zsh", "-c", "grep 'reaper SteamLaunch AppId=1174180'"))); // text that mentions it
        Assert.Null(SteamRunningApps.AppIdOf(Args("/x/reaper", "SteamLaunch", "AppId=abc")));
        Assert.Null(SteamRunningApps.AppIdOf(Args("/usr/bin/echo", "SteamLaunch", "AppId=10"))); // only Steam's reaper
        Assert.Null(SteamRunningApps.AppIdOf(Args("/x/reaper", "Other", "AppId=10")));

        var proc = Path.Combine(_root, "proc");
        void Pid(string pid, byte[] cmdline) { Directory.CreateDirectory(Path.Combine(proc, pid)); File.WriteAllBytes(Path.Combine(proc, pid, "cmdline"), cmdline); }
        Pid("100", Args("/s/ubuntu12_32/reaper", "SteamLaunch", "AppId=250820", "--", "game"));
        Pid("101", Args("/usr/bin/bash"));
        Pid("self", Args("/s/ubuntu12_32/reaper", "SteamLaunch", "AppId=1", "--"));
        Directory.CreateDirectory(Path.Combine(proc, "102")); // gone mid-scan: no cmdline
        File.WriteAllText(Path.Combine(proc, "stat"), "cpu  1 2 3\nbtime 1765800000\nprocesses 9\n");
        // field 22 (starttime) is 12345 ticks: 123.45 s after boot; the name in brackets may hold spaces and ')'
        File.WriteAllText(Path.Combine(proc, "100", "stat"), "100 (reaper (x) y) S 1 100 100 0 -1 4194304 1 0 0 0 0 0 0 0 20 0 1 0 12345 1000 10");
        var found = SteamRunningApps.Find(proc);
        Assert.Equal([250820], found.Keys);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1765800000).UtcDateTime.AddSeconds(123.45), found[250820]);
    }

    [Fact]
    public void SteamUserData_ReadsEveryAppsPlaytimeAndLastPlayed_FromLocalconfig()
    {
        const string vdf = """
            "UserLocalConfigStore"
            {
            	"Software"
            	{
            		"Valve"
            		{
            			"Steam"
            			{
            				"apps"
            				{
            					"239160"
            					{
            						"LastPlayed"		"1765800000"
            						"Playtime"		"754"
            					}
            					"10"
            					{
            						"LaunchOptions"		"-x"
            					}
            				}
            			}
            		}
            	}
            }
            """;
        var apps = SteamUserData.ParseAppTimes(Encoding.UTF8.GetBytes(vdf));
        Assert.Single(apps);
        Assert.Equal(754, apps[239160].Minutes);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1765800000).UtcDateTime, apps[239160].LastPlayedUtc);
    }

    // ---- Screenshots ---------------------------------------------------------------------------------------------------------

    private static void Shot(string folder, string name, DateTime written)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, [0x89, 0x50, 0x4E, 0x47]);
        File.SetLastWriteTimeUtc(path, written);
    }

    [Fact]
    public void Screenshots_TheReShadeFolderAndSteamsTogether_OrOnlyTheChosenFolder_AndUseDefaultGoesBack()
    {
        var t = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
        var game = new DetectedGame { Name = "Thief", Source = "Steam", SteamAppId = 239160, InstallPath = Path.Combine(_root, "game"), ExecutablePath = Path.Combine(_root, "game", "Thief.exe") };
        var reshade = Path.Combine(_root, "game");
        var steam = Path.Combine(_root, "userdata", "1", "760", "remote", "239160", "screenshots");
        var chosen = Path.Combine(_root, "elsewhere");
        Shot(reshade, "Thief 2026-12-10 10-00-00.png", t);
        Shot(steam, "20261211_1.jpg", t.AddDays(1));
        Shot(chosen, "capture.png", t.AddDays(2));

        var both = ScreenshotLibrary.Find(game, null, perGameFolders: false, chosenFolder: null, steamFolder: steam);
        Assert.Equal(["20261211_1.jpg", "Thief 2026-12-10 10-00-00.png"], both.Shots.Select(f => f.Name));
        Assert.Equal([reshade, steam], both.AllFolders);
        Assert.False(both.Chosen);

        var store = new ScreenshotFolderStore(Path.Combine(_root, "config", "screenshot_folders.json"));
        Assert.True(store.Set("Thief|Steam", chosen));
        Assert.Equal(chosen, new ScreenshotFolderStore(Path.Combine(_root, "config", "screenshot_folders.json")).Get("thief|steam")); // saved, any case
        var picked = ScreenshotLibrary.Find(game, null, false, store.Get("Thief|Steam"), steam);
        Assert.True(picked.Chosen);
        Assert.Equal(["capture.png"], picked.Shots.Select(f => f.Name));

        Directory.Delete(chosen, true); // a chosen folder that's gone: the default folders again
        Assert.False(ScreenshotLibrary.Find(game, null, false, store.Get("Thief|Steam"), steam).Chosen);
        Assert.True(store.Set("Thief|Steam", null)); // Use default
        Assert.Null(store.Get("Thief|Steam"));
    }

    // ---- Notes -----------------------------------------------------------------------------------------------------------

    [Fact]
    public void Notes_AreSavedAsYouType_ALittleLater_OrWhenTheGameChanges_AndShowAgain()
    {
        var path = Path.Combine(_root, "data", "game_notes.json");
        var store = new GameNotesStore(path);
        var changed = new List<string>();
        store.NotesChanged += changed.Add;
        var autosave = new NotesAutosave(store);
        Assert.Equal("", autosave.Open("A"));
        autosave.Typed("Code: 1234");
        Assert.True(autosave.HasPending);
        Assert.False(File.Exists(path)); // not on every key
        Assert.True(autosave.Flush()); // the wait ran out (or the box lost focus)
        Assert.Equal("Code: 1234", new GameNotesStore(path).Get("a"));
        autosave.Typed("Code: 1234\nRoute B  \n");
        Assert.Equal("", autosave.Open("B")); // another game: the first one's notes are saved first
        Assert.Equal("Code: 1234\nRoute B", new GameNotesStore(path).Get("A"));
        Assert.Equal(["A", "A"], changed);
        Assert.Equal("Code: 1234\nRoute B", autosave.Open("A"));
        autosave.Typed("");
        Assert.True(autosave.Flush());
        Assert.Equal("", new GameNotesStore(path).Get("A")); // empty notes remove the entry

        File.WriteAllText(path, "not json");
        var broken = new NotesAutosave(new GameNotesStore(path));
        broken.Open("A");
        Assert.True(broken.Unreadable);
        broken.Typed("x"); // the box is read-only then: nothing waits to be saved over the file
        Assert.False(broken.HasPending);
        Assert.True(broken.Flush());
        Assert.Equal("not json", File.ReadAllText(path));
    }

    [Fact]
    public void Notes_ACardBuiltAgainForTheSameGame_ShowsTheNote_AndANewEmptyBoxNeverSavesOverIt()
    {
        // S1: write a note, hide Notes (or leave Spotlight), bring it back
        var path = Path.Combine(_root, "data", "game_notes.json");
        var card = new NotesCardState(new NotesAutosave(new GameNotesStore(path)));
        card.NewBox();
        Assert.Equal("", card.Show("A"));
        Assert.True(card.Typed("Safe code 1-7-4-2"));
        Assert.True(card.Autosave.Flush());
        card.NewBox(); // the card is built again: a new, empty box
        Assert.False(card.Typed("x")); // typing into a box that shows nothing yet is ignored
        Assert.Equal("Safe code 1-7-4-2", card.Show("A")); // the same game: the box is filled with its note
        Assert.Null(card.Show("A")); // already shown: nothing to do
        Assert.True(card.Autosave.Flush());
        Assert.Equal("Safe code 1-7-4-2", new GameNotesStore(path).Get("A")); // nothing was overwritten

        // Text still waiting (not saved yet) shows in the new box too
        Assert.True(card.Typed("Safe code 1-7-4-2, then left"));
        card.NewBox();
        Assert.Equal("Safe code 1-7-4-2, then left", card.Show("A"));
    }

    [Fact]
    public void Notes_ASaveThatFails_KeepsItsTextForItsOwnGame_AcrossASwitch_AndSavesItThereLater()
    {
        // S2: A's save fails, the user picks B, saving works again: A gets A's text, B is untouched
        var path = Path.Combine(_root, "data", "game_notes.json");
        var store = new GameNotesStore(path);
        Assert.True(store.Set("B", "B's note"));
        var autosave = new NotesAutosave(store);
        autosave.Open("A");
        autosave.Typed("A's new text");
        var folder = Path.GetDirectoryName(path)!;
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute); // the save fails
        try
        {
            Assert.False(autosave.Flush());
            Assert.Equal("B's note", autosave.Open("B")); // B shows its own note, not A's text
            Assert.True(autosave.HasPending); // A's text still waits, for A
            Assert.False(autosave.Flush());
        }
        finally { File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        Assert.True(autosave.Flush()); // the retry
        Assert.False(autosave.HasPending);
        var saved = new GameNotesStore(path);
        Assert.Equal("A's new text", saved.Get("A"));
        Assert.Equal("B's note", saved.Get("B"));
    }

    [Fact]
    public void Notes_AFileWithKeysThatDifferOnlyByCase_IsUnreadable_ShownAsSuch_AndNeverWrittenOver()
    {
        // S3
        var path = Path.Combine(_root, "data", "game_notes.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        const string text = "{\"A\":\"first\",\"a\":\"second\"}";
        File.WriteAllText(path, text);
        var card = new NotesCardState(new NotesAutosave(new GameNotesStore(path)));
        card.NewBox();
        Assert.Equal("", card.Show("A")); // no throw while the card is drawn
        Assert.True(card.Autosave.Unreadable); // the card shows "can't read your notes", read-only
        Assert.False(card.Typed("typed anyway"));
        Assert.False(new GameNotesStore(path).Set("A", "x"));
        Assert.Equal(text, File.ReadAllText(path));
        Assert.Throws<System.Text.Json.JsonException>(() => GameNotesStore.Parse(text));
    }

    [Fact]
    public void GameBuild_FromGogsAndXboxsOwnFiles_ByTheInstallFolderOrAbove()
    {
        // R2 (upstream ReadBuild): GOG's goggame-*.info buildId (Heroic GOG installs have it), an Xbox package's Identity Version
        var gog = Path.Combine(_root, "Heroic", "Witcher");
        Directory.CreateDirectory(Path.Combine(gog, "bin", "x64"));
        File.WriteAllText(Path.Combine(gog, "goggame-1207664643.info"), "{\"gameId\":\"1207664643\",\"buildId\":\"56892744401543839\",\"name\":\"The Witcher\"}");
        Assert.Equal("56892744401543839", GameChangeLog.ReadBuild(gog, null));
        Assert.Equal("56892744401543839", GameChangeLog.ReadBuild(Path.Combine(gog, "bin", "x64"), null)); // from a folder below
        var xbox = Path.Combine(_root, "Xbox", "Hela", "Content");
        Directory.CreateDirectory(xbox);
        File.WriteAllText(Path.Combine(_root, "Xbox", "Hela", "appxmanifest.xml"), "<Package><Identity Name=\"Hela\" Publisher=\"CN=x\" Version=\"1.2.3.0\"/></Package>");
        Assert.Equal("1.2.3.0", GameChangeLog.ReadBuild(xbox, null));
        Assert.Null(GameChangeLog.ReadBuild(Path.Combine(_root, "nothing"), null));
        Assert.Null(GameChangeLog.ParseGogBuild("not json"));
    }

    [Fact]
    public void RecentChanges_TheBackgroundScan_DatesAChangeWhenItHappens_InGamesNotOpened_FromTheSameLookAsTheShownGame()
    {
        // R3: upstream looks at every game once a minute
        var now = new DateTime(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc);
        var records = new Dictionary<string, List<LinuxDeploymentRecord>>();
        var shown = Game("Shown");
        var unopened = Game("Unopened");
        var cards = Presenter(now, () => now, records);
        cards.Records = g => records.TryGetValue(g.Name, out var r) ? r : [];
        records["Unopened"] = [new LinuxDeploymentRecord { GameKey = "x", Component = ManagedComponentKind.ReShade, Version = "6.6.2" }];
        Assert.Empty(cards.ScanAll([shown, unopened])); // the first look only remembers
        now = now.AddMinutes(1);
        records["Unopened"][0].Version = "6.7.0"; // updated by Update All, in a game nobody opened
        var changed = cards.ScanAll([shown, unopened]);
        Assert.Equal([SpotlightCardsPresenter.Key(unopened)], changed);
        var change = Assert.Single(cards.Changes.Get(SpotlightCardsPresenter.Key(unopened)));
        Assert.Equal((now, "6.6.2", "6.7.0"), (change.At, change.From, change.To)); // dated when it happened
        // The shown game's look agrees with the scan: nothing "removed" or noticed twice
        Assert.Empty(cards.Look(unopened, []));
        now = now.AddMinutes(1);
        Assert.Empty(cards.ScanAll([shown, unopened]));
    }

    [Fact]
    public async Task RecentChanges_AScanHeldBetweenLookingAndNoting_NeverWritesItsOlderLookOverTheShownGamesNewerOne()
    {
        // S5: the scan sees ReShade 6.6.2; meanwhile an install finishes and the shown game's look sees 6.7.0
        var now = new DateTime(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc);
        var records = new Dictionary<string, List<LinuxDeploymentRecord>>();
        var game = Game("A");
        var cards = Presenter(now, () => now, records);
        cards.Records = g => records.TryGetValue(g.Name, out var r) ? r.Select(x => new LinuxDeploymentRecord { GameKey = x.GameKey, Component = x.Component, Version = x.Version }).ToList() : [];
        records["A"] = [new LinuxDeploymentRecord { GameKey = "a", Component = ManagedComponentKind.ReShade, Version = "6.6.2" }];
        cards.ScanAll([game]); // remembered: 6.6.2
        now = now.AddMinutes(1);
        Task? shownLook = null;
        cards.AfterScanLooked = () =>
        {
            cards.AfterScanLooked = null;
            records["A"][0].Version = "6.7.0"; // the install completes after the scan looked
            shownLook = Task.Run(() => cards.Look(game, []));
            shownLook.Wait(TimeSpan.FromMilliseconds(500)); // without one gate it would note 6.7.0 now
        };
        await Task.Run(() => cards.ScanAll([game]));
        await shownLook!;
        var changes = cards.Changes.Get(SpotlightCardsPresenter.Key(game));
        Assert.DoesNotContain(changes, c => c.From == "6.7.0" && c.To == "6.6.2"); // no false downgrade
        Assert.Equal(("6.6.2", "6.7.0"), (Assert.Single(changes).From, changes[0].To));
    }

    private SpotlightCardsPresenter Presenter(DateTime start, Func<DateTime> now, Dictionary<string, List<LinuxDeploymentRecord>> records)
        => new(_ => null, null, new PlaySessionStore(Path.Combine(_root, "p.json"), now), _ => null, () => new Dictionary<int, SteamAppTimes>(),
            new GameChangeLog(Path.Combine(_root, "changes.json"), now), null, null, new GameNotesStore(Path.Combine(_root, "n.json")),
            new ScreenshotFolderStore(Path.Combine(_root, "s.json")), new SteamUserData(new RHI.Platform.Linux.Achievements.SteamLocalFiles([Path.Combine(_root, "nosteam")], [])));

    // ---- Recent changes ----------------------------------------------------------------------------------------------------

    [Fact]
    public void RecentChanges_NotesInstallsUpdatesAndRemovals_AComponentGoneForAMomentWaits_AndTheGamesBuild()
    {
        var now = new DateTime(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc);
        var log = new GameChangeLog(Path.Combine(_root, "data", "game_changes.json"), () => now);
        GameChangeLog.Look Look(Dictionary<string, string> managed, string? build = null)
            => new("G", managed, build is null ? new Dictionary<string, string>() : new() { [GameChangeLog.Game] = build });
        Assert.Empty(log.Update([Look(new() { ["ReShade"] = "6.6.2" }, "100")])); // the first look only remembers
        now = now.AddMinutes(1);
        Assert.Single(log.Update([Look(new() { ["ReShade"] = "6.7.0", ["RenoDX"] = "" }, "101")]));
        Assert.Empty(log.Update([Look(new() { ["RenoDX"] = "" }, "101")])); // ReShade missing once: it may be being replaced
        now = now.AddMinutes(1);
        Assert.Single(log.Update([Look(new() { ["RenoDX"] = "" })])); // still gone: removed; the build unseen is not "removed"
        var changes = new GameChangeLog(Path.Combine(_root, "data", "game_changes.json")).Get("G");
        Assert.Equal(new[] { "ReShade 6.7.0 → ", "RenoDX  → ", "ReShade 6.6.2 → 6.7.0", "Game 100 → 101" }.Order(),
            changes.Select(c => $"{c.What} {c.From} → {c.To}").Order());
        Assert.Equal("The game was updated", SpotlightCardsPresenter.ChangeText(changes.Single(c => c.What == GameChangeLog.Game)));
        Assert.Equal("Build 100 → 101", SpotlightCardsPresenter.ChangeVersions(changes.Single(c => c.What == GameChangeLog.Game)));
        Assert.Equal("ReShade changed to an older version", SpotlightCardsPresenter.ChangeText(new GameChange(now, "ReShade", "6.7.0", "6.6.2")));
        Assert.Equal("RenoDX installed", SpotlightCardsPresenter.ChangeText(new GameChange(now, "RenoDX", null, "")));
        Assert.Equal("101", GameChangeLog.ParseSteamBuild("\"AppState\"\n{\n\t\"buildid\"\t\t\"101\"\n}"));
        Assert.Null(GameChangeLog.ParseSteamBuild("\"buildid\" \"0\""));
    }

    [Fact]
    public void RecentChanges_RhisOwnHistory_AndWhatWasNoticed_ShowEachChangeOnce()
    {
        var t = new DateTime(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc);
        var history = new[]
        {
            new ComponentUpdateLogEntry { TimestampUtc = t, ComponentName = "ReShade", Action = ComponentUpdateAction.Update, FromVersion = "6.6", ToVersion = "6.7" },
            new ComponentUpdateLogEntry { TimestampUtc = t.AddHours(1), ComponentName = "RenoDX", Action = ComponentUpdateAction.Remove, FromVersion = "1" },
        };
        var noticed = new[] { new GameChange(t.AddMinutes(1), "ReShade", "6.6", "6.7"), new GameChange(t.AddHours(2), GameChangeLog.Game, "1", "2") };
        var merged = SpotlightCardsPresenter.MergeChanges(history, noticed);
        Assert.Equal([GameChangeLog.Game, "RenoDX", "ReShade"], merged.Select(c => c.What));
        Assert.Null(merged[1].To);
    }

    // ---- News / About ------------------------------------------------------------------------------------------------------

    private const string NewsJson = """
        {"appnews":{"appid":10,"newsitems":[
         {"title":"Patch 1.2","url":"https://store.steampowered.com/news/app/10/view/1","contents":"[h1]Fixes[/h1] {STEAM_CLAN_IMAGE}/123/abcdef.png Fixed &amp; improved .","date":1765800000,"tags":["patchnotes"]},
         {"title":"Elsewhere","url":"https://example.com/x","contents":"x","date":1765900000},
         {"title":"Sale","url":"https://store.steampowered.com/news/app/10/view/2","contents":"<b>50%</b> off","date":1765900000}
        ]}}
        """;

    [Fact]
    public void News_AndAbout_AreParsedFromSteamsAnswers()
    {
        var news = SteamGameInfoService.ParseNews(NewsJson);
        Assert.Equal(["Sale", "Patch 1.2"], news.Select(n => n.Title)); // newest first; links off Steam left out
        Assert.True(news[1].Update);
        Assert.Equal("Fixes Fixed & improved.", news[1].Summary);
        Assert.Equal("https://clan.akamai.steamstatic.com/images/123/abcdef.png", news[1].Image);

        const string about = """{"10":{"success":true,"data":{"short_description":"A &quot;game&quot;.","release_date":{"date":"1 Nov, 2000"},"developers":["Valve"],"publishers":["Valve"],"genres":[{"description":"Action"}],"metacritic":{"score":88,"url":"https://www.metacritic.com/game/x"},"website":"javascript:alert(1)"}}}""";
        const string reviews = """{"results":{"rollups":[{"recommendations_up":90,"recommendations_down":10},{"recommendations_up":10,"recommendations_down":0}]}}""";
        var a = SteamGameInfoService.ParseAbout(about, reviews)!;
        Assert.Equal("A \"game\".", a.Description);
        Assert.Equal((88, 100, 110), (a.Metacritic!.Value, a.Positive, a.Reviews));
        Assert.Null(a.Website); // only web links
        Assert.Equal("Very positive", SpotlightCardsPresenter.ReviewWords(a.Positive, a.Reviews));
        Assert.Equal("Few", SteamGameInfoService.ReviewWordKey(5, 5));
        Assert.Equal("Overwhelming", SteamGameInfoService.ReviewWordKey(960, 1000));
        Assert.Null(SteamGameInfoService.ParseAbout("""{"10":{"success":false}}""", null));
        Assert.Equal(10, SteamGameInfoService.MatchSearch("""{"items":[{"type":"app","name":"Half-Life™","id":10}]}""", "Half Life"));
        Assert.Equal("brazilian", SteamGameInfoService.SteamLanguage("pt-BR"));
    }

    [Fact]
    public async Task News_IsCachedAnHour_FoundByNameWhenNeeded_SendsNoUserData_AndWaitsAfterTooManyRequests()
    {
        var now = new DateTime(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc);
        var tooMany = false;
        var handler = new Http(r =>
        {
            if (tooMany) return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            return r.RequestUri!.Host == "store.steampowered.com"
                ? Json("""{"items":[{"type":"app","name":"Some Game","id":10}]}""")
                : Json(NewsJson);
        });
        var info = new SteamGameInfoService(new HttpClient(handler), Path.Combine(_root, "steam_info"), () => now);
        Assert.Equal(10, await info.FindAppIdAsync("Some Game - Windows", null, CancellationToken.None));
        Assert.Equal(10, await info.FindAppIdAsync("Some Game - Windows", null, CancellationToken.None)); // remembered
        Assert.Single(handler.Requests);
        Assert.Contains("term=Some%20Game", handler.Requests[0].RequestUri!.Query); // the title, nothing else about the user
        Assert.Equal(2, (await info.GetNewsAsync(10, CancellationToken.None))!.Count);
        await info.GetNewsAsync(10, CancellationToken.None);
        Assert.Equal(2, handler.Requests.Count); // within the hour: the copy
        Assert.All(handler.Requests, r =>
        {
            Assert.Null(r.Headers.Authorization);
            Assert.False(r.Headers.Contains("Cookie"));
            Assert.True(r.RequestUri!.Host is "store.steampowered.com" or "api.steampowered.com");
        });

        now = now.AddHours(2);
        tooMany = true;
        Assert.Equal(2, (await info.GetNewsAsync(10, CancellationToken.None))!.Count); // Steam said no: the older copy
        Assert.True(info.Waiting);
        var asked = handler.Requests.Count;
        Assert.Null(await info.FindAppIdAsync("Never Asked", null, CancellationToken.None));
        Assert.Equal(asked, handler.Requests.Count); // nothing is asked for 5 minutes
        now = now.AddMinutes(6);
        Assert.False(info.Waiting);
    }
}
