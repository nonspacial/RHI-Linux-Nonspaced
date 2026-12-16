using System.Net;
using System.Security.Cryptography;
using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Hdr;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

// #359: which ReLimiter each game gets (Automatic, v3, v4, a picked release) and relimiter.ini across v3 ↔ v4.
public sealed partial class GitHubReShadeAddonDeploymentServiceTests
{
    private const string V3Tag = "v3.3.5";
    private const string V4Tag = "v4.1.15";

    private sealed record ReLimiterV4Fixture(LinuxManagedComponentService Service, DetectedGame Game, LinuxDeploymentRecordStore Records,
        UserIniTemplates Templates, NeuralAddonVersionPreferenceStore Pins, HttpClient Http, GitHubReShadeAddonDeploymentService Addon)
    {
        public bool Nvidia { get; set; }
        /// <summary>Requests the fake GitHub answered, by URL ending (rl-335, rl-4115: the two payloads).</summary>
        public System.Collections.Concurrent.ConcurrentDictionary<string, int> Requests { get; init; } = new();
        public string Ini => Path.Combine(Game.BinaryDirectory!, "relimiter.ini");
    }

    private ReLimiterV4Fixture V4Fixture(string name, bool listAvailable = true)
    {
        var game = CreateGame();
        WriteFakeReShade(Path.Combine(game.BinaryDirectory!, "dxgi.dll"));
        var v3 = MakePePayload(150 * 1024);
        var v4 = MakePePayload(160 * 1024);
        string Digest(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        var v3Json = ReleaseJson(V3Tag, "relimiter.addon64", "https://github.com/rhi-tests/rl-335", Digest(v3));
        var v4Json = ReleaseJson(V4Tag, "relimiter.addon64", "https://github.com/rhi-tests/rl-4115", Digest(v4));
        var requests = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        var http = new HttpClient(new FakeHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            requests.AddOrUpdate(url[(url.LastIndexOf('/') + 1)..], 1, (_, n) => n + 1);
            if (url.EndsWith("/tags/" + V3Tag, StringComparison.Ordinal)) return JsonResponse(v3Json);
            if (url.EndsWith("/tags/" + V4Tag, StringComparison.Ordinal) || url.EndsWith("/releases/latest", StringComparison.Ordinal)) return JsonResponse(v4Json);
            if (url.EndsWith("rl-335", StringComparison.Ordinal)) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(v3) };
            if (url.EndsWith("rl-4115", StringComparison.Ordinal)) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(v4) };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        var records = new LinuxDeploymentRecordStore(Path.Combine(_root, name + "-records.json"));
        var templates = new UserIniTemplates(Path.Combine(_root, name + "-inis"));
        Directory.CreateDirectory(templates.Directory);
        File.WriteAllText(templates.PathOf(UserIniTemplate.ReLimiter),
            "[FrameLimiter]\nosd_toggle_key=F10\nadaptive_smoothing=true\npacing_preference=latency\nosd_scale=1.5\n");
        var settings = new LinuxAppSettings { ReLimiterTargetFps = 138, ReLimiterPacingPreference = "smooth" };
        var relimiter = NewReLimiter(http, records);
        relimiter.IniTemplates = templates;
        relimiter.AuxiliaryContent = (template, version) => ReLimiterIniSeed.Bytes(template, version, settings);
        relimiter.ResetAuxiliaryOnMajorChange = true;
        var pins = new NeuralAddonVersionPreferenceStore(Path.Combine(_root, name + "-pins.json"));
        var service = new LinuxManagedComponentService(
            records: records, reshade: null!, addonManager: null!, renodx: null!, renodxUpgrade: null!, optiscaler: null!,
            relimiter: relimiter, displayCommander: null!, mfgAdaUnlock: null!, dlssg2030: null!, dlssEnablerStandalone: null!,
            rtx40Mfg: null!, dlss5Feeder: null!, dlss5Bridge: null!, d3dCompilerTools: null!, ultimateAsiLoader: null!,
            shortFuse: null!, dofFix: null!, reFramework: null!, lumaFramework: null!, lumaPolicy: null!, neuralVersionPins: pins);
        var fixture = new ReLimiterV4Fixture(service, game, records, templates, pins, http, relimiter) { Requests = requests };
        service.NvidiaGpu = () => fixture.Nvidia ? new NvidiaGpuFacts(true, false, "NVIDIA GeForce RTX 4080") : NvidiaGpuFacts.None;
        service.ReLimiterReleaseSource = _ => listAvailable
            ? Task.FromResult<IReadOnlyList<GitHubReleaseAssets>>(
            [
                new(V4Tag, false, ["relimiter.addon32", "relimiter.addon64"]),
                new("v4.0.0", false, ["relimiter.addon32", "relimiter.addon64"]),
                new(V3Tag, false, ["relimiter.addon32", "relimiter.addon64"]),
                new("v3.3.0", false, ["relimiter.addon64"])
            ])
            : throw new HttpRequestException("offline");
        return fixture;
    }

    [Fact]
    public async Task ReLimiter_WithoutAnNvidiaCard_StaysOnTheLastV3_WithTheTemplateSeededForV3()
    {
        var f = V4Fixture("rl-v3");
        using var _ = f.Http;

        Assert.Equal((V3Tag, (string?)null), await f.Service.ReLimiterInstallTagAsync(f.Game));
        var result = await f.Service.SwitchReLimiterVersionAsync(f.Game);

        Assert.True(result.Success, result.Message);
        Assert.Equal("3.3.5", f.Records.Find(f.Game, ManagedComponentKind.ReLimiter)!.Version);
        // The template's own OSD key stays; v4's pacing_preference is left out of a v3 game; Settings' cap is added.
        Assert.Equal("[FrameLimiter]\nosd_toggle_key=F10\nadaptive_smoothing=true\nosd_scale=1.5\ntarget_fps=138\n", File.ReadAllText(f.Ini));
        var check = await f.Service.CheckManagedUpdateAsync(f.Game, ManagedComponentKind.ReLimiter, []);
        Assert.False(check.UpdateAvailable, check.Message); // held on the last v3: no update while v4 is newest
    }

    [Fact]
    public async Task ReLimiter_OnAnNvidiaCard_MovesToV4_KeepingTheV3IniAsABackup()
    {
        var f = V4Fixture("rl-move");
        using var _ = f.Http;
        Assert.True((await f.Service.SwitchReLimiterVersionAsync(f.Game)).Success);
        File.WriteAllText(f.Ini, "[FrameLimiter]\nmine=1\nadaptive_smoothing=false\n");

        f.Nvidia = true;
        var check = await f.Service.CheckManagedUpdateAsync(f.Game, ManagedComponentKind.ReLimiter, []);
        Assert.True(check.UpdateAvailable, check.Message);
        var updated = await f.Service.UpdateManagedAsync(f.Game, ManagedComponentKind.ReLimiter, []);

        Assert.True(updated.Success, updated.Message);
        Assert.Equal("4.1.15", f.Records.Find(f.Game, ManagedComponentKind.ReLimiter)!.Version);
        Assert.Equal("[FrameLimiter]\nmine=1\nadaptive_smoothing=false\n",
            File.ReadAllText(Path.Combine(f.Game.BinaryDirectory!, "relimiter.ini.v3-backup")));
        // v4: v3's adaptive_smoothing goes, the template's pacing is replaced by Settings' Smoother, the cap is added.
        Assert.Equal("[FrameLimiter]\nosd_toggle_key=F10\npacing_preference=smooth\nosd_scale=1.5\ntarget_fps=138\n", File.ReadAllText(f.Ini));

        // A later v4 update keeps the game's file as it is.
        File.WriteAllText(f.Ini, "[FrameLimiter]\nmine=2\n");
        Assert.True((await f.Service.SwitchReLimiterVersionAsync(f.Game)).Success);
        Assert.Equal("[FrameLimiter]\nmine=2\n", File.ReadAllText(f.Ini));
    }

    // r1 S1: every switch keeps its own backup; the user's first edits are never overwritten by a later switch.
    [Fact]
    public async Task ReLimiter_RepeatedSwitches_NeverOverwriteAnEarlierBackup()
    {
        var f = V4Fixture("rl-repeat");
        using var _ = f.Http;
        Assert.True((await f.Service.SwitchReLimiterVersionAsync(f.Game)).Success); // v3
        var storage = Directory.CreateDirectory(Path.Combine(f.Game.BinaryDirectory!, "_storage_")).FullName;
        File.WriteAllText(f.Ini, "[FrameLimiter]\nmine=the original v3 edits\n");
        File.WriteAllText(Path.Combine(storage, "relimiter.ini"), "[FrameLimiter]\nstorage=original\n");

        foreach (var nvidia in new[] { true, false, true }) // v3 → v4 → v3 → v4
        {
            f.Nvidia = nvidia;
            var switched = await f.Service.SwitchReLimiterVersionAsync(f.Game);
            Assert.True(switched.Success, switched.Message);
            File.AppendAllText(f.Ini, "later=" + nvidia + "\n");
        }

        string[] Backups(string dir) => Directory.GetFiles(dir, "relimiter.ini.v*-backup*").Select(File.ReadAllText).ToArray();
        Assert.Contains("[FrameLimiter]\nmine=the original v3 edits\n", Backups(f.Game.BinaryDirectory!));
        Assert.Equal(3, Backups(f.Game.BinaryDirectory!).Length);
        Assert.Contains("[FrameLimiter]\nstorage=original\n", Backups(storage));
        Assert.Equal(3, Backups(storage).Length);
    }

    private static string[] BackupsIn(string dir)
        => Directory.GetFiles(dir, "relimiter.ini.v*-backup*").Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!;

    // r2 S5: another window took the backup name between the pick and the write; this switch then fails and rolls back.
    // The other window's backup is never this operation's to remove.
    [Fact]
    public async Task ReLimiter_SwitchRollingBack_AfterABackupNameCollision_LeavesTheOtherBackupAlone()
    {
        var f = V4Fixture("rl-collide");
        using var _ = f.Http;
        Assert.True((await f.Service.SwitchReLimiterVersionAsync(f.Game)).Success); // v3
        File.WriteAllText(f.Ini, "[FrameLimiter]\nmine=v3\n");
        var theirs = Path.Combine(f.Game.BinaryDirectory!, "relimiter.ini.v3-backup");
        var picked = new List<string>();
        f.Addon.BeforeBackupWriteForTesting = path =>
        {
            picked.Add(path);
            if (picked.Count == 1) File.WriteAllText(path, "the other window's backup\n"); // wins the name
            else throw new IOException("disk full"); // the next write fails: the switch rolls back
            return Task.CompletedTask;
        };

        f.Nvidia = true;
        var switched = await f.Service.SwitchReLimiterVersionAsync(f.Game);

        Assert.False(switched.Success, switched.Message);
        Assert.True(File.Exists(theirs));
        Assert.Equal("the other window's backup\n", File.ReadAllText(theirs));
        Assert.Equal("[FrameLimiter]\nmine=v3\n", File.ReadAllText(f.Ini));
        Assert.Equal(["relimiter.ini.v3-backup"], BackupsIn(f.Game.BinaryDirectory!));
        Assert.Equal("3.3.5", f.Records.Find(f.Game, ManagedComponentKind.ReLimiter)!.Version);
    }

    // r2 S5: a switch that fails after writing its own backup takes that backup away again (and only that).
    [Fact]
    public async Task ReLimiter_SwitchRollingBack_RemovesOnlyTheBackupItWrote()
    {
        var f = V4Fixture("rl-own-backup");
        using var _ = f.Http;
        Assert.True((await f.Service.SwitchReLimiterVersionAsync(f.Game)).Success); // v3
        File.WriteAllText(f.Ini, "[FrameLimiter]\nmine=v3\n");
        var storage = Directory.CreateDirectory(Path.Combine(f.Game.BinaryDirectory!, "_storage_")).FullName;
        File.WriteAllText(Path.Combine(storage, "relimiter.ini"), "[FrameLimiter]\nstorage=v3\n");
        var calls = 0;
        f.Addon.BeforeBackupWriteForTesting = _ => ++calls == 2 ? throw new IOException("disk full") : Task.CompletedTask;

        f.Nvidia = true;
        var switched = await f.Service.SwitchReLimiterVersionAsync(f.Game);

        Assert.False(switched.Success, switched.Message);
        Assert.Empty(BackupsIn(f.Game.BinaryDirectory!));
        Assert.Empty(BackupsIn(storage));
        Assert.Equal("[FrameLimiter]\nmine=v3\n", File.ReadAllText(f.Ini));
        Assert.Equal("[FrameLimiter]\nstorage=v3\n", File.ReadAllText(Path.Combine(storage, "relimiter.ini")));
    }

    // r2 S5: one switch per game at a time, across windows: a second one while the first runs is refused, nothing changed.
    [Fact]
    public async Task ReLimiter_SecondSwitchWhileOneRuns_IsRefused_AndChangesNothing()
    {
        var f = V4Fixture("rl-busy");
        using var _ = f.Http;
        Assert.True((await f.Service.SwitchReLimiterVersionAsync(f.Game)).Success); // v3
        File.WriteAllText(f.Ini, "[FrameLimiter]\nmine=v3\n");
        ComponentOperationResult? second = null;
        f.Addon.BeforeBackupWriteForTesting = async _ =>
        {
            f.Addon.BeforeBackupWriteForTesting = null;
            second = await f.Service.SwitchReLimiterVersionAsync(f.Game); // the other window, mid-switch
        };

        f.Nvidia = true;
        var first = await f.Service.SwitchReLimiterVersionAsync(f.Game);

        Assert.True(first.Success, first.Message);
        Assert.NotNull(second);
        Assert.False(second!.Success);
        Assert.Equal(GitHubReShadeAddonDeploymentService.SwitchBusyMessage, second.Message);
        Assert.Equal(["relimiter.ini.v3-backup"], BackupsIn(f.Game.BinaryDirectory!));
        Assert.Equal("[FrameLimiter]\nmine=v3\n", File.ReadAllText(Path.Combine(f.Game.BinaryDirectory!, "relimiter.ini.v3-backup")));
        Assert.Equal("4.1.15", f.Records.Find(f.Game, ManagedComponentKind.ReLimiter)!.Version);
    }

    // r2 S5: the hold is a real flock shared by every process using these records: another process holding it refuses the
    // switch before anything is read or written.
    [Fact]
    public async Task ReLimiter_Switch_WhileAnotherProcessHoldsTheGame_IsRefused()
    {
        var f = V4Fixture("rl-busy-process");
        using var _ = f.Http;
        Assert.True((await f.Service.SwitchReLimiterVersionAsync(f.Game)).Success); // v3
        var lockPath = f.Records.GameLockPath(f.Game, "relimiter-install");
        using var other = DeploymentRecordStoreConcurrencyTests.HoldLock(lockPath, "10");
        try
        {
            f.Nvidia = true;
            var switched = await f.Service.SwitchReLimiterVersionAsync(f.Game);

            Assert.False(switched.Success);
            Assert.Equal(GitHubReShadeAddonDeploymentService.SwitchBusyMessage, switched.Message);
            Assert.Empty(BackupsIn(f.Game.BinaryDirectory!));
            Assert.Equal("3.3.5", f.Records.Find(f.Game, ManagedComponentKind.ReLimiter)!.Version);
        }
        finally
        {
            other.Kill(entireProcessTree: true); // flock(1)'s sleep holds the lock too
            await other.WaitForExitAsync();
        }
        // The kernel drops the flock once sleep has gone, which can come after flock(1) is reaped.
        for (var i = 0; i < 500; i++)
        {
            try { using (new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) break; }
            catch (IOException) { await Task.Delay(20); }
        }
        var later = await f.Service.SwitchReLimiterVersionAsync(f.Game); // free again once it is gone
        Assert.True(later.Success, later.Message);
        Assert.Equal("4.1.15", f.Records.Find(f.Game, ManagedComponentKind.ReLimiter)!.Version);
    }

    // r3 S7: the game is held only once the payload is in: a second window switching the same game while this one
    // downloads goes ahead, and this one then plans from the record that window wrote (v4 already: no second reset).
    [Fact]
    public async Task ReLimiter_SecondWindowSwitching_WhileTheFirstDownloads_GoesAhead_AndTheFirstReplans()
    {
        var f = V4Fixture("rl-download-race");
        using var _ = f.Http;
        Assert.True((await f.Service.SwitchReLimiterVersionAsync(f.Game)).Success); // v3
        File.WriteAllText(f.Ini, "[FrameLimiter]\nmine=v3\n");
        ComponentOperationResult? second = null;
        f.Addon.AfterDownloadForTesting = async () =>
        {
            f.Addon.AfterDownloadForTesting = null;
            second = await f.Service.SwitchReLimiterVersionAsync(f.Game); // the other window, while this one downloads
            File.WriteAllText(f.Ini, "[FrameLimiter]\nmine=v4 edits\n"); // edited after that switch
        };

        f.Nvidia = true;
        var first = await f.Service.SwitchReLimiterVersionAsync(f.Game);

        Assert.NotNull(second);
        Assert.True(second!.Success, second.Message);
        Assert.True(first.Success, first.Message);
        Assert.Equal(["relimiter.ini.v3-backup"], BackupsIn(f.Game.BinaryDirectory!)); // one switch, one backup
        Assert.Equal("[FrameLimiter]\nmine=v3\n", File.ReadAllText(Path.Combine(f.Game.BinaryDirectory!, "relimiter.ini.v3-backup")));
        Assert.Equal("[FrameLimiter]\nmine=v4 edits\n", File.ReadAllText(f.Ini)); // v4 → v4 keeps the game's file
        Assert.Equal("4.1.15", f.Records.Find(f.Game, ManagedComponentKind.ReLimiter)!.Version);
    }

    // r3 S7: the file guards run again under the hold: the add-on changed outside RHI while this window downloaded is
    // refused before anything changes, and the payload stays in the cache for the next try.
    [Fact]
    public async Task ReLimiter_AddOnChangedWhileDownloading_IsRefusedUnderTheHold_AndThePayloadStaysCached()
    {
        var f = V4Fixture("rl-download-guard");
        using var _ = f.Http;
        Assert.True((await f.Service.SwitchReLimiterVersionAsync(f.Game)).Success); // v3
        File.WriteAllText(f.Ini, "[FrameLimiter]\nmine=v3\n");
        var addon = Directory.GetFiles(f.Game.BinaryDirectory!, "relimiter.addon*").Single();
        var original = File.ReadAllBytes(addon);
        f.Addon.AfterDownloadForTesting = () =>
        {
            File.WriteAllBytes(addon, [.. original, 0x00]); // another tool rewrote it meanwhile
            return Task.CompletedTask;
        };

        f.Nvidia = true;
        var refused = await f.Service.SwitchReLimiterVersionAsync(f.Game);

        Assert.False(refused.Success);
        Assert.StartsWith("Managed ReLimiter file was modified outside RHI and will not be replaced", refused.Message);
        Assert.Empty(BackupsIn(f.Game.BinaryDirectory!));
        Assert.Equal("[FrameLimiter]\nmine=v3\n", File.ReadAllText(f.Ini));
        Assert.Equal("3.3.5", f.Records.Find(f.Game, ManagedComponentKind.ReLimiter)!.Version);

        f.Addon.AfterDownloadForTesting = null;
        File.WriteAllBytes(addon, original);
        var later = await f.Service.SwitchReLimiterVersionAsync(f.Game);
        Assert.True(later.Success, later.Message);
        Assert.Equal(1, f.Requests.GetValueOrDefault("rl-4115")); // downloaded once: the refused try's payload was kept
    }

    // r3 S7: the backup-name check runs again under the hold (the names may fill while this window downloads).
    [Fact]
    public async Task ReLimiter_BackupNamesFillingWhileDownloading_IsRefusedUnderTheHold()
    {
        var f = V4Fixture("rl-download-names");
        using var _ = f.Http;
        Assert.True((await f.Service.SwitchReLimiterVersionAsync(f.Game)).Success); // v3
        File.WriteAllText(f.Ini, "[FrameLimiter]\nmine=v3\n");
        var dir = f.Game.BinaryDirectory!;
        f.Addon.AfterDownloadForTesting = () =>
        {
            foreach (var name in ReLimiterV4Rules.BackupCandidates(dir, 3)) File.WriteAllText(name, "old\n");
            return Task.CompletedTask;
        };

        f.Nvidia = true;
        var refused = await f.Service.SwitchReLimiterVersionAsync(f.Game);

        Assert.False(refused.Success);
        Assert.Equal(GitHubReShadeAddonDeploymentService.BackupNamesUsedUpMessage, refused.Message);
        Assert.Equal("[FrameLimiter]\nmine=v3\n", File.ReadAllText(f.Ini));
        Assert.Equal("3.3.5", f.Records.Find(f.Game, ManagedComponentKind.ReLimiter)!.Version);
    }

    // r4 S8: the bytes placed are the bytes this install verified: a cache file another window replaced between the
    // download and the hold (the asset republished under the same name) is refused, and the game is left as it was.
    [Fact]
    public async Task ReLimiter_CachedPayloadReplacedBeforeTheHold_IsRefused_AndTheGameIsUnchanged()
    {
        var f = V4Fixture("rl-payload-swap");
        using var _ = f.Http;
        Assert.True((await f.Service.SwitchReLimiterVersionAsync(f.Game)).Success); // v3
        File.WriteAllText(f.Ini, "[FrameLimiter]\nmine=v3\n");
        var addon = Directory.GetFiles(f.Game.BinaryDirectory!, "relimiter.addon*").Single();
        var v3Bytes = File.ReadAllBytes(addon);
        f.Addon.AfterDownloadForTesting = () =>
        {
            var cached = Directory.GetFiles(Path.Combine(CacheDir, "relimiter"), "4.1.15-*").Single(p => !p.EndsWith(".json", StringComparison.Ordinal) && !p.Contains(".stamp", StringComparison.Ordinal));
            File.WriteAllBytes(cached, MakePePayload(170 * 1024)); // the other window's download of a republished asset
            return Task.CompletedTask;
        };

        f.Nvidia = true;
        var switched = await f.Service.SwitchReLimiterVersionAsync(f.Game);

        Assert.False(switched.Success);
        Assert.Equal(GitHubReShadeAddonDeploymentService.PayloadChangedMessage, switched.Message);
        Assert.Equal(v3Bytes, File.ReadAllBytes(addon));
        Assert.Equal("[FrameLimiter]\nmine=v3\n", File.ReadAllText(f.Ini));
        Assert.Empty(BackupsIn(f.Game.BinaryDirectory!));
        Assert.Equal("3.3.5", f.Records.Find(f.Game, ManagedComponentKind.ReLimiter)!.Version);
    }

    // #322 (platform-rest) catalogue: the per-game holds' folder sits beside the install records (RHI's data folder, built
    // from the ledger's path, which the source scan can't see) and a backup leaves it out, with its reason.
    [Fact]
    public void GameLocks_AreAClassifiedStore_ThatABackupLeavesOut()
    {
        var folder = Path.GetDirectoryName(new LinuxDeploymentRecordStore().GameLockPath(CreateGame(), "relimiter-install"))!;
        Assert.Equal(Path.Combine(LinuxPaths.RhiData, "game-locks"), folder);
        Assert.True(RHI.Platform.Linux.Backup.BackupStores.IsClassified("data/game-locks"));
        Assert.False(string.IsNullOrWhiteSpace(RHI.Platform.Linux.Backup.BackupStores.Excluded["data/game-locks"]));
        Assert.Null(RHI.Platform.Linux.Backup.BackupStores.StoreOf("rhi/data/game-locks/relimiter-install-0123.lock"));
    }

    // r2 S5: the backup name search is bounded; when every name is taken the switch is refused before anything changes.
    [Fact]
    public async Task ReLimiter_Switch_WithEveryBackupNameTaken_IsRefused_BeforeAnyFileChanges()
    {
        var f = V4Fixture("rl-names-used");
        using var _ = f.Http;
        Assert.True((await f.Service.SwitchReLimiterVersionAsync(f.Game)).Success); // v3
        File.WriteAllText(f.Ini, "[FrameLimiter]\nmine=v3\n");
        var dir = f.Game.BinaryDirectory!;
        File.WriteAllText(Path.Combine(dir, "relimiter.ini.v3-backup"), "old\n");
        for (var n = 2; n <= ReLimiterV4Rules.MaxBackupNames; n++) File.WriteAllText(Path.Combine(dir, $"relimiter.ini.v3-backup-{n}"), "old\n");
        var addon = Directory.GetFiles(dir, "relimiter.addon*").Single();
        var addonBytes = File.ReadAllBytes(addon);

        f.Nvidia = true;
        var switched = await f.Service.SwitchReLimiterVersionAsync(f.Game);

        Assert.False(switched.Success);
        Assert.Equal(GitHubReShadeAddonDeploymentService.BackupNamesUsedUpMessage, switched.Message);
        Assert.Equal(ReLimiterV4Rules.MaxBackupNames, BackupsIn(dir).Length);
        Assert.Equal("[FrameLimiter]\nmine=v3\n", File.ReadAllText(f.Ini));
        Assert.Equal(addonBytes, File.ReadAllBytes(addon));
        Assert.Equal("3.3.5", f.Records.Find(f.Game, ManagedComponentKind.ReLimiter)!.Version);
    }

    // r1 S2: RE Framework's _storage_ copy is backed up and reset even when the ini beside the add-on is gone.
    [Fact]
    public async Task ReLimiter_MajorSwitch_ResetsTheStorageIni_WhenTheIniBesideTheAddOnIsMissing()
    {
        var f = V4Fixture("rl-storage");
        using var _ = f.Http;
        Assert.True((await f.Service.SwitchReLimiterVersionAsync(f.Game)).Success); // v3
        File.Delete(f.Ini);
        var storage = Directory.CreateDirectory(Path.Combine(f.Game.BinaryDirectory!, "_storage_")).FullName;
        File.WriteAllText(Path.Combine(storage, "relimiter.ini"), "[FrameLimiter]\nadaptive_smoothing=true\n");

        f.Nvidia = true;
        Assert.True((await f.Service.SwitchReLimiterVersionAsync(f.Game)).Success); // v4

        Assert.Equal("[FrameLimiter]\nadaptive_smoothing=true\n", File.ReadAllText(Path.Combine(storage, "relimiter.ini.v3-backup")));
        Assert.DoesNotContain("adaptive_smoothing", File.ReadAllText(Path.Combine(storage, "relimiter.ini")));
        Assert.Contains("pacing_preference=smooth", File.ReadAllText(Path.Combine(storage, "relimiter.ini")));
        Assert.Contains("pacing_preference=smooth", File.ReadAllText(f.Ini)); // the fresh ini beside the add-on
        Assert.False(File.Exists(Path.Combine(f.Game.BinaryDirectory!, "relimiter.ini.v3-backup")));
    }

    // r1 S1: a _storage_ folder that is a link leading out of the game is never written through.
    [Fact]
    public async Task ReLimiter_MajorSwitch_LeavesALinkedStorageFolderAlone()
    {
        var f = V4Fixture("rl-storage-link");
        using var _ = f.Http;
        Assert.True((await f.Service.SwitchReLimiterVersionAsync(f.Game)).Success); // v3
        var outside = Directory.CreateDirectory(Path.Combine(_root, "rl-outside-storage")).FullName;
        File.WriteAllText(Path.Combine(outside, "relimiter.ini"), "[FrameLimiter]\nelsewhere=1\n");
        Directory.CreateSymbolicLink(Path.Combine(f.Game.BinaryDirectory!, "_storage_"), outside);

        f.Nvidia = true;
        Assert.True((await f.Service.SwitchReLimiterVersionAsync(f.Game)).Success);

        Assert.Equal(["relimiter.ini"], Directory.GetFiles(outside).Select(Path.GetFileName));
        Assert.Equal("[FrameLimiter]\nelsewhere=1\n", File.ReadAllText(Path.Combine(outside, "relimiter.ini")));
    }

    // r1 R3 (upstream CopyUlIni(path, major)): Deploy relimiter.ini writes the template without the other version's keys,
    // for the version installed in that game.
    [Theory]
    [InlineData("3.3.5", "[FrameLimiter]\nosd_toggle_key=F10\nadaptive_smoothing=true\nosd_scale=1.5\n")]
    [InlineData("4.1.15", "[FrameLimiter]\nosd_toggle_key=F10\npacing_preference=latency\nosd_scale=1.5\n")]
    public async Task DeployReLimiterIni_IsTheTemplateForTheInstalledMajor(string version, string expected)
    {
        var f = V4Fixture("rl-deploy-" + version);
        using var _ = f.Http;
        f.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(f.Game), GameName = f.Game.Name, Component = ManagedComponentKind.ReLimiter,
            BinaryDirectory = f.Game.BinaryDirectory!, Version = version
        });
        var ini = new UserIniService(f.Templates, f.Records, _ => null);

        var result = await ini.DeployAddonIniAsync(f.Game, ManagedComponentKind.ReLimiter);

        Assert.True(result.Success, result.Message);
        Assert.Equal(expected, File.ReadAllText(f.Ini));
        Assert.Equal(UserIniService.AddonIniState.Template, ini.InspectAddonIni(f.Game, ManagedComponentKind.ReLimiter));
    }

    [Fact]
    public async Task ReLimiter_Choices_PickTheRelease_AndAPinIsNeverOfferedAnUpdate()
    {
        var f = V4Fixture("rl-choice");
        using var _ = f.Http;
        f.Nvidia = true;
        Assert.Equal(((string?)null, (string?)null), await f.Service.ReLimiterInstallTagAsync(f.Game)); // Automatic on NVIDIA: the latest

        f.Service.SetReLimiterVersion(f.Game, "3", null);
        Assert.Equal((V3Tag, (string?)null), await f.Service.ReLimiterInstallTagAsync(f.Game));
        Assert.False(await f.Service.ReLimiterInstallWillBeV4Async(f.Game));

        f.Nvidia = false;
        f.Service.SetReLimiterVersion(f.Game, "4", null); // v4 can't beat the block without an NVIDIA card
        Assert.Equal((V3Tag, (string?)null), await f.Service.ReLimiterInstallTagAsync(f.Game));

        f.Service.SetReLimiterVersion(f.Game, null, "v4.0.0");
        Assert.Null(f.Service.GetReLimiterMajorChoice(f.Game));
        Assert.Equal(("v4.0.0", (string?)null), await f.Service.ReLimiterInstallTagAsync(f.Game));
        Assert.True(await f.Service.ReLimiterInstallWillBeV4Async(f.Game));

        f.Service.SetReLimiterVersion(f.Game, null, V3Tag);
        Assert.True((await f.Service.SwitchReLimiterVersionAsync(f.Game)).Success);
        f.Nvidia = true;
        var check = await f.Service.CheckManagedUpdateAsync(f.Game, ManagedComponentKind.ReLimiter, []);
        Assert.False(check.UpdateAvailable);
        Assert.StartsWith(LinuxManagedComponentService.ReLimiterPinnedPrefix, check.Message);
    }

    [Fact]
    public async Task ReLimiter_NeedingV3_WithoutTheReleaseList_IsRefused_BeforeAnyFileChanges()
    {
        var f = V4Fixture("rl-offline", listAvailable: false);
        using var _ = f.Http;

        var result = await f.Service.SwitchReLimiterVersionAsync(f.Game);

        Assert.False(result.Success);
        Assert.Equal(LinuxManagedComponentService.ReLimiterV3NotFoundMessage, result.Message);
        Assert.Null(f.Records.Find(f.Game, ManagedComponentKind.ReLimiter));
        Assert.False(File.Exists(f.Ini));
        f.Nvidia = true; // v4 is the latest release: no list needed
        Assert.Equal(((string?)null, (string?)null), await f.Service.ReLimiterInstallTagAsync(f.Game));
    }

    [Fact]
    public void ReLimiterVerdict_ReadsTheGame_AsRhiKnowsIt()
    {
        var f = V4Fixture("rl-verdict");
        using var _ = f.Http;
        f.Nvidia = true;
        f.Game.GraphicsApi = GraphicsApi.DirectX11;
        Assert.Equal([ReLimiterV4Note.BuiltForDx12, ReLimiterV4Note.PickV3IfBad], f.Service.ReLimiterV4VerdictFor(f.Game).Notes);
        f.Game.UserGraphicsApiOverride = GraphicsApi.Vulkan;
        Assert.Contains(ReLimiterV4Note.UntestedVulkan, f.Service.ReLimiterV4VerdictFor(f.Game).Notes);

        f.Game.UserGraphicsApiOverride = null;
        f.Game.GraphicsApi = GraphicsApi.Unknown;
        Assert.Equal(ReLimiterDx12.Unknown, LinuxManagedComponentService.ReLimiterDx12For(f.Game, null));
        File.WriteAllText(Path.Combine(f.Game.BinaryDirectory!, "ReShade.log"),
            "Redirecting D3D12CreateDevice(pAdapter = 0) ...\nRunning on NVIDIA GeForce RTX 4080.\n");
        Assert.Empty(f.Service.ReLimiterV4VerdictFor(f.Game).Notes);
    }
}
