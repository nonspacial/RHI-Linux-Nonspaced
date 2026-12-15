using Avalonia.Controls;
using Avalonia.Interactivity;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Views;

/// <summary>w14/ui-settings (#297): the ⚙ of a component with nothing to set (upstream 2.9.0: DOF Fix) says so.</summary>
public sealed partial class MainWindow
{
    private void EmptySettings_Click(object? sender, RoutedEventArgs e) => RunUiSafe(()
        => sender is Button { DataContext: ComponentRowViewModel { HasEmptySettings: true } row } && DataContext is MainWindowViewModel vm
            ? ShowFittedDialogAsync(EmptyCog(vm, row.Name, row.Kind).Build(height: 320))
            : Task.CompletedTask);

    /// <summary>
    /// A ⚙ with nothing of its own to set (DOF Fix, ASI Loader): it says so, and (w15 review S3, #331) has the component's
    /// Update All row, as every component ⚙.
    /// </summary>
    internal static CogDialog EmptyCog(MainWindowViewModel vm, string name, RHI.Core.Models.ManagedComponentKind kind)
    {
        var cog = new CogDialog(name, vm.SelectedGame?.Name);
        cog.AddEmpty();
        UpdateAllCogRow.AddSection(cog, vm, kind);
        return cog;
    }

    /// <summary>w14/layouts-a (#297 owner decision): ASI Loader's ⚙ has nothing to set (upstream 2.9.0 BuildUalRow).</summary>
    private void AsiLoaderSettings_Click(object? sender, RoutedEventArgs e) => RunUiSafe(()
        => DataContext is MainWindowViewModel vm
            ? ShowFittedDialogAsync(EmptyCog(vm, ExtrasViewModel.UalCogName, RHI.Core.Models.ManagedComponentKind.UltimateAsiLoader).Build(height: 320))
            : Task.CompletedTask);
}
