using RHI.Core.Services.Spotlight;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Desktop.Views;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// #337 (upstream 2.9.6.10 Edit layout): the layout editor's operations through its public interface, saved in the settings file
/// as they are made (one layout for every game), Undo one change at a time, Reset to RHI's default (the cards stay on), hiding
/// a card turns it off and Add section brings it back, the banner never hides; and #339's list side, cover size and the side
/// panel's arrows and width.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class SpotlightLayoutEditorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-spot-edit-{Guid.NewGuid():N}");
    private readonly LinuxSettingsStore _store;
    private readonly LinuxAppSettings _settings;

    public SpotlightLayoutEditorTests()
    {
        UiLocalizationService.Apply("en-US");
        Directory.CreateDirectory(_root);
        _store = new LinuxSettingsStore(Path.Combine(_root, "config", "settings.json"), Path.Combine(_root, "cache"), Path.Combine(_root, "data"));
        _settings = new LinuxAppSettings();
        _store.Save(_settings);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private string? Save(Action<LinuxAppSettings> change)
    {
        var copy = _store.Load();
        change(copy);
        _store.Save(copy);
        return null;
    }

    private SpotlightLayoutEditor Editor() => new(() => _settings, Save);

    private const double Width = 2000, Gap = SpotlightPagePanel.Gap;
    private static Func<string, int> Least => SpotlightLayoutEditor.LeastUnits(Width, Gap);

    /// <summary>The places of the shown sections, as the page lays them out (every one 200 high).</summary>
    private static (Func<string, double?> Top, IReadOnlyList<SpotlightBlockMath.Block> Drawn) Draw(SpotlightLayoutEditor editor)
    {
        var blocks = editor.Layout.Shown(editor.IsShown).Blocks;
        var places = SpotlightBlockMath.Stack(blocks.Select(b => new SpotlightBlockMath.Stacked(b.X, b.W, 200)).ToList(), Gap, 0);
        var step = (Width + Gap) / SpotlightPageLayout.Units;
        var drawn = blocks.Zip(places).Select(x => new SpotlightBlockMath.Block(x.First.Key,
            new LayoutRect(x.First.X * step, x.Second.Top, x.First.W * step - Gap, x.Second.Height), x.First.X, x.First.W)).ToList();
        return (k => drawn.FirstOrDefault(b => b.Key == k)?.Bounds.Top, drawn);
    }

    private static string Shown(SpotlightLayoutEditor e) => string.Join(";", e.Layout.Shown(e.IsShown).Blocks.Select(b => $"{b.Key}:{b.X}+{b.W}"));

    [Fact]
    public void Moves_AreSavedAsTheyAreMade_UndoTakesBackOneAtATime_AndDoneForgetsTheUndo()
    {
        var editor = Editor();
        editor.SetEditing(true);
        Assert.Null(editor.SetCard(SpotlightPageLayout.News, true));
        Assert.Equal("Hero:0+68;Installed:0+68;Tune:0+68;GameNews:68+28", Shown(editor));
        Assert.Equal("GameNews", _store.Load().SpotlightCards);

        var (top, drawn) = Draw(editor);
        var target = new SpotlightBlockMath.Target(SpotlightDrop.ColumnLeft, SpotlightPageLayout.Hero, default);
        Assert.True(editor.Move(SpotlightPageLayout.News, target, Least, top));
        var moved = Shown(editor);
        Assert.StartsWith("GameNews:0+", moved);
        Assert.Equal(_settings.SpotlightPageLayout, _store.Load().SpotlightPageLayout); // saved at once, in the settings file
        Assert.Equal(moved, string.Join(";", SpotlightPageLayout.Parse(_store.Load().SpotlightPageLayout).Shown(editor.IsShown).Blocks.Select(b => $"{b.Key}:{b.X}+{b.W}")));

        Assert.True(editor.SetHeight(SpotlightPageLayout.News, 9999));
        Assert.Equal(SpotlightPageLayout.MaxHeight, editor.Layout.Heights[SpotlightPageLayout.News]);
        Assert.False(editor.SetHeight(SpotlightPageLayout.Installed, 300)); // tiles have no height of their own

        Assert.True(editor.CanUndo);
        Assert.True(editor.Undo()); // the height
        Assert.False(editor.Layout.Heights.ContainsKey(SpotlightPageLayout.News));
        Assert.Equal(moved, Shown(editor));
        Assert.True(editor.Undo()); // the move
        Assert.Equal("Hero:0+68;Installed:0+68;Tune:0+68;GameNews:68+28", Shown(editor));
        Assert.Equal("", _store.Load().SpotlightPageLayout); // RHI's default is saved as "", so a later default applies
        Assert.False(editor.Undo()); // turning a card on in the games list's ⚙ is not an Edit layout change
        Assert.Contains(SpotlightPageLayout.News, editor.Cards);

        Assert.True(editor.Move(SpotlightPageLayout.News, target, Least, Draw(editor).Top));
        editor.SetEditing(false);
        Assert.False(editor.CanUndo);
        Assert.NotEqual("", _store.Load().SpotlightPageLayout); // Done keeps the layout
    }

    [Fact]
    public void Hide_TurnsACardOff_AndHidesATile_AddSectionBringsThemBack_TheBannerStays()
    {
        var editor = Editor();
        editor.SetCard(SpotlightPageLayout.Notes, true);
        editor.SetEditing(true);
        Assert.False(editor.Show(SpotlightPageLayout.Hero, false)); // it has Launch
        Assert.True(editor.Show(SpotlightPageLayout.Notes, false));
        Assert.DoesNotContain(SpotlightPageLayout.Notes, editor.Cards);
        Assert.True(editor.Show(SpotlightPageLayout.Tune, false));
        Assert.Contains(SpotlightPageLayout.Tune, SpotlightPageLayout.Parse(_store.Load().SpotlightPageLayout).Hidden);

        var hidden = editor.Hidden();
        Assert.Contains((SpotlightPageLayout.Tune, true), hidden);
        Assert.Contains((SpotlightPageLayout.Notes, true), hidden);
        Assert.Contains((SpotlightPageLayout.Achievements, false), hidden); // Settings › Achievements › Steam is off
        Assert.DoesNotContain(hidden, h => h.Key == SpotlightPageLayout.Hero);
        Assert.False(editor.Show(SpotlightPageLayout.Achievements, true));

        Assert.True(editor.Show(SpotlightPageLayout.Notes, true));
        Assert.True(editor.IsShown(SpotlightPageLayout.Notes));
        Assert.True(editor.Layout.Find(SpotlightPageLayout.Notes).W > 0); // it got a place
        Assert.True(editor.Undo());
        Assert.False(editor.IsShown(SpotlightPageLayout.Notes));
    }

    [Fact]
    public void WhenAChangeIsAnnounced_UndoIsAlreadyOn()
    {
        // Found in the real app: the bar asked CanUndo when Changed came and Undo stayed greyed after the first change.
        var editor = Editor();
        editor.SetCard(SpotlightPageLayout.News, true);
        editor.SetEditing(true);
        var seen = new List<bool>();
        editor.Changed += () => seen.Add(editor.CanUndo);
        Assert.True(editor.Show(SpotlightPageLayout.Installed, false));
        Assert.True(editor.Show(SpotlightPageLayout.News, false));
        Assert.True(editor.SetHeight(SpotlightPageLayout.Hero, 600));
        Assert.True(editor.Reset());
        Assert.True(seen.Count >= 4);
        Assert.True(seen[^1]);
        Assert.All(seen, Assert.True);
    }

    [Fact]
    public void Reset_PutsEverySectionBack_AtAutomaticSizes_KeepsTheCards_AndCanBeUndone()
    {
        var editor = Editor();
        editor.SetCard(SpotlightPageLayout.TimeToBeat, true);
        editor.SetEditing(true);
        Assert.True(editor.Show(SpotlightPageLayout.Installed, false));
        Assert.True(editor.SetHeight(SpotlightPageLayout.Hero, 640));
        Assert.Equal(640, _store.Load().SpotlightHeroHeight);
        Assert.True(editor.SetPageWidth(1400, room: 3000));
        Assert.Equal(1400, _store.Load().SpotlightPageWidth);

        Assert.True(editor.Reset());
        var saved = _store.Load();
        Assert.Equal("", saved.SpotlightPageLayout);
        Assert.Equal(0, saved.SpotlightHeroHeight);
        Assert.Equal(0, saved.SpotlightPageWidth);
        Assert.Equal("TimeToBeat", saved.SpotlightCards);
        Assert.True(editor.IsShown(SpotlightPageLayout.Installed));
        Assert.False(editor.Reset()); // already RHI's layout

        Assert.True(editor.Undo()); // Reset is one change
        Assert.Equal(640, _store.Load().SpotlightHeroHeight);
        Assert.False(editor.IsShown(SpotlightPageLayout.Installed));
    }

    [Fact]
    public void Edges_DraggedOnACopy_AreKeptAsOneChange()
    {
        var editor = Editor();
        editor.SetCard(SpotlightPageLayout.News, true);
        var (_, drawn) = Draw(editor);
        var copy = editor.Layout.Clone();
        Assert.True(copy.MoveEdge(SpotlightPageLayout.Hero, left: false, 60, k => drawn.FirstOrDefault(b => b.Key == k) is { } b ? (b.Bounds.Top, b.Bounds.Bottom) : null,
            editor.IsShown, Least));
        Assert.True(editor.Use(copy));
        Assert.Equal("Hero:0+60;Installed:0+60;Tune:0+60;GameNews:60+36", Shown(editor));
        Assert.False(editor.Use(copy)); // nothing changes
        Assert.True(editor.Undo());
        Assert.Equal("Hero:0+68;Installed:0+68;Tune:0+68;GameNews:68+28", Shown(editor));
    }

    [Fact]
    public void ASavedLayout_ComesBackAfterARestart_AndBadTextGivesAUsablePage()
    {
        var editor = Editor();
        editor.SetCard(SpotlightPageLayout.About, true);
        editor.Move(SpotlightPageLayout.About, new SpotlightBlockMath.Target(SpotlightDrop.ColumnLeft, SpotlightPageLayout.Hero, default), Least, Draw(editor).Top);
        var text = _store.Load().SpotlightPageLayout;
        Assert.NotEqual("", text);
        var again = new SpotlightLayoutEditor(() => _store.Load(), Save);
        Assert.Equal(Shown(editor), Shown(again));

        _settings.SpotlightPageLayout = "blocks=nonsense|height=";
        Assert.Equal(SpotlightPageLayout.Keys.Order(), editor.Layout.Blocks.Select(b => b.Key).Order());
    }

    [Fact]
    public void AchievementsCard_OnlyWithSteamAchievementsOn()
    {
        var editor = Editor();
        editor.CardAvailable = key => key != SpotlightPageLayout.Achievements || _settings.SteamAchievements;
        editor.SetCard(SpotlightPageLayout.Achievements, true);
        Assert.True(editor.HasCard(SpotlightPageLayout.Achievements));
        Assert.False(editor.IsShown(SpotlightPageLayout.Achievements));
        _settings.SteamAchievements = true;
        Assert.True(editor.IsShown(SpotlightPageLayout.Achievements));
    }

    // ---- #339: the list, cover size, the panel ---------------------------------------------------------------------------

    [Fact]
    public void ListSide_IsSaved_OlderCoversBelowReadsAsBelow_AndCoverSizesAreUpstreams()
    {
        var spot = new SpotlightPresenter(() => _settings, Save);
        Assert.Equal(SpotlightListPosition.Top, spot.ListPosition);
        _settings.SpotlightShelfAtBottom = true; // saved by 2.9.4
        Assert.Equal(SpotlightListPosition.Bottom, spot.ListPosition);

        Assert.Null(spot.SetListPosition(SpotlightListPosition.Left));
        Assert.True(spot.ListAtSide);
        Assert.Equal("Left", _store.Load().SpotlightListPosition);
        Assert.False(_store.Load().SpotlightShelfAtBottom);
        Assert.Null(spot.SetListPosition(SpotlightListPosition.Bottom));
        Assert.True(_store.Load().SpotlightShelfAtBottom);
        Assert.Null(spot.SetListPosition(SpotlightListPosition.Right));
        Assert.Equal(SpotlightListPosition.Right, new SpotlightPresenter(() => _store.Load(), Save).ListPosition);

        Assert.Null(spot.SetPageAlign(SpotlightPageAlign.Right));
        Assert.Equal("Right", _store.Load().SpotlightPageAlign);
        Assert.Null(spot.SetListColumns(99));
        Assert.Equal(SpotlightListLayout.MaxColumns, _store.Load().SpotlightListColumns);

        foreach (var (size, height) in new[] { (SpotlightPresenter.CoverSmall, 135.0), (SpotlightPresenter.CoverMedium, 180.0), (SpotlightPresenter.CoverLarge, 270.0) })
        {
            Assert.Null(spot.SetCoverScale(size));
            Assert.Equal(size, _store.Load().SpotlightCoverScale);
            Assert.Equal(height, spot.CoverHeight);
        }
    }

    [Fact]
    public void Panel_Side_Width_AndArrows()
    {
        var spot = new SpotlightPresenter(() => _settings, Save);
        Assert.False(spot.PanelLeft);
        Assert.Null(spot.SetPanelLeft(true));
        Assert.True(_store.Load().SpotlightPanelLeft);

        Assert.Equal(1000 * 0.62, spot.PanelWidth(1000)); // automatic: 62 %, 560–980
        Assert.Equal(980, spot.PanelWidth(3000));
        Assert.Null(spot.SetPanelWidth(1300));
        Assert.Equal(1300, spot.PanelWidth(3000));
        Assert.Equal(900, spot.PanelWidth(900)); // never wider than the room
        Assert.Null(spot.SetPanelWidth(0));
        Assert.Equal(0, _store.Load().SpotlightPanelWidth);

        var steps = SpotlightPresenter.PanelSteps;
        Assert.Equal(GamePageSections.Overview, steps[0]);
        Assert.Equal(SpotlightPresenter.TuneSections, steps.Skip(1));
        Assert.Equal(steps[1], SpotlightPresenter.PanelNeighbour(GamePageSections.Overview, 1));
        Assert.Equal(steps[^1], SpotlightPresenter.PanelNeighbour(GamePageSections.Overview, -1)); // round
        Assert.Equal(steps[1], SpotlightPresenter.PanelNeighbour(GamePageSections.Components, 1)); // the component cards
        Assert.Null(SpotlightPresenter.PanelNeighbour(SpotlightPresenter.ScreenshotsKey, 1)); // not a section: no arrows
        Assert.Null(SpotlightPresenter.PanelNeighbour(null, 1));
    }

    [Fact]
    public void EditBar_DragsWithinThePage_NeverBelowItsPlace()
    {
        // R5 (upstream KeepBarInside): 8 px from the sides, 26 px under the top, never lower than the bottom it starts at
        Assert.Equal((0.0, 0.0), SpotlightLayoutEditor.ClampEditBar(1200, 800, 600, 60, 0, 0));
        Assert.Equal((292.0, -714.0), SpotlightLayoutEditor.ClampEditBar(1200, 800, 600, 60, 5000, -5000));
        Assert.Equal((-292.0, 0.0), SpotlightLayoutEditor.ClampEditBar(1200, 800, 600, 60, -5000, 300));
        Assert.Equal((0.0, 0.0), SpotlightLayoutEditor.ClampEditBar(500, 50, 600, 60, 40, -40)); // no room: stays
    }

    [Fact]
    public void SettingsSave_KeepsTheLayoutFieldsAsInUse()
    {
        _settings.SpotlightPageLayout = "blocks=Hero:0+96";
        _settings.SpotlightCards = "GameNotes";
        _settings.SpotlightListPosition = "Right";
        _settings.SpotlightPanelLeft = true;
        _settings.UseSteamLibraryArt = false;
        var saved = new LinuxAppSettings();
        _settings.CopySpotlightLayoutTo(saved);
        Assert.Equal(("blocks=Hero:0+96", "GameNotes", "Right", true, false),
            (saved.SpotlightPageLayout, saved.SpotlightCards, saved.SpotlightListPosition, saved.SpotlightPanelLeft, saved.UseSteamLibraryArt));
        saved.SpotlightPageWidth = 99999;
        saved.SpotlightListColumns = 0;
        saved.SpotlightPageAlign = "Sideways";
        saved.Normalize();
        Assert.Equal((SpotlightPageLayout.MaxPageWidth, 1, "Center"), (saved.SpotlightPageWidth, saved.SpotlightListColumns, saved.SpotlightPageAlign));
    }
}
