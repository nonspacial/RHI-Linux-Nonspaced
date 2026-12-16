using System.Globalization;
using System.Text;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Detection.Launchers;
using RHI.Platform.Linux.Settings;

namespace RHI.Platform.Linux.Deployment;

/// <summary>One HSF hotkey (#361, upstream 2.9.6.2 / 2.9.6.4 <c>HsfService.Keybinds</c>): its HSF.ini key and HSF's default.</summary>
public sealed record HsfKeybind(string IniKey, int Default);

/// <summary>
/// #361 (upstream 2.9.5–2.9.6.10): HSF's frame generation engine (DLSS-G / XeMFG), its in-game keys (frame gen, multiplier,
/// overlay, overlay corner), HSF test builds dropped as a zip (kept until the next release), Generic Depth kept on while HSF
/// is installed, and HSF_safe_try.ini removed with it.
/// </summary>
public sealed partial class HsfDeploymentService
{
    // ── engine (upstream HsfService.FgEngine) ──────────────────────────────────────────────────────────────────────

    public const string FgEngineKey = "FgEngine";
    public const string EngineDlssg = "dlssg";
    public const string EngineXeMfg = "xemfg";
    private static readonly byte[] XeMfgMarker = Encoding.ASCII.GetBytes("FgEngine=xemfg");

    public const string EngineSavedPrefix = "HSF's frame generation engine is set in HSF.ini; it applies the next time the game starts: ";

    /// <summary>The installed add-on knows XeMFG (its code holds the "FgEngine=xemfg" text, as upstream checks).</summary>
    public bool SupportsXeMfg(DetectedGame game)
        => GetRecord(game)?.Files.FirstOrDefault(f => Path.GetFileName(f.Path) is HsfPackage.Addon64 or HsfPackage.Addon32) is { } addon
           && File.Exists(addon.Path) && Contains(addon.Path, XeMfgMarker);

    /// <summary>The game's engine ("dlssg" when unset or unknown).</summary>
    public string ReadFgEngine(DetectedGame game)
        => IniPath(game) is { } ini && File.Exists(ini)
           && string.Equals(IniLines.Get(IniLines.Read(ini), "HSF", FgEngineKey)?.Trim(), EngineXeMfg, StringComparison.OrdinalIgnoreCase)
            ? EngineXeMfg : EngineDlssg;

    /// <summary>Sets <c>[HSF] FgEngine</c> (dlssg / xemfg) in one journaled change on HSF's record.</summary>
    public Task<ComponentOperationResult> SetFgEngineAsync(DetectedGame game, string engine, CancellationToken cancellationToken = default)
    {
        var value = string.Equals(engine, EngineXeMfg, StringComparison.OrdinalIgnoreCase) ? EngineXeMfg : EngineDlssg;
        return WriteIniAsync(game, "HSF frame generation engine", lines => IniLines.Set(lines, "HSF", FgEngineKey, value), EngineSavedPrefix + value, cancellationToken);
    }

    // ── keys (upstream HsfService.Keybinds) ────────────────────────────────────────────────────────────────────────

    /// <summary>The keys RHI manages, in the order HSF's KEYBINDS section shows them (Win32 virtual-key codes, 0 = none).</summary>
    public static readonly IReadOnlyList<HsfKeybind> Keybinds =
    [
        new("FrameGenKey", 0),
        new("MfgKey", 0x76), // F7
        new("OsdKey", 0),
        new("OsdCornerKey", 0), // upstream 2.9.6.4
    ];

    /// <summary>Every [HSF] key HSF uses as a hotkey, so one key never does two things (HSF clears the other one the same way).</summary>
    public static readonly IReadOnlyList<string> AllHotkeyIniKeys =
        ["FrameGenKey", "MfgKey", "OsdKey", "OsdCornerKey", "ViewKey", "InputKey", "DepthKey", "RecordKey", "DlssgCameraKey"];

    public const string KeySavedMessage = "HSF's key is saved in HSF.ini; HSF reads it again while the game runs.";

    /// <summary>The game's key for <paramref name="bind"/>: HSF.ini's value, else HSF's default.</summary>
    public int ReadKeybind(DetectedGame game, HsfKeybind bind)
        => IniPath(game) is { } ini && File.Exists(ini) ? ReadKeybind(IniLines.Read(ini), bind) : bind.Default;

    internal static int ReadKeybind(IReadOnlyList<string> lines, HsfKeybind bind)
        => int.TryParse(IniLines.Get(lines, "HSF", bind.IniKey)?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var vk) && vk is >= 0 and <= 255 ? vk : bind.Default;

    /// <summary>
    /// Sets keys in <paramref name="lines"/> (0 = none). Another HSF hotkey on the same key is set to none, as HSF's own menu
    /// does. Returns whether anything changed.
    /// </summary>
    internal static bool SetKeybinds(List<string> lines, IReadOnlyDictionary<string, int> keys)
    {
        var changed = false;
        foreach (var bind in Keybinds)
        {
            if (!keys.TryGetValue(bind.IniKey, out var vk) || vk is < 0 or > 255) continue;
            if (vk > 0)
                foreach (var other in AllHotkeyIniKeys.Where(other => !other.Equals(bind.IniKey, StringComparison.OrdinalIgnoreCase)))
                {
                    var current = IniLines.Get(lines, "HSF", other)?.Trim();
                    // MfgKey is F7 when absent: an absent MfgKey still clashes with F7.
                    if (current == vk.ToString(CultureInfo.InvariantCulture) || (current is null && other == "MfgKey" && vk == 0x76))
                        changed |= IniLines.Set(lines, "HSF", other, "0");
                }
            changed |= IniLines.Set(lines, "HSF", bind.IniKey, vk.ToString(CultureInfo.InvariantCulture));
        }
        return changed;
    }

    /// <summary>Sets one or more of the game's keys in HSF.ini in one journaled change (the ⚙, Write keys to all HSF games).</summary>
    public Task<ComponentOperationResult> SetKeybindsAsync(DetectedGame game, IReadOnlyDictionary<string, int> keys, CancellationToken cancellationToken = default)
        => WriteIniAsync(game, "HSF keys", lines => SetKeybinds(lines, keys), KeySavedMessage, cancellationToken);

    /// <summary>Settings › Components › HSF keys written into a new HSF.ini at install (0 = leave HSF's default).</summary>
    public IReadOnlyDictionary<string, int>? GlobalKeys { get; set; }

    // ── test builds (upstream HsfService.Beta, 2.9.6.2) ────────────────────────────────────────────────────────────

    public const string MetaTestBuild = "HSF.TestBuild";
    private const string MetaTestBuildBaseline = "HSF.TestBuildBaseline";

    public const string TestBuildInstalledPrefix = "HSF test build installed (it stays until the next HSF release): ";
    public const string NotAnHsfBuildMessage = "This zip is not an HSF build RHI knows (no HSF add-on, HSF_streamline or HSF.fx), so nothing was changed.";
    public const string TestBuildStaysPrefix = "An HSF test build is installed; it stays until the next HSF release. Test build: ";

    /// <summary>Whether <paramref name="zipPath"/> holds an HSF build (its add-ons, HSF.ini, HSF.fx and HSF_streamline).</summary>
    public static bool IsHsfBuild(string zipPath)
    {
        try
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(zipPath);
            var staged = zip.Entries.Select(entry => HsfPackage.StagedPathFor(entry.FullName)).Where(path => path is not null).ToHashSet(StringComparer.Ordinal);
            return HsfPackage.RequiredFiles.All(staged.Contains);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Installs a dropped HSF test build into <paramref name="game"/> like a release (or over RHI's HSF, keeping the HSF
    /// settings as an update does). It stays in place until the next HSF release instead of the current release being
    /// put back over it: the release out now is remembered, and only a newer one is offered as an update.
    /// </summary>
    public async Task<ComponentOperationResult> InstallTestBuildAsync(DetectedGame game, string zipPath, bool launchpadOn = true, CancellationToken cancellationToken = default)
    {
        if (!IsHsfBuild(zipPath)) return ComponentOperationResult.Fail(NotAnHsfBuildMessage);
        // Code review R6: a dropped build waits for HSF Monitor to close, as upstream (removal does too).
        if (GetRecord(game) is { } installed && installed.Files.FirstOrDefault(f => Path.GetFileName(f.Path) is HsfPackage.Addon64 or HsfPackage.Addon32) is { } addon
            && MonitorRunning(game, Path.GetDirectoryName(addon.Path)!))
            return ComponentOperationResult.Fail(MonitorOpenMessage);
        string? baseline = null;
        try { baseline = (await LatestReleaseAsync(cancellationToken).ConfigureAwait(false)).Version; }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && IsDownloadFailure(ex)) { } // offline: the next check sets it
        var name = Path.GetFileNameWithoutExtension(zipPath);
        _localBuild = (zipPath, name, baseline);
        ComponentOperationResult result;
        try
        {
            result = GetRecord(game) is null
                ? await InstallAsync(game, launchpadOn, cancellationToken).ConfigureAwait(false)
                : await UpdateAsync(game, cancellationToken).ConfigureAwait(false);
        }
        finally { _localBuild = null; }
        AfterTestBuildPlacedForTesting?.Invoke();
        if (!result.Success) return result;
        // Sol r1 S8: the label and the release it waits for went into the record write that committed the files.
        return ComponentOperationResult.Ok(TestBuildInstalledPrefix + name, result.ChangedFiles?.ToArray() ?? []);
    }

    // ── a dropped build's top-level DLLs (upstream HsfService.Beta.BetaPathFor; Sol r1 S1) ─────────────────────────────

    /// <summary>Where a dropped build's top-level DLLs (XeMFG's libxess_fg.dll and libxell.dll) are staged.</summary>
    private const string TopDllStagingFolder = ".top-level-dlls";
    /// <summary>A game's own copy of such a DLL, kept beside it while HSF's is in place.</summary>
    public const string GameCopySuffix = ".hsf-game-copy";
    private const string MetaGameCopies = "HSF.GameCopies";

    /// <summary>A dropped build's DLL at the zip's top level (not an HSF add-on), or null.</summary>
    internal static string? TopLevelDllFor(string entryFullName)
    {
        var p = entryFullName.Replace('\\', '/').TrimStart('/');
        if (p.Length == 0 || p.Contains('/') || p.Contains(':') || p is "." or "..") return null;
        return p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? p : null;
    }

    private static bool IsTopLevelDll(string addonDir, string path)
        => string.Equals(Path.GetDirectoryName(path), addonDir, StringComparison.Ordinal) && path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

    private static List<string> GameCopies(IDictionary<string, string> metadata)
        => (metadata.TryGetValue(MetaGameCopies, out var names) ? names : "").Split('|', StringSplitOptions.RemoveEmptyEntries).ToList();

    /// <summary>
    /// Places a top-level DLL of a dropped build. A game's own file of that name is kept as <c>&lt;name&gt;.hsf-game-copy</c>
    /// (journaled, listed in the record) and comes back when HSF's copy goes. <paramref name="ours"/>: RHI's copy is there.
    /// </summary>
    private static async Task<LinuxDeployedFile> PlaceTopLevelDllAsync(DeploymentScope scope, string source, string target, bool ours, IDictionary<string, string> metadata)
    {
        if (!ours && File.Exists(target))
        {
            var backup = target + GameCopySuffix;
            if (File.Exists(backup)) throw new IOException(ForeignFilePrefix + backup);
            await scope.TrackAsync(target, CancellationToken.None).ConfigureAwait(false);
            await scope.TrackAsync(backup, CancellationToken.None).ConfigureAwait(false);
            await scope.DeclareWriteAsync(backup, scope.Files.Find(target)!.PreSha256!, CancellationToken.None).ConfigureAwait(false);
            AtomicFile.Rename(target, backup);
            var copies = GameCopies(metadata);
            copies.Add(Path.GetFileName(target));
            metadata[MetaGameCopies] = string.Join('|', copies.Distinct(StringComparer.Ordinal));
        }
        var sha = await scope.PlaceCopyAsync(source, target, CancellationToken.None, overwrite: ours).ConfigureAwait(false);
        return new LinuxDeployedFile { Path = target, Sha256 = sha, ExistedBeforeInstall = false };
    }

    /// <summary>After HSF's copy of <paramref name="target"/> was deleted in <paramref name="scope"/>: the game's own comes back.</summary>
    private static async Task RestoreGameCopyAsync(DeploymentScope scope, string target, IDictionary<string, string> metadata)
    {
        var copies = GameCopies(metadata);
        if (!copies.Remove(Path.GetFileName(target))) return;
        if (copies.Count > 0) metadata[MetaGameCopies] = string.Join('|', copies); else metadata.Remove(MetaGameCopies);
        var backup = target + GameCopySuffix;
        if (!File.Exists(backup) || File.Exists(target)) return;
        await scope.TrackAsync(backup, CancellationToken.None).ConfigureAwait(false);
        await scope.TrackAsync(target, CancellationToken.None).ConfigureAwait(false);
        await scope.DeclareWriteAsync(target, scope.Files.Find(backup)!.PreSha256!, CancellationToken.None).ConfigureAwait(false);
        AtomicFile.Rename(backup, target);
    }

    /// <summary>Test seam (Sol r1 S8): runs once the dropped build's install or update has returned.</summary>
    internal Action? AfterTestBuildPlacedForTesting { get; set; }

    /// <summary>The test build that is installed, or null (a release is).</summary>
    public string? InstalledTestBuild(DetectedGame game) => GetRecord(game)?.Metadata.GetValueOrDefault(MetaTestBuild);

    // A dropped build to stage instead of the newest release (InstallTestBuildAsync; one operation at a time, the shell's gate),
    // with the release out when it was dropped (null offline: the next check remembers it).
    private (string Path, string Name, string? Baseline)? _localBuild;

    /// <summary>Sol r1 S8: a dropped build's label and baseline in the record that commits it; a release clears them.</summary>
    private void MarkTestBuild(IDictionary<string, string> metadata)
    {
        metadata.Remove(MetaTestBuild);
        metadata.Remove(MetaTestBuildBaseline);
        if (_localBuild is not { } build) return;
        metadata[MetaTestBuild] = build.Name;
        if (build.Baseline is not null) metadata[MetaTestBuildBaseline] = build.Baseline;
    }

    /// <summary>
    /// The update check of a test build: only a release newer than the one out when it was dropped is offered; the first
    /// check after an offline drop remembers the release out then.
    /// </summary>
    private ManagedUpdateCheck? TestBuildCheck(DetectedGame game, LinuxDeploymentRecord record, HsfRelease latest)
    {
        if (record.Metadata.GetValueOrDefault(MetaTestBuild) is not { } build) return null;
        if (record.Metadata.GetValueOrDefault(MetaTestBuildBaseline) is not { } baseline)
        {
            record.Metadata[MetaTestBuildBaseline] = latest.Version;
            try { _records.Upsert(record); }
            catch (IOException ex) { RHI.Core.Services.AppLog.Warn("hsf", "Could not remember the HSF release a test build waits for", ex); }
            baseline = latest.Version;
        }
        return string.Equals(baseline, latest.Version, StringComparison.OrdinalIgnoreCase)
            ? new ManagedUpdateCheck(true, false, TestBuildStaysPrefix + build, record.Version, latest.Version)
            : null; // a newer release: the normal check offers it
    }

    // ── Generic Depth (upstream 2.9.6.2 75d17058) ─────────────────────────────────────────────────────────────────

    private const string MetaGenericDepth = "HSF.GenericDepthEnabled";
    internal const string GenericDepthAddon = "Generic Depth";

    /// <summary>
    /// HSF needs ReShade's Generic Depth add-on, which RHI's ReShade.ini turns off: it is taken out of
    /// <c>[ADDON] DisabledAddons</c> (journaled in <paramref name="scope"/>) and the record remembers RHI did it.
    /// </summary>
    private static async Task EnableGenericDepthAsync(DeploymentScope scope, DetectedGame game, IDictionary<string, string> metadata)
    {
        var ini = ReShadeIniManager.ResolveIniPath(game.BinaryDirectory!);
        if (!File.Exists(ini)) return;
        var lines = IniLines.Read(ini);
        var disabled = IniLines.Get(lines, "ADDON", "DisabledAddons");
        if (disabled is null) return;
        var names = disabled.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        if (names.RemoveAll(name => name.Equals(GenericDepthAddon, StringComparison.OrdinalIgnoreCase)) == 0) return;
        IniLines.Set(lines, "ADDON", "DisabledAddons", string.Join(",", names));
        await WriteThroughLinkAsync(scope, ini, lines, ReShadeIniManager.LinkPolicy(ini, game.BinaryDirectory!, game.InstallPath)).ConfigureAwait(false);
        metadata[MetaGenericDepth] = "1";
    }

    /// <summary>HSF left: Generic Depth goes back off where RHI turned it on (RHI's default), unless it is listed again already.</summary>
    private static async Task RestoreGenericDepthAsync(DeploymentScope scope, DetectedGame game, LinuxDeploymentRecord record)
    {
        if (record.Metadata.GetValueOrDefault(MetaGenericDepth) != "1") return;
        var ini = ReShadeIniManager.ResolveIniPath(record.BinaryDirectory);
        if (!File.Exists(ini)) return;
        var lines = IniLines.Read(ini);
        var names = (IniLines.Get(lines, "ADDON", "DisabledAddons") ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        if (names.Contains(GenericDepthAddon, StringComparer.OrdinalIgnoreCase)) return;
        names.Insert(0, GenericDepthAddon);
        IniLines.Set(lines, "ADDON", "DisabledAddons", string.Join(",", names));
        await WriteThroughLinkAsync(scope, ini, lines, ReShadeIniManager.LinkPolicy(ini, record.BinaryDirectory, game.InstallPath)).ConfigureAwait(false);
    }

    /// <summary>
    /// Sol r5 S17: the refusal <see cref="RestoreGenericDepthAsync"/> would meet (a ReShade.ini link it may not write
    /// through, a folder it can't write in), asked before the removal's first write, under the same link rule. Null when it
    /// would go ahead or has nothing to do.
    /// </summary>
    private static string? GenericDepthRestoreRefusal(DetectedGame game, LinuxDeploymentRecord record)
    {
        if (record.Metadata.GetValueOrDefault(MetaGenericDepth) != "1") return null;
        var ini = ReShadeIniManager.ResolveIniPath(record.BinaryDirectory);
        return File.Exists(ini) ? RemovalPreflight.LinkRefusal(() => ReShadeIniManager.ResolveWriteTarget(ini, record.BinaryDirectory, game.InstallPath)) : null;
    }

    /// <summary>
    /// Sol r1 S9: writes <paramref name="ini"/> where it really is: a ReShade.ini that is a link is written through to its
    /// target, so the target is what the journal tracks and declares (a rollback puts the target back and the link stays a
    /// link), as <see cref="WriteIniAsync"/> does. Sol r5 S17: under ReShade.ini's one link rule (a same-name file in the
    /// game or in the user's ReShade config folder), the rule the removal's pre-check asks.
    /// </summary>
    private static async Task WriteThroughLinkAsync(DeploymentScope scope, string ini, List<string> lines, UserFileLinkPolicy policy)
    {
        var written = AtomicFile.ResolveUserFileTarget(ini, policy);
        await scope.TrackAsync(written, CancellationToken.None).ConfigureAwait(false);
        AtomicFile.ReplaceUserFileLines(ini, lines, linkPolicy: policy, readOnly: ReadOnlyUserFile.WriteKeepingLock);
        await scope.DeclareWrittenContentAsync(written, CancellationToken.None).ConfigureAwait(false);
    }

    // ── HSF Monitor (upstream 2.9.6.10 HsfService.Monitor; code review R6) ─────────────────────────────────────────────

    /// <summary>HSF 0.12's monitor window, in HSF_streamline; one for every game, and it can outlive the game.</summary>
    public const string MonitorExe = "hsf-monitor.exe";
    public const string MonitorOpenMessage = "HSF Monitor is open and uses a file in this game's folder. Close its window, then try again.";

    /// <summary>Test seam: whether the monitor at this path runs (default: this user's processes in <c>/proc</c>).</summary>
    internal Func<string, bool>? MonitorRunningForTesting { get; set; }

    /// <summary>
    /// Whether this game's HSF Monitor runs. Linux doesn't lock a running file as Windows does, so removing HSF would not
    /// fail: the monitor would keep running on files that are gone and could write HSF_streamline back. Upstream stops
    /// removal and test builds until it is closed; RHI Linux does the same.
    /// </summary>
    private bool MonitorRunning(DetectedGame game, string addonDir)
    {
        var monitor = Path.Combine(addonDir, HsfPackage.StreamlineFolder, MonitorExe);
        return MonitorRunningForTesting?.Invoke(monitor) ?? MonitorRunsInProc(monitor, game.PrefixPath);
    }

    private static bool MonitorRunsInProc(string monitorPath, string? prefixPath)
    {
        var uid = ProcUid("/proc/self");
        if (uid is null) return false;
        foreach (var dir in SafeProcDirectories())
        {
            try
            {
                if (ProcUid(dir) != uid) continue; // only this user's processes
                var bytes = File.ReadAllBytes(Path.Combine(dir, "cmdline"));
                if (bytes.Length == 0) continue;
                var arguments = Encoding.UTF8.GetString(bytes).Split('\0', StringSplitOptions.RemoveEmptyEntries);
                if (!arguments.Any(argument => argument.Contains(MonitorExe, StringComparison.OrdinalIgnoreCase))) continue;
                string? cwd = null;
                try { cwd = new DirectoryInfo(Path.Combine(dir, "cwd")).LinkTarget; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                if (ArgumentsRun(arguments, monitorPath, prefixPath, cwd)) return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // gone, or another user's
        }
        return false;
    }

    /// <summary>The real user id on a <c>/proc/&lt;pid&gt;/status</c> "Uid:" line, or null when it can't be read.</summary>
    private static string? ProcUid(string procDir)
    {
        try
        {
            foreach (var line in File.ReadLines(Path.Combine(procDir, "status")))
                if (line.StartsWith("Uid:", StringComparison.Ordinal))
                    return line[4..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private static IEnumerable<string> SafeProcDirectories()
    {
        string[] entries;
        try { entries = Directory.GetDirectories("/proc"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
        foreach (var entry in entries)
            if (Path.GetFileName(entry).All(char.IsAsciiDigit)) yield return entry;
    }

    /// <summary>
    /// Sol r2 S13: whether a process with these arguments (its <c>/proc/&lt;pid&gt;/cmdline</c>, split on NUL so each keeps
    /// its boundaries) runs the monitor at <paramref name="monitorPath"/>. An argument naming <c>hsf-monitor.exe</c> is
    /// resolved as Wine would: a drive path through the game's prefix (<c>dosdevices/&lt;drive&gt;:</c>, <c>drive_c</c> for C:,
    /// Z: as /), a Unix path as is, a relative path from the process's working folder; then compared with the monitor by
    /// canonical path (links followed).
    /// </summary>
    internal static bool ArgumentsRun(IReadOnlyList<string> arguments, string monitorPath, string? prefixPath, string? workingFolder)
    {
        if (!File.Exists(monitorPath)) return false;
        foreach (var raw in arguments)
        {
            var argument = raw.Trim().Trim('"');
            if (!argument.EndsWith(MonitorExe, StringComparison.OrdinalIgnoreCase)) continue;
            string? linux;
            if (argument.Length >= 2 && char.IsAsciiLetter(argument[0]) && argument[1] == ':')
                linux = (string.IsNullOrWhiteSpace(prefixPath) ? null : WindowsPathMapper.ToLinux(prefixPath, argument))
                        ?? (char.ToUpperInvariant(argument[0]) == 'Z' ? "/" + argument[2..].Replace('\\', '/').TrimStart('/') : null);
            else
            {
                var unix = argument.Replace('\\', '/');
                linux = unix.StartsWith('/') ? unix : workingFolder is null ? null : Path.Combine(workingFolder, unix);
            }
            if (linux is not null && File.Exists(linux) && PathIdentity.AreSame(linux, monitorPath)) return true;
        }
        return false;
    }

    /// <summary>Upstream 2.9.6.2: HSF's safe-mode file goes with HSF (its logs too; its camera profiles stay).</summary>
    internal const string SafeTryIni = "HSF_safe_try.ini";

    // ── HSF 0.12 and OpenGL (upstream 2.9.6.10 b2e1cc3c, cec12c90) ────────────────────────────────────────────────

    /// <summary>The OpenGL function HSF shares its pictures through: in every add-on with the OpenGL bridge, in none without.</summary>
    private static readonly byte[] OpenGlMarker = Encoding.ASCII.GetBytes("glImportMemoryWin32HandleEXT");

    public const string OpenGlNeedsNewerMessage =
        "HSF runs in OpenGL games from the release after 0.12 on (experimental), and the newest HSF can't yet, so nothing was changed.";

    /// <summary>Whether the add-on of this bitness in <paramref name="folder"/> runs in OpenGL games (upstream asks the file).</summary>
    internal static bool FolderHasOpenGl(string folder, bool is32Bit) => Contains(Path.Combine(folder, HsfPackage.AddonFor(is32Bit)), OpenGlMarker);

    /// <summary>HSF 0.12 and newer unlock RTX 20, 30 and 40 themselves (upstream 2.9.6.10): Universal MFG Unlocker is optional then.</summary>
    public static bool UnlocksItself(string? version)
    {
        var digits = new string((version ?? "").SkipWhile(c => !char.IsDigit(c)).TakeWhile(c => char.IsDigit(c) || c == '.').ToArray()).Trim('.');
        return Version.TryParse(digits.Contains('.') ? digits : digits + ".0", out var parsed) && parsed >= new Version(0, 12);
    }

    // ── helpers ───────────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<ComponentOperationResult> WriteIniAsync(DetectedGame game, string what, Func<List<string>, bool> change, string message, CancellationToken cancellationToken)
    {
        if (GetRecord(game) is not { } record) return ComponentOperationResult.Fail(NotInstalledMessage);
        if (IniPath(game) is not { } ini || !File.Exists(ini)) return ComponentOperationResult.Fail(NoIniMessage);
        return await ChangeAsync(game, record, what, async (scope, _, _) =>
        {
            var roots = ReShadeGlobalSettingsApplier.GameRoots(game, game.BinaryDirectory!);
            var written = IniLines.ResolveTarget(ini, roots);
            var lines = IniLines.Read(written);
            if (change(lines))
            {
                await scope.TrackAsync(written, CancellationToken.None).ConfigureAwait(false);
                IniLines.Write(ini, lines, roots);
                await scope.DeclareWrittenContentAsync(written, CancellationToken.None).ConfigureAwait(false);
            }
            return message;
        }, cancellationToken).ConfigureAwait(false);
    }

    private static bool Contains(string path, byte[] marker)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            return bytes.AsSpan().IndexOf(marker) >= 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
