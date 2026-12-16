using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Desktop.Views;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// w15/settings-ui (#330, #331): Settings in upstream RHI 2.9.6.10's sections and cards, More folds that Find a setting still
/// searches, two-column cards, Edit… and ⋯ list rows; and Game Overrides gone, every one of its settings in the game's ⚙ or
/// a component's ⚙, where it still saves.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class SettingsUi29610Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-settings-ui-{Guid.NewGuid():N}");

    public SettingsUi29610Tests() => UiLocalizationService.Apply("en-US");

    public void Dispose()
    {
        UiLocalizationService.Apply("en-US");
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Upstream RHI 2.9.6.10's Settings, section by section, card by card. Source: RenoDXCommander/MainWindow.xaml (the eight
    /// Tag="Section:…" panels and their XAML cards) with the C# cards SettingsHandler.Navigation.OnSettingsPageOpened adds in
    /// this order — EnsureDriverUpdatesCard (Driver, first), EnsureCustomFoldersCard (Tools, first: Game library),
    /// EnsureBackupCard / EnsureDataLocationCard / EnsureZeroHookCard (after Game library; ZeroHook lands before Data location),
    /// EnsureLaunchSection (after Display), EnsureUpliftKeySetting (after ReLimiter and OptiScaler), EnsureLumaSettingsCard
    /// (ReShade, last, once Luma's builds are out), EnsureRtxVideoCard / EnsureMonitorsCard (Display), EnsureDisplayModesCard /
    /// EnsureTunePresetsSection (Launch), EnsureColorThemeCard + EnsureLanguageCard (General: Language and appearance),
    /// EnsureSteamGridDbCard (Accounts: Artwork), EnsureRhiOverlaySection (before Tools) and EnsureAchievementsSection (in it).
    /// The same order is written down in upstream's .kiro/steering/rhi-ui.md "Settings Page Layout".
    /// </summary>
    private static readonly (string Key, string Title, string[] Cards)[] Upstream =
    [
        ("General", "General", ["Updates", "Windows and Admin Mode", "Language and appearance"]),
        ("Accounts", "Accounts & Data", ["Accounts and mod data", "Artwork"]),
        ("ReShade", "ReShade, RenoDX & Luma", ["Keys, screenshots and brightness", "Shaders and addons", "Luma"]),
        ("Display", "Displays", ["Monitors", "Colour", "DLDSR", "RTX Video"]),
        ("Launch", "Launch & presets", ["When a game starts", "Display modes", "Tune presets"]),
        ("Dlss", "DLSS / Streamline", ["Defaults", "Updates and options"]),
        ("Driver", "Driver Settings", ["Driver updates", "Driver defaults", "Profiles"]),
        ("Components", "Components", ["ReLimiter and OptiScaler", "GITC Uplift and HSF keys"]),
        ("RhiOverlay", "Overlay & Achievements", ["RHI overlay", "Achievements"]),
        ("Tools", "Tools & Maintenance", ["Game library", "Backup and restore", "ZeroHook", "Data location", "Tools", "Troubleshooting"]),
    ];

    /// <summary>Upstream cards with no Linux card yet (UPSTREAM.md, lane settings-ui, says why for each).</summary>
    private static readonly HashSet<string> NotOnLinux =
    [
        // w15/driver-displays: Monitors (KDE Plasma's kscreen-doctor) and Driver updates (a notice) are on Linux now.
        "Luma", "Colour", "DLDSR", "RTX Video", "Profiles", // w15/tune: Tune presets is on Linux now (#347)
        // w15/overlay (#315): RHI overlay is on Linux now, first in Overlay & Achievements as upstream
        "ZeroHook", // w15/platform-rest (#322): Backup and restore is on Linux now
    ];

    /// <summary>Linux cards named after what they hold where upstream's name says more than Linux has.</summary>
    private static readonly Dictionary<string, string> LinuxName = new()
    {
        ["Windows and Admin Mode"] = "Windows", // no Admin Mode on Linux
    };

    /// <summary>Linux-only cards and the upstream card they follow (where a Windows user looks for them).</summary>
    private static readonly Dictionary<string, (string After, string Card)> LinuxOnly = new()
    {
        ["ReShade"] = ("Shaders and addons", "ReShade defaults (Linux)"),
    };

    // Built and read in one go after the fixture's last await: Avalonia objects belong to the thread that made them. With the
    // app's own parity services (Accounts & Data's cards), as SettingsPathsTests builds it.
    private static RHI.Desktop.Views.Dialogs.SettingsDialogView Page(ViewModelFixture fx)
    {
        var http = new HttpClient(new Offline());
        var wine = new RHI.Platform.Linux.Deployment.WineDllOverrideService();
        fx.Vm.Parity = RHI.Desktop.AppComposition.Create(http,
            new LinuxDeploymentRecordStore(Path.Combine(fx.Root, "records.json")), wine,
            LinuxDeploymentRecovery.CreateJournal(wine, Path.Combine(fx.Root, "journal"))).Parity;
        UiLocalizationService.Apply("en-US");
        return new() { DataContext = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null)) };
    }

    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("offline");
    }

    private static List<string> CardTitles(StackPanel section)
        => section.Children.OfType<Border>().Where(b => b.Classes.Contains("settingsCard"))
            .Select(card => card.GetLogicalDescendants().OfType<TextBlock>().First(t => t.Classes.Contains("settingsCardTitle")).Text ?? "")
            .ToList();

    [Fact]
    public async Task Sections_AndTheirCards_AreUpstream29610s_InOrder()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var view = Page(fx);
        Assert.Equal(Upstream.Select(s => s.Key), SettingsSections.Order);
        Assert.Equal(Upstream.Select(s => s.Title), SettingsSections.Order.Select(SettingsSections.Title));

        var panels = view.GetLogicalDescendants().OfType<StackPanel>().Where(p => (p.Tag as string)?.StartsWith("Section:", StringComparison.Ordinal) == true)
            .ToDictionary(p => ((string)p.Tag!)["Section:".Length..]);
        foreach (var (key, title, cards) in Upstream)
        {
            var expected = cards.Where(c => !NotOnLinux.Contains(c)).Select(c => LinuxName.GetValueOrDefault(c, c)).ToList();
            if (fx.Vm.SteamGridDbKey is null) expected.Remove("Artwork"); // the fixture has no SteamGridDB key service (the app does)
            if (LinuxOnly.TryGetValue(key, out var extra)) expected.Insert(expected.IndexOf(extra.After) + 1, extra.Card);
            if (expected.Count == 0)
            {
                // Displays: no card on Linux yet, so the section is left out of the page and the index.
                Assert.False(panels.ContainsKey(key), key);
                continue;
            }
            Assert.Equal(expected, CardTitles(panels[key]));
            Assert.Equal(title, panels[key].GetLogicalDescendants().OfType<TextBlock>().First().Text);
        }
        Assert.Equal(SettingsSections.Order, view.ShownSections); // Displays shows now that Monitors is in it
        Assert.Equal(view.ShownSections.Select(SettingsSections.Title),
            view.GetLogicalDescendants().OfType<Button>().Where(b => b.Name?.StartsWith("SettingsNav", StringComparison.Ordinal) == true).Select(b => b.Content as string));
    }

    [Theory]
    [InlineData("Tune", "Launch")] // upstream: Tune presets was its own section before 2.9.6.4
    [InlineData("Achievements", "RhiOverlay")] // before 2.9.5
    [InlineData(" launch ", "Launch")]
    [InlineData("Display", "Display")] // the key stays upstream's
    [InlineData("Gone", "General")]
    public void ASavedSection_OpensWhereItWent(string saved, string expected) => Assert.Equal(expected, SettingsSections.Restore(saved));

    [Fact]
    public async Task MoreFolds_HideTheLongText_AndFindASetting_StillFindsIt()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var view = Page(fx);
        var dm = view.GetLogicalDescendants().OfType<Border>().Single(b => b.Name == "DisplayModesCard");
        var more = dm.GetLogicalDescendants().OfType<Button>().Single(b => b.Classes.Contains("settingsMore"));
        var folded = dm.GetLogicalDescendants().OfType<StackPanel>().Single(p => p.Name == "SettingsMoreText");
        Assert.False(folded.IsVisible);
        Assert.Equal("More", more.Content);

        // Only in the folded text (upstream's long Display modes explanation) and its amber note.
        var hits = view.Find("Modes don't change your display themselves");
        var hit = Assert.Single(hits);
        Assert.Equal(SettingsSections.Launch, hit.Entry.SectionKey);
        Assert.Equal("Display modes", hit.Entry.Label);
        Assert.Contains(view.Find("settings elsewhere in RHI that write to every game"), r => r.Entry.Label == "Display modes");
        // Driver defaults' Linux note is folded the same way.
        Assert.Contains(view.Find("no NVIDIA driver profile under Wine"), r => r.Entry.SectionKey == SettingsSections.Driver);

        more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(folded.IsVisible);
        Assert.Equal("Less", more.Content);
        Assert.Null(ToolTip.GetTip(more)); // the text is on the page now
    }

    [Fact]
    public async Task Cards_UseUpstreamsTwoColumns_WhichStackOnANarrowCard()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var view = Page(fx);
        var general = view.GetLogicalDescendants().OfType<StackPanel>().Single(p => p.Tag as string == "Section:General");
        var appearance = general.Children.OfType<Border>().Single(b => b.Classes.Contains("settingsCard")
            && b.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == "Language and appearance"));
        var columns = appearance.GetLogicalDescendants().OfType<SettingsColumns>().Single();
        Assert.Contains(columns.Left.GetLogicalDescendants().OfType<ComboBox>(), c => c.Name == "UiLanguage");
        Assert.Contains(columns.Right.GetLogicalDescendants().OfType<ComboBox>(), c => c.Name == "UiScale"); // sizes on the right (upstream)
        Assert.True(view.GetLogicalDescendants().OfType<SettingsColumns>().Count() >= 8);

        var panel = new SettingsColumns(new Border { Height = 100 }, new Border { Height = 60 });
        panel.Measure(new Avalonia.Size(900, double.PositiveInfinity));
        Assert.True(panel.SideBySide);
        Assert.Equal(100, panel.DesiredSize.Height);
        panel.Measure(new Avalonia.Size(SettingsLayout.TwoColumnMinWidth - 1, double.PositiveInfinity));
        Assert.False(panel.SideBySide);
        Assert.Equal(169, panel.DesiredSize.Height); // one under the other, 9 px apart
    }

    [Fact]
    public void ARow_PutsAWideControlUnderItsName_InsteadOfSqueezingTheName()
    {
        // Seen in the real app: a hotkey editor (key, Ctrl, Shift, Alt) in a half-width column left its name a letter wide.
        Assert.IsType<SettingsRowGrid>(((Border)SettingsLayout.Row("Overlay key", new Border())).Child);
        // Laid out with plain stand-ins for the name and help text (the test host has no fonts to measure text with).
        var grid = new SettingsRowGrid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16, RowDefinitions = new RowDefinitions("Auto,Auto") };
        var control = new Border { Width = 400, Height = 30 };
        var help = new Border { Height = 12 };
        grid.Children.Add(new Border { Height = 20 });
        grid.Children.Add(control);
        Grid.SetColumn(control, 1);
        grid.Children.Add(help);
        Grid.SetRow(help, 1);
        Grid.SetColumnSpan(help, 2);
        grid.Measure(new Avalonia.Size(900, double.PositiveInfinity));
        Assert.False(grid.Stacked);
        grid.Measure(new Avalonia.Size(430, double.PositiveInfinity)); // a column of a two-column card
        Assert.True(grid.Stacked);
        Assert.Equal((1, 0), (Grid.GetRow(grid.Children[1]), Grid.GetColumn(grid.Children[1])));
        Assert.Equal(2, Grid.GetRow(grid.Children[2])); // the help line under the control
        grid.Measure(new Avalonia.Size(900, double.PositiveInfinity));
        Assert.False(grid.Stacked);
        Assert.Equal((0, 1), (Grid.GetRow(grid.Children[1]), Grid.GetColumn(grid.Children[1])));
    }

    [Fact]
    public async Task DisplayModeRows_ShowEditAndAMenu_WhoseActionsWork()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var presenter = fx.Vm.DisplayModes;
        while (presenter.Store.Modes.Count < 2) presenter.AddMode("Mode " + presenter.Store.Modes.Count);
        SettingsLayout.RunOnUi = sync => sync(); // a row's resync runs in place (no UI thread in tests)
        try
        {
        var card = new DisplayModesSettingsCard(presenter, () => null);
        var first = presenter.Store.Modes[0];
        var controls = card.Control.GetLogicalDescendants().OfType<Control>().ToList();
        Assert.Contains(controls, c => c is Button && c.Name == "DmEdit-" + first.Id);
        Assert.DoesNotContain(controls, c => c is Button && c.Name == "DmRename-" + first.Id); // upstream 2.9.6.4: no row of buttons
        var menu = (MenuFlyout)controls.OfType<Button>().Single(b => b.Name == "DmMenu-" + first.Id).Flyout!;
        var items = menu.ItemsSource!.Cast<Control>().ToList();
        Assert.Equal(["Rename", "Move up", "Move down", null, "Delete"], items.Select(i => (i as MenuItem)?.Header as string));
        Assert.IsType<Separator>(items[3]);
        Assert.Contains("danger", items[4].Classes);
        Assert.False(items[1].IsEnabled); // the first mode cannot move up

        ((MenuItem)items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(first.Id, presenter.Store.Modes[1].Id); // Move down ran through the card's busy guard
        }
        finally { SettingsLayout.RunOnUi = sync => Avalonia.Threading.Dispatcher.UIThread.Post(sync); }
    }

    // ── #331: Game Overrides is gone ─────────────────────────────────────────────────────────────────────────────────

    private DetectedGame SteamGame(string name)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        var exe = Path.Combine(dir, name + ".exe");
        File.WriteAllBytes(exe, [0x4D, 0x5A]);
        return new DetectedGame
        {
            Name = name, InstallPath = dir, ExecutablePath = exe, BinaryDirectory = dir, Source = "Steam", Runner = "Proton",
            GraphicsApi = GraphicsApi.DirectX12, LaunchCommand = "steam -applaunch 1"
        };
    }

    /// <summary>The named control's <paramref name="property"/> binding in a view's AXAML, and the nearest DataContext binding above it.</summary>
    private static (string? Context, string? Binding) Bound(string file, string name, string property)
    {
        var doc = System.Xml.Linq.XDocument.Load(Path.Combine(LocalizationKeyUsageTests.RepoRoot(), "src", "RHI.Desktop", "Views", file));
        var element = doc.Descendants().Single(e => e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == name));
        var context = element.AncestorsAndSelf().Select(e => (string?)e.Attribute("DataContext")).FirstOrDefault(v => v is not null);
        return (context?.Replace("{Binding ", "").TrimEnd('}'), (string?)element.Attribute(property));
    }

    [Fact]
    public void TheGamePage_HasNoGameOverridesSection_InAnyLayout()
    {
        // Upstream 2.9.6.3: the section is gone (DetailLayoutHost.FixedTabOrder has no GameOverrides tab).
        Assert.DoesNotContain("Runtime", DetailSectionLayoutStore.DefaultSectionOrder);
        Assert.DoesNotContain("Runtime", DetailSectionLayoutStore.Normalize(new() { SectionOrder = ["Runtime", "Extras"], CollapsedSections = ["Runtime"] }).SectionOrder);
        Assert.Equal([GamePageSections.Overview, GamePageSections.Extras, GamePageSections.Dlss, GamePageSections.Driver, GamePageSections.NeuralRendering,
            GamePageSections.Experimental, GamePageSections.Management], GamePageSections.TabOrder); // #367: upstream's FixedTabOrder has Experimental
        var xaml = File.ReadAllText(Path.Combine(LocalizationKeyUsageTests.RepoRoot(), "src", "RHI.Desktop", "Views", "MainWindow.axaml"));
        Assert.DoesNotContain("RuntimeSection", xaml);
        Assert.DoesNotContain("GameOverridesReShadeCard", xaml);
    }

    [Fact]
    public async Task EveryGameOverridesSetting_IsInTheGamesCog_InUpstreamsGroups_AndStillSaves()
    {
        using var fx = await ViewModelFixture.StartAsync([SteamGame("Override Quest")]);
        var game = fx.Vm.AllLibraryGames.Single(g => g.Name == "Override Quest");
        fx.Vm.SelectedGame = game;
        await fx.WhenSelectionProbeIdleAsync(TimeSpan.FromSeconds(60));
        fx.Vm.DisplayModes.OpenGameSettings = _ => Task.CompletedTask;
        var parts = GameSettingsView.Build(fx.Vm, () => { });

        // Upstream's groups, in order (Controller holds Gyro4All, #365).
        Assert.Equal(["Game", "Launching", "Overlay and display", "Controller", "Reset"],
            parts.Groups.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("cogHeading")).Select(t => t.Text));
        Control In(string group, string name) => parts.Groups.Group(group).GetLogicalDescendants().OfType<Control>().Single(c => c.Name == name);

        // Game › Graphics API: the combo writes the forced API (its binding, read from the XAML: no UI thread runs bindings in
        // tests), which is saved in its store.
        _ = In("GsGame", "GameSettingsGraphicsApi");
        Assert.Equal(("Runtime", "{Binding SelectedGraphicsApiOverride, Mode=TwoWay}"), Bound("GameSettingsGroups.axaml", "GameSettingsGraphicsApi", "SelectedItem"));
        fx.Vm.Runtime.SelectedGraphicsApiOverride = fx.Vm.Runtime.GraphicsApiOverrideOptions.ForDisplay("DirectX 11");
        Assert.Equal(GraphicsApi.DirectX11, fx.Vm.SelectedGame!.UserGraphicsApiOverride);
        Assert.Contains("DX11 (override)", fx.Vm.HeaderTags); // upstream: the header's API tag says so
        _ = In("GsGame", "GameSettingsLumaMode"); // Linux: Luma's mode, next to the API
        Assert.Equal(("Runtime", "{Binding SelectedLumaModePreference, Mode=TwoWay}"), Bound("GameSettingsGroups.axaml", "GameSettingsLumaMode", "SelectedItem"));

        // Launching › Install folder (upstream 2.9.6.4) and Launch executable, then Launch arguments, saved when the box loses focus.
        _ = In("GsLaunching", "GameSettingsChangeFolder");
        _ = In("GsLaunching", "GameSettingsResetFolder");
        _ = In("GsLaunching", "GameSettingsChangeExe");
        var args = (TextBox)In("GsLaunching", "GameSettingsLaunchArguments");
        Assert.Equal(("LaunchArguments", "{Binding Text, Mode=TwoWay}"), Bound("GameSettingsGroups.axaml", "GameSettingsLaunchArguments", "Text"));
        fx.Vm.LaunchArguments.Text = "-dx11"; // what the box's binding writes
        Assert.Contains("{Binding CommitCommand}", File.ReadAllText(Path.Combine(LocalizationKeyUsageTests.RepoRoot(), "src", "RHI.Desktop", "Views", "GameSettingsGroups.axaml")));
        fx.Vm.LaunchArguments.CommitCommand.Execute(null); // Enter (the box's key binding; leaving the box does the same)
        Assert.Equal("-dx11", fx.Vm.LaunchArguments.Saved(game));
        Assert.Equal("-dx11", new LinuxGameLibraryStore(fx.Library.LibraryPath).Load().LaunchArguments!.Values.Single());
        Assert.Contains("Launch args", fx.Vm.HeaderTags);
        _ = In("GsOverlay", "GameSettingsDisplayModes");

        // Reset › Reset this game's settings: the forced API goes back.
        fx.Vm.ConfirmResetOverridesAsync = (_, _, _) => Task.FromResult(true);
        _ = In("GsReset", "GameSettingsReset");
        Assert.Equal((null, "{Binding ResetOverridesCommand}"), Bound("GameSettingsGroups.axaml", "GameSettingsReset", "Command"));
        await fx.Vm.ResetOverridesCommand.ExecuteAsync(null);
        Assert.Null(fx.Vm.SelectedGame!.UserGraphicsApiOverride);
    }

    [Fact]
    public async Task TheReShadeCog_HoldsGameOverridesReShadeCard_AndEveryComponentCog_HasUpdateAll()
    {
        using var fx = await ViewModelFixture.StartAsync([SteamGame("Shader Quest")]);
        var game = fx.Vm.AllLibraryGames.Single(g => g.Name == "Shader Quest");
        fx.Vm.SelectedGame = game;
        await fx.WhenSelectionProbeIdleAsync(TimeSpan.FromSeconds(60));

        // Before ReShade is installed its ⚙ is there, so the channel is chosen first (it was in Game Overrides).
        var row = fx.Vm.Components.Single(r => r.Kind == ManagedComponentKind.ReShade);
        Assert.True(row.HasIniSettings);
        var body = ComponentIniDialog.Build(fx.Vm, ManagedComponentKind.ReShade, "ReShade", _ => null).Prepare();
        var headings = body.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("cogHeading")).Select(t => t.Text).ToList();
        Assert.Equal(["SETUP", "SHADERS AND ADDONS", "UPDATES", "FILES"], headings); // upstream 2.9.6's groups (Hotkeys is not on Linux); cards head in capitals
        var setup = body.GetLogicalDescendants().OfType<ReShadeSetupView>().Single();
        Assert.Same(fx.Vm, setup.DataContext);
        var setupXaml = File.ReadAllText(Path.Combine(LocalizationKeyUsageTests.RepoRoot(), "src", "RHI.Desktop", "Views", "ReShadeSetupView.axaml"));
        foreach (var binding in new[] { "SelectedItem=\"{Binding ReShadeProfile.SelectedReShadeChannel}\"", "{Binding DllNamePicker.SelectedOption, Mode=TwoWay}",
                     "{Binding ReShadeProfile.ReShadeLegacyVersion, Mode=TwoWay}", "{Binding ReShadeProfile.ReShadeD3DCompiler47Path}",
                     "{Binding ReShadeProfile.ApplyReShadeProfileCommand}" })
            Assert.Contains(binding, setupXaml); // the channel, DLL name, legacy version, D3DCompiler 47 and Apply rows Game Overrides had
        Assert.Contains(setup.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "D3DCompiler 47"); // Linux: the native compiler line
        Assert.Single(body.GetLogicalDescendants().OfType<ReShadeShadersView>());

        // Update All (upstream 2.9.6, the card menu's Update inclusion… before): Exclude is saved for this game.
        if (fx.Vm.UpdatePolicy?.Inclusion is { } inclusion)
        {
            var updateAll = body.GetLogicalDescendants().OfType<ComboBox>().Single(c => c.Name == "UpdateAllReShade");
            Assert.Equal(0, updateAll.SelectedIndex);
            updateAll.SelectedIndex = 1;
            Assert.Contains(ManagedComponentKind.ReShade, inclusion.ExcludedFor(game));
            foreach (var kind in new[] { ManagedComponentKind.ReLimiter, ManagedComponentKind.DisplayCommander })
                Assert.Contains(ComponentIniDialog.Build(fx.Vm, kind, kind.ToString(), _ => null).Prepare().GetLogicalDescendants().OfType<ComboBox>(),
                    c => c.Name == "UpdateAll" + kind);
            foreach (var kind in new[] { ManagedComponentKind.RenoDX, ManagedComponentKind.OptiScaler })
                Assert.Contains(ComponentCogExtras.Wrap(new Border(), fx.Vm, kind).GetLogicalDescendants().OfType<ComboBox>(), c => c.Name == "UpdateAll" + kind);
        }

        // RenoDX ⚙ › Mod matching: the wiki mod name, saved as Edit game saves it.
        var renodx = ComponentCogExtras.Wrap(new Border(), fx.Vm, ManagedComponentKind.RenoDX);
        Assert.Contains(renodx.GetLogicalDescendants().OfType<TextBlock>(), t => string.Equals(t.Text, "Mod matching", StringComparison.OrdinalIgnoreCase));
        var (saved, line) = await fx.Vm.ManualGames.SaveWikiNameAsync("Shader Quest Remastered");
        Assert.True(saved, line);
        Assert.Equal("Shader Quest Remastered", new LinuxGameLibraryStore(fx.Library.LibraryPath).Load().GameEdits[LinuxGameLibraryStore.GameKey(game)].WikiName);
    }

    [Fact]
    public void AComponentsOverrides_ShowInBracketsAfterItsVersion()
    {
        // Upstream 2.9.6 / 2.9.6.4: what Game Overrides' summary listed shows on the component — its DLL name, a ReShade channel
        // other than the default, "not in Update All".
        var reshade = new ManagedComponent
        {
            Kind = ManagedComponentKind.ReShade, DisplayName = "ReShade", Availability = ComponentAvailability.Installed, ManagedByRhi = true,
            UpdateExclusion = UpdateExclusion.ThisGame
        };
        var record = new LinuxDeploymentRecord { Component = ManagedComponentKind.ReShade, WineOverride = new WineOverrideRecord { DllName = "dxgi" } };
        var overrides = ComponentOverrides.For(reshade, record, "Nightly", "Stable");
        Assert.Equal(["dxgi.dll", OptionLists.ReShadeChannel.Display("Nightly"), "not in Update All"], overrides);
        var row = new ComponentRowViewModel(reshade, null!) { Overrides = overrides };
        Assert.EndsWith($"(dxgi.dll, {OptionLists.ReShadeChannel.Display("Nightly")}, not in Update All)", row.Status);

        reshade.UpdateExclusion = UpdateExclusion.None;
        Assert.Equal(["dxgi.dll"], ComponentOverrides.For(reshade, record, "Stable", "Stable")); // the default channel is no override
        Assert.Empty(ComponentOverrides.For(NotInstalled(), record, "Nightly", "Stable")); // nothing installed, nothing to show
        Assert.Empty(ComponentOverrides.For(new ManagedComponent { Kind = ManagedComponentKind.RenoDX, DisplayName = "RenoDX" }, null, null, "Stable"));
    }

    private static ManagedComponent NotInstalled() => new()
    {
        Kind = ManagedComponentKind.ReShade, DisplayName = "ReShade", Availability = ComponentAvailability.Available
    };
}
