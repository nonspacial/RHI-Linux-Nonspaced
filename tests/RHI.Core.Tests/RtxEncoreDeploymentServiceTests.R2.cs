using System.Net;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>w15/extras-fg fix round 2 (Sol r2 S10): RTX Encore's mutations go through one gate.</summary>
public sealed partial class RtxEncoreDeploymentServiceTests
{
    /// <summary>RTX Encore installed with Keep, and Replace started and held in Intel's SDK download (the gate is held).</summary>
    private async Task<(RtxEncoreDeploymentService Service, ManualResetEventSlim Hold, Task<ComponentOperationResult> Replace)> HeldInTheSdkWaitAsync(string cacheName)
    {
        var bytes = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["libxess.dll"] = Pe(0x41, 4000), ["libxess_fg.dll"] = Pe(0x42, 4000), ["libxell.dll"] = Pe(0x43, 4000),
            ["LICENSE.txt"] = "Intel licence"u8.ToArray()
        };
        var hold = new ManualResetEventSlim(true);
        var waiting = new TaskCompletionSource();
        var http = new HttpClient(new GameLinkCatalogueTests.Fake(request =>
        {
            if (!hold.IsSet) { waiting.TrySetResult(); hold.Wait(TimeSpan.FromSeconds(30)); }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes[Path.GetFileName(request.RequestUri!.AbsolutePath)]), RequestMessage = request };
        }));
        IntelXessFile Fake(IntelXessFile file) => file with { Size = bytes[file.Name].Length, Sha256 = FileHash.Sha256HexOf(bytes[file.Name]) };
        var xessCache = Path.Combine(_root, cacheName);
        var xess = new IntelXessFiles(http, xessCache)
        {
            EncoreFiles = [Fake(IntelXessFiles.LibXess), Fake(IntelXessFiles.LibXessFg), Fake(IntelXessFiles.LibXell)],
            LicenseFile = Fake(IntelXessFiles.License)
        };
        var service = ServiceWithXess(new EncoreHandler(), xess);
        Assert.True((await service.InstallAsync(_game)).Success);
        Assert.True((await service.SetKeepGameIntelFilesAsync(_game, keep: true, gameRunning: false)).Success);
        Directory.Delete(xessCache, recursive: true); // Replace downloads Intel's SDK again
        hold.Reset();
        var replace = Task.Run(() => service.SetKeepGameIntelFilesAsync(_game, keep: false, gameRunning: false));
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(30));
        return (service, hold, replace);
    }

    // Sol r3 S15: while the gate is held (the Intel change in Intel's SDK download), choosing another RTX Encore setting —
    // a choice or a number — returns at once with its row greyed out; each write lands once the gate is free.
    [Fact]
    public async Task EncoreSettings_WhileTheGateIsHeld_ApplyWithoutBlocking_AndLandAfterwards()
    {
        var (service, hold, replace) = await HeldInTheSdkWaitAsync("xess-cache-s15");
        try
        {
            var path = Path.Combine(_records.Find(_game, ManagedComponentKind.RtxEncore)!.BinaryDirectory, RtxEncoreConfig.FileName);
            var sections = FgSettingsBuilder.RtxEncore(path, (section, key, value) => service.SetConfigValueAsync(_game, section, key, value));
            var mode = sections[0].Rows.Single(row => row.Label == UiLocalizationService.Text("Enc.Mode"));
            var frameLimit = sections[0].Rows.Single(row => row.IsNumber && row.Label == UiLocalizationService.Text("Enc.FrameLimit"));
            foreach (var row in sections.SelectMany(section => section.Rows)) row.Refresh();

            await Task.Run(() => { mode.SelectedIndex = 1; frameLimit.NumberText = "141"; }).WaitAsync(TimeSpan.FromSeconds(5)); // returns at once

            Assert.False(mode.IsEnabled);
            Assert.False(frameLimit.IsEnabled);
            Assert.False(mode.Pending!.IsCompleted);
            Assert.False(frameLimit.Pending!.IsCompleted);
            hold.Set();
            await Task.WhenAll(replace, mode.Pending, frameLimit.Pending).WaitAsync(TimeSpan.FromSeconds(60));
            var text = File.ReadAllText(path);
            Assert.Equal("fixed", RtxEncoreConfig.Get(text, "frameGeneration", "mode"));
            Assert.Equal("141", RtxEncoreConfig.Get(text, "nativeMenuFeatures", "reflexFrameLimit"));
            Assert.True(mode.IsEnabled);
            Assert.Equal("141", frameLimit.NumberText);
            Assert.Contains(_records.Find(_game, ManagedComponentKind.RtxEncore)!.Files, f => Path.GetFileName(f.Path) == RtxEncoreConfig.FileName);
        }
        finally { hold.Set(); }
    }

    // S10: Replace (Game's Intel files) waits for Intel's SDK download; another ⚙ setting written meanwhile (it creates
    // rtx-encore.jsonc and lists it on the record) is not lost when the Intel change commits.
    [Fact]
    public async Task AnotherSettingWrittenDuringTheIntelSdkWait_IsKeptOnTheRecord()
    {
        var (service, hold, replace) = await HeldInTheSdkWaitAsync("xess-cache-r2");
        var setting = Task.Run(() => service.SetConfigValueAsync(_game, "frameGeneration", "mode", "fixed"));
        await Task.Delay(300);
        hold.Set();
        var results = await Task.WhenAll(replace, setting).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.All(results, result => Assert.True(result.Success, result.Message));
        var record = _records.Find(_game, ManagedComponentKind.RtxEncore)!;
        Assert.Contains(record.Files, f => Path.GetFileName(f.Path) == RtxEncoreConfig.FileName);
        Assert.False(service.KeepsGameIntelFiles(_game));
    }

    // S10: a row whose asynchronous write is pending stays greyed out when another row's change refreshes every row.
    [Fact]
    public async Task ARowWithAPendingWrite_StaysDisabled_ThroughRefresh()
    {
        var write = new TaskCompletionSource<ComponentOperationResult>();
        var row = FgSettingsBuilder.RtxEncoreIntel(keep: false, keepByDefault: false, _ => write.Task).Rows.Single();
        row.SelectedIndex = 1;

        row.Refresh(); // another row's ShowMessage refreshes every row

        Assert.False(row.IsEnabled);
        write.SetResult(ComponentOperationResult.Ok(""));
        await row.Pending!;
        Assert.True(row.IsEnabled);
    }

    // w15/tune merge: a Tune step installs RTX Encore inside NewInstallsCarry; the record its install writes (through RTX
    // Encore's gate, which runs the change on the thread pool) carries the step's identity, so Untune finds it.
    [Fact]
    public async Task AnInstallInsideATuneStep_CarriesTheStepsIdentity()
    {
        var service = Service(new EncoreHandler());
        using (LinuxDeploymentRecordStore.NewInstallsCarry(_game, "tune-step-encore"))
            Assert.True((await service.InstallAsync(_game)).Success);

        Assert.Equal("tune-step-encore", _records.Find(_game, ManagedComponentKind.RtxEncore)!.InstallId);
        Assert.True((await service.SetConfigValueAsync(_game, "frameGeneration", "mode", "fixed")).Success); // a later write keeps it
        Assert.Equal("tune-step-encore", _records.Find(_game, ManagedComponentKind.RtxEncore)!.InstallId);
    }
}
