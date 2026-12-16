using Avalonia;
using RHI.Core.Services;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Ux;

namespace RHI.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // w15/overlay (fix round 1, S2): the pause's watchdog, RHI's own binary in its watchdog mode (one record); nothing
        // else runs in it (no log, no update work, no window).
        if (args is [RHI.Platform.Linux.Overlay.PauseWatchdog.Flag, var pauseRecord])
        {
            Environment.ExitCode = RHI.Platform.Linux.Overlay.PauseWatchdog.Run(pauseRecord);
            return;
        }
        // The one app log: failures the UI only summarises (detectors, upstream data, store writes) and, through
        // UiExceptionGuard (the only unhandled-exception hook, installed by App), every unexpected exception.
        // #323/#321: an RHI update a crash cut short puts the Data folder and portable.mode back beside RHI first, since they
        // decide where every RHI file below lives (RhiDataLocation reads portable.mode once).
        RHI.Platform.Linux.Network.AppSelfUpdater.FinishInterruptedUpdate(RHI.Platform.Linux.Network.AppInstallation.Current);
        AppLog.Current = new AppLog(LinuxPaths.AppLogPath);
        // #371 (review r2): the detached revert watchdog of one monitor change (its folder is the only argument); no window.
        if (args is [RHI.Platform.Linux.Displays.MonitorWatchdog.Flag, var changeFolder])
        {
            Environment.ExitCode = RHI.Platform.Linux.Displays.MonitorWatchdog.RunAsync(changeFolder).GetAwaiter().GetResult();
            return;
        }
        // w3/parity hook: a desktop shortcut (--launch <GameKey>, #162) or an nxm:// link (#99) goes to the RHI already
        // running (single-instance hand-off); this process then exits without a window. Otherwise it starts as before
        // and handles the request itself once its library has loaded.
        StartMinimized = args.Contains("--minimized", StringComparer.Ordinal); // #329: rhi-cli --start
        PendingHandoff = HandoffRequest.FromArguments(args);
        if (PendingHandoff is { } request && InstanceHandoff.TrySend(request)) return;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>The request this process was started with and could not pass on (handled by <see cref="App"/>).</summary>
    internal static HandoffRequest? PendingHandoff { get; private set; }

    /// <summary>#329: started with <c>--minimized</c> (rhi-cli <c>--start</c>): the window opens minimised.</summary>
    internal static bool StartMinimized { get; private set; }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
