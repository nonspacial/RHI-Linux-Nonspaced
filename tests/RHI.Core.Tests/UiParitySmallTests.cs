using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// #309 small UI parity (upstream 2.8.9–2.9.2): the quieter Favourite button, the store badge's Steam Community link, greyed
/// library names for games without ReShade, the HDR / resolution launch tooltips and a game added by hand opening at once.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class UiParitySmallTests
{

    // The fixture's games come from the scan; this adds one by hand and waits for it to be listed.
    private static async Task<IDisposable> Started(ViewModelFixture fx, DetectedGame game)
    {
        var (added, message) = await fx.Vm.ManualGames.TryAddManualGameAsync(
            new LinuxManualGameEntry { Name = game.Name, InstallPath = game.InstallPath, ExecutablePath = game.ExecutablePath });
        Assert.True(added, message);
        return new Nothing();
    }

    private sealed class Nothing : IDisposable
    {
        public void Dispose() { }
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(1091500, null, "https://steamcommunity.com/app/1091500")] // the Steam library's app id
    [InlineData(null, 2050650, "https://steamcommunity.com/app/2050650")] // a non-Steam game the manifest knows on Steam
    [InlineData(1091500, 2050650, "https://steamcommunity.com/app/2050650")] // the manifest first, as upstream
    [InlineData(0, null, null)]
    public void StoreBadge_OpensTheSteamCommunityPage_WhenAnAppIdIsKnown(int? steamAppId, int? manifestOverride, string? expected)
    {
        var game = new DetectedGame { Name = "Game", SteamAppId = steamAppId, ManifestSteamAppIdOverride = manifestOverride };
        Assert.Equal(expected, MainWindowViewModel.SteamCommunityUrl(game));
    }

    [Fact]
    public async Task AGameAddedByHand_OpensAtOnce_ClearingTheSearchAndFilterThatWouldHideIt()
    {
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        using (await Started(fx, fx.Game("Epsilon"))) { }
        fx.Vm.LibraryFilterMode = "Favourites";
        fx.Vm.SearchText = "Epsilon";

        var zeta = fx.Game("Zeta");
        var (added, message) = await fx.Vm.ManualGames.TryAddManualGameAsync(
            new LinuxManualGameEntry { Name = "Zeta", InstallPath = zeta.InstallPath, ExecutablePath = zeta.ExecutablePath });

        Assert.True(added, message);
        Assert.Equal("Zeta", fx.Vm.SelectedGame?.Name);
        Assert.Equal("", fx.Vm.SearchText);
        Assert.Equal("All Games", fx.Vm.LibraryFilterMode);
        Assert.Contains(fx.Vm.Games, row => row.Name == "Zeta");
    }

    [Fact]
    public async Task AGameAddedByHand_KeepsASearchThatShowsIt()
    {
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        using (await Started(fx, fx.Game("Eta One"))) { }
        fx.Vm.SearchText = "Eta";

        var two = fx.Game("Eta Two");
        var (added, message) = await fx.Vm.ManualGames.TryAddManualGameAsync(
            new LinuxManualGameEntry { Name = "Eta Two", InstallPath = two.InstallPath, ExecutablePath = two.ExecutablePath });

        Assert.True(added, message);
        Assert.Equal("Eta Two", fx.Vm.SelectedGame?.Name);
        Assert.Equal("Eta", fx.Vm.SearchText); // it shows under the search: nothing to clear
    }
}
