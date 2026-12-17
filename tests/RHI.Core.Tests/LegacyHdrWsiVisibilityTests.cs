using System.ComponentModel;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Hdr;

namespace RHI.Core.Tests;

/// <summary>
/// #250: the Legacy HDR WSI tick is offered only where the probed host needs the layer (NVIDIA driver older than 595):
/// hidden — not disabled — on a newer or unread driver and while the host is not probed yet, shown once a probe says it
/// is needed (the view re-reads it). The plan's note says plainly when a saved tick is not used (EN + PT-BR).
/// </summary>
[Collection(UiLanguageCollection.Name)]
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class LegacyHdrWsiVisibilityTests : IDisposable
{
    private readonly LegacyHdrWsiViewModelTests _games = new();

    public void Dispose() => _games.Dispose();

    [Theory]
    [InlineData("580.95.05", true)]
    [InlineData("594.99", true)]
    [InlineData("595.44.02", false)]
    [InlineData("615.78.08", false)]
    [InlineData(null, false)]
    public void TheHost_DecidesWhetherTheTickIsOffered(string? driver, bool offered)
    {
        var service = LegacyHdrWsiPlanTests.Service(driver);
        Assert.Equal(offered, LinuxHdrLaunchProfileService.OffersLegacyWsi(service.ProbeHost()));
        Assert.False(LinuxHdrLaunchProfileService.OffersLegacyWsi(LinuxHdrHostSnapshot.NotProbed));
        // Probed=false wins even if a snapshot claimed the layer is needed.
        Assert.False(LinuxHdrLaunchProfileService.OffersLegacyWsi(LinuxHdrHostSnapshot.NotProbed with { LegacyWsiLikelyRequired = true }));
    }

    public static TheoryData<string?, string, string> PastedTexts()
    {
        var data = new TheoryData<string?, string, string>();
        foreach (var driver in new[] { LegacyHdrWsiViewModelTests.Modern, LegacyHdrWsiViewModelTests.Older, null })
            foreach (var (source, command) in new[]
                     {
                         ("Steam", "steam -applaunch 1449560"),
                         ("Heroic/Epic", "xdg-open 'heroic://launch?appName=Fortnite&runner=legendary'"),
                         ("Lutris", "lutris 'lutris:rungame/game'"),
                         ("Manual", "flatpak run com.usebottles.bottles -b Games -p Game")
                     })
                data.Add(driver, source, command);
        return data;
    }

    [Fact]
    public async Task TheTick_IsHiddenUntilTheHostIsProbed_AndShowsWhenTheProbeArrives()
    {
        // The second card's analysis probes the host on a worker; the probe is held until the test lets it go.
        var held = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var hold = false;
        string? Driver()
        {
            if (Volatile.Read(ref hold))
            {
                held.Set();
                release.Wait(LegacyHdrWsiViewModelTests.HangGuard);
            }
            return LegacyHdrWsiViewModelTests.Older;
        }
        var first = _games.Game("Control Quest", "direct");
        var second = _games.Game("Metro Quest", "steam");
        using var fx = await LegacyHdrWsiViewModelTests.StartAsync([first, second], driver: null, new LegacyHdrWsiViewModelTests.RecordingLauncher(),
            s => LegacyHdrWsiViewModelTests.Seed(s, second, LinuxHdrModes.Gamescope), nvidiaVersion: Driver);
        var runtime = fx.Vm.Runtime;
        Assert.True(runtime.ShowHdrLegacyWsi); // the start-up probe said the layer is needed

        var raised = 0;
        void OnChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(runtime.ShowHdrLegacyWsi)) Interlocked.Increment(ref raised);
        }
        runtime.PropertyChanged += OnChanged;
        var analysed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnCompleted(AnalysisOutcome outcome)
        {
            if (outcome.Game.Name == second.Name) analysed.TrySetResult();
        }
        fx.Vm.Session.Completed += OnCompleted;
        try
        {
            // Forget the start-up probe: the second card has no analysis yet, so nothing about the host is known.
            runtime.LastHdrHost = null;
            Volatile.Write(ref hold, true);
            fx.Vm.SelectedGame = fx.Vm.Games.Single(g => g.Game.Name == second.Name).Game;
            Assert.True(held.Wait(LegacyHdrWsiViewModelTests.HangGuard), "the analysis never probed the host");
            Assert.False(runtime.ShowHdrLegacyWsi);
            Assert.True(runtime.HdrLegacyWsi); // loaded from the profile, not cleared while hidden
            Assert.DoesNotContain("ENABLE_HDR_WSI", runtime.HdrLaunchOptions, StringComparison.Ordinal);

            raised = 0;
            Volatile.Write(ref hold, false);
            release.Set();
            await analysed.Task.WaitAsync(LegacyHdrWsiViewModelTests.HangGuard);
            await fx.WhenSelectionProbeIdleAsync(LegacyHdrWsiViewModelTests.HangGuard);

            Assert.True(runtime.ShowHdrLegacyWsi);
            Assert.True(Volatile.Read(ref raised) > 0, "the view was never told the tick now shows");
            Assert.StartsWith("ENABLE_HDR_WSI=1 ", runtime.HdrLaunchOptions, StringComparison.Ordinal);
        }
        finally
        {
            runtime.PropertyChanged -= OnChanged;
            fx.Vm.Session.Completed -= OnCompleted;
            release.Set();
        }
    }
}
