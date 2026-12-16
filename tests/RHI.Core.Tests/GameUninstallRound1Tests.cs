using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Launch;
using RHI.Platform.Linux.Paths;

namespace RHI.Core.Tests;

/// <summary>
/// w15/library review round 1 (#341, U1–U8): mods only after the store let go of the game; canonical folder identity and a
/// subtree scan before anything goes to the Trash; a scan that failed never means "gone"; Steam checked again right before
/// RHI acts; Block Steam updates cleared first; Steam's caches of the game; the uninstaller's own line.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class GameUninstallRound1Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-unin-r1-{Guid.NewGuid():N}");

    public void Dispose()
    {
        foreach (var dir in Directory.Exists(_root) ? SafeFileEnumeration.Directories(_root, ignoreInaccessible: true).Prepend(_root).ToArray() : [])
            try { File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private sealed class FakeRunner : IGameUninstallRunner
    {
        public bool SteamRunning;
        public List<string> Opened { get; } = [];
        public List<IReadOnlyList<string>> Ran { get; } = [];
        public bool OpenUri(string uri) { Opened.Add(uri); return true; }
        public bool Start(IReadOnlyList<string> argv) => true;
        public Task<int> RunAsync(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken)
        {
            Ran.Add(argv);
            return Task.FromResult(0);
        }
        public bool IsSteamRunning() => SteamRunning;
    }

    private FreedesktopTrash Trash() => new(Path.Combine(_root, "Trash"), _ => "/", () => new DateTime(2026, 12, 15), "1000");
    private string TrashFiles => Path.Combine(_root, "Trash", "files");

    private (string Steamapps, string Folder, string Manifest) SteamLibrary(string name = "Hades", int appId = 1145360)
    {
        var steamapps = Directory.CreateDirectory(Path.Combine(_root, "library", "steamapps")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(steamapps, "common", name)).FullName;
        File.WriteAllText(Path.Combine(folder, name + ".exe"), "MZ");
        var manifest = Path.Combine(steamapps, $"appmanifest_{appId}.acf");
        File.WriteAllText(manifest, $"\"AppState\"\n{{\n\t\"appid\"\t\t\"{appId}\"\n\t\"name\"\t\t\"{name}\"\n\t\"installdir\"\t\t\"{name}\"\n\t\"StateFlags\"\t\t\"4\"\n}}\n");
        return (steamapps, folder, manifest);
    }

    private static LinuxDeploymentRecord Mod(DetectedGame game, ManagedComponentKind kind, string file, bool hashed = true) => new()
    {
        GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = kind, BinaryDirectory = Path.GetDirectoryName(file)!,
        Files = [new() { Path = file, Sha256 = hashed ? RHI.Core.Deployment.FileHash.Sha256Hex(file) : null }],
    };

    // ── U1: the store first, the mods once the game is gone ──────────────────

    [Fact]
    public async Task U1_ThroughTheStore_TheModsStayUntilTheGameIsGone_AndACancelLeavesEverything()
    {
        var (_, folder, manifest) = SteamLibrary();
        using var fx = await ViewModelFixture.StartAsync([new DetectedGame { Name = "Hades", Source = "Steam", SteamAppId = 1145360, InstallPath = folder }]);
        var runner = new FakeRunner { SteamRunning = true };
        fx.Vm.GameUninstalls = new GameUninstallService(runner, Trash());
        var hades = fx.Vm.AllLibraryGames.Single();
        var mod = Path.Combine(folder, "dof-fix.asi");
        File.WriteAllText(mod, "mod");
        fx.Records.Upsert(Mod(hades, ManagedComponentKind.DofFix, mod));
        var saved = MainWindowViewModel.UninstallPoll;
        MainWindowViewModel.UninstallPoll = TimeSpan.FromMilliseconds(20);
        try
        {
            MainWindowViewModel.UninstallGamePrompt? asked = null;
            fx.Vm.ConfirmUninstallGameAsync = prompt => { asked = prompt; return Task.FromResult<MainWindowViewModel.UninstallGameChoice?>(new(false)); };
            await fx.Vm.UninstallGameAsync(hades);
            Assert.Contains(asked!.Lines, l => l == "Once the game is gone, RHI also uninstalls Universal UE DOF Fix and takes the game off the list.");
            Assert.Equal(["steam://uninstall/1145360"], runner.Opened);
            await Task.Delay(100);
            Assert.True(File.Exists(mod)); // nothing of RHI's goes while Steam may still be asking
            Assert.Single(fx.Records.FindAll(hades));

            fx.Vm.CardMenuFor(fx.Vm.Games.Single())[^1].Command.Execute(null); // Stop waiting for the uninstall
            await fx.Vm.UninstallWait.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(File.Exists(mod)); // cancelled: the game is exactly as it was, mods included
            Assert.Single(fx.Records.FindAll(hades));
            Assert.True(File.Exists(manifest));

            await fx.Vm.UninstallGameAsync(hades);
            File.Delete(manifest); // Steam uninstalled it (and left the mod behind in the folder)
            await fx.Vm.UninstallWait.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Empty(fx.Records.FindAll(hades)); // now the mod goes, through its own removal
            Assert.False(Directory.Exists(folder));
            Assert.False(File.Exists(Path.Combine(TrashFiles, "Hades", "dof-fix.asi")));
        }
        finally { MainWindowViewModel.UninstallPoll = saved; }
    }

    [Fact]
    public async Task U1_TheDirectRoute_ChecksEveryModFirst_SoAModThatCantGoChangesNothing()
    {
        var (_, folder, manifest) = SteamLibrary();
        using var fx = await ViewModelFixture.StartAsync([new DetectedGame { Name = "Hades", Source = "Steam", SteamAppId = 1145360, InstallPath = folder }]);
        fx.Vm.GameUninstalls = new GameUninstallService(new FakeRunner(), Trash());
        var hades = fx.Vm.AllLibraryGames.Single();
        var dof = Path.Combine(folder, "dof-fix.asi");
        var reframework = Path.Combine(folder, "dinput8.dll");
        File.WriteAllText(dof, "mod");
        File.WriteAllText(reframework, "re framework");
        fx.Records.Upsert(Mod(hades, ManagedComponentKind.DofFix, dof));
        fx.Records.Upsert(Mod(hades, ManagedComponentKind.REFramework, reframework, hashed: false)); // its removal would refuse

        var line = await fx.Vm.UninstallGameAsync(hades);
        Assert.StartsWith("Hades wasn't uninstalled: RHI couldn't remove all of its mods.", line);
        Assert.True(File.Exists(dof)); // checked before anything: not half done
        Assert.Equal(2, fx.Records.FindAll(hades).Count);
        Assert.True(File.Exists(manifest));
        Assert.True(Directory.Exists(folder));
    }

    // ── U2 / U3: canonical identity and the subtree ──────────────────────────

    [Fact]
    public void U2_ASymlinkedSpellingOfTheFolder_StillSeesTheOtherGameInside()
    {
        var games = Directory.CreateDirectory(Path.Combine(_root, "games")).FullName;
        Directory.CreateDirectory(Path.Combine(games, "A", "B"));
        var alias = Path.Combine(_root, "alias");
        Directory.CreateSymbolicLink(alias, games);
        Assert.Equal(GameUninstallService.OtherGameMessage,
            GameUninstallService.FolderProblem(Path.Combine(alias, "A"), null, [Path.Combine(games, "A", "B")], _root));
        // and the prefix through another spelling
        var prefix = Directory.CreateDirectory(Path.Combine(games, "A", "B", "pfxroot")).FullName;
        Assert.Equal(GameUninstallService.PrefixInsideMessage,
            GameUninstallService.FolderProblem(Path.Combine(alias, "A", "B"), Path.Combine(games, "A", "B", "pfxroot"), [], _root));
        Assert.True(Directory.Exists(prefix));
    }

    [Theory]
    [InlineData("sub/deeper/drive_c", true)]
    [InlineData("sub/pfx", true)]
    [InlineData("sub/system.reg", false)]
    [InlineData("user.reg", false)]
    public void U3_APrefixAnywhereInsideTheFolder_IsRefused(string marker, bool directory)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "Games", "Big")).FullName;
        var path = Path.Combine(folder, marker);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (directory) Directory.CreateDirectory(path); else File.WriteAllText(path, "");
        Assert.Equal(GameUninstallService.PrefixInsideMessage, GameUninstallService.FolderProblem(folder, null, [], _root));
    }

    [Theory]
    [InlineData("mods/steamapps", true)]
    [InlineData("libraryfolders.vdf", false)]
    public void U3_ASteamLibraryInsideTheFolder_IsRefused(string marker, bool directory)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "Games", "Lib")).FullName;
        var path = Path.Combine(folder, marker);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (directory) Directory.CreateDirectory(path); else File.WriteAllText(path, "");
        Assert.Equal(GameUninstallService.SharedFolderMessage, GameUninstallService.FolderProblem(folder, null, [], _root));
    }

    [Fact]
    public void U3_AScanThatCantFinish_Refuses_AndALinkIsNotFollowed()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "Games", "Locked")).FullName;
        var locked = Directory.CreateDirectory(Path.Combine(folder, "locked")).FullName;
        File.SetUnixFileMode(locked, UnixFileMode.None);
        Assert.Equal(GameUninstallService.ScanFailedMessage, GameUninstallService.FolderProblem(folder, null, [], _root));
        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        // A link to a folder that holds a prefix is a link, not the prefix: not walked into, and the folder may go.
        var elsewhere = Directory.CreateDirectory(Path.Combine(_root, "elsewhere", "drive_c")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(folder, "shortcut"), Path.GetDirectoryName(elsewhere)!);
        Assert.Null(GameUninstallService.FolderProblem(folder, null, [], _root));
    }

    // ── U4: a failed scan never means "gone" ─────────────────────────────────

    private sealed class HeroicDetector : IGameDetector
    {
        public volatile bool Listed = true;
        public volatile bool Throw;
        public volatile bool WarnOnly;
        public required string Folder;
        public string Name => "Heroic";
        public Task<IReadOnlyList<DetectedGame>> DetectAsync(CancellationToken cancellationToken = default)
        {
            if (Throw) throw new IOException("Heroic's library could not be read");
            if (WarnOnly) DetectorDiagnostics.Warn("a game's metadata could not be read; it was skipped");
            IReadOnlyList<DetectedGame> games = Listed && !WarnOnly
                ? [new DetectedGame { Name = "Hollow Knight", Source = "Heroic/GOG", HeroicAppName = "hk", InstallPath = Folder }]
                : [];
            return Task.FromResult(games);
        }
    }

    [Fact]
    public async Task U4_AFailedOrPartialScan_KeepsWaiting_AndOnlyARealGoneTidiesUp()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "Heroic", "Hollow Knight")).FullName;
        var heroic = new HeroicDetector { Folder = folder };
        using var fx = await ViewModelFixture.StartAsync([], detectors: [heroic]);
        fx.Vm.GameUninstalls = new GameUninstallService(new FakeRunner(), Trash());
        var hk = fx.Vm.AllLibraryGames.Single(g => g.Name == "Hollow Knight");
        var saved = MainWindowViewModel.UninstallPoll;
        MainWindowViewModel.UninstallPoll = TimeSpan.FromMilliseconds(20);
        try
        {
            await fx.Vm.UninstallGameAsync(hk);
            heroic.Throw = true; // the detector fails
            await Task.Delay(200);
            Assert.True(Directory.Exists(folder));
            Assert.Contains(hk, fx.Vm.AllLibraryGames);
            heroic.Throw = false;
            heroic.WarnOnly = true; // the game is missing, but the scan skipped something
            await Task.Delay(200);
            Assert.True(Directory.Exists(folder));
            Assert.Contains(hk, fx.Vm.AllLibraryGames);
            heroic.WarnOnly = false;
            heroic.Listed = false; // a clean scan without it: gone
            await fx.Vm.UninstallWait.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.DoesNotContain(fx.Vm.AllLibraryGames, g => g.Name == "Hollow Knight");
            Assert.False(Directory.Exists(folder));
        }
        finally { MainWindowViewModel.UninstallPoll = saved; }
    }

    // ── U5: Steam opened meanwhile ───────────────────────────────────────────

    [Fact]
    public async Task U5_SteamOpenedAfterThePlan_HandsOffToSteam_InsteadOfRemovingItsFiles()
    {
        var (_, folder, manifest) = SteamLibrary();
        using var fx = await ViewModelFixture.StartAsync([new DetectedGame { Name = "Hades", Source = "Steam", SteamAppId = 1145360, InstallPath = folder }]);
        var runner = new FakeRunner();
        fx.Vm.GameUninstalls = new GameUninstallService(runner, Trash());
        var hades = fx.Vm.AllLibraryGames.Single();
        fx.Vm.ConfirmUninstallGameAsync = _ =>
        {
            runner.SteamRunning = true; // Steam started while the dialog was open
            return Task.FromResult<MainWindowViewModel.UninstallGameChoice?>(new(false));
        };
        await fx.Vm.UninstallGameAsync(hades);
        Assert.Equal(["steam://uninstall/1145360"], runner.Opened);
        Assert.True(File.Exists(manifest));
        Assert.True(Directory.Exists(folder));
    }

    // ── U6: Block Steam updates ──────────────────────────────────────────────

    [Fact]
    public async Task U6_BlockSteamUpdates_IsClearedFirst_ThenTheManifestCanGo()
    {
        var (_, folder, manifest) = SteamLibrary();
        using var fx = await ViewModelFixture.StartAsync([new DetectedGame { Name = "Hades", Source = "Steam", SteamAppId = 1145360, InstallPath = folder }]);
        fx.Vm.GameUninstalls = new GameUninstallService(new FakeRunner(), Trash());
        fx.SteamPrivileged.Immutable.Add(manifest); // "Block Steam updates" on: chattr +i
        var hades = fx.Vm.AllLibraryGames.Single();

        Assert.Equal("Hades was uninstalled.", await fx.Vm.UninstallGameAsync(hades));
        Assert.Contains(fx.SteamPrivileged.Calls, call => call.Arguments.SequenceEqual([FakePrivilegedRunner.Chattr, "-i", manifest]));
        Assert.DoesNotContain(manifest, fx.SteamPrivileged.Immutable);
        Assert.True(File.Exists(Path.Combine(TrashFiles, "appmanifest_1145360.acf")));
    }

    [Fact]
    public async Task U6_ALockThatCantBeCleared_ChangesNothing()
    {
        var (_, folder, manifest) = SteamLibrary();
        using var fx = await ViewModelFixture.StartAsync([new DetectedGame { Name = "Hades", Source = "Steam", SteamAppId = 1145360, InstallPath = folder }]);
        fx.Vm.GameUninstalls = new GameUninstallService(new FakeRunner(), Trash());
        fx.SteamPrivileged.Immutable.Add(manifest);
        fx.SteamPrivileged.ExitCode = 126; // the password prompt was dismissed
        var hades = fx.Vm.AllLibraryGames.Single();
        var line = await fx.Vm.UninstallGameAsync(hades);
        Assert.StartsWith("Hades wasn't uninstalled: Block Steam updates couldn't be turned off.", line);
        Assert.True(File.Exists(manifest));
        Assert.True(Directory.Exists(folder));
    }

    // ── U7: Steam's caches of the game ───────────────────────────────────────

    [Fact]
    public void U7_TheDirectSteamRoute_TakesSteamsCachesOfTheGame_NeverThroughALink()
    {
        var (steamapps, folder, manifest) = SteamLibrary();
        foreach (var cache in new[] { "shadercache", "downloading" })
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(steamapps, cache, "1145360")).FullName, "x"), cache);
        var outside = Directory.CreateDirectory(Path.Combine(_root, "outside-temp")).FullName;
        File.WriteAllText(Path.Combine(outside, "keep"), "not Steam's");
        Directory.CreateDirectory(Path.Combine(steamapps, "temp"));
        Directory.CreateSymbolicLink(Path.Combine(steamapps, "temp", "1145360"), outside); // out of the library
        var inside = Directory.CreateDirectory(Path.Combine(steamapps, "workshop-shared")).FullName;
        Directory.Delete(Path.Combine(steamapps, "downloading", "1145360"), recursive: true);
        Directory.CreateSymbolicLink(Path.Combine(steamapps, "downloading", "1145360"), inside); // a link inside the library
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(steamapps, "shadercache", "504230")).FullName, "x"), "another game's");

        var service = new GameUninstallService(new FakeRunner(), Trash());
        var plan = service.Plan(new DetectedGame { Name = "Hades", Source = "Steam", SteamAppId = 1145360, InstallPath = folder })!;
        Assert.Equal(GameUninstallRoute.SteamDirect, plan.Route);
        Assert.Null(service.TrashLeftovers(plan, null, []));
        Assert.False(Directory.Exists(Path.Combine(steamapps, "shadercache", "1145360")));
        Assert.NotNull(new DirectoryInfo(Path.Combine(steamapps, "downloading", "1145360")).LinkTarget); // a link inside it stays too
        Assert.True(Directory.Exists(inside));
        Assert.True(File.Exists(Path.Combine(outside, "keep"))); // a link is never followed…
        Assert.NotNull(new DirectoryInfo(Path.Combine(steamapps, "temp", "1145360")).LinkTarget); // …nor moved: it stays as it is
        Assert.True(Directory.Exists(Path.Combine(steamapps, "shadercache", "504230")));
        Assert.False(File.Exists(manifest));
    }

    // ── U8: the uninstaller's line ───────────────────────────────────────────

    [Fact]
    public async Task U8_AnInnoUninstallerWithItsData_RunsQuietly_AnyOtherOpensAndSaysSo()
    {
        var prefix = Directory.CreateDirectory(Path.Combine(_root, "pfx")).FullName;
        var games = Directory.CreateDirectory(Path.Combine(_root, "wine-games")).FullName;
        var quietDir = Directory.CreateDirectory(Path.Combine(games, "Quiet")).FullName;
        File.WriteAllText(Path.Combine(quietDir, "unins000.exe"), "MZ");
        File.WriteAllText(Path.Combine(quietDir, "unins000.dat"), "inno");
        var loudDir = Directory.CreateDirectory(Path.Combine(games, "Loud")).FullName;
        File.WriteAllText(Path.Combine(loudDir, "uninstall.exe"), "MZ");
        var wine = Path.Combine(_root, "wine");
        File.WriteAllText(wine, "#!/bin/sh");
        var runner = new FakeRunner();
        var service = new GameUninstallService(runner, Trash());

        var quiet = service.Plan(new DetectedGame { Name = "Quiet", Source = "Wine", InstallPath = quietDir, PrefixPath = prefix, WineBinaryPath = wine })!;
        Assert.True(quiet.Quiet);
        Assert.Null(await service.StartAsync(quiet));
        Assert.Equal([wine, Path.Combine(quietDir, "unins000.exe"), "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART"], runner.Ran.Single());

        var loud = service.Plan(new DetectedGame { Name = "Loud", Source = "Wine", InstallPath = loudDir, PrefixPath = prefix, WineBinaryPath = wine })!;
        Assert.False(loud.Quiet);

        using var fx = await ViewModelFixture.StartAsync([]);
        var loudGame = new DetectedGame { Name = "Loud", Source = "Wine", InstallPath = loudDir, PrefixPath = prefix, WineBinaryPath = wine };
        Assert.Contains("The game's uninstaller opens. If you cancel there, nothing changes.", fx.Vm.UninstallPromptFor(loudGame, loud).Lines);
        Assert.Contains("RHI runs the game's uninstaller, which doesn't ask again.", fx.Vm.UninstallPromptFor(loudGame, quiet).Lines);
    }
}
