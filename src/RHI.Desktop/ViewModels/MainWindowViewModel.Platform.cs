using RHI.Platform.Linux.Deployment;

namespace RHI.Desktop.ViewModels;

// w15/platform (#324): what the shell says about pulled releases.
public partial class MainWindowViewModel
{
    /// <summary>#324 (upstream MainWindow.StatusBar): a release its author pulled was found; RHI kept the newer one.</summary>
    public void ReportPulledRelease(PulledRelease pull)
        => StatusText = TF("Pulled.Detected", pull.Component, pull.Current, pull.Latest);

    /// <summary>
    /// #324: the user chose Roll back in Component Updates. Upstream runs the update pass at once: with automatic updates on,
    /// the background pass runs now; otherwise the status line says Update All puts the older release in, and the top bar's
    /// count is worked out again.
    /// </summary>
    public void RollBackPulledRelease(PulledRelease pull)
    {
        if (UpdatesViewModel.LoopWanted(_settings) && _settings.AutoUpdateComponents)
        {
            StatusText = TF("Pulled.RollingBack", pull.Component, pull.Latest);
            Updates.RestartBackgroundUpdateLoop(runImmediate: true);
            return;
        }
        StatusText = TF("Pulled.RollBackWithUpdateAll", pull.Component, pull.Latest);
        _ = Updates.RequestCheckPass();
    }
}

/// <summary>#324: the expired-token pop-up's answer: Make a new token, Open Settings, or Later.</summary>
public enum GitHubTokenNoticeAnswer { Later, MakeNewToken, OpenSettings }

public partial class MainWindowViewModel
{
    /// <summary>Where a new classic token is made (upstream's link, named for RHI Linux).</summary>
    public const string NewGitHubTokenUrl = "https://github.com/settings/tokens/new?description=RHI%20Linux";

    /// <summary>#324: shows the expired-token pop-up (the window sets it; it opens Settings › Accounts &amp; Data itself).</summary>
    internal Func<Task<GitHubTokenNoticeAnswer>>? AskGitHubTokenNoticeAsync { get; set; }

    /// <summary>#324: which token the pop-up was shown for (test seam: a temporary file).</summary>
    internal RHI.Platform.Linux.Network.GitHubTokenNoticeStore GitHubTokenNotices { get; set; } = new();

    /// <summary>Test seam: opens the new-token page (default: the desktop's opener).</summary>
    internal Func<string, bool> OpenWebLink { get; set; } = url => RHI.Platform.Linux.Paths.LinuxDesktopOpener.TryOpenUri(url, out _);

    private bool _tokenNoticeShowing;

    /// <summary>
    /// #324 (upstream 2.9.6): when GitHub stops accepting the saved token, a pop-up says so (once per token) with a link to
    /// make a new one and a button to Settings, instead of only a status line.
    /// </summary>
    internal async Task ShowGitHubTokenNoticeAsync(string tokenTag)
    {
        if (_tokenNoticeShowing || AskGitHubTokenNoticeAsync is not { } ask || GitHubTokenNotices.WasShownFor(tokenTag)) return;
        _tokenNoticeShowing = true;
        try
        {
            var answer = await ask();
            GitHubTokenNotices.MarkShown(tokenTag);
            if (answer == GitHubTokenNoticeAnswer.MakeNewToken && !OpenWebLink(NewGitHubTokenUrl))
                StatusText = TF("Parity.LinkNotOpened", NewGitHubTokenUrl);
        }
        finally { _tokenNoticeShowing = false; }
    }
}

// w15/platform (#326, #323): What's New's "Changed since …", and "Updated to RHI …" after an update.
public partial class MainWindowViewModel
{
    /// <summary>#326: the copies of the notes What's New compares (test seam: a temporary folder).</summary>
    internal WhatsNewSince WhatsNew { get; set; } = new();

    /// <summary>#326/#323: this start follows an update from this version (What's New opens once the window shows).</summary>
    internal string? UpdatedFrom { get; private set; }

    /// <summary>
    /// The start-up note of the running version (App, once): keeps this version's notes for the next "Changed since", and after
    /// an update says "Updated to RHI …" (upstream 2.9.6.3: the update installs quietly, so RHI says plainly that it worked).
    /// </summary>
    internal void NoteRunningVersion(string notes)
    {
        UpdatedFrom = WhatsNew.Rotate(RHI.Core.RhiProductInfo.Version, notes);
        if (UpdatedFrom is not null) StatusText = TF("AppUpd.UpdatedTo", RHI.Core.RhiProductInfo.Version);
    }
}

// w15/platform (#321): Settings › Tools & Maintenance › Data location.
public partial class MainWindowViewModel
{
    private DataLocationPresenter? _dataLocation;

    /// <summary>#321: the Data location card (refused while a game in the library runs).</summary>
    public DataLocationPresenter DataLocation => _dataLocation ??= new DataLocationPresenter(AnyGameRunning)
    {
        GameRunningAsync = AnyGameRunningAsync, // council r1: the first check, off the UI thread
        BeginOperation = () => _operations.TryBegin("data-move", cancellable: false) // D5: held until the restart
    };

    /// <summary>A game in the library runs now (the running probe Update All defers games with).</summary>
    /// <para>w15/library (#342): a game in safe mode counts as running (its set-aside is an open journal entry in RHI's data).</para>
    /// <para>Council r1: one look at the processes for the whole library (the probe's AnyRunning).</para>
    internal bool AnyGameRunning() => SafeMode?.Active.Count > 0 || Updates.UpdateAll.AnyRunning(_library.AllGames.ToList());

    /// <summary>Council r1: <see cref="AnyGameRunning"/> for the UI thread: the library read here, the processes on the thread pool.</summary>
    internal async Task<bool> AnyGameRunningAsync()
    {
        if (SafeMode?.Active.Count > 0) return true;
        var games = _library.AllGames.ToList();
        var service = Updates.UpdateAll;
        return await Task.Run(() => service.AnyRunning(games));
    }
}
