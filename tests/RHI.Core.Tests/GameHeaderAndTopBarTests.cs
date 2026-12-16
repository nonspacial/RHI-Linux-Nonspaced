using System.Xml.Linq;
using RHI.Core.Services;
using RHI.Desktop.Layout;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;

namespace RHI.Core.Tests;

/// <summary>
/// #334 (upstream 2.9.6.4–2.9.6.10): the Tabs / Spotlight header puts name, tags, buttons, path and links on their own lines with
/// Hide in the right-click menu only, and shows the game folder's size after the path; the top bar frames Available Mods and
/// Shaders &amp; Addons; as the
/// window narrows it hides the last-checked time and the subtitle, then moves the links into the More menu. Upstream's ZeroHook and
/// Ultra+ Mod Manager buttons are not ported (#368: neither runs under Wine or Proton).
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class GameHeaderAndTopBarTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"rhi-header-{Guid.NewGuid():N}")).FullName;

    public GameHeaderAndTopBarTests() => UiLocalizationService.Apply("en-US");

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    // ---- folder size ------------------------------------------------------------------------------------------------

    [Fact]
    public void FolderSize_AddsUpTheGamesOwnFiles_NeverThroughALink()
    {
        var game = Directory.CreateDirectory(Path.Combine(_root, "Game")).FullName;
        File.WriteAllBytes(Path.Combine(game, "game.exe"), new byte[3000]);
        Directory.CreateDirectory(Path.Combine(game, "data"));
        File.WriteAllBytes(Path.Combine(game, "data", "pak0.pak"), new byte[2000]);
        var outside = Directory.CreateDirectory(Path.Combine(_root, "Elsewhere")).FullName;
        File.WriteAllBytes(Path.Combine(outside, "big.bin"), new byte[100_000]);
        Directory.CreateSymbolicLink(Path.Combine(game, "z"), outside); // a prefix's z: -> /
        File.CreateSymbolicLink(Path.Combine(game, "linked.bin"), Path.Combine(outside, "big.bin"));

        Assert.Equal(5000, GameFolderSize.Measure(game, CancellationToken.None));
        Assert.Equal(5000, GameFolderSize.Known(game, out var fresh));
        Assert.True(fresh);
        Assert.False(GameFolderSize.Known(game, out var later, DateTime.UtcNow.AddMinutes(11)) is null);
        GameFolderSize.Known(game, out later, DateTime.UtcNow.AddMinutes(11));
        Assert.False(later); // measured again after 10 minutes
        Assert.Null(GameFolderSize.Measure(Path.Combine(_root, "missing"), CancellationToken.None));
    }

    [Theory]
    [InlineData(512L, "512 B")]
    [InlineData(1536L, "1.5 KB")]
    [InlineData(13_207_024_435L, "12.3 GB")]
    public void FolderSize_IsWrittenAsUpstreamWritesIt(long bytes, string text) => Assert.Equal(text, GameFolderSize.Format(bytes));

    [Fact]
    public async Task TheHeaderLine_WaitsAMoment_ThenShowsTheSize_AndStopsWhenAnotherGameIsShown()
    {
        var waits = new List<TaskCompletionSource>();
        Task Delay(TimeSpan _, CancellationToken token)
        {
            var wait = new TaskCompletionSource();
            token.Register(() => wait.TrySetCanceled());
            waits.Add(wait);
            return wait.Task;
        }
        var measured = new List<string>();
        var line = new FolderSizeLine(Delay, (folder, _) => { measured.Add(folder); return 2048; });

        var first = line.ShowAsync("/games/first-" + Guid.NewGuid());
        Assert.Equal("", line.Text); // nothing known yet, and nothing read yet
        var second = line.ShowAsync("/games/second-" + Guid.NewGuid()); // the next game before the wait ended
        waits[1].SetResult();
        await second;
        await first;
        Assert.Single(measured); // the first game was never read
        Assert.StartsWith("/games/second-", measured[0]);
        Assert.Equal("  ·  2 KB", line.Text);
        Assert.Equal($"Size of the whole game folder: {measured[0]}", line.Tip);

        await line.ShowAsync(null); // Classic+, or no game
        Assert.Equal("", line.Text);
        Assert.Null(line.Tip);
    }

    // ---- the header (MainWindow.axaml) ------------------------------------------------------------------------------

    [Fact]
    public void TheHeader_HasOneThingPerLine_InUpstreamsOrder_AndNoHide()
    {
        var named = Xaml().Descendants().Where(e => Name(e) is not null).ToDictionary(e => Name(e)!);
        var left = named["TabsHeaderLeft"].Elements().Select(e => Name(e) ?? e.Name.LocalName).ToList();
        Assert.Equal(["TabsTitleRow", "TabsTags", "TabsHeaderActions", "TabsPathRow", "TabsFolderLinks", "TabsLinks"], left);
        Assert.Equal(["TabsTitle", "TabsFavourite", "TabsGameSettings"], named["TabsTitleRow"].Elements().Select(Name));
        Assert.Equal(["TabsTune", "SpotlightScreenshots"], named["TabsHeaderActions"].Elements().Select(Name));
        Assert.Contains("TabsFolderSize", named["TabsPathRow"].Elements().Select(Name));
        Assert.False(named.ContainsKey("TabsHide")); // right-click the game to hide it (upstream 2.9.6.10)
        Assert.Contains("Tune game", Language.L("Tune game"));
    }

    [Fact]
    public void TheTopBar_EndsItsLinksWithShadersAndAddons_AndTheCheckedTimeCollapsesFirst()
    {
        var row = Xaml().Descendants().Single(e => Name(e) == "ToolbarRow");
        var leading = row.Elements().Where(e => (string?)e.Attribute(XName.Get("ToolbarPanel.Slot", "using:RHI.Desktop.Views")) is "Leading"
                                                || e.Attributes().Any(a => a.Name.LocalName == "ToolbarPanel.Slot" && a.Value == "Leading"))
            .Select(Name).ToList();
        // No ZeroHook / Ultra+ Mod Manager (neither runs under Wine or Proton, #368), so no divider before them either.
        Assert.Equal(["LibraryToggleButton", "TopBarBrand", "NavAvailableMods", "NavShadersAddons"], leading);
        var checkedText = row.Descendants().Single(e => Name(e) == "TopBarCheckedText");
        Assert.Contains(checkedText.Attributes(), a => a.Name.LocalName == "ToolbarPanel.Collapsible" && a.Value == "True");
    }

    // ---- the narrow top bar (pure) ----------------------------------------------------------------------------------

    [Fact]
    public void NarrowerTopBar_MovesTheLinksIntoMore_BeforeAnyButtonOnTheRight()
    {
        // Leading group 600 wide with four links of 100 (the last ones go first); 300 of items on the right, a 40 px '…'.
        double[] links = [100, 100, 100, 100];
        double Budget(double available, double leading) => available - leading;
        Assert.Equal(4, ToolbarOverflow.LeadingKeptBeforeItems(600, links, 10, 300, 8, 40, l => Budget(1000, l))); // everything fits
        Assert.Equal(3, ToolbarOverflow.LeadingKeptBeforeItems(600, links, 10, 300, 8, 40, l => Budget(880, l))); // one link goes
        Assert.Equal(0, ToolbarOverflow.LeadingKeptBeforeItems(600, links, 10, 300, 8, 40, l => Budget(560, l))); // every link goes
        Assert.Null(ToolbarOverflow.LeadingKeptBeforeItems(600, links, 10, 300, 8, 40, l => Budget(400, l))); // then the items too
        Assert.Equal(160, ToolbarOverflow.LeadingWidthKeeping(600, links, 10, 0));
    }

    private static XDocument Xaml() => XDocument.Load(Path.Combine(LocalizationKeyUsageTests.RepoRoot(), "src", "RHI.Desktop", "Views", "MainWindow.axaml"));
    private static string? Name(XElement e) => (string?)e.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"));
}
