// MainWindowViewModel.TuneRun.cs -- #347, w15/tune round 1 (Sol r1 S1–S5, review R1–R3): running a Tune plan and undoing it
// through a durable per-step ledger (TunedGameState.Entries in tune-presets.json). Each step is on disk before it runs and
// marked done once it lands; a file Tune changes is recorded by its exact path, with its own pre-Tune copy (in RHI's data
// folder, tune-backups) and the hash Tune wrote; a component by its ledger record's install identity. Untune works through
// the entries newest first, drops each one it settles and keeps the ones it couldn't, so a second Untune finishes them.
// Components go in and out through their rows' own steps (ComponentActions.cs); Tune never writes a component's files.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Cli;
using RHI.Desktop.Localization;
using RHI.Desktop.Tune;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    private string TuneBackupRoot => Path.Combine(_settingsStore.DataRoot, "tune-backups");

    /// <summary>Where <paramref name="file"/>'s pre-Tune copy is: its relative path under <see cref="TuneBackupRoot"/>, or an older absolute one.</summary>
    private string PreCopyOf(TuneFile file)
        => file.PreCopy.Length == 0 || Path.IsPathRooted(file.PreCopy) ? file.PreCopy : Path.Combine(TuneBackupRoot, file.PreCopy);

    private static string KeyFolder(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();

    /// <summary>Why the ledger can't be kept now (tune-presets.json unreadable or unwritable), or null. Asked before any change.</summary>
    private string? TuneLedgerRefusal() => SaveTune();

    /// <summary>Puts the game's ledger on disk now (a game with no entries isn't tuned). False when it couldn't be saved.</summary>
    private bool SaveLedger(string key, TunedGameState st)
    {
        if (st.Entries.Count == 0) TunePresets.ClearGame(key);
        else TunePresets.SetGameState(key, st);
        return SaveTune(key) is null;
    }

    /// <summary>The components whose ledger record carries <paramref name="installId"/>: what that Tune step installed (none without an id).</summary>
    private List<ManagedComponentKind> TuneRecordsCarrying(DetectedGame game, string? installId)
        => installId is not { Length: > 0 } ? []
            : _deploymentRecords.FindAll(game).Where(r => string.Equals(r.InstallId, installId, StringComparison.Ordinal)).Select(r => r.Component).Distinct().ToList();

    /// <summary>One ledger transaction at a time in this process (a Tune, an Untune, the start's clean-up); the file's hold keeps other windows out.</summary>
    private readonly SemaphoreSlim _tuneLedgerRun = new(1, 1);

    /// <summary>Runs <paramref name="run"/> as one ledger transaction: this process's turn, then the file's hold, the ledger read again under it.</summary>
    private async Task<TuneOutcome> InTuneLedgerAsync(Func<Task<TuneOutcome>> run, CancellationToken token)
    {
        try { await _tuneLedgerRun.WaitAsync(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return new TuneOutcome([], [OperationCancelledText()]); }
        try
        {
            (IDisposable? Hold, string? Refused) ledger;
            try { ledger = await BeginTuneLedgerAsync(token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return new TuneOutcome([], [OperationCancelledText()]); }
            if (ledger.Refused is not null) return new TuneOutcome([], [ledger.Refused]);
            using (ledger.Hold) return await run();
        }
        finally { _tuneLedgerRun.Release(); }
    }

    private sealed class TuneStop : Exception;

    /// <summary>
    /// Test seam: called at the points a crash test stops RHI ("dll-backup" after each pre-Tune copy, "dll-swapped" after
    /// the swap and before it is marked done, "installed" after an install and before it is marked done).
    /// </summary>
    internal Action<string>? TuneCheckpointForTesting { get; set; }

    /// <summary>Test seam: the start's clean-up of pre-Tune copies no ledger entry needs (Sol r2 S15).</summary>
    internal Task<bool> TuneBackupsCleanedForTesting { get; private set; } = Task.FromResult(true);

    /// <summary>Test seam: the start's clean-up of pre-Tune copies, run again (as the next start would).</summary>
    internal Task<bool> CleanTuneBackupsForTestingAsync() => CleanTuneBackupsAsync();

    // ── Tune ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Runs a plan, keeping the ledger on disk step by step. Every install's questions are asked first, as its row asks
    /// them, with nothing held (Sol r3 S18: a window waiting on its user never keeps another window's Tune waiting);
    /// <paramref name="settled"/>: they were answered beforehand (rhi-cli: <see cref="TuneConfirmationsAsync"/>). Then the
    /// ledger is held, read again and the game checked again; a ledger that can't be read or written refuses before
    /// anything changes. The caller holds the operation gate.
    /// </summary>
    public async Task<TuneOutcome> RunTunePlanAsync(DetectedGame game, TunePreset preset, TunePlan plan, bool settled, CancellationToken token)
    {
        // Sol r4 S20: the answers cover what the questions were asked about (the plan's earlier steps included); under the
        // hold that is checked again, and if anything changed meanwhile (another window, the game) the hold is let go, the
        // game planned again and the questions asked again, before anything changes
        // Sol r5 S22: a step the user declined stays declined for the whole run, whatever is planned again
        var declined = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var attempt = 0; ; attempt++)
        {
            (Dictionary<string, TuneAnswer> Answers, string Covered) asked;
            try { asked = await TuneAnswersAsync(game, plan, settled, declined, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return new TuneOutcome([], [OperationCancelledText()]); }
            declined.UnionWith(asked.Answers.Where(a => !a.Value.Accepted).Select(a => a.Key));
            TuneCheckpointForTesting?.Invoke("questions-asked");
            var outcome = await InTuneLedgerAsync(async () =>
                await TuneQuestionsCoveredAsync(game, plan, token) == asked.Covered
                    ? await RunTunePlanHeldAsync(game, preset, plan, asked.Answers, token)
                    : TuneChangedMeanwhile, token);
            if (!ReferenceEquals(outcome, TuneChangedMeanwhile)) return outcome;
            AppLog.Current?.Write("tune", $"Tune '{game.Name}': changed between its questions and the hold; planned and asked again");
            if (attempt >= 2) return new TuneOutcome([], [T("Tune.ChangedMeanwhile")]);
            plan = await PlanTuneAsync(game, preset, token);
            if (plan.Blocker is { } blocker) return new TuneOutcome([], [blocker]);
        }
    }

    /// <summary>The marker of a run that found its questions' conditions changed under the hold (nothing ran).</summary>
    private static readonly TuneOutcome TuneChangedMeanwhile = new([], []);

    /// <summary>An install's answer to its questions: go or not, and Control UE's choices.</summary>
    private sealed record TuneAnswer(bool Accepted, ControlUeInstallDialogModel? ControlUe);

    /// <summary>
    /// The questions of every install the plan would run, by step id (one installed now isn't asked), each asked against
    /// the game as the plan's earlier steps will leave it (Sol r4 S20: ReShade, then Universal MFG's ReShade warning).
    /// Covered: what they were asked about, for <see cref="TuneQuestionsCoveredAsync"/> to check again under the hold.
    /// </summary>
    private async Task<(Dictionary<string, TuneAnswer> Answers, string Covered)> TuneAnswersAsync(DetectedGame game, TunePlan plan, bool settled,
        IReadOnlySet<string> declined, CancellationToken token)
    {
        var covered = await TuneQuestionsCoveredAsync(game, plan, token);
        var answers = new Dictionary<string, TuneAnswer>(StringComparer.OrdinalIgnoreCase);
        await ForEachTuneInstallAsync(game, plan, token, async (step, kind, earlier, files, variant) =>
        {
            if (declined.Contains(step.Id))
            {
                answers[step.Id] = new TuneAnswer(false, null); // declined earlier in this run: not asked again
                return;
            }
            using (settled ? ControlPromptScope.Begin(force: true) : null)
            {
                var (accepted, controlUe) = await ConfirmComponentInstallAsync(game, kind, step.Label, files, variant, earlier);
                answers[step.Id] = new TuneAnswer(accepted, controlUe);
            }
        });
        return (answers, covered);
    }

    /// <summary>
    /// The plan's installs not in the game now, each with the components the plan's earlier installs put there first
    /// (ReShade under an add-on too), and the files and OptiScaler variant its questions are about.
    /// </summary>
    private async Task ForEachTuneInstallAsync(DetectedGame game, TunePlan plan, CancellationToken token,
        Func<TuneStep, ManagedComponentKind, IReadOnlyCollection<ManagedComponentKind>, IReadOnlyList<string>, OptiScalerVariant, Task> each)
    {
        var analysis = await _session.AnalyzeDetachedAsync(game, token);
        var files = ControlFiles(game, analysis);
        var variant = ControlOptiScalerVariant(game);
        var earlier = new List<ManagedComponentKind>();
        foreach (var step in plan.Running.Where(s => s.Kind == TuneStepKind.Install))
        {
            token.ThrowIfCancellationRequested();
            if (TuneNrMethods.StepKind(step) is not { } kind || ControlState(game, analysis, kind).Installed) continue;
            await each(step, kind, earlier.ToArray(), files, variant);
            earlier.Add(kind);
        }
    }

    /// <summary>
    /// What the plan's questions are about, as one string: each install's questions as they would be asked now (taken
    /// without a window, nothing changes), and the game's install records. Asked again under the hold, a different string
    /// means something changed since the user answered. A notice counts whether or not it was dismissed (Sol r5 S22: the
    /// user ticking "Don't show this again" on one of this run's questions is no change; only the game or another window).
    /// </summary>
    private async Task<string> TuneQuestionsCoveredAsync(DetectedGame game, TunePlan plan, CancellationToken token)
    {
        var lines = new List<string>();
        await ForEachTuneInstallAsync(game, plan, token, async (step, kind, earlier, files, variant) =>
        {
            using var probe = ControlPromptScope.Begin(force: true, includeDismissed: true);
            await ConfirmComponentInstallAsync(game, kind, step.Label, files, variant, earlier);
            lines.Add($"{step.Id}: {string.Join(" | ", probe.Asked)}");
        });
        lines.AddRange(_deploymentRecords.FindAll(game).Select(r => $"record {r.Component} {r.InstallId}").Order(StringComparer.Ordinal));
        return string.Join("\n", lines);
    }

    private async Task<TuneOutcome> RunTunePlanHeldAsync(DetectedGame game, TunePreset preset, TunePlan plan, Dictionary<string, TuneAnswer> answers,
        CancellationToken token)
    {
        var done = new List<string>();
        var failed = new List<string>();
        var skipped = new List<string>();
        if (TuneLedgerRefusal() is { } refused) return new TuneOutcome(done, [refused]);
        if (await TuneBlockerAsync(game) is { } blocked) return new TuneOutcome(done, [blocked]); // checked again under the hold
        var key = LinuxGameLibraryStore.GameKey(game);
        var st = TunedStateFor(game) ?? new TunedGameState { PresetId = preset.Id, PresetName = preset.Name, TunedUtc = DateTime.UtcNow };
        void Persist()
        {
            if (SaveLedger(key, st)) return;
            failed.Add(T("Tune.SaveFailed"));
            throw new TuneStop(); // nothing more runs without its record
        }
        try
        {
            foreach (var step in plan.Running.Where(s => s.Kind == TuneStepKind.Install))
            {
                token.ThrowIfCancellationRequested();
                try { await TuneInstallStepAsync(game, step, answers, st, Persist, done, failed, skipped, token); }
                catch (Exception ex) when (ex is not (OperationCanceledException or TuneStop))
                {
                    AppLog.Warn("tune", $"Tune: {step.Id} in '{game.Name}' failed", ex);
                    failed.Add(TF("Tune.StepFailed", step.Label));
                }
            }
            var overrides = new List<TuneStep>();
            foreach (var step in plan.Running.Where(s => s.Kind == TuneStepKind.Dll))
            {
                token.ThrowIfCancellationRequested();
                if (step.Target == TuneDll.DriverOverride) { overrides.Add(step); continue; }
                try { await TuneDllStepAsync(game, step, st, Persist, done, failed, token); }
                catch (Exception ex) when (ex is not (OperationCanceledException or TuneStop))
                {
                    AppLog.Warn("tune", $"Tune: {step.Id} in '{game.Name}' failed", ex);
                    failed.Add(TF("Tune.StepFailed", step.Label));
                }
            }
            var nvidia = plan.Running.Where(s => s.Kind == TuneStepKind.Nvidia).ToList();
            if (nvidia.Count > 0 || overrides.Count > 0) TuneNvidiaStep(game, key, nvidia, overrides, st, Persist, done, failed);
        }
        catch (TuneStop) { }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            failed.Add(OperationCancelledText());
        }
        finally
        {
            if (st.Entries.Count == 0 && TunePresets.ClearGame(key)) SaveTune(key);
            AppLog.Current?.Write("tune", $"Tuned '{game.Name}' with '{preset.Name}': {done.Count} changed, {failed.Count} failed, {st.Entries.Count} ledger entries");
            _session.Invalidate(game);
            if (ReferenceEquals(SelectedGame, game)) await ReprobeGameAsync(game);
        }
        StatusText = failed.Count == 0 ? TF("Tune.TunedStatus", game.DisplayName()) : TF("Tune.TunedProblems", game.DisplayName(), failed.Count);
        return new TuneOutcome(done, failed) { Skipped = skipped };
    }

    private async Task TuneInstallStepAsync(DetectedGame game, TuneStep step, Dictionary<string, TuneAnswer> answers, TunedGameState st, Action persist,
        List<string> done, List<string> failed, List<string> skipped, CancellationToken token)
    {
        StatusText = TF("Tune.Installing", game.DisplayName(), step.Label);
        if (TuneNrMethods.StepKind(step) is not { } kind) { failed.Add(step.SkipLineFor(T("Tune.NotOffered"))); return; }
        var analysis = await _session.AnalyzeDetachedAsync(game, token);
        if (ControlState(game, analysis, kind).Installed) return; // came with an earlier step (Luma's ReShade)
        // Asked before the ledger was held; one removed meanwhile wasn't asked, so it isn't installed now
        if (!answers.TryGetValue(step.Id, out var answer)) { failed.Add(TF("Tune.Cancelled", step.Label)); return; }
        if (!answer.Accepted) { skipped.Add(TF("Tune.Cancelled", step.Label)); return; } // the user said no: skipped, not failed (S22)
        var controlUe = answer.ControlUe;
        if (await TuneSetNameAsync(game, step, st, persist) is { } nameProblem) { failed.Add($"{step.Label}: {nameProblem}"); return; }
        var files = ControlFiles(game, analysis);
        var variant = ControlOptiScalerVariant(game);

        // Sol r2 S9: the identity every record this step creates will carry, on disk before anything is written
        var entry = new TuneEntry
        {
            Kind = TuneEntryKind.Component, Id = step.Id, State = TuneEntryState.Pending, StartedUtc = DateTime.UtcNow, Component = (int)kind,
            InstallId = Guid.NewGuid().ToString("N"), NrMethod = step.Id == TuneComponentIds.NeuralRendering ? step.Target : null,
        };
        st.Entries.Add(entry);
        persist();
        var asiName = kind == ManagedComponentKind.UltimateAsiLoader && step.Target.Length > 0 ? step.Target : null;
        var (result, followOn) = await InstallComponentWithFollowOnAsync(game, kind, files, variant, Dlss5FeederConsumer.RenoDxDlss5, null, controlUe, token, asiName,
            entry.InstallId);
        _session.Invalidate(game);
        TuneCheckpointForTesting?.Invoke("installed");
        ResolveComponentEntry(game, st, entry);
        persist();
        if (result.Success) done.Add(step.Detail.Length > 0 ? TF("Tune.InstalledWith", step.Label, step.Detail) : TF("Tune.Installed", step.Label));
        else failed.Add($"{step.Label}: {UiLocalizationService.Present(result.Message)}");
        if (followOn is { Success: false }) failed.Add($"{step.Label}: {UiLocalizationService.Present(followOn.Message)}"); // review R3
    }

    /// <summary>
    /// A component step as what it really created (Sol r2 S9, S11): each record carrying its identity becomes a Done entry
    /// of its own, what it brought before the component (Untune goes newest first, so the component goes before them); no
    /// such record means nothing landed, and the entry goes.
    /// </summary>
    private void ResolveComponentEntry(DetectedGame game, TunedGameState st, TuneEntry entry)
    {
        var at = st.Entries.IndexOf(entry);
        if (at < 0) return;
        st.Entries.RemoveAt(at);
        var kinds = TuneRecordsCarrying(game, entry.InstallId);
        var main = entry.Component is { } c ? (ManagedComponentKind)c : (ManagedComponentKind?)null;
        var resolved = kinds.Where(k => k != main).Select(k => new TuneEntry
        {
            Kind = TuneEntryKind.Component, Id = TuneComponentIds.IdOf(k) ?? k.ToString(), State = TuneEntryState.Done,
            StartedUtc = entry.StartedUtc, Component = (int)k, InstallId = entry.InstallId,
        }).ToList();
        if (main is { } m && kinds.Contains(m))
        {
            entry.State = TuneEntryState.Done;
            resolved.Add(entry);
        }
        st.Entries.InsertRange(at, resolved);
    }

    /// <summary>Saves the DLL name an install step asks for (OptiScaler's or an Extra's) as its own ledger entry, before and after.</summary>
    private Task<string?> TuneSetNameAsync(DetectedGame game, TuneStep step, TunedGameState st, Action persist)
    {
        if (step.Target.Length == 0) return Task.FromResult<string?>(null);
        string key;
        string before;
        Func<string?> set;
        if (step.Id == TuneComponentIds.OptiScaler)
        {
            key = TuneSettingKeys.OsDllName;
            before = _managedComponents.ReShadeDllNames.GetOptiScaler(game) ?? "";
            set = () => TryPersist(() => _managedComponents.ReShadeDllNames.SetOptiScaler(game, step.Target), "Ui.WhatGamePreferences", false, false);
        }
        else if (TuneComponentIds.IsExtra(step.Id) && TuneComponentIds.ExtraOf(step.Id) is var extra && extra != "AsiLoader") // the ASI Loader takes it at install
        {
            key = TuneSettingKeys.ExtraPrefix + extra;
            before = TuneExtraName(game, extra);
            set = () => SetTuneExtraName(game, extra, step.Target);
        }
        else return Task.FromResult<string?>(null);
        if (before.Equals(step.Target, StringComparison.OrdinalIgnoreCase)) return Task.FromResult<string?>(null);
        var entry = new TuneEntry
        {
            Kind = TuneEntryKind.Name, Id = key, State = TuneEntryState.Pending, StartedUtc = DateTime.UtcNow,
            Before = { ["value"] = before }, After = { ["value"] = step.Target },
        };
        st.Entries.Add(entry);
        persist();
        if (set() is { } problem)
        {
            st.Entries.Remove(entry);
            persist();
            return Task.FromResult<string?>(problem);
        }
        entry.State = TuneEntryState.Done;
        persist();
        return Task.FromResult<string?>(null);
    }

    /// <summary>The slot's files now (the DLSS section's targets) and their version.</summary>
    private async Task<(IReadOnlyList<string> Paths, string? Version)> TuneDllNowAsync(DetectedGame game, string slot, CancellationToken token)
    {
        var analysis = await _session.AnalyzeDetachedAsync(game, token);
        return await Task.Run(() =>
        {
            var d = _dlssDefaults.Inspect(game, analysis.Files, token).Detection;
            var paths = TuneDllSlots.Files(slot, d);
            return (paths, slot == TuneDllSlots.Sl ? ComponentHistory.StreamlineVersion(d.StreamlineFolders) : ComponentHistory.DllVersion(paths));
        }, token);
    }

    /// <summary>
    /// One slot through Quick Apply. First the ledger entry with every target's exact path, its hash and a copy of its bytes;
    /// then the swap; then the hash the swap left at each path (files it didn't change drop out).
    /// </summary>
    private async Task TuneDllStepAsync(DetectedGame game, TuneStep step, TunedGameState st, Action persist,
        List<string> done, List<string> failed, CancellationToken token)
    {
        StatusText = TF("Tune.Swapping", game.DisplayName(), step.Label, step.Target);
        var (paths, current) = await TuneDllNowAsync(game, step.Id, token);
        if (paths.Count == 0 || TunePlanner.SameVersion(current, step.Target)) return;
        var folder = Path.Combine(TuneBackupRoot, KeyFolder(LinuxGameLibraryStore.GameKey(game)));
        var entry = new TuneEntry { Kind = TuneEntryKind.Dll, Id = step.Id, State = TuneEntryState.Pending, StartedUtc = DateTime.UtcNow, Version = step.Target };
        void Forget()
        {
            st.Entries.Remove(entry);
            foreach (var file in entry.Files) FileCleanup.TryDelete(PreCopyOf(file));
        }
        // The pre-Tune copies: until the entry naming them is on disk, a failure or a cancel takes them away again (Sol r2 S15)
        try
        {
            Directory.CreateDirectory(folder);
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                var sha = await FileHash.Sha256HexAsync(path, token);
                var copy = Path.Combine(folder, $"{step.Id}-{Guid.NewGuid():N}.bin");
                entry.Files.Add(new TuneFile { Path = path, PreSha256 = sha, PreCopy = Path.GetRelativePath(TuneBackupRoot, copy), HadOriginal = File.Exists(path + OwnedFileSet.BackupExtension) });
                await AtomicFile.CopyAsync(path, copy, sha, CancellationToken.None, overwrite: false);
                TuneCheckpointForTesting?.Invoke("dll-backup");
            }
            token.ThrowIfCancellationRequested();
            st.Entries.Add(entry);
            persist();
        }
        catch
        {
            Forget();
            throw;
        }

        // Sol r2 S10: what the swap will write at each target (the staged payload's digest), on disk before it replaces one
        try
        {
            await TuneStagePayloadAsync(step, entry, token);
            persist();
        }
        catch (Exception ex) when (ex is not TuneStop)
        {
            Forget(); // nothing was swapped: the step and its copies go again
            persist();
            throw;
        }

        var analysis = await _session.AnalyzeDetachedAsync(game, token);
        var result = await _dlssDefaults.ApplyDefaultsAsync(game, TuneDllSlots.OneSlot(step.Id, step.Target), analysis.Files, token);
        _session.Invalidate(game);
        TuneCheckpointForTesting?.Invoke("dll-swapped");
        foreach (var file in entry.Files)
            file.WrittenSha256 = File.Exists(file.Path) ? await FileHash.Sha256HexAsync(file.Path, CancellationToken.None) : null;
        foreach (var unchanged in entry.Files.Where(f => FileHash.HexEquals(f.WrittenSha256, f.PreSha256)).ToList())
        {
            FileCleanup.TryDelete(PreCopyOf(unchanged));
            entry.Files.Remove(unchanged);
        }
        if (entry.Files.Count == 0) st.Entries.Remove(entry);
        else entry.State = TuneEntryState.Done;
        persist();
        if (result.FailedCount > 0) failed.Add($"{step.Label}: {UiLocalizationService.Present(result.FailedItems.First().Message)}");
        else if (entry.Files.Count > 0) done.Add($"{step.Label}: {step.Detail}");
        else if (result.Items.FirstOrDefault(i => i.Skipped || i.Deferred) is { } why) failed.Add($"{step.Label}: {UiLocalizationService.Present(why.Message)}");
    }

    /// <summary>
    /// Downloads (or finds cached) the payload the swap will deploy and puts its digest on each target the swap replaces
    /// with it. A target it has none for (a version no longer published, a Streamline file the package lacks) keeps none:
    /// a pending swap is only ever Tune's where the file holds exactly what was staged.
    /// </summary>
    private async Task TuneStagePayloadAsync(TuneStep step, TuneEntry entry, CancellationToken token)
    {
        if (step.Id == TuneDllSlots.Sl)
        {
            if (await _dlss.EnsureStreamlineCachedAsync(step.Target, token) is not { } folder) return;
            foreach (var file in entry.Files)
            {
                var staged = Path.Combine(folder, Path.GetFileName(file.Path));
                if (File.Exists(staged)) file.ExpectedSha256 = await FileHash.Sha256HexAsync(staged, token);
            }
            return;
        }
        if (TuneDllSlots.DlssKind(step.Id) is not { } kind) return;
        if (await _dlss.EnsureCachedVersionAsync(kind, step.Target, token) is not { } cached
            || !string.Equals(cached.Version, step.Target, StringComparison.OrdinalIgnoreCase)) return;
        var sha = await FileHash.Sha256HexAsync(cached.Path, token);
        foreach (var file in entry.Files) file.ExpectedSha256 = sha;
    }

    /// <summary>
    /// The NVIDIA settings and the Override as one entry: the values before and after go on disk, then the library file is
    /// saved. Only a save that landed is reported, or marks the game tuned (review R1).
    /// </summary>
    private void TuneNvidiaStep(DetectedGame game, string key, IReadOnlyList<TuneStep> steps, IReadOnlyList<TuneStep> overrides, TunedGameState st,
        Action persist, List<string> done, List<string> failed)
    {
        StatusText = TF("Tune.Installing", game.DisplayName(), TuneItems.GroupLabel(TuneItemGroup.Driver));
        var library = (ILibraryEditHost)this;
        var copy = library.WorkingLibraryCopy();
        var recorded = steps.SelectMany(s => TuneItems.Linked(s.Id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var entry = new TuneEntry { Kind = TuneEntryKind.Nvidia, Id = "nvidia", State = TuneEntryState.Pending, StartedUtc = DateTime.UtcNow };
        foreach (var k in recorded) entry.Before[k] = TuneItems.Get(k)!.Read(copy, key);
        var written = new List<TuneStep>();
        foreach (var item in TuneItems.All)
        {
            if (steps.FirstOrDefault(s => s.Id.Equals(item.Key, StringComparison.OrdinalIgnoreCase)) is not { } step) continue;
            if (item.Write(copy, key, step.Target) is { } bad) failed.Add($"{TuneItems.PlanLabel(item)}: {bad}");
            else written.Add(step);
        }
        if (overrides.Count > 0 && TuneItems.ReadOverride(copy, key) == "0")
        {
            entry.Before[TuneItemKeys.NvidiaOverride] = "0";
            TuneItems.WriteOverride(copy, key, true);
            entry.OverrideSlots = [.. overrides.Select(o => o.Id)];
        }
        TuneItems.Finish(copy, key);
        foreach (var k in entry.Before.Keys) entry.After[k] = k == TuneItemKeys.NvidiaOverride ? TuneItems.ReadOverride(copy, key) : TuneItems.Get(k)!.Read(copy, key);
        if (entry.Before.All(kv => kv.Value.Equals(entry.After.GetValueOrDefault(kv.Key), StringComparison.OrdinalIgnoreCase))) return;
        st.Entries.Add(entry);
        persist();
        if (library.SaveLibraryCopy(copy) is { } refused)
        {
            st.Entries.Remove(entry);
            persist();
            failed.Add(refused);
            return;
        }
        library.AdoptLibraryCopy(copy);
        entry.State = TuneEntryState.Done;
        persist();
        TuneLaunchSettingsChanged(game);
        done.AddRange(written.Select(s => $"{s.Label}: {s.Detail}"));
        done.AddRange(entry.OverrideSlots.Select(slot => TF("Tune.OverrideOnFor", TuneDllSlots.Label(slot))));
    }

    /// <summary>The game's pages follow its launch settings (NVIDIA settings, FPS limit, Texture Filtering).</summary>
    private void TuneLaunchSettingsChanged(DetectedGame game)
    {
        Runtime.LoadHdrProfile(game);
        Runtime.RaiseHdrPlanChanged();
        DriverDisplays.RaiseChanged();
        if (ReferenceEquals(SelectedGame, game)) FrameRateLimit.Load();
    }

    /// <summary>
    /// rhi-cli: the questions the plan's installs would ask, settled before anything changes (upstream's
    /// CheckControlInstallConfirmationAsync). Without force, the first one asked is the reply; nothing has changed then.
    /// </summary>
    internal async Task<RHI.CliProtocol.ControlReply?> TuneConfirmationsAsync(DetectedGame game, TunePlan plan, bool force, CancellationToken token)
    {
        if (force) return null;
        RHI.CliProtocol.ControlReply? reply = null;
        await ForEachTuneInstallAsync(game, plan, token, async (step, kind, earlier, files, variant) =>
        {
            if (reply is not null) return;
            using var prompts = ControlPromptScope.Begin(force: false);
            var (accepted, _) = await ConfirmComponentInstallAsync(game, kind, step.Label, files, variant, earlier);
            if (!accepted && prompts.Asked.Count > 0)
                reply = ControlErrors.NeedsConfirmation("install-warning", string.Join(" ", prompts.Asked.Select(En)));
        });
        return reply;
    }

    // ── Untune ────────────────────────────────────────────────────────────

    private enum UndoOutcome { PutBack, Kept, Failed }

    /// <summary>One entry's undo: how it ended, what went back (Done) and what stayed or failed (Left). An entry can have both.</summary>
    private readonly record struct Undone(UndoOutcome Outcome, List<string> Done, List<string> Left)
    {
        public static Undone Back(params string[] done) => new(UndoOutcome.PutBack, [.. done], []);
        public static Undone Kept(params string[] left) => new(UndoOutcome.Kept, [], [.. left]);
        public static Undone Fail(params string[] left) => new(UndoOutcome.Failed, [], [.. left]);
    }

    /// <summary>
    /// Works through the ledger newest first. An entry put back, or one whose files or values the user changed since (kept
    /// on purpose, and said so), leaves the ledger; one that couldn't be put back stays (Failed, with why) and the game stays
    /// tuned, so a second Untune finishes it. The caller holds the operation gate.
    /// </summary>
    public Task<TuneOutcome> RunUntuneAsync(DetectedGame game, CancellationToken token)
        => InTuneLedgerAsync(() => RunUntuneHeldAsync(game, token), token);

    private async Task<TuneOutcome> RunUntuneHeldAsync(DetectedGame game, CancellationToken token)
    {
        var done = new List<string>();
        var left = new List<string>();
        if (TunedStateFor(game) is not { } st) return new TuneOutcome(done, left);
        if (TuneLedgerRefusal() is { } refused) return new TuneOutcome(done, [refused]);
        var key = LinuxGameLibraryStore.GameKey(game);
        // A component step RHI stopped in: what it really created, one entry each, saved first so a retry has them (Sol r2 S11)
        foreach (var pending in st.Entries.Where(e => e is { Kind: TuneEntryKind.Component, State: TuneEntryState.Pending }).ToList())
            ResolveComponentEntry(game, st, pending);
        if (!SaveLedger(key, st)) return new TuneOutcome(done, [T("Tune.SaveFailed")]);
        try
        {
            foreach (var entry in Enumerable.Reverse(st.Entries.ToList()))
            {
                token.ThrowIfCancellationRequested();
                Undone result;
                try { result = await UndoEntryAsync(game, key, entry, token); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    AppLog.Warn("tune", $"Untune: {entry.Kind} {entry.Id} in '{game.Name}' failed", ex);
                    result = Undone.Fail(TF("Tune.StepFailed", UndoLabel(entry)));
                }
                done.AddRange(result.Done);
                left.AddRange(result.Left);
                // The install phase stays as it was; only the last Untune's result goes with it (Sol r2 S11)
                if (result.Outcome == UndoOutcome.Failed) entry.Problem = string.Join(" ", result.Left);
                else st.Entries.Remove(entry);
                if (!SaveLedger(key, st)) { left.Add(T("Tune.SaveFailed")); break; }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            left.Add(OperationCancelledText());
        }
        finally
        {
            _session.Invalidate(game);
            if (ReferenceEquals(SelectedGame, game)) await ReprobeGameAsync(game);
        }
        var stillTuned = TunedStateFor(game) is not null;
        AppLog.Current?.Write("tune", $"Untune '{game.Name}' ({st.PresetName}): {done.Count} put back, {left.Count} left, {(stillTuned ? "still tuned" : "untuned")}");
        StatusText = !stillTuned && left.Count == 0 ? TF("Tune.UntunedStatus", game.DisplayName()) : TF("Tune.UntunedLeft", game.DisplayName());
        return new TuneOutcome(done, left);
    }

    /// <summary>
    /// The game's ledger as Untune will work through it (for its confirmation and rhi-cli's --dry-run): a component step RHI
    /// stopped in shows as what it really created, nothing when it never landed. Nothing is saved.
    /// </summary>
    internal TunedGameState? UntunePreviewFor(DetectedGame game)
    {
        if (TunedStateFor(game) is not { } st) return null;
        foreach (var pending in st.Entries.Where(e => e is { Kind: TuneEntryKind.Component, State: TuneEntryState.Pending }).ToList())
            ResolveComponentEntry(game, st, pending);
        return st;
    }

    private static string UndoLabel(TuneEntry e) => e.Kind switch
    {
        TuneEntryKind.Component => TuneComponentIds.Label(e.Id),
        TuneEntryKind.Dll => TuneDllSlots.Label(e.Id),
        TuneEntryKind.Nvidia => Language.L("Driver settings"),
        _ => T("Tune.NamesBack"),
    };

    private Task<Undone> UndoEntryAsync(DetectedGame game, string key, TuneEntry entry, CancellationToken token) => entry.Kind switch
    {
        TuneEntryKind.Component => UndoComponentAsync(game, entry, token),
        TuneEntryKind.Dll => UndoDllAsync(game, entry, token),
        TuneEntryKind.Nvidia => Task.FromResult(UndoNvidia(game, key, entry)),
        _ => Task.FromResult(UndoName(game, entry)),
    };

    /// <summary>
    /// Removes what the step installed: only records carrying its identity (Sol r2 S9, S12, S13). One removed and installed
    /// again since, by the user or anything else, has a new identity and stays; an entry without one removes nothing.
    /// </summary>
    private async Task<Undone> UndoComponentAsync(DetectedGame game, TuneEntry entry, CancellationToken token)
    {
        var label = TuneComponentIds.Label(entry.Id);
        if (entry.InstallId is not { Length: > 0 } id) return Undone.Kept(TF("Tune.NotTunesKept", label));
        var carrying = TuneRecordsCarrying(game, id);
        List<ManagedComponentKind> remove;
        if (entry.Id == TuneComponentIds.NeuralRendering)
        {
            var analysis = await _session.AnalyzeDetachedAsync(game, token);
            if (ControlInstalledNr(game, analysis) is not { } nr) return Undone.Back(); // removed by hand
            if (!string.Equals(nr.Method?.Key, entry.NrMethod, StringComparison.OrdinalIgnoreCase))
                return Undone.Kept(TF("Tune.NrKept", nr.Method?.Label ?? nr.Name));
            // The method and its companions only while they are the records Tune's step created
            if (!carrying.Contains(nr.Method?.Managed ?? nr.Remove[0])) return Undone.Kept(TF("Tune.ReinstalledKept", label));
            remove = [.. nr.Remove.Where(carrying.Contains)];
        }
        else
        {
            var kind = entry.Component is { } k ? (ManagedComponentKind)k : TuneComponentIds.Kind(entry.Id) ?? ManagedComponentKind.Unknown;
            if (_deploymentRecords.Find(game, kind) is null) return Undone.Back(); // removed by hand
            if (!carrying.Contains(kind)) return Undone.Kept(TF("Tune.ReinstalledKept", label));
            remove = [kind];
        }
        if (remove[0] == ManagedComponentKind.ReShade && game.EffectiveGraphicsApi == GraphicsApi.Vulkan)
            return Undone.Kept(T("Tune.VulkanReShadeKept"));
        foreach (var kind in remove)
        {
            if (kind != remove[0] && _deploymentRecords.Find(game, kind) is null) continue; // went with the one before
            var result = await RemoveComponentAsync(game, kind, token);
            _session.Invalidate(game);
            if (!result.Success) return Undone.Fail($"{label}: {UiLocalizationService.Present(result.Message)}");
        }
        return Undone.Back(TF("Tune.Removed", label));
    }

    /// <summary>
    /// Each recorded file goes back to its own pre-Tune bytes, from its own copy, only while it still holds what Tune wrote:
    /// the hash its swap left, or, for a step RHI stopped in, the staged payload's digest saved before the swap (Sol r2
    /// S10). A .original from before Tune stays; one the swap made goes. A file changed since is left, by its path.
    /// </summary>
    private async Task<Undone> UndoDllAsync(DetectedGame game, TuneEntry entry, CancellationToken token)
    {
        var label = TuneDllSlots.Label(entry.Id);
        if (Updates.UpdateAll.IsRunning(game)) return Undone.Fail($"{label}: {T("Tune.GameRunning")}");
        var kept = new List<string>();
        var failedFiles = new List<TuneFile>();
        var putBack = 0;
        foreach (var file in entry.Files.ToList())
        {
            token.ThrowIfCancellationRequested();
            var shown = Path.GetRelativePath(game.InstallPath ?? "/", file.Path);
            var original = file.Path + OwnedFileSet.BackupExtension;
            try
            {
                if (!File.Exists(file.Path)) { kept.Add(TF("Tune.DllGone", $"{label} ({shown})")); FileCleanup.TryDelete(PreCopyOf(file)); continue; }
                var now = await FileHash.Sha256HexAsync(file.Path, token);
                var swapMadeOriginal = !file.HadOriginal && File.Exists(original)
                    && FileHash.HexEquals(await FileHash.Sha256HexAsync(original, token), file.PreSha256);
                var ours = (file.WrittenSha256 ?? file.ExpectedSha256) is { } tunes && FileHash.HexEquals(now, tunes);
                if (FileHash.HexEquals(now, file.PreSha256)) { }
                else if (ours)
                {
                    if (!File.Exists(PreCopyOf(file)) || !FileHash.HexEquals(await FileHash.Sha256HexAsync(PreCopyOf(file), token), file.PreSha256))
                    {
                        failedFiles.Add(file);
                        continue;
                    }
                    await AtomicFile.CopyAsync(PreCopyOf(file), file.Path, file.PreSha256, CancellationToken.None, overwrite: true);
                }
                else
                {
                    kept.Add(TF("Tune.DllChangedSince", $"{label} ({shown})", ComponentHistory.DllVersion([file.Path]) ?? "?"));
                    FileCleanup.TryDelete(PreCopyOf(file));
                    entry.Files.Remove(file);
                    continue;
                }
                if (swapMadeOriginal) AtomicFile.Delete(original);
                FileCleanup.TryDelete(PreCopyOf(file));
                entry.Files.Remove(file);
                putBack++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("tune", $"Untune: {shown} couldn't be put back", ex);
                failedFiles.Add(file);
            }
        }
        _session.Invalidate(game);
        List<string> back = putBack > 0 ? [TF("Tune.PutBack", label)] : [];
        if (failedFiles.Count > 0)
            return new Undone(UndoOutcome.Failed, back, [.. kept, .. failedFiles.Select(f => TF("Tune.StepFailed", $"{label} ({Path.GetRelativePath(game.InstallPath ?? "/", f.Path)})"))]);
        return new Undone(kept.Count > 0 ? UndoOutcome.Kept : UndoOutcome.PutBack, back, kept);
    }

    /// <summary>The values before go back, except ones changed since tuning (kept, said so); MFG values go back together.</summary>
    private Undone UndoNvidia(DetectedGame game, string key, TuneEntry entry)
    {
        var library = (ILibraryEditHost)this;
        var copy = library.WorkingLibraryCopy();
        string Now(string k) => k == TuneItemKeys.NvidiaOverride ? TuneItems.ReadOverride(copy, key) : TuneItems.Get(k)?.Read(copy, key) ?? "";
        // A step RHI stopped in before its save landed: the values are still the ones before
        if (entry.State == TuneEntryState.Pending && entry.Before.All(kv => Now(kv.Key).Equals(kv.Value, StringComparison.OrdinalIgnoreCase))) return Undone.Back();
        // What the user changed since tuning, read before anything is written back (a write changes its linked values)
        var changedSince = entry.Before.Keys.Where(k => entry.After.ContainsKey(k) && !Now(k).Equals(entry.After[k], StringComparison.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var kept = new List<string>();
        var putBack = new List<string>();
        foreach (var item in TuneItems.All.Reverse())
        {
            if (!entry.Before.TryGetValue(item.Key, out var before)) continue;
            if (before.Equals(entry.After.GetValueOrDefault(item.Key), StringComparison.OrdinalIgnoreCase)) continue; // Tune didn't change it
            if (TuneItems.Linked(item.Key).Any(changedSince.Contains)) { kept.Add(TF("Tune.ChangedSince", TuneItems.PlanLabel(item))); continue; }
            if (item.Write(copy, key, before) is { } bad) return Undone.Fail($"{TuneItems.PlanLabel(item)}: {bad}");
            putBack.Add(TF("Tune.BackTo", TuneItems.PlanLabel(item), item.Format(before)));
        }
        if (entry.Before.TryGetValue(TuneItemKeys.NvidiaOverride, out var wasOn))
        {
            // Upstream 2.9.6.10's fix: Untune turns the NVIDIA Override off again when Tune turned it on
            if (changedSince.Contains(TuneItemKeys.NvidiaOverride)) kept.Add(TF("Tune.ChangedSince", Language.L("NVIDIA Override")));
            else
            {
                TuneItems.WriteOverride(copy, key, wasOn == "1");
                putBack.Add(T("Tune.OverrideOff"));
            }
        }
        if (putBack.Count > 0)
        {
            TuneItems.Finish(copy, key);
            if (library.SaveLibraryCopy(copy) is { } refused) return Undone.Fail(refused);
            library.AdoptLibraryCopy(copy);
            TuneLaunchSettingsChanged(game);
        }
        if (putBack.Count > 0) putBack.Add(T("Tune.NvidiaPutBack"));
        return new Undone(kept.Count > 0 ? UndoOutcome.Kept : UndoOutcome.PutBack, putBack, kept);
    }

    private Undone UndoName(DetectedGame game, TuneEntry entry)
    {
        var before = entry.Before.GetValueOrDefault("value") ?? "";
        var after = entry.After.GetValueOrDefault("value") ?? "";
        if (entry.Id == TuneSettingKeys.OsDllName)
        {
            var now = _managedComponents.ReShadeDllNames.GetOptiScaler(game) ?? "";
            if (!now.Equals(after, StringComparison.OrdinalIgnoreCase) || _managedComponents.GetInstalledOptiScalerVariant(game) is not null) return Undone.Back();
            return TryPersist(() => _managedComponents.ReShadeDllNames.SetOptiScaler(game, before.Length == 0 ? null : before), "Ui.WhatGamePreferences", false, false) is { } refused
                ? Undone.Fail(refused) : Undone.Back();
        }
        if (!entry.Id.StartsWith(TuneSettingKeys.ExtraPrefix, StringComparison.Ordinal)) return Undone.Back();
        var extra = entry.Id[TuneSettingKeys.ExtraPrefix.Length..];
        if (!TuneExtraName(game, extra).Equals(after, StringComparison.OrdinalIgnoreCase)) return Undone.Back(); // chosen again since
        if (TuneComponentIds.Kind(TuneComponentIds.ExtraPrefix + extra) is { } kind && _deploymentRecords.Find(game, kind) is not null)
            return Undone.Back(); // in the game now: its name stays with it
        return SetTuneExtraName(game, extra, before) is { } problem ? Undone.Fail(problem) : Undone.Back();
    }
}

public partial class MainWindowViewModel
{
    /// <summary>
    /// At start (Sol r2 S15, r3 S17): deletes the pre-Tune copies no entry of the ledger, read under its hold, names. A
    /// copy an entry names, and its entry, only go through Untune or an explicit removal ("Also uninstall" untunes first):
    /// a game folder that isn't there now may be on a drive that is unplugged, and its copy is the only pre-Tune bytes.
    /// Council r1 (blocker 2): first, under the same hold, an entry an older build wrote with an absolute path is moved to a
    /// path relative to tune-backups, once its copy here is verified against the hash it was taken with (a data move copied
    /// it from the old place). False when one could not be verified, or the ledger could not be read or saved: then
    /// nothing is deleted, here or (the caller's part) the old place of a data move.
    /// </summary>
    private async Task<bool> CleanTuneBackupsAsync()
    {
        if (!Directory.Exists(TuneBackupRoot) && !TunePresets.Games.Values.SelectMany(g => g.Entries).SelectMany(e => e.Files)
                .Any(f => Path.IsPathRooted(f.PreCopy))) return true;
        await _tuneLedgerRun.WaitAsync();
        try
        {
            var (hold, refused) = await BeginTuneLedgerAsync(CancellationToken.None);
            if (refused is not null) return false; // another window has it, or it can't be read: nothing is deleted
            using (hold)
            {
                if (!await MigrateTuneCopiesAsync()) return false; // kept: both places, every copy
                if (!Directory.Exists(TuneBackupRoot)) return true;
                var needed = TunePresets.Games.Values.SelectMany(g => g.Entries).SelectMany(e => e.Files)
                    .Where(f => f.PreCopy.Length > 0).Select(f => Path.GetFullPath(PreCopyOf(f))).ToHashSet(StringComparer.Ordinal);
                var deleted = 0;
                foreach (var copy in SafeFileEnumeration.Files(TuneBackupRoot, "*", ignoreInaccessible: true).ToList())
                    if (!needed.Contains(Path.GetFullPath(copy)) && FileCleanup.TryDelete(copy)) deleted++;
                foreach (var folder in Directory.EnumerateDirectories(TuneBackupRoot))
                {
                    try { if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
                if (deleted > 0) AppLog.Current?.Write("tune", $"Clean-up: {deleted} pre-Tune copies no ledger entry names deleted");
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("tune", "Clean-up of pre-Tune copies failed", ex);
            return false;
        }
        finally { _tuneLedgerRun.Release(); }
    }

    /// <summary>The start's clean-up as it ran (true: every pre-Tune copy is where the ledger says, in this data folder).</summary>
    internal Task<bool> TuneBackupsCleaned => TuneBackupsCleanedForTesting;

    // Council r1 (blocker 2): each absolute PreCopy (builds before it) becomes relative to tune-backups. One under this data
    // folder's tune-backups is so already; one elsewhere (a data folder RHI moved from) is taken by its path under that
    // folder's tune-backups, and only when the copy there here has the hash it was taken with. The caller holds the ledger.
    private async Task<bool> MigrateTuneCopiesAsync()
    {
        const string folderName = "tune-backups";
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(TuneBackupRoot)) + "/";
        var verified = true;
        var changed = new List<string>();
        var games = TunePresets.Games;
        foreach (var (key, st) in games)
            foreach (var file in st.Entries.SelectMany(e => e.Files).Where(f => Path.IsPathRooted(f.PreCopy)))
            {
                var full = Path.GetFullPath(file.PreCopy);
                string? relative = null;
                if (full.StartsWith(root, StringComparison.Ordinal)) relative = full[root.Length..];
                else
                {
                    var at = full.LastIndexOf("/" + folderName + "/", StringComparison.Ordinal);
                    var candidate = at < 0 ? null : full[(at + folderName.Length + 2)..];
                    var here = candidate is null ? null : Path.Combine(TuneBackupRoot, candidate);
                    if (here is not null && File.Exists(here)
                        && FileHash.HexEquals(await FileHash.Sha256HexAsync(here, CancellationToken.None), file.PreSha256))
                        relative = candidate;
                }
                if (relative is null)
                {
                    AppLog.Warn("tune", $"The pre-Tune copy {file.PreCopy} is not in this data folder with the bytes it was taken with; nothing is cleaned up");
                    verified = false;
                    continue;
                }
                file.PreCopy = relative;
                if (!changed.Contains(key)) changed.Add(key);
            }
        foreach (var key in changed) TunePresets.SetGameState(key, games[key]); // the store hands out copies
        if (changed.Count > 0 && SaveTune([.. changed]) is { } problem)
        {
            AppLog.Warn("tune", $"The pre-Tune copies' new paths could not be saved ({problem}); nothing is cleaned up");
            return false;
        }
        return verified;
    }
}

public partial class MainWindowViewModel
{
    /// <summary>
    /// w15/library Uninstall game (#341): why Untune would refuse before the uninstall changes anything, or null (not
    /// tuned, or nothing in the way). <paramref name="filesStay"/>: Untune runs with the game's files still there (RHI does
    /// it all), so every file it must put back needs its own pre-Tune copy, intact; otherwise the store removes them first
    /// and Untune drops their copies through its own path.
    /// </summary>
    internal async Task<string?> TuneUninstallRefusalAsync(DetectedGame game, bool filesStay)
    {
        // Sol r4 S19: whether the game is tuned is read from disk under the hold, never taken from this window's last look
        if (TuneLedgerOnDisk() is { } unknown) return unknown;
        if (TunedStateFor(game) is not { } st || !filesStay) return null;
        foreach (var file in st.Entries.Where(e => e.Kind == TuneEntryKind.Dll).SelectMany(e => e.Files))
        {
            if (!File.Exists(file.Path) || (file.WrittenSha256 ?? file.ExpectedSha256) is not { } tunes) continue;
            if (!FileHash.HexEquals(await FileHash.Sha256HexAsync(file.Path, CancellationToken.None), tunes)) continue; // changed since: kept, as Untune does
            if (!File.Exists(PreCopyOf(file)) || !FileHash.HexEquals(await FileHash.Sha256HexAsync(PreCopyOf(file), CancellationToken.None), file.PreSha256))
                return TF("Tune.CopyGone", Path.GetRelativePath(game.InstallPath ?? "/", file.Path));
        }
        return null;
    }

    /// <summary>
    /// Uninstall game's Untune (the caller holds the operation gate): null when the game isn't tuned any more, otherwise
    /// what stays and why. Where the files are already gone (the store went first), their copies go with their entries.
    /// </summary>
    internal async Task<string?> UntuneForUninstallAsync(DetectedGame game, CancellationToken token)
    {
        // Sol r4 S19: Untune reads the ledger again under its own hold (a game tuned in another window since is untuned
        // too); what it decides is then read from disk again, never from what this window saw before
        var untuned = await RunUntuneAsync(game, token);
        if (TuneLedgerOnDisk() is { } unknown) return untuned.Failed.Count > 0 ? string.Join(" ", untuned.Failed) : unknown;
        if (TunedStateFor(game) is null) return null;
        AppLog.Current?.Write("uninstall", $"{game.Name}: Untune left {string.Join("; ", untuned.Failed)}");
        return untuned.Failed.Count > 0 ? string.Join(" ", untuned.Failed) : T("Tune.SaveFailed");
    }

    /// <summary>The tuned games read again from disk under the hold (this window then sees them as saved); why they couldn't be, or null.</summary>
    private string? TuneLedgerOnDisk()
    {
        _ = TunePresets;
        if (_tuneFileUnreadable) return T("Tune.FileUnreadable");
        using var probe = _tuneFile!.TryHold();
        if (probe is null) return T("Tune.LedgerBusy");
        var disk = _tuneFile.Load(out var unreadable);
        if (unreadable)
        {
            _tuneFileUnreadable = true;
            return T("Tune.FileUnreadable");
        }
        TunePresets.ReplaceGames(disk?.Games ?? new Dictionary<string, TunedGameState>(StringComparer.OrdinalIgnoreCase));
        return null;
    }
}

internal static class TuneStepText
{
    /// <summary>"Label: why" for a step that turned out not to be possible.</summary>
    public static string SkipLineFor(this TuneStep step, string why) => $"{step.Label}: {why}";
}
