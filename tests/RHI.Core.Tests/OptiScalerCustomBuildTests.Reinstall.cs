using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// w15/nr-optiscaler (#370, upstream 2.9.6.4 3bbe3271): Reinstall in OptiScaler's ⚙ installs the same version again through
/// the version switch's steps: the files come back fresh, the user's OptiScaler.ini values stay.
/// </summary>
public sealed partial class OptiScalerCustomBuildTests
{
    [Fact]
    public async Task Reinstall_InstallsTheSameVersionAgain_PuttingBackAMissingFile_AndKeepsTheUsersIniValues()
    {
        var a = (await Import(WriteBuild(Path.Combine(_root, "ra"), os10: true, marker: "A"), "Build A")).Build!;
        var (game, store) = Game("reinstall");
        var managed = Managed(store, out _);
        Assert.True((await managed.InstallOptiScalerAsync(game, a.Variant)).Success);
        var ini = Path.Combine(game.BinaryDirectory!, "OptiScaler.ini");
        OptiScalerIniEditor.SetValuesInFile(ini, [("Plugins", "LoadReshade", "true")]);
        var marker = Path.Combine(game.BinaryDirectory!, "marker.dll");
        var original = File.ReadAllBytes(marker);
        File.Delete(marker); // a file that went missing (an antivirus, a game update)

        var reinstalled = await managed.ReinstallOptiScalerAsync(game);

        Assert.True(reinstalled.Success, reinstalled.Message);
        Assert.StartsWith(LinuxManagedComponentService.ReinstalledPrefix + "Custom: Build A.", reinstalled.Message, StringComparison.Ordinal);
        Assert.Equal(a.Variant, managed.GetInstalledOptiScalerVariant(game));
        Assert.Equal(original, File.ReadAllBytes(marker));
        Assert.Equal("true", OptiScalerIniEditor.GetValueInFile(ini, "Plugins", "LoadReshade"));
    }

    [Fact]
    public async Task Reinstall_WithoutRhisOptiScaler_SaysSoAndChangesNothing()
    {
        var (game, store) = Game("reinstall-none");
        var managed = Managed(store, out _);

        var result = await managed.ReinstallOptiScalerAsync(game);

        Assert.False(result.Success);
        Assert.Equal(LinuxManagedComponentService.SwitchNotInstalledMessage, result.Message);
    }
}
