// ControlSocket.cs -- the transport of RHI's control socket (#329): where upstream RHI listens on a named pipe only
// the Windows account can open, RHI Linux listens on a Unix domain socket only the user can reach:
//   * the socket is $XDG_RUNTIME_DIR/rhi-linux/control.sock, in a folder that must be the user's own, not a symlink,
//     and closed to group and others (mode 0700; created so); the socket itself is mode 0600;
//   * both ends check who is at the other end with SO_PEERCRED: RHI serves only its own uid, rhi-cli talks only to an
//     RHI of its own uid (as upstream's PipeOptions.CurrentUserOnly);
//   * one JSON line each way, the request at most ControlPipe.MaxRequestBytes, with read and write timeouts, and at
//     most MaxConnections requests at a time (more get "busy").

using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace RHI.CliProtocol;

/// <summary>Paths and the ownership checks both ends make.</summary>
public static class ControlSocket
{
    public const string FolderName = "rhi-linux";

    /// <summary>Council r1: where the details of a check that failed go (RHI: its log; rhi-cli: nowhere). Replies say a fixed sentence.</summary>
    public static Action<string>? DiagnosticLog { get; set; }
    public const string SocketFileName = "control.sock";
    private const string LockFileName = "control.lock";

    /// <summary>
    /// <c>$XDG_RUNTIME_DIR/rhi-linux/control.sock</c>, or null with the reason in <paramref name="problem"/> when there is
    /// no private runtime folder: XDG_RUNTIME_DIR must be set, absolute, ours and closed to everyone else (systemd's
    /// /run/user/&lt;uid&gt;, mode 0700). There is no fallback: a folder under the persistent state directory would outlive
    /// the session and could be shared, so without one RHI doesn't listen and rhi-cli says why (fail closed).
    /// </summary>
    // #329: each problem is a fixed phrase, then ": " and the path. RHI's Settings row shows it translated: the phrases are
    // "platform|" entries in src/RHI.Desktop/Languages (docs/translating.md); rhi-cli prints it in English.
    public static string? ResolvePath(Func<string, string?>? environment, out string? problem)
    {
        environment ??= Environment.GetEnvironmentVariable;
        var runtime = environment("XDG_RUNTIME_DIR");
        if (string.IsNullOrWhiteSpace(runtime) || !Path.IsPathRooted(runtime))
        {
            problem = "XDG_RUNTIME_DIR isn't set to an absolute folder (your desktop session sets it, normally /run/user/<uid>)";
            return null;
        }
        if (FolderProblem(runtime, CurrentUid) is { } notPrivate)
        {
            problem = "XDG_RUNTIME_DIR isn't private: " + notPrivate;
            return null;
        }
        problem = null;
        return Path.Combine(runtime, FolderName, SocketFileName);
    }

    /// <summary>The socket in this session's private runtime folder, or null (see <see cref="ResolvePath"/>).</summary>
    public static string? DefaultPath(out string? problem) => ResolvePath(null, out problem);

    /// <summary>
    /// The lock a listening RHI holds from before it binds the socket until after it removed it (flock, exclusive).
    /// Null when another RHI holds it. Dispose to release.
    /// </summary>
    public static IDisposable? HoldListenerLock(string socketPath)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(LockPath(socketPath), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
        }
        catch (IOException) when (File.Exists(LockPath(socketPath))) { return null; } // the runtime's own lock conflicted: held
        if (Native.flock(stream.SafeFileHandle, Native.LockEx | Native.LockNb) == 0) return stream;
        stream.Dispose();
        return null;
    }

    /// <summary>
    /// Whether an RHI listens on <paramref name="socketPath"/>: someone holds its lock. A socket file nobody holds the lock
    /// for is stale (an RHI that was killed), whatever answers on it. Never waits: a non-blocking flock.
    /// </summary>
    public static bool ListenerAlive(string socketPath)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(LockPath(socketPath), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (IOException) { return true; } // the runtime's own lock on the file conflicted: it is held
        using (stream)
            return Native.flock(stream.SafeFileHandle, Native.LockSh | Native.LockNb) != 0;
    }

    /// <summary>
    /// Why the socket's folder or the runtime folder holding it isn't private (see <see cref="FolderProblem"/>), with the
    /// socket folder exactly mode 0700 as RHI makes it; null when both are fine.
    /// </summary>
    public static string? SocketFolderProblem(string socketPath, uint uid)
    {
        var folder = Path.GetDirectoryName(socketPath)!;
        var root = Path.GetDirectoryName(folder)!;
        if (FolderProblem(root, uid) is { } rootProblem) return rootProblem;
        if (FolderProblem(folder, uid) is { } folderProblem) return folderProblem;
        // #329 review r2 (S6): the whole mode, special bits (setuid, setgid, sticky) included, is exactly 0700
        var mode = new DirectoryInfo(folder).UnixFileMode;
        if (mode != (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute))
            return $"The control folder must be mode 0700, not {ModeText(mode)}: {folder}";
        return null;
    }

    /// <summary>This process's effective uid.</summary>
    public static uint CurrentUid => Native.geteuid();

    /// <summary>
    /// Why <paramref name="folder"/> isn't private to <paramref name="uid"/>, or null when it is: it exists, isn't a
    /// symlink, belongs to that uid, and group and others have no access at all.
    /// </summary>
    public static string? FolderProblem(string folder, uint uid)
    {
        try
        {
            var info = new DirectoryInfo(folder);
            if (!info.Exists) return $"This folder doesn't exist: {folder}";
            if (info.LinkTarget is not null) return $"This folder is a symbolic link: {folder}";
            if (Native.OwnerUid(folder) is not { } owner) return $"RHI can't read who owns this folder: {folder}";
            if (owner != uid) return $"This folder belongs to another user (uid {owner}): {folder}";
            const UnixFileMode open = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
                                      | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
            if ((info.UnixFileMode & open) != 0) return $"Other users can open this folder ({ModeText(info.UnixFileMode)}): {folder}";
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        {
            DiagnosticLog?.Invoke($"{folder} couldn't be checked: {ex}"); // council r1: the reason to the log, a fixed sentence out
            return $"This folder can't be checked: {folder}";
        }
    }

    /// <summary>The uid of the process at the other end of a connected Unix socket (SO_PEERCRED), or null.</summary>
    public static uint? PeerUid(Socket socket)
    {
        Span<byte> credentials = stackalloc byte[12]; // struct ucred { pid_t pid; uid_t uid; gid_t gid; }
        const int SolSocket = 1, SoPeerCred = 17;
        try
        {
            if (socket.GetRawSocketOption(SolSocket, SoPeerCred, credentials) < 12) return null;
        }
        catch (SocketException) { return null; }
        return BitConverter.ToUInt32(credentials[4..8]);
    }

    /// <summary>The owner uid of <paramref name="path"/> (a final symlink is not followed), or null.</summary>
    public static uint? OwnerUid(string path) => Native.OwnerUid(path);

    internal static string LockPath(string socketPath) => Path.Combine(Path.GetDirectoryName(socketPath)!, LockFileName);

    private static string ModeText(UnixFileMode mode) => Convert.ToString((int)mode & 0xFFF, 8).PadLeft(4, '0');

    private static class Native
    {
        private const int AtFdCwd = -100;
        private const int AtSymlinkNoFollow = 0x100;
        private const uint StatxUid = 0x8;
        private const int UidOffset = 20; // struct statx: stx_mask u32, stx_blksize u32, stx_attributes u64, stx_nlink u32, stx_uid u32

        [DllImport("libc", SetLastError = true)]
        public static extern uint geteuid();

        public const int LockSh = 1, LockEx = 2, LockNb = 4;

        [DllImport("libc", SetLastError = true)]
        public static extern int flock(Microsoft.Win32.SafeHandles.SafeFileHandle fd, int operation);

        [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
        private static extern int statx(int dirfd, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, [In, Out] byte[] buffer);

        public static uint? OwnerUid(string path)
        {
            var buffer = new byte[256];
            if (statx(AtFdCwd, path, AtSymlinkNoFollow, StatxUid, buffer) != 0) return null;
            if ((BitConverter.ToUInt32(buffer, 0) & StatxUid) == 0) return null;
            return BitConverter.ToUInt32(buffer, UidOffset);
        }
    }
}

/// <summary>
/// RHI's end: listens on the control socket and runs each request through the handler (RHI runs it on its UI thread).
/// Dispose to stop listening and remove the socket.
/// </summary>
public sealed class ControlSocketServer : IDisposable
{
    /// <summary>Requests served at once (upstream's pipe instances); one more gets <see cref="ControlErrorCodes.Busy"/>.</summary>
    public const int MaxConnections = 4;

    private readonly Socket _socket;
    private readonly Func<ControlRequest, CancellationToken, Task<ControlReply>> _handler;
    private readonly Action<string> _log;
    private readonly uint _expectedUid;
    private readonly CancellationTokenSource _cts = new();
    private int _active;
    private int _disposed;

    private readonly IDisposable _lock;

    private ControlSocketServer(Socket socket, string path, Func<ControlRequest, CancellationToken, Task<ControlReply>> handler,
                                Action<string> log, uint expectedUid, IDisposable listenerLock)
    {
        _lock = listenerLock;
        _socket = socket;
        SocketPath = path;
        _handler = handler;
        _log = log;
        _expectedUid = expectedUid;
        _ = Task.Run(AcceptLoopAsync);
    }

    public string SocketPath { get; }

    /// <summary>How long a client may take to send its request line.</summary>
    public TimeSpan RequestReadTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How long writing the reply may take (a client that never reads can't hold a connection).</summary>
    public TimeSpan ReplyWriteTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Starts listening on <paramref name="socketPath"/> (default <see cref="ControlSocket.DefaultPath"/>). Null, with the
    /// reason in <paramref name="problem"/>, when the folder can't be made private or another RHI already listens there.
    /// </summary>
    /// <param name="expectedUid">The uid whose clients are served: this process's (tests pass another to see the refusal).</param>
    public static ControlSocketServer? TryStart(
        Func<ControlRequest, CancellationToken, Task<ControlReply>> handler,
        out string? problem,
        string? socketPath = null,
        Action<string>? log = null,
        uint? expectedUid = null)
    {
        log ??= _ => { };
        if (socketPath is null && (socketPath = ControlSocket.DefaultPath(out var noRoot)) is null)
        {
            problem = noRoot;
            return null;
        }
        var folder = Path.GetDirectoryName(socketPath)!;
        var uid = ControlSocket.CurrentUid;
        IDisposable? gate = null;
        try
        {
            // The runtime folder must be private before anything is made in it
            if (ControlSocket.FolderProblem(Path.GetDirectoryName(folder)!, uid) is { } rootProblem)
            {
                problem = rootProblem;
                return null;
            }
            if (!Directory.Exists(folder))
                Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            if (ControlSocket.SocketFolderProblem(socketPath, uid) is { } notPrivate)
            {
                // Council r1: an existing folder is never changed; what the user can do goes to the log
                log($"{folder} is not private ({notPrivate}); remove that folder (with RHI closed) and RHI makes it again, private to you");
                problem = notPrivate;
                return null;
            }
            // One RHI serves per user. The lock is held from before the bind until after the socket is removed (Dispose):
            // whoever holds it is the live listener; a socket file nobody holds it for is stale and replaced.
            if ((gate = ControlSocket.HoldListenerLock(socketPath)) is null)
            {
                problem = "Another RHI already listens on this socket: " + socketPath;
                return null;
            }
            if (File.Exists(socketPath) || Directory.Exists(socketPath)) File.Delete(socketPath);
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                socket.Bind(new UnixDomainSocketEndPoint(socketPath));
                File.SetUnixFileMode(socketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                socket.Listen(MaxConnections * 2);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
            problem = null;
            log($"Listening on {socketPath}");
            var server = new ControlSocketServer(socket, socketPath, handler, log, expectedUid ?? uid, gate);
            gate = null;
            return server;
        }
        catch (Exception ex) when (ex is SocketException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            // ArgumentException: a socket path longer than Linux allows (108 bytes)
            log($"Listening on {socketPath} failed: {ex}"); // council r1: the exception to the log
            problem = "RHI couldn't listen on its control socket: " + socketPath;
            return null;
        }
        finally
        {
            gate?.Dispose();
        }
    }

    private async Task AcceptLoopAsync()
    {
        var token = _cts.Token;
        while (!token.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await _socket.AcceptAsync(token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            catch (SocketException ex)
            {
                if (token.IsCancellationRequested) return;
                _log($"Accept failed: {ex.Message}");
                try { await Task.Delay(200, token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                continue;
            }
            _ = Task.Run(() => ServeAsync(client, token), CancellationToken.None);
        }
    }

    private async Task ServeAsync(Socket client, CancellationToken token)
    {
        using (client)
        {
            // The uid check comes first: another user's process learns nothing, not even "busy".
            var peer = ControlSocket.PeerUid(client);
            if (peer != _expectedUid)
            {
                _log($"Refused a connection from uid {(peer is { } p ? p.ToString() : "unknown")}");
                return;
            }
            await using var stream = new NetworkStream(client, ownsSocket: false);
            if (Interlocked.Increment(ref _active) > MaxConnections)
            {
                Interlocked.Decrement(ref _active);
                await WriteReplyAsync(stream, ControlReply.Fail(ControlErrorCodes.Busy, "RHI is already serving its most requests at once.",
                    "Nothing was done; retry in a few seconds.")).ConfigureAwait(false);
                return;
            }
            try
            {
                ControlReply reply;
                var command = "?";
                try
                {
                    var line = await ReadRequestLineAsync(stream, token).ConfigureAwait(false);
                    (command, reply) = line is null
                        ? ("?", ControlReply.Fail(ControlErrorCodes.Usage, "Empty or oversized request."))
                        : await HandleLineAsync(line, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    reply = ControlReply.Fail(ControlErrorCodes.Internal, "RHI is closing, or the request took too long to arrive.");
                }
                catch (IOException ex)
                {
                    _log($"Client went away: {ex.Message}");
                    return;
                }
                _log($"Reply: {command} -> {(reply.Ok ? "ok" : reply.Error?.Code)}");
                await WriteReplyAsync(stream, reply).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }
    }

    private async Task<(string Command, ControlReply Reply)> HandleLineAsync(string line, CancellationToken token)
    {
        if (ControlRequestParser.Parse(line) is not { } request)
            return ("?", ControlReply.Fail(ControlErrorCodes.Usage, "The request isn't valid JSON with a command."));
        if (request.V != ControlPipe.ProtocolVersion)
            return (request.Command, ControlReply.Fail(ControlErrorCodes.VersionMismatch,
                $"This RHI speaks protocol {ControlPipe.ProtocolVersion}, the request used {request.V}.",
                "Use the rhi-cli that came with this RHI."));
        _log($"Request: {request.Command} game='{request.Game}' store='{request.Store}' component='{request.Component}'");
        try
        {
            return (request.Command, await _handler(request, token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return (request.Command, ControlReply.Fail(ControlErrorCodes.Internal, "RHI is closing."));
        }
        catch (Exception ex)
        {
            _log($"{request.Command} failed: {ex.GetType().Name}: {ex.Message}");
            return (request.Command, ControlReply.Fail(ControlErrorCodes.Internal, "RHI couldn't finish the request.", "RHI's log has the details."));
        }
    }

    /// <summary>Up to the first newline; null when the line is empty or longer than <see cref="ControlPipe.MaxRequestBytes"/>.</summary>
    private async Task<string?> ReadRequestLineAsync(Stream stream, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(RequestReadTimeout);
        var buffer = new byte[4096];
        using var line = new MemoryStream();
        while (line.Length <= ControlPipe.MaxRequestBytes)
        {
            var read = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
            if (read == 0) break;
            var newline = Array.IndexOf(buffer, (byte)'\n', 0, read);
            line.Write(buffer, 0, newline >= 0 ? newline : read);
            if (newline >= 0) break;
        }
        if (line.Length == 0 || line.Length > ControlPipe.MaxRequestBytes) return null;
        return Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length).Trim();
    }

    private async Task WriteReplyAsync(Stream stream, ControlReply reply)
    {
        using var timeout = new CancellationTokenSource(ReplyWriteTimeout);
        try
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(reply, ControlPipe.Json) + "\n");
            await stream.WriteAsync(bytes, timeout.Token).ConfigureAwait(false);
            await stream.FlushAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or SocketException)
        {
            _log($"Couldn't send the reply: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cts.Cancel();
        _socket.Dispose();
        try { File.Delete(SocketPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log($"Couldn't remove {SocketPath}: {ex.Message}"); }
        _lock.Dispose(); // released only once the socket is gone
        _cts.Dispose();
    }
}

/// <summary>An RHI listens, but its queue of connections is full: nothing was sent (upstream: every pipe instance taken).</summary>
public sealed class ControlBusyException(string message) : IOException(message);

/// <summary>No private runtime folder, so no control socket (see <see cref="ControlSocket.ResolvePath"/>): RHI doesn't listen.</summary>
public sealed class ControlUnavailableException(string message) : TimeoutException(message)
{
    /// <summary>The fixed sentence it was made with (ControlSocket's own words, never another exception's).</summary>
    public string Sentence => Message;
}

/// <summary>rhi-cli's end: one request per connection.</summary>
public static class ControlSocketClient
{
    /// <summary>Longest reply read (a library-wide report is a few MiB at most).</summary>
    public const int MaxReplyBytes = 64 * 1024 * 1024;

    /// <summary>
    /// Connects, sends <paramref name="request"/> and reads the reply (null when RHI closed without one).
    /// <see cref="TimeoutException"/>: no RHI listens (no socket, or nothing answers within <paramref name="connectTimeout"/>).
    /// <see cref="UnauthorizedAccessException"/>: the folder or socket isn't this user's, or another user's process answers.
    /// </summary>
    public static async Task<ControlReply?> RequestAsync(ControlRequest request, TimeSpan connectTimeout, CancellationToken cancellationToken,
                                                         string? socketPath = null)
    {
        if (socketPath is null && (socketPath = ControlSocket.DefaultPath(out var noRoot)) is null)
            throw new ControlUnavailableException("rhi-cli can't reach RHI safely: " + noRoot + ".");
        using var socket = await ConnectAsync(socketPath, connectTimeout, cancellationToken).ConfigureAwait(false);
        return await SendAsync(socket, request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sends <paramref name="request"/> on a connected socket and reads the reply. Null when RHI closed the connection
    /// without one (it refused us): depending on timing that shows as a reset on the read, or as a broken pipe on the
    /// write when RHI closed before the request went out.
    /// </summary>
    internal static async Task<ControlReply?> SendAsync(Socket socket, ControlRequest request, CancellationToken cancellationToken)
    {
        await using var stream = new NetworkStream(socket, ownsSocket: false);
        var line = JsonSerializer.Serialize(request, ControlPipe.Json) + "\n";
        string? reply;
        try
        {
            await stream.WriteAsync(Encoding.UTF8.GetBytes(line), cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            reply = await ReadLineAsync(stream, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException ex) when (ex.InnerException is SocketException
                                     {
                                         SocketErrorCode: SocketError.ConnectionReset or SocketError.Shutdown or SocketError.ConnectionAborted
                                     })
        {
            reply = null; // RHI closed the connection unread (it refused us)
        }
        return reply is null ? null : JsonSerializer.Deserialize<ControlReply>(reply, ControlPipe.Json);
    }

    /// <summary>A connected socket to this user's RHI (see <see cref="RequestAsync"/> for the exceptions).</summary>
    public static async Task<Socket> ConnectAsync(string socketPath, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var uid = ControlSocket.CurrentUid;
        var folder = Path.GetDirectoryName(socketPath)!;
        if (!Directory.Exists(folder) || !(File.Exists(socketPath)))
            throw new TimeoutException("No RHI is listening (" + socketPath + " doesn't exist).");
        if (ControlSocket.SocketFolderProblem(socketPath, uid) is { } problem)
            throw new UnauthorizedAccessException("The control socket's folder isn't private: " + problem + ".");
        if (ControlSocket.OwnerUid(socketPath) is { } owner && owner != uid)
            throw new UnauthorizedAccessException($"{socketPath} belongs to another user (uid {owner}).");

        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectTimeout.CancelAfter(timeout);
            try
            {
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), connectTimeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                if (ControlSocket.ListenerAlive(socketPath)) throw new ControlBusyException("RHI is running, but all its connections are busy.");
                throw new TimeoutException("RHI didn't accept the connection in time.");
            }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.TryAgain or SocketError.WouldBlock && ControlSocket.ListenerAlive(socketPath))
            {
                // A live RHI whose listen queue is full (upstream: every pipe instance taken)
                throw new ControlBusyException("RHI is running, but all its connections are busy.");
            }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionRefused or SocketError.AddressNotAvailable
                                                 or SocketError.AccessDenied or SocketError.TryAgain or SocketError.WouldBlock)
            {
                // A socket file left by an RHI that stopped: nothing to talk to
                throw new TimeoutException("No RHI is listening (" + ex.SocketErrorCode + ").");
            }
            var peer = ControlSocket.PeerUid(socket);
            if (peer != uid)
                throw new UnauthorizedAccessException($"The process on {socketPath} runs as uid {(peer is { } p ? p.ToString() : "unknown")}, not as you.");
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static async Task<string?> ReadLineAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        using var line = new MemoryStream();
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            var newline = Array.IndexOf(buffer, (byte)'\n', 0, read);
            line.Write(buffer, 0, newline >= 0 ? newline : read);
            if (newline >= 0) break;
            if (line.Length > MaxReplyBytes) throw new IOException("RHI's reply is too long.");
        }
        return line.Length == 0 ? null : Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length);
    }
}
