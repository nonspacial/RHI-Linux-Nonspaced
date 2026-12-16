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
            if (!Directory.Exists(recordFolder))
                Directory.CreateDirectory(recordFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            RHI.Core.Deployment.AtomicFile.WriteStoreFile(Path.Combine(recordFolder, plugin),
                Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{me.Pid} {me.StartTime}\n")), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("overlay", "KWin script record not written", ex); }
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
