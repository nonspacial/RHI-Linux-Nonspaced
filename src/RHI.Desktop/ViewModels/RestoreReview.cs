using CommunityToolkit.Mvvm.ComponentModel;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Backup;
using RHI.Platform.Linux.Deployment;

namespace RHI.Desktop.ViewModels;

/// <summary>What the review needs from the shell beyond <see cref="IBackupShell"/>.</summary>
internal interface IRestoreShell : IBackupShell
{
    /// <summary>
    /// Installs <paramref name="kind"/> in <paramref name="game"/> the way its row does (rhi-cli's install path, its checks and
    /// its questions). A question the install would ask is never answered for the user: it comes back as the reason.
    /// Null when it is installed now; else why not.
    /// </summary>
    Task<string?> RestoreInstallAsync(DetectedGame game, ManagedComponentKind kind, CancellationToken cancellationToken);
    /// <summary>Whether RHI has <paramref name="kind"/> installed in <paramref name="game"/> (its record).</summary>
    bool IsInstalled(DetectedGame game, ManagedComponentKind kind);
    /// <summary>The library's games (all of them: a hidden game is still restored). Read on the UI thread only.</summary>
    IReadOnlyList<DetectedGame> LibraryGames { get; }
    /// <summary>
    /// Council r2 (Opus F2): whether RHI has a record of <paramref name="kind"/> in <paramref name="game"/> (one of the copy
    /// of <see cref="LibraryGames"/> the review was built from). Called off the UI thread.
    /// </summary>
    bool HasRecord(DetectedGame game, ManagedComponentKind kind) => IsInstalled(game, kind);
    /// <summary>
    /// Council r1 (blocker 3): the games of <paramref name="games"/> (a copy of the library) whose custom DLLs the restore
    /// brought new bytes for, and which (held out of the game until approved here). Hashes files: called off the UI thread.
    /// </summary>
    IReadOnlyList<(DetectedGame Game, IReadOnlyList<RestoredCustomDlls.Held> Held)> HeldRestoredDlls(IReadOnlyList<DetectedGame> games) => [];
    /// <summary>
    /// The user approved exactly these bytes (<paramref name="held"/>) for <paramref name="game"/>: they go in at the next
    /// update pass. False when not saved.
    /// </summary>
    bool ApproveRestoredDlls(DetectedGame game, IReadOnlyList<RestoredCustomDlls.Held> held) => false;
    /// <summary>
    /// Council r2 (Opus 3, Astra 3): when the OptiScaler <paramref name="game"/> would get is a custom build a restore wrote
    /// and the game hasn't approved, that build's name and the files a tick approves; else null. Called off the UI thread.
    /// </summary>
    (string Label, IReadOnlyList<RestoredCustomDlls.Held> Held)? HeldOptiScalerBuild(DetectedGame game) => null;
    /// <summary>After approvals: the custom DLL update pass, so the approved games get them now.</summary>
    Task RunCustomDllUpdatesAsync() => Task.CompletedTask;
    /// <summary>
    /// Council r2 (blocker 2): the user approved these launch commands from the backup; each goes into the library as shown.
    /// False when the library couldn't be saved (none is applied then).
    /// </summary>
    Task<bool> ApplyRestoredLaunchCommandsAsync(IReadOnlyList<RestoredLaunchCommand> commands) => Task.FromResult(false);
}

/// <summary>Council r2 (blocker 2): a launch command the backup had; ticked, Restore puts that exact command back.</summary>
public sealed partial class RestoredLaunchChoice(RestoredLaunchCommand command) : ObservableObject
{
    public RestoredLaunchCommand Held { get; } = command;
    public string Name => Held.Name;
    public string Command => Held.Command;
    [ObservableProperty] private bool _isSelected;
}

/// <summary>Council r1 (blocker 3): a game whose custom DLLs the restore brought new bytes for; ticked, Restore puts them in.</summary>
public sealed partial class RestoredDllChoice(DetectedGame game, IReadOnlyList<RestoredCustomDlls.Held> held) : ObservableObject
{
    public DetectedGame Game { get; } = game;
    /// <summary>What the review shows: each file and the exact bytes (hash) a tick approves.</summary>
    public IReadOnlyList<RestoredCustomDlls.Held> Held { get; } = held;
    public string Label => $"{Game.DisplayName()}: {string.Join(", ", Held.Select(h => h.Name))}";
    [ObservableProperty] private bool _isSelected;
}

/// <summary>One box of the review: a component to install again in a game.</summary>
public sealed partial class RestoreChoice : ObservableObject
{
    public RestoreChoice(string label, ManagedComponentKind? kind, bool enabled, bool selected, string? tip, IReadOnlyList<RestoredCustomDlls.Held>? held = null)
    {
        Label = label;
        Kind = kind;
        IsEnabled = enabled;
        _isSelected = selected;
        Tip = tip;
        Held = held;
    }

    /// <summary>
    /// Council r2 (Opus 3, Astra 3): the restored files (exact bytes) this install would put in the game, which a tick
    /// approves for it (a custom OptiScaler build from the backup); null when none.
    /// </summary>
    public IReadOnlyList<RestoredCustomDlls.Held>? Held { get; }

    public string Label { get; }
    /// <summary>The component; null for the game's settings files box.</summary>
    public ManagedComponentKind? Kind { get; }
    public bool IsEnabled { get; }
    public string? Tip { get; }
    [ObservableProperty] private bool _isSelected;
}

/// <summary>One game of the backup in the review.</summary>
public sealed record RestoreRow(BackupGame Backup, DetectedGame? Game, string Note, bool FolderOk, IReadOnlyList<RestoreChoice> Choices);

/// <summary>
/// #322 (upstream 2.9.5 <c>MainWindow.Restore</c>): once the first scan has found every game, the review lists each game in the
/// backup with what RHI had installed there (ticked when the game is on this PC and the component isn't installed now), and
/// its settings files; Restore installs the ticked ones one game at a time through the normal install code, then puts the
/// settings files back (keeping any already there). Don't restore keeps the restored settings and installs nothing; Later
/// asks again at the next start.
/// </summary>
public sealed class RestoreReview
{
    private static string L(string text) => Language.L(text);
    private static string L(string text, params object?[] args) => Language.L(text, args);

    private readonly IRestoreShell _shell;
    private readonly RhiRestore _restore;

    private RestoreReview(IRestoreShell shell, RhiRestore restore, RestorePlan plan, IReadOnlyList<RestoreRow> rows, IReadOnlyList<RestoredDllChoice> customDlls)
    {
        _shell = shell;
        _restore = restore;
        Plan = plan;
        Rows = rows;
        CustomDlls = customDlls;
        LaunchCommands = (plan.LaunchCommands ?? []).Where(c => c is { Command.Length: > 0 }).Select(c => new RestoredLaunchChoice(c)).ToList();
    }

    /// <summary>
    /// Council r2 (blocker 2): the backup's launch commands this PC's library didn't have, each with the exact command and
    /// unticked. Only a ticked one goes into the library (Restore); Don't restore drops them, Later asks again.
    /// </summary>
    public IReadOnlyList<RestoredLaunchChoice> LaunchCommands { get; }

    public RestorePlan Plan { get; }
    public IReadOnlyList<RestoreRow> Rows { get; }

    /// <summary>
    /// Council r1 (blocker 3): the games the restored custom DLLs would change, each unticked. Only a ticked game takes them
    /// (Restore); Don't restore and Later leave every game as it is, and the restored DLLs stay out of them after a restart too.
    /// </summary>
    public IReadOnlyList<RestoredDllChoice> CustomDlls { get; }

    public string CustomDllsNote => UiLocalizationService.Text("Backup.RestoredDllsNote");

    public string Title => L("Restore your games");

    public string Intro => L("Your RHI settings were restored from the backup made {0:d MMMM yyyy}. Here's what RHI had installed in each game. "
                             + "Untick anything you don't want, then Restore to install it again. It uses your restored settings, so versions, "
                             + "pins and per-game choices come back too.", Plan.BackupCreatedUtc.ToLocalTime());

    public string ExtrasNote => L("Extras (HSF, RTX Encore, MFG unlockers and others) and DLSS / Streamline swaps aren't reinstalled: set them up "
                                  + "again from each game's page. Their settings were restored.");

    /// <summary>Folders the backup named that are not on this PC (left out of the restored settings), or null.</summary>
    public string? MissingFoldersNote => Plan.MissingFolders.Count == 0 ? null
        : UiLocalizationService.Text("Backup.MissingFolders") + "\n" + string.Join("\n", Plan.MissingFolders.Take(10))
          + (Plan.MissingFolders.Count > 10 ? "\n" + L("…and {0} more", Plan.MissingFolders.Count - 10) : "");

    /// <summary>S5: game folders from the backup that are here but that this PC's library doesn't have for that game, or null.</summary>
    public string? UnverifiedNote => List("Backup.Unverified", Plan.Unverified);

    /// <summary>S1: stores that are links (or not files) here, left as they are, or null.</summary>
    public string? RefusedNote => List("Backup.RefusedFiles", Plan.RefusedFiles);

    private static string? List(string key, IReadOnlyList<string>? lines)
        => lines is not { Count: > 0 } ? null
            : UiLocalizationService.Text(key) + "\n" + string.Join("\n", lines.Take(10)) + (lines.Count > 10 ? "\n" + L("…and {0} more", lines.Count - 10) : "");

    /// <summary>
    /// The review for the restore waiting, or null when there is none. Council r2 (Opus F2, Astra 9): the library is copied
    /// here, on the UI thread; the rest (the plan, the folders, the records and the hashes of the held files) is read off it.
    /// </summary>
    internal static async Task<RestoreReview?> ForAsync(IRestoreShell shell, RhiRestore restore)
    {
        var games = shell.LibraryGames.ToList();
        return await Task.Run(() => Build(shell, restore, games));
    }

    /// <summary>As <see cref="ForAsync"/>, all on the calling thread (tests).</summary>
    internal static RestoreReview? For(IRestoreShell shell, RhiRestore restore) => Build(shell, restore, shell.LibraryGames.ToList());

    private static RestoreReview? Build(IRestoreShell shell, RhiRestore restore, IReadOnlyList<DetectedGame> games)
    {
        if (restore.LoadPlan() is not { } plan) return null;
        var current = games.Select(g => (RHI.Platform.Linux.Settings.LinuxGameLibraryStore.GameKey(g), g.Name, g.Source ?? "")).ToList();
        var matches = BackupMatching.Match(plan.Games, current);
        AppLog.Current?.Write("backup", $"restore review: {plan.Games.Count} game(s) in the backup, {matches.Count(m => m >= 0)} found on this PC");
        var rows = new List<RestoreRow>();
        foreach (var i in Enumerable.Range(0, plan.Games.Count).OrderBy(i => matches[i] < 0).ThenBy(i => plan.Games[i].Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var backup = plan.Games[i];
            var game = matches[i] >= 0 ? games[matches[i]] : null;
            var folderOk = game is not null && !string.IsNullOrWhiteSpace(game.InstallPath) && Directory.Exists(game.InstallPath);
            var note = game is null ? L("Not found on this PC. Install the game, then Refresh, to restore it later.")
                : !folderOk ? L("Found, but its folder is missing. Refresh or set the folder, then restore it later.")
                : game.InstallPath;
            var choices = new List<RestoreChoice>();
            foreach (var component in backup.Components.Select(c => (c, Kind: BackupComponents.Parse(c.Id))).Where(c => c.Kind is not null)
                         .OrderBy(c => BackupComponents.OrderOf(c.Kind!.Value)))
            {
                var kind = component.Kind!.Value;
                var installed = game is not null && shell.HasRecord(game, kind);
                var name = LinuxManagedComponentService.DisplayDependencyName(kind);
                var was = component.c.Detail is { Length: > 0 } detail ? L("Was: {0}", detail) : null;
                // Council r2 (Opus 3, Astra 3): the custom OptiScaler build this install would take came from the backup: the
                // row names it, says so, and starts unticked (a tick approves those exact files for this game)
                if (kind == ManagedComponentKind.OptiScaler && folderOk && !installed && shell.HeldOptiScalerBuild(game!) is { } build)
                {
                    choices.Add(new RestoreChoice(UiLocalizationService.Format("Backup.RestoredOptiScalerRow", name, build.Label), kind, enabled: true, selected: false,
                        UiLocalizationService.Text("Backup.RestoredOptiScalerTip") + (was is null ? "" : "\n\n" + was), build.Held));
                    continue;
                }
                choices.Add(new RestoreChoice(installed ? L("{0} (installed)", name) : name, kind, folderOk && !installed, folderOk && !installed, was));
            }
            if (backup.ConfigFiles.Count > 0)
                choices.Add(new RestoreChoice(Language.Plural(backup.ConfigFiles.Count, "1 config file", "{0} config files"), null, folderOk, folderOk,
                    string.Join("\n", backup.ConfigFiles) + "\n\n" + L("Put back after the installs. A file that's already in the game folder is kept.")));
            rows.Add(new RestoreRow(backup, game, note, folderOk, choices));
        }
        var customDlls = shell.HeldRestoredDlls(games).Select(h => new RestoredDllChoice(h.Game, h.Held)).ToList();
        return new RestoreReview(shell, restore, plan, rows, customDlls);
    }

    /// <summary>Don't restore: the restored settings stay, nothing is installed, and the review doesn't come back.</summary>
    public string Decline()
    {
        _restore.ClearPlan();
        AppLog.Current?.Write("backup", "restore review: the user chose not to install anything");
        return L("Your settings stay restored; nothing was installed.");
    }

    /// <summary>Later: the review comes back at the next start.</summary>
    public static string Postpone() => L("Restore postponed. RHI asks again next time it starts.");

    /// <summary>What a run did: the installs that went in, the ones that didn't (with why) and the settings files put back.</summary>
    public sealed record Outcome(IReadOnlyList<string> Installed, IReadOnlyList<string> Failed, int ConfigFiles)
    {
        public string Summary
        {
            get
            {
                var text = Installed.Count == 0 && Failed.Count == 0 ? L("Nothing needed installing.")
                    : Language.Plural(Installed.Count, "Installed 1 component.", "Installed {0} components.");
                if (ConfigFiles > 0) text += " " + Language.Plural(ConfigFiles, "Put back 1 config file.", "Put back {0} config files.");
                if (Failed.Count > 0)
                    text += "\n\n" + L("These didn't install (the game's page shows why; you can install them from there):") + "\n"
                            + string.Join("\n", Failed.Take(30)) + (Failed.Count > 30 ? "\n" + L("…and {0} more", Failed.Count - 30) : "");
                return text;
            }
        }
    }

    /// <summary>Restore: the ticked installs one game at a time (in install order), then each game's settings files; the plan goes.</summary>
    public async Task<Outcome> RunAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var installed = new List<string>();
        var failed = new List<string>();
        var configs = 0;
        // Council r2 (blocker 1): the approvals first, so the review's own installs (the Addon Manager's) take what was approved.
        var approved = 0;
        foreach (var choice in CustomDlls.Where(c => c.IsSelected))
        {
            if (_shell.ApproveRestoredDlls(choice.Game, choice.Held)) approved++;
            else failed.Add($"{choice.Label} — {UiLocalizationService.Text("Backup.RestoredDllsNotSaved")}");
        }
        if (LaunchCommands.Where(c => c.IsSelected).Select(c => c.Held).ToList() is { Count: > 0 } commands && !await _shell.ApplyRestoredLaunchCommandsAsync(commands))
            failed.AddRange(commands.Select(c => $"{c.Name} — {UiLocalizationService.Text("Backup.LaunchCommandNotSaved")}"));
        var rows = Rows.Where(r => r.Game is not null && r.FolderOk && r.Choices.Any(c => c.IsEnabled && c.IsSelected)).ToList();
        for (var n = 0; n < rows.Count; n++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = rows[n];
            var game = row.Game!;
            progress?.Report(L("Restoring {0} of {1}: {2}...", n + 1, rows.Count, game.DisplayName()));
            // Settings files already in the folder before the installs are the user's: kept.
            var preExisting = RhiRestore.ExistingConfigs(row.Backup, game.InstallPath);
            foreach (var choice in row.Choices.Where(c => c is { Kind: not null, IsEnabled: true, IsSelected: true }).OrderBy(c => BackupComponents.OrderOf(c.Kind!.Value)))
            {
                var kind = choice.Kind!.Value;
                var label = $"{game.DisplayName()}: {LinuxManagedComponentService.DisplayDependencyName(kind)}";
                if (_shell.IsInstalled(game, kind)) continue; // came with an earlier one (Luma's ReShade)
                if (choice.Held is { Count: > 0 } held && !_shell.ApproveRestoredDlls(game, held))
                {
                    failed.Add($"{label} — {UiLocalizationService.Text("Backup.RestoredDllsNotSaved")}");
                    continue;
                }
                string? why;
                try { why = await _shell.RestoreInstallAsync(game, kind, cancellationToken); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    AppLog.Warn("backup", $"restore: {label} failed", ex);
                    why = UiLocalizationService.Text("Backup.InstallFailed");
                }
                if (why is null) installed.Add(label);
                else failed.Add($"{label} — {why}");
            }
            if (row.Choices.Any(c => c is { Kind: null, IsEnabled: true, IsSelected: true }))
                configs += await Task.Run(() => _restore.RestoreGameConfigs(row.Backup, game.InstallPath, preExisting), cancellationToken);
        }
        if (approved > 0) await _shell.RunCustomDllUpdatesAsync();
        _restore.ClearPlan();
        AppLog.Current?.Write("backup", $"restore review done: {approved} game(s) took the restored custom DLLs, {installed.Count} installed, {failed.Count} not, {configs} settings file(s) put back");
        return new Outcome(installed, failed, configs);
    }
}
