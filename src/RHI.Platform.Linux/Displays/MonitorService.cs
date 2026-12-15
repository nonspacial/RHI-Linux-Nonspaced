using RHI.Core.Services;
using RHI.Platform.Linux.Paths;

namespace RHI.Platform.Linux.Displays;

/// <summary>A colour profile choice for one output in one mode (SDR or HDR).</summary>
/// <param name="Source">sRGB (SDR only, KDE's "None"), the EDID's built-in profile, or an ICC file.</param>
/// <param name="Path">The ICC file for <see cref="ColourProfileSource.Icc"/>, else null.</param>
public sealed record ColourProfileChoice(ColourProfileSource Source, string? Path)
{
    public bool Same(ColourProfileChoice other)
        => Source == other.Source && (Source != ColourProfileSource.Icc || string.Equals(Path, other.Path, StringComparison.Ordinal));
}

/// <summary>
/// #371 (upstream 2.9.6.5 Colour profile): the ICC profiles a user can pick, read from the folders KDE and colord keep them
/// in: <c>$XDG_DATA_HOME/icc</c> and each <c>$XDG_DATA_DIRS/color/icc</c> (<c>/usr/share/color/icc</c>, where distributions
/// install them). Only the folder itself is read, never a walk below it.
/// </summary>
public static class ColourProfiles
{
    /// <summary>An absolute .icc or .icm path on one line, as RHI passes it to kscreen-doctor.</summary>
    public static bool IsUsablePath(string? path)
        => !string.IsNullOrWhiteSpace(path) && path.Length <= 1024 && path.StartsWith('/') && !path.Any(char.IsControl)
           && (path.EndsWith(".icc", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".icm", StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<string> Folders(Func<string, string?>? environment = null)
    {
        environment ??= LinuxPaths.Environment;
        var dataHome = environment("XDG_DATA_HOME") is { Length: > 0 } dh && dh.StartsWith('/') ? dh : Path.Combine(LinuxPaths.Home, ".local", "share");
        var dirs = (environment("XDG_DATA_DIRS") is { Length: > 0 } d ? d : "/usr/local/share:/usr/share")
            .Split(':', StringSplitOptions.RemoveEmptyEntries).Where(p => p.StartsWith('/'));
        return new[] { Path.Combine(dataHome, "icc") }.Concat(dirs.Select(p => Path.Combine(p, "color", "icc"))).Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>Every usable profile file in <paramref name="folders"/>, by file name.</summary>
    public static IReadOnlyList<string> List(IEnumerable<string> folders)
    {
        var files = new List<string>();
        foreach (var folder in folders)
        {
            try
            {
                if (!Directory.Exists(folder)) continue;
                files.AddRange(Directory.EnumerateFiles(folder).Where(IsUsablePath));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("displays", $"could not read colour profiles in {folder}", ex);
            }
        }
        return files.Distinct(StringComparer.Ordinal).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>The choice KDE uses now for the output's current mode (HDR when HDR is on).</summary>
    public static ColourProfileChoice Current(KScreenOutput output)
        => output.HdrOn
            ? new(output.HdrColourSource == ColourProfileSource.Icc ? ColourProfileSource.Icc : ColourProfileSource.Edid,
                output.HdrColourSource == ColourProfileSource.Icc ? output.HdrIccProfilePath : null)
            : output.ColourSource switch
            {
                ColourProfileSource.Icc => new(ColourProfileSource.Icc, output.IccProfilePath),
                ColourProfileSource.Edid => new(ColourProfileSource.Edid, null),
                _ => new(ColourProfileSource.SRgb, null)
            };

    /// <summary>
    /// What can be picked in the output's current mode: sRGB (SDR only), Built-in (EDID), then the files. None for an output
    /// KDE reports without colour profile support (no <c>iccProfilePath</c>, HDR off).
    /// </summary>
    public static IReadOnlyList<ColourProfileChoice> Choices(KScreenOutput output, IReadOnlyList<string> files)
    {
        if (!output.IccCapable && !output.HdrOn) return [];
        var list = new List<ColourProfileChoice>();
        if (!output.HdrOn) list.Add(new(ColourProfileSource.SRgb, null));
        list.Add(new(ColourProfileSource.Edid, null));
        list.AddRange(files.Select(f => new ColourProfileChoice(ColourProfileSource.Icc, f)));
        var current = Current(output);
        if (current.Source == ColourProfileSource.Icc && IsUsablePath(current.Path) && !list.Any(c => c.Same(current))) list.Add(current);
        return list;
    }

    /// <summary>The kscreen-doctor arguments that switch the output's current mode to <paramref name="choice"/>.</summary>
    public static IReadOnlyList<string> Arguments(KScreenOutput output, ColourProfileChoice choice)
    {
        var hdr = output.HdrOn;
        return choice.Source == ColourProfileSource.Icc
            ? [KScreenCommands.IccProfile(output.Name, choice.Path!, hdr), KScreenCommands.ColourSource(output.Name, ColourProfileSource.Icc, hdr)]
            : [KScreenCommands.ColourSource(output.Name, choice.Source, hdr)];
    }
}

/// <summary>A resolution or refresh change waiting for Keep, being put back, or whose restore failed.</summary>
public sealed record PendingModeChange(string Output, KScreenMode From, KScreenMode To, DateTime DeadlineUtc)
{
    public string Id { get; init; } = "";
    public MonitorChangeState State { get; init; } = MonitorChangeState.Waiting;
    /// <summary>Why putting it back failed (<see cref="MonitorChangeState.Failed"/>), in English for the log.</summary>
    public string? Reason { get; init; }
}

public enum MonitorChangeOutcome { Changed, Unchanged, Failed, NotSupported, Busy }

/// <param name="Pending">A mode change: the one waiting for Keep, or the earlier one that blocks a new change (else null).</param>
public sealed record MonitorChangeResult(MonitorChangeOutcome Outcome, PendingModeChange? Pending = null);

/// <summary>
/// #371 (upstream 2.9.6.2 / 2.9.6.5 Settings › Displays › Monitors) and #373 (upstream 2.9.6.3 G-SYNC on each monitor):
/// reads KDE Plasma's outputs and changes one at a time through <c>kscreen-doctor</c>: resolution and refresh rate, HDR,
/// the colour profile, and adaptive sync (KWin's per-output Adaptive Sync policy, the Linux G-SYNC switch).
/// <para>
/// A resolution or refresh change not kept within <see cref="RevertSeconds"/> goes back by itself (upstream's rule), even
/// when RHI quits, crashes or kscreen-doctor hangs (review r1–r2). Each change has its own id and folder
/// (<see cref="MonitorChangeStore"/>): the record is written and a detached watchdog (<c>RHI --monitor-watchdog
/// &lt;folder&gt;</c>, <see cref="MonitorWatchdog"/>) is started before anything is applied. Keep claims the change, kills that
/// change's watchdog (its pid checked against <c>/proc/&lt;pid&gt;/cmdline</c>), writes <c>kept</c> and deletes the folder.
/// RHI's timer, Revert, start-up recovery and the watchdog put the mode back through <see cref="MonitorRestorer"/>, whose
/// O_EXCL claim belongs to one live process, and which checks the mode afterwards. A new change is refused while any
/// change folder exists (waiting, being put back, or failed: Revert retries, Forget drops it).
/// </para>
/// </summary>
public sealed class MonitorService
{
    /// <summary>Upstream's <c>MonRevertSeconds</c>.</summary>
    public const int RevertSeconds = 15;

    private readonly KScreenDoctorRunner _runner;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<DateTime> _now;
    private readonly Func<string, bool> _startWatchdog;
    private readonly Func<int, string?> _cmdline;
    private readonly Action<int> _kill;
    private readonly Func<int, long?, bool> _isAlive;
    private readonly Func<TimeSpan, Task>? _poll;
    private readonly MonitorChangeStore _store;
    private readonly MonitorRestorer _restorer;
    private readonly ProcessOwner _self;
    private readonly SemaphoreSlim _ops = new(1, 1);
    private readonly object _gate = new();
    private CancellationTokenSource? _timer;

    /// <param name="delay">Waits for the revert time (test seam; default <see cref="Task.Delay(TimeSpan, CancellationToken)"/>).</param>
    /// <param name="store">The change folders (default <c>monitor-change/</c> in RHI's state folder).</param>
    /// <param name="startWatchdog">Starts the detached watchdog for a change folder (test seam). Default: <see cref="StartDetached"/>.</param>
    /// <param name="self">This process as a claim owner (test seam: two services stand for two processes).</param>
    /// <param name="cmdline">A process's <c>/proc/&lt;pid&gt;/cmdline</c>, NULs as spaces (test seam).</param>
    /// <param name="kill">Kills a process (test seam).</param>
    /// <param name="isAlive">Whether a recorded process still runs (test seam over <c>/proc</c>).</param>
    public MonitorService(KScreenDoctorRunner? runner = null, Func<TimeSpan, CancellationToken, Task>? delay = null, Func<DateTime>? now = null,
        MonitorChangeStore? store = null, Func<string, bool>? startWatchdog = null, ProcessOwner? self = null,
        Func<int, string?>? cmdline = null, Action<int>? kill = null, Func<int, long?, bool>? isAlive = null, Func<TimeSpan, Task>? poll = null)
    {
        _poll = poll;
        _runner = runner ?? new KScreenDoctorRunner();
        _delay = delay ?? ((span, token) => Task.Delay(span, token));
        _now = now ?? (() => DateTime.UtcNow);
        _store = store ?? new MonitorChangeStore();
        _startWatchdog = startWatchdog ?? StartDetached;
        _cmdline = cmdline ?? ReadCmdline;
        _kill = kill ?? KillProcess;
        _isAlive = isAlive ?? ((pid, ticks) => RHI.Platform.Linux.Hdr.DisplayModeSwitcher.IsProcessRunning(pid, ticks));
        _self = self ?? ProcessOwner.Self;
        _restorer = new MonitorRestorer(_runner, _store, _self);
    }

    public KScreenDoctorRunner Runner => _runner;

    public MonitorChangeStore Store => _store;

    /// <summary>Raised (on a pool thread) after a change went back by itself or by Revert; true when that worked.</summary>
    public event Action<PendingModeChange, bool>? Reverted;

    /// <summary>The change there is (waiting, being put back or failed), from its folder; null when there is none.</summary>
    public PendingModeChange? Pending
    {
        get
        {
            foreach (var id in _store.Ids())
            {
                var state = _store.State(id);
                if (state is MonitorChangeState.Kept or MonitorChangeState.Restored) continue;
                var record = _store.Load(_store.Folder(id));
                return record is null
                    ? new PendingModeChange("", new("", 0, 0, 0), new("", 0, 0, 0), DateTime.MinValue) { Id = id, State = MonitorChangeState.Failed, Reason = "unreadable record" }
                    : new PendingModeChange(record.Output, record.From.ToMode(), record.To.ToMode(), record.DeadlineUtc)
                    { Id = id, State = state, Reason = state == MonitorChangeState.Failed ? _store.FailureReason(id) : null };
            }
            return null;
        }
    }

    /// <summary>The outputs now, or null when they can't be read (no tool, an error, an answer RHI refuses).</summary>
    public async Task<IReadOnlyList<KScreenOutput>?> ReadAsync(CancellationToken cancellationToken = default)
    {
        try { return await _runner.ReadAsync(cancellationToken).ConfigureAwait(false); }
        catch (Exception ex) when (ex is UnsafeKScreenAnswerException or IOException or InvalidOperationException or TimeoutException
                                       or System.Text.Json.JsonException or System.ComponentModel.Win32Exception)
        {
            AppLog.Warn("displays", "could not read the monitors", ex);
            return null;
        }
    }

    /// <summary>
    /// Switches <paramref name="output"/> to <paramref name="to"/> (by mode id), then waits for <see cref="Keep"/>: without it
    /// the previous mode is put back after <see cref="RevertSeconds"/>, by RHI or, when RHI is gone, by the watchdog.
    /// Refused (<see cref="MonitorChangeOutcome.Busy"/>, with that change) while an earlier change is not finished.
    /// </summary>
    public async Task<MonitorChangeResult> SetModeAsync(KScreenOutput output, KScreenMode to, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(to);
        if (output.Current is not { } from) return new(MonitorChangeOutcome.Failed);
        if (from.Id == to.Id) return new(MonitorChangeOutcome.Unchanged);
        if (!KScreenOutputs.IsModeId(to.Id) || !KScreenOutputs.IsModeId(from.Id)) return new(MonitorChangeOutcome.Failed);
        await _ops.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (Pending is { } earlier) return new(MonitorChangeOutcome.Busy, earlier);
            var record = new MonitorChangeRecord
            {
                Id = Guid.NewGuid().ToString("N"), Output = output.Name, From = SavedMode.Of(from), To = SavedMode.Of(to),
                DeadlineUtc = _now().AddSeconds(RevertSeconds),
            };
            // 1. Recorded, and its watchdog running, before anything changes.
            string folder;
            try { folder = _store.Create(record); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("displays", "could not record the current mode, so it was not changed", ex);
                return new(MonitorChangeOutcome.Failed);
            }
            if (!_startWatchdog(folder))
            {
                AppLog.Warn("displays", "could not start the revert watchdog, so the mode was not changed");
                _store.Delete(record.Id);
                return new(MonitorChangeOutcome.Failed);
            }
            var pending = new PendingModeChange(output.Name, from, to, record.DeadlineUtc) { Id = record.Id };
            // 2. Applied. A failure or a time-out may still have taken effect: put the previous mode back now.
            var result = await _runner.ApplyAsync([KScreenCommands.Mode(output.Name, to.Id)], cancellationToken).ConfigureAwait(false);
            if (!result.Ok)
            {
                AppLog.Warn("displays", $"switching {output.Name} to {to.Name} failed; putting {from.Name} back");
                await RestoreCoreAsync(pending, notify: false).ConfigureAwait(false);
                return new(MonitorChangeOutcome.Failed, Pending);
            }
            var timer = new CancellationTokenSource();
            lock (_gate) _timer = timer;
            _ = RevertWhenDueAsync(pending, timer.Token);
            return new(MonitorChangeOutcome.Changed, pending);
        }
        finally { _ops.Release(); }
    }

    private async Task RevertWhenDueAsync(PendingModeChange pending, CancellationToken token)
    {
        try { await _delay(TimeSpan.FromSeconds(RevertSeconds), token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        if (token.IsCancellationRequested) return;
        await RestoreCoreAsync(pending, notify: true).ConfigureAwait(false);
    }

    /// <summary>
    /// Keeps the change waiting for Keep. It takes the change's claim (so no restorer starts meanwhile; a live one already
    /// restoring wins and Keep is too late), kills its watchdog (only a process whose cmdline names this change's folder, at
    /// the recorded start time), writes <c>kept</c> and deletes the folder. False when nothing is waiting.
    /// </summary>
    public bool Keep()
    {
        if (Pending is not { State: MonitorChangeState.Waiting } pending) return false;
        if (!_store.TryClaim(pending.Id, _self)) return false;
        lock (_gate)
        {
            _timer?.Cancel();
            _timer = null;
        }
        KillWatchdog(pending.Id);
        _store.Finish(pending.Id, MonitorChangeState.Kept);
        AppLog.Current?.Write("displays", $"kept {pending.Output} at {pending.To.Name}");
        return true;
    }

    private void KillWatchdog(string id)
    {
        if (_store.Watchdog(id) is not { } watchdog || !_isAlive(watchdog.Pid, watchdog.StartTicks)) return;
        var folder = _store.Folder(id);
        var cmdline = _cmdline(watchdog.Pid);
        if (cmdline is null || !cmdline.Contains(MonitorWatchdog.Flag, StringComparison.Ordinal) || !cmdline.Contains(folder, StringComparison.Ordinal))
        {
            AppLog.Warn("displays", $"process {watchdog.Pid} is not this change's watchdog; left alone");
            return;
        }
        try { _kill(watchdog.Pid); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException)
        {
            AppLog.Warn("displays", "could not stop the revert watchdog", ex);
        }
    }

    /// <summary>Puts the change back now (Revert, or a retry after a failure). False when it could not be put back.</summary>
    public async Task<bool> RevertNowAsync()
    {
        if (Pending is not { } pending) return false;
        lock (_gate)
        {
            _timer?.Cancel();
            _timer = null;
        }
        return await RestoreCoreAsync(pending, notify: true).ConfigureAwait(false) == MonitorRestoreOutcome.Restored;
    }

    /// <summary>Drops a change whose restore failed (after the user confirmed): its folder goes, the mode stays as it is.</summary>
    public bool Forget()
    {
        if (Pending is not { State: MonitorChangeState.Failed } pending) return false;
        _store.Delete(pending.Id);
        AppLog.Current?.Write("displays", $"forgot the change of {pending.Output} (left at {pending.To.Name})");
        return true;
    }

    private async Task<MonitorRestoreOutcome> RestoreCoreAsync(PendingModeChange pending, bool notify)
    {
        // r3 S11: another process (the watchdog) restoring is waited for; if it dies, the claim is taken and the mode put back
        // here, with readback. Only a restore seen to work raises the success notice.
        var outcome = await _restorer.RestoreToEndAsync(pending.Id, _poll, TimeSpan.FromMinutes(2)).ConfigureAwait(false);
        if (notify && outcome != MonitorRestoreOutcome.Gone) Reverted?.Invoke(pending, outcome == MonitorRestoreOutcome.Restored);
        return outcome;
    }

    /// <summary>
    /// At start-up: every change left behind is finished — kept or restored ones are removed; one waiting, or whose restorer
    /// died mid-way, is put back (by size and refresh rate); a failed one stays for Revert / Forget. Null when there was none.
    /// </summary>
    public async Task<bool?> RecoverAsync(CancellationToken cancellationToken = default)
    {
        bool? result = null;
        foreach (var id in _store.Ids())
        {
            var state = _store.State(id);
            if (state is MonitorChangeState.Kept or MonitorChangeState.Restored) { _store.Delete(id); continue; }
            if (state is MonitorChangeState.Failed or MonitorChangeState.Restoring) { result = false; continue; }
            var outcome = await _restorer.RestoreAsync(id, cancellationToken).ConfigureAwait(false);
            AppLog.Current?.Write("displays", $"a monitor change left behind: {outcome}");
            result = outcome == MonitorRestoreOutcome.Restored && result != false;
        }
        return result;
    }

    /// <summary>
    /// Starts <c>RHI --monitor-watchdog &lt;folder&gt;</c> in a session of its own (<c>setsid</c>), so it outlives RHI: the
    /// AppImage itself when RHI runs from one (its mount goes when RHI exits), else this executable.
    /// </summary>
    public static bool StartDetached(string folder)
    {
        try
        {
            var appImage = Environment.GetEnvironmentVariable("APPIMAGE");
            var exe = appImage is { Length: > 0 } && Path.IsPathRooted(appImage) && File.Exists(appImage) ? appImage : Environment.ProcessPath;
            if (exe is null || !Path.IsPathRooted(exe)) return false;
            var setsid = new[] { "/usr/bin/setsid", "/bin/setsid" }.FirstOrDefault(File.Exists);
            var psi = new System.Diagnostics.ProcessStartInfo(setsid ?? exe) { UseShellExecute = false };
            if (setsid is not null) psi.ArgumentList.Add(exe);
            psi.ArgumentList.Add(MonitorWatchdog.Flag);
            psi.ArgumentList.Add(folder);
            using var process = System.Diagnostics.Process.Start(psi);
            return process is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            AppLog.Warn("displays", "could not start the revert watchdog", ex);
            return false;
        }
    }

    private static string? ReadCmdline(int pid)
    {
        try { return File.ReadAllText($"/proc/{pid.ToString(System.Globalization.CultureInfo.InvariantCulture)}/cmdline").Replace('\0', ' '); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static void KillProcess(int pid)
    {
        using var process = System.Diagnostics.Process.GetProcessById(pid);
        process.Kill();
    }

    /// <summary>Turns HDR on or off for this output alone.</summary>
    public Task<MonitorChangeResult> SetHdrAsync(KScreenOutput output, bool on, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!output.HdrCapable) return Task.FromResult(new MonitorChangeResult(MonitorChangeOutcome.NotSupported));
        if (output.HdrOn == on) return Task.FromResult(new MonitorChangeResult(MonitorChangeOutcome.Unchanged));
        return ApplyAsync([KScreenCommands.Hdr(output.Name, on)], cancellationToken);
    }

    /// <summary>Switches the colour profile of the output's current mode (HDR when HDR is on).</summary>
    public Task<MonitorChangeResult> SetColourProfileAsync(KScreenOutput output, ColourProfileChoice choice, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(choice);
        if (choice.Source == ColourProfileSource.Icc && !ColourProfiles.IsUsablePath(choice.Path))
            return Task.FromResult(new MonitorChangeResult(MonitorChangeOutcome.Failed));
        if ((choice.Source == ColourProfileSource.SRgb && output.HdrOn) || (!output.IccCapable && !output.HdrOn))
            return Task.FromResult(new MonitorChangeResult(MonitorChangeOutcome.NotSupported));
        if (ColourProfiles.Current(output).Same(choice)) return Task.FromResult(new MonitorChangeResult(MonitorChangeOutcome.Unchanged));
        return ApplyAsync(ColourProfiles.Arguments(output, choice), cancellationToken);
    }

    /// <summary>#373: KWin's Adaptive Sync policy for the output (Never / Automatic / Always), applied at once.</summary>
    public Task<MonitorChangeResult> SetVrrAsync(KScreenOutput output, VrrPolicy policy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!output.VrrCapable) return Task.FromResult(new MonitorChangeResult(MonitorChangeOutcome.NotSupported));
        if (output.Vrr == policy) return Task.FromResult(new MonitorChangeResult(MonitorChangeOutcome.Unchanged));
        return ApplyAsync([KScreenCommands.Vrr(output.Name, policy)], cancellationToken);
    }

    private async Task<MonitorChangeResult> ApplyAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var result = await _runner.ApplyAsync(arguments, cancellationToken).ConfigureAwait(false);
        return new(result.Ok ? MonitorChangeOutcome.Changed : MonitorChangeOutcome.Failed);
    }
}
