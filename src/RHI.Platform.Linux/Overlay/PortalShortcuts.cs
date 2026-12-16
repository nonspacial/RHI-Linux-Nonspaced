using RHI.Core.Services;
using Tmds.DBus.Protocol;

namespace RHI.Platform.Linux.Overlay;

/// <summary>
/// w15/overlay (#315): the overlay key through the XDG desktop portal's GlobalShortcuts (Plasma 6, GNOME 48 and later).
/// Checked against xdg-desktop-portal 1.22.1 and xdg-desktop-portal-kde 6.8.4 (UPSTREAM.md, lane overlay):
/// <list type="bullet">
/// <item>The portal refuses a session without an app id. RHI, a host app, registers its desktop file's id first on its own
/// connection (<c>org.freedesktop.host.portal.Registry.Register</c>, which must come before any other portal call there and
/// needs that desktop file installed); a launch the desktop already tagged (its systemd scope) has the id anyway.</item>
/// <item>BindShortcuts asks for "rhi-overlay" with RHI's key as the preferred trigger. Plasma shows its own dialog the first
/// time (the user confirms or picks another key; a key another program holds is marked there). The answer says the key
/// the desktop gave (<c>trigger_description</c>); none means nothing was bound. Later binds keep the key the desktop
/// stored, so after the first time the key is the desktop's to change (ConfigureShortcuts, portal version 2).</item>
/// <item>Activated(session, id, timestamp) is the press. Closing the session lets go of the key.</item>
/// </list>
/// </summary>
public sealed class PortalShortcuts : IShortcutBackend
{
    private const string Portal = "org.freedesktop.portal.Desktop";
    private const string PortalPath = "/org/freedesktop/portal/desktop";
    private const string Iface = "org.freedesktop.portal.GlobalShortcuts";
    public const string ShortcutId = "rhi-overlay";

    private readonly string _appId;
    private readonly string _description;
    private DBusConnection? _connection;
    private bool _registered;
    private string? _session;
    private string? _pendingSession; // a session asked for whose answer hasn't come: closed by its path when cancelled
    private IDisposable? _activated;
    private int _tokens;

    /// <param name="appId">RHI's desktop file id, without ".desktop".</param>
    /// <param name="description">What the desktop's shortcut list shows.</param>
    public PortalShortcuts(string appId, string description)
    {
        _appId = appId;
        _description = description;
    }

    public ShortcutVia Via => ShortcutVia.Portal;

    /// <summary>The portal's GlobalShortcuts version (0 when it is not there).</summary>
    public uint Version { get; private set; }

    public event Action? Pressed;

    public async Task<bool> AvailableAsync(CancellationToken cancel)
    {
        var connection = await EnsureConnectedAsync().ConfigureAwait(false);
        if (connection is null || !await Bus.HasNameAsync(connection, Portal).ConfigureAwait(false)) return false;
        await RegisterAppIdAsync(connection).ConfigureAwait(false);
        try
        {
            Version = await connection.CallMethodAsync(GetVersion(connection), (m, _) =>
            {
                var r = m.GetBodyReader();
                var v = r.ReadVariantValue();
                return v.Type == VariantValueType.UInt32 ? v.GetUInt32() : 0u;
            }).ConfigureAwait(false);
        }
        catch (DBusExceptionBase ex)
        {
            AppLog.Warn("overlay", "The desktop portal has no GlobalShortcuts", ex);
            Version = 0;
        }
        return Version > 0;
    }

    public async Task<ShortcutResult> BindAsync(OverlayKey key, CancellationToken cancel)
    {
        var connection = await EnsureConnectedAsync().ConfigureAwait(false);
        if (connection is null) return ShortcutResult.Refused(ShortcutRefusal.NoDesktopSupport, Via);
        await ReleaseAsync().ConfigureAwait(false);
        await RegisterAppIdAsync(connection).ConfigureAwait(false);
        try
        {
            // Checked on Plasma 6.8.4: the portal's dialog marks a key KWin or another program holds but still lets OK bind it,
            // and KGlobalAccel then keeps the other program's binding (RHI's never fires). So RHI asks KGlobalAccel itself,
            // before the dialog, and never offers a key another program holds.
            if (await KGlobalAccelShortcuts.IsFreeAsync(connection, key.QtKey(), _appId).ConfigureAwait(false) == false)
            {
                AppLog.Warn("overlay", $"{key.Display()} is held by another program: not offered to the portal");
                return ShortcutResult.Refused(ShortcutRefusal.Taken, Via);
            }
            // Signals count only from the portal itself (fix round 1, C10)
            var portal = await Bus.OwnerOfAsync(connection, Portal).ConfigureAwait(false);
            if (portal is null) return ShortcutResult.Refused(ShortcutRefusal.Failed, Via);
            // CreateSession -> its Request's Response carries session_handle. Until it answers, the session's path is the one
            // its token gives (closed too when the bind is cancelled, S4).
            var sessionToken = "rhi_overlay_" + Environment.ProcessId + "_" + Interlocked.Increment(ref _tokens);
            _pendingSession = $"{PortalPath}/session/{SenderPart(connection)}/{sessionToken}";
            var (code, results) = await RequestAsync(connection, portal, NextToken(), token => CreateSession(connection, token, sessionToken), cancel).ConfigureAwait(false);
            if (code != 0 || !results.TryGetValue("session_handle", out var handle) || Bus.ReadVariantString(handle) is not { } session)
            {
                AppLog.Warn("overlay", $"The portal did not open a shortcuts session (response {code})");
                return ShortcutResult.Refused(ShortcutRefusal.Failed, Via);
            }
            _session = session;
            _pendingSession = null;
            _activated = await Bus.WatchAsync(connection,
                new MatchRule { Type = MessageType.Signal, Sender = portal, Interface = Iface, Member = "Activated", Path = PortalPath },
                (m, _) =>
                {
                    var r = m.GetBodyReader();
                    return (Session: r.ReadObjectPathAsString(), Id: r.ReadString());
                },
                signal => { if (signal.Session == _session && signal.Id == ShortcutId) Pressed?.Invoke(); }).ConfigureAwait(false);

            (code, results) = await RequestAsync(connection, portal, NextToken(), token => BindShortcuts(connection, session, token, key), cancel).ConfigureAwait(false);
            if (code == 1) return await Fail(ShortcutRefusal.Declined, "the desktop's dialog was declined").ConfigureAwait(false);
            if (code != 0) return await Fail(ShortcutRefusal.Failed, $"BindShortcuts answered {code}").ConfigureAwait(false);
            var trigger = TriggerOf(results);
            if (string.IsNullOrWhiteSpace(trigger))
                return await Fail(ShortcutRefusal.Declined, "the desktop has no key for it (declined or cleared)").ConfigureAwait(false);
            // The key the dialog left (the user may have picked another): one another program holds would never fire.
            if (await Bus.HasNameAsync(connection, "org.kde.kglobalaccel").ConfigureAwait(false))
                foreach (var bound in await KGlobalAccelShortcuts.KeysAsync(connection, _appId, ShortcutId).ConfigureAwait(false))
                    if (await KGlobalAccelShortcuts.IsFreeAsync(connection, bound, _appId).ConfigureAwait(false) == false)
                        return await Fail(ShortcutRefusal.Taken, $"the desktop bound {trigger}, which another program holds").ConfigureAwait(false);
            AppLog.Warn("overlay", $"Overlay key held through the portal (version {Version}): {trigger}");
            return new ShortcutResult(true, ShortcutRefusal.None, Via, trigger);
        }
        catch (DBusExceptionBase ex)
        {
            AppLog.Warn("overlay", "The GlobalShortcuts portal refused the overlay key", ex);
            await ReleaseAsync().ConfigureAwait(false);
            return ShortcutResult.Refused(ShortcutRefusal.Failed, Via);
        }
        catch (OperationCanceledException)
        {
            // Fix round 1, S4: the overlay turned off (or another key asked for) while the portal's dialog was open: the
            // Request was closed (RequestAsync) and the session, made or still being made, is closed here. Nothing is bound.
            AppLog.Warn("overlay", "Overlay key binding cancelled: the portal's request and session are closed");
            await ReleaseAsync().ConfigureAwait(false);
            return ShortcutResult.Refused(ShortcutRefusal.Failed, Via);
        }

        async Task<ShortcutResult> Fail(ShortcutRefusal why, string log)
        {
            AppLog.Warn("overlay", "Overlay key not held through the portal: " + log);
            await ReleaseAsync().ConfigureAwait(false);
            return ShortcutResult.Refused(why, Via);
        }
    }

    /// <summary>Portal version 2: opens the desktop's own shortcut settings for RHI (where its key is changed).</summary>
    public async Task<bool> ConfigureAsync()
    {
        if (_connection is not { } connection || Version < 2) return false;
        try
        {
            // After a refusal the session is closed: one is opened for the desktop's settings (it shows RHI's shortcuts).
            if (_session is not { } session)
            {
                var (code, results) = await RequestAsync(connection, await Bus.OwnerOfAsync(connection, Portal).ConfigureAwait(false) ?? "", NextToken(),
                    token => CreateSession(connection, token, "rhi_overlay_" + Environment.ProcessId + "_" + Interlocked.Increment(ref _tokens)), default).ConfigureAwait(false);
                if (code != 0 || !results.TryGetValue("session_handle", out var handle) || Bus.ReadVariantString(handle) is not { } opened) return false;
                session = _session = opened;
            }
            await connection.CallMethodAsync(Bus.Call(connection, Portal, PortalPath, Iface, "ConfigureShortcuts", "osa{sv}", (ref MessageWriter w) =>
            {
                w.WriteObjectPath(session);
                w.WriteString("");
                w.WriteDictionary(new Dictionary<string, VariantValue>());
            })).ConfigureAwait(false);
            return true;
        }
        catch (DBusExceptionBase ex)
        {
            AppLog.Warn("overlay", "Could not open the desktop's shortcut settings", ex);
            return false;
        }
    }

    public async Task ReleaseAsync()
    {
        _activated?.Dispose();
        _activated = null;
        if (_pendingSession is { } pending && _connection is { } pendingConnection)
        {
            _pendingSession = null;
            await CloseObject(pendingConnection, pending, "org.freedesktop.portal.Session").ConfigureAwait(false);
        }
        if (_session is { } session && _connection is { } connection)
        {
            _session = null;
            try
            {
                await connection.CallMethodAsync(Bus.Call(connection, Portal, session, "org.freedesktop.portal.Session", "Close")).ConfigureAwait(false);
            }
            catch (DBusExceptionBase ex) { AppLog.Warn("overlay", "Could not close the shortcuts session", ex); }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await ReleaseAsync().ConfigureAwait(false);
        _connection?.Dispose();
        _connection = null;
    }

    private async Task<DBusConnection?> EnsureConnectedAsync() => _connection ??= await Bus.ConnectAsync().ConfigureAwait(false);

    /// <summary>Registers RHI's app id once, before any other portal call on this connection. A refusal is logged only.</summary>
    private async Task RegisterAppIdAsync(DBusConnection connection)
    {
        if (_registered) return;
        _registered = true;
        try
        {
            await connection.CallMethodAsync(Bus.Call(connection, Portal, PortalPath, "org.freedesktop.host.portal.Registry", "Register", "sa{sv}", (ref MessageWriter w) =>
            {
                w.WriteString(_appId);
                w.WriteDictionary(new Dictionary<string, VariantValue>());
            })).ConfigureAwait(false);
            AppLog.Warn("overlay", $"Registered with the desktop portal as '{_appId}'");
        }
        catch (DBusExceptionBase ex)
        {
            // An older portal (no Registry), RHI's desktop file not installed, or the scope already gave an id.
            AppLog.Warn("overlay", $"The desktop portal did not register '{_appId}' (its desktop file may not be installed)", ex);
        }
    }

    private string NextToken() => "rhi" + Environment.ProcessId + "_" + Interlocked.Increment(ref _tokens);

    /// <summary>
    /// A portal call answered through a Request object: subscribes to the Response on the path the token gives (before the
    /// call, so it can't be missed), calls, then waits for it.
    /// </summary>
    private static async Task<(uint Code, Dictionary<string, VariantValue> Results)> RequestAsync(DBusConnection connection, string portal, string token,
        Func<string, MessageBuffer> call, CancellationToken cancel)
    {
        var path = $"{PortalPath}/request/{SenderPart(connection)}/{token}";
        var done = new TaskCompletionSource<(uint, Dictionary<string, VariantValue>)>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watch = await Bus.WatchAsync(connection,
            new MatchRule { Type = MessageType.Signal, Sender = portal, Interface = "org.freedesktop.portal.Request", Member = "Response", Path = path },
            (m, _) =>
            {
                var r = m.GetBodyReader();
                return (r.ReadUInt32(), r.ReadDictionaryOfStringToVariantValue());
            },
            response => done.TrySetResult(response)).ConfigureAwait(false);
        await connection.CallMethodAsync(call(token)).ConfigureAwait(false);
        // The user may sit on the desktop's dialog: no time limit but RHI's own (the caller's cancel).
        using var registration = cancel.Register(() => done.TrySetCanceled(cancel));
        try { return await done.Task.ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            // S4: the portal's dialog goes away with its Request
            await CloseObject(connection, path, "org.freedesktop.portal.Request").ConfigureAwait(false);
            throw;
        }
    }

    private static string SenderPart(DBusConnection connection) => (connection.UniqueName ?? "").TrimStart(':').Replace('.', '_');

    private static async Task CloseObject(DBusConnection connection, string path, string iface)
    {
        try { await connection.CallMethodAsync(Bus.Call(connection, Portal, path, iface, "Close")).ConfigureAwait(false); }
        catch (DBusExceptionBase) { } // already gone (answered, or never made)
    }

    private static MessageBuffer GetVersion(DBusConnection connection)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(Portal, PortalPath, "org.freedesktop.DBus.Properties", "Get", "ss");
        writer.WriteString(Iface);
        writer.WriteString("version");
        return writer.CreateMessage();
    }

    private static MessageBuffer CreateSession(DBusConnection connection, string token, string sessionToken)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(Portal, PortalPath, Iface, "CreateSession", "a{sv}");
        writer.WriteDictionary(new Dictionary<string, VariantValue>
        {
            ["handle_token"] = token,
            ["session_handle_token"] = sessionToken,
        });
        return writer.CreateMessage();
    }

    private MessageBuffer BindShortcuts(DBusConnection connection, string session, string token, OverlayKey key)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(Portal, PortalPath, Iface, "BindShortcuts", "oa(sa{sv})sa{sv}");
        writer.WriteObjectPath(session);
        var shortcuts = writer.WriteArrayStart(DBusType.Struct);
        writer.WriteStructureStart();
        writer.WriteString(ShortcutId);
        writer.WriteDictionary(new Dictionary<string, VariantValue>
        {
            ["description"] = _description,
            ["preferred_trigger"] = key.XdgTrigger(),
        });
        writer.WriteArrayEnd(shortcuts);
        writer.WriteString(""); // no parent window: RHI may be in the tray
        writer.WriteDictionary(new Dictionary<string, VariantValue> { ["handle_token"] = token });
        return writer.CreateMessage();
    }

    /// <summary>The key the desktop gave "rhi-overlay", from BindShortcuts' <c>shortcuts</c> a(sa{sv}).</summary>
    internal static string? TriggerOf(Dictionary<string, VariantValue> results)
    {
        if (!results.TryGetValue("shortcuts", out var list)) return null;
        if (list.Type == VariantValueType.Variant) list = list.GetVariantValue();
        if (list.Type != VariantValueType.Array) return null;
        for (var i = 0; i < list.Count; i++)
        {
            var item = list.GetItem(i);
            if (item.Type != VariantValueType.Struct || item.Count < 2 || Bus.ReadVariantString(item.GetItem(0)) != ShortcutId) continue;
            var info = item.GetItem(1);
            for (var j = 0; j < info.Count; j++)
            {
                var entry = info.GetDictionaryEntry(j);
                if (Bus.ReadVariantString(entry.Key) == "trigger_description") return Bus.ReadVariantString(entry.Value);
            }
        }
        return null;
    }
}
