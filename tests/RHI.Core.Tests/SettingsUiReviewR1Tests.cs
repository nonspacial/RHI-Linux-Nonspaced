using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.LogicalTree;
using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Desktop.Views;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>w15/settings-ui review round 1 (#330, #331): the fixes, each with the behaviour it guards.</summary>
[Collection(UiLanguageCollection.Name)]
public sealed class SettingsUiReviewR1Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-settings-r1-{Guid.NewGuid():N}");

    public SettingsUiReviewR1Tests() => UiLocalizationService.Apply("en-US");

    public void Dispose()
    {
        UiLocalizationService.Apply("en-US");
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private DetectedGame SteamGame(string name)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        var exe = Path.Combine(dir, name + ".exe");
        File.WriteAllBytes(exe, [0x4D, 0x5A]);
        return new DetectedGame
        {
            Name = name, InstallPath = dir, ExecutablePath = exe, BinaryDirectory = dir, Source = "Steam", Runner = "Proton",
            GraphicsApi = GraphicsApi.DirectX12, LaunchCommand = "steam -applaunch 1", ForcedArchitecture = PeArchitecture.X64
        };
    }

    private static async Task Until(Func<bool> done, string what)
    {
        for (var i = 0; i < 200 && !done(); i++) await Task.Delay(50);
        Assert.True(done(), what);
    }

    /// <summary>The refresh a save starts has finished (its continuations post to the UI stand-in).</summary>
    private static async Task Settled(ViewModelFixture fx)
    {
        await Task.Delay(300);
        await fx.WhenSelectionProbeIdleAsync(TimeSpan.FromSeconds(60));
        await Until(() => !fx.Vm.IsBusy, "RHI is idle");
        await Task.Delay(300);
    }

    private static LinuxGameEditOverride? Edit(ViewModelFixture fx, DetectedGame game)
        => new LinuxGameLibraryStore(fx.Library.LibraryPath).Load().GameEdits.GetValueOrDefault(LinuxGameLibraryStore.GameKey(game));

    // B1: upstream's Bitness choice (Auto / 32-bit / 64-bit), saved as Edit game's bitness and read back.
    [Fact]
    public async Task B1_Bitness_ShowsTheDetectedBitness_AndAPickIsSavedAndReadBack()
    {
        using var fx = await ViewModelFixture.StartAsync([SteamGame("Bits Quest")]);
        fx.Vm.SelectedGame = fx.Vm.AllLibraryGames.Single(g => g.Name == "Bits Quest");
        await fx.WhenSelectionProbeIdleAsync(TimeSpan.FromSeconds(60));
        using var ui = new UiThreadStandIn(); // the ⚙'s handlers resume on the UI thread in the app
        await ui.RunAsync<int>(async () =>
        {
        var parts = GameSettingsView.Build(fx.Vm, () => { });
        var row = parts.Groups.Named<StackPanel>("GameSettingsBitnessRow");
        var combo = row.GetLogicalDescendants().OfType<ComboBox>().Single(c => c.Name == "GameSettingsBitness");
        Assert.Equal(OptionLists.Bitness.Items, combo.ItemsSource);
        Assert.Equal(0, combo.SelectedIndex); // Automatic
        Assert.Equal("Detected: " + OptionLists.Bitness.Display(PeArchitecture.X64),
            row.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Name == "GameSettingsBitnessDetected").Text);
        Assert.DoesNotContain(row.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text?.Contains("engine", StringComparison.OrdinalIgnoreCase) == true);

        combo.SelectedIndex = OptionLists.Bitness.Values.ToList().IndexOf(PeArchitecture.X86);
        await Until(() => Edit(fx, fx.Vm.SelectedGame!)?.Architecture == PeArchitecture.X86, "32-bit saved as Edit game's bitness");
        await Until(() => fx.Vm.SelectedGame?.UserArchitectureOverride == PeArchitecture.X86, "read back on the game");
        await Until(() => combo.IsEnabled, "the save finished");
        await Settled(fx);
        var again = GameSettingsView.Build(fx.Vm, () => { }).Groups.Named<StackPanel>("GameSettingsBitnessRow")
            .GetLogicalDescendants().OfType<ComboBox>().Single();
        Assert.Equal(OptionLists.Bitness.Values.ToList().IndexOf(PeArchitecture.X86), again.SelectedIndex);
        return 0;
        });
    }

    // S4 (as S1): one open ⚙, Automatic → 32-bit → Automatic; the return to Automatic is saved too.
    [Fact]
    public async Task S4_Bitness_AutomaticTo32BitAndBack_InOneCog_SavesBoth()
    {
        using var fx = await ViewModelFixture.StartAsync([SteamGame("Round Trip Quest")]);
        fx.Vm.SelectedGame = fx.Vm.AllLibraryGames.Single(g => g.Name == "Round Trip Quest");
        await fx.WhenSelectionProbeIdleAsync(TimeSpan.FromSeconds(60));
        var opened = fx.Vm.SelectedGame!;
        using var ui = new UiThreadStandIn();
        await ui.RunAsync<int>(async () =>
        {
            var combo = GameSettingsView.Build(fx.Vm, () => { }).Groups.Named<StackPanel>("GameSettingsBitnessRow")
                .GetLogicalDescendants().OfType<ComboBox>().Single();
            var values = OptionLists.Bitness.Values.ToList();

            combo.SelectedIndex = values.IndexOf(PeArchitecture.X86);
            await Until(() => Edit(fx, fx.Vm.SelectedGame!)?.Architecture == PeArchitecture.X86, "32-bit saved");
            await Until(() => combo.IsEnabled, "the first save finished");
            await Settled(fx);
            Assert.NotSame(opened, fx.Vm.SelectedGame); // the save replaced the instance the ⚙ opened with

            combo.SelectedIndex = values.IndexOf(null); // Automatic, in the same control
            await Until(() => Edit(fx, fx.Vm.SelectedGame!)?.Architecture is null, "Automatic saved again");
            await Until(() => combo.IsEnabled, "the second save finished");
            await Settled(fx);
            Assert.Null(fx.Vm.SelectedGame!.UserArchitectureOverride); // the refreshed game
            Assert.Equal(values.IndexOf(null), combo.SelectedIndex);
            return 0;
        });
    }

    // S4 audit: Display modes' Choose… opens the selected game now, not the instance the ⚙ opened with.
    [Fact]
    public async Task S4_DisplayModes_Choose_OpensTheCurrentGame_AfterASaveInTheSameCog()
    {
        using var fx = await ViewModelFixture.StartAsync([SteamGame("Modes Quest")]);
        fx.Vm.SelectedGame = fx.Vm.AllLibraryGames.Single(g => g.Name == "Modes Quest");
        await fx.WhenSelectionProbeIdleAsync(TimeSpan.FromSeconds(60));
        DetectedGame? asked = null;
        fx.Vm.DisplayModes.OpenGameSettings = game => { asked = game; return Task.CompletedTask; };
        var opened = fx.Vm.SelectedGame!;
        using var ui = new UiThreadStandIn();
        await ui.RunAsync<int>(async () =>
        {
            var groups = GameSettingsView.Build(fx.Vm, () => { }).Groups;
            groups.Named<StackPanel>("GameSettingsBitnessRow").GetLogicalDescendants().OfType<ComboBox>().Single().SelectedIndex =
                OptionLists.Bitness.Values.ToList().IndexOf(PeArchitecture.X64);
            await Until(() => Edit(fx, fx.Vm.SelectedGame!)?.Architecture == PeArchitecture.X64, "64-bit saved");
            await Settled(fx);
            Assert.NotSame(opened, fx.Vm.SelectedGame);
            var choose = groups.Group("GsOverlay").GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "GameSettingsDisplayModes");
            choose.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Same(fx.Vm.SelectedGame, asked);
            return 0;
        });
    }

    // B2: the status bar names the runtime actually running.
    [Theory]
    [InlineData("en-US", "native Avalonia")]
    [InlineData("pt-BR", "Avalonia nativo")]
    public void B2_TheRuntimeText_NamesTheRunningDotNet(string language, string tail)
    {
        UiLocalizationService.Apply(language);
        Assert.Equal($".NET {Environment.Version.Major} / {tail}", MainWindowViewModel.RuntimeText);
    }

    // S1: the wiki-name box compares against what it last saved, not the game it started with.
    [Fact]
    public async Task S1_TheWikiName_CanBeSavedThenCleared_InTheSameCog()
    {
        using var fx = await ViewModelFixture.StartAsync([SteamGame("Wiki Quest")]);
        fx.Vm.SelectedGame = fx.Vm.AllLibraryGames.Single(g => g.Name == "Wiki Quest");
        await fx.WhenSelectionProbeIdleAsync(TimeSpan.FromSeconds(60));
        var game = fx.Vm.SelectedGame!;
        using var ui = new UiThreadStandIn();
        await ui.RunAsync<int>(async () =>
        {
        var box = ComponentCogExtras.Wrap(new Border(), fx.Vm, ManagedComponentKind.RenoDX).GetLogicalDescendants().OfType<TextBox>().Single(b => b.Name == "RdxWikiName");
        void Enter() => box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });

        box.Text = "Wiki Quest Remastered";
        Enter();
        await Until(() => Edit(fx, game)?.WikiName == "Wiki Quest Remastered", "the name is saved");
        await fx.WhenSelectionProbeIdleAsync(TimeSpan.FromSeconds(60));
        box.Text = "";
        Enter();
        await Until(() => Edit(fx, game)?.WikiName is null, "clearing it clears the override");
        await Settled(fx);
        return 0;
        });
    }

    // S2: a row with a version still shows its overrides after it.
    [Theory]
    [InlineData(ManagedComponentKind.REFramework)]
    [InlineData(ManagedComponentKind.LumaFramework)]
    public void S2_AVersionedRow_LeftOutOfUpdateAll_SaysSoAfterItsVersion(ManagedComponentKind kind)
    {
        var component = new ManagedComponent
        {
            Kind = kind, DisplayName = kind.ToString(), Availability = ComponentAvailability.Installed, ManagedByRhi = true,
            InstalledVersion = "1.2.3", UpdateExclusion = UpdateExclusion.ThisGame
        };
        var row = new ComponentRowViewModel(component, null!) { Overrides = ComponentOverrides.For(component, null, null, "Stable") };
        Assert.EndsWith("· 1.2.3 (not in Update All)", row.Status);
    }

    /// <summary>The supported kinds that have no ⚙ to hold the row: Neural Rendering methods and rows of the NR / Extras
    /// sections, whose version lists (Latest follows updates, a pin stays) are their update choice, as upstream.</summary>
    private static readonly HashSet<ManagedComponentKind> NoCog =
    [
        ManagedComponentKind.Dlss5Feeder, ManagedComponentKind.Dlss5Dx11Bridge, ManagedComponentKind.ShortFuse, ManagedComponentKind.Dlss5Tool,
        ManagedComponentKind.GitcUplift, ManagedComponentKind.NrCostScaler, ManagedComponentKind.ReShadeAddonManager,
    ];

    // S3: every supported component's ⚙ has the Update All row, and Exclude is saved.
    [Fact]
    public async Task S3_EverySupportedComponentsCog_HasTheUpdateAllRow_AndExcludeSaves()
    {
        using var fx = await ViewModelFixture.StartAsync([SteamGame("Cog Quest")]);
        fx.Vm.SelectedGame = fx.Vm.AllLibraryGames.Single(g => g.Name == "Cog Quest");
        await fx.WhenSelectionProbeIdleAsync(TimeSpan.FromSeconds(60));
        var game = fx.Vm.SelectedGame!;
        var inclusion = fx.Vm.UpdatePolicy?.Inclusion;
        Assert.NotNull(inclusion);

        Control Cog(ManagedComponentKind kind) => kind switch
        {
            ManagedComponentKind.ReShade or ManagedComponentKind.ReLimiter or ManagedComponentKind.DisplayCommander or ManagedComponentKind.LumaFramework
                => ComponentIniDialog.Build(fx.Vm, kind, kind.ToString(), _ => null).Prepare(),
            ManagedComponentKind.REFramework => ReFrameworkSettingsDialog.Build(fx.Vm.ReFrameworkStorage, game.Name, fx.Vm).Prepare(),
            ManagedComponentKind.DxvkHdr => DxvkHdrSettingsDialog.Build(fx.Vm.DxvkHdr, game.Name, fx.Vm).Prepare(),
            ManagedComponentKind.DofFix or ManagedComponentKind.UltimateAsiLoader => MainWindow.EmptyCog(fx.Vm, kind.ToString(), kind).Prepare(),
            ManagedComponentKind.Hsf => HsfSettingsDialog.Build(fx.Vm, new HsfPresenter(fx.Managed), new HsfState(true, "1", false, HsfRoute.None, false, false, null), null).Prepare(),
            // RenoDX, OptiScaler and the proxy-component dialog (DLSS Enabler, Universal MFG, RTX Encore, MFG Unlock, 20/30 FG
            // Unlock): their template, then the extra cards under it.
            _ => ComponentCogExtras.Wrap(new Border(), fx.Vm, kind),
        };
        foreach (var proxy in Enum.GetValues<ProxyComponentDialogKind>())
            Assert.Contains(ProxyComponentDialogViewModel.ComponentKindOf(proxy), LinuxUpdateAllService.SupportedComponents);

        foreach (var kind in LinuxUpdateAllService.SupportedComponents.Where(k => !NoCog.Contains(k)))
        {
            var combo = Cog(kind).GetLogicalDescendants().OfType<ComboBox>().SingleOrDefault(c => c.Name == "UpdateAll" + kind);
            Assert.True(combo is not null, $"{kind}'s ⚙ has no Update All row");
            combo!.SelectedIndex = 1; // Exclude
            Assert.Contains(kind, inclusion!.ExcludedFor(game));
        }
        Assert.All(NoCog, kind => Assert.Contains(kind, LinuxUpdateAllService.SupportedComponents));
    }

    // R1–R3: DLSS › Updates and options in upstream's order; upstream's section and pointer lines.
    [Fact]
    public async Task R1_R3_UpdatesAndOptions_AndUpstreamsLines()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var view = new RHI.Desktop.Views.Dialogs.SettingsDialogView { DataContext = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null)) };
        StackPanel Section(string key) => view.GetLogicalDescendants().OfType<StackPanel>().Single(p => p.Tag as string == "Section:" + key);
        var options = Section("Dlss").Children.OfType<Border>()
            .Single(b => b.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == "Updates and options"));
        Assert.Equal(["Automatic updates", "Batch deploy"],
            options.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("settingsHead")).Select(t => t.Text));
        var texts = Section("General").GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("DLSS and Streamline updates are in the DLSS / Streamline section.", texts);
        Assert.DoesNotContain(Section("Dlss").GetLogicalDescendants().OfType<TextBlock>(), t => t.Text?.StartsWith("Automatic DLSS", StringComparison.Ordinal) == true);
        Assert.Equal("The RHI overlay over your games, and your achievements on the Spotlight page and in the overlay.",
            SettingsSections.Description(SettingsSections.Overlay));
    }
}
