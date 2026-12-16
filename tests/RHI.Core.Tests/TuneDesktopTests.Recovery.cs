using RHI.Desktop.Views;
using Avalonia.LogicalTree;
using Avalonia.Controls;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Desktop.Cli;
using RHI.Desktop.Tune;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Hdr;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// w15/tune round 2 (Sol r2 S9–S15): a step written down before it runs says exactly what it will own (the install identity
/// its records carry, the digest its swap writes), and Untune recovers a step RHI stopped in by matching those against
/// what is there, never by timing. The ledger is one transaction under an flock, and pre-Tune copies never leak.
/// </summary>
public sealed partial class TuneDesktopTests
{
    /// <summary>RHI started again with <paramref name="ledger"/> on disk for the game (as it was when RHI stopped).</summary>
    private static void Restart(ViewModelFixture fx, DetectedGame game, TunedGameState ledger)
    {
        var file = new TunePresetFile(TuneFile(fx));
        var data = file.Load(out _) ?? new TuneData();
        data.Games[LinuxGameLibraryStore.GameKey(game)] = ledger;
        file.Save(data);
        fx.Vm.TunePresets.Load(data);
    }

    private static IEnumerable<string> BackupFiles(ViewModelFixture fx)
    {
        var root = Path.Combine(fx.DataDir, "tune-backups");
        return Directory.Exists(root) ? Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories) : [];
    }

    /// <summary>A record as an install writes it: one file in the game folder, carrying <paramref name="installId"/>.</summary>
    private static void Seed(ViewModelFixture fx, DetectedGame game, ManagedComponentKind kind, string file, string installId)
    {
        var path = Path.Combine(game.InstallPath!, file);
        File.WriteAllText(path, kind + " as RHI wrote it");
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = kind, BinaryDirectory = game.InstallPath!,
            Files = [new LinuxDeployedFile { Path = path, Sha256 = Sha(path) }], InstallId = installId,
        });
    }

    [Fact]
    public async Task S9_RhiQuitsMidInstall_TheUserInstallsItFromItsRowAfterTheRestart_AndUntuneLeavesTheirs()
    {
        var game = Game("Installed After");
        game.GraphicsApi = GraphicsApi.DirectX12;
        var mfg = new MfgUpdateAllTests.UniversalMfgRelease().Add("1.7.4", "MFGUnlocker-", "MFGUnlocker.dll", 0x5B);
        var gate = new DownloadGate { Fail = true };
        using var fx = await StartAsync(game, new NvidiaGpuFacts(true, false, "NVIDIA GeForce RTX 4090"), mfg, mfgGate: gate);
        game = fx.Vm.SelectedGame!;
        Assert.True(fx.Managed.SetRtx40MfgPreferences(game, "dinput8.dll").Success);
        var preset = new TunePreset { Id = "t1", Name = "MFG" };
        preset.Extras["UniversalMfg"] = "";

        var run = fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset));
        Assert.True(await Task.Run(() => gate.Reached.Wait(HangGuard)), "the MFG download never started");
        var midway = OnDisk(fx, game)!; // RHI "quits" here
        var step = Assert.Single(midway.Entries);
        Assert.Equal(TuneEntryState.Pending, step.State);
        Assert.False(string.IsNullOrEmpty(step.InstallId)); // the identity its records will carry, on disk before it runs
        gate.Release.Set();
        await run; // the download is cut off: nothing of Tune's landed
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.Rtx40MfgStandalone));

        // After the restart the user installs it from its row, then clicks Untune
        Restart(fx, game, midway);
        gate.Fail = false;
        var theirs = await fx.Managed.InstallAsync(game, ManagedComponentKind.Rtx40MfgStandalone, []);
        Assert.True(theirs.Success, theirs.Message);
        Assert.Empty(TunePlanner.DescribeUndo(fx.Vm.UntunePreviewFor(game)!)); // the confirmation offers no "Remove" for theirs

        var untuned = await fx.Vm.UntuneWithGateAsync(game);

        Assert.Empty(untuned!.Failed);
        Assert.NotNull(fx.Records.Find(game, ManagedComponentKind.Rtx40MfgStandalone)); // theirs stays
        Assert.Null(fx.Vm.TunedStateFor(game)); // Tune's step never landed: nothing left to undo
        var summary = TuneDialogs.SummaryBody(untuned, [], tuning: false);
        Assert.Contains(summary.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "Nothing to put back"); // never an empty dialog
    }

    [Fact]
    public async Task S9_AnInstallThatLanded_CarriesTheStepsIdentity_SoUntuneRemovesIt()
    {
        var game = Game("Landed Before Done");
        game.GraphicsApi = GraphicsApi.DirectX12;
        var mfg = new MfgUpdateAllTests.UniversalMfgRelease().Add("1.7.5", "MFGUnlocker-", "MFGUnlocker.dll", 0x5C);
        using var fx = await StartAsync(game, new NvidiaGpuFacts(true, false, "NVIDIA GeForce RTX 4090"), mfg);
        game = fx.Vm.SelectedGame!;
        Assert.True(fx.Managed.SetRtx40MfgPreferences(game, "dinput8.dll").Success);
        TunedGameState? atCrash = null;
        fx.Vm.TuneCheckpointForTesting = point => { if (point == "installed") atCrash = OnDisk(fx, game); };
        var preset = new TunePreset { Id = "t1", Name = "MFG" };
        preset.Extras["UniversalMfg"] = "";
        Assert.Empty((await fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset)))!.Failed);
        fx.Vm.TuneCheckpointForTesting = null;
        var pending = Assert.Single(atCrash!.Entries);
        Assert.Equal(TuneEntryState.Pending, pending.State);
        Assert.Equal(pending.InstallId, fx.Records.Find(game, ManagedComponentKind.Rtx40MfgStandalone)!.InstallId); // the id it was given before

        Restart(fx, game, atCrash); // RHI died after the install landed, before "done" reached the disk
        Assert.Equal(["Remove Universal MFG Unlocker"], TunePlanner.DescribeUndo(fx.Vm.UntunePreviewFor(game)!));
        var untuned = await fx.Vm.UntuneWithGateAsync(game);

        Assert.Empty(untuned!.Failed);
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.Rtx40MfgStandalone));
        Assert.Null(fx.Vm.TunedStateFor(game));
    }

    [Fact]
    public async Task S10_ACrashAfterTheSwap_ThenTheUserReplacesTheFile_UntuneLeavesTheirs()
    {
        var game = Game("Swap Crash");
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        var sr = Path.Combine(game.InstallPath!, "nvngx_dlss.dll");
        TunedGameState? atCrash = null;
        fx.Vm.TuneCheckpointForTesting = point => { if (point == "dll-swapped") atCrash = OnDisk(fx, game); };
        var preset = new TunePreset { Id = "t1", Name = "SR", DlssSr = "9.9.9" };
        Assert.Empty((await fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset)))!.Failed);
        fx.Vm.TuneCheckpointForTesting = null;
        var entry = Assert.Single(atCrash!.Entries);
        Assert.Equal(TuneEntryState.Pending, entry.State);
        var file = Assert.Single(entry.Files);
        Assert.Null(file.WrittenSha256);
        Assert.Equal(Sha(sr), file.ExpectedSha256); // what the swap was about to write, on disk before it ran

        Restart(fx, game, atCrash);
        var mine = DlssAutoFollowServiceTests.Pe("9.9.9.0").Concat(new byte[] { 7, 7 }).ToArray();
        File.WriteAllBytes(sr, mine);
        fx.Vm.Session.Invalidate(game);

        var untuned = await fx.Vm.UntuneWithGateAsync(game);

        Assert.Equal(mine, File.ReadAllBytes(sr)); // the user's build is never overwritten
        Assert.Contains(untuned!.Failed, l => l.Contains("changed since tuning", StringComparison.Ordinal));
        Assert.Null(fx.Vm.TunedStateFor(game));
    }

    [Fact]
    public async Task S10_ACrashAfterTheSwap_WithAnOriginalFromBefore_UntuneRestoresThePreTuneBuild()
    {
        var game = Game("Swap Crash Original");
        var sr = Path.Combine(game.InstallPath!, "nvngx_dlss.dll");
        File.WriteAllBytes(sr + ".original", DlssAutoFollowServiceTests.Pe("310.1.0.0")); // an earlier swap's
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        var before = File.ReadAllBytes(sr);
        var originalBefore = File.ReadAllBytes(sr + ".original");
        TunedGameState? atCrash = null;
        fx.Vm.TuneCheckpointForTesting = point => { if (point == "dll-swapped") atCrash = OnDisk(fx, game); };
        var preset = new TunePreset { Id = "t1", Name = "SR", DlssSr = "9.9.9" };
        Assert.Empty((await fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset)))!.Failed);
        fx.Vm.TuneCheckpointForTesting = null;
        Assert.True(Assert.Single(Assert.Single(atCrash!.Entries).Files).HadOriginal);

        Restart(fx, game, atCrash);
        var untuned = await fx.Vm.UntuneWithGateAsync(game);

        Assert.Empty(untuned!.Failed);
        Assert.Equal(before, File.ReadAllBytes(sr)); // the pre-Tune build, from Tune's own copy
        Assert.Equal(originalBefore, File.ReadAllBytes(sr + ".original"));
        Assert.Empty(BackupFiles(fx));
        Assert.Null(fx.Vm.TunedStateFor(game));
    }

    [Fact]
    public async Task S11_APendingStepWhoseFirstUntuneFails_TheRetryStillRemovesWhatItBrought()
    {
        var game = Game("Retry Pending");
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        // RHI stopped after ReLimiter's install landed with the ReShade it needs, before the step was marked done
        Seed(fx, game, ManagedComponentKind.ReShade, "dxgi.dll", "step-relimiter");
        Seed(fx, game, ManagedComponentKind.ReLimiter, "relimiter.addon64", "step-relimiter");
        Restart(fx, game, new TunedGameState
        {
            PresetId = "t1", PresetName = "Limiter", TunedUtc = DateTime.UtcNow.AddMinutes(-1),
            Entries =
            [
                new TuneEntry
                {
                    Kind = TuneEntryKind.Component, Id = TuneComponentIds.ReLimiter, State = TuneEntryState.Pending,
                    StartedUtc = DateTime.UtcNow.AddMinutes(-1), Component = (int)ManagedComponentKind.ReLimiter, InstallId = "step-relimiter",
                },
            ],
        });

        File.SetUnixFileMode(game.InstallPath!, UnixFileMode.UserRead | UnixFileMode.UserExecute); // nothing can be removed now
        TuneOutcome? first;
        try { first = await fx.Vm.UntuneWithGateAsync(game); }
        finally { File.SetUnixFileMode(game.InstallPath!, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        Assert.NotEmpty(first!.Failed);
        Assert.True(fx.Vm.SelectedGameTuned);

        var second = await fx.Vm.UntuneWithGateAsync(game);

        Assert.Empty(second!.Failed);
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.ReLimiter));
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.ReShade)); // the dependency the step brought goes too
        Assert.Null(fx.Vm.TunedStateFor(game));
    }

    [Fact]
    public async Task S12_ANeuralRenderingMethodReinstalledSinceTuning_Stays()
    {
        var game = Game("Uplift Again");
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        // Tune installed GITC Uplift; the user removed it and installed it again from its row (a new identity)
        Seed(fx, game, ManagedComponentKind.GitcUplift, "gitc-uplift.addon64", "users-own-install");
        Restart(fx, game, new TunedGameState
        {
            PresetId = "t1", PresetName = "NR", TunedUtc = DateTime.UtcNow.AddHours(-1),
            Entries =
            [
                new TuneEntry
                {
                    Kind = TuneEntryKind.Component, Id = TuneComponentIds.NeuralRendering, State = TuneEntryState.Done,
                    StartedUtc = DateTime.UtcNow.AddHours(-1), Component = (int)ManagedComponentKind.GitcUplift, NrMethod = TuneNrMethods.AutoKey,
                    InstallId = "tunes-install",
                },
            ],
        });

        var untuned = await fx.Vm.UntuneWithGateAsync(game);

        Assert.NotNull(fx.Records.Find(game, ManagedComponentKind.GitcUplift));
        Assert.Contains(untuned!.Failed, l => l.Contains("installed again since tuning", StringComparison.Ordinal));
        Assert.Null(fx.Vm.TunedStateFor(game));
    }

    [Fact]
    public async Task S13_AnEntryWithNoInstallId_NeverRemovesARecord()
    {
        var game = Game("No Identity");
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        Seed(fx, game, ManagedComponentKind.ReLimiter, "relimiter.addon64", "any-install");
        Restart(fx, game, new TunedGameState
        {
            PresetId = "t1", PresetName = "Limiter", TunedUtc = DateTime.UtcNow,
            Entries = [new TuneEntry { Kind = TuneEntryKind.Component, Id = TuneComponentIds.ReLimiter, State = TuneEntryState.Done, Component = (int)ManagedComponentKind.ReLimiter }],
        });

        await fx.Vm.UntuneWithGateAsync(game);

        Assert.NotNull(fx.Records.Find(game, ManagedComponentKind.ReLimiter)); // a missing id means "not ours"
        Assert.Null(fx.Vm.TunedStateFor(game));
    }

    [Fact]
    public async Task S14_ASecondWindowsTune_KeepsWhatTheFirstWindowSaved()
    {
        var game = Game("Second Window");
        using var fx = await StartAsync(game, new NvidiaGpuFacts(true, true, "NVIDIA GeForce RTX 5090"));
        game = fx.Vm.SelectedGame!;
        _ = fx.Vm.TunePresets; // this window's snapshot, read now
        // The other RHI window on this profile tunes another game afterwards
        var file = new TunePresetFile(TuneFile(fx));
        var other = file.Load(out _) ?? new TuneData();
        other.Games["folder:manual|/elsewhere/Other Game"] = new TunedGameState
        {
            PresetId = "t9", PresetName = "Other window", TunedUtc = DateTime.UtcNow,
            Entries = [new TuneEntry { Kind = TuneEntryKind.Nvidia, Id = "nvidia", State = TuneEntryState.Done, Before = { ["FpsLimit"] = "" }, After = { ["FpsLimit"] = "60" } }],
        };
        file.Save(other);

        var preset = new TunePreset { Id = "t1", Name = "FPS" };
        preset.Nvidia[TuneItemKeys.FpsLimit] = "60";
        Assert.Empty((await fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset)))!.Failed);

        var saved = file.Load(out _)!;
        Assert.True(saved.Games.ContainsKey("folder:manual|/elsewhere/Other Game")); // the other window's entry survives
        Assert.True(saved.Games.ContainsKey(LinuxGameLibraryStore.GameKey(game)));
        Assert.NotNull(fx.Vm.TunePresets.GameState("folder:manual|/elsewhere/Other Game")); // and this window sees it now
    }

    [Fact]
    public async Task S14_ThisWindowsTune_StartsFromWhatTheOtherWindowDidToTheSameGame()
    {
        var game = Game("Same Game Two Windows");
        using var fx = await StartAsync(game, new NvidiaGpuFacts(true, true, "NVIDIA GeForce RTX 5090"));
        game = fx.Vm.SelectedGame!;
        _ = fx.Vm.TunePresets; // this window's snapshot: the game isn't tuned here
        // The other window tuned this game's DLL name meanwhile (one entry of its own in the game's ledger)
        var file = new TunePresetFile(TuneFile(fx));
        var other = file.Load(out _) ?? new TuneData();
        other.Games[LinuxGameLibraryStore.GameKey(game)] = new TunedGameState
        {
            PresetId = "t9", PresetName = "Other window", TunedUtc = DateTime.UtcNow,
            Entries = [new TuneEntry { Kind = TuneEntryKind.Name, Id = TuneSettingKeys.ExtraPrefix + "OtherWindow", State = TuneEntryState.Done, Before = { ["value"] = "" }, After = { ["value"] = "x.dll" } }],
        };
        file.Save(other);

        var preset = new TunePreset { Id = "t1", Name = "FPS" };
        preset.Nvidia[TuneItemKeys.FpsLimit] = "60";
        Assert.Empty((await fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset)))!.Failed);

        var entries = OnDisk(fx, game)!.Entries;
        Assert.Contains(entries, e => e.Id == TuneSettingKeys.ExtraPrefix + "OtherWindow"); // read again under the hold: not lost
        Assert.Contains(entries, e => e.Kind == TuneEntryKind.Nvidia);
    }

    [Fact]
    public async Task S14_APresetEditInThisWindow_KeepsAGameTheOtherWindowTuned()
    {
        var game = Game("Preset Edit");
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        _ = fx.Vm.TunePresets; // this window's snapshot, read now
        var file = new TunePresetFile(TuneFile(fx));
        var other = file.Load(out _) ?? new TuneData();
        other.Games["folder:manual|/elsewhere/Other Game"] = new TunedGameState
        {
            PresetId = "t9", PresetName = "Other window", TunedUtc = DateTime.UtcNow,
            Entries = [new TuneEntry { Kind = TuneEntryKind.Nvidia, Id = "nvidia", State = TuneEntryState.Done, Before = { ["FpsLimit"] = "" }, After = { ["FpsLimit"] = "60" } }],
        };
        file.Save(other);

        Assert.NotNull(fx.Vm.AddTunePreset("Mine", null, out var problem));
        Assert.Null(problem);

        var saved = file.Load(out _)!;
        Assert.True(saved.Games.ContainsKey("folder:manual|/elsewhere/Other Game")); // a stale snapshot never saves over it
        Assert.Contains(saved.Presets, p => p.Name == "Mine");
    }

    [Fact]
    public async Task S14_TheLedgerIsLockedForTheWholeTune()
    {
        var game = Game("Locked Ledger");
        game.GraphicsApi = GraphicsApi.DirectX12;
        var mfg = new MfgUpdateAllTests.UniversalMfgRelease().Add("1.7.6", "MFGUnlocker-", "MFGUnlocker.dll", 0x5D);
        var gate = new DownloadGate();
        using var fx = await StartAsync(game, new NvidiaGpuFacts(true, false, "NVIDIA GeForce RTX 4090"), mfg, mfgGate: gate);
        game = fx.Vm.SelectedGame!;
        Assert.True(fx.Managed.SetRtx40MfgPreferences(game, "dinput8.dll").Success);
        var preset = new TunePreset { Id = "t1", Name = "MFG" };
        preset.Extras["UniversalMfg"] = "";
        var run = fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset));
        Assert.True(await Task.Run(() => gate.Reached.Wait(HangGuard)), "the MFG download never started");

        try
        {
            // Another RHI process asking for the ledger now is held off until this Tune is done
            Assert.Throws<IOException>(() => new FileStream(TuneFile(fx) + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None).Dispose());
        }
        finally { gate.Release.Set(); }
        await run;
        new FileStream(TuneFile(fx) + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None).Dispose(); // released after
    }

    [Fact]
    public async Task S15_ACancelWhileTheCopiesAreMade_LeavesNoCopy()
    {
        var game = Game("Cancel Copies");
        var engine = Directory.CreateDirectory(Path.Combine(game.InstallPath!, "Engine")).FullName;
        File.WriteAllBytes(Path.Combine(engine, "nvngx_dlss.dll"), DlssAutoFollowServiceTests.Pe("310.4.0.0"));
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        var before = Snapshot(fx, game);
        fx.Vm.TuneCheckpointForTesting = point => { if (point == "dll-backup") fx.Vm.Operations.Cancel(); }; // after the first copy
        var preset = new TunePreset { Id = "t1", Name = "SR", DlssSr = "9.9.9" };

        var outcome = await fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset));

        Assert.Empty(outcome!.Done);
        Assert.Empty(BackupFiles(fx));
        Assert.Null(fx.Vm.TunedStateFor(game));
        Assert.Equal(before, Snapshot(fx, game));
    }

    [Fact]
    public async Task S15_OnStart_CopiesNoLedgerEntryNeeds_AreCleaned_AndEveryCopyAnEntryNamesStays()
    {
        var game = Game("Cleaned On Start");
        string? orphan = null, kept = null, goneCopy = null;
        using var fx = await StartAsync(game, NvidiaGpuFacts.None, seed: library =>
        {
            var data = Path.GetDirectoryName(library.LibraryPath)!;
            var folder = Directory.CreateDirectory(Path.Combine(data, "tune-backups", "0123456789abcdef")).FullName;
            orphan = Path.Combine(folder, "SR-orphan.bin");
            kept = Path.Combine(folder, "SR-kept.bin");
            goneCopy = Path.Combine(folder, "SR-gone.bin");
            foreach (var path in new[] { orphan, kept, goneCopy }) File.WriteAllText(path, "pre-Tune bytes");
            var tuneData = new TuneData();
            TuneEntry Dll(string target, string copy) => new()
            {
                Kind = TuneEntryKind.Dll, Id = TuneDllSlots.Sr, State = TuneEntryState.Done, Version = "9.9.9",
                Files = [new TuneFile { Path = target, PreSha256 = "aa", PreCopy = copy, WrittenSha256 = "bb" }],
            };
            tuneData.Games["folder:manual|/kept"] = new TunedGameState { PresetId = "t1", PresetName = "SR", Entries = [Dll(Path.Combine(game.InstallPath!, "nvngx_dlss.dll"), kept)] };
            tuneData.Games["folder:manual|/gone"] = new TunedGameState { PresetId = "t1", PresetName = "SR", Entries = [Dll("/nonexistent/rhi-test/Gone Game/nvngx_dlss.dll", goneCopy)] };
            new TunePresetFile(Path.Combine(Path.GetDirectoryName(data)!, "config", "tune-presets.json")).Save(tuneData);
        });

        await fx.Vm.TuneBackupsCleanedForTesting;

        Assert.False(File.Exists(orphan)); // no entry needs it
        Assert.True(File.Exists(kept));
        Assert.True(File.Exists(goneCopy)); // Sol r3 S17: its folder looks gone, but only Untune (or an uninstall) lets it go
        Assert.NotNull(OnDiskKey(fx, "folder:manual|/gone"));
        Assert.NotNull(OnDiskKey(fx, "folder:manual|/kept"));
    }

    [Fact]
    public async Task S17_AGameOnADriveUnpluggedAtStart_KeepsItsCopies_AndUntuneRestoresThemOnceItIsBack()
    {
        var game = Game("On Drive A");
        Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(game.InstallPath!)!, "On Drive B")); // drive B stays mounted beside it
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        var target = Path.Combine(game.InstallPath!, "nvngx_dlss.dll");
        var tunes = File.ReadAllBytes(target); // what Tune's swap left
        var pre = DlssAutoFollowServiceTests.Pe("310.1.0.0"); // the game's own build: only in Tune's copy now
        var copy = Path.Combine(Directory.CreateDirectory(Path.Combine(fx.DataDir, "tune-backups", "0123456789abcdef")).FullName, "SR-drive-a.bin");
        File.WriteAllBytes(copy, pre);
        Restart(fx, game, new TunedGameState
        {
            PresetId = "t1", PresetName = "SR", TunedUtc = DateTime.UtcNow,
            Entries =
            [
                new TuneEntry
                {
                    Kind = TuneEntryKind.Dll, Id = TuneDllSlots.Sr, State = TuneEntryState.Done, Version = "9.9.9",
                    Files = [new TuneFile { Path = target, PreSha256 = Hex(pre), PreCopy = copy, WrittenSha256 = Hex(tunes) }],
                },
            ],
        });

        // Drive A is unplugged and RHI starts again: its folder is gone, the folder beside it is there
        var unplugged = game.InstallPath + ".unplugged";
        Directory.Move(game.InstallPath!, unplugged);
        await fx.Vm.CleanTuneBackupsForTestingAsync();

        Assert.True(File.Exists(copy)); // the only pre-Tune bytes stay
        Assert.Single(OnDisk(fx, game)!.Entries);

        Directory.Move(unplugged, game.InstallPath!); // plugged back in
        fx.Vm.Session.Invalidate(game);
        var untuned = await fx.Vm.UntuneWithGateAsync(game);

        Assert.Empty(untuned!.Failed);
        Assert.Equal(pre, File.ReadAllBytes(target)); // byte for byte
        Assert.Null(fx.Vm.TunedStateFor(game));
    }

    private static string Hex(byte[] bytes) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));

    [Fact]
    public async Task S18_APresetSaveWhileAnotherWindowHoldsTheLedger_IsBusyAtOnce()
    {
        var game = Game("Busy Ledger");
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        _ = fx.Vm.TunePresets;
        using var otherWindow = new FileStream(TuneFile(fx) + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var id = fx.Vm.AddTunePreset("Mine", null, out var problem);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"the save waited {clock.Elapsed}");
        Assert.Null(id);
        Assert.Equal("Another RHI window is using tune-presets.json. Nothing was changed; try again.", problem);
        Assert.DoesNotContain(fx.Vm.TunePresets.Presets, p => p.Name == "Mine");
    }

    [Fact]
    public async Task S18_ATuneWaitingForTheLedger_DoesntBlockItsCaller_AndCanBeCancelled()
    {
        var game = Game("Waits For Ledger");
        using var fx = await StartAsync(game, new NvidiaGpuFacts(true, true, "NVIDIA GeForce RTX 5090"));
        game = fx.Vm.SelectedGame!;
        var preset = new TunePreset { Id = "t1", Name = "FPS" };
        preset.Nvidia[TuneItemKeys.FpsLimit] = "60";
        var plan = await fx.Vm.PlanSelectedTuneAsync(game, preset);
        using var otherWindow = new FileStream(TuneFile(fx) + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var run = fx.Vm.TuneWithGateAsync(game, preset, plan);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"the call itself waited {clock.Elapsed}");
        await Task.Delay(300);
        Assert.False(run.IsCompleted); // waiting for the other window, off the caller's thread
        fx.Vm.Operations.Cancel();
        var outcome = await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(outcome!.Done);
        Assert.Null(OnDisk(fx, game));
        Assert.False(fx.Library.Load().FpsLimits?.ContainsKey(LinuxGameLibraryStore.GameKey(game)) == true);
    }

    [Fact]
    public async Task S20_AReShadeThenUniversalMfgPreset_AsksUniversalMfgsReShadeQuestion()
    {
        var game = Game("ReShade Then MFG");
        game.GraphicsApi = GraphicsApi.DirectX12;
        var mfg = new MfgUpdateAllTests.UniversalMfgRelease().Add("1.7.8", "MFGUnlocker-", "MFGUnlocker.dll", 0x5F);
        using var fx = await StartAsync(game, new NvidiaGpuFacts(true, false, "NVIDIA GeForce RTX 4090"), mfg);
        game = fx.Vm.SelectedGame!;
        Assert.True(fx.Managed.SetRtx40MfgPreferences(game, "dinput8.dll").Success);
        var asked = new List<string>();
        fx.Vm.ConfirmDismissibleAsync = notice => { asked.Add(notice.Key); return Task.FromResult(new DismissibleNoticeAnswer(false, false)); };
        var preset = new TunePreset { Id = "t1", Name = "ReShade and MFG", ReShade = true };
        preset.Extras["UniversalMfg"] = "";
        var plan = await fx.Vm.PlanSelectedTuneAsync(game, preset);
        Assert.Equal(["ReShade", "Extra:UniversalMfg"], plan.Running.Where(s => s.Kind == TuneStepKind.Install).Select(s => s.Id));

        await fx.Vm.TuneWithGateAsync(game, preset, plan);

        // ReShade isn't there yet when the questions are asked, but it will be by the time Universal MFG goes in
        Assert.Contains(InstallNoticePresenter.UniversalMfgReShadeKey, asked);
    }

    [Fact]
    public async Task S20_AConditionThatChangesBetweenTheQuestionsAndTheHold_IsAskedAgain()
    {
        var game = Game("Changed Before Hold");
        game.GraphicsApi = GraphicsApi.DirectX12;
        var mfg = new MfgUpdateAllTests.UniversalMfgRelease().Add("1.7.9", "MFGUnlocker-", "MFGUnlocker.dll", 0x60);
        using var fx = await StartAsync(game, new NvidiaGpuFacts(true, false, "NVIDIA GeForce RTX 4090"), mfg);
        game = fx.Vm.SelectedGame!;
        Assert.True(fx.Managed.SetRtx40MfgPreferences(game, "dinput8.dll").Success);
        var asked = 0;
        bool? freeWhileAsked = null;
        fx.Vm.ConfirmDismissibleAsync = notice =>
        {
            if (notice.Key == InstallNoticePresenter.UniversalMfgReShadeKey) asked++;
            try
            {
                new FileStream(TuneFile(fx) + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None).Dispose();
                freeWhileAsked = true;
            }
            catch (IOException) { freeWhileAsked = false; }
            return Task.FromResult(new DismissibleNoticeAnswer(true, false));
        };
        var once = false;
        fx.Vm.TuneCheckpointForTesting = point =>
        {
            // After the questions, before the hold: another RHI window installs ReShade in the game
            if (point == "questions-asked" && !once) { once = true; Seed(fx, game, ManagedComponentKind.ReShade, "dxgi.dll", "other-window"); }
        };
        var preset = new TunePreset { Id = "t1", Name = "MFG" };
        preset.Extras["UniversalMfg"] = "";

        var outcome = await fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset));

        Assert.Equal(1, asked); // not run on the old answer: asked again, now that ReShade is there
        Assert.True(freeWhileAsked);
        Assert.Empty(outcome!.Failed);
        Assert.NotNull(fx.Records.Find(game, ManagedComponentKind.Rtx40MfgStandalone));
    }

    [Fact]
    public async Task S22_CancelWithDontShowAgain_KeepsTheStepDeclinedForTheRun_AndTheNextTuneDoesntAsk()
    {
        var game = Game("Declined Dismissed");
        game.GraphicsApi = GraphicsApi.DirectX12;
        var mfg = new MfgUpdateAllTests.UniversalMfgRelease().Add("1.8.1", "MFGUnlocker-", "MFGUnlocker.dll", 0x61);
        using var fx = await StartAsync(game, new NvidiaGpuFacts(true, false, "NVIDIA GeForce RTX 4090"), mfg);
        game = fx.Vm.SelectedGame!;
        Assert.True(fx.Managed.SetRtx40MfgPreferences(game, "dinput8.dll").Success);
        Seed(fx, game, ManagedComponentKind.ReShade, "dxgi.dll", "users-reshade"); // Universal MFG asks its ReShade question
        var asked = 0;
        fx.Vm.ConfirmDismissibleAsync = notice =>
        {
            if (notice.Key == InstallNoticePresenter.UniversalMfgReShadeKey) asked++;
            return Task.FromResult(new DismissibleNoticeAnswer(Accepted: false, DontShowAgain: true)); // Cancel, box ticked
        };
        var attempts = 0;
        fx.Vm.TuneCheckpointForTesting = point => { if (point == "questions-asked") attempts++; };
        var preset = new TunePreset { Id = "t1", Name = "MFG" };
        preset.Extras["UniversalMfg"] = "";

        var outcome = await fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset));

        Assert.Equal(1, asked);
        Assert.Equal(1, attempts); // the user's own tick isn't a change: one planning, no second try
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.Rtx40MfgStandalone)); // declined: not installed
        Assert.Contains("Universal MFG Unlocker: cancelled", outcome!.Skipped);
        Assert.DoesNotContain("Universal MFG Unlocker: cancelled", outcome.Failed);
        var summary = TuneDialogs.SummaryBody(outcome, [], tuning: true);
        var skipped = summary.GetLogicalDescendants().OfType<StackPanel>().Single(p => p.Name == "TuneSkipped");
        Assert.Contains(skipped.Children.OfType<TextBlock>(), t => t.Text == "• Universal MFG Unlocker: cancelled");

        // A later Tune doesn't ask again, as the box promised
        fx.Vm.TuneCheckpointForTesting = null;
        await fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset));
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task S22_AStepDeclinedBeforeAnOutsideChange_StaysDeclinedWhenTuneAsksAgain()
    {
        var game = Game("Declined Then Changed");
        game.GraphicsApi = GraphicsApi.DirectX12;
        var mfg = new MfgUpdateAllTests.UniversalMfgRelease().Add("1.8.2", "MFGUnlocker-", "MFGUnlocker.dll", 0x62);
        using var fx = await StartAsync(game, new NvidiaGpuFacts(true, false, "NVIDIA GeForce RTX 4090"), mfg);
        game = fx.Vm.SelectedGame!;
        Assert.True(fx.Managed.SetRtx40MfgPreferences(game, "dinput8.dll").Success);
        Seed(fx, game, ManagedComponentKind.ReShade, "dxgi.dll", "users-reshade");
        var asked = 0;
        fx.Vm.ConfirmDismissibleAsync = notice =>
        {
            if (notice.Key == InstallNoticePresenter.UniversalMfgReShadeKey) asked++;
            return Task.FromResult(new DismissibleNoticeAnswer(Accepted: false, DontShowAgain: false)); // Cancel
        };
        var attempts = 0;
        fx.Vm.TuneCheckpointForTesting = point =>
        {
            // After the first questions, another RHI window installs something in the game: Tune plans and asks again
            if (point == "questions-asked" && attempts++ == 0) Seed(fx, game, ManagedComponentKind.ReLimiter, "relimiter.addon64", "other-window");
        };
        var preset = new TunePreset { Id = "t1", Name = "MFG" };
        preset.Extras["UniversalMfg"] = "";

        var outcome = await fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset));

        Assert.Equal(2, attempts); // the outside change was seen
        Assert.Equal(1, asked); // the step the user said no to isn't asked again
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.Rtx40MfgStandalone));
        Assert.Contains("Universal MFG Unlocker: cancelled", outcome!.Skipped);
    }

    [Fact]
    public async Task S18_AnInstallQuestion_IsAskedWithTheLedgerFree()
    {
        var game = Game("Asked Before");
        game.GraphicsApi = GraphicsApi.DirectX12;
        var mfg = new MfgUpdateAllTests.UniversalMfgRelease().Add("1.7.7", "MFGUnlocker-", "MFGUnlocker.dll", 0x5E);
        using var fx = await StartAsync(game, new NvidiaGpuFacts(true, false, "NVIDIA GeForce RTX 4090"), mfg);
        game = fx.Vm.SelectedGame!;
        Assert.True(fx.Managed.SetRtx40MfgPreferences(game, "dinput8.dll").Success);
        Seed(fx, game, ManagedComponentKind.ReShade, "dxgi.dll", "users-reshade"); // so Universal MFG asks its ReShade question
        bool? freeWhileAsked = null;
        fx.Vm.ConfirmDismissibleAsync = _ =>
        {
            try
            {
                new FileStream(TuneFile(fx) + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None).Dispose(); // another window could take it
                freeWhileAsked = true;
            }
            catch (IOException) { freeWhileAsked = false; }
            return Task.FromResult(new DismissibleNoticeAnswer(true, false));
        };
        var preset = new TunePreset { Id = "t1", Name = "MFG" };
        preset.Extras["UniversalMfg"] = "";

        var outcome = await fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset));

        Assert.True(freeWhileAsked, "the question was asked while the ledger was held");
        Assert.Empty(outcome!.Failed);
        Assert.NotNull(fx.Records.Find(game, ManagedComponentKind.Rtx40MfgStandalone));
    }

    private static TunedGameState? OnDiskKey(ViewModelFixture fx, string key)
    {
        var store = new TunePresetStore();
        store.Load(new TunePresetFile(TuneFile(fx)).Load(out _));
        return store.GameState(key);
    }

    [Fact]
    public async Task S15_RemoveFromRhi_WithAlsoUninstall_UntunesFirst()
    {
        var game = Game("Removed Tuned");
        using var fx = await StartAsync(game, new NvidiaGpuFacts(true, true, "NVIDIA GeForce RTX 5090"));
        game = fx.Vm.SelectedGame!;
        var key = LinuxGameLibraryStore.GameKey(game);
        var preset = new TunePreset { Id = "t1", Name = "FPS" };
        preset.Nvidia[TuneItemKeys.FpsLimit] = "60";
        Assert.Empty((await fx.Vm.TuneWithGateAsync(game, preset, await fx.Vm.PlanSelectedTuneAsync(game, preset)))!.Failed);

        var (removed, _, _) = await fx.Vm.RemoveGameFromRhiCoreAsync(game, uninstall: true);

        Assert.True(removed);
        Assert.Null(OnDisk(fx, game)); // Untune ran first
        Assert.False(fx.Library.Load().FpsLimits?.ContainsKey(key) == true);
    }
}
