using System.Globalization;
using System.Text.Json.Nodes;
using RHI.CliProtocol;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Cli;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.DisplayModes;
using RHI.Platform.Linux.Displays;
using RHI.Platform.Linux.Hdr;
using RHI.Platform.Linux.Settings;
// The Linux FPS caps (static) and the shell's FrameRateLimit row (the game's saved choice) are used side by side here.
using FpsCaps = RHI.Platform.Linux.Hdr.FrameRateLimit;

namespace RHI.Desktop.ViewModels;

/// <summary>
/// w15/driver-displays: rhi-cli's <c>monitors</c> (#371), <c>display-layout</c> (#372), <c>driver-settings</c> (#373) and
/// <c>driver status | check</c> (#374), with upstream 2.9.6.10's reply shapes (MainWindow.Control.Display.cs, .Driver.cs,
/// .Expanded.cs), through the same code as Settings and the game page. Replies are English, as upstream's.
/// </summary>
public partial class MainWindowViewModel
{
    /// <summary>Why monitors and layouts can't be changed here (the UI's own line, in English as every rhi-cli reply).</summary>
    private static string KdeOnlyHint => UiLocalizationService.TextFor("en-US", "Dd.MonitorsKdeOnly");

    // ── monitors (#371) ─────────────────────────────────────────────────────

    private static string ProfileName(ColourProfileChoice choice) => choice.Source switch
    {
        ColourProfileSource.SRgb => "sRGB",
        ColourProfileSource.Edid => "EDID",
        _ => Path.GetFileNameWithoutExtension(choice.Path ?? "")
    };

    private async Task<ControlReply> ControlMonitorsAsync(ControlRequest request)
    {
        var wanted = ControlOption(request, "monitor");
        var profile = ControlOption(request, "color-profile");
        if (!DriverDisplays.CanChangeDisplays || DriverDisplays.Monitors is not { } service)
        {
            // G1: off KDE Plasma the list is read only (Mutter, wlr-randr or xrandr); a colour profile can't be switched.
            if (profile is not null) return ControlErrors.Failed("Colour profiles can't be switched on this desktop.", KdeOnlyHint);
            if (await DriverDisplays.ReadReadOnlyAsync() is not { } readOnly) return ControlErrors.Failed("Couldn't read your monitors.", KdeOnlyHint);
            var shown = readOnly.Monitors.Where(m => wanted is null || m.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)).ToList();
            if (shown.Count == 0) return ControlReply.Fail(ControlErrorCodes.NotFound, $"No single monitor called '{wanted}'.",
                "Monitors: " + string.Join(", ", readOnly.Monitors.Select(m => m.Name)) + ".");
            return ControlReply.Success(new JsonObject
            {
                ["changed"] = false,
                ["monitors"] = new JsonArray(shown.Select(m => (JsonNode)new JsonObject
                {
                    ["name"] = m.Model ?? m.Name,
                    ["display"] = m.Name,
                    ["hdrSupported"] = false,
                    ["hdrOn"] = false,
                    ["refreshHz"] = Math.Round(m.RefreshHz, 3),
                    ["profileMode"] = "SDR",
                    ["colorProfile"] = null,
                    ["colorProfiles"] = new JsonArray(),
                }).ToArray()),
            });
        }
        var monitors = await DriverDisplays.ReadOutputsAsync();
        if (monitors is not { Count: > 0 }) return ControlErrors.Failed("Couldn't read your monitors from KDE Plasma.", "RHI's log shows why.");
        var files = await Task.Run(() => ColourProfiles.List(ColourProfiles.Folders()));
        KScreenOutput? target = null;
        if (wanted is not null || profile is not null)
        {
            var known = "Monitors: " + string.Join(", ", monitors.Select(m => m.Name)) + ".";
            if (wanted is null) return ControlErrors.Usage("Which monitor?", known);
            target = monitors.FirstOrDefault(m => m.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase));
            if (target is null) return ControlReply.Fail(ControlErrorCodes.NotFound, $"No single monitor called '{wanted}'.", known);
        }
        var changed = false;
        if (profile is not null)
        {
            var choices = ColourProfiles.Choices(target!, files);
            var match = choices.FirstOrDefault(c => ProfileName(c).Equals(profile, StringComparison.OrdinalIgnoreCase)
                                                    || (c.Path is { } p && Path.GetFileName(p).Equals(profile, StringComparison.OrdinalIgnoreCase)));
            if (match is null)
                return ControlErrors.Usage($"{target!.Name} has no colour profile '{profile}' for its {(target.HdrOn ? "HDR" : "SDR")} mode.",
                    "Profiles: " + string.Join(", ", choices.Select(ProfileName)) + ". Add .icc files to ~/.local/share/icc.");
            var result = await service.SetColourProfileAsync(target!, match);
            if (result.Outcome == MonitorChangeOutcome.Failed) return ControlErrors.Failed($"KDE Plasma didn't switch {target!.Name} to the colour profile {ProfileName(match)}.", "RHI's log shows why.");
            if (result.Outcome == MonitorChangeOutcome.Changed)
            {
                changed = true;
                monitors = await DriverDisplays.ReadOutputsAsync() ?? monitors;
                target = monitors.FirstOrDefault(m => m.Name == target!.Name) ?? target;
                DriverDisplays.RaiseChanged();
            }
        }
        var list = target is null ? monitors : [target];
        return ControlReply.Success(new JsonObject
        {
            ["changed"] = changed,
            ["monitors"] = new JsonArray(list.Select(m => (JsonNode)new JsonObject
            {
                ["name"] = m.Name,
                ["display"] = m.Name,
                ["hdrSupported"] = m.HdrCapable,
                ["hdrOn"] = m.HdrOn,
                ["refreshHz"] = Math.Round(m.Current?.RefreshHz ?? 0, 3),
                ["profileMode"] = m.HdrOn ? "HDR" : "SDR",
                ["colorProfile"] = m.IccCapable || m.HdrOn ? ProfileName(ColourProfiles.Current(m)) : null,
                ["colorProfiles"] = new JsonArray(ColourProfiles.Choices(m, files).Select(c => (JsonNode)ProfileName(c)).ToArray()),
            }).ToArray()),
        });
    }

    // ── display-layout (#372) ───────────────────────────────────────────────

    /// <summary>A layout as rhi-cli shows it (upstream's English labels).</summary>
    private string ControlLayoutLabel(string? value) => DisplayLayouts.Parse(value) switch
    {
        (DisplayLayoutKind.Extend, _) => "Extend all displays",
        (DisplayLayoutKind.Clone, _) => "Duplicate all displays",
        (DisplayLayoutKind.Only, var output) => output + " only",
        (DisplayLayoutKind.Saved, _) => DisplayLayouts.SavedFor(value, DriverDisplays.SavedLayouts)?.Name ?? "a saved layout that's gone",
        _ => "Don't change"
    };

    /// <summary>off, extend, duplicate, "only &lt;monitor&gt;" or a saved layout's name (upstream's <c>ResolveLayout</c>), or null.</summary>
    private string? ControlResolveLayout(string? raw, IReadOnlyList<KScreenOutput> monitors)
    {
        var t = raw?.Trim() ?? "";
        if (t.Length == 0) return null;
        var n = ControlTargets.Normalize(t);
        if (n is "off" or "dontchange" or "none") return DisplayLayouts.Off;
        if (n is "extend" or "extendalldisplays") return DisplayLayouts.Extend;
        if (n is "duplicate" or "clone" or "duplicatealldisplays") return DisplayLayouts.Clone;
        if (t.StartsWith("only ", StringComparison.OrdinalIgnoreCase))
        {
            var name = t[5..].Trim();
            return monitors.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } m ? DisplayLayouts.OnlyPrefix + m.Name : null;
        }
        var saved = DriverDisplays.SavedLayouts.FirstOrDefault(s => s.Name.Equals(t, StringComparison.OrdinalIgnoreCase) || s.Id.Equals(t, StringComparison.OrdinalIgnoreCase));
        return saved is null ? null : DisplayLayouts.SavedPrefix + saved.Id;
    }

    private async Task<ControlReply> ControlDisplayLayoutAsync(ControlRequest request)
    {
        var action = (request.Value ?? "list").Trim().ToLowerInvariant();
        var name = ControlOption(request, "name");
        if (!DriverDisplays.CanChangeDisplays || DriverDisplays.LayoutStore is not { } store) return ControlErrors.Failed("Display layouts aren't available.", KdeOnlyHint);
        var monitors = await DriverDisplays.ReadOutputsAsync() ?? [];

        JsonObject State(bool changed)
        {
            var saved = store.GetAll();
            return new JsonObject
            {
                ["changed"] = changed,
                ["default"] = ControlLayoutLabel(_settings.DisplayLayoutDefault),
                ["choices"] = new JsonArray(new[] { "off", "extend", "duplicate" }.Concat(monitors.Select(m => $"only {m.Name}")).Concat(saved.Select(s => s.Name))
                    .Select(c => (JsonNode)c).ToArray()),
                ["saved"] = new JsonArray(saved.Select(s => (JsonNode)new JsonObject { ["id"] = s.Id, ["name"] = s.Name, ["layout"] = s.Layout.Summary }).ToArray()),
            };
        }
        ControlReply BadLayout(string? raw) => ControlErrors.Usage(string.IsNullOrWhiteSpace(raw) ? "Which layout?" : $"No display layout '{raw}'.",
            "Use off, extend, duplicate, \"only <monitor>\" or a saved layout's name. Monitors: " + string.Join(", ", monitors.Select(m => m.Name)) + ".");
        SavedDisplayLayout? Saved() => store.GetAll().FirstOrDefault(s => s.Id.Equals(name, StringComparison.OrdinalIgnoreCase))
                                       ?? store.GetAll().FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        ControlReply NoSaved() => ControlReply.Fail(ControlErrorCodes.NotFound, $"No saved layout called '{name}'.",
            "Saved: " + (store.GetAll() is { Count: > 0 } all ? string.Join(", ", all.Select(s => s.Name)) : "none") + ".");

        switch (action)
        {
            case "list":
            {
                var result = State(false);
                result["now"] = monitors.Count > 0 ? DisplayLayouts.Capture(monitors).Summary : null;
                return ControlReply.Success(result);
            }
            case "game":
            {
                if (FindControlGame(request, out var game) is { } error) return error;
                var raw = ControlOption(request, "layout");
                var follow = raw is not null && ControlTargets.Normalize(raw) is "settings" or "default" or "follow" or "followsettings";
                var value = raw is null || follow ? null : ControlResolveLayout(raw, monitors);
                if (raw is not null && !follow && value is null) return BadLayout(raw);
                var own = DriverDisplays.For(game).DisplayLayout;
                var changed = raw is not null && !string.Equals(value, own, StringComparison.OrdinalIgnoreCase);
                if (changed && DriverDisplays.Save(game, s => s.DisplayLayout = value) is { } refused) return ControlErrors.Failed(En(refused));
                own = DriverDisplays.For(game).DisplayLayout;
                return ControlReply.Success(new JsonObject
                {
                    ["game"] = game.DisplayName(),
                    ["changed"] = changed,
                    ["layout"] = own is null ? "follow Settings" : ControlLayoutLabel(own),
                    ["usedOnLaunch"] = ControlLayoutLabel(own ?? _settings.DisplayLayoutDefault),
                    ["from"] = own is null ? "Settings" : "set for this game",
                });
            }
            case "default":
            {
                var raw = ControlOption(request, "layout");
                if (ControlResolveLayout(raw, monitors) is not { } value) return BadLayout(raw);
                var changed = !string.Equals(value, _settings.DisplayLayoutDefault, StringComparison.OrdinalIgnoreCase);
                if (changed && SaveDriverDisplaySettings(s => s.DisplayLayoutDefault = value) is { } refused) return ControlErrors.Failed(En(refused));
                return ControlReply.Success(State(changed));
            }
            case "save":
            {
                if (store.BadName(name, null) is { } bad) return ControlErrors.Usage(bad);
                if (monitors.Count == 0) return ControlErrors.Failed("Couldn't read the current layout from KDE Plasma.");
                var snapshot = DisplayLayouts.Capture(monitors);
                try { store.Add(name!, snapshot); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppLog.Warn("display-layout", "could not save the layout", ex);
                    return ControlErrors.Failed("The layout wasn't saved.", "RHI's log shows why.");
                }
                AppLog.Current?.Write("display-layout", $"saved layout '{name}': {snapshot.Summary}");
                break;
            }
            case "rename":
            {
                if (Saved() is not { } layout) return NoSaved();
                var newName = ControlOption(request, "new-name");
                if (store.BadName(newName, layout.Id) is { } bad) return ControlErrors.Usage(bad);
                store.Rename(layout.Id, newName!);
                break;
            }
            case "delete":
            {
                if (Saved() is not { } layout) return NoSaved();
                if (!ControlFlag(request, "force"))
                    return ControlErrors.NeedsConfirmation("layout_delete", $"Deleting the saved layout '{layout.Name}' can't be undone. Games set to it go back to following Settings.");
                store.Delete(layout.Id);
                if (ForgetSavedDisplayLayout(layout.Id) is { } refused) return ControlErrors.Failed(En(refused));
                AppLog.Current?.Write("display-layout", $"deleted saved layout '{layout.Name}'");
                break;
            }
            default:
                return ControlErrors.Usage($"Unknown display layout action '{action}'.", "Use list, save, rename, delete, default or game.");
        }
        DriverDisplays.RaiseChanged();
        return ControlReply.Success(State(true));
    }

    // ── driver-settings (#373) ──────────────────────────────────────────────

    /// <summary>
    /// A frame-rate option: 'global' (when <paramref name="allowGlobal"/>; value null), 0 / 'off' (0), or a cap from
    /// <paramref name="min"/> to 1000. False for anything else. Used by --fps (20–1000) and --bg-fps / --global-bg-fps (5–1000).
    /// </summary>
    internal static bool TryParseFps(string? raw, bool allowGlobal, uint min, out uint? value)
    {
        value = null;
        var t = raw?.Trim() ?? "";
        if (allowGlobal && t.Equals("global", StringComparison.OrdinalIgnoreCase)) return true;
        if (t.Equals("off", StringComparison.OrdinalIgnoreCase) || t == "0") { value = 0; return true; }
        if (uint.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var f) && f >= min && f <= 1000) { value = f; return true; }
        return false;
    }

    internal static bool TryParseBackgroundFps(string? raw, bool allowGlobal, out uint? value)
        => TryParseFps(raw, allowGlobal, BackgroundFpsLimit.Min, out value);

    /// <summary>Upstream's MFG settings (ControlCommands.Presets.cs): modes 0 Default, 2 Fixed, 4 Dynamic; counts stored as n − 1.</summary>
    internal static class ControlMfg
    {
        public const uint Default = 0, Fixed = 2, Dynamic = 4, MaxRefresh = NvidiaGameSettings.TargetFrameRateMaxRefresh;

        /// <summary>The MFG settings a request asks for; null = not asked for. 0 = app-controlled / follow global.</summary>
        public sealed record Change(uint? Mode, uint? Count, uint? Max, uint? Target)
        {
            public bool Any => Mode != null || Count != null || Max != null || Target != null;
        }

        public static uint ModeOf(string? mode) => NvidiaFrameGenerationModes.Normalize(mode) switch
        {
            NvidiaFrameGenerationModes.Fixed => Fixed,
            NvidiaFrameGenerationModes.Dynamic => Dynamic,
            _ => Default
        };

        public static string ModeName(uint mode) => mode switch { Fixed => "Fixed", Dynamic => "Dynamic", _ => "Default" };

        public static uint? ParseMode(string raw) => ControlTargets.Normalize(raw) switch
        {
            "default" or "off" => Default,
            "fixed" => Fixed,
            "dynamic" => Dynamic,
            _ => null
        };

        /// <summary>
        /// Upstream's <c>ParseMfg</c>: a frame count needs Fixed, the maximum and target need Dynamic, as the game page's dialog
        /// checks them; <paramref name="currentMode"/> counts when no mode is asked for.
        /// </summary>
        public static (Change? Change, string? Error) Parse(IReadOnlyDictionary<string, string>? options, uint? mode, uint currentMode)
        {
            string? Opt(string key) => options is not null && options.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
            uint? count = null, max = null, target = null;
            if (Opt("fg-count") is { } c && (count = Multiplier(c, "appcontrolled", 1)) == null)
                return (null, $"Unknown --fg-count '{c}'. Use 2x, 3x, 4x, 5x, 6x or 'app'.");
            if (Opt("fg-max") is { } m && (max = Multiplier(m, "followglobal", 2)) == null)
                return (null, $"Unknown --fg-max '{m}'. Use 3x, 4x, 5x, 6x or 'global'.");
            if (Opt("fg-target") is { } t)
            {
                var norm = ControlTargets.Normalize(t);
                if (norm is "global" or "off" or "0" or "default" or "followglobal") target = 0;
                else if (norm is "max" or "maxrefresh" or "maxrefreshrate") target = MaxRefresh;
                else if (uint.TryParse(norm.EndsWith("fps", StringComparison.Ordinal) ? norm[..^3] : norm, NumberStyles.None, CultureInfo.InvariantCulture, out var fps)
                         && fps is >= 20 and <= 1000) target = fps;
                else return (null, $"Unknown --fg-target '{t}'. Use 'max' (the display's refresh rate), 'global', or 20-1000.");
            }
            var effective = mode ?? currentMode;
            if (count != null && effective != Fixed) return (null, "--fg-count needs FG Mode Fixed. Add --fg-mode Fixed.");
            if ((max != null || target != null) && effective != Dynamic)
                return (null, "--fg-max and --fg-target need FG Mode Dynamic. Add --fg-mode Dynamic.");
            return (new Change(mode, count, max, target), null);

            // "3x" / "3" = 3 frames per rendered frame, stored as 2
            static uint? Multiplier(string raw, string zeroWord, uint lowest)
            {
                var norm = ControlTargets.Normalize(raw);
                if (norm is "0" or "default" or "global" or "app" or "auto" || norm == zeroWord) return 0;
                return uint.TryParse(norm.TrimEnd('x'), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 2 and <= 6 && n - 1 >= lowest ? n - 1 : null;
            }
        }

        public static string MultiplierName(uint value, string zero) => value == 0 ? zero : $"{value + 1}x";

        public static string TargetName(uint value) => value switch
        {
            0 => "Follow global",
            MaxRefresh => "Max refresh rate",
            _ => value.ToString(CultureInfo.InvariantCulture),
        };

        /// <summary>
        /// Writes <paramref name="change"/> into the game's NVIDIA settings as the MFG dialog does: a mode change clears what
        /// the other modes use (upstream <c>ApplyMfgChange</c>); values the settings don't take are dropped by Normalize.
        /// </summary>
        public static NvidiaGameSettings Apply(NvidiaGameSettings? current, Change change)
        {
            var n = current?.Copy() ?? new NvidiaGameSettings();
            if (change.Mode is { } mode)
            {
                if (mode != ModeOf(n.FrameGenerationMode))
                {
                    if (mode != Fixed) n.FrameCount = 0;
                    n.DynamicMaxFrameCount = 0;
                    n.DynamicTargetFrameRate = 0;
                }
                n.FrameGenerationMode = mode switch { Fixed => NvidiaFrameGenerationModes.Fixed, Dynamic => NvidiaFrameGenerationModes.Dynamic, _ => null };
            }
            if (change.Count is { } count) n.FrameCount = count;
            if (change.Max is { } max) n.DynamicMaxFrameCount = max;
            if (change.Target is { } target) n.DynamicTargetFrameRate = target;
            return n.Normalize();
        }
    }

    private ControlReply ControlDriverSettings(ControlRequest request)
    {
        if (FindControlGame(request, out var game) is { } error) return error;
        var options = request.Options ?? [];
        var supported = new[] { "fps", "bg-fps", "fg-mode", "fg-count", "fg-max", "fg-target" };
        if (options.Keys.FirstOrDefault(k => !supported.Contains(k, StringComparer.OrdinalIgnoreCase)) is { } other)
            return ControlErrors.NotYet($"driver-settings --{other}");
        var key = LinuxGameLibraryStore.GameKey(game);
        NvidiaGameSettings? Nvidia() => _libraryState.HdrProfiles.TryGetValue(key, out var profile) ? profile.Nvidia : null;
        var updated = new JsonObject();
        if (options.Count > 0)
        {
            uint? fps = null;
            var fpsRaw = ControlOption(request, "fps");
            var setFps = fpsRaw is not null;
            if (setFps && !TryParseFps(fpsRaw, allowGlobal: true, FpsCaps.Min, out fps))
                return ControlErrors.Usage($"Invalid --fps '{fpsRaw}'. Use 0 / 'off', or 20-1000.");
            uint? bg = null;
            var bgRaw = ControlOption(request, "bg-fps");
            var setBg = bgRaw is not null;
            if (setBg && !TryParseBackgroundFps(bgRaw, allowGlobal: true, out bg))
                return ControlErrors.Usage($"Invalid --bg-fps '{bgRaw}'. Use 'global', 0 / 'off', or 5-1000.");
            uint? mode = null;
            if (ControlOption(request, "fg-mode") is { } modeRaw && (mode = ControlMfg.ParseMode(modeRaw)) is null)
                return ControlErrors.Usage($"Unknown --fg-mode '{modeRaw}'.", "Valid: Default, Fixed, Dynamic");
            var (mfg, mfgError) = ControlMfg.Parse(options, mode, ControlMfg.ModeOf(Nvidia()?.FrameGenerationMode));
            if (mfg is null) return ControlErrors.Usage(mfgError!);

            if (setFps)
            {
                if (!FrameRateLimit.Save(game, fps)) return ControlErrors.Failed(En(StatusText));
                updated["fpsLimit"] = fps is { } v ? v : JsonValue.Create("global");
            }
            if (mfg.Any)
            {
                var library = (ILibraryEditHost)this;
                var state = library.WorkingLibraryCopy();
                var profile = state.HdrProfiles.TryGetValue(key, out var saved) ? saved : new LinuxHdrGameProfile();
                var nvidia = ControlMfg.Apply(profile.Nvidia, mfg);
                profile.Nvidia = nvidia.IsDefault() ? null : nvidia;
                profile.Normalize();
                if (profile.IsDefault()) state.HdrProfiles.Remove(key);
                else state.HdrProfiles[key] = profile;
                if (library.SaveLibraryCopy(state) is { } refused) return ControlErrors.Failed(En(refused));
                library.AdoptLibraryCopy(state);
                Runtime.LoadHdrProfile(game);
                Runtime.RaiseHdrPlanChanged();
                AppLog.Current?.Write("control", $"'{game.Name}' MFG mode={mfg.Mode} count={mfg.Count} max={mfg.Max} target={mfg.Target}");
                if (mfg.Mode is not null) updated["fgMode"] = ControlMfg.ModeName(ControlMfg.ModeOf(nvidia.FrameGenerationMode));
                if (mfg.Count is { } mc) updated["fgCount"] = ControlMfg.MultiplierName(mc, "App-controlled");
                if (mfg.Max is { } mm) updated["fgMax"] = ControlMfg.MultiplierName(mm, "Follow global");
                if (mfg.Target is { } mt) updated["fgTarget"] = ControlMfg.TargetName(mt);
            }
            if (setBg)
            {
                if (DriverDisplays.Save(game, s => s.BackgroundFps = bg) is { } refused) return ControlErrors.Failed(En(refused));
                AppLog.Current?.Write("control", $"'{game.Name}' background FPS → {(bg?.ToString(CultureInfo.InvariantCulture) ?? "global")}");
                updated["backgroundFpsLimit"] = bg is { } b ? JsonValue.Create(b) : JsonValue.Create("global");
            }
        }

        var n = Nvidia() ?? new NvidiaGameSettings();
        var ownBg = DriverDisplays.For(game).BackgroundFps;
        var result = new JsonObject
        {
            ["game"] = game.DisplayName(),
            ["fpsLimit"] = FrameRateLimit.Saved(game) ?? 0,
            ["vsync"] = null,
            ["lowLatency"] = null,
            ["powerManagement"] = null,
            ["smoothMotion"] = null,
            ["fgMode"] = ControlMfg.ModeName(ControlMfg.ModeOf(n.FrameGenerationMode)),
            ["dmfgOn"] = ControlMfg.ModeOf(n.FrameGenerationMode) == ControlMfg.Dynamic,
            ["backgroundFpsLimit"] = ownBg ?? _settings.GlobalBackgroundFpsLimit,
            ["backgroundFpsFollowsGlobal"] = ownBg is null,
            ["globalBackgroundFpsLimit"] = _settings.GlobalBackgroundFpsLimit,
            ["fgCount"] = ControlMfg.MultiplierName(n.FrameCount, "App-controlled"),
            ["fgMax"] = ControlMfg.MultiplierName(n.DynamicMaxFrameCount, "Follow global"),
            ["fgTarget"] = ControlMfg.TargetName(n.DynamicTargetFrameRate),
        };
        if (updated.Count > 0) result["updated"] = updated;
        return ControlReply.Success(result);
    }

    // ── driver status | check (#374) ────────────────────────────────────────

    private ControlReply ControlDriverStatus()
    {
        var status = DriverDisplays.Driver?.Status ?? new NvidiaDriverStatus(NvidiaGpuProbe.ReadDriverVersion() is not null, NvidiaGpuProbe.ReadDriverVersion(), null, null);
        return ControlReply.Success(new JsonObject
        {
            ["applicable"] = status.Applicable,
            ["installedVersion"] = status.Installed,
            ["latestVersion"] = status.Latest,
            ["branch"] = "Linux",
            ["updateAvailable"] = status.UpdateAvailable,
            ["released"] = null,
            ["detailsUrl"] = status.DetailsUrl,
        });
    }

    private async Task<ControlReply> ControlDriverCheckAsync()
    {
        if (DriverDisplays.Driver is { } driver) await driver.CheckAsync();
        DriverDisplays.RaiseChanged();
        return ControlDriverStatus();
    }
}
