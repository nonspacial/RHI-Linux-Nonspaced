using RHI.Core.Models;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Launch.LauncherOptions;

/// <summary>Whether Steam Input may already turn the controller's gyro into its own input for a Steam game (#365).</summary>
public enum SteamInputState { NotSteam, Off, OnOrDefault, Unknown }

/// <summary>
/// #365 (code review R8: a platform service, not the view model): Steam's per-game Steam Input override in
/// <c>localconfig.vdf</c>, <c>UseSteamControllerConfig</c> ("0" = off for the game). A Steam game without one follows
/// Steam's defaults (on for most controllers). Read only; RHI never writes it.
/// </summary>
public sealed class SteamInputProbe(LauncherOptionsLocator? locator = null)
{
    private readonly LauncherOptionsLocator _locator = locator ?? new LauncherOptionsLocator();

    public SteamInputState Read(DetectedGame game)
    {
        if (game.SteamAppId is not { } appId || LauncherOptionsLocator.KindOf(game) != LauncherKind.Steam) return SteamInputState.NotSteam;
        try
        {
            if (_locator.Locate(game) is not { Files: { Count: > 0 } files }) return SteamInputState.Unknown;
            var values = files.Where(File.Exists).Select(f => SteamLocalConfig.ReadAppValue(File.ReadAllBytes(f), appId, "UseSteamControllerConfig")).ToList();
            return values.Count > 0 && values.All(v => v == "0") ? SteamInputState.Off : SteamInputState.OnOrDefault;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            AppLog.Warn("gyro4all", "Could not read Steam's Steam Input setting", ex);
            return SteamInputState.Unknown;
        }
    }
}
