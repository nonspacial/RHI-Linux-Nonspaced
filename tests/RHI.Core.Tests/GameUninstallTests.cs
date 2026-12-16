using RHI.Core.Models;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Launch;
using RHI.Platform.Linux.Paths;

namespace RHI.Core.Tests;

/// <summary>
/// w15/library (#341, upstream 2.9.6.10 "Uninstall games from RHI"): each store's way through a fake runner (nothing real is
/// ever uninstalled), the Trash fallback, the folder guards (never a prefix, a library, the home folder or another game),
/// and the shell: RHI's mods go first, the folder goes to the Trash, the game leaves the list, its settings stay.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class GameUninstallTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-uninstall-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private sealed class FakeRunner : IGameUninstallRunner
    {
        public bool SteamRunning;
        public List<string> Opened { get; } = [];
        public List<IReadOnlyList<string>> Started { get; } = [];
        public List<(IReadOnlyList<string> Argv, IReadOnlyDictionary<string, string>? Env)> Ran { get; } = [];
        public bool OpenUri(string uri) { Opened.Add(uri); return true; }
        public bool Start(IReadOnlyList<string> argv) { Started.Add(argv); return true; }
        public Task<int> RunAsync(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken)
        {
            Ran.Add((argv, environment));
            return Task.FromResult(0);
        }
        public bool IsSteamRunning() => SteamRunning;
    }

    private FreedesktopTrash Trash() => new(Path.Combine(_root, "Trash"), _ => "/", () => new DateTime(2026, 12, 15), "1000");

    private string TrashFiles => Path.Combine(_root, "Trash", "files");

    private (DetectedGame Game, string Manifest) SteamGame(string name = "Hades", int appId = 1145360)
    {
        var steamapps = Directory.CreateDirectory(Path.Combine(_root, "library", "steamapps")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(steamapps, "common", name)).FullName;
        File.WriteAllText(Path.Combine(folder, name + ".exe"), "MZ");
        var manifest = Path.Combine(steamapps, $"appmanifest_{appId}.acf");
        File.WriteAllText(manifest, "\"AppState\" { }");
        return (new DetectedGame { Name = name, Source = "Steam", SteamAppId = appId, InstallPath = folder, ExecutablePath = Path.Combine(folder, name + ".exe") }, manifest);
    }

    [Fact]
    public async Task Steam_WithSteamOpen_HandsOffToSteamsOwnUninstall()
    {
        var runner = new FakeRunner { SteamRunning = true };
        var service = new GameUninstallService(runner, Trash());
        var (game, manifest) = SteamGame();
        var plan = service.Plan(game)!;
        Assert.Equal(GameUninstallRoute.SteamClient, plan.Route);
        Assert.Equal(manifest, plan.AppManifest);
        Assert.Null(await service.StartAsync(plan));
        Assert.Equal(["steam://uninstall/1145360"], runner.Opened);
        Assert.True(Directory.Exists(game.InstallPath)); // Steam does it, after asking
    }

    [Fact]
    public void Steam_Closed_IsRhisOwn_UnlessTheUserLetsSteamDoIt()
    {
        var service = new GameUninstallService(new FakeRunner(), Trash());
        var (game, _) = SteamGame();
        Assert.Equal(GameUninstallRoute.SteamDirect, service.Plan(game)!.Route);
        Assert.Equal(GameUninstallRoute.SteamClient, service.Plan(game, letSteamDoIt: true)!.Route);
    }

    [Fact]
    public void Steam_Direct_TrashesTheFolderAndSteamsRecord()
    {
        var service = new GameUninstallService(new FakeRunner(), Trash());
        var (game, manifest) = SteamGame();
        var plan = service.Plan(game)!;
        Assert.Null(service.TrashLeftovers(plan, null, []));
        Assert.False(Directory.Exists(game.InstallPath));
        Assert.False(File.Exists(manifest));
        Assert.True(Directory.Exists(Path.Combine(TrashFiles, "Hades"))); // in the Trash, not deleted
        Assert.True(File.Exists(Path.Combine(TrashFiles, "appmanifest_1145360.acf")));
        Assert.True(File.Exists(Path.Combine(_root, "Trash", "info", "Hades.trashinfo")));
    }

    [Fact]
    public async Task Heroic_AndLutris_OpenTheirLauncher_TheyHaveNoUninstallLinkOrCommand()
    {
        var runner = new FakeRunner();
        var service = new GameUninstallService(runner, Trash());
        var folder = Directory.CreateDirectory(Path.Combine(_root, "Games", "Heroic", "Hollow Knight")).FullName;
        var heroic = new DetectedGame { Name = "Hollow Knight", Source = "Heroic/GOG", HeroicAppName = "1308320874", InstallPath = folder };
        var plan = service.Plan(heroic)!;
        Assert.Equal(GameUninstallRoute.HeroicClient, plan.Route);
        Assert.Null(await service.StartAsync(plan));
        Assert.Equal(["heroic://ping"], runner.Opened);

        var lutris = new DetectedGame { Name = "Diablo", Source = "Lutris", InstallPath = folder, LaunchCommand = "flatpak run net.lutris.Lutris lutris:rungameid/4" };
        var lutrisPlan = service.Plan(lutris)!;
        Assert.Equal(GameUninstallRoute.LutrisClient, lutrisPlan.Route);
        Assert.Null(await service.StartAsync(lutrisPlan));
        Assert.Equal(["flatpak", "run", "net.lutris.Lutris"], runner.Started.Single());
        Assert.True(Directory.Exists(folder)); // nothing is removed by RHI before the launcher has done it
    }

    [Fact]
    public async Task WineGame_RunsItsOwnUninstaller_InItsPrefix_WithItsWine()
    {
        var runner = new FakeRunner();
        var service = new GameUninstallService(runner, Trash());
        var prefix = Directory.CreateDirectory(Path.Combine(_root, "pfx")).FullName;
        Directory.CreateDirectory(Path.Combine(prefix, "drive_c"));
        var folder = Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "GOG Games", "Witcher")).FullName;
        File.WriteAllText(Path.Combine(folder, "unins000.exe"), "MZ");
        var wine = Path.Combine(_root, "wine");
        File.WriteAllText(wine, "#!/bin/sh");
        var game = new DetectedGame { Name = "The Witcher", Source = "Wine", InstallPath = folder, PrefixPath = prefix, WineBinaryPath = wine };

        var plan = service.Plan(game)!;
        Assert.Equal(GameUninstallRoute.GameUninstaller, plan.Route);
        Assert.Null(await service.StartAsync(plan));
        var (argv, env) = runner.Ran.Single();
        Assert.Equal([wine, Path.Combine(folder, "unins000.exe")], argv);
        Assert.Equal(prefix, env!["WINEPREFIX"]);
        Assert.True(Directory.Exists(prefix)); // the prefix is never touched
    }

    [Fact]
    public void NoStoreNoUninstaller_TheFolderGoesToTheTrash_AndItchOrXboxHaveNoWay()
    {
        var service = new GameUninstallService(new FakeRunner(), Trash());
        var folder = Directory.CreateDirectory(Path.Combine(_root, "Games", "Manual", "Celeste")).FullName;
        File.WriteAllText(Path.Combine(folder, "Celeste.exe"), "MZ");
        var manual = new DetectedGame { Name = "Celeste", Source = "Manual", IsManuallyAdded = true, InstallPath = folder };
        var plan = service.Plan(manual)!;
        Assert.Equal(GameUninstallRoute.Trash, plan.Route);
        Assert.Null(service.TrashLeftovers(plan, null, []));
        Assert.True(File.Exists(Path.Combine(TrashFiles, "Celeste", "Celeste.exe")));

        Assert.Null(service.Plan(new DetectedGame { Name = "itch", Source = "itch", InstallPath = folder }));
        Assert.Null(service.Plan(new DetectedGame { Name = "x", Source = "Xbox", InstallPath = folder }));
    }

    [Fact]
    public void FolderGuard_NeverTrashesAPrefix_ALibrary_TheHome_OrAnotherGamesFolder()
    {
        var home = Directory.CreateDirectory(Path.Combine(_root, "home")).FullName;
        var prefix = Directory.CreateDirectory(Path.Combine(_root, "pfx2")).FullName;
        Directory.CreateDirectory(Path.Combine(prefix, "drive_c"));
        File.WriteAllText(Path.Combine(prefix, "system.reg"), "");
        Assert.NotNull(GameUninstallService.FolderProblem(prefix, prefix, [], home)); // a whole prefix
        var holder = Directory.CreateDirectory(Path.Combine(_root, "holder")).FullName;
        var inner = Directory.CreateDirectory(Path.Combine(holder, "pfx")).FullName;
        Assert.Equal(GameUninstallService.PrefixInsideMessage, GameUninstallService.FolderProblem(holder, inner, [], home)); // holds the game's prefix
        var game = Directory.CreateDirectory(Path.Combine(_root, "lib", "A")).FullName;
        Directory.CreateDirectory(Path.Combine(game, "B"));
        Assert.Equal(GameUninstallService.OtherGameMessage, GameUninstallService.FolderProblem(game, null, [Path.Combine(game, "B")], home));
        Assert.Equal(GameUninstallService.SharedFolderMessage, GameUninstallService.FolderProblem(home, null, [], home));
        var steamapps = Directory.CreateDirectory(Path.Combine(_root, "library", "steamapps", "common")).FullName;
        Assert.Equal(GameUninstallService.SharedFolderMessage, GameUninstallService.FolderProblem(steamapps, null, [], home)); // a Steam library folder
        Assert.Null(GameUninstallService.FolderProblem(game, null, [Path.Combine(_root, "lib", "C")], home));

        var service = new GameUninstallService(new FakeRunner(), Trash());
        var plan = new GameUninstallPlan(GameUninstallRoute.Trash, holder);
        Assert.Equal(GameUninstallService.PrefixInsideMessage, service.TrashLeftovers(plan, inner, []));
        Assert.True(Directory.Exists(inner)); // left as it is
    }

    [Fact]
    public void SteamOpen_MeansASteamOfThisUserAndHome_NotAnotherSessionsSteam()
    {
        var proc = Path.Combine(_root, "proc");
        Directory.CreateDirectory(Path.Combine(proc, "self"));
        File.WriteAllText(Path.Combine(proc, "self", "status"), "Name:\tdotnet\nUid:\t1000\t1000\t1000\t1000\n");
        void Process(int pid, string comm, string uid, string home)
        {
            var dir = Directory.CreateDirectory(Path.Combine(proc, pid.ToString())).FullName;
            File.WriteAllText(Path.Combine(dir, "comm"), comm + "\n");
            File.WriteAllText(Path.Combine(dir, "status"), $"Name:\t{comm}\nUid:\t{uid}\t{uid}\t{uid}\t{uid}\n");
            File.WriteAllText(Path.Combine(dir, "environ"), $"PATH=/usr/bin\0HOME={home}\0");
        }
        Process(100, "steam", "1000", "/home/someone-else-session");
        Process(101, "steam", "1001", "/home/me");
        Assert.False(SystemGameUninstallRunner.ProcessNamed(["steam"], proc, home: "/home/me")); // another HOME, another user
        Process(102, "steamwebhelper", "1000", "/home/me/");
        Assert.True(SystemGameUninstallRunner.ProcessNamed(["steam", "steamwebhelper"], proc, home: "/home/me"));
    }

    // ── the shell ────────────────────────────────────────────────────────────

    [Fact]
    public async Task UninstallGame_RemovesRhisModsFirst_TrashesTheFolder_TakesTheGameOffTheList_AndKeepsItsSettings()
    {
        var steamapps = Path.Combine(_root, "library", "steamapps");
        var folder = Path.Combine(steamapps, "common", "Hades");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(steamapps, "appmanifest_1145360.acf"), "\"AppState\" { }");
        var games = new List<DetectedGame>
        {
            new() { Name = "Hades", Source = "Steam", SteamAppId = 1145360, InstallPath = folder },
            new() { Name = "Celeste", Source = "Steam", SteamAppId = 504230, InstallPath = Directory.CreateDirectory(Path.Combine(steamapps, "common", "Celeste")).FullName },
        };
        using var fx = await ViewModelFixture.StartAsync(games);
        var runner = new FakeRunner();
        fx.Vm.GameUninstalls = new GameUninstallService(runner, Trash());
        var hades = fx.Vm.AllLibraryGames.Single(g => g.Name == "Hades");
        fx.Vm.SelectedGame = hades;
        fx.Vm.ToggleFavouriteCommand.Execute(null); // a setting RHI keeps for the game
        var mod = Path.Combine(folder, "dof-fix.asi");
        File.WriteAllText(mod, "mod");
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(hades), GameName = "Hades", Component = ManagedComponentKind.DofFix, BinaryDirectory = folder,
            Files = [new() { Path = mod, Sha256 = RHI.Core.Deployment.FileHash.Sha256Hex(mod) }],
        });

        MainWindowViewModel.UninstallGamePrompt? asked = null;
        fx.Vm.ConfirmUninstallGameAsync = prompt => { asked = prompt; return Task.FromResult<MainWindowViewModel.UninstallGameChoice?>(new(false)); };
        var line = await fx.Vm.UninstallGameAsync(hades);

        Assert.Equal("Uninstall Hades?", asked!.Title);
        Assert.Contains(asked.Lines, l => l.StartsWith("First RHI uninstalls its mods from the game: ", StringComparison.Ordinal));
        Assert.NotNull(asked.LetSteamText); // Steam is closed: RHI can do it itself, or let Steam
        Assert.Equal("Hades was uninstalled.", line);
        Assert.Empty(fx.Records.FindAll(hades)); // the mod's removal ran first, through its own journaled removal
        Assert.False(Directory.Exists(folder));
        Assert.True(Directory.Exists(Path.Combine(TrashFiles, "Hades")));
        Assert.False(File.Exists(Path.Combine(TrashFiles, "Hades", "dof-fix.asi"))); // removed by RHI, not trashed with the folder
        Assert.Empty(runner.Opened); // Steam was never asked
        Assert.Equal(["Celeste"], fx.Vm.AllLibraryGames.Select(g => g.Name));
        Assert.Contains(LinuxGameLibraryStoreKey(hades), fx.Library.Load().FavouriteGames); // kept for a reinstall
    }

    private static string LinuxGameLibraryStoreKey(DetectedGame game) => RHI.Platform.Linux.Settings.LinuxGameLibraryStore.GameKey(game);

    [Fact]
    public async Task UninstallGame_ThroughSteam_WaitsUntilSteamHasDoneIt_ThenTidiesUp()
    {
        var steamapps = Path.Combine(_root, "library", "steamapps");
        var folder = Path.Combine(steamapps, "common", "Hades");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "save.dat"), "left behind");
        var manifest = Path.Combine(steamapps, "appmanifest_1145360.acf");
        File.WriteAllText(manifest, "\"AppState\" { }");
        using var fx = await ViewModelFixture.StartAsync([new DetectedGame { Name = "Hades", Source = "Steam", SteamAppId = 1145360, InstallPath = folder }]);
        var runner = new FakeRunner { SteamRunning = true };
        fx.Vm.GameUninstalls = new GameUninstallService(runner, Trash());
        var saved = (MainWindowViewModel.UninstallPoll, MainWindowViewModel.UninstallWaitLimit);
        MainWindowViewModel.UninstallPoll = TimeSpan.FromMilliseconds(20);
        try
        {
            var hades = fx.Vm.AllLibraryGames.Single();
            var line = await fx.Vm.UninstallGameAsync(hades);
            Assert.Equal(["steam://uninstall/1145360"], runner.Opened);
            Assert.StartsWith("Steam asks you to confirm.", line);
            Assert.Equal("uninstall-game-stop", fx.Vm.CardMenuFor(fx.Vm.Games.Single())[^1].Id); // Stop waiting for the uninstall
            await Task.Delay(100);
            Assert.True(Directory.Exists(folder)); // nothing happens until Steam has done it

            File.Delete(manifest); // Steam uninstalled it (and left a save behind)
            await fx.Vm.UninstallWait.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.StartsWith("Hades was uninstalled.", fx.Vm.StatusText);
            Assert.True(File.Exists(Path.Combine(TrashFiles, "Hades", "save.dat")));
            Assert.Empty(fx.Vm.AllLibraryGames);
        }
        finally { (MainWindowViewModel.UninstallPoll, MainWindowViewModel.UninstallWaitLimit) = saved; }
    }
}
