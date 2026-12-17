using System.Text.RegularExpressions;
using Avalonia.LogicalTree;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Network;
using RHI.Platform.Linux.Paths;

namespace RHI.Core.Tests;

/// <summary>
/// #321 (upstream 2.9.6.6 self-contained mode): RHI keeps its data in the XDG user folders or in a Data folder beside the
/// AppImage / .tar.gz folder, and moves it either way by copying, then switching, so a crash at any moment leaves it on a
/// complete copy; never while a game runs; the old folders go at the next start when asked.
/// </summary>
[Collection(UiLanguageCollection.Name)]
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class DataLocationTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rhi-data-location-" + Guid.NewGuid().ToString("N"))).FullName;
    private readonly string _home;
    private readonly string _app;
    private readonly IDisposable _environment;

    public DataLocationTests()
    {
        UiLocalizationService.Apply("en-US");
        _home = Directory.CreateDirectory(Path.Combine(_root, "home")).FullName;
        _app = Directory.CreateDirectory(Path.Combine(_root, "Apps")).FullName;
        _environment = LinuxPaths.UseEnvironmentInThisFlow(new Dictionary<string, string> { ["HOME"] = _home });
    }

    public void Dispose()
    {
        _environment.Dispose();
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private string Xdg(params string[] parts) => Path.Combine([_home, .. parts]);

    private void SeedUserFolders()
    {
        Directory.CreateDirectory(Xdg(".config", "rhi-linux"));
        File.WriteAllText(Xdg(".config", "rhi-linux", "settings.json"), """{"UiLanguage":"en-US"}""");
        File.WriteAllText(Xdg(".config", "rhi-linux", "github_api.txt"), "ghp_secret");
        File.SetUnixFileMode(Xdg(".config", "rhi-linux", "github_api.txt"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        Directory.CreateDirectory(Xdg(".local", "share", "rhi-linux", "artwork", "custom"));
        File.WriteAllText(Xdg(".local", "share", "rhi-linux", "deployments.json"), "[]");
        File.WriteAllBytes(Xdg(".local", "share", "rhi-linux", "artwork", "custom", "cover.png"), new byte[70_000]);
        Directory.CreateDirectory(Xdg(".cache", "rhi-linux", "reshade"));
        File.WriteAllBytes(Xdg(".cache", "rhi-linux", "reshade", "ReShade64.dll"), new byte[300_000]);
        Directory.CreateDirectory(Xdg(".local", "state", "rhi-linux", "logs"));
        File.WriteAllText(Xdg(".local", "state", "rhi-linux", "logs", "rhi.log"), "log");
    }

    // ── Where the paths point ─────────────────────────────────────────────────────

    [Fact]
    public void ThePortableMarker_PointsEveryRhiFolderAtTheDataFolder_TheUserFoldersStayTheUsers()
    {
        using (RhiDataLocation.UseAppFolderInThisFlow(_app))
        {
            Assert.Equal(RhiDataMode.UserFolders, RhiDataLocation.Mode);
            Assert.Equal(Xdg(".config", "rhi-linux"), LinuxPaths.RhiConfig);
            Assert.Equal(Xdg(".local", "state", "rhi-linux", "logs"), LinuxPaths.LogDirectory);
        }
        File.WriteAllText(Path.Combine(_app, "portable.mode"), "");
        using (RhiDataLocation.UseAppFolderInThisFlow(_app))
        {
            Assert.Equal(RhiDataMode.SelfContained, RhiDataLocation.Mode);
            Assert.Equal(Path.Combine(_app, "Data", "config"), LinuxPaths.RhiConfig);
            Assert.Equal(Path.Combine(_app, "Data", "data"), LinuxPaths.RhiData);
            Assert.Equal(Path.Combine(_app, "Data", "cache"), LinuxPaths.RhiCache);
            Assert.Equal(Path.Combine(_app, "Data", "state", "logs"), LinuxPaths.LogDirectory);
            Assert.Equal(Xdg(".local", "share"), LinuxPaths.DataHome); // Steam, Heroic and Lutris are still found there
        }
    }

    // ── Moving ────────────────────────────────────────────────────────────────────

    private string Instance => Xdg(".local", "share", "rhi-linux", "instances", "4242-abcd.instance");

    [Fact]
    public void MovingToTheDataFolder_WithRhiRunning_CopiesTheDataButNotTheInstanceFiles_AndTheOldFoldersGoOnlyAfterASuccessfulStart()
    {
        SeedUserFolders();
        Directory.CreateDirectory(Path.GetDirectoryName(Instance)!);
        // The running RHI holds its own instance file and may hold the start-up lock (FileShare.None, as DeploymentInstanceGate).
        using var held = new FileStream(Instance, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        using var startup = new FileStream(Path.Combine(Path.GetDirectoryName(Instance)!, "startup.lock"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        var mover = new RhiDataMover(_app, () => false, ownInstance: Instance);
        Assert.Equal(6, mover.Plan(RhiDataMode.SelfContained).Files);

        var result = mover.Move(RhiDataMode.SelfContained, deleteOld: true);

        Assert.True(result.Moved, result.Detail);
        Assert.True(File.Exists(Path.Combine(_app, "portable.mode")));
        var data = Path.Combine(_app, "Data");
        Assert.Equal("[]", File.ReadAllText(Path.Combine(data, "data", "deployments.json")));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(data, "config", "github_api.txt")));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(data, "data"), "*.instance", SearchOption.AllDirectories));
        held.Dispose();
        startup.Dispose();

        RhiDataMover.FinishAtStartup(_app); // the start itself: nothing is deleted yet
        Assert.True(Directory.Exists(Xdg(".config", "rhi-linux")));
        RhiDataMover.CompleteAfterSuccessfulStart(_app); // the library loaded in the new place

        Assert.False(Directory.Exists(Xdg(".config", "rhi-linux")));
        Assert.False(Directory.Exists(Xdg(".cache", "rhi-linux")));
        Assert.True(File.Exists(Path.Combine(data, "config", "settings.json")));
        Assert.Empty(Directory.EnumerateFiles(data, ".rhi-data-move-*", SearchOption.AllDirectories));
        Assert.Equal(["Data", "portable.mode"], Directory.GetFileSystemEntries(_app).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void Rule1_CopyOver_BuildsTheMergeBesideTheDestination_AndAFailedMoveLeavesBothSidesExactlyAsTheyWere()
    {
        SeedUserFolders();
        var mover = new RhiDataMover(_app, () => false);
        Assert.True(mover.Move(RhiDataMode.SelfContained, deleteOld: false).Moved);
        RhiDataMover.CompleteAfterSuccessfulStart(_app);
        File.WriteAllText(Path.Combine(_app, "Data", "config", "settings.json"), """{"UiLanguage":"pt-BR"}""");
        File.WriteAllText(Xdg(".config", "rhi-linux", "only-here.txt"), "kept");
        var before = (Snapshot(Xdg()), Snapshot(Path.Combine(_app, "Data")));

        // A move that stops right before the switch (a game started, the power went) leaves both sides as they were.
        var seenAtCopy = "";
        Assert.Throws<PowerCut>(() => mover.Move(RhiDataMode.UserFolders, deleteOld: true, DataMoveExisting.CopyOver,
            step: at => { if (at == "copied") { seenAtCopy = File.ReadAllText(Xdg(".config", "rhi-linux", "settings.json")); throw new PowerCut(); } }));
        Assert.Equal("""{"UiLanguage":"en-US"}""", seenAtCopy); // the destination was never written in place
        RhiDataMover.FinishAtStartup(_app);
        Assert.Equal(before, (Snapshot(Xdg()), Snapshot(Path.Combine(_app, "Data"))));

        var back = mover.Move(RhiDataMode.UserFolders, deleteOld: false, DataMoveExisting.CopyOver);
        RhiDataMover.CompleteAfterSuccessfulStart(_app);

        Assert.True(back.Moved, back.Detail);
        Assert.Equal("""{"UiLanguage":"pt-BR"}""", File.ReadAllText(Xdg(".config", "rhi-linux", "settings.json"))); // copied over
        Assert.Equal("kept", File.ReadAllText(Xdg(".config", "rhi-linux", "only-here.txt"))); // only the destination had it
        Assert.True(File.Exists(Path.Combine(_app, "Data", "config", "settings.json"))); // kept, as chosen
        Assert.Empty(SetAside(Xdg(".config")));
    }

    [Fact]
    public void Rule1_ACrashHalfwayThroughTheSwap_IsSwappedBackAtTheNextStart()
    {
        SeedUserFolders();
        var mover = new RhiDataMover(_app, () => false);
        Assert.True(mover.Move(RhiDataMode.SelfContained, deleteOld: false).Moved);
        RhiDataMover.CompleteAfterSuccessfulStart(_app);
        File.WriteAllText(Path.Combine(_app, "Data", "config", "settings.json"), "portable");
        var before = (Snapshot(Xdg()), Snapshot(Path.Combine(_app, "Data")));
        var swaps = 0;

        Assert.Throws<PowerCut>(() => mover.Move(RhiDataMode.UserFolders, deleteOld: true, DataMoveExisting.CopyOver,
            step: at => { if (at == "switching" && ++swaps == 2) throw new PowerCut(); }));
        Assert.Equal("portable", File.ReadAllText(Xdg(".config", "rhi-linux", "settings.json"))); // one folder was swapped in

        RhiDataMover.FinishAtStartup(_app);

        Assert.Equal(before, (Snapshot(Xdg()), Snapshot(Path.Combine(_app, "Data"))));
        Assert.True(File.Exists(Path.Combine(_app, "portable.mode")));
        Assert.False(File.Exists(Path.Combine(_app, RhiDataMover.RecordFileName)));
    }

    [Fact]
    public void SwitchingWithoutCopying_UsesTheDataThere_AndALaterMoveNeverDeletesTheCopyTheUserKept()
    {
        SeedUserFolders();
        var mover = new RhiDataMover(_app, () => false);
        Assert.True(mover.Move(RhiDataMode.SelfContained, deleteOld: false).Moved);
        RhiDataMover.CompleteAfterSuccessfulStart(_app);
        File.WriteAllText(Path.Combine(_app, "Data", "config", "settings.json"), "portable settings");

        Assert.True(mover.Move(RhiDataMode.UserFolders, deleteOld: false, DataMoveExisting.UseExisting).Moved);
        RhiDataMover.CompleteAfterSuccessfulStart(_app);
        Assert.Equal("""{"UiLanguage":"en-US"}""", File.ReadAllText(Xdg(".config", "rhi-linux", "settings.json")));
        Assert.True(mover.Move(RhiDataMode.SelfContained, deleteOld: false, DataMoveExisting.UseExisting).Moved);
        RhiDataMover.CompleteAfterSuccessfulStart(_app);

        Assert.Equal("portable settings", File.ReadAllText(Path.Combine(_app, "Data", "config", "settings.json")));
        Assert.True(File.Exists(Xdg(".config", "rhi-linux", "settings.json")));
    }

    // Council r1 (blocker 1): "Switch without copying" with "Delete the old folder" ticked must never delete the only copy.
    [Theory]
    [InlineData(RhiDataMode.UserFolders)]
    [InlineData(RhiDataMode.SelfContained)]
    public void SwitchingWithoutCopying_WithDeleteOldTicked_NeverDeletesTheOldFolders_EitherWay(RhiDataMode to)
    {
        SeedUserFolders();
        var mover = new RhiDataMover(_app, () => false);
        Assert.True(mover.Move(RhiDataMode.SelfContained, deleteOld: false).Moved);
        RhiDataMover.CompleteAfterSuccessfulStart(_app);
        File.WriteAllText(Path.Combine(_app, "Data", "config", "settings.json"), "portable settings");
        if (to == RhiDataMode.SelfContained) // start from the user folders, the Data folder holding data
        {
            Assert.True(mover.Move(RhiDataMode.UserFolders, deleteOld: false, DataMoveExisting.UseExisting).Moved);
            RhiDataMover.CompleteAfterSuccessfulStart(_app);
        }
        var old = to == RhiDataMode.SelfContained ? Xdg() : Path.Combine(_app, "Data");
        var before = Snapshot(old);

        var result = mover.Move(to, deleteOld: true, DataMoveExisting.UseExisting);

        Assert.True(result.Moved, result.Detail);
        var record = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(_app, RhiDataMover.RecordFileName)))!;
        Assert.False((bool)record["DeleteOld"]!); // the rule is kept in the record too
        RhiDataMover.CompleteAfterSuccessfulStart(_app);
        Assert.Equal(before, Snapshot(old));
        Assert.False(File.Exists(Path.Combine(_app, RhiDataMover.RecordFileName)));
    }

    [Fact]
    public void ARecordOnDiskThatSaysDeleteOld_ButCopiedNothing_KeepsTheOldFoldersByteForByte()
    {
        SeedUserFolders();
        var mover = new RhiDataMover(_app, () => false);
        Assert.True(mover.Move(RhiDataMode.SelfContained, deleteOld: false).Moved);
        RhiDataMover.CompleteAfterSuccessfulStart(_app);
        var before = Snapshot(Xdg());
        // A move without copying that a build before this fix recorded with DeleteOld: stopped right after the commit.
        Assert.Throws<PowerCut>(() => mover.Move(RhiDataMode.UserFolders, deleteOld: false, DataMoveExisting.UseExisting,
            step: at => { if (at == "committed") throw new PowerCut(); }));
        var recordPath = Path.Combine(_app, RhiDataMover.RecordFileName);
        var record = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(recordPath))!;
        Assert.All(record["Roots"]!.AsArray(), root => Assert.False((bool)root!["Copied"]!));
        record["DeleteOld"] = true;
        File.WriteAllText(recordPath, record.ToJsonString());
        var dataBefore = Snapshot(Path.Combine(_app, "Data"));

        RhiDataMover.FinishAtStartup(_app);
        RhiDataMover.CompleteAfterSuccessfulStart(_app);

        Assert.Equal(dataBefore, Snapshot(Path.Combine(_app, "Data"))); // the only copy of the Data folder's data
        Assert.Equal(before, Snapshot(Xdg()));
        Assert.False(File.Exists(recordPath));
    }

    [Fact]
    public void CouncilR1_KeepOld_KeepsTheOldFoldersTheUserChoseToDelete()
    {
        SeedUserFolders();
        var before = Snapshot(Xdg());
        var mover = new RhiDataMover(_app, () => false);
        Assert.True(mover.Move(RhiDataMode.SelfContained, deleteOld: true).Moved);

        RhiDataMover.CompleteAfterSuccessfulStart(_app, keepOld: true); // a pre-Tune copy could not be verified in the new place

        Assert.Equal(before, Snapshot(Xdg()));
        Assert.False(File.Exists(Path.Combine(_app, RhiDataMover.RecordFileName)));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_app, "Data"), ".rhi-data-move-*", SearchOption.AllDirectories));
    }

    [Fact]
    public void APlaceHoldingOnlyCoordinationFiles_HasNoData()
    {
        SeedUserFolders();
        var mover = new RhiDataMover(_app, () => false);
        Assert.True(mover.Move(RhiDataMode.SelfContained, deleteOld: true).Moved);
        RhiDataMover.CompleteAfterSuccessfulStart(_app);
        Assert.False(Directory.Exists(Xdg(".config", "rhi-linux")));
        // What an RHI on the Data folder still makes in the user folders: the first-run lock (always the user config folder),
        // the overlay's records without XDG_RUNTIME_DIR, an instance file.
        Directory.CreateDirectory(Xdg(".config", "rhi-linux", "kwin-scripts"));
        File.WriteAllText(FirstRunLock.PathIn(Xdg(".config", "rhi-linux")), "");
        File.WriteAllText(Xdg(".config", "rhi-linux", "kwin-scripts", "1234.json"), "{}");
        Directory.CreateDirectory(Xdg(".local", "state", "rhi-linux", "overlay-pauses"));
        File.WriteAllText(Xdg(".local", "state", "rhi-linux", "overlay-pauses", "1234.txt"), "1");
        Directory.CreateDirectory(Path.GetDirectoryName(Instance)!);
        File.WriteAllText(Instance, "");

        Assert.False(mover.Plan(RhiDataMode.UserFolders).TargetHasData);

        File.WriteAllText(Xdg(".config", "rhi-linux", "settings.json"), "{}");
        Assert.True(mover.Plan(RhiDataMode.UserFolders).TargetHasData);
    }

    [Fact]
    public void TheDialog_ClearsAndDisablesDeleteOld_WhileSwitchingWithoutCopying()
    {
        var confirm = RHI.Desktop.Views.PlatformDialogViews.DataMoveConfirm(new DataMovePlan(RhiDataMode.UserFolders, RhiDataMode.SelfContained, [], [], 1, 1, true, -1));
        confirm.DeleteOld.IsChecked = true;
        Assert.True(confirm.Choice(go: true).DeleteOld);

        confirm.CopyOver.IsChecked = false;
        confirm.UseExisting.IsChecked = true;

        Assert.False(confirm.DeleteOld.IsChecked);
        Assert.False(confirm.DeleteOld.IsEnabled);
        confirm.DeleteOld.IsChecked = true; // even if it were ticked again somehow
        Assert.False(confirm.Choice(go: true).DeleteOld);

        confirm.UseExisting.IsChecked = false;
        confirm.CopyOver.IsChecked = true;
        Assert.True(confirm.DeleteOld.IsEnabled);
    }

    [Fact]
    public void ACrashDuringTheCopy_LeavesRhiOnItsOldFolders_AndTheNextStartClearsOnlyThatMovesCopy()
    {
        SeedUserFolders();
        var mover = new RhiDataMover(_app, () => false);

        Assert.Throws<PowerCut>(() => mover.Move(RhiDataMode.SelfContained, deleteOld: true, step: at => { if (at == "copied") throw new PowerCut(); }));

        Assert.False(File.Exists(Path.Combine(_app, "portable.mode")));
        Assert.NotEmpty(Directory.GetDirectories(Path.Combine(_app, "Data"), "config.incoming-*"));
        Directory.CreateDirectory(Path.Combine(_app, "Data", "cache.incoming-19990101000000-deadbeef")); // not this move's: untouched

        RhiDataMover.FinishAtStartup(_app);

        Assert.Empty(Directory.GetDirectories(Path.Combine(_app, "Data"), "config.incoming-*"));
        Assert.True(Directory.Exists(Path.Combine(_app, "Data", "cache.incoming-19990101000000-deadbeef")));
        Assert.False(File.Exists(Path.Combine(_app, RhiDataMover.RecordFileName)));
        Assert.Equal("ghp_secret", File.ReadAllText(Xdg(".config", "rhi-linux", "github_api.txt")));
    }

    [Fact]
    public void Rule2_AnOldFolderGoesOnlyIfItIsStillTheFolderRecordedBeforeTheCopy()
    {
        SeedUserFolders();
        var mover = new RhiDataMover(_app, () => false);
        Assert.True(mover.Move(RhiDataMode.SelfContained, deleteOld: true).Moved);
        // Before the next successful start, the user's cache folder is replaced by another one at the same path.
        Directory.Delete(Xdg(".cache", "rhi-linux"), recursive: true);
        Directory.CreateDirectory(Xdg(".cache", "rhi-linux"));
        File.WriteAllText(Xdg(".cache", "rhi-linux", "new.txt"), "not the copied folder");

        RhiDataMover.CompleteAfterSuccessfulStart(_app);

        // Kept: a new folder, even where it got the deleted one's inode number (ext4, as /tmp on the CI runner, hands it on at
        // once): its generation and birth time tell it apart.
        Assert.Equal("not the copied folder", File.ReadAllText(Xdg(".cache", "rhi-linux", "new.txt")));
        Assert.False(Directory.Exists(Xdg(".config", "rhi-linux"))); // the recorded ones went
    }

    [Fact]
    public void Rule2_ARecordWithOnlyDeviceAndInode_KeepsTheOldFolders_ItCannotTellThemFromNewOnes()
    {
        // A move recorded by 2.9.6.10 (device and inode only), or on a file system that reports neither the inode's
        // generation nor a birth time: the same inode number may be a new folder, so nothing is deleted.
        SeedUserFolders();
        var mover = new RhiDataMover(_app, () => false);
        Assert.True(mover.Move(RhiDataMode.SelfContained, deleteOld: true).Moved);
        var recordPath = Path.Combine(_app, RhiDataMover.RecordFileName);
        var record = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(recordPath))!;
        foreach (var root in record["Roots"]!.AsArray())
        {
            Assert.NotNull(root!["SourceInode"]?.GetValue<ulong?>());
            root.AsObject().Remove("SourceGeneration");
            root.AsObject().Remove("SourceBirth");
        }
        File.WriteAllText(recordPath, record.ToJsonString());

        RhiDataMover.CompleteAfterSuccessfulStart(_app);

        Assert.Equal("ghp_secret", File.ReadAllText(Xdg(".config", "rhi-linux", "github_api.txt")));
        Assert.True(File.Exists(Xdg(".cache", "rhi-linux", "reshade", "ReShade64.dll")));
        Assert.False(File.Exists(recordPath)); // the move is finished all the same
    }

    [Fact]
    public void Rule2_S17_ASecondUserProfileBeforeTheNextStart_IsNeverDeleted()
    {
        // A move under one profile; RHI's next start runs under another HOME (a second XDG profile) with its own RHI data.
        SeedUserFolders();
        var mover = new RhiDataMover(_app, () => false);
        Assert.True(mover.Move(RhiDataMode.SelfContained, deleteOld: true).Moved);
        var otherHome = Directory.CreateDirectory(Path.Combine(_root, "other-home")).FullName;
        Directory.CreateDirectory(Path.Combine(otherHome, ".config", "rhi-linux"));
        File.WriteAllText(Path.Combine(otherHome, ".config", "rhi-linux", "settings.json"), "the other profile");

        using (LinuxPaths.UseEnvironmentInThisFlow(new Dictionary<string, string> { ["HOME"] = otherHome }))
            RhiDataMover.CompleteAfterSuccessfulStart(_app);

        Assert.Equal("the other profile", File.ReadAllText(Path.Combine(otherHome, ".config", "rhi-linux", "settings.json")));
    }

    [Fact]
    public void Rule3_AFolderLinkInEitherTree_OrAnotherRhiOnEitherSide_RefusesTheMoveWithItsReason()
    {
        SeedUserFolders();
        var outside = Directory.CreateDirectory(Path.Combine(_root, "outside")).FullName;
        Directory.CreateSymbolicLink(Xdg(".cache", "rhi-linux", "reshade-shaders"), outside);
        var before = Snapshot(Xdg());

        var linked = new RhiDataMover(_app, () => false).Move(RhiDataMode.SelfContained, deleteOld: true);

        Assert.Equal(DataMoveProblem.DirectoryLink, linked.Problem);
        Assert.EndsWith("reshade-shaders", linked.Detail, StringComparison.Ordinal);
        Assert.Equal(before, Snapshot(Xdg()));
        Assert.False(Directory.Exists(Path.Combine(_app, "Data")));
        Directory.Delete(Xdg(".cache", "rhi-linux", "reshade-shaders"));

        // Another RHI window on the same profile (S18: two RHI processes can share one profile; reproduced 2026-12-15).
        var instances = Directory.CreateDirectory(Xdg(".local", "share", "rhi-linux", "instances")).FullName;
        using (new FileStream(Path.Combine(instances, "999-other.instance"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(DataMoveProblem.OtherRhiRunning, new RhiDataMover(_app, () => false, ownInstance: Instance).Move(RhiDataMode.SelfContained, deleteOld: true).Problem);
        // ... or on the destination side.
        var portableInstances = Directory.CreateDirectory(Path.Combine(_app, "Data", "data", "instances")).FullName;
        using (new FileStream(Path.Combine(portableInstances, "998-other.instance"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(DataMoveProblem.OtherRhiRunning, new RhiDataMover(_app, () => false, ownInstance: Instance).Move(RhiDataMode.SelfContained, deleteOld: true).Problem);
        Assert.False(File.Exists(Path.Combine(_app, "portable.mode")));
    }

    [Fact]
    public void S19_ADataFolderThatIsALink_IsRefusedAsTheRuleSays()
    {
        SeedUserFolders();
        var big = Directory.CreateDirectory(Path.Combine(_root, "bigdrive", "RHIData")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(_app, "Data"), big);
        var before = Snapshot(Xdg());

        var result = new RhiDataMover(_app, () => false).Move(RhiDataMode.SelfContained, deleteOld: false);

        Assert.Equal(DataMoveProblem.DirectoryLink, result.Problem);
        Assert.Equal(Path.Combine(_app, "Data"), result.Detail);
        Assert.Empty(Directory.EnumerateFileSystemEntries(big));
        Assert.Equal(before, Snapshot(Xdg()));
        Assert.False(File.Exists(Path.Combine(_app, "portable.mode")));
    }

    [Fact]
    public void Rule4_TheSwappedInFoldersAreCheckedBeforeTheSwitch_AndAMissingOneUndoesTheMove()
    {
        SeedUserFolders();
        var before = Snapshot(Xdg());
        var mover = new RhiDataMover(_app, () => false);

        var result = mover.Move(RhiDataMode.SelfContained, deleteOld: true,
            step: at => { if (at == "switching" && Directory.Exists(Path.Combine(_app, "Data", "cache"))) Directory.Delete(Path.Combine(_app, "Data", "cache"), true); });

        Assert.Equal(DataMoveProblem.CopyFailed, result.Problem);
        Assert.False(File.Exists(Path.Combine(_app, "portable.mode"))); // never switched
        Assert.Equal(before, Snapshot(Xdg())); // the source untouched
        Assert.False(File.Exists(Path.Combine(_app, RhiDataMover.RecordFileName)));
    }

    [Fact]
    public void Cleanup_TrustsNoPathFromTheRecord()
    {
        SeedUserFolders();
        var outside = Directory.CreateDirectory(Path.Combine(_root, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "precious.txt"), "precious");
        var mover = new RhiDataMover(_app, () => false);
        Assert.True(mover.Move(RhiDataMode.SelfContained, deleteOld: false).Moved);
        RhiDataMover.CompleteAfterSuccessfulStart(_app);
        File.WriteAllText(Path.Combine(_app, RhiDataMover.RecordFileName),
            """{"Id":"../../outside","To":"UserFolders","Roots":[],"DeleteOld":true,"State":"Committed"}""");

        RhiDataMover.FinishAtStartup(_app);
        RhiDataMover.CompleteAfterSuccessfulStart(_app);

        Assert.True(File.Exists(Path.Combine(outside, "precious.txt")));
        Assert.True(File.Exists(Path.Combine(_app, "Data", "config", "settings.json")));
        Assert.True(File.Exists(Xdg(".config", "rhi-linux", "settings.json")));
        Assert.True(File.Exists(Path.Combine(_app, RhiDataMover.RecordFileName))); // unreadable: left as it is, never acted on
    }

    [Fact]
    public void AGameStartedDuringTheCopy_StopsTheMoveBeforeTheSwitch()
    {
        SeedUserFolders();
        var running = false;
        var mover = new RhiDataMover(_app, () => running);

        var result = mover.Move(RhiDataMode.SelfContained, deleteOld: true, step: at => { if (at == "copied") running = true; });

        Assert.Equal(DataMoveProblem.GameRunning, result.Problem);
        Assert.False(File.Exists(Path.Combine(_app, "portable.mode")));
        Assert.Empty(Directory.GetDirectories(Path.Combine(_app, "Data"), "*.incoming-*"));
        Assert.False(File.Exists(Path.Combine(_app, RhiDataMover.RecordFileName)));
    }

    [Fact]
    public void S22_SwitchingWithoutCopying_NeedsNoSpace()
    {
        var plan = new DataMovePlan(RhiDataMode.UserFolders, RhiDataMode.SelfContained, [], [], 10, 1000, TargetHasData: true, FreeBytes: 10, TargetBytes: 500);
        Assert.True(plan.EnoughSpace(DataMoveExisting.UseExisting));
        Assert.False(plan.EnoughSpace(DataMoveExisting.CopyOver));
        Assert.False((plan with { FreeBytes = 1200 }).EnoughSpace(DataMoveExisting.CopyOver)); // the destination is rebuilt beside it too
        Assert.True((plan with { FreeBytes = 1600 }).EnoughSpace(DataMoveExisting.CopyOver));
    }

    // Every file under a folder, with its content, for "exactly as it was" (move markers and the record left out).
    private static string Snapshot(string root)
        => string.Join("\n", Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(file => !Path.GetFileName(file).StartsWith(".rhi-data-move", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(file => Path.GetRelativePath(root, file) + "=" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)))));

    [Fact]
    public async Task AGameRunning_RefusesTheMove_AndAPackageInstallHasNoSwitch()
    {
        SeedUserFolders();
        var presenter = new DataLocationPresenter(() => true, _app, RhiDataMode.UserFolders, AppInstallKind.AppImage);
        var asked = false;
        presenter.ConfirmAsync = _ => { asked = true; return Task.FromResult(new DataMoveChoice(true, false, DataMoveExisting.CopyOver)); };

        var refused = await presenter.SwitchAsync();

        Assert.Equal(DataMoveProblem.GameRunning, refused!.Problem);
        Assert.False(asked);
        Assert.False(File.Exists(Path.Combine(_app, "portable.mode")));
        Assert.Equal(DataMoveProblem.GameRunning, new RhiDataMover(_app, () => true).Move(RhiDataMode.SelfContained, false).Problem);

        var package = new DataLocationPresenter(() => false, "/opt/rhi-linux", RhiDataMode.UserFolders, AppInstallKind.Package);
        Assert.False(package.CanSwitch);
        Assert.StartsWith("This RHI was installed from a .deb or .rpm package", package.CannotSwitchNote, StringComparison.Ordinal);
        Assert.Null(await package.SwitchAsync());
    }

    [Fact]
    public async Task TheMove_HoldsRhisOperationGateUntilTheRestart_FlushesFirst_AndGamesAreNotLaunchedMeanwhile()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        SeedUserFolders();
        var events = new List<string>();
        var presenter = new DataLocationPresenter(() => false, _app, RhiDataMode.UserFolders, AppInstallKind.AppImage)
        {
            ConfirmAsync = _ => Task.FromResult(new DataMoveChoice(true, false, DataMoveExisting.CopyOver)),
            BeginOperation = () => { events.Add("gate"); return fx.Vm.Operations.TryBegin("data-move", cancellable: false); },
            FlushBeforeCopy = () => events.Add("flush"),
            RestartInto = _ => { events.Add("restart"); return true; },
            StepForTesting = at => { if (at == "copied") events.Add(fx.Vm.Operations.IsBusy ? "copied while held" : "copied unheld"); }
        };

        Assert.True((await presenter.SwitchAsync())!.Moved);

        Assert.Equal(["gate", "flush", "copied while held", "restart"], events);
        Assert.True(fx.Vm.Operations.IsBusy); // still held: RHI is closing for the restart
        Assert.True(presenter.IsMoving);
    }

    [Fact]
    public async Task Play_IsRefusedWhileRhisDataMoves()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "game")).FullName;
        File.WriteAllBytes(Path.Combine(dir, "game.exe"), [0x4D, 0x5A]);
        var game = new RHI.Core.Models.DetectedGame { Name = "Moving Day", InstallPath = dir, ExecutablePath = Path.Combine(dir, "game.exe"), BinaryDirectory = dir, Source = "Manual", Runner = "Manual Windows" };
        using var fx = await ViewModelFixture.StartAsync([game]);
        fx.Vm.SelectedGame = fx.Vm.AllLibraryGames.Single();
        fx.Vm.DataLocation.IsMoving = true;

        await fx.Vm.LaunchCommand.ExecuteAsync(null);

        Assert.StartsWith("RHI's data is being moved", fx.Vm.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OldShortcuts_PointAtTheStableIconFolder_SoAMoveNeverBreaksTheirIcon()
    {
        var applications = Directory.CreateDirectory(Path.Combine(_root, "applications")).FullName;
        var legacy = Directory.CreateDirectory(Xdg(".local", "share", "rhi-linux", "shortcut-icons")).FullName;
        var stable = Path.Combine(_root, "icons");
        File.WriteAllBytes(Path.Combine(legacy, "rhi-linux-game-a-1234abcd.png"), [1, 2, 3]);
        File.WriteAllText(Path.Combine(applications, "rhi-linux-game-a-1234abcd.desktop"),
            $"[Desktop Entry]\nName=A\nIcon={legacy}/rhi-linux-game-a-1234abcd.png\nX-RHI-Linux-GameKey=a\n");
        File.WriteAllText(Path.Combine(applications, "rhi-linux-game-b-foreign.desktop"), $"[Desktop Entry]\nName=B\nIcon={legacy}/b.png\n"); // not RHI's
        // S24: an Icon= value as written in the file (Desktop Entry escaping: a space as \s).
        File.WriteAllBytes(Path.Combine(legacy, "rhi-linux-game-c d-5678abcd.png"), [4, 5]);
        File.WriteAllText(Path.Combine(applications, "rhi-linux-game-c-5678abcd.desktop"),
            $"[Desktop Entry]\nName=C\nIcon={RHI.Platform.Linux.Paths.DesktopEntryFormat.EscapeString(legacy).Replace(" ", "\\s")}/rhi-linux-game-c\\sd-5678abcd.png\nX-RHI-Linux-GameKey=c\n");
        var service = new RHI.Platform.Linux.Paths.DesktopShortcutService(_ => Task.FromResult<string?>(null), applications, stable);

        Assert.Equal(2, await service.MoveIconsOutOfAsync(legacy));
        Assert.Equal([4, 5], File.ReadAllBytes(Path.Combine(stable, "rhi-linux-game-c d-5678abcd.png")));

        Assert.Contains($"Icon={stable}/rhi-linux-game-a-1234abcd.png", File.ReadAllText(Path.Combine(applications, "rhi-linux-game-a-1234abcd.desktop")), StringComparison.Ordinal);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(stable, "rhi-linux-game-a-1234abcd.png")));
        Assert.Contains($"Icon={legacy}/b.png", File.ReadAllText(Path.Combine(applications, "rhi-linux-game-b-foreign.desktop")), StringComparison.Ordinal);
        Assert.StartsWith(Xdg(".local", "share", "icons"), RHI.Platform.Linux.Paths.DesktopShortcutService.StableIconFolder, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSettingsCard_SwitchesWithTheChoices_AndRestartsRhi()
    {
        SeedUserFolders();
        var restarted = new List<string>();
        var presenter = new DataLocationPresenter(() => false, _app, RhiDataMode.UserFolders, AppInstallKind.AppImage)
        {
            ConfirmAsync = plan => Task.FromResult(new DataMoveChoice(plan.To == RhiDataMode.SelfContained, true, DataMoveExisting.CopyOver)),
            RestartInto = exe => { restarted.Add(exe); return true; }
        };
        var card = DesktopCard(presenter);
        var switchButton = card.GetLogicalDescendants().OfType<Avalonia.Controls.Button>().Single(button => button.Name == "DataLocationSwitch");
        Assert.Equal("Switch to the Data folder beside RHI...", switchButton.Content);
        Assert.True(switchButton.IsVisible);
        var confirm = RHI.Desktop.Views.PlatformDialogViews.DataMoveConfirm(new DataMovePlan(RhiDataMode.UserFolders, RhiDataMode.SelfContained, [], [], 1, 1, true, -1));
        Assert.True(confirm.CopyOver.IsChecked);
        confirm.UseExisting.IsChecked = true;
        Assert.Equal(DataMoveExisting.UseExisting, confirm.Choice(go: true).Existing);

        var result = await presenter.SwitchAsync();

        Assert.True(result!.Moved);
        Assert.True(File.Exists(Path.Combine(_app, "portable.mode")));
        Assert.Single(restarted);
        Assert.Equal("Switched data location. RHI restarts now.", presenter.StatusText);
    }

    private static Avalonia.Controls.Border DesktopCard(DataLocationPresenter presenter)
        => RHI.Desktop.Views.DataLocationSettingsCard.Create(presenter, _ => null, _ => { });

    private sealed class PowerCut : Exception;

    // "rhi-linux.*" as a search pattern also matches "rhi-linux" itself, so the names are compared here.
    private static IEnumerable<string> SetAside(string parent)
        => Directory.GetDirectories(parent).Select(Path.GetFileName).Where(name => name!.StartsWith("rhi-linux.", StringComparison.Ordinal))!;
}
