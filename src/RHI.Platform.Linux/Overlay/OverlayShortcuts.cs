using RHI.Core.Services;
using Tmds.DBus.Protocol;

namespace RHI.Platform.Linux.Overlay;

/// <summary>Why the overlay key is not held.</summary>
public enum ShortcutRefusal
{
    None,
    /// <summary>Another program holds the key (KGlobalAccel says so, or the desktop bound no key).</summary>
    Taken,
    /// <summary>The desktop asked and the user said no (the GlobalShortcuts portal's dialog).</summary>
    Declined,
    /// <summary>The key can't be handed to the desktop (not a key RHI knows, or without Ctrl / Alt).</summary>
    NotAKey,
    /// <summary>Neither the GlobalShortcuts portal nor KGlobalAccel is there (gamescope, an X11 session without them, GNOME before 48).</summary>
    NoDesktopSupport,
    /// <summary>The desktop's service answered with an error.</summary>
    Failed,
}

/// <summary>Which desktop service holds (or refused) the overlay key (fix round 1, C17).</summary>
public enum ShortcutVia
{
    /// <summary>None was asked (not a key the desktop takes, or no service there).</summary>
    None,
    /// <summary>The GlobalShortcuts portal (org.freedesktop.portal.GlobalShortcuts).</summary>
    Portal,
    /// <summary>KDE's KGlobalAccel (org.kde.kglobalaccel), when the portal can't hold it.</summary>
    KGlobalAccel,
}

/// <summary>What binding the key gave: held or not, why not, how, and the key the desktop shows (it may differ from RHI's).</summary>
public sealed record ShortcutResult(bool Held, ShortcutRefusal Refusal, ShortcutVia Via, string? DesktopKey = null)
{
    public static ShortcutResult Refused(ShortcutRefusal why, ShortcutVia via) => new(false, why, via);
}

/// <summary>One way to hold a desktop-wide key: the GlobalShortcuts portal or KGlobalAccel.</summary>
public interface IShortcutBackend : IAsyncDisposable
{
    /// <summary>Which service this is (the log, the Settings status).</summary>
    ShortcutVia Via { get; }

    /// <summary>Whether the service is on the session bus at all.</summary>
    Task<bool> AvailableAsync(CancellationToken cancel);

    /// <summary>Takes <paramref name="key"/> (replacing what this backend held). Never takes a key another program holds.</summary>
    Task<ShortcutResult> BindAsync(OverlayKey key, CancellationToken cancel);

    /// <summary>Lets go of the key (the overlay off, or a game with the overlay off in front).</summary>
    Task ReleaseAsync();

    /// <summary>The key was pressed (raised on a thread-pool thread).</summary>
    event Action? Pressed;
}

/// <summary>Small helpers over Tmds.DBus.Protocol for the two backends.</summary>
internal static class Bus
{
    public const string DBusName = "org.freedesktop.DBus";

    /// <summary>A private session bus connection (the portal ties an app id and a session to the connection).</summary>
    public static async Task<DBusConnection?> ConnectAsync()
    {
        var address = DBusAddress.Session;
        if (string.IsNullOrEmpty(address)) return null;
        var connection = new DBusConnection(address);
        try
        {
            await connection.ConnectAsync().ConfigureAwait(false);
            return connection;
        }
        catch (Exception ex) when (ex is DBusConnectFailedException or DBusConnectionException or IOException or System.Net.Sockets.SocketException)
        {
            AppLog.Warn("overlay", "Could not connect to the session bus", ex);
            connection.Dispose();
            return null;
        }
    }

    /// <summary>Whether a name is on the bus now or can be started by it (D-Bus activation).</summary>
    public static async Task<bool> HasNameAsync(DBusConnection connection, string name)
    {
        try
        {
            var running = await connection.ListServicesAsync().ConfigureAwait(false);
            if (running.Contains(name)) return true;
            var activatable = await connection.ListActivatableServicesAsync().ConfigureAwait(false);
            return activatable.Contains(name);
        }
        catch (DBusExceptionBase ex)
        {
            AppLog.Warn("overlay", "Could not list the session bus names", ex);
            return false;
        }
    }

    /// <summary>The unique bus name owning <paramref name="name"/> now (fix round 1, C10: signals are only taken from it), or null.</summary>
    public static async Task<string?> OwnerOfAsync(DBusConnection connection, string name)
    {
        try
        {
            return await connection.CallMethodAsync(Call(connection, DBusName, "/org/freedesktop/DBus", DBusName, "GetNameOwner", "s",
                (ref MessageWriter w) => w.WriteString(name)), (m, _) => m.GetBodyReader().ReadString()).ConfigureAwait(false);
        }
        catch (DBusExceptionBase) { return null; } // not on the bus (not started yet)
    }

    /// <summary>Calls <paramref name="onValue"/> for each matching signal (thread-pool thread; errors and the end are ignored).</summary>
    public static ValueTask<IDisposable> WatchAsync<T>(DBusConnection connection, MatchRule rule, MessageValueReader<T> reader, Action<T> onValue)
        => connection.AddMatchAsync(rule, reader, (Notification<T> n) => { if (n.HasValue) onValue(n.Value); }, false, ObserverFlags.None, null);

    /// <summary>Writes a message's arguments (MessageWriter is a struct: by ref, or the writes go to a copy).</summary>
    public delegate void WriteBody(ref MessageWriter writer);

    /// <summary>A method call built in one go (a MessageWriter can't be kept across an await).</summary>
    public static MessageBuffer Call(DBusConnection connection, string destination, string path, string iface, string member,
        string? signature = null, WriteBody? body = null)
    {
        var writer = connection.GetMessageWriter();
        try
        {
            writer.WriteMethodCallHeader(destination, path, iface, member, signature);
            body?.Invoke(ref writer);
            return writer.CreateMessage();
        }
        finally { writer.Dispose(); }
    }

    public static string? ReadVariantString(VariantValue v) => v.Type switch
    {
        VariantValueType.String => v.GetString(),
        VariantValueType.ObjectPath => v.GetObjectPathAsString(),
        VariantValueType.Variant => ReadVariantString(v.GetVariantValue()),
        _ => null,
    };
}
