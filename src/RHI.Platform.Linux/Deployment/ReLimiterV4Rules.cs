using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace RHI.Platform.Linux.Deployment;

/// <summary>What RHI knows about the graphics card for ReLimiter v4 (#359; from <see cref="Hdr.NvidiaGpuProbe"/>).</summary>
public enum ReLimiterGpu { Nvidia, NotNvidia }

/// <summary>Whether a game runs DirectX 12, as far as RHI can tell.</summary>
public enum ReLimiterDx12 { Yes, No, Unknown }

/// <summary>The API a game last rendered with, read from its ReShade.log.</summary>
public enum ReLimiterLogApi { Dx12, Older, Vulkan }

/// <summary>
/// The notes the ReLimiter ⚙ › Version shows with a verdict (upstream <c>UlV4Rules.Check</c>'s sentences, in its order).
/// Codes only: the desktop words them with upstream's English.
/// </summary>
public enum ReLimiterV4Note
{
    Untested32Bit,
    UntestedVulkan,
    UntestedDxvk,
    UntestedOpenGl,
    BuiltForDx12,
    PickV3IfBad
}

/// <summary>
/// The v4 verdict for one game. <see cref="Allowed"/>: the user may pick v4; <see cref="Auto"/>: Automatic gives the game
/// v4. <see cref="NeedsNvidia"/>: why v4 is blocked (the only reason upstream has).
/// </summary>
public sealed record ReLimiterV4Verdict(bool Allowed, bool Auto, bool NeedsNvidia, IReadOnlyList<ReLimiterV4Note> Notes);

/// <summary>
/// #359 (upstream 2.9.6.10 <c>UlV4Rules</c>): pure rules for ReLimiter v4. v4 needs an NVIDIA card and is tested only in
/// 64-bit DirectX 12, but it is the default for every game on an NVIDIA card whatever its API or bitness; untested setups
/// get a note in the ReLimiter ⚙, where the user can pick v3. PCs without an NVIDIA card stay on the last v3 release.
/// Crossing between v3 and v4 seeds relimiter.ini from the user's template without the other version's keys.
/// </summary>
public static class ReLimiterV4Rules
{
    /// <summary>The first ReLimiter major version with the new rules.</summary>
    public const int V4Major = 4;

    public const string IniName = "relimiter.ini";

    /// <summary>The per-game major choices (upstream <c>UlMajorChoice</c>): "3", "4"; anything else is Automatic.</summary>
    public const string ChoiceV3 = "3";
    public const string ChoiceV4 = "4";

    /// <summary>Decides whether a game can use ReLimiter v4. Pure (upstream <c>UlV4Rules.Check</c>).</summary>
    public static ReLimiterV4Verdict Check(bool is32Bit, bool vulkan, bool dxvk, bool openGl, ReLimiterGpu gpu, ReLimiterDx12 dx12)
    {
        if (gpu == ReLimiterGpu.NotNvidia) return new ReLimiterV4Verdict(false, false, true, []);

        var notes = new List<ReLimiterV4Note>();
        var untested = is32Bit || vulkan || dxvk || openGl;
        if (is32Bit) notes.Add(ReLimiterV4Note.Untested32Bit);
        if (vulkan) notes.Add(ReLimiterV4Note.UntestedVulkan);
        else if (dxvk) notes.Add(ReLimiterV4Note.UntestedDxvk);
        if (openGl) notes.Add(ReLimiterV4Note.UntestedOpenGl);
        if (!untested && dx12 == ReLimiterDx12.No) notes.Add(ReLimiterV4Note.BuiltForDx12);
        // r1 R7: upstream's "couldn't detect your graphics card" can't occur here: RHI's probe answers NVIDIA or not.
        if (untested || dx12 == ReLimiterDx12.No) notes.Add(ReLimiterV4Note.PickV3IfBad);

        return new ReLimiterV4Verdict(true, gpu == ReLimiterGpu.Nvidia, false, notes);
    }

    /// <summary>
    /// Whether the game should be on v4: "4" = the user picked v4 (only if allowed), "3" = the user picked v3, anything
    /// else = Automatic (v4 when the verdict says so). Pure.
    /// </summary>
    public static bool WantsV4(string? choice, ReLimiterV4Verdict verdict) => choice switch
    {
        ChoiceV4 => verdict.Allowed,
        ChoiceV3 => false,
        _ => verdict.Auto
    };

    /// <summary>"3" / "4", or null (Automatic) for anything else.</summary>
    public static string? NormalizeChoice(string? choice) => choice?.Trim() is ChoiceV3 or ChoiceV4 ? choice.Trim() : null;

    private static readonly Regex RlVersionRx = new(@"Registered add-on ""ReLimiter"" v(\d+)\.(\d+)\.(\d+)", RegexOptions.CultureInvariant);
    private static readonly Regex RlApiRx = new(@"\[ReLimiter\] on_present: captured presenting swapchain [^\r\n]*?\bapi=(\d+)", RegexOptions.CultureInvariant);
    private static readonly Regex DeviceRx = new(
        @"Redirecting (D3D12CreateDevice|D3D11On12CreateDevice|D3D11CreateDevice|D3D10CreateDevice|Direct3DCreate9|wglCreateContext|vkCreateDevice|vkCreateInstance)|(Running on )",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// The API the game last rendered with, from ReShade.log text (upstream <c>ApiFromReShadeLog</c>). Pure. In order:
    /// ReLimiter's own "on_present: captured presenting swapchain … api=N" line (its numbers depend on the version the
    /// log names: before v3.3.1 DX11 = 1, DX12 = 2; from v3.3.1 DX11 = 2, DX12 = 3); only Vulkan devices = Vulkan; else the
    /// device each "Running on" line follows (DX12 when any follows a D3D12 device, else the last one;
    /// D3D11On12CreateDevice and the D3D11 lines after it count as D3D12). Null when the log shows nothing usable.
    /// </summary>
    public static ReLimiterLogApi? ApiFromReShadeLog(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;

        var ver = RlVersionRx.Match(text);
        if (ver.Success)
        {
            var v = new Version(Int(ver.Groups[1].Value), Int(ver.Groups[2].Value), Int(ver.Groups[3].Value));
            var oldEnum = v < new Version(3, 3, 1);
            int dx11 = oldEnum ? 1 : 2, dx12 = oldEnum ? 2 : 3;
            var apis = RlApiRx.Matches(text).Select(m => Int(m.Groups[1].Value)).ToList();
            if (apis.Contains(dx12)) return ReLimiterLogApi.Dx12;
            if (apis.Contains(dx11)) return ReLimiterLogApi.Older;
        }

        ReLimiterLogApi? current = null, lastRun = null;
        bool anyDevice = false, onlyVulkan = true, in11On12 = false;
        foreach (Match m in DeviceRx.Matches(text))
        {
            if (m.Groups[2].Success)
            {
                if (current == ReLimiterLogApi.Dx12) return ReLimiterLogApi.Dx12;
                lastRun = current ?? lastRun;
                continue;
            }
            var fn = m.Groups[1].Value;
            anyDevice = true;
            var vk = fn.StartsWith("vk", StringComparison.Ordinal);
            onlyVulkan &= vk;
            if (fn == "D3D11On12CreateDevice") { current = ReLimiterLogApi.Dx12; in11On12 = true; continue; }
            if (in11On12 && fn == "D3D11CreateDevice") continue;
            in11On12 = false;
            current = fn == "D3D12CreateDevice" ? ReLimiterLogApi.Dx12 : vk ? ReLimiterLogApi.Vulkan : ReLimiterLogApi.Older;
        }
        if (!anyDevice) return null;
        if (onlyVulkan) return ReLimiterLogApi.Vulkan;
        return lastRun ?? current;

        static int Int(string s) => int.Parse(s, CultureInfo.InvariantCulture);
    }

    /// <summary>Major version of a tag or version ("v3.3.5", "4.0.0.0"), or null. Pure.</summary>
    public static int? MajorOf(string? version) => ParseVersion(version)?.Major;

    /// <summary>"v3.3.5" / "3.3.5.0" → Version, or null. Pure.</summary>
    public static Version? ParseVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return null;
        var s = version.Trim().TrimStart('v', 'V');
        var cut = s.IndexOfAny(['-', '+', ' ']);
        if (cut > 0) s = s[..cut];
        if (!s.Contains('.')) s += ".0";
        return Version.TryParse(s, out var v) ? v : null;
    }

    /// <summary>The newest release tag with the given major version (by version number, not date), or null. Pure.</summary>
    public static string? NewestTagWithMajor(IEnumerable<string> tags, int major)
        => tags.Select(t => (Tag: t, Ver: ParseVersion(t)))
            .Where(x => x.Ver is not null && x.Ver.Major == major)
            .OrderByDescending(x => x.Ver)
            .Select(x => x.Tag)
            .FirstOrDefault();

    /// <summary>r2 S5: how many backup names a folder offers (<c>.v3-backup</c>, then <c>-2</c> … <c>-100</c>).</summary>
    public const int MaxBackupNames = 100;

    /// <summary>
    /// r1 S1, r2 S5: the names a major change may keep the old relimiter.ini under in <paramref name="directory"/>, in
    /// order: upstream's <see cref="BackupName"/>, then <c>…-backup-2</c> to <c>-100</c> (<see cref="MaxBackupNames"/>).
    /// </summary>
    public static IEnumerable<string> BackupCandidates(string directory, int oldMajor)
    {
        yield return Path.Combine(directory, BackupName(oldMajor));
        for (var n = 2; n <= MaxBackupNames; n++)
            yield return Path.Combine(directory, BackupName(oldMajor) + "-" + n.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Whether a file, folder or link (a dangling one too) holds <paramref name="path"/>.</summary>
    public static bool IsTaken(string path) => File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null;

    /// <summary>
    /// The first of <see cref="BackupCandidates"/> nothing holds now, so a later switch never overwrites an earlier backup;
    /// null when every name is taken. A name free now may be taken before it is written: the write is new-file only.
    /// </summary>
    public static string? UnusedBackupPath(string directory, int oldMajor)
        => BackupCandidates(directory, oldMajor).FirstOrDefault(candidate => !IsTaken(candidate));

    /// <summary>Name of the backup made when a game's relimiter.ini is replaced on a major version change. Pure.</summary>
    public static string BackupName(int oldMajor) => $"{IniName}.v{oldMajor.ToString(CultureInfo.InvariantCulture)}-backup";

    // Keys only one major version reads (upstream's lists, from ReLimiter's config.cpp v3.3.5 vs v4.0.1). Matched in every
    // section (the OSD preset sections carry the show_* keys).

    /// <summary>Keys v3 reads and v4 doesn't: left out when a v4 game is seeded from the template.</summary>
    public static readonly IReadOnlySet<string> V3OnlyKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "adaptive_smoothing", "osd_show_adaptive_smoothing", "smoothing_percentile", "smoothing_window", "smoothing_bias_us",
        "dmfg_output_cap", "osd_show_gpu_power", "show_gpu_power", "osd_show_pqi_breakdown", "show_pqi_breakdown",
    };

    /// <summary>Keys v4 reads and v3 doesn't: left out when a v3 game is seeded from the template.</summary>
    public static readonly IReadOnlySet<string> V4OnlyKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "advanced_settings", "config_version", "control_file", "developer_settings", "pacing_preference", "pacing_test_mode",
        "native_pcl_enabled", "hang_report", "hang_report_dump", "hang_report_test_after_s", "hook_installer_thread",
        "flip_metering_off", "lead_queue_correction",
        "fg_flip_gate_give_back", "fg_present_ahead", "fg_present_order", "fg_present_order_trailing",
        "fg_render_break_every", "fg_render_break_window", "fg_separate_presenter_hold",
        "gpu_present_gate_probes", "gpu_queue_probe", "gpu_queue_probe_source", "gpu_wait_ab_interleave_s",
        "gpu_wait_late_guard", "gpu_wait_present_first", "gpu_wait_start_limit",
        "unified_hold_share", "unified_queue_allow_us", "unified_queue_law", "unified_queue_margin_end",
        "unified_queue_need_frames", "unified_queue_rank", "unified_queue_upstream",
        "osd_show_jitter", "show_jitter", "osd_show_native_pcl", "show_native_pcl", "osd_show_native_pcl_breakdown",
        "show_native_pcl_breakdown", "osd_show_pacing_quality", "show_pacing_quality",
    };

    /// <summary>The template's lines without the keys the other major version uses (comments and sections kept). Pure.</summary>
    public static List<string> StripOtherVersionKeys(IEnumerable<string> lines, int major)
    {
        var drop = major >= V4Major ? V3OnlyKeys : V4OnlyKeys;
        var result = new List<string>();
        foreach (var line in lines)
        {
            var t = line.TrimStart();
            var eq = t.IndexOf('=');
            if (eq > 0 && !t.StartsWith(';') && !t.StartsWith('#') && drop.Contains(t[..eq].Trim())) continue;
            result.Add(line);
        }
        return result;
    }

    // ── v4 pacing preference ([FrameLimiter] pacing_preference; ReLimiter's config.h: latency | balanced | smooth, default
    //    balanced; its overlay shows them as Lower latency / Balanced / Smoother). v3 doesn't read it.
    public const string PacingKey = "pacing_preference";
    public const string DefaultPacingPreference = "balanced";
    public static readonly IReadOnlyList<string> PacingPreferences = ["latency", "balanced", "smooth"];

    /// <summary>The value as ReLimiter writes it, or null when it isn't one of the three. Pure.</summary>
    public static string? NormalizePacing(string? value)
    {
        var v = value?.Trim();
        return PacingPreferences.FirstOrDefault(p => string.Equals(p, v, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A game's relimiter.ini from the user's template (upstream <c>BuildSeededIni</c>): the template without the other
    /// major version's keys, plus RHI's settings: shared presets / DLSS info / frame rate cap when they're on, the OSD key
    /// when the template has none, and for v4 the pacing preference (when not ReLimiter's default). No template (or one
    /// without a single setting) = <see cref="BuildFreshIni"/>. Line endings follow the template (LF when it has none).
    /// Pure. Linux deviation: no native PC Latency (see UPSTREAM.md, lane relimiter).
    /// </summary>
    public static string BuildSeededIni(string? template, int major, ReLimiterGlobals globals)
    {
        var v4 = major >= V4Major;
        var pacing = v4 ? NormalizePacing(globals.PacingPreference) : null;
        var text = template ?? "";
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        if (!lines.Any(l => { var t = l.Trim(); return t.Contains('=') && !t.StartsWith(';') && !t.StartsWith('#'); }))
            return BuildFreshIni(globals, pacing, newline);

        lines = StripOtherVersionKeys(lines, major);
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        const string S = ReLimiterIniEditor.Section;
        var osdKey = ReLimiterIniEditor.NormalizeHotkey(globals.OsdHotkey);
        if (IniLines.Get(lines, S, "osd_toggle_key") is null) IniLines.Set(lines, S, "osd_toggle_key", osdKey);
        if (globals.SharedPresets) IniLines.Set(lines, S, "shared_presets", "true");
        if (globals.DlssHooks) IniLines.Set(lines, S, "dlss_info_hooks", "true");
        if (ReLimiterIniEditor.NormalizeTargetFps(globals.TargetFps) is > 0 and var fps)
            IniLines.Set(lines, S, "target_fps", fps.ToString(CultureInfo.InvariantCulture));
        if (pacing is not null && pacing != DefaultPacingPreference) IniLines.Set(lines, S, PacingKey, pacing);
        return string.Join(newline, lines) + newline;
    }

    /// <summary>
    /// A fresh relimiter.ini with only the lines RHI writes (OSD key, shared presets, DLSS info hooks, frame rate cap, and
    /// for v4 the pacing preference when not the default). ReLimiter fills in the rest with its defaults. Pure.
    /// </summary>
    public static string BuildFreshIni(ReLimiterGlobals globals, string? pacingPreference, string newline = "\n")
    {
        var pacing = NormalizePacing(pacingPreference);
        var sb = new StringBuilder();
        sb.Append('[').Append(ReLimiterIniEditor.Section).Append(']').Append(newline);
        sb.Append("osd_toggle_key=").Append(ReLimiterIniEditor.NormalizeHotkey(globals.OsdHotkey)).Append(newline);
        sb.Append("shared_presets=").Append(globals.SharedPresets ? "true" : "false").Append(newline);
        sb.Append("dlss_info_hooks=").Append(globals.DlssHooks ? "true" : "false").Append(newline);
        if (ReLimiterIniEditor.NormalizeTargetFps(globals.TargetFps) is > 0 and var fps)
            sb.Append("target_fps=").Append(fps.ToString(CultureInfo.InvariantCulture)).Append(newline);
        if (pacing is not null && pacing != DefaultPacingPreference) sb.Append(PacingKey).Append('=').Append(pacing).Append(newline);
        return sb.ToString();
    }
}

/// <summary>#359: the relimiter.ini bytes a ReLimiter install writes from the user's template for a release version.</summary>
public static class ReLimiterIniSeed
{
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

    /// <summary>The seeded file (<see cref="ReLimiterV4Rules.BuildSeededIni"/>), keeping the template's UTF-8 BOM if it had one.</summary>
    public static byte[] Bytes(byte[] template, string version, Settings.LinuxAppSettings settings)
    {
        var bom = template.AsSpan().StartsWith(Bom);
        var text = System.Text.Encoding.UTF8.GetString(bom ? template[Bom.Length..] : template);
        var seeded = ReLimiterV4Rules.BuildSeededIni(text, ReLimiterV4Rules.MajorOf(version) ?? 3, ReLimiterGlobals.From(settings));
        var bytes = System.Text.Encoding.UTF8.GetBytes(seeded);
        return bom ? [.. Bom, .. bytes] : bytes;
    }
}
