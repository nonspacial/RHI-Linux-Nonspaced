// w15/library (#341, upstream 2.9.6.10 MainWindow.UninstallGame / GameUninstallService): game menu › Uninstall game….
// The store (or the game's uninstaller) acts first and RHI's mods go once the game is gone (review round 1, U1); where RHI
// does it all (Steam closed, or the Trash) every mod is checked first, then the mods go, then the folder. A store that
// uninstalls in its own window (Steam with Steam open, Heroic, Lutris) is waited for in the background: once it no longer
// has the game RHI tidies up; cancelled there, nothing changes. RHI's settings and notes for the game are kept, and the Wine prefix is never touched.

using CommunityToolkit.Mvvm.Input;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Detection;
using RHI.Platform.Linux.Launch;

namespace RHI.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    /// <summary>How long RHI waits for a store's own uninstall (upstream: 30 minutes).</summary>
    internal static TimeSpan UninstallWaitLimit { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>How often the store is looked at while RHI waits.</summary>
    internal static TimeSpan UninstallPoll { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The uninstall service (tests give it a fake runner, so nothing real is uninstalled).</summary>
    internal GameUninstallService GameUninstalls { get; set; } = new(new SystemGameUninstallRunner());

    /// <summary>Games whose store uninstall RHI waits for, by library key; cancel = stop waiting.</summary>
    private readonly Dictionary<string, CancellationTokenSource> _gameUninstalls = new(StringComparer.Ordinal);

    /// <summary>The waits (tests await them).</summary>
    internal Task UninstallWait { get; private set; } = Task.CompletedTask;

    /// <summary>The dialog: what happens, the Steam choice where it applies, what's kept.</summary>
    /// <param name="LetSteamText">"Let Steam uninstall it instead" (only when RHI can do a Steam game itself).</param>
    /// <param name="StoreLines">What the store's way does (shown instead of <paramref name="Lines"/> once the Steam box is ticked).</param>
    public sealed record UninstallGamePrompt(string Title, IReadOnlyList<string> Lines, string? LetSteamText, IReadOnlyList<string> StoreLines,
        string KeptNote, string UninstallText);

    /// <summary>The answer: go, and whether the Steam box was ticked.</summary>
    public sealed record UninstallGameChoice(bool LetSteamDoIt);

    /// <summary>Set by the window; null answer = cancelled. Without it (tests, rhi-cli) RHI goes ahead with its own way.</summary>
    public Func<UninstallGamePrompt, Task<UninstallGameChoice?>>? ConfirmUninstallGameAsync { get; set; }

    private static string UninstallKey(DetectedGame game) => RHI.Platform.Linux.Settings.LinuxGameLibraryStore.GameKey(game);

    /// <summary>The card menu's last entry: Uninstall game…, or Stop waiting for the uninstall while RHI waits.</summary>
    internal CardMenuItem UninstallMenuItem(DetectedGame game)
    {
        if (_gameUninstalls.TryGetValue(UninstallKey(game), out var waiting))
            return new CardMenuItem("uninstall-game-stop", T("Unin.StopWaiting"), new RelayCommand(waiting.Cancel), SeparatorBefore: true);
        return new CardMenuItem("uninstall-game", T("Unin.Menu"), new AsyncRelayCommand(() => UninstallGameAsync(game)), SeparatorBefore: true,
            Tip: T("Unin.MenuTip"));
    }

    /// <summary>
    /// Why <paramref name="game"/> can't be uninstalled now, or null. Council r2 (Opus F5): whether it runs is a walk of
    /// <c>/proc</c>, so it is asked off the UI thread.
    /// </summary>
    private async Task<string?> UninstallBlockAsync(DetectedGame game)
    {
        if (IsBusy || ControlWritingTo(game)) return TF("Unin.Busy", game.DisplayName());
        var updateAll = Updates.UpdateAll;
        if (await Task.Run(() => updateAll.IsRunning(game))) return TF("Unin.Running", game.DisplayName());
        if (IsBusy || ControlWritingTo(game)) return TF("Unin.Busy", game.DisplayName()); // began meanwhile
        if (SafeModeFor(game) is not null) return TF("Unin.SafeMode", game.DisplayName());
        if (LaunchPausedReason is { } paused) return paused; // #321 data move, #322 restore restart
        return null;
    }

    /// <summary>
    /// The dialog's text for <paramref name="plan"/>: what the store or RHI does, when RHI's mods go (first when RHI does it
    /// all; once the game is gone otherwise, upstream's "Once the game is gone, RHI also uninstalls …"), and the Trash.
    /// </summary>
    internal UninstallGamePrompt UninstallPromptFor(DetectedGame game, GameUninstallPlan plan)
    {
        var name = game.DisplayName();
        var installed = string.Join(", ", InstalledLabels(game));
        var trashLine = TF("Unin.TrashLine", plan.Folder);
        string WayLine(GameUninstallRoute route) => route switch
        {
            GameUninstallRoute.SteamDirect => T("Unin.SteamDirect"),
            GameUninstallRoute.SteamClient => TF("Unin.StoreOpens", route.Launcher()!),
            GameUninstallRoute.HeroicClient or GameUninstallRoute.LutrisClient or GameUninstallRoute.FaugusClient => TF("Unin.OpenLauncher", route.Launcher()!),
            GameUninstallRoute.GameUninstaller => plan.Quiet ? T("Unin.Uninstaller") : T("Unin.UninstallerOpens"),
            _ => T("Unin.TrashOnly"),
        };
        List<string> Way(GameUninstallRoute route)
        {
            var lines = new List<string>();
            if (installed.Length > 0 && route.RhiDoesItAll()) lines.Add(TF("Unin.ModsFirst", installed));
            lines.Add(WayLine(route));
            if (installed.Length > 0 && !route.RhiDoesItAll()) lines.Add(TF("Unin.ModsAfter", installed));
            lines.Add(trashLine);
            return lines;
        }
        var steamWay = plan.Route == GameUninstallRoute.SteamDirect ? Way(GameUninstallRoute.SteamClient) : [];
        return new UninstallGamePrompt(TF("Unin.Title", name), Way(plan.Route),
            plan.Route == GameUninstallRoute.SteamDirect ? T("Unin.LetSteam") : null, steamWay, T("Unin.Kept"), T("Unin.Go"));
    }

    [RelayCommand]
    private Task UninstallSelectedGameAsync() => SelectedGame is { } game ? UninstallGameAsync(game) : Task.CompletedTask;

    /// <summary>Uninstall game…: asks, then uninstalls the game its store's way (RHI's mods at the right moment). The outcome is the status line.</summary>
    internal async Task<string> UninstallGameAsync(DetectedGame game)
    {
        var name = game.DisplayName();
        if (await UninstallBlockAsync(game) is { } blocked) return StatusText = blocked;
        if (_gameUninstalls.ContainsKey(UninstallKey(game))) return StatusText = TF("Unin.AlreadyWaiting", name);
        var service = GameUninstalls;
        var plan = await Task.Run(() => service.Plan(game));
        if (plan is null) return StatusText = T("Unin.NoWay");
        if (ConfirmUninstallGameAsync is { } confirm)
        {
            if (await confirm(UninstallPromptFor(game, plan)) is not { } choice) return StatusText;
            if (choice.LetSteamDoIt) plan = await Task.Run(() => service.Plan(game, letSteamDoIt: true)) ?? plan;
        }
        // The dialog may have been open for a while.
        if (await UninstallBlockAsync(game) is { } nowBlocked) return StatusText = nowBlocked;
        return await RunUninstallAsync(game, plan);
    }

    /// <summary>
    /// The uninstall itself; the line shown (and returned). U5: Steam is asked again first (opened meanwhile: Steam's own
    /// uninstall). U6: Block Steam updates is cleared first (Steam nor the Trash can take a locked manifest); one that can't
    /// be cleared changes nothing. U1: where RHI does it all, every mod is checked first and a folder that may not go is
    /// refused before anything changes, then the mods go, then the folder; every other route lets the store or the
    /// uninstaller act first, and RHI's mods go only once the game is gone (cancelled there: nothing changes).
    /// </summary>
    internal async Task<string> RunUninstallAsync(DetectedGame game, GameUninstallPlan plan, bool keepFolder = false)
    {
        var name = game.DisplayName();
        var service = GameUninstalls;
        // w15/tune (#347): a tuned game is untuned first; what would stop that stops the uninstall before anything changes
        if (await TuneUninstallRefusalAsync(game, filesStay: plan.Route.RhiDoesItAll()) is { } tuneRefused)
            return StatusText = TF("Unin.TuneKept", name, tuneRefused);
        if (plan.Route == GameUninstallRoute.SteamDirect && await Task.Run(service.SteamOpen))
        {
            AppLog.Current?.Write("uninstall", $"{name}: Steam opened since the plan was made; Steam's own uninstall instead");
            plan = await Task.Run(() => service.Plan(game, letSteamDoIt: true)) ?? plan;
        }
        // Council r1 (upstream MainWindow.UninstallGame.cs): Block Steam updates is turned off only once every refusal has
        // passed, and on again in the finally while the game is still installed (a refusal after it, a cancel in Steam's
        // or the uninstaller's window, the wait giving up or stopped). A wait hands that duty to itself.
        var unblocked = false;
        var waiting = false;
        try
        {
            if (plan.Route.RhiDoesItAll())
            {
                using var op = BeginOperation("component", cancellable: false);
                if (op is null) return StatusText;
                using var activity = Activity.Begin(TF("Unin.Uninstalling", name));
                AppLog.Current?.Write("uninstall", $"{name}: {plan.Route}, folder {plan.Folder}");
                var blockers = await Task.Run(() => _managedComponents.RemovalBlockersAsync(game, op.Token));
                if (blockers.Count > 0) return StatusText = TF("Unin.ModsKept", name, DescribeKept(blockers));
                if (!keepFolder)
                {
                    var (others, prefixes) = OtherGameFolders(game);
                    if (await Task.Run(() => GameUninstallService.FolderProblem(plan.Folder, game.PrefixPath, others, otherPrefixes: prefixes)) is { } problem)
                        return StatusText = TF("Unin.NotUninstalled", name) + " " + UiLocalizationService.Present(problem);
                }
                var (done, refused) = await UnblockSteamForUninstallAsync(game, plan);
                unblocked = done;
                if (refused is not null) return StatusText = refused;
                // w15/tune (#347): Tune's own undo first, as "Also uninstall" does; the folder never goes while a pre-Tune copy
                // still holds the only bytes of one of its files
                if (await UntuneForUninstallAsync(game, op.Token) is { } tuneLeft) return StatusText = TF("Unin.TuneKept", name, tuneLeft);
                // Safety net (review round 3): the pre-check passed, but a removal that still refuses part-way stops here at
                // once; the folder is never moved to the Trash, and the line says what went and what is still installed.
                if (await RemoveModsStoppingAsync(game, op) is { } stopped) return StatusText = stopped;
                return StatusText = await FinishUninstallAsync(game, plan, keepFolder);
            }

            var (off, notOff) = await UnblockSteamForUninstallAsync(game, plan);
            unblocked = off;
            if (notOff is not null) return StatusText = notOff;
            if (plan.Route == GameUninstallRoute.GameUninstaller)
            {
                using var op = BeginOperation("component", cancellable: false);
                if (op is null) return StatusText;
                StatusText = TF("Unin.UninstallerRunning", name);
                if (await service.StartAsync(plan) is { } notRun) return StatusText = UiLocalizationService.Present(notRun);
                // Cancelled in the uninstaller: the game's exe is still there, and nothing of RHI's changed either.
                if (StillInstalledByFiles(game)) return StatusText = TF("Unin.Cancelled", name);
                return StatusText = await AfterStoreGoneAsync(game, plan, keepFolder, op);
            }

            if (await service.StartAsync(plan) is { } notOpened) return StatusText = UiLocalizationService.Present(notOpened);
            // A store's own window: wait in the background for the store to let go of the game.
            var key = UninstallKey(game);
            var cts = new CancellationTokenSource();
            _gameUninstalls[key] = cts;
            waiting = true;
            UninstallWait = WaitForStoreUninstallAsync(game, plan, key, cts, keepFolder, unblocked);
            return StatusText = plan.Route == GameUninstallRoute.SteamClient ? TF("Unin.WaitingSteam", name) : TF("Unin.WaitingLauncher", name);
        }
        finally
        {
            if (unblocked && !waiting) await ReblockSteamIfStillInstalledAsync(game);
        }
    }

    /// <summary>
    /// U6: Block Steam updates off for the uninstall (Steam nor the Trash can take a locked manifest). Done: it was on and is
    /// off now (the caller turns it on again while the game stays); Refused: the line when it couldn't be turned off.
    /// </summary>
    private async Task<(bool Done, string? Refused)> UnblockSteamForUninstallAsync(DetectedGame game, GameUninstallPlan plan)
    {
        if (plan.SteamAppId is null || SteamUpdates.State(game) is not (SteamUpdateBlockState.Blocked or SteamUpdateBlockState.LaunchOnly)) return (false, null);
        var allowed = await SteamUpdates.SetAsync(game, blocked: false);
        if (!allowed.Success) return (false, TF("Unin.SteamBlocked", game.DisplayName()) + " " + UiLocalizationService.Present(allowed.Message));
        AppLog.Current?.Write("uninstall", $"{game.DisplayName()}: Block Steam updates turned off first");
        return (true, null);
    }

    /// <summary>Council r1: Block Steam updates on again for a game that is still installed (its Steam manifest is still there).</summary>
    private async Task ReblockSteamIfStillInstalledAsync(DetectedGame game)
    {
        if (SteamUpdates.State(game) is not SteamUpdateBlockState.Allowed) return; // gone with the game (Unavailable), or on again
        var blocked = await SteamUpdates.SetAsync(game, blocked: true);
        AppLog.Current?.Write("uninstall", $"{game.DisplayName()}: still installed; Block Steam updates on again" + (blocked.Success ? "" : $" failed ({blocked.Message})"));
    }

    private static string DescribeKept(IEnumerable<(ManagedComponentKind Component, string Reason)> kept)
        => string.Join("; ", kept.Select(k => (k.Component == ManagedComponentKind.Unknown ? "" : LinuxManagedComponentService.DisplayDependencyName(k.Component) + " ")
                                              + "(" + UiLocalizationService.Present(k.Reason) + ")"));

    /// <summary>Every RHI component through its own journaled removal; null when all went, else which stayed and why.</summary>
    private async Task<string?> RemoveModsAsync(DetectedGame game, OperationScope op)
    {
        // S14: unreadable records list no mods, which is not "none": the removal says so instead.
        if (_managedComponents.RemovalLedgerRefusal() is null && _managedComponents.RemovableComponents(game).Count == 0) return null;
        StatusText = TF("Removed.Uninstalling", game.Name);
        var source = ResolveSourceLaunchArg(game) == LinuxManagedComponentService.SourceLaunchArgState.Added; // #286, Sol r2 S7 / r3 S11
        var removed = await _managedComponents.RemoveAllComponentsAsync(game, op.Token);
        DropSourceLaunchArgument(game, source, removed);
        return removed.Success ? null : DescribeKept(removed.Kept);
    }

    /// <summary>#286: once RenoDX's Source engine mod went, its -insecure leaves RHI's launch options (the row's removal does the same).</summary>
    private void DropSourceLaunchArgument(DetectedGame game, bool hadSource, RemoveAllComponentsResult removed)
    {
        if (hadSource && removed.Removed.Contains(ManagedComponentKind.RenoDX) && SourceLaunchArgument(game, add: false) is { Success: false } refused)
            AppLog.Current?.Write("uninstall", $"{game.Name}: -insecure stays in the launch options ({refused.Message})");
    }

    /// <summary>
    /// Where RHI does it all: every component through its own removal, stopping at the first refusal. Null when all went;
    /// otherwise the status line (nothing removed: the refusal; part-way: what was removed and what is still installed).
    /// </summary>
    private async Task<string?> RemoveModsStoppingAsync(DetectedGame game, OperationScope op)
    {
        // S14: unreadable records list no mods, which is not "none": the removal says so instead.
        if (_managedComponents.RemovalLedgerRefusal() is null && _managedComponents.RemovableComponents(game).Count == 0) return null;
        StatusText = TF("Removed.Uninstalling", game.Name);
        var source = ResolveSourceLaunchArg(game) == LinuxManagedComponentService.SourceLaunchArgState.Added; // #286, Sol r2 S7 / r3 S11
        var result = await _managedComponents.RemoveAllComponentsAsync(game, op.Token, stopAtFirstRefusal: true);
        DropSourceLaunchArgument(game, source, result);
        if (result.Success) return null;
        var name = game.DisplayName();
        if (result.Removed.Count == 0) return TF("Unin.ModsKept", name, DescribeKept(result.Kept.Take(1)));
        AppLog.Current?.Write("uninstall", $"{name}: stopped part-way; removed {string.Join(", ", result.Removed)}; kept {string.Join(", ", result.Kept.Select(k => k.Component))}");
        var removed = string.Join(", ", result.Removed.Select(LinuxManagedComponentService.DisplayDependencyName));
        var kept = string.Join(", ", result.Kept.Select(k => string.IsNullOrEmpty(k.Reason)
            ? LinuxManagedComponentService.DisplayDependencyName(k.Component)
            : DescribeKept([k])));
        return TF("Unin.StoppedPartWay", name, removed, kept);
    }

    /// <summary>The store or uninstaller has removed the game: now RHI's mods go, then what's left of the folder.</summary>
    private async Task<string> AfterStoreGoneAsync(DetectedGame game, GameUninstallPlan plan, bool keepFolder, OperationScope op)
    {
        // w15/tune (#347): Tune's own undo first; the store took the files, so their pre-Tune copies go with their entries.
        // Sol r4 S21: if it can't finish, stop here: the folder and the game's entry stay so the user can try again
        if (await UntuneForUninstallAsync(game, op.Token) is { } tuneLeft) return TF("Unin.TuneKept", game.DisplayName(), tuneLeft);
        var kept = await RemoveModsAsync(game, op);
        var line = await FinishUninstallAsync(game, plan, keepFolder);
        return kept is null ? line : line + " " + TF("Unin.ModsLeft", kept);
    }

    /// <summary>What a store's check found: still installed, gone, or RHI can't tell (U4: a failed or partial scan).</summary>
    private enum StoreState { Has, Gone, CantTell }

    private async Task WaitForStoreUninstallAsync(DetectedGame game, GameUninstallPlan plan, string key, CancellationTokenSource cts, bool keepFolder,
        bool unblocked = false)
    {
        var name = game.DisplayName();
        try
        {
            var waited = TimeSpan.Zero;
            StoreState state;
            while ((state = await StoreStateAsync(game, plan)) != StoreState.Gone)
            {
                if (waited >= UninstallWaitLimit)
                {
                    StatusText = state == StoreState.CantTell ? TF("Unin.CantTell", name) : TF("Unin.GaveUp", name);
                    return;
                }
                await Task.Delay(UninstallPoll, cts.Token);
                waited += UninstallPoll;
            }
            await _operations.WhenIdleAsync(cts.Token);
            using var op = BeginOperation("component", cancellable: false);
            if (op is null) return;
            // Council r2 (should 10, upstream's CleanUpUninstalledGameAsync): a refresh during the wait replaced the game's
            // instance (or already dropped it): the tidy-up goes by its key.
            game = LibraryGameFor(game) ?? game;
            StatusText = await AfterStoreGoneAsync(game, plan, keepFolder, op);
        }
        catch (OperationCanceledException)
        {
            StatusText = TF("Unin.StoppedWaiting", name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Warn("uninstall", $"waiting for {name}'s uninstall failed", ex);
            StatusText = TF("Unin.Failed", name);
        }
        finally
        {
            if (unblocked) await ReblockSteamIfStillInstalledAsync(game); // council r1: cancelled, gave up or stopped waiting
            _gameUninstalls.Remove(key);
            cts.Dispose();
        }
    }

    /// <summary>
    /// Whether the store still has the game: Steam's appmanifest (or, without one, the folder); Heroic and Lutris through
    /// their own scan. U4: a scan that failed or skipped something (its detector's error or warnings), or a file that can't
    /// be read, is "can't tell", never "gone".
    /// </summary>
    private async Task<StoreState> StoreStateAsync(DetectedGame game, GameUninstallPlan plan)
    {
        try
        {
            if (plan.Route == GameUninstallRoute.SteamClient)
                return (plan.AppManifest is { } manifest ? File.Exists(manifest) : Directory.Exists(plan.Folder)) ? StoreState.Has : StoreState.Gone;
            // Council r2 (should 9): Faugus' own list, read whole, no longer has the game's entry; a list that is gone, can't be
            // read or is malformed (and a game whose entry wasn't found) can't tell. Its executable going proves nothing.
            if (plan.Route == GameUninstallRoute.FaugusClient)
                return plan.Faugus is not { } entry ? StoreState.CantTell : await Task.Run(() => FaugusGameDetector.StateOf(entry)) switch
                {
                    FaugusGameDetector.ListState.Listed => StoreState.Has,
                    FaugusGameDetector.ListState.Gone => StoreState.Gone,
                    _ => StoreState.CantTell,
                };
            if (DetectorFor(game) is not { } detector) return Directory.Exists(plan.Folder) ? StoreState.Has : StoreState.Gone;
            var scan = await _scanner.ScanWithReportAsync(new HashSet<string>(StringComparer.Ordinal) { detector });
            var status = scan.Detectors.FirstOrDefault(d => d.Name == detector);
            var key = Key(game);
            if (scan.Games.Any(g => { g.LibraryIdentityPath ??= g.InstallPath; return Key(g) == key; })) return StoreState.Has;
            if (status is null || status.Failed || status.Warnings.Count > 0 || status.Reused)
            {
                AppLog.Current?.Write("uninstall", $"{game.Name}: {detector}'s scan " + (status?.Failed == true ? "failed" : "skipped something") + "; RHI can't tell yet");
                return StoreState.CantTell;
            }
            return StoreState.Gone;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("uninstall", $"{game.Name}: the store's state could not be read", ex);
            return StoreState.CantTell;
        }
    }

    /// <summary>After a game's uninstaller ran: its exe (or, without one known, its folder) is still there.</summary>
    private static bool StillInstalledByFiles(DetectedGame game)
        => !string.IsNullOrWhiteSpace(game.ExecutablePath) ? File.Exists(game.ExecutablePath) : Directory.Exists(game.InstallPath);

    private static bool SameFolder(string? a, string? b)
        => !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b)
           && PathIdentity.Canonicalize(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a))) == PathIdentity.Canonicalize(Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)));

    /// <summary>The other games' folders and Wine prefixes (U2: compared by filesystem identity).</summary>
    private (string[] Folders, string[] Prefixes) OtherGameFolders(DetectedGame game)
    {
        var key = UninstallKey(game);
        var others = _library.AllGames.Where(g => !ReferenceEquals(g, game) && UninstallKey(g) != key).ToArray();
        static string[] Paths(IEnumerable<string?> paths) => paths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!).Distinct(StringComparer.Ordinal).ToArray();
        return (Paths(others.Select(g => g.InstallPath)), Paths(others.Select(g => g.PrefixPath)));
    }

    /// <summary>What's left of the folder to the Trash, then the game off the list (its settings and notes stay).</summary>
    private async Task<string> FinishUninstallAsync(DetectedGame game, GameUninstallPlan plan, bool keepFolder = false)
    {
        var name = game.DisplayName();
        // Council r2 (should 10): the folder goes to the Trash only while it is still the game's, the one the plan named.
        if (!keepFolder && !SameFolder(game.InstallPath, plan.Folder))
        {
            AppLog.Current?.Write("uninstall", $"{name}: its folder is no longer {plan.Folder}; nothing was trashed");
            return TF("Unin.FolderKept", name);
        }
        var (others, prefixes) = OtherGameFolders(game);
        var service = GameUninstalls;
        if (!keepFolder && await Task.Run(() => service.TrashLeftovers(plan, game.PrefixPath, others, prefixes)) is { } kept)
        {
            AppLog.Current?.Write("uninstall", $"{name}: folder kept ({kept})");
            // The store's part is done (or none was asked): what RHI couldn't trash stays, and so does the game's entry.
            return TF("Unin.FolderKept", name) + " " + UiLocalizationService.Present(kept);
        }
        if (game.IsManuallyAdded)
        {
            // Its manual entry goes too (else the next scan would list a game that isn't there); its edits and notes stay.
            var state = WorkingLibraryCopy();
            state.RemoveManualEntriesFor(game);
            state.IgnoreCustomFolderGame(game.LibraryIdentityPath ?? game.InstallPath);
            if (TryPersist(() => _libraryStore.Save(state), "Ui.WhatGameLibrary", sessionOnly: false, reportStatus: false) is { } refused)
                return TF("Unin.Done", name) + " " + refused;
            _libraryState = state;
        }
        _library.SetGames(_library.AllGames.Where(candidate => !ReferenceEquals(candidate, game)).ToArray());
        ApplyFilter();
        if (ReferenceEquals(SelectedGame, game) || SelectedGame is null) SelectedGame = Games.FirstOrDefault()?.Game;
        UiExceptionGuard.Forget(RefreshLibraryFactsAsync(), "RefreshLibraryFactsAsync");
        AppLog.Current?.Write("uninstall", $"{name} uninstalled");
        return TF("Unin.Done", name);
    }

    /// <summary>
    /// rhi-cli's game uninstall "&lt;game&gt;" [--keep-folder] [--ask-in-steam] [--force] (upstream 2.9.6.10): without force it
    /// answers needs_confirmation with what would happen; with it RHI goes ahead as the dialog's Uninstall does and replies
    /// once the store's part has started (RHI tidies up when the game is gone).
    /// </summary>
    private async Task<RHI.CliProtocol.ControlReply> ControlGameUninstallAsync(RHI.CliProtocol.ControlRequest request)
    {
        if (FindControlGame(request, out var game) is { } error) return error;
        var name = game.DisplayName();
        if (await UninstallBlockAsync(game) is { } blocked) return RHI.Desktop.Cli.ControlErrors.Refused(En(blocked));
        var key = UninstallKey(game);
        if (_gameUninstalls.ContainsKey(key)) return RHI.Desktop.Cli.ControlErrors.Refused(En(TF("Unin.AlreadyWaiting", name)));
        var keepFolder = ControlFlag(request, "keep-folder");
        var service = GameUninstalls;
        var plan = await Task.Run(() => service.Plan(game, letSteamDoIt: keepFolder || ControlFlag(request, "ask-in-steam")));
        if (plan is null)
            return RHI.Desktop.Cli.ControlErrors.Refused($"RHI couldn't find an uninstaller for {name}, so nothing was changed.",
                "Uninstall it where it was installed from; 'game remove' takes it off RHI's list.");
        if (keepFolder && plan.Route == GameUninstallRoute.Trash)
            return RHI.Desktop.Cli.ControlErrors.Refused($"{name} has no store or uninstaller: keeping its folder would leave it installed.",
                "'game remove' takes it off RHI's list; without keep-folder its folder goes to the Trash.");
        if (!ControlFlag(request, "force"))
        {
            var prompt = UninstallPromptFor(game, plan);
            return RHI.Desktop.Cli.ControlErrors.NeedsConfirmation("uninstalls_game", En(string.Join(" ", prompt.Lines)),
                "Only with the user's OK: pass force: true (or --force) to go ahead; keep-folder (--keep-folder) leaves what's left in the folder; ask-in-steam (--ask-in-steam) lets Steam uninstall a Steam game and ask the user.");
        }
        var line = await RunUninstallAsync(game, plan, keepFolder);
        var waiting = _gameUninstalls.ContainsKey(key);
        var gone = !_library.AllGames.Any(g => UninstallKey(g) == key);
        if (!waiting && !gone) return RHI.Desktop.Cli.ControlErrors.Failed(En(line));
        return RHI.CliProtocol.ControlReply.Success(new System.Text.Json.Nodes.JsonObject
        {
            ["game"] = name,
            ["store"] = game.Source,
            ["started"] = true,
            ["uninstalled"] = gone,
            ["route"] = plan.Route.ToString(),
            ["confirmIn"] = plan.Route.Launcher(),
            ["folder"] = plan.Folder,
            ["deleteFolder"] = !keepFolder,
            ["message"] = En(line),
        });
    }
}
