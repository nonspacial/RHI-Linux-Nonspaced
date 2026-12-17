using Avalonia.Controls;
using Avalonia.LogicalTree;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Backup;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// Council r1 (blocker 3): a backup is untrusted, and a restore writes the custom DLL folder. No game changes from the custom
/// DLLs a restore brought until the user ticks that game in the restore review: not at start-up or on the folder watcher
/// (the update pass), not after Don't restore or Later, not after a restart. Real files, a real restore, the real updater.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class RestoredCustomDllTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-restored-cdll-").FullName;
    private readonly RhiFolders _folders;
    private readonly LinuxDeploymentRecordStore _records;

    public RestoredCustomDllTests()
    {
        UiLocalizationService.Apply("en-US");
        _folders = new RhiFolders(Dir("rhi/config"), Dir("rhi/data"), Dir("rhi/state"));
        _records = new LinuxDeploymentRecordStore(Path.Combine(_root, "deployments.json"));
        Directory.CreateDirectory(Folder);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Dir(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
    private string Folder => Path.Combine(_folders.Data, "Custom", "DLLs");
    private string Source => Path.Combine(Folder, "SpecialK64.dll");

    // A new start of RHI: the same files, a new updater.
    private CustomDllDeploymentService Service() => new(_records, new WineDllOverrideService(), Folder,
        new DeploymentJournal(Path.Combine(_root, "journal")), new NotRunning(), RestoredCustomDlls.ForFolders(_folders));

    private sealed class NotRunning : IGameRunningProbe
    {
        public bool IsRunning(DetectedGame game) => false;
    }

    private DetectedGame Game(string name)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "games", name, "bin")).FullName;
        var exe = Path.Combine(dir, "Game.exe");
        File.WriteAllBytes(exe, CacheForeignFileRejectionTests.Pe(0x8664, 64 * 1024, 0x11));
        var prefix = Directory.CreateDirectory(Path.Combine(_root, "prefixes", name)).FullName;
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n\n[Software\\\\Wine\\\\Other] 1\n\"x\"=\"y\"\n");
        return new DetectedGame
        {
            Name = name, Source = "Manual", Runner = "Wine", InstallPath = Path.GetDirectoryName(dir)!, ExecutablePath = exe, BinaryDirectory = dir,
            PrefixPath = prefix, GraphicsApi = GraphicsApi.DirectX11,
        };
    }

    private static string Hash(DetectedGame game) => FileHash.Sha256Hex(Path.Combine(game.BinaryDirectory!, "dxgi.dll"));

    // This PC: SpecialK v1 in two games. The backup (made elsewhere) carries v2 of the same file.
    private async Task<(DetectedGame A, DetectedGame B, string V1)> SeedAsync()
    {
        File.WriteAllBytes(Source, CustomDllDeploymentServiceTests.Dll(0x8664, 0x52));
        var zip = Path.Combine(_root, "other-pc.rhibackup");
        BackupArchive.Write(zip, new BackupManifest { RhiVersion = "2.9.6.10", CreatedUtc = DateTime.UtcNow }, _folders, new Dictionary<int, string>());
        File.WriteAllBytes(Source, CustomDllDeploymentServiceTests.Dll(0x8664, 0x51));
        var (a, b) = (Game("Approved"), Game("Not Approved"));
        var service = Service();
        Assert.True((await service.InstallAsync(a, "SpecialK64.dll", "dxgi.dll")).Success);
        Assert.True((await service.InstallAsync(b, "SpecialK64.dll", "dxgi.dll")).Success);
        var v1 = Hash(a);

        Assert.True(new RhiRestore(_folders).Apply(zip).Restored);
        Assert.Equal(CustomDllDeploymentServiceTests.Dll(0x8664, 0x52), File.ReadAllBytes(Source)); // the folder has the backup's bytes
        return (a, b, v1);
    }

    [Fact]
    public async Task RestoredCustomDlls_ReachNoGame_BeforeTheReview_AfterDeclineOrLater_OrARestart_AndApprovingChangesOnlyThatGame()
    {
        var (a, b, v1) = await SeedAsync();

        await Service().UpdateAllAsync([a, b]); // the start's pass, before the review opens
        Assert.Equal((v1, v1), (Hash(a), Hash(b)));
        Assert.Equal(["SpecialK64.dll"], Service().HeldRestored(a).Select(h => h.Name)); // what the review names
        new RhiRestore(_folders).ClearPlan(); // Don't restore
        await Service().UpdateAllAsync([a, b]); // the next start, and the folder watcher's pass
        Assert.Equal((v1, v1), (Hash(a), Hash(b)));

        Assert.True(Service().ApproveRestored(a, Service().HeldRestored(a)));
        var result = await Service().UpdateAllAsync([a, b]);

        Assert.Equal(1, result.Updated);
        Assert.Equal(FileHash.Sha256Hex(Source), Hash(a)); // the approved game
        Assert.Equal(v1, Hash(b)); // the other one, as it was
        Assert.Empty(Service().HeldRestored(a));
        Assert.Equal(["SpecialK64.dll"], Service().HeldRestored(b).Select(h => h.Name));

        // The user's own bytes, put in the folder afterwards, update every game as before
        File.WriteAllBytes(Source, CustomDllDeploymentServiceTests.Dll(0x8664, 0x53));
        Assert.Equal(2, (await Service().UpdateAllAsync([a, b])).Updated);
    }

    // Council r3 (A4): an install (a first tick, a new name, rhi-cli) puts a restore's bytes into a game only once it is approved.
    [Fact]
    public async Task Install_RefusesARestoresBytes_BeforeItsFirstWrite_AndTakesThemOnceApproved()
    {
        await SeedAsync();
        var c = Game("New Game");
        var service = Service();

        var refused = await service.InstallAsync(c, "SpecialK64.dll", "dxgi.dll");

        Assert.False(refused.Success);
        Assert.Equal(CustomDllDeploymentService.RestoredHeldPrefix + "SpecialK64.dll", refused.Message);
        Assert.False(File.Exists(Path.Combine(c.BinaryDirectory!, "dxgi.dll")));
        Assert.Null(service.GetRecord(c));
        var held = service.HeldToInstall(c, ["SpecialK64.dll", "NotThere.dll"]);
        Assert.Equal([new RestoredCustomDlls.Held("DLLs/SpecialK64.dll", FileHash.Sha256Hex(Source))], held);

        Assert.True(service.ApproveRestored(c, held));
        Assert.Empty(service.HeldToInstall(c, ["SpecialK64.dll"]));
        Assert.True((await Service().InstallAsync(c, "SpecialK64.dll", "dxgi.dll")).Success);
        Assert.Equal(FileHash.Sha256Hex(Source), Hash(c));
    }

    [Fact]
    public async Task ARestoreThatBringsTheSameBytes_HoldsNothing()
    {
        File.WriteAllBytes(Source, CustomDllDeploymentServiceTests.Dll(0x8664, 0x51));
        var zip = Path.Combine(_root, "same.rhibackup");
        BackupArchive.Write(zip, new BackupManifest { RhiVersion = "2.9.6.10", CreatedUtc = DateTime.UtcNow }, _folders, new Dictionary<int, string>());
        var a = Game("Same");
        Assert.True((await Service().InstallAsync(a, "SpecialK64.dll", "dxgi.dll")).Success);

        Assert.True(new RhiRestore(_folders).Apply(zip).Restored);

        Assert.False(File.Exists(RestoredCustomDlls.ForFolders(_folders).FilePath));
    }

    [Fact]
    public void AListThatCantBeRead_HoldsEveryUpdate()
    {
        var list = RestoredCustomDlls.ForFolders(_folders);
        File.WriteAllText(list.FilePath, "{ not json");
        Assert.True(list.Holds("manual:x", "Any.dll", "00"));
        Assert.False(list.Approve("manual:x", [new RestoredCustomDlls.Held("DLLs/Any.dll", "00")]));
    }

    // ── The review ───────────────────────────────────────────────────────────

    private sealed class Shell(DetectedGame a, DetectedGame b) : IRestoreShell
    {
        public List<string> Approved { get; } = [];
        public int Passes { get; private set; }
        public IReadOnlyList<BackupLibraryGame> BackupLibrary() => [];
        public OperationScope? BeginBackupOperation(string kind) => null;
        public bool AnyGameRunning() => false;
        public IReadOnlyList<DetectedGame> LibraryGames => [a, b];
        public bool IsInstalled(DetectedGame game, ManagedComponentKind kind) => false;
        public Task<string?> RestoreInstallAsync(DetectedGame game, ManagedComponentKind kind, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
        private static readonly RestoredCustomDlls.Held Held = new("DLLs/SpecialK64.dll", "AB");
        public IReadOnlyList<(DetectedGame Game, IReadOnlyList<RestoredCustomDlls.Held> Held)> HeldRestoredDlls(IReadOnlyList<DetectedGame> games) => [(a, [Held]), (b, [Held])];
        public bool ApproveRestoredDlls(DetectedGame game, IReadOnlyList<RestoredCustomDlls.Held> held)
        {
            Approved.Add(game.Name);
            return true;
        }
        public Task RunCustomDllUpdatesAsync()
        {
            Passes++;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task TheReview_NamesTheGamesAndFiles_UntickedByDefault_AndRestoreApprovesOnlyTheTickedGames()
    {
        var (a, b, _) = await SeedAsync();
        var shell = new Shell(a, b);
        var review = RestoreReview.For(shell, new RhiRestore(_folders))!;

        Assert.Equal(["Approved: SpecialK64.dll", "Not Approved: SpecialK64.dll"], review.CustomDlls.Select(c => c.Label));
        Assert.All(review.CustomDlls, c => Assert.False(c.IsSelected));
        var content = RHI.Desktop.Views.RestoreReviewDialog.Content(review, hasGitHubToken: true, _ => { });
        var section = content.GetLogicalDescendants().OfType<StackPanel>().Single(p => p.Name == "RestoreReviewCustomDlls");
        var boxes = section.Children.OfType<CheckBox>().ToList();
        Assert.Equal(["Approved: SpecialK64.dll", "Not Approved: SpecialK64.dll"], boxes.Select(b => (string)b.Content!));

        boxes[0].IsChecked = true;
        await review.RunAsync();

        Assert.Equal(["Approved"], shell.Approved);
        Assert.Equal(1, shell.Passes);
        var declined = RestoreReview.For(shell, new RhiRestore(_folders)); // the plan is gone: no review, nothing approved
        Assert.Null(declined);
    }

    // ── Council r2 (Opus F2, Astra 9): the review is built off the UI thread, in one pass ─────────────────────

    private LinuxManagedComponentService Managed() => new(_records, reshade: null!, addonManager: null!, renodx: null!, renodxUpgrade: null!,
        optiscaler: null!, relimiter: null!, displayCommander: null!, mfgAdaUnlock: null!, dlssg2030: null!,
        dlssEnablerStandalone: null!, rtx40Mfg: null!, dlss5Feeder: null!, dlss5Bridge: null!, d3dCompilerTools: null!,
        ultimateAsiLoader: null!, shortFuse: null!, dofFix: null!, reFramework: null!, lumaFramework: null!, lumaPolicy: null!)
    { CustomDlls = Service() };

    // The app's shell as far as the review goes: the library read on the UI thread, the held files through the real services.
    private sealed class LibraryShell(IReadOnlyList<DetectedGame> games, LinuxManagedComponentService managed, RestoredCustomDlls holds, UiThreadStandIn ui) : IRestoreShell
    {
        public List<(string What, bool OnUiThread)> Calls { get; } = [];
        private void Note(string what) { lock (Calls) Calls.Add((what, ui.IsCurrent)); }
        public IReadOnlyList<BackupLibraryGame> BackupLibrary() => [];
        public OperationScope? BeginBackupOperation(string kind) => null;
        public bool AnyGameRunning() => false;
        public IReadOnlyList<DetectedGame> LibraryGames { get { Note("library"); return games; } }
        public bool IsInstalled(DetectedGame game, ManagedComponentKind kind) { Note("installed"); return false; }
        public bool HasRecord(DetectedGame game, ManagedComponentKind kind) { Note("record"); return false; }
        public Task<string?> RestoreInstallAsync(DetectedGame game, ManagedComponentKind kind, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
        public IReadOnlyList<(DetectedGame Game, IReadOnlyList<RestoredCustomDlls.Held> Held)> HeldRestoredDlls(IReadOnlyList<DetectedGame> library)
        {
            Note("held");
            return managed.HeldRestoredPrograms(library, holds);
        }
    }

    [Fact]
    public async Task TheReview_IsBuiltOffTheUiThread_ReadingTheHoldsOnce_AndEachFileOnce_AndNothingWhenNothingIsHeld()
    {
        File.WriteAllBytes(Source, CustomDllDeploymentServiceTests.Dll(0x8664, 0x52));
        var zip = Path.Combine(_root, "other-pc.rhibackup");
        BackupArchive.Write(zip, new BackupManifest
        {
            RhiVersion = "2.9.6.10", CreatedUtc = DateTime.UtcNow,
            Games = [new BackupGame { Name = "Game 0", Store = "Manual", Key = "manual:x", ConfigFolder = "games/0", Components = [new() { Id = "ReShade" }] }],
        }, _folders, new Dictionary<int, string>());
        File.WriteAllBytes(Source, CustomDllDeploymentServiceTests.Dll(0x8664, 0x51));
        var games = Enumerable.Range(0, 12).Select(i => Game("Game " + i)).ToList();
        foreach (var game in games) Assert.True((await Service().InstallAsync(game, "SpecialK64.dll", "dxgi.dll")).Success);
        Assert.True(new RhiRestore(_folders).Apply(zip).Restored);
        var holds = RestoredCustomDlls.ForFolders(_folders);
        using var ui = new UiThreadStandIn();
        var shell = new LibraryShell(games, Managed(), holds, ui);

        var review = (await ui.RunAsync(() => RestoreReview.ForAsync(shell, new RhiRestore(_folders))))!;

        Assert.Equal(12, review.CustomDlls.Count);
        lock (shell.Calls)
        {
            Assert.Equal([("library", true)], shell.Calls.Where(c => c.What == "library"));
            Assert.Contains(("held", false), shell.Calls);
            Assert.DoesNotContain(shell.Calls, c => c.What != "library" && c.OnUiThread);
        }
        Assert.Equal(1, holds.LoadsForTesting); // the hold list, read once for the whole library
        var hashed = holds.LastPassForTesting!.HashedForTesting;
        Assert.Equal(1, hashed.Count(p => p == Source)); // the shared source, hashed once
        Assert.Equal(hashed.Count, hashed.Distinct().Count());

        // Nothing held (the list is empty): nothing is hashed at all
        File.WriteAllText(holds.FilePath, "[]");
        var managed = Managed();
        var lookups = _records.LookupsForTesting;
        var none = (await ui.RunAsync(() => RestoreReview.ForAsync(new LibraryShell(games, managed, holds, ui), new RhiRestore(_folders))))!;
        Assert.Empty(none.CustomDlls);
        Assert.Empty(holds.LastPassForTesting!.HashedForTesting);
        Assert.Equal(lookups, _records.LookupsForTesting); // no game was even looked at
    }
}
