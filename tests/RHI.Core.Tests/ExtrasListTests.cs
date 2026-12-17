using System.Xml.Linq;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// #364 (upstream 2.9.5 22865dfb, 2.9.6.8 3175b857, 2.9.6.10 b411cdc2), headless: the frame generation tools are grouped in
/// Extras by what the game needs ("Frame Gen for Any Game", "Games With DLSS Frame Gen"), each with the cards, games and APIs
/// it supports; Hide this component (kept per user, an installed one still shows, Show hidden brings it back); Detailed /
/// Compact (Tabs and Spotlight only). The Components section keeps the other rows.
/// </summary>
[Collection(UiLanguageCollection.Name)]
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class ExtrasListTests
{
    private static List<ComponentRowViewModel> Rows(ViewModelFixture fx, DetectedGame game)
    {
        var files = Directory.EnumerateFiles(game.InstallPath!, "*", SearchOption.AllDirectories).ToArray();
        var components = ComponentProbe.Probe(game, files);
        fx.Managed.Decorate(game, components);
        return components.Where(ComponentRowViewModel.IsShown)
            .Select(c => new ComponentRowViewModel(c, new CommunityToolkit.Mvvm.Input.RelayCommand(() => { }))).ToList();
    }

    [Fact]
    public async Task HideThisComponent_IsKeptPerUser_ShowHiddenBringsItBack_AndAnInstalledOneStillShows()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var game = ExtrasConflictsTests.FgGame(fx, "Hidden");
        var path = Path.Combine(fx.Root, "extras-view.json");
        var list = new ExtrasListPresenter(new ExtrasViewStore(path), () => false);
        list.Rebuild(Rows(fx, game));

        var status = list.SetHidden(ExtrasListPresenter.Ids.UniversalMfg, hidden: true);

        Assert.Equal("Universal MFG Unlocker is hidden from Extras. Bring it back with Show hidden, at the top of Extras.", status);
        Assert.DoesNotContain(list.GamesWithDlssFrameGenRows, r => r.Kind == ManagedComponentKind.Rtx40MfgStandalone);
        Assert.Equal((1, "Show hidden (1)"), (list.HiddenCount, list.ShowHiddenText));
        // Kept for the next start (per user, under RhiConfig).
        var again = new ExtrasListPresenter(new ExtrasViewStore(path), () => false);
        again.Rebuild(Rows(fx, game));
        Assert.DoesNotContain(again.GamesWithDlssFrameGenRows, r => r.Kind == ManagedComponentKind.Rtx40MfgStandalone);

        list.ToggleShowHidden();
        var shown = list.GamesWithDlssFrameGenRows.Single(r => r.Kind == ManagedComponentKind.Rtx40MfgStandalone);
        Assert.True(shown.HiddenShown);
        Assert.False(shown.ShowsActionButton); // only Show again
        Assert.Equal(0.6, shown.RowOpacity);
        Assert.Equal(UiLocalizationService.Text("Exs.ShowAgain"), shown.ExtrasMenuText);
        Assert.Equal("Done", list.ShowHiddenText);

        // HSF hidden too; then every row hidden.
        list.ToggleShowHidden();
        Assert.Equal("HSF is hidden from Extras. Bring it back with Show hidden, at the top of Extras.", list.SetHidden(ExtrasListPresenter.Ids.Hsf, true));
        Assert.False(list.ShowHsf);
        foreach (var id in new[] { ExtrasListPresenter.Ids.RtxEncore, ExtrasListPresenter.Ids.DlssEnabler, ExtrasListPresenter.Ids.MfgUnlock, ExtrasListPresenter.Ids.Dlssg2030 })
            list.SetHidden(id, true);
        Assert.True(list.EverythingHidden);

        // Installed: it still shows (so it can be updated, set up and removed), and does not count as hidden.
        ExtrasConflictsTests.Seed(fx, game, ManagedComponentKind.Rtx40MfgStandalone, "version.dll");
        fx.Records.Find(game, ManagedComponentKind.Rtx40MfgStandalone)!.Metadata["UMFG.ProxyName"] = "version.dll";
        list.Rebuild(Rows(fx, game));
        var installed = list.GamesWithDlssFrameGenRows.Single(r => r.Kind == ManagedComponentKind.Rtx40MfgStandalone);
        Assert.False(installed.HiddenShown);

        Assert.Equal("Universal MFG Unlocker shows in Extras again.", list.SetHidden(ExtrasListPresenter.Ids.UniversalMfg, false));
    }
}
