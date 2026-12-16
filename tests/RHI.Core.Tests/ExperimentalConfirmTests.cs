using System.Text;
using RHI.Core.Models;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// w15/experimental after w15/reshade: URTI's and CRCGI's rows ask through the one confirmation (ConfirmUserInstallAsync),
/// which carries the VAC notice (#353), the manifest's warnings and the anti-cheat notice; URTI's own notes (HSF in the game,
/// a card RHI can't read) are asked in that same step, so nothing is asked twice. Cancel installs nothing; Continue installs.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class ExperimentalConfirmTests
{
    private static async Task<(ViewModelFixture Fx, DetectedGame Game, ExperimentalDeploymentTests.Fixture Releases)> StartAsync(string name)
    {
        var releases = new ExperimentalDeploymentTests.Fixture(ManagedComponentKind.Urti); // URTI's and CRCGI's release lists and zips
        var fx = await ViewModelFixture.StartAsync([], httpResponse: releases.Respond);
        var dir = Directory.CreateDirectory(Path.Combine(fx.Root, "games", name)).FullName;
        var exe = Path.Combine(dir, name + ".exe");
        File.WriteAllBytes(exe, ExperimentalDeploymentTests.Fixture.Pe(64 * 1024));
        var reshade = ExperimentalDeploymentTests.Fixture.Pe(2 * 1024 * 1024);
        Encoding.ASCII.GetBytes("ReShade reshade.me crosire").CopyTo(reshade, 4096);
        File.WriteAllBytes(Path.Combine(dir, "dxgi.dll"), reshade); // a ReShade the add-ons can use
        File.WriteAllText(Path.Combine(dir, "ReShade.ini"), "[ADDON]\nDisabledAddons=Generic Depth,Effect Runtime Sync\n\n[GENERAL]\nEffectSearchPaths=.\\reshade-shaders\\Shaders\\**\n");
        var (added, message) = await fx.Vm.ManualGames.TryAddManualGameAsync(new LinuxManualGameEntry
        {
            Name = name, InstallPath = dir, ExecutablePath = exe, Runner = "Manual Windows", UserGraphicsApiOverride = GraphicsApi.DirectX12
        });
        Assert.True(added, message);
        for (var i = 0; i < 500 && (fx.Vm.IsBusy || fx.Vm.IsSelectionProbeBusy || fx.Vm.Session.Analysis is null); i++) await Task.Delay(10);
        var game = fx.Vm.SelectedGame!;
        game.UserGraphicsApiOverride = GraphicsApi.DirectX12; // a DirectX 12 game (URTI's only API)
        await fx.Vm.ReprobeSelectedAsync(game);
        for (var i = 0; i < 500 && (fx.Vm.IsBusy || fx.Vm.IsSelectionProbeBusy); i++) await Task.Delay(10);
        var urti = fx.Vm.Session.Analysis!.Components.Single(c => c.Kind == ManagedComponentKind.Urti);
        Assert.True(urti.ActionAllowed, urti.Note);
        return (fx, game, releases);
    }

    private static async Task Install(ViewModelFixture fx, ManagedComponentKind kind)
    {
        await fx.Vm.ManageComponentCommand.ExecuteAsync(kind);
        for (var i = 0; i < 500 && fx.Vm.IsBusy; i++) await Task.Delay(10);
    }

    [Theory]
    [InlineData(ManagedComponentKind.Urti)]
    [InlineData(ManagedComponentKind.Crcgi)]
    public async Task OnAVacGame_CancelInstallsNothing_ContinueInstalls(ManagedComponentKind kind)
    {
        var (fx, game, releases) = await StartAsync("Vac " + kind);
        using var _ = fx;
        using var __ = releases;
        game.Vac = GameVacStatus.Yes;
        var asked = new List<string>();
        var answer = new DismissibleNoticeAnswer(false, false);
        fx.Vm.ConfirmDismissibleAsync = notice => { asked.Add(notice.Key); return Task.FromResult(answer); };

        await Install(fx, kind);

        Assert.Equal([InstallNoticePresenter.VacKey(game)], asked);
        Assert.Null(fx.Records.Find(game, kind));
        Assert.False(Directory.Exists(Path.Combine(game.BinaryDirectory!, "reshade-shaders")));

        answer = new DismissibleNoticeAnswer(true, false);
        await Install(fx, kind);

        Assert.NotNull(fx.Records.Find(game, kind));
        Assert.Equal(2, asked.Count(key => key == InstallNoticePresenter.VacKey(game)));
    }

    /// <summary>URTI's HSF note and the unknown card are asked in the one confirmation, after VAC; Cancel there installs nothing.</summary>
    [Fact]
    public async Task UrtisNotes_AreAskedInTheSameStep_AndCancelInstallsNothing()
    {
        var (fx, game, releases) = await StartAsync("Urti notes");
        using var _ = fx;
        using var __ = releases;
        game.Vac = GameVacStatus.Yes;
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.Hsf,
            BinaryDirectory = game.BinaryDirectory!, Version = "0.12", Files = []
        });
        var asked = new List<DismissibleNotice>();
        fx.Vm.ConfirmDismissibleAsync = notice =>
        {
            asked.Add(notice);
            return Task.FromResult(new DismissibleNoticeAnswer(notice.Key == InstallNoticePresenter.VacKey(game), false)); // VAC yes, URTI's no
        };

        await Install(fx, ManagedComponentKind.Urti);

        Assert.Equal([InstallNoticePresenter.VacKey(game), InstallNoticePresenter.UrtiKey(game)], asked.Select(n => n.Key));
        var notes = string.Join("\n", asked[1].Paragraphs);
        Assert.Contains(UrtiDeploymentService.HsfClashNote.Trim(), notes);
        Assert.Contains(UrtiDeploymentService.CardUnknownNote.Trim(), notes); // the fixture's PC: no NVIDIA card RHI can read
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.Urti));
    }
}
