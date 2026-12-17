using System.IO.Compression;
using System.Net;
using System.Text;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Platform.Linux.Backup;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// Council r2 (blockers 1 and 3): what a restore brings into RHI's Custom folder reaches no game until the restore review
/// approves those exact bytes. Custom Addons as well as custom DLLs (the Addon Manager's background update, its apply), no
/// install records from a backup (addon-manager.json), and a second restore that fails never frees the first one's bytes.
/// Real files, real restores, the real updaters.
/// </summary>
public sealed class RestoredProgramHoldTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-restored-hold-").FullName;
    private readonly RhiFolders _folders;

    public RestoredProgramHoldTests()
    {
        _folders = new RhiFolders(Dir("rhi/config"), Dir("rhi/data"), Dir("rhi/state"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Dir(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    private string Backup(string name)
    {
        var zip = Path.Combine(_root, name + ".rhibackup");
        BackupArchive.Write(zip, new BackupManifest { RhiVersion = "2.9.6.10", CreatedUtc = DateTime.UtcNow }, _folders, new Dictionary<int, string>());
        return zip;
    }

    private sealed class NeverRunning : IGameRunningProbe
    {
        public bool IsRunning(DetectedGame game) => false;
    }

    // ── Blocker 1, path A: Custom Addons ───────────────────────────────────────

    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(request.RequestUri!.AbsoluteUri == ReShadeAddonManagerService.AddonsIniUrl
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[01]\nPackageName=Generic\nDownloadUrl64=https://example.test/x.addon64\n", Encoding.UTF8) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private sealed record AddonSetup(ReShadeAddonManagerService Manager, LinuxManagedComponentService Managed, LinuxDeploymentRecordStore Records, DetectedGame Game)
    {
        public string Placed => Path.Combine(Game.BinaryDirectory!, "Mine.addon64");
    }

    private AddonSetup AddonFixture()
    {
        var game = Dir("games/addon");
        File.WriteAllText(Path.Combine(game, "dxgi.dll"), "ReShade by crosire");
        PeArchitectureDetectorTests.WritePe(Path.Combine(game, "Game.exe"), 0x8664, 64 * 1024);
        var http = new HttpClient(new Offline());
        var manifest = new UpstreamRhiManifestService(http, "https://manifest.test/manifest.json", null, Path.Combine(_root, "manifest-cache.json"));
        var records = new LinuxDeploymentRecordStore(Path.Combine(_folders.Data, "deployments.json"));
        var manager = new ReShadeAddonManagerService(http, manifest, Path.Combine(_root, "addon-cache"), Path.Combine(_folders.Data, "Custom", "Addons"),
            Path.Combine(_folders.Config, "addon-manager.json"), records) { Restored = RestoredCustomDlls.ForFolders(_folders) };
        var managed = new LinuxManagedComponentService(records, reshade: null!, addonManager: manager, renodx: null!, renodxUpgrade: null!,
            optiscaler: null!, relimiter: null!, displayCommander: null!, mfgAdaUnlock: null!, dlssg2030: null!,
            dlssEnablerStandalone: null!, rtx40Mfg: null!, dlss5Feeder: null!, dlss5Bridge: null!, d3dCompilerTools: null!,
            ultimateAsiLoader: null!, shortFuse: null!, dofFix: null!, reFramework: null!, lumaFramework: null!, lumaPolicy: null!);
        return new(manager, managed, records, new DetectedGame
        {
            Name = "Addon Game", Source = "Steam", SteamAppId = 4243, InstallPath = game, BinaryDirectory = game,
            ExecutablePath = Path.Combine(game, "Game.exe"), Runner = "Proton",
        });
    }

    private string CustomAddon => Path.Combine(_folders.Data, "Custom", "Addons", "Mine.addon64");
    private static byte[] AddonBytes(byte marker) => CacheForeignFileRejectionTests.Pe(0x8664, 4096, marker);

    [Fact]
    public async Task ARestoredCustomAddon_ReachesNoGame_InTheBackgroundUpdateOrAnApply_UntilTheReviewApprovesIt()
    {
        var s = AddonFixture();
        Directory.CreateDirectory(Path.GetDirectoryName(CustomAddon)!);
        File.WriteAllBytes(CustomAddon, AddonBytes(51)); // the backup's (another PC's) copy
        var zip = Backup("other-pc");
        File.WriteAllBytes(CustomAddon, AddonBytes(50)); // this PC's own copy, in the game
        Assert.True((await s.Manager.ApplySelectionAsync(s.Game, ["custom-Mine"])).Success);
        var mine = FileHash.Sha256Hex(s.Placed);

        Assert.True(new RhiRestore(_folders).Apply(zip).Restored);
        Assert.Equal(AddonBytes(51), File.ReadAllBytes(CustomAddon));

        // The start's background pass, before the review; then Don't restore, then the next start
        var update = new LinuxUpdateAllService(s.Records, s.Managed, new NeverRunning());
        await update.RunAsync([s.Game], _ => [], LinuxUpdateRunMode.Background);
        Assert.Equal(mine, FileHash.Sha256Hex(s.Placed));
        new RhiRestore(_folders).ClearPlan();
        await update.RunAsync([s.Game], _ => [], LinuxUpdateRunMode.Background);
        Assert.Equal(mine, FileHash.Sha256Hex(s.Placed));
        var check = await s.Manager.CheckUpdateAsync(s.Game);
        Assert.False(check.UpdateAvailable, check.Message);
        Assert.Equal(ReShadeAddonManagerService.RestoreReviewHolder, check.HeldBy);
        // Update All's own update and an apply nobody approved (the global set's, say) refuse before writing, and say how to
        // approve it (council r2, Opus F1: the user's own pick in the add-on list, after a confirmation, is RestoredAddonPickTests)
        var refused = await s.Manager.UpdateAsync(s.Game);
        Assert.False(refused.Success);
        Assert.StartsWith(ReShadeAddonManagerService.RestoredHeldPrefix, refused.Message);
        Assert.Contains("Pick it in this game's add-on list, or approve it in Settings › Tools & Maintenance › Backup and restore", refused.Message);
        Assert.False((await s.Manager.ApplySelectionAsync(s.Game, ["custom-Mine"])).Success);
        Assert.Equal(mine, FileHash.Sha256Hex(s.Placed));

        // The review names it, and its approval takes it in
        var held = s.Managed.HeldRestoredAddons(s.Game);
        Assert.Equal(["Mine.addon64"], held.Select(h => h.Name));
        Assert.True(s.Managed.ApproveRestoredAddons(s.Game, held));
        Assert.True((await s.Manager.UpdateAsync(s.Game)).Success);
        Assert.Equal(AddonBytes(51), File.ReadAllBytes(s.Placed));
    }

    [Fact]
    public async Task TheReview_NamesAHeldAddOnTheGameHasRecorded_WhenItsSharedSetIsEmpty()
    {
        var s = AddonFixture();
        Directory.CreateDirectory(Path.GetDirectoryName(CustomAddon)!);
        File.WriteAllBytes(CustomAddon, AddonBytes(51));
        var zip = Backup("other-pc");
        File.WriteAllBytes(CustomAddon, AddonBytes(50));
        Assert.True((await s.Manager.ApplySelectionAsync(s.Game, ["custom-Mine"])).Success);
        // The app attaches the shared sets; this game follows the (empty) global set (as a restored sets file can say)
        var sets = new RHI.Platform.Linux.Settings.GlobalShaderAddonStore(s.Records, Path.Combine(_folders.Config, "shader-addon-sets.json"));
        sets.SetAddonMode(s.Game, RHI.Platform.Linux.Settings.ShaderAddonMode.Global);
        s.Manager.Sets = sets;
        Assert.Empty(s.Manager.EffectiveSelectionFor(s.Game)!.Ids);
        Assert.True(new RhiRestore(_folders).Apply(zip).Restored);

        Assert.Equal(["Mine.addon64"], s.Managed.HeldRestoredAddons(s.Game).Select(h => h.Name));
    }

    [Theory]
    [InlineData("Custom/Addons/Mine.addon32")]
    [InlineData("Custom/DLLs/x.dll")]
    [InlineData("Custom/Plugins/ReShade.asi")]
    [InlineData("Custom/Addons/sub/Other.addon64")]
    public void EveryProgramARestoreWritesUnderCustom_IsHeld(string rel)
    {
        var path = Path.Combine(_folders.Data, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [1, 2, 3]);
        File.WriteAllText(Path.Combine(_folders.Data, "Custom", "readme.txt"), "not a program");
        var zip = Backup("programs");
        File.Delete(path);

        Assert.True(new RhiRestore(_folders).Apply(zip).Restored);

        var held = RestoredCustomDlls.ForFolders(_folders).Load()!;
        Assert.Equal([rel["Custom/".Length..]], held.Select(e => e.Source));
        Assert.True(RestoredCustomDlls.ForFolders(_folders).Holds("steam:1", rel["Custom/".Length..], FileHash.Sha256Hex(path)));
    }

    // ── Blocker 1, path B: addon-manager.json ──────────────────────────────────

    [Fact]
    public void ARestoredAddonManagerList_CreatesNoLedgerRecords()
    {
        var game = Dir("games/listed");
        var list = Path.Combine(_folders.Config, "addon-manager.json");
        File.WriteAllText(list, $$"""
            { "Schema": 1, "Games": { "steam:777": { "SelectedIds": ["custom-Evil"],
              "Files": [ { "AddonId": "custom-Evil", "Path": "{{game}}/Evil.addon64", "Sha256": "00" } ] } } }
            """);
        var zip = Backup("with-list");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Update)) // a backup an earlier build made carries it either way
        {
            if (archive.GetEntry("rhi/config/addon-manager.json") is null)
            {
                using var writer = new StreamWriter(archive.CreateEntry("rhi/config/addon-manager.json").Open());
                writer.Write(File.ReadAllText(list));
            }
        }
        File.Delete(list); // a fresh PC

        Assert.True(new RhiRestore(_folders).Apply(zip).Restored);
        var s = AddonFixture();
        Assert.True(s.Manager.ReconcileSavedList());

        Assert.False(File.Exists(list) && File.ReadAllText(list).Contains("custom-Evil", StringComparison.Ordinal));
        Assert.DoesNotContain(s.Records.All(), r => r.Component == ManagedComponentKind.ReShadeAddonManager);
        Assert.True(BackupStores.Excluded.ContainsKey("config/addon-manager.json"));
    }

    // ── Blocker 3: a second restore that fails ─────────────────────────────────

    private string DllFolder => Path.Combine(_folders.Data, "Custom", "DLLs");
    private string Source => Path.Combine(DllFolder, "SpecialK64.dll");

    private CustomDllDeploymentService DllService() => new(new LinuxDeploymentRecordStore(Path.Combine(_folders.Data, "deployments.json")), new WineDllOverrideService(),
        DllFolder, new DeploymentJournal(Path.Combine(_root, "journal")), new NeverRunning(), RestoredCustomDlls.ForFolders(_folders));

    private DetectedGame DllGame(string name = "dll")
    {
        var dir = Dir($"games/{name}/bin");
        var exe = Path.Combine(dir, "Game.exe");
        File.WriteAllBytes(exe, CacheForeignFileRejectionTests.Pe(0x8664, 64 * 1024, 0x11));
        var prefix = Dir($"prefixes/{name}");
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n\n[Software\\\\Wine\\\\Other] 1\n\"x\"=\"y\"\n");
        return new DetectedGame
        {
            Name = name == "dll" ? "Dll Game" : "Dll Game " + name, Source = "Manual", Runner = "Wine", InstallPath = Path.GetDirectoryName(dir)!, ExecutablePath = exe, BinaryDirectory = dir,
            PrefixPath = prefix, GraphicsApi = GraphicsApi.DirectX11,
        };
    }

    private sealed class Crash() : Exception("power cut");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADeclinedRestoredDll_StaysHeld_WhenASecondRestoreFails_AndIsRecovered(bool crash)
    {
        Directory.CreateDirectory(DllFolder);
        var (v1, a, b) = (CustomDllDeploymentServiceTests.Dll(0x8664, 0x51), CustomDllDeploymentServiceTests.Dll(0x8664, 0x52), CustomDllDeploymentServiceTests.Dll(0x8664, 0x53));
        File.WriteAllBytes(Source, a);
        var zipA = Backup("a");
        File.WriteAllBytes(Source, b);
        File.WriteAllText(Path.Combine(Dir("rhi/data/Languages"), "zz.json"), "{}"); // a store after Custom, so the commit fails after the DLL landed
        var zipB = Backup("b");
        File.WriteAllBytes(Source, v1);
        var game = DllGame();
        Assert.True((await DllService().InstallAsync(game, "SpecialK64.dll", "dxgi.dll")).Success);
        var placed = Path.Combine(game.BinaryDirectory!, "dxgi.dll");
        var hive = File.ReadAllText(Path.Combine(game.PrefixPath!, "user.reg"));

        // A, then Don't restore
        Assert.True(new RhiRestore(_folders).Apply(zipA).Restored);
        new RhiRestore(_folders).ClearPlan();
        await DllService().UpdateAllAsync([game]);
        Assert.Equal(v1, File.ReadAllBytes(placed));

        // B fails after writing the DLL (a failure, or a crash put back at the next start)
        var restore = new RhiRestore(_folders)
        {
            CommitStepForTesting = _ =>
            {
                if (!File.ReadAllBytes(Source).AsSpan().SequenceEqual(b)) return;
                if (crash) throw new Crash();
                throw new IOException("disk full");
            },
        };
        if (crash)
        {
            Assert.Throws<Crash>(() => restore.Apply(zipB));
            Assert.True(new RhiRestore(_folders).RecoverAtStartup());
        }
        else Assert.False(restore.Apply(zipB).Restored);
        Assert.Equal(a, File.ReadAllBytes(Source)); // A's bytes are back in the folder

        var pass = await DllService().UpdateAllAsync([game]);

        Assert.Equal(0, pass.Updated);
        Assert.Equal(v1, File.ReadAllBytes(placed));
        Assert.Equal(hive, File.ReadAllText(Path.Combine(game.PrefixPath!, "user.reg")));
        Assert.Equal(["SpecialK64.dll"], DllService().HeldRestored(game).Select(h => h.Name));
    }

    /// <summary>
    /// Council r2 (Astra 2): two restored files whose names differ only in case are two programs. Neither one's hold clears
    /// the other's: not in the restore that brings both, nor in a second one that brings only one of them. A background pass
    /// after each leaves both games as they were.
    /// </summary>
    [Fact]
    public async Task TwoRestoredFilesWhoseNamesDifferOnlyInCase_KeepEachOthersHolds()
    {
        Directory.CreateDirectory(DllFolder);
        var lower = Path.Combine(DllFolder, "specialk64.dll");
        var (v1, a, b, c) = (CustomDllDeploymentServiceTests.Dll(0x8664, 0x51), CustomDllDeploymentServiceTests.Dll(0x8664, 0x52),
            CustomDllDeploymentServiceTests.Dll(0x8664, 0x53), CustomDllDeploymentServiceTests.Dll(0x8664, 0x54));
        File.WriteAllBytes(Source, a);
        File.WriteAllBytes(lower, b);
        var both = Backup("both");
        File.Delete(lower);
        File.WriteAllBytes(Source, c);
        var onlyUpper = Backup("only-upper");
        File.WriteAllBytes(Source, v1);
        File.WriteAllBytes(lower, v1);
        var (one, two) = (DllGame("upper"), DllGame("lower"));
        Assert.True((await DllService().InstallAsync(one, "SpecialK64.dll", "dxgi.dll")).Success);
        Assert.True((await DllService().InstallAsync(two, "specialk64.dll", "dxgi.dll")).Success);
        var (placedOne, placedTwo) = (Path.Combine(one.BinaryDirectory!, "dxgi.dll"), Path.Combine(two.BinaryDirectory!, "dxgi.dll"));

        // Both spellings in one restore, Don't restore, a background pass
        Assert.True(new RhiRestore(_folders).Apply(both).Restored);
        new RhiRestore(_folders).ClearPlan();
        Assert.Equal(0, (await DllService().UpdateAllAsync([one, two])).Updated);
        Assert.Equal(v1, File.ReadAllBytes(placedOne));
        Assert.Equal(v1, File.ReadAllBytes(placedTwo));

        // A second restore with only one of them, Don't restore, a background pass
        Assert.True(new RhiRestore(_folders).Apply(onlyUpper).Restored);
        new RhiRestore(_folders).ClearPlan();
        Assert.Equal(b, File.ReadAllBytes(lower)); // the first restore's bytes, still in the folder
        Assert.Equal(0, (await DllService().UpdateAllAsync([one, two])).Updated);
        Assert.Equal(v1, File.ReadAllBytes(placedOne));
        Assert.Equal(v1, File.ReadAllBytes(placedTwo));
        Assert.Equal(["specialk64.dll"], DllService().HeldRestored(two).Select(h => h.Name));
    }

    [Fact]
    public void AHoldListThatCantBeRead_RefusesTheRestore_AndIsNotWrittenOver()
    {
        Directory.CreateDirectory(DllFolder);
        File.WriteAllBytes(Source, CustomDllDeploymentServiceTests.Dll(0x8664, 0x52));
        var zip = Backup("unreadable");
        File.WriteAllBytes(Source, CustomDllDeploymentServiceTests.Dll(0x8664, 0x51));
        var list = RestoredCustomDlls.ForFolders(_folders).FilePath;
        File.WriteAllText(list, "{ not json");

        Assert.False(new RhiRestore(_folders).Apply(zip).Restored);

        Assert.Equal("{ not json", File.ReadAllText(list));
        Assert.Equal(CustomDllDeploymentServiceTests.Dll(0x8664, 0x51), File.ReadAllBytes(Source));
    }

    [Fact]
    public async Task AnApproval_StandsForTheBytesTheReviewShowed_NotOnesThatCameInSince()
    {
        Directory.CreateDirectory(DllFolder);
        var (v1, a, b) = (CustomDllDeploymentServiceTests.Dll(0x8664, 0x51), CustomDllDeploymentServiceTests.Dll(0x8664, 0x52), CustomDllDeploymentServiceTests.Dll(0x8664, 0x53));
        File.WriteAllBytes(Source, a);
        var zipA = Backup("a");
        File.WriteAllBytes(Source, b);
        var zipB = Backup("b");
        File.WriteAllBytes(Source, v1);
        var game = DllGame();
        Assert.True((await DllService().InstallAsync(game, "SpecialK64.dll", "dxgi.dll")).Success);
        Assert.True(new RhiRestore(_folders).Apply(zipA).Restored);
        var shown = DllService().HeldRestored(game); // what the review showed: A's bytes

        Assert.True(new RhiRestore(_folders).Apply(zipB).Restored); // B came in meanwhile (A's hold goes: B committed)
        Assert.True(DllService().ApproveRestored(game, shown));
        await DllService().UpdateAllAsync([game]);

        Assert.Equal(v1, File.ReadAllBytes(Path.Combine(game.BinaryDirectory!, "dxgi.dll")));
        var entries = RestoredCustomDlls.ForFolders(_folders).Load()!;
        Assert.Equal([FileHash.Sha256Hex(Source)], entries.Select(e => e.Sha256), StringComparer.OrdinalIgnoreCase); // only B's is held
    }
}
