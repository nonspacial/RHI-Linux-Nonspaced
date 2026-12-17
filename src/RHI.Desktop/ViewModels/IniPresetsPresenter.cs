using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.ViewModels;

/// <summary>The three "Apply to all games" buttons (review finding 5).</summary>
public enum IniApplyAll { ReShadeSettings, ReLimiterSettings, PeakNits }

/// <summary>
/// w5/ini-presets: the INI side of the shell (#181): "Deploy … .ini" in the ReShade / ReLimiter / Display Commander ⚙,
/// the INI templates folder, the mass deploy and "Apply to all games" rows in Settings. Every action holds the busy gate
/// (a batch is cancellable between games) and reports one line on the status bar; the logic lives in
/// <see cref="UserIniService"/>.
/// </summary>
public sealed class IniPresetsPresenter(MainWindowViewModel vm, LinuxManagedComponentService managed, LinuxDeploymentRecordStore records, string configRoot)
{
    /// <summary>The INIs folder (shared with the OptiScaler templates).</summary>
    public string TemplatesFolder => Path.Combine(configRoot, "inis");

    // The app's journaled service (AppComposition); tests and older wiring get an unjournaled one over the same folder.
    internal UserIniService Service => managed.UserIni ?? new(new UserIniTemplates(TemplatesFolder), records, managed.IniWriteRefusal);

    /// <summary>
    /// The components whose row gets the INI ⚙ while RHI manages them: a copy the user installed (shown as installed,
    /// not managed) is theirs, and the ⚙ is hidden there (review finding 1).
    /// </summary>
    public static bool HasIniSettings(ManagedComponent component)
        => component.Availability is ComponentAvailability.Installed or ComponentAvailability.UpdateAvailable
           && component.ManagedByRhi
           // #189: Luma's ⚙ (HDR on first boot, TAA) is upstream's Unreal Engine card; #297 (upstream 2.9.0): on any other
           // game it says there is nothing to set, instead of having no ⚙.
           && component.Kind is ManagedComponentKind.ReShade or ManagedComponentKind.ReLimiter or ManagedComponentKind.DisplayCommander
               or ManagedComponentKind.LumaFramework;

    /// <summary>
    /// #331: the row's ⚙ — the INI ⚙ above, and ReShade's ⚙ before ReShade is installed too: it holds the game's ReShade
    /// channel, DLL name and shader packs (upstream 2.9.6 ReShade ⚙ › Setup / Shaders and addons; Game Overrides' ReShade card
    /// before), chosen before the install. A copy the user installed still gets none (review finding 1).
    /// </summary>
    public static bool HasCog(ManagedComponent component)
        => HasIniSettings(component) || component is { Kind: ManagedComponentKind.ReShade, Availability: ComponentAvailability.Available or ComponentAvailability.Unknown };

    /// <summary>
    /// w14/ui-settings (#297, upstream 2.9.0 "New buttons to open relimiter.ini, DisplayCommander.ini and OptiScaler.ini"):
    /// the files the component's ⚙ opens, as upstream — ReShade.ini and ReShade.log; relimiter.ini and ReLimiter's log;
    /// DisplayCommander.ini. A file that does not exist yet keeps its expected path (its button is disabled); a log with no
    /// file yet has none.
    /// </summary>
    public IReadOnlyList<CogFile> OpenFiles(ManagedComponentKind kind)
    {
        if (vm.SelectedGame is not { BinaryDirectory: { } bin } game || string.IsNullOrWhiteSpace(bin)) return [];
        string Open(string name) => UiLocalizationService.Format("Fg.OpenFile", name);
        switch (kind)
        {
            case ManagedComponentKind.ReShade:
                return [new(Open("ReShade.ini"), Existing(bin, "ReShade.ini")), new(Open("ReShade.log"), Existing(bin, "ReShade.log"))];
            case ManagedComponentKind.ReLimiter:
                var addons = RenoDxDeploymentService.ResolveAddonDeployPath(bin, game.PrefixPath);
                return [new(Open("relimiter.ini"), UserIniService.AddonIniPath(game, kind)), new(UiLocalizationService.Text("Cog.OpenReLimiterLog"), ReLimiterLog(addons))];
            case ManagedComponentKind.DisplayCommander:
                return [new(Open("DisplayCommander.ini"), UserIniService.AddonIniPath(game, kind))];
            default:
                return [];
        }

        static string Existing(string directory, string name)
        {
            try
            {
                if (Directory.Exists(directory)
                    && Directory.EnumerateFiles(directory).FirstOrDefault(f => string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase)) is { } found)
                    return found;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return Path.Combine(directory, name);
        }

        // Upstream: the first relimiter_*.log in the game folder; here the newest, beside the add-on.
        static string? ReLimiterLog(string directory)
        {
            try
            {
                return Directory.Exists(directory)
                    ? new DirectoryInfo(directory).EnumerateFiles("relimiter_*.log").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName
                    : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
    }

    /// <summary>The file "Deploy" writes for a component.</summary>
    public static string IniFileName(ManagedComponentKind kind)
        => kind == ManagedComponentKind.ReShade ? "ReShade.ini" : UserIniService.AddonIniName(kind) ?? "";

    /// <summary>Seeds every missing template; the localised error line, or null when the folder is ready.</summary>
    public string? PrepareTemplatesFolder()
    {
        try
        {
            new UserIniTemplates(TemplatesFolder).SeedAll();
            new OptiScalerIniTemplates(TemplatesFolder, () => new(OptiScalerGpuType.Nvidia, true)).SeedAll();
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return UiLocalizationService.Present(ex.Message);
        }
    }

    /// <summary>
    /// #295 (upstream 2.8.9 "Fixed an invalid ReLimiter custom FPS being ignored without a message"): the custom box's
    /// value when it is a whole number from 20 to 1000, else <paramref name="saved"/> with the line that says why.
    /// </summary>
    public static int CustomTargetFps(decimal? typed, int saved, out string? problem)
    {
        problem = null;
        if (typed is { } value && value == decimal.Truncate(value)
            && value is >= ReLimiterIniEditor.MinTargetFps and <= ReLimiterIniEditor.MaxTargetFps)
            return (int)value;
        problem = UiLocalizationService.Format("Ini.ReLimiterCustomFpsInvalid", ReLimiterIniEditor.MinTargetFps, ReLimiterIniEditor.MaxTargetFps);
        return saved;
    }

    /// <summary>The saved settings (a copy).</summary>
    public LinuxAppSettings SavedSettings() => vm.Settings.GetLinuxSettingsSnapshot().Settings;

    /// <summary>Saves settings through the Settings view model (the one save path); returns its status line.</summary>
    public string Save(LinuxAppSettings settings) => vm.Settings.SaveLinuxSettings(settings);

    /// <summary>How many library games a mass deploy of <paramref name="kind"/>'s INI would write (RHI manages the component).</summary>
    public int DeployCandidates(ManagedComponentKind kind) => Service.DeployTargets(vm.UnattendedLibraryGames.ToList(), kind).Count;

    /// <summary>
    /// How many of those hold a relimiter.ini / DisplayCommander.ini that changed since RHI wrote it (the mass deploy's
    /// question names them: each is kept as a backup beside it; review finding 2).
    /// </summary>
    public int DeployChangedCount(ManagedComponentKind kind) => Service.ChangedAddonInis(vm.UnattendedLibraryGames.ToList(), kind);

    /// <summary>The mass deploy's question: games it writes, and how many of them hold an add-on INI that changed since RHI wrote it.</summary>
    /// <param name="Error">Set (and on the status bar) when a game's file could not be read; nothing is asked then.</param>
    public sealed record DeployQuestion(int Count, int Changed, string? Error);

    /// <summary>
    /// <see cref="DeployCandidates"/> and <see cref="DeployChangedCount"/> for the mass deploy's question, read and hashed
    /// off the UI thread (every managed game's add-on INI is read). An IO error becomes a status line, never an
    /// unhandled exception (ini-presets re-review nit 2).
    /// </summary>
    public async Task<DeployQuestion> DeployQuestionAsync(ManagedComponentKind kind)
    {
        var games = vm.UnattendedLibraryGames.ToList();
        var service = Service;
        try
        {
            return await Task.Run(() =>
            {
                var targets = service.DeployTargets(games, kind);
                return new DeployQuestion(targets.Count, targets.Count == 0 ? 0 : service.ChangedAddonInis(targets, kind), null);
            }).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DeployQuestion(0, 0, Report(UiLocalizationService.Format("Ini.DeployFailed", IniFileName(kind), UiLocalizationService.Present(ex.Message))));
        }
    }

    /// <summary>
    /// Whether "Deploy X.ini" for the selected game must ask first: the game's relimiter.ini / DisplayCommander.ini changed
    /// since RHI wrote it, or RHI never wrote it (review finding 2). ReShade.ini keeps its other lines and never asks.
    /// </summary>
    public bool DeployNeedsConfirmation(ManagedComponentKind kind)
    {
        if (vm.SelectedGame is not { } game || UserIniService.AddonIniName(kind) is null) return false;
        try { return Service.InspectAddonIni(game, kind) == UserIniService.AddonIniState.Changed; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>
    /// "Deploy X.ini" for the selected game. <paramref name="replaceChanged"/>: the user confirmed replacing an add-on INI
    /// that changed since RHI wrote it (a backup is kept beside it); without it such a file is left as it is.
    /// </summary>
    public async Task<string> DeployForSelectedAsync(ManagedComponentKind kind, bool replaceChanged = false)
    {
        if (vm.SelectedGame is not { } game) return Report(UiLocalizationService.Text("Vm.SelectGameFirst"));
        using var op = vm.Operations.TryBegin("ini-deploy", cancellable: false);
        if (op is null) return Report(UiLocalizationService.Text("Vm.AnotherRHIOperationAlreadyRunning"));
        var settings = vm.Settings.GetLinuxSettingsSnapshot().Settings;
        var service = Service;
        try
        {
            var result = await Task.Run(() => kind == ManagedComponentKind.ReShade
                ? service.DeployReShadeIniAsync(game, settings, op.Token)
                : service.DeployAddonIniAsync(game, kind, replaceChanged, op.Token));
            return Report(UiLocalizationService.Present(result.Message));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Report(UiLocalizationService.Format("Ini.DeployFailed", IniFileName(kind), UiLocalizationService.Present(ex.Message)));
        }
    }

    // ── #349 (upstream 2.9.6.10): ReShade ⚙ › Files › Select ReShade.ini ─────────────────────────────────────────

    /// <summary>The user's ReShade.ini folder (<c>inis/reshade-inis</c> in RHI's data folder).</summary>
    public string ReShadeIniFolder => UserIniService.ReShadeIniLibraryFolder;

    /// <summary>The files there now, by name.</summary>
    public IReadOnlyList<string> ReShadeIniFiles() => UserIniService.ReShadeIniLibraryFiles(ReShadeIniFolder);

    /// <summary>Creates the folder (Files › Open the folder); returns why not, or null.</summary>
    public string? PrepareReShadeIniFolder()
    {
        try
        {
            Directory.CreateDirectory(ReShadeIniFolder);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("reshade-inis", "Could not create the ReShade.ini folder", ex);
            return UiLocalizationService.Present(ex.Message);
        }
    }

    /// <summary>
    /// Puts <paramref name="fileName"/> in the selected game as its ReShade.ini (the old one kept as ReShade.ini.rhi-backup);
    /// a game in a display mode keeps that mode's values, as upstream. Returns the status line.
    /// </summary>
    public async Task<string> SelectReShadeIniAsync(string fileName)
    {
        if (vm.SelectedGame is not { } game) return Report(UiLocalizationService.Text("Vm.SelectGameFirst"));
        using var op = vm.Operations.TryBegin("reshade-ini-select", cancellable: false);
        if (op is null) return Report(UiLocalizationService.Text("Vm.AnotherRHIOperationAlreadyRunning"));
        var service = Service;
        try
        {
            var result = await vm.DisplayModes.KeepingAsync([game], RHI.Platform.Linux.DisplayModes.DisplayModeItemKeys.ReShadeIniItems,
                () => Task.Run(() => service.SelectReShadeIniAsync(game, fileName, ReShadeIniFolder, op.Token)));
            return Report(UiLocalizationService.Present(result.Message));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Warn("reshade-inis", $"{game.Name}: Select ReShade.ini failed", ex);
            return Report(UiLocalizationService.Format("Ini.SelectReShadeIniFailed", UiLocalizationService.Present(ex.Message)));
        }
    }

    /// <summary>The backup a Deploy kept of the selected game's add-on INI (still there, unchanged), or null.</summary>
    public string? AddonIniBackup(ManagedComponentKind kind)
    {
        if (vm.SelectedGame is not { } game || UserIniService.AddonIniName(kind) is null) return null;
        try { return Service.AddonIniBackup(game, kind); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Puts the backup a Deploy kept back in place of the selected game's add-on INI.</summary>
    public async Task<string> RestoreAddonIniAsync(ManagedComponentKind kind)
    {
        if (vm.SelectedGame is not { } game) return Report(UiLocalizationService.Text("Vm.SelectGameFirst"));
        using var op = vm.Operations.TryBegin("ini-restore", cancellable: false);
        if (op is null) return Report(UiLocalizationService.Text("Vm.AnotherRHIOperationAlreadyRunning"));
        var service = Service;
        try
        {
            var result = await Task.Run(() => service.RestoreAddonIniAsync(game, kind, op.Token));
            return Report(UiLocalizationService.Present(result.Message));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Report(UiLocalizationService.Format("Ini.RestoreFailed", IniFileName(kind), UiLocalizationService.Present(ex.Message)));
        }
    }

    /// <summary>
    /// Mass INI deploy of <paramref name="kind"/>'s INI to every game where RHI manages it. <paramref name="replaceChanged"/>:
    /// the inline question (which named the changed files) was confirmed; each such file is kept as a backup.
    /// </summary>
    public Task<string> DeployToAllAsync(ManagedComponentKind kind, LinuxAppSettings settings, bool replaceChanged = false)
        => RunBatchAsync("ini-deploy-all", IniFileName(kind),
            (service, games, token) => service.DeployToAllAsync(games, kind, settings, replaceChanged, token));

    /// <summary>"Apply to all games": screenshot folder, hotkeys, effect list style into every ReShade.ini.</summary>
    public Task<string> ApplyReShadeSettingsToAllAsync(LinuxAppSettings settings)
        => RunBatchAsync("reshade-settings-all", UiLocalizationService.Text("Ini.ReShadeSettingsWhat"),
            (service, games, token) => service.ApplyReShadeSettingsToAllAsync(games, settings, token));

    /// <summary>
    /// ReLimiter "Apply to all games" (#188): the four globals into every relimiter.ini, then into the user's template so
    /// later installs inherit them (a template that cannot be written is said on the same line).
    /// </summary>
    public async Task<string> ApplyReLimiterSettingsToAllAsync(LinuxAppSettings settings)
    {
        var globals = ReLimiterGlobals.From(settings);
        var (line, ran) = await RunBatchCoreAsync("relimiter-settings-all", UiLocalizationService.Text("Ini.ReLimiterSettingsWhat"),
            (service, games, token) => service.ApplyReLimiterSettingsToAllAsync(games, globals, token));
        if (!ran) return line;
        try
        {
            Service.ApplyReLimiterSettingsToTemplate(globals);
            return line;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Report(line + " " + UiLocalizationService.Format("Ini.TemplateNotUpdated", UiLocalizationService.Present(ex.Message)));
        }
    }

    /// <summary>
    /// #359 (upstream <c>UlSaveTemplate_Click</c>): Save to global relimiter.ini — the settings go into RHI's global
    /// relimiter.ini only (the file new ReLimiter installs are set up from); games' relimiter.ini files stay as they are.
    /// </summary>
    public string SaveReLimiterToTemplate(LinuxAppSettings settings)
    {
        try
        {
            Service.ApplyReLimiterSettingsToTemplate(ReLimiterGlobals.From(settings));
            return Report(UiLocalizationService.Format("Rl.SavedGlobal", DateTime.Now));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            RHI.Core.Services.AppLog.Warn("relimiter", "the global relimiter.ini could not be saved", ex);
            return Report(UiLocalizationService.Format("Rl.SaveGlobalFailed", UiLocalizationService.Present(ex.Message)));
        }
    }

    /// <summary>
    /// #359 (upstream <c>SyncUlSettingsFromTemplate</c>): before the ReLimiter rows are filled, every value the global
    /// relimiter.ini holds is copied into <paramref name="settings"/> (and saved), so the rows show what that file holds.
    /// </summary>
    public LinuxAppSettings SyncReLimiterFromTemplate(LinuxAppSettings settings)
    {
        Service.SyncReLimiterSettingsFromTemplate(settings, out var changed);
        if (changed) Save(settings);
        return settings;
    }

    private async Task<string> RunBatchAsync(string kind, string what,
        Func<UserIniService, IReadOnlyList<DetectedGame>, CancellationToken, Task<IniBatchResult>> run)
        => (await RunBatchCoreAsync(kind, what, run)).Line;

    // Ran = the batch went through (not refused by the busy gate, not cancelled).
    private async Task<(string Line, bool Ran)> RunBatchCoreAsync(string kind, string what,
        Func<UserIniService, IReadOnlyList<DetectedGame>, CancellationToken, Task<IniBatchResult>> run)
    {
        using var op = vm.Operations.TryBegin(kind);
        if (op is null) return (Report(UiLocalizationService.Text("Vm.AnotherRHIOperationAlreadyRunning")), false);
        try
        {
            var games = vm.UnattendedLibraryGames.ToList();
            // w14/display-modes hook (#311, upstream): a game in a display mode keeps its mode values through "write to all games".
            var result = await vm.DisplayModes.KeepingAsync(games, RHI.Platform.Linux.DisplayModes.DisplayModeItemKeys.GameFileItems, () => run(Service, games, op.Token));
            return (Report(BatchSummary(what, result)), true);
        }
        catch (OperationCanceledException)
        {
            return (Report(MainWindowViewModel.OperationCancelledText()), false);
        }
    }

    // ---- #180 ReShade presets -----------------------------------------------------------------------

    /// <summary>The user's presets folder (upstream: <c>inis/reshade-presets</c>).</summary>
    public string PresetsFolder => ReShadePresetService.PresetsFolder(TemplatesFolder);

    internal ReShadePresetService Presets => managed.ReShadePresets ?? new ReShadePresetService(records, null, managed.IniWriteRefusal);

    /// <summary>The presets in the folder (full paths, by name).</summary>
    public IReadOnlyList<string> AvailablePresets() => ReShadePresetService.ListPresets(PresetsFolder);

    /// <summary>The presets RHI installed in the selected game.</summary>
    public IReadOnlyList<InstalledReShadePreset> InstalledPresets()
        => vm.SelectedGame is { } game ? Presets.Installed(game) : [];

    /// <summary>Creates the presets folder; the localised error line, or null when it is ready.</summary>
    public string? PreparePresetsFolder()
    {
        try
        {
            Directory.CreateDirectory(PresetsFolder);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return UiLocalizationService.Present(ex.Message);
        }
    }

    /// <summary>
    /// A dropped preset (#180; upstream <c>DragDropHandler.Preset</c>): checked first, then <paramref name="ask"/> offers the
    /// games whose ReShade RHI manages. Only a confirmed choice keeps it in the presets folder (never over another preset
    /// there: <see cref="ReShadePresetService.StorePreset"/>) and installs it; Cancel (null) stores nothing (review
    /// finding 3). With no such game the drop is only kept in the folder. Returns the status line, or null after Cancel.
    /// </summary>
    public async Task<string?> OfferDroppedPresetAsync(string source,
        Func<IReadOnlyList<DetectedGame>, string, Task<(DetectedGame Game, bool WithShaderPacks)?>> ask)
    {
        try { ReShadePresetService.ReadPreset(source); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return Report(UiLocalizationService.Present(ex.Message));
        }
        var targets = PresetTargets();
        if (targets.Count == 0)
        {
            var (kept, notKept) = StorePreset(source);
            return kept is null ? notKept : Report(UiLocalizationService.Format("Ini.PresetStoredNoGames", Path.GetFileName(kept)));
        }
        if (await ask(targets, Path.GetFileName(source)) is not { } chosen) return null;
        var (stored, refusal) = StorePreset(source);
        if (stored is null) return refusal;
        var line = await InstallPresetAsync(stored, chosen.WithShaderPacks, chosen.Game);
        return Path.GetFileName(stored).Equals(Path.GetFileName(source), StringComparison.OrdinalIgnoreCase)
            ? line
            : Report(UiLocalizationService.Format("Ini.PresetStoredAs", Path.GetFileName(source), Path.GetFileName(stored)) + " " + line);
    }

    /// <summary>A dropped preset is checked and kept in the presets folder; returns its new path, or the refusal line.</summary>
    public (string? Path, string? Refusal) StorePreset(string source)
    {
        try { return (ReShadePresetService.StorePreset(source, PresetsFolder), null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return (null, Report(UiLocalizationService.Present(ex.Message)));
        }
    }

    /// <summary>Whether presets apply to the selected game (RHI manages its ReShade); the ⚙ hides them otherwise.</summary>
    public bool PresetsApply() => vm.SelectedGame is { } game && records.Find(game, ManagedComponentKind.ReShade) is not null;

    /// <summary>Library games a preset can go into (RHI manages their ReShade).</summary>
    public IReadOnlyList<DetectedGame> PresetTargets()
        => vm.AllLibraryGames.Where(game => records.Find(game, ManagedComponentKind.ReShade) is not null)
            .OrderBy(game => game.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Installs a preset into <paramref name="game"/> (the selected game when null) and, when asked, ticks the shader
    /// packs its effects need and applies them through the Shaders/Add-ons path (keeping the game's add-on selection).
    /// </summary>
    public async Task<string> InstallPresetAsync(string presetPath, bool withShaderPacks, DetectedGame? game = null)
    {
        game ??= vm.SelectedGame;
        if (game is null) return Report(UiLocalizationService.Text("Vm.SelectGameFirst"));
        ComponentOperationResult result;
        using (var op = vm.Operations.TryBegin("reshade-preset", cancellable: false))
        {
            if (op is null) return Report(UiLocalizationService.Text("Vm.AnotherRHIOperationAlreadyRunning"));
            result = await Presets.InstallAsync(game, presetPath, op.Token);
        }
        var line = UiLocalizationService.Present(result.Message);
        if (!result.Success || !withShaderPacks) return Report(line);

        var (packs, unresolved, error) = await (ResolvePacksForTesting ?? ResolvePacksAsync)(presetPath);
        if (error is not null) return Report(line + " " + error);
        var tail = unresolved.Count > 0 ? " " + UiLocalizationService.Format("Ini.PresetUnresolved", string.Join(", ", unresolved)) : "";
        if (packs.Count == 0) return Report(line + " " + UiLocalizationService.Text("Ini.PresetNoPacks") + tail);
        var current = managed.GetReShadeOptions(game).ShaderPackIds;
        if (packs.All(pack => current.Contains(pack, StringComparer.OrdinalIgnoreCase)))
            return Report(line + " " + UiLocalizationService.Format("Ini.PresetPacksAlready", string.Join(", ", packs)) + tail);
        var shaderIds = current.Union(packs, StringComparer.OrdinalIgnoreCase).ToList();
        ComponentOperationResult applied;
        // w8 final review 1: the note of a pack change whose save reported an error after the change was written.
        string landedNote;
        if (ReferenceEquals(game, vm.SelectedGame))
        {
            var addons = (await vm.ReShadeProfile.GetShaderAddonManagerSnapshotAsync())?.SelectedAddonIds ?? [];
            var note = new System.Runtime.CompilerServices.StrongBox<string>("");
            applied = await vm.ReShadeProfile.ApplyShaderAddonManagerAsync(shaderIds, addons, note);
            landedNote = note.Value ?? "";
        }
        else
        {
            using var op = vm.Operations.TryBegin("reshade-preset-packs");
            if (op is null) return Report(line + " " + UiLocalizationService.Text("Vm.AnotherRHIOperationAlreadyRunning"));
            var options = managed.GetReShadeOptions(game);
            options.ShaderPackIds = shaderIds;
            applied = await managed.ApplyReShadeAsync(game, options, op.Token);
            landedNote = LandedLine.Note(applied);
        }
        return Report(line + " " + (applied.Success
            ? UiLocalizationService.Format("Ini.PresetPacksApplied", string.Join(", ", packs)) + landedNote
            : UiLocalizationService.Format("Ini.PresetPacksFailed", UiLocalizationService.Present(applied.Message))) + tail);
    }

    /// <summary>Test seam: the packs a preset needs, instead of reading every pack's file list (VM tests run offline).</summary>
    internal Func<string, Task<(IReadOnlyList<string> Packs, IReadOnlyList<string> Unresolved, string? Error)>>? ResolvePacksForTesting { get; set; }

    /// <summary>Removes a preset RHI installed in the selected game.</summary>
    public async Task<string> RemovePresetAsync(string fileName)
    {
        if (vm.SelectedGame is not { } game) return Report(UiLocalizationService.Text("Vm.SelectGameFirst"));
        using var op = vm.Operations.TryBegin("reshade-preset", cancellable: false);
        if (op is null) return Report(UiLocalizationService.Text("Vm.AnotherRHIOperationAlreadyRunning"));
        var result = await Presets.RemoveAsync(game, fileName, op.Token);
        return Report(UiLocalizationService.Present(result.Message));
    }

    /// <summary>
    /// Mass preset install (upstream <c>MassPresetInstall</c>): the preset into every game whose ReShade RHI manages, and
    /// the shader packs it needs into each when asked. One game per unit, Cancel between games.
    /// </summary>
    public async Task<string> InstallPresetToAllAsync(string presetPath, bool withShaderPacks)
    {
        IReadOnlyList<string> packs = [];
        if (withShaderPacks)
        {
            var (resolved, _, error) = await (ResolvePacksForTesting ?? ResolvePacksAsync)(presetPath);
            if (error is not null) return Report(error);
            packs = resolved;
        }
        var targets = PresetTargets();
        var what = Path.GetFileName(presetPath);
        using var op = vm.Operations.TryBegin("reshade-preset-all");
        if (op is null) return Report(UiLocalizationService.Text("Vm.AnotherRHIOperationAlreadyRunning"));
        int updated = 0, refused = 0, failed = 0;
        var landed = new List<string>();
        try
        {
            foreach (var game in targets)
            {
                op.Token.ThrowIfCancellationRequested();
                using var unit = new RHI.Core.Deployment.OperationCancellation(op.Token);
                var result = await Presets.InstallAsync(game, presetPath, unit.Token);
                // #222 item 1: the preset's own landed save is kept apart from the pack install's result, so the game is
                // named whether the packs then fail or go in without landing.
                var presetLanded = result.Landed;
                if (result.Success && packs.Count > 0)
                {
                    var options = managed.GetReShadeOptions(game);
                    if (!packs.All(pack => options.ShaderPackIds.Contains(pack, StringComparer.OrdinalIgnoreCase)))
                    {
                        options.ShaderPackIds = options.ShaderPackIds.Union(packs, StringComparer.OrdinalIgnoreCase).ToList();
                        using var packUnit = new RHI.Core.Deployment.OperationCancellation(op.Token);
                        result = await managed.ApplyReShadeAsync(game, options, packUnit.Token);
                        if (!result.Success)
                        {
                            failed++;
                            RHI.Core.Services.AppLog.Warn("reshade-preset", $"{game.Name}: {result.Message}");
                            if (presetLanded) landed.Add(game.Name);
                            continue;
                        }
                    }
                }
                if (result.Success) updated++;
                else { refused++; RHI.Core.Services.AppLog.Warn("reshade-preset", $"{game.Name}: {result.Message}"); }
                if (presetLanded || result.Landed) landed.Add(game.Name);
            }
        }
        catch (OperationCanceledException)
        {
            return Report(MainWindowViewModel.OperationCancelledText());
        }
        return Report(BatchSummary(what, new IniBatchResult(updated, refused, failed) { Landed = landed }));
    }

    // The packs whose files hold the preset's effects (every pack's file list is read; a pack not downloaded yet is fetched).
    private async Task<(IReadOnlyList<string> Packs, IReadOnlyList<string> Unresolved, string? Error)> ResolvePacksAsync(string presetPath)
    {
        using var op = vm.Operations.TryBegin("reshade-preset-resolve");
        if (op is null) return ([], [], UiLocalizationService.Text("Vm.AnotherRHIOperationAlreadyRunning"));
        try
        {
            var effects = ReShadePresetService.RequiredEffects(ReShadePresetService.ReadPreset(presetPath));
            var packFiles = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var pack in await managed.RefreshReShadeShaderPackCatalogAsync(op.Token))
            {
                op.Token.ThrowIfCancellationRequested();
                try
                {
                    var files = await managed.GetReShadeShaderPackFilesAsync(pack.Id, op.Token);
                    packFiles[pack.Id] = files.Where(file => !file.IsTexture).Select(file => file.DisplayPath).ToList();
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or HttpRequestException or RHI.Core.Deployment.UntrustedDownloadException)
                {
                    RHI.Core.Services.AppLog.Warn("reshade-preset", $"shader pack {pack.Id} not read: {ex.Message}");
                }
            }
            var (packs, unresolved) = ReShadePresetService.Resolve(effects, packFiles);
            return (packs, unresolved, null);
        }
        catch (OperationCanceledException)
        {
            return ([], [], MainWindowViewModel.OperationCancelledText());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return ([], [], UiLocalizationService.Present(ex.Message));
        }
    }

    // ---- #282 Display Commander ⚙ ---------------------------------------------------------------------

    internal DisplayCommanderSettingsService DisplayCommander
        => managed.DisplayCommanderSettings ?? new DisplayCommanderSettingsService(records, null, managed.IniWriteRefusal);

    /// <summary>The selected game's Display Commander settings as its DisplayCommander.ini holds them.</summary>
    public DisplayCommanderSettings? DisplayCommanderSettings()
    {
        if (vm.SelectedGame is not { } game || string.IsNullOrWhiteSpace(game.BinaryDirectory)) return null;
        try { return DisplayCommander.Read(game); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Writes one Display Commander setting for the selected game; <paramref name="label"/> and <paramref name="shown"/> word
    /// the line ("FPS Limit: 116 FPS."). The caller reads the settings back when it failed.
    /// </summary>
    public async Task<(bool Success, string Line)> SetDisplayCommanderAsync(string key, string value, string label, string shown)
    {
        if (vm.SelectedGame is not { } game) return (false, Report(UiLocalizationService.Text("Vm.SelectGameFirst")));
        using var op = vm.Operations.TryBegin("dc-settings", cancellable: false);
        if (op is null) return (false, Report(UiLocalizationService.Text("Vm.AnotherRHIOperationAlreadyRunning")));
        var result = await DisplayCommander.SetAsync(game, key, value, op.Token);
        return (result.Success, Report(result.Success
            ? LandedLine.With($"{label}: {shown}.", result)
            : UiLocalizationService.Present(result.Message)));
    }

    // ---- #283 Load ReShade as ASI (ReShade ⚙) --------------------------------------------------------

    /// <summary>Whether the selected game's ReShade ⚙ shows "Load ReShade as ASI" (not for the Vulkan layer), and its value.</summary>
    public (bool Offered, bool On) ReShadeAsiMode()
        => vm.SelectedGame is { } game ? managed.ReShadeAsiMode(game) : (false, false);

    /// <summary>
    /// Turns "Load ReShade as ASI" on or off for the selected game; an installed ReShade is renamed with it. A refused or
    /// failed rename leaves the setting as it was (the caller reads <see cref="ReShadeAsiMode"/> back).
    /// </summary>
    public async Task<string> SetReShadeAsiModeAsync(bool on)
    {
        if (vm.SelectedGame is not { } game) return Report(UiLocalizationService.Text("Vm.SelectGameFirst"));
        using var op = vm.Operations.TryBegin("reshade-asi", cancellable: false);
        if (op is null) return Report(UiLocalizationService.Text("Vm.AnotherRHIOperationAlreadyRunning"));
        var result = await managed.SetReShadeAsiModeAsync(game, on, op.Token);
        var line = Report(UiLocalizationService.Present(result.Message));
        // The row, its DLL-name dropdown (locked while ReShade is an .asi) and the status line follow the new name.
        if (result.Success) await ((IPanelHost)vm).ReprobeKeepingStatusAsync(game);
        return line;
    }

    // ---- GitHub #5 Vulkan loader (ReShade ⚙) ----------------------------------------------------------

    /// <summary>The Vulkan loader choice the selected game's ReShade ⚙ shows (RHI's Vulkan layer on a game with its own loader), or null.</summary>
    public VulkanLoaderChoice? VulkanLoaderChoice() => vm.SelectedGame is { } game ? managed.VulkanLoaderChoice(game) : null;

    /// <summary>Switches the selected game's layer to RHI's LunarG loader, or back to the game's own; the caller reads the choice back.</summary>
    public async Task<string> SetVulkanLoaderAsync(bool rhiLoader)
    {
        if (vm.SelectedGame is not { } game) return Report(UiLocalizationService.Text("Vm.SelectGameFirst"));
        using var op = vm.Operations.TryBegin("reshade-vulkan-loader", cancellable: false);
        if (op is null) return Report(UiLocalizationService.Text("Vm.AnotherRHIOperationAlreadyRunning"));
        var result = await managed.SetVulkanLoaderAsync(game, rhiLoader, op.Token);
        var line = Report(UiLocalizationService.Present(result.Message));
        if (result.Success) await ((IPanelHost)vm).ReprobeKeepingStatusAsync(game);
        return line;
    }

    // ---- #189 Luma ⚙ -------------------------------------------------------------------------------

    internal LumaSettingsService Luma => managed.LumaSettings ?? new LumaSettingsService(records, null, managed.IniWriteRefusal);

    /// <summary>#297 (upstream <c>LumaCogButton_Click</c>): Luma's ⚙ has settings only for Unreal Engine games.</summary>
    public bool LumaApplies() => vm.SelectedGame?.EngineHint?.Contains("Unreal", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>The selected game's Luma settings as its files hold them.</summary>
    public LumaSettingsSnapshot? LumaSettings() => vm.SelectedGame is { } game ? Luma.Read(game) : null;

    /// <summary>Sets HDR on first boot for the selected game (Default / Off / On).</summary>
    public async Task<string> SetLumaHdrAsync(LumaHdrMode mode)
    {
        if (vm.SelectedGame is not { } game) return Report(UiLocalizationService.Text("Vm.SelectGameFirst"));
        using var op = vm.Operations.TryBegin("luma-settings", cancellable: false);
        if (op is null) return Report(UiLocalizationService.Text("Vm.AnotherRHIOperationAlreadyRunning"));
        var result = await Luma.SetHdrAsync(game, mode, op.Token);
        return Report(result.Success
            ? LandedLine.With(UiLocalizationService.Format("Ini.LumaHdrSet", OptionLists.LumaHdrMode.Display(mode)), result)
            : UiLocalizationService.Present(result.Message));
    }

    /// <summary>Turns Luma's TAA keys on or off in the selected game's Engine.ini.</summary>
    public async Task<string> SetLumaTaaAsync(bool on)
    {
        if (vm.SelectedGame is not { } game) return Report(UiLocalizationService.Text("Vm.SelectGameFirst"));
        using var op = vm.Operations.TryBegin("luma-settings", cancellable: false);
        if (op is null) return Report(UiLocalizationService.Text("Vm.AnotherRHIOperationAlreadyRunning"));
        var result = await Luma.SetTaaAsync(game, on, op.Token);
        if (!result.Success) return Report(UiLocalizationService.Present(result.Message));
        // Keys the user had before RHI are never removed: say so when TAA still reads as on.
        var stillOn = !on && Luma.Read(game).TaaOn;
        return Report(LandedLine.With(UiLocalizationService.Text(on ? "Ini.LumaTaaOn" : stillOn ? "Ini.LumaTaaOffKept" : "Ini.LumaTaaOff"), result));
    }

    // ---- #182 peak brightness and the RenoDX ⚙ -------------------------------------------------------

    internal RenoDxPeakNits PeakNits => managed.RenoDxPeakNits ?? new RenoDxPeakNits(records, null, managed.IniWriteRefusal);

    /// <summary>Connected monitors with a known HDR peak (EDID, or the value set in KDE's display settings).</summary>
    public IReadOnlyList<RHI.Platform.Linux.Hdr.DisplayPeak> DisplayPeaks() => RHI.Platform.Linux.Hdr.DisplayPeakBrightness.Read();

    /// <summary>"Apply to all games": the global peak brightness into every game whose RenoDX RHI installed.</summary>
    public Task<string> ApplyPeakNitsToAllAsync(LinuxAppSettings settings)
    {
        var peak = PeakNitsSettings.From(settings);
        if (!peak.Applies) return Task.FromResult(Report(UiLocalizationService.Text("Ini.PeakNotSet")));
        // #355 (upstream 2.9.6.4): also into every game where RHI installed Luma (Luma.toml or ReShade.ini [Luma]).
        return RunBatchAsync("renodx-peak-nits-all", UiLocalizationService.Format("Ini.PeakWhat", peak.Nits),
            async (_, games, token) =>
            {
                var renoDx = await PeakNits.ApplyToAllAsync(games, peak, token);
                var luma = await managed.LumaPeakNitsToAllAsync(games, peak.Nits, token);
                return new IniBatchResult(renoDx.Updated + luma.Updated, renoDx.Refused + luma.Refused, renoDx.Failed + luma.Failed)
                {
                    Landed = [.. renoDx.Landed, .. luma.Landed]
                };
            });
    }

    /// <summary>#355: whether any game has RHI's standalone Luma (Settings then shows the Luma card).</summary>
    public bool AnyStandaloneLuma() => managed.AnyStandaloneLuma();

    /// <summary>#355 (upstream <c>WriteLumaMenuKeyToAll</c>): the Luma menu key into Luma.toml of every game with RHI's standalone Luma.</summary>
    public Task<string> WriteLumaMenuKeyToAllAsync(int key)
        => RunBatchAsync("luma-menu-key-all", UiLocalizationService.Text("Luma menu key"),
            (_, games, token) => managed.LumaMenuKeyToAllAsync(games, key, token));

    /// <summary>Whether the selected game has a ReShade.ini for RenoDX's presets (upstream shows "Set Maximum Nits" only then).</summary>
    public bool GameHasReShadeIni()
        => vm.SelectedGame?.BinaryDirectory is { } bin && RenoDxPeakNits.HasReShadeIni(bin);

    /// <summary>The selected game's RenoDX peak brightness as its ReShade.ini holds it.</summary>
    public int? GameNits() => vm.SelectedGame?.BinaryDirectory is { } bin ? RenoDxPeakNits.CurrentNits(bin) : null;

    /// <summary>The RenoDX ⚙ "Set maximum nits" for the selected game.</summary>
    public async Task<string> SetGameNitsAsync(int nits)
    {
        if (vm.SelectedGame is not { } game) return Report(UiLocalizationService.Text("Vm.SelectGameFirst"));
        if (nits is < 1 or > RenoDxPeakNits.MaxNits) return Report(UiLocalizationService.Text("Ini.PeakInvalid"));
        using var op = vm.Operations.TryBegin("renodx-peak-nits", cancellable: false);
        if (op is null) return Report(UiLocalizationService.Text("Vm.AnotherRHIOperationAlreadyRunning"));
        var result = await PeakNits.SetForGameAsync(game, nits, op.Token);
        return Report(result.Success ? LandedLine.With(UiLocalizationService.Format("Ini.PeakGameSet", nits), result) : UiLocalizationService.Present(result.Message));
    }

    /// <summary>Whether the RenoDX ⚙ offers the UE-Extended switch for the selected game.</summary>
    public bool OffersUeExtended() => vm.SelectedGame is { } game && RenoDxDeploymentService.OffersUeExtendedSwitch(game, records.Find(game, ManagedComponentKind.RenoDX));

    /// <summary>Whether the selected game's RenoDX is the UE-Extended build.</summary>
    public bool UeExtendedInstalled() => vm.SelectedGame is { } game && RenoDxDeploymentService.IsUeExtendedInstalled(records.Find(game, ManagedComponentKind.RenoDX));

    /// <summary>
    /// The UE-Extended switch (upstream <c>ToggleUeExtended</c>): RenoDX is reinstalled through the normal update path with
    /// the choice, which is saved only by that update's own stamped record (review finding 9): nothing is saved outside
    /// the operation, and a failed reinstall leaves the earlier choice as it was.
    /// </summary>
    public async Task<string> SetUeExtendedAsync(bool on)
    {
        var (_, shown) = await vm.RunComponentUpdateAsync((game, token) =>
            records.Find(game, ManagedComponentKind.RenoDX) is null
                ? Task.FromResult(ComponentOperationResult.Fail(RenoDxPeakNits.NotManagedPrefix + game.Name))
                : managed.UpdateRenoDxUeExtendedAsync(game, vm.Session.CachedFiles(game) ?? [], on, token));
        return shown;
    }

    /// <summary>
    /// The inline question an "Apply to all games" button asks first (review finding 5), with the number of games it
    /// writes into; null when it writes into none (or peak brightness is not set): it then runs at once and says so.
    /// </summary>
    public string? ApplyToAllQuestion(IniApplyAll what, LinuxAppSettings settings)
    {
        var games = vm.UnattendedLibraryGames.ToList();
        var (label, count) = what switch
        {
            IniApplyAll.ReShadeSettings => (UiLocalizationService.Text("Ini.ReShadeSettingsWhat"), Service.ReShadeSettingsTargets(games).Count),
            IniApplyAll.ReLimiterSettings => (UiLocalizationService.Text("Ini.ReLimiterSettingsWhat"), Service.ReLimiterSettingsTargets(games).Count),
            _ => PeakNitsSettings.From(settings) is { Applies: true } peak
                // #355: Luma's games too, counted as the write counts them (a game with RenoDX and Luma is written twice).
                ? (UiLocalizationService.Format("Ini.PeakWhat", peak.Nits), PeakNits.Targets(games).Count + managed.LumaWriteTargets(games).Count)
                : ("", 0)
        };
        return count == 0 ? null : UiLocalizationService.Format("Ini.ApplyAllAsk", label, count);
    }

    /// <summary>The status line for a batch, from its counts.</summary>
    public static string BatchSummary(string what, IniBatchResult result)
        => LandedLine.With(result.Total == 0 ? UiLocalizationService.Format("Ini.BatchNone", what)
            : result.Refused + result.Failed == 0 ? UiLocalizationService.Format("Ini.BatchDone", what, result.Updated)
            : UiLocalizationService.Format("Ini.BatchPartial", what, result.Updated, result.Refused, result.Failed), result.Landed);

    private string Report(string line)
    {
        vm.StatusText = line;
        return line;
    }
}

/// <summary>w14/ui-settings (#297): one "Open &lt;file&gt;" button of a ⚙ — its label and the file (null: none yet).</summary>
public sealed record CogFile(string Label, string? Path);
