using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Detection;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>#119: games inside a Lutris launcher's prefix get their own cards, launched via the launcher.</summary>
public sealed class LutrisLauncherPrefixGamesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rhi-lutris-launcher-" + Guid.NewGuid().ToString("N"));
    private string Home => Path.Combine(_root, "home");
    private string ConfigRoot => Path.Combine(Home, ".local", "share", "lutris", "games");

    public LutrisLauncherPrefixGamesTests() => Directory.CreateDirectory(ConfigRoot);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public void UbisoftPrefix_ListsEachLibraryGame_LaunchedThroughTheLauncher()
    {
        var prefix = Prefix("ubisoft-connect");
        var launcherDir = Path.Combine(prefix, "drive_c", "Program Files (x86)", "Ubisoft", "Ubisoft Game Launcher");
        Pe(launcherDir, "UbisoftConnect.exe");
        Pe(launcherDir, "UbisoftExtension.exe", 8192);
        var farCry = Path.Combine(launcherDir, "games", "Far Cry 6");
        var farCryExe = Pe(Path.Combine(farCry, "bin"), "FarCry6.exe", 4096);
        Pe(Path.Combine(farCry, "Support"), "CrashSender.exe");
        var pop = Path.Combine(launcherDir, "games", "Prince of Persia The Lost Crown");
        Pe(pop, "TheLostCrown.exe", 4096);
        // Launcher support apps and Proton's Steam stub are not library games.
        Pe(Path.Combine(prefix, "drive_c", "Program Files (x86)", "Ubisoft", "Ubisoft Game Launcher Core"), "UpcElevationService.exe");
        Pe(Path.Combine(prefix, "drive_c", "Program Files (x86)", "Steam"), "steam.exe");
        Pe(Path.Combine(prefix, "drive_c", "Program Files", "Common Files", "Thing"), "Thing.exe");
        Config("ubisoft-connect-1763420553", $"""
            game:
              exe: drive_c/Program Files (x86)/Ubisoft/Ubisoft Game Launcher/UbisoftConnect.exe
              prefix: {prefix}
            name: Ubisoft Connect
            wine:
              version: ge-proton
            """);

        var games = Detect().ToDictionary(g => g.Name);

        Assert.Equal(["Far Cry 6", "Prince of Persia The Lost Crown", "Ubisoft Connect"], games.Keys.Order());
        var launcher = games["Ubisoft Connect"];
        Assert.Null(launcher.ParentLauncherName);
        var game = games["Far Cry 6"];
        Assert.Equal(farCry, game.InstallPath);
        Assert.Equal(farCryExe, game.ExecutablePath);
        Assert.Equal(prefix, game.PrefixPath);
        Assert.Equal("Lutris", game.Source);
        Assert.Equal("lutris 'lutris:rungame/ubisoft-connect'", game.LaunchCommand);
        Assert.Equal(launcher.LaunchCommand, game.LaunchCommand);
        Assert.Equal("ge-proton", game.CompatibilityTool);
        Assert.Equal(launcher.Runner, game.Runner);
        Assert.Equal("Ubisoft Connect", game.ParentLauncherName);

        // The launcher stays the launch target; the game folder stays the confirmed patch target.
        LinuxGameIdentityService.ApplyDetectedIdentity(game);
        Assert.Equal("Ubisoft", game.LaunchProvider);
        Assert.True(game.HasConfirmedPatchTarget);
        Assert.Equal(farCryExe, game.ExecutablePath);
        Assert.Equal(Path.GetDirectoryName(farCryExe), game.BinaryDirectory);
    }

    [Fact]
    public void GameConfigSortingBeforeTheLauncher_IsNotTheParent()
    {
        // fix-119 review major: a game in the launcher's library with its own Lutris config, whose file
        // name sorts first, must not become the launcher every other library game is started through.
        var prefix = Prefix("ubisoft-connect");
        var launcherDir = Path.Combine(prefix, "drive_c", "Program Files (x86)", "Ubisoft", "Ubisoft Game Launcher");
        Pe(launcherDir, "UbisoftConnect.exe");
        var farCry = Path.Combine(launcherDir, "games", "Far Cry 6");
        var farCryExe = Pe(Path.Combine(farCry, "bin"), "FarCry6.exe", 4096);
        var pop = Path.Combine(launcherDir, "games", "Prince of Persia The Lost Crown");
        Pe(pop, "TheLostCrown.exe", 4096);
        Config("far-cry-6-1700000000", $"game:\n  exe: {farCryExe}\n  prefix: {prefix}\nname: Far Cry 6\nwine:\n  version: ge-proton\n");
        Config("ubisoft-connect-1763420553", $"game:\n  exe: drive_c/Program Files (x86)/Ubisoft/Ubisoft Game Launcher/UbisoftConnect.exe\n  prefix: {prefix}\nname: Ubisoft Connect\nwine:\n  version: ge-proton\n");

        var games = Detect();

        Assert.Equal(["Far Cry 6", "Prince of Persia The Lost Crown", "Ubisoft Connect"], games.Select(g => g.Name).Order());
        var popCard = games.Single(g => g.Name == "Prince of Persia The Lost Crown");
        Assert.Equal("lutris 'lutris:rungame/ubisoft-connect'", popCard.LaunchCommand);
        Assert.Equal("Ubisoft Connect", popCard.ParentLauncherName); // what the Play tooltip names
        // Far Cry 6 keeps its own Lutris card and command; the prefix scan does not list it again.
        var farCryCard = Assert.Single(games, g => g.Name == "Far Cry 6");
        Assert.Null(farCryCard.ParentLauncherName);
        Assert.Equal("lutris 'lutris:rungame/far-cry-6'", farCryCard.LaunchCommand);
        Assert.Equal(farCryExe, farCryCard.ExecutablePath);
    }

    [Fact]
    public void OnlyGameConfigsShareThePrefix_NoOtherLibraryGamesAreListed()
    {
        var prefix = Prefix("ubisoft-connect");
        var launcherDir = Path.Combine(prefix, "drive_c", "Program Files (x86)", "Ubisoft", "Ubisoft Game Launcher");
        Pe(launcherDir, "UbisoftConnect.exe");
        var farCryExe = Pe(Path.Combine(launcherDir, "games", "Far Cry 6", "bin"), "FarCry6.exe", 4096);
        Pe(Path.Combine(launcherDir, "games", "Prince of Persia The Lost Crown"), "TheLostCrown.exe", 4096);
        Config("far-cry-6-1700000000", $"game:\n  exe: {farCryExe}\n  prefix: {prefix}\nname: Far Cry 6\n");

        Assert.Equal(["Far Cry 6"], Detect().Select(g => g.Name));
    }

    [Fact]
    public void ParentLauncherCard_ShowsNoGraphicsApi_ItsGamesKeepTheirs()
    {
        // #148: a launcher RHI does not know by exe name, bundling a CEF Vulkan loader. As the parent of library
        // games it is no patch target, so its card shows Unknown instead of Vulkan High; its game is unaffected.
        var prefix = Prefix("acme");
        var launcherDir = Path.Combine(prefix, "drive_c", "Program Files (x86)", "Acme", "Acme Launcher");
        Pe(launcherDir, "AcmeLauncher.exe", 4096);
        File.WriteAllText(Path.Combine(launcherDir, "vulkan-1.dll"), "MZ vkCreateInstance");
        var gameExe = Pe(Path.Combine(prefix, "drive_c", "Games", "Acme Quest"), "AcmeQuest.exe", 4096);
        Config("acme-launcher-1763437958", $"game:\n  exe: drive_c/Program Files (x86)/Acme/Acme Launcher/AcmeLauncher.exe\n  prefix: {prefix}\nname: Acme Launcher\n");

        var games = Detect().ToDictionary(g => g.Name);
        foreach (var card in games.Values)
        {
            LinuxGameIdentityService.ApplyDetectedIdentity(card);
            DetectionHelpers.ApplyRuntimeMetadata(card, GameFileIndexer.Build(card.InstallPath, 8));
        }

        var launcher = games["Acme Launcher"];
        Assert.True(launcher.RequiresExplicitPatchTarget);
        Assert.False(launcher.HasConfirmedPatchTarget);
        Assert.Equal((GraphicsApi.Unknown, GraphicsApiConfidence.Unknown), (launcher.GraphicsApi, launcher.GraphicsApiConfidence));
        var game = games["Acme Quest"];
        Assert.Equal("Acme Launcher", game.ParentLauncherName);
        Assert.True(game.HasConfirmedPatchTarget);
        Assert.Equal(gameExe, game.ExecutablePath);
    }

    [Fact]
    public void SeveralLauncherConfigs_TheOneWhoseExeResolvesIsTheParent()
    {
        var prefix = Prefix("battlenet");
        var launcherDir = Path.Combine(prefix, "drive_c", "Program Files (x86)", "Battle.net");
        Pe(launcherDir, "Battle.net Launcher.exe");
        Pe(Path.Combine(prefix, "drive_c", "Games", "Diablo IV"), "Diablo IV.exe", 4096);
        // Sorts first but its exe is gone: the launcher found by scanning is not what rungame starts.
        Config("aaa-broken-1700000000", $"game:\n  exe: {launcherDir}/Old.exe\n  prefix: {prefix}\nname: Broken\n");
        Config("battlenet-1763437958", $"game:\n  exe: drive_c/Program Files (x86)/Battle.net/Battle.net Launcher.exe\n  prefix: {prefix}\nname: Battle.net\n");

        var games = Detect();

        Assert.Contains(games, g => g.Name == "Broken"); // listed, so it competes for the parent role
        var game = Assert.Single(games, g => g.ParentLauncherName is not null);
        Assert.Equal("Battle.net", game.ParentLauncherName);
        Assert.Equal("lutris 'lutris:rungame/battlenet'", game.LaunchCommand);
    }

    [Fact]
    public void BattleNetVersionFolders_AreNeverListedAsGames()
    {
        // #346 (upstream 2.9.6.4 5fc55d0): the Battle.net launcher's own version folders (Battle.net.17438) showed up as
        // games. Here the launcher keeps its client in them, beside a game in its default library.
        var prefix = Prefix("battlenet");
        var launcherDir = Path.Combine(prefix, "drive_c", "Program Files (x86)", "Battle.net");
        Pe(launcherDir, "Battle.net Launcher.exe");
        Pe(Path.Combine(launcherDir, "Battle.net.17438"), "Battle.net.exe", 8192);
        Pe(Path.Combine(launcherDir, "Battle.net.17477"), "Battle.net.exe", 8192);
        Pe(Path.Combine(prefix, "drive_c", "Games", "Diablo IV"), "Diablo IV.exe", 4096);
        Config("battlenet-1763437958", $"game:\n  exe: drive_c/Program Files (x86)/Battle.net/Battle.net Launcher.exe\n  prefix: {prefix}\nname: Battle.net\n");

        var names = Detect().Select(g => g.Name).Order().ToArray();

        Assert.Equal(["Battle.net", "Diablo IV"], names);
    }

    [Fact]
    public void GameOutsideTheLibraries_SortingFirst_IsNotTheParent_WhenAKnownClientSharesThePrefix()
    {
        // w2-launch review, minor 7: a GOG offline install in drive_c/GOG Games sharing Galaxy's prefix sorted first,
        // so it became the launcher every library game is started through, and lost its own patch target and API.
        var prefix = Prefix("gog");
        Pe(Path.Combine(prefix, "drive_c", "Program Files (x86)", "GOG Galaxy"), "GalaxyClient.exe");
        var witcherExe = Pe(Path.Combine(prefix, "drive_c", "GOG Games", "The Witcher 3"), "witcher3.exe", 4096);
        Pe(Path.Combine(prefix, "drive_c", "Games", "Cyberpunk 2077"), "Cyberpunk2077.exe", 4096);
        Config("aaa-the-witcher-3-1700000000", $"game:\n  exe: {witcherExe}\n  prefix: {prefix}\nname: The Witcher 3\n");
        Config("gog-galaxy-1763437958", $"game:\n  exe: drive_c/Program Files (x86)/GOG Galaxy/GalaxyClient.exe\n  prefix: {prefix}\nname: GOG Galaxy\n");

        var games = Detect().ToDictionary(g => g.Name);

        Assert.Equal(["Cyberpunk 2077", "GOG Galaxy", "The Witcher 3"], games.Keys.Order());
        var libraryGame = games["Cyberpunk 2077"];
        Assert.Equal("GOG Galaxy", libraryGame.ParentLauncherName);
        Assert.Equal("lutris 'lutris:rungame/gog-galaxy'", libraryGame.LaunchCommand);
        Assert.True(games["GOG Galaxy"].RequiresExplicitPatchTarget);
        var witcher = games["The Witcher 3"];
        Assert.Null(witcher.ParentLauncherName);
        Assert.False(witcher.RequiresExplicitPatchTarget);
        Assert.Equal(witcherExe, witcher.ExecutablePath);
    }

    [Fact]
    public async Task BattleNetPrefix_TwoConfigs_ListGamesOnceAndKeepOneLauncherCard()
    {
        var prefix = Prefix("battlenet");
        var launcherDir = Path.Combine(prefix, "drive_c", "Program Files (x86)", "Battle.net");
        var launcherExe = Pe(launcherDir, "Battle.net Launcher.exe");
        Pe(launcherDir, "Battle.net.exe", 8192);
        var outer = Path.Combine(prefix, "drive_c", "Games", "The Outer Worlds 2");
        Pe(outer, "TheOuterWorlds2.exe");
        var shipping = Pe(Path.Combine(outer, "Arkansas", "Binaries", "Win64"), "TheOuterWorlds2-Win64-Shipping.exe", 8192);
        // Folded `exe:` as Lutris writes long values, and an installer script with its own `wine:`.
        Config("battlenet-1763437958", $"""
            game:
              arch: win64
              exe: {launcherDir}/Battle.net
                Launcher.exe
              prefix: {prefix}
              working_dir: {prefix}/drive_c/Games
            name: battle.net
            wine:
              version: GE-Proton10-29
            """);
        Config("battlenet-1774722738", $"""
            game:
              exe: drive_c/Program Files (x86)/Battle.net/Battle.net Launcher.exe
              prefix: {prefix}
            name: Battle.net
            script:
              wine:
                overrides:
                  locationapi: d
            wine:
              version: ge-proton
            """);

        var raw = Detect();

        var launchers = raw.Where(g => g.ParentLauncherName is null).ToArray();
        Assert.All(launchers, g => Assert.Equal(launcherExe, g.ExecutablePath));
        Assert.Equal(["GE-Proton10-29", "ge-proton"], launchers.Select(g => g.CompatibilityTool!).Order(StringComparer.Ordinal));
        var game = Assert.Single(raw, g => g.ParentLauncherName is not null);
        Assert.Equal(outer, game.InstallPath);
        Assert.Equal(shipping, game.ExecutablePath);
        Assert.Equal("battle.net", game.ParentLauncherName); // first by file name: same slug, so the older timestamp
        Assert.Equal("GE-Proton10-29", game.CompatibilityTool);
        Assert.Equal("lutris 'lutris:rungame/battlenet'", game.LaunchCommand);

        var library = await new GameLibraryScanner([new FixedDetector(raw)]).ScanAsync();
        Assert.Equal(["battle.net", "The Outer Worlds 2"], library.Select(g => g.Name));
        Assert.Null(library[0].ParentLauncherName);
        Assert.Equal("battle.net", library[1].ParentLauncherName);
    }

    [Fact]
    public void GameWithItsOwnLutrisEntry_StaysOneCard()
    {
        var prefix = Prefix("battlenet");
        Pe(Path.Combine(prefix, "drive_c", "Program Files (x86)", "Battle.net"), "Battle.net Launcher.exe");
        // A GDK package copy holding only the launch stub: no game executable, so no card.
        Pe(Path.Combine(prefix, "drive_c", "Games", "Blue Prince", "Content"), "gamelaunchhelper.exe", 8192);
        // The same game folder reached through a link is the same game: no second card.
        var other = Path.Combine(Home, "Games", "other-game");
        Pe(other, "Other.exe");
        Directory.CreateSymbolicLink(Path.Combine(prefix, "drive_c", "Games", "Other"), other);
        var blue = Path.Combine(Home, "Games", "blue-prince-xodus");
        Pe(blue, "BLUE PRINCE.exe");
        var wrapper = Path.Combine(Home, ".local", "bin", "blue-prince-xodus-launch");
        Directory.CreateDirectory(Path.GetDirectoryName(wrapper)!);
        File.WriteAllText(wrapper, "#!/bin/sh\n");
        Config("battlenet-1763437958", $"game:\n  exe: drive_c/Program Files (x86)/Battle.net/Battle.net Launcher.exe\n  prefix: {prefix}\nname: Battle.net\n");
        Config("blue-prince-1763483489", $"game:\n  exe: {wrapper}\n  working_dir: {blue}\nname: Blue Prince\n");
        Config("other-1700000000", $"game:\n  exe: {other}/Other.exe\nname: Other\n");

        var games = Detect();

        Assert.Equal(["Battle.net", "Blue Prince", "Other"], games.Select(g => g.Name).Order());
        Assert.Equal(blue, games.Single(g => g.Name == "Blue Prince").InstallPath);
    }

    [Fact]
    public void FoldedPrefix_EveryPrefixTheWineDetectorSkips_IsListedByLutris()
    {
        // fix-50 review minor 1: a long prefix folded onto two lines must be read in full by both.
        var prefix = Prefix("My Long Launcher Prefix");
        Pe(Path.Combine(prefix, "drive_c", "Program Files", "Store"), "Store.exe");
        var gameDir = Path.Combine(prefix, "drive_c", "Program Files", "EA Games", "Game A");
        var gameExe = Pe(Path.Combine(gameDir, "bin"), "GameA.exe", 4096);
        Config("store-1700000000", $"""
            game:
              exe: drive_c/Program Files/Store/Store.exe
              prefix: {Path.Combine(Home, "Games", "My Long")}
                Launcher Prefix
            name: Store
            """);

        var games = Detect();
        var owned = LauncherOwnedPrefixes.Load(Home, [ConfigRoot]);

        Assert.True(owned.Owns(prefix));
        Assert.All(games, g => Assert.Equal(prefix, g.PrefixPath));
        Assert.Equal(["Game A", "Store"], games.Select(g => g.Name).Order());
        Assert.Equal(gameExe, games.Single(g => g.Name == "Game A").ExecutablePath);
    }

    private IReadOnlyList<DetectedGame> Detect() => LutrisGameDetector.DetectIn([ConfigRoot], Home, CancellationToken.None);

    private string Prefix(string name)
    {
        var prefix = Path.Combine(Home, "Games", name);
        Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "windows"));
        Directory.CreateDirectory(Path.Combine(prefix, "dosdevices"));
        File.WriteAllText(Path.Combine(prefix, "system.reg"), "");
        return prefix;
    }

    private static string Pe(string directory, string name, int bytes = 64)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        var data = new byte[bytes];
        data[0] = (byte)'M';
        data[1] = (byte)'Z';
        File.WriteAllBytes(path, data);
        return path;
    }

    private void Config(string stem, string yaml) => File.WriteAllText(Path.Combine(ConfigRoot, stem + ".yml"), yaml);

    private sealed class FixedDetector(IReadOnlyList<DetectedGame> games) : IGameDetector
    {
        public string Name => "Lutris";
        public Task<IReadOnlyList<DetectedGame>> DetectAsync(CancellationToken cancellationToken = default) => Task.FromResult(games);
    }
}
