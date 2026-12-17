using System.Globalization;
using System.Text;
using RHI.Core.Services;
using Tmds.DBus.Protocol;

namespace RHI.Platform.Linux.Overlay;

/// <summary>
/// w15/overlay (#315): one-off KWin scripts (org.kde.kwin.Scripting <c>loadScript</c> / <c>run</c> / <c>unloadScript</c>,
/// KWin 6's script API). Each call has its own plugin name (<c>rhi-overlay-&lt;pid&gt;-&lt;n&gt;</c>, fix round 1, C9) and is
/// unloaded in <c>finally</c> whenever the load may have happened (S10). While loaded, each plugin has a record file of its own
/// (Sol round 2, S15) holding its RHI's pid and start time, in the desktop session's folder (<see cref="OverlaySessionFolder"/>:
/// KWin is the session's, whatever data folder each RHI has), so a start after a crash unloads only the plugins whose RHI is
/// gone (<see cref="CleanUpAbandonedAsync"/>) and no two RHIs ever write one file. Only on KWin; a no when KWin isn't there.
/// Nothing RHI didn't write goes into a script: process ids as numbers, its own caption.
/// </summary>
public static class KWinScripts
{
    public const string Service = "org.kde.KWin";
    private static int _counter;

    /// <summary>Where the plugins' records are: the session folder's <c>kwin-scripts</c>.</summary>
    public static string RecordFolder => Path.Combine(OverlaySessionFolder.Path(), "kwin-scripts");

    /// <summary>Runs <paramref name="source"/> once; false when KWin isn't there or refused it.</summary>
    public static async Task<bool> RunAsync(DBusConnection connection, string source, string scriptFolder, string? recordFolder = null)
    {
        if (!await Bus.HasNameAsync(connection, Service).ConfigureAwait(false)) return false;
        recordFolder ??= RecordFolder;
        var plugin = "rhi-overlay-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "-"
                     + Interlocked.Increment(ref _counter).ToString(CultureInfo.InvariantCulture);
        var file = Path.Combine(scriptFolder, plugin + ".js");
        var mayBeLoaded = false;
        try
        {
            Directory.CreateDirectory(scriptFolder);
            RHI.Core.Deployment.AtomicFile.WriteStoreFile(file, Encoding.UTF8.GetBytes(source), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            NoteLoaded(recordFolder, plugin);
            mayBeLoaded = true;
            var id = await connection.CallMethodAsync(Bus.Call(connection, Service, "/Scripting", "org.kde.kwin.Scripting", "loadScript", "ss", (ref MessageWriter w) =>
            {
                w.WriteString(file);
                w.WriteString(plugin);
            }), (m, _) => m.GetBodyReader().ReadInt32()).ConfigureAwait(false);
            if (id < 0) return false;
            await connection.CallMethodAsync(Bus.Call(connection, Service, "/Scripting/Script" + id.ToString(CultureInfo.InvariantCulture), "org.kde.kwin.Script", "run")).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is DBusExceptionBase or IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("overlay", "KWin did not run RHI's script", ex);
            return false;
        }
        finally
        {
            if (mayBeLoaded && await Unload(connection, plugin).ConfigureAwait(false)) ForgetLoaded(recordFolder, plugin);
            try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Council r1: loads and runs <paramref name="source"/> and leaves it loaded (a watcher); its plugin name, or null when
    /// KWin isn't there or refused it. Recorded like every plugin, so a crashed RHI's is unloaded at the next start.
    /// </summary>
    public static async Task<string?> LoadAsync(DBusConnection connection, string source, string scriptFolder, string? recordFolder = null)
    {
        if (!await Bus.HasNameAsync(connection, Service).ConfigureAwait(false)) return null;
        recordFolder ??= RecordFolder;
        var plugin = "rhi-overlay-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "-"
                     + Interlocked.Increment(ref _counter).ToString(CultureInfo.InvariantCulture);
        var file = Path.Combine(scriptFolder, plugin + ".js");
        var loaded = false;
        try
        {
            Directory.CreateDirectory(scriptFolder);
            RHI.Core.Deployment.AtomicFile.WriteStoreFile(file, Encoding.UTF8.GetBytes(source), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            NoteLoaded(recordFolder, plugin);
            var id = await connection.CallMethodAsync(Bus.Call(connection, Service, "/Scripting", "org.kde.kwin.Scripting", "loadScript", "ss", (ref MessageWriter w) =>
            {
                w.WriteString(file);
                w.WriteString(plugin);
            }), (m, _) => m.GetBodyReader().ReadInt32()).ConfigureAwait(false);
            if (id < 0) return null;
            await connection.CallMethodAsync(Bus.Call(connection, Service, "/Scripting/Script" + id.ToString(CultureInfo.InvariantCulture), "org.kde.kwin.Script", "run")).ConfigureAwait(false);
            loaded = true;
            return plugin;
        }
        catch (Exception ex) when (ex is DBusExceptionBase or IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("overlay", "KWin did not run RHI's script", ex);
            return null;
        }
        finally
        {
            if (!loaded && await Unload(connection, plugin).ConfigureAwait(false)) ForgetLoaded(recordFolder, plugin);
            try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Unloads a plugin <see cref="LoadAsync"/> left loaded, and its record.</summary>
    public static async Task UnloadAsync(DBusConnection connection, string plugin, string? recordFolder = null)
    {
        if (await Unload(connection, plugin).ConfigureAwait(false)) ForgetLoaded(recordFolder ?? RecordFolder, plugin);
    }

    /// <summary>At start: unloads the plugins of RHIs that are gone (they crashed between load and unload).</summary>
    public static async Task CleanUpAbandonedAsync(string? recordFolder = null)
    {
        recordFolder ??= RecordFolder;
        var abandoned = Abandoned(recordFolder, LinuxProcessTable.Instance);
        if (abandoned.Count == 0) return;
        var connection = await Bus.ConnectAsync().ConfigureAwait(false);
        if (connection is null) return;
        using (connection)
        {
            if (!await Bus.HasNameAsync(connection, Service).ConfigureAwait(false)) return;
            foreach (var plugin in abandoned)
                if (await Unload(connection, plugin).ConfigureAwait(false)) ForgetLoaded(recordFolder, plugin);
            AppLog.Warn("overlay", $"Unloaded {abandoned.Count} KWin script(s) an earlier RHI left loaded");
        }
    }

    /// <summary>
    /// The plugins recorded in <paramref name="recordFolder"/> whose RHI is gone: no process at its pid, or another one (its
    /// start time differs), or a record that can't be read. A live RHI's plugins (this one's, another instance's) are its own.
    /// </summary>
    internal static List<string> Abandoned(string recordFolder, IProcessTable table)
    {
        var gone = new List<string>();
        string[] files;
        try { files = Directory.Exists(recordFolder) ? Directory.GetFiles(recordFolder) : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return gone; }
        foreach (var file in files)
        {
            var plugin = Path.GetFileName(file);
            if (OwnerOf(plugin) is null) continue; // not one of RHI's
            string text;
            try { text = File.ReadAllText(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var alive = parts.Length == 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var pid)
                && ulong.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var start)
                && table.Get(pid) is { } owner && owner.StartTime == start && owner.State is not ('Z' or 'X');
            if (!alive) gone.Add(plugin);
        }
        return gone;
    }

    /// <summary>The RHI process a plugin name (<c>rhi-overlay-&lt;pid&gt;-&lt;n&gt;</c>) belongs to; null for any other name.</summary>
    internal static int? OwnerOf(string plugin)
    {
        var parts = plugin.Split('-');
        return parts.Length == 4 && parts[0] == "rhi" && parts[1] == "overlay"
               && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) && pid > 0
               && int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out _) ? pid : null;
    }

    /// <summary>The plugin's own record: this RHI's pid and start time (a file per plugin: nothing shared to lose).</summary>
    internal static void NoteLoaded(string recordFolder, string plugin, ProcessEntry? owner = null)
    {
        try
        {
            owner ??= LinuxProcessTable.Instance.Get(Environment.ProcessId);
            if (owner is not { } me) return;
            // Council r1 (item 15): every level RHI makes is 0700, the session folder above too ($XDG_RUNTIME_DIR/rhi-linux):
            // Directory.CreateDirectory(path, mode) gives the mode to the last folder only
            CreatePrivate(recordFolder);
            RHI.Core.Deployment.AtomicFile.WriteStoreFile(Path.Combine(recordFolder, plugin),
                Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{me.Pid} {me.StartTime}\n")), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("overlay", "KWin script record not written", ex); }
    }

    /// <summary>Makes each missing folder of <paramref name="folder"/> 0700, from the top down; a folder already there is left as it is.</summary>
    internal static void CreatePrivate(string folder)
    {
        var missing = new Stack<string>();
        for (var at = Path.GetFullPath(folder); !Directory.Exists(at); at = Path.GetDirectoryName(at)!)
        {
            missing.Push(at);
            if (Path.GetDirectoryName(at) is null) break;
        }
        while (missing.TryPop(out var level))
            Directory.CreateDirectory(level, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    internal static void ForgetLoaded(string recordFolder, string plugin)
    {
        try { File.Delete(Path.Combine(recordFolder, plugin)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("overlay", "KWin script record not removed", ex); }
    }

    // True when the plugin is not loaded now (unloaded, or never was).
    private static async Task<bool> Unload(DBusConnection connection, string plugin)
    {
        try
        {
            await connection.CallMethodAsync(Bus.Call(connection, Service, "/Scripting", "org.kde.kwin.Scripting", "unloadScript", "s",
                (ref MessageWriter w) => w.WriteString(plugin))).ConfigureAwait(false);
            return true;
        }
        catch (DBusExceptionBase ex)
        {
            AppLog.Warn("overlay", "KWin did not unload " + plugin, ex);
            return false;
        }
    }

    // A caption RHI chose itself ("RHI Overlay"), quoted for JavaScript: only letters, digits and spaces are kept.
    internal static string JsString(string text) => "\"" + new string(text.Where(c => char.IsLetterOrDigit(c) || c == ' ').ToArray()) + "\"";
}

/// <summary>
/// w15/overlay (#315): asks KWin to make a window active when its focus stealing prevention kept RHI's own request out (the
/// overlay opened from the controller or a desktop shortcut, where no input went to RHI: upstream taps Alt for the same reason
/// on Windows): a one-line script activates the first window of a process (with a caption).
/// </summary>
public static class KWinActivation
{
    /// <summary>The script that activates the first window of <paramref name="pid"/> (with <paramref name="caption"/> when given).</summary>
    internal static string Script(int pid, string? caption)
    {
        var match = caption is null ? "true" : "w.caption === " + KWinScripts.JsString(caption);
        return "for (const w of workspace.windowList()) { if (w.pid === " + pid.ToString(CultureInfo.InvariantCulture) + " && " + match
               + ") { workspace.activeWindow = w; break; } }\n";
    }

    /// <summary>Activates the window; false when KWin isn't there or refused the script.</summary>
    public static async Task<bool> ActivateAsync(int pid, string? caption, string scriptFolder)
    {
        if (pid <= 0) return false;
        var connection = await Bus.ConnectAsync().ConfigureAwait(false);
        if (connection is null) return false;
        using (connection) return await KWinScripts.RunAsync(connection, Script(pid, caption), scriptFolder).ConfigureAwait(false);
    }
}

/// <summary>
/// w15/overlay (fix round 1, C4): the process of KWin's active window, for a Wayland window in front (the X server only
/// knows X11 windows). A script calls back into RHI (<c>callDBus</c>) with <c>workspace.activeWindow.pid</c>; only a call
/// from KWin's own bus name counts. Null when KWin isn't there or doesn't answer within a second.
/// </summary>
public static class KWinActiveWindow
{
    private const string ReplyPath = "/org/rhi_linux/overlay/active_window";
    private const string ReplyInterface = "org.rhi_linux.Overlay";

    /// <summary>The script; <paramref name="uniqueName"/> is RHI's own bus name (":1.42"), checked to be only that.</summary>
    internal static string Script(string uniqueName)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(uniqueName, @"^:[0-9]+\.[0-9]+$")) throw new ArgumentException("not a unique bus name", nameof(uniqueName));
        return "const w = workspace.activeWindow; callDBus(\"" + uniqueName + "\", \"" + ReplyPath + "\", \"" + ReplyInterface + "\", \"Active\", w ? w.pid : 0);\n";
    }

    public static async Task<int?> PidAsync(string scriptFolder)
    {
        var connection = await Bus.ConnectAsync().ConfigureAwait(false);
        if (connection is null) return null;
        using (connection)
        {
            var kwin = await Bus.OwnerOfAsync(connection, KWinScripts.Service).ConfigureAwait(false);
            if (kwin is null || connection.UniqueName is not { } me) return null;
            var answer = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            connection.AddMethodHandler(new Reply(kwin, answer));
            try
            {
                if (!await KWinScripts.RunAsync(connection, Script(me), scriptFolder).ConfigureAwait(false)) return null;
                var done = await Task.WhenAny(answer.Task, Task.Delay(1000)).ConfigureAwait(false);
                return done == answer.Task && answer.Task.Result > 0 ? answer.Task.Result : null;
            }
            finally { connection.RemoveMethodHandler(ReplyPath); }
        }
    }

    private sealed class Reply(string kwin, TaskCompletionSource<int> answer) : IPathMethodHandler
    {
        public string Path => ReplyPath;
        public bool HandlesChildPaths => false;

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            var request = context.Request;
            if (request.SenderAsString != kwin || request.InterfaceAsString != ReplyInterface || request.MemberAsString != "Active")
            {
                context.ReplyUnknownMethodError();
                return ValueTask.CompletedTask;
            }
            var reader = request.GetBodyReader();
            var pid = request.SignatureAsString switch { "i" => reader.ReadInt32(), "u" => (int)reader.ReadUInt32(), "d" => (int)reader.ReadDouble(), "x" => (int)reader.ReadInt64(), _ => 0 };
            answer.TrySetResult(pid);
            if (!context.NoReplyExpected)
            {
                using var writer = context.CreateReplyWriter(null);
                context.Reply(writer.CreateMessage());
            }
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>
/// Council r1 (Astra 8): the process of KWin's active window, watched rather than asked. One script, loaded once, tells RHI
/// the active window's pid now and at every change (<c>workspace.windowActivated</c>; Plasma 5's <c>clientActivated</c>),
/// through <c>callDBus</c> to a handler on this watch's own connection that takes a call from KWin's bus name only. The
/// passthrough check (every 300 ms) reads <see cref="Pid"/>, so no script is made per check, and a native Wayland game in
/// front is seen as the resolver sees it. Disposing unloads the script; a crash leaves its record for the next start.
/// </summary>
public sealed class KWinActiveWindowWatch(Func<Task<DBusConnection?>> connect, string scriptFolder, string? recordFolder = null) : IAsyncDisposable
{
    private const string ReplyPath = "/org/rhi_linux/overlay/active_window_watch";
    private const string ReplyInterface = "org.rhi_linux.Overlay";
    private readonly SemaphoreSlim _sync = new(1, 1);
    private DBusConnection? _connection;
    private string? _plugin;
    private int _pid;

    /// <summary>On the desktop session's bus.</summary>
    public static KWinActiveWindowWatch ForSession(string scriptFolder) => new(Bus.ConnectAsync, scriptFolder);

    /// <summary>The script; <paramref name="uniqueName"/> is the watch's own bus name, checked to be only that.</summary>
    internal static string Script(string uniqueName)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(uniqueName, @"^:[0-9]+\.[0-9]+$")) throw new ArgumentException("not a unique bus name", nameof(uniqueName));
        return "function rhiReport(w) { callDBus(\"" + uniqueName + "\", \"" + ReplyPath + "\", \"" + ReplyInterface + "\", \"Active\", w ? w.pid : 0); }\n"
               + "rhiReport(workspace.activeWindow !== undefined ? workspace.activeWindow : workspace.activeClient);\n"
               + "if (workspace.windowActivated) workspace.windowActivated.connect(rhiReport); else if (workspace.clientActivated) workspace.clientActivated.connect(rhiReport);\n";
    }

    /// <summary>The watch's own bus name (tests).</summary>
    internal string? BusName => _connection?.UniqueName;

    /// <summary>Whether the watch runs (KWin took its script).</summary>
    public bool Watching => Volatile.Read(ref _plugin) is not null;

    /// <summary>The active window's process while watching (0: none, or one KWin gives no pid); null when not watching.</summary>
    public int? Pid => Watching ? Volatile.Read(ref _pid) : null;

    /// <summary>Starts the watch once; true when it runs. Never throws.</summary>
    public async Task<bool> StartAsync()
    {
        await _sync.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_plugin is not null) return true;
            var connection = await connect().ConfigureAwait(false);
            if (connection is null) return false;
            var kwin = await Bus.OwnerOfAsync(connection, KWinScripts.Service).ConfigureAwait(false);
            if (kwin is null || connection.UniqueName is not { } me)
            {
                connection.Dispose();
                return false;
            }
            connection.AddMethodHandler(new Reply(kwin, pid => Volatile.Write(ref _pid, pid)));
            var plugin = await KWinScripts.LoadAsync(connection, Script(me), scriptFolder, recordFolder).ConfigureAwait(false);
            if (plugin is null)
            {
                connection.Dispose();
                return false;
            }
            _connection = connection;
            Volatile.Write(ref _plugin, plugin);
            _ = connection.DisconnectedAsync().ContinueWith(_ => Volatile.Write(ref _plugin, null), TaskScheduler.Default); // a dropped bus: not watching
            AppLog.Warn("overlay", "Watching KWin's active window");
            return true;
        }
        catch (Exception ex) when (ex is DBusExceptionBase or ObjectDisposedException or DBusConnectionException)
        {
            AppLog.Warn("overlay", "KWin's active window could not be watched", ex);
            return false;
        }
        finally { _sync.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await _sync.WaitAsync().ConfigureAwait(false);
        try
        {
            var plugin = Interlocked.Exchange(ref _plugin, null);
            if (_connection is { } connection)
            {
                try { if (plugin is not null) await KWinScripts.UnloadAsync(connection, plugin, recordFolder).ConfigureAwait(false); }
                catch (Exception ex) when (ex is DBusExceptionBase or ObjectDisposedException or DBusConnectionException) { AppLog.Warn("overlay", "KWin's watch script not unloaded", ex); }
                connection.Dispose();
            }
            _connection = null;
        }
        finally { _sync.Release(); }
    }

    private sealed class Reply(string kwin, Action<int> report) : IPathMethodHandler
    {
        public string Path => ReplyPath;
        public bool HandlesChildPaths => false;

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            var request = context.Request;
            if (request.SenderAsString != kwin || request.InterfaceAsString != ReplyInterface || request.MemberAsString != "Active")
            {
                context.ReplyUnknownMethodError();
                return ValueTask.CompletedTask;
            }
            var reader = request.GetBodyReader();
            report(request.SignatureAsString switch { "i" => reader.ReadInt32(), "u" => (int)reader.ReadUInt32(), "d" => (int)reader.ReadDouble(), "x" => (int)reader.ReadInt64(), _ => 0 });
            if (!context.NoReplyExpected)
            {
                using var writer = context.CreateReplyWriter(null);
                context.Reply(writer.CreateMessage());
            }
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>
/// w15/overlay (#403): whether KWin's blur effect is loaded (org.kde.kwin.Effects isEffectLoaded), so the overlay's backdrop
/// knows if the game is blurred under it. Null when KWin isn't there. Checked: loaded on the owner's Plasma 6.8.4; supported
/// but not loaded in a nested KWin on llvmpipe.
/// </summary>
public static class KWinEffects
{
    public static async Task<bool?> BlurLoadedAsync()
    {
        var connection = await Bus.ConnectAsync().ConfigureAwait(false);
        if (connection is null) return null;
        using (connection)
        {
            try
            {
                if (!await Bus.HasNameAsync(connection, KWinScripts.Service).ConfigureAwait(false)) return null;
                return await connection.CallMethodAsync(Bus.Call(connection, KWinScripts.Service, "/Effects", "org.kde.kwin.Effects", "isEffectLoaded", "s",
                    (ref MessageWriter w) => w.WriteString("blur")), (m, _) => m.GetBodyReader().ReadBool()).ConfigureAwait(false);
            }
            catch (DBusExceptionBase ex)
            {
                AppLog.Warn("overlay", "KWin did not say whether blur is on", ex);
                return null;
            }
        }
    }
}
