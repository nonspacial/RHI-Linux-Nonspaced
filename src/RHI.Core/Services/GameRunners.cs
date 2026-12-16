using RHI.Core.Models;

namespace RHI.Core.Services;

/// <summary>#360 r1 R7: the runner name the detectors give a game that runs natively on Linux (no Wine / Proton).</summary>
public static class GameRunners
{
    public const string NativeLinux = "Native Linux";

    /// <summary>The game runs natively on Linux: RHI never puts Windows components into it.</summary>
    public static bool IsNativeLinux(DetectedGame game) => string.Equals(game.Runner, NativeLinux, StringComparison.OrdinalIgnoreCase);
}
