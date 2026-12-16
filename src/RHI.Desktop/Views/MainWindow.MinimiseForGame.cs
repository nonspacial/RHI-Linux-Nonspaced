using Avalonia.Controls;
using Avalonia.Threading;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Launch;

namespace RHI.Desktop.Views;

/// <summary>
/// #336 (upstream 2.9.6.3 MainWindow.MinimiseForGame): Settings › Launch &amp; presets › When a game starts › Minimise while a game
/// runs, and (round 1 S2) Spotlight's controller bringing RHI back after a game: one coordinator (<see cref="MinimiseForGame"/>)
/// and each launch followed with the launched-game watch Defer while gaming uses (<see cref="MainWindowViewModel.LaunchedGames"/>,
/// round 3). RHI comes back as it was once the last watched launch's game was seen to close.
/// </summary>
public sealed partial class MainWindow : IMinimisableWindow
{
    private MinimiseForGame? _minimise;
    private readonly CancellationTokenSource _lifetime = new(); // the game watches stop when RHI's window closes

    bool IMinimisableWindow.IsShown => IsVisible;
    bool IMinimisableWindow.IsMinimised => WindowState == WindowState.Minimized;
    bool IMinimisableWindow.IsMaximised => WindowState == WindowState.Maximized;
    bool IMinimisableWindow.IsActive => IsActive;
    void IMinimisableWindow.Minimise() => WindowState = WindowState.Minimized;

    void IMinimisableWindow.Restore(bool maximised)
    {
        WindowState = maximised ? WindowState.Maximized : WindowState.Normal;
        Activate();
    }

    void IMinimisableWindow.BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void InitializeMinimiseForGame()
    {
        Closed += (_, _) => _lifetime.Cancel();
        MainWindowViewModel? attached = null;
        DataContextChanged += (_, _) =>
        {
            if (attached is not null) attached.GameLaunched -= OnGameLaunchedWatch;
            attached = DataContext as MainWindowViewModel;
            if (attached is not null) attached.GameLaunched += OnGameLaunchedWatch;
        };
    }

    private void OnGameLaunchedWatch(DetectedGame game)
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => OnGameLaunchedWatch(game)); return; }
        if (DataContext is not MainWindowViewModel vm) return;
        if (vm.LaunchedGames.Latest(game) is not { } launch) return; // the watch had it first (GameLaunched, the view model's handler)
        var minimise = _minimise ??= new MinimiseForGame(this, () => vm.MinimiseWhileGameRuns, MinimiseForGame.CanMinimise(Environment.GetEnvironmentVariable));
        if (!minimise.Launched(bringBackOnClose: ControllerWanted)) return; // round 1 C5: only these launches are watched
        AppLog.Warn("game-watch", $"'{game.Name}' launched: followed until it closes (minimise {vm.MinimiseWhileGameRuns}, controller {ControllerWanted})");
        _ = Task.Run(async () =>
        {
            var how = await MinimiseForGame.FollowAsync(() => vm.LaunchedGames.Follow(launch), Task.Delay, _lifetime.Token).ConfigureAwait(false);
            if (how is not { } ended) return; // RHI closing
            if (ended == LaunchState.Closed) await Task.Delay(800).ConfigureAwait(false); // let the game's window finish closing (upstream)
            Dispatcher.UIThread.Post(() =>
            {
                var back = minimise.End(ended);
                // Round 2 S7: never seen starting is not an end: RHI stays minimised, with a note.
                if (ended == LaunchState.NeverShowedUp && back == GameEndReturn.LeftAlone)
                    vm.StatusText = UiLocalizationService.Format("Win.GaveUpWaiting", game.DisplayName());
                AppLog.Warn("game-watch", $"'{game.Name}' {ended}: {back}");
            });
        }, CancellationToken.None);
    }
}
