using RHI.Core.Models;
using RHI.Desktop.Tune;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Hdr;
using RHI.Platform.Linux.Launch;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// w15/tune round 3 with w15/library's Uninstall game (#341): a tuned game is untuned first (Tune's own undo, as "Also
/// uninstall" does), the check before anything changes refuses when Untune would, and custom DLLs go in the removal order.
/// </summary>
public sealed partial class TuneDesktopTests
{
    private sealed class NoStoreRunner : IGameUninstallRunner
    {
        public bool OpenUri(string uri) => throw new InvalidOperationException("no store here");
        public bool Start(IReadOnlyList<string> argv) => throw new InvalidOperationException("no store here");
        public Task<int> RunAsync(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken)
            => throw new InvalidOperationException("no store here");
        public bool IsSteamRunning() => false;
    }

    private string TrashRoot => Path.Combine(_root, "Trash");

    /// <summary>Uninstall game on its Trash route (a game with no store): RHI removes the mods, then the folder goes to a test Trash.</summary>
    private void UninstallToTrash(ViewModelFixture fx)
        => fx.Vm.GameUninstalls = new GameUninstallService(new NoStoreRunner(), new FreedesktopTrash(TrashRoot, _ => "/", () => DateTime.Now, "1000"));

    private static string[] Tree(string root)
        => Directory.Exists(root)
            ? Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
                .Select(p => File.Exists(p) ? p + " " + Sha(p) : p + "/").ToArray()
            : [];

    [Fact]
    public async Task Uninstall_ATunedGame_IsUntunedFirst_AndNoTuneEntryOrCopyIsLeft()
    {
        var game = Game("Uninstalled Tuned");
        using var fx = await StartAsync(game, new NvidiaGpuFacts(true, true, "NVIDIA GeForce RTX 5090"));
        game = fx.Vm.SelectedGame!;
        UninstallToTrash(fx);
        var key = LinuxGameLibraryStore.GameKey(game);
        var ownDlss = File.ReadAllBytes(Path.Combine(game.InstallPath!, "nvngx_dlss.dll"));
        var preset = new TunePreset { Id = "t1", Name = "SR and FPS", DlssSr = "9.9.9" };
        preset.Nvidia[TuneItemKeys.FpsLimit] = "60";
        Assert.Empty((await fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset)))!.Failed);
        Assert.NotEmpty(BackupFiles(fx));

        var line = await fx.Vm.UninstallGameAsync(game);

        Assert.Equal($"{game.DisplayName()} was uninstalled.", line);
        Assert.Null(OnDisk(fx, game)); // the Tune entry is gone
        Assert.Empty(BackupFiles(fx)); // and its copies
        Assert.False(fx.Library.Load().FpsLimits?.ContainsKey(key) == true); // Tune's launch setting went back
        var trashed = Path.Combine(TrashRoot, "files", Path.GetFileName(game.InstallPath!), "nvngx_dlss.dll");
        Assert.Equal(ownDlss, File.ReadAllBytes(trashed)); // the game's own DLSS was put back before the folder went
    }

    [Fact]
    public async Task Uninstall_WhenUntuneWouldRefuse_StopsBeforeAnythingChanges()
    {
        var game = Game("Uninstall Refused");
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        UninstallToTrash(fx);
        var preset = new TunePreset { Id = "t1", Name = "SR", DlssSr = "9.9.9" };
        Assert.Empty((await fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset)))!.Failed);
        var copy = Assert.Single(Assert.Single(fx.Vm.TunedStateFor(game)!.Entries).Files).PreCopy;
        File.Delete(Path.Combine(fx.DataDir, "tune-backups", copy)); // the only copy of the game's own DLSS is gone: Untune couldn't put it back
        var (tree, ledger, records) = (Tree(game.InstallPath!), File.ReadAllText(TuneFile(fx)), fx.Records.FindAll(game).Count);

        var line = await fx.Vm.UninstallGameAsync(game);

        Assert.StartsWith($"{game.DisplayName()} wasn't uninstalled: Tune's changes couldn't all be put back first.", line);
        Assert.Contains("nvngx_dlss.dll", line);
        Assert.Equal(tree, Tree(game.InstallPath!)); // nothing changed
        Assert.Equal(ledger, File.ReadAllText(TuneFile(fx)));
        Assert.Equal(records, fx.Records.FindAll(game).Count);
        Assert.False(Directory.Exists(TrashRoot));
        Assert.Contains(fx.Vm.AllLibraryGames, g => LinuxGameLibraryStore.GameKey(g) == LinuxGameLibraryStore.GameKey(game));
    }

    [Fact]
    public async Task Uninstall_WhileAnotherWindowHoldsTheTuneLedger_ChangesNothing()
    {
        var game = Game("Uninstall Ledger Busy");
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        UninstallToTrash(fx);
        var preset = new TunePreset { Id = "t1", Name = "SR", DlssSr = "9.9.9" };
        Assert.Empty((await fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset)))!.Failed);
        var (tree, ledger) = (Tree(game.InstallPath!), File.ReadAllText(TuneFile(fx)));

        string line;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using (new FileStream(TuneFile(fx) + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            line = await fx.Vm.UninstallGameAsync(game);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"refused only after {clock.Elapsed}"); // up front, not after waiting
        Assert.Contains("Another RHI window is using tune-presets.json.", line);
        Assert.Equal(tree, Tree(game.InstallPath!));
        Assert.Equal(ledger, File.ReadAllText(TuneFile(fx)));
        Assert.False(Directory.Exists(TrashRoot));
    }

    [Fact]
    public async Task S19_AnUnreadableTuneLedger_RefusesUninstallUpFront_WithNothingChanged()
    {
        var game = Game("Uninstall Unreadable Ledger");
        using var fx = await StartAsync(game, NvidiaGpuFacts.None,
            seed: library => File.WriteAllText(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(library.LibraryPath))!, "config", "tune-presets.json"), "{ not json"));
        game = fx.Vm.SelectedGame!;
        UninstallToTrash(fx);
        var tree = Tree(game.InstallPath!);

        var line = await fx.Vm.UninstallGameAsync(game);

        Assert.StartsWith($"{game.DisplayName()} wasn't uninstalled: Tune's changes couldn't all be put back first.", line);
        Assert.Contains("tune-presets.json couldn't be read", line); // whether it's tuned can't be told: nothing starts
        Assert.Equal(tree, Tree(game.InstallPath!));
        Assert.False(Directory.Exists(TrashRoot));
        Assert.Equal("{ not json", File.ReadAllText(TuneFile(fx)));
    }

    [Fact]
    public async Task S19_AGameTunedAfterThisWindowLoadedTheLedger_IsUntunedByUninstall_NotSkipped()
    {
        var game = Game("Uninstall Tuned Elsewhere");
        using var fx = await StartAsync(game, new NvidiaGpuFacts(true, true, "NVIDIA GeForce RTX 5090"));
        game = fx.Vm.SelectedGame!;
        UninstallToTrash(fx);
        var key = LinuxGameLibraryStore.GameKey(game);
        var preset = new TunePreset { Id = "t1", Name = "FPS" };
        preset.Nvidia[TuneItemKeys.FpsLimit] = "60";
        Assert.Empty((await fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset)))!.Failed);
        fx.Vm.TunePresets.ClearGame(key); // this window's view from before the other window tuned it (memory only)
        Assert.Null(fx.Vm.TunedStateFor(game));
        Assert.NotNull(OnDisk(fx, game));

        var line = await fx.Vm.UninstallGameAsync(game);

        Assert.Equal($"{game.DisplayName()} was uninstalled.", line);
        Assert.Null(OnDisk(fx, game)); // untuned, from the ledger read again under the hold
        Assert.False(fx.Library.Load().FpsLimits?.ContainsKey(key) == true);
    }

    /// <summary>A Wine game with its own uninstaller in its prefix; the fake uninstaller removes the game's exe only.</summary>
    private sealed class UninstallerRunner(string exe, Action? meanwhile = null) : IGameUninstallRunner
    {
        public bool Ran { get; private set; }
        public bool OpenUri(string uri) => throw new InvalidOperationException("no store here");
        public bool Start(IReadOnlyList<string> argv) => throw new InvalidOperationException("no store here");
        public Task<int> RunAsync(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken)
        {
            Ran = true;
            meanwhile?.Invoke();
            File.Delete(exe); // the uninstaller ran; a file Tune swapped is left behind
            return Task.FromResult(0);
        }
        public bool IsSteamRunning() => false;
    }

    /// <summary>A Wine game in its prefix with its own uninstaller (Uninstall game's uninstaller route: it runs first, RHI tidies up after).</summary>
    private (DetectedGame Game, string Folder, string Exe) UninstallerGame(string name)
    {
        var prefix = Directory.CreateDirectory(Path.Combine(_root, name + " pfx")).FullName;
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n");
        var folder = Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "GOG Games", name)).FullName;
        File.WriteAllText(Path.Combine(folder, "unins000.exe"), "MZ");
        var exe = Path.Combine(folder, "game.exe");
        File.WriteAllBytes(exe, DlssAutoFollowServiceTests.Pe("1.0.0.0"));
        var wine = Path.Combine(_root, "wine");
        File.WriteAllText(wine, "#!/bin/sh");
        return (new DetectedGame { Name = name, Source = "Wine", InstallPath = folder, BinaryDirectory = folder, ExecutablePath = exe, PrefixPath = prefix, WineBinaryPath = wine },
            folder, exe);
    }

    [Fact]
    public async Task S19_AnUnreadableTuneLedger_RefusesBeforeTheGamesUninstallerRuns()
    {
        var (game, folder, exe) = UninstallerGame("Unreadable Before Uninstaller");
        using var fx = await StartAsync(game, NvidiaGpuFacts.None,
            seed: library => File.WriteAllText(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(library.LibraryPath))!, "config", "tune-presets.json"), "{ not json"));
        game = fx.Vm.SelectedGame!;
        var runner = new UninstallerRunner(exe);
        fx.Vm.GameUninstalls = new GameUninstallService(runner, new FreedesktopTrash(TrashRoot, _ => "/", () => DateTime.Now, "1000"));

        var line = await fx.Vm.UninstallGameAsync(game);

        Assert.StartsWith($"{game.DisplayName()} wasn't uninstalled: Tune's changes couldn't all be put back first.", line);
        Assert.False(runner.Ran); // refused up front: the uninstaller never ran
        Assert.True(File.Exists(exe));
        Assert.True(Directory.Exists(folder));
    }

    [Fact]
    public async Task S19_AGameTunedInAnotherWindowWhileItsUninstallerRuns_IsStillUntuned()
    {
        var (game, folder, exe) = UninstallerGame("Tuned While Uninstalling");
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        var key = LinuxGameLibraryStore.GameKey(game);
        var otherWindow = () =>
        {
            // Not tuned when the uninstall began; another RHI window tunes it meanwhile (only the file knows)
            var file = new TunePresetFile(TuneFile(fx));
            var data = file.Load(out _) ?? new TuneData();
            data.Games[key] = new TunedGameState
            {
                PresetId = "t9", PresetName = "Other window", TunedUtc = DateTime.UtcNow,
                Entries = [new TuneEntry { Kind = TuneEntryKind.Nvidia, Id = "nvidia", State = TuneEntryState.Done, Before = { [TuneItemKeys.FpsLimit] = "" }, After = { [TuneItemKeys.FpsLimit] = "60" } }],
            };
            file.Save(data);
        };
        fx.Vm.GameUninstalls = new GameUninstallService(new UninstallerRunner(exe, otherWindow), new FreedesktopTrash(TrashRoot, _ => "/", () => DateTime.Now, "1000"));
        Assert.Null(fx.Vm.TunedStateFor(game));

        await fx.Vm.UninstallGameAsync(game);

        Assert.Null(OnDisk(fx, game)); // Untune read the ledger again under its hold and settled it
    }

    [Fact]
    public async Task S21_AfterTheUninstallerRan_AnUntuneThatFails_StopsBeforeTheModsAndTheTrash()
    {
        var prefix = Directory.CreateDirectory(Path.Combine(_root, "wine-pfx")).FullName;
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n");
        var folder = Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "GOG Games", "Witcher Tuned")).FullName;
        File.WriteAllText(Path.Combine(folder, "unins000.exe"), "MZ");
        var exe = Path.Combine(folder, "witcher.exe");
        File.WriteAllBytes(exe, DlssAutoFollowServiceTests.Pe("1.0.0.0"));
        var dlss = Path.Combine(folder, "nvngx_dlss.dll");
        File.WriteAllBytes(dlss, DlssAutoFollowServiceTests.Pe("9.9.9.0")); // what Tune's swap left
        var wine = Path.Combine(_root, "wine");
        File.WriteAllText(wine, "#!/bin/sh");
        var game = new DetectedGame { Name = "Witcher Tuned", Source = "Wine", InstallPath = folder, BinaryDirectory = folder, ExecutablePath = exe, PrefixPath = prefix, WineBinaryPath = wine };
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        fx.Vm.GameUninstalls = new GameUninstallService(new UninstallerRunner(exe), new FreedesktopTrash(TrashRoot, _ => "/", () => DateTime.Now, "1000"));
        Assert.Equal(GameUninstallRoute.GameUninstaller, fx.Vm.GameUninstalls.Plan(game)!.Route);
        Restart(fx, game, new TunedGameState
        {
            PresetId = "t1", PresetName = "SR", TunedUtc = DateTime.UtcNow,
            Entries =
            [
                new TuneEntry
                {
                    Kind = TuneEntryKind.Dll, Id = TuneDllSlots.Sr, State = TuneEntryState.Done, Version = "9.9.9",
                    // its pre-Tune copy is gone: putting the file back fails
                    Files = [new TuneFile { Path = dlss, PreSha256 = new string('a', 64), PreCopy = Path.Combine(fx.DataDir, "tune-backups", "gone.bin"), WrittenSha256 = Sha(dlss) }],
                },
            ],
        });

        var line = await fx.Vm.UninstallGameAsync(game);

        Assert.StartsWith($"{game.DisplayName()} wasn't uninstalled: Tune's changes couldn't all be put back first.", line);
        Assert.True(Directory.Exists(folder)); // kept: the user can try again
        Assert.True(File.Exists(dlss));
        Assert.False(Directory.Exists(TrashRoot));
        Assert.Contains(fx.Vm.AllLibraryGames, g => LinuxGameLibraryStore.GameKey(g) == LinuxGameLibraryStore.GameKey(game)); // still listed
        Assert.NotNull(OnDisk(fx, game)); // and its Tune entry stays
    }

    [Fact]
    public async Task Uninstall_TakesTheCustomDllsOut_InItsRemovalOrder()
    {
        var game = Game("Uninstall Custom");
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        UninstallToTrash(fx);
        var source = Path.Combine(fx.Vm.CustomDlls.EnsureFolder(), "SpecialK64.dll");
        File.WriteAllBytes(source, CustomDllDeploymentServiceTests.Dll(0x8664, 0x51));
        Assert.Contains("dxgi.dll", Assert.Single(await fx.Vm.ApplyCustomDllsAsync(game, [new CustomDllChoice("SpecialK64.dll", true, "dxgi.dll")])));
        Assert.NotNull(fx.Records.Find(game, ManagedComponentKind.CustomDll));
        Assert.Contains(ManagedComponentKind.CustomDll, fx.Managed.RemovableComponents(game));

        var line = await fx.Vm.UninstallGameAsync(game);

        Assert.Equal($"{game.DisplayName()} was uninstalled.", line);
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.CustomDll));
        Assert.True(File.Exists(source)); // the folder's own file stays
    }
}
