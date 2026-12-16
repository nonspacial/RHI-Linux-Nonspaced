namespace RHI.Platform.Linux.Settings;

// w15/overlay (#315, upstream 2.9.3–2.9.6.10 SettingsViewModel): the RHI overlay's settings, under upstream's saved names.
public sealed partial class LinuxAppSettings
{
    /// <summary>Upstream RhiOverlayOn: the RHI overlay is on (opt-in, off until turned on, as upstream since 2.9.3).</summary>
    public bool RhiOverlayOn { get; set; }

    /// <summary>
    /// Upstream RhiOverlayHotkey: "vk,ctrl,shift,alt" (<see cref="Overlay.OverlayKey"/>); RHI Linux's default is Ctrl + Alt + G
    /// (upstream's: Alt + `).
    /// </summary>
    public string RhiOverlayHotkey { get; set; } = Overlay.OverlayKey.DefaultText;

    /// <summary>Upstream RhiOverlayController: hold View + Menu on a controller to open or close it (on by default).</summary>
    public bool RhiOverlayController { get; set; } = true;

    /// <summary>Upstream RhiOverlayPauseGame: freeze the game while the overlay is open (off by default).</summary>
    public bool RhiOverlayPauseGame { get; set; }

    private void NormalizeOverlay()
    {
        if (Overlay.OverlayKey.Parse(RhiOverlayHotkey) is not { } key) RhiOverlayHotkey = Overlay.OverlayKey.DefaultText;
        else RhiOverlayHotkey = key.ToText();
    }
}
