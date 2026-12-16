using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #363 (upstream 2.9.6.x RtxEncoreService.NoDlssRuntimes): in a game without DLSS of its own, RTX Encore's install adds
/// NVIDIA's DLSS 310.9.16 and the frame generation files (Streamline 2.14.16, DLSS-G 310.9.16) checked against the builds
/// RTX Encore accepts, never over a file already in the game folder, kept out of DLSS swaps, and taken out on removal.
/// </summary>
public sealed partial class RtxEncoreDeploymentServiceTests
{
    private const string NoDlssSrUrl = "https://github.com/rhi-tests/rhi-repo/releases/download/dlss-310.9.16/nvngx_dlss_310.9.16.zip";
    private const string NoDlssFgUrl = "https://github.com/rhi-tests/rhi-repo/releases/download/dlssg-310.9.16/nvngx_dlssg_310.9.16.zip";
    private const string NoDlssSlUrl = "https://github.com/rhi-tests/rhi-repo/releases/download/streamline-2.14.16.0/streamline_2.14.16.0.zip";
    private static readonly string[] NoDlssStreamline = ["sl.interposer.dll", "sl.common.dll", "sl.dlss_g.dll", "sl.reflex.dll", "sl.pcl.dll", "sl.dlss.dll"];
    private static readonly byte[] NoDlssSr = PeVersionReaderTests.BuildVersionedPe("310.9.16.0", "310.9.16.0", 80 * 1024, extraStrings: [("CompanyName", "NVIDIA")]);
    private static byte[] NoDlssFile(string name) => Pe((byte)(0x40 + Array.IndexOf(NoDlssStreamline, name) + 1));
    private static readonly string[] FrameGenNames = [RtxEncoreDeploymentService.DlssgFile, .. NoDlssStreamline];

    /// <summary>The test bytes as the accepted builds (RTX Encore's real table names NVIDIA's own hashes).</summary>
    private static IReadOnlyList<(string File, string[] Sha256)> TestBuilds()
        => FrameGenNames.Select(name => (name, new[] { FileHash.Sha256HexOf(NoDlssFile(name)).ToLowerInvariant() })).ToArray();

    private RtxEncoreDeploymentService NoDlssService(EncoreHandler handler)
    {
        var service = Service(handler);
        service.FrameGenBuilds = TestBuilds();
        return service;
    }

    [Fact]
    public async Task AGameWithoutDlss_GetsNvidiasFiles_WithTheInstall_AndRemovalTakesThem()
    {
        File.Delete(Path.Combine(_bin, "nvngx_dlss.dll"));
        Assert.Null(RtxEncoreDeploymentService.IneligibleReason(_game)); // no longer refused (#363)
        var service = NoDlssService(new EncoreHandler { OfferNoDlssFiles = true });

        var result = await service.InstallAsync(_game);

        Assert.True(result.Success, result.Message);
        Assert.Contains(RtxEncoreDeploymentService.NoDlssUpscalingAddedNote, result.Message, StringComparison.Ordinal);
        Assert.Contains(RtxEncoreDeploymentService.NoDlssFrameGenAddedNote, result.Message, StringComparison.Ordinal);
        Assert.Equal(NoDlssSr, File.ReadAllBytes(Path.Combine(_bin, "nvngx_dlss.dll")));
        foreach (var name in FrameGenNames) Assert.Equal(NoDlssFile(name), File.ReadAllBytes(Path.Combine(_bin, name)));
        var record = _records.Find(_game, ManagedComponentKind.RtxEncore)!;
        Assert.Equal(FrameGenNames.Append(RtxEncoreDeploymentService.UpscalingFile).Order(), RtxEncoreDeploymentService.NoDlssNames(record).Order());
        Assert.All(record.Files.Where(f => Path.GetFileName(f.Path).StartsWith("sl.") || Path.GetFileName(f.Path).StartsWith("nvngx_")), f => Assert.False(f.ExistedBeforeInstall));

        // A game update that brings its own sl.common.dll: that file is the game's now and stays; the rest go.
        File.WriteAllBytes(Path.Combine(_bin, "sl.common.dll"), [9, 9, 9]);
        var removed = await service.RemoveAsync(_game);

        Assert.True(removed.Success, removed.Message);
        Assert.False(File.Exists(Path.Combine(_bin, "nvngx_dlss.dll")));
        Assert.False(File.Exists(Path.Combine(_bin, "sl.interposer.dll")));
        Assert.Equal([9, 9, 9], File.ReadAllBytes(Path.Combine(_bin, "sl.common.dll")));
        Assert.Null(_records.Find(_game, ManagedComponentKind.RtxEncore));
    }

    [Fact]
    public async Task NeverOverTheGamesOwnFiles_AndNotBesideRhisOptiScalerOrHsf()
    {
        // The game ships DLSS and Streamline: nothing is added, and the install says nothing about it.
        File.WriteAllBytes(Path.Combine(_bin, "sl.interposer.dll"), [7, 7, 7]);
        var handler = new EncoreHandler { OfferNoDlssFiles = true };
        var own = await NoDlssService(handler).InstallAsync(_game);
        Assert.True(own.Success, own.Message);
        Assert.Empty(RtxEncoreDeploymentService.NoDlssNames(_records.Find(_game, ManagedComponentKind.RtxEncore)));
        Assert.DoesNotContain("NVIDIA's", own.Message, StringComparison.Ordinal);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(_bin, "nvngx_dlss.dll")));
        Assert.Equal([7, 7, 7], File.ReadAllBytes(Path.Combine(_bin, "sl.interposer.dll")));
        Assert.True((await NoDlssService(handler).RemoveAsync(_game)).Success);

        // No DLSS, a file of the user's under a frame generation name: upscaling only, the file named and left alone.
        File.Delete(Path.Combine(_bin, "nvngx_dlss.dll"));
        File.Delete(Path.Combine(_bin, "sl.interposer.dll"));
        File.WriteAllBytes(Path.Combine(_bin, "sl.pcl.dll"), [7, 7, 7]);
        var service = NoDlssService(handler);
        var taken = await service.InstallAsync(_game);
        Assert.True(taken.Success, taken.Message);
        Assert.Contains(RtxEncoreDeploymentService.NoDlssUpscalingAddedNote, taken.Message, StringComparison.Ordinal);
        Assert.Contains(RtxEncoreDeploymentService.NoDlssFrameGenSkippedPrefix + RtxEncoreDeploymentService.NoDlssReasonTakenPrefix, taken.Message, StringComparison.Ordinal);
        Assert.Equal([7, 7, 7], File.ReadAllBytes(Path.Combine(_bin, "sl.pcl.dll")));
        Assert.False(File.Exists(Path.Combine(_bin, RtxEncoreDeploymentService.DlssgFile)));
        Assert.True((await service.RemoveAsync(_game)).Success);
        Assert.False(File.Exists(Path.Combine(_bin, "nvngx_dlss.dll")));
        Assert.Equal([7, 7, 7], File.ReadAllBytes(Path.Combine(_bin, "sl.pcl.dll")));
        File.Delete(Path.Combine(_bin, "sl.pcl.dll"));

        // RHI's HSF brings DLSS-G itself: no frame generation files; RHI's OptiScaler: nothing at all.
        _records.Upsert(new LinuxDeploymentRecord { GameKey = LinuxDeploymentRecordStore.GameKey(_game), GameName = _game.Name, Component = ManagedComponentKind.Hsf, BinaryDirectory = _bin, Version = "0.12" });
        var hsf = await service.InstallAsync(_game);
        Assert.Contains(RtxEncoreDeploymentService.NoDlssFrameGenSkippedPrefix + RtxEncoreDeploymentService.NoDlssReasonHsf, hsf.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_bin, "sl.interposer.dll")));
        Assert.True((await service.RemoveAsync(_game)).Success);
        _records.Remove(_game, ManagedComponentKind.Hsf);
        _records.Upsert(new LinuxDeploymentRecord { GameKey = LinuxDeploymentRecordStore.GameKey(_game), GameName = _game.Name, Component = ManagedComponentKind.OptiScaler, BinaryDirectory = _bin, Version = "0.9" });
        var opti = await service.InstallAsync(_game);
        Assert.Contains(RtxEncoreDeploymentService.NoDlssUpscalingSkippedPrefix + RtxEncoreDeploymentService.NoDlssReasonOptiScaler, opti.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_bin, "nvngx_dlss.dll")));
    }

    [Fact]
    public async Task ABuildRtxEncoreDoesNotAccept_IsNotPlaced_AndTheInstallGoesOn()
    {
        File.Delete(Path.Combine(_bin, "nvngx_dlss.dll"));
        var service = Service(new EncoreHandler { OfferNoDlssFiles = true }); // the real table: the test bytes are not NVIDIA's builds

        var result = await service.InstallAsync(_game);

        Assert.True(result.Success, result.Message);
        Assert.Contains(RtxEncoreDeploymentService.NoDlssFrameGenSkippedPrefix + RtxEncoreDeploymentService.NoDlssReasonBadBuild, result.Message, StringComparison.Ordinal);
        Assert.Contains(RtxEncoreDeploymentService.NoDlssUpscalingAddedNote, result.Message, StringComparison.Ordinal); // 310.9.x by NVIDIA
        Assert.False(File.Exists(Path.Combine(_bin, "sl.interposer.dll")));
        Assert.False(File.Exists(Path.Combine(_bin, RtxEncoreDeploymentService.DlssgFile)));
    }

    [Fact]
    public async Task RtxEncoresDlssFile_IsKeptOutOfDlssSwaps()
    {
        File.Delete(Path.Combine(_bin, "nvngx_dlss.dll"));
        var service = NoDlssService(new EncoreHandler { OfferNoDlssFiles = true });
        Assert.True((await service.InstallAsync(_game)).Success);
        var dlss = new DlssManagerService(new HttpClient(new EncoreHandler()), new TransactionalFileDeploymentService(), Path.Combine(_root, "cache-dlss2"));
        var defaults = new LinuxDlssDefaultsService(dlss, _records);

        var detection = defaults.ExcludeOwnedTargets(_game, dlss.Detect(_game, indexedFiles: null, protectedFiles: null, CancellationToken.None));

        Assert.DoesNotContain(detection.DlssPaths, path => Path.GetFileName(path) == "nvngx_dlss.dll");
        Assert.DoesNotContain(detection.DlssgPaths, path => Path.GetFileName(path) == RtxEncoreDeploymentService.DlssgFile);
        Assert.Empty(detection.StreamlineFolders);
    }

    // The ⚙'s Games without DLSS section (upstream's): Upscaling is one choice (None = off, else on with that engine), then
    // Output, Motion estimation and Frame generation, each written into rtx-encore.jsonc and read back when it reopens.
    [Fact]
    public void GamesWithoutDlss_Settings_WriteTheJsonc_AndReadBack()
    {
        var path = Path.Combine(_bin, RtxEncoreConfig.FileName);
        File.WriteAllText(path, "{\n}\n");
        ComponentSettingSection Section() => FgSettingsBuilder.RtxEncore(path, FgSettingsWriters.Encore(path)).Single(s => s.Title == UiLocalizationService.Text("Enc.SectionNoDlss"));
        var rows = Section().Rows;
        foreach (var row in rows) row.Refresh();
        Assert.Equal(0, rows[0].SelectedIndex); // None by default

        rows[0].SelectedIndex = 3; // NIS
        rows[1].SelectedIndex = 1; // Screen resolution
        rows[2].SelectedIndex = 4; // Optical Flow (Fast)
        rows[3].SelectedIndex = 1; // On

        var text = File.ReadAllText(path);
        Assert.Equal("true", RtxEncoreConfig.Get(text, "dlssSuperResolution", "dlssWithoutGameDlss"));
        Assert.Equal("nis", RtxEncoreConfig.Get(text, "dlssSuperResolution", "dlssWithoutGameDlssEngine"));
        Assert.Equal("screen", RtxEncoreConfig.Get(text, "dlssSuperResolution", "dlssWithoutGameDlssOutput"));
        Assert.Equal("fast", RtxEncoreConfig.Get(text, "dlssSuperResolution", "presentOpticalFlow"));
        Assert.Equal("true", RtxEncoreConfig.Get(text, "frameGeneration", "frameGenerationWithoutGameFg"));
        Assert.Equal([3, 1, 4, 1], Section().Rows.Select(r => r.SelectedIndex));

        Section().Rows[0].SelectedIndex = 0; // None: off, the engine kept for next time
        Assert.Equal("false", RtxEncoreConfig.Get(File.ReadAllText(path), "dlssSuperResolution", "dlssWithoutGameDlss"));
        Assert.Equal(0, Section().Rows[0].SelectedIndex);
        Assert.Contains(RtxEncoreSettings.NoDlssEngine, RtxEncoreSettings.All); // presets carry them too
    }

    // The install says what RHI added, and warns when ReShade is dxgi.dll (RTX Encore #133); the ⚙ says it again while
    // the frame generation files are in, and a file the user removed is named as removed.
    [Fact]
    public async Task WithReShadeAsDxgi_TheInstallAndTheCogWarn_AndTheCogSaysWhatRhiAdded()
    {
        File.Delete(Path.Combine(_bin, "nvngx_dlss.dll"));
        _records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(_game), GameName = _game.Name, Component = ManagedComponentKind.ReShade, BinaryDirectory = _bin,
            Version = "6.4.1", Files = [new LinuxDeployedFile { Path = Path.Combine(_bin, "dxgi.dll"), Sha256 = new string('a', 64) }]
        });
        var service = NoDlssService(new EncoreHandler { OfferNoDlssFiles = true });
        Assert.Equal(FgSettingsBuilder.NoDlssText(false, null), UiLocalizationService.Text("Enc.NoDlssBeforeInstall"));

        var result = await service.InstallAsync(_game);

        Assert.True(result.Success, result.Message);
        Assert.EndsWith(RtxEncoreDeploymentService.DlssFgReShadeDxgiNote, result.Message, StringComparison.Ordinal);
        Assert.True(service.ReShadeIsDxgi(_game));
        var status = service.ReadNoDlssStatus(_game)!;
        Assert.Equal(new RtxEncoreDeploymentService.NoDlssStatus(true, true, true, true), status);
        var lines = FgSettingsBuilder.RtxEncoreLines(true, false, null, null, false, status, reShadeIsDxgi: true);
        Assert.Contains(ComponentDialogLine.Warning(UiLocalizationService.Text("Enc.DlssFgReShadeWarning")), lines);
        Assert.Contains(ComponentDialogLine.Plain(UiLocalizationService.Text("Enc.NoDlssHere") + " "
            + UiLocalizationService.Format("Enc.NoDlssInstalledBy", UiLocalizationService.Text("Enc.NoDlssUpscalingFile")) + " "
            + UiLocalizationService.Format("Enc.NoDlssInstalledBy", UiLocalizationService.Text("Enc.NoDlssFgFiles"))), lines);

        File.Delete(Path.Combine(_bin, "sl.pcl.dll")); // the user took one out
        var after = service.ReadNoDlssStatus(_game)!;
        Assert.False(after.FrameGenPresent);
        Assert.Contains(UiLocalizationService.Text("Enc.NoDlssUserRemoved"), FgSettingsBuilder.NoDlssText(true, after), StringComparison.Ordinal);
        Assert.DoesNotContain(ComponentDialogLine.Warning(UiLocalizationService.Text("Enc.DlssFgReShadeWarning")),
            FgSettingsBuilder.RtxEncoreLines(true, false, null, null, false, after, reShadeIsDxgi: true));
    }

    // Sol r1 S3 (upstream ReconcileNoDlssRuntimesAsync): RTX Encore first, then HSF (or OptiScaler): RTX Encore's frame
    // generation files go (OptiScaler: its upscaling file too), only RHI's unchanged copies, journaled on its record.
    [Fact]
    public async Task EncoreThenHsf_TakesEncoresFrameGenerationFilesOut_AndItsRecordMatches()
    {
        File.Delete(Path.Combine(_bin, "nvngx_dlss.dll"));
        var service = NoDlssService(new EncoreHandler { OfferNoDlssFiles = true });
        Assert.True((await service.InstallAsync(_game)).Success);
        File.WriteAllBytes(Path.Combine(_bin, "sl.pcl.dll"), [8, 8]); // replaced since (a game update): the game's now
        _records.Upsert(new LinuxDeploymentRecord { GameKey = LinuxDeploymentRecordStore.GameKey(_game), GameName = _game.Name, Component = ManagedComponentKind.Hsf, BinaryDirectory = _bin, Version = "0.12" });

        var note = await service.ReconcileNoDlssAsync(_game);

        Assert.Equal(RtxEncoreDeploymentService.NoDlssFrameGenTakenOutNote, note);
        foreach (var name in FrameGenNames.Where(n => n != "sl.pcl.dll")) Assert.False(File.Exists(Path.Combine(_bin, name)), name);
        Assert.Equal([8, 8], File.ReadAllBytes(Path.Combine(_bin, "sl.pcl.dll")));
        Assert.True(File.Exists(Path.Combine(_bin, "nvngx_dlss.dll"))); // upscaling stays beside HSF
        var record = _records.Find(_game, ManagedComponentKind.RtxEncore)!;
        Assert.Equal([RtxEncoreDeploymentService.UpscalingFile], RtxEncoreDeploymentService.NoDlssNames(record));
        Assert.DoesNotContain(record.Files, f => FrameGenNames.Contains(Path.GetFileName(f.Path)));
        Assert.Equal("", await service.ReconcileNoDlssAsync(_game)); // nothing left to do

        _records.Upsert(new LinuxDeploymentRecord { GameKey = LinuxDeploymentRecordStore.GameKey(_game), GameName = _game.Name, Component = ManagedComponentKind.OptiScaler, BinaryDirectory = _bin, Version = "0.9" });
        Assert.Equal(RtxEncoreDeploymentService.NoDlssUpscalingTakenOutNote, await service.ReconcileNoDlssAsync(_game));
        Assert.False(File.Exists(Path.Combine(_bin, "nvngx_dlss.dll")));
        Assert.Empty(RtxEncoreDeploymentService.NoDlssNames(_records.Find(_game, ManagedComponentKind.RtxEncore)));
        Assert.True((await service.RemoveAsync(_game)).Success);
    }
}
