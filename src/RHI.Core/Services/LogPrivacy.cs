using System.Text.RegularExpressions;

namespace RHI.Core.Services;

/// <summary>
/// #375 (upstream 2.9.6.10 <c>CrashReporter.SanitisePath</c>): what RHI writes to its own logs never names the user, because
/// users post their logs and crash reports publicly. As upstream: the home folder becomes <c>~</c> and the user name, as a
/// folder in a path, <c>[user]</c> (upstream: the profile folder); Steam's <c>userdata/&lt;id&gt;</c> becomes
/// <c>userdata/[userid]</c> and a SteamID64 <c>[steamid]</c> (upstream: SIDs, Windows' account ids); the computer in a
/// network path becomes <c>[pc]</c> (upstream <c>\\pc\share</c>; on Linux a GVFS <c>smb-share:server=</c> or an
/// <c>smb://</c> host). The placeholders are the support bundle's (<c>DiagnosticsBundle.Mask</c>, which masks more on top
/// when it zips the logs, and uses <see cref="ScrubAccountIds"/> and <see cref="ScrubNetworkHosts"/>).
/// </summary>
public static class LogPrivacy
{
    private static readonly Lazy<Func<string, string>> ForCurrentUser = new(() =>
    {
        var home = Environment.GetEnvironmentVariable("HOME");
        if (string.IsNullOrWhiteSpace(home)) home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var homeRegex = HomeRegex(home);
        var userRegex = UserRegex(Environment.UserName);
        return text => Apply(text, homeRegex, userRegex);
    });

    /// <summary><paramref name="text"/> without the current user's home folder, user name, Steam account ids and network hosts.</summary>
    public static string Scrub(string text) => ForCurrentUser.Value(text);

    /// <summary>Test seam: <see cref="Scrub(string)"/> for <paramref name="home"/> and <paramref name="userName"/>.</summary>
    internal static string Scrub(string text, string? home, string? userName) => Apply(text, HomeRegex(home), UserRegex(userName));

    /// <summary>Steam's <c>userdata/&lt;id&gt;</c> as <c>userdata/[userid]</c> and a SteamID64 as <c>[steamid]</c>.</summary>
    public static string ScrubAccountIds(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        text = SteamUserData.Replace(text, "$1[userid]");
        return SteamId64.Replace(text, "[steamid]");
    }

    /// <summary>The computer in a GVFS <c>smb-share:server=</c> path or an <c>smb://</c> link as <c>[pc]</c>.</summary>
    public static string ScrubNetworkHosts(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        text = GvfsHost.Replace(text, "$1[pc]");
        return SmbHost.Replace(text, "$1[pc]");
    }

    private static string Apply(string text, Regex? home, Regex? user)
    {
        if (string.IsNullOrEmpty(text)) return text;
        if (home is not null) text = home.Replace(text, "~");
        if (user is not null) text = user.Replace(text, "[user]");
        return ScrubNetworkHosts(ScrubAccountIds(text));
    }

    // After a name: the end of the path, never a longer name (/home/al is not /home/alice, al.ini is a file). A full stop
    // that ends a sentence ("… /home/al.") is not part of the name.
    private const string NameEnds = @"(?![\w-]|\.[\w.-])";

    // The folder itself or anything below it.
    private static Regex? HomeRegex(string? home)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(home ?? "");
        return trimmed.Length > 1 ? new Regex(Regex.Escape(trimmed) + NameEnds, RegexOptions.CultureInvariant) : null;
    }

    // As a folder in a path only (a Wine prefix's drive_c/users/<name>, a home folder elsewhere), as upstream masks profile
    // folders: never the same word in a sentence (a user named root, and a "game root" message; a user named a).
    private static Regex? UserRegex(string? user)
        => string.IsNullOrEmpty(user) ? null : new Regex(@"(?<=[/\\])" + Regex.Escape(user) + NameEnds, RegexOptions.CultureInvariant);

    private static readonly Regex SteamUserData = new(@"(userdata[/\\])\d+(?=[/\\]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex SteamId64 = new(@"\b7656119\d{10}\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex GvfsHost = new(@"(smb-share:server=)[^,/\s]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex SmbHost = new(@"(\bsmb://(?:[^@/\s]+@)?)[^/\s:]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
}
