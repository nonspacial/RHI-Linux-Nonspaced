using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #286 in the window: upstream's Source engine notice (what RHI sets up, VAC and -insecure, HDR Full) before the mod's first
/// install, through the dismissible install notice; -insecure in the game's launch options in RHI after the install, and
/// out again after its removal.
/// </summary>
public sealed class RenoDxSourceViewModelTests
{
    [Fact]
    public async Task ASourceGamesFirstRenoDxInstall_ShowsTheSourceNotice_AndCancelStopsIt()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var game = fx.Game("Counter-Strike Source");
        game.SourceEngineByDatabase = true;
        var asked = new List<DismissibleNotice>();
        fx.Vm.ConfirmDismissibleAsync = notice => { asked.Add(notice); return Task.FromResult(new DismissibleNoticeAnswer(false, false)); };

        var (accepted, _) = await fx.Vm.ConfirmComponentInstallAsync(game, ManagedComponentKind.RenoDX, "RenoDX", [], OptiScalerVariant.Stable);

        Assert.False(accepted);
        var notice = Assert.Single(asked);
        Assert.Equal(InstallNoticePresenter.SourceEngineKey, notice.Key);
        Assert.Equal(UiLocalizationService.Text("Source engine HDR mod"), notice.Title);
        Assert.Contains("-insecure", notice.Paragraphs[0], StringComparison.Ordinal);
        Assert.Contains("VAC", notice.Paragraphs[1], StringComparison.Ordinal);
        Assert.StartsWith(UiLocalizationService.Format("Vm.InstallationCancelled", "RenoDX"), fx.Vm.StatusText, StringComparison.Ordinal);

        var other = fx.Game("Not Source");
        fx.Vm.ConfirmDismissibleAsync = _ => throw new InvalidOperationException("must not ask");
        Assert.True((await fx.Vm.ConfirmComponentInstallAsync(other, ManagedComponentKind.RenoDX, "RenoDX", [], OptiScalerVariant.Stable)).Accepted);
    }

    [Fact]
    public async Task InsecureGoesIntoTheGamesLaunchOptions_Once_AndOutAgain_KeepingTheUsersOwn()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var game = fx.Game("Garrys Mod");
        Assert.Null(fx.Vm.LaunchArguments.Save(game, "-novid"));

        var added = fx.Vm.SourceLaunchArgument(game, add: true);

        Assert.True(added!.Success);
        Assert.Equal(UiLocalizationService.Text("Source.InsecureAdded"), added.Message);
        Assert.Equal("-novid -insecure", fx.Vm.LaunchArguments.Saved(game));
        Assert.Null(fx.Vm.SourceLaunchArgument(game, add: true)); // there already: nothing to say

        Assert.True(fx.Vm.SourceLaunchArgument(game, add: false)!.Success);
        Assert.Equal("-novid", fx.Vm.LaunchArguments.Saved(game));

        Assert.Null(fx.Vm.LaunchArguments.Save(game, null));
        fx.Vm.SourceLaunchArgument(game, add: true);
        fx.Vm.SourceLaunchArgument(game, add: false);
        Assert.Null(fx.Vm.LaunchArguments.Saved(game)); // nothing left: the entry goes
    }
}
