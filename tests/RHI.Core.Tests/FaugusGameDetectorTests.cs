using System.Text.Json;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Detection;
using RHI.Platform.Linux.Launch;

namespace RHI.Core.Tests;

/// <summary>
/// GitHub #8 (pedroribeiro1718): Faugus Launcher's games from its own games.json (Faugus' source: faugus/path_manager.py and
/// faugus/runner.py). Each entry's own prefix (made or not), a native Linux entry kept native, Faugus starting the game
/// (native or Flatpak), and the routes that follow from the source: hand-off, the D3DCompiler tool, uninstall, the
/// prefixes the Wine scan leaves to Faugus.
/// </summary>
public sealed class FaugusGameDetectorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rhi-faugus-" + Guid.NewGuid().ToString("N"));
    private string Home => Path.Combine(_root, "home");

    public FaugusGameDetectorTests() => Directory.CreateDirectory(Path.Combine(_root, "home"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private string Exe(string folder, string name = "Game.exe")
    {
        var dir = Directory.CreateDirectory(Path.Combine(Home, "Games", folder)).FullName;
        var exe = Path.Combine(dir, name);
        File.WriteAllText(exe, "MZ");
        return exe;
    }

    private string Registry(string path, params object[] entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(entries));
        return path;
    }

    private string DataRegistry => Path.Combine(Home, ".local", "share", "faugus-launcher", "games.json");

    private IReadOnlyList<FaugusGameDetector.Registry> Registries => FaugusGameDetector.Registries(Home, Path.Combine(Home, ".local", "share"), Path.Combine(Home, ".config"));

    private static void MakePrefix(string prefix, string? configInfo = null)
    {
        Directory.CreateDirectory(Path.Combine(prefix, "drive_c"));
        File.WriteAllText(Path.Combine(prefix, "system.reg"), "WINE REGISTRY Version 2");
        if (configInfo is not null) File.WriteAllText(Path.Combine(prefix, "config_info"), configInfo);
    }

    /// <summary>The PR's test: a prefix Faugus has not made yet, then the same entry once the game ran (its Proton read from it).</summary>
    [Fact]
    public void FaugusDetector_ListsAnUncreatedPrefix_ThenEnrichesItAfterFirstLaunch()
    {
        var exe = Exe("Faugus Demo");
        var plannedPrefix = Path.Combine(_root, "configured-elsewhere", "prefix");
        Registry(DataRegistry, new { title = "Faugus Demo", gameid = "faugus-demo", path = exe, prefix = plannedPrefix, runner = "Proton-CachyOS Latest" });

        var before = Assert.Single(FaugusGameDetector.DetectIn(Registries, Home, nativeOnPath: true, flatpakOnPath: false, default));
        Assert.Equal("Faugus", before.Source);
        Assert.Null(before.PrefixPath);
        Assert.Equal(FaugusGameDetector.PrefixNotCreatedRunner, before.Runner);
        Assert.Equal("faugus-launcher --game 'faugus-demo'", before.LaunchCommand);

        var runtime = Directory.CreateDirectory(Path.Combine(_root, "runtimes", "Proton-Custom", "files", "bin")).FullName;
        File.WriteAllText(Path.Combine(runtime, "wine"), "");
        File.WriteAllText(Path.Combine(runtime, "wineserver"), "");
        File.WriteAllText(Path.Combine(_root, "runtimes", "Proton-Custom", "proton"), "");
        MakePrefix(plannedPrefix, "Proton-Custom\n" + Path.Combine(_root, "runtimes", "Proton-Custom", "files", "share", "fonts") + "/\n");

        var after = Assert.Single(FaugusGameDetector.DetectIn(Registries, Home, nativeOnPath: true, flatpakOnPath: false, default));
        Assert.Equal(plannedPrefix, after.PrefixPath);
        Assert.Equal("Faugus Proton", after.Runner);
        Assert.Equal("Proton-Custom", after.CompatibilityTool);
        Assert.Equal("proton", after.CompatibilityLayerType);
        Assert.Equal(Path.Combine(runtime, "wine"), after.WineBinaryPath);
    }

    /// <summary>Owner rule: a Faugus "Linux-Native" game is a native Linux game, so RHI never puts Windows DLLs into it.</summary>
    [Fact]
    public void LinuxNativeEntry_IsNativeLinux_WithNoPrefix()
    {
        var elf = Exe("Native Game", "game.x86_64");
        var prefix = Path.Combine(Home, "Faugus", "native-game");
        MakePrefix(prefix);
        Registry(DataRegistry, new { title = "Native Game", gameid = "native-game", path = elf, prefix, runner = "Linux-Native" });

        var game = Assert.Single(FaugusGameDetector.DetectIn(Registries, Home, true, false, default));

        Assert.True(GameRunners.IsNativeLinux(game));
        Assert.Null(game.PrefixPath);
        Assert.Null(game.CompatibilityLayerType);
    }

    /// <summary>
    /// The Flatpak's list launches through the Flatpak (what Faugus writes into its own shortcuts); the older config-folder
    /// list is read; ~ and $HOME expand; a Steam-runner entry (an app id, Steam lists it) and a missing file are skipped.
    /// </summary>
    [Fact]
    public void FlatpakAndLegacyLists_AreRead_WithTheirOwnLaunchCommands()
    {
        var flatpakExe = Exe("Flatpak Game");
        var legacyExe = Exe("Legacy Game");
        Registry(Path.Combine(Home, ".var", "app", FaugusGameDetector.FlatpakId, "data", "faugus-launcher", "games.json"),
            new { title = "Flatpak Game", gameid = "flatpak-game", path = "~/Games/Flatpak Game/Game.exe", prefix = "$HOME/Faugus/flatpak-game" },
            new { title = "Steam Game", gameid = "steam-game", path = "1145360", runner = "Steam" });
        Registry(Path.Combine(Home, ".config", "faugus-launcher", "games.json"),
            new { title = "Legacy Game", gameid = "legacy-game", path = legacyExe, prefix = "${HOME}/Faugus/legacy-game" },
            new { title = "Gone", gameid = "gone", path = Path.Combine(Home, "Games", "Gone", "Gone.exe") });

        var games = FaugusGameDetector.DetectIn(Registries, Home, nativeOnPath: false, flatpakOnPath: true, default);

        Assert.Equal(["Legacy Game", "Flatpak Game"], games.Select(g => g.Name));
        var flatpak = games.Single(g => g.Name == "Flatpak Game");
        Assert.Equal(flatpakExe, flatpak.ExecutablePath);
        Assert.Equal($"flatpak run --command=/app/bin/faugus-launcher {FaugusGameDetector.FlatpakId} --game 'flatpak-game'", flatpak.LaunchCommand);
        Assert.Null(games.Single(g => g.Name == "Legacy Game").LaunchCommand); // the native Faugus is not on PATH
        Assert.Contains(Path.Combine(Home, "Faugus", "legacy-game"), FaugusGameDetector.KnownPrefixes(Registries, Home));
    }

    /// <summary>The Wine scan leaves Faugus' prefixes to Faugus: one its list names under ~/Games, and any under ~/Faugus.</summary>
    [Fact]
    public async Task WineScan_SkipsFaugusPrefixes()
    {
        var exe = Exe("Listed Game");
        var listed = Path.Combine(Home, "Games", "faugus-prefixes", "listed");
        var own = Path.Combine(Home, "Games", "mine");
        foreach (var prefix in new[] { listed, own })
        {
            MakePrefix(prefix);
            File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2");
            var program = Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "Games", "Thing")).FullName;
            File.WriteAllBytes(Path.Combine(program, "Thing.exe"), [0x4D, 0x5A]);
        }
        Registry(DataRegistry, new { title = "Listed Game", gameid = "listed", path = exe, prefix = listed });

        var owned = LauncherOwnedPrefixes.Load(Home, [], Path.Combine(Home, ".local", "share"));
        Assert.True(owned.Owns(listed));
        Assert.True(owned.Owns(Path.Combine(Home, "Faugus", "anything")));
        Assert.False(owned.Owns(own));

        var games = await new WinePrefixDetector(Home, [], Path.Combine(Home, ".local", "share")).DetectAsync();
        Assert.DoesNotContain(games, g => g.PrefixPath is { } p && p.StartsWith(listed, StringComparison.Ordinal));
    }

    /// <summary>
    /// Fix round 1 C12: one scan reads each games.json once (the Faugus detector and the Wine scan's owned prefixes share the
    /// parse), and a changed list is read again. The test constructor never reads the real ~/.config list.
    /// </summary>
    [Fact]
    public async Task OneScan_ParsesEachListOnce_AndAChangedListAgain()
    {
        var exe = Exe("Parsed Game");
        var prefix = Path.Combine(Home, "Games", "faugus-prefixes", "parsed");
        Registry(DataRegistry, new { title = "Parsed Game", gameid = "parsed", path = exe, prefix });
        Assert.Single(FaugusGameDetector.DetectIn(Registries, Home, nativeOnPath: true, flatpakOnPath: false, default),
            g => g.Name == "Parsed Game");
        Assert.Contains(prefix, FaugusGameDetector.KnownPrefixes(Registries, Home));
        await new WinePrefixDetector(Home, [], Path.Combine(Home, ".local", "share")).DetectAsync();
        Assert.Equal(1, FaugusGameDetector.ParsesOf(DataRegistry));

        Registry(DataRegistry, new { title = "Parsed Game", gameid = "parsed", path = exe, prefix },
            new { title = "Second Game", gameid = "second", path = exe, prefix = prefix + "-2" });
        File.SetLastWriteTimeUtc(DataRegistry, DateTime.UtcNow.AddSeconds(5));
        Assert.Contains(prefix + "-2", FaugusGameDetector.KnownPrefixes(Registries, Home));
        Assert.Equal(2, FaugusGameDetector.ParsesOf(DataRegistry));
    }

    /// <summary>Faugus starts its games (a hand-off, as Lutris'); its prefixes take the D3DCompiler tool through Faugus' Wine; uninstall opens Faugus.</summary>
    [Theory]
    [InlineData("faugus-launcher --game 'x'", false)]
    [InlineData("flatpak run --command=/app/bin/faugus-launcher io.github.Faugus.faugus-launcher --game 'x'", true)]
    [InlineData(null, false)]
    public void FaugusSource_RoutesThroughFaugus(string? command, bool flatpak)
    {
        var exe = Exe("Routed Game");
        var game = new DetectedGame
        {
            Name = "Routed Game", Source = FaugusGameDetector.SourceName, InstallPath = Path.GetDirectoryName(exe)!, ExecutablePath = exe,
            LaunchCommand = command, Runner = "Faugus Proton",
        };

        Assert.Equal(LaunchHandoff.Other, LaunchHandoffClassifier.Classify(game));
        Assert.True(D3DCompilerToolInstaller.IsLauncherManagedPrefix(game));
        var plan = new GameUninstallService(new NoRunner()).Plan(game)!;
        Assert.Equal(GameUninstallRoute.FaugusClient, plan.Route);
        Assert.Equal("Faugus", plan.Route.Launcher());
        Assert.False(plan.Route.RhiDoesItAll());
        Assert.Equal(flatpak ? ["flatpak", "run", "--command=/app/bin/faugus-launcher", FaugusGameDetector.FlatpakId] : ["faugus-launcher"],
            plan.Launcher);
    }

    private sealed class NoRunner : IGameUninstallRunner
    {
        public bool OpenUri(string uri) => true;
        public bool Start(IReadOnlyList<string> argv) => true;
        public Task<int> RunAsync(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken) => Task.FromResult(0);
        public bool IsSteamRunning() => false;
    }
}
