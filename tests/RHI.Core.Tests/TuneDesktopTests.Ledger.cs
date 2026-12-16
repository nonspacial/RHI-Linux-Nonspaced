using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Tune;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Hdr;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// w15/tune round 1 (Sol S1–S5, review R1/R2): Tune's record is a durable per-step ledger. Each step is on disk before it
/// runs and marked done once it lands; each file Tune changes is recorded by its exact path with the bytes it had before and
/// the hash Tune wrote; Untune works through the ledger one entry at a time and keeps what it couldn't finish.
/// </summary>
public sealed partial class TuneDesktopTests
{
    private static string TuneFile(ViewModelFixture fx) => Path.Combine(fx.ConfigDir, "tune-presets.json");

    /// <summary>The ledger as a restarted RHI would read it from disk.</summary>
    private static TunedGameState? OnDisk(ViewModelFixture fx, DetectedGame game)
    {
        var store = new TunePresetStore();
        store.Load(new TunePresetFile(TuneFile(fx)).Load(out _));
        return store.GameState(LinuxGameLibraryStore.GameKey(game));
    }

    private static string Sha(string path) => FileHash.Sha256Hex(path);

    [Fact]
    public async Task S1_RhiQuitsAfterStepOneLands_TheLedgerOnDiskHasIt_AndUntuneRemovesIt()
    {
        var game = Game("Quits Midway");
        game.GraphicsApi = GraphicsApi.DirectX12;
        var mfg = new MfgUpdateAllTests.UniversalMfgRelease().Add("1.7.0", "MFGUnlocker-", "MFGUnlocker.dll", 0x52);
        var gate = new DownloadGate();
        using var fx = await StartAsync(game, new NvidiaGpuFacts(true, false, "NVIDIA GeForce RTX 4090"), mfg, gate);
        game = fx.Vm.SelectedGame!;
        Assert.True(fx.Managed.SetRtx40MfgPreferences(game, "dinput8.dll").Success);
        var sr = Path.Combine(game.InstallPath!, "nvngx_dlss.dll");
        var srBefore = File.ReadAllBytes(sr);
        var preset = new TunePreset { Id = "t1", Name = "Two steps", DlssSr = "9.9.9" };
        preset.Extras["UniversalMfg"] = "";
        var plan = await fx.Vm.PlanSelectedTuneAsync(game, preset);
        Assert.Empty(plan.Skipped);

        var run = fx.Vm.TuneWithGateAsync(game, preset, plan);
        Assert.True(await Task.Run(() => gate.Reached.Wait(HangGuard)), "the DLSS download never started");

        // RHI "quits" here: what a restart finds is the ledger on disk
        var midway = OnDisk(fx, game);
        Assert.NotNull(midway);
        var mfgStep = Assert.Single(midway!.Entries, e => e.Kind == TuneEntryKind.Component);
        Assert.Equal((TuneEntryState.Done, (int)ManagedComponentKind.Rtx40MfgStandalone), (mfgStep.State, mfgStep.Component));
        Assert.Equal(fx.Records.Find(game, ManagedComponentKind.Rtx40MfgStandalone)!.InstallId, mfgStep.InstallId);
        var dllStep = Assert.Single(midway.Entries, e => e.Kind == TuneEntryKind.Dll);
        Assert.Equal(TuneEntryState.Pending, dllStep.State);
        Assert.Equal(Sha(sr), Assert.Single(dllStep.Files).PreSha256);

        gate.Release.Set();
        await run;
        Restart(fx, game, midway!);

        var untuned = await fx.Vm.UntuneWithGateAsync(game);

        Assert.Empty(untuned!.Failed);
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.Rtx40MfgStandalone));
        Assert.Equal(srBefore, File.ReadAllBytes(sr));
        Assert.Null(fx.Vm.TunedStateFor(game));
    }

    [Fact]
    public async Task S1_RhiQuitsWhileAComponentInstalls_TheLedgerHasItStarted_AndUntuneRemovesWhatLanded()
    {
        var game = Game("Quits Installing");
        game.GraphicsApi = GraphicsApi.DirectX12;
        // A version no other test serves: the payload cache is shared by the test process, and a cached copy needs no download
        var mfg = new MfgUpdateAllTests.UniversalMfgRelease().Add("1.7.3", "MFGUnlocker-", "MFGUnlocker.dll", 0x5A);
        var gate = new DownloadGate();
        using var fx = await StartAsync(game, new NvidiaGpuFacts(true, false, "NVIDIA GeForce RTX 4090"), mfg, mfgGate: gate);
        game = fx.Vm.SelectedGame!;
        Assert.True(fx.Managed.SetRtx40MfgPreferences(game, "dinput8.dll").Success);
        var preset = new TunePreset { Id = "t1", Name = "MFG" };
        preset.Extras["UniversalMfg"] = "";
        var plan = await fx.Vm.PlanSelectedTuneAsync(game, preset);

        var run = fx.Vm.TuneWithGateAsync(game, preset, plan);
        Assert.True(await Task.Run(() => gate.Reached.Wait(HangGuard)), "the MFG download never started");

        // RHI "quits" mid-install: the step is on disk as started, with the identity it will give what it installs
        var midway = OnDisk(fx, game);
        Assert.NotNull(midway);
        var step = Assert.Single(midway!.Entries, e => e.Kind == TuneEntryKind.Component);
        Assert.Equal((TuneEntryState.Pending, (int)ManagedComponentKind.Rtx40MfgStandalone), (step.State, step.Component));
        Assert.False(string.IsNullOrEmpty(step.InstallId)); // the identity its records will carry

        // The install had landed when RHI died, but its "done" never reached the disk
        gate.Release.Set();
        Assert.Empty((await run)!.Failed);
        Assert.NotNull(fx.Records.Find(game, ManagedComponentKind.Rtx40MfgStandalone));
        Restart(fx, game, midway!);

        var untuned = await fx.Vm.UntuneWithGateAsync(game);

        Assert.Empty(untuned!.Failed);
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.Rtx40MfgStandalone));
        Assert.Null(fx.Vm.TunedStateFor(game));
    }

    [Fact]
    public async Task S1_AnUnreadableTuneFile_ChangesNothing()
    {
        var game = Game("Unreadable Ledger");
        using var fx = await StartAsync(game, new NvidiaGpuFacts(true, true, "NVIDIA GeForce RTX 5090"),
            seed: library => File.WriteAllText(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(library.LibraryPath))!, "config", "tune-presets.json"), "{ not json"));
        game = fx.Vm.SelectedGame!;
        var before = Snapshot(fx, game);
        var preset = new TunePreset { Id = "t1", Name = "Any", DlssSr = "9.9.9" };
        preset.Nvidia[TuneItemKeys.FpsLimit] = "60";

        var plan = await fx.Vm.PlanSelectedTuneAsync(game, preset);
        Assert.Equal("tune-presets.json couldn't be read, so RHI won't write over it. Fix or remove the file, then try again.", plan.Blocker);
        var forced = TunePlanner.Build(preset, new TuneGameFacts { Dlls = { [TuneDllSlots.Sr] = new(true, "310.4.0.0", ["9.9.9"]) }, FpsLimitOffered = true });
        var outcome = await fx.Vm.TuneWithGateAsync(game, preset, forced);

        Assert.Empty(outcome!.Done);
        Assert.Equal([plan.Blocker!], outcome.Failed); // refused up front, not at a step's first save
        Assert.Equal(before, Snapshot(fx, game));
        Assert.False(Directory.Exists(Path.Combine(fx.DataDir, "tune-backups")), "no backup taken: nothing started");
        Assert.Equal("{ not json", File.ReadAllText(TuneFile(fx)));
    }

    [Fact]
    public async Task S2_TwoCopies_TheOneTheUserReplaced_EvenWithTheSameVersion_IsLeft_TheOtherGoesBack()
    {
        var game = Game("Two Copies");
        var engine = Directory.CreateDirectory(Path.Combine(game.InstallPath!, "Engine")).FullName;
        var second = Path.Combine(engine, "nvngx_dlss.dll");
        File.WriteAllBytes(second, DlssAutoFollowServiceTests.Pe("310.4.0.0"));
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        var first = Path.Combine(game.InstallPath!, "nvngx_dlss.dll");
        var firstBefore = File.ReadAllBytes(first);
        var preset = new TunePreset { Id = "t1", Name = "SR", DlssSr = "9.9.9" };
        var outcome = await fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset));
        Assert.Empty(outcome!.Failed);
        Assert.Equal(2, fx.Vm.TunedStateFor(game)!.Entries.Single(e => e.Kind == TuneEntryKind.Dll).Files.Count);

        // The user's own build of the same version, bytes of its own; its version string written NVIDIA's way ("9,9,9,0")
        var mine = PeVersionReaderTests.BuildVersionedPe("9,9,9,0", "9,9,9,0", size: 80_000).Concat(new byte[] { 1, 2, 3 }).ToArray();
        File.WriteAllBytes(second, mine);
        fx.Vm.Session.Invalidate(game);

        var untuned = await fx.Vm.UntuneWithGateAsync(game);

        Assert.Equal(firstBefore, File.ReadAllBytes(first));
        Assert.False(File.Exists(first + ".original"));
        Assert.Equal(mine, File.ReadAllBytes(second));
        Assert.Equal(["DLSS Super Resolution (Engine/nvngx_dlss.dll) left on 9.9.9.0 (changed since tuning)"], untuned!.Failed); // dotted, as the DLSS section shows it
        Assert.Equal(["DLSS Super Resolution put back"], untuned.Done); // the copy that went back is said too
        Assert.Null(fx.Vm.TunedStateFor(game)); // the user's change is kept on purpose: nothing left to do
    }

    [Fact]
    public async Task S3_EachCopy_GetsItsOwnBytesBack_AndAnOriginalFromBeforeIsUntouched_WithNoDownload()
    {
        var game = Game("Mixed Copies");
        var engine = Directory.CreateDirectory(Path.Combine(game.InstallPath!, "Engine")).FullName;
        var swapped = Path.Combine(game.InstallPath!, "nvngx_dlss.dll"); // already swapped before Tune: 310.4 over the game's 310.1
        File.WriteAllBytes(swapped + ".original", DlssAutoFollowServiceTests.Pe("310.1.0.0"));
        var plain = Path.Combine(engine, "nvngx_dlss.dll");
        var plainBytes = DlssAutoFollowServiceTests.Pe("310.2.0.0").Concat(new byte[] { 9 }).ToArray(); // a modded build
        File.WriteAllBytes(plain, plainBytes);
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        var swappedBytes = File.ReadAllBytes(swapped);
        var originalBytes = File.ReadAllBytes(swapped + ".original");
        var preset = new TunePreset { Id = "t1", Name = "SR", DlssSr = "9.9.9" };
        Assert.Empty((await fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset)))!.Failed);
        Assert.Equal("9.9.9.0", PeVersionReader.Read(plain)?.FileVersion);

        var untuned = await fx.Vm.UntuneWithGateAsync(game);

        Assert.Empty(untuned!.Failed);
        Assert.Equal(swappedBytes, File.ReadAllBytes(swapped));
        Assert.Equal(originalBytes, File.ReadAllBytes(swapped + ".original"));
        Assert.Equal(plainBytes, File.ReadAllBytes(plain));
        Assert.False(File.Exists(plain + ".original"));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(fx.DataDir, "tune-backups"), "*", SearchOption.AllDirectories)); // copies released
    }

    [Fact]
    public async Task S4_AStepThatFails_StaysInTheLedger_AndASecondUntuneFinishesIt()
    {
        var game = Game("Retry");
        using var fx = await StartAsync(game, new NvidiaGpuFacts(true, true, "NVIDIA GeForce RTX 5090"));
        game = fx.Vm.SelectedGame!;
        var preset = new TunePreset { Id = "t1", Name = "FPS" };
        preset.Nvidia[TuneItemKeys.FpsLimit] = "60";
        Assert.Empty((await fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset)))!.Failed);

        File.SetUnixFileMode(fx.DataDir, UnixFileMode.UserRead | UnixFileMode.UserExecute); // the library file can't be saved now
        TuneOutcome? first;
        try { first = await fx.Vm.UntuneWithGateAsync(game); }
        finally { File.SetUnixFileMode(fx.DataDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }

        Assert.NotEmpty(first!.Failed);
        var kept = Assert.Single(fx.Vm.TunedStateFor(game)!.Entries);
        Assert.Equal(TuneEntryState.Done, kept.State); // the install phase stays as it was (Sol r2 S11)
        Assert.NotNull(kept.Problem); // the last Untune's result, apart from it
        Assert.True(fx.Vm.SelectedGameTuned);

        var second = await fx.Vm.UntuneWithGateAsync(game);

        Assert.Empty(second!.Failed);
        Assert.Null(fx.Vm.TunedStateFor(game));
        Assert.False(fx.Library.Load().FpsLimits?.ContainsKey(LinuxGameLibraryStore.GameKey(game)) == true);
    }

    [Fact]
    public async Task S5_AComponentUpdatedSinceTuning_IsStillTunes_AndUntuneRemovesIt()
    {
        var game = Game("Updated Since");
        game.GraphicsApi = GraphicsApi.DirectX12;
        var mfg = new MfgUpdateAllTests.UniversalMfgRelease().Add("1.7.0", "MFGUnlocker-", "MFGUnlocker.dll", 0x52);
        using var fx = await StartAsync(game, new NvidiaGpuFacts(true, false, "NVIDIA GeForce RTX 4090"), mfg);
        game = fx.Vm.SelectedGame!;
        Assert.True(fx.Managed.SetRtx40MfgPreferences(game, "dinput8.dll").Success);
        var preset = new TunePreset { Id = "t1", Name = "MFG" };
        preset.Extras["UniversalMfg"] = "";
        Assert.Empty((await fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset)))!.Failed);
        var installId = fx.Records.Find(game, ManagedComponentKind.Rtx40MfgStandalone)!.InstallId;
        Assert.False(string.IsNullOrEmpty(installId));

        mfg.Add("1.8.0", "MFGUnlocker-", "MFGUnlocker.dll", 0x53);
        var updated = await fx.Managed.UpdateRtx40MfgAsync(game);
        Assert.True(updated.Success, updated.Message);
        Assert.Equal("1.8.0", fx.Records.Find(game, ManagedComponentKind.Rtx40MfgStandalone)!.Version);
        Assert.Equal(installId, fx.Records.Find(game, ManagedComponentKind.Rtx40MfgStandalone)!.InstallId); // an update keeps the identity

        var untuned = await fx.Vm.UntuneWithGateAsync(game);

        Assert.Empty(untuned!.Failed);
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.Rtx40MfgStandalone));
    }

    [Fact]
    public async Task R1_AnNvidiaSaveThatFails_IsReportedAndNeverMarksTheGameTuned()
    {
        var game = Game("Save Fails");
        using var fx = await StartAsync(game, new NvidiaGpuFacts(true, true, "NVIDIA GeForce RTX 5090"));
        game = fx.Vm.SelectedGame!;
        var preset = new TunePreset { Id = "t1", Name = "Override", DlssFg = TuneDll.DriverOverride };
        preset.Nvidia[TuneItemKeys.SrPreset] = "13";
        var plan = await fx.Vm.PlanSelectedTuneAsync(game, preset);

        File.SetUnixFileMode(fx.DataDir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        TuneOutcome? outcome;
        try { outcome = await fx.Vm.TuneWithGateAsync(game, preset, plan); }
        finally { File.SetUnixFileMode(fx.DataDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }

        Assert.Empty(outcome!.Done);
        Assert.NotEmpty(outcome.Failed);
        Assert.DoesNotContain(outcome.Done, l => l.Contains("NVIDIA Override", StringComparison.Ordinal));
        Assert.Null(fx.Vm.TunedStateFor(game));
        Assert.Null(OnDisk(fx, game));
    }

    [Fact]
    public async Task S8_ACustomDllUpdateWhileTheGateIsHeld_LandsOnceTheGateIsFree()
    {
        var game = Game("Gate Held");
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        var source = Path.Combine(fx.Vm.CustomDlls.EnsureFolder(), "SpecialK64.dll");
        File.WriteAllBytes(source, CustomDllDeploymentServiceTests.Dll(0x8664, 0x51));
        Assert.Contains("dxgi.dll", Assert.Single(await fx.Vm.ApplyCustomDllsAsync(game, [new RHI.Desktop.ViewModels.CustomDllChoice("SpecialK64.dll", true, "dxgi.dll")])));
        var target = Path.Combine(game.BinaryDirectory!, "dxgi.dll");
        var newer = CustomDllDeploymentServiceTests.Dll(0x8664, 0x52);
        File.WriteAllBytes(source, newer);

        var hold = fx.Vm.Operations.TryBegin("held by another operation")!;
        Assert.Null(await fx.Vm.RunCustomDllUpdatePassAsync()); // busy: kept for later, not dropped
        Assert.NotEqual(newer, File.ReadAllBytes(target));
        hold.Dispose();

        for (var i = 0; i < 400 && !File.ReadAllBytes(target).AsSpan().SequenceEqual(newer); i++) await Task.Delay(25);
        Assert.Equal(newer, File.ReadAllBytes(target));
    }
}
