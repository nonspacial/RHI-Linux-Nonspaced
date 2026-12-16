using System.IO.Compression;
using System.Net;
using System.Text;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// w15/reshade × renodx-luma: this lane's installs go through ReShade's one confirmation (<c>ConfirmUserInstallAsync</c>):
/// Arkham City's RenoDX zip, standalone Luma from the row and from a dropped zip, and the Source engine mod, whose notice
/// takes the VAC notice's place so VAC is asked once. Each path: Cancel installs nothing, Continue installs. The row's steps
/// are run as the row, rhi-cli and Tune run them (<c>ConfirmComponentInstallAsync</c>, then the install).
/// </summary>
public sealed class RenoDxLumaOneConfirmationTests
{
    // ── Arkham City ────────────────────────────────────────────────────────────────────────────────────────────

    private const string BatmanZipUrl = "https://github.com/ldavid1994/renodx/releases/download/batmanac-snapshot/renodx-batmanac.zip";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ArkhamCitysZip_IsAskedInTheOneConfirmation_CancelInstallsNothing_ContinueInstalls(bool accept)
    {
        var zip = Zip(("renodx-batmanac.addon32", Pe(0x14c, 120 * 1024)), (BatmanArkhamCitySetup.HelperExe, Pe(0x8664, 64 * 1024)));
        var db = $$"""[{ "name": "Batman: Arkham City GOTY", "status": "Done", "author": "boostedwarr", "snapshotUrl": "{{BatmanZipUrl}}" }]""";
        using var fx = await ViewModelFixture.StartAsync([], httpResponse: request => request.RequestUri!.AbsoluteUri switch
        {
            RenoDxCatalogService.StructuredDbUrl => Bytes(Encoding.UTF8.GetBytes(db)),
            BatmanZipUrl => Bytes(zip),
            _ => null,
        });
        var game = Game(fx, "Batman: Arkham City GOTY", "BatmanAC.exe", 0x14c, vac: GameVacStatus.No);
        SeedReShade(fx, game, "dxgi.dll");
        var asked = new List<string>();
        fx.Vm.ConfirmAsync = (title, _, _) => { asked.Add(title); return Task.FromResult(accept); };
        fx.Vm.ConfirmDismissibleAsync = notice => throw new InvalidOperationException("nothing else to ask: " + notice.Key);

        var result = await RowInstallAsync(fx, game, ManagedComponentKind.RenoDX);

        Assert.Equal(["Batman: Arkham City — RenoDX Mod"], asked);
        if (!accept)
        {
            Assert.Null(result);
            Assert.Null(fx.Records.Find(game, ManagedComponentKind.RenoDX));
            Assert.Empty(Directory.EnumerateFiles(game.BinaryDirectory!, "renodx*"));
            return;
        }
        Assert.True(result!.Success, result.Message);
        Assert.True(File.Exists(Path.Combine(game.BinaryDirectory!, "renodx-batmanac.addon32")));
        Assert.True(File.Exists(Path.Combine(game.BinaryDirectory!, BatmanArkhamCitySetup.HelperExe)));
    }

    // ── the Source engine mod ──────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheSourceMod_AsksOneNotice_WithTheVacLine_CancelInstallsNothing_ContinueInstalls(bool accept)
    {
        var addon = Pe(0x14c, 120 * 1024);
        using var fx = await ViewModelFixture.StartAsync([], httpResponse: request => request.RequestUri!.AbsoluteUri switch
        {
            RenoDxSourceDatabaseService.LiveUrl => Bytes(Encoding.UTF8.GetBytes("""[{ "Name": "Counter Strike: Source", "Status": "Done" }]""")),
            RenoDxSourceEngine.AddonUrl32 => Bytes(addon),
            _ => null,
        });
        var game = Game(fx, "Counter-Strike: Source", "hl2.exe", 0x14c, vac: GameVacStatus.Yes);
        game.SourceEngineByDatabase = true;
        RenoDxSourceSetupTests.WriteSystemD3d9(game, "syswow64", dxvk: true);
        SeedReShade(fx, game, "d3d9.dll");
        File.WriteAllText(Path.Combine(game.BinaryDirectory!, "ReShade.ini"), "[GENERAL]\n");
        var asked = new List<DismissibleNotice>();
        fx.Vm.ConfirmDismissibleAsync = notice => { asked.Add(notice); return Task.FromResult(new DismissibleNoticeAnswer(accept, false)); };
        fx.Vm.ConfirmAsync = (title, _, _) => throw new InvalidOperationException("nothing else to ask: " + title);

        var result = await RowInstallAsync(fx, game, ManagedComponentKind.RenoDX);

        var notice = Assert.Single(asked); // VAC is asked once: inside the Source notice
        Assert.Equal(InstallNoticePresenter.SourceEngineKey, notice.Key);
        Assert.Equal("Counter-Strike: Source uses Valve Anti-Cheat (VAC).", notice.Paragraphs[0]);
        Assert.Contains(notice.Paragraphs, paragraph => paragraph.Contains("-insecure turns VAC off", StringComparison.Ordinal));
        if (!accept)
        {
            Assert.Null(result);
            Assert.Null(fx.Records.Find(game, ManagedComponentKind.RenoDX));
            Assert.Null(fx.Vm.LaunchArguments.Saved(game));
            return;
        }
        Assert.True(result!.Success, result.Message);
        Assert.True(File.Exists(Path.Combine(game.BinaryDirectory!, RenoDxSourceEngine.AddonName32)));
        Assert.Equal("-insecure", fx.Vm.LaunchArguments.Saved(game));
    }

    // Sol r2 S7: a -insecure the user already had is theirs: the install adds nothing, an update keeps that, removal leaves it.
    [Theory]
    [InlineData("-novid -insecure", "-novid -insecure")]
    [InlineData("-novid", "-novid")]
    public async Task RemovalTakesOutOnlyAnInsecureTheInstallAdded(string before, string afterRemoval)
    {
        var fx = await SourceFixtureAsync();
        using var _ = fx.Fixture;
        Assert.Null(fx.Fixture.Vm.LaunchArguments.Save(fx.Game, before));
        fx.Fixture.Vm.ConfirmDismissibleAsync = _ => Task.FromResult(new DismissibleNoticeAnswer(true, false));

        Assert.True((await RowInstallAsync(fx.Fixture, fx.Game, ManagedComponentKind.RenoDX))!.Success);
        Assert.True(RenoDxSourceSetup.HasLaunchArg(fx.Fixture.Vm.LaunchArguments.Saved(fx.Game)));
        Assert.True((await RowInstallAsync(fx.Fixture, fx.Game, ManagedComponentKind.RenoDX))!.Success); // an update
        var removal = await fx.Fixture.Vm.RemoveComponentAsync(fx.Game, ManagedComponentKind.RenoDX, CancellationToken.None);

        Assert.True(removal.Success, removal.Message);
        Assert.Equal(afterRemoval, fx.Fixture.Vm.LaunchArguments.Saved(fx.Game));
    }

    // Sol r3 S11: RHI's -insecure goes in with an intent marker on RenoDX's record (pending, the argument, then added). A crash
    // after any step, then a restart and the removal: RHI's -insecure goes; a user's own one, there before the install, stays.
    [Theory]
    [InlineData("pending", "-novid", "-novid")]
    [InlineData("saved", "-novid", "-novid")]
    [InlineData("added", "-novid", "-novid")]
    [InlineData("pending", "-novid -insecure", "-novid -insecure")]
    [InlineData("saved", "-novid -insecure", "-novid -insecure")]
    [InlineData("added", "-novid -insecure", "-novid -insecure")]
    public async Task ACrashAfterAnyStepOfAddingInsecure_ThenARestart_RemovalTakesOutOnlyRhis(string crashAfter, string before, string afterRemoval)
    {
        var fx = await SourceFixtureAsync();
        var app = fx.Fixture;
        Assert.Null(app.Vm.LaunchArguments.Save(fx.Game, before));
        app.Vm.ConfirmDismissibleAsync = _ => Task.FromResult(new DismissibleNoticeAnswer(true, false));
        app.Vm.SourceLaunchArgStepForTesting = step => { if (step == crashAfter) throw new InvalidOperationException("crash after " + step); };

        try { await RowInstallAsync(app, fx.Game, ManagedComponentKind.RenoDX); }
        catch (InvalidOperationException ex) when (ex.Message == "crash after " + crashAfter) { }
        Assert.NotNull(app.Records.Find(fx.Game, ManagedComponentKind.RenoDX)); // RenoDX itself went in

        using var restarted = await ViewModelFixture.RestartAsync(app);
        var removal = await restarted.Vm.RemoveComponentAsync(fx.Game, ManagedComponentKind.RenoDX, CancellationToken.None);

        Assert.True(removal.Success, removal.Message);
        Assert.Equal(afterRemoval, restarted.Vm.LaunchArguments.Saved(fx.Game));
    }

    // Sol r3 S11: a pending marker an earlier run left is resolved by the next install too (the argument there: RHI's).
    [Fact]
    public async Task APendingMarkerLeftByACrash_IsResolvedByTheNextInstall()
    {
        var fx = await SourceFixtureAsync();
        var app = fx.Fixture;
        app.Vm.ConfirmDismissibleAsync = _ => Task.FromResult(new DismissibleNoticeAnswer(true, false));
        app.Vm.SourceLaunchArgStepForTesting = step => { if (step == "saved") throw new InvalidOperationException("crash"); };
        try { await RowInstallAsync(app, fx.Game, ManagedComponentKind.RenoDX); } catch (InvalidOperationException) { }

        using var restarted = await ViewModelFixture.RestartAsync(app);
        restarted.Vm.ConfirmDismissibleAsync = _ => Task.FromResult(new DismissibleNoticeAnswer(true, false));
        Assert.Equal(LinuxManagedComponentService.SourceLaunchArgState.Pending, restarted.Managed.RenoDxSourceLaunchArg(fx.Game));
        restarted.Vm.SourceLaunchArgStepForTesting = null;
        var update = await RowInstallAsync(restarted, fx.Game, ManagedComponentKind.RenoDX);

        Assert.True(update!.Success, update.Message);
        Assert.Equal(LinuxManagedComponentService.SourceLaunchArgState.Added, restarted.Managed.RenoDxSourceLaunchArg(fx.Game));
        Assert.True((await restarted.Vm.RemoveComponentAsync(fx.Game, ManagedComponentKind.RenoDX, CancellationToken.None)).Success);
        Assert.Null(restarted.Vm.LaunchArguments.Saved(fx.Game));
    }

    [Fact]
    public async Task OnceTheSourceNoticeIsDismissed_TheVacQuestionIsBack_AndADroppedAddonNeverGetsTheSourceNotice()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var game = Game(fx, "Counter-Strike: Source", "hl2.exe", 0x14c, vac: GameVacStatus.Yes);
        game.SourceEngineByDatabase = true;
        var asked = new List<string>();
        fx.Vm.ConfirmDismissibleAsync = notice => { asked.Add(notice.Key); return Task.FromResult(new DismissibleNoticeAnswer(false, true)); };

        Assert.False(await fx.Vm.InstallNotices.ConfirmBeforeInstallAsync(game, ManagedComponentKind.RenoDX, "RenoDX", catalogueMod: false));
        Assert.False(await fx.Vm.InstallNotices.ConfirmBeforeInstallAsync(game, ManagedComponentKind.RenoDX, "RenoDX", catalogueMod: true));
        Assert.True(fx.Vm.InstallNotices.IsDismissed(InstallNoticePresenter.SourceEngineKey)); // a tick on Cancel counts (upstream)
        Assert.False(await fx.Vm.InstallNotices.ConfirmBeforeInstallAsync(game, ManagedComponentKind.RenoDX, "RenoDX", catalogueMod: true));

        Assert.Equal([InstallNoticePresenter.VacKey(game), InstallNoticePresenter.SourceEngineKey, InstallNoticePresenter.VacKey(game)], asked);
    }

    // ── standalone Luma ────────────────────────────────────────────────────────────────────────────────────────

    private const string LumaZipUrl = "https://github.com/Filoppi/Luma-Framework/releases/latest/download/Luma-Standalone_Test.zip";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StandaloneLumaFromTheRow_IsAskedInTheOneConfirmation_CancelInstallsNothing_ContinueInstalls(bool accept)
    {
        var zip = Zip(("dxgi.dll", Pe(0x8664, 64 * 1024, "Luma Framework standalone")), ("Luma/Luma_Shaders.fx", Noise(96 * 1024)));
        var wiki = """
            <table>
              <tr><th>Name</th><th>Author</th><th>Download Link</th><th>Status</th><th>Special Notes</th><th>Features</th></tr>
              <tr><td>Luma Standalone Test</td><td>Filoppi</td><td><a href="https://github.com/Filoppi/Luma-Framework/releases/latest/download/Luma-Standalone_Test.zip">Download</a></td><td>✅</td><td>Named package</td><td></td></tr>
            </table>
            """;
        using var fx = await ViewModelFixture.StartAsync([], httpResponse: request => request.RequestUri!.AbsoluteUri switch
        {
            LumaCatalogService.WikiUrl => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(wiki, Encoding.UTF8, "text/html") },
            LumaCatalogService.ReleasesListApiUrl => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]", Encoding.UTF8, "application/json") },
            "https://api.github.com/repos/Filoppi/Luma-Framework/releases/latest" => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"tag_name":"latest-741","assets":[{"name":"Luma-Standalone_Test.zip","size":{{zip.Length}},"browser_download_url":"{{LumaZipUrl}}"}]}""",
                    Encoding.UTF8, "application/json")
            },
            LumaZipUrl => Bytes(zip),
            _ => null,
        });
        var game = Game(fx, "Luma Standalone Test", "Game.exe", 0x8664, vac: GameVacStatus.Yes);
        fx.Managed.LumaFramework.InstallReShadeWithLuma = () => false; // Luma alone: nothing else downloaded
        fx.Managed.LumaFramework.Overrides = new WineDllOverrideService(); // as AppComposition: Luma alone gets its dxgi override
        var asked = new List<string>();
        fx.Vm.ConfirmDismissibleAsync = notice => { asked.Add(notice.Key); return Task.FromResult(new DismissibleNoticeAnswer(accept, false)); };

        var result = await RowInstallAsync(fx, game, ManagedComponentKind.LumaFramework);

        Assert.Equal([InstallNoticePresenter.VacKey(game)], asked);
        if (!accept)
        {
            Assert.Null(result);
            Assert.Null(fx.Records.Find(game, ManagedComponentKind.LumaFramework));
            Assert.False(File.Exists(Path.Combine(game.BinaryDirectory!, "dxgi.dll")));
            return;
        }
        Assert.True(result!.Success, result.Message);
        Assert.True(LumaFrameworkDeploymentService.IsStandalone(fx.Records.Find(game, ManagedComponentKind.LumaFramework)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StandaloneLumaFromADroppedZip_IsAskedInTheOneConfirmation_CancelInstallsNothing_ContinueInstalls(bool accept)
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var game = Game(fx, "Luma Standalone Test", "Game.exe", 0x8664, vac: GameVacStatus.Yes);
        fx.Managed.LumaFramework.InstallReShadeWithLuma = () => false;
        fx.Managed.LumaFramework.Overrides = new WineDllOverrideService();
        var zip = Path.Combine(fx.Root, "Luma-Standalone_Test.zip");
        File.WriteAllBytes(zip, Zip(("dxgi.dll", Pe(0x8664, 64 * 1024, "Luma Framework standalone"))));
        fx.Vm.SelectedGame = game;
        await fx.WhenSelectionProbeIdleAsync(TimeSpan.FromSeconds(30));
        var asked = new List<string>();
        fx.Vm.ConfirmDismissibleAsync = notice => { asked.Add(notice.Key); return Task.FromResult(new DismissibleNoticeAnswer(accept, false)); };

        var result = await fx.Vm.InstallLocalLumaPackageAsync(zip);

        Assert.Equal([InstallNoticePresenter.VacKey(game)], asked);
        Assert.True(accept == result.Success, result.Message);
        Assert.Equal(accept, fx.Records.Find(game, ManagedComponentKind.LumaFramework) is not null);
        Assert.Equal(accept, File.Exists(Path.Combine(game.BinaryDirectory!, "dxgi.dll")));
    }

    // ── helpers ────────────────────────────────────────────────────────────────────────────────────────────────

    private sealed record SourceFx(ViewModelFixture Fixture, DetectedGame Game);

    private static async Task<SourceFx> SourceFixtureAsync()
    {
        var addon = Pe(0x14c, 120 * 1024);
        var fx = await ViewModelFixture.StartAsync([], httpResponse: request => request.RequestUri!.AbsoluteUri switch
        {
            RenoDxSourceDatabaseService.LiveUrl => Bytes(Encoding.UTF8.GetBytes("""[{ "Name": "Counter Strike: Source", "Status": "Done" }]""")),
            RenoDxSourceEngine.AddonUrl32 => Bytes(addon),
            _ => null,
        });
        var game = Game(fx, "Counter-Strike: Source", "hl2.exe", 0x14c, vac: GameVacStatus.Yes);
        game.SourceEngineByDatabase = true;
        RenoDxSourceSetupTests.WriteSystemD3d9(game, "syswow64", dxvk: true);
        SeedReShade(fx, game, "d3d9.dll");
        File.WriteAllText(Path.Combine(game.BinaryDirectory!, "ReShade.ini"), "[GENERAL]\n");
        return new SourceFx(fx, game);
    }

    /// <summary>The row's steps (and rhi-cli's, Tune's): the one confirmation, then the install; null when it was declined.</summary>
    private static async Task<ComponentOperationResult?> RowInstallAsync(ViewModelFixture fx, DetectedGame game, ManagedComponentKind kind)
    {
        var (accepted, controlUe) = await fx.Vm.ConfirmComponentInstallAsync(game, kind, kind.ToString(), [], OptiScalerVariant.Stable);
        if (!accepted) return null;
        var (result, _) = await fx.Vm.InstallComponentWithFollowOnAsync(game, kind, [], OptiScalerVariant.Stable, Dlss5FeederConsumer.RenoDxDlss5,
            null, controlUe, CancellationToken.None);
        return result;
    }

    private static DetectedGame Game(ViewModelFixture fx, string name, string exeName, ushort machine, GameVacStatus vac)
    {
        var dir = Directory.CreateDirectory(Path.Combine(fx.Root, "games", name.Replace(':', '_'))).FullName;
        var exe = Path.Combine(dir, exeName);
        PeArchitectureDetectorTests.WritePe(exe, machine);
        var prefix = Directory.CreateDirectory(Path.Combine(fx.Root, "prefixes", name.Replace(':', '_'))).FullName;
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n");
        File.WriteAllText(Path.Combine(prefix, "system.reg"), "WINE REGISTRY Version 2\n");
        return new DetectedGame
        {
            Name = name, InstallPath = dir, ExecutablePath = exe, BinaryDirectory = dir, PrefixPath = prefix, Source = "Steam", Runner = "Proton",
            SteamAppId = 240, Vac = vac, GraphicsApi = machine == 0x14c ? GraphicsApi.DirectX9 : GraphicsApi.DirectX11,
        };
    }

    private static void SeedReShade(ViewModelFixture fx, DetectedGame game, string name)
    {
        var dll = Path.Combine(game.BinaryDirectory!, name);
        File.WriteAllText(dll, "MZ ReShade crosire reshade.me");
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.ReShade,
            BinaryDirectory = game.BinaryDirectory!, Version = "6.9.0", Files = [new LinuxDeployedFile { Path = dll, Sha256 = FileHash.Sha256Hex(dll) }],
        });
    }

    private static HttpResponseMessage Bytes(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    private static byte[] Zip(params (string Name, byte[] Bytes)[] entries)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, bytes) in entries)
            {
                using var stream = archive.CreateEntry(name).Open();
                stream.Write(bytes);
            }
        return memory.ToArray();
    }

    // Bytes a zip cannot shrink (a release package is larger than Luma's 64 KiB floor).
    private static byte[] Noise(int size)
    {
        var bytes = new byte[size];
        new Random(286).NextBytes(bytes);
        return bytes;
    }

    private static byte[] Pe(ushort machine, int size, string text = "pe")
    {
        var bytes = new byte[size];
        bytes[0] = (byte)'M'; bytes[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(bytes, 0x3C);
        bytes[0x80] = (byte)'P'; bytes[0x81] = (byte)'E';
        BitConverter.GetBytes(machine).CopyTo(bytes, 0x84);
        Encoding.ASCII.GetBytes(text).CopyTo(bytes, 512);
        return bytes;
    }
}
