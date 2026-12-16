using Avalonia;
using Avalonia.Controls;
using RHI.Core.Models;
using RHI.Desktop.ViewModels;
using RHI.Desktop.Views.Overlay;
using RHI.Platform.Linux.Displays;
using RHI.Platform.Linux.Overlay;
using RHI.Platform.Linux.Spotlight;
using Tmds.DBus.Protocol;

namespace RHI.Core.Tests;

/// <summary>
/// w15/overlay (#403, upstream OverlayWindow.Panels / .Display): the overlay's panels — DLSS values that wrap as whole parts
/// with no line starting at a separator (#195), the HDR tile's monitor (the output under the overlay), the Battery tile
/// only with a battery (UPower), upstream's preset names, Total playtime from Steam's total else RHI's own count, and the
/// Links card's pages.
/// </summary>
public sealed class OverlayPanelsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-overlay-panels-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private sealed class Fixed(double width) : Control
    {
        protected override Size MeasureOverride(Size availableSize) => new(width, 20);
    }

    [Fact]
    public void DlssValue_WrapsWholeParts_AndNoLineStartsWithASeparator()
    {
        var panel = new SeparatedWrapPanel();
        foreach (var w in new double[] { 100, 20, 260, 20, 10 }) panel.Children.Add(new Fixed(w)); // part · part · part
        panel.Measure(new Size(300, double.PositiveInfinity));
        var size = panel.Place(300);
        // "310.9.16 · NVIDIA recommended preset" does not fit on one line: the second part starts line 2 without its "·"
        var placed = panel.Placed.ToDictionary(p => p.Index, p => p.Rect);
        Assert.False(placed.ContainsKey(1));
        Assert.Equal(0, placed[2].X);
        Assert.True(placed[2].Y > 0);
        Assert.Equal(placed[2].Y, placed[4].Y); // "· 75% scale" fits after it
        Assert.True(placed.ContainsKey(3));
        Assert.Equal(2, panel.Placed.Count(p => p.Rect.X == 0)); // two lines, each starting with a part
        Assert.True(size.Height > 20);
    }

    [Fact]
    public void HdrTile_ReadsTheOutputUnderTheOverlay_ElseTheMainOne()
    {
        static KScreenOutput Output(int id, string name, int x, bool hdr, int priority) => new()
        {
            Id = id, Name = name, Enabled = true, Connected = true, Priority = priority, X = x, Y = 0, HdrOn = hdr, HdrCapable = true,
            Modes = [new KScreenMode("1", 2560, 1440, 144)], CurrentModeId = "1",
        };
        var outputs = new[] { Output(1, "DP-1", 0, false, 1), Output(2, "HDMI-A-1", 2560, true, 2) };
        Assert.Equal("HDMI-A-1", OverlayWindow.OutputAt(outputs, 2560, 0)!.Name);
        Assert.Equal("DP-1", OverlayWindow.OutputAt(outputs, 10, 10)!.Name);
        Assert.Equal("DP-1", OverlayWindow.OutputAt(outputs, -5000, 0)!.Name); // nowhere: the main display
    }

    [Fact]
    public void BatteryTile_OnlyWithABattery_AndSaysWhenItCharges()
    {
        Dictionary<string, VariantValue> Props(bool present, uint type, double pct, uint state) => new()
        {
            ["IsPresent"] = present, ["Type"] = type, ["Percentage"] = pct, ["State"] = state,
        };
        Assert.Null(UPowerBattery.From(Props(false, 2, 0, 0)));     // a desktop PC: UPower's display device has no battery
        Assert.Null(UPowerBattery.From(Props(true, 1, 100, 0)));    // a line-power device, not a battery
        Assert.Equal((76, true), UPowerBattery.From(Props(true, 2, 75.6, 1)));
        Assert.Equal((40, false), UPowerBattery.From(Props(true, 2, 40, 2)));
    }

    [Fact]
    public void Backdrop_IsTwoLayers_ThePagesLightDimOverAThinBackdropOnlyWhileTheGameIsBlurred()
    {
        Assert.Equal(0x40 / 255.0, OverlayBackdrop.PageAlpha);
        Assert.True(OverlayBackdrop.Blurred(WindowTransparencyLevel.Blur, blurEffectLoaded: true));
        Assert.False(OverlayBackdrop.Blurred(WindowTransparencyLevel.Blur, blurEffectLoaded: false)); // KWin offers blur, its effect is off
        Assert.False(OverlayBackdrop.Blurred(WindowTransparencyLevel.Transparent, blurEffectLoaded: true));
        Assert.Equal(0x52 / 255.0, OverlayBackdrop.BackdropAlpha(WindowTransparencyLevel.Blur, blurred: true));
        // Without a blur the page is opaque: at upstream's 0xB0 (about 0xC4 with the page) the game's text read through
        Assert.Equal(1.0, OverlayBackdrop.BackdropAlpha(WindowTransparencyLevel.Blur, blurred: false)); // effect off
        Assert.Equal(1.0, OverlayBackdrop.BackdropAlpha(WindowTransparencyLevel.Transparent, blurred: false));
        Assert.Equal(1.0, OverlayBackdrop.BackdropAlpha(WindowTransparencyLevel.None, blurred: false));
        // With a blur the two layers cover about 0x7D of the game (a light dim over the blurred game)
        var covered = 1 - (1 - OverlayBackdrop.BackdropAlpha(WindowTransparencyLevel.Blur, true)) * (1 - OverlayBackdrop.PageAlpha);
        Assert.InRange(covered * 255, 0x7C, 0x7F);
    }

    [Fact]
    public void Presets_HaveUpstreamsNames()
    {
        Assert.Equal("Default preset", OverlayWindow.PresetText(0));
        Assert.Equal("NVIDIA recommended preset", OverlayWindow.PresetText(0x00FFFFFF));
        Assert.Equal("Preset K", OverlayWindow.PresetText(11));
        Assert.Equal("Preset 0x1F", OverlayWindow.PresetText(0x1F));
    }

    [Fact]
    public void TotalPlaytime_IsSteamsTotal_ElseRhisOwnCount()
    {
        var store = new PlaySessionStore(Path.Combine(_root, "play_sessions.json"), () => new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc));
        Assert.Null(store.SteamTotalMinutes(570));
        Assert.Null(store.CountedByRhi("steam:570"));
        store.SyncSteam(new Dictionary<int, SteamAppTimes> { [570] = new SteamAppTimes(754, null) });
        Assert.Equal(754, store.SteamTotalMinutes(570));
        store.Add("manual:/games/x", TimeSpan.FromMinutes(25));
        var counted = store.CountedByRhi("manual:/games/x");
        Assert.Equal(TimeSpan.FromMinutes(25), counted!.Value.Time);
    }

    [Fact]
    public async Task Links_AreTheGamesPages_WithSteamCommunity_AndHttpsOnly()
    {
        var root = Directory.CreateDirectory(Path.Combine(_root, "Linked")).FullName;
        var game = new DetectedGame { Name = "Linked", InstallPath = root, Source = "Steam", SteamAppId = 4000, Runner = "Proton",
            ManifestGameNote = "Use the borderless mode.", ManifestGameNoteUrl = "http://example.invalid/notes" };
        using var fx = await ViewModelFixture.StartAsync([game]);
        var links = fx.Vm.OverlayLinks(fx.Vm.AllLibraryGames.Single());
        Assert.Contains(("Steam Community", "https://steamcommunity.com/app/4000"), links);
        Assert.DoesNotContain(links, l => !l.Url.StartsWith("https://", StringComparison.Ordinal)); // the http notes link is left out
        Assert.DoesNotContain(links, l => l.Label.Contains("HDR", StringComparison.Ordinal)); // upstream's card has no HDR database

        // Upstream's order and labels (fix round 1, C3); in Luma mode the RenoDX notes and the Luma notes are both linked
        var mods = new OverlayModInfo("RenoDX text", "Luma text", "https://github.com/x/notes", "https://luma.example/notes", "https://discord.gg/x", LumaMode: true);
        Assert.Equal(["Steam Community", "RenoDX notes", "Luma notes", "Discord"], fx.Vm.OverlayLinks(fx.Vm.AllLibraryGames.Single(), mods).Select(l => l.Label));
        Assert.Equal(["Steam Community", "Mod notes", "Discord"],
            fx.Vm.OverlayLinks(fx.Vm.AllLibraryGames.Single(), mods with { LumaMode = false }).Select(l => l.Label));

        // The Mod notes card: the RenoDX notes as RenoDX's ⓘ dialog finds them (here the manifest's note); no Luma outside Luma mode
        var info = await fx.Vm.OverlayModInfoAsync(fx.Vm.AllLibraryGames.Single());
        Assert.Equal("Use the borderless mode.", info.RenoDxNotes);
        Assert.Null(info.LumaNotes);
        Assert.False(info.LumaMode);
        Assert.Equal("Display Commander", MainWindowViewModel.OverlayComponentName(ManagedComponentKind.DisplayCommander));
        Assert.Equal("Luma", MainWindowViewModel.OverlayComponentName(ManagedComponentKind.LumaFramework));
    }
}
