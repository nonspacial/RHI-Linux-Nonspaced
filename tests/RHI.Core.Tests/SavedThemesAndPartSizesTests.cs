using Avalonia.Input;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Desktop.Views;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// #332 (upstream 2.9.6.3 saved themes, 2.9.6.10 per-part sizing): Save theme… keeps Custom's colours under a name, imported
/// codes are saved too, saved themes are listed after the built-in ones and in Start from a theme…, each can be used, renamed or
/// deleted; Ctrl + mouse wheel sizes the part under the pointer, Ctrl + 0 resets it, Reset all sizes puts every size back.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class SavedThemesAndPartSizesTests : IDisposable
{
    private const string Code = "RHI-THEME:180213-23141B-9BE1F2-C5ACE6-D2ACDD-3CCB85-B898E8-D4A856-E07070";
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-saved-themes-{Guid.NewGuid():N}");

    public SavedThemesAndPartSizesTests() => UiLocalizationService.Apply("en-US");

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    // ---- the saved list (pure, upstream SavedThemesTests) ----------------------------------------------------------

    [Fact]
    public void Names_AreCleaned_Unique_AndCaseBlind()
    {
        Assert.Equal("My dark theme", SavedThemes.CleanName("  My   dark\ttheme "));
        Assert.Equal(SavedThemes.MaxNameLength, SavedThemes.CleanName(new string('x', 60)).Length);
        var list = new List<SavedTheme>();
        SavedThemes.AddOrReplace(list, "Dusk", ThemePalette.Default);
        Assert.Equal("Dusk 2", SavedThemes.UniqueName(list, "Dusk"));
        Assert.Equal("dusk 2", SavedThemes.UniqueName(list, "dusk")); // the case typed is kept (upstream)
        // Saving under a name that is there (any case) replaces its colours in place.
        var ember = ThemePresets.Find("Ember")!.Palette;
        SavedThemes.AddOrReplace(list, "DUSK", ember);
        Assert.Equal(ember.ToCustomString(), Assert.Single(list).Colors);
        Assert.Equal("Dusk", list[0].Name);
        // Rename: a change of case is allowed, another theme's name is not.
        SavedThemes.AddOrReplace(list, "Dawn", ThemePalette.Default);
        Assert.False(SavedThemes.TryRename(list, list[1], "dusk"));
        Assert.True(SavedThemes.TryRename(list, list[1], "DAWN"));
    }

    [Fact]
    public void TheStore_DropsNamelessAndDuplicateThemes()
    {
        var settings = new LinuxAppSettings
        {
            SavedThemes = [new() { Name = " A ", Colors = "Background=#101010" }, new() { Name = "a", Colors = "Background=#202020" }, new() { Name = "", Colors = "x" }, new() { Name = "B", Colors = " " }],
        }.Normalize();
        var only = Assert.Single(settings.SavedThemes);
        Assert.Equal(("A", "Background=#101010"), (only.Name, only.Colors));
    }

    // ---- the presenter ---------------------------------------------------------------------------------------------

    [Fact]
    public void SaveTheme_ListsItAfterTheBuiltInThemes_ShowingByName_UntilAColourChanges()
    {
        var (theme, store, _) = NewPresenter(new LinuxAppSettings { ColourTheme = "Ember" });
        theme.SelectedThemeIndex = theme.ThemeNames.Count - 1; // Custom: starts from Ember
        Assert.Equal("My theme", theme.SaveThemeInitialName());
        Assert.Null(theme.SaveTheme("Warm"));

        Assert.Equal("Warm", store.Load().SavedThemes.Single().Name);
        Assert.Equal(["Colour-blind Friendly", "Warm", "Custom"], theme.ThemeNames.TakeLast(3));
        Assert.Equal("Warm", theme.ThemeNames[theme.SelectedThemeIndex]); // Custom has exactly Warm's colours
        Assert.Equal("Warm", theme.SaveThemeInitialName());
        Assert.Equal("Replaces the colours saved as \"Warm\".", theme.SaveThemeNote("warm"));

        theme.SetColour("Accent", "#FF00FF");
        Assert.Equal("Custom", theme.ThemeNames[theme.SelectedThemeIndex]); // changed: Custom again
        Assert.Equal("Type a name for the theme.", theme.SaveTheme("   "));
    }

    [Fact]
    public void PickingASavedTheme_MakesItsColoursCustoms_AndDeleteKeepsThem()
    {
        var ember = ThemePresets.Find("Ember")!.Palette;
        var (theme, store, applied) = NewPresenter(new LinuxAppSettings { SavedThemes = [new() { Name = "Warm", Colors = ember.ToCustomString() }] });
        Assert.Equal(0, theme.SelectedThemeIndex);
        theme.SelectedThemeIndex = theme.ThemeNames.ToList().IndexOf("Warm");

        var saved = store.Load();
        Assert.Equal(ThemePresets.CustomId, saved.ColourTheme);
        Assert.Equal(ember.ToCustomString(), saved.CustomThemeColours);
        Assert.Equal(ember.ToCustomString(), applied[^1].ToCustomString());
        Assert.Equal("Warm", theme.ThemeNames[theme.SelectedThemeIndex]);

        Assert.Null(theme.DeleteSaved("Warm"));
        Assert.Empty(store.Load().SavedThemes);
        Assert.Equal(ember.ToCustomString(), store.Load().CustomThemeColours); // the colours showing stay
        Assert.Equal("Custom", theme.ThemeNames[theme.SelectedThemeIndex]);
    }

    [Fact]
    public void Rename_RefusesAnotherThemesName()
    {
        var (theme, store, _) = NewPresenter(new LinuxAppSettings
        {
            SavedThemes = [new() { Name = "Warm", Colors = "Background=#101010" }, new() { Name = "Cold", Colors = "Background=#202020" }],
        });
        Assert.Equal("You already have a saved theme called \"cold\".", theme.RenameSaved("Warm", "cold"));
        Assert.Equal(["Warm", "Cold"], store.Load().SavedThemes.Select(t => t.Name));
        Assert.Null(theme.RenameSaved("Warm", "Ember glow"));
        Assert.Equal(["Ember glow", "Cold"], store.Load().SavedThemes.Select(t => t.Name));
    }

    [Fact]
    public void Import_SavesTheCodeUnderItsName_UnlessUnticked()
    {
        var (theme, store, _) = NewPresenter(new LinuxAppSettings { SavedThemes = [new() { Name = "Imported theme", Colors = "Background=#101010" }] });
        Assert.True(theme.Import(Code).Imported); // no name: "Imported theme", taken, so "Imported theme 2"
        Assert.Equal(["Imported theme", "Imported theme 2"], store.Load().SavedThemes.Select(t => t.Name));
        Assert.Equal("Imported theme 2", theme.ThemeNames[theme.SelectedThemeIndex]);

        Assert.True(theme.Import(Code, "Friend's", addToSaved: true).Imported);
        Assert.Equal("Friend's", store.Load().SavedThemes[^1].Name);
        Assert.True(theme.Import(Code, "Not kept", addToSaved: false).Imported);
        Assert.DoesNotContain("Not kept", store.Load().SavedThemes.Select(t => t.Name));
        Assert.False(theme.Import("not a code", "x").Imported);
        Assert.DoesNotContain("x", store.Load().SavedThemes.Select(t => t.Name));
    }

    [Fact]
    public void StartFrom_ASavedTheme_ReplacesCustomsColours()
    {
        var ember = ThemePresets.Find("Ember")!.Palette;
        var (theme, store, _) = NewPresenter(new LinuxAppSettings { ColourTheme = ThemePresets.CustomId, SavedThemes = [new() { Name = "Warm", Colors = ember.ToCustomString() }] });
        Assert.True(theme.StartFromSaved("warm"));
        Assert.Equal(ember.ToCustomString(), store.Load().CustomThemeColours);
        Assert.False(theme.StartFromSaved("gone"));
    }

    // ---- the view (headless) ----------------------------------------------------------------------------------------

    [Fact]
    public void TheCard_HasSaveTheme_AndASavedThemesList_WithUseRenameDelete()
    {
        var (theme, _, _) = NewPresenter(new LinuxAppSettings { ColourTheme = ThemePresets.CustomId });
        var rows = new ThemeSettingsRows(theme, _ => Task.FromResult(false));
        Control Named(string name) => rows.Control.GetLogicalDescendants().OfType<Control>().First(c => c.Name == name);
        string[] Buttons() => rows.Control.GetLogicalDescendants().OfType<Button>().Where(b => b.Parent is WrapPanel).Select(b => b.Content as string ?? "").ToArray();

        // Upstream's order: Start from a theme…, Reset to default, Save theme…, Share theme, Import theme….
        Assert.Equal(["Start from a theme…", "Reset to default", "Save theme...", "Share theme", "Import theme…"], Buttons());
        Assert.Equal("No saved themes yet. Use Save theme to keep these colours under a name; imported theme codes are saved here too.",
            ((TextBlock)Named("SavedThemesEmpty")).Text);
        Assert.Equal("Add to saved themes", ((CheckBox)Named("ImportThemeSave")).Content);

        Assert.Null(theme.SaveTheme("Warm"));
        var row = (Grid)Named("SavedTheme-Warm");
        Assert.Equal(["Use", "Rename", "Delete"], row.GetLogicalDescendants().OfType<Button>().Select(b => (string)b.Content!));
        Assert.Contains("Warm", ((ComboBox)Named("ColourTheme")).ItemsSource!.Cast<string>());
        Assert.Equal(9, row.GetLogicalDescendants().OfType<StackPanel>().First().Children.Count); // the colour strip
    }

    [Fact]
    public void CustomsColours_WrapInTheirHalfColumn_TheStatusColoursGoUnderTheLookColours()
    {
        // The card's left column sits beside Interface / Top bar / Game list size and Reset all sizes: Custom's two colour columns
        // wrap rather than run into it (seen in the real app). Text can't be measured here (no font manager), so this pins the panel.
        var (theme, _, _) = NewPresenter(new LinuxAppSettings { ColourTheme = ThemePresets.CustomId });
        var rows = new ThemeSettingsRows(theme, _ => Task.FromResult(false));
        var columns = Assert.IsType<WrapPanel>(rows.Control.GetLogicalDescendants().OfType<Control>().Single(c => c.Name == "ColourThemeColumns"));
        Assert.Equal(Avalonia.Layout.Orientation.Horizontal, columns.Orientation);
        Assert.Equal(2, columns.Children.Count); // Look, then Status colours
    }

    [Fact]
    public void SavingOverATheme_WithNewColours_UpdatesItsColourStrip()
    {
        // Round 1 S6: the name stays, the colours change: the saved row is built again.
        var (theme, _, _) = NewPresenter(new LinuxAppSettings { ColourTheme = ThemePresets.CustomId });
        var rows = new ThemeSettingsRows(theme, _ => Task.FromResult(false));
        Avalonia.Media.Color Accent() => ((Avalonia.Media.SolidColorBrush)rows.Control.GetLogicalDescendants().OfType<Grid>()
            .Single(g => g.Name == "SavedTheme-Warm").GetLogicalDescendants().OfType<StackPanel>().First().Children.OfType<Border>().ElementAt(3).Background!).Color;
        Assert.Null(theme.SaveTheme("Warm"));
        var before = Accent();
        theme.SetColour("Accent", "#FF00FF");
        Assert.Null(theme.SaveTheme("Warm"));
        Assert.NotEqual(before, Accent());
        Assert.Equal(Avalonia.Media.Color.Parse("#FF00FF"), Accent());
    }

    // ---- part sizes -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(100, true, 105)]
    [InlineData(100, false, 95)]
    [InlineData(67, true, 70)] // a dragged size steps onto a multiple of 5
    [InlineData(67, false, 65)]
    [InlineData(200, true, 200)]
    [InlineData(50, false, 50)]
    public void Next_StepsByFive_OntoAMultipleOfFive(int now, bool up, int next) => Assert.Equal(next, SectionScales.Next(now, up));

    [Fact]
    public void Sizes_At100_AreNotSaved_AndJunkIsDropped()
    {
        var sizes = SectionScales.Parse("Footer=120; Page.Tabs=100 ;bad;Panel=x;Card.News=300;=90");
        Assert.Equal("Card.News=200;Footer=120", sizes.ToString());
        Assert.Equal(100, sizes.Percent("Page.Tabs"));
        Assert.Equal("Footer=120", new LinuxAppSettings { SectionScales = "Footer=120;Panel=100" }.Normalize().SectionScales);
    }

    [Fact]
    public void ThePartUnderThePointer_IsTheNearestMarkedOne()
    {
        // The window's parts, nested as in MainWindow.axaml: a card on the page, the page, the side panel, the bottom bar.
        var cardText = new TextBlock();
        var card = new Border { Tag = "News", Classes = { "pageCard" }, Child = cardText };
        var pageText = new TextBlock();
        var page = new Border { Name = "DetailScroller", Child = new StackPanel { Children = { pageText, card } } }; // a ScrollViewer in the window
        var panelText = new TextBlock();
        var panel = new Border { Name = "SpotlightPanelSheet", Child = panelText };
        var footerText = new TextBlock();
        var footer = new Border { Name = "StatusBar", Child = footerText };
        var listText = new TextBlock();
        var list = new Border { Name = "LibrarySidebar", Child = listText };
        var bar = new Border { Name = "TopBar", Child = new TextBlock() };
        var root = new Grid { Children = { page, panel, footer, list, bar } };

        Assert.Equal(new WindowPart("Page.Spotlight"), MainWindow.PartOf(pageText, new WindowPart("Page.Spotlight"), spotlight: true));
        Assert.Equal(new WindowPart("Card.News"), MainWindow.PartOf(cardText, new WindowPart("Page.Spotlight"), spotlight: true));
        Assert.Equal(new WindowPart("Panel"), MainWindow.PartOf(panelText, new WindowPart("Page.Spotlight"), spotlight: true));
        Assert.Equal(new WindowPart("Footer"), MainWindow.PartOf(footerText, new WindowPart("Page.Tabs"), spotlight: false));
        Assert.Equal(new WindowPart("List"), MainWindow.PartOf(listText, new WindowPart("Page.Tabs"), spotlight: false));
        Assert.Equal(new WindowPart("List.Spotlight"), MainWindow.PartOf(listText, new WindowPart("Page.Spotlight"), spotlight: true));
        Assert.Equal(new WindowPart("TopBar"), MainWindow.PartOf(bar.Child, new WindowPart("Page.Tabs"), spotlight: false));
        Assert.Null(MainWindow.PartOf(new TextBlock(), WindowPart.Page("Tabs"), spotlight: false)); // not in the window
    }

    [Fact]
    public async Task APartsSize_IsSavedOnItsOwn_AndResetAllSizesPutsEverySizeBack()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var vm = fx.Vm;
        vm.StepPart(WindowPart.Footer, larger: true);
        vm.StepPart(WindowPart.Footer, larger: true);
        Assert.Equal("Bottom bar size: 110%", vm.StatusText); // upstream PartName
        vm.StepPart(WindowPart.TopBar, larger: false);
        vm.StepPart(WindowPart.Page("Tabs"), larger: false);
        Assert.Equal("Game page size: 95%", vm.StatusText);
        Assert.Equal(110, vm.PartPercent(WindowPart.Footer));
        Assert.Equal(100, vm.PartPercent(WindowPart.Panel)); // the others keep their sizes
        Assert.Equal(1.1, vm.PartFactor(WindowPart.Footer), 3);

        var saved = new LinuxSettingsStore(fx.Settings.SettingsPath).Load();
        Assert.Equal("Footer=110;Page.Tabs=95", saved.SectionScales);
        Assert.Equal(95, saved.TopBarScale); // the top bar keeps its older setting (upstream)
        Assert.Equal(100, saved.UiScale);

        vm.SetPartPercent(WindowPart.Footer, 100); // Ctrl + 0
        Assert.Equal("Page.Tabs=95", new LinuxSettingsStore(fx.Settings.SettingsPath).Load().SectionScales);

        Assert.Null(vm.SetUiScale(125));
        Assert.Null(vm.ResetAllSizes());
        saved = new LinuxSettingsStore(fx.Settings.SettingsPath).Load();
        Assert.Equal(("", 100, 100, 100), (saved.SectionScales, saved.UiScale, saved.TopBarScale, saved.GameListScale));
        Assert.Equal(100, vm.PartPercent(WindowPart.Page("Tabs")));
    }

    [Fact]
    public async Task CtrlZero_PutsThePartBack_CtrlShiftZeroTheWholeWindow_AndAltGrIsTyping()
    {
        // Round 1 C9: the one Ctrl + 0 handler of the main window and Settings.
        using var fx = await ViewModelFixture.StartAsync([]);
        var vm = fx.Vm;
        Assert.Null(vm.SetPartPercent(WindowPart.Settings, 130));
        Assert.Null(vm.SetUiScale(120));
        KeyEventArgs Key(Avalonia.Input.Key key, KeyModifiers mods) => new() { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = mods };

        var altGr = Key(Avalonia.Input.Key.D0, KeyModifiers.Control | KeyModifiers.Alt);
        MainWindow.ResetSizeKey(vm, altGr, WindowPart.Settings);
        Assert.False(altGr.Handled);
        Assert.Equal(130, vm.PartPercent(WindowPart.Settings));

        var reset = Key(Avalonia.Input.Key.NumPad0, KeyModifiers.Control);
        MainWindow.ResetSizeKey(vm, reset, WindowPart.Settings);
        Assert.True(reset.Handled);
        Assert.Equal(100, vm.PartPercent(WindowPart.Settings));
        Assert.Equal("Settings size: 100%", vm.StatusText);
        Assert.Equal(120, vm.UiScale);

        var whole = Key(Avalonia.Input.Key.D0, KeyModifiers.Control | KeyModifiers.Shift);
        MainWindow.ResetSizeKey(vm, whole, null); // over nothing: the whole window still
        Assert.Equal(100, vm.UiScale);
        Assert.Equal("Interface size: 100%", vm.StatusText);

        var nothing = Key(Avalonia.Input.Key.D0, KeyModifiers.Control);
        MainWindow.ResetSizeKey(vm, nothing, null);
        Assert.False(nothing.Handled); // Ctrl + 0 over no part is left to the control under it
        Assert.Equal("Bottom bar", WindowPart.Footer.Name);
        Assert.Equal("Games list", WindowPart.SpotlightList.Name);
        Assert.Equal("Game page", WindowPart.Page("Tabs").Name);
    }

    private (ThemeSettingsPresenter Presenter, LinuxSettingsStore Store, List<ThemePalette> Applied) NewPresenter(LinuxAppSettings? start = null)
    {
        var store = new LinuxSettingsStore(Path.Combine(_root, "config", "settings.json"), Path.Combine(_root, "cache"), Path.Combine(_root, "data"));
        var settings = start ?? new LinuxAppSettings();
        store.Save(settings);
        var applied = new List<ThemePalette>();
        string? Save(Action<LinuxAppSettings> change)
        {
            var copy = store.Load();
            change(copy);
            store.Save(copy);
            settings.ColourTheme = copy.ColourTheme;
            settings.CustomThemeColours = copy.CustomThemeColours;
            settings.SavedThemes = copy.SavedThemes;
            return null;
        }
        return (new ThemeSettingsPresenter(() => settings, Save, applied.Add), store, applied);
    }
}
