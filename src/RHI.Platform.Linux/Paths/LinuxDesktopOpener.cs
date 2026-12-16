using System.Diagnostics;

namespace RHI.Platform.Linux.Paths;

/// <summary>
/// Opens a directory through the desktop environment without flattening paths that contain spaces.
/// The v0.5.x UI passed a raw argument string to xdg-open, so game folders such as
/// "The Weird Hunter Demo" were split into multiple arguments and failed to open.
/// </summary>
public static class LinuxDesktopOpener
{
    // Fixed texts first, values last, so the UI's PT-BR presentation translates them.
    public const string UnsupportedLinkPrefix = "Unsupported link: ";
    public const string DirectoryMissingPrefix = "Directory does not exist: ";
    public const string NoOpenerMessage = "No supported desktop opener could be started.";
    public const string FileMissingPrefix = "File does not exist: ";

    internal static IReadOnlyList<ProcessStartInfo> BuildCandidates(string directory)
    {
        var path = Path.GetFullPath(directory);
        return
        [
            Build("xdg-open", path),
            Build("gio", "open", path),
            Build("kde-open6", path),
            Build("kioclient6", "exec", path),
            Build("kde-open5", path),
        ];
    }


    internal static IReadOnlyList<ProcessStartInfo> BuildUriCandidates(Uri uri)
    {
        if (uri.Scheme is not ("http" or "https" or "discord"))
            throw new ArgumentException("Only http/https links (and a Discord app link made from one) are allowed.", nameof(uri));
        var value = uri.AbsoluteUri;
        return
        [
            Build("xdg-open", value),
            Build("gio", "open", value),
            Build("kde-open6", value),
            Build("kioclient6", "exec", value),
            Build("kde-open5", value),
        ];
    }

    /// <summary>
    /// Opens a web link in the desktop's default app. #356 (upstream 2.9.6.10 <c>500d731f</c>): a Discord channel, thread
    /// or invite link opens in the Discord app when the desktop has a <c>discord://</c> handler (<see cref="DiscordLinks"/>),
    /// else in the browser, as every other link.
    /// </summary>
    public static bool TryOpenUri(string url, out string? error)
    {
        error = null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var web) || web.Scheme is not ("http" or "https"))
        {
            error = UnsupportedLinkPrefix + url;
            return false;
        }
        // r1 C3: a Discord link asks xdg-mime and waits for the app's handler: never on the caller's (UI) thread. It is
        // handed to the background and reported as opened; a failure there is logged.
        if (Network.DiscordLinks.TryToAppUri(url) is not null)
        {
            Background(() =>
            {
                if (!OpenTargets(UriTargets(url, DiscordAppRegistered), out var failed))
                    RHI.Core.Services.AppLog.Warn("links", "A Discord link could not be opened: " + failed);
            });
            return true;
        }
        return OpenTargets([web], out error);
    }

    /// <summary>Test seams: where a Discord link is opened (a background task) and how the Discord handler is asked.</summary>
    internal static Action<Action> Background { get; set; } = action => _ = Task.Run(action);
    internal static Func<bool> DiscordAppRegistered { get; set; } = Network.DiscordLinks.IsAppRegistered;

    /// <summary>r1 test seam: how a link's opener process starts (tests record it, so no browser or app ever opens).</summary>
    internal static Func<ProcessStartInfo, Process?> StartProcess { get; set; } = Process.Start;

    private static bool OpenTargets(IReadOnlyList<Uri> targets, out string? error)
    {
        error = null;

        Exception? lastError = null;
        foreach (var uri in targets)
        {
            foreach (var startInfo in BuildUriCandidates(uri))
            {
                // xdg-open hands discord:// to the handler and returns at once; a handler that fails says so by exiting
                // non-zero, and the web link is tried next.
                if (uri.Scheme == "discord")
                {
                    if (TryRunAndWait(startInfo, out var appError)) return true;
                    lastError = appError ?? lastError;
                    break;
                }
                try
                {
                    var process = StartProcess(startInfo);
                    if (process is not null)
                    {
                        process.Dispose();
                        return true;
                    }
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    lastError = ex;
                }
            }
        }
        error = lastError?.Message ?? NoOpenerMessage;
        return false;
    }

    /// <summary>
    /// What <see cref="TryOpenUri"/> opens, in order: nothing for a link that is not http(s); for a Discord page link, its
    /// <c>discord://</c> link first when <paramref name="discordAppRegistered"/> (asked only for Discord links), then the
    /// web link; any other link as it is.
    /// </summary>
    internal static IReadOnlyList<Uri> UriTargets(string url, Func<bool> discordAppRegistered)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return [];
        return Network.DiscordLinks.TryToAppUri(url) is { } app && discordAppRegistered() ? [app, uri] : [uri];
    }

    private static bool TryRunAndWait(ProcessStartInfo startInfo, out Exception? error)
    {
        error = null;
        try
        {
            using var process = StartProcess(startInfo);
            if (process is null) return false;
            // A handler that takes longer than this is taken as opened (Discord starting up).
            if (!process.WaitForExit(5000)) return true;
            return process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            error = ex;
            return false;
        }
    }

    /// <summary>w14/extras-addons (#282): "Open DisplayCommander.ini" — the file in the desktop's default app for it.</summary>
    public static bool TryOpenFile(string file, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
        {
            error = FileMissingPrefix + file;
            return false;
        }
        Exception? lastError = null;
        foreach (var startInfo in BuildCandidates(file))
        {
            try
            {
                var process = Process.Start(startInfo);
                if (process is not null)
                {
                    process.Dispose();
                    return true;
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                lastError = ex;
            }
        }
        error = lastError?.Message ?? NoOpenerMessage;
        return false;
    }

    /// <summary>
    /// w14/layouts-b (#305, Screenshots › Show in folder; upstream: Explorer /select): the file's folder in the file manager
    /// with the file selected (org.freedesktop.FileManager1.ShowItems over the session bus); the plain folder when no file
    /// manager answers that call.
    /// </summary>
    public static bool TryShowItem(string file, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
        {
            error = FileMissingPrefix + file;
            return false;
        }
        try
        {
            using var process = Process.Start(ShowItemsCommand(file));
            if (process is not null && process.WaitForExit(3000) && process.ExitCode == 0) return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // no dbus-send: the folder below
        }
        return TryOpenDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!, out error);
    }

    /// <summary>The <c>dbus-send</c> call that asks the file manager to show <paramref name="file"/> selected.</summary>
    internal static ProcessStartInfo ShowItemsCommand(string file)
        => Build("dbus-send", "--session", "--print-reply", "--dest=org.freedesktop.FileManager1", "--type=method_call",
            "/org/freedesktop/FileManager1", "org.freedesktop.FileManager1.ShowItems",
            "array:string:" + new Uri(Path.GetFullPath(file)).AbsoluteUri, "string:");

    public static bool TryOpenDirectory(string directory, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            error = DirectoryMissingPrefix + directory;
            return false;
        }

        Exception? lastError = null;
        foreach (var startInfo in BuildCandidates(directory))
        {
            try
            {
                var process = Process.Start(startInfo);
                if (process is not null)
                {
                    process.Dispose();
                    return true;
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                lastError = ex;
            }
        }

        error = lastError?.Message ?? NoOpenerMessage;
        return false;
    }

    private static ProcessStartInfo Build(string executable, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        return startInfo;
    }
}
