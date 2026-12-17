using System.Text;
using RHI.Core.Deployment;
using RHI.Core.Models;

namespace RHI.Platform.Linux.Deployment;

internal sealed record ReShadeIniApplyResult(
    string Path,
    bool ExistedBefore,
    bool CreatedByRhi,
    bool EffectKeyCreated,
    bool TextureKeyCreated,
    IReadOnlyList<string> AddedEffectPaths,
    IReadOnlyList<string> AddedTexturePaths,
    string Sha256)
{
    /// <summary>Fix round 1 C3 (GitHub #1): the <c>[ADDON] AddonPath</c> value this write added (a Nexus title's), or null.</summary>
    public string? AddonPathAdded { get; init; }
}

/// <summary>
/// What an install (or "Deploy ReShade.ini") writes into a game's ReShade.ini besides RHI's shader search paths (#181;
/// upstream 2.8.7 <c>AuxInstallService.MergeRsIni</c>): the user's template and the Settings values. Null members are
/// left alone. Built by <c>ReShadeGlobalSettingsApplier.InstallDefaults</c>.
/// </summary>
public sealed record ReShadeIniDefaults
{
    /// <summary>
    /// The template's bytes (<see cref="UserIniTemplates"/>). A new ReShade.ini starts as a copy of it; into an existing
    /// file it only adds the keys the file lacks (#208, owner decision, unlike upstream's <c>MergeRsIni</c>), unless
    /// <see cref="TemplateKeysWin"/> is set.
    /// </summary>
    public byte[]? Template { get; init; }

    /// <summary>
    /// The template's keys overwrite the game's values (upstream's merge). Only the explicit ⚙ "Deploy ReShade.ini" sets
    /// it: the user asked for the template to be written. ReShade's install and update leave it off (#208).
    /// </summary>
    public bool TemplateKeysWin { get; init; }

    /// <summary>Leave the template's <c>PreprocessorDefinitions</c> out (upstream strips the RDR2 template's Vulkan depth settings on DirectX installs).</summary>
    public bool SkipPreprocessorDefinitions { get; init; }

    /// <summary><c>[SCREENSHOT] SavePath</c>, already in the Windows form the game sees.</summary>
    public string? ScreenshotSavePath { get; init; }

    /// <summary><c>[INPUT] KeyOverlay</c> (upstream writes it at install only when it differs from Home).</summary>
    public string? OverlayHotkey { get; init; }

    /// <summary><c>[INPUT] KeyScreenshot</c> (upstream writes it at install only when it differs from Print Screen).</summary>
    public string? ScreenshotHotkey { get; init; }

    /// <summary><c>[OVERLAY] VariableListUseTabs</c>: true = Tabs, false = Tree.</summary>
    public bool? VariableListUseTabs { get; init; }

    /// <summary>#349: true hides ReShade 6.9's startup banner, false undoes a hidden one, null leaves it (<see cref="ReShadeIniLook.SetStartupBanner"/>).</summary>
    public bool? StartupBannerHidden { get; init; }

    /// <summary>#349: true keeps ReShade's built-in add-ons on, false turns them off, null leaves them (<see cref="ReShadeIniLook.SetBuiltInAddons"/>).</summary>
    public bool? BuiltInAddonsEnabled { get; init; }

    /// <summary>#349: the side ReShade's menu is docked on; null or Default leaves the layout (<see cref="ReShadeIniLook.SetMenuPosition"/>).</summary>
    public ReShadeMenuPosition? MenuPosition { get; init; }

    /// <summary>
    /// #206: the preset RHI selected in this game (<c>[GENERAL] PresetPath=.\&lt;name&gt;</c>), written only into a NEW
    /// ReShade.ini: an update or a shader change regenerates RHI's unchanged file from the template, and the regenerated
    /// file keeps RHI's preset selection. Never written into an existing file (the user may have chosen another preset or
    /// none). Set by <see cref="ReShadePresetService.KeepingSelection"/>.
    /// </summary>
    public string? PresetFileName { get; init; }
}

/// <summary>
/// Conservative ReShade.ini editor. Existing user settings are preserved byte-for-byte except for RHI-owned shader
/// search-path tokens and, when the caller passes <see cref="ReShadeIniDefaults"/>, the template keys the file lacks
/// (every template key for Deploy, #208) and the Settings values (#181). Every write goes through the one user-file path
/// (atomic, a read-only file stays read-only).
/// </summary>
internal static class ReShadeIniManager
{
    private const string IniName = "ReShade.ini";
    internal const string EffectKey = "EffectSearchPaths";
    internal const string TextureKey = "TextureSearchPaths";

    /// <param name="gameRoot">The game's install folder (a ReShade.ini link may point into it; see <see cref="LinkPolicy"/>).</param>
    public static ReShadeIniApplyResult Apply(
        string gameDirectory,
        IReadOnlyList<string> effectPaths,
        IReadOnlyList<string> texturePaths,
        ReShadeIniDefaults? defaults = null,
        string? gameRoot = null,
        string? addonPath = null)
    {
        var path = ResolveIniPath(gameDirectory);
        var existed = File.Exists(path);
        var effectAdded = new List<string>();
        var textureAdded = new List<string>();

        if (!existed && defaults?.Template is null)
        {
            var effects = effectPaths.Count > 0 ? string.Join(',', effectPaths) : @".\reshade-shaders\Shaders\**";
            var textures = texturePaths.Count > 0 ? string.Join(',', texturePaths) : @".\reshade-shaders\Textures\**";
            effectAdded.AddRange(effectPaths);
            textureAdded.AddRange(texturePaths);
            List<string> baseline =
            [
                "[ADDON]",
                "DisabledAddons=Generic Depth,Effect Runtime Sync",
                "",
                "[GENERAL]",
                $"EffectSearchPaths={effects}",
                $"TextureSearchPaths={textures}",
                "",
                "[OVERLAY]",
                "TutorialProgress=4"
            ];
            if (defaults is not null) ApplySettings(baseline, defaults);
            var addonAdded = !string.IsNullOrWhiteSpace(addonPath) && IniLines.Get(baseline, "ADDON", "AddonPath") is null;
            if (addonAdded) IniLines.Set(baseline, "ADDON", "AddonPath", addonPath!); // GitHub #1
            SelectPresetInNewFile(baseline, defaults);
            Write(path, baseline, gameDirectory, gameRoot);
            return new(path, false, true, true, true, effectAdded, textureAdded, FileHash.Sha256Hex(path)) { AddonPathAdded = addonAdded ? addonPath : null };
        }

        // A new file starts as a copy of the template (upstream copies it as-is); an existing one gets the template merged.
        var lines = existed ? File.ReadAllLines(path).ToList()
            : TemplateLines(defaults!.Template!, defaults.SkipPreprocessorDefinitions);
        var before = existed ? lines.ToList() : null;
        var effectKeyWasMissing = !existed || IniLines.Get(lines, "GENERAL", EffectKey) is null;
        var textureKeyWasMissing = !existed || IniLines.Get(lines, "GENERAL", TextureKey) is null;
        if (existed && defaults?.Template is { } template)
            MergeTemplate(lines, IniLines.FromBytes(template), defaults.SkipPreprocessorDefinitions, effectAdded, textureAdded,
                recordTemplatePaths: true, overwrite: defaults.TemplateKeysWin);
        if (defaults is not null) ApplySettings(lines, defaults);
        if (!existed) SelectPresetInNewFile(lines, defaults);
        MergeSearchPath(lines, "GENERAL", EffectKey, effectPaths, effectAdded);
        MergeSearchPath(lines, "GENERAL", TextureKey, texturePaths, textureAdded);
        var effectKeyCreated = effectKeyWasMissing && IniLines.Get(lines, "GENERAL", EffectKey) is not null;
        var textureKeyCreated = textureKeyWasMissing && IniLines.Get(lines, "GENERAL", TextureKey) is not null;
        // GitHub #1: a Nexus title's add-on folder, only where the user (or a template) set none.
        var addonPathAdded = !string.IsNullOrWhiteSpace(addonPath) && IniLines.Get(lines, "ADDON", "AddonPath") is null;
        if (addonPathAdded) IniLines.Set(lines, "ADDON", "AddonPath", addonPath!);
        if (before is null || !lines.SequenceEqual(before, StringComparer.Ordinal))
            Write(path, lines, gameDirectory, gameRoot);

        return new(path, existed, !existed, effectKeyCreated, textureKeyCreated, effectAdded, textureAdded, FileHash.Sha256Hex(path)) { AddonPathAdded = addonPathAdded ? addonPath : null };
    }

    /// <summary>
    /// #201: <paramref name="ini"/>'s bytes with <c>[INSTALL] BasePath</c> set to <paramref name="basePath"/> (the folder
    /// ReShade takes as its base when it runs from another folder: an XNA game's GAC copy). Only that copy, RHI's own file,
    /// gets the key; the game folder's ReShade.ini (which may be a shared file every game reads) never does (review 2).
    /// </summary>
    internal static byte[] WithInstallBasePath(byte[] ini, string basePath)
    {
        var lines = IniLines.FromBytes(ini);
        IniLines.Set(lines, "INSTALL", "BasePath", basePath);
        var text = new StringBuilder();
        foreach (var line in lines) text.Append(line).Append('\n');
        return new UTF8Encoding(false).GetBytes(text.ToString());
    }

    /// <summary>The template's lines for a new ReShade.ini (its <c>[GENERAL] PreprocessorDefinitions</c> dropped when asked).</summary>
    internal static List<string> TemplateLines(byte[] template, bool skipPreprocessorDefinitions)
    {
        var lines = IniLines.FromBytes(template);
        if (skipPreprocessorDefinitions) IniLines.Remove(lines, "GENERAL", "PreprocessorDefinitions");
        return lines;
    }

    /// <summary>
    /// Merges the template into an existing file: a template key is added only where the game's file lacks that key in
    /// that section (#208: the user's own values survive installs and updates); with <paramref name="overwrite"/> (the
    /// explicit Deploy) every template key overwrites the game's value, as upstream. Keys the template does not name
    /// always stay. The two search-path lists are merged entry by entry either way (RHI owns those lists entry by entry,
    /// so removal can take back exactly what it added). A template <c>PreprocessorDefinitions</c> is left out when
    /// <paramref name="skipPreprocessorDefinitions"/> is set; the game's own line is never touched.
    /// </summary>
    internal static void MergeTemplate(List<string> lines, IReadOnlyList<string> template, bool skipPreprocessorDefinitions,
        List<string> effectAdded, List<string> textureAdded, bool recordTemplatePaths, bool overwrite)
    {
        foreach (var (section, key, value) in IniLines.Entries(template))
        {
            if (section.Length == 0) continue; // a key outside any section has nowhere to go in ReShade.ini
            if (section.Equals("GENERAL", StringComparison.OrdinalIgnoreCase))
            {
                if (key.Equals("PreprocessorDefinitions", StringComparison.OrdinalIgnoreCase) && skipPreprocessorDefinitions) continue;
                if (key.Equals(EffectKey, StringComparison.OrdinalIgnoreCase) || key.Equals(TextureKey, StringComparison.OrdinalIgnoreCase))
                {
                    var added = key.Equals(EffectKey, StringComparison.OrdinalIgnoreCase) ? effectAdded : textureAdded;
                    var scratch = new List<string>();
                    MergeSearchPath(lines, "GENERAL", key, SplitList(value), scratch);
                    if (recordTemplatePaths) added.AddRange(scratch);
                    continue;
                }
            }
            if (overwrite || IniLines.Get(lines, section, key) is null)
                IniLines.Set(lines, section, key, value);
        }
    }

    /// <summary>Writes the Settings values <paramref name="defaults"/> carries (each only when set).</summary>
    internal static void ApplySettings(List<string> lines, ReShadeIniDefaults defaults)
    {
        if (defaults.ScreenshotSavePath is { Length: > 0 } savePath) IniLines.Set(lines, "SCREENSHOT", "SavePath", savePath);
        if (defaults.OverlayHotkey is { Length: > 0 } overlay) IniLines.Set(lines, "INPUT", "KeyOverlay", overlay);
        if (defaults.ScreenshotHotkey is { Length: > 0 } screenshot) IniLines.Set(lines, "INPUT", "KeyScreenshot", screenshot);
        if (defaults.VariableListUseTabs is { } tabs) IniLines.Set(lines, "OVERLAY", "VariableListUseTabs", tabs ? "1" : "0");
        if (defaults.BuiltInAddonsEnabled is { } builtIn) ReShadeIniLook.SetBuiltInAddons(lines, builtIn);
        if (defaults.MenuPosition is { } position) ReShadeIniLook.SetMenuPosition(lines, position);
        if (defaults.StartupBannerHidden is { } hidden) ReShadeIniLook.SetStartupBanner(lines, hidden);
    }

    // #206: a new file (RHI's regenerated one) gets RHI's preset selection back.
    private static void SelectPresetInNewFile(List<string> lines, ReShadeIniDefaults? defaults)
    {
        if (defaults?.PresetFileName is { Length: > 0 } preset && Path.GetFileName(preset) == preset)
            IniLines.Set(lines, "GENERAL", "PresetPath", @".\" + preset);
    }

    /// <summary>#180: points ReShade at a preset beside it (<c>[GENERAL] PresetPath=.\name.ini</c>); creates ReShade.ini if needed.</summary>
    public static void SetPresetPath(string gameDirectory, string presetFileName, string? gameRoot = null)
    {
        var path = ResolveIniPath(gameDirectory);
        var existed = File.Exists(path);
        var lines = existed ? File.ReadAllLines(path).ToList() : [];
        if (IniLines.Set(lines, "GENERAL", "PresetPath", @".\" + presetFileName) || !existed)
            Write(path, lines, gameDirectory, gameRoot);
    }

    /// <summary>#180: removes <c>PresetPath</c> while it still names <paramref name="presetFileName"/> beside the game (ReShade then uses its default). True when the file changed.</summary>
    public static bool ClearPresetPath(string gameDirectory, string presetFileName, string? gameRoot = null)
    {
        var path = ResolveIniPath(gameDirectory);
        if (!File.Exists(path)) return false;
        var lines = File.ReadAllLines(path).ToList();
        if (IniLines.Get(lines, "GENERAL", "PresetPath") is not { } current) return false;
        var named = current.Replace('/', '\\').TrimStart('.').TrimStart('\\');
        if (!named.Equals(presetFileName, StringComparison.OrdinalIgnoreCase)) return false;
        IniLines.Remove(lines, "GENERAL", "PresetPath");
        Write(path, lines, gameDirectory, gameRoot);
        return true;
    }

    /// <param name="addonPathAdded">C3 (GitHub #1): the AddonPath RHI added; the key goes while it still holds that value.</param>
    public static void Cleanup(
        string path,
        bool createdByRhi,
        string? lastManagedHash,
        IReadOnlyList<string> effectPathsAdded,
        IReadOnlyList<string> texturePathsAdded,
        bool effectKeyCreated,
        bool textureKeyCreated,
        string? gameRoot = null,
        string? addonPathAdded = null)
    {
        if (!File.Exists(path)) return;

        // If RHI created the file and it has not changed since our last write, remove it entirely. A link is never RHI's
        // file (#207: the user's shared ReShade.ini stays linked); only RHI's own lines leave the file it points to.
        if (createdByRhi && new FileInfo(path).LinkTarget is null && !string.IsNullOrWhiteSpace(lastManagedHash) &&
            string.Equals(FileHash.Sha256Hex(path), lastManagedHash, StringComparison.OrdinalIgnoreCase))
        {
            AtomicFile.Delete(path);
            return;
        }

        // User modified the file (or it pre-dated RHI): remove only path tokens inserted by RHI.
        var lines = File.ReadAllLines(path).ToList();
        var changed = false;
        changed |= RemoveSearchPaths(lines, "GENERAL", EffectKey, effectPathsAdded, effectKeyCreated);
        changed |= RemoveSearchPaths(lines, "GENERAL", TextureKey, texturePathsAdded, textureKeyCreated);
        if (!string.IsNullOrWhiteSpace(addonPathAdded) && IniLines.Get(lines, "ADDON", "AddonPath") is { } addonPath
            && string.Equals(addonPath.Trim(), addonPathAdded.Trim(), StringComparison.Ordinal))
            changed |= IniLines.Remove(lines, "ADDON", "AddonPath");
        if (changed)
            Write(path, lines, Path.GetDirectoryName(path) ?? path, gameRoot);
    }

    /// <summary>
    /// Fix round 1 C8 (GitHub #1): <see cref="Apply(string, IReadOnlyList{string}, IReadOnlyList{string}, ReShadeIniDefaults?, string?, string?)"/>
    /// for <paramref name="game"/>, with the Nexus mapping done once: on a Nexus title the search paths become the payload's own
    /// <c>Z:\</c> paths and, with <paramref name="withAddonPath"/> (ReShade's own writes, whose record takes the key back), an
    /// AddonPath the user did not set is added. Every other game is written as before.
    /// </summary>
    /// <param name="withGameRoot">False: no game root for the link rule (the DLSS5 Feeder's own write, as before).</param>
    public static ReShadeIniApplyResult Apply(DetectedGame game, string gameDirectory, IReadOnlyList<string> effectPaths,
        IReadOnlyList<string> texturePaths, ReShadeIniDefaults? defaults = null, bool withAddonPath = true, bool withGameRoot = true)
        => Apply(gameDirectory, NexusReShadeSearchPaths.For(game, effectPaths, gameDirectory), NexusReShadeSearchPaths.For(game, texturePaths, gameDirectory),
            defaults, withGameRoot ? game.InstallPath : null, withAddonPath ? NexusReShadeSearchPaths.AddonPathFor(game, gameDirectory) : null);

    /// <summary>
    /// w14/nr-2: takes the given entries out of <c>[GENERAL]</c>'s search paths (a key left empty goes, so ReShade's default
    /// applies again); every other line stays as it is. False when nothing was there to take out.
    /// </summary>
    internal static bool RemoveSearchPathEntries(string path, IReadOnlyList<string> effects, IReadOnlyList<string> textures, string gameDirectory, string? gameRoot)
    {
        if (!File.Exists(path)) return false;
        var lines = File.ReadAllLines(path).ToList();
        var changed = RemoveSearchPaths(lines, "GENERAL", EffectKey, effects, keyCreated: true);
        changed |= RemoveSearchPaths(lines, "GENERAL", TextureKey, textures, keyCreated: true);
        if (changed) Write(path, lines, gameDirectory, gameRoot);
        return changed;
    }

    /// <summary>The entries of <c>[GENERAL] <paramref name="key"/></c> in the file at <paramref name="path"/>; null when the file or key is missing.</summary>
    internal static IReadOnlyList<string>? SearchPaths(string path, string key)
        => File.Exists(path) && IniLines.Get(File.ReadAllLines(path).ToList(), "GENERAL", key) is { } value ? SplitList(value) : null;

    internal static string ResolveIniPath(string gameDirectory)
    {
        var canonical = Path.Combine(gameDirectory, IniName);
        if (File.Exists(canonical)) return canonical;
        if (!Directory.Exists(gameDirectory)) return canonical;
        try
        {
            return Directory.EnumerateFiles(gameDirectory)
                       .FirstOrDefault(path => Path.GetFileName(path).Equals(IniName, StringComparison.OrdinalIgnoreCase))
                   ?? canonical;
        }
        catch
        {
            return canonical;
        }
    }

    /// <summary>
    /// The symlink rule for ReShade.ini and its numbered siblings (review finding 8) on the paths that write it through this
    /// class or for these settings: RHI's ReShade install (DLL or Vulkan layer), update rollback and removal, Deploy,
    /// presets, Apply to all games, Luma's ⚙ HDR setting, RenoDX's keys, and the removals of Luma Framework, the DLSS5
    /// Feeder and GITC Uplift (w15/library round 4, S13: each writes through the link it tracked and checked before its first
    /// write). A link is followed only to a file of the same name (any case) inside the game's binary folder, its install
    /// folder, or the user's ReShade config folder (<c>~/.config/ReShade</c>), where a shared ReShade.ini is kept. Some
    /// install-time edits (Luma's [Luma] keys, the Feeder's PresetPath and LoadFromDllMain tokens) and ShortFuse (install and
    /// removal) still write ReShade.ini under <see cref="AtomicFile"/>'s default (no link followed), which is stricter;
    /// ShortFuse's removal asks that refusal before its first write.
    /// </summary>
    internal static UserFileLinkPolicy LinkPolicy(string iniPath, string binaryDirectory, string? gameRoot)
    {
        var roots = new List<string> { binaryDirectory };
        if (!string.IsNullOrWhiteSpace(gameRoot)) roots.Add(gameRoot);
        roots.AddRange(RenoDxIniOverrideManager.UserReShadeConfigDirectories);
        return new UserFileLinkPolicy(Path.GetFileName(iniPath), roots, RenoDxIniOverrideManager.LinkRefusalPrefix);
    }

    /// <summary>
    /// The file a ReShade.ini write to <paramref name="iniPath"/> replaces under <see cref="LinkPolicy"/>: the link's allowed
    /// target (a shared file in the user's ReShade folder) or the path itself; throws the write's refusal. A journal tracks
    /// this file, never the link, so a rollback keeps the link and puts the shared file's content back.
    /// </summary>
    internal static string ResolveWriteTarget(string iniPath, string binaryDirectory, string? gameRoot)
        => AtomicFile.ResolveUserFileTarget(iniPath, LinkPolicy(iniPath, binaryDirectory, gameRoot));

    /// <summary>A planned ReShade.ini write under <see cref="LinkPolicy"/> (for <see cref="IniLines.WriteAll"/>).</summary>
    internal static IniFileWrite PlannedWrite(string path, IReadOnlyList<string> lines, string binaryDirectory, string? gameRoot)
        => new(path, lines, LinkPolicy(path, binaryDirectory, gameRoot));

    // One write path for ReShade.ini: atomic, a user's read-only lock kept, a symlink followed only as LinkPolicy allows.
    private static void Write(string path, IReadOnlyList<string> lines, string gameDirectory, string? gameRoot)
        => AtomicFile.ReplaceUserFileLines(path, lines, new UTF8Encoding(false), LinkPolicy(path, gameDirectory, gameRoot), ReadOnlyUserFile.WriteKeepingLock);

    private static bool MergeSearchPath(
        List<string> lines,
        string section,
        string key,
        IReadOnlyList<string> requested,
        List<string> actuallyAdded)
    {
        if (requested.Count == 0) return false;
        var (start, end) = IniLines.FindSection(lines, section);
        if (start < 0)
        {
            if (lines.Count > 0 && !string.IsNullOrWhiteSpace(lines[^1])) lines.Add("");
            lines.Add($"[{section}]");
            lines.Add($"{key}={string.Join(',', requested)}");
            actuallyAdded.AddRange(requested);
            return true;
        }

        var keyIndex = IniLines.FindKey(lines, start + 1, end, key);
        if (keyIndex < 0)
        {
            lines.Insert(end, $"{key}={string.Join(',', requested)}");
            actuallyAdded.AddRange(requested);
            return true;
        }

        var eq = lines[keyIndex].IndexOf('=');
        var raw = eq >= 0 ? lines[keyIndex][(eq + 1)..] : "";
        var values = SplitList(raw);
        var changed = false;
        foreach (var item in requested)
        {
            if (values.Any(v => v.Equals(item, StringComparison.OrdinalIgnoreCase))) continue;
            values.Add(item);
            actuallyAdded.Add(item);
            changed = true;
        }
        if (changed) lines[keyIndex] = $"{key}={string.Join(',', values)}";
        return changed;
    }

    private static bool RemoveSearchPaths(
        List<string> lines,
        string section,
        string key,
        IReadOnlyList<string> remove,
        bool keyCreated)
    {
        if (remove.Count == 0) return false;
        var (start, end) = IniLines.FindSection(lines, section);
        if (start < 0) return false;
        var keyIndex = IniLines.FindKey(lines, start + 1, end, key);
        if (keyIndex < 0) return false;
        var eq = lines[keyIndex].IndexOf('=');
        var raw = eq >= 0 ? lines[keyIndex][(eq + 1)..] : "";
        var values = SplitList(raw);
        var originalCount = values.Count;
        values.RemoveAll(value => remove.Any(item => value.Equals(item, StringComparison.OrdinalIgnoreCase)));
        if (values.Count == originalCount) return false;
        if (values.Count == 0 && keyCreated)
            lines.RemoveAt(keyIndex);
        else
            lines[keyIndex] = $"{key}={string.Join(',', values)}";
        return true;
    }

    private static List<string> SplitList(string raw)
        => raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
