using RHI.Core.Services;
using RHI.Desktop.Localization;

namespace RHI.Desktop.ViewModels;

/// <summary>
/// #332 (upstream 2.9.6.10 MainWindow.SectionScales): a part of RHI's window that Ctrl + mouse wheel sizes on its own, by its saved
/// key (<see cref="SectionScales"/>); the top bar's and the Classic+ / Tabs game list's sizes are their older settings.
/// </summary>
public readonly record struct WindowPart(string Key)
{
    public static readonly WindowPart TopBar = new("TopBar"), GameList = new("List"), SpotlightList = new(SectionScales.SpotlightList),
        Panel = new(SectionScales.Panel), Footer = new(SectionScales.Footer), Settings = new(SectionScales.Settings);

    /// <summary>The game page, per layout ("Classic", "Tabs", "Spotlight").</summary>
    public static WindowPart Page(string layout) => new(SectionScales.Page(layout));

    /// <summary>A Spotlight card, by its key.</summary>
    public static WindowPart Card(string card) => new(SectionScales.Card(card));

    /// <summary>The part's name in the status line (upstream PartName).</summary>
    public string Name => Key switch
    {
        _ when this == TopBar => Language.L("Top bar"),
        _ when this == GameList || this == SpotlightList => Language.L("Games list"),
        _ when this == Panel => Language.L("Slide-out panel"),
        _ when this == Footer => Language.L("Bottom bar"),
        _ when this == Settings => Language.L("Settings"),
        _ when Key.StartsWith("Card.", StringComparison.Ordinal) => SpotlightLayoutEditor.Title(Key["Card.".Length..]),
        _ => Language.L("Game page"),
    };

    public override string ToString() => Key;
}
