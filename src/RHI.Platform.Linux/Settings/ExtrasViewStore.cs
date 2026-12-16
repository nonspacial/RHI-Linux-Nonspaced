using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Persistence;

namespace RHI.Platform.Linux.Settings;

/// <summary>The Extras list's own choices (#364): the components the user hid, and Detailed / Compact.</summary>
public sealed class ExtrasView
{
    public List<string> HiddenExtras { get; set; } = [];
    public bool Compact { get; set; }
}

/// <summary>
/// #364 (upstream 2.9.6.8 / 2.9.6.10 <c>HiddenExtras</c>, <c>ExtrasCompact</c>): what the user chose for the Extras list,
/// per user, in <c>~/.config/rhi-linux/extras-view.json</c> (upstream keeps both in its settings file). A missing or
/// unreadable file means nothing hidden and Detailed; a change that cannot be saved throws for the caller to report.
/// </summary>
public sealed class ExtrasViewStore
{
    private readonly JsonFileStore<ExtrasView> _file;

    public ExtrasViewStore(string? path = null)
        => _file = new JsonFileStore<ExtrasView>(path ?? Path.Combine(LinuxPaths.RhiConfig, "extras-view.json"));

    public string FilePath => _file.FilePath;

    /// <summary>The saved choices. Never throws.</summary>
    public ExtrasView Load() => _file.Load().Value ?? new ExtrasView();

    /// <summary>Hides or shows a component again (by its Extras id). Throws <see cref="JsonStoreUnavailableException"/> when unreadable.</summary>
    public void SetHidden(string id, bool hidden)
    {
        var view = Load();
        view.HiddenExtras.RemoveAll(other => other.Equals(id, StringComparison.Ordinal));
        if (hidden) view.HiddenExtras.Add(id);
        _file.Save(view);
    }

    /// <summary>Detailed (false) or Compact (true). Throws as <see cref="SetHidden"/> does.</summary>
    public void SetCompact(bool compact)
    {
        var view = Load();
        view.Compact = compact;
        _file.Save(view);
    }
}
