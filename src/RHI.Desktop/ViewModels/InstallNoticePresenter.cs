using System.Runtime.CompilerServices;
using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Persistence;
using RHI.Platform.Linux.Settings;

namespace RHI.Desktop.ViewModels;

/// <summary>
/// A notice with Accept / Cancel and "Don't show this again" (#285): <paramref name="Key"/> is what a tick remembers,
/// <paramref name="LinkUrl"/> an optional http(s) page shown as a link button under the text.
/// </summary>
/// <para>#359: <paramref name="Dismissible"/> false shows it without the box, every time (upstream's DMFG warning).</para>
public sealed record DismissibleNotice(string Key, string Title, IReadOnlyList<string> Paragraphs, string AcceptText, string? LinkUrl = null,
    bool Dismissible = true)
{
    /// <summary>#353: the "Don't show this again" text (upstream's VAC notice says "for this game"); null: the usual one.</summary>
    public string? DontShowText { get; init; }

    /// <summary>#353: a tick counts only with Continue (upstream's VAC notice); the closed-source notices keep it on Cancel too.</summary>
    public bool RememberOnlyWhenAccepted { get; init; }
}

/// <summary>The window's answer: Accept pressed, and whether "Don't show this again" was ticked (counted on Cancel too, as upstream).</summary>
public readonly record struct DismissibleNoticeAnswer(bool Accepted, bool DontShowAgain);

/// <summary>The closed-source mods RHI installs (#285; upstream 2.9.3).</summary>
public enum ClosedSourceMod { RtxEncore, Dlssg2030, AnrFg }

/// <summary>
/// w14/extras-fg (#285, #278): the install notices with "Don't show this again" — the closed-source notice before the
/// first install of RTX Encore, 20/30 FG Unlock or ANR FG (upstream <c>ShowClosedSourceNoticeAsync</c>), and the reusable
/// confirm behind it, which the Universal MFG ReShade warning uses too. A ticked box is remembered per notice in
/// <see cref="DismissedNoticeStore"/> even when the user cancels (upstream saves it either way); a dismissed notice is
/// never asked again. Without a window that can ask (tests and headless runs) every notice is accepted.
/// <para>Other lanes call <see cref="ConfirmClosedSourceAsync"/> (ANR FG, from OptiScaler's presets) and
/// <see cref="ConfirmAsync"/> for their own notices.</para>
/// </summary>
public sealed class InstallNoticePresenter
{
    private static readonly ConditionalWeakTable<MainWindowViewModel, InstallNoticePresenter> Presenters = new();
    private static string T(string key) => UiLocalizationService.Text(key);
    private static string TF(string key, params object?[] args) => UiLocalizationService.Format(key, args);

    /// <summary>ANR FG's GitHub page (it has no row of its own, so the notice links to it).</summary>
    public const string AnrFgRepositoryUrl = "https://github.com/apex-compute/ANR";

    private readonly MainWindowViewModel _shell;
    private readonly LinuxManagedComponentService _managed;
    private readonly DismissedNoticeStore _store;

    private InstallNoticePresenter(MainWindowViewModel shell, LinuxManagedComponentService managed, DismissedNoticeStore store)
    {
        _shell = shell;
        _managed = managed;
        _store = store;
    }

    /// <summary>The presenter of <paramref name="shell"/> (one per shell; the shell's one-line hook).</summary>
    public static InstallNoticePresenter For(MainWindowViewModel shell, LinuxManagedComponentService managed, Func<DismissedNoticeStore> store)
        => Presenters.GetValue(shell, s => new InstallNoticePresenter(s, managed, store()));

    /// <summary>The key of Universal MFG Unlocker's ReShade warning (upstream's <c>UmfgReShadeWarningDismissed</c>).</summary>
    public const string UniversalMfgReShadeKey = "UmfgReShadeWarningDismissed";

    /// <summary>#278: XeMFG standalone does not start while ReShade is loaded (upstream 2.8.9's warning, Continue / Cancel).</summary>
    public static DismissibleNotice UniversalMfgReShade()
        => new(UniversalMfgReShadeKey, T("Notice.UmfgReShadeTitle"), [T("Notice.UmfgReShadeWhat"), T("Notice.UmfgReShadeHow")], T("Vm.Continue"));

    /// <summary>The store's key of a closed-source notice (upstream's settings <c>…ClosedSourceDismissed</c> names).</summary>
    public static string ClosedSourceKey(ClosedSourceMod mod) => mod switch
    {
        ClosedSourceMod.RtxEncore => "RtxEncoreClosedSourceDismissed",
        ClosedSourceMod.Dlssg2030 => "Dlssg2030ClosedSourceDismissed",
        _ => "AnrFgClosedSourceDismissed"
    };

    /// <summary>The mod's name, as the row shows it, and its author (upstream's arguments).</summary>
    public static (string Name, string Author) ClosedSourceIdentity(ClosedSourceMod mod) => mod switch
    {
        ClosedSourceMod.RtxEncore => ("RTX Encore", "SilyNoMeta"),
        ClosedSourceMod.Dlssg2030 => ("20/30 FG Unlock", "sdli1995"),
        _ => ("ANR FG", "Apex Compute")
    };

    /// <summary>
    /// The closed-source notice. Mods with a row point at the row's ⓘ (it opens their GitHub page); ANR FG, which has no
    /// row, carries its GitHub page as a link.
    /// </summary>
    public static DismissibleNotice ClosedSource(ClosedSourceMod mod)
    {
        var (name, author) = ClosedSourceIdentity(mod);
        var link = mod == ClosedSourceMod.AnrFg ? AnrFgRepositoryUrl : null;
        return new DismissibleNotice(
            ClosedSourceKey(mod),
            TF("Notice.ClosedSourceTitle", name),
            [TF("Notice.ClosedSourceWhat", name, author), TF(link is null ? "Notice.ClosedSourceRowInfo" : "Notice.ClosedSourceLink", author)],
            T("Vm.Install"),
            link);
    }

    /// <summary>#353: the store key of a game's VAC warning (upstream's per-game <c>VacWarningsDismissed</c>).</summary>
    public static string VacKey(DetectedGame game) => "VacWarningDismissed|" + GameRecordIdentity.Key(game);

    /// <summary>w15/experimental: the store key of URTI's notes for a game (asked again until "Don't show this again" with Continue).</summary>
    public static string UrtiKey(DetectedGame game) => "UrtiNotes|" + GameRecordIdentity.Key(game);

    /// <summary>
    /// w15/experimental (upstream ConfirmUrtiWithHsfAsync, and the card check RHI can't make): URTI's notes, asked in the one
    /// confirmation after VAC: HSF in the game, a card RHI can't read. Continue installs.
    /// </summary>
    public static DismissibleNotice Urti(DetectedGame game, IReadOnlyList<string> notes)
        => new(UrtiKey(game), "URTI", notes.Select(UiLocalizationService.Present).ToArray(), Language.L("Install anyway"))
        {
            RememberOnlyWhenAccepted = true,
        };

    /// <summary>
    /// #353 (upstream 2.9.6.6 <c>ConfirmVacAsync</c>): before installing into a Steam game Valve Anti-Cheat protects (read
    /// offline from Steam's appinfo.vdf), Continue / Cancel and "Don't show this again for this game".
    /// </summary>
    public static DismissibleNotice Vac(DetectedGame game)
        => new(VacKey(game), Language.L("Valve Anti-Cheat (VAC)"),
            [game.Vac == GameVacStatus.Unknown
                ? TF("Notice.VacUnknown", game.DisplayName())
                : Language.L("{0} uses Valve Anti-Cheat (VAC).", game.DisplayName()),
             Language.L("Installing mods, ReShade, or DLLs into a VAC-protected game can result in a permanent VAC ban. Only continue if you play offline or know it is safe.")],
            T("Vm.Continue"))
        {
            DontShowText = Language.L("Don't show this again for this game"),
            RememberOnlyWhenAccepted = true,
        };

    /// <summary>
    /// #353 × #386: whether an install into <paramref name="game"/> asks the VAC question first: Valve Anti-Cheat by Steam's
    /// cache, or a Steam app cache that is there but can't tell ("may use VAC"). No cache at all, or not VAC: no question.
    /// </summary>
    public static bool AsksVac(DetectedGame game) => game.Vac is GameVacStatus.Yes or GameVacStatus.Unknown;

    /// <summary>
    /// #360 r1 R5 (upstream <c>ShowBfiInstallDialogAsync</c>, the DX route): shown before every install, never dismissed:
    /// flicker and Ctrl+Shift+B, anti-cheat, where it goes (and borderless or windowed for DirectX 11 and 9), and what
    /// every game needs. Upstream's NVIDIA profile ticks have no Wine/Proton equivalent (the ⚙'s Setup has the FPS limit).
    /// </summary>
    public static DismissibleNotice BfiPresenterInstall(DetectedGame game)
    {
        var addon = RHI.Core.Services.GameArchitecture.Is32Bit(game) ? "BFIPresenter.addon32" : "BFIPresenter.addon64";
        var where = TF("Bfi.NoticeWhere", addon);
        if (game.EffectiveGraphicsApi is GraphicsApi.DirectX11 or GraphicsApi.DirectX9) where += " " + T("Bfi.NoticeBorderless");
        return new DismissibleNotice("BfiPresenterInstall", T("Bfi.NoticeTitle"),
            [T("Bfi.NoticeFlicker"), T("Bfi.NoticeAntiCheat"), where, T("Bfi.NoticeNeeded")], T("Vm.Install"), Dismissible: false);
    }

    /// <summary>#359: the key of the notice about ReLimiter v4 and the Extras frame generation mods (upstream's setting name).</summary>
    public const string ReLimiterMfgModsKey = "UlMfgModsNoticeDismissed";

    /// <summary>#359 (upstream <c>UlDmfgWarning</c>): ReLimiter v4 with Dynamic MFG on; shown every time, Install anyway / Cancel.</summary>
    public static DismissibleNotice ReLimiterDmfg()
        => new("UlDmfgWarning", T("Rl.DmfgTitle"), [T("Rl.VerDmfg")], T("Rl.InstallAnyway"), Dismissible: false);

    /// <summary>#359 (upstream <c>UlMfgModsNotice</c>): one notice for ReLimiter v4 with the Extras frame generation mods.</summary>
    public static DismissibleNotice ReLimiterMfgMods()
        => new(ReLimiterMfgModsKey, T("Rl.MfgModsTitle"), [T("Rl.MfgModsNotice")], T("Vm.Continue"));

    /// <summary>
    /// #359 (upstream <c>ConfirmUlV4WarningsAsync</c>): before an install that puts ReLimiter v4 in the game, the DMFG
    /// warning when the game's Multi Frame Gen is Dynamic, then one notice when Universal MFG Unlocker, MFG Ada Unlock,
    /// 20/30 FG Unlock or DLSS Enabler is installed (until "Don't show this again"). A v3 install asks nothing.
    /// </summary>
    private async Task<bool> ConfirmReLimiterV4Async(DetectedGame game)
    {
        var dmfg = ReLimiterVersionPresenter.DmfgOn(_shell, game);
        var mods = !SkipsDismissed(ReLimiterMfgModsKey) && _managed.ReLimiterV4MfgMods(game).Count > 0;
        if (!dmfg && !mods) return true;
        if (!await Task.Run(() => _managed.ReLimiterInstallWillBeV4Async(game))) return true;
        if (dmfg && !await ConfirmAsync(ReLimiterDmfg())) return false;
        return !mods || await ConfirmAsync(ReLimiterMfgMods());
    }
    /// #364 (upstream 2.9.5 <c>ConfirmAntiCheatAsync</c>): the key of the anti-cheat warning of a frame generation unlock
    /// (one per mod, as upstream's <c>AntiCheatNoticesDismissed</c>), or null for a component that has none.
    /// </summary>
    public static string? AntiCheatKey(ManagedComponentKind kind) => kind switch
    {
        ManagedComponentKind.Rtx40MfgStandalone => "AntiCheat.UniversalMfg",
        ManagedComponentKind.MfgAdaUnlock => "AntiCheat.MfgUnlock",
        ManagedComponentKind.Dlssg2030Unlock => "AntiCheat.Dlssg2030",
        ManagedComponentKind.CustomDll => "AntiCheat.CustomDll", // upstream asks before a game's first custom DLL
        _ => null
    };

    /// <summary>#364: upstream's warning before a frame generation unlock goes into a game on RHI's anti-cheat list.</summary>
    public static DismissibleNotice AntiCheat(DetectedGame game, ManagedComponentKind kind, string displayName)
        => new(AntiCheatKey(kind) ?? kind.ToString(), T("Notice.AntiCheatTitle"),
            [TF("Notice.AntiCheatOnList", game.Name),
             TF("Notice.AntiCheatBan", kind == ManagedComponentKind.CustomDll ? Language.L("A custom DLL") : displayName)], T("Vm.Continue"));

    /// <summary>The key of the Source engine mod's notice (upstream's <c>SourceEngineNoticeDismissed</c>).</summary>
    public const string SourceEngineKey = "SourceEngineNoticeDismissed";

    /// <summary>
    /// #286 (upstream <c>ShowSourceEngineInstallDialogAsync</c>): what RHI sets up for RenoDX's Source engine mod, the VAC
    /// warning about -insecure, and what to do in the game. Linux: ReShade goes over the runner's own DXVK.
    /// </summary>
    public static DismissibleNotice SourceEngine(DetectedGame game)
        => new(SourceEngineKey, T("Source engine HDR mod"),
            [.. AsksVac(game) ? [Vac(game).Paragraphs[0]] : Array.Empty<string>(), // w15/reshade × #286: the one VAC question
             TF("Source.SetUp", game.Name),
             T("-insecure turns VAC off, which the mod needs (VAC can be on even in single-player). Don't join VAC-secured servers while the mod is installed, or you risk a VAC ban.\n\nRHI only adds -insecure when you start the game from RHI. If you start it from Steam, add -insecure to the game's launch options in Steam as well."),
             T("In the game, set High Dynamic Range to Full in the advanced video settings.")],
            T("Install"));

    /// <summary>Whether the notice <paramref name="key"/> was dismissed ("Don't show this again").</summary>
    public bool IsDismissed(string key) => _store.IsDismissed(key);

    /// <summary>
    /// A dismissed notice isn't shown, except to a Tune that is recording what its questions cover (w15/tune S22: the box
    /// ticked on one of its own questions is no change).
    /// </summary>
    private bool SkipsDismissed(string key) => IsDismissed(key) && RHI.Desktop.Cli.ControlPromptScope.Current is not { IncludeDismissed: true };

    /// <summary>
    /// Shows <paramref name="notice"/> unless it was dismissed. True: go on (accepted, dismissed earlier, or no window
    /// that can ask). A ticked "Don't show this again" is saved whatever the answer; if it cannot be saved the status line
    /// says so and the notice shows again next time.
    /// </summary>
    public async Task<bool> ConfirmAsync(DismissibleNotice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        if (_shell.ConfirmDismissibleAsync is not { } ask || (notice.Dismissible && SkipsDismissed(notice.Key))) return true;
        var answer = await ask(notice);
        if (answer.DontShowAgain && notice.Dismissible && (answer.Accepted || !notice.RememberOnlyWhenAccepted))
        {
            try { _store.Dismiss(notice.Key); }
            catch (JsonStoreUnavailableException ex) { _shell.StatusText = TF("Notice.DismissNotSaved", UiLocalizationService.Present(ex.Message)); }
            catch (IOException ex) { _shell.StatusText = TF("Notice.DismissNotSaved", UiLocalizationService.Present(ex.Message)); }
            catch (UnauthorizedAccessException ex) { _shell.StatusText = TF("Notice.DismissNotSaved", UiLocalizationService.Present(ex.Message)); }
        }
        return answer.Accepted;
    }

    /// <summary>The closed-source notice of <paramref name="mod"/> (see <see cref="ConfirmAsync"/>).</summary>
    public Task<bool> ConfirmClosedSourceAsync(ClosedSourceMod mod) => ConfirmAsync(ClosedSource(mod));

    /// <summary>
    /// The notices a user-started install of <paramref name="kind"/> shows first: the closed-source notice (RTX Encore,
    /// 20/30 FG Unlock) and Universal MFG Unlocker's ReShade warning (#278: only beside a ReShade, and not when it goes into
    /// OptiScaler). False when the user cancelled; the status line then says the install was cancelled.
    /// </summary>
    /// <param name="catalogueMod">The install is the catalogue's mod (the row, rhi-cli, Tune), not a dropped file: RenoDX's
    /// Arkham City pop-up (#357) and Source engine notice (#286) are part of this one step.</param>
    public async Task<bool> ConfirmBeforeInstallAsync(DetectedGame game, ManagedComponentKind kind, string displayName,
        IReadOnlyCollection<ManagedComponentKind>? alsoInstalled = null, bool catalogueMod = false)
    {
        ArgumentNullException.ThrowIfNull(game);
        // #286: the Source engine mod's first install asks its own notice in the VAC notice's place (upstream's text, VAC and
        // -insecure, with the game's VAC line), so VAC is asked once; once that notice is dismissed, the VAC question is back.
        var sourceNotice = catalogueMod && kind == ManagedComponentKind.RenoDX && game.SourceEngineByDatabase
                           && !_managed.RenoDxHasSourceSetup(game) && !SkipsDismissed(SourceEngineKey);
        // #353: the VAC warning comes first, for every component; then #364's warning for a mod on RHI's anti-cheat list
        // (upstream ConfirmAntiCheatAsync: ConfirmVacAsync, then the per-mod notice). Warn, don't block (upstream's decision;
        // HSF has its own warning on its row).
        if ((sourceNotice ? !await ConfirmAsync(SourceEngine(game)) : AsksVac(game) && !await ConfirmAsync(Vac(game)))
            || (game.OnAntiCheatList && AntiCheatKey(kind) is not null && !await ConfirmAsync(AntiCheat(game, kind, displayName))))
        {
            _shell.StatusText = TF("Vm.InstallationCancelled", displayName);
            return false;
        }
        var go = kind switch
        {
            ManagedComponentKind.RtxEncore => await ConfirmClosedSourceAsync(ClosedSourceMod.RtxEncore),
            // w15/experimental: URTI's own notes in the same confirmation, so nothing is asked twice.
            ManagedComponentKind.Urti when _managed.Urti?.ConfirmNotes(game) is { Count: > 0 } urtiNotes => await ConfirmAsync(Urti(game, urtiNotes)),
            ManagedComponentKind.Dlssg2030Unlock => await ConfirmClosedSourceAsync(ClosedSourceMod.Dlssg2030),
            ManagedComponentKind.Rtx40MfgStandalone when !SkipsDismissed(UniversalMfgReShadeKey)
                && await Task.Run(() => _managed.UniversalMfgNeedsReShadeWarning(game, alsoInstalled)) => await ConfirmAsync(UniversalMfgReShade()),
            ManagedComponentKind.ReLimiter => await ConfirmReLimiterV4Async(game), // #359
            ManagedComponentKind.BfiPresenter => await ConfirmAsync(BfiPresenterInstall(game)), // #360 r1 R5
            // #357 (upstream 2.9.5 77fba310): Arkham City's RenoDX mod says what RHI adds and what to do in the game.
            ManagedComponentKind.RenoDX when catalogueMod && BatmanArkhamCitySetup.IsArkhamCity(game) && _shell.ConfirmAsync is { } confirm
                => await confirm(T("Batman: Arkham City — RenoDX Mod"), MainWindowViewModel.BatmanInstallMessage(), T("Install")),
            _ => true
        };
        if (!go) _shell.StatusText = TF("Vm.InstallationCancelled", displayName);
        return go;
    }
}
