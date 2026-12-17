using System.Text;
using RHI.Core.Models;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// #286 (upstream 2.9.3 <c>870f4a9</c> / 2.9.6.10 <c>SourceEngineSetup</c>), the Linux route: what RenoDX's Source engine mod
/// needs besides its add-on. Upstream puts stable DXVK's d3d9.dll beside ReShade as <c>dxgi_dxvk.dll</c> and loads it through
/// ReShade's [PROXY]. Under Proton (or a Wine prefix with DXVK) the prefix's own d3d9.dll already is DXVK, and ReShade as the
/// game's d3d9.dll loads it, so RHI Linux installs no DXVK and writes no [PROXY]; a runner without DXVK (Wine's own wined3d)
/// is refused with the reason. The rest is upstream's: <c>[GENERAL] Disable=1</c> in reshade.ini (the d3d9 runtime stays off;
/// the Vulkan runtime under DXVK draws, from <c>ReShade2.ini</c>, which RHI writes before the first start), the two
/// <c>deferSurfaceCreation</c> lines in dxvk.conf in the game's main folder, and <c>-insecure</c> in RHI's launch options.
/// </summary>
public static class RenoDxSourceSetup
{
    public const string ReShadeDll = "d3d9.dll";
    public const string SecondRuntimeIni = "ReShade2.ini";
    public const string DxvkConfName = "dxvk.conf";
    public const string LaunchArg = "-insecure";

    internal static readonly (string Key, string Value)[] DxvkConfSettings =
    [
        ("dxgi.deferSurfaceCreation", "True"),
        ("d3d9.deferSurfaceCreation", "True"),
    ];

    /// <summary>The runner has no DXVK: the prefix's d3d9.dll is Wine's own (PT-BR pair).</summary>
    public const string NoDxvkMessage =
        "RenoDX's Source engine mod runs on DXVK, and this game's Wine prefix has none: its d3d9.dll is Wine's own (wined3d). Run the game with Proton, or install DXVK in the prefix, then try again. Nothing was changed.";

    /// <summary>The launch command turns DXVK off (PT-BR pair).</summary>
    public const string WineD3dMessage =
        "RenoDX's Source engine mod runs on DXVK, and the game's launch command sets PROTON_USE_WINED3D, which turns DXVK off. Take it out of the launch command (Edit game), then try again. Nothing was changed.";

    /// <summary>Before the name ReShade is installed under when it is not RHI's d3d9.dll (PT-BR pair).</summary>
    public const string NeedsReShadeAsD3d9Prefix =
        "RenoDX's Source engine mod needs RHI's ReShade installed as d3d9.dll in the game's folder. Remove ReShade, set its DLL name to d3d9.dll, install ReShade again, then try again. Nothing was changed. ReShade is installed now as: ";

    /// <summary>DX9 HDR is the game's d3d9.dll (PT-BR pair).</summary>
    public const string DxvkHdrMessage =
        "Remove DX9 HDR first: the Source engine mod needs the game's d3d9.dll for ReShade, and runs on the DXVK your runner has. Nothing was changed.";

    /// <summary>Before a file RHI did not place where the second build's install goes (Garry's Mod) (PT-BR pair).</summary>
    public const string SecondFolderTakenPrefix =
        "A file RHI did not place is where the Source engine mod's install for the game's other build goes. Move it away, then try again. Nothing was changed: ";

    /// <summary>The game's reshade.ini is missing (RHI's ReShade writes one) (PT-BR pair).</summary>
    public const string NoReShadeIniMessage =
        "The game's reshade.ini is missing, and the Source engine mod needs its settings there. Install ReShade again, then try again. Nothing was changed.";

    /// <summary>
    /// Why the runner cannot run the mod (no DXVK), or null. Plain Wine with wined3d, or Proton told to use it, never loads
    /// ReShade's d3d9.dll over DXVK. Read from the prefix's own d3d9.dll (syswow64 for a 32-bit game).
    /// </summary>
    public static string? DxvkRefusal(DetectedGame game)
    {
        if (DxvkHdrDeploymentService.LaunchUsesWineD3d(game)) return WineD3dMessage;
        return PrefixD3d9(game) is { } d3d9 && LooksLikeDxvk(d3d9) ? null : NoDxvkMessage;
    }

    /// <summary>The prefix's d3d9.dll for the game's build (or <paramref name="architecture"/>), or null.</summary>
    public static string? PrefixD3d9(DetectedGame game, PeArchitecture? architecture = null)
    {
        if (string.IsNullOrWhiteSpace(game.PrefixPath)) return null;
        // Sol r2 S10: a 32-bit game's DLLs are in syswow64, except in a 32-bit-only prefix (#arch=win32), which has system32 only.
        var thirtyTwo = (architecture ?? GameArchitecture.Of(game)) == PeArchitecture.X86 && !ReShadeVulkanLayer.IsWin32OnlyPrefix(game.PrefixPath);
        var folder = Path.Combine(game.PrefixPath, "drive_c", "windows", thirtyTwo ? "syswow64" : "system32");
        return ReShadeDeploymentService.FindFileCaseInsensitive(folder, ReShadeDll);
    }

    private static readonly byte[] DxvkMark = "DXVK"u8.ToArray();

    /// <summary>A DXVK build carries its name (its log and environment variables); Wine's own d3d9.dll does not.</summary>
    public static bool LooksLikeDxvk(string path)
    {
        try { return File.ReadAllBytes(path).AsSpan().IndexOf(DxvkMark) >= 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    // ── reshade.ini / ReShade2.ini ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Upstream <c>EnsureSecondRuntimeIni</c>: ReShade2.ini from reshade.ini's text, so the runtime that draws starts with
    /// RHI's settings; without <c>[PROXY]</c> and <c>[GENERAL] Disable=1</c>, which are for the first runtime only.
    /// </summary>
    public static string SecondRuntimeText(string reShadeIni)
    {
        var (lines, newline) = Lines(reShadeIni);
        RemoveSection(lines, "PROXY");
        RemoveValue(lines, "GENERAL", "Disable", "1");
        return Join(lines, newline);
    }

    /// <summary>
    /// Upstream <c>ShareShaderPaths</c>: a second install's configs (Garry's Mod's other build) read the shaders RHI keeps
    /// beside the first one. Only the default paths change; paths a user set are kept.
    /// </summary>
    public static string ShareShaderPaths(string ini, string relativeToMain)
    {
        var (lines, newline) = Lines(ini);
        var rel = relativeToMain.Replace('/', '\\');
        foreach (var (key, sub) in new[] { ("EffectSearchPaths", "Shaders"), ("TextureSearchPaths", "Textures") })
        {
            var current = GetValue(lines, "GENERAL", key);
            if (current is not null && !current.Equals($@".\reshade-shaders\{sub}\**", StringComparison.OrdinalIgnoreCase)) continue;
            SetValue(lines, "GENERAL", key, $@".\{rel}\reshade-shaders\{sub}\**");
        }
        return Join(lines, newline);
    }

    /// <summary>reshade.ini with <c>[GENERAL] Disable=1</c> (a second install's copy).</summary>
    public static string WithFirstRuntimeOff(string ini)
    {
        var (lines, newline) = Lines(ini);
        SetValue(lines, "GENERAL", "Disable", "1");
        return Join(lines, newline);
    }

    // ── dxvk.conf ──────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Upstream <c>EnsureDxvkConf</c>: the two deferSurfaceCreation lines (other lines kept). <paramref name="previous"/>
    /// gets each key's line from before (null = there was none), the earliest kept across updates, so removal puts it back.
    /// </summary>
    public static string WithDxvkConf(string? existing, IDictionary<string, string?> previous)
    {
        var (lines, newline) = Lines(existing ?? "");
        foreach (var (key, value) in DxvkConfSettings)
        {
            var i = lines.FindIndex(line => KeyOf(line.Trim()) is { } k && k.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (!previous.ContainsKey(key)) previous[key] = i >= 0 ? lines[i] : null;
            var line = $"{key} = {value}";
            if (i >= 0) lines[i] = line; else lines.Add(line);
        }
        return Join(lines, newline);
    }

    /// <summary>
    /// Upstream <c>RemoveDxvkConf</c>, with the lines from before put back: RHI's lines go (a line the user changed since
    /// stays); null when nothing but blank lines is left (the file goes).
    /// </summary>
    public static string? WithoutDxvkConf(string text, IReadOnlyDictionary<string, string?> previous)
    {
        var (lines, newline) = Lines(text);
        foreach (var (key, value) in DxvkConfSettings)
        {
            var i = lines.FindIndex(line => KeyOf(line.Trim()) is { } k && k.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (i < 0 || !lines[i].Trim().Equals($"{key} = {value}", StringComparison.Ordinal)) continue; // the user's now
            if (previous.GetValueOrDefault(key) is { } before) lines[i] = before;
            else lines.RemoveAt(i);
        }
        return lines.All(string.IsNullOrWhiteSpace) ? null : Join(lines, newline);
    }

    // ── -insecure ──────────────────────────────────────────────────────────────────────────────────────────────

    // Council r2 (Astra 5): the arguments as the launcher splits them (a Windows command line, LaunchArguments.Split), so a
    // -insecure inside a quoted argument is not taken for one (the game would start with VAC on).
    private static bool IsLaunchArg(string arg) => arg.Equals(LaunchArg, StringComparison.OrdinalIgnoreCase);

    public static bool HasLaunchArg(string? args) => Launch.LaunchArguments.Split(args).Any(IsLaunchArg);

    /// <summary>The launch arguments with -insecure added as an argument of its own (unchanged when it's already there).</summary>
    public static string AddLaunchArg(string? args)
    {
        var text = args?.Trim() ?? "";
        if (HasLaunchArg(text)) return text;
        if (text.Length == 0) return LaunchArg;
        var appended = $"{text} {LaunchArg}";
        return HasLaunchArg(appended) ? appended : $"{LaunchArg} {text}"; // a quote left open at the end would take it in
    }

    /// <summary>The launch arguments without -insecure; the others exactly as they were typed.</summary>
    public static string RemoveLaunchArg(string? args)
        => string.Join(' ', Launch.LaunchArguments.Tokens(args).Where(token => !IsLaunchArg(token.Value)).Select(token => token.Raw));

    // ── INI lines (upstream's helpers) ─────────────────────────────────────────────────────────────────────────

    private static (List<string> Lines, string Newline) Lines(string text)
    {
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1); // the last line's newline
        return (lines, newline);
    }

    private static string Join(List<string> lines, string newline)
        => lines.Count == 0 ? "" : string.Join(newline, lines) + newline;

    internal static string? GetValue(List<string> lines, string section, string key)
    {
        var inSection = false;
        foreach (var line in lines)
        {
            var t = line.Trim();
            if (t.StartsWith('[')) { inSection = t.Equals($"[{section}]", StringComparison.OrdinalIgnoreCase); continue; }
            if (inSection && KeyOf(t) is { } k && k.Equals(key, StringComparison.OrdinalIgnoreCase))
                return t[(t.IndexOf('=') + 1)..].Trim();
        }
        return null;
    }

    internal static void SetValue(List<string> lines, string section, string key, string value)
    {
        int header = -1, lastInSection = -1;
        for (var i = 0; i < lines.Count; i++)
        {
            var t = lines[i].Trim();
            if (t.StartsWith('['))
            {
                if (header >= 0) break;
                if (t.Equals($"[{section}]", StringComparison.OrdinalIgnoreCase)) header = lastInSection = i;
                continue;
            }
            if (header < 0) continue;
            if (t.Length > 0) lastInSection = i;
            if (KeyOf(t) is { } k && k.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                lines[i] = $"{key}={value}";
                return;
            }
        }
        if (header >= 0) { lines.Insert(lastInSection + 1, $"{key}={value}"); return; }
        if (lines.Count > 0 && !string.IsNullOrWhiteSpace(lines[^1])) lines.Add("");
        lines.Add($"[{section}]");
        lines.Add($"{key}={value}");
    }

    internal static bool RemoveValue(List<string> lines, string section, string key, string onlyIfValue)
    {
        var inSection = false;
        for (var i = 0; i < lines.Count; i++)
        {
            var t = lines[i].Trim();
            if (t.StartsWith('[')) { inSection = t.Equals($"[{section}]", StringComparison.OrdinalIgnoreCase); continue; }
            if (!inSection || KeyOf(t) is not { } k || !k.Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
            if (!t[(t.IndexOf('=') + 1)..].Trim().Equals(onlyIfValue, StringComparison.OrdinalIgnoreCase)) return false;
            lines.RemoveAt(i);
            return true;
        }
        return false;
    }

    internal static bool RemoveSection(List<string> lines, string section)
    {
        var start = lines.FindIndex(l => l.Trim().Equals($"[{section}]", StringComparison.OrdinalIgnoreCase));
        if (start < 0) return false;
        var end = start + 1;
        while (end < lines.Count && !lines[end].TrimStart().StartsWith('[')) end++;
        while (start > 0 && string.IsNullOrWhiteSpace(lines[start - 1])) start--;
        lines.RemoveRange(start, end - start);
        if (start > 0 && start < lines.Count) lines.Insert(start, "");
        return true;
    }

    private static string? KeyOf(string trimmedLine)
    {
        if (trimmedLine.Length == 0 || trimmedLine[0] is ';' or '#') return null;
        var eq = trimmedLine.IndexOf('=');
        return eq > 0 ? trimmedLine[..eq].Trim() : null;
    }

    internal static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);
}
