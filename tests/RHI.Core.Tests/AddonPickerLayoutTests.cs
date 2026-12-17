using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Desktop.Views;
using RHI.Desktop.Views.Dialogs;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #351 (upstream 2.9.6.8 <c>AddonPickerUi</c>), headless: the add-on picker is laid out like the Shader Picker — a
/// toolbar that stays put above the scrolling cards (search, Open Custom Folder, filter pills, "n of m enabled"), cards by
/// category in two columns, version badges and Details links; and the shader packs get Details links too.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class AddonPickerLayoutTests
{
    private static ShaderAddonManagerUiSnapshot Catalog() => new(
        [
            new ReShadeShaderPackInfo("Lilium", "Lilium HDR Shaders", "", "Essential", RepositoryUrl: "https://github.com/EndlesslyFlowering/ReShade_HDR_shaders"),
            new ReShadeShaderPackInfo("Mine", "My pack", "", "Custom", IsCustom: true),
        ],
        ["Lilium"],
        [
            new ReShadeAddonCatalogItem("rest-pav-osmolski", "ReshadeEffectShaderToggler (REST Enhanced) by Pav-Osmolski", "Enhanced fork of REST",
                "https://github.com/Pav-Osmolski/ReshadeEffectShaderToggler", false, false, false, true, "v1.7.8.680"),
            new ReShadeAddonCatalogItem("renodx-hdr-meta", "HDR metadata", "", null, false, false, true, true),
            new ReShadeAddonCatalogItem("screenshot-x", "Screenshot helper", "Saves screenshots", null, false, false, true, true),
            new ReShadeAddonCatalogItem("custom-mine", "mine", "", null, true, false, false, true),
        ],
        ["screenshot-x"], "/tmp/custom-shaders", "/tmp/custom-addons");

    private static ShaderAddonsDialogViewModel Model(ShaderAddonManagerUiSnapshot? catalog = null)
    {
        UiLocalizationService.Apply("en-US");
        return new ShaderAddonsDialogViewModel(catalog ?? Catalog(), "Tunic", (_, _) => Task.FromResult(ComponentOperationResult.Ok("done")),
            _ => (true, null), _ => Task.CompletedTask, _ => { });
    }

    private static (ShaderAddonsDialogView View, ShaderAddonsDialogViewModel Model) Show(ShaderAddonManagerUiSnapshot? catalog = null)
    {
        OwnTheUiThread();
        var model = Model(catalog);
        return (new ShaderAddonsDialogView { DataContext = model }, model);
    }

    // The view's lists check Avalonia's UI thread (CollectionChangedEventManager), which binds to the first thread that
    // touched it; with no app running in the test host that may be another test's worker. Avalonia's own test reset
    // (internal Dispatcher.ResetBeforeUnitTests) binds it to this thread, and only when it is bound elsewhere.
    private static void OwnTheUiThread()
    {
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) return;
        var reset = typeof(Avalonia.Threading.Dispatcher).GetMethod("ResetBeforeUnitTests",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
            ?? throw new InvalidOperationException("Avalonia's Dispatcher.ResetBeforeUnitTests is gone");
        reset.Invoke(null, null);
    }

    [Fact]
    public void AddonTab_SearchAndPills_HideTheCardsTheyDoNotMatch()
    {
        var model = Model();

        model.AddonSearch = "screenshot";
        Assert.Equal(["screenshot-x"], model.Addons.Where(row => row.IsVisible).Select(row => row.Id));
        Assert.False(model.NoAddonMatches);

        model.AddonSearch = "";
        model.AddonFilters.Single(p => p.Key == ShaderAddonsDialogViewModel.FilterEnabled).SelectCommand.Execute(null);
        Assert.Equal(["screenshot-x"], model.Addons.Where(row => row.IsVisible).Select(row => row.Id));
        Assert.True(model.AddonFilters.Single(p => p.Key == ShaderAddonsDialogViewModel.FilterEnabled).IsActive);

        model.Addons.Single(row => row.Id == "screenshot-x").IsChecked = false;
        Assert.True(model.NoAddonMatches);
        Assert.Equal("0 of 4 enabled", model.AddonSummary);
        Assert.Equal("Enabled", model.AddonFilters.Single(p => p.Key == ShaderAddonsDialogViewModel.FilterEnabled).Label);

        model.AddonFilters.Single(p => p.Key == nameof(AddonCategory.ShaderToggling)).SelectCommand.Execute(null);
        Assert.Equal(["rest-pav-osmolski"], model.Addons.Where(row => row.IsVisible).Select(row => row.Id));
    }

    [Fact]
    public void ShaderTab_EveryPackWithARepository_HasADetailsLink_ThatOpensIt()
    {
        var (view, model) = Show();
        var lilium = model.ShaderItems.OfType<ShaderPackRow>().Single(row => row.Id == "Lilium");
        Assert.True(lilium.HasDetails);
        Assert.False(model.ShaderItems.OfType<ShaderPackRow>().Single(row => row.Id == "Mine").HasDetails);
        var shaders = view.GetLogicalDescendants().OfType<ItemsControl>().First(c => c.ItemsSource == model.ShaderItems);
        var row = shaders.DataTemplates.Single(t => t.Match(lilium)).Build(lilium)!;
        row.DataContext = lilium;
        var details = row.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == "Details");
        Assert.True(details.IsVisible);

        string? opened = null;
        model.OpenLink = (string url, out string? error) => { opened = url; error = null; return true; };
        lilium.DetailsCommand.Execute(null);
        Assert.Equal("https://github.com/EndlesslyFlowering/ReShade_HDR_shaders", opened);
    }
}
