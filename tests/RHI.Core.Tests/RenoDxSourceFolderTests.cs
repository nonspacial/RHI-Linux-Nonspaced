using System.Net;
using System.Text;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Detection;

namespace RHI.Core.Tests;

/// <summary>
/// #286 (upstream <c>ApplySourceEngineFolders</c>): a game of the Source engine database installs where its engine is (bin
/// for a 32-bit game, bin/win64 for Garry's Mod), while its patch target is automatic and the manifest names no folder; the
/// analysis keeps it there; what RHI installed beside the executable before moves there; ReShade's name is d3d9.dll.
/// </summary>
public sealed class RenoDxSourceFolderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rhi-renodx-source-folder-" + Guid.NewGuid().ToString("N"));

    public RenoDxSourceFolderTests() => Directory.CreateDirectory(_root);

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    [Fact]
    public async Task TheScan_PutsASourceGamesInstallFolderWhereItsEngineIs_AndLeavesOtherGamesAlone()
    {
        var hl2 = SourceGame("Counter-Strike: Source", "hl2.exe", 0x014C);
        var sixtyFour = SourceGame("Black Mesa", "bms.exe", 0x8664);
        var other = SourceGame("Not A Source Game", "game.exe", 0x014C);
        var manifestFolder = SourceGame("Half Life 2", "hl2.exe", 0x014C);
        var inner = Directory.CreateDirectory(Path.Combine(manifestFolder.InstallPath, "hl2", "bin")).FullName; // a Source layout there too
        File.WriteAllText(Path.Combine(inner, "engine.dll"), "MZ");
        PeArchitectureDetectorTests.WritePe(Path.Combine(manifestFolder.InstallPath, "hl2", "hl2.exe"), 0x014C);

        var result = await Policy("""{ "version": 3, "installPathOverrides": { "Half Life 2": "hl2" } }""")
            .ApplyAsync([hl2, sixtyFour, other, manifestFolder]);

        Assert.Equal(4, result.Count);
        Assert.Equal("bin", hl2.SourceEngineFolder);
        Assert.Equal(Path.Combine(hl2.InstallPath, "bin"), hl2.BinaryDirectory);
        Assert.True(sixtyFour.SourceEngineByDatabase);
        Assert.Null(sixtyFour.SourceEngineFolder);
        Assert.Equal(sixtyFour.InstallPath, sixtyFour.BinaryDirectory);
        Assert.False(other.SourceEngineByDatabase);
        Assert.Equal(other.InstallPath, other.BinaryDirectory);
        Assert.True(manifestFolder.SourceEngineByDatabase);
        Assert.Null(manifestFolder.SourceEngineFolder); // the manifest's folder wins
    }

    [Fact]
    public void TheAnalysis_KeepsTheEngineFolder_WhileThePatchTargetIsAutomatic()
    {
        var game = SourceGame("Counter-Strike: Source", "hl2.exe", 0x014C);
        game.SourceEngineFolder = "bin";

        DetectionHelpers.ApplyRuntimeMetadata(game);
        Assert.Equal(Path.Combine(game.InstallPath, "bin"), game.BinaryDirectory);

        game.PatchTargetAuthority = "Manual"; // the user's folder (Edit game) wins
        DetectionHelpers.ApplyRuntimeMetadata(game);
        Assert.Equal(game.InstallPath, game.BinaryDirectory);
    }

    [Fact]
    public void TheFolderMoveAfterTheAnalysis_TakesASourceGamesInstallsToItsEngineFolder()
    {
        var game = SourceGame("Counter-Strike: Source", "hl2.exe", 0x014C);
        Assert.Null(MainWindowViewModel.AutoMoveStoreRoot(game));

        game.SourceEngineFolder = "bin";
        Assert.Equal(game.InstallPath, MainWindowViewModel.AutoMoveStoreRoot(game));

        game.ManifestInstallRoot = "/store/root"; // a folder the manifest moved stays the store root
        Assert.Equal("/store/root", MainWindowViewModel.AutoMoveStoreRoot(game));
    }

    [Fact]
    public async Task AThirtyTwoBitReShadeInTheMainFolder_MovesToBin()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var game = SourceGame("Counter-Strike: Source", "hl2.exe", 0x014C);
        var d3d9 = Path.Combine(game.InstallPath, "d3d9.dll");
        File.WriteAllText(d3d9, "MZ ReShade crosire");
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.ReShade,
            BinaryDirectory = game.InstallPath, Files = [new LinuxDeployedFile { Path = d3d9, Sha256 = FileHash.Sha256Hex(d3d9) }],
        });
        game.SourceEngineFolder = "bin";
        var moved = SourceGame("Counter-Strike: Source", "hl2.exe", 0x014C, game.InstallPath);
        moved.SourceEngineFolder = "bin";
        moved.BinaryDirectory = Path.Combine(game.InstallPath, "bin");
        fx.Managed.FolderMoveRunningProbe = new NotRunning();

        Assert.Equal(game.InstallPath, fx.Managed.InstallFolderLeftBehind(moved));
        var result = await fx.Managed.MoveInstallFolderAsync(game, moved, game.InstallPath, moved.BinaryDirectory);

        Assert.True(result.Success, result.Message);
        Assert.False(File.Exists(d3d9));
        Assert.Equal("MZ ReShade crosire", File.ReadAllText(Path.Combine(moved.BinaryDirectory, "d3d9.dll")));
        Assert.Equal(moved.BinaryDirectory, fx.Records.Find(moved, ManagedComponentKind.ReShade)!.BinaryDirectory);
    }

    // Sol r2 S9: the automatic main→bin move never backs up and replaces a bin/d3d9.dll RHI did not place: it is skipped,
    // both files stay, and the result says why (the status line shows it).
    [Fact]
    public async Task TheAutomaticSourceMove_LeavesAD3d9InBinRhiDidNotPlace_AndSaysWhy()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var game = SourceGame("Counter-Strike: Source", "hl2.exe", 0x014C);
        var d3d9 = Path.Combine(game.InstallPath, "d3d9.dll");
        File.WriteAllText(d3d9, "MZ ReShade crosire");
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.ReShade,
            BinaryDirectory = game.InstallPath, Files = [new LinuxDeployedFile { Path = d3d9, Sha256 = FileHash.Sha256Hex(d3d9) }],
        });
        var bin = Path.Combine(game.InstallPath, "bin");
        File.WriteAllText(Path.Combine(bin, "d3d9.dll"), "the user's own d3d9");
        var moved = SourceGame("Counter-Strike: Source", "hl2.exe", 0x014C, game.InstallPath);
        moved.SourceEngineFolder = "bin";
        moved.BinaryDirectory = bin;
        fx.Managed.FolderMoveRunningProbe = new NotRunning();
        Assert.True(MainWindowViewModel.AutoMoveKeepsUnownedTargets(moved));

        var result = await fx.Managed.MoveInstallFolderAsync(game, moved, game.InstallPath, bin, keepUnownedTargets: true);

        Assert.False(result.Success);
        Assert.Equal(LinuxManagedComponentService.FolderMoveUnownedTargetPrefix + Path.Combine(bin, "d3d9.dll"), result.Message);
        Assert.Equal("the user's own d3d9", File.ReadAllText(Path.Combine(bin, "d3d9.dll")));
        Assert.False(File.Exists(Path.Combine(bin, "d3d9.dll.original")));
        Assert.Equal("MZ ReShade crosire", File.ReadAllText(d3d9));
        Assert.Equal(game.InstallPath, fx.Records.Find(game, ManagedComponentKind.ReShade)!.BinaryDirectory);

        moved.ManifestInstallRoot = "/store"; // a folder the manifest moved keeps the move's usual rule (the game file kept as .original)
        Assert.False(MainWindowViewModel.AutoMoveKeepsUnownedTargets(moved));
    }

    [Fact]
    public async Task ReShadeOnASourceGame_TakesD3d9_UnlessTheUserChoseAName()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var game = SourceGame("Black Mesa", "bms.exe", 0x8664);
        game.GraphicsApi = GraphicsApi.DirectX11;
        Assert.NotEqual("d3d9.dll", fx.Managed.ResolveReShadeProxyName(game)?.Name);

        game.SourceEngineByDatabase = true;
        Assert.Equal(new ProxyNameResolution("d3d9.dll", ProxyNameSource.Manifest), fx.Managed.ResolveReShadeProxyName(game));

        fx.Managed.ReShadeDllNames.SetReShade(game, "dxgi.dll");
        Assert.Equal("dxgi.dll", fx.Managed.ResolveReShadeProxyName(game)?.Name);
    }

    // ── fixture ────────────────────────────────────────────────────────────────────────────────────────────────

    private DetectedGame SourceGame(string name, string exeName, ushort machine, string? root = null)
    {
        root ??= Directory.CreateDirectory(Path.Combine(_root, Guid.NewGuid().ToString("N"), name.Replace(':', '_'))).FullName;
        var bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
        File.WriteAllText(Path.Combine(bin, "engine.dll"), "MZ");
        var exe = Path.Combine(root, exeName);
        if (!File.Exists(exe)) PeArchitectureDetectorTests.WritePe(exe, machine);
        Directory.CreateDirectory(Path.Combine(root, "hl2"));
        return new DetectedGame
        {
            Name = name, Source = "Steam", Runner = "Proton", InstallPath = root, BinaryDirectory = root, ExecutablePath = exe, SteamAppId = 240,
        };
    }

    private UpstreamGameLibraryPolicyService Policy(string manifest)
    {
        var http = new HttpClient(new Handler(request => request.RequestUri!.AbsoluteUri == RenoDxSourceDatabaseService.LiveUrl
            ? Json("""[{ "Name": "Counter Strike: Source", "Status": "Done" }, { "Name": "Black Mesa", "Status": "WIP" }, { "Name": "Half Life 2", "Status": "Done" }]""")
            : Json(manifest)));
        return new UpstreamGameLibraryPolicyService(new UpstreamRhiManifestService(http, "https://manifest.test/manifest.json"), null,
            new RenoDxSourceDatabaseService(http, Path.Combine(_root, "source-db.json")));
    }

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class NotRunning : IGameRunningProbe
    {
        public bool IsRunning(DetectedGame game) => false;
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }
}
