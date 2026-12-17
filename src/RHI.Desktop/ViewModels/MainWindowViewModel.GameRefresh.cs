// w15/library (#345, upstream 2.9.6.10 MainViewModel.GameRefresh / MainWindow.GameRefresh): Shift + click Refresh is a
// full refresh of the selected game only. RHI forgets what it cached for the game (its analysis: engine, graphics API,
// DLSS / Streamline files; its list facts), finds the game again with its own store's detector, swaps that one game in,
// and checks each component it has a record for: a record whose files are all gone from a folder that is there is
// dropped. Nothing in the game folder is removed, the game's settings are kept and the other games are not touched.

using CommunityToolkit.Mvvm.Input;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Detection;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    /// <summary>What Shift + Refresh asks before it starts (upstream's dialog).</summary>
    public sealed record GameRefreshPrompt(string Title, string Body, string RefreshText);

    /// <summary>Set by the window: shows <see cref="GameRefreshPrompt"/>; true = go ahead. Without it (tests, rhi-cli) no question is asked.</summary>
    public Func<GameRefreshPrompt, Task<bool>>? ConfirmGameRefreshAsync { get; set; }

    /// <summary>The detector that finds <paramref name="game"/> (null: none of the scanner's, e.g. a custom-folder game).</summary>
    internal string? DetectorFor(DetectedGame game)
    {
        var names = _scanner.DetectorNames;
        string? Named(string name) => names.FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        if (game.IsManuallyAdded) return Named("Manual");
        if (!string.IsNullOrWhiteSpace(game.HeroicAppName)) return Named("Heroic");
        if (string.Equals(game.Source, SteamGameDetector.ShortcutSource, StringComparison.OrdinalIgnoreCase)) return Named("Steam");
        return Named(game.Source);
    }

    /// <summary>Why <paramref name="game"/> can't be refreshed on its own now, or null.</summary>
    private string? GameRefreshBlock(DetectedGame game)
    {
        if (Updates.UpdateAll.IsRunning(game)) return TF("Lib.RefreshRunning", game.DisplayName());
        if (IsBusy || ControlWritingTo(game)) return TF("Lib.RefreshBusy", game.DisplayName());
        if (SafeModeFor(game) is not null) return TF("Safe.RefreshRefused", game.DisplayName());
        return null;
    }

    /// <summary>Shift + click on Refresh: asks, then fully refreshes the selected game. The outcome is the status line.</summary>
    [RelayCommand]
    private async Task RefreshSelectedGameAsync()
    {
        if (SelectedGame is not { } game)
        {
            StatusText = T("Lib.RefreshSelectFirst");
            return;
        }
        if (GameRefreshBlock(game) is { } blocked)
        {
            StatusText = blocked;
            return;
        }
        if (ConfirmGameRefreshAsync is { } confirm
            && !await confirm(new GameRefreshPrompt(TF("Lib.RefreshTitle", game.DisplayName()), T("Lib.RefreshBody"), T("Lib.RefreshGo"))))
            return;
        // A done refresh selects the game again, and its page's "Ready — …" line follows: that line carries the result
        // instead of replacing it (as Folder move's does).
        var (done, line) = await FullRefreshGameAsync(game);
        StatusText = done ? _statusNotice.Raise(line) : line;
    }

    /// <summary>
    /// The full refresh of one game; the line to show. Other games keep their instances, analyses and records; the game's
    /// settings (library state, ⚙ choices) are keyed by the game and stay as they are.
    /// </summary>
    internal async Task<(bool Done, string Line)> FullRefreshGameAsync(DetectedGame game, CancellationToken cancellationToken = default)
    {
        var name = game.DisplayName();
        if (GameRefreshBlock(game) is { } blocked) return (false, blocked);
        using var op = _operations.TryBegin("refresh-game");
        if (op is null) return (false, TF("Lib.RefreshBusy", name));
        using var activity = Activity.Begin(TF("Lib.Refreshing", name));
        var key = Key(game);
        var before = InstalledLabels(game);
        try
        {
            // 1. Forget what RHI cached for this game only.
            _session.Invalidate(game);
            _filterFacts.Remove(game);
            _installedTags.Remove(game);

            // 2. Find it again with its own store's detector (the other detectors' results are reused as they are).
            var fresh = game;
            if (DetectorFor(game) is { } detector)
            {
                var scan = await _scanner.ScanWithReportAsync(new HashSet<string>(StringComparer.Ordinal) { detector }, op.Token);
                var found = scan.Games.FirstOrDefault(g => { g.LibraryIdentityPath ??= g.InstallPath; return Key(g) == key; });
                if (found is null) return (false, TF("Lib.RefreshGone", name));
                var libraryKey = LinuxGameLibraryStore.GameKey(found);
                _libraryState.GameEdits.TryGetValue(libraryKey, out var edit);
                LinuxGameIdentityService.ApplyDetectedIdentity(found, edit);
                found.IsFavourite = game.IsFavourite;
                found.IsHidden = game.IsHidden;
                fresh = found;
            }
            if (string.IsNullOrWhiteSpace(fresh.InstallPath) || !Directory.Exists(fresh.InstallPath))
                return (false, TF("Lib.RefreshNoFolder", name, fresh.InstallPath ?? ""));

            // 3. Records whose files are gone (only checked where the folder is there).
            var gone = await Task.Run(() => InstallRecordCheck.Gone(_deploymentRecords.FindAll(fresh), prefixPath: fresh.PrefixPath), op.Token);
            foreach (var record in gone)
            {
                if (TryPersist(() => _deploymentRecords.Remove(fresh, record.Component), "Ui.WhatDeploymentRecords", sessionOnly: false, reportStatus: false) is { } refused)
                    return (false, refused);
                AppLog.Current?.Write("library", $"full refresh of {name}: {record.Component} record dropped (its files are gone)");
            }

            // 4. Swap the one game in; the selection follows it and its page is analysed again.
            var wasSelected = ReferenceEquals(SelectedGame, game);
            if (!ReferenceEquals(fresh, game))
                _library.SetGames(_library.AllGames.Select(g => ReferenceEquals(g, game) ? fresh : g).ToArray());
            ApplyFilter();
            if (wasSelected)
            {
                SelectedGame = null;
                SelectedGame = _library.IsShown(fresh) ? fresh : Games.FirstOrDefault()?.Game;
            }
            await RefreshLibraryFactsAsync();

            var after = InstalledLabels(fresh);
            var lost = before.Except(after).ToList();
            var added = after.Except(before).ToList();
            AppLog.Current?.Write("library", $"full refresh of {name} done");
            return (true, lost.Count > 0 && added.Count > 0 ? TF("Lib.RefreshedGoneFound", name, string.Join(", ", lost), string.Join(", ", added))
                : lost.Count > 0 ? TF("Lib.RefreshedGone", name, string.Join(", ", lost))
                : added.Count > 0 ? TF("Lib.RefreshedFound", name, string.Join(", ", added))
                : TF("Lib.RefreshedSame", name));
        }
        catch (OperationCanceledException) when (op.CancelRequested || cancellationToken.IsCancellationRequested)
        {
            return (false, OperationCancelledText());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Warn("library", $"full refresh of {name} failed", ex);
            return (false, TF("Lib.RefreshFailed", name));
        }
    }

    /// <summary>rhi-cli's refresh "&lt;game&gt;" [--full] (upstream 2.9.6.10): the full refresh of that game only.</summary>
    private async Task<RHI.CliProtocol.ControlReply> ControlRefreshGameAsync(RHI.CliProtocol.ControlRequest request, CancellationToken cancellationToken)
    {
        if (FindControlGame(request, out var game) is { } error) return error;
        if (GameRefreshBlock(game) is { } blocked) return RHI.Desktop.Cli.ControlErrors.Refused(En(blocked));
        var before = InstalledLabels(game);
        var key = Key(game);
        var (done, line) = await FullRefreshGameAsync(game, cancellationToken);
        var fresh = _library.AllGames.FirstOrDefault(g => Key(g) == key);
        if (!done || fresh is null) return RHI.Desktop.Cli.ControlErrors.Failed(En(line));
        var after = InstalledLabels(fresh);
        return RHI.CliProtocol.ControlReply.Success(new System.Text.Json.Nodes.JsonObject
        {
            ["refreshed"] = true,
            ["full"] = true,
            ["game"] = fresh.DisplayName(),
            ["noLongerInstalled"] = JsonNames(before.Except(after)),
            ["found"] = JsonNames(after.Except(before)),
            ["message"] = En(line),
        });
    }

    /// <summary>The components RHI has a record for in the game, as shown to the user.</summary>
    private IReadOnlyList<string> InstalledLabels(DetectedGame game)
        => _deploymentRecords.FindAll(game).Select(record => record.Component).Where(LinuxManagedComponentService.IsRemovableComponent)
            .Distinct().Select(LinuxManagedComponentService.DisplayDependencyName).ToArray();
}
