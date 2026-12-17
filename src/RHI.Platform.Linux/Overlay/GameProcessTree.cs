namespace RHI.Platform.Linux.Overlay;

/// <summary>
/// w15/overlay (#315): the processes that are a game, for the overlay's pause. A process belongs to the game when an argument
/// names the game's executable: its Linux path (as <see cref="Deployment.LinuxGameRunningProbe"/> matches it: the launcher,
/// Proton's script and its <c>steam.exe</c> wrapper carry it) or the <c>Z:</c> path Wine gives the game's own process. A
/// Proton launch nests several of those (the runtime's entry point, Proton, steam.exe, the game), so the game is the deepest
/// match: a matching process with no matching process under it, with every process under it (the game's helpers). Never
/// in it: RHI and the processes RHI runs under, <c>wineserver</c> (shared by every program in the Wine prefix) and zombies.
/// </summary>
public static class GameProcessTree
{
    /// <summary>
    /// The game's processes, deepest match first, then what runs under it; only inside the launch's own process tree
    /// (fix round 1, C6): processes RHI started (the launch shell is RHI's child) and, for a Steam game, Steam's reaper for its
    /// AppID (<c>reaper SteamLaunch AppId=&lt;id&gt;</c>, which runs the launches Steam is handed). A process elsewhere that
    /// names the same executable (another copy, a tool with the path as an argument) is never in it. Empty when none runs.
    /// </summary>
    public static IReadOnlyList<ProcessEntry> Find(IProcessTable table, string? executablePath, int ownPid, int? steamAppId = null)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (string.IsNullOrWhiteSpace(executablePath)) return [];
        string exe;
        try { exe = Path.GetFullPath(executablePath); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return []; }

        var all = table.All().Where(p => p.State != 'Z' && p.State != 'X').ToList();
        var byPid = all.ToDictionary(p => p.Pid);
        var children = all.GroupBy(p => p.ParentPid).ToDictionary(g => g.Key, g => g.Select(p => p.Pid).ToList());
        var excluded = ProcessChain.Parents(table, ownPid).ToHashSet();
        excluded.Add(ownPid);

        // The launch's tree: under RHI, and under the game's Steam reaper
        var launchRoots = new List<int> { ownPid };
        if (steamAppId is > 0 and var id)
            launchRoots.AddRange(all.Where(p => !excluded.Contains(p.Pid) && IsSteamReaperFor(table.CommandLine(p.Pid), id)).Select(p => p.Pid));
        var inLaunch = launchRoots.SelectMany(r => Descendants(children, r).Append(r)).Where(pid => !excluded.Contains(pid)).ToHashSet();

        var matches = all.Where(p => inLaunch.Contains(p.Pid) && Names(table.CommandLine(p.Pid), exe)).Select(p => p.Pid).ToHashSet();
        if (matches.Count == 0) return [];
        // The deepest matches: no other match below them.
        var roots = matches.Where(pid => !Descendants(children, pid).Any(matches.Contains)).OrderBy(pid => pid).ToList();

        var result = new List<ProcessEntry>();
        var seen = new HashSet<int>();
        foreach (var root in roots)
            foreach (var pid in Descendants(children, root).Prepend(root))
            {
                if (!seen.Add(pid) || excluded.Contains(pid) || !inLaunch.Contains(pid) || !byPid.TryGetValue(pid, out var entry)) continue;
                if (IsWineServer(entry, table)) continue;
                result.Add(entry);
            }
        return result;
    }

    /// <summary>Steam's reaper running one launch of <paramref name="appId"/>: <c>… reaper SteamLaunch AppId=&lt;id&gt; -- …</c>.</summary>
    public static bool IsSteamReaperFor(IReadOnlyList<string> args, int appId) => Spotlight.SteamRunningApps.AppIdOf(args) == appId;

    /// <summary>
    /// The Linux path an argument names (Wine's <c>Z:\</c> spelling, or a rooted path, made full), or null: what
    /// <see cref="Names"/> compares, for a lookup built once (council r1).
    /// </summary>
    public static string? PathNamed(string raw)
    {
        var arg = raw.Trim();
        if (arg.Length == 0) return null;
        if (WinePaths.FromZDrive(arg) is { } unix) return unix;
        if (!Path.IsPathRooted(arg)) return null;
        try { return Path.GetFullPath(arg); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    /// <summary>Whether one of <paramref name="args"/> names <paramref name="exe"/> (a full Linux path, or Wine's <c>Z:\</c> spelling).</summary>
    public static bool Names(IReadOnlyList<string> args, string exe)
    {
        foreach (var raw in args)
        {
            var arg = raw.Trim();
            if (arg.Length == 0) continue;
            if (string.Equals(arg, exe, StringComparison.Ordinal)) return true;
            if (WinePaths.FromZDrive(arg) is { } unix)
            {
                if (string.Equals(unix, exe, StringComparison.Ordinal)) return true;
                continue;
            }
            if (!Path.IsPathRooted(arg)) continue;
            try { if (string.Equals(Path.GetFullPath(arg), exe, StringComparison.Ordinal)) return true; }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
        }
        return false;
    }

    private static bool IsWineServer(ProcessEntry entry, IProcessTable table)
    {
        if (entry.Name.Equals("wineserver", StringComparison.Ordinal)) return true;
        var args = table.CommandLine(entry.Pid);
        return args.Count > 0 && Path.GetFileName(args[0]).Equals("wineserver", StringComparison.Ordinal);
    }

    private static IEnumerable<int> Descendants(Dictionary<int, List<int>> children, int root)
    {
        var queue = new Queue<int>();
        var seen = new HashSet<int> { root };
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var pid = queue.Dequeue();
            if (!children.TryGetValue(pid, out var kids)) continue;
            foreach (var kid in kids)
                if (seen.Add(kid))
                {
                    yield return kid;
                    queue.Enqueue(kid);
                }
        }
    }
}

/// <summary>
/// Wine's <c>Z:</c> drive (the Linux root) in a Windows path: <c>Z:\games\A.exe</c> → <c>/games/A.exe</c>; null for other paths.
/// Council r1 (the owner's real-game test, a game the Xbox app installed): Wine may give a process its NT object path, <c>\??\Z:\…</c>
/// (or the Win32 long-path form <c>\\?\Z:\…</c>); the prefix is taken off first.
/// </summary>
public static class WinePaths
{
    public static string? FromZDrive(string arg)
    {
        arg = arg.Trim();
        if (arg.StartsWith(@"\??\", StringComparison.Ordinal) || arg.StartsWith(@"\\?\", StringComparison.Ordinal)) arg = arg[4..];
        return arg.Length > 3 && arg[0] is 'Z' or 'z' && arg[1] == ':' && arg[2] is '\\' or '/' ? arg[2..].Replace('\\', '/') : null;
    }
}

/// <summary>The processes a process runs under.</summary>
public static class ProcessChain
{
    /// <summary>Its parents, nearest first (at most 64: a loop in a broken table ends).</summary>
    public static List<int> Parents(IProcessTable table, int pid)
    {
        var list = new List<int>();
        var seen = new HashSet<int> { pid };
        while (list.Count < 64 && table.Get(pid) is { ParentPid: > 0 } entry && seen.Add(entry.ParentPid))
        {
            list.Add(entry.ParentPid);
            pid = entry.ParentPid;
        }
        return list;
    }
}
