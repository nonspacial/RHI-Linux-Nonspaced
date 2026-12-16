using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using RHI.Core.Models;
using RHI.Desktop.ViewModels;
using RHI.Desktop.Views;

namespace RHI.Core.Tests;

/// <summary>
/// w15/library (#344, upstream 2.9.5 "Manage collections" and the Ctrl / Shift multi-select): create, rename, reorder and
/// delete collections, tick games in and out with a search, Add all / Remove all on everything the search finds, members
/// RHI no longer finds listed, and the bulk menu for several picked games. The window's content built headless.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class ManageCollectionsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-manage-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private List<DetectedGame> Games()
    {
        string Dir(string name) => Directory.CreateDirectory(Path.Combine(_root, "games", name)).FullName;
        return
        [
            new() { Name = "Forza Horizon 5", Source = "Steam", SteamAppId = 1551360, InstallPath = Dir("forza") },
            new() { Name = "DiRT Rally 2.0", Source = "Steam", SteamAppId = 690790, InstallPath = Dir("dirt") },
            new() { Name = "Elden Ring", Source = "Steam", SteamAppId = 1245620, InstallPath = Dir("elden") },
        ];
    }

    private static ManageCollectionsViewModel Model(ViewModelFixture fx, string? selected = null)
        => new(fx.Vm.Collections, () => fx.Vm.AllLibraryGames, selected);

    [Fact]
    public async Task CreateRenameReorderDelete_AllSaved_TheGamesNeverTouched()
    {
        using var fx = await ViewModelFixture.StartAsync(Games());
        var model = Model(fx);
        Assert.False(model.HasCollections);
        Assert.Equal("Collection 1", model.NextFreeName());

        Assert.True(model.Create("Racing"));
        Assert.Equal("Racing", model.Selected);
        Assert.Equal("Created Racing. Tick the games that belong in it.", model.Status);
        Assert.True(model.Create("RPG"));
        Assert.False(model.Create("racing")); // already used, any case
        Assert.Equal(["Racing", "RPG"], model.Collections.Select(c => c.Name));

        Assert.True(model.CanMoveUp); // RPG is picked, second
        model.Move(-1);
        Assert.Equal(["RPG", "Racing"], fx.Library.Load().GameCollections!.Select(c => c.Name));
        Assert.False(model.CanMoveUp);

        Assert.True(model.Rename("Souls-likes"));
        Assert.Equal(["Souls-likes", "Racing"], fx.Vm.Collections.Chips.Select(c => c.Name));
        Assert.True(model.Delete());
        Assert.Equal(["Racing"], fx.Library.Load().GameCollections!.Select(c => c.Name));
        Assert.Equal("Racing", model.Selected);
        Assert.Equal(3, fx.Vm.AllLibraryGames.Count);
    }

    [Fact]
    public async Task Tick_AddAllOnTheSearchResult_RemoveAll_AndMissingGamesAreListed()
    {
        using var fx = await ViewModelFixture.StartAsync(Games());
        var model = Model(fx);
        model.Create("Racing");

        Assert.Empty(model.Entries); // "In collection" first: nothing yet
        model.ShowAll = true;
        Assert.Equal(3, model.Entries.Count);
        model.Search = "rally";
        Assert.Equal(["DiRT Rally 2.0"], model.Entries.Select(e => e.Name));
        Assert.Equal("Add all matching (1)", model.AddAllText);
        model.Search = "";
        Assert.Equal("Add all (3)", model.AddAllText);
        Assert.Equal(3, model.Bulk(member: true)); // every game the list finds
        Assert.Equal("Added 3 games to Racing", model.Status);

        var elden = model.Entries.Single(e => e.Name == "Elden Ring");
        model.SetMember(elden, false);
        Assert.Equal("Removed Elden Ring from Racing.", model.Status);
        Assert.Equal(2, fx.Vm.Collections.Chips.Single().Count);

        // A member RHI no longer finds is listed so it can be tidied away.
        fx.Vm.Collections.SetMembershipKeys("Racing", ["steam:999999", "folder:Wine|/games/Old Racer"], true);
        model.ShowAll = false;
        var missing = model.Entries.Where(e => e.Game is null).ToArray();
        Assert.Equal(["Old Racer", "Steam app 999999"], missing.Select(e => e.Name).Order());
        Assert.All(missing, e => Assert.Equal("not detected", e.Note));
        Assert.Equal("Remove all (4)", model.RemoveAllText);
        Assert.Equal(4, model.Bulk(member: false));
        Assert.Empty(fx.Library.Load().GameCollections!.Single().Games);
    }

    [Fact]
    public async Task BulkMenu_ForSeveralPickedGames_AddsStartsAndRemoves()
    {
        using var fx = await ViewModelFixture.StartAsync(Games());
        var collections = fx.Vm.Collections;
        collections.Create("Racing", null);
        var forza = fx.Vm.AllLibraryGames.Single(g => g.Name == "Forza Horizon 5");
        var dirt = fx.Vm.AllLibraryGames.Single(g => g.Name == "DiRT Rally 2.0");
        IReadOnlyList<DetectedGame>? started = null;
        collections.AskNewCollectionManyAsync = games => { started = games; return Task.CompletedTask; };

        var menu = collections.BulkMenuFor([forza, dirt]);
        Assert.Equal(["bulk-add", "bulk-manage"], menu.Select(i => i.Id)); // nothing to remove yet
        var add = menu[0];
        Assert.Equal("Add to collection", add.Label);
        Assert.Equal(["Racing", "New collection…"], add.Children!.Select(c => c.Label));
        add.Children![0].Command.Execute(null);
        Assert.True(collections.IsMember("Racing", forza) && collections.IsMember("Racing", dirt));
        add.Children![1].Command.Execute(null);
        Assert.Equal([forza, dirt], started);

        var remove = collections.BulkMenuFor([forza, dirt]).Single(i => i.Id == "bulk-remove");
        Assert.Equal("Remove from collection", remove.Label);
        remove.Children!.Single().Command.Execute(null);
        Assert.False(collections.IsMember("Racing", forza) || collections.IsMember("Racing", dirt));

        var (done, _) = collections.CreateWith("Rally", [dirt]);
        Assert.True(done);
        Assert.True(collections.IsMember("Rally", dirt));
        Assert.False(collections.IsMember("Rally", forza));
    }

    [Fact]
    public async Task MultiSelect_ThePickedGamesMakeOneMenu_OnlyWhenTheClickedOneIsAmongThem()
    {
        using var fx = await ViewModelFixture.StartAsync(Games());
        var rows = fx.Vm.Games.ToArray();
        var list = new ListBox { SelectionMode = SelectionMode.Multiple, ItemsSource = rows };
        list.SelectedItems!.Add(rows[0]);
        Assert.Null(MainWindow.PickedRows(list, rows[0])); // one game: its own menu
        list.SelectedItems.Add(rows[2]);
        Assert.Equal([rows[0], rows[2]], MainWindow.PickedRows(list, rows[2]));
        Assert.Null(MainWindow.PickedRows(list, rows[1])); // right-click on a game not picked: its own menu

        // Classic and Tabs share the sidebar list: it takes Ctrl / Shift clicks.
        var xaml = File.ReadAllText(Path.Combine(LocalizationKeyUsageTests.RepoRoot(), "src", "RHI.Desktop", "Views", "MainWindow.axaml"));
        Assert.Matches("x:Name=\"GameLibraryList\"[^>]*SelectionMode=\"Multiple\"", xaml);
    }

    [Fact]
    public async Task TheView_ListsCollectionsAndGames_TicksSave_AndTheManageChipOpensIt()
    {
        using var fx = await ViewModelFixture.StartAsync(Games());
        fx.Vm.Collections.Create("Racing", fx.Vm.AllLibraryGames.Single(g => g.Name == "Forza Horizon 5"));
        var model = Model(fx);
        var view = new ManageCollectionsView(model);
        Control Named(string name) => view.GetLogicalDescendants().OfType<Control>().First(c => c.Name == name);

        var racing = (ToggleButton)Named("ManageCollection-Racing");
        Assert.Equal("Racing  (1)", racing.Content);
        Assert.True(racing.IsChecked);
        var games = (StackPanel)Named("ManageCollectionsGames");
        Assert.Equal(["Forza Horizon 5"], games.Children.OfType<CheckBox>().Select(c => (string)c.Content!));
        Assert.StartsWith("1 game. Tick a game", ((TextBlock)Named("ManageCollectionsSubtitle")).Text); // one game, not "1 games"

        ((ToggleButton)Named("ManageCollectionsView1")).IsChecked = true; // All games
        model.ShowAll = true;
        var boxes = ((StackPanel)Named("ManageCollectionsGames")).Children.OfType<CheckBox>().ToArray();
        Assert.Equal(["DiRT Rally 2.0", "Elden Ring", "Forza Horizon 5"], boxes.Select(c => (string)c.Content!));
        boxes[1].IsChecked = true; // tick Elden Ring
        Assert.True(fx.Vm.Collections.IsMember("Racing", fx.Vm.AllLibraryGames.Single(g => g.Name == "Elden Ring")));
        Assert.Equal("Racing  (2)", ((ToggleButton)Named("ManageCollection-Racing")).Content);
        Assert.StartsWith("2 games. Tick a game", ((TextBlock)Named("ManageCollectionsSubtitle")).Text);
        Assert.Equal("Add all (1)", ((Button)Named("ManageCollectionsAddAll")).Content);

        string? opened = "none";
        fx.Vm.Collections.OpenManagerAsync = name => { opened = name; return Task.CompletedTask; };
        await fx.Vm.Collections.ManageCommand.ExecuteAsync(null);
        Assert.Null(opened);
        var chipsRow = new CollectionsRow { DataContext = fx.Vm };
        Assert.Contains(chipsRow.GetLogicalDescendants().OfType<Button>(), b => b.Name == "ManageCollections" && (string)b.Content! == "Manage");
        Assert.Contains(fx.Vm.CardMenuFor(fx.Vm.Games[0]).Single(i => i.Id == "add-to-collection").Children!, c => c.Label == "Manage collections…");
    }
}
