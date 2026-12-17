// MainWindowViewModel.ControlTools.cs -- rhi-cli's DLSS, shader pack, display mode and settings requests (#329), through
// the services the DLSS section, the Shaders manager, Settings › Display modes and Settings use. Reply shapes are
// upstream 2.9.6.10's (MainWindow.Control.Expanded.cs, MainWindow.Control.Display.cs, MainWindow.Control.Tools.cs).

using System.Text.Json.Nodes;
using RHI.CliProtocol;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Cli;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.DisplayModes;
using RHI.Platform.Linux.Hdr;
using RHI.Platform.Linux.Paths;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    // ── DLSS ─────────────────────────────────────────────────────────────────

    private static readonly (string Key, DlssComponentKind Kind)[] ControlDlssKinds =
    [
        ("sr", DlssComponentKind.SuperResolution), ("rr", DlssComponentKind.RayReconstruction),
        ("fg", DlssComponentKind.FrameGeneration), ("nr", DlssComponentKind.NeuralRendering),
    ];

    /// <summary>The DLSS manifest, fetched once; offline it stays empty and the version checks say so.</summary>
    private async Task ControlEnsureDlssManifestAsync(CancellationToken cancellationToken)
    {
        if (_dlss.Manifest is not null) return;
        try { await _dlss.FetchManifestWithStatusAsync(cancellationToken); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            AppLog.Warn("control", "The DLSS manifest couldn't be fetched", ex);
        }
    }

    private IReadOnlyList<string> ControlStreamlineVersions => (_dlss.Manifest?.Streamline ?? []).Select(s => s.Version).ToArray();

    private async Task<ControlReply> ControlDlssVersionsAsync(CancellationToken cancellationToken)
    {
        await ControlEnsureDlssManifestAsync(cancellationToken);
        var result = new JsonObject();
        foreach (var (key, kind) in ControlDlssKinds) result[key] = JsonNames(_dlss.Versions(kind));
        result["streamline"] = JsonNames(ControlStreamlineVersions);
        return ControlReply.Success(result);
    }

    /// <summary>A preset value by the name the DLSS section shows ("Preset K"), "Default" for 0.</summary>
    private static string ControlPresetName(IReadOnlyList<DlssPreset> table, uint value)
        => table.FirstOrDefault(p => p.Value == value)?.Name ?? (value == 0 ? "Default" : $"0x{value:X}");

    /// <summary>The game's NVIDIA settings (its ⚙; RHI Linux passes them as launch variables), or null.</summary>
    private NvidiaGameSettings? ControlNvidiaSettings(DetectedGame game)
        => _libraryState.HdrProfiles.TryGetValue(LinuxGameLibraryStore.GameKey(game), out var profile) ? profile?.Nvidia : null;

    private async Task<ControlReply> ControlDlssStatusAsync(ControlRequest request, CancellationToken cancellationToken)
    {
        if (FindControlGame(request, out var game) is { } error) return error;
        var analysis = await _session.AnalyzeDetachedAsync(game, cancellationToken);
        var dlss = analysis.Dlss;
        var nvidia = ControlNvidiaSettings(game);
        var presets = DlssPresetCatalogue.Current;
        var fgMode = NvidiaFrameGenerationModes.Normalize(nvidia?.FrameGenerationMode);
        var detected = await Task.Run(() =>
        {
            string? Version(IReadOnlyList<string> paths) => paths.Count == 0 ? null : NullIfBlank(PeVersionReader.Read(paths[0])?.FileVersion) ?? "present";
            return new JsonObject
            {
                ["dlss"] = Version(dlss.DlssPaths),
                ["dlssd"] = Version(dlss.DlssdPaths),
                ["dlssg"] = Version(dlss.DlssgPaths),
                ["dlssnr"] = Version(dlss.DlssnrPaths),
                ["streamline"] = dlss.StreamlineFolders.Count == 0 ? null : ComponentHistory.StreamlineVersion(dlss.StreamlineFolders) ?? "present",
            };
        }, cancellationToken);
        return ControlReply.Success(new JsonObject
        {
            ["game"] = game.DisplayName(),
            ["store"] = game.Source,
            // No NVIDIA driver profile under Wine/Proton: the presets are the game's own launch settings
            ["nvapiSupported"] = false,
            ["fgMode"] = fgMode ?? "Default",
            ["dmfgOn"] = string.Equals(fgMode, NvidiaFrameGenerationModes.Dynamic, StringComparison.OrdinalIgnoreCase),
            ["detected"] = detected,
            ["presets"] = new JsonObject
            {
                ["sr"] = ControlPresetName(presets.SuperResolution, nvidia?.SuperResolutionPreset ?? 0),
                ["rr"] = ControlPresetName(presets.RayReconstruction, nvidia?.RayReconstructionPreset ?? 0),
                ["fg"] = ControlPresetName(presets.FrameGeneration, nvidia?.FrameGenerationPreset ?? 0),
                ["nr"] = "Default",
                ["srRenderScale"] = nvidia?.SuperResolutionRenderScale ?? 0,
                ["rrRenderScale"] = nvidia?.RayReconstructionRenderScale ?? 0,
            },
        });
    }

    /// <summary>
    /// The versions a swap or batch names; "latest" is the newest the manifest offers, Streamline's too (S9). Every name is
    /// checked against the manifest before any file changes.
    /// </summary>
    private async Task<(LinuxDlssVersionDefaults? Versions, ControlReply? Error)> ControlDlssVersionsFromAsync(ControlRequest request, CancellationToken cancellationToken)
    {
        await ControlEnsureDlssManifestAsync(cancellationToken);
        string? Pick(string key, IReadOnlyList<string> offered, string label, out ControlReply? bad)
        {
            bad = null;
            var raw = ControlOption(request, key) ?? (key == "streamline" ? ControlOption(request, "sl") : null);
            if (raw is null) return "";
            if (raw.Equals("restore", StringComparison.OrdinalIgnoreCase)) return "restore";
            var version = raw.Equals("latest", StringComparison.OrdinalIgnoreCase) ? offered.FirstOrDefault()
                : offered.FirstOrDefault(v => v.Equals(raw, StringComparison.OrdinalIgnoreCase));
            if (version is null) bad = ControlErrors.Usage($"Unknown {label} version '{raw}'.", "Run 'dlss versions' to list available versions.");
            return version;
        }
        var picked = new string?[5];
        var labels = new[] { "DLSS SR", "DLSS RR", "DLSS FG", "DLSS NR" };
        for (var i = 0; i < 4; i++)
        {
            picked[i] = Pick(ControlDlssKinds[i].Key, _dlss.Versions(ControlDlssKinds[i].Kind), labels[i], out var bad);
            if (bad is not null) return (null, bad);
        }
        picked[4] = Pick("streamline", ControlStreamlineVersions, "Streamline", out var badStreamline);
        if (badStreamline is not null) return (null, badStreamline);
        var versions = new LinuxDlssVersionDefaults(picked[0]!, picked[1]!, picked[2]!, picked[3]!, picked[4]!).Normalize();
        if (ControlFlag(request, "use-defaults"))
        {
            var defaults = Dlss.DlssVersionDefaults;
            versions = new LinuxDlssVersionDefaults(
                versions.SuperResolution.Length > 0 ? versions.SuperResolution : defaults.SuperResolution,
                versions.RayReconstruction.Length > 0 ? versions.RayReconstruction : defaults.RayReconstruction,
                versions.FrameGeneration.Length > 0 ? versions.FrameGeneration : defaults.FrameGeneration,
                versions.NeuralRendering.Length > 0 ? versions.NeuralRendering : defaults.NeuralRendering,
                versions.Streamline.Length > 0 ? versions.Streamline : defaults.Streamline);
        }
        return (versions.HasAny ? versions : null, null);
    }

    private static string ControlDlssKey(LinuxDlssBatchComponent component) => component switch
    {
        LinuxDlssBatchComponent.SuperResolution => "sr",
        LinuxDlssBatchComponent.RayReconstruction => "rr",
        LinuxDlssBatchComponent.FrameGeneration => "fg",
        LinuxDlssBatchComponent.NeuralRendering => "nr",
        _ => "streamline",
    };

    /// <summary>Upstream's "applied" words: dlss=…, dlssd=…, dlssg=…, dlssnr=…, streamline=….</summary>
    private static string ControlDlssWord(LinuxDlssBatchComponent component) => component switch
    {
        LinuxDlssBatchComponent.SuperResolution => "dlss",
        LinuxDlssBatchComponent.RayReconstruction => "dlssd",
        LinuxDlssBatchComponent.FrameGeneration => "dlssg",
        LinuxDlssBatchComponent.NeuralRendering => "dlssnr",
        _ => "streamline",
    };

    private static string ControlDlssVersion(LinuxDlssVersionDefaults versions, LinuxDlssBatchComponent component) => component switch
    {
        LinuxDlssBatchComponent.SuperResolution => versions.SuperResolution,
        LinuxDlssBatchComponent.RayReconstruction => versions.RayReconstruction,
        LinuxDlssBatchComponent.FrameGeneration => versions.FrameGeneration,
        LinuxDlssBatchComponent.NeuralRendering => versions.NeuralRendering,
        _ => versions.Streamline,
    };

    private async Task<ControlReply> ControlDlssChangeAsync(string command, ControlRequest request, CancellationToken cancellationToken)
    {
        if (FindControlGame(request, out var game) is { } error) return error;
        if (!await Task.Run(() => !string.IsNullOrWhiteSpace(game.InstallPath) && Directory.Exists(game.InstallPath)))
            return ControlErrors.FolderMissing(game.DisplayName(), game.InstallPath);
        if (Updates.UpdateAll.IsRunning(game)) return ControlErrors.Refused($"{game.DisplayName()} is currently running.");
        LinuxDlssVersionDefaults? versions = null;
        if (command == "dlss-swap")
        {
            if (request.Options is not { Count: > 0 })
                return ControlErrors.Usage("Specify at least one DLL to swap: --sr, --rr, --fg, --nr, --streamline (use a version or 'latest').");
            (versions, var usage) = await ControlDlssVersionsFromAsync(request, cancellationToken);
            if (usage is not null) return usage;
            if (versions is null) return ControlErrors.Usage("Specify at least one DLL to swap: --sr, --rr, --fg, --nr, --streamline (use a version or 'latest').");
        }
        else if (command == "dlss-quick-apply")
            versions = Dlss.DlssVersionDefaults.Normalize();
        return await ControlChangeAsync($"{command} {game.DisplayName()}", [game], cancellationToken, async token =>
        {
            var analysis = await _session.AnalyzeDetachedAsync(game, token);
            if (command == "dlss-restore")
            {
                var restored = await _dlssDefaults.RestoreAllAsync(game, analysis.Files, token);
                if (restored.FailedCount > 0) return ControlErrors.Failed(En(restored.FailedItems.First().Message));
                return ControlReply.Success(new JsonObject
                {
                    ["game"] = game.DisplayName(),
                    ["restoredFiles"] = restored.ChangedCount,
                    ["presetsReset"] = false, // the presets are the game's launch settings; Restore leaves them as chosen
                });
            }
            var applied = versions!.HasAny ? await _dlssDefaults.ApplyDefaultsAsync(game, versions, analysis.Files, token) : new LinuxDlssBatchResult([]);
            if (applied.FailedCount > 0) return ControlErrors.Failed(En(applied.FailedItems.First().Message));
            if (command == "dlss-quick-apply")
                return ControlReply.Success(new JsonObject
                {
                    ["game"] = game.DisplayName(),
                    ["applied"] = JsonNames(applied.Items.Where(i => i.Changed).Select(i => $"{ControlDlssWord(i.Component)}={ControlDlssVersion(versions, i.Component)}").Distinct()),
                });
            var swapped = new JsonObject();
            foreach (var item in applied.Items.Where(i => i.Success && !i.Skipped))
                swapped[ControlDlssKey(item.Component)] = ControlDlssVersion(versions, item.Component);
            return ControlReply.Success(new JsonObject { ["game"] = game.DisplayName(), ["swapped"] = swapped });
        });
    }

    private async Task<ControlReply> ControlDlssBatchAsync(ControlRequest request, CancellationToken cancellationToken)
    {
        if (ControlBulkGames(request, _ => true, out var games, out var lookupFailures) is { } error) return error;
        var (versions, usage) = await ControlDlssVersionsFromAsync(request, cancellationToken);
        if (usage is not null) return usage;
        if (versions is null) return ControlErrors.Usage("Name at least one version (--sr, --rr, --fg, --nr, --streamline) or pass --defaults.");
        var results = new JsonArray(lookupFailures.Select(f => (JsonNode)new JsonObject
        {
            ["game"] = f["game"]?.DeepClone(), ["status"] = "failed", ["error"] = f["message"]?.DeepClone(),
        }).ToArray());
        int updated = 0, unchanged = 0, skipped = 0, failed = lookupFailures.Count;
        JsonObject Reply() => new() { ["total"] = results.Count, ["updated"] = updated, ["unchanged"] = unchanged, ["skipped"] = skipped, ["failed"] = failed, ["results"] = results };
        if (games.Count == 0) return ControlReply.Success(Reply());
        return await ControlChangeAsync($"dlss batch-deploy ({games.Count} games)", games, cancellationToken, async token =>
        {
            // Council r2 (should 12): the batch is planned from one look at the processes, off the UI thread; each game is
            // looked at again (off the UI thread too) right before RHI writes to it.
            var updateAll = Updates.UpdateAll;
            var running = (await Task.Run(() => updateAll.RunningOf(games), token)).ToHashSet(ReferenceEqualityComparer.Instance);
            foreach (var game in games)
            {
                token.ThrowIfCancellationRequested();
                var entry = new JsonObject { ["game"] = game.DisplayName(), ["store"] = game.Source };
                if (running.Contains(game)) { entry["status"] = "skipped"; entry["reason"] = "game_running"; skipped++; results.Add(entry); continue; }
                if (!Directory.Exists(game.InstallPath)) { entry["status"] = "skipped"; entry["reason"] = "folder_missing"; skipped++; results.Add(entry); continue; }
                if (await Task.Run(() => updateAll.IsRunning(game), token)) { entry["status"] = "skipped"; entry["reason"] = "game_running"; skipped++; results.Add(entry); continue; }
                try
                {
                    var result = await _dlssDefaults.ApplyDefaultsAsync(game, versions, _session.CachedFiles(game), token);
                    if (result.FailedCount > 0) { entry["status"] = "failed"; entry["error"] = En(result.FailedItems.First().Message); failed++; }
                    else if (result.Items.Count == 0 || result.Items.All(i => i.Skipped)) { entry["status"] = "skipped"; entry["reason"] = "no_dlss_detected"; skipped++; }
                    else if (result.ChangedCount > 0)
                    {
                        entry["status"] = "updated";
                        entry["applied"] = JsonNames(result.Items.Where(i => i.Changed).Select(i => $"{ControlDlssWord(i.Component)}={ControlDlssVersion(versions, i.Component)}").Distinct());
                        updated++;
                    }
                    else { entry["status"] = "unchanged"; unchanged++; }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    AppLog.Warn("control", $"dlss batch-deploy {game.DisplayName()} failed", ex);
                    entry["status"] = "failed";
                    entry["error"] = $"RHI couldn't finish this game ({ex.GetType().Name}); RHI's log has the details.";
                    failed++;
                }
                results.Add(entry);
            }
            return ControlReply.Success(Reply());
        });
    }

    // ── Shader packs ─────────────────────────────────────────────────────────

    private ControlReply ControlShadersList()
    {
        var global = _managedComponents.ShaderSets?.GlobalShaderPackIds ?? [];
        var service = _managedComponents.ReShadeShaderPackService;
        var packs = _managedComponents.AvailableReShadeShaderPacks.Select(p => (JsonNode)new JsonObject
        {
            ["id"] = p.Id,
            ["name"] = p.DisplayName,
            ["category"] = p.Category,
            ["description"] = p.Description,
            ["repoUrl"] = service.PackRepoUrl(p.Id),
            ["cached"] = service.IsPackCached(p.Id),
            ["selected"] = global.Contains(p.Id, StringComparer.OrdinalIgnoreCase),
        }).ToArray();
        return ControlReply.Success(new JsonObject { ["packs"] = new JsonArray(packs) });
    }

    private ControlReply ControlShadersSelect(ControlRequest request)
    {
        if (_managedComponents.ShaderSets is not { IsUnreadable: false } sets)
            return ControlErrors.Failed("RHI's shader selection can't be read now.", "RHI's status line or log says why.");
        var known = _managedComponents.AvailableReShadeShaderPacks.Select(p => p.Id).ToArray();
        IReadOnlyList<string> Ids(string key) => (ControlOption(request, key) ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var add = Ids("add");
        var remove = Ids("remove");
        if (add.Count + remove.Count == 0) return ControlErrors.Usage("Pass --add and/or --remove with shader pack ids.", "rhi-cli shaders list lists them.");
        if (add.Concat(remove).FirstOrDefault(id => !known.Contains(id, StringComparer.OrdinalIgnoreCase)) is { } unknown)
            return ControlErrors.Usage($"No shader pack '{unknown}'.", "rhi-cli shaders list lists them.");
        var canonical = (string id) => known.First(k => k.Equals(id, StringComparison.OrdinalIgnoreCase));
        var selected = sets.GlobalShaderPackIds.ToList();
        var added = add.Select(canonical).Where(id => !selected.Contains(id, StringComparer.OrdinalIgnoreCase)).Distinct().ToList();
        selected.AddRange(added);
        var removed = selected.Where(id => remove.Contains(id, StringComparer.OrdinalIgnoreCase)).ToList();
        selected.RemoveAll(id => remove.Contains(id, StringComparer.OrdinalIgnoreCase));
        sets.SetGlobalShaderPackIds(selected);
        return ControlReply.Success(new JsonObject { ["added"] = JsonNames(added), ["removed"] = JsonNames(removed), ["selectedCount"] = selected.Count });
    }

    /// <summary>deploy: ReShade again with the game's effective packs; remove: the game's shaders set to Off, then the same.</summary>
    private async Task<ControlReply> ControlShadersGameAsync(string command, ControlRequest request, CancellationToken cancellationToken)
    {
        if (FindControlGame(request, out var game) is { } error) return error;
        if (_managedComponents.ShaderSets is not { IsUnreadable: false } sets)
            return ControlErrors.Failed("RHI's shader selection can't be read now.", "RHI's status line or log says why.");
        if (!_managedComponents.HasRhiReShade(game))
            return ControlErrors.Refused($"{game.DisplayName()} has no ReShade installed by RHI.", "Install it first: rhi-cli install reshade \"<game>\".");
        return await ControlChangeAsync($"{command} {game.DisplayName()}", [game], cancellationToken, async token =>
        {
            if (Updates.UpdateAll.IsRunning(game)) return ControlErrors.GameRunning(game.DisplayName());
            var hadPacks = (_managedComponents.EffectiveShaderPacks(game) ?? []).Count > 0;
            if (command == "shaders-remove") sets.SetShaderMode(game, ShaderAddonMode.Off);
            var analysis = await _session.AnalyzeDetachedAsync(game, token);
            var result = await _managedComponents.UpdateManagedAsync(game, ManagedComponentKind.ReShade, analysis.Files, token);
            if (!result.Success) return ControlErrors.Failed(EnOrNull(result.Message) ?? "ReShade's shaders weren't deployed.");
            var packs = _managedComponents.EffectiveShaderPacks(game) ?? [];
            if (command == "shaders-deploy")
                return ControlReply.Success(new JsonObject { ["game"] = game.DisplayName(), ["deployed"] = true, ["packCount"] = packs.Count });
            return ControlReply.Success(new JsonObject
            {
                ["game"] = game.DisplayName(),
                ["store"] = game.Source,
                ["changed"] = hadPacks,
                ["shaders"] = "Off",
                ["folderRemoved"] = hadPacks,
                ["note"] = "Undo by choosing Global shaders in the game's ReShade card. A reshade-shaders folder of your own is left alone.",
            });
        });
    }

    // ── Display modes ────────────────────────────────────────────────────────

    /// <summary>Upstream's mode values: each setting's value as Settings shows it.</summary>
    private static JsonObject ControlModeValues(IEnumerable<KeyValuePair<string, string>> values)
    {
        var json = new JsonObject();
        foreach (var (key, value) in values)
            json[key] = DisplayModeItems.Get(key) is { } item ? En(DisplayModeText.Format(item, value)) : value;
        return json;
    }

    private JsonObject ControlModeJson(string id)
    {
        var store = DisplayModes.Store;
        var mode = store.Modes.First(m => m.Id == id);
        return new JsonObject { ["id"] = mode.Id, ["name"] = mode.Name, ["values"] = ControlModeValues(mode.Values), ["gamesInIt"] = store.GamesIn(id).Count };
    }

    private ControlReply ControlDisplayModeList() => ControlReply.Success(new JsonObject
    {
        ["enabled"] = DisplayModes.Enabled,
        ["modes"] = new JsonArray(DisplayModes.Store.Modes.Select(m => (JsonNode)new JsonObject
        {
            ["id"] = m.Id, ["name"] = m.Name, ["values"] = ControlModeValues(m.Values),
        }).ToArray()),
    });

    private static ControlReply ControlDisplayModeOptions()
    {
        var items = new JsonArray();
        foreach (var item in DisplayModeItems.All)
        {
            var json = new JsonObject { ["name"] = item.Key, ["label"] = En(DisplayModeText.Label(item)), ["kind"] = item.Kind.ToString(), ["help"] = En(DisplayModeText.Help(item)) };
            if (item.Kind == DisplayModeValueKind.Choice) json["values"] = JsonNames(DisplayModeText.Choices(item).Select(c => c.Value));
            if (item.Kind is DisplayModeValueKind.Number or DisplayModeValueKind.Decimal)
            {
                json["min"] = item.AllowZero ? 0 : item.Min;
                json["max"] = item.Max;
            }
            items.Add(json);
        }
        return ControlReply.Success(new JsonObject { ["maxModes"] = DisplayModeStore.MaxModes, ["maxNameLength"] = DisplayModeStore.MaxNameLength, ["items"] = items });
    }

    private DisplayModeDefinition? ControlFindMode(string? name)
        => string.IsNullOrWhiteSpace(name) ? null : DisplayModes.Store.Modes.FirstOrDefault(m =>
            m.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase) || m.Id.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>2.9.6.3 "switch display modes from a script": one game, or every game (not hidden or running) at once.</summary>
    private async Task<ControlReply> ControlDisplayModeSetAsync(ControlRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Value)) return ControlErrors.Usage("'display-mode set' needs a mode name (or 'Off').");
        if (!DisplayModes.Enabled) return ControlErrors.Refused("Display modes are off.", "Turn them on: rhi-cli display-mode enable.");
        string? modeId = null;
        if (!string.Equals(request.Value.Trim(), "Off", StringComparison.OrdinalIgnoreCase))
        {
            if (ControlFindMode(request.Value) is not { } mode)
                return ControlReply.Fail(ControlErrorCodes.NotFound, $"No display mode called '{request.Value}'.",
                    "Modes: " + string.Join(", ", DisplayModes.Store.Modes.Select(m => m.Name)) + ", or Off.");
            modeId = mode.Id;
        }
        if (IsBusy) return ControlErrors.Busy(_operations.CurrentKind);
        if (!string.IsNullOrWhiteSpace(request.Game))
        {
            if (FindControlGame(request, out var game) is { } error) return error;
            if (DisplayModes.Refusal(game) is { } refused) return ControlErrors.Refused(En(refused));
            var running = Updates.UpdateAll.IsRunning(game);
            var line = await DisplayModes.SwitchAsync(game, modeId, cancellationToken);
            return ControlReply.Success(new JsonObject { ["mode"] = request.Value, ["game"] = request.Game, ["message"] = En(line), ["someRunning"] = running });
        }
        var (switched, runningGames, notDone) = await DisplayModes.SwitchAllAsync(modeId, cancellationToken: cancellationToken);
        return ControlReply.Success(new JsonObject
        {
            ["mode"] = request.Value,
            ["game"] = null,
            ["message"] = $"{switched} game(s) switched" + (runningGames > 0 ? $", {runningGames} running (skipped)" : "") + (notDone > 0 ? $", {notDone} not switched" : "") + ".",
            ["someRunning"] = runningGames > 0,
        });
    }

    /// <summary>--set Name=Value (one per line) and --unset "A;B": every change checked before any is made (S10).</summary>
    private static (List<(DisplayModeItem Item, string? Value)> Changes, ControlReply? Error) ControlModeChanges(ControlRequest request)
    {
        const string hint = "'display-mode options' lists the settings and their values.";
        var changes = new List<(DisplayModeItem, string?)>();
        foreach (var key in (ControlOption(request, "unset") ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (DisplayModeItems.All.FirstOrDefault(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) is not { } item)
                return (changes, ControlErrors.Usage($"A display mode has no setting called '{key}'.", hint));
            changes.Add((item, null));
        }
        foreach (var line in (ControlOption(request, "set") ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = line.IndexOf('=');
            if (eq <= 0) return (changes, ControlErrors.Usage($"'{line}' isn't Name=Value.", hint));
            var key = line[..eq].Trim();
            if (DisplayModeItems.All.FirstOrDefault(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) is not { } item)
                return (changes, ControlErrors.Usage($"A display mode has no setting called '{key}'.", hint));
            if (item.Normalize(line[(eq + 1)..]) is not { } value)
                return (changes, ControlErrors.Usage($"'{line[(eq + 1)..].Trim()}' isn't a value {item.Key} takes.", hint));
            changes.Add((item, value));
        }
        return (changes, null);
    }

    /// <summary>enable, disable, add, edit (--set / --unset), rename, move, delete: Settings › Display modes' own steps.</summary>
    private async Task<ControlReply> ControlDisplayModeEditAsync(ControlRequest request)
    {
        var action = (request.Value ?? "").Trim().ToLowerInvariant();
        if (action is "enable" or "disable")
        {
            var on = action == "enable";
            var changedOn = DisplayModes.Enabled != on;
            DisplayModes.Enabled = on;
            return ControlReply.Success(new JsonObject { ["changed"] = changedOn, ["enabled"] = DisplayModes.Enabled });
        }
        ControlReply Done(string id, bool changed) => ControlReply.Success(new JsonObject { ["changed"] = changed, ["enabled"] = DisplayModes.Enabled, ["mode"] = ControlModeJson(id) });

        // S10: the whole edit is checked before anything (the new mode included) is made
        var (changes, badChange) = ControlModeChanges(request);
        if (badChange is not null) return badChange;
        var name = ControlOption(request, "mode");
        if (action == "add")
        {
            if (string.IsNullOrWhiteSpace(name)) return ControlErrors.Usage("Name the display mode.");
            if (DisplayModes.Store.ValidateName(name) is { } problem) return ControlErrors.Usage($"'{name}' can't be a mode's name ({problem}).");
            if (DisplayModes.Store.Modes.Count >= DisplayModeStore.MaxModes)
                return ControlErrors.Refused($"There are already {DisplayModeStore.MaxModes} display modes, the most RHI keeps.", "Delete one first.");
            if (DisplayModes.AddMode(name) is not { } id) return ControlErrors.Failed("The display mode wasn't added.");
            foreach (var (item, value) in changes) DisplayModes.SetModeValue(id, item.Key, value);
            return Done(id, true);
        }
        var names = "Modes: " + string.Join(", ", DisplayModes.Store.Modes.Select(m => m.Name)) + ".";
        if (action is not ("edit" or "rename" or "move" or "delete"))
            return ControlErrors.Usage($"Unknown display mode action '{action}'.", "Use enable, disable, add, edit, rename, move or delete.");
        if (string.IsNullOrWhiteSpace(name)) return ControlErrors.Usage("Which display mode?", names);
        if (ControlFindMode(name) is not { } mode) return ControlReply.Fail(ControlErrorCodes.NotFound, $"No display mode called '{name}'.", names);
        switch (action)
        {
            case "edit":
                if (changes.Count == 0) return ControlErrors.Usage("Nothing to change.", "Pass set (--set Name=Value) or unset (--unset \"A;B\").");
                foreach (var (item, value) in changes) DisplayModes.SetModeValue(mode.Id, item.Key, value);
                var edited = Done(mode.Id, true);
                if (DisplayModes.Store.GamesIn(mode.Id).Count > 0) edited.Result!["note"] = "Games already in this mode get the new values the next time they're switched to it.";
                return edited;
            case "rename":
                var newName = ControlOption(request, "new-name");
                if (string.IsNullOrWhiteSpace(newName) || DisplayModes.Store.ValidateName(newName, mode.Id) is not null || !DisplayModes.RenameMode(mode.Id, newName))
                    return ControlErrors.Usage($"'{newName}' can't be the mode's new name.");
                return Done(mode.Id, true);
            case "move":
                var delta = ControlOption(request, "direction")?.ToLowerInvariant() switch { "up" => -1, "down" => 1, _ => 0 };
                if (delta == 0) return ControlErrors.Usage($"Unknown direction '{ControlOption(request, "direction")}'.", "Use up or down.");
                return Done(mode.Id, DisplayModes.MoveMode(mode.Id, delta));
            default:
                if (DisplayModes.Store.Modes.Count <= 1) return ControlErrors.Refused("The last display mode can't be deleted.", "Turn Display modes off instead (display-mode disable).");
                var inIt = DisplayModes.Store.GamesIn(mode.Id).Count;
                if (!ControlFlag(request, "force"))
                    return ControlErrors.NeedsConfirmation("mode_delete", $"Deleting the {mode.Name} mode can't be undone."
                        + (inIt > 0 ? $" {inIt} game(s) in it go back to their normal settings." : ""));
                if (IsBusy) return ControlErrors.Busy(_operations.CurrentKind);
                var (deleted, turnedOff, _) = await DisplayModes.DeleteModeAsync(mode.Id);
                return deleted
                    ? ControlReply.Success(new JsonObject { ["changed"] = true, ["deleted"] = mode.Name, ["gamesTurnedOff"] = turnedOff })
                    : ControlErrors.Failed("The display mode wasn't deleted.");
        }
    }

    /// <summary>C3: a game's own Custom mode (the game's ⚙ › Display modes): read it, make it, change its values, delete it.</summary>
    private async Task<ControlReply> ControlDisplayModeCustomAsync(ControlRequest request)
    {
        var (changes, badChange) = ControlModeChanges(request);
        if (badChange is not null) return badChange;
        var delete = ControlFlag(request, "delete");
        if (delete && changes.Count > 0) return ControlErrors.Usage("Delete the Custom mode or change it, not both.");
        if (FindControlGame(request, out var game) is { } error) return error;
        var store = DisplayModes.Store;
        var key = DisplayModesPresenter.Key(game);
        JsonObject State(bool changed) => new()
        {
            ["game"] = game.DisplayName(),
            ["store"] = game.Source,
            ["changed"] = changed,
            ["enabled"] = DisplayModes.Enabled,
            ["activeMode"] = En(DisplayModes.ActiveModeName(game)),
            ["hasCustom"] = store.HasCustom(key),
            ["values"] = ControlModeValues(store.CustomItems(key).Where(k => store.CustomValue(key, k) is not null)
                .Select(k => new KeyValuePair<string, string>(k, store.CustomValue(key, k)!))),
        };
        if (!delete && changes.Count == 0) return ControlReply.Success(State(false));
        if (IsBusy) return ControlErrors.Busy(_operations.CurrentKind);
        if (delete)
        {
            if (!store.HasCustom(key)) return ControlReply.Success(State(false));
            if (Updates.UpdateAll.IsRunning(game) && DisplayModeStore.IsCustom(store.ActiveModeId(key))) return ControlErrors.GameRunning(game.DisplayName());
            if (!ControlFlag(request, "force"))
                return ControlErrors.NeedsConfirmation("mode_delete", $"Deleting {game.DisplayName()}'s Custom mode can't be undone.");
            // #329 review r2 (S15): the typed outcome; turning the game's mode off on the way is a success, not a refusal.
            var outcome = await DisplayModes.DeleteCustomAsync(game);
            if (outcome.NotSaved is { } notSaved) return ControlErrors.Failed(En(notSaved)); // S21 (review r3): nothing was deleted
            var deleted = State(outcome.Deleted);
            deleted["restored"] = outcome.Restored;
            if (outcome.RestoreProblem is { } restoreProblem) deleted["problems"] = JsonNames([En(restoreProblem)]); // S29
            return ControlReply.Success(deleted);
        }
        if (!store.HasCustom(key)) DisplayModes.CreateCustom(game);
        var problems = new List<string>();
        foreach (var (item, value) in changes)
            if (await DisplayModes.SetCustomItemAsync(game, item, included: value is not null, value) is { } problem)
                problems.Add($"{item.Key}: {En(problem)}");
        var result = State(true);
        if (problems.Count > 0) result["problems"] = JsonNames(problems);
        return ControlReply.Success(result);
    }

    // ── Settings ─────────────────────────────────────────────────────────────

    /// <summary>Upstream's settings snapshot keys; a value RHI Linux doesn't have is null. Linux additions after them.</summary>
    private JsonObject ControlSettingsSnapshot()
    {
        var presets = DlssPresetCatalogue.Current;
        return new JsonObject
        {
            ["dataDir"] = _settingsStore.DataRoot,
            ["selfContainedData"] = RhiDataLocation.Mode == RhiDataMode.SelfContained, // council r3 (A6): #321
            ["language"] = Language.Current, // S33: the language in use ("en" for English, as upstream); `languages` the choices
            ["getBetaUpdates"] = null,
            ["controlPipeEnabled"] = _settings.ControlSocketEnabled,
            ["displayModesEnabled"] = DisplayModes.Enabled,
            ["driverBranch"] = null,
            ["defaultDlss"] = new JsonObject
            {
                ["srVersion"] = _settings.DefaultDlssVersion,
                ["rrVersion"] = _settings.DefaultDlssdVersion,
                ["fgVersion"] = _settings.DefaultDlssgVersion,
                ["srPreset"] = ControlPresetName(presets.SuperResolution, _settings.DefaultSrPreset),
                ["rrPreset"] = ControlPresetName(presets.RayReconstruction, _settings.DefaultRrPreset),
                ["fgPreset"] = ControlPresetName(presets.FrameGeneration, _settings.DefaultFgPreset),
                ["srRenderScale"] = null,
                ["rrRenderScale"] = null,
            },
            ["selectedShaderPackCount"] = (_managedComponents.ShaderSets?.GlobalShaderPackIds ?? []).Count,
            ["reshadeStartupBanner"] = _settings.ReShadeStartupBannerHidden ? "hidden" : "shown", // #349
            ["checkDxvkUpdates"] = !_settings.GlobalSkipDxvkUpdates, // #325: RHI Linux's DXVK is its DXVK HDR build (dx9-hdr)
            ["checkLumaUpdates"] = !_settings.GlobalSkipLumaUpdates,
            ["globalBackgroundFpsLimit"] = _settings.GlobalBackgroundFpsLimit, // #373: gamescope's unfocused rate on Linux
            // RHI Linux additions (UPSTREAM.md #329)
            ["languages"] = JsonNames(Language.Available().Select(l => l.Code)), // #328: English and every language file RHI has
            ["reshadeChannel"] = _settings.ReShadeChannel,
            ["configFolder"] = _settingsStore.ConfigRoot,
        };
    }

    /// <summary>The upstream options RHI Linux takes; the others answer not_available, and nothing is saved then.</summary>
    private ControlReply ControlSettingsSet(ControlRequest request)
    {
        var options = request.Options ?? [];
        if (options.Count == 0) return ControlErrors.Usage("Specify at least one setting: --language, --default-dlss-sr, --default-dlss-rr, --default-dlss-fg, --global-bg-fps, --reshade-banner, --check-dxvk, --check-luma, --restart.");
        if (options.ContainsKey("driver-branch"))
            return ControlErrors.NotOnLinux("settings set --driver-branch", "the NVIDIA driver comes from the distribution's packages, not from NVIDIA's Game Ready / Studio downloads");
        var supported = new[] { "language", "default-dlss-sr", "default-dlss-rr", "default-dlss-fg", "restart", "global-bg-fps", "reshade-banner", "check-dxvk", "check-luma" };
        if (options.Keys.FirstOrDefault(k => !supported.Contains(k, StringComparer.OrdinalIgnoreCase)) is { } other)
            return ControlErrors.NotYet($"settings set --{other}");
        var saved = _settingsStore.Load();
        var updated = new JsonObject();
        if (ControlOption(request, "language") is { } language)
        {
            // #328: a language file's exact code first (S32: a drop-in pt.json is "pt"), English by any of its codes (en-US),
            // then upstream's names and short codes, then a language by its own name
            var available = Language.Available();
            var exact = available.FirstOrDefault(l => l.Code.Equals(language.Trim(), StringComparison.OrdinalIgnoreCase))
                        ?? (LinuxAppSettings.IsEnglishUiLanguage(language.Trim()) ? available[0] : null);
            var normalized = language.Trim().ToLowerInvariant() switch
            {
                "en" or "english" or "default" or "" => Language.English,
                "fr" or "french" or "français" or "francais" => "fr",
                "de" or "german" or "deutsch" => "de",
                "zh" or "zh-cn" or "chinese" or "中文" => "zh-CN",
                "sco" or "scots" or "scottish" => "sco",
                "pt" or "portuguese" or "português" or "portugues" => "pt-BR",
                _ => language.Trim(),
            };
            var match = exact ?? available.FirstOrDefault(l => l.Code.Equals(normalized, StringComparison.OrdinalIgnoreCase) || l.Name.Equals(normalized, StringComparison.OrdinalIgnoreCase));
            if (match is null)
                return ControlErrors.Usage($"Unknown language '{language}'.", "Available: " + string.Join(", ", available.Select(l => l.Code)) + ".");
            saved.UiLanguage = LinuxAppSettings.UiLanguageSetting(match.Code);
            updated["language"] = match.Code;
        }
        foreach (var (key, reply, kind, set) in new (string, string, DlssComponentKind, Action<string>)[]
                 {
                     ("default-dlss-sr", "defaultDlssSr", DlssComponentKind.SuperResolution, v => saved.DefaultDlssVersion = v),
                     ("default-dlss-rr", "defaultDlssRr", DlssComponentKind.RayReconstruction, v => saved.DefaultDlssdVersion = v),
                     ("default-dlss-fg", "defaultDlssFg", DlssComponentKind.FrameGeneration, v => saved.DefaultDlssgVersion = v),
                 })
        {
            if (ControlOption(request, key) is not { } version) continue;
            string value;
            if (version.Equals("off", StringComparison.OrdinalIgnoreCase) || version.Equals("none", StringComparison.OrdinalIgnoreCase)) value = "";
            else if (_dlss.Versions(kind).FirstOrDefault(v => v.Equals(version, StringComparison.OrdinalIgnoreCase)) is { } known) value = known;
            else return ControlErrors.Usage($"DLSS {version} isn't in RHI's list.", "rhi-cli dlss versions lists them; 'off' clears the default.");
            set(value);
            updated[reply] = value;
        }
        if (ControlOption(request, "reshade-banner") is { } banner) // #349 (upstream TryParseStartupBanner)
        {
            var value = banner.Trim().ToLowerInvariant();
            if (value is not ("hidden" or "off" or "shown" or "on"))
                return ControlErrors.Usage($"Invalid --reshade-banner '{banner}'. Use shown or hidden.");
            saved.ReShadeStartupBannerHidden = value is "hidden" or "off";
            updated["reshadeStartupBanner"] = saved.ReShadeStartupBannerHidden ? "hidden" : "shown";
        }
        if (ControlOption(request, "global-bg-fps") is { } bg) // #373 (upstream 2.9.6.8)
        {
            if (!TryParseBackgroundFps(bg, allowGlobal: false, out var cap))
                return ControlErrors.Usage($"Invalid --global-bg-fps '{bg}'. Use 0 / 'off', or 5-1000.");
            saved.GlobalBackgroundFpsLimit = cap ?? 0;
            updated["globalBackgroundFpsLimit"] = saved.GlobalBackgroundFpsLimit;
        }
        // #325 (upstream 2.9.6.10 settings set --check-dxvk / --check-luma): Components to check, for every game.
        foreach (var (key, reply, set) in new (string, string, Action<bool>)[]
                 {
                     ("check-dxvk", "checkDxvkUpdates", on => saved.GlobalSkipDxvkUpdates = !on),
                     ("check-luma", "checkLumaUpdates", on => saved.GlobalSkipLumaUpdates = !on),
                 })
        {
            if (ControlOption(request, key) is not { } raw) continue;
            bool? on = raw.Trim().ToLowerInvariant() switch { "on" or "true" or "1" or "yes" => true, "off" or "false" or "0" or "no" => false, _ => null };
            if (on is null) return ControlErrors.Usage($"Invalid --{key} '{raw}'. Use 'on' or 'off'.");
            set(on.Value);
            updated[reply] = on.Value;
        }
        if (TryPersist(() => _settingsStore.Save(saved), "Ui.WhatSettings", sessionOnly: false, reportStatus: false) is { } refused)
            return ControlErrors.Failed("The settings weren't saved: " + En(refused));
        AdoptSettings(_settingsStore.Load(), restartLoop: false, runImmediate: false);
        // S34: a restart is required when the language saved isn't the one RHI started in (Settings' Restart now); the
        // other settings apply at once. --restart restarts then, once the reply is on its way.
        var restartRequired = UiLocalizationService.NeedsRestartFor(saved.UiLanguage);
        // Acceptance review: never while an operation (another request's install, say) or a launch runs: it would be cut off
        var blocker = restartRequired && ControlFlag(request, "restart") ? ControlRestartBlocker() : null;
        var restarting = restartRequired && ControlFlag(request, "restart") && ControlRestart is not null && blocker is null;
        if (restarting) RHI.Desktop.Diagnostics.UiExceptionGuard.Forget(ControlRestartSoonAsync(), "control-restart");
        var result = new JsonObject
        {
            ["updated"] = updated,
            ["restartRequired"] = restartRequired,
            ["restarting"] = restarting,
            ["note"] = !ControlFlag(request, "restart") ? null
                : restarting ? "RHI is restarting to show the new language."
                : restartRequired ? "RHI can't restart itself from here; restart it to show the new language."
                : "RHI Linux applies these settings at once; it doesn't need to restart.",
        };
        if (blocker is not null)
        {
            result["note"] = "The language is saved; it shows when RHI next starts.";
            result["problems"] = JsonNames([$"RHI didn't restart: {blocker} is running."]);
        }
        return ControlReply.Success(result);
    }

    /// <summary>What a restart would cut off now: an operation holding the gate, or an rhi-cli launch; null when none.</summary>
    private string? ControlRestartBlocker()
        => IsBusy ? _controlBusyWith ?? _operations.CurrentKind ?? "an operation"
            : _controlLaunchGate.CurrentCount == 0 ? "a launch"
            : null;

    /// <summary>S34: the restart, a moment after the reply (so rhi-cli gets it before this RHI closes).</summary>
    private async Task ControlRestartSoonAsync()
    {
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        if (ControlRestartBlocker() is { } started)
        {
            AppLog.Warn("control", $"settings set --restart: not restarting, {started} started meanwhile");
            return;
        }
        if (ControlRestart?.Invoke() != true) AppLog.Warn("control", "settings set --restart: RHI couldn't be started again");
    }
}
