using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Persistence;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.ViewModels;

/// <summary>
/// #364 (upstream 2.9.5 <c>22865dfb</c>, 2.9.6.8 <c>3175b857</c>, 2.9.6.10 <c>b411cdc2</c>): the Extras list's frame generation
/// tools, grouped by what the game needs — "Frame Gen for Any Game" (HSF, RTX Encore) and "Games With DLSS Frame Gen" (DLSS
/// Enabler, Universal MFG Unlocker, MFG Unlock, 20/30 FG Unlock), each row with the cards, games and graphics APIs it supports —
/// plus "Hide this component" (gone from the list in every game, except where it is installed; Show hidden brings it back)
/// and the Detailed / Compact switch (Compact: name, status and buttons only, the details in the name's tooltip). Both
/// choices are per user (<see cref="ExtrasViewStore"/>). The rows are the Components rows (the same buttons and rules); the
/// Components section shows the others.
/// </summary>
public sealed partial class ExtrasListPresenter : ObservableObject
{
    private static string T(string key) => UiLocalizationService.Text(key);

    /// <summary>Ids of the Extras rows, upstream's <c>ExtraIds</c> (saved in the hidden list: never rename).</summary>
    public static class Ids
    {
        public const string Hsf = "Hsf";
        public const string RtxEncore = "RtxEncore";
        public const string DlssEnabler = "DlssEnabler";
        public const string UniversalMfg = "UniversalMfg";
        public const string MfgUnlock = "MfgUnlock";
        public const string Dlssg2030 = "Dlssg2030";
    }

    /// <summary>"Frame Gen for Any Game" after HSF, in upstream's order.</summary>
    public static readonly IReadOnlyList<ManagedComponentKind> FrameGenAnyGame = [ManagedComponentKind.RtxEncore];

    /// <summary>"Games With DLSS Frame Gen", in upstream's order.</summary>
    public static readonly IReadOnlyList<ManagedComponentKind> GamesWithDlssFrameGen =
        [ManagedComponentKind.DlssEnablerStandalone, ManagedComponentKind.Rtx40MfgStandalone, ManagedComponentKind.MfgAdaUnlock, ManagedComponentKind.Dlssg2030Unlock];

    /// <summary>
    /// #367 (upstream 2.9.6 DetailPanelBuilder.Experimental): the Experimental section's groups, in upstream's order: Ray
    /// Tracing (URTI), Global Illumination (CRCGI), Reprojection (FrameWarp).
    /// </summary>
    public static readonly IReadOnlyList<ManagedComponentKind> Experimental = [ManagedComponentKind.Urti, ManagedComponentKind.Crcgi, ManagedComponentKind.FrameWarp];

    /// <summary>Whether a component's row is in Extras (and not in Components).</summary>
    public static bool IsExtrasRow(ManagedComponentKind kind) => FrameGenAnyGame.Contains(kind) || GamesWithDlssFrameGen.Contains(kind);

    /// <summary>#367: whether a component's row is in Experimental (and not in Components).</summary>
    public static bool IsExperimentalRow(ManagedComponentKind kind) => Experimental.Contains(kind);

    public static string IdOf(ManagedComponentKind kind) => kind switch
    {
        ManagedComponentKind.RtxEncore => Ids.RtxEncore,
        ManagedComponentKind.DlssEnablerStandalone => Ids.DlssEnabler,
        ManagedComponentKind.Rtx40MfgStandalone => Ids.UniversalMfg,
        ManagedComponentKind.MfgAdaUnlock => Ids.MfgUnlock,
        ManagedComponentKind.Dlssg2030Unlock => Ids.Dlssg2030,
        _ => kind.ToString()
    };

    /// <summary>The name a hidden component goes by in the status line (upstream <c>ExtraLabel</c>).</summary>
    public static string LabelOf(string id) => id switch
    {
        Ids.Hsf => "HSF",
        Ids.RtxEncore => "RTX Encore",
        Ids.DlssEnabler => "DLSS Enabler",
        Ids.UniversalMfg => "Universal MFG Unlocker",
        Ids.MfgUnlock => "MFG Unlock",
        Ids.Dlssg2030 => "20/30 FG Unlock",
        _ => id
    };

    /// <summary>Upstream's GPU / Game / API lines of each frame generation tool (its tooltip, shown under the row).</summary>
    public static string? SupportOf(ManagedComponentKind kind) => kind switch
    {
        ManagedComponentKind.RtxEncore => Lines("Exs.EncoreGpu", "Exs.EncoreGame", "Exs.EncoreApi"),
        ManagedComponentKind.DlssEnablerStandalone => Lines("Exs.DleGpu", "Exs.DleGame", "Exs.DleApi"),
        ManagedComponentKind.Rtx40MfgStandalone => Lines("Exs.UmfgGpu", "Exs.UmfgGame", "Exs.UmfgApi"),
        ManagedComponentKind.MfgAdaUnlock => Lines("Exs.MfguGpu", "Exs.MfguGame", "Exs.MfguApi"),
        ManagedComponentKind.Dlssg2030Unlock => Lines("Exs.Fg2030Gpu", "Exs.Fg2030Game", "Exs.Fg2030Api"),
        _ => null
    };

    private static string Lines(string gpu, string game, string api)
        => $"{T("Exs.Gpu")}: {T(gpu)}\n{T("Win.Game")}: {T(game)}\n{T("Exs.Api")}: {T(api)}";

    private readonly ExtrasViewStore _store;
    private readonly Func<bool> _hsfInstalled;

    public ExtrasListPresenter(ExtrasViewStore store, Func<bool> hsfInstalled)
    {
        _store = store;
        _hsfInstalled = hsfInstalled;
        var saved = store.Load();
        _hidden = new HashSet<string>(saved.HiddenExtras, StringComparer.Ordinal);
        compact = saved.Compact;
    }

    private readonly HashSet<string> _hidden;
    private IReadOnlyList<ComponentRowViewModel> _last = [];

    /// <summary>The Components section's rows: every row that is not an Extras row.</summary>
    public ObservableCollection<ComponentRowViewModel> ComponentSectionRows { get; } = [];

    public ObservableCollection<ComponentRowViewModel> FrameGenAnyGameRows { get; } = [];

    public ObservableCollection<ComponentRowViewModel> GamesWithDlssFrameGenRows { get; } = [];

    /// <summary>#367: Experimental › Ray Tracing (URTI), Global Illumination (CRCGI) and Reprojection (FrameWarp).</summary>
    public ObservableCollection<ComponentRowViewModel> RayTracingRows { get; } = [];
    public ObservableCollection<ComponentRowViewModel> GlobalIlluminationRows { get; } = [];
    public ObservableCollection<ComponentRowViewModel> ReprojectionRows { get; } = [];

    /// <summary>#367: what the collapsed Experimental header lists (upstream: each installed item and its version).</summary>
    public IReadOnlyList<ComponentRowViewModel> ExperimentalInstalled
        => RayTracingRows.Concat(GlobalIlluminationRows).Concat(ReprojectionRows)
            .Where(row => row.Availability is ComponentAvailability.Installed or ComponentAvailability.UpdateAvailable).ToArray();

    /// <summary>"Show hidden" is on. Not saved: hidden components are out of sight again the next time RHI starts (upstream).</summary>
    [ObservableProperty] private bool showHidden;

    /// <summary>Compact (true) or Detailed (false).</summary>
    [ObservableProperty] private bool compact;

    /// <summary>HSF's row shows (not hidden, or installed, or listed by Show hidden).</summary>
    [ObservableProperty] private bool showHsf = true;

    /// <summary>HSF is hidden and listed only because Show hidden is on.</summary>
    [ObservableProperty] private bool hsfHiddenShown;

    [ObservableProperty] private int hiddenCount;

    /// <summary>Compact applies in Tabs and Spotlight only, where its switch is (upstream); set by the window.</summary>
    [ObservableProperty] private bool compactAllowed;

    partial void OnCompactAllowedChanged(bool value) => Rebuild(_last);

    /// <summary>What the rows show: Compact only where the layout offers the switch.</summary>
    public bool CompactShown => Compact && CompactAllowed;

    public double HsfOpacity => HsfHiddenShown ? 0.6 : 1;

    public string HsfMenuText => T(HsfHiddenShown ? "Exs.ShowAgain" : "Exs.Hide");

    public bool HasHidden => HiddenCount > 0;

    /// <summary>"Show hidden (2)" / "Done" (upstream).</summary>
    public string ShowHiddenText => ShowHidden ? T("Exs.Done") : UiLocalizationService.Format("Exs.ShowHiddenCount", HiddenCount);

    public string ShowHiddenTip => T(ShowHidden ? "Exs.ShowHiddenDoneTip" : "Exs.ShowHiddenTip");

    public bool HasFrameGenAnyGame => ShowHsf || FrameGenAnyGameRows.Count > 0;

    public bool HasGamesWithDlssFrameGen => GamesWithDlssFrameGenRows.Count > 0;

    /// <summary>Every component of this game's list is hidden (upstream's line).</summary>
    public bool EverythingHidden => !HasFrameGenAnyGame && !HasGamesWithDlssFrameGen && HiddenCount > 0;

    public bool IsHidden(string id) => _hidden.Contains(id);

    /// <summary>Splits the shell's rows into the Components rows and the Extras groups (a hidden one left out unless installed).</summary>
    public void Rebuild(IReadOnlyList<ComponentRowViewModel> components)
    {
        _last = components.ToArray();
        var hiddenCount = 0;
        ComponentSectionRows.Clear();
        foreach (var row in _last.Where(row => !IsExtrasRow(row.Kind) && !IsExperimentalRow(row.Kind))) ComponentSectionRows.Add(row);
        // #367: Experimental rows are never hidden (upstream has no Hide there); each group holds its one row.
        void Group(ObservableCollection<ComponentRowViewModel> target, ManagedComponentKind kind)
        {
            target.Clear();
            if (_last.FirstOrDefault(row => row.Kind == kind) is { } row) target.Add(row);
        }
        Group(RayTracingRows, ManagedComponentKind.Urti);
        Group(GlobalIlluminationRows, ManagedComponentKind.Crcgi);
        Group(ReprojectionRows, ManagedComponentKind.FrameWarp);
        OnPropertyChanged(nameof(ExperimentalInstalled));

        void Fill(ObservableCollection<ComponentRowViewModel> target, IReadOnlyList<ManagedComponentKind> kinds)
        {
            target.Clear();
            foreach (var kind in kinds)
            {
                if (_last.FirstOrDefault(row => row.Kind == kind) is not { } row) continue;
                var id = IdOf(kind);
                var installed = row.Availability is ComponentAvailability.Installed or ComponentAvailability.UpdateAvailable;
                var hidden = _hidden.Contains(id) && !installed;
                if (hidden) hiddenCount++;
                if (hidden && !ShowHidden) continue;
                target.Add(row.ForExtras(id, SupportOf(kind), CompactShown, hiddenShown: hidden));
            }
        }
        Fill(FrameGenAnyGameRows, FrameGenAnyGame);
        Fill(GamesWithDlssFrameGenRows, GamesWithDlssFrameGen);

        var hsfHidden = _hidden.Contains(Ids.Hsf) && !_hsfInstalled();
        if (hsfHidden) hiddenCount++;
        ShowHsf = !hsfHidden || ShowHidden;
        HsfHiddenShown = hsfHidden && ShowHidden;
        HiddenCount = hiddenCount;
        if (hiddenCount == 0) ShowHidden = false;
        OnPropertyChanged(nameof(HasHidden));
        OnPropertyChanged(nameof(ShowHiddenText));
        OnPropertyChanged(nameof(ShowHiddenTip));
        OnPropertyChanged(nameof(HasFrameGenAnyGame));
        OnPropertyChanged(nameof(HasGamesWithDlssFrameGen));
        OnPropertyChanged(nameof(EverythingHidden));
        OnPropertyChanged(nameof(CompactShown));
        OnPropertyChanged(nameof(HsfOpacity));
        OnPropertyChanged(nameof(HsfMenuText));
    }

    /// <summary>Hides <paramref name="id"/> from Extras for every game, or shows it again. The status line.</summary>
    public string SetHidden(string id, bool hidden)
    {
        try
        {
            _store.SetHidden(id, hidden);
        }
        catch (Exception ex) when (ex is JsonStoreUnavailableException or IOException or UnauthorizedAccessException)
        {
            RHI.Core.Services.AppLog.Warn("extras-view", "Could not save the hidden Extras", ex);
            return T("Exs.SaveFailed");
        }
        if (hidden) _hidden.Add(id); else _hidden.Remove(id);
        Rebuild(_last);
        return UiLocalizationService.Format(hidden ? "Exs.HiddenStatus" : "Exs.ShownStatus", LabelOf(id));
    }

    /// <summary>"Show hidden" / "Done".</summary>
    public void ToggleShowHidden()
    {
        ShowHidden = !ShowHidden;
        Rebuild(_last);
    }

    /// <summary>Detailed / Compact, saved. The refusal, or null.</summary>
    public string? SetCompact(bool value)
    {
        if (value == Compact) return null;
        try { _store.SetCompact(value); }
        catch (Exception ex) when (ex is JsonStoreUnavailableException or IOException or UnauthorizedAccessException)
        {
            RHI.Core.Services.AppLog.Warn("extras-view", "Could not save Detailed / Compact", ex);
            return T("Exs.SaveFailed");
        }
        Compact = value;
        Rebuild(_last);
        return null;
    }
}
