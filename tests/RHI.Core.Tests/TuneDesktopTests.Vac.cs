using RHI.Core.Models;
using RHI.CliProtocol;
using RHI.Desktop.Tune;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Hdr;

namespace RHI.Core.Tests;

/// <summary>
/// w15/reshade merged with w15/tune: Tune's install questions and the Custom DLLs picker ask through the one confirmation
/// (<c>ConfirmUserInstallAsync</c>), so a Valve Anti-Cheat game gets the VAC notice (#353) before Tune installs anything
/// and before its first custom DLL (upstream's ConfirmAntiCheatAsync); Cancel changes nothing.
/// </summary>
public sealed partial class TuneDesktopTests
{
    [Fact]
    public async Task Vac_TuneAsksTheVacQuestion_BeforeItInstallsAnything()
    {
        var game = Game("Vac Tune");
        game.GraphicsApi = GraphicsApi.DirectX12;
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        game.Vac = GameVacStatus.Yes;
        var asked = new List<string>();
        fx.Vm.ConfirmDismissibleAsync = notice => { asked.Add(notice.Key); return Task.FromResult(new DismissibleNoticeAnswer(false, false)); };
        var preset = new TunePreset { Id = "t1", Name = "ReShade", ReShade = true };
        var plan = await fx.Vm.PlanSelectedTuneAsync(game, preset);
        Assert.Contains(plan.Running, s => s.Kind == TuneStepKind.Install && s.Id == "ReShade");

        await fx.Vm.TuneWithGateAsync(game, preset, plan);

        Assert.Contains(InstallNoticePresenter.VacKey(game), asked);
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.ReShade)); // declined: not installed
    }

    [Fact]
    public async Task Vac_TheGamesFirstCustomDll_AsksTheVacQuestion_AndCancelInstallsNothing()
    {
        var game = Game("Vac Custom Dll");
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        game.Vac = GameVacStatus.Yes;
        var source = Path.Combine(fx.Vm.CustomDlls.EnsureFolder(), "SpecialK64.dll");
        File.WriteAllBytes(source, CustomDllDeploymentServiceTests.Dll(0x8664, 0x52));
        var asked = new List<string>();
        var answer = new DismissibleNoticeAnswer(false, false);
        fx.Vm.ConfirmDismissibleAsync = notice => { asked.Add(notice.Key); return Task.FromResult(answer); };
        CustomDllChoice[] choice = [new("SpecialK64.dll", true, "dxgi.dll")];

        await fx.Vm.ApplyCustomDllsAsync(game, choice);

        Assert.Equal([InstallNoticePresenter.VacKey(game)], asked);
        Assert.Empty(fx.Vm.CustomDlls.Installed(game));
        Assert.False(File.Exists(Path.Combine(game.BinaryDirectory!, "dxgi.dll")));

        answer = new DismissibleNoticeAnswer(true, false); // Continue: it goes in
        Assert.Contains("dxgi.dll", Assert.Single(await fx.Vm.ApplyCustomDllsAsync(game, choice)));
        Assert.Equal(2, asked.Count);
        Assert.Single(fx.Vm.CustomDlls.Installed(game));

        await fx.Vm.ApplyCustomDllsAsync(game, choice); // already in under that name: nothing to install, nothing asked
        Assert.Equal(2, asked.Count);

        // Upstream asks before the game's first custom DLL only (records.Count == 0): a second DLL goes in unasked.
        File.WriteAllBytes(Path.Combine(fx.Vm.CustomDlls.EnsureFolder(), "Second64.dll"), CustomDllDeploymentServiceTests.Dll(0x8664, 0x53));
        await fx.Vm.ApplyCustomDllsAsync(game, [.. choice, new("Second64.dll", true, "winmm.dll")]);
        Assert.Equal(2, asked.Count);
        Assert.Equal(2, fx.Vm.CustomDlls.Installed(game).Count);
    }

    [Fact]
    public async Task Vac_ThenTheAntiCheatList_OneConfirmation_ForTheFirstCustomDll()
    {
        var game = Game("Listed Custom Dll");
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        game.Vac = GameVacStatus.Yes;
        game.OnAntiCheatList = true;
        File.WriteAllBytes(Path.Combine(fx.Vm.CustomDlls.EnsureFolder(), "SpecialK64.dll"), CustomDllDeploymentServiceTests.Dll(0x8664, 0x54));
        var shown = new List<DismissibleNotice>();
        fx.Vm.ConfirmDismissibleAsync = notice => { shown.Add(notice); return Task.FromResult(new DismissibleNoticeAnswer(true, false)); };

        await fx.Vm.ApplyCustomDllsAsync(game, [new("SpecialK64.dll", true, "dxgi.dll")]);

        // upstream ConfirmAntiCheatAsync: ConfirmVacAsync first, then the anti-cheat list's notice naming "A custom DLL"
        Assert.Equal([InstallNoticePresenter.VacKey(game), InstallNoticePresenter.AntiCheatKey(ManagedComponentKind.CustomDll)],
            shown.Select(n => n.Key));
        Assert.StartsWith("A custom DLL ", shown[1].Paragraphs[1]);
        Assert.Single(fx.Vm.CustomDlls.Installed(game));
    }

    [Fact]
    public async Task Vac_RhiCliCustomDllInstall_NeedsConfirmation_UnlessForced()
    {
        var game = Game("Vac Cli Dll");
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        game.Vac = GameVacStatus.Yes;
        File.WriteAllBytes(Path.Combine(fx.Vm.CustomDlls.EnsureFolder(), "SpecialK64.dll"), CustomDllDeploymentServiceTests.Dll(0x8664, 0x55));
        async Task<ControlReply> Send(bool force) => await fx.Vm.RunControlRequestAsync(R("custom-dll-install", game.Name, "SpecialK64",
            options: force ? new() { ["as"] = "dxgi", ["force"] = "true" } : new() { ["as"] = "dxgi" }), CancellationToken.None);

        var asked = await Send(force: false);
        Assert.Equal(ControlErrorCodes.NeedsConfirmation, asked.Error!.Code);
        Assert.Contains("Valve Anti-Cheat", asked.Error.Message + " " + asked.Error.Hint);
        Assert.Empty(fx.Vm.CustomDlls.Installed(game));
        Assert.False(File.Exists(Path.Combine(game.BinaryDirectory!, "dxgi.dll")));

        var forced = await Send(force: true);
        Assert.True(forced.Ok, forced.Error?.Message);
        Assert.True(File.Exists(Path.Combine(game.BinaryDirectory!, "dxgi.dll")));
    }

    // Extras-fg × #353: RTX Encore's changes run under its own gate; the questions come before it is taken, so a VAC game
    // is asked while another RTX Encore change holds the gate, and Cancel returns without waiting for it.
    [Fact]
    public async Task Vac_RtxEncore_IsAskedBeforeItsGateIsTaken()
    {
        var root = Path.Combine(Path.GetTempPath(), $"rhi-vac-encore-{Guid.NewGuid():N}");
        var folder = Directory.CreateDirectory(Path.Combine(root, "Vac Encore")).FullName;
        File.WriteAllText(Path.Combine(folder, "Game.exe"), "MZ");
        try
        {
            using var fx = await ViewModelFixture.StartAsync([new DetectedGame { Name = "Vac Encore", Source = "Steam", SteamAppId = 4000, InstallPath = folder, BinaryDirectory = folder }]);
            fx.Vm.SelectedGame = fx.Vm.Games.Single().Game;
            var game = fx.Vm.SelectedGame!;
            game.Vac = GameVacStatus.Yes;
            var asked = new List<string>();
            fx.Vm.ConfirmDismissibleAsync = notice => { asked.Add(notice.Key); return Task.FromResult(new DismissibleNoticeAnswer(asked.Count == 1, false)); };
            using var hold = await fx.Managed.RtxEncore!.HoldMutationsForTestingAsync(); // another RTX Encore change is under way

            var (accepted, _) = await fx.Vm.ConfirmComponentInstallAsync(game, ManagedComponentKind.RtxEncore, "RTX Encore", [], OptiScalerVariant.Stable)
                .WaitAsync(TimeSpan.FromSeconds(30));

            Assert.False(accepted); // VAC: Continue; the closed-source notice: Cancel
            Assert.Equal([InstallNoticePresenter.VacKey(game), InstallNoticePresenter.ClosedSourceKey(ClosedSourceMod.RtxEncore)], asked);
            Assert.Null(fx.Records.Find(game, ManagedComponentKind.RtxEncore));
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }
}
