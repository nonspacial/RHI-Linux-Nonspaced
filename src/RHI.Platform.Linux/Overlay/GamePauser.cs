using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using RHI.Core.Deployment;
using RHI.Core.Services;
using RHI.Platform.Linux.Paths;

namespace RHI.Platform.Linux.Overlay;

/// <summary>What <see cref="GamePauser.Pause"/> did.</summary>
public enum PauseOutcome
{
    Paused,
    /// <summary>A game is paused already (one at a time).</summary>
    AlreadyPaused,
    /// <summary>
    /// An earlier pause's resume is still owed (its SIGCONT failed and the process is still the same and stopped): nothing new
    /// is paused until it is resolved (Sol round 3, S18). The overlay says so.
    /// </summary>
    ResumePending,
    /// <summary>None of the game's processes runs inside its launch's tree.</summary>
    NotRunning,
    /// <summary>The record could not be written, so nothing was stopped (a crash could not be undone without it).</summary>
    NoRecord,
    /// <summary>The kernel refused every stop (not RHI's user's processes).</summary>
    Refused,
}

/// <summary>
/// One pause's record (fix round 1, S1): its owner — the RHI that paused, by PID, start time and a random id — and each
/// paused process with its start time. Every pause has its own file in <see cref="GamePauser.DefaultFolder"/>, so two RHI
/// instances never touch each other's: plain lines, <c>owner &lt;pid&gt; &lt;start&gt; &lt;id&gt;</c> then
/// <c>&lt;pid&gt; &lt;start&gt;</c> per process.
/// </summary>
public sealed record PauseRecord(int OwnerPid, ulong OwnerStart, string Token, IReadOnlyList<(int Pid, ulong Start)> Processes)
{
    public string ToText()
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"owner {OwnerPid} {OwnerStart} {Token}\n");
        foreach (var (pid, start) in Processes) text.Append(CultureInfo.InvariantCulture, $"{pid} {start}\n");
        return text.ToString();
    }

    /// <summary>A record's text; also the one file earlier builds wrote (<c>rhi &lt;pid&gt; &lt;start&gt;</c>). Null when it isn't one.</summary>
    public static PauseRecord? Parse(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0) return null;
        var head = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (head.Length is < 3 or > 4 || head[0] is not ("owner" or "rhi") || !int.TryParse(head[1], NumberStyles.None, CultureInfo.InvariantCulture, out var owner)
            || !ulong.TryParse(head[2], NumberStyles.None, CultureInfo.InvariantCulture, out var ownerStart)) return null;
        var list = new List<(int, ulong)>();
        foreach (var line in lines.Skip(1))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) && pid > 1
                && ulong.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var start))
                list.Add((pid, start));
        }
        return new PauseRecord(owner, ownerStart, head.Length == 4 ? head[3] : "", list);
    }

    public static PauseRecord? Read(string path)
    {
        try { return Parse(File.ReadAllText(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>
/// w15/overlay (#315, upstream 2.9.3+ <c>GamePauser</c>, Settings › RHI overlay › Pause the game while open): freezes the
/// game while the overlay is open. Upstream calls NtSuspendProcess on the game; on Linux the game's processes — inside its
/// launch's own tree (<see cref="GameProcessTree"/>) — get SIGSTOP and, when the overlay closes, SIGCONT, each through a pidfd
/// checked by the process's start time (<see cref="IProcessTable.SignalIfSame"/>).
/// Every way out resumes the game: <see cref="Resume"/> on close, Esc / B and RHI quitting; RHI's exit hook and the UI's
/// terminating-exception hook; and, for a crash or a kill RHI can't run code for, this pause's own record written before
/// the first stop, which a watchdog (RHI's own binary in its watchdog mode, <see cref="PauseWatchdog"/>) started with the
/// pause acts on as soon as RHI is gone, and which the next start of any RHI reads too (<see cref="ResumeLeftovers"/>).
/// One game at a time per RHI; safe to call from any thread.
/// </summary>
public sealed class GamePauser
{
    private readonly IProcessTable _table;
    private readonly string _folder;
    private readonly int _ownPid;
    private readonly Func<string, ProcessStartInfo?>? _watchdogStart;
    private readonly object _gate = new();
    private List<ProcessEntry> _paused = [];
    private bool _resumeOwed; // a Resume left processes it could not continue (S11): _paused holds them
    private string? _record;
    private Process? _watcher;
    private bool _hooked;

    /// <param name="folder">Where this RHI's pause records go (one file per pause).</param>
    /// <param name="ownPid">RHI's process (the watchdog waits for it to go); never stopped, nor what it runs under.</param>
    /// <param name="watchdogStart">The watchdog's command for a record (null: no watchdog, the next start still reads it).</param>
    public GamePauser(string folder, IProcessTable? table = null, int? ownPid = null, Func<string, ProcessStartInfo?>? watchdogStart = null)
    {
        _folder = folder;
        _table = table ?? LinuxProcessTable.Instance;
        _ownPid = ownPid ?? Environment.ProcessId;
        _watchdogStart = watchdogStart;
    }

    /// <summary>The records' folder in RHI's state folder.</summary>
    public static string DefaultFolder => Path.Combine(LinuxPaths.RhiState, "overlay-pauses");

    /// <summary>The one file builds before fix round 1 wrote (read by <see cref="ResumeLeftovers"/>).</summary>
    public static string LegacyRecordPath => Path.Combine(LinuxPaths.RhiState, "overlay-paused.txt");

    /// <summary>The record of the pause now (null when nothing is paused).</summary>
    public string? RecordPath { get { lock (_gate) return _record; } }

    public bool IsPaused { get { lock (_gate) return _paused.Count > 0; } }

    public IReadOnlyList<ProcessEntry> Paused { get { lock (_gate) return _paused.ToList(); } }

    /// <summary>The watchdog's process id while one runs (tests).</summary>
    internal int? WatchdogPid { get { lock (_gate) return _watcher is { HasExited: false } w ? w.Id : null; } }

    /// <summary>
    /// Freezes the game whose executable is <paramref name="executablePath"/>, inside its launch's tree (RHI's own children,
    /// and Steam's reaper for <paramref name="steamAppId"/>). The caller has checked RHI launched it and sees it running.
    /// </summary>
    public PauseOutcome Pause(string? executablePath, int? steamAppId = null)
    {
        lock (_gate)
        {
            if (_paused.Count > 0 && !_resumeOwed) return PauseOutcome.AlreadyPaused;
            if (_resumeOwed)
            {
                // Sol round 3 (S18): try the owed resume again first. Gone, reused or running again counts as resolved
                // (Continue); only a process still the same and stopped keeps it owed.
                var left = _paused.Where(e => !Continue(_table, e)).ToList();
                if (left.Count > 0)
                {
                    _paused = left;
                    if (_record is { } owed) WriteRecord(owed, left);
                    AppLog.Warn("overlay", $"Not paused: {left.Count} process(es) of the last pause still could not be resumed");
                    return PauseOutcome.ResumePending;
                }
                Resolved();
            }
            HookExit();
            // Council r1: a process stopped before the pause (a debugger, job control) is not RHI's to stop or to continue
            var tree = GameProcessTree.Find(_table, executablePath, _ownPid, steamAppId).Where(e => !IsStopped(e)).ToList();
            if (tree.Count == 0) return PauseOutcome.NotRunning;
            var record = Path.Combine(_folder, $"{_ownPid.ToString(CultureInfo.InvariantCulture)}-{Guid.NewGuid():N}.txt");
            if (!WriteRecord(record, tree)) return PauseOutcome.NoRecord;
            _record = record;
            StartWatchdog(record);
            var stopped = tree.Where(e => _table.SignalIfSame(e, ProcessSignals.Stop)).ToList();
            // A process the game started while the others were being stopped: one more look under what is stopped now.
            var more = GameProcessTree.Find(_table, executablePath, _ownPid, steamAppId).Where(e => !IsStopped(e) && stopped.All(s => s.Pid != e.Pid)).ToList();
            if (more.Count > 0 && WriteRecord(record, stopped.Concat(more).ToList()))
                stopped.AddRange(more.Where(e => _table.SignalIfSame(e, ProcessSignals.Stop)));
            if (stopped.Count == 0)
            {
                DeleteRecord();
                AppLog.Warn("overlay", "The game's processes could not be paused (the kernel refused)");
                return PauseOutcome.Refused;
            }
            _paused = stopped;
            WriteRecord(record, stopped);
            AppLog.Warn("overlay", "Game paused: " + string.Join(", ", stopped.Select(p => $"{p.Name} ({p.Pid})")));
            return PauseOutcome.Paused;
        }
    }

    /// <summary>
    /// Unfreezes the paused game, if any. Safe to call any number of times, from any thread. A process whose SIGCONT failed
    /// while it is still the same stopped process stays paused here and in the record: every later Resume (the next close,
    /// RHI's exit hooks) tries it again, the watchdog and the next start too, and <see cref="Pause"/> refuses a new pause
    /// (<see cref="PauseOutcome.AlreadyPaused"/>) until it is resolved.
    /// </summary>
    public void Resume()
    {
        lock (_gate)
        {
            if (_paused.Count == 0) return;
            // What was stopped last goes on first; the deepest match (the game) last, once its helpers run.
            var left = Enumerable.Reverse(_paused).Where(e => !Continue(_table, e)).Reverse().ToList();
            AppLog.Warn("overlay", "Game resumed: " + string.Join(", ", _paused.Select(p => p.Pid))
                + (left.Count > 0 ? $" ({left.Count} could not be resumed: kept for the next try)" : ""));
            if (left.Count > 0)
            {
                // Sol round 2 (S11): still owed a resume. It stays this pauser's (tried again on every later Resume, on exit
                // and before the next pause), its record and watchdog stay, and no new pause replaces them until resolved.
                _paused = left;
                _resumeOwed = true;
                if (_record is { } record) WriteRecord(record, left);
                return;
            }
            Resolved();
        }
    }

    // Nothing owed any more: the record and its watchdog go.
    private void Resolved()
    {
        _paused = [];
        _resumeOwed = false;
        DeleteRecord();
        StopWatchdog();
    }

    private static bool IsStopped(ProcessEntry entry) => entry.State is 'T' or 't';

    /// <summary>
    /// SIGCONT to a recorded process; true when it was sent, or the process is gone or its number another program's now
    /// (nothing left to do); false keeps the duty. Council r1: sent whatever state the process shows, since a stop RHI sent
    /// may not show as 'T' yet (a process in 'D' takes it when it wakes) and SIGCONT discards a pending stop (to a running
    /// process it does nothing); a process whose state can't be read, or that the kernel refused, keeps the duty.
    /// </summary>
    internal static bool Continue(IProcessTable table, ProcessEntry entry)
    {
        if (table.SignalIfSame(entry, ProcessSignals.Continue)) return true;
        if (table.Get(entry.Pid) is { } now) return now.StartTime != entry.StartTime; // another program now: done; the same: refused
        return !table.Exists(entry.Pid); // gone: done; there but unreadable: kept
    }

    /// <summary>
    /// At start (and in the watchdog): resumes what a record names when its owner is gone, the processes still the same and
    /// stopped; a record of an RHI that still runs (another instance) is left to it. Each record is handled on its own:
    /// done ones are removed, ones with a process that could not be resumed keep it. Returns how many processes were resumed.
    /// </summary>
    public static int ResumeLeftovers(string folder, IProcessTable? table = null, int? ownPid = null, string? legacyRecord = null)
    {
        table ??= LinuxProcessTable.Instance;
        var self = ownPid ?? Environment.ProcessId;
        var files = new List<string>();
        try { if (Directory.Exists(folder)) files.AddRange(Directory.EnumerateFiles(folder, "*.txt")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("overlay", "Pause records not read", ex); }
        if (legacyRecord is not null && File.Exists(legacyRecord)) files.Add(legacyRecord);
        var resumed = 0;
        foreach (var file in files)
        {
            if (PauseRecord.Read(file) is not { } record) continue;
            if (record.OwnerPid != self && table.Get(record.OwnerPid) is { } owner && owner.StartTime == record.OwnerStart) continue;
            resumed += ResumeRecord(file, record, table);
        }
        if (resumed > 0) AppLog.Warn("overlay", $"Resumed {resumed} game process(es) RHI left paused when it closed unexpectedly");
        return resumed;
    }

    /// <summary>Resumes one record's processes; removes the record when nothing is left, else keeps what failed.</summary>
    internal static int ResumeRecord(string file, PauseRecord record, IProcessTable table)
    {
        var resumed = 0;
        var left = new List<(int, ulong)>();
        foreach (var (pid, start) in record.Processes)
        {
            var entry = new ProcessEntry(pid, 0, 'T', start, "");
            var stopped = table.Get(pid) is { State: 'T' or 't' } now && now.StartTime == start;
            if (!Continue(table, entry)) left.Add((pid, start));
            else if (stopped) resumed++;
        }
        try
        {
            if (left.Count == 0) File.Delete(file);
            else AtomicFile.WriteStoreFile(file, Encoding.UTF8.GetBytes((record with { Processes = left }).ToText()), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("overlay", "Pause record not updated", ex); }
        return resumed;
    }

    /// <summary>Resume when RHI's process ends normally (quit, SIGTERM); a terminating exception reaches Resume through the UI's hook.</summary>
    private void HookExit()
    {
        if (_hooked) return;
        _hooked = true;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Resume();
    }

    private bool WriteRecord(string path, IReadOnlyList<ProcessEntry> processes)
    {
        // Without RHI's own start time the watchdog could not tell RHI is still there: no record, no pause.
        if (_table.Get(_ownPid) is not { } own) return false;
        var token = Path.GetFileNameWithoutExtension(path);
        var record = new PauseRecord(_ownPid, own.StartTime, token, processes.Select(p => (p.Pid, p.StartTime)).ToList());
        try
        {
            AtomicFile.WriteStoreFile(path, Encoding.UTF8.GetBytes(record.ToText()), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("overlay", "Could not write the pause record: the game is not paused", ex);
            return false;
        }
    }

    private void DeleteRecord()
    {
        var record = _record;
        _record = null;
        if (record is null) return;
        try { File.Delete(record); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("overlay", "Could not remove the pause record", ex); }
    }

    private void StartWatchdog(string record)
    {
        if (_watchdogStart?.Invoke(record) is not { } start) return;
        try
        {
            StopWatchdog();
            _watcher = Process.Start(start);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AppLog.Warn("overlay", "Could not start the pause watchdog (the next start still reads the record)", ex);
        }
    }

    private void StopWatchdog()
    {
        var watcher = _watcher;
        _watcher = null;
        if (watcher is null) return;
        try { if (!watcher.HasExited) watcher.Kill(); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        watcher.Dispose();
    }
}

/// <summary>
/// The pause's watchdog (fix round 1, S2/C11): RHI's own binary started with <see cref="Flag"/> and one record. It opens a
/// pidfd for the record's owner (checked by start time) and waits on it; when the owner ends — however it ends — it resumes
/// the record's processes through pidfds (<see cref="GamePauser.ResumeRecord"/>), keeping any it could not. It ends by itself
/// once the record is gone (a normal resume). No shell and no <c>kill</c> by number.
/// </summary>
public static class PauseWatchdog
{
    public const string Flag = "--rhi-overlay-watchdog";

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd { public int Fd; public short Events; public short Revents; }

    [DllImport("libc", SetLastError = true)]
    private static extern int poll(ref PollFd fds, ulong count, int timeout);

    private const short PollIn = 1;

    /// <summary>The watchdog command for a record, from RHI's own binary (<c>dotnet RHI.dll</c> when RHI runs under dotnet).</summary>
    public static ProcessStartInfo? CommandFor(string record, string? processPath, string? entryAssembly)
    {
        if (string.IsNullOrEmpty(processPath)) return null;
        var start = new ProcessStartInfo(processPath) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(processPath) == "dotnet")
        {
            if (string.IsNullOrEmpty(entryAssembly)) return null;
            start.ArgumentList.Add(entryAssembly);
        }
        start.ArgumentList.Add(Flag);
        start.ArgumentList.Add(record);
        return start;
    }

    /// <summary>Runs until the record is gone or its owner has ended (then resumes it). Returns the exit code.</summary>
    public static int Run(string record, IProcessTable? table = null)
    {
        table ??= LinuxProcessTable.Instance;
        if (PauseRecord.Read(record) is not { } first) return 0;
        var owner = LinuxProcessTable.OpenIfSame(first.OwnerPid, first.OwnerStart); // -1: the owner is gone already
        try
        {
            while (File.Exists(record))
            {
                var ended = owner < 0;
                if (!ended)
                {
                    var fd = new PollFd { Fd = owner, Events = PollIn };
                    ended = poll(ref fd, 1, 1000) > 0 && (fd.Revents & PollIn) != 0; // a pidfd reads as ready once the process exits
                }
                if (!ended) continue;
                if (PauseRecord.Read(record) is { } now) GamePauser.ResumeRecord(record, now, table);
                return 0;
            }
            return 0;
        }
        finally { LinuxProcessTable.CloseFd(owner); }
    }
}
