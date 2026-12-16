// MainWindowViewModel.Tune.cs -- #347 (upstream 2.9.6.10 MainViewModel.Tune.cs + MainWindow.Tune.cs): Tune presets for the
// window and rhi-cli. The preset list (add / rename / move / hide / delete / edit, saved in tune-presets.json), each game's
// tuned record, the facts the planner needs, and running and undoing a plan. Every component goes in and comes out through
// its row's own steps (ConfirmComponentInstallAsync / InstallComponentAsync / RemoveComponentAsync in ComponentActions.cs),
// so every refusal, VAC notice and confirmation still applies; Tune never writes a component's files itself. DLSS files go
// through the DLSS section's Quick Apply / Restore; NVIDIA settings are the game's launch settings in the library file.
// The caller holds the operation gate (the Tune button's BeginOperation, rhi-cli's ControlChangeAsync).

using System.Globalization;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Cli;
using RHI.Desktop.Localization;
using RHI.Desktop.Tune;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.DisplayModes;
using RHI.Platform.Linux.Hdr;
using RHI.Platform.Linux.Persistence;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.ViewModels;

/// <summary>What a tune or untune did, and what it couldn't do (each line already in the UI language).</summary>
public sealed record TuneOutcome(IReadOnlyList<string> Done, IReadOnlyList<string> Failed)
{
    /// <summary>Steps the user declined in this run (their install's question answered no): skipped, said so, not failed.</summary>
    public IReadOnlyList<string> Skipped { get; init; } = [];
}

public partial class MainWindowViewModel
{
    private TunePresetStore? _tunePresets;
    private TunePresetFile? _tuneFile;
    private bool _tuneFileUnreadable;

    /// <summary>The presets and the tuned games (loaded from tune-presets.json the first time).</summary>
    public TunePresetStore TunePresets
    {
        get
        {
            if (_tunePresets is not null) return _tunePresets;
            _tuneFile = new TunePresetFile(Path.Combine(_settingsStore.ConfigRoot, "tune-presets.json"));
            _tunePresets = new TunePresetStore();
            _tunePresets.Load(_tuneFile.Load(out _tuneFileUnreadable));
            return _tunePresets;
        }
    }

    /// <summary>True when the Tune button shows on game pages (Settings › Launch &amp; presets › Tune presets, on by default).</summary>
    public bool TunePresetsOn => TunePresets.ShowOnGamePages;

    /// <summary>Raised after presets change or a game is tuned / untuned (UI thread).</summary>
    public event Action? TunePresetsChanged;

    // ── The Tune button beside the game's name (Classic+, Tabs, Spotlight) ──

    private bool _tuneHooked;
    private bool _tuneWorking;

    private void HookTuneButton()
    {
        if (_tuneHooked) return;
        _tuneHooked = true;
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(SelectedGame) or nameof(IsBusy)) NotifyTuneButton();
        };
    }

    private void NotifyTuneButton()
    {
        OnPropertyChanged(nameof(ShowTuneButton));
        OnPropertyChanged(nameof(SelectedGameTuned));
        OnPropertyChanged(nameof(TuneButtonText));
        OnPropertyChanged(nameof(TuneHeaderText)); // #334
        OnPropertyChanged(nameof(TuneButtonTip));
        OnPropertyChanged(nameof(CanTune));
    }

    /// <summary>The button shows while Tune presets are on, for a game that is tuned or when a preset is shown on game pages.</summary>
    public bool ShowTuneButton
    {
        get
        {
            HookTuneButton();
            return SelectedGame is { } game && TunePresetsOn && !IsNativeLinux(game) && (TunedStateFor(game) is not null || TunePresets.Visible.Count > 0);
        }
    }

    public bool SelectedGameTuned => SelectedGame is { } game && TunedStateFor(game) is not null;

    public bool CanTune => SelectedGame is not null && !IsBusy && !_tuneWorking;

    public string TuneButtonText => _tuneWorking ? T("Tune.Working") : SelectedGameTuned ? T("Tune.Tuned") : T("Tune.Tune");

    public string TuneButtonTip
    {
        get
        {
            if (SelectedGame is not { } game) return "";
            if (TunedStateFor(game) is { } st) return TF("Tune.TunedTip", st.PresetName);
            var visible = TunePresets.Visible;
            return visible.Count == 1 ? TF("Tune.TuneTipOne", visible[0].Name) : T("Tune.TuneTipMany");
        }
    }

    /// <summary>Plans with the button showing Working... (nothing changes).</summary>
    public async Task<TunePlan> PlanSelectedTuneAsync(DetectedGame game, TunePreset preset)
    {
        _tuneWorking = true;
        NotifyTuneButton();
        try { return await PlanTuneAsync(game, preset); }
        finally { _tuneWorking = false; NotifyTuneButton(); }
    }

    /// <summary>The button's Tune once the preview was accepted: behind the operation gate; null when another operation runs.</summary>
    public async Task<TuneOutcome?> TuneWithGateAsync(DetectedGame game, TunePreset preset, TunePlan plan)
    {
        using var op = BeginOperation("tune");
        if (op is null) return null;
        _tuneWorking = true;
        NotifyTuneButton();
        try { return await RunTunePlanAsync(game, preset, plan, settled: false, op.Token); }
        finally { _tuneWorking = false; NotifyTuneButton(); }
    }

    /// <summary>The Tuned button's Untune once confirmed: behind the operation gate; null when another operation runs.</summary>
    public async Task<TuneOutcome?> UntuneWithGateAsync(DetectedGame game)
    {
        if (Updates.UpdateAll.IsRunning(game)) return new TuneOutcome([], [T("Tune.GameRunning")]);
        using var op = BeginOperation("tune");
        if (op is null) return null;
        _tuneWorking = true;
        NotifyTuneButton();
        try { return await RunUntuneAsync(game, op.Token); }
        finally { _tuneWorking = false; NotifyTuneButton(); }
    }

    /// <summary>
    /// Saves tune-presets.json under its hold (Sol r2 S14): this window's presets, the tuned games as they are on disk (another
    /// window's included), and of those only <paramref name="gameKeys"/> as this window has them. The refusal (nothing on
    /// disk changed) or null. This window then sees the games as saved.
    /// </summary>
    private string? SaveTune(params string[] gameKeys) => SaveTuneCore(notify: true, gameKeys);

    private string? SaveTuneCore(bool notify, string[] gameKeys)
    {
        var store = TunePresets;
        if (_tuneFileUnreadable) return T("Tune.FileUnreadable");
        try
        {
            using var hold = _tuneFile!.TryHold();
            if (hold is null) return T("Tune.LedgerBusy"); // another window has it: never wait on this thread (Sol r3 S18)
            var disk = _tuneFile.Load(out var unreadable);
            if (unreadable)
            {
                _tuneFileUnreadable = true;
                return T("Tune.FileUnreadable");
            }
            var data = store.Snapshot();
            var mine = data.Games;
            data.Games = new(disk?.Games ?? [], StringComparer.OrdinalIgnoreCase);
            foreach (var key in gameKeys)
            {
                if (mine.TryGetValue(key, out var st)) data.Games[key] = st;
                else data.Games.Remove(key);
            }
            _tuneFile.Save(data);
            store.ReplaceGames(data.Games);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("tune", "tune-presets.json couldn't be saved", ex);
            return T("Tune.SaveFailed");
        }
        if (notify)
        {
            TunePresetsChanged?.Invoke();
            NotifyTuneButton();
        }
        return null;
    }

    /// <summary>
    /// The hold a Tune or Untune keeps on tune-presets.json for its whole run, with the ledger read again under it (another
    /// window may have changed it), or why it can't be had (another window kept it too long, or the file can't be read).
    /// Waits without blocking a thread, and stops when <paramref name="token"/> is cancelled (Sol r3 S18).
    /// </summary>
    private async Task<(IDisposable? Hold, string? Refused)> BeginTuneLedgerAsync(CancellationToken token)
    {
        _ = TunePresets;
        if (_tuneFileUnreadable) return (null, T("Tune.FileUnreadable"));
        IDisposable hold;
        try { hold = await _tuneFile!.HoldAsync(token); }
        catch (IOException ex)
        {
            AppLog.Warn("tune", "tune-presets.json is held by another RHI window", ex);
            return (null, T("Tune.LedgerBusy"));
        }
        var disk = _tuneFile.Load(out var unreadable);
        if (unreadable)
        {
            _tuneFileUnreadable = true;
            hold.Dispose();
            return (null, T("Tune.FileUnreadable"));
        }
        if (disk is not null) TunePresets.ReplaceGames(disk.Games);
        return (hold, null);
    }

    /// <summary>A change to the store that is put back when it can't be saved. Null, or the refusal.</summary>
    private string? ChangeTune(Func<TunePresetStore, bool> change)
    {
        var store = TunePresets;
        var before = store.Snapshot();
        if (!change(store)) return null;
        if (SaveTune() is { } refused)
        {
            store.Load(before);
            return refused;
        }
        return null;
    }

    public string? SetTunePresetsEnabled(bool on) => ChangeTune(s => s.SetShowOnGamePages(on));

    /// <summary>Adds a preset; its id, or null (with the reason in <paramref name="problem"/>).</summary>
    public string? AddTunePreset(string name, string? copyFrom, out string? problem)
    {
        string? id = null;
        problem = TunePresets.ValidateName(name, null)
                  ?? (TunePresets.Presets.Count >= TunePresetStore.MaxPresets ? TF("Tune.TooMany", TunePresetStore.MaxPresets) : null);
        if (problem is not null) return null;
        problem = ChangeTune(s => (id = s.Add(name, copyFrom)) is not null);
        if (problem is not null) id = null;
        else AppLog.Current?.Write("tune", $"Added preset '{name}' ({id})");
        return id;
    }

    public string? RenameTunePreset(string id, string name)
        => TunePresets.ValidateName(name, id) ?? ChangeTune(s => s.Rename(id, name));

    public string? MoveTunePreset(string id, int delta) => ChangeTune(s => s.Move(id, delta));

    public string? SetTunePresetHidden(string id, bool hidden) => ChangeTune(s => s.SetHidden(id, hidden));

    public string? DeleteTunePreset(string id) => ChangeTune(s => s.Delete(id));

    public string? UpdateTunePreset(TunePreset preset) => ChangeTune(s => s.Update(preset));

    public string? ResetBuiltInTunePreset() => ChangeTune(s => s.ResetBuiltIn());

    public TunedGameState? TunedStateFor(DetectedGame game) => TunePresets.GameState(LinuxGameLibraryStore.GameKey(game));

    /// <summary>A scan found the game under an older key: its tuned record follows (saved with the library).</summary>
    private void AdoptTuneKeys(DetectedGame game)
    {
        var key = LinuxGameLibraryStore.GameKey(game);
        var moved = false;
        var olds = _libraryState.OlderKeysFor(game, TunePresets.Games.Keys).ToList();
        foreach (var old in olds) moved |= TunePresets.MoveGame(old, key);
        if (moved && SaveTune([.. olds, key]) is { } refused) AppLog.Current?.Write("tune", refused);
    }

    // ── Facts ─────────────────────────────────────────────────────────────

    /// <summary>The ids whose rows the plan reads (components, then the Extras rhi-cli knows).</summary>
    private static IEnumerable<string> TuneComponentIdsToRead()
    {
        foreach (var id in new[] { TuneComponentIds.ReShade, TuneComponentIds.RenoDx, TuneComponentIds.Luma, TuneComponentIds.ReLimiter,
                                    TuneComponentIds.DisplayCommander, TuneComponentIds.DofFix, TuneComponentIds.OptiScaler })
            yield return id;
        foreach (var target in ControlTargets.All.Where(t => t.Kind == ControlTargets.Kind.Extra && t.Managed is not null))
            yield return TuneComponentIds.ExtraPrefix + target.AppId;
    }

    /// <summary>Why Tune can't work in the game now (the plan's blocker), or null.</summary>
    private async Task<string?> TuneBlockerAsync(DetectedGame game)
    {
        _ = TunePresets;
        if (_tuneFileUnreadable) return T("Tune.FileUnreadable"); // Sol r1 S1: nothing starts without a ledger to write
        if (IsNativeLinux(game)) return T("Tune.NativeLinux");
        if (!game.HasConfirmedPatchTarget || string.IsNullOrWhiteSpace(game.InstallPath) || !await Task.Run(() => Directory.Exists(game.InstallPath)))
            return T("Tune.NoFolder");
        if (Updates.UpdateAll.IsRunning(game)) return T("Tune.GameRunning");
        return null;
    }

    /// <summary>What the planner needs about <paramref name="game"/> (analysed again first; nothing changes).</summary>
    internal async Task<TuneGameFacts> BuildTuneFactsAsync(DetectedGame game, TunePreset preset, CancellationToken token)
    {
        if (await TuneBlockerAsync(game) is { } blocker) return new TuneGameFacts { GameName = game.DisplayName(), Blocker = blocker };
        _session.Invalidate(game);
        var analysis = await _session.AnalyzeDetachedAsync(game, token);
        var components = new Dictionary<string, TuneComponentFacts>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in TuneComponentIdsToRead())
        {
            if (TuneComponentIds.Kind(id) is not { } kind) continue;
            var (installed, _, _, _, row) = ControlState(game, analysis, kind);
            if (row is null && kind is not (ManagedComponentKind.UltimateAsiLoader or ManagedComponentKind.Hsf) && !installed) continue; // not offered
            components[id] = new TuneComponentFacts(installed, installed ? null : ControlBlocked(game, kind, row));
        }

        var options = new Dictionary<string, (string?, string?)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (extra, wanted) in preset.Extras)
            options[extra] = string.IsNullOrWhiteSpace(wanted) ? (null, null)
                : TuneExtraNames(game, extra) is { } names
                    ? names.FirstOrDefault(n => n.Equals(wanted.Trim(), StringComparison.OrdinalIgnoreCase)) is { } name ? (name, null) : (null, TF("Tune.NameNotOffered", wanted))
                    : (null, T("Tune.ExtraNoOption"));

        var nrInstalled = ControlInstalledNr(game, analysis)?.Method?.Key;
        var nrBlocked = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in ControlTargets.NrMethods)
            if (ControlBlocked(game, m.Managed, analysis.Components.FirstOrDefault(c => c.Kind == m.Managed)) is { } why) nrBlocked[m.Key] = why;

        await ControlEnsureDlssManifestAsync(token);
        var candidate = await Task.Run(() => _dlssDefaults.Inspect(game, analysis.Files, token), token);
        var detection = candidate.Detection;
        var dlls = await Task.Run(() => new Dictionary<string, TuneDllFacts>(StringComparer.OrdinalIgnoreCase)
        {
            [TuneDllSlots.Sr] = new(candidate.Eligible && detection.DlssPaths.Count > 0, ComponentHistory.DllVersion(detection.DlssPaths), TuneDllVersions(TuneDllSlots.Sr)),
            [TuneDllSlots.Rr] = new(candidate.Eligible && detection.DlssdPaths.Count > 0, ComponentHistory.DllVersion(detection.DlssdPaths), TuneDllVersions(TuneDllSlots.Rr)),
            [TuneDllSlots.Fg] = new(candidate.Eligible && detection.DlssgPaths.Count > 0, ComponentHistory.DllVersion(detection.DlssgPaths), TuneDllVersions(TuneDllSlots.Fg)),
            [TuneDllSlots.Sl] = new(candidate.Eligible && detection.StreamlineFolders.Count > 0, ComponentHistory.StreamlineVersion(detection.StreamlineFolders), TuneDllVersions(TuneDllSlots.Sl)),
        }, token);

        var host = Runtime.NvidiaHost;
        var nvidia = NvidiaLaunchSettings.Plan(game, null, host, LinuxDlssDefaultsService.Families(detection));
        var key = LinuxGameLibraryStore.GameKey(game);
        var now = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in TuneItems.All) now[item.Key] = item.Read(_libraryState, key);
        return new TuneGameFacts
        {
            GameName = game.DisplayName(),
            Components = components,
            ExtrasOption = options,
            OsNames = _managedComponents.OptiScalerProxyNamesFor(game),
            NrInstalled = nrInstalled,
            NrBlocked = nrBlocked,
            Dlls = dlls,
            DllBlocker = candidate.Eligible ? null : UiLocalizationService.Present(candidate.Reason),
            NvidiaWhyNot = nvidia.Shown ? null : T("Tune.NvidiaNotOffered"),
            FrameGenerationOffered = nvidia.FrameGenerationOffered,
            FrameGenerationPresetOffered = nvidia.FrameGenerationPresetOffered,
            FpsLimitOffered = RHI.Platform.Linux.Hdr.FrameRateLimit.Plan(game, null).Shown,
            TextureFilteringOffered = TextureFiltering.Applies(game),
            OverrideOn = TuneItems.ReadOverride(_libraryState, key) == "1",
            NvidiaNow = now,
        };
    }

    /// <summary>What a preset would do in the game (nothing changes).</summary>
    public async Task<TunePlan> PlanTuneAsync(DetectedGame game, TunePreset preset, CancellationToken token = default)
    {
        var plan = TunePlanner.Build(preset, await BuildTuneFactsAsync(game, preset, token));
        AppLog.Current?.Write("tune", $"Plan '{game.Name}' with '{preset.Name}': " + string.Join("; ", plan.Steps.Select(s => $"{s.Kind} {s.Id} {(s.Runs ? "run " + s.Detail : "skip")}")));
        return plan;
    }

    /// <summary>The versions the preset editor offers for a DLL slot (the DLSS list as last fetched; empty offline).</summary>
    internal IReadOnlyList<string> TuneDllVersions(string slot)
        => TuneDllSlots.DlssKind(slot) is { } kind ? _dlss.Versions(kind) : ControlStreamlineVersions;

    // ── Extras' DLL names ─────────────────────────────────────────────────

    /// <summary>The names an Extra can go in as in <paramref name="game"/>, or null when it takes no name on Linux.</summary>
    internal IReadOnlyList<string>? TuneExtraNames(DetectedGame? game, string extraId) => extraId switch
    {
        "AsiLoader" => game is null ? UltimateAsiLoaderDeploymentService.Win64Names : UltimateAsiLoaderDeploymentService.SupportedNamesFor(game),
        "RtxEncore" => RtxEncoreNames.All,
        "DlssEnabler" => StandaloneDlssEnablerDeploymentService.ProxyNames,
        "UniversalMfg" => Rtx40MfgStandaloneDeploymentService.SelectableProxyNames,
        "Dlssg2030" => Dlssg2030UnlockDeploymentService.ProxyNames,
        _ => null,
    };

    /// <summary>An Extra's saved DLL name for the game ("" = its default), for putting it back on Untune.</summary>
    private string TuneExtraName(DetectedGame game, string extraId) => extraId switch
    {
        "RtxEncore" => _managedComponents.ReShadeDllNames.GetRtxEncore(game) ?? "",
        "DlssEnabler" => _managedComponents.GetStandaloneDlssEnablerPreferences(game).ProxyName,
        "UniversalMfg" => _managedComponents.GetRtx40MfgPreferences(game).ProxyName,
        "Dlssg2030" => _managedComponents.GetDlssg2030Preferences(game).ProxyName,
        _ => "",
    };

    /// <summary>Saves an Extra's DLL name for the game through its row's own setter; null or the problem.</summary>
    private string? SetTuneExtraName(DetectedGame game, string extraId, string name)
    {
        var result = extraId switch
        {
            "RtxEncore" => _managedComponents.SetRtxEncoreName(game, name.Length == 0 ? RtxEncoreDeploymentService.DefaultName : name),
            "DlssEnabler" => _managedComponents.SetStandaloneDlssEnablerPreferences(game, name),
            "UniversalMfg" => _managedComponents.SetRtx40MfgPreferences(game, name),
            "Dlssg2030" => _managedComponents.SetDlssg2030Preferences(game, _managedComponents.GetDlssg2030Preferences(game).GpuGeneration, name),
            _ => ComponentOperationResult.Ok(""),
        };
        return result.Success ? null : UiLocalizationService.Present(result.Message);
    }

}
