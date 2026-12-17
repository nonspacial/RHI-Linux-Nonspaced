using System.Runtime.InteropServices;
using System.Text;

namespace RHI.Platform.Linux.Overlay;

/// <summary>One process as <c>/proc/&lt;pid&gt;/stat</c> shows it: its parent, state letter, start time (clock ticks since boot) and name.</summary>
public readonly record struct ProcessEntry(int Pid, int ParentPid, char State, ulong StartTime, string Name);

/// <summary>
/// w15/overlay (#315): the processes the RHI overlay looks at, read from <c>/proc</c>. Behind an interface so the pause
/// rules can be tested on a made-up table; <see cref="LinuxProcessTable"/> is the real one.
/// </summary>
public interface IProcessTable
{
    /// <summary>The process now, or null when it is gone (or can't be read).</summary>
    ProcessEntry? Get(int pid);
    /// <summary>Whether a process has this number now, also when its details can't be read (council r1: gone is not unreadable).</summary>
    bool Exists(int pid) => Get(pid) is not null;

    /// <summary>Every process that can be read now.</summary>
    IReadOnlyList<ProcessEntry> All();

    /// <summary>The process's command line (its arguments), empty when it can't be read.</summary>
    IReadOnlyList<string> CommandLine(int pid);

    /// <summary>
    /// Sends <paramref name="signal"/> to the process <paramref name="entry"/> describes, and only to it (fix round 1, S2): a
    /// pidfd is opened, the process's start time checked while it is held, and the signal sent through it, so a number the
    /// kernel gave to another program meanwhile is never signalled. False when it is gone, changed, or the kernel refused.
    /// </summary>
    bool SignalIfSame(ProcessEntry entry, int signal);
}

/// <summary>The Linux signal numbers the pause uses (x86-64 and arm64 share them).</summary>
public static class ProcessSignals
{
    public const int Continue = 18; // SIGCONT
    public const int Stop = 19;     // SIGSTOP
}

/// <summary>The real <c>/proc</c>, and signals through pidfds (<c>pidfd_open</c>, <c>pidfd_send_signal</c>).</summary>
public sealed class LinuxProcessTable : IProcessTable
{
    public static readonly LinuxProcessTable Instance = new();

    // pidfd_open(2) and pidfd_send_signal(2): Linux 5.3 / 5.1; the same numbers on every architecture (the common table).
    private const long SysPidfdOpen = 434, SysPidfdSendSignal = 424;

    [DllImport("libc", SetLastError = true, EntryPoint = "syscall")]
    private static extern int SyscallPidfdOpen(long number, int pid, uint flags);

    [DllImport("libc", SetLastError = true, EntryPoint = "syscall")]
    private static extern int SyscallPidfdSendSignal(long number, int pidfd, int signal, IntPtr info, uint flags);

    [DllImport("libc", SetLastError = true, EntryPoint = "close")]
    private static extern int Close(int fd);

    /// <summary>A pidfd for <paramref name="pid"/> when it is still the process that started at <paramref name="startTime"/>, else -1.</summary>
    public static int OpenIfSame(int pid, ulong startTime)
    {
        if (pid <= 0) return -1;
        int fd;
        try { fd = SyscallPidfdOpen(SysPidfdOpen, pid, 0); }
        catch (EntryPointNotFoundException) { return -1; }
        if (fd < 0) return -1;
        // Held, the pidfd keeps naming this process: a start time that matches now is the recorded process.
        if (Instance.Get(pid)?.StartTime != startTime) { Close(fd); return -1; }
        return fd;
    }

    public static void CloseFd(int fd) { if (fd >= 0) Close(fd); }

    public ProcessEntry? Get(int pid)
    {
        if (pid <= 0) return null;
        try { return Parse(pid, File.ReadAllText($"/proc/{pid}/stat")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public bool Exists(int pid) => pid > 0 && Directory.Exists($"/proc/{pid}");

    public IReadOnlyList<ProcessEntry> All()
    {
        var list = new List<ProcessEntry>();
        IEnumerable<string> dirs;
        try { dirs = Directory.EnumerateDirectories("/proc"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return list; }
        foreach (var dir in dirs)
            if (int.TryParse(Path.GetFileName(dir), out var pid) && Get(pid) is { } entry) list.Add(entry);
        return list;
    }

    public IReadOnlyList<string> CommandLine(int pid)
    {
        try
        {
            var bytes = File.ReadAllBytes($"/proc/{pid}/cmdline");
            return Encoding.UTF8.GetString(bytes).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    public bool SignalIfSame(ProcessEntry entry, int signal)
    {
        var fd = OpenIfSame(entry.Pid, entry.StartTime);
        if (fd < 0) return false;
        try { return SyscallPidfdSendSignal(SysPidfdSendSignal, fd, signal, IntPtr.Zero, 0) == 0; }
        finally { Close(fd); }
    }

    /// <summary>
    /// Reads one <c>stat</c> line. The name is in brackets and may hold spaces or brackets itself, so the fields are read
    /// after the last ')': state (field 3), parent (4) and start time (22).
    /// </summary>
    public static ProcessEntry? Parse(int pid, string stat)
    {
        var open = stat.IndexOf('(');
        var close = stat.LastIndexOf(')');
        if (open < 0 || close < open) return null;
        var name = stat[(open + 1)..close];
        var fields = stat[(close + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 20 || fields[0].Length != 1) return null;
        if (!int.TryParse(fields[1], out var parent) || !ulong.TryParse(fields[19], out var start)) return null;
        return new ProcessEntry(pid, parent, fields[0][0], start, name);
    }
}
