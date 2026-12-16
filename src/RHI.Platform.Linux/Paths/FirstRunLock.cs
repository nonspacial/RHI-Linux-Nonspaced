namespace RHI.Platform.Linux.Paths;

/// <summary>
/// w15/settings-ui-rest round 4 (#335, S1/S8): the one lock every first-run setup takes, the welcome's Get started and every start
/// alike, around the whole of it: the data location (portable.mode written or taken away), the look for settings or a staged
/// restore in either place, the settings published or the backup staged, and the restart decided. Round 5 (S13): one file for
/// every session, desktop or SSH: <c>$XDG_CONFIG_HOME/rhi-linux/first-run.lock</c> (the user config folder, never the runtime
/// folder, never the place being chosen). Round 5 (S11): always the outer lock; the restore's start-up barrier
/// (<c>RestoreStartupBarrier</c>) is taken inside it, and nothing takes this one while holding the barrier. An exclusive flock,
/// held until disposed (or the process ends).
/// </summary>
public static class FirstRunLock
{
    public const string FileName = "first-run.lock";

    /// <summary>How long a setup waits for another window's (staging a large backup copies for a while).</summary>
    public static readonly TimeSpan DefaultWait = TimeSpan.FromMinutes(2);

    public static string DefaultPath => PathFrom(Environment.GetEnvironmentVariable);

    /// <summary>The lock in the user config folder <paramref name="env"/> names (XDG_CONFIG_HOME, else ~/.config): rhi-linux/first-run.lock.</summary>
    internal static string PathFrom(Func<string, string?> env) => PathIn(Path.Combine(LinuxPaths.ConfigHomeFrom(env), "rhi-linux"));

    /// <summary>The lock in RHI's user config folder <paramref name="userConfigFolder"/>.</summary>
    public static string PathIn(string userConfigFolder) => Path.Combine(userConfigFolder, FileName);

    /// <summary>The lock, held until disposed; null when another setup kept it longer than <paramref name="wait"/> or it couldn't be made.</summary>
    public static IDisposable? Enter(string path, TimeSpan wait)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try
            {
                var folder = Path.GetDirectoryName(path)!;
                if (!Directory.Exists(folder)) Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); // an existing one keeps its mode
                // FileShare.None is an exclusive flock on Linux .NET, held until the stream closes (or the process dies).
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (UnauthorizedAccessException ex)
            {
                RHI.Core.Services.AppLog.Warn("welcome", "the first-run lock could not be made", ex);
                return null;
            }
            catch (IOException) when (waited.Elapsed < wait)
            {
                Thread.Sleep(50); // another window is setting RHI up
            }
            catch (IOException ex)
            {
                RHI.Core.Services.AppLog.Warn("welcome", "another RHI window kept the first-run lock too long", ex);
                return null;
            }
        }
    }
}
