using System.Globalization;
using System.Text.Json;
using RHI.Core.Services;
using RHI.Platform.Linux.Paths;

namespace RHI.Platform.Linux.Displays;

/// <summary>A mode as saved with a change: its id then, and what identifies it later (size and refresh rate).</summary>
public sealed record SavedMode(string Id, int Width, int Height, double RefreshHz)
{
    public static SavedMode Of(KScreenMode mode) => new(mode.Id, mode.Width, mode.Height, mode.RefreshHz);

    public KScreenMode ToMode() => new(Id, Width, Height, RefreshHz);

    /// <summary>Same size and a refresh rate within ±0.5 Hz.</summary>
    public bool Matches(KScreenMode mode) => mode.Width == Width && mode.Height == Height && Math.Abs(mode.RefreshHz - RefreshHz) <= 0.5;
}

/// <summary>One resolution or refresh change: <c>record.json</c> in its own folder (<see cref="MonitorChangeStore"/>).</summary>
public sealed record MonitorChangeRecord
{
    public string Id { get; init; } = "";
    public string Output { get; init; } = "";
    public SavedMode From { get; init; } = new("", 0, 0, 0);
    public SavedMode To { get; init; } = new("", 0, 0, 0);
    public DateTime DeadlineUtc { get; init; }

    /// <summary>A record in a shape RHI writes.</summary>
    public bool IsValid() => MonitorChangeStore.IsId(Id) && KScreenOutputs.IsOutputName(Output) && KScreenOutputs.IsModeId(From.Id) && KScreenOutputs.IsModeId(To.Id)
                             && From.Width is > 0 and < 100000 && From.Height is > 0 and < 100000 && From.RefreshHz is > 0 and < 10000;
}

/// <summary>Where a change is (durable: each is a file in the change's folder).</summary>
public enum MonitorChangeState
{
    /// <summary>Applied, waiting for Keep (or about to be put back).</summary>
    Waiting,
    /// <summary>A live process (<c>restoring</c>: its pid and start time) is putting the previous mode back.</summary>
    Restoring,
    /// <summary>Putting it back did not work (<c>failed</c>, with the reason): Revert can retry, Forget drops it.</summary>
    Failed,
    /// <summary>Kept (<c>kept</c>); the folder goes next.</summary>
    Kept,
    /// <summary>Put back and checked (<c>restored</c>); the folder goes next.</summary>
    Restored
}

/// <summary>A process by pid and <c>/proc/&lt;pid&gt;/stat</c> start time, so a reused pid is never taken for it.</summary>
public readonly record struct ProcessOwner(int Pid, long? StartTicks)
{
    public static ProcessOwner Self => new(Environment.ProcessId, RHI.Platform.Linux.Hdr.DisplayModeSwitcher.ProcessStartTicks(Environment.ProcessId));

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Pid} {StartTicks}");

    public static ProcessOwner? Parse(string? text)
    {
        var parts = (text ?? "").Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var pid)) return null;
        return new ProcessOwner(pid, long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) ? ticks : null);
    }
}

/// <summary>
/// #371 (review r2): each resolution or refresh change has its own id and folder, <c>monitor-change/&lt;id&gt;/</c> in RHI's state
/// folder: <c>record.json</c>, <c>watchdog.pid</c> (the detached watchdog's pid and start time), and its state as files —
/// <c>restoring</c> (created with O_EXCL by whoever puts the mode back, holding its pid and start time; taken over only
/// once that process is gone), <c>failed</c> (the reason), <c>kept</c>, <c>restored</c>. Nothing is shared between changes,
/// and a watchdog only ever touches its own folder.
/// </summary>
public sealed class MonitorChangeStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly Func<int, long?, bool> _isAlive;

    /// <param name="isAlive">Whether a recorded process still runs (pid, start ticks); test seam over <c>/proc</c>.</param>
    public MonitorChangeStore(string? root = null, Func<int, long?, bool>? isAlive = null)
    {
        Root = root ?? Path.Combine(LinuxPaths.RhiState, "monitor-change");
        _isAlive = isAlive ?? ((pid, ticks) => RHI.Platform.Linux.Hdr.DisplayModeSwitcher.IsProcessRunning(pid, ticks));
    }

    public string Root { get; }

    public static bool IsId(string? id) => id is { Length: 32 } && id.All(char.IsAsciiHexDigitLower);

    public string Folder(string id) => IsId(id) ? Path.Combine(Root, id) : throw new ArgumentException("Not a change id.", nameof(id));

    private string FileOf(string id, string name) => Path.Combine(Folder(id), name);

    /// <summary>Creates the change's folder and record (the folder must not exist yet).</summary>
    public string Create(MonitorChangeRecord record)
    {
        if (!record.IsValid()) throw new ArgumentException("Not a change RHI writes.", nameof(record));
        Directory.CreateDirectory(Root);
        var folder = Folder(record.Id);
        Directory.CreateDirectory(folder);
        WriteNew(Path.Combine(folder, "record.json"), JsonSerializer.Serialize(record, Options));
        return folder;
    }

    /// <summary>The record in <paramref name="folder"/> (a folder of this store), or null.</summary>
    public MonitorChangeRecord? Load(string folder)
    {
        try
        {
            var record = JsonSerializer.Deserialize<MonitorChangeRecord>(File.ReadAllText(Path.Combine(folder, "record.json")), Options);
            return record is not null && record.IsValid() && string.Equals(Path.GetFullPath(Folder(record.Id)), Path.GetFullPath(folder), StringComparison.Ordinal)
                ? record : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
    }

    /// <summary>Every change folder there is (ids only; a folder with an unreadable record counts too, as "something's there").</summary>
    public IReadOnlyList<string> Ids()
    {
        try
        {
            return Directory.Exists(Root)
                ? Directory.EnumerateDirectories(Root).Select(Path.GetFileName).OfType<string>().Where(IsId).Order(StringComparer.Ordinal).ToArray()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    public MonitorChangeState State(string id)
    {
        if (File.Exists(FileOf(id, "kept"))) return MonitorChangeState.Kept;
        if (File.Exists(FileOf(id, "restored"))) return MonitorChangeState.Restored;
        // r3 S7: a claim whose owner can't be read is never taken as proof that it is dead.
        if (File.Exists(FileOf(id, ClaimName)) && (ClaimOwner(id) is not { } owner || _isAlive(owner.Pid, owner.StartTicks)))
            return MonitorChangeState.Restoring;
        if (File.Exists(FileOf(id, "failed"))) return MonitorChangeState.Failed;
        return MonitorChangeState.Waiting; // also a claim whose owner is gone (a crash mid-restore): to be finished
    }

    public string? FailureReason(string id) => Read(FileOf(id, "failed"));

    public ProcessOwner? ClaimOwner(string id) => ProcessOwner.Parse(Read(FileOf(id, ClaimName)));

    private const string ClaimName = "restoring";

    /// <summary>
    /// Claims the restore (review r3). Every create and removal of <c>restoring</c> happens under the change's
    /// <c>claim.lock</c> (an exclusive flock, which the kernel lets go when its holder dies), so taking over a stale claim is
    /// serialised. The claim is published whole: written to a temporary file in the folder, then <c>link(2)</c>ed to
    /// <c>restoring</c>, which fails if one exists. A claim whose owner is gone is taken over (re-read under the lock just
    /// before it is removed, so a replacement is never deleted); one whose owner runs, or can't be read, never is. The earlier
    /// <c>failed</c> goes first, checked gone, then the claim is published (S8), so a retry whose owner dies, even mid-claim,
    /// reads as unfinished, not failed. False when
    /// another process holds it (or the lock), or the change is kept or gone.
    /// </summary>
    public bool TryClaim(string id, ProcessOwner owner) => WithClaimLock(id, () =>
    {
        if (!Directory.Exists(Folder(id)) || File.Exists(FileOf(id, "kept"))) return false;
        var path = FileOf(id, ClaimName);
        if (File.Exists(path))
        {
            var text = Read(path);
            if (ProcessOwner.Parse(text) is not { } holder) return false; // unreadable: wait, never assume it's dead
            if (holder == owner || _isAlive(holder.Pid, holder.StartTicks)) return false;
            if (Read(path) != text) return false; // not the same claim any more
            TryDelete(path);
        }
        // r4 S8: the earlier failure goes first, and is checked gone, before the claim is published: a crash between the two
        // leaves an unfinished change (no claim, no failure), never a dead claim beside "failed".
        var failed = FileOf(id, "failed");
        TryDelete(failed);
        if (File.Exists(failed)) return false;
        BetweenClaimSteps?.Invoke();
        return Publish(path, owner + "\n" + DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture) + "\n");
    }, busy: false);

    /// <summary>Test seam: runs between the two steps of a claim (a crash there must leave the change recoverable).</summary>
    internal Action? BetweenClaimSteps { get; init; }

    /// <summary>Lets go of the claim, only when <paramref name="owner"/> holds it.</summary>
    public void Release(string id, ProcessOwner owner) => WithClaimLock(id, () =>
    {
        var path = FileOf(id, ClaimName);
        if (ProcessOwner.Parse(Read(path)) == owner) TryDelete(path);
        return true;
    }, busy: false);

    public void MarkFailed(string id, string reason, ProcessOwner owner)
    {
        TryWrite(FileOf(id, "failed"), reason);
        Release(id, owner);
    }

    /// <summary>Runs <paramref name="body"/> holding the change's <c>claim.lock</c> (waits up to about 2 s for it).</summary>
    private T WithClaimLock<T>(string id, Func<T> body, T busy)
    {
        var lockPath = FileOf(id, "claim.lock");
        for (var attempt = 0; attempt < 100; attempt++)
        {
            FileStream stream;
            try { stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); } // flock(LOCK_EX)
            catch (IOException) when (Directory.Exists(Folder(id)) && File.Exists(lockPath))
            {
                Thread.Sleep(20); // another process holds it
                continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return busy; } // the folder is gone
            using (stream) return body();
        }
        return busy;
    }

    /// <summary>Writes a whole file, then links it into place; false when <paramref name="path"/> exists already.</summary>
    private static bool Publish(string path, string text)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(text);
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            return Libc.link(temp, path) == 0; // EEXIST when there is one
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        {
            AppLog.Warn("displays", $"could not publish {path}", ex);
            return false;
        }
        finally { TryDelete(temp); }
    }

    private static class Libc
    {
        [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)]
        public static extern int link([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPUTF8Str)] string oldPath,
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPUTF8Str)] string newPath);
    }

    /// <summary>Writes the end state (<c>kept</c> / <c>restored</c>), then deletes the folder.</summary>
    public void Finish(string id, MonitorChangeState state)
    {
        TryWrite(FileOf(id, state == MonitorChangeState.Kept ? "kept" : "restored"), DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        Delete(id);
    }

    public void Delete(string id)
    {
        try { Directory.Delete(Folder(id), recursive: true); } // only this change's own files are in it
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("displays", $"could not remove the monitor change {id}", ex); }
    }

    public void WriteWatchdog(string id, ProcessOwner owner) => TryWrite(FileOf(id, "watchdog.pid"), owner.ToString());

    public ProcessOwner? Watchdog(string id) => ProcessOwner.Parse(Read(FileOf(id, "watchdog.pid")));

    private static void WriteNew(string path, string text)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None); // O_EXCL
        using var writer = new StreamWriter(stream);
        writer.Write(text);
    }

    private static void TryWrite(string path, string text)
    {
        try { File.WriteAllText(path, text); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("displays", $"could not write {path}", ex); }
    }

    private static string? Read(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

public enum MonitorRestoreOutcome
{
    /// <summary>Put back and checked; the folder is gone.</summary>
    Restored,
    /// <summary>Did not work (the reason is in <c>failed</c>); the change stays for a retry.</summary>
    Failed,
    /// <summary>Another live process is putting it back now.</summary>
    InProgress,
    /// <summary>Nothing to do: kept, already restored, or gone.</summary>
    Gone
}

/// <summary>
/// #371 (review r2): puts one change's previous mode back — for RHI's timer, Revert, start-up recovery and the detached
/// watchdog alike. It claims the change, finds the previous mode in a fresh read by size and refresh rate (±0.5 Hz; the saved
/// id only when all three still match, as ids change after a reboot), applies it by that id, then reads the outputs again and
/// counts it restored only when the output shows that mode: kscreen-doctor's exit code is not trusted.
/// </summary>
public sealed class MonitorRestorer(KScreenDoctorRunner runner, MonitorChangeStore store, ProcessOwner owner)
{
    public MonitorChangeStore Store => store;

    public async Task<MonitorRestoreOutcome> RestoreAsync(string id, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(store.Folder(id))) return MonitorRestoreOutcome.Gone;
        switch (store.State(id))
        {
            case MonitorChangeState.Kept or MonitorChangeState.Restored:
                store.Delete(id);
                return MonitorRestoreOutcome.Gone;
            case MonitorChangeState.Restoring:
                return MonitorRestoreOutcome.InProgress;
        }
        if (!store.TryClaim(id, owner))
            return Directory.Exists(store.Folder(id)) && store.State(id) == MonitorChangeState.Restoring ? MonitorRestoreOutcome.InProgress : MonitorRestoreOutcome.Gone;
        if (store.Load(store.Folder(id)) is not { } record)
        {
            store.MarkFailed(id, "The change's record can't be read.", owner);
            return MonitorRestoreOutcome.Failed;
        }
        var before = await ReadAsync(cancellationToken).ConfigureAwait(false);
        if (before?.FirstOrDefault(o => o.Name == record.Output) is not { } output)
            return Fail(record, $"{record.Output} isn't connected (or the outputs can't be read).");
        if (output.Current is { } now && record.From.Matches(now))
        {
            store.Finish(id, MonitorChangeState.Restored); // it is back already (the watchdog, or KWin itself)
            return MonitorRestoreOutcome.Restored;
        }
        var candidates = output.Modes.Where(record.From.Matches).ToList();
        var mode = candidates.FirstOrDefault(m => m.Id == record.From.Id) ?? candidates.OrderBy(m => Math.Abs(m.RefreshHz - record.From.RefreshHz)).FirstOrDefault();
        if (mode is null) return Fail(record, $"{record.Output} no longer offers {Describe(record.From)}.");
        var result = await runner.ApplyAsync([KScreenCommands.Mode(record.Output, mode.Id)], cancellationToken).ConfigureAwait(false);
        var after = (await ReadAsync(cancellationToken).ConfigureAwait(false))?.FirstOrDefault(o => o.Name == record.Output)?.Current;
        if (after is not null && record.From.Matches(after))
        {
            AppLog.Current?.Write("displays", $"{record.Output} back to {Describe(record.From)}");
            store.Finish(id, MonitorChangeState.Restored);
            return MonitorRestoreOutcome.Restored;
        }
        return Fail(record, result.Ok
            ? $"kscreen-doctor answered but {record.Output} is not at {Describe(record.From)}."
            : $"kscreen-doctor didn't put {record.Output} back to {Describe(record.From)}.");
    }

    /// <summary>
    /// Restores and sees it to its end (review r3, S1 / S11): while another live process holds the claim it waits; when that
    /// process dies before finishing, it claims the change and restores it itself; when that process finished, the outputs
    /// are read back and only the previous mode on screen counts as <see cref="MonitorRestoreOutcome.Restored"/>. Without
    /// <paramref name="limit"/> it waits as long as that process lives (the watchdog); with one it gives up after it, still
    /// <see cref="MonitorRestoreOutcome.InProgress"/> (RHI's interactive wait).
    /// </summary>
    public async Task<MonitorRestoreOutcome> RestoreToEndAsync(string id, Func<TimeSpan, Task>? poll = null, TimeSpan? limit = null,
        CancellationToken cancellationToken = default)
    {
        var record = Directory.Exists(store.Folder(id)) ? store.Load(store.Folder(id)) : null;
        var outcome = await RestoreAsync(id, cancellationToken).ConfigureAwait(false);
        var step = TimeSpan.FromMilliseconds(200);
        // r4 S1: no limit unless the caller sets one (the watchdog waits as long as the other owner lives; RHI's own wait is bounded).
        for (var waited = TimeSpan.Zero; outcome == MonitorRestoreOutcome.InProgress && (limit is null || waited < limit); waited += step)
        {
            await (poll ?? (span => Task.Delay(span, cancellationToken)))(step).ConfigureAwait(false);
            if (!Directory.Exists(store.Folder(id)))
                return record is not null && await IsBackAsync(record, cancellationToken).ConfigureAwait(false) ? MonitorRestoreOutcome.Restored : MonitorRestoreOutcome.Gone;
            outcome = store.State(id) switch
            {
                MonitorChangeState.Restoring => MonitorRestoreOutcome.InProgress,
                MonitorChangeState.Failed => MonitorRestoreOutcome.Failed,
                MonitorChangeState.Kept => MonitorRestoreOutcome.Gone,
                MonitorChangeState.Restored => record is not null && await IsBackAsync(record, cancellationToken).ConfigureAwait(false)
                    ? MonitorRestoreOutcome.Restored : MonitorRestoreOutcome.Gone,
                _ => await RestoreAsync(id, cancellationToken).ConfigureAwait(false) // its owner died: take over and finish
            };
        }
        return outcome;
    }

    private async Task<bool> IsBackAsync(MonitorChangeRecord record, CancellationToken cancellationToken)
        => (await ReadAsync(cancellationToken).ConfigureAwait(false))?.FirstOrDefault(o => o.Name == record.Output)?.Current is { } now
           && record.From.Matches(now);

    private MonitorRestoreOutcome Fail(MonitorChangeRecord record, string reason)
    {
        AppLog.Warn("displays", "putting the mode back failed: " + reason);
        store.MarkFailed(record.Id, reason, owner);
        return MonitorRestoreOutcome.Failed;
    }

    private async Task<IReadOnlyList<KScreenOutput>?> ReadAsync(CancellationToken cancellationToken)
    {
        try { return await runner.ReadAsync(cancellationToken).ConfigureAwait(false); }
        catch (Exception ex) when (ex is UnsafeKScreenAnswerException or IOException or InvalidOperationException or TimeoutException
                                       or JsonException or System.ComponentModel.Win32Exception)
        {
            AppLog.Warn("displays", "could not read the monitors", ex);
            return null;
        }
    }

    internal static string Describe(SavedMode mode)
        => string.Create(CultureInfo.InvariantCulture, $"{mode.Width}x{mode.Height}@{mode.RefreshHz:0.###}");
}

/// <summary>
/// #371 (review r2): the detached watchdog, RHI started as <c>RHI --monitor-watchdog &lt;change folder&gt;</c> (its only
/// argument), so the mode goes back even when RHI is gone. It writes its own pid to the folder, waits until the change's
/// deadline, and puts the previous mode back through <see cref="MonitorRestorer"/> unless the change was kept (Keep also
/// kills it, after checking its <c>/proc/&lt;pid&gt;/cmdline</c>). It touches only that folder.
/// </summary>
public static class MonitorWatchdog
{
    public const string Flag = "--monitor-watchdog";

    /// <param name="delay">Waits for the deadline (test seam).</param>
    /// <param name="poll">Waits between looks while another process restores (test seam).</param>
    public static async Task<int> RunAsync(string folder, KScreenDoctorRunner? runner = null, MonitorChangeStore? store = null, ProcessOwner? self = null,
        Func<TimeSpan, Task>? delay = null, Func<TimeSpan, Task>? poll = null)
    {
        var full = Path.GetFullPath(folder);
        store ??= new MonitorChangeStore(Path.GetDirectoryName(full));
        // Only a folder of this store, and only its own change.
        if (!string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(store.Root), StringComparison.Ordinal)) return 2;
        if (store.Load(full) is not { } record) return 2;
        var me = self ?? ProcessOwner.Self;
        store.WriteWatchdog(record.Id, me);
        var wait = record.DeadlineUtc - DateTime.UtcNow;
        if (wait > TimeSpan.Zero) await (delay ?? (span => Task.Delay(span)))(wait).ConfigureAwait(false);
        if (!Directory.Exists(full) || store.State(record.Id) == MonitorChangeState.Kept) return 0;
        // r3 S1: while another process restores, stay: finish it if that process dies, else wait for its end.
        var outcome = await new MonitorRestorer(runner ?? new KScreenDoctorRunner(), store, me).RestoreToEndAsync(record.Id, poll).ConfigureAwait(false);
        return outcome is MonitorRestoreOutcome.Restored or MonitorRestoreOutcome.Gone ? 0 : 1;
    }
}
