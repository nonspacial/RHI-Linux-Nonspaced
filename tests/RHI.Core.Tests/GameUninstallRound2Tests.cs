using RHI.Core.Models;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Launch;
using RHI.Platform.Linux.Paths;

namespace RHI.Core.Tests;

/// <summary>
/// w15/library review round 2 (S10, #341): where RHI does it all, the pre-check asks each component's own remover whether
/// it would refuse (a dry run of the real removal), so no rule of a remover can be missed and the game is never left half
/// done. RTX Encore under a Bink name checks its file even though the game had one there before; it also refuses while Wine
/// runs in the prefix whether or not its record holds a Wine override. A dependency (ReShade under its add-ons) is not a
/// refusal: the real removal takes the add-ons first.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class GameUninstallRound2Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-unin-r2-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private sealed class FakeRunner : IGameUninstallRunner
    {
        public List<string> Opened { get; } = [];
        public bool OpenUri(string uri) { Opened.Add(uri); return true; }
        public bool Start(IReadOnlyList<string> argv) => true;
        public Task<int> RunAsync(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken) => Task.FromResult(0);
        public bool IsSteamRunning() => false;
    }

    private (string Folder, string Manifest, string Prefix) SteamLibrary()
    {
        var steamapps = Directory.CreateDirectory(Path.Combine(_root, "library", "steamapps")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(steamapps, "common", "Hades")).FullName;
        File.WriteAllText(Path.Combine(folder, "Hades.exe"), "MZ");
        var manifest = Path.Combine(steamapps, "appmanifest_1145360.acf");
        File.WriteAllText(manifest, "\"AppState\"\n{\n\t\"appid\"\t\t\"1145360\"\n\t\"installdir\"\t\t\"Hades\"\n}\n");
        var prefix = Directory.CreateDirectory(Path.Combine(steamapps, "compatdata", "1145360", "pfx")).FullName;
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n");
        File.WriteAllText(Path.Combine(prefix, "system.reg"), "WINE REGISTRY Version 2\n");
        return (folder, manifest, prefix);
    }

    private static string Hash(string path) => RHI.Core.Deployment.FileHash.Sha256Hex(path);

    private async Task<(ViewModelFixture Fx, DetectedGame Game, string Folder, string Manifest, string Dof)> ShellAsync(Func<string, bool>? wineRunning = null)
    {
        var (folder, manifest, prefix) = SteamLibrary();
        var fx = await ViewModelFixture.StartAsync(
            [new DetectedGame { Name = "Hades", Source = "Steam", SteamAppId = 1145360, InstallPath = folder, BinaryDirectory = folder, PrefixPath = prefix }],
            wineRunning: wineRunning);
        fx.Vm.GameUninstalls = new GameUninstallService(new FakeRunner(), new FreedesktopTrash(Path.Combine(_root, "Trash"), _ => "/", () => DateTime.Now, "1000"));
        var game = fx.Vm.AllLibraryGames.Single();
        var dof = Path.Combine(folder, "dof-fix.asi");
        File.WriteAllText(dof, "dof fix");
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.DofFix, BinaryDirectory = folder,
            Files = [new() { Path = dof, Sha256 = Hash(dof) }],
        });
        return (fx, game, folder, manifest, dof);
    }

    /// <summary>RTX Encore as RHI installs it under a Bink name: its proxy at bink2w64.dll, the game's own kept as bink2w64Hooked.dll.</summary>
    private static void EncoreUnderBink(ViewModelFixture fx, DetectedGame game, string folder)
    {
        var bink = Path.Combine(folder, "bink2w64.dll");
        File.WriteAllText(bink, "RTX Encore proxy");
        File.WriteAllText(Path.Combine(folder, "bink2w64Hooked.dll"), "the game's own Bink");
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.RtxEncore, BinaryDirectory = folder,
            Files = [new() { Path = bink, ExistedBeforeInstall = true, Sha256 = Hash(bink) }],
            Metadata = new(StringComparer.OrdinalIgnoreCase) { ["RtxEncore.Name"] = "bink2w64.dll", ["RtxEncore.KeptOriginal"] = "bink2w64Hooked.dll" },
        });
    }

    [Fact]
    public async Task S10_EncoreUnderABinkName_ChangedBySteamVerify_RefusesBeforeDofFixGoes()
    {
        var (fx, game, folder, manifest, dof) = await ShellAsync();
        using var _ = fx;
        EncoreUnderBink(fx, game, folder);
        File.WriteAllText(Path.Combine(folder, "bink2w64.dll"), "the game's own Bink, put back by Steam's Verify files");

        var line = await fx.Vm.UninstallGameAsync(game);

        Assert.StartsWith("Hades wasn't uninstalled: RHI couldn't remove all of its mods.", line);
        Assert.Contains("RTX Encore", line);
        Assert.True(File.Exists(dof)); // nothing removed: not half done
        Assert.Equal(new[] { ManagedComponentKind.DofFix, ManagedComponentKind.RtxEncore }.Order(), fx.Records.FindAll(game).Select(r => r.Component).Order());
        Assert.True(File.Exists(manifest));
        Assert.True(Directory.Exists(folder));
        Assert.False(Directory.Exists(Path.Combine(_root, "Trash")));
    }

    [Fact]
    public async Task S10_EncoreRefusesWhileWineRunsInThePrefix_EvenWithoutAWineOverrideOnRecord()
    {
        var running = false;
        var (fx, game, folder, manifest, dof) = await ShellAsync(_ => running);
        using var _ = fx;
        EncoreUnderBink(fx, game, folder); // unchanged, and its record holds no Wine override
        running = true; // a wineserver runs for the game's prefix

        var line = await fx.Vm.UninstallGameAsync(game);

        Assert.StartsWith("Hades wasn't uninstalled: RHI couldn't remove all of its mods.", line);
        Assert.True(File.Exists(dof));
        Assert.Equal(2, fx.Records.FindAll(game).Count);
        Assert.True(File.Exists(manifest));
    }

    /// <summary>Every file and folder under <paramref name="roots"/> with its content hash (links as their target).</summary>
    private static string[] Tree(params string[] roots)
        => roots.Where(Directory.Exists)
            .SelectMany(root => Directory.EnumerateFileSystemEntries(root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
            .Order(StringComparer.Ordinal)
            .Select(path => File.Exists(path) ? path + " " + Hash(path) : path + "/")
            .ToArray();

    [Fact]
    public async Task S10_TheDryRunChangesNothing_AndADependencyIsNoRefusal()
    {
        var (fx, game, folder, _, dof) = await ShellAsync();
        using var _ = fx;
        EncoreUnderBink(fx, game, folder); // unchanged: Encore would go
        // ReShade under DOF Fix (one of its add-ons): its removal refuses while DOF Fix is there, and the real removal takes
        // DOF Fix first, so the dry run must not count that as a refusal.
        var dxgi = Path.Combine(folder, "dxgi.dll");
        File.WriteAllText(dxgi, "ReShade");
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.ReShade, BinaryDirectory = folder,
            Files = [new() { Path = dxgi, Sha256 = Hash(dxgi) }],
        });
        var before = Tree(fx.Root, _root);

        var blockers = await fx.Managed.RemovalBlockersAsync(game);

        Assert.Empty(blockers);
        Assert.Equal(before, Tree(fx.Root, _root)); // not a file, folder, journal entry or record changed
        Assert.Equal(3, fx.Records.FindAll(game).Count);
        Assert.True(File.Exists(dof));
    }

    [Fact]
    public async Task S10_ADependencyKeptByARefusal_StillBlocks()
    {
        var (fx, game, folder, _, dof) = await ShellAsync();
        using var _ = fx;
        File.WriteAllText(dof, "DOF Fix, changed by the user"); // DOF Fix refuses, so ReShade under it can't go either
        var dxgi = Path.Combine(folder, "dxgi.dll");
        File.WriteAllText(dxgi, "ReShade");
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.ReShade, BinaryDirectory = folder,
            Files = [new() { Path = dxgi, Sha256 = Hash(dxgi) }],
        });

        var blockers = await fx.Managed.RemovalBlockersAsync(game);

        Assert.Equal(new[] { ManagedComponentKind.DofFix, ManagedComponentKind.ReShade }.Order(), blockers.Select(b => b.Component).Order());
        Assert.Contains(blockers, b => b.Component == ManagedComponentKind.ReShade && b.Reason.Contains("first", StringComparison.Ordinal));
        Assert.Equal(2, fx.Records.FindAll(game).Count);
    }
}
