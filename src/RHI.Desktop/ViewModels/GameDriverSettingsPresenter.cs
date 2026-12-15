using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.DisplayModes;
using RHI.Platform.Linux.Hdr;

namespace RHI.Desktop.ViewModels;

/// <summary>One entry of a numeric Driver Settings list (<see cref="Value"/> null = Default / follow Settings).</summary>
public sealed record DriverChoice<T>(string Label, T Value)
{
    public override string ToString() => Label;
}

/// <summary>
/// #373 (upstream 2.9.6.3 Driver Settings › Texture Filtering; 2.9.6.8 Background FPS limit) and #372 (2.9.6.4 the game ⚙ ›
/// Launching › Display layout): the selected game's rows. Each change is saved for <see cref="MainWindowViewModel.SelectedGame"/>
/// as it is when the change happens (never a game captured when a ⚙ opened), and the launch plan is rebuilt. UI thread only.
/// </summary>
public sealed partial class GameDriverSettingsPresenter : ObservableObject
{
    private static string T(string key) => UiLocalizationService.Text(key);

    private readonly MainWindowViewModel _shell;
    private bool _loading;

    internal GameDriverSettingsPresenter(MainWindowViewModel shell)
    {
        _shell = shell;
        ((INotifyPropertyChanged)shell).PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.SelectedGame)) Load();
        };
        shell.DriverDisplays.Changed += Load;
        Load();
    }

    [ObservableProperty] private IReadOnlyList<DriverChoice<int?>> lodChoices = [];
    [ObservableProperty] private DriverChoice<int?>? selectedLod;
    [ObservableProperty] private IReadOnlyList<DriverChoice<uint>> anisotropyChoices = [];
    [ObservableProperty] private DriverChoice<uint>? selectedAnisotropy;
    [ObservableProperty] private IReadOnlyList<DriverChoice<uint?>> backgroundChoices = [];
    [ObservableProperty] private DriverChoice<uint?>? selectedBackground;
    [ObservableProperty] private IReadOnlyList<DisplayModeChoice> layoutChoices = [];
    [ObservableProperty] private DisplayModeChoice? selectedLayout;
    [ObservableProperty] private bool isTextureShown;
    [ObservableProperty] private bool isLayoutShown;
    /// <summary>G3: the background FPS ⚙ follows rhi-cli's rule: every game (it applies when RHI starts the game in gamescope).</summary>
    [ObservableProperty] private bool isBackgroundShown;
    [ObservableProperty] private string layoutNote = "";

    /// <summary>Texture filtering quality has no DXVK setting: one greyed entry.</summary>
    public IReadOnlyList<string> QualityChoices { get; } = [T("Dd.QualityDefault")];

    public string QualitySelected => QualityChoices[0];

    /// <summary>
    /// The LOD bias list (upstream's, in DXVK's −2.000 to +1.000): Default, then each eighth with upstream's DLSS starting
    /// points marked.
    /// </summary>
    public static IReadOnlyList<DriverChoice<int?>> LodList()
    {
        var list = new List<DriverChoice<int?>> { new(T("Dd.Default"), null) };
        for (var e = TextureFiltering.MinLodBias; e <= TextureFiltering.MaxLodBias; e++)
        {
            var name = TextureFiltering.FormatLodBias(e);
            if (TextureFiltering.DlssStartingPoints.TryGetValue(e, out var mode)) name += "  (" + mode + ")";
            list.Add(new(name, e));
        }
        return list;
    }

    public static IReadOnlyList<DriverChoice<uint>> AnisotropyList()
        => TextureFiltering.AnisotropyLevels.Select(l => new DriverChoice<uint>(l == 0 ? T("Dd.AppControlled") : $"{l}x", l)).ToList();

    /// <summary>Follow Settings (with its value), Off, upstream's presets and a value of the game's own.</summary>
    public static IReadOnlyList<DriverChoice<uint?>> BackgroundList(uint global, uint? own)
    {
        var list = new List<DriverChoice<uint?>>
        {
            new(BackgroundFpsLimit.Valid(global) is { } g ? UiLocalizationService.Format("Dd.BgGlobalValue", g) : T("Dd.BgGlobalOff"), null),
            new(T("Fps.Off"), BackgroundFpsLimit.Off),
        };
        list.AddRange(BackgroundFpsLimit.Presets.Select(p => new DriverChoice<uint?>($"{p} FPS", p)));
        if (BackgroundFpsLimit.Valid(own) is { } mine && !BackgroundFpsLimit.Presets.Contains(mine)) list.Add(new($"{mine} FPS", mine));
        return list;
    }

    /// <summary>Shows the selected game's choices (selection, a save, Settings changed).</summary>
    public void Load()
    {
        _loading = true;
        try
        {
            var game = _shell.SelectedGame;
            var own = game is null ? new GameDriverDisplaySettings() : _shell.DriverDisplays.For(game);
            LodChoices = LodList();
            SelectedLod = LodChoices.FirstOrDefault(c => c.Value == own.LodBias) ?? LodChoices[0];
            AnisotropyChoices = AnisotropyList();
            SelectedAnisotropy = AnisotropyChoices.FirstOrDefault(c => c.Value == own.Anisotropy) ?? AnisotropyChoices[0];
            BackgroundChoices = BackgroundList(_shell.GlobalBackgroundFpsLimit, own.BackgroundFps);
            SelectedBackground = BackgroundChoices.FirstOrDefault(c => c.Value == own.BackgroundFps) ?? BackgroundChoices[0];
            LayoutChoices = _shell.DriverDisplays.LayoutChoices(follow: true, keep: own.DisplayLayout);
            SelectedLayout = LayoutChoices.FirstOrDefault(c => c.Value.Equals(own.DisplayLayout ?? DisplayModeItems.LayoutSettings, StringComparison.OrdinalIgnoreCase))
                             ?? LayoutChoices[0];
            IsTextureShown = game is not null && TextureFiltering.Applies(game);
            IsLayoutShown = game is not null && _shell.DriverDisplays.LayoutApplies(game);
            IsBackgroundShown = game is not null;
            LayoutNote = game is null || IsLayoutShown ? ""
                : _shell.DriverDisplays.CanChangeDisplays ? T("Dd.LayoutNotForHandoff") : T("Dd.LayoutKdeOnly");
        }
        finally { _loading = false; }
    }

    partial void OnSelectedLodChanged(DriverChoice<int?>? value)
    {
        if (_loading || value is null) return;
        Save(s => s.LodBias = value.Value, name => UiLocalizationService.Format("Dd.LodSaved", name, value.Value is { } e ? TextureFiltering.FormatLodBias(e) : T("Dd.Default")));
    }

    partial void OnSelectedAnisotropyChanged(DriverChoice<uint>? value)
    {
        if (_loading || value is null) return;
        Save(s => s.Anisotropy = value.Value, name => UiLocalizationService.Format("Dd.AnisoSaved", name, value.Label));
    }

    partial void OnSelectedBackgroundChanged(DriverChoice<uint?>? value)
    {
        if (_loading || value is null) return;
        Save(s => s.BackgroundFps = value.Value, name => UiLocalizationService.Format("Dd.BgSaved", name, value.Label));
    }

    partial void OnSelectedLayoutChanged(DisplayModeChoice? value)
    {
        if (_loading || value is null) return;
        Save(s => s.DisplayLayout = value.Value == DisplayModeItems.LayoutSettings ? null : value.Value,
            name => UiLocalizationService.Format("Dd.LayoutSaved", name, value.Label));
    }

    /// <summary>Saves for the game selected now; a refusal puts the rows back and says why.</summary>
    private void Save(Action<GameDriverDisplaySettings> change, Func<string, string> done)
    {
        if (_shell.SelectedGame is not { } game) return;
        if (_shell.DriverDisplays.Save(game, change) is { } refused)
        {
            _shell.StatusText = refused;
            Load();
            return;
        }
        _shell.StatusText = done(game.DisplayName());
    }
}
