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

    // The add-on tab's real templates: a category section and its items panel, and a card for each row.
    private static (AutoFitPanel Panel, IReadOnlyList<Control> Cards) Section(ShaderAddonsDialogView view, AddonSection section)
    {
        var sections = view.GetLogicalDescendants().OfType<ItemsControl>().Single(c => c.Name == "AddonSectionList");
        var built = sections.ItemTemplate!.Build(section)!;
        built.DataContext = section;
        var cards = built.GetLogicalDescendants().OfType<ItemsControl>().Single();
        var panel = (AutoFitPanel)cards.ItemsPanel.Build()!;
        var controls = section.Cards.Select(row =>
        {
            var card = cards.ItemTemplate!.Build(row)!;
            card.DataContext = row;
            panel.Children.Add(card);
            return card;
        }).ToList();
        return (panel, controls);
    }

    private static void Layout(Control control, double width)
    {
        control.Measure(new Size(width, double.PositiveInfinity));
        control.Arrange(new Rect(0, 0, width, control.DesiredSize.Height));
    }

    [Fact]
    public void AddonTab_HasTheStickyToolbar_PillsCountAndCardsByCategory()
    {
        var (view, model) = Show();

        var toolbar = view.GetLogicalDescendants().OfType<StackPanel>().Single(p => p.Name == "AddonToolbar");
        Assert.DoesNotContain(toolbar.GetLogicalAncestors(), ancestor => ancestor is ScrollViewer); // stays at the top
        Assert.Contains(view.GetLogicalDescendants().OfType<ScrollViewer>(),
            scroll => scroll.GetLogicalDescendants().OfType<ItemsControl>().Any(c => c.Name == "AddonSectionList")); // the cards scroll
        Assert.NotNull(toolbar.GetLogicalDescendants().OfType<TextBox>().SingleOrDefault(t => t.Name == "AddonSearchBox"));
        Assert.Equal("Open Custom Folder", toolbar.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "OpenCustomAddonFolder").Content);
        Assert.NotNull(toolbar.GetLogicalDescendants().OfType<ItemsControl>().SingleOrDefault(c => c.Name == "AddonFilterPills"));
        Assert.NotNull(toolbar.GetLogicalDescendants().OfType<TextBlock>().SingleOrDefault(t => t.Name == "AddonSummaryText"));

        Assert.Equal(["All", "Enabled (1)", "HDR & Display", "Shader Toggling (REST)", "Capture & Screenshots", "Custom Addons"],
            model.AddonFilters.Select(p => p.Label));
        Assert.Equal("1 of 4 enabled", model.AddonSummary);
        Assert.Equal(["HDR & Display  (1)", "Shader Toggling (REST)  (1)", "Capture & Screenshots  (1 / 1)", "Custom Addons  (1)"],
            model.AddonSections.Select(s => s.Heading));

        // A card shows the name, the version badge, the architectures and the Details link.
        var rest = model.Addons.Single(row => row.Id == "rest-pav-osmolski");
        Assert.Equal("v1.7.8.680", rest.Badge);
        Assert.Equal("Local", model.Addons.Single(row => row.Id == "custom-mine").Badge);
        var (panel, cards) = Section(view, model.AddonSections.Single(s => s.Category == AddonCategory.ShaderToggling));
        Assert.Equal((350, 2), (panel.MinColumnWidth, panel.MaxColumns)); // upstream AutoFitGrid MinColumnWidth 350, MaxColumns 2
        var card = Assert.Single(cards);
        Assert.Contains("addonCard", card.Classes);
        var texts = card.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("ReshadeEffectShaderToggler (REST Enhanced) by Pav-Osmolski", texts);
        Assert.Contains("v1.7.8.680", texts);
        Assert.Contains("x64", texts);
        Assert.Contains("Enhanced fork of REST", texts);
        Assert.Contains(card.GetLogicalDescendants().OfType<Button>(), b => b.Content as string == "Details");
        Assert.Single(card.GetLogicalDescendants().OfType<ToggleSwitch>());
    }

    [Fact]
    public void AddonTab_TwoCardsInOneCategory_SitSideBySide_AndANarrowDialogStacksThem()
    {
        var (view, model) = Show(Catalog() with
        {
            Addons = [new ReShadeAddonCatalogItem("a-util", "Alpha", "", null, false, false, true, true), new ReShadeAddonCatalogItem("b-util", "Beta", "", null, false, false, true, true)],
        });
        // The section's real items panel; the cards stand in as fixed-height boxes (this host cannot measure text).
        var (panel, _) = Section(view, model.AddonSections.Single());
        panel.Children.Clear();
        Border[] cards = [new() { Height = 80 }, new() { Height = 80 }];
        panel.Children.AddRange(cards);
        Layout(panel, 900);
        Assert.Equal(cards[0].Bounds.Y, cards[1].Bounds.Y);
        Assert.True(cards[1].Bounds.X > cards[0].Bounds.X);

        Layout(panel, 500);
        Assert.True(cards[1].Bounds.Y > cards[0].Bounds.Y);
        Assert.Equal(cards[0].Bounds.X, cards[1].Bounds.X);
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

    [Theory]
    [InlineData("https://github.com/crosire/reshade-shaders/archive/refs/heads/master.zip", "https://github.com/crosire/reshade-shaders")]
    [InlineData("https://api.github.com/repos/EndlesslyFlowering/ReShade_HDR_shaders/releases/latest", "https://github.com/EndlesslyFlowering/ReShade_HDR_shaders")]
    [InlineData("https://gitlab.com/group/sub/proj/-/archive/main/proj.zip", "https://gitlab.com/group/sub/proj")]
    [InlineData("http://github.com/owner/repo/archive/main.zip", null)]
    [InlineData("https://example.com/shaders.zip", null)]
    [InlineData(null, null)]
    public void DeriveRepoUrl_IsUpstreamsRule(string? url, string? expected)
        => Assert.Equal(expected, ReShadeShaderPackService.DeriveRepoUrl(url));

    [Fact]
    public void TheCatalogue_HasUpstreams23NewPacks_EachWithARepositoryPage()
    {
        string[] added =
        [
            "PotatoFXHdr", "JakobShades", "VerFX", "UniqFX", "NiceGuyShaders", "MLUT", "ZNFX", "QuarkFX", "LordbeanShaders",
            "GaramondShaders", "HybredShaders", "OccultBox", "LXAA", "RCAS", "PSMAA", "CRTStandalone", "SonyMegatron", "Bandither",
            "CRTDusha", "AuthenticGBC", "ReshadeXhair", "BurnInDim", "AccessibilityShaders",
        ];
        var byId = ReShadeShaderPackCatalog.DefaultPacks.ToDictionary(p => p.Id);
        Assert.All(added, id => Assert.True(byId.ContainsKey(id), id));
        Assert.All(ReShadeShaderPackCatalog.DefaultPacks, p => Assert.NotNull(ReShadeShaderPackService.DeriveRepoUrl(p.Url)));
        Assert.Equal(["iMMERSE"], byId["JakobShades"].Requires);
        Assert.Equal(ReShadeShaderPackCategory.Recommended, byId["QdOledAplFixer"].Category); // upstream 2.9.6.6 manifest note
    }
}
