using CommunityToolkit.Mvvm.ComponentModel;
using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Core.Deployment;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Overlay;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.ViewModels;

/// <summary>
/// w15/overlay (#315): what the RHI overlay's key is doing, for Settings › Overlay &amp; Achievements › RHI overlay (upstream
/// UpdateRhiOverlayStatus): off, held (and by which desktop service, with the key the desktop shows), or refused and why.
/// The window's overlay code (MainWindow.Overlay.cs) sets it after each registration.
/// </summary>
public sealed partial class RhiOverlayState : ObservableObject
{
    /// <summary>The key is held (or only let go for now because a game with the overlay off is in front: passthrough).</summary>
    [ObservableProperty] private bool keyActive;
    /// <summary>The last registration's answer (null before the first, or with the overlay off).</summary>
    [ObservableProperty] private ShortcutResult? result;
    /// <summary>The overlay is open now.</summary>
    [ObservableProperty] private bool isOpen;

    /// <summary>Raised when Settings changed something the overlay must follow (on / off, key, controller).</summary>
    public event Action? SettingChanged;

    internal void RaiseSettingChanged() => SettingChanged?.Invoke();

    /// <summary>
    /// The status line under the card, upstream's three sentences ("The overlay is off." / "Press {0} in a game to open the
    /// overlay." / "Another program is using {0}. Pick a different key."), with the Linux reasons for a refusal.
    /// </summary>
    public string StatusFor(LinuxAppSettings settings, out bool warn)
    {
        warn = false;
        var key = OverlayKey.Parse(settings.RhiOverlayHotkey) ?? OverlayKey.Default;
        if (!settings.RhiOverlayOn) return Language.L("The overlay is off.");
        if (KeyActive)
        {
            var shown = Result?.DesktopKey is { Length: > 0 } desktopKey ? desktopKey : key.Display();
            return Language.L("Press {0} in a game to open the overlay.", shown);
        }
        warn = true;
        var pad = settings.RhiOverlayController ? " " + UiLocalizationService.Text("Ov.PadStillWorks") : "";
        return Result?.Refusal switch
        {
            null => UiLocalizationService.Text("Ov.KeyWaiting"),
            ShortcutRefusal.Taken => Language.L("Another program is using {0}. Pick a different key.", key.Display()) + pad,
            ShortcutRefusal.Declined => UiLocalizationService.Text("Ov.KeyDeclined") + pad,
            ShortcutRefusal.NotAKey => Language.L("Use the key with Ctrl or Alt (or Shift with an F key), so games and other programs still get the key on its own."),
            ShortcutRefusal.NoDesktopSupport => UiLocalizationService.Text("Ov.KeyNoDesktop") + pad,
            _ => UiLocalizationService.Text("Ov.KeyFailed") + pad,
        };
    }
}

// w15/overlay (#315, upstream MainViewModel.Settings "RHI overlay per game"): the per-game off switch in the game's ⚙, kept in
// the library file by the game's key (it follows the game across moves, as favourite and hidden).
public partial class MainWindowViewModel
{
    /// <summary>The overlay's key and open state, for Settings and the window.</summary>
    public RhiOverlayState Overlay { get; } = new();

    /// <summary>Opens the desktop's shortcut settings for RHI (set by the window while the portal holds the key).</summary>
    internal Func<Task<bool>>? OpenDesktopShortcuts { get; set; }

    internal Task<bool> OpenDesktopShortcutsAsync() => OpenDesktopShortcuts?.Invoke() ?? Task.FromResult(false);

    /// <summary>The library's games (the overlay matches the window in front against them). Call on the UI thread.</summary>
    internal IReadOnlyList<DetectedGame> OverlayLibraryGames => _library.AllGames.ToArray();

    /// <summary>The overlay's settings as saved (Settings › Overlay &amp; Achievements › RHI overlay).</summary>
    internal LinuxAppSettings OverlaySettings => _settings;

    /// <summary>True when the RHI overlay is switched off for this game (the game's ⚙ › Overlay and display).</summary>
    public bool IsOverlayDisabled(DetectedGame game)
        => _libraryState.OverlayDisabledGames?.Contains(LinuxGameLibraryStore.GameKey(game)) == true;

    /// <summary>True when any game has the overlay switched off (passthrough then watches the window in front).</summary>
    public bool AnyOverlayDisabled => _libraryState.OverlayDisabledGames is { Count: > 0 };

    /// <summary>
    /// Switches the overlay off (or back on) for <paramref name="game"/>; the refusal (nothing changed), or null. The window
    /// follows through <see cref="RhiOverlayState.SettingChanged"/> (passthrough).
    /// </summary>
    internal string? SetOverlayDisabled(DetectedGame game, bool disabled)
    {
        var library = (ILibraryEditHost)this;
        if (library.LibraryRepairRunning) return T("Vm.WaitForRepairAfterMove");
        var state = library.WorkingLibraryCopy();
        var set = state.OverlayDisabledGames ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var key = LinuxGameLibraryStore.GameKey(game);
        if (!(disabled ? set.Add(key) : set.Remove(key))) return null;
        state.OverlayDisabledGames = set.Count == 0 ? null : set;
        if (library.SaveLibraryCopy(state) is { } refused) return refused;
        library.AdoptLibraryCopy(state);
        RHI.Core.Services.AppLog.Warn("overlay", $"RHI overlay {(disabled ? "off" : "on")} for '{game.Name}'");
        Overlay.RaiseSettingChanged();
        return null;
    }

    // ── The overlay's panels (#403): what RHI already knows about a game, for any game, not only the selected one ───────

    /// <summary>A component RHI installed in the game, as the overlay's This game card lists it.</summary>
    internal sealed record OverlayComponent(string Name, string? Version);

    /// <summary>What RHI installed in <paramref name="game"/> (its install records), in upstream's order of the card.</summary>
    internal IReadOnlyList<OverlayComponent> OverlayInstalled(DetectedGame game)
    {
        var records = _deploymentRecords.FindAll(game);
        return records.GroupBy(r => r.Component)
            .OrderBy(g => OverlayOrder(g.Key)).ThenBy(g => g.Key.ToString(), StringComparer.Ordinal)
            .Select(g => new OverlayComponent(OverlayComponentName(g.Key), g.OrderByDescending(r => r.InstalledAtUtc).First().Version))
            .ToList();
    }

    // Upstream's This game card: ReShade, RenoDX, Luma, ReLimiter, Display Commander, RE Framework, OptiScaler, DOF Fix, DXVK; then the rest.
    private static int OverlayOrder(ManagedComponentKind kind) => kind switch
    {
        ManagedComponentKind.ReShade => 0, ManagedComponentKind.RenoDX => 1, ManagedComponentKind.LumaFramework => 2,
        ManagedComponentKind.ReLimiter => 3, ManagedComponentKind.DisplayCommander => 4, ManagedComponentKind.REFramework => 5,
        ManagedComponentKind.OptiScaler => 6, ManagedComponentKind.DofFix => 7, _ => 8,
    };

    internal static string OverlayComponentName(ManagedComponentKind kind) => kind switch
    {
        ManagedComponentKind.RenoDX => "RenoDX",
        ManagedComponentKind.LumaFramework => "Luma",
        ManagedComponentKind.DisplayCommander => "Display Commander",
        ManagedComponentKind.REFramework => "RE Framework",
        ManagedComponentKind.DofFix => "DOF Fix",
        // Upstream's overlay names the five above shorter; every other component as Update History names it (C17)
        _ => ComponentHistory.NameFor(kind),
    };

    /// <summary>The game's own NVIDIA settings (#211: presets and render scale, set at launch), or null.</summary>
    internal RHI.Platform.Linux.Hdr.NvidiaGameSettings? OverlayNvidia(DetectedGame game)
        => _libraryState.HdrProfiles.TryGetValue(LinuxGameLibraryStore.GameKey(game), out var profile) ? profile.Nvidia : null;

    /// <summary>
    /// The game's DLSS / Streamline files, as the DLSS / Streamline section finds them (its file index when the game page made
    /// one, else a fresh one). Reads the game folder: call it off the UI thread.
    /// </summary>
    internal RHI.Core.Models.DlssDetectionResult? OverlayDlss(DetectedGame game, CancellationToken cancel)
    {
        if (!game.HasConfirmedPatchTarget || string.Equals(game.Runner, "Native Linux", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(game.InstallPath) || !Directory.Exists(game.InstallPath)) return null;
        var files = _session.CachedFiles(game) ?? RHI.Core.Services.GameFileIndexer.Build(game.InstallPath, 8, cancel);
        return _dlssDefaults.DetectTargets(game, files, cancel);
    }

    /// <summary>
    /// The overlay's Mod notes (#403, fix round 1, C2, upstream's "RenoDX / Luma notes"): the RenoDX and, in Luma mode, the Luma
    /// notes for the game, as their ⓘ dialogs find them (<see cref="ComponentInfoPresenter.ResolveListedAsync"/>: the manifest's
    /// note, else the wiki's), with their notes pages and the RenoDX mod's Discord.
    /// </summary>
    internal async Task<OverlayModInfo> OverlayModInfoAsync(DetectedGame game, CancellationToken cancel = default)
    {
        var lumaMode = _managedComponents.GetLumaPolicy(game).EffectiveModeEnabled;
        if (Parity?.ComponentInfo is not { } info)
            return new OverlayModInfo(Text(game.ManifestGameNote), null, game.ManifestGameNoteUrl, null, null, lumaMode);
        var renoDx = await info.ResolveListedAsync(game, ManagedComponentKind.RenoDX, cancel).ConfigureAwait(false);
        var luma = lumaMode ? await info.ResolveListedAsync(game, ManagedComponentKind.LumaFramework, cancel).ConfigureAwait(false) : null;
        return new OverlayModInfo(Notes(renoDx), Notes(luma), Page(renoDx) ?? Parity.GameLinks.DiscussionPageFor(game), Page(luma),
            renoDx.Links.FirstOrDefault(l => l.Kind == ComponentInfoLinkKind.Discord)?.Url, lumaMode);

        static string? Text(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        // The game's own notes only (the general text of a component with none is the ⓘ dialog's, not the game's)
        static string? Notes(ComponentInfo? i) => i is { Source: not ComponentInfoSource.Fallback } && Text(string.Join("\n\n", i.Texts)) is { } t ? t : null;
        static string? Page(ComponentInfo? i) => i?.Links.FirstOrDefault(l => l.Kind == ComponentInfoLinkKind.Notes)?.Url
            ?? i?.Links.FirstOrDefault(l => l.Kind == ComponentInfoLinkKind.WikiPage)?.Url;
    }

    /// <summary>
    /// The overlay's Links card (#403, fix round 1, C3), in upstream's order and with its labels: PCGamingWiki, Nexus Mods, Steam
    /// Community, Ultrawide fix, Ultra+, Mod notes (RenoDX notes in Luma mode), Luma notes, Discord. Each only where the game has
    /// it, https only; the pages come from <see cref="GameLinksPresenter.OverlayPagesFor"/>.
    /// </summary>
    internal IReadOnlyList<(string Label, string Url)> OverlayLinks(DetectedGame game, OverlayModInfo? mods = null)
    {
        var pages = Parity?.GameLinks.OverlayPagesFor(game);
        var links = new List<(string Label, string Url)>();
        void Link(string label, string? url)
        {
            if (!string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
                && links.All(l => l.Url != url))
                links.Add((label, url));
        }
        Link("PCGamingWiki", pages?.Pcgw);
        Link("Nexus Mods", pages?.Nexus);
        if (game.SteamStoreAppId is { } id) Link("Steam Community", $"https://steamcommunity.com/app/{id}");
        Link(Language.L("Ultrawide fix"), pages?.UltrawideFix);
        Link("Ultra+", pages?.UltraPlus);
        var lumaMode = mods?.LumaMode == true;
        Link(lumaMode ? Language.L("RenoDX notes") : Language.L("Mod notes"), mods is null ? game.ManifestGameNoteUrl ?? pages?.Discussion : mods.RenoDxNotesUrl);
        if (lumaMode) Link(Language.L("Luma notes"), mods!.LumaNotesUrl);
        Link("Discord", mods?.DiscordUrl);
        return links;
    }

    /// <summary>Opens a page in the browser (the overlay closes first); the refusal line goes to the status line.</summary>
    internal void OverlayOpenPage(string url) => OpenNexusPage(url);
}

/// <summary>The overlay's Mod notes card and its note links (<see cref="MainWindowViewModel.OverlayModInfoAsync"/>).</summary>
internal sealed record OverlayModInfo(string? RenoDxNotes, string? LumaNotes, string? RenoDxNotesUrl, string? LumaNotesUrl, string? DiscordUrl, bool LumaMode);
