using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Detection;
using RHI.Platform.Linux.Launch;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.ViewModels;

/// <summary>
/// The ReShade profile section (epic #89, concern 12; was in the shell): channel, legacy version (#186), custom DLL,
/// D3DCompiler 47 path and its Protontricks / Winetricks installers, "Manage ReShade.ini", the quick shader packs, Check
/// update and Apply profile; plus the Shaders/Add-ons manager behind "Full shader manager" (snapshot, a pack's files,
/// Apply) and Settings' "Apply ReShade defaults to the selected game". Loads the selected game's profile (or the global
/// default with no game) when the selection changes.
/// </summary>
public sealed partial class ReShadeProfileViewModel : PanelViewModel
{
    private readonly LinuxManagedComponentService _components;
    private readonly HashSet<string> _selectedShaderPackIds = new(StringComparer.OrdinalIgnoreCase);

    internal ReShadeProfileViewModel(IPanelHost host, LinuxManagedComponentService components) : base(host)
        => _components = components;

    // Labels and values of every option list come from OptionLists (one mapping, shared with the dialogs; Refs #87).
    public ObservableCollection<string> ReShadeChannels { get; } = [.. OptionLists.ReShadeGameChannel.Items];
    [ObservableProperty] private string selectedReShadeChannel = UiLocalizationService.Text("Ui.OptionStable");
    [ObservableProperty] private string reShadeLegacyVersion = "6.4.1";
    [ObservableProperty] private string reShadeCustomDllPath = "";
    [ObservableProperty] private string reShadeD3DCompiler47Path = "";
    [ObservableProperty] private bool reShadeManageIni = true;
    [ObservableProperty] private bool shaderCrosireMaster;
    [ObservableProperty] private bool shaderCrosireLegacy;
    [ObservableProperty] private bool shaderClshortfuse;
    [ObservableProperty] private bool shaderMaxG2D;
    [ObservableProperty] private string reShadeUpdateText = UiLocalizationService.Text("Ui.ReShadeApplyHint");

    /// <summary>No game yet (start-up): the global default channel and its line.</summary>
    internal void ShowGlobalDefault()
    {
        SelectedReShadeChannel = ReShadeChannelDisplay(Host.Settings.ReShadeChannel);
        ReShadeManageIni = Host.Settings.ReShadeManageIni;
        ReShadeUpdateText = UiLocalizationService.Format("Ui.ReShadeGlobalDefault", ReShadeChannelDisplay(Host.Settings.ReShadeChannel));
    }

    /// <summary>A game was selected (or none): its profile, or the global default.</summary>
    internal void OnSelectionChanged(DetectedGame? game)
    {
        if (game is null) ResetReShadeProfile();
        else LoadReShadeProfile(game);
    }

    /// <summary>The game's files changed (re-analysed): its saved profile is shown again.</summary>
    internal void Reload(DetectedGame game) => LoadReShadeProfile(game);

    /// <summary>The UI language changed: the channel list is relabelled, the selection and the default line follow.</summary>
    internal void RefreshLocalized()
    {
        var channel = ReShadeChannelValue(SelectedReShadeChannel);
        OptionLists.ReShadeGameChannel.Fill(ReShadeChannels);
        SelectedReShadeChannel = ReShadeChannelDisplay(channel);
        ReShadeUpdateText = UiLocalizationService.Format("Ui.ReShadeGlobalDefault", ReShadeChannelDisplay(Host.Settings.ReShadeChannel));
    }

    /// <summary>The selection or its analysis changed: the D3DCompiler 47 installers and their hint follow.</summary>
    internal void NotifyD3DCompiler()
    {
        OnPropertyChanged(nameof(CanInstallD3DCompilerWithProtontricks));
        OnPropertyChanged(nameof(CanInstallD3DCompilerWithWinetricks));
        NotifyD3DCompilerText();
    }

    internal void NotifyD3DCompilerText()
    {
        OnPropertyChanged(nameof(D3DCompilerWinetricksButtonText));
        OnPropertyChanged(nameof(D3DCompilerToolHint));
    }

    private static string OrphanedProtonText(DetectedGame game)
        => TF("Vm.WinetricksUnavailablePrefixWasBuiltBy",
              game.CompatibilityTool ?? game.Runner ?? "?");
    public bool CanInstallD3DCompilerWithProtontricks => SelectedGame?.UsesProton == true && HasConfirmedPatchTarget;
    public bool CanInstallD3DCompilerWithWinetricks
        => HasConfirmedPatchTarget && SelectedGame is not null && Facts is { CanInstallWithWinetricks: true };
    public string D3DCompilerWinetricksButtonText
        => SelectedGame is { } game && D3DCompilerToolInstaller.IsLauncherManagedPrefix(game)
            ? TF("Vm.InstallViaWinetricks", game.CompatibilityTool ?? game.Runner ?? game.Source)
            : T("Vm.InstallViaWinetricks2");
    public string D3DCompilerToolHint
        => SelectedGame switch
        {
            null => T("Vm.SelectGameDetermineCorrectD3DCompilerHelper"),
            { UsesProton: true } => T("Vm.SteamProtonTargetProtontricksUsedSteam"),
            { } game when Facts is { OrphanedProtonPrefix: true } => OrphanedProtonText(game),
            { } game when D3DCompilerToolInstaller.IsRuntimeUnknownPrefix(game) => T("Vm.WinetricksUnavailableRuntimeUnknown"),
            { SteamAppId: null } game when D3DCompilerToolInstaller.IsLauncherManagedPrefix(game)
                => TF("Vm.TargetWinetricksUsesActiveMatchingPrefix", game.Source, game.CompatibilityTool ?? game.Runner ?? T("Vm.LauncherRunner")),
            { SteamAppId: null, PrefixPath: not null } => T("Vm.StandaloneSystemWineTargetWinetricksRuns"),
            _ => T("Vm.NoInitializedWineProtonPrefixWas")
        };
    private static string ReShadeChannelDisplay(string value) => OptionLists.ReShadeGameChannel.Display(value);

    private static string ReShadeChannelValue(string? display) => OptionLists.ReShadeGameChannel.Value(display);

    /// <summary>The legacy version row shows for Legacy and (#350) Legacy No Addons.</summary>
    public bool IsReShadeLegacy => ReShadeChannelValue(SelectedReShadeChannel) is var value
        && (value.Equals("Legacy", StringComparison.OrdinalIgnoreCase) || value.Equals(OptionLists.LegacyNoAddonsChannel, StringComparison.OrdinalIgnoreCase));

    /// <summary>#350: the saved profile as the channel list shows it (No Addons pinned to a version is Legacy No Addons).</summary>
    internal static string ChannelValueOf(ReShadeInstallOptions profile)
        => ReShadeDeploymentService.IsLegacyNoAddons(profile) ? OptionLists.LegacyNoAddonsChannel : profile.Channel.ToString();

    /// <summary>#350: the options a picked channel value stands for (Legacy No Addons is No Addons with the legacy version).</summary>
    internal static (ReShadeChannel Channel, bool Pinned)? ParseChannelValue(string value)
        => value.Equals(OptionLists.LegacyNoAddonsChannel, StringComparison.OrdinalIgnoreCase) ? (ReShadeChannel.NoAddons, true)
            : Enum.TryParse<ReShadeChannel>(value, true, out var channel) && Enum.IsDefined(channel) ? (channel, channel == ReShadeChannel.Legacy)
            : null;
    public bool IsReShadeCustom => ReShadeChannelValue(SelectedReShadeChannel).Equals("Custom", StringComparison.OrdinalIgnoreCase);

    partial void OnSelectedReShadeChannelChanged(string value)
    {
        OnPropertyChanged(nameof(IsReShadeLegacy));
        OnPropertyChanged(nameof(IsReShadeCustom));
    }

    /// <summary>
    /// Settings' "Apply to the selected game": the ReShade Settings values into the selected game's ReShade.ini through
    /// the same service method as "Apply to all games" (#206: journaled and recorded on ReShade's record where RHI
    /// installed ReShade).
    /// </summary>
    public async Task<string> ApplyGlobalReShadeSettingsToSelectedGameAsync(LinuxAppSettings settings, UserIniService service)
    {
        if (SelectedGame is null) return T("Vm.SelectGameFirst");
        if (IsBusy) return T("Vm.AnotherRHIOperationAlreadyRunning");
        if (string.Equals(SelectedGame.Runner, "Native Linux", StringComparison.OrdinalIgnoreCase))
            return T("Vm.WindowsReShadeSettingsNotAppliedNative");
        if (!SelectedGame.HasConfirmedPatchTarget)
            return T("Vm.SetTargetGameExecutableEditGame");
        if (XboxWriteGate.Refusal(SelectedGame) is { } xbox) return UiLocalizationService.Present(xbox); // w3/scan hook (Refs #90)
        if (CurrentAnalysis is not { } probe ||
            !probe.Components.Any(component => component.Kind == ManagedComponentKind.ReShade &&
                component.Availability is ComponentAvailability.Installed or ComponentAvailability.UpdateAvailable))
            return T("Vm.InstallDetectReShadeSelectedGameBefore");
        var game = SelectedGame;
        using var op = Host.Operations.TryBegin("reshade-settings", cancellable: false);
        if (op is null) return T("Vm.AnotherRHIOperationAlreadyRunning");
        var result = await Task.Run(() => service.ApplyReShadeSettingsAsync(game, settings, op.Token));
        return result.Success
            ? LandedLine.With(TF("Vm.ReShadeCaptureHotkeyDefaultsAppliedAt", result.ChangedFiles is [var path, ..] ? path : result.Message), result)
            : UiLocalizationService.Present(result.Message);
    }

    [RelayCommand]
    private async Task ApplyReShadeProfileAsync()
    {
        if (SelectedGame is null || IsBusy || IsSelectionProbeBusy) return;
        var game = SelectedGame;
        if (CurrentAnalysis is not { } probe)
        {
            StatusText = T("Vm.WaitGameAnalysisFinishBeforeChanging2");
            return;
        }

        var component = probe.Components.FirstOrDefault(c => c.Kind == ManagedComponentKind.ReShade);
        if (component is null)
        {
            StatusText = T("Vm.ReShadeComponentStateUnavailableGame");
            return;
        }
        if ((component.Availability is ComponentAvailability.Installed or ComponentAvailability.UpdateAvailable) && !component.ManagedByRhi)
        {
            StatusText = T("Vm.ExternalReShadeDetectedRHIWillNot");
            return;
        }
        if (component.Availability == ComponentAvailability.Unsupported)
        {
            var note = UiLocalizationService.Present(component.Note);
            StatusText = string.IsNullOrWhiteSpace(note)
                ? T("Vm.ReShadeNotCompatibleTarget")
                : note;
            return;
        }

        if (ParseChannelValue(ReShadeChannelValue(SelectedReShadeChannel)) is not var (channel, pinned))
        {
            StatusText = T("Vm.UnknownReShadeChannel");
            return;
        }

        var packSet = new HashSet<string>(_selectedShaderPackIds, StringComparer.OrdinalIgnoreCase);
        SetPack(packSet, "CrosireMaster", ShaderCrosireMaster);
        SetPack(packSet, "CrosireLegacy", ShaderCrosireLegacy);
        SetPack(packSet, "ClshortfuseShaders", ShaderClshortfuse);
        SetPack(packSet, "MaxG2DSimpleHDR", ShaderMaxG2D);
        var packs = packSet.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        var options = new ReShadeInstallOptions
        {
            Channel = channel,
            LegacyVersion = pinned ? ReShadeLegacyVersion : null, // #350: only Legacy and Legacy No Addons are pinned
            CustomDllPath = ReShadeCustomDllPath,
            D3DCompiler47Path = ReShadeD3DCompiler47Path,
            ManageIni = ReShadeManageIni,
            ShaderPackIds = packs
        };

        using var op = BeginOperation("reshade");
        if (op is null) return;
        try
        {
            // Applying a profile installs ReShade when it is not there yet (Available or Unknown), and RE Framework on an
            // RE Engine game when that is missing; those are the installs the manifest warns about.
            if (!await Host.ConfirmUserInstallAsync(game, ManagedComponentKind.ReShade, component.DisplayName,
                    installsTarget: ManifestInstallWarning.IsFirstInstall(component.Availability), probe.Files)) return;
            StatusText = TF("Vm.ApplyingReShadeProfile", channel);
            _components.NoAddonReShade?.Decline(game, options); // #350: the user's channel on an anti-cheat game stays
            var result = await _components.ApplyReShadeAsync(game, options, op.Token);
            StatusText = OutcomeText(op, result.Success, result.Message);
            ReShadeUpdateText = UiLocalizationService.Present(result.Message);
            if (result.Success)
            {
                _selectedShaderPackIds.Clear();
                _selectedShaderPackIds.UnionWith(options.ShaderPackIds);
                await ReprobeGameAsync(game);
            }
        }
        catch (Exception ex) when (op.WasCancelled(ex))
        {
            StatusText = OperationCancelledText();
        }
        catch (Exception ex)
        {
            ReShadeUpdateText = ShowStatus(TF("Vm.ReShadeProfileFailed", UiLocalizationService.Present(ex.Message)));
        }
    }

    [RelayCommand]
    private async Task InstallD3DCompilerWithProtontricksAsync()
    {
        if (SelectedGame is null || IsBusy || !CanInstallD3DCompilerWithProtontricks) return;
        var game = SelectedGame;
        using var op = BeginOperation("d3dcompiler");
        if (op is null) return;
        try
        {
            StatusText = TF("Vm.InstallingNativeD3DCompiler47Protontricks", game.Name);
            var result = await _components.InstallD3DCompilerWithProtontricksAsync(game, op.Token);
            StatusText = OutcomeText(op, result.Success, result.Message);
            ReShadeUpdateText = UiLocalizationService.Present(result.Message);
        }
        catch (Exception ex) when (op.WasCancelled(ex))
        {
            StatusText = OperationCancelledText();
        }
        catch (Exception ex)
        {
            ReShadeUpdateText = ShowStatus(TF("Vm.FailedInstallD3DCompilerProtontricks", UiLocalizationService.Present(ex.Message)));
        }
    }

    [RelayCommand]
    private async Task InstallD3DCompilerWithWinetricksAsync()
    {
        if (SelectedGame is null || IsBusy || !CanInstallD3DCompilerWithWinetricks) return;
        var game = SelectedGame;
        using var op = BeginOperation("d3dcompiler");
        if (op is null) return;
        try
        {
            StatusText = TF("Vm.InstallingNativeD3DCompiler47", game.Name, game.CompatibilityTool ?? game.Runner ?? "Winetricks");
            var result = await _components.InstallD3DCompilerWithWinetricksAsync(game, op.Token);
            StatusText = OutcomeText(op, result.Success, result.Message);
            ReShadeUpdateText = UiLocalizationService.Present(result.Message);
        }
        catch (Exception ex) when (op.WasCancelled(ex))
        {
            StatusText = OperationCancelledText();
        }
        catch (Exception ex)
        {
            ReShadeUpdateText = ShowStatus(TF("Vm.FailedInstallD3DCompilerWinetricks", UiLocalizationService.Present(ex.Message)));
        }
    }

    [RelayCommand]
    private async Task CheckReShadeUpdateAsync()
    {
        if (SelectedGame is null || IsBusy) return;
        if (!SelectedGame.HasConfirmedPatchTarget)
        {
            ReShadeUpdateText = T("Vm.SetTargetExecutableEditGameBefore3");
            StatusText = ReShadeUpdateText;
            return;
        }
        using var op = BeginOperation("reshade-check");
        if (op is null) return;
        try
        {
            var result = await _components.CheckReShadeUpdateAsync(SelectedGame!, op.Token);
            ReShadeUpdateText = op.CancelRequested ? OperationCancelledText() : UiLocalizationService.Present(result.Message);
            StatusText = ReShadeUpdateText;
        }
        catch (Exception ex) when (op.WasCancelled(ex))
        {
            StatusText = OperationCancelledText();
        }
        catch (Exception ex)
        {
            ReShadeUpdateText = TF("Vm.UpdateCheckFailed", UiLocalizationService.Present(ex.Message));
            StatusText = ReShadeUpdateText;
        }
    }

    private void LoadReShadeProfile(DetectedGame game)
    {
        var managed = _components.IsReShadeManaged(game);
        var profile = _components.GetReShadeOptions(game);
        // #186: a game the RHI manifest pins to a legacy ReShade (Max Payne 3 → 6.4.1) starts on that version until ReShade
        // is installed; an installed ReShade always shows its own profile.
        var fresh = managed ? null : _components.DefaultReShadeOptions(game);
        var pin = fresh is { Channel: ReShadeChannel.Legacy } pinned ? pinned.LegacyVersion : null;
        var legacyVersion = pin ?? (string.IsNullOrWhiteSpace(profile.LegacyVersion) ? UpstreamRhiManifestService.DefaultLegacyReShadeVersion : profile.LegacyVersion);
        Shell.ReShadeLegacy.Offer(legacyVersion); // the dropdown's option exists before it is selected
        // #350: an anti-cheat game the manifest lists starts on No Addons until the user picks another channel.
        SelectedReShadeChannel = ReShadeChannelDisplay(managed ? ChannelValueOf(profile) : pin is not null ? nameof(ReShadeChannel.Legacy)
            : fresh is { Channel: ReShadeChannel.NoAddons } ? nameof(ReShadeChannel.NoAddons) : Host.Settings.ReShadeChannel);
        ReShadeLegacyVersion = legacyVersion;
        ReShadeCustomDllPath = profile.CustomDllPath ?? "";
        ReShadeD3DCompiler47Path = profile.D3DCompiler47Path ?? "";
        ReShadeManageIni = managed ? profile.ManageIni : Host.Settings.ReShadeManageIni;
        var packs = profile.ShaderPackIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        _selectedShaderPackIds.Clear();
        _selectedShaderPackIds.UnionWith(packs);
        ShaderCrosireMaster = packs.Contains("CrosireMaster");
        ShaderCrosireLegacy = packs.Contains("CrosireLegacy");
        ShaderClshortfuse = packs.Contains("ClshortfuseShaders");
        ShaderMaxG2D = packs.Contains("MaxG2DSimpleHDR");
        ReShadeUpdateText = pin is not null // #186: the version a fresh install will use
            ? TF("Vm.Profile", ReShadeChannelDisplay(nameof(ReShadeChannel.Legacy)), $" {pin}")
            : TF("Vm.Profile", ReShadeChannelDisplay(ChannelValueOf(profile)), string.IsNullOrWhiteSpace(profile.LegacyVersion) ? "" : $" {profile.LegacyVersion}");
    }

    private void ResetReShadeProfile()
    {
        SelectedReShadeChannel = ReShadeChannelDisplay(Host.Settings.ReShadeChannel);
        Shell.ReShadeLegacy.Offer(UpstreamRhiManifestService.DefaultLegacyReShadeVersion);
        ReShadeLegacyVersion = UpstreamRhiManifestService.DefaultLegacyReShadeVersion;
        ReShadeCustomDllPath = "";
        ReShadeD3DCompiler47Path = "";
        ReShadeManageIni = Host.Settings.ReShadeManageIni;
        ShaderCrosireMaster = false;
        ShaderCrosireLegacy = false;
        ShaderClshortfuse = false;
        ShaderMaxG2D = false;
        _selectedShaderPackIds.Clear();
        ReShadeUpdateText = UiLocalizationService.Format("Ui.ReShadeGlobalDefault", ReShadeChannelDisplay(Host.Settings.ReShadeChannel));
    }

    public async Task<ShaderAddonManagerUiSnapshot?> GetShaderAddonManagerSnapshotAsync(CancellationToken cancellationToken = default)
    {
        if (SelectedGame is null) return null;
        var game = SelectedGame;
        var shaderCatalog = await _components.RefreshReShadeShaderPackCatalogAsync(cancellationToken);
        var addonSnapshot = await _components.GetReShadeAddonManagerSnapshotAsync(game, cancellationToken);
        IReadOnlyList<string> selectedShaders = _components.GetReShadeOptions(game).ShaderPackIds.ToArray(); // #179: the effective set
        // #179 review major 1: the add-ons the game gets now, not the record's (none for a new game: an untouched Apply
        // would make it Select).
        var selectedAddons = _components.EffectiveAddons(game) is { HeldByNoAddons: false } effectiveAddons ? effectiveAddons.Ids : addonSnapshot.SelectedIds;
        return new ShaderAddonManagerUiSnapshot(
            shaderCatalog,
            selectedShaders,
            addonSnapshot.Catalog,
            selectedAddons,
            _components.CustomShaderRoot,
            addonSnapshot.CustomAddonRoot);
    }

    /// <summary>#179: the global dialog's lists (the global set and add-ons) with both catalogues.</summary>
    public async Task<ShaderAddonManagerUiSnapshot> GetGlobalShaderAddonSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var shaderCatalog = await _components.RefreshReShadeShaderPackCatalogAsync(cancellationToken);
        var addonCatalog = await _components.RefreshReShadeAddonCatalogAsync(cancellationToken);
        var (shaders, addons) = GlobalLists();
        return new ShaderAddonManagerUiSnapshot(shaderCatalog, shaders, addonCatalog, addons, _components.CustomShaderRoot, _components.CustomAddonRoot);
    }

    public Task<IReadOnlyList<ReShadeShaderPackFileInfo>> GetShaderPackFilesAsync(
        string packId,
        CancellationToken cancellationToken = default)
        => _components.GetReShadeShaderPackFilesAsync(packId, cancellationToken);

    /// <summary>Saves the pack's file selection; returns the localised failure, or null when saved.</summary>
    public string? SetShaderPackExcludedFiles(string packId, IEnumerable<string> excluded)
        => TryPersist(() => _components.SetReShadeShaderPackExcludedFiles(packId, excluded), "Ui.WhatShaderPackSelection", sessionOnly: false);

    /// <summary>
    /// Applies explicit pack and add-on lists to the selected game (a preset with its shaders, the dialog without the #179
    /// store). #179: a list that differs from what the game gets now makes that part Select with exactly it; with RHI's
    /// ReShade installed only the pack files and add-ons change (review major 3), otherwise ReShade is installed with them.
    /// </summary>
    public Task<ComponentOperationResult> ApplyShaderAddonManagerAsync(
        IReadOnlyList<string> shaderIds,
        IReadOnlyList<string> addonIds,
        CancellationToken cancellationToken = default)
        => ApplyShaderAddonManagerAsync(shaderIds, addonIds, landedNote: null, cancellationToken);

    /// <summary>
    /// As <see cref="ApplyShaderAddonManagerAsync(IReadOnlyList{string}, IReadOnlyList{string}, CancellationToken)"/>; on
    /// success <paramref name="landedNote"/> gets the note(s) the line ends with when a save reported an error after the
    /// change was written ("" otherwise), for a caller that words its own line (a preset with its packs; w8 final review 1).
    /// </summary>
    internal async Task<ComponentOperationResult> ApplyShaderAddonManagerAsync(
        IReadOnlyList<string> shaderIds,
        IReadOnlyList<string> addonIds,
        System.Runtime.CompilerServices.StrongBox<string>? landedNote,
        CancellationToken cancellationToken = default)
    {
        if (SelectedGame is null) return ComponentOperationResult.Fail(T("Vm.SelectGameFirst"));
        var game = SelectedGame;
        using var op = BeginOperation("shaders-addons", linkedToken: cancellationToken);
        if (op is null) return ComponentOperationResult.Fail(T("Vm.AnotherRHIOperationAlreadyRunning"));
        // S2: changing the packs and add-ons of a game with RHI's ReShade asks first too (VAC); an install asks below.
        if (_components.IsReShadeManaged(game)
            && !await Host.ConfirmUserInstallAsync(game, ManagedComponentKind.ReShade, "ReShade", installsTarget: false, Host.Session.CachedFiles(game)))
            return ComponentOperationResult.Fail(StatusText);
        // Council r2 (Opus F1): a restored Custom Addon among the picks goes in once the user confirms it
        var (notApproved, approved) = await ApproveRestoredPicksAsync(game, addonIds);
        if (notApproved is not null) return ComponentOperationResult.Fail(ShowStatus(notApproved));
        if (Sets is not null
            && (_components.RecordExplicitShaderChoice(game, shaderIds) ?? _components.RecordExplicitAddonChoice(game, addonIds)) is { } notSaved)
            return ComponentOperationResult.Fail(ShowStatus(UiLocalizationService.Present(notSaved)));
        try
        {
            if (Sets is not null && _components.IsReShadeManaged(game))
            {
                var synced = await SyncChoicesAsync(game, op, landedNote);
                if (synced.Success && approved) synced = await PutApprovedPicksInAsync(game, synced, op);
                if (synced.Success) await ReprobeGameAsync(game);
                ShowEffectivePacks(game);
                return synced;
            }
            // Apply installs ReShade when RHI does not manage it yet (plus RE Framework on RE Engine): warn first.
            var installsReShade = !_components.IsReShadeManaged(game) &&
                (Host.Session.TryGetCached(game, out var probe)
                    ? probe.Components.FirstOrDefault(c => c.Kind == ManagedComponentKind.ReShade) is not { } row || ManifestInstallWarning.IsFirstInstall(row.Availability)
                    : true);
            if (!await Host.ConfirmUserInstallAsync(game, ManagedComponentKind.ReShade, "ReShade", installsReShade, Host.Session.CachedFiles(game)))
                return ComponentOperationResult.Fail(StatusText);

            var options = _components.GetReShadeOptions(game);
            options.ShaderPackIds = shaderIds
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            StatusText = T("Vm.ApplyingShaderPackSelection");
            var shaderResult = await _components.ApplyReShadeAsync(game, options, op.Token);
            if (!shaderResult.Success)
            {
                StatusText = OutcomeText(op, shaderResult.Success, shaderResult.Message);
                return shaderResult;
            }

            StatusText = T("Vm.ApplyingReShadeAddSelection");
            // #179: a new ReShade install may already have applied these add-ons (the game's effective set).
            var addonResult = installsReShade && _components.AddonSelectionMatches(game, addonIds)
                ? ComponentOperationResult.Ok("")
                : await _components.ApplyReShadeAddonSelectionAsync(game, addonIds, op.Token);
            if (addonResult.Success && approved) addonResult = await PutApprovedPicksInAsync(game, addonResult, op);
            if (!addonResult.Success)
            {
                // #222 item 3: a landed ReShade install keeps its note when the add-ons then fail.
                return ComponentOperationResult.Fail(ShowStatus(LandedLine.With(
                    TF("Vm.ShadersAppliedButAddOnsFailed", UiLocalizationService.Present(addonResult.Message)), shaderResult)));
            }

            _selectedShaderPackIds.Clear();
            _selectedShaderPackIds.UnionWith(options.ShaderPackIds);
            ShaderCrosireMaster = _selectedShaderPackIds.Contains("CrosireMaster");
            ShaderCrosireLegacy = _selectedShaderPackIds.Contains("CrosireLegacy");
            ShaderClshortfuse = _selectedShaderPackIds.Contains("ClshortfuseShaders");
            ShaderMaxG2D = _selectedShaderPackIds.Contains("MaxG2DSimpleHDR");
            await ReprobeGameAsync(game);
            // w8 final review 1: ReShade's install or the add-ons whose save reported an error after the change was written.
            var note = LandedLine.Note(shaderResult) + LandedLine.Note(addonResult);
            if (landedNote is not null) landedNote.Value = note;
            return ComponentOperationResult.Ok(ShowStatus(UiLocalizationService.ShaderAddonAppliedFor(
                UiLocalizationService.CurrentLanguage, options.ShaderPackIds.Count, addonIds.Count, shaderResult.FromCachedSource) + note));
        }
        catch (Exception ex) when (op.WasCancelled(ex) && op.CancelRequested)
        {
            return ComponentOperationResult.Fail(ShowStatus(OperationCancelledText()));
        }
        catch (Exception ex) when (!op.Token.IsCancellationRequested)
        {
            return ComponentOperationResult.Fail(ShowStatus(TF("Vm.ShadersAddOnsFailed", UiLocalizationService.Present(ex.Message))));
        }
    }

    private static void SetPack(HashSet<string> packs, string id, bool enabled)
    {
        if (enabled) packs.Add(id);
        else packs.Remove(id);
    }
}
