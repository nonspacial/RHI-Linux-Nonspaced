using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Desktop.Views;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// #355 (upstream 2.9.6.4 <c>SettingsHandler.Luma</c>): Settings › ReShade, RenoDX &amp; Luma gets a Luma card, last in the
/// section (after ReShade defaults (Linux), as the settings-ui placement table says), once a game has RHI's standalone Luma:
/// Install ReShade with Luma (default On) on the left, Luma menu key and Write key to all Luma games on the right.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class LumaSettingsCardTests
{
    public LumaSettingsCardTests() => UiLocalizationService.Apply("en-US");

    private static RHI.Desktop.Views.Dialogs.SettingsDialogView Page(ViewModelFixture fx)
    {
        UiLocalizationService.Apply("en-US");
        return new() { DataContext = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null)) };
    }

    private static List<string> ReShadeCards(Control view)
        => view.GetLogicalDescendants().OfType<StackPanel>().Single(p => (p.Tag as string) == "Section:ReShade")
            .Children.OfType<Border>().Where(b => b.Classes.Contains("settingsCard"))
            .Select(card => card.GetLogicalDescendants().OfType<TextBlock>().First(t => t.Classes.Contains("settingsCardTitle")).Text ?? "")
            .ToList();

    // r1 C6 (upstream FeatureFlags.LumaStandalone): the manifest's featureFlags.lumaStandalone shows the card before any game
    // has a standalone build, so Install ReShade with Luma can be chosen first.
    [Fact]
    public async Task TheManifestsLumaStandaloneFlag_ShowsTheCardBeforeAnyGameHasIt()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        fx.Managed.LumaStandaloneOffered = true;
        Assert.Equal("Luma", ReShadeCards(Page(fx))[^1]);
    }

    [Fact]
    public async Task ManifestFlag_IsRead_AndAMissingOneIsOff()
    {
        static UpstreamRhiManifestService Manifest(string json) => new(new HttpClient(new Json(json)), "https://example.test/manifest.json");
        Assert.True(await Manifest("""{ "version": 2, "featureFlags": { "lumaStandalone": true } }""").FetchLumaStandaloneFlagAsync());
        Assert.False(await Manifest("""{ "version": 2, "featureFlags": { "hsf": true } }""").FetchLumaStandaloneFlagAsync());
        Assert.False(await Manifest("""{ "version": 2 }""").FetchLumaStandaloneFlagAsync());
    }

    private sealed class Json(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") });
    }

    [Fact]
    public void Card_ReadsTheSavedChoices_WritesTheChosenKeyToAll_AndResetsToUpstreamsDefaults()
    {
        var written = new List<int>();
        var card = new LumaSettingsCard(new LinuxAppSettings { LumaInstallsReShade = false, LumaMenuKey = 0x70 },
            key => { written.Add(key); return Task.FromResult("written"); }, _ => { });

        Assert.False(card.InstallsReShade);
        Assert.Equal(0x70, card.Key); // F1
        card.Control.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "LumaMenuKeyWriteAll").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal([0x70], written);

        card.Reset(new LinuxAppSettings());
        Assert.True(card.InstallsReShade);
        Assert.Equal(0, card.Key);
    }
}
