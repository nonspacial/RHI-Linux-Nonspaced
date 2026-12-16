using System.Windows.Input;
using RHI.Core.Models;
using RHI.Desktop.Localization;

namespace RHI.Desktop.ViewModels;

public sealed class ComponentRowViewModel(ManagedComponent component, ICommand command)
{
    /// <summary>
    /// Whether the row is listed. Owner rule: options that cannot apply are hidden — RTX Encore (#158) is left out where
    /// it cannot work (not a 64-bit DX11/DX12/Vulkan Windows game with its own DLSS); an RTX Encore found on disk still shows.
    /// </summary>
    public static bool IsShown(ManagedComponent component)
        => !(component.Kind is ManagedComponentKind.RtxEncore or ManagedComponentKind.DxvkHdr // w7/dxvk-hdr (#200): DX9 HDR too
             && component.Availability == ComponentAvailability.Unsupported)
           // #369 (upstream 2.9.6.4 dd763b40): the retired DX11 Bridge is listed only where it is in the game, so it can be removed.
           && !(component.Kind == ManagedComponentKind.Dlss5Dx11Bridge
                && component.Availability is ComponentAvailability.Available or ComponentAvailability.Unsupported or ComponentAvailability.Unknown);

    public ManagedComponentKind Kind => component.Kind;
    /// <summary>#355: the row's status is shown in amber, with this reason as its tooltip (RenoDX beside standalone Luma).</summary>
    public bool HasCaution => !string.IsNullOrWhiteSpace(component.Caution);
    public string? Caution => component.Caution is { } caution ? UiLocalizationService.Present(caution) : null;
    public ComponentAvailability Availability => component.Availability;
    public string? InstalledVersion => component.InstalledVersion;
    public bool ManagedByRhi => component.ManagedByRhi;
    public string Name => component.Kind == ManagedComponentKind.Streamline
        ? UiLocalizationService.Text("Ui.StreamlineUpdate")
        : component.DisplayName;
    public string Status
    {
        get
        {
            if (component.Kind == ManagedComponentKind.Streamline)
                return UiLocalizationService.Text(component.Availability == ComponentAvailability.Installed
                    ? "Ui.StatusDetected"
                    : "Ui.StatusNotDetected");

            var baseStatus = component.Availability switch
            {
                ComponentAvailability.Installed when component.ManagedByRhi => $"{UiLocalizationService.Text("Ui.StatusInstalled")} · RHI",
                ComponentAvailability.Installed => $"{UiLocalizationService.Text("Ui.StatusInstalled")} · {UiLocalizationService.Text("Ui.StatusExternal")}",
                ComponentAvailability.UpdateAvailable => UiLocalizationService.Text("Ui.StatusUpdateAvailable"),
                ComponentAvailability.Unsupported => UiLocalizationService.Text("Ui.StatusUnsupported"),
                ComponentAvailability.Available => UiLocalizationService.Text("Ui.StatusAvailable"),
                _ => UiLocalizationService.Text("Ui.StatusUnknown")
            };

            // API-driven add-ons expose their installed version in the picker.
            if (component.Kind is ManagedComponentKind.RenoDXUpgrade or ManagedComponentKind.MfgAdaUnlock or ManagedComponentKind.Dlssg2030Unlock or ManagedComponentKind.DlssEnablerStandalone or ManagedComponentKind.Rtx40MfgStandalone or ManagedComponentKind.Dlss5Feeder or ManagedComponentKind.Dlss5Dx11Bridge or ManagedComponentKind.ShortFuse or ManagedComponentKind.DofFix or ManagedComponentKind.REFramework or ManagedComponentKind.LumaFramework or ManagedComponentKind.RtxEncore
                or ManagedComponentKind.GitcUplift // w14/nr (#274)
                or ManagedComponentKind.Dlss5Tool // w14/nr-2 (#317)
                or ManagedComponentKind.Urti or ManagedComponentKind.Crcgi) // #367
            {
                // Show the version actually installed on disk. If no installed version is
                // available yet, fall back to the newest resolved version as informational data.
                var version = component.InstalledVersion ?? component.LatestVersion;
                if (!string.IsNullOrWhiteSpace(version)) baseStatus = $"{baseStatus} · {version}";
            }

            // w15 review S2: the version first, then the overrides, through one return.
            return Overrides.Count == 0 ? baseStatus : $"{baseStatus} ({string.Join(", ", Overrides)})";
        }
    }

    /// <summary>
    /// #331 (upstream 2.9.6 / 2.9.6.4): the game's own settings for this component, shown in brackets after its version
    /// (the DLL name it is installed as, a ReShade channel other than Settings' default, not in Update All); what Game
    /// Overrides' summary used to list. Set by the shell (<see cref="ComponentOverrides"/>).
    /// </summary>
    public IReadOnlyList<string> Overrides { get; init; } = [];

    // #364: the row as the Extras list shows it (ExtrasListPresenter): its id, GPU / Game / API lines, Compact, and
    // whether it is a hidden component listed by Show hidden.
    /// <summary>The Extras id of a row in Extras (its right-click menu hides or shows it); null for a Components row.</summary>
    public string? ExtrasId { get; init; }

    /// <summary>The cards, games and graphics APIs the tool supports (Detailed only).</summary>
    public string? SupportText { get; init; }

    /// <summary>Compact: only the name, status and buttons; the details go in the name's tooltip.</summary>
    public bool Compact { get; init; }

    /// <summary>A hidden component listed because Show hidden is on: faded, with Show again.</summary>
    public bool HiddenShown { get; init; }

    public bool ShowsNote => !Compact;
    /// <summary>The note as the row shows it: empty in Compact (it is in the name's tooltip then).</summary>
    public string NoteShown => Compact ? "" : Note;
    public bool ShowsSupport => !Compact && SupportText is not null;
    /// <summary>
    /// Code review R4 (upstream <c>ExtraBlockReason</c>): the blocked action's tooltip, "{0} is installed in this game and
    /// can't be used together with {1}. Remove {0} first."; null when the row isn't blocked.
    /// </summary>
    public string? ActionTip => component.ExtraBlocker is { } blocker && IsInstallAction
        ? UiLocalizationService.Format("Extras.BlockedTip", RHI.Platform.Linux.Deployment.LinuxManagedComponentService.DisplayDependencyName(blocker), component.DisplayName)
        : null;
    /// <summary>The action button's tooltip: why it is blocked (shown while the button is greyed out), else the note.</summary>
    public string ActionButtonTip => ActionTip ?? Note;
    public string NameTip => Compact
        ? string.Join("\n\n", new[] { Name, Note, SupportText ?? "" }.Where(part => !string.IsNullOrWhiteSpace(part)))
        : Name;
    public double RowOpacity => HiddenShown ? 0.6 : 1;
    public bool InExtras => ExtrasId is not null;
    public bool ShowsActions => !HiddenShown;
    public bool ShowsActionButton => HasAction && !HiddenShown;
    public string ExtrasMenuText => UiLocalizationService.Text(HiddenShown ? "Exs.ShowAgain" : "Exs.Hide");

    /// <summary>This row as the Extras list shows it.</summary>
    public ComponentRowViewModel ForExtras(string id, string? support, bool compact, bool hiddenShown)
        => new(component, command) { Overrides = Overrides, ExtrasId = id, SupportText = support, Compact = compact, HiddenShown = hiddenShown };

    /// <summary>Secondary line under the row: installed add-on file name(s) and the mod author, e.g.
    /// "renodx-hogwartslegacy.addon64 · RenoDX: Marat" (upstream 2.8.9: the badge says which mod the author made). Empty when
    /// neither is known.</summary>
    public string Credit
    {
        get
        {
            var parts = new List<string>(2);
            if (component.InstalledAddonFiles.Count > 0) parts.Add(string.Join(", ", component.InstalledAddonFiles));
            if (!string.IsNullOrWhiteSpace(component.Author)) parts.Add(UiLocalizationService.Format("Vm.Symbol", ModLabel(component), component.Author));
            return string.Join(" · ", parts);
        }
    }

    public bool HasCredit => Credit.Length > 0;

    // Upstream's author badge prefixes: "RenoDX: …" and "Luma: …"; any other credited row by its own name.
    private static string ModLabel(ManagedComponent component) => component.Kind switch
    {
        ManagedComponentKind.RenoDX => "RenoDX",
        ManagedComponentKind.LumaFramework => "Luma",
        _ => component.DisplayName
    };

    public bool HasAction => component.Kind is not (ManagedComponentKind.Dlss or ManagedComponentKind.Streamline);
    public string Action => !HasAction
        ? string.Empty
        : component.ExtraBlocker is { } blocker && IsInstallAction
            ? UiLocalizationService.Format("Extras.RemoveFirst", RHI.Platform.Linux.Deployment.ExtrasConflicts.ShortName(blocker)) // #364
        : component.Availability is ComponentAvailability.Installed or ComponentAvailability.UpdateAvailable
            ? UiLocalizationService.Text("Ui.ActionRemove")
            : UiLocalizationService.Text("Ui.ActionInstall");
    public bool IsInstallAction => component.Availability is not (ComponentAvailability.Installed or ComponentAvailability.UpdateAvailable);
    public bool IsRemoveAction => !IsInstallAction;
    /// <summary>The row shows an enabled Remove (#234 follow-up F2: the Check Neural Rendering page names only such a row).</summary>
    public bool OffersRemove => HasAction && IsRemoveAction && IsActionEnabled && IsShown(component);
    /// <summary>The row's note, then (#178) what the update inclusion leaves out, so the row says why Update All skips it.</summary>
    public string Note => UpdateExclusionNote is { } leftOut
        ? string.IsNullOrWhiteSpace(ComponentNote) ? leftOut : ComponentNote.TrimEnd() + " " + leftOut
        : ComponentNote;
    private string ComponentNote => component.Kind == ManagedComponentKind.Streamline
        ? UiLocalizationService.Text(component.Availability == ComponentAvailability.Installed
            ? "Ui.StreamlineDetectedNote"
            : "Ui.StreamlineMissingNote")
        : UiLocalizationService.Present(component.Note);
    public bool IsActionEnabled => component.ActionAllowed;
    public bool HasRenoDxSettings => component.Kind == ManagedComponentKind.RenoDX
        && component.Availability is ComponentAvailability.Installed or ComponentAvailability.UpdateAvailable;
    public bool HasOptiScalerSettings => component.Kind == ManagedComponentKind.OptiScaler
        && component.Availability is not ComponentAvailability.Unsupported;
    public bool HasDlssg2030Settings => component.Kind == ManagedComponentKind.Dlssg2030Unlock
        && component.Availability is not ComponentAvailability.Unsupported;
    public bool HasStandaloneDlssEnablerSettings => component.Kind == ManagedComponentKind.DlssEnablerStandalone
        && component.Availability is not ComponentAvailability.Unsupported;
    public bool HasRtx40MfgSettings => component.Kind == ManagedComponentKind.Rtx40MfgStandalone
        && component.Availability is not ComponentAvailability.Unsupported;
    public bool HasRtxEncoreSettings => component.Kind == ManagedComponentKind.RtxEncore
        && component.Availability is not ComponentAvailability.Unsupported
        && (component.ManagedByRhi || component.Availability == ComponentAvailability.Available); // not for an RTX Encore RHI did not install
    public bool HasReFrameworkSettings => ReFrameworkStoragePresenter.HasSettings(component); // w3/journal hook (#159)
    public string ReFrameworkSettingsTip => ReFrameworkStoragePresenter.SettingsTip; // w3/journal hook (#159)
    // w5 lane rows: component-row members (one member each)
    // w5/update-policy rows
    /// <summary>#178: the held note — left out of Update All (this game / every game), or not followed to the newest DLSS.</summary>
    public string? UpdateExclusionNote => component.UpdateExclusion switch
    {
        UpdateExclusion.ThisGame when component.Kind is ManagedComponentKind.Dlss or ManagedComponentKind.Streamline
            => UiLocalizationService.Text("Upd.RowNotFollowed"),
        UpdateExclusion.Unreadable when component.Kind is ManagedComponentKind.Dlss or ManagedComponentKind.Streamline
            => UiLocalizationService.Text("Upd.RowNotFollowedUnreadable"),
        UpdateExclusion.ThisGame => UiLocalizationService.Text("Upd.RowLeftOutThisGame"),
        UpdateExclusion.Unreadable => UiLocalizationService.Text("Upd.RowLeftOutUnreadable"),
        UpdateExclusion.AllGames => UiLocalizationService.Text("Upd.RowLeftOutAllGames"),
        _ => null
    };
    // w5/catalogue-info rows
    public bool HasInfo => ComponentInfoPresenter.HasInfo(component.Kind, component.Availability) || HasGitHubInfo; // #184: ⓘ dialog; #285: or the mod's GitHub page
    public string InfoTip => ComponentInfoPresenter.TipFor(Name); // #184
    // w5/ini-presets rows
    public bool HasIniSettings => IniPresetsPresenter.HasCog(component); // #181: ReShade / ReLimiter / Display Commander INI ⚙; #331: ReShade's before its install
    public string IniSettingsTip => UiLocalizationService.Format("Ini.SettingsTip", component.DisplayName); // #181
    // w5/shell-launch rows
    // w5/reshade-core rows
    // w7 lane rows: component-row members (one member each)
    // w7/smalls rows
    public ComponentInfoHighlightState InfoHighlight { get; } = new(component.DisplayName) { GeneralTip = GitHubInfoUrlFor(component.Kind) is null ? null : UiLocalizationService.Format("Notice.OpenGitHubTip", component.DisplayName) }; // #210: ⓘ highlight, set by ComponentInfoPresenter.FollowRows; #285: GitHub tip
    // w7/reshade rows
    // w7/shader-sets rows
    // w7/nvapi-launch rows
    // w7/dxvk-hdr rows
    public bool HasDxvkHdrSettings => DxvkHdrPresenter.HasSettings(component); // #200: DX9 HDR ⚙ (preset)
    public string DxvkHdrSettingsTip => DxvkHdrPresenter.SettingsTip; // #200: provenance in the 2 s tooltip
    // w8 lane rows: component-row members (one member each)
    // w8/reshade-ini rows
    // w8/renodx rows
    // w8/commit-point rows
    // w10 lane rows: component-row members (one member each)
    // w10/dlss-presets rows
    // w10/archives rows
    // w10/journal-holds rows
    // w11 lane rows: component-row members (one member each)
    // w11/download-idle rows
    // w11/nr-gpu rows
    // w11/nightly-switch rows
    // w11/nr-check rows
    // w12 lane rows: component-row members (one member each)
    // w12/mfg rows
    // w12/shaders rows
    // w12/update-all rows
    // w12/github-cache rows
    // w12/luma rows
    public LumaNexusRowState LumaNexus { get; } = new(); // #245: the Luma row's Nexus button, set by LumaNexusUpdatePresenter
    // w12/epic rows
    // w12/nr-logs rows
    // w12/pins rows
    // w12/hdr-wsi rows
    // w14 lane rows: component-row members (one member each)
    // w14/extras-fg rows
    public string? GitHubInfoUrl => component.Availability == ComponentAvailability.Unsupported ? null : GitHubInfoUrlFor(component.Kind); // #285: ⓘ opens the mod's GitHub page
    public bool HasMfgUnlockSettings => component.Kind == ManagedComponentKind.MfgAdaUnlock && component.Availability is not ComponentAvailability.Unsupported; // #279: MFG Unlock ⚙
    // w14/ui-settings (#297) rows
    public bool HasEmptySettings => component.Kind == ManagedComponentKind.DofFix && component.Availability is not ComponentAvailability.Unsupported; // upstream 2.9.0: DOF Fix's ⚙ says it has no settings
    public string EmptySettingsTip => RHI.Desktop.Views.CogDialog.TitleFor(component.DisplayName);
    // w15/experimental (#367) rows: URTI's and CRCGI's ⚙ (upstream's cogs; shown before install too, as upstream)
    public bool HasExperimentalSettings => component.Kind is ManagedComponentKind.Urti or ManagedComponentKind.Crcgi && component.Availability is not ComponentAvailability.Unsupported;
    public string ExperimentalSettingsTip => RHI.Desktop.Views.CogDialog.TitleFor(component.DisplayName);
    public ICommand Command => command;
    public ManagedComponentKind CommandParameter => component.Kind;

    /// <summary>
    /// #285 (upstream rows' Info button): the frame-generation unlocks and closed-source mods whose ⓘ opens their GitHub
    /// page (upstream has no notes dialog for them); null for every other row.
    /// </summary>
    public static string? GitHubInfoUrlFor(ManagedComponentKind kind) => kind switch
    {
        ManagedComponentKind.RtxEncore => RHI.Platform.Linux.Deployment.RtxEncoreDeploymentService.RepositoryUrl,
        ManagedComponentKind.Dlssg2030Unlock => RHI.Platform.Linux.Deployment.Dlssg2030UnlockDeploymentService.RepositoryUrl,
        ManagedComponentKind.Rtx40MfgStandalone => RHI.Platform.Linux.Deployment.Rtx40MfgStandaloneDeploymentService.RepositoryUrl,
        ManagedComponentKind.MfgAdaUnlock => MfgUnlockRepositoryUrl,
        // #367: upstream's Info buttons open each Experimental item's GitHub page.
        ManagedComponentKind.Urti => RHI.Platform.Linux.Deployment.UrtiDeploymentService.RepositoryUrl,
        ManagedComponentKind.Crcgi => RHI.Platform.Linux.Deployment.CrcgiDeploymentService.RepositoryUrl,
        ManagedComponentKind.FrameWarp => RHI.Platform.Linux.Deployment.FrameWarpSupport.RepositoryUrl,
        _ => null
    };

    /// <summary>MFG Unlock's GitHub page (upstream's Info button).</summary>
    public const string MfgUnlockRepositoryUrl = "https://github.com/mavismmg/MFGAdaUnlock-RenoDx";

    public bool HasGitHubInfo => GitHubInfoUrl is not null;
}
