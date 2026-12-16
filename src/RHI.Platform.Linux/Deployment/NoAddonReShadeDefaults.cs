using System.Text.Json;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Persistence;
using RHI.Platform.Linux.Settings;

namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// #350 (upstream 2.9.6.2 <c>MainViewModel.NoAddonReShade</c>, manifest <c>noAddonReShadeGames</c>): games whose
/// anti-cheat blocks add-on ReShade (HELLDIVERS 2) get ReShade without add-on support by default, once per game:
/// <list type="bullet">
/// <item>an add-on ReShade RHI installed there (Stable) is swapped for the No Addons build at once; the swap takes RenoDX,
/// ReLimiter and Display Commander out with it, as switching to No Addons always does (<see cref="ReShadeAddonSwitch"/>);</item>
/// <item>a game without RHI's ReShade gets No Addons when ReShade is installed (<see cref="DefaultOptionsFor"/>);</item>
/// <item>a game the user already set up (No Addons, Nightly, Legacy, Custom) or one on the Vulkan layer (one shared layer)
/// is only marked;</item>
/// <item>a running game is skipped and tried again at the next start.</item>
/// </list>
/// Once marked, the pass never touches the game again, and a channel the user picks later in the ReShade ⚙ stays
/// (<see cref="Decline"/>). The marks live in <c>&lt;RHI state&gt;/no-addon-reshade.json</c>, keyed like the ledger.
/// </summary>
public sealed class NoAddonReShadeDefaults
{
    internal sealed class Document
    {
        public int Schema { get; set; } = 1;
        /// <summary>Game key → "applied" (the default was applied or the game only marked) or "declined" (the user chose another channel).</summary>
        public Dictionary<string, string> Games { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    internal const string Applied = "applied";
    internal const string Declined = "declined";

    private readonly JsonFileStore<Document> _file;
    private readonly object _gate = new();

    public NoAddonReShadeDefaults(string? path = null)
    {
        FilePath = path ?? Path.Combine(LinuxPaths.RhiState, "no-addon-reshade.json");
        _file = new JsonFileStore<Document>(FilePath, new JsonSerializerOptions { WriteIndented = true });
    }

    public string FilePath { get; }

    private string? StateOf(DetectedGame game)
    {
        lock (_gate)
        {
            var load = _file.Load();
            if (load.IsUnreadable) return Applied; // unreadable: never act on a game (nothing is swapped)
            var games = JsonStoreMaps.CaseInsensitive(load.Value?.Games);
            return GameRecordIdentity.TryGet(games, game, out var state) ? state : null;
        }
    }

    private void Set(DetectedGame game, string state)
    {
        lock (_gate)
        {
            var load = _file.Load();
            if (load.IsUnreadable) throw new JsonStoreUnavailableException(Path.GetFullPath(FilePath), load.QuarantinePath);
            var doc = load.Value ?? new Document();
            doc.Games = JsonStoreMaps.CaseInsensitive(doc.Games);
            GameRecordIdentity.Set(doc.Games, game, state);
            _file.Save(doc);
        }
    }

    /// <summary>True when the game is listed and the pass has not marked it yet.</summary>
    public bool IsPending(DetectedGame game) => game.ManifestNoAddonReShade && StateOf(game) is null;

    /// <summary>True when the user picked another channel for a listed game (the No Addons default no longer applies).</summary>
    public bool IsDeclined(DetectedGame game) => string.Equals(StateOf(game), Declined, StringComparison.Ordinal);

    /// <summary>
    /// The user applied a channel in the ReShade ⚙: on a listed game anything but plain No Addons is their choice, and it
    /// stays. Logged, never thrown, when the marks cannot be saved.
    /// </summary>
    public void Decline(DetectedGame game, ReShadeInstallOptions options)
    {
        if (!game.ManifestNoAddonReShade) return;
        try { Set(game, options.Channel == ReShadeChannel.NoAddons ? Applied : Declined); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("no-addon-reshade", $"Could not save the ReShade choice of {game.Name}", ex);
        }
    }

    /// <summary>
    /// A fresh install's options on a listed game: No Addons unless the user declined it (applied once: the mark only stops
    /// the swap pass, the default stays until the user picks another channel, as upstream's per-game No Addons flag).
    /// </summary>
    public ReShadeInstallOptions DefaultOptionsFor(DetectedGame game, ReShadeInstallOptions fallback)
        => game.ManifestNoAddonReShade && !IsDeclined(game) ? new ReShadeInstallOptions { Channel = ReShadeChannel.NoAddons } : fallback;

    /// <summary>What the pass did with one game.</summary>
    public enum Outcome { NotListed, AlreadyMarked, Running, MarkedOnly, Swapped, SwapFailed }

    /// <summary>
    /// The pass for every listed game not marked yet (start-up, after the library is ready). <paramref name="reinstall"/>
    /// installs ReShade with the given options through the ReShade row's own path (journaled, the add-on components taken out
    /// by the switch). A game is marked before its swap, so a failed swap is not retried at every start (upstream).
    /// </summary>
    public async Task<IReadOnlyList<(DetectedGame Game, Outcome Outcome, string? Message)>> ApplyAsync(
        IEnumerable<DetectedGame> games, Func<DetectedGame, bool> hasRhiReShade, IGameRunningProbe running,
        Func<DetectedGame, ReShadeInstallOptions, CancellationToken, Task<ComponentOperationResult>> reinstall,
        Func<DetectedGame, ReShadeInstallOptions> installedOptions, CancellationToken cancellationToken = default)
    {
        var results = new List<(DetectedGame, Outcome, string?)>();
        foreach (var game in games)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!game.ManifestNoAddonReShade) continue;
            if (!IsPending(game))
            {
                results.Add((game, Outcome.AlreadyMarked, null));
                continue;
            }
            if (running.IsRunning(game))
            {
                AppLog.Warn("no-addon-reshade", $"{game.Name}: the No Addons default waits, the game is running");
                results.Add((game, Outcome.Running, null));
                continue;
            }
            try { Set(game, Applied); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("no-addon-reshade", $"{game.Name}: could not save the No Addons mark; nothing changed", ex);
                continue;
            }

            var installed = hasRhiReShade(game);
            var options = installed ? installedOptions(game) : null;
            if (options is null || options.Channel != ReShadeChannel.Stable || options.VulkanLayer)
            {
                AppLog.Warn("no-addon-reshade", $"{game.Name}: No Addons default marked ({(options is null ? "no RHI ReShade yet; the next install has no add-ons" : options.VulkanLayer ? "Vulkan layer" : "the user's channel stays")})");
                results.Add((game, Outcome.MarkedOnly, null));
                continue;
            }
            options.Channel = ReShadeChannel.NoAddons;
            options.LegacyVersion = null;
            AppLog.Warn("no-addon-reshade", $"{game.Name}: manifest: ReShade without add-ons (reinstalling)");
            ComponentOperationResult result;
            try { result = await reinstall(game, options, cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                AppLog.Warn("no-addon-reshade", $"{game.Name}: the No Addons swap failed", ex);
                result = ComponentOperationResult.Fail(SwapFailedMessage);
            }
            results.Add((game, result.Success ? Outcome.Swapped : Outcome.SwapFailed, result.Message));
        }
        return results;
    }

    /// <summary>Fixed text when the swap threw (the exception goes to the log; PT-BR pair).</summary>
    public const string SwapFailedMessage = "ReShade could not be swapped for the build without add-ons; see the log.";
}
