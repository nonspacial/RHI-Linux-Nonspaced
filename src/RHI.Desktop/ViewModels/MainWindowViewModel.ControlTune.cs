// MainWindowViewModel.ControlTune.cs -- rhi-cli's Tune and custom DLL requests (#347 #348; upstream 2.9.6.10
// MainWindow.Control.Tune.cs and MainWindow.Control.Files.cs): tune-list, tune-options, tune-preset (add, edit, rename,
// move, hide, show, delete, reset), tune and untune; custom-dll-list / -install / -uninstall. Planning, running and undoing
// are the Tune button's own (MainWindowViewModel.Tune.cs); the custom DLL changes are the Extras row's. Reply shapes are
// upstream's.

using System.Text.Json.Nodes;
using RHI.CliProtocol;
using RHI.Core.Models;
using RHI.Desktop.Cli;
using RHI.Desktop.Tune;
using RHI.Platform.Linux.Deployment;

namespace RHI.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    private TuneControl.Lists TuneListsForControl() => new()
    {
        DllVersions = new Dictionary<string, IReadOnlyList<string>>
        {
            [nameof(TunePreset.DlssSr)] = _dlss.Versions(DlssComponentKind.SuperResolution),
            [nameof(TunePreset.DlssRr)] = _dlss.Versions(DlssComponentKind.RayReconstruction),
            [nameof(TunePreset.DlssFg)] = _dlss.Versions(DlssComponentKind.FrameGeneration),
            [nameof(TunePreset.Streamline)] = ControlStreamlineVersions,
        },
        NrDllVersions = _dlss.Versions(DlssComponentKind.NeuralRendering),
        OsDllNames = OptiScalerDeploymentService.ProxyNames,
        ExtraOptions = id => TuneExtraNames(null, id),
    };

    private ControlReply ControlTuneList()
    {
        var store = TunePresets;
        var tuned = new JsonArray();
        var games = _library.AllGames.ToDictionary(LinuxGameLibraryStoreKey, g => g, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, st) in store.Games.OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            games.TryGetValue(key, out var game);
            tuned.Add(new JsonObject
            {
                ["game"] = game?.DisplayName() ?? key, ["store"] = game?.Source, ["preset"] = st.PresetName,
                ["tunedUtc"] = st.TunedUtc.ToUniversalTime().ToString("s", System.Globalization.CultureInfo.InvariantCulture) + "Z",
            });
        }
        return ControlReply.Success(new JsonObject
        {
            ["shownOnGamePages"] = TunePresetsOn,
            ["presets"] = new JsonArray(store.Presets.Select(p => (JsonNode)TuneControl.PresetJson(p, store.CountTunedWith(p.Id))).ToArray()),
            ["tunedGames"] = tuned,
        });
    }

    private static string LinuxGameLibraryStoreKey(DetectedGame game) => RHI.Platform.Linux.Settings.LinuxGameLibraryStore.GameKey(game);

    /// <summary>Every setting a preset can hold and the values it takes.</summary>
    private async Task<ControlReply> ControlTuneOptionsAsync(CancellationToken token)
    {
        await ControlEnsureDlssManifestAsync(token);
        var lists = TuneListsForControl();
        JsonArray Dll(string field, bool driverOverride) => JsonNames(new[] { "leave", "newest", "custom" }
            .Concat(driverOverride ? ["nvidia-override"] : Array.Empty<string>()).Concat(lists.DllVersions[field]));
        var settings = new JsonObject
        {
            [nameof(TunePreset.ReShade)] = JsonNames(["on", "leave"]),
            [nameof(TunePreset.HdrMod)] = JsonNames(["leave", "renodx", "luma", "renodx-else-luma"]),
            [nameof(TunePreset.FrameLimiter)] = JsonNames(["leave", "relimiter", "display-commander"]),
            [nameof(TunePreset.DofFix)] = JsonNames(["on", "leave"]),
            [nameof(TunePreset.OptiScaler)] = JsonNames(["on", "leave"]),
            [nameof(TunePreset.OsDllName)] = JsonNames(lists.OsDllNames.Prepend("default")),
            [nameof(TunePreset.NrMethod)] = JsonNames(ControlTargets.NrMethods.Select(m => m.Name).Prepend("auto").Prepend("leave")),
            [nameof(TunePreset.NrDllVersion)] = JsonNames(lists.NrDllVersions.Prepend("latest")),
            [nameof(TunePreset.DlssSr)] = Dll(nameof(TunePreset.DlssSr), true),
            [nameof(TunePreset.DlssRr)] = Dll(nameof(TunePreset.DlssRr), true),
            [nameof(TunePreset.DlssFg)] = Dll(nameof(TunePreset.DlssFg), true),
            [nameof(TunePreset.Streamline)] = Dll(nameof(TunePreset.Streamline), false),
        };
        var addons = new JsonObject();
        foreach (var m in ControlTargets.NrMethods) addons[m.Name] = JsonNames(["latest"]);
        settings[nameof(TunePreset.NrAddonVersion)] = addons;
        foreach (var id in TuneComponentIds.ExtraOrder)
            if (TuneComponentIds.ExtraTarget(id) is { } target)
                settings[target.Name] = JsonNames(new[] { "on", "leave" }.Concat(lists.ExtraOptions(id) ?? []));
        foreach (var item in TuneItems.All)
            settings[item.Key] = JsonNames(item.Choices().Select(c => c.Label).Prepend("leave"));
        return ControlReply.Success(new JsonObject
        {
            ["maxPresets"] = TunePresetStore.MaxPresets,
            ["maxNameLength"] = TunePresetStore.MaxNameLength,
            ["settings"] = settings,
            ["notOnLinux"] = JsonNames(TuneItemKeys.NotOnLinux),
        });
    }

    private (TunePreset? Preset, ControlReply? Error) FindTunePreset(string? name)
    {
        var presets = TunePresets.Presets;
        var names = "Presets: " + string.Join(", ", presets.Select(p => p.Name)) + ".";
        if (string.IsNullOrWhiteSpace(name)) return (null, ControlErrors.Usage("Which Tune preset?", names));
        if (presets.FirstOrDefault(p => p.Id.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) is { } byId) return (byId, null);
        return TuneControl.MatchName(presets.Select(p => p.Name), name) is { } match
            ? (presets.First(p => p.Name == match), null)
            : (null, ControlReply.Fail(ControlErrorCodes.NotFound, $"No Tune preset called '{name}'.", names));
    }

    /// <summary>Creates or changes a preset. Every value is checked on a copy first, so a bad one changes nothing.</summary>
    private async Task<ControlReply> ControlTunePresetAsync(ControlRequest request, CancellationToken token)
    {
        await ControlEnsureDlssManifestAsync(token);
        var action = request.Value?.Trim().ToLowerInvariant() ?? "";
        var name = ControlOption(request, "preset");
        var newName = ControlOption(request, "new-name");
        var store = TunePresets;
        TunePreset? preset = null;
        if (action != "add")
        {
            (preset, var missing) = FindTunePreset(name);
            if (missing is not null) return missing;
        }
        ControlReply Done(string id, bool changed) => ControlReply.Success(new JsonObject
        {
            ["changed"] = changed,
            ["preset"] = store.Get(id) is { } now ? TuneControl.PresetJson(now, store.CountTunedWith(id)) : null,
        });
        ControlReply? Change(TunePreset target, out bool any)
        {
            any = false;
            if (!TuneControl.TryParseValues(ControlOption(request, "set"), out var values, out var error)) return ControlErrors.Usage(error!);
            var lists = TuneListsForControl();
            // The method first: changing it resets its add-on version
            var all = TuneControl.SplitNames(ControlOption(request, "unset")).Select(n => (Name: n, Value: ""))
                .Concat(values.OrderBy(v => ControlTargets.Normalize(v.Name) == "nrmethod" ? 0 : 1)).ToList();
            foreach (var (n, v) in all)
                if (TuneControl.Apply(target, n, v, lists) is { } bad)
                    return ControlErrors.Usage(bad, "'tune options' lists the settings and their values.");
            any = all.Count > 0;
            return null;
        }
        ControlReply Saved(string? refused, string id, bool changed) => refused is null ? Done(id, changed) : ControlErrors.Failed(En(refused));

        switch (action)
        {
            case "add":
            {
                if (store.ValidateName(name, null) is { } bad) return ControlErrors.Usage(En(bad));
                if (store.Presets.Count >= TunePresetStore.MaxPresets)
                    return ControlErrors.Refused($"There are already {TunePresetStore.MaxPresets} Tune presets, the most RHI keeps.", "Delete one first.");
                var source = TunePresetStore.CreateBuiltIn();
                if (ControlOption(request, "copy-from") is { } from)
                {
                    if (ControlTargets.Normalize(from) is "empty" or "none") source = new TunePreset();
                    else
                    {
                        var (copied, missing) = FindTunePreset(from);
                        if (missing is not null) return missing;
                        source = copied!;
                    }
                }
                if (Change(source, out _) is { } error) return error;
                if (AddTunePreset(name!, null, out var problem) is not { } id) return ControlErrors.Failed(En(problem ?? "The preset wasn't added."));
                source.Id = id;
                return Saved(UpdateTunePreset(source), id, true);
            }
            case "edit":
            {
                if (Change(preset!, out var any) is { } error) return error;
                if (!any) return ControlErrors.Usage("Nothing to change.", "Pass set (--set Name=Value) or unset (--unset \"A;B\"). 'tune options' lists the settings.");
                return Saved(UpdateTunePreset(preset!), preset!.Id, true);
            }
            case "rename":
                if (store.ValidateName(newName, preset!.Id) is { } badName) return ControlErrors.Usage(En(badName));
                return Saved(RenameTunePreset(preset.Id, newName!), preset.Id, true);
            case "move":
            {
                var direction = ControlOption(request, "direction")?.ToLowerInvariant();
                if (direction is not ("up" or "down")) return ControlErrors.Usage($"Unknown direction '{direction}'.", "Use up or down.");
                var before = store.Presets.Select(p => p.Id).ToList();
                var refused = MoveTunePreset(preset!.Id, direction == "up" ? -1 : 1);
                return Saved(refused, preset.Id, !before.SequenceEqual(store.Presets.Select(p => p.Id)));
            }
            case "hide" or "show":
                var hide = action == "hide";
                return Saved(SetTunePresetHidden(preset!.Id, hide), preset.Id, preset.Hidden != hide);
            case "reset":
                if (!TunePresetStore.IsBuiltIn(preset!.Id)) return ControlErrors.Refused($"Only {TunePresetStore.BuiltInName} can be reset.", "Edit or delete the preset instead.");
                if (!ControlFlag(request, "force"))
                    return ControlErrors.NeedsConfirmation("preset_reset", $"Resetting {preset.Name} drops the changes made to it.");
                return Saved(ResetBuiltInTunePreset(), preset.Id, true);
            case "delete":
                if (TunePresetStore.IsBuiltIn(preset!.Id)) return ControlErrors.Refused($"{preset.Name} is RHI's own preset and can't be deleted.", "Hide it instead.");
                if (!ControlFlag(request, "force"))
                    return ControlErrors.NeedsConfirmation("preset_delete", $"Deleting {preset.Name} can't be undone. Games tuned with it stay tuned and can still be untuned.");
                return DeleteTunePreset(preset.Id) is { } refusedDelete
                    ? ControlErrors.Failed(En(refusedDelete))
                    : ControlReply.Success(new JsonObject { ["changed"] = true, ["deleted"] = preset.Name });
            default:
                return ControlErrors.Usage($"Unknown Tune preset action '{action}'.", "Use add, edit, rename, move, hide, show, reset or delete.");
        }
    }

    private async Task<ControlReply> ControlTuneAsync(ControlRequest request, CancellationToken cancellationToken)
    {
        if (FindControlGame(request, out var game) is { } error) return error;
        TunePreset? preset;
        if (ControlOption(request, "preset") is { } wanted)
        {
            (preset, var missing) = FindTunePreset(wanted);
            if (missing is not null) return missing;
        }
        else
        {
            var visible = TunePresets.Visible;
            if (visible.Count != 1) return FindTunePreset(null).Error!;
            preset = visible[0];
        }
        var dryRun = ControlFlag(request, "dry-run");
        if (!dryRun && TunedStateFor(game) is { } st)
            return ControlErrors.Refused($"{game.DisplayName()} is already tuned with {st.PresetName}.", "Untune it first.");

        return await ControlChangeAsync($"tune {game.DisplayName()}", [game], cancellationToken, async token =>
        {
            var plan = await PlanTuneAsync(game, preset!, token);
            if (plan.Blocker is not null) return ControlErrors.Refused($"{game.DisplayName()} can't be tuned: {En(plan.Blocker)}");
            var running = plan.Running.ToList();
            var result = new JsonObject
            {
                ["game"] = game.DisplayName(),
                ["store"] = game.Source,
                ["preset"] = preset!.Name,
                ["skipped"] = JsonNames(plan.Skipped.Select(s => En(s.SkipLine))),
            };
            if (dryRun || running.Count == 0)
            {
                result["changed"] = false;
                result["tuned"] = TunedStateFor(game) is not null;
                result["plan"] = JsonNames(running.Select(s => En(s.PlanLine)));
                return ControlReply.Success(result);
            }
            if (await TuneConfirmationsAsync(game, plan, ControlFlag(request, "force"), token) is { } confirm) return confirm;
            var outcome = await RunTunePlanAsync(game, preset, plan, settled: true, token);
            if (outcome.Done.Count == 0) return ControlErrors.Failed($"{game.DisplayName()} wasn't tuned: {string.Join("; ", outcome.Failed.Concat(outcome.Skipped).Select(En))}");
            result["skipped"] = JsonNames(plan.Skipped.Select(s => En(s.SkipLine)).Concat(outcome.Skipped.Select(En)));
            result["changed"] = true;
            result["tuned"] = TunedStateFor(game) is not null;
            result["done"] = JsonNames(outcome.Done.Select(En));
            result["failed"] = JsonNames(outcome.Failed.Select(En));
            return ControlReply.Success(result);
        });
    }

    private async Task<ControlReply> ControlUntuneAsync(ControlRequest request, CancellationToken cancellationToken)
    {
        if (FindControlGame(request, out var game) is { } error) return error;
        var result = new JsonObject { ["game"] = game.DisplayName(), ["store"] = game.Source };
        if (TunedStateFor(game) is not { } st)
        {
            result["changed"] = false;
            result["tuned"] = false;
            return ControlReply.Success(result);
        }
        result["preset"] = st.PresetName;
        if (ControlFlag(request, "dry-run"))
        {
            result["changed"] = false;
            result["tuned"] = true;
            result["plan"] = JsonNames(TunePlanner.DescribeUndo(UntunePreviewFor(game) ?? st).Select(En));
            return ControlReply.Success(result);
        }
        if (Updates.UpdateAll.IsRunning(game)) return ControlErrors.GameRunning(game.DisplayName());
        return await ControlChangeAsync($"untune {game.DisplayName()}", [game], cancellationToken, async token =>
        {
            var outcome = await RunUntuneAsync(game, token);
            result["changed"] = true;
            result["tuned"] = TunedStateFor(game) is not null;
            result["putBack"] = JsonNames(outcome.Done.Select(En));
            result["left"] = JsonNames(outcome.Failed.Select(En));
            return ControlReply.Success(result);
        });
    }

    // ── Custom DLLs ───────────────────────────────────────────────────────

    private async Task<JsonObject> ControlCustomDllResultAsync(DetectedGame? game, bool? changed = null, string? note = null)
    {
        var service = CustomDlls;
        var (sources, states) = await Task.Run(() => (service.ListSources(), game is null ? null : service.States(game)));
        var dlls = new JsonArray();
        foreach (var s in sources)
        {
            var item = new JsonObject { ["file"] = s.FileName, ["name"] = s.Label };
            if (s.Problem is not null) item["problem"] = s.Problem;
            else item["bitness"] = s.Is64Bit ? 64 : 32;
            dlls.Add(item);
        }
        var result = new JsonObject { ["folder"] = service.FolderPath, ["dlls"] = dlls };
        if (game is null || states is null) return result;
        result["game"] = game.DisplayName();
        result["store"] = game.Source;
        if (changed is not null) result["changed"] = changed;
        result["installed"] = new JsonArray(states.Select(s => (JsonNode)new JsonObject
        {
            ["file"] = s.Install.Source, ["installedAs"] = s.Install.InstalledAs, ["state"] = s.State.ToString(),
        }).ToArray());
        result["targetNames"] = JsonNames(CustomDllDeploymentService.TargetNames(GameArchitecture32(game)));
        if (note is not null) result["note"] = note;
        return result;
    }

    private static bool GameArchitecture32(DetectedGame game) => RHI.Core.Services.GameArchitecture.Of(game) == PeArchitecture.X86;

    private async Task<ControlReply> ControlCustomDllListAsync(ControlRequest request)
    {
        DetectedGame? game = null;
        if (!string.IsNullOrWhiteSpace(request.Game))
        {
            if (FindControlGame(request, out var found) is { } notFound) return notFound;
            game = found;
        }
        return ControlReply.Success(await ControlCustomDllResultAsync(game));
    }

    private async Task<ControlReply> ControlCustomDllInstallAsync(ControlRequest request, CancellationToken cancellationToken)
    {
        if (FindControlGame(request, out var game) is { } error) return error;
        var service = CustomDlls;
        var sources = await Task.Run(service.ListSources);
        var files = sources.Select(s => s.FileName).ToList();
        if ((TuneControl.MatchName(files, request.Component) ?? TuneControl.MatchName(files, request.Component + ".dll")) is not { } file)
            return ControlErrors.Usage($"There's no custom DLL '{request.Component}'.",
                files.Count == 0 ? $"Put DLLs in {service.FolderPath}." : "Available: " + string.Join(", ", files) + ".");
        if (sources.First(s => s.FileName == file).Problem is { } problem) return ControlErrors.Refused($"{file} can't be used: {problem}.");
        if (CustomDllDeploymentService.IneligibleReason(game) is { } ineligible) return ControlErrors.Refused(En(ineligible));
        var current = service.Installed(game).FirstOrDefault(i => i.Source.Equals(file, StringComparison.OrdinalIgnoreCase));
        var proxyNames = CustomDllDeploymentService.TargetNames(GameArchitecture32(game));
        var names = proxyNames.Append(file).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var target = ControlOption(request, "as") is { } asOpt
            ? TuneControl.MatchName(names, asOpt) ?? TuneControl.MatchName(names, asOpt + ".dll")
            : current?.InstalledAs ?? proxyNames.FirstOrDefault(n => n.Equals(file, StringComparison.OrdinalIgnoreCase));
        if (target is null)
            return ControlErrors.Usage($"Which file name should {file} have in the game folder? Pass 'as' (--as dxgi.dll).", "Use one of: " + string.Join(", ", names) + ".");
        if (current is not null && current.InstalledAs.Equals(target, StringComparison.OrdinalIgnoreCase))
            return ControlReply.Success(await ControlCustomDllResultAsync(game, changed: false));
        if (Updates.UpdateAll.IsRunning(game)) return ControlErrors.GameRunning(game.DisplayName());
        // Council r3 (A4): a restore's bytes the game hasn't approved are refused before anything changes (a new name's
        // removal too); only the window's picker asks, and rhi-cli never approves for the user.
        if (await Task.Run(() => service.HeldToInstall(game, [file])) is { Count: > 0 })
            return ControlErrors.Refused(En(CustomDllDeploymentService.RestoredHeldPrefix + file));
        if (current is null && service.Installed(game).Count == 0) // w15/reshade: the window's question before the game's first custom DLL, answered by --force or replied as needs_confirmation
        {
            using var prompts = ControlPromptScope.Begin(ControlFlag(request, "force"));
            if (!await ConfirmUserInstallAsync(game, ManagedComponentKind.CustomDll, "Custom DLLs", installsTarget: true, null))
                return prompts.Asked.Count > 0
                    ? ControlErrors.NeedsConfirmation("install-warning", string.Join(" ", prompts.Asked.Select(En)))
                    : ControlErrors.Failed($"The {file} install was cancelled.");
        }
        return await ControlChangeAsync($"custom-dll-install {file} {game.DisplayName()}", [game], cancellationToken, async token =>
        {
            ComponentOperationResult result;
            if (current is null) result = await service.InstallAsync(game, file, target, token);
            else
            {
                // Renaming: the old copy out, the new name in; back under the old name when the new one can't be used
                var removed = await service.RemoveAsync(game, file, token);
                if (!removed.Success) return ControlErrors.Failed(En(removed.Message));
                result = await service.InstallAsync(game, file, target, token);
                if (!result.Success) await service.InstallAsync(game, file, current.InstalledAs, token);
            }
            CustomDllsChanged?.Invoke();
            return result.Success ? ControlReply.Success(await ControlCustomDllResultAsync(game, changed: true)) : ControlErrors.Failed(En(result.Message));
        });
    }

    private async Task<ControlReply> ControlCustomDllUninstallAsync(ControlRequest request, CancellationToken cancellationToken)
    {
        if (FindControlGame(request, out var game) is { } error) return error;
        var service = CustomDlls;
        var installed = service.Installed(game).Select(i => i.Source).ToList();
        List<string> remove;
        if (string.Equals(request.Component?.Trim(), "all", StringComparison.OrdinalIgnoreCase)) remove = installed;
        else
        {
            var files = installed.Concat(await Task.Run(() => service.ListSources().Select(s => s.FileName).ToList())).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if ((TuneControl.MatchName(files, request.Component) ?? TuneControl.MatchName(files, request.Component + ".dll")) is not { } file)
                return ControlErrors.Usage($"There's no custom DLL '{request.Component}'.",
                    installed.Count == 0 ? $"{game.DisplayName()} has none installed." : "Installed: " + string.Join(", ", installed) + ".");
            remove = installed.Where(i => i.Equals(file, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        if (remove.Count == 0) return ControlReply.Success(await ControlCustomDllResultAsync(game, changed: false));
        if (Updates.UpdateAll.IsRunning(game)) return ControlErrors.GameRunning(game.DisplayName());
        return await ControlChangeAsync($"custom-dll-uninstall {string.Join(", ", remove)} {game.DisplayName()}", [game], cancellationToken, async token =>
        {
            var notes = new List<string>();
            foreach (var f in remove)
            {
                var result = await service.RemoveAsync(game, f, token);
                if (!result.Success) return ControlErrors.Failed(En(result.Message));
                notes.Add(En(result.Message));
            }
            CustomDllsChanged?.Invoke();
            return ControlReply.Success(await ControlCustomDllResultAsync(game, changed: true, note: string.Join(" ", notes.Distinct())));
        });
    }
}
