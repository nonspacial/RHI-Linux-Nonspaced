using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// w14/extras-fg-2 (#281, upstream 2.8.9–2.9.4): 20/30 FG Unlock and Universal MFG Unlocker are offered on every graphics
/// card, as upstream's Extras rows are (upstream reads the card only for HSF and the BFI presenter). The mod 0.4.x finds
/// an RTX 20 or 30 card itself, so RTX 30 owners are no longer sent to Universal MFG, and neither row's note names a card
/// generation the user never picked.
/// </summary>
[Collection(UiLanguageCollection.Name)]
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class FgUnlockGpuGenerationTests
{
    public static TheoryData<RtxGeneration> Cards => new() { RtxGeneration.Rtx20, RtxGeneration.Rtx30, RtxGeneration.Rtx40, RtxGeneration.Rtx50, RtxGeneration.Unknown };

    /// <summary>A Proton DX12 x64 game with its own Streamline DLSS Frame Generation (what both unlocks need).</summary>
    private static DetectedGame StreamlineFgGame(ViewModelFixture fx, string name)
    {
        var bin = Path.Combine(fx.Root, "games", name, "bin");
        var prefix = Path.Combine(fx.Root, "games", name, "pfx");
        Directory.CreateDirectory(bin);
        Directory.CreateDirectory(prefix);
        PeArchitectureDetectorTests.WritePe(Path.Combine(bin, "Game.exe"), 0x8664, 4096);
        File.WriteAllBytes(Path.Combine(bin, "nvngx_dlssg.dll"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(bin, "sl.interposer.dll"), [1, 2, 3]);
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n");
        return new DetectedGame
        {
            Name = name, InstallPath = Path.GetDirectoryName(bin)!, BinaryDirectory = bin, ExecutablePath = Path.Combine(bin, "Game.exe"),
            PrefixPath = prefix, Runner = "Wine", Source = "Test", GraphicsApi = GraphicsApi.DirectX12
        };
    }

    private static IReadOnlyList<ManagedComponent> Decorated(ViewModelFixture fx, DetectedGame game)
    {
        var files = Directory.EnumerateFiles(game.InstallPath!, "*", SearchOption.AllDirectories).ToArray();
        var components = ComponentProbe.Probe(game, files);
        fx.Managed.Decorate(game, components);
        return components;
    }

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task BothUnlocks_AreOfferedOnEveryCard_WithNotesThatNameNoCardGeneration(RtxGeneration card)
    {
        using var fx = await ViewModelFixture.StartAsync([], nvidiaGpu: () => NrGpuTestKit.Facts(card));
        var game = StreamlineFgGame(fx, "Card " + (int)card);
        // An RTX 30 owner's saved choice from before #281 (the old ⚙ offered "RTX 30 Series").
        if (card == RtxGeneration.Rtx30)
            Assert.True(fx.Managed.SetDlssg2030Preferences(game, Dlssg2030UnlockDeploymentService.GpuGenRtx30, "version.dll").Success);

        var components = Decorated(fx, game);
        var fg2030 = components.Single(c => c.Kind == ManagedComponentKind.Dlssg2030Unlock);
        var umfg = components.Single(c => c.Kind == ManagedComponentKind.Rtx40MfgStandalone);

        Assert.Equal(ComponentAvailability.Available, fg2030.Availability);
        Assert.True(fg2030.ActionAllowed, fg2030.Note);
        Assert.Equal(Dlssg2030UnlockDeploymentService.AvailableNotePrefix + "version.dll", fg2030.Note);
        Assert.Equal(ComponentAvailability.Available, umfg.Availability);
        Assert.True(umfg.ActionAllowed, umfg.Note);
        Assert.Equal(Rtx40MfgStandaloneDeploymentService.AvailableNotePrefix + "version.dll", umfg.Note);
        foreach (var note in new[] { fg2030.Note!, umfg.Note! })
        {
            Assert.DoesNotContain("RTX 40 ·", note, StringComparison.Ordinal);
            Assert.DoesNotContain("RTX 30 ·", note, StringComparison.Ordinal);
            Assert.DoesNotContain("legacy", note, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("legado", note, StringComparison.OrdinalIgnoreCase);
        }
    }
}
