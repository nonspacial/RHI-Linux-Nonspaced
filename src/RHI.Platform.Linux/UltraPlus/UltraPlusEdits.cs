namespace RHI.Platform.Linux.UltraPlus;

/// <summary>
/// w15/overlay (Sol round 2, S14): the Ultra+ panel's values. What UltraPlusConfig.ini is known to hold (<see cref="Confirmed"/>:
/// read from it, or written to it) is kept apart from the changes still waiting in the write queue; the panel shows the
/// confirmed values with the waiting changes over them, in the order they were made. A write that fails drops only its
/// own change, so the panel never shows a value that was not saved. Results are applied in the order the writes were made
/// (Sol round 3, S17: the completions reach the panel in any order): a saved write is held until every earlier one has
/// its result, and stays shown as waiting until then.
/// </summary>
public sealed class UltraPlusEdits
{
    private readonly Dictionary<string, string> _confirmed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _shown = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Edit> _pending = []; // in the order the writes were queued

    private sealed record Edit(int Id, IReadOnlyDictionary<string, string> Changes)
    {
        public bool Saved { get; set; }
    }
    private int _next;

    /// <summary>What the panel shows: the file's values with every waiting change over them.</summary>
    public IReadOnlyDictionary<string, string> Shown => _shown;

    /// <summary>What the file is known to hold.</summary>
    public IReadOnlyDictionary<string, string> Confirmed => _confirmed;

    public bool HasPending => _pending.Count > 0;

    /// <summary>The file was read (the panel opened, a change outside RHI): its values; the waiting changes stay over them.</summary>
    public void Load(IReadOnlyDictionary<string, string> fileValues)
    {
        _confirmed.Clear();
        foreach (var (key, value) in fileValues) _confirmed[key] = value;
        Recompute();
    }

    /// <summary>A change went into the write queue; returns its id for <see cref="Succeeded"/> or <see cref="Failed"/>.</summary>
    public int Begin(IReadOnlyDictionary<string, string> changes)
    {
        var id = ++_next;
        _pending.Add(new Edit(id, new Dictionary<string, string>(changes, StringComparer.OrdinalIgnoreCase)));
        Recompute();
        return id;
    }

    /// <summary>The change is in the file now (applied once every earlier write has its result).</summary>
    public void Succeeded(int id)
    {
        if (_pending.Find(p => p.Id == id) is not { } edit) return;
        edit.Saved = true;
        ApplyInOrder();
        Recompute();
    }

    /// <summary>The change could not be written: it is dropped (it never reached the file), the rest stays.</summary>
    public void Failed(int id)
    {
        if (_pending.RemoveAll(p => p.Id == id) == 0) return;
        ApplyInOrder();
        Recompute();
    }

    // The saved writes at the head of the queue go into the confirmed values, oldest first.
    private void ApplyInOrder()
    {
        while (_pending.Count > 0 && _pending[0].Saved)
        {
            foreach (var (key, value) in _pending[0].Changes) _confirmed[key] = value;
            _pending.RemoveAt(0);
        }
    }

    private void Recompute()
    {
        _shown.Clear();
        foreach (var (key, value) in _confirmed) _shown[key] = value;
        foreach (var edit in _pending)
            foreach (var (key, value) in edit.Changes) _shown[key] = value;
    }
}
