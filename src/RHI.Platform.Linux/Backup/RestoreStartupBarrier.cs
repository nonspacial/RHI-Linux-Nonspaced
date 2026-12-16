namespace RHI.Platform.Linux.Backup;

/// <summary>
/// #322 S3: the start-up barrier a restore holds while it recovers or applies (<c>state/restore-startup.lock</c>, an
/// exclusive flock). Every starting RHI takes it before it opens any store and gives it back once the restore step is done,
/// so a second window never reads a store halfway through a restore. A start that can't take it in time (or can't make the
/// lock file) doesn't start: it says so and the user tries again.
/// </summary>
public static class RestoreStartupBarrier
{
    public const string FileName = "restore-startup.lock";

    /// <summary>How long a start waits for a restore in another window (a large restore copies for a while).</summary>
    public static readonly TimeSpan DefaultWait = TimeSpan.FromMinutes(3);

    /// <summary>The barrier, held until disposed; null when it couldn't be taken within <paramref name="wait"/> or set up.</summary>
    public static IDisposable? Enter(string stateFolder, TimeSpan wait)
    {
        var path = Path.Combine(stateFolder, FileName);
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try
            {
                Directory.CreateDirectory(stateFolder);
                // FileShare.None is an exclusive flock on Linux .NET, held until the stream closes (or the process dies).
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (UnauthorizedAccessException ex)
            {
                RHI.Core.Services.AppLog.Warn("backup", "the start-up barrier could not be set up", ex);
                return null;
            }
            catch (IOException) when (waited.Elapsed < wait)
            {
                Thread.Sleep(100); // another window holds it: a restore is running
            }
            catch (IOException ex)
            {
                RHI.Core.Services.AppLog.Warn("backup", "another RHI window kept the start-up barrier (a restore) too long", ex);
                return null;
            }
        }
    }
}
