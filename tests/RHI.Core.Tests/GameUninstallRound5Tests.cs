using System.Text.Json;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Launch;
using RHI.Platform.Linux.Paths;

namespace RHI.Core.Tests;

/// <summary>
/// w15/library review round 5 (#341). S14: RHI's install records unreadable read as "no mods", and Uninstall game put the
/// game in the Trash with no remover run (RHI's Wine overrides left in the prefix); now the unreadable records are what
/// blocks it, on every route. S15: Luma's removal deleted a user's Engine.ini link when the file it had created ended up
/// empty; now a link is written through and stays.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class GameUninstallRound5Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-unin-r5-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private sealed class FakeRunner : IGameUninstallRunner
    {
        public bool SteamRunning;
        public List<string> Opened { get; } = [];
        public bool OpenUri(string uri) { Opened.Add(uri); return true; }
        public bool Start(IReadOnlyList<string> argv) => true;
        public Task<int> RunAsync(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken) => Task.FromResult(0);
        public bool IsSteamRunning() => SteamRunning;
    }

    private const string OverrideLine = "\"dxgi\"=\"native,builtin\"";

    /// <summary>The judge's case: a Steam game with RHI's ReShade, which set the dxgi override, and the records cut in half.</summary>
    private async Task<(ViewModelFixture Fx, DetectedGame Game, string Folder, string Manifest, string UserReg, FakeRunner Runner)> ShellAsync(bool steamRunning)
    {
        var steamapps = Directory.CreateDirectory(Path.Combine(_root, "library", "steamapps")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(steamapps, "common", "Fable")).FullName;
        File.WriteAllText(Path.Combine(folder, "Fable.exe"), "MZ");
        var manifest = Path.Combine(steamapps, "appmanifest_204030.acf");
        File.WriteAllText(manifest, "\"AppState\"\n{\n\t\"appid\"\t\t\"204030\"\n\t\"name\"\t\t\"Fable\"\n\t\"installdir\"\t\t\"Fable\"\n\t\"StateFlags\"\t\t\"4\"\n}\n");
        var prefix = Directory.CreateDirectory(Path.Combine(steamapps, "compatdata", "204030", "pfx")).FullName;
        var userReg = Path.Combine(prefix, "user.reg");
        File.WriteAllText(userReg, "WINE REGISTRY Version 2\n\n[Software\\\\Wine\\\\DllOverrides] 1700000000\n" + OverrideLine + "\n");
        File.WriteAllText(Path.Combine(prefix, "system.reg"), "WINE REGISTRY Version 2\n");
        var fx = await ViewModelFixture.StartAsync(
            [new DetectedGame { Name = "Fable", Source = "Steam", SteamAppId = 204030, InstallPath = folder, BinaryDirectory = folder, PrefixPath = prefix }]);
        var runner = new FakeRunner { SteamRunning = steamRunning };
        fx.Vm.GameUninstalls = new GameUninstallService(runner, new FreedesktopTrash(Path.Combine(_root, "Trash"), _ => "/", () => DateTime.Now, "1000"));
        var game = fx.Vm.AllLibraryGames.Single();
        var dxgi = Path.Combine(folder, "dxgi.dll");
        File.WriteAllText(dxgi, "ReShade");
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.ReShade, BinaryDirectory = folder,
            Files = [new() { Path = dxgi, Sha256 = FileHash.Sha256Hex(dxgi) }],
            WineOverride = new WineOverrideRecord { DllName = "dxgi", ChangedByRhi = true, WrittenValue = "native,builtin" },
        });
        var ledger = Path.Combine(fx.DataDir, "deployments.json");
        var bytes = File.ReadAllBytes(ledger);
        File.WriteAllBytes(ledger, bytes[..(bytes.Length / 2)]); // the records cut in half
        return (fx, game, folder, manifest, userReg, runner);
    }

    [Fact]
    public async Task S14_UnreadableRecords_RhiDoesItAll_BlockTheUninstall_NothingGoesToTheTrash()
    {
        var (fx, game, folder, manifest, userReg, _) = await ShellAsync(steamRunning: false);
        using var _ = fx;
        var userRegBefore = File.ReadAllText(userReg);

        var blockers = await fx.Managed.RemovalBlockersAsync(game);
        var line = await fx.Vm.UninstallGameAsync(game);

        Assert.Contains(blockers, b => b.Reason.StartsWith(LinuxManagedComponentService.RemovalLedgerUnreadablePrefix, StringComparison.Ordinal));
        Assert.StartsWith("Fable wasn't uninstalled: RHI couldn't remove all of its mods.", line);
        Assert.Contains(LinuxManagedComponentService.RemovalLedgerUnreadablePrefix, line);
        Assert.True(Directory.Exists(folder));
        Assert.True(File.Exists(Path.Combine(folder, "dxgi.dll")));
        Assert.True(File.Exists(manifest));
        Assert.False(Directory.Exists(Path.Combine(_root, "Trash", "files")));
        Assert.Equal(userRegBefore, File.ReadAllText(userReg)); // RHI's override is still there, as ReShade still is
    }

    [Fact]
    public async Task S14_UnreadableRecords_AfterTheStoreUninstalled_TheLineSaysTheModsWereNotRemoved()
    {
        var (fx, game, _, manifest, userReg, runner) = await ShellAsync(steamRunning: true);
        using var _ = fx;
        var userRegBefore = File.ReadAllText(userReg);
        var saved = MainWindowViewModel.UninstallPoll;
        MainWindowViewModel.UninstallPoll = TimeSpan.FromMilliseconds(20);
        try
        {
            fx.Vm.ConfirmUninstallGameAsync = _ => Task.FromResult<MainWindowViewModel.UninstallGameChoice?>(new(false));
            await fx.Vm.UninstallGameAsync(game);
            Assert.Equal(["steam://uninstall/204030"], runner.Opened);
            File.Delete(manifest); // Steam uninstalled the game
            await fx.Vm.UninstallWait.WaitAsync(TimeSpan.FromSeconds(20));

            Assert.Contains(LinuxManagedComponentService.RemovalLedgerUnreadablePrefix, fx.Vm.StatusText);
            Assert.Equal(userRegBefore, File.ReadAllText(userReg));
        }
        finally { MainWindowViewModel.UninstallPoll = saved; }
    }

    // ── S15: Luma's Engine.ini clean-up and a user's link ──────────────────────────────────────────────────────

    private sealed record LumaFixture(DetectedGame Game, LumaFrameworkDeploymentService Service, LinuxDeploymentRecordStore Records,
        DeploymentJournal Journal, string JournalDir, string LedgerPath, string Link, string Target);

    private const string LumaKeyIni = "[SystemSettings]\nr.Luma=1\n";

    /// <summary>
    /// Luma created Windows/Engine.ini holding only its key; the user since made it a link to the same UE project's
    /// WinGDK/Engine.ini (allowed by Engine.ini's link policy), which now holds that key.
    /// </summary>
    private LumaFixture LinkedEngineIni(string name)
    {
        var root = Path.Combine(_root, name);
        var bin = Directory.CreateDirectory(Path.Combine(root, "Game", "Binaries", "Win64")).FullName;
        var prefix = Directory.CreateDirectory(Path.Combine(root, "pfx")).FullName;
        var project = Path.Combine(prefix, "drive_c", "users", "steamuser", "AppData", "Local", "LinkedGame");
        var link = Path.Combine(Directory.CreateDirectory(Path.Combine(project, "Saved", "Config", "Windows")).FullName, "Engine.ini");
        var target = Path.Combine(Directory.CreateDirectory(Path.Combine(project, "Saved", "Config", "WinGDK")).FullName, "Engine.ini");
        File.WriteAllText(target, LumaKeyIni);
        File.CreateSymbolicLink(link, target);
        var game = new DetectedGame
        {
            Name = "Linked " + name, InstallPath = Path.Combine(root, "Game"), BinaryDirectory = bin, ExecutablePath = Path.Combine(bin, "Game-Win64-Shipping.exe"),
            PrefixPath = prefix, Runner = "Proton", EngineHint = "Unreal Engine 4", Source = "Test", SteamAppId = 4314
        };
        var ledger = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "state")).FullName, "records.json");
        var records = new LinuxDeploymentRecordStore(ledger);
        var journalDir = Path.Combine(root, "journal");
        var (journal, _) = SimulatedDeath.NewJournal(journalDir, records);
        var addon = Path.Combine(bin, "Luma.addon64");
        File.WriteAllText(addon, "Luma");
        var record = new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, BinaryDirectory = bin, Component = ManagedComponentKind.LumaFramework,
            Files = [new LinuxDeployedFile { Path = addon, Sha256 = FileHash.Sha256Hex(addon) }],
        };
        record.Metadata[LumaEngineIniOverrideManager.MetadataKey] = JsonSerializer.Serialize(
            new LumaEngineIniOverrideState(link, true, [new LumaEngineIniOwnedEntry("SystemSettings", "r.Luma", "1")]));
        records.Upsert(record);
        var service = new LumaFrameworkDeploymentService(new HttpClient(), records, Path.Combine(root, "cache"), journal: journal);
        return new(game, service, records, journal, journalDir, ledger, link, target);
    }

    private static void AssertLinkKept(LumaFixture fx) => Assert.Equal(fx.Target, new FileInfo(fx.Link).LinkTarget);

    [Fact]
    public async Task S15_Luma_AnEngineIniLinkEmptiedByTheRemoval_IsWrittenThrough_NotDeleted()
    {
        var fx = LinkedEngineIni("ok");

        var removed = await fx.Service.RemoveAsync(fx.Game);

        Assert.True(removed.Success, removed.Message);
        AssertLinkKept(fx);
        Assert.DoesNotContain("r.Luma", File.ReadAllText(fx.Target));
        Assert.Null(fx.Records.Find(fx.Game, ManagedComponentKind.LumaFramework));
    }

    [Theory]
    [InlineData("ledger-blocked")]
    [InlineData("crash")]
    public async Task S15_Luma_ARemovalRolledBack_LeavesTheLinkAndItsTarget(string failure)
    {
        var fx = LinkedEngineIni(failure);

        // The removal's second ledger save is its commit point (the first stamps the record).
        await ReShadeLinkedIniJournalTests.FailAsync(fx.Records, fx.Journal, fx.JournalDir, fx.LedgerPath, failure, saveThatFails: 2,
            () => fx.Service.RemoveAsync(fx.Game), () =>
            {
                AssertLinkKept(fx);
                Assert.Equal(LumaKeyIni, File.ReadAllText(fx.Target));
            });
    }
}
