using System.Diagnostics;

namespace RHI.Platform.Linux.Launch;

/// <summary>
/// GitHub #1 (pedroribeiro1718), a general fix: the AppImage runtime gives RHI <c>APPIMAGE</c>, <c>APPDIR</c>, <c>ARGV0</c> and
/// <c>OWD</c>, and every program RHI starts inherited them. A launcher that is AppImage-aware reads them as its own: Nexus
/// Launcher wrote its game shortcut back at RHI's AppImage (a launch loop), and Heroic's AppImage would take RHI's path for
/// its own. RHI's AppRun exports nothing else (packaging/appimage/AppRun), so these four go from every game launch and every
/// launcher RHI opens; RHI's own helpers (rhi-cli, the overlay watchdog) do not start through here and keep them.
/// </summary>
public static class AppImageEnvironment
{
    public static readonly IReadOnlyList<string> Variables = ["APPIMAGE", "APPDIR", "ARGV0", "OWD"];

    /// <summary>Takes RHI's AppImage variables out of <paramref name="startInfo"/>'s environment; returns it.</summary>
    public static ProcessStartInfo WithoutRhiAppImage(this ProcessStartInfo startInfo)
    {
        foreach (var name in Variables) startInfo.Environment.Remove(name);
        return startInfo;
    }
}
