using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #358 (upstream 2.9.6.4 <c>d511cc9b</c>): Control from the Epic Games Store is detected as "Control"; upstream's manifest
/// maps that name to the RenoDX mod's "Control Ultimate Edition" (<c>wikiNameOverrides</c>). It gets what the Steam copy
/// gets: the mod, the install question with the OptiScaler frame generation offer, and the DLSS and renderer.ini steps.
/// </summary>
public sealed partial class ControlUePostInstallTests
{
    [Fact]
    public void EpicControl_WithTheManifestsWikiName_IsControlUltimateEdition_AndAnotherGameIsNot()
    {
        Assert.True(ControlUePostInstallService.IsControlUltimateEdition(new DetectedGame { Name = "Control", WikiNameOverride = ControlUePostInstallService.GameName }));
        Assert.True(ControlUePostInstallService.IsControlUltimateEdition(new DetectedGame { Name = ControlUePostInstallService.GameName }));
        Assert.False(ControlUePostInstallService.IsControlUltimateEdition(new DetectedGame { Name = "Control" }));
        Assert.False(ControlUePostInstallService.IsControlUltimateEdition(new DetectedGame { Name = "Control Resonant", WikiNameOverride = "Control Resonant" }));
    }

    [Fact]
    public async Task EpicControl_Install_RunsTheControlSteps()
    {
        var (game, service, store) = Arrange("Control");
        game.SteamAppId = null;
        game.HeroicAppName = "Calluna";
        game.Source = "Epic";
        game.WikiNameOverride = ControlUePostInstallService.GameName; // what the manifest's wikiNameOverrides gives this copy
        var bin = game.BinaryDirectory!;
        File.WriteAllText(Path.Combine(bin, "renderer.ini"), RendererIni);
        File.WriteAllText(Path.Combine(bin, "nvngx_dlss.dll"), "OLD-SR");

        var install = await service.InstallAsync(game, [game.ExecutablePath!]);

        Assert.True(install.Success, install.Message);
        Assert.True(File.Exists(Path.Combine(bin, "renodx-control-rr.addon64")));
        Assert.Equal("NEW-SR", File.ReadAllText(Path.Combine(bin, "nvngx_dlss.dll")));
        Assert.Equal("NEW-RR", File.ReadAllText(Path.Combine(bin, "nvngx_dlssd.dll")));
        Assert.Contains("\"m_eHDRPreset\": 2", File.ReadAllText(Path.Combine(bin, "renderer.ini")), StringComparison.Ordinal);
        Assert.True(store.Find(game, ManagedComponentKind.RenoDX)!.Metadata.ContainsKey(ControlUePostInstallService.MetadataKey));
    }
}
