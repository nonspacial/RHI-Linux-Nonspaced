using System.Globalization;
using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Artwork;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Settings;
using RHI.Platform.Linux.Spotlight;

namespace RHI.Desktop.ViewModels;

/// <summary>What the Time to beat card shows: whether the file is there, the game's times, and the user's own playtime.</summary>
public sealed record TimeToBeatView(bool Loaded, TimeToBeat? Times, int PlayedMinutes);

/// <summary>What the Play activity card shows (upstream RenderActivity's inputs).</summary>
public sealed record ActivityView(IReadOnlyList<PlaySession> Sessions, int TotalMinutes, DateTime? LastPlayedUtc);

/// <summary>A Steam-sourced card's answer: the AppID (null = not on Steam) and what was found (null = Steam couldn't be reached).</summary>
public sealed record SteamCardView<T>(int? AppId, T? Value) where T : class;

/// <summary>
/// #338 (upstream 2.9.6.10 DetailLayoutHost.Cards and friends): where Spotlight's cards get what they show, without the views.
/// Time to beat (upstream's database), Play activity (<see cref="PlaySessionStore"/>, recorded by <see cref="PlayActivityRecorder"/>; Last
/// played is the library lane's source, #343),
/// Recent changes (<see cref="GameChangeLog"/> and RHI's own update history), Screenshots (the ReShade folder and Steam's, or the
/// folder chosen for the game), News and About the game (<see cref="SteamGameInfoService"/>), Notes (<see cref="GameNotesStore"/>,
/// saved as you type). Every file read runs off the UI thread in the callers.
/// </summary>
public sealed class SpotlightCardsPresenter
{
    private readonly Func<DetectedGame, int?> _appId;
    private readonly Func<DetectedGame, DateTime?> _lastPlayed;
    private readonly Func<IReadOnlyDictionary<int, SteamAppTimes>> _steamTimes;

    public SpotlightCardsPresenter(
        Func<DetectedGame, int?> appId,
        TimeToBeatService? timeToBeat,
        PlaySessionStore sessions,
        Func<DetectedGame, DateTime?> lastPlayed,
        Func<IReadOnlyDictionary<int, SteamAppTimes>> steamTimes,
        GameChangeLog changes,
        ComponentUpdateLogStore? updateLog,
        SteamGameInfoService? steamInfo,
        GameNotesStore notes,
        ScreenshotFolderStore screenshotFolders,
        SteamUserData steamUser)
    {
        _appId = appId;
        TimeToBeat = timeToBeat;
        Sessions = sessions;
        _lastPlayed = lastPlayed;
        _steamTimes = steamTimes;
        Changes = changes;
        UpdateLog = updateLog;
        SteamInfo = steamInfo;
        Notes = notes;
        ScreenshotFolders = screenshotFolders;
        SteamUser = steamUser;
        Autosave = new NotesAutosave(notes);
        NotesCard = new NotesCardState(Autosave);
    }

    public TimeToBeatService? TimeToBeat { get; }
    public PlaySessionStore Sessions { get; }
    public GameChangeLog Changes { get; }
    public ComponentUpdateLogStore? UpdateLog { get; }
    public SteamGameInfoService? SteamInfo { get; }
    public GameNotesStore Notes { get; }
    public NotesAutosave Autosave { get; }
    public NotesCardState NotesCard { get; }
    public ScreenshotFolderStore ScreenshotFolders { get; }
    public SteamUserData SteamUser { get; }

    public static string Key(DetectedGame game) => LinuxGameLibraryStore.GameKey(game);

    // ---- Time to beat / Play activity ---------------------------------------------------------------------------------

    /// <summary>Steam's count when it has one, else what RHI counted (upstream PlayedMinutes).</summary>
    public int PlayedMinutes(DetectedGame game)
    {
        if (string.Equals(game.Source, "Steam", StringComparison.OrdinalIgnoreCase) && game.SteamAppId is int id
            && _steamTimes().TryGetValue(id, out var steam) && steam.Minutes > 0) return steam.Minutes;
        return (int)(Sessions.Get(Key(game), null).Sum(s => s.Seconds) / 60);
    }

    public async Task<TimeToBeatView> TimeToBeatAsync(DetectedGame game, CancellationToken cancellationToken)
    {
        var data = TimeToBeat is null ? null : await TimeToBeat.GetAsync(cancellationToken).ConfigureAwait(false);
        return new TimeToBeatView(data is not null, data?.Find(game.Name, _appId(game)), PlayedMinutes(game));
    }

    public ActivityView Activity(DetectedGame game)
    {
        var steamId = string.Equals(game.Source, "Steam", StringComparison.OrdinalIgnoreCase) ? game.SteamAppId : null;
        var sessions = Sessions.Get(Key(game), steamId);
        var last = _lastPlayed(game);
        if (sessions.Count > 0 && (last is null || sessions[^1].End > last)) last = sessions[^1].End;
        return new ActivityView(sessions, PlayedMinutes(game), last);
    }

    // ---- Recent changes -------------------------------------------------------------------------------------------------

    /// <summary>Tests: runs inside a background scan after it looked at the games and before it notes what it found.</summary>
    internal Action? AfterScanLooked { get; set; }

    /// <summary>What RHI installed in a game (its deployment records), set by the window model; none by default.</summary>
    public Func<DetectedGame, IReadOnlyList<LinuxDeploymentRecord>> Records { get; set; } = _ => [];

    /// <summary>
    /// One look at a game, the same however it's made (the shown game or the background scan), so they never disagree: what
    /// RHI installed, by its records (a record gone = removed); the DLSS and Streamline files when the game's rows are known
    /// (<paramref name="rows"/>); its own build when <paramref name="readBuild"/> (files: one not seen is never "removed").
    /// </summary>
    public GameChangeLog.Look LookAt(DetectedGame game, IEnumerable<ComponentRowViewModel>? rows, bool readBuild)
    {
        var managed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var record in Records(game))
            if (record.Component is not (ManagedComponentKind.Dlss or ManagedComponentKind.Streamline))
                managed[ComponentHistory.NameFor(record.Component)] = record.Version?.Trim() ?? GameChangeLog.Unknown;
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in rows ?? [])
            if (row.Kind is ManagedComponentKind.Dlss or ManagedComponentKind.Streamline
                && row.Availability is ComponentAvailability.Installed or ComponentAvailability.UpdateAvailable)
                files[ComponentHistory.NameFor(row.Kind)] = row.InstalledVersion?.Trim() ?? GameChangeLog.Unknown;
        if (readBuild && GameChangeLog.ReadBuild(game.InstallPath, game.SteamAppId) is { } build) files[GameChangeLog.Game] = build;
        return new GameChangeLog.Look(Key(game), managed, files);
    }

    /// <summary>Notes what the shown game has now (its records, its DLSS files, its build). Off the UI thread.</summary>
    public IReadOnlyList<string> Look(DetectedGame game, IEnumerable<ComponentRowViewModel> rows)
    {
        lock (_lookGate) return Changes.Update([LookAt(game, rows, readBuild: true)]);
    }

    /// <summary>
    /// One look at a time, from looking to noting: the shown game's look and the background scan never note an older look
    /// over a newer one (a scan that looked before an install finished, noted after the shown game's look saw it). Both run
    /// off the UI thread.
    /// </summary>
    private readonly object _lookGate = new();

    /// <summary>Background reads of the games' builds: every this many scans (once a minute each), as reading them lists folders.</summary>
    public const int BuildEveryScans = 10;
    private int _scans;

    /// <summary>
    /// #338 (upstream MainWindow.GameChanges, once a minute): looks at every game in the library, so a change is dated when it
    /// happened, not when the game is next opened. The records are one cached file; the builds are read every
    /// <see cref="BuildEveryScans"/> scans. Only games that changed are written. Off the UI thread. Returns the games that changed.
    /// </summary>
    public IReadOnlyList<string> ScanAll(IReadOnlyList<DetectedGame> games)
    {
        var readBuilds = _scans++ % BuildEveryScans == 0;
        lock (_lookGate)
        {
            var looks = games.Select(game => LookAt(game, null, readBuilds)).ToList();
            AfterScanLooked?.Invoke();
            return Changes.Update(looks);
        }
    }

    /// <summary>The game's changes, newest first: RHI's own installs, updates and removals, and what else was noticed.</summary>
    public IReadOnlyList<GameChange> RecentChanges(DetectedGame game)
        => MergeChanges(UpdateLog?.GetAll().Where(e => e.Success && string.Equals(e.GameKey, Key(game), StringComparison.OrdinalIgnoreCase)) ?? [],
            Changes.Get(Key(game)));

    /// <summary>
    /// RHI's update history with the noticed changes; a noticed change that is the same as one in the history (same component,
    /// same versions, within 10 minutes) is shown once. Newest first, at most <paramref name="most"/>.
    /// </summary>
    public static IReadOnlyList<GameChange> MergeChanges(IEnumerable<ComponentUpdateLogEntry> history, IEnumerable<GameChange> noticed, int most = 40)
    {
        var own = history.Select(e => new GameChange(e.TimestampUtc, e.ComponentName.Length > 0 ? e.ComponentName : ComponentHistory.NameFor(e.Component),
            e.Action == ComponentUpdateAction.Install ? null : e.FromVersion ?? GameChangeLog.Unknown,
            e.Action == ComponentUpdateAction.Remove ? null : e.ToVersion ?? GameChangeLog.Unknown)).ToList();
        bool Same(GameChange a, GameChange b) => string.Equals(a.What, b.What, StringComparison.OrdinalIgnoreCase)
            && (a.From is null) == (b.From is null) && (a.To is null) == (b.To is null) && Math.Abs((a.At - b.At).TotalMinutes) <= 10;
        var all = own.Concat(noticed.Where(n => !own.Any(o => Same(o, n))));
        return all.OrderByDescending(c => c.At).Take(most).ToList();
    }

    /// <summary>The words for one change (upstream ChangeText).</summary>
    public static string ChangeText(GameChange c) =>
        c.What == GameChangeLog.Game ? T("Card.GameUpdated")
        : c.From is null ? F("Card.ChangeInstalled", c.What)
        : c.To is null ? F("Card.ChangeRemoved", c.What)
        : c.To.Length > 0 && c.From.Length > 0 && GameChangeLog.IsOlder(c.To, c.From) ? F("Card.ChangeOlder", c.What)
        : F("Card.ChangeUpdated", c.What);

    /// <summary>"1.2 → 1.3", the one version, or for the game "Build 123".</summary>
    public static string? ChangeVersions(GameChange c)
    {
        var versions = c.From is { Length: > 0 } from && c.To is { Length: > 0 } to ? $"{from} → {to}" : c.To is { Length: > 0 } only ? only : c.From is { Length: > 0 } was ? was : null;
        return versions is null ? null : c.What == GameChangeLog.Game ? F("Card.Build", versions) : versions;
    }

    // ---- Screenshots ------------------------------------------------------------------------------------------------------

    /// <summary>The game's screenshots: the chosen folder, else the ReShade folder and Steam's (#338).</summary>
    public ScreenshotListing Screenshots(DetectedGame game, LinuxAppSettings settings)
        => ScreenshotLibrary.Find(game, ReShadeGlobalSettingsApplier.ResolveScreenshotPath(settings, game), settings.PerGameScreenshotFolders,
            ScreenshotFolders.Get(Key(game)),
            string.Equals(game.Source, "Steam", StringComparison.OrdinalIgnoreCase) && game.SteamAppId is int id ? SteamUser.ScreenshotFolder(id) : null);

    /// <summary>Choose folder… (a folder) or Use default (null). False when it could not be saved.</summary>
    public bool ChooseScreenshotFolder(DetectedGame game, string? folder) => ScreenshotFolders.Set(Key(game), folder);

    public bool HasChosenScreenshotFolder(DetectedGame game) => ScreenshotFolders.Get(Key(game)) is not null;

    // ---- News / About ---------------------------------------------------------------------------------------------------

    public async Task<SteamCardView<IReadOnlyList<SteamNews>>> NewsAsync(DetectedGame game, CancellationToken cancellationToken)
    {
        if (SteamInfo is null) return new(null, null);
        var id = await SteamInfo.FindAppIdAsync(game.Name, _appId(game), cancellationToken).ConfigureAwait(false);
        return new(id, id is int app ? await SteamInfo.GetNewsAsync(app, cancellationToken).ConfigureAwait(false) : null);
    }

    public async Task<SteamCardView<SteamAbout>> AboutAsync(DetectedGame game, CancellationToken cancellationToken)
    {
        if (SteamInfo is null) return new(null, null);
        var id = await SteamInfo.FindAppIdAsync(game.Name, _appId(game), cancellationToken).ConfigureAwait(false);
        return new(id, id is int app ? await SteamInfo.GetAboutAsync(app, UiLocalizationService.CurrentLanguage, cancellationToken).ConfigureAwait(false) : null);
    }

    // ---- words ----------------------------------------------------------------------------------------------------------

    /// <summary>Steam's summary of the reviews, in RHI's language.</summary>
    public static string ReviewWords(int positive, int total) => T(SteamGameInfoService.ReviewWordKey(positive, total) switch
    {
        "Few" => "Card.ReviewFew",
        "Overwhelming" => "Card.ReviewOverwhelming",
        "VeryPositive" => "Card.ReviewVeryPositive",
        "MostlyPositive" => "Card.ReviewMostlyPositive",
        "Mixed" => "Card.ReviewMixed",
        _ => "Card.ReviewMostlyNegative",
    });

    /// <summary>"45 min", "4.5 h", "38 h" (upstream TimeToBeatService.Format).</summary>
    public static string Hours(int minutes)
    {
        var (number, hours) = TimeToBeatService.Format(minutes);
        return F(hours ? "Card.Hours" : "Card.Minutes", number);
    }

    /// <summary>"2 h 10 min", "45 min" (upstream PlayLength).</summary>
    public static string PlayLength(long seconds)
    {
        var minutes = Math.Max(1, (seconds + 30) / 60);
        return minutes < 60 ? F("Card.Minutes", minutes.ToString(CultureInfo.CurrentCulture))
            : minutes % 60 == 0 ? F("Card.Hours", (minutes / 60).ToString(CultureInfo.CurrentCulture))
            : F("Card.HoursMinutes", (minutes / 60).ToString(CultureInfo.CurrentCulture), (minutes % 60).ToString(CultureInfo.CurrentCulture));
    }

    /// <summary>"Today", "Yesterday", "5 days ago", else the date (upstream DayName).</summary>
    public static string DayName(DateTime utc, DateTime? nowLocal = null)
    {
        var local = utc.ToLocalTime();
        var days = ((nowLocal ?? DateTime.Now).Date - local.Date).Days;
        return days <= 0 ? T("Card.Today") : days == 1 ? T("Card.Yesterday") : days < 14 ? F("Card.DaysAgo", days.ToString(CultureInfo.CurrentCulture))
            : local.ToString("d MMM yyyy", CultureInfo.CurrentCulture);
    }

    private static string T(string key) => UiLocalizationService.Text(key);
    private static string F(string key, params object[] args) => UiLocalizationService.Format(key, args);
}
