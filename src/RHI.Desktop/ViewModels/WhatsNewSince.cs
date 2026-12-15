using System.Text;
using System.Text.RegularExpressions;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Network;
using RHI.Platform.Linux.Paths;

namespace RHI.Desktop.ViewModels;

/// <summary>
/// #326 (upstream 2.9.6 <c>PatchNotesChanges</c> and <c>DialogService.RotatePatchNotesSnapshot</c>): What's New starts with
/// what changed since the version you had. RHI keeps a copy of the notes it last ran with ("seen") and, on the first start
/// of a newer version, the copy before it becomes "previous". Lines of the current notes that the previous copy did not
/// have (ignoring spacing, and skipping rewordings of what was there) are listed under "Changed since …" above the newest
/// section, grouped under the <c>###</c> heading they sit in; the full notes follow as before.
/// Shown only when the running build is a beta (upstream's user decision: not on a full release, even coming from one of
/// its betas). Linux: the notes are this project's CHANGELOG.md, compared as a whole.
/// </summary>
public sealed class WhatsNewSince
{
    private const string SeenNotes = "seen.md", SeenVersion = "seen.version";
    private const string PreviousNotes = "previous.md", PreviousVersion = "previous.version";

    /// <summary>Share of a line's three-word phrases already in the earlier notes at which it counts as a rewording (upstream: 0.3).</summary>
    public const double RewordingThreshold = 0.3;

    public WhatsNewSince(string? folder = null) => Folder = folder ?? Path.Combine(LinuxPaths.RhiData, "whats-new");

    public string Folder { get; }

    /// <summary>
    /// The first start of a new version: the saved copy of the last version's notes becomes "previous" and this version's
    /// notes are saved as "seen". Returns the version RHI ran before when this start follows an update to a newer one
    /// (the status bar says "Updated to RHI …"), else null (same version, a fresh start, or a downgrade).
    /// </summary>
    public string? Rotate(string currentVersion, string currentNotes)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var seen = Path.Combine(Folder, SeenNotes);
            var seenVersionPath = Path.Combine(Folder, SeenVersion);
            var seenVersion = File.Exists(seenVersionPath) ? File.ReadAllText(seenVersionPath).Trim() : null;
            if (seenVersion == currentVersion && File.Exists(seen)) return null;
            if (!string.IsNullOrEmpty(seenVersion) && File.Exists(seen))
            {
                File.Copy(seen, Path.Combine(Folder, PreviousNotes), overwrite: true);
                File.WriteAllText(Path.Combine(Folder, PreviousVersion), seenVersion);
            }
            File.WriteAllText(seen, currentNotes);
            File.WriteAllText(seenVersionPath, currentVersion);
            var before = AppVersion.TryParse(seenVersion);
            return before is not null && AppVersion.Comparer.Compare(before, AppVersion.TryParse(currentVersion)) < 0 ? seenVersion : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("whats-new", "Could not keep a copy of the notes for What's New's 'Changed since'", ex);
            return null;
        }
    }

    /// <summary>The "Changed since …" block for the running version, or null when there is nothing to show.</summary>
    public string? ChangedSinceBlock(string currentVersion, string currentNotes)
    {
        try
        {
            var previousPath = Path.Combine(Folder, PreviousNotes);
            var previousVersionPath = Path.Combine(Folder, PreviousVersion);
            if (!File.Exists(previousPath) || !File.Exists(previousVersionPath)) return null;
            var previousVersion = File.ReadAllText(previousVersionPath).Trim();
            var before = AppVersion.TryParse(previousVersion);
            var current = AppVersion.TryParse(currentVersion);
            if (before is null || current is null || AppVersion.Comparer.Compare(before, current) >= 0) return null;
            if (!current.IsPrerelease) return null; // upstream: betas only, a full release shows just its notes
            return BuildBlock(NewLines(File.ReadAllText(previousPath), currentNotes), AppVersion.Display(previousVersion));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("whats-new", "Could not read the earlier notes for What's New's 'Changed since'", ex);
            return null;
        }
    }

    /// <summary>
    /// Lines of <paramref name="current"/> the <paramref name="previous"/> notes did not have, each with the <c>###</c> heading it
    /// sits under. Headings, rules, blank lines, bold-only sub-headings and fenced code are never listed.
    /// </summary>
    public static List<(string? Heading, string Line)> NewLines(string previous, string current)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var seenPhrases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in ContentLines(previous))
            if (ContentKey(raw) is { } key) { seen.Add(key); seenPhrases.UnionWith(Phrases(key)); }

        var result = new List<(string?, string)>();
        string? heading = null;
        foreach (var raw in ContentLines(current))
        {
            var line = raw.Trim();
            if (line.StartsWith("## ", StringComparison.Ordinal)) { heading = null; continue; }
            if (line.StartsWith("### ", StringComparison.Ordinal)) { heading = line[4..].Trim(); continue; }
            if (ContentKey(line) is not { } key || seen.Contains(key) || IsRewording(key, seenPhrases)) continue;
            result.Add((heading, line));
        }
        return result;
    }

    /// <summary>Markdown for the block (upstream: "### Changed since 2.9.6 beta 2", then the lines under bold headings).</summary>
    public static string? BuildBlock(IReadOnlyList<(string? Heading, string Line)> lines, string sinceLabel)
    {
        if (lines.Count == 0) return null;
        var block = new StringBuilder();
        block.Append("### ").Append(UiLocalizationService.Format("Wn.ChangedSince", sinceLabel)).Append("\n\n");
        string? lastHeading = null;
        var first = true;
        foreach (var (heading, line) in lines)
        {
            if (first || heading != lastHeading)
            {
                if (!first) block.Append('\n');
                if (heading is not null) block.Append("**").Append(heading).Append("**\n\n");
                lastHeading = heading;
                first = false;
            }
            block.Append(line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal) || Regex.IsMatch(line, @"^\d+\. ")
                ? line : "- " + line).Append('\n');
        }
        return block.ToString().TrimEnd('\n');
    }

    /// <summary>Puts the block straight under the section's <c>##</c> heading line, with a rule before the full notes.</summary>
    public static string InsertBlock(string sectionMarkdown, string block)
    {
        if (!sectionMarkdown.StartsWith("## ", StringComparison.Ordinal)) return block + "\n\n---\n\n" + sectionMarkdown;
        var newline = sectionMarkdown.IndexOf('\n');
        var heading = newline < 0 ? sectionMarkdown : sectionMarkdown[..newline];
        var rest = newline < 0 ? "" : sectionMarkdown[(newline + 1)..].TrimStart('\n', '\r');
        return heading + "\n\n" + block + "\n\n---\n\n" + rest;
    }

    // The notes' lines outside fenced code blocks.
    private static IEnumerable<string> ContentLines(string notes)
    {
        var inFence = false;
        foreach (var raw in notes.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var trimmed = raw.TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                inFence = !inFence;
                continue;
            }
            if (!inFence) yield return raw;
        }
    }

    private static bool IsRewording(string key, HashSet<string> seenPhrases)
    {
        var phrases = Phrases(key);
        if (phrases.Count == 0) return false;
        return (double)phrases.Count(seenPhrases.Contains) / phrases.Count >= RewordingThreshold;
    }

    private static HashSet<string> Phrases(string text)
    {
        var words = Regex.Matches(text.ToLowerInvariant(), "[a-z0-9]+").Select(match => match.Value).ToList();
        var set = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i + 2 < words.Count; i++) set.Add(words[i] + " " + words[i + 1] + " " + words[i + 2]);
        return set;
    }

    private static string? ContentKey(string raw)
    {
        var line = raw.Trim();
        if (line.Length == 0 || line.StartsWith('#') || line == "---" || line == ">") return null;
        if (Regex.IsMatch(line, @"^\*\*[^*]+\*\*$")) return null;
        return Regex.Replace(line, @"\s+", " ");
    }
}
