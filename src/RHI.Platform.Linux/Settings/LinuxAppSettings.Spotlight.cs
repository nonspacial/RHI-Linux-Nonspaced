namespace RHI.Platform.Linux.Settings;

// w15/spotlight (#337–#340, upstream 2.9.5–2.9.6.10): Spotlight's page layout, its cards, where the games list and the
// slide-out panel sit, and where artwork comes from. Upstream's setting names.
public sealed partial class LinuxAppSettings
{
    /// <summary>#337 (upstream SpotlightPageLayout): the page's sections and their places ("" = RHI's default layout).</summary>
    public string SpotlightPageLayout { get; set; } = "";
    /// <summary>#338 (upstream SpotlightCards): the cards on show, comma-separated ("TimeToBeat,PlayActivity").</summary>
    public string SpotlightCards { get; set; } = "";
    /// <summary>#337 (upstream SpotlightPageWidth): the page's dragged width, 700–5000; 0 = automatic.</summary>
    public double SpotlightPageWidth { get; set; }
    /// <summary>#339 (upstream SpotlightListPosition): the games list "Top", "Bottom", "Left" or "Right" of the page ("" = from the
    /// older Covers below the game page).</summary>
    public string SpotlightListPosition { get; set; } = "";
    /// <summary>#339 (upstream SpotlightPageAlign): with the list at the side, the page "Center", "Left" or "Right".</summary>
    public string SpotlightPageAlign { get; set; } = "Center";
    /// <summary>#339 (upstream SpotlightListColumns): covers side by side in a list at the side, 1–20.</summary>
    public int SpotlightListColumns { get; set; } = 3;
    /// <summary>#339 (upstream 2.9.6.10 SpotlightPanelLeft): the slide-out panel comes from the left.</summary>
    public bool SpotlightPanelLeft { get; set; }
    /// <summary>#339 (upstream 2.9.6 SpotlightPanelWidth): the side panel's dragged width; 0 = automatic.</summary>
    public double SpotlightPanelWidth { get; set; }
    /// <summary>#340 (upstream 2.9.5 UseSteamLibraryArt): the covers and banners set in the user's Steam library.</summary>
    public bool UseSteamLibraryArt { get; set; } = true;
    /// <summary>#340 (upstream 2.9.5 AutoSteamGridDbArt): SteamGridDB's top-rated art for games Steam has none for (needs a key).</summary>
    public bool AutoSteamGridDbArt { get; set; } = true;

    public const double SpotlightPageMinWidth = 700, SpotlightPageMaxWidth = 5000;
    public const double SpotlightPanelMinWidth = 420, SpotlightPanelMaxWidth = 1600;

    private void NormalizeSpotlight()
    {
        SpotlightPageLayout ??= "";
        SpotlightCards ??= "";
        SpotlightListPosition ??= "";
        SpotlightPageAlign = SpotlightPageAlign is "Left" or "Right" ? SpotlightPageAlign : "Center";
        SpotlightPageWidth = double.IsFinite(SpotlightPageWidth) && SpotlightPageWidth > 0
            ? Math.Clamp(Math.Round(SpotlightPageWidth), SpotlightPageMinWidth, SpotlightPageMaxWidth) : 0;
        SpotlightPanelWidth = double.IsFinite(SpotlightPanelWidth) && SpotlightPanelWidth > 0
            ? Math.Clamp(Math.Round(SpotlightPanelWidth), SpotlightPanelMinWidth, SpotlightPanelMaxWidth) : 0;
        SpotlightListColumns = Math.Clamp(SpotlightListColumns, 1, 20);
    }

    /// <summary>Settings' Save keeps these as they are in use (they are saved as they change, not by the dialog).</summary>
    public void CopySpotlightLayoutTo(LinuxAppSettings target)
    {
        target.SpotlightPageLayout = SpotlightPageLayout;
        target.SpotlightCards = SpotlightCards;
        target.SpotlightPageWidth = SpotlightPageWidth;
        target.SpotlightListPosition = SpotlightListPosition;
        target.SpotlightPageAlign = SpotlightPageAlign;
        target.SpotlightListColumns = SpotlightListColumns;
        target.SpotlightPanelLeft = SpotlightPanelLeft;
        target.SpotlightPanelWidth = SpotlightPanelWidth;
        target.UseSteamLibraryArt = UseSteamLibraryArt;
        target.AutoSteamGridDbArt = AutoSteamGridDbArt;
    }
}
