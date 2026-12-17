// w15/library (#343, upstream 2.9.6.5 / 2.9.6.6 / 2.9.6.10): the game list's sort button (A-Z, Last played, Platform),
// the Last played headings, and the installed-component search words. The order is GameSort / GameLibraryFilter; the
// times come from RHI.Platform.Linux's GameLastPlayed (Steam's localconfig.vdf plus RHI's own launches), read off the UI
// thread when the order is picked, after a launch from RHI and when RHI comes back to the front.

using CommunityToolkit.Mvvm.Input;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Launch;

namespace RHI.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    /// <summary>When each game was last played (tests swap it for one on a temporary folder).</summary>
    internal GameLastPlayed LastPlayed { get; set; } = new();

    private DateTime _lastPlayedReadUtc = DateTime.MinValue;
    private Task? _lastPlayedRefresh;

    /// <summary>The list's order (the settings file's GameSortOrder).</summary>
    public GameSortOrder GameSortOrder => GameSort.Parse(_settings.GameSortOrder);

    /// <summary>The sort button's text: the order in use (upstream: "A-Z", "Last played", "Platform").</summary>
    public string GameSortText => SortLabel(GameSortOrder);

    /// <summary>Upstream's tooltip: "Game order: {0}. Click for {1}."</summary>
    public string GameSortTip => TF("Lib.SortTip", SortLabel(GameSortOrder), SortLabel(GameSort.Next(GameSortOrder)));

    /// <summary>The list is in Last played order now (headings shown; a search shows the best match first instead).</summary>
    public bool SortedByLastPlayed => _library.SortedByLastPlayed;

    internal static string SortLabel(GameSortOrder order) => T(order switch
    {
        GameSortOrder.LastPlayed => "Lib.SortLastPlayed",
        GameSortOrder.Platform => "Lib.SortPlatform",
        _ => "Lib.SortName"
    });

    /// <summary>The sort button: A-Z → Last played → Platform → A-Z, saved in the settings.</summary>
    [RelayCommand]
    private Task CycleGameSortAsync() => SetGameSortAsync(GameSort.Next(GameSortOrder));

    /// <summary>Sets the list's order and saves it; Last played reads the times first (off the UI thread).</summary>
    internal async Task SetGameSortAsync(GameSortOrder order)
    {
        _settings.GameSortOrder = order.ToString();
        TryPersist(() => _settingsStore.Save(_settings), "Ui.WhatSettings", sessionOnly: true, reportStatus: false);
        AppLog.Current?.Write("library", $"game order: {order}");
        OnPropertyChanged(nameof(GameSortOrder));
        OnPropertyChanged(nameof(GameSortText));
        OnPropertyChanged(nameof(GameSortTip));
        if (order == GameSortOrder.LastPlayed) await RefreshLastPlayedAsync(force: true);
        else ApplyFilter();
    }

    /// <summary>
    /// Reads the last played times again (at most every 30 s unless <paramref name="force"/>), then re-sorts when the list is
    /// in Last played order. One read at a time; a second call joins it.
    /// </summary>
    internal Task RefreshLastPlayedAsync(bool force = false)
    {
        if (!force && DateTime.UtcNow - _lastPlayedReadUtc < TimeSpan.FromSeconds(30)) return Task.CompletedTask;
        return _lastPlayedRefresh ??= RunLastPlayedRefreshAsync();
    }

    private async Task RunLastPlayedRefreshAsync()
    {
        try
        {
            _lastPlayedReadUtc = DateTime.UtcNow;
            var service = LastPlayed;
            await Task.Run(service.Refresh);
            if (GameSortOrder == GameSortOrder.LastPlayed) ApplyFilter();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("last-played", "the last played times could not be read", ex);
        }
        finally { _lastPlayedRefresh = null; }
    }

    /// <summary>The window came to the front: Last played picks up games played meanwhile (from Steam, say).</summary>
    public void OnWindowActivated()
    {
        if (GameSortOrder == GameSortOrder.LastPlayed) UiExceptionGuard.Forget(RefreshLastPlayedAsync(), "last-played");
    }

    /// <summary>A launch from RHI counts as played now.</summary>
    private void NoteLaunched(DetectedGame game)
    {
        var service = LastPlayed;
        UiExceptionGuard.Forget(Task.Run(() => service.RecordPlayed(game)).ContinueWith(_ =>
        {
            if (GameSortOrder == GameSortOrder.LastPlayed) Avalonia.Threading.Dispatcher.UIThread.Post(ApplyFilter);
        }, TaskScheduler.Default), "last-played");
    }

    // #343: the words a game's installed components are found by; from the ledger, once per game until the facts are cleared.
    private readonly Dictionary<DetectedGame, IReadOnlyList<string>> _installedTags = new(ReferenceEqualityComparer.Instance);

    private IEnumerable<string> InstalledTags(DetectedGame game)
    {
        if (!_installedTags.TryGetValue(game, out var tags))
            _installedTags[game] = tags = InstalledComponentTags.ForAll(_deploymentRecords.FindAll(game).Select(record => record.Component));
        // Council r1 (upstream GetInstalledSearchTags): "Tuned" from the Tune ledger in memory, asked each time (an Untune in
        // another window or the start's clean-up changes it with no component change), never cached
        return TunePresets.IsTuned(RHI.Platform.Linux.Settings.LinuxGameLibraryStore.GameKey(game)) ? tags.Append("Tuned") : tags;
    }

    /// <summary>The sort order, the Last played times and the component words for the list filter.</summary>
    private GameListOptions ListOptions() => new(InstalledTags, GameSortOrder, LastPlayed.Get);
}
