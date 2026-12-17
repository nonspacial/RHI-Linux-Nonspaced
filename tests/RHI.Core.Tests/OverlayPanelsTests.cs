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
