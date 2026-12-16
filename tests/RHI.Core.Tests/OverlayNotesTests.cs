using RHI.Platform.Linux.Spotlight;

namespace RHI.Core.Tests;

/// <summary>
/// w15/overlay (#403, fix round 1, S8): the overlay's notes box and Spotlight's Notes card share one notes file. The overlay saves
/// only text typed into it, so a box left as it was never puts an older text back over a newer Spotlight edit — not on a reopen,
/// not on closing, not on RHI's shutdown — and each box shows the other's saves while nothing is typed in it.
/// </summary>
public sealed class OverlayNotesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"rhi-overlay-notes-{Guid.NewGuid():N}");
    private readonly GameNotesStore _store;
    private readonly NotesAutosave _spotlight;
    private readonly NotesCardState _card;

    public OverlayNotesTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new GameNotesStore(Path.Combine(_dir, "game_notes.json"));
        _spotlight = new NotesAutosave(_store);
        _card = new NotesCardState(_spotlight);
        Assert.True(_store.Set("g", "old"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    /// <summary>Spotlight's card shows the game and the user types and its autosave runs.</summary>
    private void SpotlightEdit(string text)
    {
        _card.Show("g");
        Assert.True(_card.Typed(text));
        Assert.True(_spotlight.Flush());
    }

    [Fact]
    public void AnUnchangedOverlayBox_NeverOverwritesANewerSpotlightEdit_OnSaveCloseOrShutdown()
    {
        var overlay = new OverlayNotesEditor(_store, _spotlight, "g");
        Assert.Equal("old", overlay.Text);
        var refreshed = new List<string>();
        overlay.Refresh += refreshed.Add;
        overlay.Refresh -= refreshed.Add; // the box is not following (as if its refresh hadn't reached the UI yet)

        SpotlightEdit("newer");
        Assert.True(overlay.Save());     // the timer, the box losing focus
        Assert.Equal("newer", _store.Get("g"));
        Assert.True(overlay.Detach());   // the overlay closes (and RHI's shutdown)
        Assert.Equal("newer", _store.Get("g"));
    }

    [Fact]
    public void AReopenedOverlay_StartsFromSpotlightsWaitingText_AndALeftBoxNeverSavesAgain()
    {
        var first = new OverlayNotesEditor(_store, _spotlight, "g");
        first.Typed("typed in the overlay");
        Assert.True(first.Detach());
        Assert.Equal("typed in the overlay", _store.Get("g"));

        _card.Show("g");
        Assert.True(_card.Typed("waiting in Spotlight")); // not saved yet
        var second = new OverlayNotesEditor(_store, _spotlight, "g"); // the overlay opened again
        Assert.Equal("waiting in Spotlight", second.Text);              // Spotlight's text went first
        first.Typed("a late keystroke in the old box");
        Assert.True(first.Save());
        Assert.Equal("waiting in Spotlight", _store.Get("g"));          // the detached box writes nothing
        second.Detach();
    }

    [Fact]
    public void EachBoxShowsTheOthersSave_WhileNothingIsTypedInIt()
    {
        var overlay = new OverlayNotesEditor(_store, _spotlight, "g");
        var shown = new List<string>();
        overlay.Refresh += shown.Add;
        SpotlightEdit("from Spotlight");
        Assert.Equal(["from Spotlight"], shown);
        Assert.Equal("from Spotlight", overlay.Text);
        Assert.False(overlay.Dirty);

        overlay.Typed("from the overlay");
        Assert.True(overlay.Save());
        Assert.Equal("from the overlay", _card.Changed("g", "from Spotlight")); // Spotlight's box follows
        Assert.Null(_card.Changed("g", "from the overlay "));                     // already shows it (trailing space aside)
        Assert.Null(_card.Changed("other", "x"));                                 // another game
        _card.Typed("typing in Spotlight");
        Assert.Null(_card.Changed("g", "typing in Spotlight"));                   // typed text waits: not replaced

        overlay.Typed("typing in the overlay");
        Assert.True(_spotlight.Flush());
        Assert.Equal(["from Spotlight"], shown); // a box with typed text is not replaced either
        overlay.Detach();
    }
}
