using CommunityToolkit.Mvvm.ComponentModel;
using RHI.Core.Deployment;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Network;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.ViewModels;

/// <summary>
/// Settings → Accounts &amp; updates → RHI-Linux updates (#100): check this project's releases at start-up (when chosen) and
/// on demand, and only tell the user (owner decision: nothing is downloaded or installed; the release page opens in the
/// browser on request).
/// </summary>
public sealed partial class AppUpdatePresenter : ObservableObject
{
    private static string T(string key) => UiLocalizationService.Text(key);
    private static string TF(string key, params object?[] args) => UiLocalizationService.Format(key, args);

    private readonly AppUpdateCheckService _service;
    private readonly AccountsPreferenceStore _preferences;
    private readonly Func<string, (bool Opened, string? Error)> _openLink;

    /// <param name="openLink">Test seam (default: the desktop's link opener).</param>
    /// <param name="updater">#323: puts an update in place (null: tell only, as before; tests and builds that cannot replace themselves).</param>
    public AppUpdatePresenter(AppUpdateCheckService service, AccountsPreferenceStore preferences,
        Func<string, (bool Opened, string? Error)>? openLink = null, AppSelfUpdater? updater = null)
    {
        _service = service;
        _preferences = preferences;
        _updater = updater;
        _openLink = openLink ?? (url => (LinuxDesktopOpener.TryOpenUri(url, out var error), error));
        var saved = preferences.Load();
        _checkAtStartup = saved.CheckAppUpdatesAtStartup;
        _betaOptIn = saved.GetBetaUpdates;
        _statusText = TF("Parity.AppUpdateThisVersion", service.CurrentVersion);
    }

    private readonly AppSelfUpdater? _updater;

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText;
    [ObservableProperty] private bool _checkAtStartup;

    /// <summary>The newer release's page (github.com), when the last check found one.</summary>
    [ObservableProperty] private string? _releasePageUrl;

    public string CurrentVersion => _service.CurrentVersion;

    /// <summary>Checks now; returns the notice for the status line when a newer release is published, else null.</summary>
    public async Task<string?> CheckAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy)
        {
            _checkAgain = true; // S23: once the running check settles, one more for the channel chosen now
            return null;
        }
        IsBusy = true;
        StatusText = T("Parity.AppUpdateChecking");
        var again = false;
        try
        {
            var channel = BetaOptIn;
            var check = await _service.CheckAsync(channel, Installable, cancellationToken); // #323: betas only for those who get them
            if (channel != BetaOptIn || _checkAgain) // Get beta updates changed meanwhile: this answer is for the other channel
            {
                again = true;
                return null;
            }
            ReleasePageUrl = check.Result == AppUpdateCheckResult.UpdateAvailable ? check.Latest!.PageUrl : null;
            Available = check.Result == AppUpdateCheckResult.UpdateAvailable ? check.Latest : null;
            StatusText = check.Result switch
            {
                AppUpdateCheckResult.UpdateAvailable => TF("Parity.AppUpdateAvailable", check.Latest!.Version, check.CurrentVersion),
                AppUpdateCheckResult.UpToDate => TF("Parity.AppUpdateUpToDate", check.CurrentVersion),
                AppUpdateCheckResult.NoReleases => TF("Parity.AppUpdateNoReleases", check.CurrentVersion),
                AppUpdateCheckResult.RateLimited => TF("Parity.AppUpdateRateLimited", check.CurrentVersion),
                _ => TF("Parity.AppUpdateCouldNotCheck", check.CurrentVersion)
            };
            return check.Result == AppUpdateCheckResult.UpdateAvailable
                ? TF("Parity.AppUpdateNotice", check.Latest!.Version, check.CurrentVersion)
                : null;
        }
        finally
        {
            IsBusy = false;
            again |= _checkAgain;
            _checkAgain = false;
            if (again) UiExceptionGuardForget(FollowUp = CheckAsync(cancellationToken)); // the status never stays on "Checking"
        }
    }

    private bool _checkAgain;

    // The follow-up check runs on its own (the caller already has its answer: null, as for a dropped one).
    private static void UiExceptionGuardForget(Task task) => RHI.Desktop.Diagnostics.UiExceptionGuard.Forget(task, "AppUpdateCheckAgain");

    /// <summary>The last follow-up check (tests wait on it).</summary>
    internal Task? FollowUp { get; private set; }

    /// <summary>
    /// The start-up check (when chosen): waits for <paramref name="after"/> (the library load), checks once and hands a
    /// notice to <paramref name="notify"/> only when a newer release is published; anything else stays quiet, as upstream.
    /// </summary>
    public async Task NotifyAtStartupAsync(Task after, Action<string> notify)
    {
        if (!CheckAtStartup) return;
        try { await after; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Warn("app-update", "The library load failed; the start-up update check still runs", ex);
        }
        if (await CheckAsync() is not { } notice) return;
        // #323 (upstream ShowUpdateDialogAsync): an install that can replace itself asks Update Now / Later; others are told.
        if (CanUpdateNow && AskUpdateNowAsync is { } ask)
        {
            if (await ask(Available!)) await UpdateNowAsync();
            return;
        }
        notify(notice);
    }

    /// <summary>Saves the start-up choice; on a refused save the box goes back and the status line says why.</summary>
    public void SetCheckAtStartup(bool value)
    {
        if (ParityPersistence.TryPersist(() => _preferences.Update(p => p with { CheckAppUpdatesAtStartup = value }), "Parity.WhatAccounts") is { } notSaved)
        {
            StatusText = notSaved;
            CheckAtStartup = _preferences.Load().CheckAppUpdatesAtStartup;
            return;
        }
        CheckAtStartup = value;
    }

    /// <summary>Opens the newer release's page in the browser (nothing is downloaded by RHI).</summary>
    public void OpenReleasePage()
    {
        if (ReleasePageUrl is not { } url) return;
        var (opened, error) = _openLink(url);
        if (!opened) StatusText = TF("Parity.LinkNotOpened", UiLocalizationService.Present(error));
    }

    // ---- #323 (upstream 2.9.5, 2.9.6.3, 2.9.6.10): beta updates, Back to stable, quiet checked updates --------------------

    [ObservableProperty] private bool _betaOptIn;

    /// <summary>The newer release the last check found (null when none).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUpdateNow))]
    private AppRelease? _available;

    /// <summary>The download's progress (0–100) and text while an update runs; null text when none runs.</summary>
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string? _progressText;

    /// <summary>The release the last Update Now or Back to stable was for (the progress window's Open GitHub page).</summary>
    public AppRelease? Installing { get; private set; }

    /// <summary>This build is a beta (a pre-release version).</summary>
    public bool IsBeta => AppVersion.TryParse(CurrentVersion)?.IsPrerelease == true;

    /// <summary>Back to stable shows below Get beta updates when betas are on and this is a beta (upstream).</summary>
    public bool CanBackToStable => IsBeta && BetaOptIn;

    /// <summary>A newer release was found and this installation (AppImage or .tar.gz folder) can put it in place itself.</summary>
    public bool CanUpdateNow => Available is { } release && Installable is { } installable && installable(release) && !IsBusy;

    /// <summary>Whether a release has this installation's file (null: this installation does not update itself).</summary>
    private Func<AppRelease, bool>? Installable => _updater?.Installation is { CanSelfUpdate: true } installation
        ? release => installation.AssetName(release.Version) is { } name && release.Files.Any(file => file.Name == name)
        : null;

    /// <summary>Why this installation is told about updates rather than updated (a .deb/.rpm, a build from source), or null.</summary>
    public string? InstallNote => _updater?.Installation.Kind switch
    {
        AppInstallKind.Package => T("AppUpd.PackageNote"),
        AppInstallKind.Unknown => T("AppUpd.SourceNote"),
        _ => null
    };

    /// <summary>The start-up question (the window sets it): Update Now (true) or Later.</summary>
    public Func<AppRelease, Task<bool>>? AskUpdateNowAsync { get; set; }

    /// <summary>Shows the small progress window while <paramref name="run"/> works, and its result (the window sets it).</summary>
    public Func<Func<Task<AppUpdateResult>>, Task>? ShowProgressAsync { get; set; }

    /// <summary>Reopens RHI from the new file and closes this one (App sets it); false when it could not start.</summary>
    public Func<string, bool>? RestartInto { get; set; }

    partial void OnBetaOptInChanged(bool value)
    {
        OnPropertyChanged(nameof(CanBackToStable));
        // #323: turning betas off takes back a beta the last check offered (a beta stays installed; only its offer goes).
        if (!value && Available is { IsPrerelease: true })
        {
            Available = null;
            ReleasePageUrl = null;
            StatusText = TF("Parity.AppUpdateThisVersion", CurrentVersion);
        }
    }

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanUpdateNow));

    /// <summary>
    /// Saves Get beta updates; turning it on looks for a beta at once. Turning it off never downgrades: a beta stays until the
    /// next full release.
    /// </summary>
    public async Task SetBetaOptInAsync(bool value)
    {
        if (ParityPersistence.TryPersist(() => _preferences.Update(p => p with { GetBetaUpdates = value }), "Parity.WhatAccounts") is { } notSaved)
        {
            StatusText = notSaved;
            BetaOptIn = _preferences.Load().GetBetaUpdates;
            return;
        }
        BetaOptIn = value;
        AppLog.Warn("app-update", $"Get beta updates {(value ? "on" : "off")} (running {CurrentVersion})");
        if (value) await CheckAsync();
    }

    /// <summary>Update Now: the found release, through the progress window when there is one.</summary>
    public Task<AppUpdateResult> UpdateNowAsync()
        => Available is { } release ? InstallAsync(release, allowOlder: false) : Task.FromResult(new AppUpdateResult(AppUpdateProblem.NotNewer));

    /// <summary>
    /// Back to stable (upstream 2.9.6.3): downloads and installs the latest full release, replacing this beta. The one way
    /// RHI goes to an older version, and only because the user asked.
    /// </summary>
    public async Task<AppUpdateResult?> BackToStableAsync()
    {
        if (IsBusy) return null;
        IsBusy = true;
        AppRelease? stable;
        StatusText = T("AppUpd.Checking");
        try { stable = await _service.LatestStableAsync(); }
        finally { IsBusy = false; }
        if (stable is null)
        {
            StatusText = T("AppUpd.NoStable");
            return null;
        }
        return await InstallAsync(stable, allowOlder: true);
    }

    private async Task<AppUpdateResult> InstallAsync(AppRelease release, bool allowOlder)
    {
        if (_updater is null) return new AppUpdateResult(AppUpdateProblem.NotSelfUpdatable);
        Installing = release;
        AppUpdateResult? result = null;
        async Task<AppUpdateResult> Run()
        {
            IsBusy = true;
            Progress = 0;
            ProgressText = T("AppUpd.Starting");
            try
            {
                // The release file is the one payload an update downloads (SHA256SUMS is read as metadata, not reported).
                using (DownloadProgress.ReportTo(report =>
                {
                    Progress = report.Total is > 0 ? Math.Min(100, report.Received * 100.0 / report.Total.Value) : 0;
                    ProgressText = report.Total is > 0
                        ? TF("AppUpd.Downloading", Math.Round(Progress))
                        : TF("AppUpd.DownloadingMb", UpdateCheckProgress.Mb(report.Received));
                }))
                    result = await _updater.InstallAsync(release, allowOlder);
                ProgressText = ProblemText(result, release);
                StatusText = ProgressText;
                if (result.Installed) Progress = 100;
                return result;
            }
            finally { IsBusy = false; }
        }
        if (ShowProgressAsync is { } show) await show(Run);
        else await Run();
        result ??= new AppUpdateResult(AppUpdateProblem.DownloadFailed);
        if (result.Installed && result.Relaunch is { } relaunch && RestartInto is { } restart && !restart(relaunch))
            StatusText = TF("AppUpd.InstalledReopen", release.Version);
        return result;
    }

    /// <summary>What happened, in words (upstream's download dialog texts, and the Linux cases).</summary>
    public string ProblemText(AppUpdateResult result, AppRelease release) => result.Problem switch
    {
        AppUpdateProblem.None when result.Warning is not null => TF("AppUpd.InstalledDataLater", release.Version),
        AppUpdateProblem.None => TF("AppUpd.Installed", release.Version),
        AppUpdateProblem.NoChecksum => T("AppUpd.NoChecksum"),
        AppUpdateProblem.ChecksumMismatch => T("AppUpd.ChecksumMismatch"),
        AppUpdateProblem.NotNewer => TF("AppUpd.NotNewer", release.Version, CurrentVersion),
        AppUpdateProblem.EarlierUpdateUnfinished => T("AppUpd.EarlierUnfinished"),
        AppUpdateProblem.NoFile => TF("AppUpd.NoFile", result.Detail ?? ""),
        AppUpdateProblem.NotSelfUpdatable => InstallNote ?? T("AppUpd.SourceNote"),
        AppUpdateProblem.InstallFailed => TF("AppUpd.InstallFailed", UiLocalizationService.Present(result.Detail)),
        _ => T("AppUpd.DownloadFailed")
    };

    /// <summary>The release page of <paramref name="release"/> (the progress window's Open GitHub page).</summary>
    public void OpenPage(AppRelease release)
    {
        var (opened, error) = _openLink(release.PageUrl);
        if (!opened) StatusText = TF("Parity.LinkNotOpened", UiLocalizationService.Present(error));
    }
}
