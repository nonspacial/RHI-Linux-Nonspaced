using System.Text;

namespace RHI.Platform.Linux.Deployment;

/// <summary>Settings › ReShade, RenoDX &amp; Luma › ReShade menu position (#349, upstream 2.9.6.3 <c>ReShadeOverlayDock</c>).</summary>
public enum ReShadeMenuPosition
{
    /// <summary>ReShade default: every game's layout is left alone (ReShade starts on the left).</summary>
    Default,
    Left,
    Right,
}

/// <summary>
/// #349: the three ReShade looks Settings › ReShade, RenoDX &amp; Luma writes into a game's ReShade.ini (and its numbered
/// <c>ReShadeN.ini</c> files, never <c>ReShadePreset.ini</c>), as pure edits of the file's lines:
/// <list type="bullet">
/// <item><b>Startup banner</b> (upstream 2.9.6.10 <c>ReShadeStartupBanner</c>): ReShade 6.9 shows no banner text when
/// <c>[OVERLAY] TutorialProgress</c> is 5 or more (ReShade's <c>runtime_gui.cpp</c>: <c>show_spinner = … ||
/// _tutorial_index &gt;= 5</c>, and the banner's text is drawn only when <c>!show_spinner</c>); 4 is "tutorial finished",
/// which RHI's templates write, and 0–3 are tutorial steps. Older ReShade versions still show it.</item>
/// <item><b>Built-in add-ons</b> (upstream 2.9.5 <c>AuxInstallService.ShippedAddons</c>): RHI's templates turn ReShade's
/// Generic Depth and Effect Runtime Sync off in <c>[ADDON] DisabledAddons</c>; Enabled takes the two names out again.</item>
/// <item><b>ReShade menu position</b> (upstream 2.9.6.3 <c>ReShadeOverlayDock</c>): ReShade keeps its dock layout in
/// <c>[OVERLAY] Docking</c> and <c>Window</c>, Dear ImGui settings lines joined with ',' (a real comma is ",,"). The dock
/// space is split left / right; the half holding the menu's windows comes first for Left (ReShade's default) and the
/// central node first for Right. A file without a layout gets ReShade's own default layout written the other way round
/// for Right; a layout the user arranged another way is left alone.</item>
/// </list>
/// </summary>
public static class ReShadeIniLook
{
    public const string TutorialKey = "TutorialProgress";
    internal const int TutorialDone = 4;
    internal const int BannerHidden = 5;

    /// <summary>ReShade's built-in add-ons RHI's templates disable.</summary>
    public static readonly IReadOnlyList<string> BuiltInAddons = ["Generic Depth", "Effect Runtime Sync"];

    /// <summary>
    /// Hides (TutorialProgress=5) or shows the startup banner. Shown only undoes a hidden banner (5 or more back to 4): a
    /// tutorial part way through is left alone. True when a line changed.
    /// </summary>
    public static bool SetStartupBanner(List<string> lines, bool hidden)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var current = IniLines.Get(lines, "OVERLAY", TutorialKey);
        if (current is null) return hidden && IniLines.Set(lines, "OVERLAY", TutorialKey, BannerHidden.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var isHidden = int.TryParse(current, out var value) && value >= BannerHidden;
        if (isHidden == hidden) return false;
        return IniLines.Set(lines, "OVERLAY", TutorialKey, (hidden ? BannerHidden : TutorialDone).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Edits <c>[ADDON] DisabledAddons</c> only, keeping every other line and any other disabled add-on (an entry may carry
    /// ReShade's "@file" suffix; the name before it is compared). Enabled with no such line changes nothing; disabled adds
    /// the line (and the section) when missing. True when a line changed.
    /// </summary>
    public static bool SetBuiltInAddons(List<string> lines, bool enabled, IReadOnlyCollection<string>? names = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var addons = names ?? BuiltInAddons;
        var (start, end) = IniLines.FindSection(lines, "ADDON");
        var keyLine = start < 0 ? -1 : IniLines.FindKey(lines, start + 1, end, "DisabledAddons");
        if (keyLine < 0)
        {
            if (enabled) return false;
            var line = "DisabledAddons=" + string.Join(",", addons);
            if (start >= 0) lines.Insert(start + 1, line);
            else lines.InsertRange(0, ["[ADDON]", line, ""]);
            return true;
        }

        static string NameOf(string entry)
        {
            var at = entry.IndexOf('@');
            return (at >= 0 ? entry[..at] : entry).Trim();
        }
        bool IsBuiltIn(string entry) => addons.Any(a => a.Equals(NameOf(entry), StringComparison.OrdinalIgnoreCase));

        var raw = lines[keyLine];
        var eq = raw.IndexOf('=');
        var entries = raw[(eq + 1)..].Split(',').Select(e => e.Trim()).Where(e => e.Length > 0).ToList();
        if (enabled) entries.RemoveAll(IsBuiltIn);
        else
            foreach (var addon in addons)
                if (!entries.Any(e => NameOf(e).Equals(addon, StringComparison.OrdinalIgnoreCase)))
                    entries.Add(addon);
        var updated = raw[..(eq + 1)] + string.Join(",", entries);
        if (updated == raw) return false;
        lines[keyLine] = updated;
        return true;
    }

    // ReShade's dock space id is ImGui's hash of "ViewportDockspace" inside its "Viewport" window: the same in every game.
    private const string RootId = "0xB0DF600F";
    private const string WindowsNode = "0x00000001";
    private const string CentralNode = "0x00000002";

    private static readonly string[] FreshRightLayout =
    [
        "[Docking][Data]",
        $"DockSpace   ID={RootId} Pos=8,,8 Size=1904,,1064 Split=X",
        $"  DockNode  ID={CentralNode} Parent={RootId} SizeRef=1237,,1064 CentralNode=1",
        $"  DockNode  ID={WindowsNode} Parent={RootId} SizeRef=667,,1064",
    ];

    /// <summary>ReShade's own windows, in its tab order.</summary>
    private static readonly string[] MenuWindows = ["###home", "###addons", "###settings", "###statistics", "###log", "###about"];

    /// <summary>Windows of add-ons RHI installs (titles as ReShade saves them), so a written layout docks them with the menu.</summary>
    private static readonly string[] AddonWindows =
    [
        "RenoDX", "ReLimiter", "DC", "RenoDX DLSS", "RenoDX-DLSSNR", "RenoDX Upgrade", "RenoDX DevKit",
        "RenoDX Pipeline Insert", "MFG Unlock", "HSF", "GITC Uplift", "Luma", "DLSS 5 Neural Rendering",
        "DLSS 5 Bridge", "CRCGI Injector", "XPAR", "Discord HDR Fix",
    ];

    /// <summary>
    /// Docks ReShade's menu on <paramref name="position"/>. Nothing changes for Default; a layout already that way; a file
    /// without a layout and Left (ReShade's default); or a layout that is not the plain left / right split (the user undocked
    /// the menu or arranged it another way). True when a line changed.
    /// </summary>
    public static bool SetMenuPosition(List<string> lines, ReShadeMenuPosition position)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (position == ReShadeMenuPosition.Default) return false;
        var (section, sectionEnd) = IniLines.FindSection(lines, "OVERLAY");
        var dockLine = section < 0 ? -1 : IniLines.FindKey(lines, section + 1, sectionEnd, "Docking");
        var entries = dockLine >= 0 ? SplitList(RawValue(lines[dockLine])) : [];

        if (!entries.Any(IsNode))
        {
            if (position == ReShadeMenuPosition.Left) return false;
            if (section < 0)
            {
                if (lines.Count > 0 && !string.IsNullOrWhiteSpace(lines[^1])) lines.Add("");
                lines.Add("[OVERLAY]");
                section = lines.Count - 1;
            }
            var docking = "Docking=" + string.Join(",", FreshRightLayout);
            if (dockLine >= 0) lines[dockLine] = docking;
            else
            {
                lines.Insert(section + 1, docking);
                dockLine = section + 1;
            }
            (_, sectionEnd) = IniLines.FindSection(lines, "OVERLAY");
            var windowLine = IniLines.FindKey(lines, section + 1, sectionEnd, "Window");
            var windows = windowLine >= 0 ? SplitList(RawValue(lines[windowLine])) : [];
            AddMissingWindows(windows);
            var windowText = "Window=" + string.Join(",", windows);
            if (windowLine >= 0) lines[windowLine] = windowText;
            else lines.Insert(dockLine + 1, windowText);
            return true;
        }

        var root = entries.FindIndex(e => e.TrimStart().StartsWith("DockSpace", StringComparison.Ordinal) && HasToken(e, "Split=X"));
        if (root < 0 || TokenValue(entries[root], "ID=") is not { } rootId) return false;
        var rootIndent = Indent(entries[root]);
        var end = root + 1;
        while (end < entries.Count && Indent(entries[end]) > rootIndent) end++;
        var starts = new List<int>();
        for (var i = root + 1; i < end; i++)
            if (string.Equals(TokenValue(entries[i], "Parent="), rootId, StringComparison.OrdinalIgnoreCase))
                starts.Add(i);
        if (starts.Count != 2 || starts[0] != root + 1) return false;
        var first = entries.GetRange(starts[0], starts[1] - starts[0]);
        var second = entries.GetRange(starts[1], end - starts[1]);
        var firstIsCentral = first.Any(e => HasToken(e, "CentralNode=1"));
        var secondIsCentral = second.Any(e => HasToken(e, "CentralNode=1"));
        if (firstIsCentral == secondIsCentral) return false; // not a menu half and a game half
        var menuIsLeft = secondIsCentral;
        if ((position == ReShadeMenuPosition.Left) == menuIsLeft) return false;
        var rebuilt = entries.GetRange(0, root + 1);
        rebuilt.AddRange(second);
        rebuilt.AddRange(first);
        rebuilt.AddRange(entries.GetRange(end, entries.Count - end));
        lines[dockLine] = lines[dockLine][..(lines[dockLine].IndexOf('=') + 1)] + string.Join(",", rebuilt);
        return true;
    }

    /// <summary>The saved Settings text as a position (anything unknown is Default).</summary>
    public static ReShadeMenuPosition ParsePosition(string? value)
        => Enum.TryParse<ReShadeMenuPosition>(value, ignoreCase: true, out var position) && Enum.IsDefined(position) ? position : ReShadeMenuPosition.Default;

    private static void AddMissingWindows(List<string> windows)
    {
        bool Has(string name) => windows.Any(w => w.Equals($"[Window][{name}]", StringComparison.Ordinal));
        var order = 0;
        foreach (var name in MenuWindows.Concat(AddonWindows))
        {
            if (!Has(name))
            {
                windows.Add($"[Window][{name}]");
                windows.Add("Collapsed=0");
                windows.Add($"DockId={WindowsNode},,{order}");
            }
            order++;
        }
        if (!Has("###editor"))
        {
            windows.Add("[Window][###editor]");
            windows.Add("Collapsed=0");
            windows.Add($"DockId={CentralNode}");
        }
    }

    // The value exactly as written (IniLines.ValueOf trims; the dock entries' leading spaces are their nesting).
    private static string RawValue(string line) => line[(line.IndexOf('=') + 1)..];

    /// <summary>Splits a ReShade list value on single commas; ",," is a real comma and stays in the item as written.</summary>
    internal static List<string> SplitList(string value)
    {
        var items = new List<string>();
        var current = new StringBuilder();
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == ',')
            {
                if (i + 1 < value.Length && value[i + 1] == ',') { current.Append(",,"); i++; }
                else { items.Add(current.ToString()); current.Clear(); }
            }
            else current.Append(value[i]);
        }
        items.Add(current.ToString());
        return items;
    }

    private static bool IsNode(string entry)
    {
        var t = entry.TrimStart();
        return t.StartsWith("DockSpace", StringComparison.Ordinal) || t.StartsWith("DockNode", StringComparison.Ordinal);
    }

    private static int Indent(string entry) => entry.Length - entry.TrimStart().Length;

    private static bool HasToken(string entry, string token)
        => entry.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(t => t.Equals(token, StringComparison.Ordinal));

    private static string? TokenValue(string entry, string prefix)
        => entry.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(t => t.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
}
