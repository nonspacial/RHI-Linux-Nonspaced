using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.DisplayModes;
using RHI.Platform.Linux.Displays;
using RHI.Platform.Linux.Hdr;
using RHI.Platform.Linux.Launch;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.ViewModels;

/// <summary>
/// w15/driver-displays (#371 #372 #373 #374): the shell's side of Settings › Displays › Monitors, the display layout on
/// launch, Driver Settings' Texture Filtering / background FPS limit / G-SYNC per monitor and the NVIDIA Linux driver
/// check. The services are set by the app (<see cref="Attach"/>); without them (tests, the harness) nothing is read,
/// switched or fetched. UI thread, except where an async method says otherwise.
/// </summary>
public sealed class DriverDisplaysPresenter
{
    private static string T(string key) => UiLocalizationService.Text(key);

    private readonly MainWindowViewModel _shell;
    private IReadOnlyList<KScreenOutput> _outputs = [];

    internal DriverDisplaysPresenter(MainWindowViewModel shell)
    {
        _shell = shell;
        DisplayModeText.DisplayLayoutChoices = () => LayoutChoices(follow: true);
    }

    /// <summary>Runs status updates on the UI thread (a game ends on a pool thread); direct when there is no app (tests).</summary>
    internal Action<Action> Post { get; set; } = action =>
    {
        if (Avalonia.Application.Current is null) action();
        else Avalonia.Threading.Dispatcher.UIThread.Post(action);
    };

    public MonitorService? Monitors { get; private set; }
    public DisplayLayoutSwitcher? Layouts { get; private set; }
    public DisplayLayoutStore? LayoutStore { get; private set; }
    public NvidiaLinuxDriverUpdates? Driver { get; private set; }

    /// <summary>The start-up recovery of a layout change left behind (tests await it).</summary>
    internal Task Recovery { get; private set; } = Task.CompletedTask;

    /// <summary>The app's services. A layout change an earlier run left behind is put back once its game has ended.</summary>
    public void Attach(MonitorService? monitors, DisplayLayoutSwitcher? layouts, DisplayLayoutStore? store, NvidiaLinuxDriverUpdates? driver)
    {
        Monitors = monitors;
        Layouts = layouts;
        LayoutStore = store;
        Driver = driver;
        if (layouts is not null) Recovery = RecoverAsync(layouts);
        // #371 S1: a resolution change left unconfirmed (RHI closed before Keep, the watchdog didn't finish) goes back now.
        if (monitors is not null) MonitorRecovery = Task.Run(() => monitors.RecoverAsync());
    }

    /// <summary>The start-up recovery of an unconfirmed monitor change (tests await it).</summary>
    internal Task MonitorRecovery { get; private set; } = Task.CompletedTask;

    private async Task RecoverAsync(DisplayLayoutSwitcher layouts)
    {
        try
        {
            if (await layouts.RecoverAsync().ConfigureAwait(false) == DisplayLayoutRestoreOutcome.Restored)
                Post(() => _shell.StatusText = T("Dd.LayoutBack"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Warn("display-layout", "could not put a display layout change left behind back", ex);
        }
    }

    // ---- where it applies ------------------------------------------------------------------------------------

    private LinuxHdrHostSnapshot Host => _shell.Runtime.LastHdrHost ?? LinuxHdrHostSnapshot.NotProbed;

    /// <summary>KDE Plasma with kscreen-doctor: monitors, layouts and adaptive sync can be changed.</summary>
    public bool CanChangeDisplays => Host.Probed && DisplayModeSwitcher.AvailableTool(Host) == DisplayTool.KScreenDoctor;

    /// <summary>The display layout row applies to <paramref name="game"/>: KDE, and RHI starts the game itself (it sees it end).</summary>
    public bool LayoutApplies(DetectedGame game) => CanChangeDisplays && !LaunchHandoffClassifier.IsHandoff(game);

    /// <summary>The monitors read last (empty before the first read).</summary>
    public IReadOnlyList<KScreenOutput> Outputs => _outputs;

    /// <summary>
    /// #359: the exact refresh rates of the monitors that are on (KScreen's current modes, else the read-only list), for
    /// the VRR caps worked out as ReLimiter does (<see cref="RHI.Platform.Linux.Deployment.VrrCaps"/>); empty before a read.
    /// </summary>
    public IReadOnlyList<double> ActiveRefreshRates
    {
        get
        {
            var rates = _outputs.Where(output => output.Enabled)
                .Select(output => output.Modes.FirstOrDefault(mode => mode.Id == output.CurrentModeId)?.RefreshHz ?? 0)
                .Where(rate => rate >= 1).ToList();
            if (rates.Count == 0 && ReadOnly is { } list) rates.AddRange(list.Monitors.Select(monitor => monitor.RefreshHz).Where(rate => rate >= 1));
            return rates;
        }
    }

    /// <summary>Reads the monitors again (off the UI thread); null when they can't be read.</summary>
    public async Task<IReadOnlyList<KScreenOutput>?> ReadOutputsAsync()
    {
        if (Monitors is not { } monitors || !CanChangeDisplays) return null;
        var outputs = await Task.Run(() => monitors.ReadAsync()).ConfigureAwait(true);
        if (outputs is not null) _outputs = outputs;
        return outputs;
    }

    private readonly SemaphoreSlim _vrr = new(1, 1);

    /// <summary>
    /// #373 S3: sets one monitor's adaptive sync policy, compared with what KDE has now (read fresh), never with a snapshot
    /// taken when the list opened; selections run one at a time, in order. Safe off the UI thread.
    /// </summary>
    public async Task<MonitorChangeOutcome> SetVrrAsync(string output, VrrPolicy policy)
    {
        if (Monitors is not { } monitors) return MonitorChangeOutcome.NotSupported;
        await _vrr.WaitAsync().ConfigureAwait(false);
        try
        {
            var fresh = (await monitors.ReadAsync().ConfigureAwait(false))?.FirstOrDefault(o => o.Name == output);
            if (fresh is null) return MonitorChangeOutcome.Failed;
            return (await monitors.SetVrrAsync(fresh, policy).ConfigureAwait(false)).Outcome;
        }
        finally { _vrr.Release(); }
    }

    /// <summary>G1: the read-only list off KDE Plasma (null before a read, or when the desktop's tool can't give one).</summary>
    public (ReadOnlyMonitorTool Tool, IReadOnlyList<ReadOnlyMonitor> Monitors)? ReadOnly { get; private set; }

    /// <summary>Runs the read-only tools (test seam; null = the real tools, only while the app attached its services).</summary>
    internal Func<string, IReadOnlyList<string>, CancellationToken, Task<RHI.Platform.Linux.Deployment.ExternalProcessResult>>? ReadOnlyRun { get; set; }

    /// <summary>Environment lookup for the read-only tools (test seam).</summary>
    internal Func<string, string?>? ReadOnlyEnvironment { get; set; }

    /// <summary>G1: reads the monitors read-only off KDE Plasma (Mutter, wlr-randr or xrandr), off the UI thread.</summary>
    public async Task<(ReadOnlyMonitorTool Tool, IReadOnlyList<ReadOnlyMonitor> Monitors)?> ReadReadOnlyAsync()
    {
        if (CanChangeDisplays || (Monitors is null && ReadOnlyRun is null)) return null;
        var host = Host;
        var found = await Task.Run(() => ReadOnlyMonitors.ReadAsync(host, ReadOnlyEnvironment, ReadOnlyRun)).ConfigureAwait(true);
        if (found is { Monitors.Count: > 0 }) ReadOnly = found;
        return ReadOnly;
    }

    public IReadOnlyList<SavedDisplayLayout> SavedLayouts => LayoutStore?.GetAll() ?? [];

    /// <summary>After start-up: the monitors are read once, so the game ⚙'s layout list names them.</summary>
    public async Task WarmAsync(Task ready)
    {
        await ready.ConfigureAwait(true);
        if (await ReadOutputsAsync() is not null) RaiseChanged();
        else if (!CanChangeDisplays) await ReadReadOnlyAsync();
    }

    // ---- display layout choices --------------------------------------------------------------------------------

    /// <summary>
    /// Don't change, Extend all displays, Duplicate all displays, each display alone, then the saved layouts (upstream's
    /// <c>DisplayLayoutService.Choices</c>); <paramref name="follow"/> puts "Follow Settings" first (a game's ⚙).
    /// </summary>
    public IReadOnlyList<DisplayModeChoice> LayoutChoices(bool follow, string? keep = null)
    {
        var list = new List<DisplayModeChoice>();
        if (follow) list.Add(new(DisplayModeItems.LayoutSettings, UiLocalizationService.Format("Dd.LayoutFollow", LayoutLabel(_shell.DisplayLayoutDefault))));
        list.Add(new(DisplayLayouts.Off, T("Dd.LayoutOff")));
        list.Add(new(DisplayLayouts.Extend, T("Dd.LayoutExtend")));
        list.Add(new(DisplayLayouts.Clone, T("Dd.LayoutClone")));
        foreach (var o in _outputs) list.Add(new(DisplayLayouts.OnlyPrefix + o.Name, UiLocalizationService.Format("Dd.LayoutOnly", o.Name)));
        foreach (var s in SavedLayouts) list.Add(new(DisplayLayouts.SavedPrefix + s.Id, s.Name));
        // A value saved for a display that isn't connected now stays listed, so it shows (and stays) as chosen.
        if (DisplayLayouts.Normalize(keep) is { } own && list.All(c => !c.Value.Equals(own, StringComparison.OrdinalIgnoreCase)))
            list.Add(new(own, LayoutLabel(own)));
        return list;
    }

    /// <summary>What a layout value reads as (upstream's <c>Label</c>).</summary>
    public string LayoutLabel(string? value) => DisplayLayouts.Parse(value) switch
    {
        (DisplayLayoutKind.Extend, _) => T("Dd.LayoutExtend"),
        (DisplayLayoutKind.Clone, _) => T("Dd.LayoutClone"),
        (DisplayLayoutKind.Only, var output) => UiLocalizationService.Format("Dd.LayoutOnly", output),
        (DisplayLayoutKind.Saved, _) => DisplayLayouts.SavedFor(value, SavedLayouts)?.Name ?? T("Dd.LayoutSavedGone"),
        _ => T("Dd.LayoutOff")
    };

    // ---- a game's own choices ----------------------------------------------------------------------------------

    /// <summary>The game's own Texture Filtering, background FPS and layout (a copy; nothing set = all defaults).</summary>
    public GameDriverDisplaySettings For(DetectedGame game)
        => _shell.LibraryStateForUiLogic.DriverDisplay?.TryGetValue(LinuxGameLibraryStore.GameKey(game), out var own) == true
            ? own.Copy() : new GameDriverDisplaySettings();

    /// <summary>The layout a launch of <paramref name="game"/> uses: its own, else Settings'.</summary>
    public string EffectiveLayout(DetectedGame game) => For(game).DisplayLayout ?? _shell.DisplayLayoutDefault;

    /// <summary>The background FPS cap a launch of <paramref name="game"/> gets (null = none).</summary>
    public uint? BackgroundFpsFor(DetectedGame game) => BackgroundFpsLimit.Effective(For(game).BackgroundFps, _shell.GlobalBackgroundFpsLimit);

    /// <summary>Saves a change to the game's own choices and rebuilds its launch plan; the refusal (nothing changed), or null.</summary>
    public string? Save(DetectedGame game, Action<GameDriverDisplaySettings> change)
    {
        var library = (ILibraryEditHost)_shell;
        if (library.LibraryRepairRunning) return T("Vm.WaitForRepairAfterMove");
        var state = library.WorkingLibraryCopy();
        var map = state.DriverDisplay ?? new Dictionary<string, GameDriverDisplaySettings>(StringComparer.OrdinalIgnoreCase);
        var key = LinuxGameLibraryStore.GameKey(game);
        var settings = map.TryGetValue(key, out var own) ? own.Copy() : new GameDriverDisplaySettings();
        change(settings);
        if (settings.Normalize().IsDefault()) map.Remove(key);
        else map[key] = settings;
        state.DriverDisplay = map.Count == 0 ? null : map;
        if (library.SaveLibraryCopy(state) is { } refused) return refused;
        library.AdoptLibraryCopy(state);
        _shell.Runtime.RaiseHdrPlanChanged();
        Changed?.Invoke();
        return null;
    }

    /// <summary>A game's own choices or Settings' defaults changed (rows reload).</summary>
    public event Action? Changed;

    internal void RaiseChanged() => Changed?.Invoke();

    // ---- launch ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Before a direct launch of <paramref name="game"/> (and before the resolution switch, as upstream): switches the
    /// display layout when the game's or Settings' choice asks for it. Returns whether it switched and the status addition.
    /// </summary>
    public async Task<(bool Switched, string? Notice)> SwitchForLaunchAsync(DetectedGame game)
    {
        var value = EffectiveLayout(game);
        if (!DisplayLayouts.IsActive(value) || Layouts is not { } layouts || LayoutStore is not { } store) return (false, null);
        if (!LayoutApplies(game)) return (false, null);
        var result = await layouts.SwitchAsync(value, store.GetAll(), CancellationToken.None);
        return result.Outcome switch
        {
            DisplayLayoutSwitchOutcome.Switched => (true, UiLocalizationService.Format("Dd.LayoutSwitched", LayoutLabel(value))),
            DisplayLayoutSwitchOutcome.AlreadyInPlace => (false, null),
            DisplayLayoutSwitchOutcome.EarlierSwitchPending => (false, T("Dd.LayoutPending")),
            DisplayLayoutSwitchOutcome.NotAvailable => (false, UiLocalizationService.Format("Dd.LayoutNotAvailable", LayoutLabel(value))),
            _ => (false, T("Dd.LayoutFailed"))
        };
    }

    /// <summary>
    /// The launch options with the layout's listeners: the game's process is recorded with the change, and when the game's
    /// command ends the resolution goes back first (when this launch switched it), then the layout. The launch shell runs
    /// the same restore itself after the game (in the one kscreen-doctor call with the resolution's, when that is also
    /// kscreen-doctor), so the layout goes back even when RHI was closed meanwhile.
    /// </summary>
    public GameLaunchOptions WithLayoutRestore(GameLaunchOptions options, bool resolutionSwitched)
    {
        if (Layouts is not { Pending: { } state } layouts) return options;
        var started = options.Started;
        var restore = layouts.Runner.CommandFor(DisplayLayoutSwitcher.RestoreArguments(state));
        var afterExit = options.AfterExit is { Count: > 0 } resolution && restore is { Count: > 0 } && resolution[0] == restore[0]
            ? [.. resolution, .. restore.Skip(1)]
            : options.AfterExit ?? restore;
        return options with
        {
            Started = pid => { started?.Invoke(pid); layouts.AttachGame(pid); },
            Exited = () => UiExceptionGuard.Forget(RestoreAfterGameAsync(resolutionSwitched), "display-layout-restore"),
            AfterExit = afterExit
        };
    }

    private async Task RestoreAfterGameAsync(bool resolutionSwitched)
    {
        if (resolutionSwitched) await _shell.Resolution.RestoreAsync().ConfigureAwait(false);
        await RestoreAsync().ConfigureAwait(false);
    }

    /// <summary>Puts the layout back (the game ended, or its launch failed or was stopped) and says so.</summary>
    public async Task RestoreAsync()
    {
        if (Layouts is not { } layouts) return;
        var outcome = await layouts.RestoreAsync(CancellationToken.None).ConfigureAwait(false);
        var line = outcome switch
        {
            DisplayLayoutRestoreOutcome.Restored => T("Dd.LayoutBack"),
            DisplayLayoutRestoreOutcome.Failed => T("Dd.LayoutBackFailed"),
            _ => null
        };
        if (line is not null) Post(() => _shell.StatusText = line);
    }

    // ---- NVIDIA Linux driver ------------------------------------------------------------------------------------

    /// <summary>Checks once (start-up) and says so in the status bar when NVIDIA has a newer driver not dismissed before.</summary>
    public async Task CheckDriverAtStartupAsync(Task ready)
    {
        if (Driver is not { } driver) return;
        await ready.ConfigureAwait(false);
        var status = await driver.CheckAsync().ConfigureAwait(false);
        if (status.UpdateAvailable && status.Latest != _shell.NvidiaDriverNoticeDismissed)
            Post(() => _shell.StatusText = DriverNotice(status));
    }

    public static string DriverNotice(NvidiaDriverStatus status)
        => UiLocalizationService.Format("Dd.DriverNewer", status.Latest, status.Installed);
}
