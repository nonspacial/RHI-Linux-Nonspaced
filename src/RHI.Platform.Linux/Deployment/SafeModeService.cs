using System.Text.Json;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Deployment;

/// <summary>One file set aside for a safe mode launch: RHI's file and, when it replaced one, the game's own copy put in its place.</summary>
/// <param name="Path">The file RHI installed (it goes to <c>Path + .safemode</c>).</param>
/// <param name="GameFile">The game's own copy RHI kept (<c>Path.original</c>), moved to <paramref name="Path"/> meanwhile; null when none.</param>
public sealed record SafeModeFile(string Path, string? GameFile = null);

/// <summary>What a safe mode launch sets aside, the Wine DLL overrides it drops, and the mods RHI didn't install (they stay).</summary>
/// <param name="DroppedOverrides">
/// DLL names of RHI's Wine overrides whose game copy is not put back: a launch RHI starts itself gets them as builtin
/// (<c>WINEDLLOVERRIDES</c>), so nothing native of RHI's is looked for. A store hand-off can't take launch variables; with
/// the files set aside those overrides find no native DLL and Wine loads its own anyway.
/// </param>
public sealed record SafeModePlan(IReadOnlyList<SafeModeFile> Files, IReadOnlyList<string> DroppedOverrides, IReadOnlyList<string> OtherMods);

/// <summary>What a safe mode set-aside's journal step holds: the game (so a restart can bring the session back) and the files.</summary>
public sealed record SafeModePayload(string GameKey, string GameName, string InstallPath, string? BinaryDirectory, string? ExecutablePath,
    IReadOnlyList<SafeModeFile> Files);

/// <summary>A game whose mods are set aside, until <see cref="SafeModeService.PutBackAsync"/> has really put them back.</summary>
public sealed class SafeModeSession
{
    internal SafeModeSession(SafeModePayload payload, SafeModePlan plan, string operationId, DeploymentOperation? operation)
    {
        Payload = payload;
        Plan = plan;
        OperationId = operationId;
        Operation = operation;
    }

    internal SafeModePayload Payload { get; }
    public string GameKey => Payload.GameKey;
    public string GameName => Payload.GameName;
    public string InstallPath => Payload.InstallPath;
    public SafeModePlan Plan { get; }
    public DateTime StartedUtc { get; } = DateTime.UtcNow;

    /// <summary>The journal entry that puts the files back (kept until they are back).</summary>
    public string OperationId { get; }

    /// <summary>The live operation of this session's set-aside; null for a session a restart brought back (M5).</summary>
    internal DeploymentOperation? Operation { get; }

    /// <summary>The live operation was rolled back once; any further put-back retries its kept journal entry (M3).</summary>
    internal bool RolledBack { get; set; }

    /// <summary>The folders the write gate refuses while the session lasts.</summary>
    internal IReadOnlyList<string> Folders => new[] { Payload.InstallPath, Payload.BinaryDirectory }
        .Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f!).ToArray();
}

/// <summary>
/// w15/library (#342, upstream 2.9.6.10 <c>SafeModeService</c>): "Launch in safe mode (no mods)". The files RHI's
/// components load through (DLLs, ASI plugins, ReShade add-ons; ReShade's Vulkan loader too, which turns its layer off for
/// this game) are renamed to <c>&lt;name&gt;.safemode</c>, the game's own copy RHI kept (<c>.original</c>) goes back in its
/// place, and both are undone once the game has closed. Planned from RHI's deployment records only, so mods RHI didn't
/// install stay (and are named). Shaders, presets and settings stay: nothing loads them without the DLLs.
/// <para>Crash-safe through the deployment journal: the set-aside is one journal operation whose undo step
/// (<see cref="SafeModeCompensator"/>, holding the game and every rename) is written before the first rename. The operation
/// stays open while the game runs; putting the mods back rolls it back, which runs that step. When RHI dies meanwhile,
/// start-up recovery rolls the entry back the same way, unless the game still runs (M5): then the step is deferred, the
/// entry stays, and <see cref="ResumeKept"/> brings the session back (bar, refusal, Put mods back) until the game has
/// closed.</para>
/// <para>A put-back that failed (M3) keeps the session and the refusal; the kept entry is retried on the next put-back.</para>
/// <para>While a game's mods are set aside every RHI change to it is refused (<see cref="SafeModeGate"/>, asked by
/// <see cref="XboxWriteGate"/>'s game and path checks, the gate in front of every write).</para>
/// </summary>
public sealed class SafeModeService(DeploymentJournal journal, LinuxDeploymentRecordStore records)
{
    public const string Suffix = ".safemode";

    /// <summary>A file that turned up at a mod's name while the mods were aside: kept under this suffix (then -2, -3…), never deleted.</summary>
    public const string NewcomerSuffix = ".during-safemode";

    /// <summary>The journal operation's commit probe prefix (never committed: putting back is a rollback).</summary>
    public const string ProbePrefix = "safe-mode|";

    private static readonly HashSet<string> LoaderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "dxgi.dll", "d3d8.dll", "d3d9.dll", "d3d10.dll", "d3d10_1.dll", "d3d10core.dll", "d3d11.dll", "d3d12.dll", "ddraw.dll",
        "opengl32.dll", "dinput.dll", "dinput8.dll", "dsound.dll", "winmm.dll", "version.dll", "winhttp.dll", "wininet.dll",
        "dbghelp.dll", "msacm32.dll", "msvfw32.dll", "xinput1_1.dll", "xinput1_2.dll", "xinput1_3.dll", "xinput1_4.dll",
        "xinput9_1_0.dll", "vulkan-1.dll",
    };

    private readonly Dictionary<string, SafeModeSession> _sessions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _transitions = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    /// <summary>Raised (any thread) when a game enters or leaves safe mode.</summary>
    public event Action? Changed;

    public static string ProbeFor(DetectedGame game) => ProbePrefix + LinuxDeploymentRecordStore.GameKey(game);

    /// <summary>The game's set-aside, or null.</summary>
    public SafeModeSession? Find(DetectedGame game)
    {
        lock (_gate) return _sessions.GetValueOrDefault(LinuxDeploymentRecordStore.GameKey(game));
    }

    public IReadOnlyList<SafeModeSession> Active
    {
        get { lock (_gate) return _sessions.Values.ToArray(); }
    }

    /// <summary>
    /// M2: the one safe-mode transition (set aside or put back) of <paramref name="game"/>'s canonical folder, taken before
    /// the caller's first await and held until it is done; null while another one runs.
    /// </summary>
    public IDisposable? TryBeginTransition(DetectedGame game) => TryBeginTransition(game.InstallPath);

    /// <summary>The transition of a session's game folder (Put mods back for a game no longer in the list).</summary>
    public IDisposable? TryBeginTransition(string? installPath)
    {
        if (string.IsNullOrWhiteSpace(installPath)) return null;
        var folder = PathIdentity.Canonicalize(installPath);
        lock (_gate) if (!_transitions.Add(folder)) return null;
        return new Transition(this, folder);
    }

    private sealed class Transition(SafeModeService owner, string folder) : IDisposable
    {
        private int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 1) return;
            lock (owner._gate) owner._transitions.Remove(folder);
        }
    }

    /// <summary>A file a game loads mods through (what safe mode sets aside).</summary>
    public static bool IsLoadable(string path)
        => System.IO.Path.GetExtension(path).ToLowerInvariant() is ".dll" or ".asi" or ".addon" or ".addon32" or ".addon64";

    /// <summary>
    /// What a safe mode launch of <paramref name="game"/> sets aside: every loadable file of RHI's records that is there,
    /// with the game's own <c>.original</c> copy when it holds one; the Wine overrides it drops; and the mod entry points
    /// beside the game that RHI didn't install. Reads the folder.
    /// </summary>
    public SafeModePlan Plan(DetectedGame game)
    {
        var all = records.FindAll(game);
        var files = new Dictionary<string, SafeModeFile>(StringComparer.Ordinal);
        foreach (var record in all)
            foreach (var file in record.Files)
            {
                if (string.IsNullOrWhiteSpace(file.Path) || files.ContainsKey(file.Path) || !IsLoadable(file.Path) || !File.Exists(file.Path)) continue;
                var original = file.Path + OwnedFileSet.BackupExtension;
                var gameFile = file.ExistedBeforeInstall && File.Exists(original) && new FileInfo(original).Length > 0 ? original : null;
                files[file.Path] = new SafeModeFile(file.Path, gameFile);
            }
        var restored = files.Values.Where(f => f.GameFile is not null).Select(f => System.IO.Path.GetFileNameWithoutExtension(f.Path))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var overrides = all.SelectMany(record => record.AdditionalWineOverrides.Select(o => (WineOverrideRecord?)o).Prepend(record.WineOverride))
            .Where(o => o is { ChangedByRhi: true } && !string.IsNullOrWhiteSpace(o.DllName))
            .Select(o => o!.DllName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? o.DllName[..^4] : o.DllName)
            .Where(name => !restored.Contains(name))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        return new SafeModePlan(files.Values.ToArray(), overrides, OtherMods(game, files.Keys));
    }

    /// <summary>Mod entry points beside the game RHI didn't install (safe mode leaves them; the user is told their names).</summary>
    public static IReadOnlyList<string> OtherMods(DetectedGame game, IEnumerable<string> ours)
    {
        var mine = ours.ToHashSet(StringComparer.Ordinal);
        var folders = new[] { game.BinaryDirectory, game.InstallPath }.Where(d => !string.IsNullOrWhiteSpace(d) && Directory.Exists(d))
            .Distinct(StringComparer.Ordinal);
        var found = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in folders)
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(folder!))
                {
                    if (mine.Contains(file)) continue;
                    var name = System.IO.Path.GetFileName(file);
                    var ext = System.IO.Path.GetExtension(name).ToLowerInvariant();
                    if (ext is ".asi" or ".addon" or ".addon32" or ".addon64" || LoaderNames.Contains(name)) found.Add(name);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("safe-mode", $"{folder} could not be listed", ex);
            }
        }
        return found.ToArray();
    }

    /// <summary>
    /// Sets the plan's files aside: all of them, or none and the reason (fixed English text; the details go to the log).
    /// Journaled before the first rename; a failure part-way puts back what moved.
    /// </summary>
    public async Task<(SafeModeSession? Session, string? Refusal)> SetAsideAsync(DetectedGame game, SafeModePlan plan, CancellationToken cancellationToken = default)
    {
        if (Find(game) is not null) return (null, AlreadyAsideMessage);
        foreach (var file in plan.Files)
            if (File.Exists(file.Path + Suffix))
                return (null, LeftoverPrefix + System.IO.Path.GetFileName(file.Path) + Suffix);

        var payload = new SafeModePayload(LinuxDeploymentRecordStore.GameKey(game), game.Name, PathIdentity.Canonicalize(game.InstallPath ?? ""),
            string.IsNullOrWhiteSpace(game.BinaryDirectory) ? null : PathIdentity.Canonicalize(game.BinaryDirectory), game.ExecutablePath, plan.Files);
        DeploymentOperation operation;
        try
        {
            operation = await journal.BeginAsync("Safe mode launch: " + game.Name, ProbeFor(game), cancellationToken,
                LinuxDeploymentRecovery.GameFolders(game)).ConfigureAwait(false);
            await operation.AddCompensationAsync(SafeModeCompensator.KindName, SafeModeCompensator.Describe(payload), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("safe-mode", $"the journal entry for {game.Name} could not be written; nothing was moved", ex);
            return (null, JournalFailedMessage);
        }

        try
        {
            foreach (var file in plan.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                AtomicFile.Rename(file.Path, file.Path + Suffix);
                if (file.GameFile is { } own) AtomicFile.Rename(own, file.Path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            AppLog.Warn("safe-mode", $"setting {game.Name}'s mods aside failed; putting back what moved", ex);
            await operation.RollbackAsync().ConfigureAwait(false);
            return (null, ex is OperationCanceledException ? CancelledMessage : MoveFailedMessage);
        }

        var session = new SafeModeSession(payload, plan, operation.Id, operation);
        Add(session);
        AppLog.Current?.Write("safe-mode", $"{game.Name}: set aside " + string.Join(", ", plan.Files.Select(f => f.Path + (f.GameFile is null ? "" : " (game's own back)"))));
        Changed?.Invoke();
        return (session, null);
    }

    private void Add(SafeModeSession session)
    {
        lock (_gate) _sessions[session.GameKey] = session;
        SafeModeGate.Enter(session.Folders);
    }

    /// <summary>
    /// Puts the mods back: the live operation's rollback the first time, the kept journal entry's retry after that (M3)
    /// or for a session a restart brought back (M5). The session and the refusal stay until the journal entry is gone.
    /// Returns the file names still not back (empty: all back).
    /// </summary>
    public async Task<IReadOnlyList<string>> PutBackAsync(SafeModeSession session)
    {
        string? note = null;
        if (session.Operation is { } operation && !session.RolledBack)
        {
            session.RolledBack = true;
            var rollback = await operation.RollbackAsync().ConfigureAwait(false);
            if (rollback.Failures.Count > 0) note = string.Join("; ", rollback.Failures);
        }
        else if (!await journal.RetryKeptAsync(session.OperationId).ConfigureAwait(false)) note = "the kept journal entry is still there";

        if (journal.ReferencedOperationIds().Contains(session.OperationId))
        {
            var left = session.Plan.Files.Where(f => !File.Exists(f.Path) || File.Exists(f.Path + Suffix)).Select(f => System.IO.Path.GetFileName(f.Path)).ToArray();
            if (left.Length == 0) left = session.Plan.Files.Select(f => System.IO.Path.GetFileName(f.Path)).ToArray();
            AppLog.Current?.Write("safe-mode", $"{session.GameName}: not back yet: {string.Join(", ", left)} ({note})");
            return left;
        }
        lock (_gate) _sessions.Remove(session.GameKey);
        SafeModeGate.Leave(session.Folders);
        AppLog.Current?.Write("safe-mode", $"{session.GameName}: mods are back");
        Changed?.Invoke();
        return [];
    }

    /// <summary>
    /// M5: after start-up recovery, every safe-mode journal entry still on disk (its put-back deferred because the game was
    /// still running, or failed) becomes a session again: the bar, the write refusal and Put mods back come back with it.
    /// </summary>
    public void ResumeKept()
    {
        if (!Directory.Exists(journal.Directory)) return;
        foreach (var entry in Directory.EnumerateFiles(journal.Directory, "*.json"))
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllBytes(entry));
                var root = document.RootElement;
                if (!root.TryGetProperty("CommitProbe", out var probe) || probe.ValueKind != JsonValueKind.String
                    || probe.GetString()?.StartsWith(ProbePrefix, StringComparison.Ordinal) != true) continue;
                var id = root.GetProperty("Id").GetString()!;
                foreach (var step in root.GetProperty("Compensations").EnumerateArray())
                {
                    if (step.GetProperty("Kind").GetString() != SafeModeCompensator.KindName) continue;
                    if (SafeModeCompensator.Read(step.GetProperty("Data").GetString() ?? "") is not { } payload) continue;
                    lock (_gate) if (_sessions.ContainsKey(payload.GameKey)) continue;
                    Add(new SafeModeSession(payload, new SafeModePlan(payload.Files, [], []), id, operation: null));
                    AppLog.Current?.Write("safe-mode", $"{payload.GameName}: its mods are still set aside (kept from the last run)");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)
            {
                AppLog.Warn("safe-mode", $"a kept journal entry could not be read: {entry}", ex);
            }
        }
        Changed?.Invoke();
    }

    // Fixed English (PT-BR in the language files as platform.exact|… pairs).
    public const string AlreadyAsideMessage = "RHI has already set this game's mods aside.";
    public const string LeftoverPrefix = "A file from an earlier safe mode launch is in the game folder. Delete or rename it first: ";
    public const string JournalFailedMessage = "Safe mode didn't start: RHI couldn't write its journal entry, so nothing was moved.";
    public const string MoveFailedMessage = "Safe mode didn't start: a mod file couldn't be moved aside, so everything is back in place.";
    public const string CancelledMessage = "Safe mode was stopped, so everything is back in place.";
}

/// <summary>
/// w15/library (#342): the journal step that puts a safe mode launch's files back. Idempotent: each file is judged by what
/// is on disk now, so it runs safely after any interruption (in process, or at the next start after a crash). M5: deferred
/// while the game still runs (a restart while it plays leaves its files aside until it closes). M4: a file that took a
/// mod's name meanwhile is kept under a name nothing else has (<c>.during-safemode</c>, <c>-2</c>, <c>-3</c>…).
/// </summary>
public sealed class SafeModeCompensator(Func<string, bool>? isGameRunning = null) : IDeploymentCompensator
{
    public const string KindName = "safe-mode-set-aside";

    public string Kind => KindName;

    private static readonly JsonSerializerOptions Json = new();

    public static string Describe(SafeModePayload payload) => JsonSerializer.Serialize(payload, Json);

    /// <summary>A step's payload; an entry an earlier build wrote (the files only) reads with an empty game.</summary>
    public static SafeModePayload? Read(string data)
    {
        var trimmed = data.TrimStart();
        if (trimmed.StartsWith('['))
            return JsonSerializer.Deserialize<SafeModeFile[]>(data, Json) is { } files ? new SafeModePayload("", "", "", null, null, files) : null;
        return JsonSerializer.Deserialize<SafeModePayload>(data, Json);
    }

    public CompensationResult Compensate(string data)
    {
        var payload = Read(data) ?? throw new InvalidDataException("unreadable safe mode step");
        if (!string.IsNullOrWhiteSpace(payload.ExecutablePath) && isGameRunning?.Invoke(payload.ExecutablePath) == true)
            return new CompensationResult(CompensationStatus.Deferred, StillRunningPrefix + payload.GameName);
        var kept = new List<string>();
        foreach (var file in payload.Files)
        {
            var aside = file.Path + SafeModeService.Suffix;
            if (!File.Exists(aside))
            {
                // Never set aside, or back already; unless the folder itself can't be seen (drive unplugged): next start.
                if (!Directory.Exists(System.IO.Path.GetDirectoryName(file.Path)))
                    return new CompensationResult(CompensationStatus.Deferred, FolderMissingPrefix + file.Path);
                continue;
            }
            if (File.Exists(file.Path))
            {
                if (file.GameFile is { } own && !File.Exists(own)) AtomicFile.Rename(file.Path, own);
                else
                {
                    // Something new took the mod's name meanwhile (a game update, say): kept beside it, never overwritten.
                    var keep = FreeName(file.Path + SafeModeService.NewcomerSuffix);
                    AtomicFile.Rename(file.Path, keep);
                    kept.Add(keep);
                }
            }
            AtomicFile.Rename(aside, file.Path);
        }
        return kept.Count == 0 ? CompensationResult.Done : new CompensationResult(CompensationStatus.KeptLaterChange, NewcomerPrefix + string.Join(", ", kept));
    }

    /// <summary><paramref name="path"/>, or the first of <c>path-2</c>, <c>path-3</c>… that nothing has.</summary>
    internal static string FreeName(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        for (var i = 2; ; i++)
        {
            var candidate = path + "-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
    }

    public const string FolderMissingPrefix = "Safe mode: the game folder isn't there, so its mods go back at the next start: ";
    public const string NewcomerPrefix = "Safe mode: a file appeared at a mod's name while it was set aside and was kept as: ";
    public const string StillRunningPrefix = "Safe mode: the game is still running, so its mods go back once it has closed: ";
}
