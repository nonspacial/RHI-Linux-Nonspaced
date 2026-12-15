using Avalonia.Controls;
using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;

namespace RHI.Desktop.Views;

/// <summary>
/// #331 (upstream 2.9.6 <c>AddUpdateAllSection</c> / <c>AddUpdateAllRow</c>): a component ⚙'s Update All row, Include or
/// Exclude, for the selected game. Greyed, with the reason, when Settings › General › Updates leaves the component out for
/// every game.
/// </summary>
internal static class UpdateAllCogRow
{
    private static string T(string key) => UiLocalizationService.Text(key);

    /// <summary>An "Updates" section with the row; nothing when Update All never updates <paramref name="kind"/>.</summary>
    public static ComboBox? AddSection(CogDialog cog, MainWindowViewModel vm, ManagedComponentKind kind)
    {
        if (vm.UpdateAllRow(kind) is null) return null;
        cog.AddSection(T("Updates"));
        return Add(cog, vm, kind);
    }

    /// <summary>The row in the open section; nothing when Update All never updates <paramref name="kind"/>.</summary>
    public static ComboBox? Add(CogDialog cog, MainWindowViewModel vm, ManagedComponentKind kind)
    {
        if (vm.UpdateAllRow(kind) is not { } row) return null;
        string[] items = [T("Include"), T("Exclude")];
        return cog.AddCombo(T("Update All"), row.Help, items, row.Included ? 0 : 1, i =>
        {
            var line = vm.SetUpdateAll(kind, include: i == 0);
            var saved = vm.UpdateAllRow(kind) is { } now && now.Included == (i == 0);
            cog.SetResult(saved, line);
            return saved;
        }, isEnabled: !row.OffForEveryGame, name: "UpdateAll" + kind);
    }
}
