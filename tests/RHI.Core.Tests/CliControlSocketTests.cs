using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using RHI.CliProtocol;

namespace RHI.Core.Tests;

/// <summary>
/// #329: the control socket rhi-cli talks to, over real Unix sockets in a temp folder: the round trip, who may connect
/// (owner-only folder and socket, the uid check with SO_PEERCRED), the request size limit and the one-RHI-per-socket rule.
/// </summary>
public sealed class CliControlSocketTests : IDisposable
{
    private readonly string _root = ShortTempDir.Create("rc-");
    private string Folder => Path.Combine(_root, "rhi-linux");
    private string SocketPath => Path.Combine(Folder, ControlSocket.SocketFileName);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static Task<ControlReply> Echo(ControlRequest request, CancellationToken _)
        => Task.FromResult(ControlReply.Success(new JsonObject { ["command"] = request.Command, ["game"] = request.Game, ["store"] = request.Store }));

    private ControlSocketServer Start(Func<ControlRequest, CancellationToken, Task<ControlReply>>? handler = null, uint? expectedUid = null)
    {
        var server = ControlSocketServer.TryStart(handler ?? Echo, out var problem, SocketPath, expectedUid: expectedUid);
        Assert.True(server is not null, problem);
        return server!;
    }

    private Task<ControlReply?> Send(ControlRequest request)
        => ControlSocketClient.RequestAsync(request, TimeSpan.FromSeconds(2), new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token, SocketPath);

    [Fact]
    public async Task ARequest_GoesToRhiAndItsReplyComesBack_OverARealSocket_OnlyTheUserCanOpen()
    {
        using var server = Start();

        var reply = await Send(new ControlRequest(ControlPipe.ProtocolVersion, "status", "Baldur's Gate 3 ™", "Steam"));

        Assert.NotNull(reply);
        Assert.True(reply!.Ok);
        Assert.Equal("status", reply.Result!["command"]!.GetValue<string>());
        Assert.Equal("Baldur's Gate 3 ™", reply.Result["game"]!.GetValue<string>()); // UTF-8 both ways
        Assert.Equal("Steam", reply.Result["store"]!.GetValue<string>());
        // The folder is the user's alone and the socket is read/write for its owner only
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, new DirectoryInfo(Folder).UnixFileMode);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(SocketPath));
        Assert.Equal(ControlSocket.CurrentUid, ControlSocket.OwnerUid(SocketPath));
    }

    [Fact]
    public async Task AHandlerThatThrows_RepliesAFixedSentence_NeverTheExceptionsText()
    {
        using var server = Start((_, _) => throw new InvalidOperationException("/home/someone/secret path: Sequence contains no elements"));

        var reply = await Send(new ControlRequest(ControlPipe.ProtocolVersion, "status", "A Game", null));

        Assert.Equal(ControlErrorCodes.Internal, reply!.Error!.Code);
        Assert.Equal("RHI couldn't finish the request.", reply.Error.Message);
        Assert.DoesNotContain("secret", reply.Error.Message + reply.Error.Hint);
    }

    [Fact]
    public async Task AConnectionFromAnotherUid_IsClosedWithoutAReply_AndTheHandlerNeverRuns()
    {
        var ran = 0;
        // The server serves another uid than this process's: SO_PEERCRED reports this test's uid, which must be refused.
        using var server = Start((request, token) => { Interlocked.Increment(ref ran); return Echo(request, token); },
                                 expectedUid: ControlSocket.CurrentUid + 1);

        var reply = await Send(new ControlRequest(ControlPipe.ProtocolVersion, "install", "Game", Component: "reshade"));

        Assert.Null(reply);
        Assert.Equal(0, Volatile.Read(ref ran));
    }

    [Fact]
    public async Task ARefusalThatClosesBeforeTheRequestIsWritten_IsAlsoNoReply_NotABrokenPipe()
    {
        // The other timing of the refusal above: RHI has already closed when rhi-cli writes, so the write fails with EPIPE.
        Directory.CreateDirectory(Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(SocketPath));
        listener.Listen(1);
        using var client = await ControlSocketClient.ConnectAsync(SocketPath, TimeSpan.FromSeconds(2), CancellationToken.None);
        using (var accepted = await listener.AcceptAsync()) accepted.Close();
        // Wait until the client end sees the close, so the write below is after it (no race left in the test).
        while (!(client.Poll(10_000, SelectMode.SelectRead) && client.Available == 0)) { }

        var reply = await ControlSocketClient.SendAsync(client, new ControlRequest(ControlPipe.ProtocolVersion, "ping"),
                                                        new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);

        Assert.Null(reply);
    }

    [Fact]
    public async Task AFolderOtherUsersCanOpen_IsRefusedByBothEnds()
    {
        Directory.CreateDirectory(Folder);
        File.SetUnixFileMode(Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                                     | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

        Assert.Null(ControlSocketServer.TryStart(Echo, out var problem, SocketPath));
        Assert.Contains("Other users can open", problem);

        // A socket file someone put there (as if another RHI had made the folder open) is not talked to either
        using (var stray = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
        {
            stray.Bind(new UnixDomainSocketEndPoint(SocketPath));
            stray.Listen(1);
            var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ControlRequest(ControlPipe.ProtocolVersion, "ping")));
            Assert.Contains("isn't private", refused.Message);
        }
    }

    [Fact]
    public async Task WithNoRhiListening_TheClientSaysNotRunning()
    {
        await Assert.ThrowsAsync<TimeoutException>(() => Send(new ControlRequest(ControlPipe.ProtocolVersion, "ping")));

        // A socket left behind by an RHI that stopped: still "not running", and the next RHI takes the name over
        Directory.CreateDirectory(Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using (var dead = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
            dead.Bind(new UnixDomainSocketEndPoint(SocketPath));
        await Assert.ThrowsAsync<TimeoutException>(() => Send(new ControlRequest(ControlPipe.ProtocolVersion, "ping")));
        using var server = Start();
        Assert.True((await Send(new ControlRequest(ControlPipe.ProtocolVersion, "ping")))!.Ok);
    }

    [Fact]
    public async Task ASecondRhi_LeavesTheListeningOneAlone()
    {
        using var first = Start();

        Assert.Null(ControlSocketServer.TryStart(Echo, out var problem, SocketPath));
        Assert.Contains("Another RHI already listens", problem);
        Assert.True((await Send(new ControlRequest(ControlPipe.ProtocolVersion, "ping")))!.Ok);
    }

    [Fact]
    public async Task AnOversizedRequest_IsRefusedUnread_AndAnOldProtocolGetsVersionMismatch()
    {
        var ran = 0;
        using var server = Start((request, token) => { Interlocked.Increment(ref ran); return Echo(request, token); });

        using (var socket = await ControlSocketClient.ConnectAsync(SocketPath, TimeSpan.FromSeconds(2), CancellationToken.None))
        {
            var huge = "{\"v\":1,\"command\":\"status\",\"game\":\"" + new string('x', ControlPipe.MaxRequestBytes + 10) + "\"}\n";
            try { socket.Send(Encoding.UTF8.GetBytes(huge)); } catch (SocketException) { /* RHI may stop reading early */ }
            var reply = ReadReply(socket);
            Assert.Equal(ControlErrorCodes.Usage, reply["error"]!["code"]!.GetValue<string>());
            Assert.Contains("oversized", reply["error"]!["message"]!.GetValue<string>());
        }

        var old = await Send(new ControlRequest(ControlPipe.ProtocolVersion + 1, "ping"));
        Assert.Equal(ControlErrorCodes.VersionMismatch, old!.Error!.Code);
        Assert.Equal(0, Volatile.Read(ref ran));
    }

    [Fact]
    public async Task MoreRequestsThanRhiServesAtOnce_GetBusy_AndNothingRunsForThem()
    {
        var release = new TaskCompletionSource();
        var started = 0;
        using var server = Start(async (request, token) =>
        {
            Interlocked.Increment(ref started);
            await release.Task;
            return await Echo(request, token);
        });
        var held = Enumerable.Range(0, ControlSocketServer.MaxConnections)
            .Select(_ => Send(new ControlRequest(ControlPipe.ProtocolVersion, "install"))).ToArray();
        for (var i = 0; i < 100 && Volatile.Read(ref started) < ControlSocketServer.MaxConnections; i++) await Task.Delay(20);

        var extra = await Send(new ControlRequest(ControlPipe.ProtocolVersion, "ping"));

        Assert.Equal(ControlErrorCodes.Busy, extra!.Error!.Code);
        release.SetResult();
        Assert.All(await Task.WhenAll(held), reply => Assert.True(reply!.Ok));
        Assert.Equal(ControlSocketServer.MaxConnections, Volatile.Read(ref started));
    }

    [Fact]
    public void Dispose_RemovesTheSocket()
    {
        var server = Start();
        Assert.True(File.Exists(SocketPath));
        server.Dispose();
        Assert.False(File.Exists(SocketPath));
    }

    [Fact]
    public void TheDefaultPath_IsInAPrivateXdgRuntimeDir_AndThereIsNoFallback()
    {
        var runtime = _root; // ShortTempDir: ours, mode 0700, like /run/user/<uid>
        Assert.Equal(Path.Combine(runtime, "rhi-linux", "control.sock"),
            ControlSocket.ResolvePath(name => name == "XDG_RUNTIME_DIR" ? runtime : null, out var none));
        Assert.Null(none);

        // No XDG_RUNTIME_DIR, a relative one, or one other users can open: no socket at all (S6: fail closed, never a
        // folder under the persistent state directory)
        Assert.Null(ControlSocket.ResolvePath(name => name == "HOME" ? "/home/u" : null, out var missing));
        Assert.Contains("XDG_RUNTIME_DIR", missing);
        Assert.Null(ControlSocket.ResolvePath(name => name == "XDG_RUNTIME_DIR" ? "relative/dir" : null, out _));
        var open = Directory.CreateDirectory(Path.Combine(_root, "open")).FullName;
        File.SetUnixFileMode(open, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
        Assert.Null(ControlSocket.ResolvePath(name => name == "XDG_RUNTIME_DIR" ? open : null, out var notPrivate));
        Assert.Contains("Other users can open", notPrivate);
    }

    [Fact]
    public async Task ARuntimeRootOthersCanOpen_IsRefusedByBothEnds()
    {
        var root = Directory.CreateDirectory(Path.Combine(_root, "shared")).FullName;
        var path = Path.Combine(root, "rhi-linux", ControlSocket.SocketFileName);
        File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

        Assert.Null(ControlSocketServer.TryStart(Echo, out var problem, path));
        Assert.Contains("Other users can open", problem);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using (var stray = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
        {
            stray.Bind(new UnixDomainSocketEndPoint(path));
            stray.Listen(1);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                ControlSocketClient.RequestAsync(new ControlRequest(ControlPipe.ProtocolVersion, "ping"), TimeSpan.FromSeconds(2), CancellationToken.None, path));
        }
    }

    [Fact]
    public void TheControlFolder_MustBeExactly0700()
    {
        Directory.CreateDirectory(Folder, UnixFileMode.UserRead | UnixFileMode.UserExecute); // ours, closed to others, but not 0700

        Assert.Null(ControlSocketServer.TryStart(Echo, out var problem, SocketPath));
        Assert.Contains("0700", problem);
    }

    [Theory] // #329 review r2 (S6): 0700 and nothing else; a special bit isn't masked away
    [InlineData(UnixFileMode.StickyBit)]
    [InlineData(UnixFileMode.SetGroup)]
    [InlineData(UnixFileMode.SetUser)]
    public void TheControlFolder_WithASpecialBit_IsRefused(UnixFileMode special)
    {
        Directory.CreateDirectory(Folder);
        File.SetUnixFileMode(Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | special);
        if ((new DirectoryInfo(Folder).UnixFileMode & special) == 0) return; // this filesystem drops the bit: nothing to refuse

        Assert.Null(ControlSocketServer.TryStart(Echo, out var problem, SocketPath));
        Assert.Contains("0700", problem);
    }

    [Fact]
    public async Task AFullBacklog_IsBusy_NotNotRunning()
    {
        // A live RHI (it holds the lock) whose listen queue is full: rhi-cli says busy (exit 5), as upstream says for a pipe
        // whose instances are all taken.
        Directory.CreateDirectory(Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var held = ControlSocket.HoldListenerLock(SocketPath);
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(SocketPath));
        listener.Listen(0); // never accepted
        var queued = new List<Socket>();
        try
        {
            for (var i = 0; i < 64; i++)
            {
                var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified) { Blocking = false };
                queued.Add(s);
                try { s.Connect(new UnixDomainSocketEndPoint(SocketPath)); }
                catch (SocketException ex) when (ex.SocketErrorCode is SocketError.WouldBlock or SocketError.TryAgain) { break; }
            }

            await Assert.ThrowsAsync<ControlBusyException>(() =>
                ControlSocketClient.RequestAsync(new ControlRequest(ControlPipe.ProtocolVersion, "ping"), TimeSpan.FromSeconds(2), CancellationToken.None, SocketPath));
        }
        finally { foreach (var s in queued) s.Dispose(); }
    }

    [Fact]
    public async Task TheLock_TellsALiveListenerFromAStaleSocket()
    {
        using (var first = Start())
        {
            Assert.True(ControlSocket.ListenerAlive(SocketPath));
            Assert.Null(ControlSocketServer.TryStart(Echo, out var problem, SocketPath));
            Assert.Contains("Another RHI already listens", problem);
        }
        Assert.False(ControlSocket.ListenerAlive(SocketPath));

        // A socket file left behind (RHI killed): nobody holds the lock, so it is stale and the next RHI replaces it
        using (var dead = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
        {
            dead.Bind(new UnixDomainSocketEndPoint(SocketPath));
            dead.Listen(1); // even one that still answers: without the lock it isn't an RHI
            Assert.False(ControlSocket.ListenerAlive(SocketPath));
            using var next = Start();
            Assert.True((await Send(new ControlRequest(ControlPipe.ProtocolVersion, "ping")))!.Ok);
        }
    }

    private static JsonNode ReadReply(Socket socket)
    {
        socket.ReceiveTimeout = 5000;
        var buffer = new byte[64 * 1024];
        var text = new StringBuilder();
        while (!text.ToString().Contains('\n'))
        {
            var read = socket.Receive(buffer);
            if (read == 0) break;
            text.Append(Encoding.UTF8.GetString(buffer, 0, read));
        }
        return JsonNode.Parse(text.ToString().Split('\n')[0])!;
    }
}

/// <summary>
/// #329 tests: a temp folder short enough for a Unix socket path (108 bytes): the shorter of $XDG_RUNTIME_DIR (the test run's
/// own since council r1, never the session's) and the temp folder.
/// </summary>
internal static class ShortTempDir
{
    public static string Create(string prefix)
    {
        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        var temp = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
        var parent = !string.IsNullOrWhiteSpace(runtime) && Directory.Exists(runtime) && runtime.Length < temp.Length ? runtime : temp;
        var dir = Path.Combine(parent, prefix + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return dir;
    }
}
