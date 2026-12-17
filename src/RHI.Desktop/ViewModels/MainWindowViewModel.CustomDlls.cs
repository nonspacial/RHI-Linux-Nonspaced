// MainWindowViewModel.CustomDlls.cs -- #348 (upstream 2.9.6.3 DetailPanelBuilder.Extras.CustomDlls.cs + CustomDllService.Update.cs):
// the Extras row's picker (which DLLs go in and the name each goes in as), its ⚙ (each DLL's state, Remove, Open folder), and
// the update pass that copies a newer file from the custom DLL folder into every game that has it (at start and whenever the
// folder changes). The file work is CustomDllDeploymentService's (journaled, in the ledger, with the Wine override).

using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;

namespace RHI.Desktop.ViewModels;

/// <summary>One DLL in the picker: whether it goes in, and the name it goes in as.</summary>
public sealed record CustomDllChoice(string Source, bool Install, string InstallAs);

public partial class MainWindowViewModel
{
    /// <summary>The custom DLL service (set by the composition).</summary>
    public CustomDllDeploymentService CustomDlls => _managedComponents.CustomDlls
        ?? throw new InvalidOperationException("The custom DLL service was not set up.");

    /// <summary>Raised after a custom DLL went in, came out or was updated (UI thread).</summary>
    public event Action? CustomDllsChanged;

    private FileSystemWatcher? _customDllWatcher;
    private Timer? _customDllDebounce;
    private bool _customDllPassPending;
    private bool _customDllRetryHooked;

    private void HookCustomDllRetry()
    {
        if (_customDllRetryHooked) return;
        _customDllRetryHooked = true;
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsBusy) && !IsBusy && _customDllPassPending && !_disposed)
                UiExceptionGuard.Forget(RunCustomDllUpdatePassAsync(), "custom-dll-update");
        };
    }

    /// <summary>Review R5: the folder watcher and its timer go with the window.</summary>
    private void StopCustomDllUpdates()
    {
        _customDllWatcher?.Dispose();
        _customDllWatcher = null;
        _customDllDebounce?.Dispose();
        _customDllDebounce = null;
    }

    /// <summary>The Extras row shows for every Wine / Proton game (never for a native Linux one).</summary>
    public bool ShowCustomDllsRow(DetectedGame game) => _managedComponents.CustomDlls is not null && !IsNativeLinux(game);

    /// <summary>Why the selected game's row can't be used now (native game, no executable folder, no prefix), or null.</summary>
    public string? CustomDllBlocked(DetectedGame game) => CustomDllDeploymentService.IneligibleReason(game) is { } why ? UiLocalizationService.Present(why) : null;

    /// <summary>
    /// The picker's Apply: installs the ticked DLLs that aren't in, takes out the unticked ones, and moves one whose name
    /// changed (out under the old name, in under the new; back under the old one when the new can't be used). Each change
    /// is its own journaled step; the lines say what happened.
    /// </summary>
    public async Task<IReadOnlyList<string>> ApplyCustomDllsAsync(DetectedGame game, IReadOnlyList<CustomDllChoice> wanted)
    {
        var lines = new List<string>();
        using var op = BeginOperation("custom-dll");
        if (op is null) return [StatusText];
        try
        {
            var installed = CustomDlls.Installed(game);
            // w15/reshade: the game's first custom DLL asks first through the one confirmation (the manifest's warnings, the
            // VAC notice, then the anti-cheat list's, as upstream's ConfirmAntiCheatAsync when records.Count == 0); Cancel
            // changes nothing.
            if (installed.Count == 0 && wanted.Any(choice => choice.Install)
                && !await ConfirmUserInstallAsync(game, ManagedComponentKind.CustomDll, RHI.Desktop.Localization.Language.L("Custom DLLs"), installsTarget: true, ProbedFiles(game)))
                return [StatusText];
            // Council r3 (A4): a declined restored DLL changes nothing; its line is shown once the page has reloaded (below).
            var notApproved = await ApproveRestoredDllsAsync(game, installed, wanted);
            if (notApproved is not null) lines.Add(notApproved);
            foreach (var choice in notApproved is null ? wanted : [])
            {
                var current = installed.FirstOrDefault(i => i.Source.Equals(choice.Source, StringComparison.OrdinalIgnoreCase));
                if (!choice.Install)
                {
                    if (current is not null) lines.Add(Line(choice.Source, await CustomDlls.RemoveAsync(game, choice.Source, op.Token)));
                    continue;
                }
                if (current is not null && current.InstalledAs.Equals(choice.InstallAs, StringComparison.OrdinalIgnoreCase)) continue;
                if (current is not null)
                {
                    var removed = await CustomDlls.RemoveAsync(game, choice.Source, op.Token);
                    if (!removed.Success) { lines.Add(Line(choice.Source, removed)); continue; }
                    var moved = await CustomDlls.InstallAsync(game, choice.Source, choice.InstallAs, op.Token);
                    if (!moved.Success)
                    {
                        var back = await CustomDlls.InstallAsync(game, choice.Source, current.InstalledAs, op.Token);
                        lines.Add(Line(choice.Source, moved) + (back.Success ? " " + TF("Cdll.PutBackAs", current.InstalledAs) : ""));
                        continue;
                    }
                    lines.Add(Line(choice.Source, moved));
                    continue;
                }
                lines.Add(Line(choice.Source, await CustomDlls.InstallAsync(game, choice.Source, choice.InstallAs, op.Token)));
            }
        }
        catch (Exception ex) when (op.WasCancelled(ex))
        {
            lines.Add(OperationCancelledText());
        }
        finally
        {
            _session.Invalidate(game);
            if (ReferenceEquals(SelectedGame, game)) await ReprobeGameAsync(game);
            CustomDllsChanged?.Invoke();
        }
        if (lines.Count > 0) StatusText = lines[^1];
        return lines;
    }

    /// <summary>
    /// Council r3 (A4): a DLL the picker puts in (a first tick or a new name) whose bytes in the folder came from a backup goes
    /// in once the user confirms it (the dialog names it and says it came from a backup): that is its approval, for this game
    /// and these bytes, as the add-on list's (<c>ApproveRestoredPicksAsync</c>). Asked before anything changes, so No (or an
    /// approval that couldn't be saved) leaves the game as it was, an installed DLL under its old name too. The line, else null.
    /// </summary>
    private async Task<string?> ApproveRestoredDllsAsync(DetectedGame game, IReadOnlyList<CustomDllInstall> installed, IReadOnlyList<CustomDllChoice> wanted)
    {
        var goingIn = wanted.Where(choice => choice.Install
                && installed.FirstOrDefault(i => i.Source.Equals(choice.Source, StringComparison.OrdinalIgnoreCase)) is var current
                && (current is null || !current.InstalledAs.Equals(choice.InstallAs, StringComparison.OrdinalIgnoreCase)))
            .Select(choice => choice.Source).ToList();
        if (goingIn.Count == 0) return null;
        var service = CustomDlls;
        var held = await Task.Run(() => service.HeldToInstall(game, goingIn));
        if (held.Count == 0) return null;
        if (!await ((IPanelHost)this).ConfirmRestoredProgramsAsync(game, held)) return T("Backup.RestoredDllPickDeclined");
        return service.ApproveRestored(game, held) ? null : T("Backup.RestoredDllsNotSaved");
    }

    private static string Line(string source, ComponentOperationResult result) => $"{source}: {UiLocalizationService.Present(result.Message)}";

    /// <summary>The ⚙'s Remove for one DLL; the result line.</summary>
    public async Task<string> RemoveCustomDllAsync(DetectedGame game, string source)
    {
        var lines = await ApplyCustomDllsAsync(game, [new CustomDllChoice(source, false, "")]);
        return lines.LastOrDefault() ?? "";
    }

    /// <summary>
    /// The update pass: a newer file in the folder goes into every game that has it (hidden games left out, running games next
    /// time, copies changed by hand left alone). Skipped while another operation runs; the next trigger runs it.
    /// </summary>
    internal async Task<CustomDllUpdateResult?> RunCustomDllUpdatePassAsync()
    {
        if (_managedComponents.CustomDlls is null) return null;
        var games = UnattendedLibraryGames.Where(g => CustomDlls.GetRecord(g) is not null).ToList();
        if (games.Count == 0) return new CustomDllUpdateResult(0, 0, 0, 0);
        using var op = _operations.TryBegin("custom-dll", cancellable: false);
        if (op is null)
        {
            // Sol r1 S8: another operation holds the gate; the pass runs once it is free (events meanwhile are one pass)
            _customDllPassPending = true;
            HookCustomDllRetry();
            return null;
        }
        _customDllPassPending = false;
        var result = await CustomDlls.UpdateAllAsync(games, op.Token);
        if (result.Updated + result.Dropped > 0)
        {
            foreach (var game in games) _session.Invalidate(game);
            if (SelectedGame is { } selected && games.Contains(selected)) await ReprobeGameAsync(selected);
            StatusText = TF("Cdll.Updated", result.Updated);
            CustomDllsChanged?.Invoke();
        }
        return result;
    }

    /// <summary>Once the game list is ready: one update pass, then one each time the folder changes (about 2 s after the last change).</summary>
    private async Task StartCustomDllUpdatesAsync()
    {
        await Initialization;
        if (_disposed || _managedComponents.CustomDlls is not { } service) return;
        await RunCustomDllUpdatePassAsync();
        try
        {
            var folder = service.EnsureFolder();
            if (!Directory.Exists(folder)) return;
            _customDllDebounce = new Timer(_ => Avalonia.Threading.Dispatcher.UIThread.Post(
                () => UiExceptionGuard.Forget(RunCustomDllUpdatePassAsync(), "custom-dll-update")), null, Timeout.Infinite, Timeout.Infinite);
            _customDllWatcher = new FileSystemWatcher(folder, "*.dll")
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            void Kick(object? s, FileSystemEventArgs e) => _customDllDebounce?.Change(2000, Timeout.Infinite);
            _customDllWatcher.Created += Kick;
            _customDllWatcher.Changed += Kick;
            _customDllWatcher.Renamed += Kick;
            _customDllWatcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            AppLog.Warn("custom-dll", "The custom DLL folder couldn't be watched", ex);
        }
    }
}
