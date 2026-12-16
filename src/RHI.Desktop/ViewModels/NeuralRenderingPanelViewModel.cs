using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RHI.Core.Models;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Paths;

namespace RHI.Desktop.ViewModels;

/// <summary>One method card of the Neural Rendering section (#369, upstream 2.9.6.6's 2×2 grid).</summary>
/// <param name="Installed">The method RHI installed in the game: the card shows the green Installed badge.</param>
/// <param name="Selected">The method the section shows (accent border, "Selected").</param>
/// <param name="Enabled">False where the method can't go into the game (the card is dimmed; its tip says why).</param>
public sealed record NrMethodCard(ManagedComponentKind Kind, string Title, string Description, bool Installed, bool Selected, bool Enabled,
    string? Tip, IRelayCommand Select)
{
    public string SelectText => UiLocalizationService.Text(Selected ? "Nr.Selected" : "Nr.Select");
    public bool CanSelect => Enabled && !Selected;
    public double CardOpacity => Enabled ? 1.0 : 0.5;
}

/// <summary>A rounded status pill: "✓ ReShade" (green) or "✗ NR DLL" (grey).</summary>
public sealed record NrStatusPill(string Text, bool Ok)
{
    public string Tip => UiLocalizationService.Text(Ok ? "Nr.PillFound" : "Nr.PillMissing");
}

/// <summary>
/// w15/nr-optiscaler (#369, upstream 2.9.6.4 c988a673 / dd763b40, 2.9.6.6 0469eed7): the Neural Rendering section — method
/// cards (GITC Uplift first and the default for every game where nothing is chosen or installed; the retired DX11 Bridge only
/// where it is installed, so it can be removed), the Setup card's status pills, guide callout and Install / Remove of the
/// selected method (the method row's own steps), and the Add-ons &amp; Options card's DLSS 5 Neural Sliders toggle. Worked out
/// in <see cref="Refresh"/> (on a selection, its analysis or the section's own steps); getters touch no file, and a gate change
/// only re-works what follows the busy state (<see cref="NotifyBusy"/>).
/// </summary>
public sealed partial class NeuralRenderingPanelViewModel : PanelViewModel
{
    private readonly LinuxManagedComponentService _managed;
    private bool _loadingSliders;
    private bool _actsWhenIdle; // the selected method's Install / Remove, as the last Refresh found it
    private bool _slidersAllowed; // Neural Sliders can go in, as the last Refresh found it

    internal NeuralRenderingPanelViewModel(IPanelHost host, LinuxManagedComponentService managed) : base(host) => _managed = managed;

    public ObservableCollection<NrMethodCard> Methods { get; } = [];
    public ObservableCollection<NrStatusPill> Pills { get; } = [];

    [ObservableProperty] private ManagedComponentKind selectedMethod = ManagedComponentKind.GitcUplift;
    [ObservableProperty] private ManagedComponentKind? installedMethod;
    [ObservableProperty] private string guideText = "";
    [ObservableProperty] private string? guideLinkText;
    [ObservableProperty] private string? guideLinkUrl;
    [ObservableProperty] private string actionText = "";
    [ObservableProperty] private string? actionTip;
    [ObservableProperty] private bool canAct;
    [ObservableProperty] private bool isRemoveAction;
    [ObservableProperty] private bool hasGame;

    // DLSS 5 Neural Sliders (Add-ons & Options, always first).
    [ObservableProperty] private bool slidersOn;
    [ObservableProperty] private bool canToggleSliders;
    [ObservableProperty] private string slidersTip = "";
    [ObservableProperty] private string slidersStatus = "";

    public bool HasGuideLink => !string.IsNullOrEmpty(GuideLinkUrl);
    public bool ShowsUplift => SelectedMethod == ManagedComponentKind.GitcUplift;
    public bool ShowsDlss5Tool => SelectedMethod is ManagedComponentKind.Dlss5Tool or ManagedComponentKind.Dlss5Dx11Bridge;
    public bool ShowsFeeder => SelectedMethod == ManagedComponentKind.Dlss5Feeder;
    public bool ShowsShortFuse => SelectedMethod == ManagedComponentKind.ShortFuse;
    public bool ShowsBridge => SelectedMethod == ManagedComponentKind.Dlss5Dx11Bridge;
    public string SlidersSubtitle => T("Nr.SlidersSubtitle");
    public string SlidersLink => LinuxManagedComponentService.NeuralSlidersReleasesPage;

    /// <summary>The method's name as upstream labels it.</summary>
    public static string MethodLabel(ManagedComponentKind kind) => kind switch
    {
        ManagedComponentKind.GitcUplift => "GITC Uplift",
        ManagedComponentKind.ShortFuse => "ShortFuse DLSS Tool",
        ManagedComponentKind.Dlss5Tool => "DLSS5 Tool",
        ManagedComponentKind.Dlss5Feeder => "DLSS5 Feeder",
        ManagedComponentKind.Dlss5Dx11Bridge => "DLSS5 Tool + DX11 Bridge",
        _ => kind.ToString()
    };

    private static string CardDescription(ManagedComponentKind kind) => kind switch
    {
        ManagedComponentKind.GitcUplift => T("Nr.CardUplift"),
        ManagedComponentKind.ShortFuse => T("Nr.CardShortFuse"),
        ManagedComponentKind.Dlss5Tool => T("Nr.CardDlss5Tool"),
        ManagedComponentKind.Dlss5Feeder => T("Nr.CardFeeder"),
        ManagedComponentKind.Dlss5Dx11Bridge => T("Nr.BridgeRetired"),
        _ => ""
    };

    /// <summary>Works the section out again for the selected game.</summary>
    internal void Refresh()
    {
        Methods.Clear();
        Pills.Clear();
        var game = SelectedGame;
        HasGame = game is not null;
        if (game is null)
        {
            InstalledMethod = null;
            SelectedMethod = ManagedComponentKind.GitcUplift;
            GuideText = "";
            GuideLinkText = GuideLinkUrl = null;
            ActionText = T("Nr.InstallMethod");
            ActionTip = null;
            _actsWhenIdle = _slidersAllowed = false;
            IsRemoveAction = false;
            LoadSliders(false, T("Nr.SlidersTip"));
            NotifyMethod();
            return;
        }

        InstalledMethod = _managed.InstalledNeuralRenderingMethod(game);
        SelectedMethod = _managed.SelectedNeuralRenderingMethod(game);
        var rows = CurrentAnalysis?.Components;
        foreach (var kind in _managed.NeuralRenderingMethodsFor(game))
        {
            var row = rows?.FirstOrDefault(component => component.Kind == kind);
            var installed = InstalledMethod == kind;
            var enabled = installed || row is { Availability: not ComponentAvailability.Unsupported, ActionAllowed: true };
            var tip = enabled ? null : PresentOr(row?.Note, T("Nr.MethodNotHere"));
            var method = kind;
            Methods.Add(new NrMethodCard(kind, MethodLabel(kind), CardDescription(kind), installed, kind == SelectedMethod, enabled, tip,
                new RelayCommand(() => Choose(method))));
        }

        var selectedRow = rows?.FirstOrDefault(component => component.Kind == SelectedMethod);
        var selectedInstalled = InstalledMethod == SelectedMethod;
        IsRemoveAction = selectedInstalled;
        ActionText = selectedInstalled ? T("Ui.ActionRemove") : T("Nr.InstallMethod");
        _actsWhenIdle = selectedRow is { ActionAllowed: true }
                        && (selectedInstalled || selectedRow.Availability == ComponentAvailability.Available);
        ActionTip = selectedInstalled ? T("Nr.RemoveTip") : _actsWhenIdle ? null : PresentOr(selectedRow?.Note, T("Nr.MethodNotHere"));

        var reShade = rows?.FirstOrDefault(c => c.Kind == ManagedComponentKind.ReShade);
        Pill("ReShade", reShade?.Availability is ComponentAvailability.Installed or ComponentAvailability.UpdateAvailable);
        var version = selectedRow?.InstalledVersion;
        Pill(MethodLabel(SelectedMethod) + (selectedInstalled && !string.IsNullOrWhiteSpace(version) ? " " + version : ""), selectedInstalled);
        Pill("NR DLL", CurrentAnalysis?.Dlss.DlssnrPaths.Count > 0);
        var slidersInstalled = _managed.NeuralSlidersInstalled(game);
        if (slidersInstalled) Pill(T("Nr.NeuralSliders"), true);

        (GuideText, GuideLinkText, GuideLinkUrl) = Guide(game, SelectedMethod);
        var refusal = _managed.NeuralSlidersRefusal(game);
        _slidersAllowed = refusal is null;
        LoadSliders(slidersInstalled, refusal is null ? T("Nr.SlidersTip") : T("Nr.SlidersTip") + "\n\n" + UiLocalizationService.Present(refusal));
        NotifyMethod();
    }

    /// <summary>
    /// An operation started or ended, or the selection's analysis did: Install / Remove and the Neural Sliders toggle follow it.
    /// It reads no file and rebuilds no card: it runs on the thread that took or freed the gate, while that thread holds it.
    /// </summary>
    internal void NotifyBusy()
    {
        var idle = !IsBusy && !IsSelectionProbeBusy;
        CanAct = _actsWhenIdle && idle;
        CanToggleSliders = (_slidersAllowed && idle) || (SlidersOn && !IsBusy); // an installed copy can always be turned off
    }

    private void Pill(string name, bool ok) => Pills.Add(new NrStatusPill((ok ? "✓ " : "✗ ") + name, ok));

    private void LoadSliders(bool on, string tip)
    {
        _loadingSliders = true;
        try { SlidersOn = on; }
        finally { _loadingSliders = false; }
        NotifyBusy();
        SlidersTip = tip;
        SlidersStatus = on ? T("Nr.Installed") : "";
    }

    private void NotifyMethod()
    {
        OnPropertyChanged(nameof(ShowsUplift));
        OnPropertyChanged(nameof(ShowsDlss5Tool));
        OnPropertyChanged(nameof(ShowsFeeder));
        OnPropertyChanged(nameof(ShowsShortFuse));
        OnPropertyChanged(nameof(ShowsBridge));
        OnPropertyChanged(nameof(HasGuideLink));
        Shell.Extras?.NotifyNrMethod();
        Shell.Runtime?.NotifyNeuralRecommendation(); // the At a glance tile and Check Neural Rendering read the method
    }

    /// <summary>A method card's Select: the section shows that method; nothing is installed or removed until Install.</summary>
    internal void Choose(ManagedComponentKind method)
    {
        if (SelectedGame is not { } game) return;
        if (TryPersist(() => _managed.SetSelectedNeuralRenderingMethod(game, method), "Nr.WhatMethod") is { } failure)
        {
            StatusText = failure;
            return;
        }
        Refresh();
    }

    /// <summary>Install (switching from another method) or Remove of the selected method: the method row's own steps.</summary>
    [RelayCommand]
    private Task ActAsync() => CanAct ? Shell.ManageComponentCommand.ExecuteAsync(SelectedMethod) : Task.CompletedTask;

    /// <summary>The latest Neural Sliders toggle (test seam).</summary>
    internal Task SlidersChanged { get; private set; } = Task.CompletedTask;

    partial void OnSlidersOnChanged(bool value)
    {
        if (_loadingSliders) return;
        SlidersChanged = ApplySlidersAsync(value);
        UiExceptionGuard.Forget(SlidersChanged, "Neural Sliders");
    }

    private async Task ApplySlidersAsync(bool on)
    {
        if (SelectedGame is not { } game) return;
        using var op = BeginOperation("neural-sliders", cancellable: false);
        if (op is null)
        {
            Refresh();
            return;
        }
        try
        {
            // w15/reshade: turning it on installs into the game: the one confirmation first (manifest warnings, VAC).
            if (on && !_managed.NeuralSlidersInstalled(game)
                && !await Host.ConfirmUserInstallAsync(game, ManagedComponentKind.NeuralSliders, LinuxManagedComponentService.NeuralSlidersDisplayName,
                    installsTarget: true, Host.Session.CachedFiles(game)))
                return;
            StatusText = on ? TF("Vm.Installing", LinuxManagedComponentService.NeuralSlidersDisplayName)
                            : TF("Vm.RemovingRHIManaged", LinuxManagedComponentService.NeuralSlidersDisplayName);
            var result = await _managed.SetNeuralSlidersAsync(game, on, op.Token);
            StatusText = UiLocalizationService.Present(result.Message);
            if (result.Success) await Host.ReprobeKeepingStatusAsync(game);
        }
        finally { Refresh(); }
    }

    [RelayCommand]
    private void OpenGuide() => Open(GuideLinkUrl);

    [RelayCommand]
    private void OpenSlidersLink() => Open(SlidersLink);

    private void Open(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!LinuxDesktopOpener.TryOpenUri(url, out var error))
            StatusText = UiLocalizationService.Format("Parity.LinkNotOpened", UiLocalizationService.Present(error));
    }

    /// <summary>The guide callout for <paramref name="method"/> (upstream's description panel) and its link.</summary>
    private (string Text, string? LinkText, string? LinkUrl) Guide(DetectedGame game, ManagedComponentKind method)
    {
        var is32 = Facts?.Architecture == PeArchitecture.X86;
        var hasDlss = Facts?.HasNativeDlssForNeuralRendering == true;
        var api = game.EffectiveGraphicsApi;
        return method switch
        {
            ManagedComponentKind.GitcUplift => (
                (is32 || api is GraphicsApi.DirectX9 or GraphicsApi.DirectX10 or GraphicsApi.OpenGL ? T("Nr.GuideUpliftLimited") + "\n" : "")
                + T("Nr.GuideUplift")
                + (hasDlss ? " " + T("Nr.GuideUpliftDlss") : "")
                + (api is GraphicsApi.Vulkan or GraphicsApi.OpenGL ? " " + T("Nr.GuideUpliftReShade68") : ""),
                T("Nr.GuideUpliftLink"), GitcUpliftDeploymentService.RepositoryUrl),
            ManagedComponentKind.ShortFuse => (T("Nr.GuideShortFuse"), null, null),
            ManagedComponentKind.Dlss5Tool => (T(hasDlss ? "Nr.GuideDlss5Tool" : "Nr.GuideDlss5ToolNoDlss"), null, null),
            ManagedComponentKind.Dlss5Feeder => (T(is32 ? "Nr.GuideFeeder32" : "Nr.GuideFeeder") + " " + T("Nr.GuideFeederMotion"),
                T("Nr.GuideFeederLink"), Dlss5FeederFullDeploymentService.RepositoryUrl),
            ManagedComponentKind.Dlss5Dx11Bridge => (T("Nr.BridgeRetired"), T("Nr.GuideBridgeLink"), LinuxManagedComponentService.BridgeRepositoryUrl),
            _ => ("", null, null)
        };
    }
}
