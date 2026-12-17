namespace RHI.Desktop.ViewModels;

/// <summary>
/// #333 (upstream 2.9.6.6 <c>MainWindow.NavHistory</c>): one place in RHI's main window, for Back / Forward: the game shown
/// and, in Tabs, its tab, in Spotlight, its open side panel. Settings is its own window on Linux, with its own history of
/// sections (<see cref="NavigationHistory{T}"/> over section keys).
/// </summary>
public sealed record NavEntry(string? Game, string? Tab, string? Panel);

/// <summary>
/// #333 (upstream 2.9.6.6, issue #208): browser-style Back / Forward over places (<typeparamref name="T"/>). Each change of place
/// is a step (at most <see cref="MaxSteps"/> kept); arrowing through the games list with the keyboard within
/// <see cref="Coalesce"/> replaces the current step instead of adding one (mouse clicks always add one); a new step after Back
/// drops Forward; opening a passing layer (an in-page ⚙, the artwork picker) drops Forward too, so Back closing it and then
/// Forward never jumps to an older game. A step that can no longer be shown (the game is gone or filtered out) or would change
/// nothing is skipped. Pure logic: the window records and applies (MainWindow.NavHistory.cs).
/// </summary>
public sealed class NavigationHistory<T> where T : class
{
    public const int MaxSteps = 50;
    public static readonly TimeSpan Coalesce = TimeSpan.FromMilliseconds(600);

    private readonly List<T> _back = [];
    private readonly List<T> _forward = [];
    private DateTime _currentAt;

    public T? Current { get; private set; }
    public int BackCount => _back.Count;
    public int ForwardCount => _forward.Count;

    /// <summary>
    /// The place is now <paramref name="entry"/>. <paramref name="replaces"/>: the change replaces the current step rather than
    /// adding one (the window passes true while the keyboard arrows through games quickly, see <see cref="IsQuickKeyStep"/>).
    /// </summary>
    public void Record(T entry, DateTime now, bool replaces = false)
    {
        if (Equals(entry, Current)) return;
        if (!replaces && Current is not null)
        {
            _back.Add(Current);
            if (_back.Count > MaxSteps) _back.RemoveAt(0);
            _forward.Clear();
        }
        Current = entry;
        _currentAt = now;
    }

    private DateTime _lastKeyNav = DateTime.MinValue;

    /// <summary>A navigation key (arrows, Page Up / Down, Home, End) was pressed.</summary>
    public void NoteKeyNavigation(DateTime now) => _lastKeyNav = now;

    /// <summary>Round 1 S5: a pointer press: the next change is the click's, never part of an arrowing run.</summary>
    public void NotePointer() => _lastKeyNav = DateTime.MinValue;

    /// <summary>
    /// Upstream's rule: a game change made with the keyboard (arrows, Page Up / Down, Home, End) within <see cref="Coalesce"/> of
    /// the last key and of the current step replaces it; so does one from no game at all. A click since the last key ends the run.
    /// </summary>
    public bool IsQuickKeyStep(DateTime now, bool fromNoGame)
        => fromNoGame || (now - _lastKeyNav < Coalesce && now - _currentAt < Coalesce);

    /// <summary>A passing layer opened: Forward is dropped (upstream OnTransientNavLayerOpened).</summary>
    public void DropForward() => _forward.Clear();

    /// <summary>
    /// One step back or forward: the nearest step that <paramref name="canShow"/> and that would change something
    /// (<paramref name="changesSomething"/>, given the step and the current place). The current place goes to the other side.
    /// Null when there is none (the history is left as it was, except for the skipped steps).
    /// </summary>
    public T? Step(bool back, Func<T, bool> canShow, Func<T, T?, bool> changesSomething)
    {
        var from = back ? _back : _forward;
        var to = back ? _forward : _back;
        while (from.Count > 0)
        {
            var entry = from[^1];
            from.RemoveAt(from.Count - 1);
            if (!canShow(entry) || !changesSomething(entry, Current)) continue;
            if (Current is not null) to.Add(Current);
            Current = entry;
            _currentAt = DateTime.MinValue; // a step taken by Back / Forward is never replaced by the next key selection
            return entry;
        }
        return null;
    }

    /// <summary>After applying a step the window reports where it really is (a panel may not have opened).</summary>
    public void Settle(T actual)
    {
        Current = actual;
        _currentAt = DateTime.MinValue;
    }

    public void Clear()
    {
        _back.Clear();
        _forward.Clear();
        Current = null;
    }
}

/// <summary>#333: which step would change nothing in the main window (upstream IsNoOpNavEntry), per layout.</summary>
public static class NavRules
{
    public static bool ChangesSomething(NavEntry entry, NavEntry? current, MainLayout layout)
    {
        if (current is null) return true;
        if (!string.Equals(entry.Game, current.Game, StringComparison.OrdinalIgnoreCase)) return true;
        return layout switch
        {
            MainLayout.Spotlight => !string.Equals(entry.Panel, current.Panel, StringComparison.Ordinal),
            MainLayout.Tabs => entry.Tab is not null && !string.Equals(entry.Tab, current.Tab, StringComparison.Ordinal),
            _ => false,
        };
    }

    /// <summary>Spotlight panels a step remembers: not the artwork picker, a passing layer (upstream IsRecordablePanel).</summary>
    public static bool IsRecordablePanel(string? key) => key is not null && key != SpotlightPresenter.ArtworkPickerKey;
}

/// <summary>#333: what Esc (and mouse Back) closes on the game page, one step per press (upstream CloseInPageLayer).</summary>
public enum InPageLayer { None, Editing, InlineCog, PanelCog, Panel }

/// <summary>Council r1 (Astra 10): the game page's layers, as the one closer sees them (MainWindow; a test's own page).</summary>
public interface IInPageLayers
{
    bool Editing { get; }
    bool InlineCogOpen { get; }
    bool PanelCogOpen { get; }
    bool PanelOpen { get; }
    void EditBack();
    void CloseInlineCog();
    void ClosePanelCog();
    void ClosePanel();
}

/// <summary>
/// #333 round 1 C7 / council r1: the one closer behind Esc, the mouse's Back and the controller's B, in <see cref="EscapeOrder"/>'s
/// order, so the three never close different layers.
/// </summary>
public static class InPageCloser
{
    /// <summary>Esc and Back: closes the layer on top; false when nothing was open.</summary>
    public static bool Close(IInPageLayers page)
    {
        switch (EscapeOrder.Next(page.Editing, page.InlineCogOpen, page.PanelCogOpen, page.PanelOpen))
        {
            case InPageLayer.Editing: page.EditBack(); return true;
            case InPageLayer.InlineCog: page.CloseInlineCog(); return true;
            case InPageLayer.PanelCog: page.ClosePanelCog(); return true;
            case InPageLayer.Panel: page.ClosePanel(); return true;
            default: return false;
        }
    }

    /// <summary>The controller's B: the same closer; with nothing open, back to the covers.</summary>
    public static void PadBack(IInPageLayers page, Action toCovers)
    {
        if (!Close(page)) toCovers();
    }
}

public static class EscapeOrder
{
    /// <summary>Spotlight's Edit layout first, then a ⚙ shown on the page (Tabs) or in the side panel, then the side panel.</summary>
    public static InPageLayer Next(bool editing, bool inlineCog, bool panelCog, bool panelOpen)
        => editing ? InPageLayer.Editing
            : inlineCog ? InPageLayer.InlineCog
            : panelCog ? InPageLayer.PanelCog
            : panelOpen ? InPageLayer.Panel
            : InPageLayer.None;
}
