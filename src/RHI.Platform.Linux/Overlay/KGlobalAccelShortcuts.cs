using RHI.Core.Services;
using Tmds.DBus.Protocol;

namespace RHI.Platform.Linux.Overlay;

/// <summary>
/// w15/overlay (#315): the overlay key through KDE's KGlobalAccel, when the portal can't hold it (RHI's desktop file not
/// installed, so the portal has no app id for it). Checked against kglobalacceld 6.8.4: <c>setShortcut</c> does not refuse a
/// key another component holds (it only logs it), so RHI asks <c>isGlobalShortcutAvailable</c> first and takes nothing when
/// the answer is no. <c>setInactive</c> lets the key go; <c>globalShortcutPressed</c> on RHI's component is the press.
/// </summary>
public sealed class KGlobalAccelShortcuts : IShortcutBackend
{
    private const string Service = "org.kde.kglobalaccel";
    private const string Path = "/kglobalaccel";
    private const string Iface = "org.kde.KGlobalAccel";
    public const string Component = "rhi-linux";
    public const string Action = "rhi-overlay";
    private const uint SetPresent = 2, NoAutoloading = 4;

    private readonly string[] _actionId;
    private DBusConnection? _connection;
    private IDisposable? _pressed;
    private bool _acquired; // setShortcut was sent: KGlobalAccel may grab the key whether or not the press is subscribed

    /// <param name="componentName">The name the desktop's shortcut list shows for RHI.</param>
    /// <param name="actionName">The name it shows for the overlay key.</param>
    public KGlobalAccelShortcuts(string componentName, string actionName) => _actionId = [Component, Action, componentName, actionName];

    public ShortcutVia Via => ShortcutVia.KGlobalAccel;

    public event Action? Pressed;

    public async Task<bool> AvailableAsync(CancellationToken cancel)
    {
        var connection = await EnsureConnectedAsync().ConfigureAwait(false);
        return connection is not null && await Bus.HasNameAsync(connection, Service).ConfigureAwait(false);
    }

    public async Task<ShortcutResult> BindAsync(OverlayKey key, CancellationToken cancel)
    {
        var connection = await EnsureConnectedAsync().ConfigureAwait(false);
        if (connection is null) return ShortcutResult.Refused(ShortcutRefusal.NoDesktopSupport, Via);
        await ReleaseAsync().ConfigureAwait(false);
        var qt = key.QtKey();
        try
        {
            await Call(connection, "doRegister", "as", (ref MessageWriter w) => w.WriteArray(_actionId)).ConfigureAwait(false);
            if (await IsFreeAsync(connection, qt, Component).ConfigureAwait(false) == false)
            {
                AppLog.Warn("overlay", $"KGlobalAccel: {key.Display()} is held by another program; not taken");
                return ShortcutResult.Refused(ShortcutRefusal.Taken, Via);
            }
            // The owner is known once doRegister has started the service; presses from any other name are not KGlobalAccel's.
            var owner = await Bus.OwnerOfAsync(connection, Service).ConfigureAwait(false);
            if (owner is null) return ShortcutResult.Refused(ShortcutRefusal.Failed, Via);
            _acquired = true; // from here every failure lets the key go again
            var keys = await connection.CallMethodAsync(Message(connection, "setShortcut", "asaiu", (ref MessageWriter w) =>
            {
                w.WriteArray(_actionId);
                w.WriteArray(new[] { qt });
                w.WriteUInt32(SetPresent | NoAutoloading);
            }), (m, _) => m.GetBodyReader().ReadArrayOfInt32()).ConfigureAwait(false);
            if (!keys.Contains(qt))
            {
                await ReleaseAsync().ConfigureAwait(false);
                return ShortcutResult.Refused(ShortcutRefusal.Taken, Via);
            }
            var component = await connection.CallMethodAsync(Message(connection, "getComponent", "s", (ref MessageWriter w) => w.WriteString(Component)),
                (m, _) => m.GetBodyReader().ReadObjectPathAsString()).ConfigureAwait(false);
            _pressed = await Bus.WatchAsync(connection,
                new MatchRule
                {
                    Type = MessageType.Signal, Sender = owner, Interface = "org.kde.kglobalaccel.Component",
                    Member = "globalShortcutPressed", Path = component,
                },
                (m, _) =>
                {
                    var r = m.GetBodyReader();
                    return (Component: r.ReadString(), Action: r.ReadString());
                },
                signal => { if (signal.Component == Component && signal.Action == Action) Pressed?.Invoke(); }).ConfigureAwait(false);
            AppLog.Warn("overlay", "Overlay key held through KGlobalAccel: " + key.Display());
            return new ShortcutResult(true, ShortcutRefusal.None, Via, key.Display());
        }
        catch (DBusExceptionBase ex)
        {
            AppLog.Warn("overlay", "KGlobalAccel refused the overlay key", ex);
            await ReleaseAsync().ConfigureAwait(false); // a half-made bind (key grabbed, press not heard) never stays
            return ShortcutResult.Refused(ShortcutRefusal.Failed, Via);
        }
        catch
        {
            await ReleaseAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task ReleaseAsync()
    {
        _pressed?.Dispose();
        _pressed = null;
        if (!_acquired || _connection is not { } connection) return;
        _acquired = false;
        await SetInactiveAsync(connection, _actionId).ConfigureAwait(false);
    }

    /// <summary>
    /// Lets go of a key an RHI that crashed or was killed left grabbed (KGlobalAccel keeps a dead client's key: proved in the
    /// nested session, S3). Run at start, before the first bind, only while no RHI in the desktop session holds the key
    /// (<see cref="OverlayHotkeyService.CleanUpLeftoverAsync"/>, S12); does not start KGlobalAccel.
    /// </summary>
    public static async Task ReleaseLeftoverAsync(string componentName, string actionName)
    {
        try
        {
            using var connection = await Bus.ConnectAsync().ConfigureAwait(false);
            if (connection is null || !(await connection.ListServicesAsync().ConfigureAwait(false)).Contains(Service)) return;
            // Only a component that still holds a key (an RHI that never let go): nothing to do, or to log, otherwise
            string path;
            try
            {
                path = await connection.CallMethodAsync(Message(connection, "getComponent", "s", (ref MessageWriter w) => w.WriteString(Component)),
                    (m, _) => m.GetBodyReader().ReadObjectPathAsString()).ConfigureAwait(false);
            }
            catch (DBusExceptionBase) { return; } // never registered with this KGlobalAccel
            var active = await connection.CallMethodAsync(Bus.Call(connection, Service, path, "org.kde.kglobalaccel.Component", "isActive"),
                (m, _) => m.GetBodyReader().ReadBool()).ConfigureAwait(false);
            if (!active) return;
            await SetInactiveAsync(connection, [Component, Action, componentName, actionName]).ConfigureAwait(false);
            AppLog.Warn("overlay", "Let go of the overlay key an RHI that closed unexpectedly left held");
        }
        catch (DBusExceptionBase ex) { AppLog.Warn("overlay", "Could not check KGlobalAccel for a leftover overlay key", ex); }
    }

    private static async Task SetInactiveAsync(DBusConnection connection, string[] actionId)
    {
        try { await Call(connection, "setInactive", "as", (ref MessageWriter w) => w.WriteArray(actionId)).ConfigureAwait(false); }
        catch (DBusExceptionBase ex) { AppLog.Warn("overlay", "KGlobalAccel did not let the overlay key go", ex); }
    }
    public async ValueTask DisposeAsync()
    {
        await ReleaseAsync().ConfigureAwait(false);
        _connection?.Dispose();
        _connection = null;
    }

    private async Task<DBusConnection?> EnsureConnectedAsync() => _connection ??= await Bus.ConnectAsync().ConfigureAwait(false);

    /// <summary>
    /// Whether no other component holds <paramref name="qtKey"/> (kglobalacceld's isGlobalShortcutAvailable: the component's
    /// own keys don't count); null when KGlobalAccel isn't on the bus.
    /// </summary>
    internal static async Task<bool?> IsFreeAsync(DBusConnection connection, int qtKey, string component)
    {
        if (!await Bus.HasNameAsync(connection, Service).ConfigureAwait(false)) return null;
        var available = await connection.CallMethodAsync(Message(connection, "isGlobalShortcutAvailable", "is", (ref MessageWriter w) =>
        {
            w.WriteInt32(qtKey);
            w.WriteString(component);
        }), (m, _) => m.GetBodyReader().ReadBool()).ConfigureAwait(false);
        if (available) return true;
        // kglobalacceld 6.8.4 (Component::isShortcutAvailable) also counts the asking component's own actions, so a key RHI's
        // own overlay action already holds (bound before, then let go for passthrough) reads as taken: who holds it decides.
        var holder = await connection.CallMethodAsync(Message(connection, "action", "i", (ref MessageWriter w) => w.WriteInt32(qtKey)),
            (m, _) => m.GetBodyReader().ReadArrayOfString()).ConfigureAwait(false);
        return IsOwn(holder, component);
    }

    /// <summary>Whether KGlobalAccel's holder of a key (its action id: component, action, …) is RHI's own overlay action.</summary>
    internal static bool IsOwn(IReadOnlyList<string> holder, string component)
        => holder.Count >= 2 && holder[0] == component && holder[1] == Action;

    /// <summary>The keys KGlobalAccel has for <paramref name="component"/>'s <paramref name="action"/> (each as Qt's first key code).</summary>
    internal static Task<List<int>> KeysAsync(DBusConnection connection, string component, string action)
        => connection.CallMethodAsync(Message(connection, "shortcutKeys", "as", (ref MessageWriter w) => w.WriteArray(new[] { component, action })),
            (m, _) =>
            {
                var r = m.GetBodyReader();
                var keys = new List<int>();
                var end = r.ReadArrayStart(DBusType.Struct);
                while (r.HasNext(end))
                {
                    r.AlignStruct();
                    var sequence = r.ReadArrayOfInt32();
                    if (sequence.Length > 0 && sequence[0] != 0) keys.Add(sequence[0]);
                }
                return keys;
            });

    private static MessageBuffer Message(DBusConnection connection, string member, string signature, Bus.WriteBody body)
        => Bus.Call(connection, Service, Path, Iface, member, signature, body);

    private static Task Call(DBusConnection connection, string member, string signature, Bus.WriteBody body)
        => connection.CallMethodAsync(Message(connection, member, signature, body));
}
