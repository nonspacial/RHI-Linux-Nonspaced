using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RHI.Core.Models;
using RHI.Desktop.Diagnostics;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.ViewModels;

/// <summary>A line of the Shaders/Add-ons dialog's lists: a heading or a tick box.</summary>
public abstract class CatalogItem : ObservableObject;

/// <summary>A category heading (shader packs) or a Shaders / Textures heading (a pack's files).</summary>
public sealed class CatalogHeading(string text) : CatalogItem
{
    public string Text { get; } = text;
}

/// <summary>
/// A shader pack: ticked when the game uses it; its Files button picks single shaders and textures, its Details link
/// (#351) opens the pack's repository. Locked (#349): a global pack of a "Global + Select" game, ticked and not changeable.
/// </summary>
public sealed partial class ShaderPackRow(ReShadeShaderPackInfo pack, bool isChecked, string tooltip, ShaderAddonsDialogViewModel dialog) : CatalogItem
{
    public ReShadeShaderPackInfo Pack { get; } = pack;
    public string Id => Pack.Id;
    public string DisplayName => Pack.DisplayName;
    public string Tooltip { get; } = tooltip;
    [ObservableProperty] private bool isChecked = isChecked;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanToggle))] private bool isLocked;
    public bool CanToggle => !IsLocked;
    public bool HasDetails => !string.IsNullOrWhiteSpace(Pack.RepositoryUrl);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task Files() => dialog.ShowFilesAsync(Pack);

    [RelayCommand]
    private void Details() => dialog.OpenDetails(Pack.RepositoryUrl);
}

/// <summary>
/// A ReShade add-on card (#351, upstream 2.9.6.8 <c>AddonPickerUi</c>): ticked when the game uses it; not changeable when
/// another component manages it (<see cref="IsEnabled"/>) or, in a "Global + Select" game (#349), when it is a global
/// add-on (<see cref="IsLocked"/>). Its category files it under a filter pill; search and the pill hide it.
/// </summary>
public sealed partial class AddonRow(string id, string label, bool isChecked, bool isEnabled, string tooltip) : CatalogItem
{
    public string Id { get; } = id;
    public string Label { get; } = label;
    public bool IsEnabled { get; } = isEnabled;
    public string Tooltip { get; } = tooltip;
    [ObservableProperty] private bool isChecked = isChecked;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanToggle))] private bool isLocked;
    [ObservableProperty] private bool isVisible = true;
    public bool CanToggle => IsEnabled && !IsLocked;

    /// <summary>The card's line under the name (the catalogue's description in the UI language).</summary>
    public string Description { get; init; } = "";
    public AddonCategory Category { get; init; } = AddonCategory.Utilities;
    /// <summary>The version badge ("v1.2", "Local"), or null.</summary>
    public string? Badge { get; init; }
    public bool HasBadge => !string.IsNullOrEmpty(Badge);
    /// <summary>x86, x64 or x86/x64.</summary>
    public string Architectures { get; init; } = "";
    public string? RepositoryUrl { get; init; }
    public bool HasDetails => !string.IsNullOrWhiteSpace(RepositoryUrl);
    internal Action<string?>? OpenDetailsAction { get; init; }

    [RelayCommand]
    private void Details() => OpenDetailsAction?.Invoke(RepositoryUrl);
}

/// <summary>One file of a shader pack (a shader or a texture): ticked = deployed.</summary>
public sealed partial class ShaderPackFileRow(ReShadeShaderPackFileInfo file) : CatalogItem
{
    public ReShadeShaderPackFileInfo File { get; } = file;
    public string DisplayPath => File.DisplayPath;
    [ObservableProperty] private bool isChecked = !file.IsExcluded;
}

/// <summary>
/// The Shaders/Add-ons dialog of the selected game (epic #89: was built in the window's code-behind): shader packs by
/// category and ReShade add-ons, Apply to the game, and the custom shader / add-on folders. The shader-profile panel
/// (#93) is the parity lane's control, hosted by the view through <see cref="TickedShaderIds"/> and
/// <see cref="TickShaders"/>.
/// </summary>
public sealed partial class ShaderAddonsDialogViewModel : ObservableObject
{
    private static string T(string key) => UiLocalizationService.Text(key);
    private static string TF(string key, params object?[] args) => UiLocalizationService.Format(key, args);

    private readonly Func<IReadOnlyList<string>, IReadOnlyList<string>, Task<ComponentOperationResult>> _apply;
    private readonly Func<string, (bool Opened, string? Error)> _openFolder;
    private readonly Func<ReShadeShaderPackInfo, Task> _showFiles;
    private readonly Action<string> _showMainStatus;

    /// <summary>
    /// The selected game's dialog. #179 layout B: with the shader and add-on choices wired, each tab starts with “Use the
    /// Global / Select / Global + Select / Off” and Apply saves that choice and brings the game to it.
    /// </summary>
    internal static ShaderAddonsDialogViewModel For(MainWindowViewModel shell, ShaderAddonManagerUiSnapshot snapshot,
        Func<string, (bool Opened, string? Error)> openFolder, Func<ReShadeShaderPackInfo, Task> showFiles)
        => new(snapshot, shell.SelectedGame?.Name ?? "", (shaders, addons) => shell.ReShadeProfile.ApplyShaderAddonManagerAsync(shaders, addons),
            openFolder, showFiles, line => shell.StatusText = line, shell.Parity,
            choices: shell.ReShadeProfile.SetChoicesFor(shell.SelectedGame),
            applyChoices: selection => shell.ReShadeProfile.ApplyShaderAddonChoicesAsync(selection));

    /// <summary>
    /// #179: the same dialog for the global shader set and add-ons (Settings → ReShade → Global shaders and
    /// add-ons…): no choice row; Save saves them and brings every game set to the global set up to date.
    /// </summary>
    internal static ShaderAddonsDialogViewModel ForGlobal(MainWindowViewModel shell, ShaderAddonManagerUiSnapshot snapshot,
        Func<string, (bool Opened, string? Error)> openFolder, Func<ReShadeShaderPackInfo, Task> showFiles)
        => new(snapshot, "", (shaders, addons) => shell.ReShadeProfile.ApplyGlobalSetsAsync(shaders, addons),
            openFolder, showFiles, line => shell.StatusText = line, shell.Parity, isGlobal: true,
            applyCancellable: (shaders, addons, token) => shell.ReShadeProfile.ApplyGlobalSetsAsync(shaders, addons, token));

    /// <param name="openFolder">Opens (creating) a folder; says whether it opened, and why not.</param>
    /// <param name="choices">#179: the game's choices (null: no choice row, Apply sends the ticked lists).</param>
    internal ShaderAddonsDialogViewModel(ShaderAddonManagerUiSnapshot snapshot, string gameName,
        Func<IReadOnlyList<string>, IReadOnlyList<string>, Task<ComponentOperationResult>> apply,
        Func<string, (bool Opened, string? Error)> openFolder, Func<ReShadeShaderPackInfo, Task> showFiles, Action<string> showMainStatus,
        ParityFeatures? parity = null, bool isGlobal = false, ShaderAddonSetChoices? choices = null,
        Func<ShaderAddonSetSelection, Task<ComponentOperationResult>>? applyChoices = null,
        Func<IReadOnlyList<string>, IReadOnlyList<string>, CancellationToken, Task<ComponentOperationResult>>? applyCancellable = null)
    {
        _apply = apply;
        _applyCancellable = applyCancellable;
        _applyChoices = applyChoices;
        _choices = isGlobal || applyChoices is null ? null : choices;
        _openFolder = openFolder;
        _showFiles = showFiles;
        _showMainStatus = showMainStatus;
        Snapshot = snapshot;
        Parity = parity;
        IsGlobal = isGlobal;
        WindowTitle = isGlobal ? T("Sets.GlobalDialogTitle") : $"Shaders/Add-ons — {gameName}";
        ApplyText = T(isGlobal ? "Sets.ApplyGlobal" : "Win.ApplySelectedGame");

        var selectedShaders = snapshot.SelectedShaderPackIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var shaderItems = new List<CatalogItem>();
        foreach (var group in snapshot.ShaderPacks.GroupBy(x => x.Category))
        {
            shaderItems.Add(new CatalogHeading(ShaderCategoryDisplay(group.Key).ToUpperInvariant()));
            foreach (var pack in group.OrderBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase))
            {
                var dependency = pack.Requires is { Count: > 0 } ? TF("Win.Requires", string.Join(", ", pack.Requires)) : "";
                shaderItems.Add(new ShaderPackRow(pack, selectedShaders.Contains(pack.Id),
                    $"{CatalogDescription(pack.Description, pack.DisplayName, shaderPack: true)}{dependency}\nID: {pack.Id}", this));
            }
        }
        ShaderItems = shaderItems;

        var selectedAddons = snapshot.SelectedAddonIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        // #360: BFI Presenter is installed per game from Extras › Motion Clarity, never from this list (kept where chosen before).
        Addons = snapshot.Addons.Where(x => !ReShadeAddonManagerService.PickerHiddenIds.Contains(x.Id) || selectedAddons.Contains(x.Id))
            .OrderBy(x => x.ManagedByComponent).ThenBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(addon =>
            {
                var arch = $"{(addon.Supports32Bit ? "x86" : "")}{(addon.Supports32Bit && addon.Supports64Bit ? "/" : "")}{(addon.Supports64Bit ? "x64" : "")}";
                var label = addon.ManagedByComponent
                    ? TF("Win.ComponentManaged", addon.DisplayName)
                    : addon.IsCustom ? TF("Win.Custom2", addon.DisplayName) : addon.DisplayName;
                return new AddonRow(addon.Id, label, selectedAddons.Contains(addon.Id), !addon.ManagedByComponent,
                    TF("Win.ArchitecturesID", CatalogDescription(addon.Description, addon.DisplayName, shaderPack: false), arch, addon.Id))
                {
                    Description = CatalogDescription(addon.Description, addon.DisplayName, shaderPack: false),
                    Category = AddonCategories.Of(addon),
                    Badge = addon.IsCustom ? Language.L("Local") : addon.Version,
                    Architectures = arch,
                    RepositoryUrl = addon.RepositoryUrl,
                    OpenDetailsAction = OpenDetails,
                };
            }).ToArray();
        AddonSections = BuildAddonSections(Addons);
        AddonFilters = BuildAddonFilters();
        foreach (var row in Addons) row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AddonRow.IsChecked)) RefreshAddonFilter(); };

        status = TF("Win.CatalogManagedShaderPackSLocal", snapshot.ShaderPacks.Count(x => !x.IsCustom), snapshot.Addons.Count);

        if (_choices is { } c)
        {
            // Choose starts from the game's own list; a game that never had one starts from what it gets now (upstream).
            // #349: a Global + Select game's own list is its extras, the global set shown beside them.
            _ownShaders = c.OwnShaders.Count > 0 || c.ShaderMode is ShaderAddonMode.Select or ShaderAddonMode.GlobalSelect ? c.OwnShaders : c.GlobalShaders;
            _ownAddons = c.OwnAddons.Count > 0 || c.AddonMode is ShaderAddonMode.Select or ShaderAddonMode.GlobalSelect ? c.OwnAddons : c.GlobalAddons;
            _keptShaders = c.OwnShaders;
            _keptAddons = c.OwnAddons;
            shaderMode = c.ShaderMode;
            addonMode = c.AddonMode;
            ShowModeTicks(ShaderAddonSetPart.Shaders);
            ShowModeTicks(ShaderAddonSetPart.Addons);
        }
        RefreshAddonFilter();
    }

    // ── #179 layout B: each tab's choice ──────────────────────────────────────────────────────────────────────

    private readonly Func<ShaderAddonSetSelection, Task<ComponentOperationResult>>? _applyChoices;
    private readonly ShaderAddonSetChoices? _choices;
    private IReadOnlyList<string> _ownShaders = [];
    private IReadOnlyList<string> _ownAddons = [];
    // Review S3/S5: the game's own picks as this dialog has them now: the saved ones when it opens (never the global set a
    // Global game starts its Select list from), then whatever the user left ticked when leaving Select or Global + Select.
    // A locked (global) row counts as the game's own only when it is here.
    private IReadOnlyList<string> _keptShaders = [];
    private IReadOnlyList<string> _keptAddons = [];

    /// <summary>The Shader packs tab starts with the choice row (a game's dialog with the choices wired).</summary>
    public bool HasShaderChoice => _choices is not null;
    /// <summary>The ReShade add-ons tab starts with the choice row (not while the No Addons build holds the add-ons).</summary>
    public bool HasAddonChoice => _choices is { AddonsHeld: false };

    [ObservableProperty] private ShaderAddonMode shaderMode;
    [ObservableProperty] private ShaderAddonMode addonMode;

    public bool ShaderUseGlobal { get => ShaderMode == ShaderAddonMode.Global; set { if (value) ShaderMode = ShaderAddonMode.Global; } }
    public bool ShaderChoose { get => ShaderMode == ShaderAddonMode.Select; set { if (value) ShaderMode = ShaderAddonMode.Select; } }
    /// <summary>#349 (upstream 2.9.6.10 "Global + Select"): the global set (greyed, followed) plus this game's extras.</summary>
    public bool ShaderGlobalSelect { get => ShaderMode == ShaderAddonMode.GlobalSelect; set { if (value) ShaderMode = ShaderAddonMode.GlobalSelect; } }
    public bool ShaderNone { get => ShaderMode == ShaderAddonMode.Off; set { if (value) ShaderMode = ShaderAddonMode.Off; } }
    public bool AddonUseGlobal { get => AddonMode == ShaderAddonMode.Global; set { if (value) AddonMode = ShaderAddonMode.Global; } }
    public bool AddonChoose { get => AddonMode == ShaderAddonMode.Select; set { if (value) AddonMode = ShaderAddonMode.Select; } }
    public bool AddonGlobalSelect { get => AddonMode == ShaderAddonMode.GlobalSelect; set { if (value) AddonMode = ShaderAddonMode.GlobalSelect; } }
    public bool AddonNone { get => AddonMode == ShaderAddonMode.Off; set { if (value) AddonMode = ShaderAddonMode.Off; } }

    /// <summary>The pack list (and the shader profiles) can be ticked: always, except a game's tab on the global set or None.</summary>
    public bool ShadersEditable => !HasShaderChoice || ShaderMode is ShaderAddonMode.Select or ShaderAddonMode.GlobalSelect;
    /// <summary>As <see cref="ShadersEditable"/>, for the add-on list.</summary>
    public bool AddonsEditable => !HasAddonChoice || AddonMode is ShaderAddonMode.Select or ShaderAddonMode.GlobalSelect;

    /// <summary>The line under the choice (or, in the global dialog, what the list is).</summary>
    public string ShaderHint => IsGlobal ? T("Sets.GlobalShadersHint") : !HasShaderChoice ? "" : T(ShaderMode switch
    {
        ShaderAddonMode.Global => "Sets.ShadersGlobalHint",
        ShaderAddonMode.Select => "Sets.ShadersChooseHint",
        ShaderAddonMode.GlobalSelect => "Sets.ShadersGlobalSelectHint",
        _ => "Sets.ShadersNoneHint",
    });
    public string AddonHint => IsGlobal ? T("Sets.GlobalAddonsHint") : !HasAddonChoice ? "" : T(AddonMode switch
    {
        ShaderAddonMode.Global => "Sets.AddonsGlobalHint",
        ShaderAddonMode.Select => "Sets.AddonsChooseHint",
        ShaderAddonMode.GlobalSelect => "Sets.AddonsGlobalSelectHint",
        _ => "Sets.AddonsNoneHint",
    });
    public bool ShowShaderHint => IsGlobal || HasShaderChoice;
    public bool ShowAddonHint => IsGlobal || HasAddonChoice;

    /// <summary>Review minor 4: the game's files lag behind its choice (a cancelled or skipped update); Apply catches up.</summary>
    public bool ShadersBehind => _choices is { ShadersBehind: true };
    public bool AddonsBehind => HasAddonChoice && _choices!.AddonsBehind;

    partial void OnShaderModeChanged(ShaderAddonMode oldValue, ShaderAddonMode newValue)
    {
        if (oldValue is ShaderAddonMode.Select or ShaderAddonMode.GlobalSelect) _keptShaders = _ownShaders = OwnTickedShaderIds();
        ShowModeTicks(ShaderAddonSetPart.Shaders);
        foreach (var name in new[] { nameof(ShaderUseGlobal), nameof(ShaderChoose), nameof(ShaderGlobalSelect), nameof(ShaderNone), nameof(ShadersEditable), nameof(ShaderHint) })
            OnPropertyChanged(name);
    }

    partial void OnAddonModeChanged(ShaderAddonMode oldValue, ShaderAddonMode newValue)
    {
        if (oldValue is ShaderAddonMode.Select or ShaderAddonMode.GlobalSelect) _keptAddons = _ownAddons = OwnTickedAddonIds();
        ShowModeTicks(ShaderAddonSetPart.Addons);
        foreach (var name in new[] { nameof(AddonUseGlobal), nameof(AddonChoose), nameof(AddonGlobalSelect), nameof(AddonNone), nameof(AddonsEditable), nameof(AddonHint) })
            OnPropertyChanged(name);
    }

    // The list shows what the choice gives: the global set (read-only), the game's own list, the global set locked plus the
    // game's extras (#349 Global + Select), or nothing.
    private void ShowModeTicks(ShaderAddonSetPart part)
    {
        if (_choices is not { } c) return;
        if (part == ShaderAddonSetPart.Shaders)
        {
            var globalSelect = ShaderMode == ShaderAddonMode.GlobalSelect;
            foreach (var row in Packs) row.IsLocked = globalSelect && c.GlobalShaders.Contains(row.Id, StringComparer.OrdinalIgnoreCase);
            TickShaders((ShaderMode switch
            {
                ShaderAddonMode.Global => c.GlobalShaders,
                ShaderAddonMode.Select => _ownShaders,
                ShaderAddonMode.GlobalSelect => c.GlobalShaders.Concat(_ownShaders).ToArray(),
                _ => Array.Empty<string>(),
            }).ToArray());
        }
        else if (HasAddonChoice)
        {
            var globalSelect = AddonMode == ShaderAddonMode.GlobalSelect;
            var ids = AddonMode switch
            {
                ShaderAddonMode.Global => c.GlobalAddons,
                ShaderAddonMode.Select => _ownAddons,
                ShaderAddonMode.GlobalSelect => c.GlobalAddons.Concat(_ownAddons).ToArray(),
                _ => Array.Empty<string>(),
            };
            foreach (var row in Addons.Where(row => row.IsEnabled))
            {
                row.IsLocked = globalSelect && c.GlobalAddons.Contains(row.Id, StringComparer.OrdinalIgnoreCase);
                row.IsChecked = ids.Contains(row.Id, StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    private IReadOnlyList<string> TickedAddonIds() => Addons.Where(row => row.IsEnabled && row.IsChecked).Select(row => row.Id).ToArray();

    // The game's own picks (what Global + Select saves): the ticked rows that are not locked global ones, plus its saved
    // picks the global set now also has (review S3: they stay the game's own, so removing them from the global set later
    // leaves them in the game).
    private IReadOnlyList<string> OwnTickedShaderIds()
        => Packs.Where(row => row.IsChecked && (!row.IsLocked || SavedOwn(_keptShaders, row.Id))).Select(row => row.Id).ToArray();
    private IReadOnlyList<string> OwnTickedAddonIds()
        => Addons.Where(row => row.IsEnabled && row.IsChecked && (!row.IsLocked || SavedOwn(_keptAddons, row.Id)))
            .Select(row => row.Id).ToArray();

    // A locked (global) row counts as the game's own only when the dialog's kept list has it.
    private static bool SavedOwn(IReadOnlyList<string>? saved, string id) => saved?.Contains(id, StringComparer.OrdinalIgnoreCase) == true;

    public string WindowTitle { get; }
    /// <summary>#179: the global set and add-ons rather than a game's.</summary>
    public bool IsGlobal { get; }
    /// <summary>w14/layouts-a (#303): the tab shown (0 shader packs, 1 add-ons): the top bar's Global Shaders / Global Addons.</summary>
    public int SelectedTabIndex { get; set; }
    /// <summary>The Apply button's label (a game, or Save for the global set).</summary>
    public string ApplyText { get; }
    public ShaderAddonManagerUiSnapshot Snapshot { get; }
    /// <summary>The shader-profile panel's features (#93, hosted by the view); null hides the panel.</summary>
    public ParityFeatures? Parity { get; }
    public IReadOnlyList<CatalogItem> ShaderItems { get; }
    public bool HasShaderItems => ShaderItems.Count > 0;
    public IReadOnlyList<AddonRow> Addons { get; }
    [ObservableProperty] private string status;
    [ObservableProperty] private bool canApply = true;

    // w7 follow-up B16 (shader-sets re-review nit 6): the global Save's batch runs from this dialog, modal over modal
    // Settings, where the main window's busy overlay (and its Cancel) cannot be reached; the dialog's own Cancel stops the
    // batch between games, as the overlay's would.
    private readonly Func<IReadOnlyList<string>, IReadOnlyList<string>, CancellationToken, Task<ComponentOperationResult>>? _applyCancellable;
    private CancellationTokenSource? _saveCancel;

    /// <summary>The dialog's Cancel is shown: the global Save is running.</summary>
    [ObservableProperty] private bool canCancelSave;

    [RelayCommand]
    private void CancelSave()
    {
        if (_saveCancel is not { } running) return;
        running.Cancel();
        CanCancelSave = false;
    }

    private IEnumerable<ShaderPackRow> Packs => ShaderItems.OfType<ShaderPackRow>();

    /// <summary>The ticked shader packs (the shader-profile panel saves these).</summary>
    public IReadOnlyCollection<string> TickedShaderIds() => Packs.Where(row => row.IsChecked).Select(row => row.Id).ToArray();

    /// <summary>Ticks exactly these packs (a shader profile was loaded).</summary>
    public void TickShaders(IReadOnlyCollection<string> ids)
    {
        foreach (var row in Packs) row.IsChecked = row.IsLocked || ids.Contains(row.Id, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Applies the ticked packs and add-ons (an add-on another component manages is never sent).</summary>
    [RelayCommand]
    private Task Apply() => UiExceptionGuard.RunAsync(async () =>
    {
        CanApply = false;
        try
        {
            var shaders = TickedShaderIds().ToArray();
            var addons = TickedAddonIds();
            Status = TF("Win.ApplyingShaderPackSAddS", shaders.Length, addons.Count);
            ComponentOperationResult result;
            if (_choices is not null && _applyChoices is not null)
                result = await _applyChoices(new ShaderAddonSetSelection(ShaderMode,
                    ShaderMode == ShaderAddonMode.GlobalSelect ? OwnTickedShaderIds() : shaders,
                    HasAddonChoice ? AddonMode : null,
                    HasAddonChoice && AddonMode == ShaderAddonMode.GlobalSelect ? OwnTickedAddonIds() : addons));
            else if (_applyCancellable is not null)
            {
                using var cancel = new CancellationTokenSource();
                _saveCancel = cancel;
                CanCancelSave = true;
                try { result = await _applyCancellable(shaders, addons, cancel.Token); }
                finally { _saveCancel = null; CanCancelSave = false; }
            }
            else
                result = await _apply(shaders, addons);
            Status = UiLocalizationService.Present(result.Message);
        }
        finally
        {
            CanApply = true;
        }
    }, "ShadersAddons_Click");

    [RelayCommand]
    private void OpenCustomShaders()
    {
        if (_openFolder(Snapshot.CustomShaderRoot) is (false, var error)) Status = ErrorLineText.CustomShadersNotOpened(error);
    }

    [RelayCommand]
    private void OpenCustomAddons()
    {
        if (_openFolder(Snapshot.CustomAddonRoot) is (false, var error)) Status = ErrorLineText.CustomAddonsNotOpened(error);
    }

    /// <summary>#351: a Details link (a pack's or add-on's repository page) opens in the browser; a failure is the status line.</summary>
    internal void OpenDetails(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!OpenLink(url, out var error)) Status = TF("Parity.LinkNotOpened", UiLocalizationService.Present(error));
    }

    /// <summary>Test seam: opens a link (the desktop's browser otherwise).</summary>
    internal OpenLinkHandler OpenLink { get; set; } = (string url, out string? error) => RHI.Platform.Linux.Paths.LinuxDesktopOpener.TryOpenUri(url, out error);

    internal delegate bool OpenLinkHandler(string url, out string? error);

    internal async Task ShowFilesAsync(ReShadeShaderPackInfo pack)
    {
        try { await _showFiles(pack); }
        catch (Exception ex) { _showMainStatus(TF("Win.CouldNotOpenFiles", pack.DisplayName, UiLocalizationService.Present(ex.Message))); }
    }

    internal static string ShaderCategoryDisplay(string category) => category switch
    {
        "Essential" => T("Win.Essential"),
        "Recommended" => T("Win.Recommended"),
        "Custom" => T("Win.Custom"),
        _ => T("Win.Extra")
    };

    internal static string CatalogDescription(string? description, string displayName, bool shaderPack)
    {
        if (string.IsNullOrWhiteSpace(description))
            return shaderPack
                ? TF("Win.ReShadeShaderPack", displayName)
                : TF("Win.ReShadeAdd", displayName);

        var presented = UiLocalizationService.Present(description);
        if (UiLocalizationService.CurrentLanguage == "pt-BR" && string.Equals(presented, description, StringComparison.Ordinal))
            return shaderPack
                ? TF("Win.ReShadeShaderPack", displayName)
                : TF("Win.ReShadeAdd", displayName);
        return presented;
    }
}

/// <summary>
/// A shader pack's Files dialog (epic #89: was built in the window's code-behind): every shader and texture of the pack,
/// ticked = deployed; Save stores the unticked ones as excluded for future syncs and closes, a refused save stays open.
/// </summary>
public sealed partial class ShaderPackFilesDialogViewModel : ObservableObject
{
    private static string T(string key) => UiLocalizationService.Text(key);
    private static string TF(string key, params object?[] args) => UiLocalizationService.Format(key, args);

    private readonly string _packId;
    private readonly Func<string, IReadOnlyList<string>, string?> _save;

    /// <param name="save">Saves the excluded selectors; returns why it was not saved, or null.</param>
    internal ShaderPackFilesDialogViewModel(ReShadeShaderPackInfo pack, IReadOnlyList<ReShadeShaderPackFileInfo> files,
        Func<string, IReadOnlyList<string>, string?> save)
    {
        _packId = pack.Id;
        _save = save;
        DisplayName = pack.DisplayName;
        WindowTitle = TF("Win.ShaderTexturesTitle", pack.DisplayName);
        Note = files.Count == 0 ? T("Win.NoUsableShaderTextureWasFound") : T("Win.CheckedDeployedUncheckedRemainsExcludedFuture");
        var items = new List<CatalogItem>();
        foreach (var group in files.GroupBy(x => x.IsTexture ? T("Win.Textures") : "Shaders"))
        {
            items.Add(new CatalogHeading(group.Key));
            items.AddRange(group.OrderBy(x => x.DisplayPath, StringComparer.OrdinalIgnoreCase).Select(file => new ShaderPackFileRow(file)));
        }
        Items = items;
        CanSave = files.Count > 0;
    }

    public string WindowTitle { get; }
    public string DisplayName { get; }
    public string Note { get; }
    public IReadOnlyList<CatalogItem> Items { get; }
    public bool CanSave { get; }
    [ObservableProperty] private string? status;

    public event Action? CloseRequested;

    [RelayCommand]
    private void Save()
    {
        var rows = Items.OfType<ShaderPackFileRow>().ToArray();
        var excluded = rows.Where(row => !row.IsChecked).Select(row => row.File.Selector).ToArray();
        if (_save(_packId, excluded) is { } notSaved)
        {
            Status = notSaved; // keep the dialog open: nothing was saved
            return;
        }
        Status = TF("Win.SelectionSavedActiveFileS", rows.Length - excluded.Length, rows.Length);
        CloseRequested?.Invoke();
    }
}
