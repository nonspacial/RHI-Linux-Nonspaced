using RHI.Core.Services;
using RHI.Platform.Linux.Paths;
using Tmds.DBus.Protocol;

namespace RHI.Platform.Linux.Overlay;

/// <summary>
/// w15/overlay (Sol round 2, S15): where the overlay keeps the records of what is the desktop session's rather than one
/// install's (KWin's scripts), whatever data folder each RHI uses: <c>$XDG_RUNTIME_DIR/rhi-linux</c>, else RHI's config
/// folder. Only records live here; who holds the overlay key is the session bus's to say (<see cref="OverlayKeyOwner"/>).
/// </summary>
public static class OverlaySessionFolder
{
    public static string Path() => For(Environment.GetEnvironmentVariable, LinuxPaths.RhiConfig);

    public static string For(Func<string, string?> env, string configFolder)
        => env("XDG_RUNTIME_DIR") is { Length: > 0 } runtime && System.IO.Path.IsPathRooted(runtime)
            ? System.IO.Path.Combine(runtime, "rhi-linux")
            : configFolder;
}

/// <summary>
/// The one overlay key of a desktop session (Sol round 2, S12; round 3, S16): the RHI holding the key owns the well-known name
/// <see cref="Name"/> on the session bus, asked for with DO_NOT_QUEUE. The session bus is the authority: it is the one place
/// every RHI in the session shares whatever its environment (a copy started without XDG_RUNTIME_DIR is on the same bus), and
/// it frees the name when the owning process dies, so a crash is covered. Another RHI never binds the key while the name is
/// owned, and the start-up clean-up of a key a crashed RHI left held runs only while owning it, so it never takes a live
/// RHI's key. The name lives with its own connection, opened on the first ask; a dropped connection or NameLost ends the
/// ownership at once (<see cref="Lost"/>, Sol round 4, S19), and a dead connection is replaced on the next ask.
/// </summary>
public sealed class OverlayKeyOwner(Func<Task<DBusConnection?>> connect, string name = OverlayKeyOwner.Name) : IAsyncDisposable
{
    /// <summary>Tests: the disconnect and NameLost watches off, as when their news comes late (the flag is stale then).</summary>
    internal bool Watch { get; init; } = true;

    public const string Name = "io.github.nonspacial.RhiLinux.OverlayKey";
    private const uint DoNotQueue = 4, PrimaryOwner = 1, AlreadyOwner = 4;
    private readonly SemaphoreSlim _sync = new(1, 1);
    private DBusConnection? _connection;
    private IDisposable? _nameLostWatch;
    private bool _owned;

    /// <summary>On the desktop session's bus.</summary>
    public static OverlayKeyOwner ForSession() => new(Bus.ConnectAsync);

    public bool Owned => _owned;

    /// <summary>
    /// The name was lost while owned (Sol round 4, S19): its connection dropped, or the bus said NameLost. Raised once per loss,
    /// on a thread-pool thread; the key's holder stops treating the key as its own.
    /// </summary>
    public event Action? Lost;

    /// <summary>
    /// Owns the name (true when owned already, checked against the bus, never a stale flag); false while another RHI owns it,
    /// or without a session bus. A dead connection is never reused: a later ask connects again.
    /// </summary>
    public async Task<bool> TryOwnAsync()
    {
        await _sync.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_owned && _connection is { } held && await OwnsNowAsync(held).ConfigureAwait(false)) return true;
            if (_owned) LoseCore(dropConnection: false); // gone from under it: noticed now
            if (_connection is null)
            {
                if (await connect().ConfigureAwait(false) is not { } fresh) return false;
                _connection = fresh;
                if (Watch) _ = fresh.DisconnectedAsync().ContinueWith(_ => OnLostAsync(fresh, dropConnection: true), TaskScheduler.Default);
                if (Watch) _nameLostWatch = await Bus.WatchAsync(fresh,
                    new MatchRule
                    {
                        Type = MessageType.Signal, Sender = Bus.DBusName, Path = "/org/freedesktop/DBus", Interface = Bus.DBusName,
                        Member = "NameLost", Arg0 = name,
                    },
                    (m, _) => m.GetBodyReader().ReadString(),
                    lostName => { if (lostName == name) _ = OnLostAsync(fresh, dropConnection: false); }).ConfigureAwait(false);
            }
            var connection = _connection;
            var reply = await connection.CallMethodAsync(Bus.Call(connection, Bus.DBusName, "/org/freedesktop/DBus", Bus.DBusName, "RequestName", "su",
                (ref MessageWriter w) =>
                {
                    w.WriteString(name);
                    w.WriteUInt32(DoNotQueue);
                }), (m, _) => m.GetBodyReader().ReadUInt32()).ConfigureAwait(false);
            return _owned = reply is PrimaryOwner or AlreadyOwner;
        }
        catch (Exception ex) when (ex is DBusExceptionBase or ObjectDisposedException or DBusConnectionException)
        {
            AppLog.Warn("overlay", "The overlay key's session name could not be asked for", ex);
            DropConnection();
            return false;
        }
        finally { _sync.Release(); }
    }

    /// <summary>
    /// Whether this RHI owns the name right now, asked of the bus (GetNameOwner equal to this connection's unique name), for
    /// work that must never act on another RHI's key (the start-up clean-up).
    /// </summary>
    public async Task<bool> ConfirmAsync()
    {
        await _sync.WaitAsync().ConfigureAwait(false);
        try { return _owned && _connection is { } c && await OwnsNowAsync(c).ConfigureAwait(false); }
        finally { _sync.Release(); }
    }

    private async Task<bool> OwnsNowAsync(DBusConnection connection)
        => connection.UniqueName is { } me && await Bus.OwnerOfAsync(connection, name).ConfigureAwait(false) == me;

    // The connection dropped or the bus took the name: ownership is gone (once), a dead connection goes.
    private async Task OnLostAsync(DBusConnection connection, bool dropConnection)
    {
        await _sync.WaitAsync().ConfigureAwait(false);
        bool was;
        try
        {
            if (!ReferenceEquals(connection, _connection)) return; // an earlier connection's late news
            was = _owned;
            LoseCore(dropConnection);
        }
        finally { _sync.Release(); }
        if (was)
        {
            AppLog.Warn("overlay", dropConnection ? "The overlay key's session bus connection dropped: the key is let go"
                : "The overlay key's session name was lost: the key is let go");
            Lost?.Invoke();
        }
    }

    private void LoseCore(bool dropConnection)
    {
        _owned = false;
        if (dropConnection) DropConnection();
    }

    private void DropConnection()
    {
        _nameLostWatch?.Dispose();
        _nameLostWatch = null;
        _connection?.Dispose();
        _connection = null;
    }

    /// <summary>Lets go of the name (the key let go): another RHI may take it.</summary>
    public async Task ReleaseAsync()
    {
        await _sync.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_owned || _connection is not { } connection) return;
            _owned = false;
            await connection.CallMethodAsync(Bus.Call(connection, Bus.DBusName, "/org/freedesktop/DBus", Bus.DBusName, "ReleaseName", "s",
                (ref MessageWriter w) => w.WriteString(name))).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DBusExceptionBase or ObjectDisposedException or DBusConnectionException)
        {
            AppLog.Warn("overlay", "The overlay key's session name could not be let go", ex);
            DropConnection();
        }
        finally { _sync.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await ReleaseAsync().ConfigureAwait(false);
        await _sync.WaitAsync().ConfigureAwait(false);
        try { DropConnection(); }
        finally { _sync.Release(); }
    }
}
