using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Hdr;

namespace RHI.Desktop.ViewModels;

/// <summary>One entry of the ReLimiter ⚙ › Version list: its label, the major choice and the pin it saves.</summary>
public sealed record ReLimiterVersionItem(string Label, string? Choice, string? Pin)
{
    public override string ToString() => Label;
}

/// <summary>What the Version section shows for a game once its state is read.</summary>
public sealed record ReLimiterVersionView(IReadOnlyList<ReLimiterVersionItem> Items, ReLimiterVersionItem Current, string Installed,
    string? Note, string? Warning, bool ShowSwitchToV3, bool ShowDmfg);

/// <summary>
/// #359 (upstream 2.9.6.10 <c>AddUlVersionSection</c>): the ReLimiter ⚙'s Version section. Per game: Automatic (v4 on an
/// NVIDIA card, else the last v3), v4 (latest), v3 (final), or a picked release, which updates skip. The v3 / v4 entries
/// only appear once ReLimiter has a v4 release. Picking an entry on a game with RHI's ReLimiter installs it straight away;
/// moving between v3 and v4 sets relimiter.ini up again from the template (the old file kept as a backup). Never compares
/// with a game captured when the ⚙ opened: each step reads <see cref="MainWindowViewModel.SelectedGame"/>.
/// </summary>
public sealed class ReLimiterVersionPresenter(MainWindowViewModel vm, LinuxManagedComponentService managed)
{
    private static string T(string key) => UiLocalizationService.Text(key);
    private static string TF(string key, params object?[] args) => UiLocalizationService.Format(key, args);

    public static string LatestItem => T("Rl.VerLatest");
    public static string AutoItem => T("Rl.VerAuto");
    public static string V4Item => T("Rl.VerV4");
    public static string V3Item => T("Rl.VerV3");

    /// <summary>The game's state (GitHub once a session, the disk for the verdict); null without a game. Off the UI thread.</summary>
    public async Task<ReLimiterVersionState?> LoadAsync(CancellationToken cancellationToken = default)
        => vm.SelectedGame is { } game ? await Task.Run(() => managed.ReLimiterVersionStateAsync(game, cancellationToken), cancellationToken) : null;

    /// <summary>The section's list, notes and warnings for <paramref name="state"/> (pure apart from the game's DMFG setting).</summary>
    public ReLimiterVersionView View(ReLimiterVersionState state)
    {
        var verdict = state.Verdict;
        var items = new List<ReLimiterVersionItem>();
        if (state.HasV4)
        {
            items.Add(new ReLimiterVersionItem(AutoItem, null, null));
            if (verdict.Allowed) items.Add(new ReLimiterVersionItem(V4Item, ReLimiterV4Rules.ChoiceV4, null));
            items.Add(new ReLimiterVersionItem(V3Item, ReLimiterV4Rules.ChoiceV3, null));
        }
        else items.Add(new ReLimiterVersionItem(LatestItem, null, null));
        var tags = (state.Releases ?? [])
            .Where(tag => verdict.Allowed || !(ReLimiterV4Rules.MajorOf(tag) >= ReLimiterV4Rules.V4Major)).ToList();
        if (state.Pin is { } pin && !tags.Contains(pin, StringComparer.OrdinalIgnoreCase)) tags.Insert(0, pin);
        items.AddRange(tags.Select(tag => new ReLimiterVersionItem(tag, null, tag)));

        var current = state.Pin is { } pinned
            ? items.First(i => string.Equals(i.Pin, pinned, StringComparison.OrdinalIgnoreCase))
            : !state.HasV4 ? items[0]
            : state.MajorChoice == ReLimiterV4Rules.ChoiceV4 && verdict.Allowed ? items.First(i => i.Choice == ReLimiterV4Rules.ChoiceV4)
            : state.MajorChoice == ReLimiterV4Rules.ChoiceV3 ? items.First(i => i.Choice == ReLimiterV4Rules.ChoiceV3)
            : items[0];

        string? note = !state.HasV4 ? null
            : !verdict.Allowed ? T("Rl.VerNeedsNvidia")
            : verdict.Notes.Count > 0 ? string.Join(" ", verdict.Notes.Select(NoteText))
            : verdict.Auto ? T("Rl.VerAutoGivesV4") : null;
        var installed = state.InstalledVersion is null
            ? T("Rl.VerNotInstalled")
            : TF("Rl.VerInstalled", "v" + state.InstalledVersion.TrimStart('v', 'V'));
        var onV4 = state.InstalledVersion is not null && ReLimiterV4Rules.MajorOf(state.InstalledVersion) >= ReLimiterV4Rules.V4Major;
        var bad = onV4 && !verdict.Allowed;
        var dmfg = DmfgOn() && (onV4 || (state.HasV4 && verdict.Allowed));
        return new ReLimiterVersionView(items, current, installed, note,
            bad ? TF("Rl.VerV4WontWork", T("Rl.VerNeedsNvidia")) : null, bad, dmfg);
    }

    /// <summary>Upstream's sentence for a verdict note.</summary>
    public static string NoteText(ReLimiterV4Note note) => note switch
    {
        ReLimiterV4Note.Untested32Bit => T("Rl.VerUntested32"),
        ReLimiterV4Note.UntestedVulkan => T("Rl.VerUntestedVulkan"),
        ReLimiterV4Note.UntestedDxvk => T("Rl.VerUntestedDxvk"),
        ReLimiterV4Note.UntestedOpenGl => T("Rl.VerUntestedOpenGl"),
        ReLimiterV4Note.BuiltForDx12 => T("Rl.VerBuiltForDx12"),
        _ => T("Rl.VerPickV3")
    };

    /// <summary>
    /// True when the selected game's DLSS / Streamline › Multi Frame Gen is Dynamic (DMFG), which ReLimiter v4 doesn't
    /// support. Linux: the game's NVIDIA launch settings (DXVK-NVAPI), where upstream reads the driver profile.
    /// </summary>
    public bool DmfgOn() => vm.SelectedGame is { } game && DmfgOn(vm, game);

    internal static bool DmfgOn(MainWindowViewModel vm, DetectedGame game)
        => vm.LibraryStateForUiLogic.HdrProfiles.TryGetValue(RHI.Platform.Linux.Settings.LinuxGameLibraryStore.GameKey(game), out var profile)
           && NvidiaFrameGenerationModes.Normalize(profile?.Nvidia?.FrameGenerationMode) == NvidiaFrameGenerationModes.Dynamic;

    /// <summary>
    /// Saves <paramref name="item"/> for the selected game and, when RHI's ReLimiter is installed there, installs it at
    /// once. On a failed install the previous choice is put back, so the setting matches the game folder. Returns the
    /// status line and whether it worked.
    /// </summary>
    public async Task<(bool Success, string Line)> ApplyAsync(ReLimiterVersionItem item)
    {
        if (vm.SelectedGame is not { } game) return (false, T("Vm.NoGameSelected"));
        var previousChoice = managed.GetReLimiterMajorChoice(game);
        var previousPin = managed.GetReLimiterPin(game);
        if (ParityPersistence.TryPersist(() => managed.SetReLimiterVersion(game, item.Choice, item.Pin), "Ui.WhatGamePreferences") is { } refused)
            return (false, refused);
        var label = Label(item);
        if (!managed.IsManaged(game, ManagedComponentKind.ReLimiter))
            return (true, TF("Rl.VerSavedForInstall", label));

        // r1 S3: the install step's own questions for the version the new choice gives (the DMFG warning and the Extras FG
        // mods notice before v4); Cancel puts the previous choice back and nothing in the game changes. w15/reshade S2: through
        // the one confirmation of every user-started install (the manifest's warnings for what it adds, VAC, then the
        // notices), so nothing is asked twice; ReLimiter's own manifest warning was shown at its install (upstream's
        // SwitchUlVersionAsync is binaryOnly: no warning).
        if (!await vm.ConfirmUserInstallAsync(game, ManagedComponentKind.ReLimiter, "ReLimiter", installsTarget: false, vm.Session.CachedFiles(game)))
        {
            ParityPersistence.TryPersist(() => managed.SetReLimiterVersion(game, previousChoice, previousPin), "Ui.WhatGamePreferences");
            return (false, TF("Vm.InstallationCancelled", "ReLimiter"));
        }

        using var op = vm.Operations.TryBegin("relimiter-version");
        if (op is null)
        {
            ParityPersistence.TryPersist(() => managed.SetReLimiterVersion(game, previousChoice, previousPin), "Ui.WhatGamePreferences");
            return (false, T("Vm.AnotherRHIOperationAlreadyRunning"));
        }
        var before = ReLimiterV4Rules.MajorOf(managed.ReLimiterInstalledVersion(game));
        var result = await managed.SwitchReLimiterVersionAsync(game, op.Token);
        await vm.ReprobeSelectedAsync(game);
        if (!result.Success)
        {
            ParityPersistence.TryPersist(() => managed.SetReLimiterVersion(game, previousChoice, previousPin), "Ui.WhatGamePreferences");
            return (false, TF("Rl.VerInstallFailed", label, UiLocalizationService.Present(result.Message)));
        }
        var after = ReLimiterV4Rules.MajorOf(managed.ReLimiterInstalledVersion(game));
        var ini = before is { } b && after is { } a && a != b ? T("Rl.VerIniReset") : T("Rl.VerIniKept");
        return (true, item.Pin is { } pin ? TF("Rl.VerInstalledPinned", pin, ini) : TF("Rl.VerInstalledLabel", label, ini));
    }

    private static string Label(ReLimiterVersionItem item)
        => item.Pin ?? (item.Choice switch
        {
            ReLimiterV4Rules.ChoiceV4 => T("Rl.VerLabelV4"),
            ReLimiterV4Rules.ChoiceV3 => T("Rl.VerLabelV3"),
            _ => item.Label == LatestItem ? T("Rl.VerLabelLatest") : T("Rl.VerLabelAuto")
        });
}
