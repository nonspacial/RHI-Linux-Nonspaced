using RHI.Core.Services;
using Tmds.DBus.Protocol;

namespace RHI.Platform.Linux.Overlay;

/// <summary>
/// w15/overlay (#403, upstream <c>OverlayNative.Battery</c>: GetSystemPowerStatus): the battery for the overlay's Battery
/// tile, from UPower's display device on the system bus (<c>/org/freedesktop/UPower/devices/DisplayDevice</c>: the combined
/// battery UPower shows in the desktop's tray). Null when there is no battery (a desktop PC: IsPresent false, or not a
/// battery) or no UPower, so the tile isn't shown, as upstream.
/// </summary>
public static class UPowerBattery
{
    private const uint TypeBattery = 2, StateCharging = 1;

    /// <summary>The percent (0–100) and whether it is charging, from UPower's properties; null without a battery.</summary>
    public static (int Percent, bool Charging)? From(IReadOnlyDictionary<string, VariantValue> properties)
    {
        bool present = properties.TryGetValue("IsPresent", out var p) && p.Type == VariantValueType.Bool && p.GetBool();
        uint type = properties.TryGetValue("Type", out var t) && t.Type == VariantValueType.UInt32 ? t.GetUInt32() : 0;
        if (!present || type != TypeBattery || !properties.TryGetValue("Percentage", out var pct) || pct.Type != VariantValueType.Double) return null;
        var percent = (int)Math.Round(Math.Clamp(pct.GetDouble(), 0, 100));
        bool charging = properties.TryGetValue("State", out var s) && s.Type == VariantValueType.UInt32 && s.GetUInt32() == StateCharging;
        return (percent, charging);
    }

    /// <summary>Reads UPower now (a second at most).</summary>
    public static async Task<(int Percent, bool Charging)?> ReadAsync()
    {
        var address = DBusAddress.System;
        if (string.IsNullOrEmpty(address)) return null;
        using var connection = new DBusConnection(address);
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await connection.ConnectAsync().AsTask().WaitAsync(cancel.Token).ConfigureAwait(false);
            var properties = await connection.CallMethodAsync(Bus.Call(connection, "org.freedesktop.UPower", "/org/freedesktop/UPower/devices/DisplayDevice",
                "org.freedesktop.DBus.Properties", "GetAll", "s", (ref MessageWriter w) => w.WriteString("org.freedesktop.UPower.Device")),
                (m, _) => m.GetBodyReader().ReadDictionaryOfStringToVariantValue()).WaitAsync(cancel.Token).ConfigureAwait(false);
            return From(properties);
        }
        catch (Exception ex) when (ex is DBusExceptionBase or OperationCanceledException or TimeoutException or IOException or System.Net.Sockets.SocketException)
        {
            AppLog.Warn("overlay", "UPower not read (no battery tile)", ex);
            return null;
        }
    }
}
