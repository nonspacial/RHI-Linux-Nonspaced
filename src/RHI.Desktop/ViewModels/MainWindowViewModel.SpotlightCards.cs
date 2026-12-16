using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Core.Services.Spotlight;
using RHI.Platform.Linux.Launch;
using RHI.Platform.Linux.Artwork;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Spotlight;

namespace RHI.Desktop.ViewModels;

// w15/spotlight (#337–#340, upstream 2.9.5–2.9.6.10): Spotlight's page layout and Edit layout, its cards and where they read
// from, Play activity recording, the Last played headings, and which artwork a game shows.
public partial class MainWindowViewModel
{
    private SpotlightLayoutEditor? _spotLayout;
    private SpotlightCardsPresenter? _spotCards;
    private PlayActivityRecorder? _playRecorder;
    private ArtworkResolver? _artResolver;
    private SteamLibraryArt? _libraryArt;
    private SteamUserData? _steamUser;
    private TimeToBeatService? _timeToBeat;
    private SteamGameInfoService? _steamInfo;
    private ComponentUpdateLogStore? _updateLogForCards;

    /// <summary>#337: the page layout and Edit layout (one layout for every game, saved with the settings).</summary>
    public SpotlightLayoutEditor SpotlightLayout => _spotLayout ??= new SpotlightLayoutEditor(() => _settings, SaveLayoutSettings)
    {
        CardAvailable = key => key != SpotlightPageLayout.Achievements || _settings.SteamAchievements,
    };

    private SteamUserData SteamUser => _steamUser ??= new SteamUserData();

    /// <summary>#338: where the cards read from.</summary>
    public SpotlightCardsPresenter SpotlightCards => _spotCards ??= NewCards();

    private SpotlightCardsPresenter NewCards()
        => new(ArtworkAppId, _timeToBeat, new PlaySessionStore(), LastPlayedOf, SteamUser.AppTimes, new GameChangeLog(), _updateLogForCards,
            _steamInfo, new GameNotesStore(), new ScreenshotFolderStore(), SteamUser) { Records = _deploymentRecords.FindAll };

    /// <summary>
    /// Wires the cards' downloads (AppComposition): upstream's time_to_beat.json over the app's client, and Steam's public pages
    /// over <paramref name="anonymous"/> (a client without cookies), plus RHI's update history for Recent changes.
    /// </summary>
    public void UseSpotlightCards(HttpClient? http, HttpClient? anonymous, ComponentUpdateLogStore? updateLog)
    {
        _timeToBeat = http is null ? null : new TimeToBeatService(http);
        _steamInfo = anonymous is null ? null : new SteamGameInfoService(anonymous);
        _updateLogForCards = updateLog;
        _spotCards = null;
    }

    // ---- Play activity -------------------------------------------------------------------------------------------------

    /// <summary>#338: the recorder of Play activity (one game a minute, the one started last among those running).</summary>
    public PlayActivityRecorder PlayActivity => _playRecorder ??= new PlayActivityRecorder(SpotlightCards.Sessions, () => _minuteGames,
        SpotlightCardsPresenter.Key, steamTimes: SteamUser.AppTimes);

    /// <summary>Raised (on a worker thread) after a minute was counted for a game (its key).</summary>
    public event Action<IReadOnlyList<string>>? PlayActivityCounted;

    /// <summary>Raised (on a worker thread) after the background scan noted changes in games (their keys).</summary>
    public event Action<IReadOnlyList<string>>? RecentChangesFound;

    private IReadOnlyList<DetectedGame> _minuteGames = [];
    private bool _minuteHooked;

    /// <summary>
    /// Once a minute while RHI runs (open or in the tray) until <paramref name="stop"/>: records Play activity and looks for
    /// Recent changes in every game. The library is copied on the UI thread; the reads and writes run off it. A failed minute
    /// is logged and the next one runs as usual.
    /// </summary>
    public async Task RunPlayActivityAsync(CancellationToken stop)
    {
        if (!_minuteHooked)
        {
            _minuteHooked = true;
            GameLaunched += game => PlayActivity.Launched(game); // the launch itself is the library lane's Last played record (#343)
        }
        using var timer = new PeriodicTimer(PlayActivityRecorder.TickEvery);
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                _minuteGames = _library.AllGames.ToArray(); // on the UI thread (the loop starts there)
                var games = _minuteGames;
                try
                {
                    var counted = await Task.Run(PlayActivity.Tick, stop);
                    if (counted.Count > 0) PlayActivityCounted?.Invoke(counted);
                    var changed = await Task.Run(() => SpotlightCards.ScanAll(games), stop);
                    if (changed.Count > 0) RecentChangesFound?.Invoke(changed);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    AppLog.Warn("play-activity", "Play activity or recent changes not looked at this minute", ex);
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    // ---- Last played (#339): the library lane's source (#343, GameLastPlayed) --------------------------------------------

    /// <summary>When a game was last played (the library lane's GameLastPlayed: RHI's launches and Steam's localconfig.vdf).</summary>
    public DateTime? LastPlayedOf(DetectedGame game) => LastPlayed.Get(game);

    // ---- artwork (#340) ------------------------------------------------------------------------------------------------

    /// <summary>The art the user set in their Steam library (userdata/&lt;account&gt;/config/grid).</summary>
    public SteamLibraryArt LibraryArt => _libraryArt ??= new SteamLibraryArt(SteamUser.ConfigFolder);

    /// <summary>Which image a game shows: RHI's pick, the Steam library's, Steam's, then SteamGridDB's (null without Artwork).</summary>
    public ArtworkResolver? ArtResolver => Artwork is { } steam ? _artResolver ??= new ArtworkResolver(steam, LibraryArt, SteamGridDb) : null;

    public ArtSource ArtSourceFor(DetectedGame game) => new(ArtKey(game), ArtworkAppId(game), game.Name, game.InstallPath,
        _settings.UseSteamLibraryArt, _settings.AutoSteamGridDbArt && SteamGridDb?.HasKey == true);

    /// <summary>Settings › Accounts &amp; Data › Artwork: Use my Steam library artwork (saved at once). The refusal, or null.</summary>
    public string? SetUseSteamLibraryArt(bool on) => SaveArtChoice(s => s.UseSteamLibraryArt == on, s => s.UseSteamLibraryArt = on);

    /// <summary>Settings › Accounts &amp; Data › Artwork: Fill in missing artwork from SteamGridDB (saved at once). The refusal, or null.</summary>
    public string? SetAutoSteamGridDbArt(bool on) => SaveArtChoice(s => s.AutoSteamGridDbArt == on, s => s.AutoSteamGridDbArt = on);

    /// <summary>Raised after an Artwork source choice changed (Spotlight loads its covers again).</summary>
    public event Action? ArtworkSourcesChanged;

    private string? SaveArtChoice(Func<RHI.Platform.Linux.Settings.LinuxAppSettings, bool> same, Action<RHI.Platform.Linux.Settings.LinuxAppSettings> change)
    {
        if (same(_settings)) return null;
        if (SaveLayoutSettings(change) is { } refused) return refused;
        change(_settings);
        OnPropertyChanged(nameof(SpotlightSettings));
        ArtworkSourcesChanged?.Invoke();
        return null;
    }
}
