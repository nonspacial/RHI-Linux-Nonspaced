using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Launch.LauncherOptions;

namespace RHI.Core.Tests;

/// <summary>w15/extras-fg fix round 1, through the app's LinuxManagedComponentService (Sol r1 S3, S5).</summary>
[Collection(UiLanguageCollection.Name)]
public sealed class ExtrasFgRound1Tests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-xfg-r1-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private DetectedGame Game(string name, GraphicsApi api = GraphicsApi.DirectX12)
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, name, "game")).FullName;
        var exe = Path.Combine(bin, "Game.exe");
        PeArchitectureDetectorTests.WritePe(exe, 0x8664);
        var prefix = Directory.CreateDirectory(Path.Combine(_root, name, "pfx")).FullName;
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n");
        return new DetectedGame { Name = name, InstallPath = Path.Combine(_root, name), BinaryDirectory = bin, ExecutablePath = exe, Runner = "Proton",
            GraphicsApi = api, UserGraphicsApiOverride = api, Source = "Test", PrefixPath = prefix };
    }

    // S3: RTX Encore (in a game without DLSS) first, then HSF through the app's install path: RTX Encore's NVIDIA frame
    // generation files go and its record says so.
    [Fact]
    public async Task InstallingHsf_AfterRtxEncore_TakesEncoresFrameGenerationFilesOut()
    {
        var game = Game("encore-then-hsf");
        using var fx = await ViewModelFixture.StartAsync([game]);
        var bin = game.BinaryDirectory!;
        File.WriteAllText(Path.Combine(bin, "ReShade.ini"), "[GENERAL]\n");
        fx.Records.Upsert(new LinuxDeploymentRecord { GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.ReShade,
            BinaryDirectory = bin, Version = "6.6.2", Files = [new LinuxDeployedFile { Path = Path.Combine(bin, "dxgi.dll") }] });
        var encoreFiles = new[] { "version.dll", "nvngx_dlss.dll", "nvngx_dlssg.dll", "sl.interposer.dll", "sl.common.dll" };
        foreach (var name in encoreFiles) File.WriteAllText(Path.Combine(bin, name), "rhi's " + name);
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.RtxEncore, BinaryDirectory = bin, Version = "2.0.0",
            Files = encoreFiles.Select(name => new LinuxDeployedFile { Path = Path.Combine(bin, name), Sha256 = FileHash.Sha256Hex(Path.Combine(bin, name)) }).ToList(),
            Metadata = new(StringComparer.OrdinalIgnoreCase)
            {
                ["RtxEncore.Name"] = "version.dll",
                [RtxEncoreDeploymentService.MetaNoDlss] = "nvngx_dlss.dll|nvngx_dlssg.dll|sl.interposer.dll|sl.common.dll",
            },
        });
        var server = new HsfDeploymentServiceTests.HsfServer(false);
        server.Publish("0.12", helperBytes: "helper 0.12");
        var http = new HttpClient(server);
        fx.Managed.Hsf = new HsfDeploymentService(http, fx.Records, null, new ImmerseLaunchpadService(http, new GitcUpliftDeploymentServiceTests.FakeRunning()),
            Path.Combine(_root, "hsf-cache"));

        var install = await fx.Managed.InstallHsfAsync(game, launchpadOn: false);

        Assert.True(install.Success, install.Message);
        Assert.EndsWith(RtxEncoreDeploymentService.NoDlssFrameGenTakenOutNote, install.Message, StringComparison.Ordinal);
        foreach (var name in new[] { "nvngx_dlssg.dll", "sl.interposer.dll", "sl.common.dll" }) Assert.False(File.Exists(Path.Combine(bin, name)), name);
        Assert.True(File.Exists(Path.Combine(bin, "nvngx_dlss.dll")));
        var encore = fx.Records.Find(game, ManagedComponentKind.RtxEncore)!;
        Assert.Equal(["nvngx_dlss.dll"], RtxEncoreDeploymentService.NoDlssNames(encore));
        Assert.Equal(["version.dll", "nvngx_dlss.dll"], encore.Files.Select(f => Path.GetFileName(f.Path)));
    }

    // S5: Control Ultimate Edition's OptiScaler frame generation route goes through the conflict guard like every other
    // OptiScaler install: with RTX Encore installed it is refused, naming RTX Encore, and nothing is placed.
    [Fact]
    public async Task ControlUesOptiScalerRoute_IsRefusedBesideRtxEncore()
    {
        var game = Game("control-ue");
        using var fx = await ViewModelFixture.StartAsync([game]);
        fx.Records.Upsert(new LinuxDeploymentRecord { GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.RtxEncore,
            BinaryDirectory = game.BinaryDirectory!, Version = "2.0.0" });

        var result = await fx.Managed.InstallControlUeFrameGenerationAsync(game, useHdr: false);

        Assert.False(result.Success);
        Assert.Equal(ExtrasConflicts.BlockedPrefix + LinuxManagedComponentService.DisplayDependencyName(ManagedComponentKind.RtxEncore), result.Message);
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.OptiScaler));
    }

    // Code review R4 (upstream GetInstalledExtras, which reads the game folder): an extra installed by hand blocks a
    // conflicting one too, at install (the guard probes the folder) and on its row (the probe's rows), and the blocked
    // row's action says why in upstream's words.
    [Fact]
    public async Task AConflictingExtraInstalledByHand_BlocksTheInstall_AndTheRow_WithUpstreamsTooltip()
    {
        var game = Game("by-hand");
        using var fx = await ViewModelFixture.StartAsync([game]);
        File.WriteAllBytes(Path.Combine(game.BinaryDirectory!, "mfgunlock.addon64"), [1, 2, 3]); // MFG Unlock, put there by hand
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.MfgAdaUnlock));

        var install = await fx.Managed.InstallAsync(game, ManagedComponentKind.Rtx40MfgStandalone, []);

        Assert.Equal(ExtrasConflicts.BlockedPrefix + LinuxManagedComponentService.DisplayDependencyName(ManagedComponentKind.MfgAdaUnlock)
            + ExtrasConflicts.ByHandPrefix + Path.Combine(game.BinaryDirectory!, "mfgunlock.addon64"), install.Message); // Sol r2 S11: the file named
        // On the rows: OptiScaler put there by hand (its version resource says so) blocks RTX Encore's row.
        File.WriteAllBytes(Path.Combine(game.BinaryDirectory!, "OptiScaler.dll"), PeVersionReaderTests.BuildVersionedPe("0.9.0.0", "0.9.0", 80 * 1024,
            extraStrings: [("FileDescription", "OptiScaler"), ("CompanyName", "nitec")]));
        var rows = ComponentProbe.Probe(game, GameFileIndexer.Build(game.BinaryDirectory!, 8));
        Assert.Equal(ComponentAvailability.Installed, rows.Single(row => row.Kind == ManagedComponentKind.OptiScaler).Availability);
        await fx.Managed.PrepareGameAsync(game, GameFileIndexer.Build(game.BinaryDirectory!, 8)); // Sol r2 S11: the background pass probes the folder
        fx.Managed.Decorate(game, rows);
        var encore = rows.Single(row => row.Kind == ManagedComponentKind.RtxEncore);
        Assert.Equal(ManagedComponentKind.OptiScaler, encore.ExtraBlocker);
        var vm = new ComponentRowViewModel(encore, null!);
        Assert.Equal(UiLocalizationService.Format("Extras.BlockedTip", LinuxManagedComponentService.DisplayDependencyName(ManagedComponentKind.OptiScaler),
            encore.DisplayName), vm.ActionTip);
        Assert.Equal(vm.ActionTip, vm.ActionButtonTip);
    }

    // Code review R7: RTX Encore's "Game's Intel files" choice writes asynchronously: picking Keep returns at once with the
    // row greyed out (nothing waits on the UI thread), and when the write finishes the row is back, with its message.
    [Fact]
    public async Task GamesIntelFiles_AppliesAsync_WithoutBlockingTheCaller()
    {
        var write = new TaskCompletionSource<ComponentOperationResult>();
        var section = FgSettingsBuilder.RtxEncoreIntel(keep: false, keepByDefault: false, _ => write.Task);
        var row = section.Rows.Single();
        string? shown = null;
        row.Changed = line => shown = line;
        row.Refresh();

        row.SelectedIndex = 1; // Keep: returns while the write is still running

        Assert.False(row.IsEnabled);
        Assert.NotNull(row.Pending);
        Assert.False(row.Pending!.IsCompleted);
        write.SetResult(ComponentOperationResult.Ok(RtxEncoreDeploymentService.IntelKeptMessage));
        await row.Pending;
        Assert.True(row.IsEnabled);
        Assert.Equal(1, row.SelectedIndex);
        Assert.Equal(UiLocalizationService.Present(RtxEncoreDeploymentService.IntelKeptMessage), shown);

        var refused = new TaskCompletionSource<ComponentOperationResult>();
        var again = FgSettingsBuilder.RtxEncoreIntel(keep: true, keepByDefault: false, _ => refused.Task).Rows.Single();
        again.SelectedIndex = 0;
        refused.SetResult(ComponentOperationResult.Fail(RtxEncoreDeploymentService.IntelGameRunningMessage));
        await again.Pending!;
        Assert.Equal(1, again.SelectedIndex); // refused: back to Keep
    }

    // Code review R8: "Write keys to all" with no game that has HSF says so, not "pick a key first".
    [Fact]
    public async Task WriteKeysToAll_WithoutAnyHsfGame_SaysHsfIsntInstalled()
    {
        using var fx = await ViewModelFixture.StartAsync([Game("no-hsf")]);
        var presenter = new HsfPresenter(fx.Managed);

        Assert.Equal(UiLocalizationService.Text("Hsf.NoHsfGames"), await presenter.WriteKeysToAllAsync(fx.Vm, new Dictionary<string, int> { ["MfgKey"] = 0x76 }));
        Assert.Equal(UiLocalizationService.Text("Hsf.PickKeyFirst"), await presenter.WriteKeysToAllAsync(fx.Vm, new Dictionary<string, int> { ["MfgKey"] = 0 }));
    }

    // Code review R8: Gyro4All's refusal is a kind (the ⚙ picks the anti-cheat line by it), not a comparison of texts.
    [Fact]
    public void Gyro4AllRefusal_IsAKind()
    {
        var game = Game("gyro-kind");
        Assert.Equal(Gyro4AllRefusal.None, Gyro4AllDeploymentService.Refusal(game));
        game.OnAntiCheatList = true;
        Assert.Equal(Gyro4AllRefusal.AntiCheat, Gyro4AllDeploymentService.Refusal(game));
        Assert.Equal(Gyro4AllDeploymentService.AntiCheatMessage, Gyro4AllDeploymentService.EligibilityRefusal(game));
        game.Runner = "Native Linux";
        Assert.Equal(Gyro4AllRefusal.NativeLinux, Gyro4AllDeploymentService.Refusal(game));
    }

    // Code review R8: Steam Input is read by a platform service from the game's localconfig.vdf ("0" = off for the game).
    [Fact]
    public void SteamInputProbe_ReadsTheGamesSteamInputOverride()
    {
        var steam = Directory.CreateDirectory(Path.Combine(_root, "steam")).FullName;
        var config = Directory.CreateDirectory(Path.Combine(steam, "userdata", "4242", "config")).FullName;
        string Vdf(string extra) => "\"UserLocalConfigStore\"\n{\n\t\"Software\"\n\t{\n\t\t\"Valve\"\n\t\t{\n\t\t\t\"Steam\"\n\t\t\t{\n\t\t\t\t\"apps\"\n\t\t\t\t{\n\t\t\t\t\t\"777\"\n\t\t\t\t\t{\n" + extra + "\t\t\t\t\t}\n\t\t\t\t}\n\t\t\t}\n\t\t}\n\t}\n}\n";
        var probe = new SteamInputProbe(new LauncherOptionsLocator(steamRoots: () => [steam]));
        var game = Game("steam-input");
        game.Source = "Steam";
        game.SteamAppId = 777;

        File.WriteAllText(Path.Combine(config, SteamLocalConfig.FileName), Vdf("\t\t\t\t\t\t\"UseSteamControllerConfig\"\t\t\"0\"\n"));
        Assert.Equal(SteamInputState.Off, probe.Read(game));
        File.WriteAllText(Path.Combine(config, SteamLocalConfig.FileName), Vdf("\t\t\t\t\t\t\"LaunchOptions\"\t\t\"\"\n"));
        Assert.Equal(SteamInputState.OnOrDefault, probe.Read(game));
        Assert.Equal(SteamInputState.NotSteam, probe.Read(Game("not-steam")));
    }
}
