using System.Reflection;
using RHI.Desktop.ViewModels;

namespace RHI.Core.Tests;

/// <summary>
/// UI-14 (#88): the main window's bindings are compiled, so a renamed view-model property breaks the build instead of
/// leaving a blank control at runtime. The XAML compiler emits one typed accessor per compiled binding path; reflection
/// bindings emit none.
/// </summary>
public sealed class CompiledBindingsTests
{
    private static readonly HashSet<string> CompiledAccessors = typeof(MainWindowViewModel).Assembly
        .GetType("CompiledAvaloniaXaml.XamlIlHelpers")?
        .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
        .Select(m => m.Name)
        .ToHashSet(StringComparer.Ordinal) ?? [];

    [Theory]
    [InlineData(typeof(MainWindowViewModel), nameof(MainWindowViewModel.GameCountText))]
    [InlineData(typeof(MainWindowViewModel), nameof(MainWindowViewModel.SelectedGameRow))]
    [InlineData(typeof(MainWindowViewModel), nameof(MainWindowViewModel.Extras))] // #364: the Components rows come through Extras.List
    [InlineData(typeof(ComponentRowViewModel), nameof(ComponentRowViewModel.Status))]
    [InlineData(typeof(ComponentRowViewModel), nameof(ComponentRowViewModel.Command))]
    [InlineData(typeof(GameRowViewModel), nameof(GameRowViewModel.Name))]
    // Split panels (epic #89 units 4–7): each section binds its own view model through a compiled DataContext.
    [InlineData(typeof(DlssPanelViewModel), nameof(DlssPanelViewModel.DlssSrPath))]
    [InlineData(typeof(ExtrasViewModel), nameof(ExtrasViewModel.UalStatusText))]
    [InlineData(typeof(ExtrasViewModel), nameof(ExtrasViewModel.SelectedNeuralRenderingDllVersion))]
    [InlineData(typeof(ExtrasViewModel), nameof(ExtrasViewModel.SelectedGitcUpliftVersion))] // w14/nr (#274)
    [InlineData(typeof(ExtrasViewModel), nameof(ExtrasViewModel.UpliftLaunchpad))] // w14/nr (#274)
    [InlineData(typeof(ExtrasViewModel), nameof(ExtrasViewModel.SelectedDlss5ToolVersion))] // w14/nr-2 (#317)
    [InlineData(typeof(ExtrasViewModel), nameof(ExtrasViewModel.Dlss5ToolFoveated))] // w14/nr-2 (#276)
    [InlineData(typeof(ExtrasViewModel), nameof(ExtrasViewModel.Dlss5ToolVersionLabel))] // w14/nr-2 (#276)
    [InlineData(typeof(RuntimePanelViewModel), nameof(RuntimePanelViewModel.HdrProfileHint))]
    [InlineData(typeof(RuntimePanelViewModel), nameof(RuntimePanelViewModel.ShowHdrLaunchProfile))]
    [InlineData(typeof(OptionItem), nameof(OptionItem.Display))]
    [InlineData(typeof(UpdatesViewModel), nameof(UpdatesViewModel.CanUpdateAll))]
    [InlineData(typeof(MainWindowViewModel), nameof(MainWindowViewModel.CanRemoveFromRhiAny))] // w14/layouts-a: Management › Remove from RHI
    [InlineData(typeof(ProxyComponentDialogViewModel), nameof(ProxyComponentDialogViewModel.ShowCancel))]
    // Dialogs moved out of the window's code-behind (epic #89): Views/Dialogs/*.axaml.
    [InlineData(typeof(DlssBatchDialogViewModel), nameof(DlssBatchDialogViewModel.CloseLabel))]
    [InlineData(typeof(DlssBatchGameRow), nameof(DlssBatchGameRow.IsChecked))]
    [InlineData(typeof(VersionChoice), nameof(VersionChoice.Selected))]
    [InlineData(typeof(RenoDxSettingsDialogViewModel), nameof(RenoDxSettingsDialogViewModel.Message))]
    [InlineData(typeof(RenoDxSettingRow), nameof(RenoDxSettingRow.SelectedIndex))]
    [InlineData(typeof(OptiScalerSettingsDialogViewModel), nameof(OptiScalerSettingsDialogViewModel.ShowCancel))]
    [InlineData(typeof(OptiScalerIniSetting), nameof(OptiScalerIniSetting.SelectedIndex))]
    [InlineData(typeof(AddGameDialogViewModel), nameof(AddGameDialogViewModel.Prefix))]
    [InlineData(typeof(EditGameDialogViewModel), nameof(EditGameDialogViewModel.BinaryDirectory))]
    [InlineData(typeof(CustomGamesReviewViewModel), nameof(CustomGamesReviewViewModel.Rows))] // #293 custom game folders' review
    [InlineData(typeof(CustomGameReviewRow), nameof(CustomGameReviewRow.ExeIndex))]
    [InlineData(typeof(CustomGameReviewRow), nameof(CustomGameReviewRow.Prefix))]
    [InlineData(typeof(MainWindowViewModel), nameof(MainWindowViewModel.CustomGamesNoticeText))]
    [InlineData(typeof(ShaderAddonsDialogViewModel), nameof(ShaderAddonsDialogViewModel.CanApply))]
    [InlineData(typeof(ShaderPackRow), nameof(ShaderPackRow.IsChecked))]
    [InlineData(typeof(ShaderPackFilesDialogViewModel), nameof(ShaderPackFilesDialogViewModel.Status))]
    [InlineData(typeof(SettingsDialogViewModel), nameof(SettingsDialogViewModel.Status))] // #296: the page is built in code; the status line stays a compiled binding
    // The ReShade profile section binds its panel (concern 12).
    [InlineData(typeof(ReShadeProfileViewModel), nameof(ReShadeProfileViewModel.ReShadeUpdateText))]
    public void MainWindow_BindingPaths_AreCompiledAgainstTheirDataType(Type dataType, string property)
        => Assert.Contains($"{dataType.FullName},{dataType.Assembly.GetName().Name}.{property}!Getter", CompiledAccessors);
}
