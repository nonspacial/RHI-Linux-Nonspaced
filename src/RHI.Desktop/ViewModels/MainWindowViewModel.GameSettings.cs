namespace RHI.Desktop.ViewModels;

// Upstream Game settings cog (DetailLayoutHost.GameSettings / .Header): a ⚙ beside the game's title holding settings that
// apply to this game only (#331: what Game Overrides held, plus Block Steam updates, #290). Remove from RHI (#293) is in the
// Management section (w14/layouts-a, #304), as upstream.
public partial class MainWindowViewModel
{
    /// <summary>#331 (upstream 2.9.6): every game has the ⚙, which holds what Game Overrides held.</summary>
    public bool ShowGameSettings => SelectedGame is not null;

    /// <summary>
    /// w14/display-modes (#311, upstream 2.9.3 <c>AddDisplayModeRow</c>): the Display modes row ("Choose…" opens the game's
    /// display mode settings), in every game's ⚙ (upstream: Overlay and display).
    /// </summary>
    public bool GameSettingsHasDisplayModesRow => SelectedGame is not null;

    /// <summary>The Block Steam updates row is offered for the selected game.</summary>
    public bool GameSettingsHasSteamRow => CanBlockSteamUpdates;


    /// <summary>The ⚙'s tooltip and the panel's title (upstream: "Game settings").</summary>
    public string GameSettingsTitle => T("Gs.Title");

    /// <summary>
    /// The Block Steam updates switch asks for <paramref name="blocked"/>; the switch then shows what the manifest really is
    /// (<see cref="SteamUpdatesBlocked"/>), so a refused change (Steam updating the game) springs back.
    /// </summary>
    internal Task SetSteamUpdatesBlockedAsync(bool blocked)
        => blocked != SteamUpdatesBlocked ? ToggleSteamUpdatesCommand.ExecuteAsync(null) : Task.CompletedTask;

    private void NotifyGameSettings()
    {
        OnPropertyChanged(nameof(ShowGameSettings));
        OnPropertyChanged(nameof(GameSettingsHasSteamRow));
        OnPropertyChanged(nameof(GameSettingsHasDisplayModesRow));
    }
}
