using System.Xml.Linq;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Cli;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// w15/experimental (#367, upstream 2.9.6 DetailPanelBuilder.Experimental), headless: the Experimental section sits between
/// Neural Rendering and Management in every layout, with upstream's groups (Ray Tracing: URTI, Global Illumination: CRCGI,
/// Reprojection: FrameWarp) and its notice; the rows leave the Components section; FrameWarp is listed with why it doesn't
/// run under Proton yet, and its Install is greyed out. #368: ZeroHook and Ultra+ Mod Manager answer "not on Linux".
/// </summary>
[Collection(UiLanguageCollection.Name)]
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class ExperimentalSectionTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static XDocument MainWindow()
        => XDocument.Load(Path.Combine(LocalizationKeyUsageTests.RepoRoot(), "src", "RHI.Desktop", "Views", "MainWindow.axaml"));

    private static XElement Named(XContainer doc, string name) => doc.Descendants().Single(e => (string?)e.Attribute(X + "Name") == name);

    private static List<ComponentRowViewModel> Rows(ViewModelFixture fx, DetectedGame game)
    {
        var files = Directory.EnumerateFiles(game.InstallPath!, "*", SearchOption.AllDirectories).ToArray();
        var components = ComponentProbe.Probe(game, files);
        fx.Managed.Decorate(game, components);
        return components.Where(ComponentRowViewModel.IsShown)
            .Select(c => new ComponentRowViewModel(c, new CommunityToolkit.Mvvm.Input.RelayCommand(() => { }))).ToList();
    }

    [Fact]
    public void TheSection_HasUpstreamsNoticeAndGroups_InOrder_EachWithTheComponentRowTemplate()
    {
        var doc = MainWindow();
        var section = Named(doc, "ExperimentalSection");
        Assert.Equal("Experimental", (string?)section.Attribute("Tag"));
        var body = Named(section, "ExperimentalSectionBody").Elements().ToList();
        Assert.Equal("{DynamicResource Exp.Notice}", (string?)body[0].Attribute("Text"));
        Assert.Equal(["{DynamicResource Exp.RayTracing}", "ExperimentalRayTracing", "{DynamicResource Exp.GlobalIllumination}", "ExperimentalGlobalIllumination",
                "{DynamicResource Exp.Reprojection}", "ExperimentalReprojection"],
            body.Skip(1).Select(e => (string?)e.Attribute(X + "Name") ?? (string?)e.Attribute("Text")));
        Assert.All(body.Where(e => e.Name.LocalName == "ItemsControl"),
            e => Assert.Equal("{StaticResource ComponentRowTemplate}", (string?)e.Attribute("ItemTemplate")));
        Assert.Equal(["{Binding List.RayTracingRows}", "{Binding List.GlobalIlluminationRows}", "{Binding List.ReprojectionRows}"],
            body.Where(e => e.Name.LocalName == "ItemsControl").Select(e => (string?)e.Attribute("ItemsSource")));
        // The section's header has the parts every section has (drag handle, toggle, collapsed summary).
        Assert.NotNull(Named(section, "ExperimentalSectionToggle"));
        Assert.NotNull(Named(section, "ExperimentalSectionSummary"));
        // URTI's and CRCGI's ⚙ in the shared row template.
        var template = doc.Descendants().Single(e => (string?)e.Attribute(X + "Key") == "ComponentRowTemplate");
        Assert.Single(template.Descendants(), e => (string?)e.Attribute("Click") == "ExperimentalSettings_Click" && (string?)e.Attribute("IsVisible") == "{Binding HasExperimentalSettings}");
    }

    [Fact]
    public void TheSection_IsBetweenNeuralRenderingAndManagement_InTabsSpotlightAndAtAGlance_WithUpstreamsName()
    {
        var tabs = GamePageSections.TabOrder.ToList();
        Assert.Equal(tabs.IndexOf(GamePageSections.NeuralRendering) + 1, tabs.IndexOf(GamePageSections.Experimental));
        Assert.Equal(tabs.IndexOf(GamePageSections.Management) - 1, tabs.IndexOf(GamePageSections.Experimental));
        // Spotlight's Tune tiles: six, three per row (upstream 2.9.6.3: Extras, DLSS / Streamline, Driver Settings, then Neural
        // Rendering, Experimental, Management).
        Assert.Equal([GamePageSections.Extras, GamePageSections.Dlss, GamePageSections.Driver, GamePageSections.NeuralRendering, GamePageSections.Experimental, GamePageSections.Management],
            SpotlightPresenter.TuneSections);
        Assert.Equal("Experimental", GamePageSections.Title(GamePageSections.Experimental));
        UiLocalizationService.Apply("de");
        try { Assert.Equal("Experimentell", GamePageSections.Title(GamePageSections.Experimental)); } // upstream's translation
        finally { UiLocalizationService.Apply("en-US"); }
    }

    [Fact]
    public async Task TheRows_AreGroupedInExperimental_NotInComponents_AndFrameWarpSaysWhyItCantBeInstalled()
    {
        UiLocalizationService.Apply("en-US"); // the notes are compared in English
        using var fx = await ViewModelFixture.StartAsync([]);
        var game = ExtrasConflictsTests.FgGame(fx, "Experimental");
        var list = fx.Vm.Extras.List;

        fx.Vm.Components.Clear();
        foreach (var row in Rows(fx, game)) fx.Vm.Components.Add(row);

        Assert.Equal([ManagedComponentKind.Urti], list.RayTracingRows.Select(r => r.Kind));
        Assert.Equal([ManagedComponentKind.Crcgi], list.GlobalIlluminationRows.Select(r => r.Kind));
        Assert.Equal([ManagedComponentKind.FrameWarp], list.ReprojectionRows.Select(r => r.Kind));
        Assert.DoesNotContain(list.ComponentSectionRows, r => ExtrasListPresenter.IsExperimentalRow(r.Kind));

        var urti = list.RayTracingRows.Single();
        Assert.True(urti.IsActionEnabled); // a 64-bit DirectX 12 Windows game
        Assert.Equal(LinuxManagedComponentService.UrtiAvailableNote, urti.Note);
        Assert.Equal(UrtiDeploymentService.RepositoryUrl, urti.GitHubInfoUrl);
        var frameWarp = list.ReprojectionRows.Single();
        Assert.False(frameWarp.IsActionEnabled);
        Assert.Equal(FrameWarpSupport.NotOnProtonMessage, frameWarp.Note);
        Assert.Empty(list.ExperimentalInstalled);
        Assert.Equal(UiLocalizationService.Text("Glance.Empty"), fx.Vm.GlanceText(GamePageSections.Experimental));
    }

    [Fact]
    public async Task UrtiIsGreyedOut_WithItsReason_InAGameItCantGoIn_AndAnInstalledRowShowsItsVersion()
    {
        UiLocalizationService.Apply("en-US"); // the notes are compared in English
        using var fx = await ViewModelFixture.StartAsync([]);
        var game = ExtrasConflictsTests.FgGame(fx, "Dx11");
        game.GraphicsApi = GraphicsApi.DirectX11;

        var rows = Rows(fx, game);
        var urti = rows.Single(r => r.Kind == ManagedComponentKind.Urti);
        Assert.False(urti.IsActionEnabled);
        Assert.Equal("URTI" + UrtiDeploymentService.NeedsDx12Tail, urti.Note);
        Assert.True(rows.Single(r => r.Kind == ManagedComponentKind.Crcgi).IsActionEnabled); // CRCGI goes in any game

        ExtrasConflictsTests.Seed(fx, game, ManagedComponentKind.Crcgi, "CRCGI_v3_Compute.addon64");
        var crcgiRecord = fx.Records.Find(game, ManagedComponentKind.Crcgi)!;
        crcgiRecord.Version = "3";
        crcgiRecord.Metadata[CrcgiDeploymentService.MetaBuild] = nameof(CrcgiBuild.Compute);
        fx.Records.Upsert(crcgiRecord);
        var crcgi = Rows(fx, game).Single(r => r.Kind == ManagedComponentKind.Crcgi);
        Assert.Equal(ComponentAvailability.Installed, crcgi.Availability);
        Assert.True(crcgi.ManagedByRhi && crcgi.IsActionEnabled && crcgi.IsRemoveAction);
        Assert.EndsWith("· 3", crcgi.Status);
        Assert.Equal(CrcgiDeploymentService.ComputeBuildNote, crcgi.Note);

        // The installed item is listed under Experimental (collapsed header, At a glance), not under Components (the proof's
        // first build showed "CRCGI 3" in the collapsed Components header).
        fx.Vm.Components.Clear();
        foreach (var row in Rows(fx, game)) fx.Vm.Components.Add(row);
        Assert.Equal("CRCGI 3", fx.Vm.GlanceText(GamePageSections.Experimental));
        Assert.DoesNotContain("CRCGI", fx.Vm.GlanceText(GamePageSections.Components));
    }

    [Fact]
    public void ZeroHookAndUltraPlusManager_AnswerNotOnLinux_WithWhy()
    {
        foreach (var command in new[] { "zerohook", "ultraplus-manager" })
        {
            var reply = ControlAvailability.Unavailable(command, new RHI.CliProtocol.ControlRequest(1, command));
            Assert.NotNull(reply);
            Assert.Contains("not available on Linux", reply!.Error!.Message, StringComparison.Ordinal);
        }
        Assert.Contains(ControlAvailability.NotAvailableCommands, line => line.StartsWith("zerohook: not available on Linux", StringComparison.Ordinal));
    }
}
