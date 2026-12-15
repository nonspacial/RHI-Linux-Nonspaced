using System.IO.Compression;
using System.Net;
using System.Text;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Network;

namespace RHI.Core.Tests;

/// <summary>
/// #324 (upstream 2.9.6, 2.9.6.3, 2.9.6.4): one update check at a time (a second click says so, the hourly one waits its turn);
/// the status bar says what a slow check downloads; a release its author pulled never moves a game to an older version
/// (Component Updates lists it with Roll back and Keep); GitHub API answers come compressed; an expired token gets a pop-up
/// once per token.
/// </summary>
[Collection(UiLanguageCollection.Name)]
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class PlatformUpdateChecksTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rhi-w15-checks-" + Guid.NewGuid().ToString("N"))).FullName;

    public PlatformUpdateChecksTests() => UiLanguageService();

    private static void UiLanguageService() => UiLocalizationService.Apply("en-US");

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    // ── One check at a time, and what it waits for ────────────────────────────────

    [Fact]
    public async Task OneCheckAtATime_ASecondRequestSaysSo_AndTheHourlyOneWaitsItsTurn()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = 0;
        var firstIn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fx.Vm.Updates.UpdateAll.InsideCheckGateForTesting = async () =>
        {
            Interlocked.Increment(ref entered);
            firstIn.TrySetResult();
            await hold.Task;
        };
        fx.Vm.Updates.CheckLoopEnabled = true;

        var first = fx.Vm.Updates.RequestCheckPass();
        await firstIn.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(fx.Vm.Updates.IsUpdateCheckRunning);

        _ = fx.Vm.Updates.RequestCheckFromUser(); // Refresh while a check runs
        Assert.StartsWith("Already checking for updates. The status bar shows what it's waiting for.", fx.Vm.StatusText, StringComparison.Ordinal);

        var loop = fx.Vm.Updates.RunCheckOnlyPassAsync(CancellationToken.None); // the loop's own check pass joins the running one
        hold.SetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(30));
        await loop.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(1, entered); // never two checks (the hourly Update All pass waits its turn: ManualUpdateAll_Waits…)
        Assert.False(fx.Vm.Updates.IsUpdateCheckRunning);
    }

    [Fact]
    public async Task ManualUpdateAll_WaitsForARunningCheck_TheyNeverCheckAtTheSameTime()
    {
        var records = new LinuxDeploymentRecordStore(Path.Combine(_root, "deployments.json"));
        var game = Game(records, "Shared", ManagedComponentKind.RenoDX);
        var backend = new PullBackend(new ManagedUpdateCheck(true, false, "current"));
        var service = new LinuxUpdateAllService(records, backend);
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inside = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.InsideCheckGateForTesting = async () => { inside.TrySetResult(); await hold.Task; };

        var check = service.CheckOnlyAsync([game], (_, _) => Task.FromResult<IReadOnlyList<string>>([]), stop: null);
        await inside.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var updateAll = service.RunAsync([game], _ => [], LinuxUpdateRunMode.Manual);
        await Task.Delay(200);
        Assert.Equal(0, backend.Checks); // Update All has not started checking beside the running check
        Assert.True(service.IsChecking);

        hold.SetResult();
        await check.WaitAsync(TimeSpan.FromSeconds(30));
        await updateAll.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(2, backend.Checks); // one each, one after the other
    }

    [Fact]
    public async Task RefreshWhileACheckRuns_SaysSo_AndNoSecondCheckFollows()
    {
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scanner = new ScanThen(); // the rescan ends the running check before it returns
        using var fx = await ViewModelFixture.StartAsync([], detectors: [scanner]);
        var entered = 0;
        var firstIn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fx.Vm.Updates.UpdateAll.InsideCheckGateForTesting = async () =>
        {
            Interlocked.Increment(ref entered);
            firstIn.TrySetResult();
            await hold.Task;
        };
        fx.Vm.Updates.CheckLoopEnabled = true;
        var first = fx.Vm.Updates.RequestCheckPass();
        await firstIn.Task.WaitAsync(TimeSpan.FromSeconds(30));

        scanner.During = async () =>
        {
            hold.SetResult();
            await first.WaitAsync(TimeSpan.FromSeconds(30));
        };
        scanner.Arm();
        await fx.Vm.RefreshCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(60));
        await first.WaitAsync(TimeSpan.FromSeconds(30));
        await (fx.Vm.Updates.LastCheckRequest ?? Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(1, entered);
        Assert.StartsWith("Already checking for updates.", fx.Vm.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DownloadProgress_NamesTheReleaseFile_NotTheCdnItRedirectsTo()
    {
        var reports = new List<DownloadProgressReport>();
        var http = new HttpClient(new Answer(request =>
        {
            request.RequestUri = new Uri("https://release-assets.githubusercontent.com/github-production-release-asset/123/9f8e7d6c?sp=r&sig=x");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[1000]) };
        }));
        using (DownloadProgress.ReportTo(reports.Add))
        using (var download = await TrustedDownload.DownloadToTempAsync(http, "https://github.com/someone/x/releases/download/v1/renodx-ue-extended.addon64",
            Path.Combine(_root, "a.addon64"), TrustedDownloadPolicy.GitHubReleases)) { }

        Assert.NotEmpty(reports);
        Assert.All(reports, report => Assert.Equal("renodx-ue-extended.addon64", report.File));
    }

    [Fact]
    public async Task ManualUpdateAll_RespectsAPulledReShade_ThatItWouldOtherwiseRefresh()
    {
        var records = new LinuxDeploymentRecordStore(Path.Combine(_root, "deployments.json"));
        var game = Game(records, "ReShade Game", ManagedComponentKind.ReShade);
        // Stable ReShade: Update All puts it in again whatever the check says; the author's latest is older now.
        var check = new ManagedUpdateCheck(true, false, "same release", InstalledVersion: "6.5.0", LatestVersion: "6.4.1");

        var refreshed = new PullBackend(check);
        await new LinuxUpdateAllService(records, refreshed).RunAsync([game], _ => [], LinuxUpdateRunMode.Manual);
        Assert.Equal(1, refreshed.Updates); // without the hold: the usual refresh

        var held = new PullBackend(check);
        var pulled = new PulledReleases(null);
        var result = await new LinuxUpdateAllService(records, held) { PulledReleases = pulled }.RunAsync([game], _ => [], LinuxUpdateRunMode.Manual);
        Assert.Equal(0, held.Updates);
        Assert.Equal(0, result.FailedCount);
        Assert.Equal(("ReShade", "6.5.0", "6.4.1"), pulled.Active.Select(pull => (pull.Component, pull.Current, pull.Latest)).Single());
    }

    [Fact]
    public async Task S20_ManualUpdateAll_KeepsReShadeAsItIs_WhenThePulledReleaseLookupFails()
    {
        var records = new LinuxDeploymentRecordStore(Path.Combine(_root, "deployments.json"));
        var game = Game(records, "Offline Game", ManagedComponentKind.ReShade);
        var backend = new PullBackend(new ManagedUpdateCheck(true, false, "reshade.me unreachable", CouldNotCheck: true));

        var result = await new LinuxUpdateAllService(records, backend) { PulledReleases = new PulledReleases(null) }
            .RunAsync([game], _ => [], LinuxUpdateRunMode.Manual);

        Assert.Equal(0, backend.Updates); // the refresh would resolve the latest itself and could put an older one in
        Assert.Equal(1, result.UncheckedCount);
        Assert.Equal(0, result.FailedCount);
    }

    [Fact]
    public async Task ASlowCheck_ShowsWhatItDownloads_InTheStatusBar()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        string? shown = null;
        var payload = new byte[3 * 1048576];
        var target = Path.Combine(_root, "renodx-ue-extended.addon64");
        fx.Vm.Updates.UpdateAll.InsideCheckGateForTesting = async () =>
        {
            var body = new SteppingStream(payload, afterFirstRead: () => shown = fx.Vm.Activity.Current);
            var http = new HttpClient(new Answer(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(body) { Headers = { ContentLength = payload.Length } }
            }));
            using var download = await TrustedDownload.DownloadToTempAsync(http,
                "https://github.com/someone/renodx/releases/download/v1/renodx-ue-extended.addon64", target, TrustedDownloadPolicy.GitHubReleases);
        };

        await fx.Vm.Updates.RunCheckOnlyPassAsync(CancellationToken.None);

        Assert.NotNull(shown);
        Assert.StartsWith("Checking for updates: downloading renodx-ue-extended.addon64 (", shown, StringComparison.Ordinal);
        Assert.EndsWith(" of 3.0 MB)", shown, StringComparison.Ordinal);
        Assert.Equal("", fx.Vm.Activity.Current); // the check ended: nothing left on the bar
    }

    [Fact]
    public void ProgressText_NamesTheNewestDownload_AndCountsTheOthers()
    {
        var progress = new UpdateCheckProgress();
        Assert.Equal("Checking for updates: downloading a.addon64 (12 of 65 MB)",
            progress.Report(new DownloadProgressReport("a.addon64", 12L * 1048576, 65L * 1048576, false)));
        Assert.Equal("Checking for updates: downloading b.zip (1.5 MB) and 1 more",
            progress.Report(new DownloadProgressReport("b.zip", 1572864, null, false)));
        Assert.Equal("Checking for updates: downloading a.addon64 (12 of 65 MB)",
            progress.Report(new DownloadProgressReport("b.zip", 1572864, null, true)));
        Assert.Equal("Checking for updates...", progress.Report(new DownloadProgressReport("a.addon64", 65L * 1048576, 65L * 1048576, true)));
    }

    [Fact]
    public async Task DownloadProgress_ReachesOnlyTheFlowThatAsked()
    {
        var reports = new List<DownloadProgressReport>();
        var http = new HttpClient(new Answer(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[600 * 1024]) }));
        var url = "https://github.com/someone/x/releases/download/v1/x.zip";
        using (var outside = await TrustedDownload.DownloadToTempAsync(http, url, Path.Combine(_root, "x1.zip"), TrustedDownloadPolicy.GitHubReleases)) { }
        Assert.Empty(reports);

        using (DownloadProgress.ReportTo(reports.Add))
        using (var inside = await TrustedDownload.DownloadToTempAsync(http, url, Path.Combine(_root, "x2.zip"), TrustedDownloadPolicy.GitHubReleases)) { }

        Assert.NotEmpty(reports);
        Assert.All(reports, report => Assert.Equal("x.zip", report.File));
        Assert.True(reports[^1].Finished);
        Assert.Equal(600 * 1024, reports[^1].Received);
    }

    // ── Pulled releases ───────────────────────────────────────────────────────────

    [Fact]
    public async Task APulledRelease_NeverDowngrades_ListsIt_AndRollBackLetsTheOlderOneIn()
    {
        var records = new LinuxDeploymentRecordStore(Path.Combine(_root, "deployments.json"));
        var game = Game(records, "Frame Game", ManagedComponentKind.Hsf);
        var backend = new PullBackend(new ManagedUpdateCheck(true, true, "different release", InstalledVersion: "2.5.0", LatestVersion: "2.4.0"));
        var pulled = new PulledReleases(Path.Combine(_root, "pulled-releases.json"));
        var detected = new List<PulledRelease>();
        pulled.Detected += detected.Add;
        var service = new LinuxUpdateAllService(records, backend) { PulledReleases = pulled };

        var held = await service.RunAsync([game], _ => [], LinuxUpdateRunMode.Manual);

        Assert.Equal(0, backend.Updates); // stayed on 2.5.0
        Assert.Equal(0, held.ChangedCount);
        Assert.Equal(0, held.FailedCount);
        var pull = Assert.Single(pulled.Active);
        Assert.Equal(("Hsf", "2.5.0", "2.4.0"), (pull.Component, pull.Current, pull.Latest));
        Assert.Single(detected); // the status bar is told once
        var counted = await service.CheckOnlyAsync([game], (_, _) => Task.FromResult<IReadOnlyList<string>>([]), stop: null);
        Assert.False(counted!.Games[game]); // the top bar does not count it either
        Assert.Single(detected);

        pulled.RollBack(pull);
        Assert.Empty(pulled.Active);
        await service.RunAsync([game], _ => [], LinuxUpdateRunMode.Manual);
        Assert.Equal(1, backend.Updates); // the user asked for the older release

        // The choice survives a restart; Keep holds without a notice.
        var again = new PulledReleases(Path.Combine(_root, "pulled-releases.json"));
        Assert.False(again.Holds("Hsf", "2.5.0", "2.4.0"));
        Assert.True(again.Holds("ReShade", "6.5.0", "6.4.1"));
        again.Keep(again.Active.Single());
        Assert.True(again.Holds("ReShade", "6.5.0", "6.4.1"));
        Assert.Empty(again.Active);
    }

    [Fact]
    public async Task ANewerRelease_OrAnOrderThatCannotBeTold_IsNeverHeld()
    {
        var records = new LinuxDeploymentRecordStore(Path.Combine(_root, "deployments.json"));
        var game = Game(records, "Newer", ManagedComponentKind.ReShade);
        var pulled = new PulledReleases(null);
        foreach (var (installed, latest) in new[] { ("2.4.0", "2.5.0"), ("abc123", "def456"), ("2.5.0-beta1", "2.5.0-rc1") })
        {
            var backend = new PullBackend(new ManagedUpdateCheck(true, true, "newer", InstalledVersion: installed, LatestVersion: latest));
            await new LinuxUpdateAllService(records, backend) { PulledReleases = pulled }.RunAsync([game], _ => [], LinuxUpdateRunMode.Manual);
            Assert.Equal(1, backend.Updates);
        }
        Assert.Empty(pulled.Active);
        Assert.Equal(-1, ReleaseVersions.Compare("FrameWarp-2.4.0", "v2.5.0"));
        Assert.Equal(1, ReleaseVersions.Compare("2.5.0", "2.5.0-beta1"));
        Assert.Null(ReleaseVersions.Compare("20260813", "release"));
    }

    // ── Compressed GitHub answers ─────────────────────────────────────────────────

    [Fact]
    public async Task GitHubApiAnswers_AreAskedCompressed_AndUnpacked_ReleaseFilesAreNot()
    {
        const string json = """{"tag_name":"v1.0"}""";
        HttpRequestMessage? apiRequest = null, fileRequest = null;
        var inner = new Answer(request =>
        {
            if (request.RequestUri!.Host == "api.github.com")
            {
                apiRequest = request;
                var packed = new MemoryStream();
                using (var gzip = new GZipStream(packed, CompressionLevel.Fastest, leaveOpen: true)) gzip.Write(Encoding.UTF8.GetBytes(json));
                var content = new ByteArrayContent(packed.ToArray());
                content.Headers.ContentEncoding.Add("gzip");
                content.Headers.ContentType = new("application/json");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }
            fileRequest = request;
            var file = new ByteArrayContent([1, 2, 3]);
            file.Headers.ContentEncoding.Add("gzip"); // a misconfigured host: the bytes are left as published
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = file };
        });
        var http = new HttpClient(new GitHubApiCompressionHandler(inner));

        Assert.Equal(json, await http.GetStringAsync("https://api.github.com/repos/a/b/releases/latest"));
        Assert.Contains(apiRequest!.Headers.AcceptEncoding, value => value.Value == "gzip");
        Assert.Equal([1, 2, 3], await http.GetByteArrayAsync("https://github.com/a/b/releases/download/v1/file.tar.gz"));
        Assert.Empty(fileRequest!.Headers.AcceptEncoding);
    }

    // ── The expired-token pop-up ──────────────────────────────────────────────────

    [Fact]
    public async Task AnExpiredToken_ShowsThePopUpOncePerToken_AndMakeNewOpensGitHub()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var asked = 0;
        var opened = new List<string>();
        fx.Vm.GitHubTokenNotices = new GitHubTokenNoticeStore(Path.Combine(_root, "github-token-notice.txt"));
        fx.Vm.OpenWebLink = url => { opened.Add(url); return true; };
        fx.Vm.AskGitHubTokenNoticeAsync = () => { asked++; return Task.FromResult(GitHubTokenNoticeAnswer.MakeNewToken); };
        var tag = GitHubApiTokenHandler.TagOf("ghp_expired");

        await fx.Vm.ShowGitHubTokenNoticeAsync(tag);
        await fx.Vm.ShowGitHubTokenNoticeAsync(tag); // the same token again (another 401, or the next start)
        Assert.Equal(1, asked);
        Assert.Equal([MainWindowViewModel.NewGitHubTokenUrl], opened);
        Assert.DoesNotContain("ghp_expired", File.ReadAllText(Path.Combine(_root, "github-token-notice.txt")), StringComparison.Ordinal);

        await fx.Vm.ShowGitHubTokenNoticeAsync(GitHubApiTokenHandler.TagOf("ghp_newer_one"));
        Assert.Equal(2, asked); // a new token that expires is told about again
    }

    [Fact]
    public async Task TheTokenHandler_TagsTheTokenGitHubRejected()
    {
        var tokenPath = Path.Combine(_root, "github_api.txt");
        File.WriteAllText(tokenPath, "ghp_revoked");
        File.SetUnixFileMode(tokenPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var handler = new GitHubApiTokenHandler(tokenPath, new Answer(request =>
            new HttpResponseMessage(request.Headers.Authorization is null ? HttpStatusCode.OK : HttpStatusCode.Unauthorized)));
        var rejected = 0;
        handler.TokenRejected += (_, _) => rejected++;

        await new HttpClient(handler).GetAsync("https://api.github.com/rate_limit");

        Assert.Equal(1, rejected);
        Assert.Equal(GitHubApiTokenHandler.TagOf("ghp_revoked"), handler.RejectedTokenTag);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────

    private DetectedGame Game(LinuxDeploymentRecordStore records, string name, ManagedComponentKind component)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        var exe = Path.Combine(dir, name + ".exe");
        File.WriteAllBytes(exe, [0x4D, 0x5A]);
        var game = new DetectedGame { Name = name, InstallPath = dir, ExecutablePath = exe, BinaryDirectory = dir, Source = "Manual", Runner = "Manual Windows" };
        records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = component, BinaryDirectory = dir, Version = "1"
        });
        return game;
    }

    private sealed class ScanThen : RHI.Core.Services.IGameDetector
    {
        public Func<Task>? During { get; set; }
        public string Name => "Test";

        public async Task<IReadOnlyList<DetectedGame>> DetectAsync(CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _during, null) is { } during) await during();
            return [];
        }

        private Func<Task>? _during;
        public void Arm() => _during = During;
    }

    private sealed class PullBackend(ManagedUpdateCheck check) : ILinuxManagedUpdateBackend
    {
        public int Updates { get; private set; }
        public int Checks;

        public Task<ManagedUpdateCheck> CheckManagedUpdateAsync(DetectedGame game, ManagedComponentKind component, IReadOnlyList<string> indexedFiles,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Checks);
            return Task.FromResult(check);
        }

        public Task<ComponentOperationResult> UpdateManagedAsync(DetectedGame game, ManagedComponentKind component, IReadOnlyList<string> indexedFiles,
            CancellationToken cancellationToken = default)
        {
            Updates++;
            return Task.FromResult(ComponentOperationResult.Ok("updated"));
        }

        public UpdateExclusion UpdateExclusionFor(DetectedGame game, ManagedComponentKind component) => UpdateExclusion.None;
    }

    private sealed class Answer(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = answer(request);
            response.RequestMessage ??= request;
            return Task.FromResult(response);
        }
    }

    /// <summary>A body that hands out at most 1 MB a read and runs <paramref name="afterFirstRead"/> before the second one.</summary>
    private sealed class SteppingStream(byte[] data, Action afterFirstRead) : Stream
    {
        private int _reads;
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => Next(buffer.AsSpan(offset, count));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Next(buffer.Span));

        private int Next(Span<byte> buffer)
        {
            if (_reads++ == 1) afterFirstRead();
            var count = Math.Min(Math.Min(buffer.Length, 1048576), data.Length - _position);
            data.AsSpan(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }
    }
}
