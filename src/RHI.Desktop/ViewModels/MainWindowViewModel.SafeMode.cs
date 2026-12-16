// w15/library (#342, upstream 2.9.6.10 MainWindow.SafeMode / MainViewModel.SafeMode): Launch in safe mode (no mods), from
// the Launch drop-down or the game's right-click menu, and the Put mods back bar. RHI's mods are set aside for this launch
// (SafeModeService, journaled), the game starts without RHI's launch variables (HDR, resolution switch, NVIDIA settings,
// launch arguments) and, where RHI starts it itself, with RHI's Wine DLL overrides as builtin. The mods come back by
// themselves once the game has closed; when it never shows up, Put mods back does it. Mods RHI didn't install stay, and the
// status line names them.

using CommunityToolkit.Mvvm.Input;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Launch;

namespace RHI.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    private SafeModeService? _safeMode;

    /// <summary>The safe mode service (set by the app's composition; null in tests that don't use it).</summary>
    public SafeModeService? SafeMode
    {
        get => _safeMode;
        set
        {
            if (_safeMode is not null) _safeMode.Changed -= OnSafeModeChanged;
            _safeMode = value;
            if (_safeMode is not null) _safeMode.Changed += OnSafeModeChanged;
        }
    }

    /// <summary>Tests: how the exit watch waits (default <see cref="Task.Delay(TimeSpan, CancellationToken)"/>).</summary>
    internal Func<TimeSpan, CancellationToken, Task> SafeModeDelay { get; set; } = Task.Delay;

    /// <summary>Tests: how long a game may take to show up before the bar offers Put mods back (default 3 minutes).</summary>
    internal TimeSpan? SafeModeAppearWithin { get; set; }

    /// <summary>The exit watch of the last safe mode launch (tests await it).</summary>
    internal Task SafeModeWatch { get; private set; } = Task.CompletedTask;

    private void OnSafeModeChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        OnPropertyChanged(nameof(ShowSafeModeBar));
        OnPropertyChanged(nameof(SafeModeBarText));
    });

    private readonly HashSet<string> _watchedSafeMode = new(StringComparer.Ordinal);

    /// <summary>
    /// M5: sessions a restart brought back (their game was still running) are watched like a fresh launch's: once the
    /// game has closed the mods go back. Called after each library scan (the session's game may only be known then).
    /// </summary>
    internal void ResumeSafeModeWatches()
    {
        if (SafeMode is not { } service) return;
        foreach (var session in service.Active)
        {
            if (_watchedSafeMode.Contains(session.OperationId)) continue;
            var game = _library.AllGames.FirstOrDefault(g => LinuxDeploymentRecordStore.GameKey(g) == session.GameKey);
            if (game is null) continue;
            SafeModeWatch = WatchResumedAsync(game, session);
        }
        OnPropertyChanged(nameof(ShowSafeModeBar));
        OnPropertyChanged(nameof(SafeModeBarText));
    }

    private async Task WatchResumedAsync(DetectedGame game, SafeModeSession session)
    {
        _watchedSafeMode.Add(session.OperationId);
        try
        {
            while (IsGameRunning(game)) await SafeModeDelay(GameExitWatcher.Poll, CancellationToken.None);
            await PutBackWhenFreeAsync(game, session);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Warn("safe-mode", $"watching {game.Name} for safe mode failed; Put mods back stays offered", ex);
        }
        finally { _watchedSafeMode.Remove(session.OperationId); }
    }

    /// <summary>Puts back once no other transition of the game runs (M2), and says how it went.</summary>
    private async Task PutBackWhenFreeAsync(DetectedGame game, SafeModeSession session)
    {
        if (SafeMode is not { } service) return;
        var failed = await PutBackSerializedAsync(service, session, wait: true);
        if (failed is null) return; // put back meanwhile
        StatusText = failed.Count == 0 ? TF("Safe.Back", game.DisplayName()) : TF("Safe.StillInUse", game.DisplayName(), string.Join(", ", failed));
        if (ReferenceEquals(SelectedGame, game)) UiExceptionGuard.Forget(_session.ReprobeAsync(game), "safe-mode");
        else _session.Invalidate(game);
    }

    /// <summary>
    /// M2: a put-back inside the game's one transition (waiting for it, or refused while it is taken). Null when the session
    /// was already put back meanwhile (or, without waiting, when another transition runs: <see cref="BusyMarker"/>).
    /// </summary>
    private async Task<IReadOnlyList<string>?> PutBackSerializedAsync(SafeModeService service, SafeModeSession session, bool wait)
    {
        IDisposable? transition;
        while ((transition = service.TryBeginTransition(session.InstallPath)) is null)
        {
            if (!wait) return BusyMarker;
            await SafeModeDelay(GameExitWatcher.Poll, CancellationToken.None);
        }
        using (transition)
        {
            if (!service.Active.Contains(session)) return null;
            return await service.PutBackAsync(session);
        }
    }

    private static readonly IReadOnlyList<string> BusyMarker = ["…"];

    internal SafeModeSession? SafeModeFor(DetectedGame game) => SafeMode?.Find(game);

    /// <summary>The bar at the bottom: shown while any game's mods are set aside.</summary>
    public bool ShowSafeModeBar => SafeMode?.Active.Count > 0;

    /// <summary>Upstream's bar text: one game "… its mods come back when it closes", several "In safe mode…: a, b".</summary>
    public string SafeModeBarText => SafeMode?.Active is { Count: > 0 } active
        ? active.Count == 1 ? TF("Safe.BarOne", active[0].GameName) : TF("Safe.BarMany", string.Join(", ", active.Select(s => s.GameName)))
        : "";

    public string SafeModeMenuText => T("Safe.Launch");
    public string SafeModeMenuTip => T("Safe.LaunchTip");

    /// <summary>The Launch drop-down's and the card menu's entry (only where the game can be started and the service exists).</summary>
    internal CardMenuItem? SafeModeMenuItem(DetectedGame game)
        => SafeMode is null || !_launcher.CanLaunch(game) || SafeModeFor(game) is not null
            ? null
            : new CardMenuItem("safe-mode", SafeModeMenuText, new AsyncRelayCommand(async () =>
            {
                if (!ReferenceEquals(SelectedGame, game)) SelectedGame = game;
                await PlaySafeModeAsync();
            }), SeparatorBefore: true, Tip: SafeModeMenuTip);

    /// <summary>Launch in safe mode for the selected game (the menus, and rhi-cli's launch --safe-mode).</summary>
    [RelayCommand]
    private Task PlaySafeModeAsync() => PlaySelectedInSafeModeAsync();

    /// <summary>Why the selected game can't start in safe mode now, or null (<paramref name="holdingGate"/>: the caller holds the operation gate).</summary>
    private string? SafeModeRefusal(DetectedGame game, bool holdingGate = false)
    {
        if (SafeMode is null) return T("Safe.Unavailable");
        if (LaunchPausedReason is { } paused) return paused; // #321 data move, #322 restore restart
        if (ControlWritingTo(game) || (IsBusy && !holdingGate)) return T("Safe.Busy");
        if (Updates.UpdateAll.IsRunning(game)) return T("Safe.Running");
        if (SafeModeFor(game) is not null) return T("Safe.AlreadyAside");
        if (string.IsNullOrWhiteSpace(game.InstallPath) || !Directory.Exists(game.InstallPath)) return T("Safe.NoFolder");
        if (!_launcher.CanLaunch(game)) return T("Safe.NoLaunch");
        return null;
    }

    internal async Task<PlayOutcome> PlaySelectedInSafeModeAsync(CancellationToken cancellationToken = default)
    {
        if (SelectedGame is not { } game) return new(PlayOutcomeKind.Refused, T("Vm.SelectGameFirst"));
        var name = game.DisplayName();
        if (SafeModeRefusal(game) is { } refused)
        {
            StatusText = TF("Safe.CouldNot", name) + " " + refused;
            return new(PlayOutcomeKind.Refused, StatusText);
        }
        var service = SafeMode!;
        // M2: the game's one transition and the operation gate are taken before the first await, and held while the
        // folder is read and the files move: a second launch (menu and rhi-cli at once) is refused and touches nothing.
        var transition = service.TryBeginTransition(game);
        if (transition is null)
        {
            StatusText = TF("Safe.CouldNot", name) + " " + T("Safe.Busy");
            return new(PlayOutcomeKind.Refused, StatusText);
        }
        SafeModePlan plan;
        SafeModeSession? session = null;
        using (transition)
        {
            using var op = _operations.TryBegin("safe-mode", cancellable: false);
            if (op is null)
            {
                StatusText = TF("Safe.CouldNot", name) + " " + T("Safe.Busy");
                return new(PlayOutcomeKind.Refused, StatusText);
            }
            plan = await Task.Run(() => service.Plan(game), cancellationToken);
            // Checked again after the folder was read: a data move or an rhi-cli write may have started meanwhile.
            if (SafeModeRefusal(game, holdingGate: true) is { } nowRefused)
            {
                StatusText = TF("Safe.CouldNot", name) + " " + nowRefused;
                return new(PlayOutcomeKind.Refused, StatusText);
            }
            if (plan.Files.Count > 0)
            {
                (session, var problem) = await service.SetAsideAsync(game, plan, cancellationToken);
                if (session is null)
                {
                    StatusText = TF("Safe.CouldNot", name) + " " + UiLocalizationService.Present(problem);
                    return new(PlayOutcomeKind.Refused, StatusText);
                }
            }
        }
        var others = plan.OtherMods.Count > 0 ? " " + TF("Safe.OthersStay", string.Join(", ", plan.OtherMods)) : "";

        var line = (plan.Files.Count == 0 ? TF("Safe.NothingInstalled", name) : TF("Safe.Starting", name)) + others;
        StatusText = line;
        var launched = await TryLaunchAsync(game, () => SafeModeLaunch(game, plan));
        if (!launched)
        {
            var failure = StatusText;
            if (session is not null)
            {
                var failed = await PutBackSerializedAsync(service, session, wait: true) ?? [];
                StatusText = failure + " " + (failed.Count == 0 ? TF("Safe.BackAfterFailure", name) : TF("Safe.NotBack", string.Join(", ", failed)));
            }
            return new(PlayOutcomeKind.Failed, StatusText);
        }
        StatusText = line;
        if (session is not null) SafeModeWatch = WatchSafeModeAsync(game, session);
        return new(PlayOutcomeKind.Launched, line);
    }

    /// <summary>
    /// The plain launch, without RHI's launch variables: a launch RHI starts itself (not a store hand-off) gets RHI's Wine
    /// DLL overrides as builtin. A hand-off can't take variables; its files are set aside, so the overrides find nothing.
    /// </summary>
    private Task SafeModeLaunch(DetectedGame game, SafeModePlan plan)
    {
        if (plan.DroppedOverrides.Count > 0 && !LaunchHandoffClassifier.IsHandoff(game) && _launcher is IGameLaunchOptionsLauncher withOptions)
            return withOptions.LaunchAsync(game, new GameLaunchOptions(Environment: new Dictionary<string, string>
            {
                ["WINEDLLOVERRIDES"] = SafeModeOverrides(System.Environment.GetEnvironmentVariable("WINEDLLOVERRIDES"), plan.DroppedOverrides)
            }));
        return _launcher.LaunchAsync(game);
    }

    /// <summary>The user's own <c>WINEDLLOVERRIDES</c> (kept), then RHI's DLLs as builtin (later entries win in Wine).</summary>
    internal static string SafeModeOverrides(string? existing, IReadOnlyList<string> dlls)
    {
        var ours = string.Join(",", dlls) + "=b";
        return string.IsNullOrWhiteSpace(existing) ? ours : existing.TrimEnd(';') + ";" + ours;
    }

    /// <summary>Waits for the game to close, then puts the mods back; when it never shows up the bar stays for Put mods back.</summary>
    private async Task WatchSafeModeAsync(DetectedGame game, SafeModeSession session)
    {
        try
        {
            var closed = await GameExitWatcher.WaitForCloseAsync(() => IsGameRunning(game), SafeModeDelay, CancellationToken.None, SafeModeAppearWithin);
            if (SafeMode?.Find(game) is not { } still || !ReferenceEquals(still, session)) return; // put back meanwhile
            if (!closed)
            {
                StatusText = TF("Safe.NotStarted", game.DisplayName());
                return;
            }
            LastPlayed.RecordPlayed(game); // #343: the close counts as played too
            await PutBackWhenFreeAsync(game, session);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Warn("safe-mode", $"watching {game.Name} for safe mode failed; Put mods back stays offered", ex);
        }
    }

    /// <summary>Put mods back (the bar's button, rhi-cli's game mods-back): every game in safe mode, or only <paramref name="only"/>.</summary>
    [RelayCommand]
    private Task PutModsBackAsync() => PutModsBackCoreAsync(null);

    /// <summary>The games put back and the line shown; refused for a game still running.</summary>
    internal async Task<(IReadOnlyList<string> Back, string Line)> PutModsBackCoreAsync(DetectedGame? only)
    {
        if (SafeMode is not { } service) return ([], T("Safe.Unavailable"));
        var sessions = service.Active.Where(s => only is null || s.GameKey == LinuxDeploymentRecordStore.GameKey(only)).ToArray();
        if (sessions.Length == 0) return ([], StatusText = T("Safe.NothingAside"));
        var back = new List<string>();
        var lines = new List<string>();
        foreach (var session in sessions)
        {
            var game = _library.AllGames.FirstOrDefault(g => LinuxDeploymentRecordStore.GameKey(g) == session.GameKey);
            if (game is not null && Updates.UpdateAll.IsRunning(game))
            {
                lines.Add(TF("Safe.CloseFirst", session.GameName));
                continue;
            }
            var failed = await PutBackSerializedAsync(service, session, wait: false);
            if (failed is null) continue; // put back meanwhile
            if (ReferenceEquals(failed, BusyMarker))
            {
                lines.Add(T("Safe.Busy"));
                continue;
            }
            if (failed.Count == 0)
            {
                back.Add(session.GameName);
                lines.Add(TF("Safe.Back", session.GameName));
            }
            else lines.Add(TF("Safe.NotBack", string.Join(", ", failed)));
            if (game is not null && !ReferenceEquals(game, SelectedGame)) _session.Invalidate(game);
            else if (game is not null) UiExceptionGuard.Forget(_session.ReprobeAsync(game), "safe-mode");
        }
        StatusText = string.Join(" ", lines);
        return (back, StatusText);
    }

    /// <summary>rhi-cli's game mods-back [&lt;game&gt;] (upstream 2.9.6.10): Put mods back for that game, or every game in safe mode.</summary>
    private async Task<RHI.CliProtocol.ControlReply> ControlModsBackAsync(RHI.CliProtocol.ControlRequest request)
    {
        DetectedGame? game = null;
        if (!string.IsNullOrWhiteSpace(request.Game))
        {
            if (FindControlGame(request, out var named) is { } error) return error;
            game = named;
        }
        if (SafeMode is null || SafeMode.Active.Count == 0 || (game is not null && SafeModeFor(game) is null))
            return RHI.CliProtocol.ControlReply.Success(new System.Text.Json.Nodes.JsonObject { ["back"] = JsonNames([]), ["inSafeMode"] = false });
        var (back, line) = await PutModsBackCoreAsync(game);
        var left = SafeMode.Active.Where(s => game is null || s.GameKey == LinuxDeploymentRecordStore.GameKey(game)).Select(s => s.GameName).ToArray();
        if (left.Length > 0) return RHI.Desktop.Cli.ControlErrors.Refused(En(line));
        return RHI.CliProtocol.ControlReply.Success(new System.Text.Json.Nodes.JsonObject { ["back"] = JsonNames(back), ["inSafeMode"] = true, ["message"] = En(line) });
    }
}
