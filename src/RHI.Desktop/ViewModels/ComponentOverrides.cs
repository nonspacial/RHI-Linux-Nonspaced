using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;

namespace RHI.Desktop.ViewModels;

/// <summary>
/// #331 (upstream 2.9.6 "What Game Overrides' summary used to list now shows where it belongs"): a component's overrides for
/// one game, in upstream's order — the DLL name it is installed as (ReShade, OptiScaler: upstream 2.9.6.4 shows it always),
/// the ReShade channel when it is not Settings' default, then "not in Update All".
/// </summary>
public static class ComponentOverrides
{
    public static IReadOnlyList<string> For(ManagedComponent component, LinuxDeploymentRecord? record, string? reShadeChannel, string defaultReShadeChannel)
    {
        var items = new List<string>();
        if (component.Availability is ComponentAvailability.Installed or ComponentAvailability.UpdateAvailable && component.ManagedByRhi)
        {
            if (component.Kind is ManagedComponentKind.ReShade or ManagedComponentKind.OptiScaler && record?.WineOverride is { DllName.Length: > 0 } wine)
                items.Add(wine.DllName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? wine.DllName : wine.DllName + ".dll");
            if (component.Kind == ManagedComponentKind.ReShade && !string.IsNullOrWhiteSpace(reShadeChannel)
                && !string.Equals(reShadeChannel, defaultReShadeChannel, StringComparison.OrdinalIgnoreCase))
                items.Add(OptionLists.ReShadeChannel.Display(reShadeChannel));
        }
        if (component.UpdateExclusion == UpdateExclusion.ThisGame && component.Kind is not (ManagedComponentKind.Dlss or ManagedComponentKind.Streamline))
            items.Add(UiLocalizationService.Text("not in Update All"));
        return items;
    }
}

public partial class MainWindowViewModel
{
    /// <summary>A component row of the selected game, with its overrides in brackets after its version (#331).</summary>
    private ComponentRowViewModel Row(ManagedComponent item)
    {
        if (SelectedGame is not { } game) return new ComponentRowViewModel(item, ManageComponentCommand);
        var record = _deploymentRecords.FindAll(game).FirstOrDefault(r => r.Component == item.Kind);
        var channel = item.Kind == ManagedComponentKind.ReShade ? _managedComponents.GetReShadeOptions(game).Channel.ToString() : null;
        return new ComponentRowViewModel(item, ManageComponentCommand) { Overrides = ComponentOverrides.For(item, record, channel, _settings.ReShadeChannel) };
    }
}
