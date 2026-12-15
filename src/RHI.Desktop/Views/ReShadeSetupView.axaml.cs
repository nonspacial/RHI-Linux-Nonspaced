using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Views;

/// <summary>
/// #331: the ReShade ⚙'s Setup (upstream 2.9.6: Graphics API, ReShade channel, ReShade DLL name, Load ReShade as ASI) — the
/// rows Game Overrides' ReShade card had. DataContext: the window's view model. <see cref="PickDll"/> opens the file picker
/// (the window's, so the dialog is owned by it).
/// </summary>
public sealed partial class ReShadeSetupView : UserControl
{
    public ReShadeSetupView() => AvaloniaXamlLoader.Load(this);

    /// <summary>Asks for a DLL with the given picker title; null when cancelled.</summary>
    public Func<string, Task<string?>>? PickDll { get; init; }

    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    private void BrowseCustomDll_Click(object? sender, RoutedEventArgs e) => UiExceptionGuard.Forget(PickAsync("Win.PickReShadeCustomDll",
        path => Vm!.ReShadeProfile.ReShadeCustomDllPath = path), "reshade-setup");

    private void BrowseD3DCompiler47_Click(object? sender, RoutedEventArgs e) => UiExceptionGuard.Forget(PickAsync("Win.PickD3DCompiler47",
        path => Vm!.ReShadeProfile.ReShadeD3DCompiler47Path = path), "reshade-setup");

    private void ClearCustomDll_Click(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) vm.ReShadeProfile.ReShadeCustomDllPath = string.Empty;
    }

    private void ClearD3DCompiler47_Click(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) vm.ReShadeProfile.ReShadeD3DCompiler47Path = string.Empty;
    }

    private async Task PickAsync(string titleKey, Action<string> use)
    {
        if (PickDll is null || Vm is null) return;
        var path = await PickDll(RHI.Desktop.Localization.UiLocalizationService.Text(titleKey));
        if (!string.IsNullOrWhiteSpace(path)) use(path);
    }
}
