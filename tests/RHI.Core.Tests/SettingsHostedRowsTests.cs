using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Detection.Xbox;

namespace RHI.Core.Tests;

/// <summary>
/// Rows other lanes put into Settings, hosted by vmsplit's <see cref="SettingsViewModel"/> at integration: scan's
/// "Xbox / Game Pass folders" list (#90) and parity's Accounts &amp; updates presenters (#100, #163, #99).
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class SettingsHostedRowsTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rhi-settings-rows-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task XboxFolders_IsHosted_SavesThroughTheStore_AndRescansTheDetectorsThatReadIt()
    {
        // Merge review finding 1 (seam e10cd42): the save really re-runs the Xbox and Wine detectors, and only them.
        var xbox = new CountingDetector(XboxGameDetector.SourceName);
        var wine = new CountingDetector("Wine");
        var other = new CountingDetector("Steam");
        using var fx = await ViewModelFixture.StartAsync([], detectors: [xbox, wine, other]);
        var folders = Assert.IsType<XboxFoldersPresenter>(fx.Vm.Settings.XboxFolders);
        var installerApp = Directory.CreateDirectory(Path.Combine(_root, "installer-state")).FullName;
        var (xboxScans, wineScans, otherScans) = (xbox.Scans, wine.Scans, other.Scans);

        Assert.Null(folders.Add(installerApp));

        for (var i = 0; i < 400 && (xbox.Scans == xboxScans || wine.Scans == wineScans || fx.Vm.IsBusy); i++) await Task.Delay(10);
        Assert.Equal((xboxScans + 1, wineScans + 1, otherScans), (xbox.Scans, wine.Scans, other.Scans));
        Assert.Equal([installerApp], folders.Folders);
        Assert.Equal([installerApp], new XboxFolderStore(Path.Combine(fx.ConfigDir, "xbox-folders.json")).Folders());
        Assert.Equal(["Wine", XboxGameDetector.SourceName], SettingsViewModel.XboxFolderDetectors.Order(StringComparer.Ordinal));
        Assert.Null(folders.Remove(installerApp));
        Assert.Empty(new XboxFolderStore(Path.Combine(fx.ConfigDir, "xbox-folders.json")).Folders());
    }

    private sealed class CountingDetector(string name) : IGameDetector
    {
        private int _scans;
        public int Scans => Volatile.Read(ref _scans);
        public string Name => name;
        public Task<IReadOnlyList<DetectedGame>> DetectAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _scans);
            return Task.FromResult<IReadOnlyList<DetectedGame>>([]);
        }
    }

    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("offline test");
    }
}
