// Skill.cs -- the agent skill that teaches coding agents to use rhi-cli (upstream RHI.Cli's, #329): printed by
// `rhi-cli skill`, written into agents' skill folders by `rhi-cli skill --install`. The copy is stamped with this
// rhi-cli's version and command so an agent can tell when its skill is older than the rhi-cli it calls.

using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace RHI.Cli;

public static class Skill
{
    public const string Name = "rhi-cli";

    public static string Version { get; } =
        typeof(Skill).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0";

    /// <summary>
    /// SKILL.md with its <c>rhi-version</c> and <c>rhi-cli</c> lines set to this rhi-cli's version and command
    /// (RHI's folder differs between installs, and the AppImage's rhi-cli isn't on PATH).
    /// </summary>
    public static string Text()
    {
        using var stream = typeof(Skill).Assembly.GetManifestResourceStream("SKILL.md")
                           ?? throw new InvalidOperationException("SKILL.md isn't embedded in rhi-cli");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return Stamp(reader.ReadToEnd(), Version, Command());
    }

    /// <summary>
    /// How to run this rhi-cli: from an AppImage, the AppImage with <c>--cli</c> (its mount path changes every run);
    /// otherwise this program's own path (/opt/rhi-linux/rhi-cli for the .deb / .rpm, the install folder otherwise).
    /// </summary>
    public static string Command()
    {
        var appImage = Environment.GetEnvironmentVariable("APPIMAGE");
        if (!string.IsNullOrEmpty(appImage) && Path.IsPathRooted(appImage) && File.Exists(appImage)) return appImage + " --cli";
        return Environment.ProcessPath ?? "rhi-cli";
    }

    public static string Stamp(string skill, string version, string cliPath)
    {
        skill = MetadataLine("rhi-version").Replace(skill, $"${{indent}}rhi-version: {version}", 1);
        var yamlPath = cliPath.Replace("'", "''"); // single-quoted YAML: backslashes stay literal, quotes double
        return MetadataLine("rhi-cli").Replace(skill, $"${{indent}}rhi-cli: '{yamlPath}'", 1);
    }

    private static Regex MetadataLine(string key) => new($@"^(?<indent>[ \t]*){Regex.Escape(key)}:.*$", RegexOptions.Multiline);

    /// <summary>
    /// The skill folders <c>npx skills</c> uses for the agents found on this machine: the shared ~/.agents/skills
    /// always, plus Claude Code, GitHub Copilot and Cursor when their home folders exist.
    /// </summary>
    public static IReadOnlyList<string> DefaultTargets()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var targets = new List<string> { Path.Combine(home, ".agents", "skills") };

        var claude = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir ? dir : Path.Combine(home, ".claude");
        foreach (var agentHome in new[] { claude, Path.Combine(home, ".copilot"), Path.Combine(home, ".cursor") })
            if (Directory.Exists(agentHome))
                targets.Add(Path.Combine(agentHome, "skills"));
        return targets;
    }

    /// <summary>Files written or removed, and "path: reason" for each folder that failed.</summary>
    public record Outcome(IReadOnlyList<string> Done, IReadOnlyList<string> Failed);

    /// <summary>Writes <c>rhi-cli/SKILL.md</c> under each skills folder, once per real folder.</summary>
    public static Outcome Install(IEnumerable<string> skillsFolders)
    {
        var text = Text();
        return ForEachRealSkillDir(skillsFolders, create: true, skillDir =>
        {
            var file = Path.Combine(skillDir, "SKILL.md");
            // Through a temp file: a hard-linked SKILL.md gets replaced, not written through into the other file. S12: the
            // temp file has a name nobody can predict and is created exclusively (O_EXCL: never an existing file or link).
            var temp = Path.Combine(skillDir, $".SKILL.md.{Guid.NewGuid():N}.tmp");
            try
            {
                using (var stream = new FileStream(temp, new FileStreamOptions
                       {
                           Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                           UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
                       }))
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                    writer.Write(text);
                File.Move(temp, file, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            return file;
        });
    }

    /// <summary>Removes <c>rhi-cli/SKILL.md</c> (only when it is this skill) and the folder when that leaves it empty.</summary>
    public static Outcome Uninstall(IEnumerable<string> skillsFolders)
        => ForEachRealSkillDir(skillsFolders, create: false, skillDir =>
        {
            var file = Path.Combine(skillDir, "SKILL.md");
            if (!File.Exists(file)) return null;
            if (!IsThisSkill(File.ReadAllText(file)))
                throw new IOException("its SKILL.md isn't the rhi-cli skill; left alone");
            File.Delete(file);
            if (!Directory.EnumerateFileSystemEntries(skillDir).Any()) Directory.Delete(skillDir);
            return file;
        });

    public static bool IsThisSkill(string skillText)
        => Regex.IsMatch(skillText, @"\A﻿?---\r?\n(?:.*\r?\n)*?name:\s*rhi-cli\s*\r?\n", RegexOptions.None, TimeSpan.FromSeconds(1));

    private static Outcome ForEachRealSkillDir(IEnumerable<string> skillsFolders, bool create, Func<string, string?> action)
    {
        var done = new List<string>();
        var failed = new List<string>();
        var realFolders = new HashSet<string>(StringComparer.Ordinal); // Linux paths are case-sensitive
        foreach (var folder in skillsFolders)
        {
            var skillDir = Path.GetFullPath(Path.Combine(folder, Name));
            try
            {
                if (create) Directory.CreateDirectory(skillDir);
                else if (!Directory.Exists(skillDir)) continue;
                if (!realFolders.Add(RealPath(skillDir))) continue; // a link to a folder already handled
                if (action(skillDir) is { } file) done.Add(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed.Add($"{skillDir}: " + (ex is UnauthorizedAccessException ? "not allowed (permissions)" : "couldn't be written"));
            }
        }
        return new Outcome(done, failed);
    }

    /// <summary>The path with every symlink or junction along it resolved (~/.agents/skills is often a link).</summary>
    private static string RealPath(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full)!;
        var current = root;
        foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (new DirectoryInfo(current).ResolveLinkTarget(returnFinalTarget: true) is { } target)
                current = target.FullName;
        }
        return current.TrimEnd(Path.DirectorySeparatorChar);
    }
}
