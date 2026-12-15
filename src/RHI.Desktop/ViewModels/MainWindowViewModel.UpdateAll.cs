using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Paths;

namespace RHI.Desktop.ViewModels;

/// <summary>
/// #331 (upstream 2.9.6 MainWindow.Events.Components.UpdateAll): the "Update All" row each component's ⚙ has — whether Update
/// All and the automatic updates update that component in this game (it was the card menu's Update inclusion…, upstream's
/// Game Overrides › Update inclusion). Same store as the dialog (#178).
/// </summary>
public sealed record UpdateAllRowState(string Name, bool Included, bool OffForEveryGame, string Help);

public partial class MainWindowViewModel
{
    /// <summary>The selected game's Update All row for <paramref name="kind"/>; null where Update All never updates it.</summary>
    public UpdateAllRowState? UpdateAllRow(ManagedComponentKind kind)
    {
        if (SelectedGame is not { } game || UpdatePolicy?.Inclusion is not { } store || !LinuxUpdateAllService.SupportedComponents.Contains(kind)) return null;
        var name = LinuxManagedComponentService.DisplayDependencyName(kind);
        if (UpdateInclusionStore.GlobalSkipsFrom(_settings).Contains(kind))
            return new(name, false, true, UiLocalizationService.Format("Updates for {0} are off for every game in Settings › General › Updates (Components to check).", name));
        var included = !store.IsUnreadable && !store.ExcludedFor(game).Contains(kind);
        return new(name, included, false,
            UiLocalizationService.Format("Include: Update All and automatic updates update {0} in this game. Exclude: they leave it as it is.", name));
    }

    /// <summary>Saves the row's choice; the status line (or the refusal).</summary>
    public string SetUpdateAll(ManagedComponentKind kind, bool include)
    {
        if (SelectedGame is not { } game || UpdatePolicy?.Inclusion is not { } store || UpdateAllRow(kind) is not { OffForEveryGame: false } row)
            return T("Upd.InclusionUnavailable");
        if (store.IsUnreadable) return UiLocalizationService.Format("Upd.DialogUnreadable", store.FilePath); // never written over
        if (TryPersist(() => store.SetExcluded(game, [kind], include ? [] : [kind]), "Upd.WhatInclusion", sessionOnly: false, reportStatus: false) is { } refused)
            return refused;
        _session.Recompose(game); // the rows' notes follow the new choice ("not in Update All")
        return include
            ? UiLocalizationService.Format("Update All updates {0} in this game.", row.Name)
            : UiLocalizationService.Format("Update All leaves {0} alone in this game.", row.Name);
    }
}
