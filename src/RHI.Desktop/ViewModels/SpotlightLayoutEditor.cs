using RHI.Core.Services.Spotlight;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.ViewModels;

/// <summary>What Undo puts back (upstream EditState).</summary>
public sealed record SpotlightEditState(string Layout, string Cards, double PageWidth, double HeroHeight);

/// <summary>
/// #337 (upstream 2.9.6.10 DetailLayoutHost.LayoutEditor / PageLayout): Spotlight's page layout and Edit layout, without the
/// drawing. One layout for every game (<see cref="LinuxAppSettings.SpotlightPageLayout"/>, saved in RHI's config folder with the
/// other settings). Every change is saved as it is made and can be taken back with <see cref="Undo"/> (one change each) until
/// Done; <see cref="Reset"/> puts every section back where RHI puts it, at automatic sizes (which cards are on stays). Cards are
/// turned on and off in the games list's ⚙ › Cards (<see cref="SetCard"/>), and hiding one in Edit layout turns it off;
/// What's installed and Tune this game are hidden in the layout itself. The banner can't be hidden: it has Launch.
/// </summary>
public sealed class SpotlightLayoutEditor
{
    /// <summary>Every card there is, in the order they're listed (upstream CardKeys).</summary>
    public static readonly string[] CardKeys =
    [
        SpotlightPageLayout.TimeToBeat, SpotlightPageLayout.Activity, SpotlightPageLayout.Screenshots, SpotlightPageLayout.News,
        SpotlightPageLayout.Notes, SpotlightPageLayout.Changes, SpotlightPageLayout.About, SpotlightPageLayout.Achievements,
    ];

    /// <summary>A height dragged this close to a line jumps to it; one controller press changes a size by this much.</summary>
    public const double SnapNear = 10, EditStep = 40;

    private readonly Func<LinuxAppSettings> _settings;
    private readonly Func<Action<LinuxAppSettings>, string?> _save;
    private readonly Stack<SpotlightEditState> _undo = new();
    private SpotlightPageLayout? _layout;
    private string? _layoutText;

    /// <param name="settings">The settings in use.</param>
    /// <param name="save">Saves a change to the settings file; the localised refusal, or null.</param>
    public SpotlightLayoutEditor(Func<LinuxAppSettings> settings, Func<Action<LinuxAppSettings>, string?> save)
    {
        _settings = settings;
        _save = save;
    }

    /// <summary>Whether a card can be shown at all (Achievements needs Settings › Achievements › Steam).</summary>
    public Func<string, bool> CardAvailable { get; set; } = key => key != SpotlightPageLayout.Achievements;

    /// <summary>Raised after the layout, the cards on show or Edit layout changed.</summary>
    public event Action? Changed;

    public bool IsEditing { get; private set; }

    public bool CanUndo => _undo.Count > 0;

    /// <summary>The refusal of the last save, or null.</summary>
    public string? LastRefusal { get; private set; }

    // ---- the layout --------------------------------------------------------------------------------------------------

    /// <summary>The user's layout (a copy for changes is <see cref="SpotlightPageLayout.Clone"/>).</summary>
    public SpotlightPageLayout Layout
    {
        get
        {
            var saved = _settings().SpotlightPageLayout ?? "";
            if (_layout is null || saved != _layoutText)
            {
                _layout = SpotlightPageLayout.Parse(saved);
                _layoutText = saved;
            }
            return _layout;
        }
    }

    /// <summary>The cards the user keeps on show (they may still be hidden: no game, not Spotlight, off in Settings).</summary>
    public IReadOnlyList<string> Cards => SpotlightCardsLayout.Parse(_settings().SpotlightCards)
        .Select(k => CardKeys.FirstOrDefault(c => c.Equals(k, StringComparison.OrdinalIgnoreCase))).OfType<string>().ToList();

    public bool HasCard(string key) => Cards.Contains(key, StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a section is on the page now (the banner always is).</summary>
    public bool IsShown(string key) => key switch
    {
        SpotlightPageLayout.Hero => true,
        SpotlightPageLayout.Installed or SpotlightPageLayout.Tune => !Layout.Hidden.Contains(key),
        _ => HasCard(key) && CardAvailable(key),
    };

    /// <summary>The fewest steps a section is usable at, on a page this wide (upstream LeastUnits).</summary>
    public static Func<string, int> LeastUnits(double pageWidth, double gap) => key =>
        pageWidth <= 0 ? 1 : (int)Math.Ceiling((SpotlightBlockMath.MinColumnWidth(key) + gap) * SpotlightPageLayout.Units / (pageWidth + gap));

    /// <summary>Gives every shown section without a place one (a card just turned on, or one whose space went to others).</summary>
    public void PlaceNewSections()
    {
        var layout = Layout;
        var changed = false;
        foreach (var key in SpotlightPageLayout.Keys.Where(k => IsShown(k) && layout.Find(k).W <= 0))
        {
            layout.Show(key, IsShown);
            changed = true;
        }
        if (changed) Keep(layout, raise: false);
    }

    /// <summary>
    /// Where Edit layout's bar may be dragged (upstream KeepBarInside): sideways as far as it stays 8 px inside the page, up as
    /// far as it stays 26 px under the page's top, never below where it starts (the bottom of the page). The offset from there.
    /// </summary>
    public static (double X, double Y) ClampEditBar(double pageWidth, double pageHeight, double barWidth, double barHeight, double x, double y)
    {
        var sideways = Math.Max(0, (pageWidth - barWidth) / 2 - 8);
        var up = Math.Max(0, pageHeight - barHeight - 26);
        return (Math.Clamp(x, -sideways, sideways), Math.Clamp(y, -up, 0));
    }

    /// <summary>A section's title (upstream BlockTitle).</summary>
    public static string Title(string key) => key switch
    {
        SpotlightPageLayout.Hero => T("Spot.Banner"),
        SpotlightPageLayout.Installed => T("Spot.WhatsInstalled"),
        SpotlightPageLayout.Tune => T("Spot.TuneThisGame"),
        _ => CardTitle(key),
    };

    public static string CardTitle(string key) => key switch
    {
        SpotlightPageLayout.TimeToBeat => T("Card.TimeToBeat"),
        SpotlightPageLayout.Activity => T("Card.PlayActivity"),
        SpotlightPageLayout.Screenshots => T("Spot.Screenshots"),
        SpotlightPageLayout.News => T("Card.News"),
        SpotlightPageLayout.Notes => T("Card.Notes"),
        SpotlightPageLayout.Changes => T("Card.RecentChanges"),
        SpotlightPageLayout.About => T("Card.About"),
        SpotlightPageLayout.Achievements => T("Spot.Achievements"),
        _ => key,
    };

    private static string T(string key) => UiLocalizationService.Text(key);

    // ---- cards -------------------------------------------------------------------------------------------------------

    /// <summary>Puts a card on show or takes it off (the games list's ⚙ › Cards, the card's ✕). The refusal, or null.</summary>
    public string? SetCard(string key, bool on)
    {
        if (on == HasCard(key) || !CardKeys.Contains(key)) return null;
        var cards = SpotlightCardsLayout.Parse(_settings().SpotlightCards);
        if (on) cards.Add(key);
        else cards.RemoveAll(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
        var text = string.Join(",", cards);
        if (Save(s => s.SpotlightCards = text) is { } refused) return refused;
        if (on) PlaceNewSections();
        Changed?.Invoke();
        return null;
    }

    // ---- Edit layout ---------------------------------------------------------------------------------------------------

    public void SetEditing(bool on)
    {
        if (on == IsEditing) return;
        IsEditing = on;
        if (!on) _undo.Clear();
        Changed?.Invoke();
    }

    public SpotlightEditState Now()
    {
        var s = _settings();
        return new(s.SpotlightPageLayout ?? "", s.SpotlightCards ?? "", s.SpotlightPageWidth, s.SpotlightHeroHeight);
    }

    /// <summary>
    /// Makes a change on a copy of the layout and keeps it when <paramref name="change"/> says it changed something (Undo can
    /// take it back). True when it did.
    /// </summary>
    public bool Change(Func<SpotlightPageLayout, bool> change)
    {
        var copy = Layout.Clone();
        return change(copy) && Commit(copy);
    }

    private bool Commit(SpotlightPageLayout next)
    {
        var before = Now();
        if (next.ToString() == Layout.ToString()) return false;
        if (!Keep(next, raise: false)) return false;
        Remember(before);
        Changed?.Invoke(); // after Undo has the change, so the bar's Undo is on
        return true;
    }

    /// <summary>Keeps a layout a drag worked out (an edge dragged on a copy, shown live meanwhile), as one change.</summary>
    public bool Use(SpotlightPageLayout layout) => Commit(layout.Clone());

    /// <summary>Moves a section to a place (call with the layout as it is on screen, <see cref="SpotlightPageLayout.Settle"/>).</summary>
    public bool Move(string key, SpotlightBlockMath.Target target, Func<string, int> least, Func<string, double?>? top = null)
        => Change(l =>
        {
            if (top is not null) l.Settle(top, IsShown);
            return l.Move(key, target.Drop, target.Anchor, IsShown, least, target.X, target.W);
        });

    /// <summary>Drags a section's left or right edge to a step of the page.</summary>
    public bool MoveEdge(string key, bool left, int to, Func<string, (double Top, double Bottom)?> place, Func<string, int> least,
        bool part = false, Func<string, double?>? top = null)
        => Change(l =>
        {
            if (top is not null) l.Settle(top, IsShown);
            return l.MoveEdge(key, left, to, place, IsShown, least, part);
        });

    /// <summary>A scrolling section's own height (0 = automatic); the banner's is <see cref="LinuxAppSettings.SpotlightHeroHeight"/>.</summary>
    public bool SetHeight(string key, double height)
    {
        if (key == SpotlightPageLayout.Hero)
        {
            var value = height > 0 ? SpotlightPresenter.DraggedHeroHeight(height, 0) : 0;
            var before = Now();
            if (_settings().SpotlightHeroHeight == value) return false;
            if (Save(s => s.SpotlightHeroHeight = value) is not null) return false;
            Remember(before);
            Changed?.Invoke();
            return true;
        }
        if (!SpotlightPageLayout.Scrolling.Contains(key)) return false;
        return Change(l =>
        {
            if (height <= 0) return l.Heights.Remove(key);
            l.Heights[key] = Math.Round(Math.Clamp(height, SpotlightPageLayout.MinHeight, SpotlightPageLayout.MaxHeight));
            return true;
        });
    }

    /// <summary>The page's dragged width (0 = automatic).</summary>
    public bool SetPageWidth(double width, double room)
    {
        var value = width <= 0 ? 0 : Math.Round(Math.Clamp(width, SpotlightPageLayout.MinPageWidth, Math.Max(SpotlightPageLayout.MinPageWidth, room)));
        var before = Now();
        if (_settings().SpotlightPageWidth == value) return false;
        if (Save(s => s.SpotlightPageWidth = value) is not null) return false;
        Remember(before);
        Changed?.Invoke();
        return true;
    }

    /// <summary>Hides a section (a card is turned off) or brings it back (Add section). The banner stays.</summary>
    public bool Show(string key, bool show)
    {
        if (key == SpotlightPageLayout.Hero || !SpotlightPageLayout.Keys.Contains(key)) return false;
        var before = Now();
        if (SpotlightPageLayout.IsCard(key))
        {
            if (show && !CardAvailable(key)) return false;
            if (HasCard(key) == show || SetCard(key, show) is not null) return false;
            Remember(before);
            Changed?.Invoke();
            return true;
        }
        return Change(l => show ? l.Hidden.Remove(key) : l.Hidden.Add(key));
    }

    /// <summary>The sections Add section offers: the hidden ones, and whether each can be shown now.</summary>
    public IReadOnlyList<(string Key, bool Available)> Hidden()
        => SpotlightPageLayout.Keys.Where(k => !IsShown(k)).Select(k => (k, !SpotlightPageLayout.IsCard(k) || CardAvailable(k))).ToList();

    /// <summary>Takes back the last change. False when there is none.</summary>
    public bool Undo()
    {
        if (!_undo.TryPop(out var state)) return false;
        Apply(state);
        return true;
    }

    /// <summary>Every section back where RHI puts it, at automatic sizes. Which cards are on stays as it is.</summary>
    public bool Reset()
    {
        var before = Now();
        var reset = before with { Layout = "", PageWidth = 0, HeroHeight = 0 };
        if (reset == before) return false;
        Apply(reset);
        Remember(before);
        Changed?.Invoke();
        return true;
    }

    private void Apply(SpotlightEditState state)
    {
        LastRefusal = _save(s =>
        {
            s.SpotlightPageLayout = state.Layout;
            s.SpotlightCards = state.Cards;
            s.SpotlightPageWidth = state.PageWidth;
            s.SpotlightHeroHeight = state.HeroHeight;
        });
        if (LastRefusal is not null) return;
        var settings = _settings();
        settings.SpotlightPageLayout = state.Layout;
        settings.SpotlightCards = state.Cards;
        settings.SpotlightPageWidth = state.PageWidth;
        settings.SpotlightHeroHeight = state.HeroHeight;
        PlaceNewSections();
        Changed?.Invoke();
    }

    private void Remember(SpotlightEditState before)
    {
        if (Now() != before) _undo.Push(before);
    }

    /// <summary>Saves the layout's text; RHI's default is saved as "" so a later RHI's default applies (upstream KeepPageLayout).</summary>
    private bool Keep(SpotlightPageLayout layout, bool raise)
    {
        var text = layout.ToString();
        if (text == SpotlightPageLayout.Default().ToString()) text = "";
        if (Save(s => s.SpotlightPageLayout = text) is not null) return false;
        _layout = SpotlightPageLayout.Parse(text);
        _layoutText = text;
        if (raise) Changed?.Invoke();
        return true;
    }

    private string? Save(Action<LinuxAppSettings> change)
    {
        LastRefusal = _save(change);
        if (LastRefusal is null) change(_settings());
        return LastRefusal;
    }
}
