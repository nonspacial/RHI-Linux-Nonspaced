using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;

namespace RHI.Desktop.ViewModels;

/// <summary>#351 (upstream 2.9.6.8 <c>AddonPickerUi</c>): the add-on picker's categories, in upstream's order.</summary>
public enum AddonCategory { HdrDisplay, ShaderToggling, Capture, ThreeDVrDepth, Utilities, Custom }

/// <summary>#351: upstream's rule for which category an add-on is filed under, and the category labels.</summary>
public static class AddonCategories
{
    /// <summary>Upstream's English labels (translated through the language files).</summary>
    public static string Label(AddonCategory category) => Language.L(category switch
    {
        AddonCategory.HdrDisplay => "HDR & Display",
        AddonCategory.ShaderToggling => "Shader Toggling (REST)",
        AddonCategory.Capture => "Capture & Screenshots",
        AddonCategory.ThreeDVrDepth => "3D, VR & Depth",
        AddonCategory.Custom => "Custom Addons",
        _ => "Utilities & Input",
    });

    /// <summary>Upstream <c>AddonPickerUi.Categorize</c>, by the add-on's id and name.</summary>
    public static AddonCategory Of(ReShadeAddonCatalogItem addon)
    {
        if (addon.IsCustom || addon.Id.StartsWith("custom-", StringComparison.OrdinalIgnoreCase)) return AddonCategory.Custom;
        var id = addon.Id;
        var name = addon.DisplayName;
        bool Id(string part) => id.Contains(part, StringComparison.OrdinalIgnoreCase);
        bool Name(string part) => name.Contains(part, StringComparison.OrdinalIgnoreCase);
        if (Id("rest") || Name("ShaderToggler") || Name("(REST")) return AddonCategory.ShaderToggling;
        if (id.StartsWith("renodx-", StringComparison.OrdinalIgnoreCase) || Id("hdr") || Id("bfi") || Name("RenoDX") || Name("HDR")
            || Name("DLSS Fix") || Name("BFI ") || Name("Swap chain"))
            return AddonCategory.HdrDisplay;
        if (Id("screenshot") || Name("Screenshot") || Name("Capture") || Name("OBS ")) return AddonCategory.Capture;
        if (Id("depth") || Name("Depth") || Name("3DGameBridge") || Name("VR Enhancer")) return AddonCategory.ThreeDVrDepth;
        return AddonCategory.Utilities;
    }
}

/// <summary>#351: one category of the add-on picker: its heading ("HDR &amp; Display  (1 / 4)") and its cards.</summary>
public sealed partial class AddonSection(AddonCategory category, IReadOnlyList<AddonRow> cards) : ObservableObject
{
    public AddonCategory Category { get; } = category;
    public IReadOnlyList<AddonRow> Cards { get; } = cards;
    [ObservableProperty] private string heading = "";
    [ObservableProperty] private bool isVisible = true;
}

/// <summary>#351: a filter pill (All, Enabled (n), or a category).</summary>
public sealed partial class AddonFilterPill(string key, string label, ShaderAddonsDialogViewModel dialog) : ObservableObject
{
    public string Key { get; } = key;
    [ObservableProperty] private string label = label;
    [ObservableProperty] private bool isActive;

    [RelayCommand]
    private void Select() => dialog.AddonFilter = Key;
}

public sealed partial class ShaderAddonsDialogViewModel
{
    internal const string FilterAll = "all";
    internal const string FilterEnabled = "enabled";

    /// <summary>The add-on cards by category, enabled ones first and then by name (upstream's order).</summary>
    public IReadOnlyList<AddonSection> AddonSections { get; private set; } = [];

    /// <summary>The filter pills: All, Enabled, then each category the catalogue has.</summary>
    public IReadOnlyList<AddonFilterPill> AddonFilters { get; private set; } = [];

    /// <summary>The add-on search box (name, description or category).</summary>
    [ObservableProperty] private string addonSearch = "";

    /// <summary>The active pill's key.</summary>
    [ObservableProperty] private string addonFilter = FilterAll;

    /// <summary>"3 of 12 enabled".</summary>
    [ObservableProperty] private string addonSummary = "";

    /// <summary>Nothing matches the search and the pill.</summary>
    [ObservableProperty] private bool noAddonMatches;

    partial void OnAddonSearchChanged(string value) => RefreshAddonFilter();
    partial void OnAddonFilterChanged(string value) => RefreshAddonFilter();

    private IReadOnlyList<AddonSection> BuildAddonSections(IReadOnlyList<AddonRow> rows)
        => rows.GroupBy(row => row.Category).OrderBy(group => group.Key)
            .Select(group => new AddonSection(group.Key, group
                .OrderByDescending(row => row.IsChecked).ThenBy(row => row.Label, StringComparer.OrdinalIgnoreCase).ToArray()))
            .ToArray();

    private IReadOnlyList<AddonFilterPill> BuildAddonFilters()
    {
        var pills = new List<AddonFilterPill>
        {
            new(FilterAll, Language.L("All"), this),
            new(FilterEnabled, Language.L("Enabled"), this),
        };
        pills.AddRange(AddonSections.Select(section => new AddonFilterPill(section.Category.ToString(), AddonCategories.Label(section.Category), this)));
        return pills;
    }

    /// <summary>Shows the cards the pill and the search let through, and refreshes the counts (upstream <c>ApplyFilter</c>).</summary>
    internal void RefreshAddonFilter()
    {
        var query = AddonSearch?.Trim() ?? "";
        var enabled = Addons.Count(row => row.IsChecked);
        var visible = 0;
        foreach (var section in AddonSections)
        {
            var label = AddonCategories.Label(section.Category);
            var sectionVisible = 0;
            foreach (var row in section.Cards)
            {
                var pill = AddonFilter switch
                {
                    FilterAll => true,
                    FilterEnabled => row.IsChecked,
                    _ => section.Category.ToString() == AddonFilter,
                };
                var match = query.Length == 0
                            || row.Label.Contains(query, StringComparison.OrdinalIgnoreCase)
                            || row.Description.Contains(query, StringComparison.OrdinalIgnoreCase)
                            || label.Contains(query, StringComparison.OrdinalIgnoreCase);
                row.IsVisible = pill && match;
                if (row.IsVisible) sectionVisible++;
            }
            var sectionEnabled = section.Cards.Count(row => row.IsChecked);
            section.Heading = sectionEnabled > 0 ? $"{label}  ({sectionEnabled} / {section.Cards.Count})" : $"{label}  ({section.Cards.Count})";
            section.IsVisible = sectionVisible > 0;
            visible += sectionVisible;
        }
        foreach (var pill in AddonFilters)
        {
            pill.IsActive = pill.Key == AddonFilter;
            if (pill.Key == FilterEnabled) pill.Label = enabled > 0 ? Language.L("Enabled ({0})", enabled) : Language.L("Enabled");
        }
        AddonSummary = Language.L("{0} of {1} enabled", enabled, Addons.Count);
        NoAddonMatches = visible == 0;
    }
}
