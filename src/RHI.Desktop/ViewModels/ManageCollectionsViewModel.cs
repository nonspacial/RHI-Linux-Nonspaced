using CommunityToolkit.Mvvm.ComponentModel;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.ViewModels;

/// <summary>One game row in Manage collections: a game RHI finds, or a member it no longer finds (only its key is known).</summary>
public sealed record ManageCollectionEntry(string Key, string Name, DetectedGame? Game, bool IsMember)
{
    /// <summary>"not detected" for a member RHI no longer finds, "hidden" for a hidden game, else empty.</summary>
    public string Note => Game is null ? UiLocalizationService.Text("Coll.NotDetected") : Game.IsHidden ? UiLocalizationService.Text("Coll.HiddenNote") : "";
}

/// <summary>
/// w15/library (#344, upstream 2.9.5 <c>CollectionManagerDialog</c>): the Manage collections window's state. Left: the
/// collections (New, Rename, Move up, Move down, Delete). Right: the picked collection's games, or every game ("All games",
/// ticked when in the collection), with a search; Add all / Remove all act on everything the search finds, and members RHI
/// no longer finds are listed ("not detected") so they can be unticked. Every change is saved at once through
/// <see cref="CollectionsPresenter"/>. UI thread only.
/// </summary>
public sealed partial class ManageCollectionsViewModel : ObservableObject
{
    private readonly CollectionsPresenter _collections;
    private readonly Func<IReadOnlyList<DetectedGame>> _library;

    public ManageCollectionsViewModel(CollectionsPresenter collections, Func<IReadOnlyList<DetectedGame>> library, string? selected = null)
    {
        _collections = collections;
        _library = library;
        Selected = LinuxGameCollections.Find(collections.Saved, selected)?.Name ?? collections.Saved.FirstOrDefault()?.Name;
    }

    /// <summary>The collections and how many games each has, in the user's order.</summary>
    public IReadOnlyList<(string Name, int Count)> Collections => _collections.Saved.Select(c => (c.Name, c.Games.Count)).ToArray();

    public bool HasCollections => _collections.Saved.Count > 0;

    [ObservableProperty] private string? selected;
    [ObservableProperty] private string search = "";
    /// <summary>All games (true) or only the collection's (false, upstream's default "In collection").</summary>
    [ObservableProperty] private bool showAll;
    [ObservableProperty] private string status = "";

    public bool CanMoveUp => Selected is { } s && _collections.Saved.ToList().FindIndex(c => c.Name == s) > 0;
    public bool CanMoveDown => Selected is { } s && _collections.Saved.ToList().FindIndex(c => c.Name == s) is var i && i >= 0 && i < _collections.Saved.Count - 1;

    partial void OnSelectedChanged(string? value) => Changed();
    partial void OnSearchChanged(string value) => Changed();
    partial void OnShowAllChanged(bool value) => Changed();

    /// <summary>Raised after anything changed (the window rebuilds its lists).</summary>
    public event Action? Refreshed;

    private void Changed()
    {
        OnPropertyChanged(nameof(Collections));
        OnPropertyChanged(nameof(HasCollections));
        OnPropertyChanged(nameof(CanMoveUp));
        OnPropertyChanged(nameof(CanMoveDown));
        Refreshed?.Invoke();
    }

    /// <summary>
    /// The rows on the right: with All games every game RHI finds (one per library key) plus members it no longer finds;
    /// otherwise only the members. A search narrows by name (as the game list's search does). By name.
    /// </summary>
    public IReadOnlyList<ManageCollectionEntry> Entries
    {
        get
        {
            if (Selected is not { } name || LinuxGameCollections.Find(_collections.Saved, name) is not { } collection) return [];
            var members = new HashSet<string>(collection.Games, StringComparer.OrdinalIgnoreCase);
            var games = _library().GroupBy(LinuxGameLibraryStore.GameKey, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToArray();
            var rows = games.Where(g => ShowAll || members.Contains(LinuxGameLibraryStore.GameKey(g)))
                .Where(g => string.IsNullOrWhiteSpace(Search) || GameLibraryFilter.MatchesSearch(g, Search))
                .Select(g => new ManageCollectionEntry(LinuxGameLibraryStore.GameKey(g), g.DisplayName(), g, members.Contains(LinuxGameLibraryStore.GameKey(g))))
                .ToList();
            foreach (var key in _collections.MissingKeys(name, games))
            {
                var shown = KeyName(key);
                if (string.IsNullOrWhiteSpace(Search) || shown.Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase))
                    rows.Add(new ManageCollectionEntry(key, shown, null, true));
            }
            return rows.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
    }

    /// <summary>
    /// A missing member's name from its library key: a Heroic game's app name, a folder game's folder name, "Steam app 123"
    /// for a Steam game (the key holds no name).
    /// </summary>
    internal static string KeyName(string key)
    {
        var main = key.Split("|split:", 2) is var parts && parts.Length == 2 ? parts[1] : null;
        if (main is { Length: > 0 }) return main;
        if (key.StartsWith("steam:", StringComparison.Ordinal)) return UiLocalizationService.Format("Coll.MissingSteam", key["steam:".Length..]);
        if (key.StartsWith("heroic:", StringComparison.Ordinal)) return key["heroic:".Length..];
        if (key.StartsWith("folder:", StringComparison.Ordinal) && key.IndexOf('|') is var bar and > 0)
            return Path.GetFileName(key[(bar + 1)..].TrimEnd('/')) is { Length: > 0 } folder ? folder : key;
        return key;
    }

    /// <summary>"Add all (n)" / "Add all matching (n)": the rows not in the collection yet.</summary>
    public int ToAdd => Entries.Count(e => !e.IsMember && e.Game is not null);

    /// <summary>"Remove all (n)": the rows in the collection.</summary>
    public int ToRemove => Entries.Count(e => e.IsMember);

    public string AddAllText => UiLocalizationService.Format(string.IsNullOrWhiteSpace(Search) ? "Coll.AddAll" : "Coll.AddAllMatching", ToAdd);
    public string RemoveAllText => UiLocalizationService.Format(string.IsNullOrWhiteSpace(Search) ? "Coll.RemoveAll" : "Coll.RemoveAllMatching", ToRemove);

    /// <summary>Ticks or unticks one row.</summary>
    public void SetMember(ManageCollectionEntry entry, bool member)
    {
        if (Selected is not { } name) return;
        if (_collections.SetMembershipKeys(name, [entry.Key], member) > 0)
            Status = UiLocalizationService.Format(member ? "Coll.Added" : "Coll.RemovedGame", entry.Name, name);
        Changed();
    }

    /// <summary>Add all / Remove all on everything the list shows (every match of the search, not only the rows on screen).</summary>
    public int Bulk(bool member)
    {
        if (Selected is not { } name) return 0;
        var keys = Entries.Where(e => e.IsMember != member && (e.Game is not null || !member)).Select(e => e.Key).ToArray();
        var changed = _collections.SetMembershipKeys(name, keys, member);
        Status = changed == 0 ? ""
            : changed == 1 ? UiLocalizationService.Format(member ? "Coll.AddedOneGame" : "Coll.RemovedOneGame", name)
            : UiLocalizationService.Format(member ? "Coll.AddedMany" : "Coll.RemovedMany", changed, name);
        Changed();
        return changed;
    }

    /// <summary>New collection; the refusal stays in the window.</summary>
    public bool Create(string? name)
    {
        var (done, message) = _collections.Create(name, null);
        Status = done ? UiLocalizationService.Format("Coll.CreatedTick", name!.Trim()) : message;
        if (done) Selected = LinuxGameCollections.Find(_collections.Saved, name)?.Name;
        Changed();
        return done;
    }

    public bool Rename(string? newName)
    {
        if (Selected is not { } old) return false;
        var (done, message) = _collections.Rename(old, newName);
        Status = message;
        if (done) Selected = LinuxGameCollections.Find(_collections.Saved, newName)?.Name;
        Changed();
        return done;
    }

    public void Move(int delta)
    {
        if (Selected is { } name) _collections.MoveBy(name, delta);
        Changed();
    }

    public bool Delete()
    {
        if (Selected is not { } name) return false;
        var done = _collections.Delete(name);
        if (done)
        {
            Status = UiLocalizationService.Format("Coll.Deleted", name);
            Selected = _collections.Saved.FirstOrDefault()?.Name;
        }
        Changed();
        return done;
    }

    /// <summary>"Collection 1", "Collection 2"…: the first free name (upstream, for a controller that can't type easily).</summary>
    public string NextFreeName()
    {
        for (var i = 1; ; i++)
        {
            var name = UiLocalizationService.Format("Coll.DefaultName", i);
            if (LinuxGameCollections.Find(_collections.Saved, name) is null) return name;
        }
    }
}
