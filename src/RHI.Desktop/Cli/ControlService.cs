using Avalonia.Threading;
using RHI.CliProtocol;
using RHI.Core.Services;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Cli;

/// <summary>
/// #329: RHI's end of rhi-cli. Listens on the owner-only control socket while Settings › General › RHI.Cli (scripts and
/// agents) is on, and runs each request on the UI thread through <see cref="MainWindowViewModel.RunControlRequestAsync"/>.
/// The setting stops and starts it at once (upstream <c>MainWindow.SetControlPipeEnabled</c>).
/// </summary>
internal sealed class ControlService : IDisposable
{
    private readonly MainWindowViewModel _vm;
    private readonly string? _socketPath;
    private readonly Func<Func<Task<ControlReply>>, Task<ControlReply>> _dispatch;
    private ControlSocketServer? _server;
    private bool _disposed;

    /// <param name="dispatch">Test seam: how a request reaches the view model (default: posted to the UI thread).</param>
    public ControlService(MainWindowViewModel vm, string? socketPath = null, Func<Func<Task<ControlReply>>, Task<ControlReply>>? dispatch = null)
    {
        _vm = vm;
        _socketPath = socketPath;
        _dispatch = dispatch ?? (run => Dispatcher.UIThread.InvokeAsync(run));
        _vm.ControlSocketSettingChanged += Apply;
        Apply();
    }

    public bool Listening => _server is not null;

    /// <summary>The socket RHI listens on now, or null.</summary>
    public string? SocketPath => _server?.SocketPath;

    private void Apply()
    {
        if (_disposed) return;
        if (_vm.ControlSocketEnabled && _server is null)
        {
            ControlSocket.DiagnosticLog ??= line => AppLog.Current?.Write("control", line); // council r1: a check's details go to RHI's log
            _server = ControlSocketServer.TryStart(HandleAsync, out var problem, _socketPath, line => AppLog.Current?.Write("control", line));
            _vm.ControlSocketProblem = _server is null ? problem : null; // S6: the Settings row says why
            if (_server is null) AppLog.Warn("control", "rhi-cli can't reach this RHI: " + problem);
        }
        else if (!_vm.ControlSocketEnabled && _server is not null)
        {
            _server.Dispose();
            _server = null;
            _vm.ControlSocketProblem = null;
            AppLog.Current?.Write("control", "Stopped listening (Settings › General › RHI.Cli is off)");
        }
    }

    /// <summary>Starts the request on the UI thread; the returned task finishes when the request does.</summary>
    private async Task<ControlReply> HandleAsync(ControlRequest request, CancellationToken cancellationToken)
    {
        try
        {
            // S2: RHI.Cli may have been turned off while the request waited for the UI thread; it then never starts
            return await _dispatch(() => cancellationToken.IsCancellationRequested
                ? Task.FromResult(ControlErrors.Stopped())
                : _vm.RunControlRequestAsync(request, cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ControlErrors.Closing();
        }
        catch (Exception ex)
        {
            AppLog.Warn("control", $"{request.Command} failed", ex);
            return ControlErrors.Unexpected(ex);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _vm.ControlSocketSettingChanged -= Apply;
        _server?.Dispose();
        _server = null;
    }
}
