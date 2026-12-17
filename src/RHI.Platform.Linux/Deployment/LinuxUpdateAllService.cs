using RHI.Core.Services;
using System.Collections.ObjectModel;
using RHI.Core.Deployment;
using RHI.Core.Models;

namespace RHI.Platform.Linux.Deployment;

public enum LinuxUpdateRunMode
{
    Manual,
    Background
}

public sealed record ManagedUpdateCheck(
    bool Managed,
    bool UpdateAvailable,
    string Message,
    string? InstalledVersion = null,
    string? LatestVersion = null,
    // The check could not tell (remote unreachable, no validators, game files missing): no update.
    bool CouldNotCheck = false,
    // Updates are refused for this game (no confirmed patch target): a failure, never "current".
    bool Blocked = false,
    // w3/parity (#96): an update exists but a layer over the component (NR Cost Scaler) holds it: not a failure, not
    // "current", not attempted. The layer's display name.
    string? HeldBy = null,
    // w12 integration A1 (#243 × #236–#238): CouldNotCheck for a reason on this machine (a game held by its own failed
    // undo, a file removed or changed outside RHI, a record without its file's hash or proxy name, a game whose bitness
    // changed): Update All names the game and the reason, as it names a failure. A source that could not be reached
    // stays a count.
    bool LocalReason = false,
    // #324: kept back because the author pulled the newer release (the hold wins over Update All's ReShade refresh).
    bool PulledHold = false);

public sealed record LinuxUpdateItemResult(
    string GameName,
    ManagedComponentKind Component,
    bool Success,
    bool Changed,
    bool Deferred,
    string Message,
    bool Unchecked = false,
    // Counted as failed because updates are refused for this game (no confirmed patch target).
    bool Blocked = false,
    // w3/parity (#96): held by a layer (ManagedUpdateCheck.HeldBy); counted on its own.
    string? HeldBy = null,
    // #178: left out by the update inclusion (this game's, or Settings' for every game); never checked, never updated.
    bool Excluded = false,
    // #178: left out because the update-inclusion file cannot be read (Excluded is true too).
    bool ExclusionUnreadable = false,
    // w8 final review 1: the update was written and the save then reported an error (finished as committed; Message says so).
    bool Landed = false,
    // #243: could not be checked for a reason on this machine (a Custom ReShade whose source DLL is gone; the check is
    // local): the summary names the game and the reason. A source that could not be reached (reshade.me) stays a count.
    bool LocalReason = false);

public sealed record LinuxUpdateAllResult(IReadOnlyList<LinuxUpdateItemResult> Items)
{
    public int ChangedCount => Items.Count(item => item.Changed);
    public int FailedCount => Items.Count(item => !item.Success && !item.Deferred);
    public int DeferredCount => Items.Count(item => item.Deferred);
    public int CurrentCount => Items.Count(item => item.Success && !item.Changed && !item.Deferred && !item.Unchecked && item.HeldBy is null && !item.Excluded);
    public int UncheckedCount => Items.Count(item => item.Unchecked);
    public int HeldCount => Items.Count(item => item.HeldBy is not null); // w3/parity (#96)
    public int ExcludedCount => Items.Count(item => item.Excluded); // #178
    /// <summary>#178: of <see cref="ExcludedCount"/>, those left out only because the inclusion file cannot be read.</summary>
    public int ExcludedUnreadableCount => Items.Count(item => item.Excluded && item.ExclusionUnreadable);
    public IReadOnlyList<LinuxUpdateItemResult> FailedItems => Items.Where(item => !item.Success && !item.Deferred).ToArray();
    /// <summary>w8 final review 1: the games with an update whose save reported an error after it was written, once each.</summary>
    public IReadOnlyList<string> LandedGames => Items.Where(item => item.Landed).Select(item => item.GameName).Distinct(StringComparer.Ordinal).ToArray();
    /// <summary>
    /// #325 (upstream 2.9.6.10 "Some updates weren't installed"): the updates this pass knew of and did not put in: the ones
    /// that failed (or were refused), the running games' (deferred) and the ones a layer holds. Never listed (they succeed): what
    /// was updated or current, what the update inclusion leaves out (the user's choice) and what could not be checked (no update
    /// is known).
    /// </summary>
    public IReadOnlyList<LinuxUpdateItemResult> NotUpdatedItems
        => Items.Where(item => !item.Success || item.Deferred || item.HeldBy is not null).ToArray();

    /// <summary>#243: the items that could not be checked for a reason on this machine, each named in the summary.</summary>
    public IReadOnlyList<LinuxUpdateItemResult> LocalUncheckedItems => Items.Where(item => item.Unchecked && item.LocalReason).ToArray();
    /// <summary>#242: the games this pass left alone because they were running (each once): the background loop updates
    /// them once they close.</summary>
    public IReadOnlyList<DetectedGame> RunningGames { get; init; } = [];

    public string Summary => Items.Count == 0
        ? "No RHI-managed Update All components were found."
        : $"Update All: {ChangedCount} updated · {CurrentCount} current · {DeferredCount} deferred · {FailedCount} failed"
          + (UncheckedCount > 0 ? $" · {UncheckedCount} could not be checked" : "")
          + (HeldCount > 0 ? $" · {HeldCount} held by " + string.Join(", ", Items.Select(item => item.HeldBy).OfType<string>().Distinct()) : "")
          + (ExcludedCount > 0 ? $" · {ExcludedCount} left out" : "")
          + (ExcludedUnreadableCount > 0 ? " (the update-inclusion file cannot be read)" : "") + ".";
}

/// <summary>
/// w14/layouts-c (upstream 2.9.0 top bar: "Update All (N)" or "All up to date"): what a library-wide check-only pass found. A
/// game is in <see cref="Games"/> once it was checked (true = a component RHI installed has an update Update All would take);
/// a game whose every finding was "could not check" is left out, so it keeps what was known before.
/// </summary>
/// <param name="NotChecked">The games the pass did not reach because GitHub's request limit was reached (0 = it finished).</param>
public sealed record LinuxUpdateCheckPassResult(IReadOnlyDictionary<DetectedGame, bool> Games, int NotChecked)
{
    public bool CutShort => NotChecked > 0;

    /// <summary>#325 (upstream 2.9.6.10 Update All's tooltip): for each game with an update, every component that has one, in
    /// Update All's order.</summary>
    public IReadOnlyDictionary<DetectedGame, IReadOnlyList<ManagedComponentKind>> Updates { get; init; } =
        new Dictionary<DetectedGame, IReadOnlyList<ManagedComponentKind>>(ReferenceEqualityComparer.Instance);
}

public interface ILinuxManagedUpdateBackend
{
    Task<ManagedUpdateCheck> CheckManagedUpdateAsync(
        DetectedGame game,
        ManagedComponentKind component,
        IReadOnlyList<string> indexedFiles,
        CancellationToken cancellationToken = default);

    Task<ComponentOperationResult> UpdateManagedAsync(
        DetectedGame game,
        ManagedComponentKind component,
        IReadOnlyList<string> indexedFiles,
        CancellationToken cancellationToken = default);

    /// <summary>#178: whether the update inclusion leaves this component of this game out of Update All.</summary>
    UpdateExclusion UpdateExclusionFor(DetectedGame game, ManagedComponentKind component) => UpdateExclusion.None;

    /// <summary>
    /// #243: whether this component's check is local, so manual Update All checks it first although it refreshes it
    /// without a check (ReShade): its check can find a local reason it cannot be checked (a Custom ReShade whose source
    /// DLL is gone), and the game is then reported as not checked, named with that reason, instead of a refresh that fails.
    /// </summary>
    bool ChecksBeforeManualRefresh(DetectedGame game, ManagedComponentKind component) => false;
}

public interface IGameRunningProbe
{
    bool IsRunning(DetectedGame game);

    /// <summary>Council r1: whether any of <paramref name="games"/> runs now (the real probe: one look at the processes).</summary>
    bool AnyRunning(IReadOnlyList<DetectedGame> games) => games.Any(IsRunning);

    /// <summary>Council r2 (should 12): which of <paramref name="games"/> run now (the real probe: one look at the processes).</summary>
    IReadOnlyList<DetectedGame> RunningOf(IReadOnlyList<DetectedGame> games) => games.Where(IsRunning).ToList();
}

/// <summary>
/// Best-effort Linux process probe. Wine/Proton normally retain the Unix game executable
/// path in /proc/&lt;pid&gt;/cmdline even though /proc/&lt;pid&gt;/exe points to wine/preloader.
/// Failure to inspect one process is ignored; the update backends still retain their own
/// transactional/hash protections.
/// </summary>
public sealed class LinuxGameRunningProbe : IGameRunningProbe
{
    private readonly Func<IEnumerable<IReadOnlyList<string>>> _commandLines;

    public LinuxGameRunningProbe() : this(ProcCommandLines) { }

    /// <param name="commandLines">Every process's arguments, read once per call (tests count the reads).</param>
    internal LinuxGameRunningProbe(Func<IEnumerable<IReadOnlyList<string>>> commandLines) => _commandLines = commandLines;

    public bool IsRunning(DetectedGame game) => AnyRunning([game]);

    /// <summary>
    /// Council r1: one look at the processes for the whole list, matched against the games' executables built once (a
    /// set), never one /proc walk per game.
    /// </summary>
    public bool AnyRunning(IReadOnlyList<DetectedGame> games) => AnyNamed(games.Select(g => g.ExecutablePath), _commandLines);

    /// <summary>Council r2 (should 12): the games of the list that run now, from one look at the processes.</summary>
    public IReadOnlyList<DetectedGame> RunningOf(IReadOnlyList<DetectedGame> games)
    {
        var named = new HashSet<string>(StringComparer.Ordinal);
        foreach (var args in _commandLines())
            foreach (var arg in args)
                if (Overlay.GameProcessTree.PathNamed(arg) is { } path) named.Add(path);
        return games.Where(g => FullPath(g.ExecutablePath) is { } exe && named.Contains(exe)).ToList();
    }

    private static string? FullPath(string? exe)
    {
        if (string.IsNullOrWhiteSpace(exe)) return null;
        try { return Path.GetFullPath(exe); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    /// <summary>A process runs whose command line names <paramref name="executablePath"/> (w15/library #342 M5: safe mode's put-back waits for it).</summary>
    public static bool IsRunningExecutable(string? executablePath) => AnyNamed([executablePath], ProcCommandLines);

    private static bool AnyNamed(IEnumerable<string?> executables, Func<IEnumerable<IReadOnlyList<string>>> commandLines)
    {
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var exe in executables)
        {
            if (string.IsNullOrWhiteSpace(exe)) continue;
            try { wanted.Add(Path.GetFullPath(exe)); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
        }
        if (wanted.Count == 0) return false;
        // One rule with the overlay (w15/overlay fix round 1, C16): the Linux path, or Wine's Z:\ spelling of it
        foreach (var args in commandLines())
            foreach (var arg in args)
                if (Overlay.GameProcessTree.PathNamed(arg) is { } path && wanted.Contains(path)) return true;
        return false;
    }

    // Every process's arguments, read from /proc as it is walked.
    private static IEnumerable<IReadOnlyList<string>> ProcCommandLines()
    {
        if (!Directory.Exists("/proc")) yield break;
        IEnumerable<string> dirs;
        try { dirs = Directory.EnumerateDirectories("/proc"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
        foreach (var procDir in dirs)
        {
            if (!int.TryParse(Path.GetFileName(procDir), out _)) continue;
            string[]? args = null;
            try
            {
                var bytes = File.ReadAllBytes(Path.Combine(procDir, "cmdline"));
                if (bytes.Length > 0)
                    args = System.Text.Encoding.UTF8.GetString(bytes).Split('\0', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            }
            catch { }
            if (args is not null) yield return args;
        }
    }
}

/// <summary>
/// Linux-native Update All coordinator. Only the component families explicitly accepted for
/// the supported managed-component set participate. Both modes first perform a version/identity
/// check and mutate only components with an actual pending update; manual mode refreshes the families in
/// <see cref="RefreshedInManualMode"/> regardless, as upstream's Update All does for ReShade. An update is
/// reported as "updated" only when the component's installed payload changed (#113). A failure is isolated
/// to one game/component.
/// </summary>
public sealed class LinuxUpdateAllService
{
    private static readonly ManagedComponentKind[] Supported =
    [
        ManagedComponentKind.ReShade,
        ManagedComponentKind.RenoDX,
        ManagedComponentKind.ReLimiter,
        ManagedComponentKind.DisplayCommander,
        ManagedComponentKind.OptiScaler,
        ManagedComponentKind.REFramework,
        ManagedComponentKind.LumaFramework,
        ManagedComponentKind.DofFix,
        ManagedComponentKind.DlssEnablerStandalone,
        ManagedComponentKind.Rtx40MfgStandalone,
        ManagedComponentKind.RtxEncore, // w4/encore (#158)
        // Neural Rendering add-ons follow their per-game pin; Latest auto-updates (upstream 2.7.9).
        // Only the add-on file is replaced in place; DLSS DLLs and configs are left alone.
        ManagedComponentKind.Dlss5Feeder,
        ManagedComponentKind.Dlss5Dx11Bridge,
        ManagedComponentKind.ShortFuse,
        // #194 (upstream AddonPackService.CheckAndUpdateAllAsync): the Addon Manager's add-ons, after ReShade.
        ManagedComponentKind.ReShadeAddonManager,
        // w7 lane rows: Update All families (each row ends with a comma)
        // w7/smalls rows
        ManagedComponentKind.NrCostScaler, // #199 (upstream re-stages it in the background pass); updated after the owners
        ManagedComponentKind.NeuralSliders, // #369 (upstream UpdateIfInstalled at launch and in Update All); after the methods
        // w7/reshade rows
        // w7/shader-sets rows
        // w7/nvapi-launch rows
        // w7/dxvk-hdr rows
        ManagedComponentKind.DxvkHdr, // #200 DX9 HDR: d3d9.dll only
        // w12 lane rows: Update All families (each row ends with a comma)
        // w12/mfg rows
        ManagedComponentKind.MfgAdaUnlock, // #237 (upstream abf18c7 AddonPackService.RedeployToTrackedGames); after the other add-ons
        ManagedComponentKind.Dlssg2030Unlock, // #238 (upstream bb9b2fd: DLSSG 20/30 deployed at start)
        ManagedComponentKind.UltimateAsiLoader, // #238 (upstream a1a4e48: ASI Loader updates reach games); x86 and x64 each from their own asset
        ManagedComponentKind.Hsf, // w14/extras-addons (#277: RHI keeps HSF up to date in the games it installed it in)
        ManagedComponentKind.BfiPresenter, // #360 (upstream UpdateBfiPresenterInstallsAsync: the DX add-on where RHI installed it)
        ManagedComponentKind.Gyro4All, // #365 (upstream 2.9.6.6: its settings are kept across updates, Update All included)
        // w12/shaders rows
        // w12/update-all rows
        // w12/github-cache rows
        // w12/luma rows
        // w12/epic rows
        // w12/nr-logs rows
        // w12/pins rows
        // w12/hdr-wsi rows
        // w14 lane rows: Update All families (each row ends with a comma)
        // w14/nr rows
        ManagedComponentKind.GitcUplift, // #274: Latest follows new releases (add-on, helper and effects together); a pin stays
        // w14/nr-2 rows
        ManagedComponentKind.Dlss5Tool, // #317: Latest follows its build's releases (#276: Foveated follows Foveated); a pin stays
        // w15/experimental rows
        ManagedComponentKind.Urti, // #367 (upstream RefreshUrtiInstallsAsync: kept up to date at launch; urti.ini stays)
        ManagedComponentKind.Crcgi, // #367 (upstream RefreshCrcgiInstallsAsync: the installed build follows new releases)
    ];

    private static readonly ReadOnlyCollection<ManagedComponentKind> SupportedReadOnly = Array.AsReadOnly(Supported);

    // Manual mode checks first like background mode, except ReShade, which upstream's Update All re-deploys
    // whenever it is installed (#113). A refresh that leaves the payload as it was counts as current, not updated.
    private static readonly ManagedComponentKind[] RefreshedInManualMode = [ManagedComponentKind.ReShade];

    private readonly LinuxDeploymentRecordStore _records;
    private readonly ILinuxManagedUpdateBackend _backend;
    private int _runningPass;
    private int _checkingPass;

    public LinuxUpdateAllService(
        LinuxDeploymentRecordStore records,
        ILinuxManagedUpdateBackend backend,
        IGameRunningProbe? runningProbe = null)
    {
        _records = records;
        _backend = backend;
        RunningProbe = runningProbe ?? new LinuxGameRunningProbe();
    }

    /// <summary>Tells whether a game is running (a test sets a fake one).</summary>
    internal IGameRunningProbe RunningProbe { get; set; }

    /// <summary>#242: whether the game runs now, by the same probe a pass defers it with.</summary>
    public bool IsRunning(DetectedGame game) => RunningProbe.IsRunning(game);

    /// <summary>Council r1: whether any of <paramref name="games"/> runs now, from one look at the processes.</summary>
    public bool AnyRunning(IReadOnlyList<DetectedGame> games) => RunningProbe.AnyRunning(games);

    /// <summary>Council r2 (should 12): which of <paramref name="games"/> run now, from one look at the processes.</summary>
    public IReadOnlyList<DetectedGame> RunningOf(IReadOnlyList<DetectedGame> games) => RunningProbe.RunningOf(games);

    public static IReadOnlyList<ManagedComponentKind> SupportedComponents => SupportedReadOnly;

    /// <summary>#178: the item message of a component the update inclusion leaves out.</summary>
    public const string LeftOutMessage = "Left out of Update All by its update inclusion.";

    /// <summary>#178: the item message while the update-inclusion file cannot be read (everything is left out).</summary>
    public const string LeftOutUnreadableMessage = "Left out of Update All: the update-inclusion file cannot be read.";

    public bool HasManagedTargets(IEnumerable<DetectedGame> games)
        => games.Any(game => _records.FindAll(game).Any(record => IsSupported(record.Component)));

    public async Task<LinuxUpdateAllResult> RunAsync(
        IReadOnlyList<DetectedGame> games,
        Func<DetectedGame, IReadOnlyList<string>> indexedFiles,
        LinuxUpdateRunMode mode,
        CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _runningPass, 1, 0) != 0)
            return new LinuxUpdateAllResult([
                new LinuxUpdateItemResult("RHI Linux", ManagedComponentKind.ReShade, true, false, true,
                    "Another Update All/background pass is already running.")
            ]);

        var results = new List<LinuxUpdateItemResult>();
        var running = new List<DetectedGame>(); // #242
        var gated = false;
        try
        {
            await EnterCheckGateAsync(cancellationToken).ConfigureAwait(false); // #324: one update check at a time
            gated = true;
            foreach (var game in games)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var targets = _records.FindAll(game)
                    .Where(record => IsSupported(record.Component))
                    .Select(record => record.Component)
                    .Distinct()
                    .OrderBy(UpdateOrder)
                    .ToArray();
                if (targets.Length == 0 || GameRunners.IsNativeLinux(game)) continue; // council r1: no Windows component updates in a native game

                // #178: what the update inclusion leaves out is neither checked nor updated, and never "could not check".
                var exclusions = targets.ToDictionary(component => component, component => _backend.UpdateExclusionFor(game, component));
                var excluded = targets.Where(component => exclusions[component] != UpdateExclusion.None).ToArray();
                foreach (var component in excluded)
                {
                    var unreadable = exclusions[component] == UpdateExclusion.Unreadable;
                    results.Add(new LinuxUpdateItemResult(game.Name, component, true, false, false, unreadable ? LeftOutUnreadableMessage : LeftOutMessage,
                        Excluded: true, ExclusionUnreadable: unreadable));
                }
                targets = targets.Except(excluded).ToArray();
                if (targets.Length == 0) continue;

                if (RunningProbe.IsRunning(game))
                {
                    running.Add(game);
                    foreach (var component in targets)
                        results.Add(new LinuxUpdateItemResult(game.Name, component, true, false, true,
                            "Game is running; update deferred until a later Update All/background pass."));
                    continue;
                }

                var files = indexedFiles(game) ?? Array.Empty<string>();
                foreach (var component in targets)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // One component of one game is one unit: Cancel stops the pass between units, and once a unit
                    // starts changing files it runs to completion or full rollback.
                    using var unit = new OperationCancellation(cancellationToken);
                    try
                    {
                        // #243: a refreshed family is still checked first where its check can say "could not check" for a
                        // local reason; only that answer stops its refresh.
                        var refreshed = mode == LinuxUpdateRunMode.Manual && RefreshedInManualMode.Contains(component);
                        // #324: a refreshed family is checked for a pulled release first: a hold is respected even where
                        // Update All otherwise refreshes regardless of the check (Stable and No Addons ReShade).
                        if (refreshed && !_backend.ChecksBeforeManualRefresh(game, component) && PulledReleases is not null
                            && await PulledHoldAsync(game, component, files, unit.Token).ConfigureAwait(false) is { } hold)
                        {
                            results.Add(new LinuxUpdateItemResult(game.Name, component, true, false, false, hold.Message, Unchecked: hold.CouldNotCheck));
                            continue;
                        }
                        if (!refreshed || _backend.ChecksBeforeManualRefresh(game, component))
                        {
                            var check = await CheckAsync(game, component, files, unit.Token).ConfigureAwait(false);
                            if (check.PulledHold)
                            {
                                results.Add(new LinuxUpdateItemResult(game.Name, component, true, false, false, check.Message));
                                continue;
                            }
                            if (check.Blocked)
                            {
                                results.Add(new LinuxUpdateItemResult(game.Name, component, false, false, false, check.Message, Blocked: true));
                                continue;
                            }
                            if (check.HeldBy is not null) // w3/parity (#96): left as it is while a layer wraps it
                            {
                                results.Add(new LinuxUpdateItemResult(game.Name, component, true, false, false, check.Message, HeldBy: check.HeldBy));
                                continue;
                            }
                            if (refreshed ? check.Managed && check.CouldNotCheck : !check.Managed || !check.UpdateAvailable)
                            {
                                var couldNotCheck = check.Managed && check.CouldNotCheck;
                                // #243: a local check's "could not check" has its reason here: the summary names it. w12
                                // integration A1: so has a check that says its reason is local (the MFG families' held game,
                                // file removed/changed outside RHI, missing hash or proxy name, changed bitness).
                                results.Add(new LinuxUpdateItemResult(game.Name, component, true, false, false,
                                    check.Message, Unchecked: couldNotCheck,
                                    LocalReason: couldNotCheck && (check.LocalReason || _backend.ChecksBeforeManualRefresh(game, component))));
                                continue;
                            }
                        }

                        var before = PayloadOf(game, component);
                        var update = await _backend.UpdateManagedAsync(game, component, files, unit.Token).ConfigureAwait(false);
                        // The component's source was unreachable (e.g. a reshade.me outage) and nothing was changed:
                        // "could not be checked", not a failure and never an update (#132).
                        // A successful update counts as "updated" only when the installed payload changed (#113).
                        results.Add(update.SourceUnavailable
                            ? new LinuxUpdateItemResult(game.Name, component, true, false, false, update.Message, Unchecked: true)
                            : new LinuxUpdateItemResult(game.Name, component, update.Success,
                                update.Success && !string.Equals(before, PayloadOf(game, component), StringComparison.Ordinal), false, update.Message,
                                Landed: update.Landed));
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        results.Add(new LinuxUpdateItemResult(game.Name, component, false, false, false,
                            $"{component} update failed: {ex.Message}"));
                    }
                }
            }
        }
        finally
        {
            if (gated) _checkGate.Release();
            Interlocked.Exchange(ref _runningPass, 0);
        }
        return new LinuxUpdateAllResult(results) { RunningGames = running };
    }

    /// <summary>
    /// w14/layouts-c: the library-wide check-only pass behind the top bar's Update All count (upstream counts the games whose
    /// cards show an update). Each game's supported components are checked with the same check Update All runs first (the
    /// update inclusion's left-out components are skipped, as Update All skips them); nothing is updated and no file changes.
    /// Release lookups go through the app's one HttpClient, so they share the GitHub API cache with every other lookup.
    /// <paramref name="stop"/> is asked before each game: once it says GitHub's request limit was reached the pass ends, and
    /// the games left are counted as not checked. Null when a check pass is already running.
    /// </summary>
    /// <param name="indexedFiles">The game's file index, asked for only when the game has components to check.</param>
    public async Task<LinuxUpdateCheckPassResult?> CheckOnlyAsync(
        IReadOnlyList<DetectedGame> games,
        Func<DetectedGame, CancellationToken, Task<IReadOnlyList<string>>> indexedFiles,
        Func<bool>? stop,
        CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _checkingPass, 1, 0) != 0) return null;
        var gated = false;
        try
        {
            await EnterCheckGateAsync(cancellationToken).ConfigureAwait(false); // #324: one update check at a time
            gated = true;
            if (InsideCheckGateForTesting is { } inside) await inside().ConfigureAwait(false);
            var found = new Dictionary<DetectedGame, bool>(ReferenceEqualityComparer.Instance);
            var updates = new Dictionary<DetectedGame, IReadOnlyList<ManagedComponentKind>>(ReferenceEqualityComparer.Instance); // #325
            for (var i = 0; i < games.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (stop?.Invoke() == true) return new LinuxUpdateCheckPassResult(found, games.Count - i) { Updates = updates };
                var game = games[i];
                var targets = _records.FindAll(game)
                    .Where(record => IsSupported(record.Component))
                    .Select(record => record.Component)
                    .Distinct()
                    .Where(component => _backend.UpdateExclusionFor(game, component) == UpdateExclusion.None)
                    .OrderBy(UpdateOrder)
                    .ToArray();
                if (targets.Length == 0 || GameRunners.IsNativeLinux(game))
                {
                    found[game] = false;
                    continue;
                }
                var files = await indexedFiles(game, cancellationToken).ConfigureAwait(false);
                bool update = false, unknown = false;
                var withUpdate = new List<ManagedComponentKind>();
                foreach (var component in targets)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        var check = await CheckAsync(game, component, files, cancellationToken).ConfigureAwait(false);
                        if (check.Managed && check.UpdateAvailable && check.HeldBy is null && !check.Blocked)
                        {
                            update = true;
                            withUpdate.Add(component); // #325: every one, for the tooltip's list (the count needs one)
                            continue;
                        }
                        unknown |= check.Managed && check.CouldNotCheck;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        RHI.Core.Services.AppLog.Warn("update", $"update check of {component} for {game.Name} failed", ex);
                        unknown = true;
                    }
                }
                if (update || !unknown) found[game] = update;
                if (withUpdate.Count > 0) updates[game] = withUpdate;
            }
            return new LinuxUpdateCheckPassResult(found, 0) { Updates = updates };
        }
        finally
        {
            if (gated) _checkGate.Release();
            Interlocked.Exchange(ref _checkingPass, 0);
        }
    }

    public static bool IsSupported(ManagedComponentKind component) => Supported.Contains(component);

    // #324 (upstream 2.9.6.3 MainViewModel._updateCheckGate): Update All (manual, background, a deferred game's retry) and
    // the check-only pass share one gate, so two of them never check (and download the same add-ons) at the same time; a
    // pass that finds the gate taken waits its turn.
    private readonly SemaphoreSlim _checkGate = new(1, 1);

    /// <summary>An update check or Update All pass is running (or waiting for its turn) now.</summary>
    public bool IsChecking => Volatile.Read(ref _runningPass) != 0 || Volatile.Read(ref _checkingPass) != 0;

    /// <summary>Tests: runs inside the check-only pass's turn, before its first game.</summary>
    internal Func<Task>? InsideCheckGateForTesting { get; set; }

    private async Task EnterCheckGateAsync(CancellationToken cancellationToken)
    {
        if (!_checkGate.Wait(0))
        {
            RHI.Core.Services.AppLog.Warn("update", "Another update check is running; this one waits its turn");
            await _checkGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>#324: update checks never move a component to an older release on their own (null: not asked, as in tests).</summary>
    public PulledReleases? PulledReleases { get; set; }

    /// <summary>Fixed start of the message of an update kept back because the author pulled a release (PT-BR pair key).</summary>
    public const string PulledReleaseKeptPrefix = "Kept the installed version: the author's latest release is older (";

    // #324 (upstream 2.9.6.4 PulledReleases.Holds in every component's HasUpdate): the one place Update All, the background
    // pass and the top bar's count learn of an update. An "update" to an older release than the installed one (its author
    // pulled the newer one) is not made: the game keeps its version, and the pull is listed until the user picks Roll back
    // or Keep. An order that cannot be told (hashes, dates) never holds.
    /// <param name="refreshing">The family is put in again whatever its check says (manual ReShade): an older latest holds it
    /// even when the check offers no update.</param>
    private async Task<ManagedUpdateCheck> CheckAsync(DetectedGame game, ManagedComponentKind component, IReadOnlyList<string> files, CancellationToken cancellationToken,
        bool refreshing = false)
    {
        var check = await _backend.CheckManagedUpdateAsync(game, component, files, cancellationToken).ConfigureAwait(false);
        if (PulledReleases is not { } pulled || !check.Managed || check.InstalledVersion is not { } installed || check.LatestVersion is not { } latest)
            return check;
        var offered = check.UpdateAvailable || refreshing;
        if (!offered && ReleaseVersions.IsOlder(latest, installed)) return check; // nothing offered: nothing to hold or list
        if (!pulled.Holds(component.ToString(), installed, latest) || !offered) return check;
        return check with { UpdateAvailable = false, PulledHold = true, Message = $"{PulledReleaseKeptPrefix}{latest} < {installed})." };
    }

    // The check of a family Update All refreshes anyway, asked for a hold. S20: a lookup that fails keeps the game as it is
    // (could not check): the refresh would resolve the latest itself and could put an older release in. A check that worked
    // but names no versions (an order that cannot be told) never holds, as before.
    private async Task<ManagedUpdateCheck?> PulledHoldAsync(DetectedGame game, ManagedComponentKind component, IReadOnlyList<string> files, CancellationToken cancellationToken)
    {
        try
        {
            var check = await CheckAsync(game, component, files, cancellationToken, refreshing: true).ConfigureAwait(false);
            if (check.PulledHold) return check;
            if (check.CouldNotCheck) return check with { Message = $"{PulledReleaseUnknownPrefix}{check.Message}" };
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            RHI.Core.Services.AppLog.Warn("update", $"{component} for {game.Name}: the pulled-release check failed; left as it is", ex);
            return new ManagedUpdateCheck(true, false, $"{PulledReleaseUnknownPrefix}{ex.Message}", CouldNotCheck: true);
        }
    }

    /// <summary>Fixed start of the message of a refresh left out because the latest release could not be looked up (PT-BR pair key).</summary>
    public const string PulledReleaseUnknownPrefix = "Left as it is: the latest release could not be looked up, so RHI cannot rule out an older one. ";

    private string? PayloadOf(DetectedGame game, ManagedComponentKind component)
        => _records.Find(game, component) is { } record ? LinuxDeploymentRecord.PayloadFingerprint(record) : null;

    private static int UpdateOrder(ManagedComponentKind component) => component switch
    {
        ManagedComponentKind.ReShade => 0,
        ManagedComponentKind.RenoDX => 1,
        ManagedComponentKind.ReLimiter => 2,
        ManagedComponentKind.DisplayCommander => 3,
        ManagedComponentKind.OptiScaler => 4,
        ManagedComponentKind.REFramework => 5,
        ManagedComponentKind.LumaFramework => 6,
        ManagedComponentKind.DofFix => 7,
        ManagedComponentKind.DlssEnablerStandalone => 8,
        ManagedComponentKind.Rtx40MfgStandalone => 9,
        ManagedComponentKind.Dlss5Feeder => 10,
        ManagedComponentKind.Dlss5Dx11Bridge => 11,
        ManagedComponentKind.ShortFuse => 12,
        ManagedComponentKind.RtxEncore => 13,
        ManagedComponentKind.ReShadeAddonManager => 14, // #194
        ManagedComponentKind.MfgAdaUnlock => 15, // #237: after the other add-ons
        ManagedComponentKind.Dlssg2030Unlock => 16, // #238
        ManagedComponentKind.UltimateAsiLoader => 17, // #238
        ManagedComponentKind.GitcUplift => 18, // w14/nr (#274): after the other Neural Rendering methods
        ManagedComponentKind.Dlss5Tool => 11, // w14/nr-2 (#317): with the DX11 Bridge it works with
        ManagedComponentKind.NeuralSliders => 19, // #369: after every Neural Rendering method
        ManagedComponentKind.BfiPresenter => 20, // #360: after the other add-ons
        _ => 99
    };
}
