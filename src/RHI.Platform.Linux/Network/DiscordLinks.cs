using System.Diagnostics;

namespace RHI.Platform.Linux.Network;

/// <summary>
/// #356 (upstream 2.9.6.6 <c>3423d2cd</c> / 2.9.6.10 <c>500d731f</c>, <c>DiscordLinkHelper</c>): a Discord web link opens in
/// the Discord app when it is installed, else in the browser. Upstream reads the <c>discord</c> URL protocol from the
/// Windows registry; the Linux equivalent is the desktop's <c>x-scheme-handler/discord</c> default (what the official
/// Discord package, Vesktop and the Flatpak register), asked through <c>xdg-mime</c>.
/// </summary>
public static class DiscordLinks
{
    private static readonly string[] WebHosts =
        ["discord.com", "www.discord.com", "ptb.discord.com", "canary.discord.com", "discordapp.com", "www.discordapp.com"];

    /// <summary>
    /// The <c>discord://</c> link of a Discord channel, thread or invite page (upstream <c>TryToAppUri</c>), or null for any
    /// other link. A thread opened beside its channel (<c>/channels/server/channel/threads/thread/message</c>) becomes the
    /// thread's own link (<c>/channels/server/thread/message</c>).
    /// </summary>
    public static Uri? TryToAppUri(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme is not ("https" or "http")) return null;
        var host = uri.Host.ToLowerInvariant();
        if (WebHosts.Contains(host))
        {
            var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 5 && parts[0].Equals("channels", StringComparison.OrdinalIgnoreCase)
                && parts[3].Equals("threads", StringComparison.OrdinalIgnoreCase))
                return new Uri($"discord://-/channels/{parts[1]}/{string.Join('/', parts.Skip(4))}");
            if (parts.Length >= 2 && (parts[0].Equals("channels", StringComparison.OrdinalIgnoreCase)
                                      || parts[0].Equals("invite", StringComparison.OrdinalIgnoreCase)))
                return new Uri("discord://-" + uri.PathAndQuery);
            return null;
        }
        if (host is "discord.gg" or "www.discord.gg")
        {
            var code = uri.AbsolutePath.Trim('/');
            if (code.Length > 0 && !code.Contains('/')) return new Uri($"discord://-/invite/{Uri.EscapeDataString(code)}");
        }
        return null;
    }

    /// <summary>
    /// True when the desktop has a <c>discord://</c> handler: <c>xdg-mime</c> names a .desktop file, and that file is in one
    /// of the XDG application folders (a default left behind by an uninstalled app does not count).
    /// </summary>
    public static bool IsAppRegistered() => IsAppRegistered(QueryXdgMime, ApplicationDataDirs(
        Environment.GetEnvironmentVariable("HOME"), Environment.GetEnvironmentVariable("XDG_DATA_HOME"),
        Environment.GetEnvironmentVariable("XDG_DATA_DIRS")));

    internal static bool IsAppRegistered(Func<string?> query, IEnumerable<string> dataDirs)
    {
        var desktop = query()?.Trim();
        if (string.IsNullOrEmpty(desktop) || !desktop.EndsWith(".desktop", StringComparison.Ordinal)
            || desktop.Contains('/') || desktop.Contains('\\') || desktop.StartsWith('.'))
            return false;
        return dataDirs.Any(dir => File.Exists(Path.Combine(dir, "applications", desktop)));
    }

    /// <summary>The XDG data folders the desktop's .desktop files live under (XDG Base Directory spec defaults).</summary>
    internal static IReadOnlyList<string> ApplicationDataDirs(string? home, string? dataHome, string? dataDirs)
    {
        var result = new List<string>();
        if (!string.IsNullOrWhiteSpace(dataHome)) result.Add(dataHome);
        else if (!string.IsNullOrWhiteSpace(home)) result.Add(Path.Combine(home, ".local", "share"));
        var system = string.IsNullOrWhiteSpace(dataDirs) ? "/usr/local/share:/usr/share" : dataDirs;
        result.AddRange(system.Split(':', StringSplitOptions.RemoveEmptyEntries));
        return result;
    }

    private static string? QueryXdgMime()
    {
        try
        {
            var start = new ProcessStartInfo("xdg-mime") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var argument in new[] { "query", "default", "x-scheme-handler/discord" }) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(2000))
            {
                try { process.Kill(); } catch (InvalidOperationException) { }
                return null;
            }
            return process.ExitCode == 0 ? output.GetAwaiter().GetResult() : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            RHI.Core.Services.AppLog.Warn("discord-links", "xdg-mime could not be asked for a discord:// handler; Discord links open in the browser", ex);
            return null;
        }
    }
}
