using System.Runtime.InteropServices;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Overlay;

/// <summary>What the X server says is in front.</summary>
public enum FrontKind
{
    /// <summary>No X display (a Wayland-only session) or it could not be read: the compositor doesn't say.</summary>
    Unknown,
    /// <summary>An X11 window (XWayland: every Proton game) is active; <see cref="FrontWindow.Pid"/> is its process.</summary>
    Window,
    /// <summary>No X11 window is active: on KWin's XWayland a Wayland window (or nothing) is in front.</summary>
    None,
}

/// <summary>The window in front and its process (from <c>_NET_WM_PID</c>, else the X server's X-Resource record; 0 when neither says).</summary>
public readonly record struct FrontWindow(FrontKind Kind, nint Window, int Pid);

/// <summary>
/// w15/overlay (#315): the X11 calls the overlay needs, on a connection of its own (libX11):
/// <list type="bullet">
/// <item>the window in front, EWMH's <c>_NET_ACTIVE_WINDOW</c> on the root window, and its process (<c>_NET_WM_PID</c>, which
/// Wine sets to the game's Linux process): upstream's foreground window (GetForegroundWindow) for the game in front and for
/// passthrough. Proton games are XWayland windows, so this sees them on KDE Plasma's Wayland session too;</item>
/// <item>gamescope's <c>GAMESCOPE_EXTERNAL_OVERLAY</c> on the overlay's window, so gamescope draws it over the game (as it
/// draws MangoApp).</item>
/// </list>
/// Nothing here throws: without libX11 or a display every call answers "unknown".
/// </summary>
public static class X11Windows
{
    private const string Lib = "libX11.so.6";

    [DllImport(Lib)] private static extern nint XOpenDisplay(string? name);
    [DllImport(Lib)] private static extern int XCloseDisplay(nint display);
    [DllImport(Lib)] private static extern nint XDefaultRootWindow(nint display);
    [DllImport(Lib)] private static extern nint XInternAtom(nint display, string name, bool onlyIfExists);
    [DllImport(Lib)] private static extern int XFree(nint data);
    [DllImport(Lib)] private static extern int XSync(nint display, bool discard);
    [DllImport(Lib)]
    private static extern int XGetWindowProperty(nint display, nint window, nint property, nint offset, nint length, bool delete,
        nint reqType, out nint actualType, out int actualFormat, out nint items, out nint bytesAfter, out nint prop);
    [DllImport(Lib)]
    private static extern int XChangeProperty(nint display, nint window, nint property, nint type, int format, int mode, ref uint data, int elements);
    [DllImport(Lib)] private static extern nint XSetErrorHandler(nint handler);
    [DllImport(Lib)]
    private static extern int XGetGeometry(nint display, nint drawable, out nint root, out int x, out int y, out uint width, out uint height,
        out uint border, out uint depth);
    [DllImport(Lib)]
    private static extern bool XTranslateCoordinates(nint display, nint src, nint dest, int srcX, int srcY, out int destX, out int destY, out nint child);

    // X-Resource 1.2 (Xwayland and Xorg): the process of the client that made a window, from the server's own record.
    [StructLayout(LayoutKind.Sequential)] private struct XResClientIdSpec { public nint Client; public uint Mask; }
    [DllImport("libXRes.so.1")] private static extern int XResQueryClientIds(nint display, long numSpecs, ref XResClientIdSpec specs, out long numIds, out nint ids);
    [DllImport("libXRes.so.1")] private static extern int XResGetClientPid(nint value);
    [DllImport("libXRes.so.1")] private static extern void XResClientIdsDestroy(long numIds, nint ids);
    private const uint XRES_CLIENT_ID_PID_MASK = 2;

    private const int XA_CARDINAL = 6, XA_WINDOW = 33, PropModeReplace = 0;

    private static readonly object Gate = new();
    private static nint _display;
    private static bool _tried;
    private static XErrorHandler? _handler; // kept alive: a bad window id must not end RHI

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int XErrorHandler(nint display, nint error);

    private static nint Display()
    {
        if (_display != 0 || _tried) return _display;
        _tried = true;
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) return 0;
        try
        {
            _handler ??= (_, _) => 0;
            _display = XOpenDisplay(null);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            AppLog.Warn("overlay", "libX11 is not available: the window in front can't be read", ex);
        }
        return _display;
    }

    /// <summary>
    /// Runs <paramref name="call"/> with an X error handler that ignores errors (a window gone between two reads), then puts
    /// back the handler that was there (Avalonia's: Xlib has one per process, and its default one ends the process).
    /// </summary>
    private static T Quiet<T>(Func<T> call)
    {
        var previous = XSetErrorHandler(Marshal.GetFunctionPointerForDelegate(_handler!));
        try { return call(); }
        finally { XSetErrorHandler(previous); }
    }

    /// <summary>The window in front now.</summary>
    public static FrontWindow Front()
    {
        lock (Gate)
        {
            if (Display() == 0) return new FrontWindow(FrontKind.Unknown, 0, 0);
            return Quiet(FrontCore);
        }
    }

    private static FrontWindow FrontCore()
    {
        {
            var display = Display();
            if (display == 0) return new FrontWindow(FrontKind.Unknown, 0, 0);
            var root = XDefaultRootWindow(display);
            if (ReadOne(display, root, "_NET_ACTIVE_WINDOW", XA_WINDOW) is not { } window) return new FrontWindow(FrontKind.Unknown, 0, 0);
            if (window == 0) return new FrontWindow(FrontKind.None, 0, 0);
            var wmPid = ReadOne(display, window, "_NET_WM_PID", XA_CARDINAL);
            // Council r1 (seen in the nested KWin): with a Wayland window in front, KWin points _NET_ACTIVE_WINDOW at a window
            // of its own (no _NET_WM_PID, no WM_CLASS), not at none. That is no X11 window in front: the compositor says.
            if (wmPid is null && !HasProperty(display, window, "WM_CLASS")) return new FrontWindow(FrontKind.None, 0, 0);
            var pid = wmPid is { } p ? (int)p : ClientPid(display, window);
            return new FrontWindow(FrontKind.Window, window, pid);
        }
    }

    /// <summary>Where <paramref name="window"/> is on the X screen (x, y, width, height), or null (gone, or no display).</summary>
    public static (int X, int Y, int Width, int Height)? Bounds(nint window)
    {
        lock (Gate)
        {
            var display = Display();
            if (display == 0 || window == 0) return null;
            return Quiet<(int, int, int, int)?>(() =>
            {
                if (XGetGeometry(display, window, out var root, out _, out _, out var w, out var h, out _, out _) == 0) return null;
                if (!XTranslateCoordinates(display, window, root, 0, 0, out var x, out var y, out _)) return null;
                return (x, y, (int)w, (int)h);
            });
        }
    }

    /// <summary>Marks <paramref name="window"/> as a gamescope external overlay (drawn over the focused game).</summary>
    public static bool MarkGamescopeOverlay(nint window)
    {
        lock (Gate)
        {
            var display = Display();
            if (display == 0 || window == 0) return false;
            return Quiet(() =>
            {
                var atom = XInternAtom(display, "GAMESCOPE_EXTERNAL_OVERLAY", false);
                uint one = 1;
                XChangeProperty(display, window, atom, XA_CARDINAL, 32, PropModeReplace, ref one, 1);
                XSync(display, false); // errors arrive while the quiet handler is in place
                return true;
            });
        }
    }

    /// <summary>The process that made <paramref name="window"/>, as the X server knows it (0 when it doesn't say).</summary>
    private static int ClientPid(nint display, nint window)
    {
        try
        {
            var spec = new XResClientIdSpec { Client = window, Mask = XRES_CLIENT_ID_PID_MASK };
            if (XResQueryClientIds(display, 1, ref spec, out var count, out var ids) != 0 || ids == 0) return 0;
            try
            {
                var size = Marshal.SizeOf<XResClientIdSpec>() + IntPtr.Size * 2; // XResClientIdValue: spec, long length, void* value
                for (long i = 0; i < count; i++)
                    if (XResGetClientPid(ids + (nint)(i * size)) is > 0 and var pid) return pid;
                return 0;
            }
            finally { XResClientIdsDestroy(count, ids); }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return 0; }
    }

    // Whether the window has the property at all (any type).
    private static bool HasProperty(nint display, nint window, string name)
    {
        var atom = XInternAtom(display, name, true);
        if (atom == 0) return false;
        var status = XGetWindowProperty(display, window, atom, 0, 1, false, AnyPropertyType, out var actualType, out _, out _, out _, out var prop);
        if (prop != 0) XFree(prop);
        return status == 0 && actualType != 0;
    }

    private const int AnyPropertyType = 0;

    private static nint? ReadOne(nint display, nint window, string name, int type)
    {
        var atom = XInternAtom(display, name, true);
        if (atom == 0) return null;
        var status = XGetWindowProperty(display, window, atom, 0, 1, false, type, out _, out var format, out var items, out _, out var prop);
        try
        {
            if (status != 0 || prop == 0 || items == 0 || format != 32) return null;
            return Marshal.ReadIntPtr(prop); // 32-bit items are longs in Xlib's buffer
        }
        finally { if (prop != 0) XFree(prop); }
    }
}
