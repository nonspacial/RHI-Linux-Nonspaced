using RHI.Core.Models;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Launch;
using RHI.Platform.Linux.Paths;

namespace RHI.Core.Tests;

/// <summary>
/// #360 with #341's Uninstall game: BFI Presenter (kind 28) is in the removal order with the other ReShade add-ons (before
/// ReShade), and its remover makes every refusal check before its first write, so a changed add-on refuses the uninstall
/// before anything in the game changes.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class GameUninstallBfiPresenterTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-unin-bfi-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private sealed class FakeRunner : IGameUninstallRunner
    {
        public bool OpenUri(string uri) => true;
        public bool Start(IReadOnlyList<string> argv) => true;
        public Task<int> RunAsync(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken) => Task.FromResult(0);
        public bool IsSteamRunning() => false;
    }

    private static string Hash(string path) => RHI.Core.Deployment.FileHash.Sha256Hex(path);

    private sealed record Shell(ViewModelFixture Fx, DetectedGame Game, string Folder, string Dof, LinuxDeployedFile Bfi);

    /// <summary>Hades in a Steam library (Steam closed: RHI does it all), with DOF Fix and BFI Presenter installed.</summary>
    private async Task<Shell> ShellAsync()
    {
        var steamapps = Directory.CreateDirectory(Path.Combine(_root, "library", "steamapps")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(steamapps, "common", "Hades")).FullName;
        File.WriteAllText(Path.Combine(folder, "Hades.exe"), "MZ");
        File.WriteAllText(Path.Combine(steamapps, "appmanifest_1145360.acf"), "\"AppState\"\n{\n\t\"appid\"\t\t\"1145360\"\n\t\"installdir\"\t\t\"Hades\"\n}\n");
        var prefix = Directory.CreateDirectory(Path.Combine(steamapps, "compatdata", "1145360", "pfx")).FullName;
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n");
        File.WriteAllText(Path.Combine(prefix, "system.reg"), "WINE REGISTRY Version 2\n");
        var fx = await ViewModelFixture.StartAsync(
            [new DetectedGame { Name = "Hades", Source = "Steam", SteamAppId = 1145360, InstallPath = folder, BinaryDirectory = folder, PrefixPath = prefix }]);
        fx.Vm.GameUninstalls = new GameUninstallService(new FakeRunner(), new FreedesktopTrash(Path.Combine(_root, "Trash"), _ => "/", () => DateTime.Now, "1000"));
        var game = fx.Vm.AllLibraryGames.Single();
        var dof = Path.Combine(folder, "dof-fix.asi");
        File.WriteAllText(dof, "dof fix");
        fx.Records.Upsert(Record(game, ManagedComponentKind.DofFix, folder, new LinuxDeployedFile { Path = dof, Sha256 = Hash(dof) }));
        var bfiPath = Path.Combine(folder, "BFIPresenter.addon64");
        File.WriteAllText(bfiPath, "BFI Presenter's DX add-on");
        var bfi = new LinuxDeployedFile { Path = bfiPath, Sha256 = Hash(bfiPath) };
        fx.Records.Upsert(Record(game, ManagedComponentKind.BfiPresenter, folder, bfi));
        return new(fx, game, folder, dof, bfi);
    }

    private static LinuxDeploymentRecord Record(DetectedGame game, ManagedComponentKind kind, string folder, params LinuxDeployedFile[] files) => new()
    {
        GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = kind, BinaryDirectory = folder, Files = [.. files],
    };

    [Fact]
    public async Task AChangedBfiPresenter_RefusesTheUninstall_BeforeAnythingIsRemoved()
    {
        var shell = await ShellAsync();
        using var fx = shell.Fx;
        File.WriteAllText(shell.Bfi.Path, "the add-on, changed outside RHI");

        var blockers = await fx.Managed.RemovalBlockersAsync(shell.Game);
        var line = await fx.Vm.UninstallGameAsync(shell.Game);

        Assert.Contains(blockers, b => b.Component == ManagedComponentKind.BfiPresenter);
        Assert.StartsWith("Hades wasn't uninstalled: RHI couldn't remove all of its mods.", line);
        Assert.True(File.Exists(shell.Dof)); // refused before DOF Fix went
        Assert.True(File.Exists(shell.Bfi.Path));
        Assert.Equal(2, fx.Records.FindAll(shell.Game).Count);
        Assert.True(Directory.Exists(shell.Folder));
    }

    [Fact]
    public async Task AnUnchangedBfiPresenter_PassesThePreCheck_AndGoesWithTheGame()
    {
        var shell = await ShellAsync();
        using var fx = shell.Fx;

        var blockers = await fx.Managed.RemovalBlockersAsync(shell.Game);

        Assert.DoesNotContain(blockers, b => b.Component == ManagedComponentKind.BfiPresenter);
        Assert.True(File.Exists(shell.Bfi.Path)); // the dry run wrote nothing
        Assert.True(LinuxManagedComponentService.RemovalRank(ManagedComponentKind.BfiPresenter)
                    < LinuxManagedComponentService.RemovalRank(ManagedComponentKind.ReShade));
        await fx.Vm.UninstallGameAsync(shell.Game);
        Assert.False(File.Exists(shell.Bfi.Path));
        Assert.Empty(fx.Records.FindAll(shell.Game));
    }
}
