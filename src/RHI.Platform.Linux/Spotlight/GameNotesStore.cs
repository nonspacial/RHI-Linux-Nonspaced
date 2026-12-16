using RHI.Core.Services;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Persistence;

namespace RHI.Platform.Linux.Spotlight;

/// <summary>
/// #338 (upstream 2.9.6.10 GameJournalStore notes): the user's own notes per game, for Spotlight's Notes card. Saved in RHI's data
/// folder (<c>game_notes.json</c>, user data: an unreadable file is copied aside and never written over). Trailing spaces and
/// line breaks are dropped; empty notes remove the game's entry. Thread-safe.
/// </summary>
public sealed class GameNotesStore
{
    private readonly JsonFileStore<Dictionary<string, string>> _store;
    private readonly object _gate = new();
    private Dictionary<string, string>? _notes;

    public GameNotesStore(string? path = null)
        => _store = new JsonFileStore<Dictionary<string, string>>(path ?? Path.Combine(LinuxPaths.RhiData, "game_notes.json"), parse: Parse);

    /// <summary>
    /// The file's notes, keyed without regard to case (game keys are). Two keys that differ only by case (written by hand or
    /// by another tool) can't both be kept: the file then reads as unreadable, so its bytes are kept and never saved over.
    /// </summary>
    public static Dictionary<string, string>? Parse(string json)
    {
        var raw = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(json);
        if (raw is null) return null;
        var notes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in raw)
            if (!notes.TryAdd(key, value ?? "")) throw new System.Text.Json.JsonException($"Two notes for '{key}' (keys differ only by case).");
        return notes;
    }

    /// <summary>The notes file exists but can't be read: nothing is shown from it and nothing is saved over it.</summary>
    public bool IsUnreadable
    {
        get { lock (_gate) return Load() is null; }
    }

    /// <summary>Raised after a game's notes were saved (its key).</summary>
    public event Action<string>? NotesChanged;

    private Dictionary<string, string>? Load()
    {
        if (_notes is not null) return _notes;
        var load = _store.Load();
        if (load.IsUnreadable) return null;
        return _notes = load.Value ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    public string Get(string gameKey)
    {
        lock (_gate) return Load()?.GetValueOrDefault(gameKey) ?? "";
    }

    /// <summary>Saves a game's notes. False when the file could not be written (the notes stay in the box to try again).</summary>
    public bool Set(string gameKey, string? text)
    {
        var value = (text ?? "").TrimEnd();
        lock (_gate)
        {
            if (Load() is not { } notes) return false;
            if ((notes.GetValueOrDefault(gameKey) ?? "") == value) return true;
            var next = new Dictionary<string, string>(notes, StringComparer.OrdinalIgnoreCase);
            if (value.Length == 0) next.Remove(gameKey);
            else next[gameKey] = value;
            try { _store.Save(next); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("game-notes", "Notes not saved", ex);
                return false;
            }
            _notes = next;
        }
        NotesChanged?.Invoke(gameKey);
        return true;
    }
}

/// <summary>
/// #338 (upstream 2.9.6.10 Notes card): "saved as you type". Typing restarts a short wait (<see cref="Delay"/>) and the notes
/// are saved when it runs out; leaving the box, picking another game and closing RHI save at once (<see cref="Flush"/>). What
/// waits is kept per game: a save that fails keeps that game's text for that game (tried again by the caller's timer, every
/// <see cref="RetryEvery"/>), never for the next one, and a box opened again for a game shows its waiting text. The timer is the
/// caller's (the window's dispatcher), so this stays testable.
/// </summary>
public sealed class NotesAutosave
{
    public static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(800);
    public static readonly TimeSpan RetryEvery = TimeSpan.FromSeconds(5);

    private readonly GameNotesStore _store;
    private readonly Dictionary<string, string> _pending = new(StringComparer.OrdinalIgnoreCase);
    private string? _game;

    public NotesAutosave(GameNotesStore store) => _store = store;

    /// <summary>The game whose notes are being edited, or null.</summary>
    public string? Game => _game;

    /// <summary>Whether typed text (of any game) waits to be saved.</summary>
    public bool HasPending => _pending.Count > 0;

    /// <summary>The notes file can't be read: the box shows nothing and is read-only.</summary>
    public bool Unreadable => _store.IsUnreadable;

    /// <summary>Whether typed text of <paramref name="gameKey"/> waits to be saved.</summary>
    public bool IsPending(string gameKey) => _pending.ContainsKey(gameKey);

    /// <summary>A game's notes as they are now: its waiting text, else the saved one.</summary>
    public string Text(string gameKey) => _pending.TryGetValue(gameKey, out var waiting) ? waiting : _store.Get(gameKey);

    /// <summary>
    /// Switches to a game's notes (also the same game again, for a new box): what waits is saved first, each to its own game.
    /// Returns the game's notes.
    /// </summary>
    public string Open(string? gameKey)
    {
        Flush();
        _game = gameKey;
        return gameKey is null ? "" : Text(gameKey);
    }

    /// <summary>The text changed by typing: it waits <see cref="Delay"/> (the caller restarts its timer).</summary>
    public void Typed(string text)
    {
        if (_game is null || _store.IsUnreadable) return;
        _pending[_game] = text;
    }

    /// <summary>Saves what waits (the timer ran out, the box lost focus, RHI closes). False when something could not be saved.</summary>
    public bool Flush()
    {
        var saved = true;
        foreach (var (game, text) in _pending.ToList())
            if (_store.Set(game, text)) _pending.Remove(game);
            else saved = false;
        return saved;
    }
}

/// <summary>
/// #338: which game the Notes card's text box shows. A box is new whenever the card is built (turned on again, hidden in Edit
/// layout and added back, Spotlight left and shown again): it shows nothing until <see cref="Show"/> fills it with the game's
/// waiting or saved notes, and typing into a box that doesn't show the game being edited is ignored, so an empty new box can
/// never be saved over a note.
/// </summary>
public sealed class NotesCardState(NotesAutosave autosave)
{
    public NotesAutosave Autosave => autosave;

    /// <summary>The game whose notes the box shows, or null (a new box, not filled yet).</summary>
    public string? BoxGame { get; private set; }

    /// <summary>A new box was made: it shows no game yet.</summary>
    public void NewBox() => BoxGame = null;

    /// <summary>The text the box must show for <paramref name="gameKey"/>, or null when it already shows that game's notes.</summary>
    public string? Show(string gameKey)
    {
        if (BoxGame is not null && string.Equals(BoxGame, gameKey, StringComparison.OrdinalIgnoreCase)) return null;
        var text = autosave.Open(gameKey);
        BoxGame = gameKey;
        return text;
    }

    /// <summary>The box's text changed by typing. False (ignored) when the box doesn't show the game being edited.</summary>
    public bool Typed(string text)
    {
        if (BoxGame is null || !string.Equals(BoxGame, autosave.Game, StringComparison.OrdinalIgnoreCase) || autosave.Unreadable) return false;
        autosave.Typed(text);
        return true;
    }

    /// <summary>
    /// w15/overlay (fix round 1, S8): the notes were saved elsewhere (the overlay's box). The text the box must show now, or null:
    /// the box shows another game, has typed text waiting, or already shows them (<paramref name="boxText"/>, trailing space aside).
    /// </summary>
    public string? Changed(string gameKey, string? boxText)
    {
        if (BoxGame is null || !string.Equals(BoxGame, gameKey, StringComparison.OrdinalIgnoreCase) || autosave.IsPending(gameKey)) return null;
        var saved = autosave.Text(gameKey);
        return saved == (boxText ?? "").TrimEnd() ? null : saved;
    }
}

/// <summary>
/// w15/overlay (#403, fix round 1, S8): the overlay's notes box, the same notes as Spotlight's Notes card. It saves only text
/// typed into it: a box left as it was never writes, so it can't put back an older text over a newer edit in Spotlight (on
/// reopen, on closing, on RHI's shutdown). While nothing is typed in it, a save elsewhere (<see cref="GameNotesStore.NotesChanged"/>)
/// is shown in it (<see cref="Refresh"/>; the box sets that text without it counting as typing). Detached when the overlay
/// closes: after that it neither saves nor follows.
/// </summary>
public sealed class OverlayNotesEditor
{
    private readonly GameNotesStore _store;
    private string _text;
    private string _shown;
    private bool _attached = true;

    /// <summary>Opens the box for a game: Spotlight's waiting text is saved first, so the box starts from the newest notes.</summary>
    public OverlayNotesEditor(GameNotesStore store, NotesAutosave spotlight, string gameKey)
    {
        _store = store;
        GameKey = gameKey;
        spotlight.Flush();
        _text = _shown = store.Get(gameKey);
        store.NotesChanged += OnChanged;
    }

    public string GameKey { get; }

    /// <summary>The text the box starts with.</summary>
    public string Text => _text;

    /// <summary>Typed text not saved yet.</summary>
    public bool Dirty => _attached && _text != _shown;

    /// <summary>A save elsewhere while the box was unchanged: the text the box shows now (raised on the saving thread).</summary>
    public event Action<string>? Refresh;

    /// <summary>The box's text changed by typing (the box's own programmatic updates are not passed here).</summary>
    public void Typed(string text)
    {
        if (_attached) _text = text;
    }

    /// <summary>Saves typed text; nothing when nothing was typed. False when the file could not be written.</summary>
    public bool Save()
    {
        if (!Dirty) return true;
        var text = _text;
        if (!_store.Set(GameKey, text)) return false;
        _shown = text;
        return true;
    }

    /// <summary>The overlay closed: what was typed is saved, then the box neither saves nor follows any more.</summary>
    public bool Detach()
    {
        var saved = Save();
        _attached = false;
        _store.NotesChanged -= OnChanged;
        Refresh = null;
        return saved;
    }

    private void OnChanged(string gameKey)
    {
        if (!_attached || Dirty || !string.Equals(gameKey, GameKey, StringComparison.OrdinalIgnoreCase)) return;
        var now = _store.Get(gameKey);
        if (now == _text.TrimEnd()) return;
        _text = _shown = now;
        Refresh?.Invoke(now);
    }
}

