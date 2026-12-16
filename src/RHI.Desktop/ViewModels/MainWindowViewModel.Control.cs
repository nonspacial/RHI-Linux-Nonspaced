// MainWindowViewModel.Control.cs -- runs rhi-cli requests (#329) on the UI thread through RHI's own services: the same
// installs, removals, updates and launches the buttons run (MainWindowViewModel.ComponentActions.cs, PlaySelectedAsync),
// behind the same operation gate (one change at a time; a second gets "busy"). The questions an install asks first go to
// the request (ControlPromptScope): without --force it replies needs_confirmation with RHI's question, never opening a
// dialog. Replies keep upstream 2.9.6.10's field names and types (tests/RHI.Core.Tests/Fixtures/cli-contract). Names
// and errors: Cli/ControlCommands.cs.

using System.Text.Json;
using System.Text.Json.Nodes;
using RHI.CliProtocol;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Cli;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    /// <summary>The change request running now ("install reshade Cloudpunk"), for ping's busyWith.</summary>
    private string? _controlBusyWith;

    /// <summary>The games an rhi-cli change is writing to now: Play refuses them meanwhile (S4).</summary>
    /// S4 (review r3): by the game's library key, which a refresh part-way through (a folder move's) doesn't change.
    private readonly HashSet<string> _controlBusyGames = new(StringComparer.Ordinal);

    private bool ControlWritingTo(DetectedGame game) => _controlBusyGames.Contains(LinuxGameLibraryStore.GameKey(game));

    /// <summary>Tests: runs once a change holds the gate, before it starts (the place a queued change can be stopped).</summary>
    internal Func<Task>? ControlChangeStartedForTesting { get; set; }

    /// <summary>Tests: runs once a request has selected its game (launch, set-folder), the wait a request can be stopped in.</summary>
    internal Func<Task>? ControlGameSelectedForTesting { get; set; }

    /// <summary>S34: starts RHI again (the window's Restart now; set by the window), true when the new RHI is on its way.</summary>
    internal Func<bool>? ControlRestart { get; set; }

    /// <summary>Settings › General › RHI.Cli (scripts and agents): whether RHI listens for rhi-cli (on by default).</summary>
    public bool ControlSocketEnabled => _settings.ControlSocketEnabled;

    /// <summary>Why RHI.Cli is on but RHI isn't listening (no private runtime folder, another RHI listens), or null.</summary>
    public string? ControlSocketProblem
    {
        get => _controlSocketProblem;
        set => SetProperty(ref _controlSocketProblem, value);
    }

    private string? _controlSocketProblem;

    /// <summary>The RHI.Cli row changed (App starts or stops the control socket).</summary>
    public event Action? ControlSocketSettingChanged;

    /// <summary>#329: the RHI.Cli row, saved at once (as upstream's); the refusal, or null.</summary>
    public string? SetControlSocketEnabled(bool on)
    {
        if (_settings.ControlSocketEnabled == on) return null;
        var settings = _settingsStore.Load();
        settings.ControlSocketEnabled = on;
        if (TryPersist(() => _settingsStore.Save(settings), "Ui.WhatSettings", sessionOnly: false, reportStatus: false) is { } refused) return refused;
        _settings.ControlSocketEnabled = on;
        AppLog.Current?.Write("control", $"RHI.Cli (scripts and agents): {(on ? "On" : "Off")}");
        ControlSocketSettingChanged?.Invoke();
        OnPropertyChanged(nameof(ControlSocketEnabled));
        return null;
    }

    /// <summary>The game list is complete only after the start-up scan and any refresh.</summary>
    internal bool ControlLoading => !Initialization.IsCompleted || _operations.CurrentKind == "refresh";

    /// <summary>One request (UI thread). Never throws: an unexpected exception is an internal error.</summary>
    internal async Task<ControlReply> RunControlRequestAsync(ControlRequest request, CancellationToken cancellationToken)
    {
        try
        {
            // S2: a request that waited for the UI thread while RHI.Cli was turned off never starts
            if (cancellationToken.IsCancellationRequested) return ControlErrors.Stopped();
            return await RunControlRequestCoreAsync(request, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ControlErrors.Stopped();
        }
        catch (Exception ex)
        {
            AppLog.Warn("control", $"{request.Command} failed", ex);
            return ControlErrors.Unexpected(ex);
        }
    }

    private async Task<ControlReply> RunControlRequestCoreAsync(ControlRequest request, CancellationToken cancellationToken)
    {
        var command = request.Command.Trim().ToLowerInvariant();
        // S7 (review r2): a malformed flag is usage before anything else, even on a command RHI Linux lacks
        if (ControlOptionProblem(request) is { } badFlag) return badFlag;
        if (ControlAvailability.Unavailable(command, request) is { } unavailable) return unavailable;
        switch (command)
        {
            case "ping": return ControlReply.Success(ControlPing());
            case "describe": return ControlReply.Success(ControlDescribe());
            case "dlss-versions": return await ControlDlssVersionsAsync(cancellationToken);
            case "shaders-list": return ControlShadersList();
            case "shaders-select": return ControlShadersSelect(request);
            case "display-mode-list": return ControlDisplayModeList();
            case "display-mode-options": return ControlDisplayModeOptions();
            case "settings-get": return ControlReply.Success(ControlSettingsSnapshot());
            case "settings-set": return ControlSettingsSet(request);
        }
        if (!ControlAvailability.Known(command)) return ControlErrors.UnknownCommand(request.Command);
        if (ControlLoading) return ControlErrors.Loading();
        return command switch
        {
            "list" => ControlReply.Success(ControlList()),
            "status" => await ControlStatusAsync(request, cancellationToken),
            "report" => ControlReport(request),
            "install" => await ControlComponentAsync(request, install: true, cancellationToken),
            "uninstall" => await ControlComponentAsync(request, install: false, cancellationToken),
            "bulk-install" => await ControlBulkAsync(request, install: true, cancellationToken),
            "bulk-uninstall" => await ControlBulkAsync(request, install: false, cancellationToken),
            "launch" => await ControlLaunchAsync(request, cancellationToken),
            "check-updates" => await ControlCheckUpdatesAsync(cancellationToken),
            "update" => await ControlUpdateAsync(request, cancellationToken),
            "refresh" => string.IsNullOrWhiteSpace(request.Game) ? await ControlRefreshAsync(cancellationToken) : await ControlRefreshGameAsync(request, cancellationToken),
            "dlss-status" => await ControlDlssStatusAsync(request, cancellationToken),
            "dlss-swap" or "dlss-quick-apply" or "dlss-restore" => await ControlDlssChangeAsync(command, request, cancellationToken),
            "dlss-batch-deploy" => await ControlDlssBatchAsync(request, cancellationToken),
            "shaders-deploy" or "shaders-remove" => await ControlShadersGameAsync(command, request, cancellationToken),
            "display-mode-set" => await ControlDisplayModeSetAsync(request, cancellationToken),
            "display-mode-edit" => await ControlDisplayModeEditAsync(request),
            "display-mode-custom" => await ControlDisplayModeCustomAsync(request),
            "game-hide" or "game-unhide" or "game-pin" or "game-unpin" => ControlGameFlag(command, request),
            "game-launch-args" => ControlLaunchArgs(request),
            "game-add" => await ControlGameAddAsync(request, cancellationToken),
            "game-size" => await ControlGameSizeAsync(request, cancellationToken),
            "game-remove" => await ControlGameRemoveAsync(request, cancellationToken),
            "game-set-folder" or "game-reset-folder" => await ControlGameFolderAsync(command, request, cancellationToken),
            "cache-clear" => await ControlCacheClearAsync(request),
            "reshade-write-all" => await ControlReShadeWriteAllAsync(cancellationToken), // #349
            "gyro4all" => await ControlGyro4AllAsync(request, cancellationToken), // #365
            "game-mods-back" => await ControlModsBackAsync(request), // w15/library (#342)
            "game-uninstall" => await ControlGameUninstallAsync(request), // w15/library (#341)
            // w15/driver-displays (#371 #372 #373 #374)
            "monitors" => await ControlMonitorsAsync(request),
            "display-layout" => await ControlDisplayLayoutAsync(request),
            "driver-settings" => ControlDriverSettings(request),
            "driver-status" => ControlDriverStatus(),
            "driver-check" => await ControlDriverCheckAsync(),
            // w15/tune (#347 #348)
            "tune-list" => ControlTuneList(),
            "tune-options" => await ControlTuneOptionsAsync(cancellationToken),
            "tune-preset" => await ControlTunePresetAsync(request, cancellationToken),
            "tune" => await ControlTuneAsync(request, cancellationToken),
            "untune" => await ControlUntuneAsync(request, cancellationToken),
            "custom-dll-list" => await ControlCustomDllListAsync(request),
            "custom-dll-install" => await ControlCustomDllInstallAsync(request, cancellationToken),
            "custom-dll-uninstall" => await ControlCustomDllUninstallAsync(request, cancellationToken),
            _ => ControlErrors.UnknownCommand(request.Command),
        };
    }

    // ── Shared ───────────────────────────────────────────────────────────────

    /// <summary>Upstream's option flags: each takes true or false and nothing else (S7).</summary>
    internal static readonly IReadOnlySet<string> ControlBooleanOptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "all", "force", "reinstall", "clear", "restart", "full", "move-mods", "uninstall-components", "keep-folder", "ask-in-steam",
        "preset-shaders", "safe-mode", "dry-run", "reset", "delete", "use-defaults", "auto-create-profiles",
    };

    /// <summary>S7: a flag that isn't true or false is a usage error, before the request does anything.</summary>
    internal static ControlReply? ControlOptionProblem(ControlRequest request)
    {
        foreach (var (key, value) in request.Options ?? [])
            if (ControlBooleanOptions.Contains(key) && !(value?.Trim() is { } v && (v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("false", StringComparison.OrdinalIgnoreCase))))
                return ControlErrors.Usage($"'{key}' takes true or false, not '{value}'.");
        return null;
    }

    private static string? ControlOption(ControlRequest request, string key)
        => request.Options is { } options && options.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    private static bool ControlFlag(ControlRequest request, string key)
        => ControlOption(request, key) is { } value && value.Equals("true", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> ControlNames(DetectedGame game)
        => new[] { game.DisplayName(), game.Name }.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>The game a request names (exact name, case aside, and the store when given), or the error to send back.</summary>
    private ControlReply? FindControlGame(ControlRequest request, out DetectedGame game)
        => FindControlGame(request.Command, request.Game, request.Store, out game);

    private ControlReply? FindControlGame(string command, string? name, string? store, out DetectedGame game)
    {
        game = null!;
        if (string.IsNullOrWhiteSpace(name)) return ControlErrors.NeedsGame(command);
        var match = ControlGameMatch.Find(_library.AllGames, ControlNames, g => g.Source ?? "", name, store);
        if (match.Matches.Count == 0) return ControlErrors.NotFound(name, store, match.Suggestions);
        if (match.Matches.Count > 1) return ControlErrors.Ambiguous(name, match.Matches.Select(g => g.Source ?? ""));
        game = match.Matches[0];
        return null;
    }

    /// <summary>
    /// Runs a change behind the operation gate, like a button (a second change, or one while Update All or an install
    /// runs, gets busy). S2: the request's token (cancelled when RHI.Cli is turned off) cancels the operation, and a change
    /// that hasn't started never starts; one that has started writing finishes or rolls back (the journal). Play refuses
    /// the touched games meanwhile (S4). Afterwards their cached analyses are dropped and the panels follow.
    /// </summary>
    private async Task<ControlReply> ControlChangeAsync(string busyWith, IReadOnlyList<DetectedGame> touched, CancellationToken requestToken,
                                                        Func<CancellationToken, Task<ControlReply>> change)
    {
        if (requestToken.IsCancellationRequested) return ControlErrors.Stopped();
        using var op = _operations.TryBegin("control", cancellable: true, linkedToken: requestToken);
        if (op is null) return ControlErrors.Busy(_controlBusyWith ?? _operations.CurrentKind);
        _controlBusyWith = busyWith;
        var touchedKeys = touched.Select(LinuxGameLibraryStore.GameKey).Where(_controlBusyGames.Add).ToList();
        StatusText = "rhi-cli: " + busyWith;
        try
        {
            if (ControlChangeStartedForTesting is { } started) await started();
            if (op.Token.IsCancellationRequested) return requestToken.IsCancellationRequested ? ControlErrors.Stopped() : ControlErrors.Failed("Cancelled in RHI's window.");
            return await change(op.Token);
        }
        catch (Exception ex) when (op.WasCancelled(ex))
        {
            return requestToken.IsCancellationRequested ? ControlErrors.Stopped() : ControlErrors.Failed("Cancelled in RHI's window.");
        }
        finally
        {
            _controlBusyWith = null;
            foreach (var key in touchedKeys) _controlBusyGames.Remove(key);
            foreach (var game in touched) _session.Invalidate(game);
            if (SelectedGame is { } selected && touched.Any(g => ReferenceEquals(g, selected))) await ReprobeGameAsync(selected);
            UiExceptionGuard.Forget(RefreshLibraryFactsAsync(), "RefreshLibraryFactsAsync");
        }
    }

    private IReadOnlyList<string> ControlFiles(DetectedGame game, GameAnalysis? analysis)
        => analysis?.Files ?? _session.CachedFiles(game) ?? [];

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>RHI's message in English, whatever RHI's window shows (rhi-cli's output is English, as upstream's).</summary>
    private static string En(string? message) => UiLocalizationService.PresentFor("en-US", message);

    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(message))]
    private static string? EnOrNull(string? message) => message is null ? null : En(message);

    private static JsonArray JsonNames(IEnumerable<string> names) => new(names.Select(n => (JsonNode)n).ToArray());

    /// <summary>Selects <paramref name="game"/> (the Play and Edit game paths act on the selected game) and waits for its analysis.</summary>
    private async Task<bool> ControlSelectAsync(DetectedGame game)
    {
        SelectedGame = game;
        await Task.Yield();
        var waited = TimeSpan.Zero;
        while (IsSelectionProbeBusy && waited < TimeSpan.FromSeconds(30))
        {
            await Task.Delay(100);
            waited += TimeSpan.FromMilliseconds(100);
        }
        if (ControlGameSelectedForTesting is { } selected) await selected();
        return ReferenceEquals(SelectedGame, game);
    }

    // ── ping, describe, list, status, report ────────────────────────────────

    private JsonObject ControlPing()
    {
        var ping = new JsonObject
        {
            ["app"] = "RHI",
            ["version"] = RHI.Core.RhiProductInfo.Version,
            ["pid"] = Environment.ProcessId,
            ["loading"] = ControlLoading,
            ["games"] = _library.AllGames.Count,
        };
        if ((_controlBusyWith ?? _operations.CurrentKind) is { } busy) ping["busyWith"] = busy;
        return ping;
    }

    private static JsonObject ControlDescribe() => new()
    {
        ["targets"] = new JsonArray(ControlTargets.All.Select(t => (JsonNode)new JsonObject
        {
            ["name"] = t.Name,
            ["label"] = t.Label,
            ["kind"] = t.Kind switch
            {
                ControlTargets.Kind.Component => "component",
                ControlTargets.Kind.NeuralRendering => "neural-rendering",
                ControlTargets.Kind.NeuralSliders => "neural-sliders",
                _ => "extra",
            },
            ["aliases"] = new JsonArray(t.Aliases.Select(a => (JsonNode)a).ToArray()),
        }).ToArray()),
        // Upstream: the components status reports but requests can't change. RHI Linux's status lists only changeable ones.
        ["statusOnly"] = new JsonArray(),
        ["neuralRenderingMethods"] = new JsonArray(ControlTargets.NrMethods.Select(m => (JsonNode)new JsonObject
        {
            ["name"] = m.Name,
            ["label"] = m.Label,
            ["aliases"] = new JsonArray(new[] { ControlTargets.Normalize(m.Label), ControlTargets.Normalize(m.Key) }.Distinct().Select(a => (JsonNode)a).ToArray()),
        }).ToArray()),
        ["neuralRenderingOptions"] = "install neural-rendering takes the option method (default: the installed method, else gitc-uplift)",
        ["matching"] = "case, spaces, dashes, underscores and slashes are ignored",
        ["notAvailable"] = new JsonObject
        {
            ["targets"] = new JsonArray(ControlTargets.All.Where(t => t.NotAvailable is not null)
                .Select(t => (JsonNode)new JsonObject { ["name"] = t.Name, ["why"] = t.NotAvailable }).ToArray()),
            ["commands"] = new JsonArray(ControlAvailability.NotAvailableCommands.Select(c => (JsonNode)c).ToArray()),
        },
        ["platform"] = "linux",
    };

    private JsonObject ControlList()
    {
        var games = new JsonArray();
        foreach (var game in _library.AllGames.OrderBy(g => g.DisplayName(), StringComparer.OrdinalIgnoreCase))
        {
            var installed = _deploymentRecords.FindAll(game).Select(r => r.Component).Distinct()
                .Select(kind => ControlTargets.NrMethodFor(kind) is not null ? ControlTargets.NeuralRenderingId : ControlTargets.NameOf(kind))
                .Select(name => name == ControlTargets.NeuralRenderingId ? "neural-rendering" : name)
                .Distinct().Select(n => (JsonNode)n).ToArray();
            games.Add(new JsonObject
            {
                ["name"] = game.DisplayName(),
                ["store"] = game.Source,
                ["installPath"] = game.InstallPath,
                ["graphicsApi"] = game.EffectiveGraphicsApi.ToString(),
                ["engine"] = NullIfBlank(game.EngineHint),
                ["hidden"] = game.IsHidden,
                ["pinned"] = game.IsFavourite,
                ["nativeLinux"] = IsNativeLinux(game),
                ["updateAvailable"] = GameHasUpdate(game),
                ["installed"] = new JsonArray(installed),
            });
        }
        return new JsonObject { ["games"] = games };
    }

    private static bool IsNativeLinux(DetectedGame game) => string.Equals(game.Runner, "Native Linux", StringComparison.OrdinalIgnoreCase);

    private async Task<ControlReply> ControlStatusAsync(ControlRequest request, CancellationToken cancellationToken)
    {
        if (FindControlGame(request, out var game) is { } error) return error;
        var analysis = await _session.AnalyzeDetachedAsync(game, cancellationToken);
        return ControlReply.Success(await ControlStatusJsonAsync(game, analysis));
    }

    private async Task<JsonObject> ControlStatusJsonAsync(DetectedGame game, GameAnalysis analysis)
    {
        var folderFound = await Task.Run(() => !string.IsNullOrWhiteSpace(game.InstallPath) && Directory.Exists(game.InstallPath));
        var components = ControlTargets.All.Where(t => t.Kind == ControlTargets.Kind.Component && t.Managed is { } kind)
            .Select(t => (JsonNode)ControlComponentJson(game, analysis, t.Managed!.Value)).ToArray();
        var extras = ControlTargets.All.Where(t => t.Kind == ControlTargets.Kind.Extra && t.Managed is not null)
            .Select(t => (JsonNode)ControlExtraJson(game, analysis, t.Managed!.Value)).ToArray();
        var renodx = analysis.Components.FirstOrDefault(c => c.Kind == ManagedComponentKind.RenoDX);
        return new JsonObject
        {
            ["name"] = game.DisplayName(),
            ["store"] = game.Source,
            ["installPath"] = game.InstallPath,
            ["folderFound"] = folderFound,
            ["bitness"] = analysis.Facts.Architecture == PeArchitecture.X86 ? 32 : 64,
            ["graphicsApi"] = game.EffectiveGraphicsApi.ToString(),
            ["engine"] = NullIfBlank(game.EngineHint),
            ["running"] = Updates.UpdateAll.IsRunning(game),
            ["safeMode"] = false,
            ["hidden"] = game.IsHidden,
            ["nativeLinux"] = IsNativeLinux(game),
            ["renodxMod"] = renodx is null || renodx.Availability is ComponentAvailability.Unsupported or ComponentAvailability.Unknown ? "none" : "available",
            ["components"] = new JsonArray(components),
            ["extras"] = new JsonArray(extras),
            ["neuralRendering"] = ControlNrJson(game, analysis),
        };
    }

    /// <summary>A component's state in a game: its row in the analysis, or RHI's record for the rows the panel shows elsewhere.</summary>
    private (bool Installed, bool UpdateAvailable, string? Version, string? File, ManagedComponent? Row) ControlState(DetectedGame game, GameAnalysis analysis, ManagedComponentKind kind)
    {
        if (kind is ManagedComponentKind.UltimateAsiLoader or ManagedComponentKind.Hsf)
        {
            var record = _deploymentRecords.Find(game, kind);
            return (record is not null, false, null, record?.Files.Select(f => Path.GetFileName(f.Path)).FirstOrDefault(), null);
        }
        var row = analysis.Components.FirstOrDefault(c => c.Kind == kind);
        if (row is null) return (false, false, null, null, null);
        var installed = row.Availability is ComponentAvailability.Installed or ComponentAvailability.UpdateAvailable;
        return (installed, row.Availability == ComponentAvailability.UpdateAvailable, NullIfBlank(row.InstalledVersion),
                row.InstalledAddonFiles.FirstOrDefault() ?? row.DetectedAddonFiles.FirstOrDefault(), row);
    }

    private JsonObject ControlComponentJson(DetectedGame game, GameAnalysis analysis, ManagedComponentKind kind, bool? changed = null, string? note = null)
    {
        var (installed, update, version, file, _) = ControlState(game, analysis, kind);
        var result = new JsonObject { ["id"] = ControlTargets.NameOf(kind) };
        if (changed is not null) result["changed"] = changed;
        result["installed"] = installed;
        result["updateAvailable"] = update;
        result["version"] = version;
        result["file"] = file;
        if (!string.IsNullOrWhiteSpace(note)) result["note"] = note;
        return result;
    }

    private JsonObject ControlExtraJson(DetectedGame game, GameAnalysis analysis, ManagedComponentKind kind, bool? changed = null)
    {
        var (installed, _, _, _, row) = ControlState(game, analysis, kind);
        var result = new JsonObject { ["id"] = ControlTargets.NameOf(kind) };
        if (changed is not null) result["changed"] = changed;
        result["installed"] = installed;
        if (!installed && ControlBlocked(game, kind, row) is { } blocked) result["blocked"] = blocked;
        return result;
    }

    /// <summary>Why RHI won't install <paramref name="kind"/> into the game (its row's note), or null.</summary>
    private static string? ControlBlocked(DetectedGame game, ManagedComponentKind kind, ManagedComponent? row)
    {
        if (IsNativeLinux(game)) return "It runs natively on Linux: RHI installs Windows components only into Wine / Proton games.";
        if (kind is ManagedComponentKind.UltimateAsiLoader or ManagedComponentKind.Hsf) return null;
        if (row is null) return "RHI doesn't offer it for this game.";
        if (row.Availability == ComponentAvailability.Unsupported || !row.ActionAllowed)
            return NullIfBlank(EnOrNull(row.Note)) ?? "RHI doesn't offer it for this game.";
        return null;
    }

    private JsonObject ControlNrJson(DetectedGame game, GameAnalysis analysis, bool? changed = null)
    {
        // S31: what install and uninstall see (ControlInstalledNr), a DX11 Bridge installed on its own included
        var nr = ControlInstalledNr(game, analysis);
        var installed = nr?.Method;
        var rowKind = installed?.Managed ?? ManagedComponentKind.Dlss5Dx11Bridge;
        var row = nr is null ? null : analysis.Components.FirstOrDefault(c => c.Kind == rowKind);
        var nrDll = analysis.Dlss.DlssnrPaths.FirstOrDefault();
        var result = new JsonObject { ["id"] = "neural-rendering" };
        if (changed is not null) result["changed"] = changed;
        result["installed"] = nr is not null;
        result["method"] = nr?.Name;
        result["methodLabel"] = nr is null ? null : installed?.Label ?? RHI.Core.Services.ComponentProbe.Dlss5BridgeDisplayName;
        result["version"] = NullIfBlank(row?.InstalledVersion);
        result["nrDllVersion"] = nrDll is null ? null : NullIfBlank(PeVersionReader.Read(nrDll)?.FileVersion);
        // #369 (upstream 2.9.6.4): the section's method — the one picked or installed, else GITC Uplift, the default for every game.
        result["selectedMethod"] = (ControlTargets.NrMethodFor(_managedComponents.SelectedNeuralRenderingMethod(game)) ?? ControlTargets.NrMethods[0]).Name;
        result["autoMethod"] = ControlTargets.NrMethods[0].Name;
        result["methods"] = new JsonArray(ControlTargets.NrMethods.Select(m =>
        {
            var blocked = ControlBlocked(game, m.Managed, analysis.Components.FirstOrDefault(c => c.Kind == m.Managed));
            return (JsonNode)new JsonObject { ["name"] = m.Name, ["label"] = m.Label, ["available"] = blocked is null, ["blocked"] = blocked };
        }).ToArray());
        result["sliders"] = ControlSlidersJson(game);
        return result;
    }

    /// <summary>#369 (upstream ControlCommands.SlidersResult): whether Neural Sliders is in the game, else why it can't go there.</summary>
    private JsonObject ControlSlidersJson(DetectedGame game, bool? changed = null)
    {
        var result = new JsonObject { ["id"] = "neural-sliders" };
        if (changed is not null) result["changed"] = changed;
        var installed = _managedComponents.NeuralSlidersInstalled(game);
        result["installed"] = installed;
        if (!installed && ControlSlidersBlocked(game) is { } blocked) result["blocked"] = blocked;
        return result;
    }

    // Upstream's ControlCommands.SlidersBlocked wording.
    private string? ControlSlidersBlocked(DetectedGame game) => _managedComponents.NeuralSlidersRefusal(game) switch
    {
        null => null,
        LinuxManagedComponentService.NeuralSlidersNeeds64BitMessage => "Neural Sliders is 64-bit only and this is a 32-bit game.",
        LinuxManagedComponentService.NeuralSlidersNeedsMethodMessage => "Neural Sliders needs a Neural Rendering method in the game; install neural-rendering first.",
        var other => other,
    };

    /// <summary>
    /// #369 (upstream ChangeNeuralSlidersForControlAsync): install / uninstall neural-sliders, the section's toggle. Unchanged
    /// when it is already so; refused with the reason when it can't go into the game.
    /// </summary>
    private async Task<ControlReply> ControlNeuralSlidersAsync(DetectedGame game, bool install, CancellationToken cancellationToken,
        bool force = false)
    {
        // w15/reshade: an install asks the window's question first (VAC, manifest); --force answers it, else needs_confirmation.
        if (install && !_managedComponents.NeuralSlidersInstalled(game))
        {
            using var prompts = ControlPromptScope.Begin(force);
            if (!await ConfirmUserInstallAsync(game, ManagedComponentKind.NeuralSliders, LinuxManagedComponentService.NeuralSlidersDisplayName, installsTarget: true, null))
                return prompts.Asked.Count > 0
                    ? ControlErrors.NeedsConfirmation("install-warning", string.Join(" ", prompts.Asked.Select(En)))
                    : ControlErrors.Failed("The neural-sliders install was cancelled.");
        }
        return await ControlNeuralSlidersChangeAsync(game, install, cancellationToken);
    }

    private async Task<ControlReply> ControlNeuralSlidersChangeAsync(DetectedGame game, bool install, CancellationToken cancellationToken)
        => await ControlChangeAsync($"{(install ? "install" : "uninstall")} neural-sliders {game.DisplayName()}", [game], cancellationToken, async token =>
        {
            if (_managedComponents.NeuralSlidersInstalled(game) == install) return ControlReply.Success(ControlSlidersJson(game, changed: false));
            if (install && ControlSlidersBlocked(game) is { } blocked) return ControlErrors.Refused($"neural-sliders can't be installed here: {blocked}");
            if (Updates.UpdateAll.IsRunning(game)) return ControlErrors.GameRunning(game.DisplayName());
            var result = await _managedComponents.SetNeuralSlidersAsync(game, install, token);
            _session.Invalidate(game);
            if (!result.Success || _managedComponents.NeuralSlidersInstalled(game) != install)
                return ControlErrors.Failed(EnOrNull(result.Message) ?? (install ? "Neural Sliders wasn't installed." : "Neural Sliders is still installed."));
            return ControlReply.Success(ControlSlidersJson(game, changed: true));
        });

    /// <summary>Upstream returns its report as JSON; RHI Linux's report is the masked Markdown the window copies.</summary>
    private ControlReply ControlReport(ControlRequest request)
    {
        if (FindControlGame(request, out var game) is { } error) return error;
        return ControlReply.Success(new JsonObject
        {
            ["game"] = game.DisplayName(),
            ["store"] = game.Source,
            ["format"] = "markdown",
            ["report"] = Support.ReportFor(game, null),
        });
    }

    // ── install, uninstall, bulk ─────────────────────────────────────────────

    private async Task<ControlReply> ControlComponentAsync(ControlRequest request, bool install, CancellationToken cancellationToken)
    {
        var verb = install ? "install" : "uninstall";
        if (ControlTargets.Find(request.Component) is not { } target) return ControlErrors.BadComponent(verb, request.Component);
        if (target.NotAvailable is not null) return ControlErrors.TargetNotAvailable(target);
        if (FindControlGame(request, out var game) is { } error) return error;
        var force = ControlFlag(request, "force");
        if (target.Kind == ControlTargets.Kind.NeuralRendering) return await ControlNeuralRenderingAsync(request, game, install, force, cancellationToken);
        if (target.Kind == ControlTargets.Kind.NeuralSliders) return await ControlNeuralSlidersAsync(game, install, cancellationToken, force); // #369
        var kind = target.Managed!.Value;
        return await ControlChangeAsync($"{verb} {target.Name} {game.DisplayName()}", [game], cancellationToken, async token =>
        {
            var analysis = await _session.AnalyzeDetachedAsync(game, token);
            var (outcome, changed, warnings) = await ControlApplyAsync(game, analysis, kind, install, force, ControlFlag(request, "reinstall"), token);
            if (outcome is not null) return outcome;
            _session.Invalidate(game);
            var after = await _session.AnalyzeDetachedAsync(game, token);
            return ControlReply.Success(WithWarnings(target.Kind == ControlTargets.Kind.Component
                ? ControlComponentJson(game, after, kind, changed)
                : ControlExtraJson(game, after, kind, changed), warnings));
        });
    }

    /// <summary>
    /// w15/experimental round 3 (Sol S9): what a request accepted with <c>--force</c>, in English, for the success reply's
    /// <c>warnings</c> (a Linux addition): the manifest's warnings, the VAC and other notices, a component's own notes.
    /// </summary>
    internal static IReadOnlyList<string> ControlWarnings(ControlPromptScope scope) => scope.Asked.Select(En).ToArray();

    /// <summary>The reply with <c>warnings</c> added when the install accepted any.</summary>
    private static JsonObject WithWarnings(JsonObject reply, IReadOnlyList<string> warnings)
    {
        if (warnings.Count > 0) reply["warnings"] = new JsonArray(warnings.Select(w => (JsonNode)JsonValue.Create(w)!).ToArray());
        return reply;
    }

    /// <summary>What an install will do, worked out (and agreed to) before anything changes.</summary>
    private sealed record ControlInstallPlan(ManagedComponentKind Kind, bool Installed, bool Update, IReadOnlyList<string> Files, ControlUeInstallDialogModel? ControlUe,
        OptiScalerVariant Variant, IReadOnlyList<string>? Warnings = null);

    /// <summary>S18 (review r2): the OptiScaler version the row would install (its own resolution, the global default included).</summary>
    private OptiScalerVariant ControlOptiScalerVariant(DetectedGame game)
        => RuntimePanelViewModel.ResolveOptiScalerVariant(_managedComponents, _optiScalerVariantStore, _settings, game);

    /// <summary>
    /// The row's checks and questions for an install, nothing changed yet (T4: the questions are the row's own,
    /// ConfirmComponentInstallAsync). The error to reply; or no plan when it is installed and current (nothing to do).
    /// </summary>
    private async Task<(ControlReply? Error, ControlInstallPlan? Plan)> ControlPrepareInstallAsync(DetectedGame game, GameAnalysis analysis,
        ManagedComponentKind kind, bool force, bool reinstall)
    {
        var name = ControlTargets.NameOf(kind);
        var (installed, update, _, _, row) = ControlState(game, analysis, kind);
        if (Updates.UpdateAll.IsRunning(game)) return (ControlErrors.GameRunning(game.DisplayName()), null);
        if (!game.HasConfirmedPatchTarget || string.IsNullOrWhiteSpace(game.InstallPath) || !await Task.Run(() => Directory.Exists(game.InstallPath)))
            return (ControlErrors.FolderMissing(game.DisplayName(), game.InstallPath), null);
        if (ControlBlocked(game, kind, row) is { } blocked) return (ControlErrors.Refused($"{name} can't be installed here: {blocked}"), null);
        var files = ControlFiles(game, analysis);
        if (installed && !update && !reinstall) return (null, null);
        if (installed && update && !reinstall && kind is not (ManagedComponentKind.UltimateAsiLoader or ManagedComponentKind.Hsf))
            return (null, new ControlInstallPlan(kind, installed, Update: true, files, null, ControlOptiScalerVariant(game)));

        using var prompts = ControlPromptScope.Begin(force);
        var variant = ControlOptiScalerVariant(game);
        var (accepted, controlUe) = await ConfirmComponentInstallAsync(game, kind, row?.DisplayName ?? name, files, variant);
        if (!accepted)
            return (prompts.Asked.Count > 0
                ? ControlErrors.NeedsConfirmation("install-warning", string.Join(" ", prompts.Asked.Select(En)))
                : ControlErrors.Failed($"The {name} install was cancelled."), null);
        return (null, new ControlInstallPlan(kind, installed, Update: false, files, controlUe, variant, ControlWarnings(prompts)));
    }

    /// <summary>Runs an agreed install (the row's install step, ComponentActions); whether it ended installed.</summary>
    private async Task<(ControlReply? Error, bool Changed)> ControlRunInstallAsync(DetectedGame game, ControlInstallPlan plan, bool reinstall, CancellationToken token)
    {
        var name = ControlTargets.NameOf(plan.Kind);
        ComponentOperationResult result;
        if (plan.Update)
        {
            result = await _managedComponents.UpdateManagedAsync(game, plan.Kind, plan.Files, token);
            return result.Success ? (null, true) : (ControlErrors.Failed(EnOrNull(result.Message) ?? $"{name} wasn't updated."), false);
        }
        var files = plan.Files;
        if (plan.Installed && reinstall)
        {
            var removed = await RemoveComponentAsync(game, plan.Kind, token);
            if (!removed.Success) return (ControlErrors.Failed(EnOrNull(removed.Message) ?? $"{name} couldn't be removed for the reinstall."), false);
            files = await Task.Run(() => GameFileIndexer.Build(game.InstallPath, 8, token), token);
        }
        // The RenoDX DLSS5 consumer: Deep Fried Chicken needs a package the user picks in the window
        (result, _) = await InstallComponentWithFollowOnAsync(game, plan.Kind, files, plan.Variant, Dlss5FeederConsumer.RenoDxDlss5, null, plan.ControlUe, token);
        return result.Success ? (null, true) : (ControlErrors.Failed(EnOrNull(result.Message) ?? $"{name} wasn't installed."), false);
    }

    /// <summary>One install or removal, the way its row does it. The error to reply, or null with whether anything changed.</summary>
    private async Task<(ControlReply? Error, bool Changed, IReadOnlyList<string> Warnings)> ControlApplyAsync(DetectedGame game, GameAnalysis analysis,
        ManagedComponentKind kind, bool install, bool force, bool reinstall, CancellationToken token)
    {
        if (install)
        {
            // Review r4 (Linux deviation, UPSTREAM.md): an Extra RHI already installed in the game is left as it is
            // (changed: false), --reinstall and bulk-install included; `update` updates it. Upstream reinstalls it.
            if (ControlTargets.ByManaged(kind)?.Kind == ControlTargets.Kind.Extra && _deploymentRecords.Find(game, kind) is not null) return (null, false, []);
            var (error, plan) = await ControlPrepareInstallAsync(game, analysis, kind, force, reinstall);
            if (error is not null) return (error, false, []);
            if (plan is null) return (null, false, []); // installed and current
            var (runError, changed) = await ControlRunInstallAsync(game, plan, reinstall, token);
            return (runError, changed, plan.Warnings ?? []); // S9: what --force accepted, for the reply
        }
        var name = ControlTargets.NameOf(kind);
        if (!ControlState(game, analysis, kind).Installed) return (null, false, []);
        if (Updates.UpdateAll.IsRunning(game)) return (ControlErrors.GameRunning(game.DisplayName()), false, []);
        var result = await RemoveComponentAsync(game, kind, token);
        return result.Success ? (null, true, []) : (ControlErrors.Failed(EnOrNull(result.Message) ?? $"{name} is still installed."), false, []);
    }

    /// <summary>
    /// Neural Rendering, one method at a time. Review r4 (Linux deviation, UPSTREAM.md): while a method is installed, a
    /// request for another one changes nothing and says to uninstall it first; upstream switches by removing the installed
    /// method, which RHI Linux can't undo if the new one then fails. Installing the installed method again updates it or
    /// is unchanged; `uninstall neural-rendering` removes the method and what came with it (the DLSS5 Tool's DX11 Bridge).
    /// </summary>
    private async Task<ControlReply> ControlNeuralRenderingAsync(ControlRequest request, DetectedGame game, bool install, bool force, CancellationToken cancellationToken)
    {
        ControlTargets.NrMethod? wanted = null;
        var methodName = ControlOption(request, "method");
        if (methodName is not null && !methodName.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase)
            && (wanted = ControlTargets.FindNrMethod(methodName)) is null)
            return ControlErrors.NrBadMethod(methodName);
        if (methodName?.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase) == true) wanted = ControlTargets.NrMethods[0];
        // #369 (upstream InstallNrForControlAsync): --addon-version and --nr-dll-version pin the method's add-on and the NR DLL
        // for the game (the section's version boxes); "latest" clears a pin.
        var addonVersion = install ? ControlOption(request, "addon-version")?.Trim() : null;
        var nrDllVersion = install ? ControlOption(request, "nr-dll-version")?.Trim() : null;
        if (nrDllVersion is { Length: > 0 } && !nrDllVersion.Equals("latest", StringComparison.OrdinalIgnoreCase)
            && !_dlss.Versions(DlssComponentKind.NeuralRendering).Contains(nrDllVersion, StringComparer.OrdinalIgnoreCase))
            return ControlErrors.Usage($"Unknown NR DLL version '{nrDllVersion}'.",
                "Versions: latest, " + string.Join(", ", _dlss.Versions(DlssComponentKind.NeuralRendering)) + ".");
        if (addonVersion is { Length: > 0 } && !addonVersion.Equals("latest", StringComparison.OrdinalIgnoreCase)
            && !RHI.Platform.Linux.Paths.NeuralAddonVersionPreferenceStore.IsSafeTag(addonVersion))
            return ControlErrors.Usage($"'{addonVersion}' isn't a release tag.", "Pass a release tag of the method's add-on, or latest.");
        return await ControlChangeAsync($"{(install ? "install" : "uninstall")} neural-rendering {game.DisplayName()}", [game], cancellationToken, async token =>
        {
            var analysis = await _session.AnalyzeDetachedAsync(game, token);
            var installed = ControlInstalledNr(game, analysis);
            if (!install)
            {
                if (installed is null) return ControlReply.Success(ControlNrJson(game, analysis, changed: false));
                if (Updates.UpdateAll.IsRunning(game)) return ControlErrors.GameRunning(game.DisplayName());
                foreach (var kind in installed.Remove)
                {
                    if (kind != installed.Remove[0] && _deploymentRecords.Find(game, kind) is null) continue; // went with the one before
                    var removed = await RemoveComponentAsync(game, kind, token);
                    if (!removed.Success) return ControlErrors.Failed(EnOrNull(removed.Message) ?? $"{ControlTargets.NameOf(kind)} is still installed.");
                }
                _session.Invalidate(game);
                return ControlReply.Success(ControlNrJson(game, await _session.AnalyzeDetachedAsync(game, token), changed: true));
            }

            // #369: no --method installs the section's method (picked, else installed, else GITC Uplift); a DX11 Bridge is never installed.
            var method = wanted ?? installed?.Method ?? ControlTargets.NrMethodFor(_managedComponents.SelectedNeuralRenderingMethod(game)) ?? ControlTargets.NrMethods[0];
            if (installed is not null && installed.Method != method)
                return ControlErrors.Usage($"{game.DisplayName()} already has {installed.Name} installed; RHI Linux doesn't switch Neural Rendering methods from rhi-cli.",
                    $"Run `uninstall neural-rendering` for {game.DisplayName()} first, then install {method.Name}.");
            // r1 S2: the pins are saved for the step that uses them and put back, each on its own, when that step did not
            // land (refused, failed or cancelled), as the window's version boxes put theirs back; a retry then tries again.
            // r2 S3: the rollback state exists before any pin is written, and each write is recorded as it lands, so a
            // failed second write (a full disk) still puts the first one back.
            var pins = new ControlNrPins();
            try
            {
                ControlApplyNrPins(game, method.Managed, addonVersion, nrDllVersion, pins);
                if (installed is not null && pins.Changed)
                {
                    // The method is in the game already: the pins are applied to it in place, as the section's boxes do.
                    var swapped = await ControlSwapNrPinsAsync(game, method.Managed, pins, token);
                    if (swapped is not null) return swapped;
                    _session.Invalidate(game);
                    return ControlReply.Success(ControlNrJson(game, await _session.AnalyzeDetachedAsync(game, token), changed: true));
                }
                var (planError, plan) = await ControlPrepareInstallAsync(game, analysis, method.Managed, force, reinstall: false);
                if (planError is not null) return planError; // nothing changed yet
                if (plan is null) return ControlReply.Success(ControlNrJson(game, analysis, changed: false));
                var (installError, _) = await ControlRunInstallAsync(game, plan, reinstall: false, token);
                if (installError is not null) return installError;
                pins.AddonLanded = pins.DllLanded = true; // installed with both
                _session.Invalidate(game);
                return ControlReply.Success(ControlNrJson(game, await _session.AnalyzeDetachedAsync(game, token), changed: true));
            }
            finally { ControlRestoreNrPins(game, method.Managed, pins); }
        });
    }

    /// <summary>r2 S3 test seam: called before each pin is saved ("addon" / "dll"); it may throw like a full disk.</summary>
    internal Action<string>? ControlNrPinSaveFaultForTesting { get; set; }

    /// <summary>The pins a request saved (r1 S2): which changed, what each was before, and whether its step landed.</summary>
    private sealed class ControlNrPins
    {
        public bool Addon, Dll, AddonLanded, DllLanded;
        public string? AddonBefore, DllBefore;
        public bool Changed => Addon || Dll;
    }

    /// <summary>
    /// Saves the pins a request names (null: not named; "latest" clears) into <paramref name="pins"/>, recording each one (and
    /// what it was before) as soon as its write lands.
    /// </summary>
    private void ControlApplyNrPins(DetectedGame game, ManagedComponentKind method, string? addonVersion, string? nrDllVersion, ControlNrPins pins)
    {
        static string? Pin(string value) => value.Equals("latest", StringComparison.OrdinalIgnoreCase) ? null : value;
        var addonBefore = _managedComponents.GetNeuralAddonVersionPin(game, method);
        if (addonVersion is { Length: > 0 } && !string.Equals(addonBefore, Pin(addonVersion), StringComparison.Ordinal))
        {
            ControlNrPinSaveFaultForTesting?.Invoke("addon");
            _managedComponents.SetNeuralAddonVersionPin(game, method, Pin(addonVersion));
            (pins.Addon, pins.AddonBefore) = (true, addonBefore);
        }
        var dllBefore = _managedComponents.GetNeuralRenderingDllVersionPin(game);
        if (nrDllVersion is { Length: > 0 } && !string.Equals(dllBefore, Pin(nrDllVersion), StringComparison.OrdinalIgnoreCase))
        {
            var canonical = Pin(nrDllVersion) is null ? null
                : _dlss.Versions(DlssComponentKind.NeuralRendering).First(v => v.Equals(nrDllVersion, StringComparison.OrdinalIgnoreCase));
            ControlNrPinSaveFaultForTesting?.Invoke("dll");
            _managedComponents.SetNeuralRenderingDllVersionPin(game, canonical);
            (pins.Dll, pins.DllBefore) = (true, dllBefore);
        }
    }

    /// <summary>Puts back each saved pin whose step did not land.</summary>
    private void ControlRestoreNrPins(DetectedGame game, ManagedComponentKind method, ControlNrPins pins)
    {
        try
        {
            if (pins.Addon && !pins.AddonLanded) _managedComponents.SetNeuralAddonVersionPin(game, method, pins.AddonBefore);
            if (pins.Dll && !pins.DllLanded) _managedComponents.SetNeuralRenderingDllVersionPin(game, pins.DllBefore);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) // JsonStoreUnavailableException is an IOException
        {
            AppLog.Warn("control", "A Neural Rendering version pin could not be put back after its step did not land", ex);
        }
    }

    /// <summary>The installed method takes the changed pins in place (add-on, then NR DLL); the error to reply, or null.</summary>
    private async Task<ControlReply?> ControlSwapNrPinsAsync(DetectedGame game, ManagedComponentKind method, ControlNrPins pins, CancellationToken token)
    {
        if (pins.Addon)
        {
            var swapped = await _managedComponents.SwapNeuralAddonVersionAsync(game, method, token);
            if (!swapped.Success) return ControlErrors.Failed(EnOrNull(swapped.Message) ?? "The add-on version wasn't changed.");
            pins.AddonLanded = true;
        }
        if (pins.Dll)
        {
            var swapped = await _managedComponents.SwapNeuralRenderingDllAsync(game, token);
            if (!swapped.Success) return ControlErrors.Failed(EnOrNull(swapped.Message) ?? "The NR DLL version wasn't changed.");
            pins.DllLanded = true;
        }
        return null;
    }

    /// <summary>The Neural Rendering installed in a game: its rhi-cli name, its method (none for a Bridge-only install), and
    /// what its uninstall removes, in order.</summary>
    private sealed record ControlNrInstalled(string Name, ControlTargets.NrMethod? Method, IReadOnlyList<ManagedComponentKind> Remove);

    private ControlNrInstalled? ControlInstalledNr(DetectedGame game, GameAnalysis analysis)
    {
        bool Has(ManagedComponentKind kind) => _deploymentRecords.Find(game, kind) is not null || ControlState(game, analysis, kind).Installed;
        // Upstream's "DLSS5 Tool + DX11 Bridge" (the Bridge's removal takes its DLSS5 Tool), or a legacy Bridge alone
        if (Has(ManagedComponentKind.Dlss5Dx11Bridge))
            return Has(ManagedComponentKind.Dlss5Tool)
                ? new("dlss5-tool", ControlTargets.NrMethodFor(ManagedComponentKind.Dlss5Tool), [ManagedComponentKind.Dlss5Dx11Bridge, ManagedComponentKind.Dlss5Tool])
                : new("dlss5-dx11-bridge", null, [ManagedComponentKind.Dlss5Dx11Bridge]);
        return ControlTargets.NrMethods.FirstOrDefault(m => Has(m.Managed)) is { } method ? new(method.Name, method, [method.Managed]) : null;
    }

    /// <summary>
    /// The games a bulk request names: <c>all</c>, or <c>games</c> as "A;B" or a JSON array ("Game|Store" picks the store).
    /// S8: a name that matches no game (or several) is one failed entry, and the rest still run, as upstream.
    /// </summary>
    private ControlReply? ControlBulkGames(ControlRequest request, Func<DetectedGame, bool> forAll, out List<DetectedGame> games, out List<JsonObject> lookupFailures)
    {
        games = [];
        lookupFailures = [];
        if (ControlFlag(request, "all"))
        {
            games = UnattendedLibraryGames.Where(g => string.IsNullOrWhiteSpace(request.Store)
                                                     || string.Equals(g.Source, request.Store.Trim(), StringComparison.OrdinalIgnoreCase))
                                         .Where(forAll).OrderBy(g => g.DisplayName(), StringComparer.OrdinalIgnoreCase).ToList();
            return null;
        }
        if (ControlOption(request, "games") is not { } list) return ControlErrors.Usage($"'{request.Command}' needs either 'games' (list of game names) or 'all: true'.");
        IEnumerable<string> names;
        try
        {
            names = list.StartsWith('[') ? JsonSerializer.Deserialize<string[]>(list) ?? [] : list.Split(';');
        }
        catch (JsonException)
        {
            return ControlErrors.Usage("'games' isn't a list of game names.");
        }
        foreach (var entry in names.Select(n => n.Trim()).Where(n => n.Length > 0))
        {
            var bar = entry.LastIndexOf('|');
            var (name, store) = bar > 0 ? (entry[..bar].Trim(), entry[(bar + 1)..].Trim()) : (entry, request.Store);
            if (FindControlGame(request.Command, name, store, out var game) is { } error)
                lookupFailures.Add(new JsonObject
                {
                    ["game"] = name, ["store"] = store, ["status"] = "failed", ["code"] = error.Error!.Code, ["message"] = error.Error.Message,
                });
            else if (!games.Contains(game)) games.Add(game);
        }
        return games.Count == 0 && lookupFailures.Count == 0 ? ControlErrors.Usage("'games' names no game.") : null;
    }

    private async Task<ControlReply> ControlBulkAsync(ControlRequest request, bool install, CancellationToken cancellationToken)
    {
        if (ControlTargets.Find(request.Component) is not { } target) return ControlErrors.BadComponent(request.Command, request.Component);
        if (target.Kind is ControlTargets.Kind.NeuralRendering or ControlTargets.Kind.NeuralSliders) return ControlErrors.NrNotForBulk(request.Command);
        if (target.NotAvailable is not null) return ControlErrors.TargetNotAvailable(target);
        var kind = target.Managed!.Value;
        // Uninstall --all: the games RHI installed it in
        if (ControlBulkGames(request, g => install || _deploymentRecords.Find(g, kind) is not null, out var games, out var lookupFailures) is { } error) return error;
        var force = ControlFlag(request, "force");
        var reinstall = install && ControlFlag(request, "reinstall");
        int changed = 0, unchanged = 0, needsConfirmation = 0, skipped = 0, failed = lookupFailures.Count;
        var results = new JsonArray(lookupFailures.Select(f => (JsonNode)f).ToArray());
        JsonObject Reply() => new()
        {
            ["component"] = target.Name,
            ["action"] = install ? (reinstall ? "reinstall" : "install") : "uninstall",
            ["total"] = results.Count,
            ["changed"] = changed,
            ["unchanged"] = unchanged,
            ["needsConfirmation"] = needsConfirmation,
            ["skipped"] = skipped,
            ["failed"] = failed,
            ["results"] = results,
        };
        if (games.Count == 0) return ControlReply.Success(Reply());
        return await ControlChangeAsync($"{request.Command} {target.Name} ({games.Count} games)", games, cancellationToken, async token =>
        {
            foreach (var game in games)
            {
                token.ThrowIfCancellationRequested();
                var entry = new JsonObject { ["game"] = game.DisplayName(), ["store"] = game.Source };
                try
                {
                    var analysis = await _session.AnalyzeDetachedAsync(game, token);
                    var (outcome, didChange, warnings) = await ControlApplyAsync(game, analysis, kind, install, force, reinstall, token);
                    WithWarnings(entry, warnings); // S9
                    _session.Invalidate(game);
                    if (outcome?.Error is { } problem)
                    {
                        if (problem.Code == ControlErrorCodes.NeedsConfirmation)
                        {
                            entry["status"] = "needs_confirmation";
                            entry["reason"] = problem.Reason;
                            entry["message"] = problem.Message;
                            entry["hint"] = problem.Hint;
                            needsConfirmation++;
                        }
                        else if (problem.Code == ControlErrorCodes.Refused)
                        {
                            entry["status"] = "skipped";
                            entry["code"] = problem.Code;
                            entry["message"] = problem.Message;
                            skipped++;
                        }
                        else
                        {
                            entry["status"] = "failed";
                            entry["message"] = problem.Message;
                            failed++;
                        }
                    }
                    else if (didChange)
                    {
                        entry["status"] = "changed";
                        // S1 (review r2): upstream adds the version and file to a component install only; an uninstall's
                        // and an extra's changed entry is the game, its store and the status
                        if (install && target.Kind == ControlTargets.Kind.Component)
                        {
                            var after = await _session.AnalyzeDetachedAsync(game, token);
                            var (_, _, version, file, _) = ControlState(game, after, kind);
                            entry["version"] = version;
                            entry["file"] = file;
                        }
                        changed++;
                    }
                    else
                    {
                        entry["status"] = "unchanged";
                        unchanged++;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    AppLog.Warn("control", $"{(install ? "bulk-install" : "bulk-uninstall")} {game.DisplayName()} failed", ex);
                    entry["status"] = "failed";
                    entry["message"] = $"RHI couldn't finish this game ({ex.GetType().Name}); RHI's log has the details.";
                    failed++;
                }
                results.Add(entry);
            }
            return ControlReply.Success(Reply());
        });
    }

    // ── launch, updates, refresh ─────────────────────────────────────────────

    /// <summary>S4: the Play button's own path; the reply says what happened (started, refused, failed).</summary>
    /// <summary>S27 (review r4): rhi-cli's launches run one at a time, so two never prepare the display at once.</summary>
    private readonly SemaphoreSlim _controlLaunchGate = new(1, 1);

    private async Task<ControlReply> ControlLaunchAsync(ControlRequest request, CancellationToken cancellationToken)
    {
        if (FindControlGame(request, out var game) is { } error) return error;
        try { await _controlLaunchGate.WaitAsync(cancellationToken); }
        catch (OperationCanceledException) { return ControlErrors.Stopped(); }
        // S30: the game as the library has it now (it may have been removed or changed while this launch waited)
        try { return FindControlGame(request, out var live) is { } gone ? gone : await ControlLaunchOneAsync(live, ControlFlag(request, "safe-mode"), cancellationToken); }
        finally { _controlLaunchGate.Release(); }
    }

    private async Task<ControlReply> ControlLaunchOneAsync(DetectedGame game, bool safeMode, CancellationToken cancellationToken)
    {
        if (!await Task.Run(() => !string.IsNullOrWhiteSpace(game.InstallPath) && Directory.Exists(game.InstallPath)))
            return ControlErrors.FolderMissing(game.DisplayName(), game.InstallPath);
        if (Updates.UpdateAll.IsRunning(game))
            return ControlReply.Success(new JsonObject { ["game"] = game.DisplayName(), ["launched"] = false, ["alreadyRunning"] = true });
        if (ControlWritingTo(game)) return ControlErrors.Busy(_controlBusyWith);
        if (!await ControlSelectAsync(game)) return ControlErrors.Busy("the user picked another game meanwhile");
        if (cancellationToken.IsCancellationRequested) return ControlErrors.Stopped(); // S2 (review r2): stopped during the selection's wait
        if (!LaunchCommand.CanExecute(null))
            return ControlErrors.Refused($"{game.DisplayName()} can't be launched now.", NullIfBlank(EnOrNull(LaunchToolTip)));
        // w15/library (#342): launch --safe-mode runs the menus' safe mode launch (mods set aside, back when the game closes).
        var outcome = safeMode
            ? await PlaySelectedInSafeModeAsync(cancellationToken)
            : await PlaySelectedAsync(cancellationToken); // S2 (review r3): checked again right before the launcher
        if (outcome.Kind != PlayOutcomeKind.Launched && cancellationToken.IsCancellationRequested) return ControlErrors.Stopped();
        return outcome.Kind switch
        {
            PlayOutcomeKind.Launched => ControlReply.Success(new JsonObject
            {
                ["game"] = game.DisplayName(), ["store"] = game.Source, ["launched"] = true, ["safeMode"] = safeMode,
                ["setAside"] = safeMode ? SafeModeFor(game)?.Plan.Files.Count ?? 0 : 0,
            }),
            PlayOutcomeKind.Refused => ControlErrors.Refused(En(outcome.Line)),
            _ => ControlErrors.Failed(En(outcome.Line), "RHI's status line and the launch log say why."),
        };
    }

    /// <summary>Upstream's per-component flags, for the components RHI Linux updates.</summary>
    private static readonly (string Key, ManagedComponentKind Kind)[] ControlUpdateFlags =
    [
        ("renodx", ManagedComponentKind.RenoDX), ("reshade", ManagedComponentKind.ReShade), ("luma", ManagedComponentKind.LumaFramework),
        ("relimiter", ManagedComponentKind.ReLimiter), ("displayCommander", ManagedComponentKind.DisplayCommander),
        ("optiscaler", ManagedComponentKind.OptiScaler), ("dxvk", ManagedComponentKind.DxvkHdr),
    ];

    private async Task<ControlReply> ControlCheckUpdatesAsync(CancellationToken cancellationToken)
    {
        await Updates.RequestCheckPass();
        var outdated = new JsonArray();
        foreach (var game in UnattendedLibraryGames.Where(GameHasUpdate).OrderBy(g => g.DisplayName(), StringComparer.OrdinalIgnoreCase))
        {
            var entry = new JsonObject { ["name"] = game.DisplayName(), ["store"] = game.Source };
            var files = ControlFiles(game, null);
            foreach (var (key, kind) in ControlUpdateFlags)
            {
                var update = false;
                if (_deploymentRecords.Find(game, kind) is not null)
                {
                    try { update = (await _managedComponents.CheckManagedUpdateAsync(game, kind, files, cancellationToken)).UpdateAvailable; }
                    catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidOperationException) { }
                }
                entry[key] = update;
            }
            outdated.Add(entry);
        }
        return ControlReply.Success(new JsonObject { ["checked"] = true, ["updatesAvailable"] = outdated.Count, ["games"] = outdated });
    }

    private async Task<ControlReply> ControlUpdateAsync(ControlRequest request, CancellationToken cancellationToken)
    {
        List<DetectedGame> games;
        var all = ControlFlag(request, "all");
        if (all) games = UnattendedLibraryGames.ToList(); // hidden games left out, as Update All
        else if (FindControlGame(request, out var one) is { } error) return error;
        else games = [one];
        return await ControlChangeAsync(all ? "update --all" : $"update {games[0].DisplayName()}", games, cancellationToken, async token =>
        {
            var indexes = new Dictionary<DetectedGame, IReadOnlyList<string>>(ReferenceEqualityComparer.Instance);
            foreach (var game in games)
            {
                if (!game.HasConfirmedPatchTarget || !_updateAll.HasManagedTargets([game])) continue;
                indexes[game] = _session.CachedFiles(game) ?? (Directory.Exists(game.InstallPath)
                    ? await Task.Run(() => GameFileIndexer.Build(game.InstallPath, 8, token), token)
                    : []);
            }
            var result = await _updateAll.RunAsync(games, game => indexes.TryGetValue(game, out var files) ? files : [], LinuxUpdateRunMode.Manual, token);
            _session.InvalidateAll();
            if (all) Updates.UpdateAllFinished();
            var left = result.Items.Where(i => !i.Changed && !(i.Success && !i.Deferred && !i.Unchecked && i.HeldBy is null && !i.Excluded)).ToArray();
            string? StoreOf(string name) => games.FirstOrDefault(g => g.Name == name || g.DisplayName() == name)?.Source;
            return ControlReply.Success(new JsonObject
            {
                ["scope"] = all ? "all" : games[0].DisplayName(),
                ["gamesChecked"] = games.Count,
                ["remainingUpdates"] = left.Where(i => !i.Excluded).Select(i => i.GameName).Distinct().Count(),
                ["notUpdated"] = new JsonArray(left.Select(i => (JsonNode)new JsonObject
                {
                    ["game"] = i.GameName,
                    ["store"] = StoreOf(i.GameName),
                    ["component"] = ControlTargets.NameOf(i.Component),
                    ["reason"] = En(i.Message),
                }).ToArray()),
            });
        });
    }

    private async Task<ControlReply> ControlRefreshAsync(CancellationToken cancellationToken)
    {
        var before = _library.AllGames.Select(g => g.DisplayName()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // S2 (review r2): waits for the gate with the request's token, so a request stopped meanwhile never refreshes
        if (!await RefreshWhenIdleAsync(null, cancellationToken)) return ControlErrors.Failed("The refresh didn't run.", "RHI's status line says why.");
        var after = _library.AllGames.Select(g => g.DisplayName()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return ControlReply.Success(new JsonObject
        {
            ["refreshed"] = true,
            ["full"] = false,
            ["games"] = _library.AllGames.Count,
            ["added"] = JsonNames(after.Except(before, StringComparer.OrdinalIgnoreCase)),
            ["removed"] = JsonNames(before.Except(after, StringComparer.OrdinalIgnoreCase)),
        });
    }

    // ── game hide|unhide|pin|unpin, launch-args, add, size, remove, folder; cache clear ─────────────────

    private ControlReply ControlGameFlag(string command, ControlRequest request)
    {
        if (FindControlGame(request, out var game) is { } error) return error;
        if (LibraryWritesPaused()) return ControlErrors.Busy("a library repair");
        var pin = command is "game-pin" or "game-unpin";
        var (favourite, hidden) = command switch
        {
            "game-pin" => (true, game.IsHidden),
            "game-unpin" => (false, game.IsHidden),
            "game-hide" => (game.IsFavourite, true),
            _ => (game.IsFavourite, false),
        };
        var changed = favourite != game.IsFavourite || hidden != game.IsHidden;
        if (changed)
        {
            AdoptRestoredLibraryFile();
            var key = LinuxGameLibraryStore.GameKey(game);
            if (favourite) _libraryState.FavouriteGames.Add(key); else _libraryState.FavouriteGames.Remove(key);
            if (hidden) _libraryState.HiddenGames.Add(key); else _libraryState.HiddenGames.Remove(key);
            _library.SetLibraryFlags(game, favourite, hidden);
            if (TryPersist(() => _libraryStore.Save(_libraryState), "Ui.WhatGameLibrary") is { } refused)
                return ControlErrors.Failed("Changed for this session, but not saved: " + En(refused));
            ApplyFilter();
            NotifySelected();
            UiExceptionGuard.Forget(RefreshLibraryFactsAsync(), "RefreshLibraryFactsAsync");
        }
        return ControlReply.Success(pin
            ? new JsonObject { ["game"] = game.DisplayName(), ["pinned"] = favourite, ["changed"] = changed }
            : new JsonObject { ["game"] = game.DisplayName(), ["hidden"] = hidden, ["changed"] = changed });
    }

    private ControlReply ControlLaunchArgs(ControlRequest request)
    {
        if (FindControlGame(request, out var game) is { } error) return error;
        var clear = ControlFlag(request, "clear");
        var before = LaunchArguments.Saved(game);
        if (clear || request.Value is not null)
        {
            var text = clear ? null : request.Value;
            if (text is not null && (text.Length > 4096 || text.Any(char.IsControl)))
                return ControlErrors.Usage("Launch arguments are one line of at most 4096 characters.");
            if (LaunchArguments.Save(game, text) is { } refused) return ControlErrors.Failed(En(refused));
        }
        var current = LaunchArguments.Saved(game);
        return ControlReply.Success(new JsonObject
        {
            ["game"] = game.DisplayName(), ["launchArgs"] = NullIfBlank(current), ["changed"] = !string.Equals(before, current, StringComparison.Ordinal),
        });
    }

    private async Task<ControlReply> ControlGameAddAsync(ControlRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Game)) return ControlErrors.Usage("Missing game name.");
        if (string.IsNullOrWhiteSpace(request.Value) || !Path.IsPathRooted(request.Value))
            return ControlErrors.Usage("Missing game folder or executable path.", "Pass the full path of the game folder or its .exe.");
        var path = Path.GetFullPath(request.Value);
        var isExe = File.Exists(path);
        var folder = isExe ? Path.GetDirectoryName(path)! : path;
        if (_library.AllGames.FirstOrDefault(g => PathIdentity.Canonicalize(g.InstallPath) == PathIdentity.Canonicalize(folder)) is { } existing)
            return ControlReply.Success(new JsonObject
            {
                ["added"] = false, ["alreadyExists"] = true, ["game"] = existing.DisplayName(), ["store"] = existing.Source, ["installPath"] = existing.InstallPath,
            });
        var entry = new LinuxManualGameEntry { Name = request.Game.Trim(), InstallPath = folder, ExecutablePath = isExe ? path : null };
        if (cancellationToken.IsCancellationRequested) return ControlErrors.Stopped();
        var (added, message) = await ManualGames.TryAddManualGameAsync(entry);
        if (!added) return ControlErrors.Refused(En(message));
        var game = _library.AllGames.FirstOrDefault(g => g.IsManuallyAdded && PathIdentity.Canonicalize(g.InstallPath) == PathIdentity.Canonicalize(folder));
        var analysis = game is null ? null : await _session.AnalyzeDetachedAsync(game, cancellationToken);
        bool Offered(ManagedComponentKind kind) => analysis?.Components.FirstOrDefault(c => c.Kind == kind) is { } row
                                                   && row.Availability is not (ComponentAvailability.Unsupported or ComponentAvailability.Unknown);
        return ControlReply.Success(new JsonObject
        {
            ["added"] = game is not null,
            ["game"] = game?.DisplayName() ?? entry.Name,
            ["store"] = game?.Source ?? "Manual",
            ["installPath"] = game?.InstallPath ?? folder,
            ["engine"] = NullIfBlank(game?.EngineHint),
            ["graphicsApi"] = game?.EffectiveGraphicsApi.ToString(),
            ["is32Bit"] = game is not null && GameArchitecture.Of(game) == PeArchitecture.X86,
            ["hasRenoDxMod"] = Offered(ManagedComponentKind.RenoDX),
            ["hasLumaMod"] = Offered(ManagedComponentKind.LumaFramework),
        });
    }

    private async Task<ControlReply> ControlGameSizeAsync(ControlRequest request, CancellationToken cancellationToken)
    {
        if (FindControlGame(request, out var game) is { } error) return error;
        if (string.IsNullOrWhiteSpace(game.InstallPath) || !Directory.Exists(game.InstallPath))
            return ControlErrors.FolderMissing(game.DisplayName(), game.InstallPath);
        var bytes = await Task.Run(() =>
        {
            long total = 0;
            // #64: never into a symlinked folder (a prefix's z: -> /); a symlinked file isn't the game's own bytes either
            foreach (var path in SafeFileEnumeration.Files(game.InstallPath, ignoreInaccessible: true))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var file = new FileInfo(path);
                if (file.LinkTarget is null) total += file.Length;
            }
            return total;
        }, cancellationToken);
        return ControlReply.Success(new JsonObject
        {
            ["game"] = game.DisplayName(), ["store"] = game.Source, ["folder"] = game.InstallPath, ["bytes"] = bytes, ["size"] = ControlSize(bytes),
        });
    }

    /// <summary>A size as upstream writes it ("12.3 GB").</summary>
    internal static string ControlSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return unit == 0 ? $"{bytes} B" : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{value:0.#} {units[unit]}");
    }

    /// <summary>
    /// S4: the game is being written to by rhi-cli (a removal, a folder move): Play refuses it until the scope ends.
    /// Null when another rhi-cli write to it is running.
    /// </summary>
    internal IDisposable? ControlWriting(DetectedGame game)
    {
        var key = LinuxGameLibraryStore.GameKey(game);
        if (!_controlBusyGames.Add(key)) return null;
        return new ControlWriteScope(() => _controlBusyGames.Remove(key));
    }

    private sealed class ControlWriteScope(Action end) : IDisposable
    {
        private Action? _end = end;
        public void Dispose() => Interlocked.Exchange(ref _end, null)?.Invoke();
    }

    /// <summary>
    /// Remove from RHI (C3: the game's ⋯ menu's own steps; a manual game's Remove manual entry). Installed mods are only left
    /// behind with --force; --uninstall-components removes them first. S17: a running game is refused before anything; when
    /// a removal is refused or fails the game stays in RHI and the reply says what stayed, as upstream; only what the
    /// removal took out is listed (the game's own DLSS / Streamline DLLs swapped in place aren't components).
    /// </summary>
    private async Task<ControlReply> ControlGameRemoveAsync(ControlRequest request, CancellationToken cancellationToken)
    {
        if (FindControlGame(request, out var game) is { } error) return error;
        if (IsBusy) return ControlErrors.Busy(_controlBusyWith ?? _operations.CurrentKind);
        var removable = _managedComponents.RemovableComponents(game);
        var uninstall = ControlFlag(request, "uninstall-components");
        if (removable.Count > 0 && !uninstall && !ControlFlag(request, "force"))
            return ControlErrors.NeedsConfirmation("mods_left_behind",
                $"{game.DisplayName()} has RHI components installed ({string.Join(", ", removable.Select(k => ControlTargets.NameOf(k)))}): removing the game from RHI leaves them in its folder.",
                "Pass uninstall-components (--uninstall-components) to remove them first, or force (--force) to leave them.");
        if (uninstall && Updates.UpdateAll.IsRunning(game)) return ControlErrors.GameRunning(game.DisplayName()); // S17: first
        if (cancellationToken.IsCancellationRequested) return ControlErrors.Stopped();
        using var writing = ControlWriting(game);
        if (writing is null) return ControlErrors.Busy(_controlBusyWith);
        IReadOnlyList<ManagedComponentKind> uninstalled = [];
        if (uninstall && removable.Count == 0 && TunedStateFor(game) is not null)
        {
            using var op = _operations.TryBegin("tune", cancellable: false, linkedToken: cancellationToken);
            if (op is null) return ControlErrors.Busy(_operations.CurrentKind);
            await UntuneBeforeUninstallAsync(game, op.Token); // w15/tune r2 (Sol S15)
        }
        if (uninstall && removable.Count > 0)
        {
            RemoveAllComponentsResult result;
            using (var op = _operations.TryBegin("component", cancellable: false, linkedToken: cancellationToken))
            {
                if (op is null) return ControlErrors.Busy(_operations.CurrentKind);
                await UntuneBeforeUninstallAsync(game, op.Token); // w15/tune r2 (Sol S15): Tune's own undo first
                result = await _managedComponents.RemoveAllComponentsAsync(game, op.Token);
            }
            _session.Invalidate(game);
            uninstalled = result.Removed.Where(LinuxManagedComponentService.IsRemovableComponent).Distinct().ToArray();
            if (!result.Success)
                return ControlErrors.Failed(
                    $"{game.DisplayName()} stays in RHI: {string.Join("; ", result.Kept.Select(k => $"{ControlTargets.NameOf(k.Component)} couldn't be removed ({En(k.Reason)})"))}."
                    + (uninstalled.Count > 0 ? $" Removed: {string.Join(", ", uninstalled.Select(k => ControlTargets.NameOf(k)))}." : ""),
                    "Nothing else was changed; the game's page in RHI shows why.");
        }
        bool removed;
        string line;
        if (game.IsManuallyAdded)
        {
            removed = await ManualGames.RemoveManualGameCoreAsync(game);
            line = StatusText;
        }
        else
            (removed, _, line) = await RemoveGameFromRhiCoreAsync(game, uninstall: false); // its components went above
        if (!removed) return ControlErrors.Failed(En(line));
        return ControlReply.Success(new JsonObject
        {
            ["game"] = game.DisplayName(),
            ["store"] = game.Source,
            ["removed"] = true,
            ["uninstalled"] = JsonNames(uninstalled.Select(k => ControlTargets.NameOf(k))),
            ["leftInFolder"] = JsonNames(uninstall ? [] : removable.Select(k => ControlTargets.NameOf(k))),
            ["undo"] = game.IsManuallyAdded ? "Add the game again (game add)." : "Settings › Tools & Maintenance › Removed games.",
        });
    }

    /// <summary>
    /// C3: Edit game's folder change (set-folder) and Reset install folder (reset-folder, S16: only the folder), on the
    /// selected game as the dialog does. RHI's installed mods move with the game only with --move-mods (Edit game asks the
    /// same question); RHI Linux can't leave them behind, so --force alone doesn't change the folder of a game with RHI
    /// components. S4: Play refuses the game while it moves.
    /// </summary>
    private async Task<ControlReply> ControlGameFolderAsync(string command, ControlRequest request, CancellationToken cancellationToken)
    {
        if (FindControlGame(request, out var game) is { } error) return error;
        if (IsBusy) return ControlErrors.Busy(_controlBusyWith ?? _operations.CurrentKind);
        var moveMods = ControlFlag(request, "move-mods");
        var hasMods = _deploymentRecords.FindAll(game).Count > 0;
        var key = LinuxGameLibraryStore.GameKey(game);
        _libraryState.GameEdits.TryGetValue(key, out var currentEdit);
        string? exe = null, root = null;
        if (command == "game-set-folder")
        {
            if (string.IsNullOrWhiteSpace(request.Value) || !Path.IsPathRooted(request.Value))
                return ControlErrors.Usage("'game set-folder' needs the full path of the game folder or its .exe.");
            var path = Path.GetFullPath(request.Value);
            if (File.Exists(path) && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) (exe, root) = (path, Path.GetDirectoryName(path)!);
            else if (Directory.Exists(path))
            {
                root = path;
                // The same executable under the new folder (the game's own folder layout)
                var relative = game.ExecutablePath is { } oldExe && !string.IsNullOrWhiteSpace(game.InstallPath)
                    ? Path.GetRelativePath(game.InstallPath, oldExe) : null;
                exe = relative is not null && !relative.StartsWith("..", StringComparison.Ordinal) && File.Exists(Path.Combine(root, relative))
                    ? Path.Combine(root, relative)
                    : null;
                if (exe is null) return ControlErrors.Refused($"{path} has no {Path.GetFileName(game.ExecutablePath ?? "game executable")}.", "Pass the game's .exe in the new folder.");
            }
            else return ControlErrors.Usage($"{path} doesn't exist.");
        }
        else
        {
            // S16: a game with no folder of its own (and no installs left in one chosen before) is unchanged
            var ownFolder = currentEdit is not null && (!string.IsNullOrWhiteSpace(currentEdit.GameRootPath) || !string.IsNullOrWhiteSpace(currentEdit.BinaryDirectory)
                                                        || !string.IsNullOrWhiteSpace(currentEdit.PatchExecutablePath));
            if (!ownFolder && (!hasMods || _managedComponents.InstallFolderLeftBehind(game) is null))
                return ControlReply.Success(new JsonObject
                {
                    ["game"] = game.DisplayName(), ["store"] = game.Source, ["installPath"] = game.InstallPath, ["changed"] = false, ["modsMoved"] = false,
                });
        }
        if (hasMods && !moveMods)
            return ControlErrors.NeedsConfirmation("mods_left_behind",
                $"{game.DisplayName()} has RHI components installed: they have to move with the game.", "Pass move-mods (--move-mods) to move them.");
        if (cancellationToken.IsCancellationRequested) return ControlErrors.Stopped();
        if (!await ControlSelectAsync(game)) return ControlErrors.Busy("the user picked another game meanwhile");
        if (cancellationToken.IsCancellationRequested) return ControlErrors.Stopped(); // S2: again, after the selection's wait
        using var writing = ControlWriting(game);
        if (writing is null) return ControlErrors.Busy(_controlBusyWith);
        bool saved, changed, modsMoved;
        string message;
        using (ControlPromptScope.Begin(force: moveMods))
        {
            if (command == "game-reset-folder")
            {
                var outcome = await ManualGames.ResetSelectedGameFolderAsync();
                (saved, changed, modsMoved, message) = (outcome.Ok, outcome.Changed, outcome.ModsMoved, outcome.Message);
            }
            else
            {
                var provider = currentEdit?.LaunchProvider;
                (saved, message) = await ManualGames.SaveSelectedGameEditAsync(exe!, root!, Path.GetDirectoryName(exe!)!, provider, game.UserLaunchCommand);
                (changed, modsMoved) = (saved, saved && hasMods);
            }
        }
        if (!saved) return ControlErrors.Failed(En(message));
        var now = _library.AllGames.FirstOrDefault(g => LinuxGameLibraryStore.GameKey(g) == key) ?? game;
        var result = new JsonObject
        {
            ["game"] = now.DisplayName(),
            ["store"] = now.Source,
            ["installPath"] = now.InstallPath,
            ["changed"] = changed,
            ["modsMoved"] = modsMoved,
        };
        if (NullIfBlank(En(message)) is { } note) result["note"] = note;
        return ControlReply.Success(result);
    }

    /// <summary>C3: Settings › Folders and logs › Clear cache (upstream's staging cache: RHI's downloads).</summary>
    /// <summary>
    /// #349 (upstream 2.9.6.10 <c>reshade-write-all</c>): Settings' "Write these to all games" — the screenshot folder, keys,
    /// effect list style, built-in add-ons, menu position and startup banner into every game's ReShade.ini where RHI
    /// installed ReShade; hidden and running games are skipped, ReShadePreset.ini is never written. Reply: games written.
    /// </summary>
    private async Task<ControlReply> ControlReShadeWriteAllAsync(CancellationToken cancellationToken)
    {
        var service = IniPresets.Service; // the button's own service
        var games = UnattendedLibraryGames.ToList();
        return await ControlChangeAsync("reshade-write-all", games, cancellationToken, async token =>
        {
            var settings = _settingsStore.Load();
            var result = await DisplayModes.KeepingAsync(games, RHI.Platform.Linux.DisplayModes.DisplayModeItemKeys.GameFileItems,
                () => Task.Run(() => service.ApplyReShadeSettingsToAllAsync(games, settings, token)));
            return ControlReply.Success(new JsonObject { ["written"] = result.Updated });
        });
    }

    private async Task<ControlReply> ControlCacheClearAsync(ControlRequest request)
    {
        var what = ControlTargets.Normalize(request.Value ?? "");
        if (what is not ("staging" or "stagingfiles"))
            return ControlErrors.Usage(what.Length == 0 ? "Which cache?" : $"Unknown cache '{request.Value}'.", "Use staging (nvidia-shaders isn't available on Linux yet).");
        if (!ControlFlag(request, "force"))
            return ControlErrors.NeedsConfirmation("cache_clear",
                "This deletes the files RHI downloaded (components, DLSS, shader packs). Installed mods and games aren't touched; RHI downloads the rest again when it needs them.");
        if (IsBusy) return ControlErrors.Busy(_controlBusyWith ?? _operations.CurrentKind);
        var (files, bytes, line) = await Settings.PurgeLinuxCacheCoreAsync();
        if (files is null) return ControlErrors.Failed(En(line));
        return ControlReply.Success(new JsonObject
        {
            ["cache"] = "staging",
            ["filesDeleted"] = files,
            ["megabytesFreed"] = Math.Round(bytes / 1048576.0, 1),
            ["skippedInUse"] = 0,
        });
    }
}
