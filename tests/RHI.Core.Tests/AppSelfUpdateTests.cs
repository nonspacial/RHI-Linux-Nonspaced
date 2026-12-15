using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Avalonia.LogicalTree;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Network;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// #323 (upstream 2.9.5, 2.9.6.3, 2.9.6.10): RHI Linux updates itself from its GitHub releases — the AppImage in place, the
/// .tar.gz folder by a swap that keeps its Data folder — only after the download matches GitHub's SHA-256, never to an older
/// version unless the user chose Back to stable, and never over a .deb/.rpm install. Betas are this project's pre-releases,
/// offered only with Get beta updates on.
/// </summary>
[Collection(UiLanguageCollection.Name)]
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class AppSelfUpdateTests : IDisposable
{
    private const string Repo = "nonspacial/RHI-Linux-Nonspaced";
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rhi-self-update-" + Guid.NewGuid().ToString("N"))).FullName;

    public AppSelfUpdateTests() => UiLocalizationService.Apply("en-US");

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    // ── Never downgrade ───────────────────────────────────────────────────────────

    [Fact]
    public async Task AnOlderOrTheSameRelease_IsRefused_AndNothingIsDownloaded()
    {
        var (installation, _) = AppImageAt("2.9.6.10");
        var web = new Web();
        var updater = new AppSelfUpdater(new HttpClient(web), installation, "2.9.6.10");

        var older = await updater.InstallAsync(AppImageRelease("2.9.4", web, Encoding.UTF8.GetBytes("old build")), allowOlder: false);
        var same = await updater.InstallAsync(AppImageRelease("2.9.6.10", web, Encoding.UTF8.GetBytes("same build")), allowOlder: false);

        Assert.Equal(AppUpdateProblem.NotNewer, older.Problem);
        Assert.Equal(AppUpdateProblem.NotNewer, same.Problem);
        Assert.Empty(web.Asked);
        Assert.Equal("running build", File.ReadAllText(installation.Target!));
    }

    [Fact]
    public async Task TurningBetasOff_NeverDowngradesABeta_AndABetaUserMovesToTheRelease()
    {
        var web = new Web { Releases = $"[{ReleaseJson("v2.9.6.10-beta.3", prerelease: true)},{ReleaseJson("v2.9.4")}]" };
        var beta = new AppUpdateCheckService(new HttpClient(web), "2.9.6.10-beta.2", Repo);

        Assert.Equal(AppUpdateCheckResult.UpToDate, (await beta.CheckAsync(betaOptIn: false)).Result); // 2.9.4 is older: stays
        var on = await beta.CheckAsync(betaOptIn: true);
        Assert.Equal(("2.9.6.10-beta.3", AppUpdateCheckResult.UpdateAvailable), (on.Latest!.Version, on.Result));

        web.Releases = $"[{ReleaseJson("v2.9.6.10")},{ReleaseJson("v2.9.6.10-beta.3", prerelease: true)}]";
        Assert.Equal("2.9.6.10", (await beta.CheckAsync(betaOptIn: false)).Latest!.Version); // the release of the same version
        var stable = new AppUpdateCheckService(new HttpClient(web), "2.9.4", Repo);
        Assert.Equal("2.9.6.10", (await stable.CheckAsync(betaOptIn: false)).Latest!.Version); // betas only for those who get them
    }

    // ── The AppImage ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheAppImage_IsReplacedInPlace_AfterItMatchesGitHubsChecksum()
    {
        var (installation, folder) = AppImageAt("2.9.4");
        var web = new Web();
        var payload = Encoding.UTF8.GetBytes("new AppImage build");
        var reports = new List<RHI.Core.Deployment.DownloadProgressReport>();
        var updater = new AppSelfUpdater(new HttpClient(web), installation, "2.9.4");

        AppUpdateResult result;
        using (RHI.Core.Deployment.DownloadProgress.ReportTo(reports.Add))
            result = await updater.InstallAsync(AppImageRelease("2.9.6.10", web, payload, sums: true), allowOlder: false);

        Assert.True(result.Installed, result.Problem.ToString());
        Assert.Equal(installation.Target, result.Relaunch); // the same path: shortcuts keep working
        Assert.Equal(payload, File.ReadAllBytes(installation.Target!));
        Assert.True(File.GetUnixFileMode(installation.Target!).HasFlag(UnixFileMode.UserExecute));
        Assert.Equal(["RHI-Linux.AppImage"], Beside(folder)); // nothing left beside it (but the installation's lock file)
        Assert.True(reports[^1].Finished); // the progress window saw the download
    }

    [Fact]
    public async Task ADownloadThatDoesNotMatch_IsDeleted_AndTheAppImageIsUntouched()
    {
        var (installation, folder) = AppImageAt("2.9.4");
        var web = new Web();
        var release = AppImageRelease("2.9.6.10", web, Encoding.UTF8.GetBytes("altered build"), digestOf: Encoding.UTF8.GetBytes("published build"));

        var result = await new AppSelfUpdater(new HttpClient(web), installation, "2.9.4").InstallAsync(release, allowOlder: false);

        Assert.Equal(AppUpdateProblem.ChecksumMismatch, result.Problem);
        Assert.Equal("running build", File.ReadAllText(installation.Target!));
        Assert.Equal(["RHI-Linux.AppImage"], Beside(folder));
    }

    [Fact]
    public async Task NoChecksumOnGitHub_NothingIsDownloaded_AndTwoChecksumsThatDisagree_AreRefused()
    {
        var (installation, _) = AppImageAt("2.9.4");
        var web = new Web();
        var updater = new AppSelfUpdater(new HttpClient(web), installation, "2.9.4");
        var payload = Encoding.UTF8.GetBytes("new build");

        var none = await updater.InstallAsync(AppImageRelease("2.9.6.10", web, payload, digest: false), allowOlder: false);
        Assert.Equal(AppUpdateProblem.NoChecksum, none.Problem);
        Assert.DoesNotContain(web.Asked, url => url.EndsWith(".AppImage", StringComparison.Ordinal));

        var sumsOnly = await updater.InstallAsync(AppImageRelease("2.9.6.10", web, payload, digest: false, sums: true), allowOlder: false);
        Assert.True(sumsOnly.Installed); // SHA256SUMS alone is enough

        File.WriteAllText(installation.Target!, "running build");
        var conflict = await updater.InstallAsync(AppImageRelease("2.9.6.11", web, payload, sums: true, sumsOf: Encoding.UTF8.GetBytes("other")), allowOlder: false);
        Assert.Equal(AppUpdateProblem.ChecksumMismatch, conflict.Problem);
        Assert.Equal("running build", File.ReadAllText(installation.Target!));
    }

    // ── The .tar.gz folder ────────────────────────────────────────────────────────

    [Fact]
    public async Task TheTarballFolder_IsExchanged_AndKeepsItsDataFolder()
    {
        var folder = TarballFolder("2.9.4");
        Directory.CreateDirectory(Path.Combine(folder, "Data", "config"));
        File.WriteAllText(Path.Combine(folder, "Data", "config", "settings.json"), "{}");
        File.WriteAllText(Path.Combine(folder, "portable.mode"), "portable");
        var installation = AppInstallation.Detect(_ => null, Path.Combine(folder, "RHI"));
        Assert.Equal(AppInstallKind.Tarball, installation.Kind);
        var web = new Web();
        var archive = Tarball("2.9.6.10", ("RHI", "new RHI"), ("libcoreclr.so", "runtime"));

        var result = await new AppSelfUpdater(new HttpClient(web), installation, "2.9.4").InstallAsync(TarballRelease("2.9.6.10", web, archive), allowOlder: false);

        Assert.True(result.Installed, result.Problem + " " + result.Detail);
        Assert.Equal(Path.Combine(folder, "RHI"), result.Relaunch);
        Assert.Equal("new RHI", File.ReadAllText(Path.Combine(folder, "RHI")));
        Assert.True(File.GetUnixFileMode(Path.Combine(folder, "RHI")).HasFlag(UnixFileMode.UserExecute));
        Assert.Equal("{}", File.ReadAllText(Path.Combine(folder, "Data", "config", "settings.json")));
        Assert.True(File.Exists(Path.Combine(folder, "portable.mode")));
        Assert.Equal("tarball", File.ReadAllText(Path.Combine(folder, AppInstallation.MarkerFile)).Trim());
        Assert.False(File.Exists(Path.Combine(folder, ".rhi-update-swapped")));
        Assert.Equal(["app"], Directory.GetDirectories(_root).Select(Path.GetFileName)); // the old folder went with the stage
    }

    [Theory]
    [InlineData("extracted", "old RHI")]
    [InlineData("exchanged", "new RHI")]
    [InlineData("data-carried", "new RHI")]
    public async Task ACrashAtAnyStepOfTheSwap_LeavesALaunchableRhi_AndTheNextStartFinishesIt(string step, string runs)
    {
        var folder = TarballFolder("2.9.4");
        Directory.CreateDirectory(Path.Combine(folder, "Data", "config"));
        File.WriteAllText(Path.Combine(folder, "Data", "config", "settings.json"), "{}");
        File.WriteAllText(Path.Combine(folder, "portable.mode"), "portable");
        var installation = AppInstallation.Detect(_ => null, Path.Combine(folder, "RHI"));
        var web = new Web();
        var release = TarballRelease("2.9.6.10", web, Tarball("2.9.6.10", ("RHI", "new RHI"), ("libcoreclr.so", "runtime")));
        AppSelfUpdater.StepForTesting = at => { if (at == step) throw new PowerCut(); };
        try
        {
            await Assert.ThrowsAsync<PowerCut>(() => new AppSelfUpdater(new HttpClient(web), installation, "2.9.4").InstallAsync(release, allowOlder: false));
        }
        finally { AppSelfUpdater.StepForTesting = null; }

        Assert.Equal(runs, File.ReadAllText(Path.Combine(folder, "RHI"))); // the folder the launcher starts is a whole RHI

        // The next start, through RHI's own start-up path.
        AppSelfUpdater.FinishInterruptedUpdate(AppInstallation.Detect(_ => null, Path.Combine(folder, "RHI")));

        Assert.Equal(runs, File.ReadAllText(Path.Combine(folder, "RHI")));
        Assert.Equal("{}", File.ReadAllText(Path.Combine(folder, "Data", "config", "settings.json")));
        Assert.True(File.Exists(Path.Combine(folder, "portable.mode")));
        Assert.False(File.Exists(Path.Combine(folder, ".rhi-update-swapped")));
        Assert.Equal(["app"], Directory.GetDirectories(_root).Select(Path.GetFileName));
    }

    [Fact]
    public async Task ASecondRhi_NeverTouchesALiveUpdate_AndOnlyCleansItsOwnInstallationsStages()
    {
        var folder = TarballFolder("2.9.4");
        var installation = AppInstallation.Detect(_ => null, Path.Combine(folder, "RHI"));
        var live = Directory.CreateDirectory(Path.Combine(_root, $".rhi-update-{AppSelfUpdater.InstallKey(installation)}-live")).FullName;
        var other = Directory.CreateDirectory(Path.Combine(_root, ".rhi-update-0123456789ab-other")).FullName; // another installation's
        var web = new Web();
        var release = TarballRelease("2.9.6.10", web, Tarball("2.9.6.10", ("RHI", "new RHI"), ("libcoreclr.so", "runtime")));

        using (var running = AppSelfUpdater.TryLock(installation)) // an update runs in another RHI process
        {
            Assert.NotNull(running);
            AppSelfUpdater.FinishInterruptedUpdate(installation);
            Assert.True(Directory.Exists(live)); // its stage is left alone
            var refused = await new AppSelfUpdater(new HttpClient(web), installation, "2.9.4").InstallAsync(release, allowOlder: false);
            Assert.Equal(AppUpdateProblem.InstallFailed, refused.Problem);
            Assert.Equal("old RHI", File.ReadAllText(Path.Combine(folder, "RHI")));
        }

        AppSelfUpdater.FinishInterruptedUpdate(installation); // that RHI has gone: its stage is abandoned
        Assert.False(Directory.Exists(live));
        Assert.True(Directory.Exists(other));
    }

    [Fact]
    public async Task AFileSystemThatCannotSwap_IsAnInstallFailure_NotADownloadFailure_AndNothingChanges()
    {
        var folder = TarballFolder("2.9.4");
        var installation = AppInstallation.Detect(_ => null, Path.Combine(folder, "RHI"));
        var web = new Web();
        var release = TarballRelease("2.9.6.10", web, Tarball("2.9.6.10", ("RHI", "new RHI"), ("libcoreclr.so", "runtime")));
        RHI.Platform.Linux.Paths.FolderOps.ExchangeForTesting = (_, _) => 22; // EINVAL: no RENAME_EXCHANGE here
        AppUpdateResult result;
        try { result = await new AppSelfUpdater(new HttpClient(web), installation, "2.9.4").InstallAsync(release, allowOlder: false); }
        finally { RHI.Platform.Linux.Paths.FolderOps.ExchangeForTesting = null; }

        Assert.Equal(AppUpdateProblem.InstallFailed, result.Problem);
        Assert.Contains("errno 22", result.Detail, StringComparison.Ordinal);
        Assert.Equal("old RHI", File.ReadAllText(Path.Combine(folder, "RHI")));
        Assert.Equal(["app"], Directory.GetDirectories(_root).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Rule5_ADataFolderAlreadyInTheNewBuild_IsACollisionSetAside_NeverTakenForTheCarry()
    {
        var folder = PortableTarballFolder();
        var installation = AppInstallation.Detect(_ => null, Path.Combine(folder, "RHI"));
        var web = new Web();
        // The new build already has something called Data (a packaging slip, or a log written there too early).
        var release = TarballRelease("2.9.6.10", web, Tarball("2.9.6.10", ("RHI", "new RHI"), ("libcoreclr.so", "runtime"), ("Data", "in the way")));

        var result = await new AppSelfUpdater(new HttpClient(web), installation, "2.9.4").InstallAsync(release, allowOlder: false);

        Assert.True(result.Installed);
        Assert.Null(result.Warning);
        Assert.Equal("kept", File.ReadAllText(Path.Combine(folder, "Data", "kept.txt"))); // the original Data came across
        Assert.Equal("in the way", File.ReadAllText(Single(folder, "Data.from-update-"))); // the other one is kept beside it
        Assert.True(File.Exists(Path.Combine(folder, "portable.mode")));
    }

    [Fact]
    public async Task Rule5_ALogWriteDuringTheSwap_DoesNotCreateTheDataFolderAtTheNewPathFirst()
    {
        var folder = PortableTarballFolder();
        var installation = AppInstallation.Detect(_ => null, Path.Combine(folder, "RHI"));
        var web = new Web();
        var release = TarballRelease("2.9.6.10", web, Tarball("2.9.6.10", ("RHI", "new RHI"), ("libcoreclr.so", "runtime")));
        var log = new RHI.Core.Services.AppLog(Path.Combine(folder, "Data", "state", "logs", "rhi.log")); // RHI's log in portable mode
        AppSelfUpdater.StepForTesting = at => { if (at == "exchanged") log.Write("other-thread", "written while the folders were swapped"); };
        var previous = RHI.Core.Services.AppLog.Current;
        RHI.Core.Services.AppLog.Current = log;
        AppUpdateResult result;
        try { result = await new AppSelfUpdater(new HttpClient(web), installation, "2.9.4").InstallAsync(release, allowOlder: false); }
        finally
        {
            AppSelfUpdater.StepForTesting = null;
            RHI.Core.Services.AppLog.Current = previous;
        }

        Assert.True(result.Installed);
        Assert.Null(result.Warning);
        Assert.Equal("kept", File.ReadAllText(Path.Combine(folder, "Data", "kept.txt")));
        Assert.Empty(Directory.GetDirectories(folder, "Data.from-update-*"));
        Assert.Contains("written while the folders were swapped", File.ReadAllText(Path.Combine(folder, "Data", "state", "logs", "rhi.log")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rule5_TheStageWithTheOriginalDataIsKeptUntilTheCarry_AndRecoveryUsesOnlyTheStageTheSwapNamed()
    {
        var folder = PortableTarballFolder();
        var installation = AppInstallation.Detect(_ => null, Path.Combine(folder, "RHI"));
        var web = new Web();
        var release = TarballRelease("2.9.6.10", web, Tarball("2.9.6.10", ("RHI", "new RHI"), ("libcoreclr.so", "runtime")));
        // The new folder cannot take the Data folder yet (read-only right after the swap).
        AppSelfUpdater.StepForTesting = at => { if (at == "exchanged") File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute); };
        AppUpdateResult result;
        try { result = await new AppSelfUpdater(new HttpClient(web), installation, "2.9.4").InstallAsync(release, allowOlder: false); }
        finally
        {
            AppSelfUpdater.StepForTesting = null;
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        Assert.True(result.Installed);
        Assert.NotNull(result.Warning);
        var stage = Assert.Single(Directory.GetDirectories(_root, ".rhi-update-*"));
        Assert.Equal("kept", File.ReadAllText(Path.Combine(stage, "swap", "Data", "kept.txt"))); // the original Data waits there
        // Another of this installation's stages with a Data folder in it (an older abandoned one): never carried from.
        var stray = Directory.CreateDirectory(Path.Combine(_root, $".rhi-update-{AppSelfUpdater.InstallKey(installation)}-stray", "swap", "Data")).FullName;
        File.WriteAllText(Path.Combine(stray, "kept.txt"), "stray");

        AppSelfUpdater.FinishInterruptedUpdate(AppInstallation.Detect(_ => null, Path.Combine(folder, "RHI")));

        Assert.Equal("kept", File.ReadAllText(Path.Combine(folder, "Data", "kept.txt")));
        Assert.True(File.Exists(Path.Combine(folder, "portable.mode")));
        Assert.False(File.Exists(Path.Combine(folder, ".rhi-update-swapped")));
        Assert.DoesNotContain(stage, Directory.GetDirectories(_root, ".rhi-update-*")); // carried: its stage went
        Assert.Equal("stray", File.ReadAllText(Path.Combine(stray, "kept.txt"))); // S26: a stage still holding Data is never deleted
    }

    // S26 (the severity judge's reproduction): the carry fails (the old Data folder cannot be moved: 0555, as on a mount point),
    // the next start cannot carry it either, then a second update is asked for, then the next start: Data must survive.
    [Fact]
    public async Task S26_AnUpdateAfterAFailedCarry_IsRefused_AndTheOnlyCopyOfDataIsNeverDeleted()
    {
        var folder = PortableTarballFolder();
        var installation = AppInstallation.Detect(_ => null, Path.Combine(folder, "RHI"));
        var web = new Web();
        string? oldData = null;
        AppSelfUpdater.StepForTesting = at =>
        {
            if (at != "exchanged") return;
            oldData = Path.Combine(Directory.GetDirectories(_root, ".rhi-update-*").Single(), "swap", "Data");
            File.SetUnixFileMode(oldData, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        };
        AppUpdateResult first;
        try { first = await new AppSelfUpdater(new HttpClient(web), installation, "2.9.4").InstallAsync(TarballRelease("2.9.6.10", web, Tarball("2.9.6.10", ("RHI", "new RHI"), ("libcoreclr.so", "runtime"))), allowOlder: false); }
        finally { AppSelfUpdater.StepForTesting = null; }
        Assert.NotNull(first.Warning);
        var stage = Directory.GetDirectories(_root, ".rhi-update-*").Single();
        AppSelfUpdater.FinishInterruptedUpdate(AppInstallation.Detect(_ => null, Path.Combine(folder, "RHI"))); // still cannot carry

        var second = await new AppSelfUpdater(new HttpClient(web), AppInstallation.Detect(_ => null, Path.Combine(folder, "RHI")), "2.9.6.10")
            .InstallAsync(TarballRelease("2.9.6.11", web, Tarball("2.9.6.11", ("RHI", "newer RHI"), ("libcoreclr.so", "runtime"))), allowOlder: false);

        Assert.Equal(AppUpdateProblem.EarlierUpdateUnfinished, second.Problem); // (a) refused, and says why
        Assert.Equal("new RHI", File.ReadAllText(Path.Combine(folder, "RHI")));
        File.SetUnixFileMode(oldData!, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        // (b) the stage still holding Data is never deleted, whatever the swap marker says; here the carry now works.
        File.Delete(Path.Combine(folder, ".rhi-update-swapped"));
        AppSelfUpdater.FinishInterruptedUpdate(AppInstallation.Detect(_ => null, Path.Combine(folder, "RHI")));
        Assert.True(File.Exists(Path.Combine(stage, "swap", "Data", "kept.txt")) || File.Exists(Path.Combine(folder, "Data", "kept.txt")));
        Assert.Equal("kept", File.ReadAllText(Path.Combine(stage, "swap", "Data", "kept.txt"))); // kept where it is: no marker names it
    }

    private string PortableTarballFolder()
    {
        var folder = TarballFolder("2.9.4");
        Directory.CreateDirectory(Path.Combine(folder, "Data"));
        File.WriteAllText(Path.Combine(folder, "Data", "kept.txt"), "kept");
        File.WriteAllText(Path.Combine(folder, "portable.mode"), "");
        return folder;
    }

    private static string Single(string folder, string prefix)
    {
        var entry = Assert.Single(Directory.GetFileSystemEntries(folder), path => Path.GetFileName(path).StartsWith(prefix, StringComparison.Ordinal));
        return entry;
    }

    [Fact]
    public async Task AnArchiveWithAPathOutsideItsFolder_IsRefused_AndTheFolderStays()
    {
        var folder = TarballFolder("2.9.4");
        var installation = AppInstallation.Detect(_ => null, Path.Combine(folder, "RHI"));
        var web = new Web();
        var archive = Tarball("2.9.6.10", ("RHI", "new RHI"), ("libcoreclr.so", "runtime"), ("../../../escape.txt", "x"));

        var result = await new AppSelfUpdater(new HttpClient(web), installation, "2.9.4").InstallAsync(TarballRelease("2.9.6.10", web, archive), allowOlder: false);

        Assert.Equal(AppUpdateProblem.InstallFailed, result.Problem);
        Assert.Equal("old RHI", File.ReadAllText(Path.Combine(folder, "RHI")));
        Assert.False(File.Exists(Path.Combine(_root, "escape.txt")));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(_root)!, "escape.txt")));
        Assert.Equal(["app"], Directory.GetDirectories(_root).Select(Path.GetFileName)); // no stage left
    }

    // ── Packages and how RHI was installed ────────────────────────────────────────

    [Fact]
    public async Task APackageInstall_IsNeverReplaced()
    {
        var opt = AppInstallation.Detect(_ => null, "/opt/rhi-linux/RHI");
        Assert.Equal(AppInstallKind.Package, opt.Kind);
        Assert.False(opt.CanSelfUpdate);
        var marked = Directory.CreateDirectory(Path.Combine(_root, "pkg")).FullName;
        File.WriteAllText(Path.Combine(marked, AppInstallation.MarkerFile), "package\n");
        Assert.Equal(AppInstallKind.Package, AppInstallation.Detect(_ => null, Path.Combine(marked, "RHI")).Kind);
        var source = Directory.CreateDirectory(Path.Combine(_root, "bin")).FullName;
        Assert.Equal(AppInstallKind.Unknown, AppInstallation.Detect(_ => null, Path.Combine(source, "RHI")).Kind);

        var web = new Web();
        var result = await new AppSelfUpdater(new HttpClient(web), opt, "2.9.4").InstallAsync(AppImageRelease("2.9.6.10", web, [1]), allowOlder: false);
        Assert.Equal(AppUpdateProblem.NotSelfUpdatable, result.Problem);
        Assert.Empty(web.Asked);
    }

    [Fact]
    public void Relaunch_WaitsForThisProcess_ThenStartsTheNewFile()
    {
        ProcessStartInfo? started = null;
        Assert.True(AppSelfUpdater.Relaunch("/home/u/Apps/RHI.AppImage", 4242, info => { started = info; return Process.GetCurrentProcess(); }));
        Assert.Equal("/bin/sh", started!.FileName);
        Assert.Equal(["-c", started.ArgumentList[1], "rhi-relaunch", "4242", "/home/u/Apps/RHI.AppImage"], started.ArgumentList);
        Assert.Contains("kill -0", started.ArgumentList[1], StringComparison.Ordinal);
    }

    // ── Settings › General › Updates ──────────────────────────────────────────────

    [Fact]
    public async Task Settings_BetaOn_FindsTheBeta_AndBackToStable_InstallsTheOlderRelease()
    {
        var (installation, _) = AppImageAt("2.9.6.10-beta.2");
        var web = new Web();
        var stable = AppImageRelease("2.9.4", web, Encoding.UTF8.GetBytes("stable build"));
        var beta = AppImageRelease("2.9.6.10-beta.3", web, Encoding.UTF8.GetBytes("beta build"));
        web.Releases = $"[{ReleaseJsonOf(beta, prerelease: true)},{ReleaseJsonOf(stable)}]";
        var http = new HttpClient(web);
        var restarted = new List<string>();
        var presenter = new AppUpdatePresenter(new AppUpdateCheckService(http, "2.9.6.10-beta.2", Repo),
            new AccountsPreferenceStore(Path.Combine(_root, "accounts.json")), _ => (true, null),
            new AppSelfUpdater(http, installation, "2.9.6.10-beta.2")) { RestartInto = exe => { restarted.Add(exe); return true; } };
        Assert.False(presenter.CanBackToStable); // betas off

        await presenter.SetBetaOptInAsync(true); // turning it on looks for a beta at once
        Assert.Equal("2.9.6.10-beta.3", presenter.Available?.Version);
        Assert.True(presenter.CanUpdateNow);
        Assert.True(presenter.CanBackToStable);
        Assert.True(new AccountsPreferenceStore(Path.Combine(_root, "accounts.json")).Load().GetBetaUpdates);

        var back = await presenter.BackToStableAsync();

        Assert.True(back!.Installed);
        Assert.Equal("stable build", File.ReadAllText(installation.Target!));
        Assert.Equal([installation.Target!], restarted);
        Assert.Equal("RHI 2.9.4 is installed. RHI reopens now.", presenter.StatusText);
    }

    [Fact]
    public async Task ATarballInstallWithBetasOn_IsOfferedTheNewestReleaseWithATarball()
    {
        var folder = TarballFolder("2.9.4");
        var installation = AppInstallation.Detect(_ => null, Path.Combine(folder, "RHI"));
        var web = new Web();
        var betaAppImageOnly = AppImageRelease("2.9.6.11-beta.1", web, [1]);
        var stableTarball = TarballRelease("2.9.6.10", web, Tarball("2.9.6.10", ("RHI", "new"), ("libcoreclr.so", "rt")));
        web.Releases = $"[{ReleaseJsonOf(betaAppImageOnly, prerelease: true)},{ReleaseJsonOf(stableTarball)}]";
        var http = new HttpClient(web);
        var presenter = new AppUpdatePresenter(new AppUpdateCheckService(http, "2.9.4", Repo),
            new AccountsPreferenceStore(Path.Combine(_root, "accounts.json")), _ => (true, null), new AppSelfUpdater(http, installation, "2.9.4"));

        await presenter.SetBetaOptInAsync(true);

        Assert.Equal("2.9.6.10", presenter.Available?.Version); // the beta has no .tar.gz: it does not hide the release that has one
        Assert.True(presenter.CanUpdateNow);
    }

    [Fact]
    public async Task TurningBetasOff_TakesBackTheOfferedBeta_AndAnAnswerForTheOtherChannelIsDropped()
    {
        var (installation, _) = AppImageAt("2.9.4");
        var web = new Web();
        var beta = AppImageRelease("2.9.6.10-beta.3", web, [1]);
        web.Releases = $"[{ReleaseJsonOf(beta, prerelease: true)}]";
        var http = new HttpClient(web);
        var presenter = new AppUpdatePresenter(new AppUpdateCheckService(http, "2.9.4", Repo),
            new AccountsPreferenceStore(Path.Combine(_root, "accounts.json")), _ => (true, null), new AppSelfUpdater(http, installation, "2.9.4"));
        await presenter.SetBetaOptInAsync(true);
        Assert.Equal("2.9.6.10-beta.3", presenter.Available?.Version);

        await presenter.SetBetaOptInAsync(false);
        Assert.Null(presenter.Available);
        Assert.False(presenter.CanUpdateNow);
        Assert.Null(presenter.ReleasePageUrl);

        // A check that started with betas on and answers after they were turned off offers nothing.
        await presenter.SetBetaOptInAsync(true);
        web.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = presenter.CheckAsync();
        await presenter.SetBetaOptInAsync(false);
        web.Gate.SetResult();
        await slow;
        Assert.Null(presenter.Available);
    }

    [Fact]
    public async Task S23_BetasTurnedOnDuringAStableCheck_GetTheirOwnCheck_AndTheStatusNeverStaysOnChecking()
    {
        var (installation, _) = AppImageAt("2.9.4");
        var web = new Web();
        var beta = AppImageRelease("2.9.6.10-beta.3", web, [1]);
        web.Releases = $"[{ReleaseJsonOf(beta, prerelease: true)}]";
        var http = new HttpClient(web);
        var presenter = new AppUpdatePresenter(new AppUpdateCheckService(http, "2.9.4", Repo),
            new AccountsPreferenceStore(Path.Combine(_root, "accounts.json")), _ => (true, null), new AppSelfUpdater(http, installation, "2.9.4"));
        web.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stable = presenter.CheckAsync(); // a stable check is running

        await presenter.SetBetaOptInAsync(true); // its own check cannot start yet
        web.Gate.SetResult();
        await stable;
        await (presenter.FollowUp ?? Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal("2.9.6.10-beta.3", presenter.Available?.Version);
        Assert.DoesNotContain("Checking", presenter.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public void PlatformRows_AreBuilt_AndBackToStableShowsOnlyOnABetaWithBetasOn()
    {
        var presenter = new AppUpdatePresenter(new AppUpdateCheckService(new HttpClient(new Web()), "2.9.4", Repo),
            new AccountsPreferenceStore(Path.Combine(_root, "accounts.json")), _ => (true, null));
        var section = (Avalonia.Controls.Panel)RHI.Desktop.Views.ParitySettingsTab.AppUpdateSection(presenter);
        var names = section.GetLogicalDescendants().OfType<Avalonia.Controls.Control>().Select(control => control.Name).Where(name => name is not null).ToList();
        Assert.Contains("AppUpdateGetBeta", names);
        var back = section.GetLogicalDescendants().OfType<Avalonia.Controls.Button>().Single(button => button.Name == "AppUpdateBackToStable");
        Assert.False(back.IsVisible); // a release build: there is no beta to leave
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────

    private (AppInstallation Installation, string Folder) AppImageAt(string version)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "Apps")).FullName;
        var file = Path.Combine(folder, "RHI-Linux.AppImage");
        File.WriteAllText(file, "running build");
        var installation = AppInstallation.Detect(name => name == "APPIMAGE" ? file : null, "/tmp/.mount_RHI/usr/bin/RHI");
        Assert.Equal(AppInstallKind.AppImage, installation.Kind);
        return (installation, folder);
    }

    private string TarballFolder(string version)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "app")).FullName;
        File.WriteAllText(Path.Combine(folder, "RHI"), "old RHI");
        File.WriteAllText(Path.Combine(folder, AppInstallation.MarkerFile), "tarball\n");
        return folder;
    }

    private static byte[] Tarball(string version, params (string Name, string Content)[] files)
    {
        var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gzip, TarEntryFormat.Gnu))
        {
            tar.WriteEntry(new GnuTarEntry(TarEntryType.Directory, $"RHI-Linux-v{version}/"));
            foreach (var (name, content) in files)
            {
                var entry = new GnuTarEntry(TarEntryType.RegularFile, $"RHI-Linux-v{version}/{name}")
                {
                    DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content)),
                    Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.OtherRead
                };
                tar.WriteEntry(entry);
            }
        }
        return output.ToArray();
    }

    private static string Hex(byte[] content) => Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

    private static AppRelease AppImageRelease(string version, Web web, byte[] payload, bool digest = true, bool sums = false,
        byte[]? digestOf = null, byte[]? sumsOf = null)
        => Release(version, web, $"RHI-Linux-v{version}-x86_64.AppImage", payload, digest, sums, digestOf, sumsOf);

    private static AppRelease TarballRelease(string version, Web web, byte[] archive)
        => Release(version, web, $"RHI-Linux-v{version}-x86_64.tar.gz", archive, digest: true, sums: true, null, null);

    private static AppRelease Release(string version, Web web, string name, byte[] payload, bool digest, bool sums, byte[]? digestOf, byte[]? sumsOf)
    {
        var url = $"https://github.com/{Repo}/releases/download/v{version}/{name}";
        web.Files[url] = payload;
        var assets = new List<AppReleaseAsset> { new(name, url, digest ? Hex(digestOf ?? payload) : null) };
        if (sums)
        {
            var sumsUrl = $"https://github.com/{Repo}/releases/download/v{version}/SHA256SUMS";
            web.Files[sumsUrl] = Encoding.UTF8.GetBytes($"{Hex(sumsOf ?? payload)}  {name}\n{new string('0', 64)}  other.deb\n");
            assets.Add(new AppReleaseAsset("SHA256SUMS", sumsUrl, null));
        }
        return new AppRelease(version, Repo, $"https://github.com/{Repo}/releases/tag/v{version}", version.Contains('-'), assets);
    }

    private static string ReleaseJson(string tag, bool prerelease = false)
        => $$"""{"tag_name":"{{tag}}","name":"","draft":false,"prerelease":{{(prerelease ? "true" : "false")}},"html_url":"https://github.com/{{Repo}}/releases/tag/{{tag}}","assets":[]}""";

    private static string ReleaseJsonOf(AppRelease release, bool prerelease = false)
    {
        var assets = string.Join(",", release.Files.Select(file =>
            $$"""{"name":"{{file.Name}}","browser_download_url":"{{file.Url}}"{{(file.Sha256 is { } sha ? $",\"digest\":\"sha256:{sha}\"" : "")}}}"""));
        return $$"""{"tag_name":"v{{release.Version}}","name":"","draft":false,"prerelease":{{(prerelease ? "true" : "false")}},"html_url":"{{release.PageUrl}}","assets":[{{assets}}]}""";
    }

    private sealed class PowerCut : Exception;

    // What is beside an installation, leaving out its update lock file (kept, so two RHIs always lock the same file).
    private static IEnumerable<string> Beside(string folder) => Directory.GetFileSystemEntries(folder).Select(Path.GetFileName)
        .Where(name => !(name!.StartsWith(".rhi-update-", StringComparison.Ordinal) && name.EndsWith(".lock", StringComparison.Ordinal)))!;

    private sealed class Web : HttpMessageHandler
    {
        public string Releases { get; set; } = "[]";
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);
        public List<string> Asked { get; } = [];
        public TaskCompletionSource? Gate { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Gate is { } gate && request.RequestUri!.Host == "api.github.com") await gate.Task;
            var url = request.RequestUri!.AbsoluteUri;
            Asked.Add(url);
            var response = request.RequestUri.Host == "api.github.com"
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Releases) }
                : Files.TryGetValue(url, out var bytes)
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
                    : new HttpResponseMessage(HttpStatusCode.NotFound);
            response.RequestMessage = request;
            return response;
        }
    }
}
