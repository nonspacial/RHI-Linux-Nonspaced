// ControlCommands.cs -- what rhi-cli requests may name and the errors they get back (#329). No UI here, so it is
// unit-tested; MainWindowViewModel.Control.cs runs the requests through RHI's own services. Names, error codes and
// reply fields are upstream RHI's (RenoDXCommander/Services/ControlTargets.cs, ControlCommands.cs at 2.9.6.10), so
// upstream's docs and agent skill carry over.

using RHI.CliProtocol;
using RHI.Core.Models;

namespace RHI.Desktop.Cli;

/// <summary>
/// What install / uninstall requests can name: upstream's components and Extras under upstream's labels (reply names are
/// the labels in kebab case), RHI Linux's own rows after them, and Neural Rendering. A name matches the label or RHI's id
/// after dropping case and everything that isn't a letter or digit. A target RHI Linux can't install says why.
/// </summary>
public static class ControlTargets
{
    public enum Kind { Component, Extra, NeuralRendering, NeuralSliders }

    public const string NeuralRenderingId = "NeuralRendering";
    public const string NeuralSlidersId = "NeuralSliders";

    /// <param name="Managed">The component kind RHI Linux installs it as; null when it has none.</param>
    /// <param name="NotAvailable">Why rhi-cli can't install it here (it still names it, so the error is clear).</param>
    public sealed record Target(string AppId, string Label, Kind Kind, ManagedComponentKind? Managed, string? NotAvailable = null)
    {
        public string Name => Kebab(Label);

        public IReadOnlyList<string> Aliases => new[] { Normalize(Label), Normalize(AppId) }.Distinct().ToArray();
    }

    private const string NotYet = "not available yet in RHI Linux";

    public static readonly IReadOnlyList<Target> All =
    [
        // Upstream's components (ControlTargets.RemovableComponents), with upstream's labels
        new("ReShade", "ReShade", Kind.Component, ManagedComponentKind.ReShade),
        new("RenoDX", "RenoDX", Kind.Component, ManagedComponentKind.RenoDX),
        new("Luma", "Luma", Kind.Component, ManagedComponentKind.LumaFramework),
        new("ReLimiter", "ReLimiter", Kind.Component, ManagedComponentKind.ReLimiter),
        new("DisplayCommander", "Display Commander", Kind.Component, ManagedComponentKind.DisplayCommander),
        new("OptiScaler", "OptiScaler", Kind.Component, ManagedComponentKind.OptiScaler),
        new("REFramework", "RE Framework", Kind.Component, ManagedComponentKind.REFramework),
        new("DofFix", "DOF Fix", Kind.Component, ManagedComponentKind.DofFix),
        // Upstream's Extras (TuneExtraIds.All), with upstream's labels
        new("AsiLoader", "Ultimate ASI Loader", Kind.Extra, ManagedComponentKind.UltimateAsiLoader),
        new("HSF", "HSF", Kind.Extra, ManagedComponentKind.Hsf),
        new("RtxEncore", "RTX Encore", Kind.Extra, ManagedComponentKind.RtxEncore),
        new("DlssEnabler", "DLSS Enabler", Kind.Extra, ManagedComponentKind.DlssEnablerStandalone),
        new("UniversalMfg", "Universal MFG Unlocker", Kind.Extra, ManagedComponentKind.Rtx40MfgStandalone),
        new("MfgUnlock", "MFG Unlock", Kind.Extra, ManagedComponentKind.MfgAdaUnlock),
        new("Dlssg2030", "20/30 FG Unlock", Kind.Extra, ManagedComponentKind.Dlssg2030Unlock),
        new("BfiPresenter", "BFI Presenter", Kind.Extra, null, NotYet + " (BFI Presenter, #360)"),
        new("DXVK", "DXVK", Kind.Extra, null,
            "not available on Linux: Wine and Proton already run Direct3D 8–11 through DXVK; RHI Linux's DXVK HDR build is dx9-hdr"),
        new("dgVoodoo2", "dgVoodoo2", Kind.Extra, null, NotYet + " (dgVoodoo2)"),
        // RHI Linux's own rows (Managed components)
        new("RenoDXUpgrade", "RenoDX Upgrade", Kind.Extra, ManagedComponentKind.RenoDXUpgrade),
        new("DxvkHdr", "DX9 HDR", Kind.Extra, ManagedComponentKind.DxvkHdr),
        // The Neural Rendering section (one method at a time)
        new(NeuralRenderingId, "Neural Rendering", Kind.NeuralRendering, null),
        new(NeuralSlidersId, "Neural Sliders", Kind.NeuralSliders, null, NotYet + " (DLSS 5 Neural Sliders, #369)"),
    ];

    /// <summary>A Neural Rendering method: upstream's label and key, and the component RHI Linux installs it as.</summary>
    public sealed record NrMethod(string Key, string Label, ManagedComponentKind Managed)
    {
        public string Name => Kebab(Label);
    }

    /// <summary>The methods in upstream's order (GITC Uplift, RHI's default for every game, first).</summary>
    public static readonly IReadOnlyList<NrMethod> NrMethods =
    [
        new("Uplift", "GITC Uplift", ManagedComponentKind.GitcUplift),
        new("ShortFuse", "ShortFuse DLSS Tool", ManagedComponentKind.ShortFuse),
        new("Dlss5Tool", "DLSS5 Tool", ManagedComponentKind.Dlss5Tool),
        new("Feeder", "DLSS5 Feeder", ManagedComponentKind.Dlss5Feeder),
    ];

    public static Target? Find(string? name)
    {
        var wanted = Normalize(name ?? "");
        return wanted.Length == 0 ? null : All.FirstOrDefault(t => t.Aliases.Contains(wanted));
    }

    public static Target? ByManaged(ManagedComponentKind kind) => All.FirstOrDefault(t => t.Managed == kind);

    /// <summary>The method a request names by label or key in any spelling ("gitc-uplift", "Uplift"); null when none matches.</summary>
    public static NrMethod? FindNrMethod(string? name)
    {
        var wanted = Normalize(name ?? "");
        return wanted.Length == 0 ? null : NrMethods.FirstOrDefault(m => Normalize(m.Label) == wanted || Normalize(m.Key) == wanted);
    }

    public static NrMethod? NrMethodFor(ManagedComponentKind kind) => NrMethods.FirstOrDefault(m => m.Managed == kind);

    /// <summary>The reply name of any component kind (a target's name, else its row's name in kebab case).</summary>
    public static string NameOf(ManagedComponentKind kind, string? displayName = null)
        => ByManaged(kind)?.Name ?? NrMethodFor(kind)?.Name ?? Kebab(displayName ?? kind.ToString());

    /// <summary>Lower case, letters and digits only: how names are compared.</summary>
    public static string Normalize(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>Lower case, every run of other characters turned into one dash: "20/30 FG Unlock" → "20-30-fg-unlock".</summary>
    public static string Kebab(string s)
    {
        var chars = new List<char>();
        foreach (var c in s)
        {
            if (char.IsLetterOrDigit(c)) chars.Add(char.ToLowerInvariant(c));
            else if (chars.Count > 0 && chars[^1] != '-') chars.Add('-');
        }
        return new string(chars.ToArray()).TrimEnd('-');
    }
}

/// <summary>Finds the game a request names: the name RHI shows (case aside), never one it only resembles.</summary>
public static class ControlGameMatch
{
    public sealed record Result<T>(IReadOnlyList<T> Matches, IReadOnlyList<string> Suggestions);

    public static Result<T> Find<T>(IEnumerable<T> games, Func<T, IEnumerable<string>> names, Func<T, string> store,
                                    string game, string? storeFilter)
    {
        var all = games.ToList();
        var wanted = game.Trim();
        var matches = all.Where(g => names(g).Any(n => n.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                                     && (string.IsNullOrWhiteSpace(storeFilter)
                                         || store(g).Equals(storeFilter.Trim(), StringComparison.OrdinalIgnoreCase)))
                         .ToList();
        if (matches.Count > 0) return new Result<T>(matches, []);

        var suggestions = all.Where(g => names(g).Any(n => n.Contains(wanted, StringComparison.OrdinalIgnoreCase)
                                                           || (n.Length > 2 && wanted.Contains(n, StringComparison.OrdinalIgnoreCase))))
                             .Select(g => $"{names(g).First()} ({store(g)})")
                             .Distinct(StringComparer.OrdinalIgnoreCase)
                             .Take(5)
                             .ToList();
        return new Result<T>(matches, suggestions);
    }
}

/// <summary>Every error a control request can get, so the code that refuses reads as one line.</summary>
public static class ControlErrors
{
    private static ControlReply Fail(string code, string message, string? hint = null, string? reason = null)
        => ControlReply.Fail(code, message, hint, reason);

    public static ControlReply NeedsConfirmation(string reason, string message, string? hint = null)
        => Fail(ControlErrorCodes.NeedsConfirmation, message, hint ?? "Pass force: true (or --force) to proceed without prompting.", reason);

    public static ControlReply Closing() => Fail(ControlErrorCodes.Internal, "RHI is closing.");

    /// <summary>S2: RHI stopped listening (RHI.Cli turned off, or RHI closing) before the request ran; nothing was done.</summary>
    public static ControlReply Stopped()
        => Fail(ControlErrorCodes.Internal, "RHI stopped listening before this request ran (Settings › General › RHI.Cli (scripts and agents) was turned off, or RHI is closing); nothing was done.");

    /// <summary>An unexpected exception: a fixed sentence, never the exception's own text (it can carry home paths and
    /// user names). The caller logs the exception; RHI's log, and <c>rhi-cli report</c>, have the details.</summary>
    public static ControlReply Unexpected(Exception ex)
        => Fail(ControlErrorCodes.Internal, $"RHI couldn't finish this request ({ex.GetType().Name}).", "RHI's log has the details.");

    public static ControlReply UnknownCommand(string command)
        => Fail(ControlErrorCodes.Usage, $"Unknown command '{command}'.", "rhi-cli --help lists the commands.");

    public static ControlReply Loading() => Fail(ControlErrorCodes.Loading, "RHI is still building its game list.", "Retry in a few seconds.");

    public static ControlReply NeedsGame(string command) => Fail(ControlErrorCodes.Usage, $"'{command}' needs a game name.");

    public static ControlReply NotFound(string game, string? store, IReadOnlyList<string> suggestions)
    {
        var where = string.IsNullOrWhiteSpace(store) ? "" : $" in {store}";
        var hint = suggestions.Count > 0 ? "Close names: " + string.Join(", ", suggestions) : "Run 'list' for every name.";
        return Fail(ControlErrorCodes.NotFound, $"No game called '{game}'{where}.", hint);
    }

    public static ControlReply Ambiguous(string game, IEnumerable<string> stores)
        => Fail(ControlErrorCodes.Ambiguous, $"'{game}' is in several stores.", "Pass the store: " + string.Join(", ", stores));

    public static ControlReply BadComponent(string command, string? component)
    {
        var message = string.IsNullOrWhiteSpace(component) ? $"'{command}' needs a component." : $"Unknown component '{component}'.";
        return Fail(ControlErrorCodes.Usage, message,
                    "Names: " + string.Join(", ", ControlTargets.All.Select(t => t.Name)) + ". rhi-cli describe lists them with their spellings.");
    }

    public static ControlReply NrBadMethod(string? method)
        => Fail(ControlErrorCodes.Usage, $"Unknown Neural Rendering method '{method}'.",
                "Methods: " + string.Join(", ", ControlTargets.NrMethods.Select(m => m.Name)) + ".");

    public static ControlReply NrNotForBulk(string command)
        => Fail(ControlErrorCodes.Usage, $"'{command}' can't change Neural Rendering or Neural Sliders.",
                "Install or uninstall neural-rendering one game at a time.");

    public static ControlReply Usage(string message, string? hint = null) => Fail(ControlErrorCodes.Usage, message, hint);

    public static ControlReply Refused(string message, string? hint = null) => Fail(ControlErrorCodes.Refused, message, hint);

    public static ControlReply Failed(string message, string? hint = null) => Fail(ControlErrorCodes.Failed, message, hint);

    public static ControlReply Busy(string? busyWith)
        => Fail(ControlErrorCodes.Busy, $"Another request is changing a game{(busyWith == null ? "" : $" ({busyWith})")}.",
                "Nothing was done; retry when it finishes. A long wait usually means a dialog is open in RHI's window.");

    public static ControlReply GameRunning(string game) => Fail(ControlErrorCodes.Refused, $"{game} is running.", "Close it and try again.");

    public static ControlReply FolderMissing(string game, string path)
        => Fail(ControlErrorCodes.Refused, $"{game}'s folder wasn't found ('{path}').",
                "The game may have moved or updated: Refresh in RHI, or pick its folder there.");

    /// <summary>A Windows-only feature: RHI Linux has the command (same name as upstream) but no Linux equivalent.</summary>
    public static ControlReply NotOnLinux(string command, string why)
        => Fail(ControlErrorCodes.NotAvailable, $"'{command}' is not available on Linux: {why}.");

    /// <summary>An upstream feature RHI Linux hasn't ported yet (another wave 15 lane fills in the handler).</summary>
    public static ControlReply NotYet(string command, string? feature = null)
        => Fail(ControlErrorCodes.NotAvailable, $"'{command}' is not available yet in RHI Linux{(feature is null ? "" : $" ({feature})")}.",
                "Use RHI's window for it meanwhile.");

    public static ControlReply TargetNotAvailable(ControlTargets.Target target)
        => Fail(ControlErrorCodes.NotAvailable, $"{target.Name} is {target.NotAvailable}.");
}

/// <summary>
/// Which of upstream's commands RHI Linux runs. Every upstream command is known (so rhi-cli and the MCP server keep
/// upstream's surface); the ones RHI Linux can't do yet, or can't do at all on Linux, answer
/// <see cref="ControlErrorCodes.NotAvailable"/> under their own name. A lane that ports a feature removes its line here
/// and routes the command in <c>MainWindowViewModel.RunControlRequestCoreAsync</c>.
/// </summary>
public static class ControlAvailability
{
    /// <summary>Every command upstream's control pipe takes at 2.9.6.10 (RHI.Cli's requests).</summary>
    public static readonly IReadOnlyList<string> UpstreamCommands =
    [
        "ping", "describe", "list", "status", "install", "uninstall", "bulk-install", "bulk-uninstall", "launch", "check-updates", "update",
        "dlss-versions", "dlss-status", "dlss-swap", "dlss-batch-deploy", "dlss-quick-apply", "dlss-restore", "dlss-preset",
        "shaders-list", "shaders-select", "shaders-deploy", "shaders-remove",
        "display-mode-list", "display-mode-set", "display-mode-edit", "display-mode-custom", "display-mode-options",
        "display-layout", "monitors", "report", "driver-status", "driver-check", "driver-settings", "settings-get", "settings-set",
        "game-hide", "game-unhide", "game-pin", "game-unpin", "game-mods-back", "game-add", "game-launch-args", "game-remove",
        "game-uninstall", "game-set-folder", "game-reset-folder", "game-overrides", "game-size", "game-times", "game-info", "game-notes",
        "refresh", "custom-dll-list", "custom-dll-install", "custom-dll-uninstall", "reshade-settings", "reshade-write-all",
        "optiscaler-settings", "addons", "component-config", "tune-list", "tune-options", "tune-preset", "tune", "untune",
        "gyro4all", "app-update", "cache-clear", "zerohook", "ultraplus-manager",
    ];

    /// <summary>The whole commands that answer not_available (options that do are checked in <see cref="Unavailable"/>).</summary>
    private static readonly IReadOnlyDictionary<string, string> NotYetCommands = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["tune-list"] = "Tune presets, #347",
        ["tune-options"] = "Tune presets, #347",
        ["tune-preset"] = "Tune presets, #347",
        ["tune"] = "Tune presets, #347",
        ["untune"] = "Tune presets, #347",
        ["game-uninstall"] = "uninstalling a game, #341",
        ["game-mods-back"] = "safe mode, #342",
        ["custom-dll-list"] = "custom DLLs, #348",
        ["custom-dll-install"] = "custom DLLs, #348",
        ["custom-dll-uninstall"] = "custom DLLs, #348",
        ["gyro4all"] = "Gyro4All, #365",
        ["zerohook"] = "ZeroHook, #368 decides whether it runs under Wine",
        ["ultraplus-manager"] = "Ultra+ Mod Manager, #368 decides whether it runs under Wine",
        ["app-update"] = "RHI updates from rhi-cli, #323",
        ["game-times"] = "Time to beat, #338",
        ["game-info"] = "Spotlight's activity, changes, news and about cards, #338",
        ["game-notes"] = "game notes, #338",
        ["game-overrides"] = "game overrides from rhi-cli, #331",
        ["reshade-settings"] = "ReShade settings from rhi-cli, #349",
        ["reshade-write-all"] = "ReShade settings from rhi-cli, #349",
        ["addons"] = "ReShade add-on selection from rhi-cli, #349",
        ["optiscaler-settings"] = "OptiScaler settings from rhi-cli, #370",
        ["component-config"] = "component settings files from rhi-cli: RHI Linux's ⚙ dialogs change these files one setting at a time, each with its own checks, and have no Section.Key editor to share",
        ["dlss-preset"] = "DLSS presets from rhi-cli; each game's NVIDIA settings (its ⚙) set them as launch variables",
    };

    /// <summary>For describe: every command (or command option) that answers not_available, with why.</summary>
    public static IEnumerable<string> NotAvailableCommands
        => NotYetCommands.Select(p => $"{p.Key}: not available yet ({p.Value})")
            .Concat([
                "launch --safe-mode: not available yet (safe mode, #342)",
                "refresh <game>: not available yet (refreshing one game, #345)",
                "dlss batch-deploy --sr-preset/--rr-preset/--fg-preset: not available yet (DLSS presets from rhi-cli)",
                "settings set --driver-branch: not available on Linux",
                "driver-settings --vsync/--low-latency/--power/--smooth-motion: not available on Linux (NVIDIA driver profile settings)",
                "cache clear nvidia-shaders: not available yet (clearing NVIDIA's shader caches)",
            ]);

    public static bool Known(string command) => UpstreamCommands.Contains(command, StringComparer.Ordinal);

    /// <summary>The not_available reply for <paramref name="command"/> (or one of its options), or null when RHI Linux runs it.</summary>
    public static ControlReply? Unavailable(string command, ControlRequest request)
    {
        bool Has(string key) => request.Options?.ContainsKey(key) == true;
        if (command == "driver-settings" && Has("reset"))
            return ControlErrors.NotOnLinux("driver-settings --reset",
                "there is no NVIDIA driver profile under Wine/Proton; RHI sets each game's NVIDIA settings as launch variables");
        // #373: the NVIDIA driver profile settings with no Wine/Proton equivalent (RHI Linux sets the FPS limit, Multi Frame
        // Gen and Texture Filtering as launch variables, and the background FPS limit in gamescope).
        foreach (var option in new[] { "vsync", "low-latency", "power", "smooth-motion" })
            if (command == "driver-settings" && Has(option))
                return ControlErrors.NotOnLinux($"driver-settings --{option}",
                    "it is an NVIDIA driver profile setting, and there is no NVIDIA driver profile under Wine/Proton");
        if (NotYetCommands.TryGetValue(command, out var feature)) return ControlErrors.NotYet(command, feature);
        if (command == "launch" && Has("safe-mode")) return ControlErrors.NotYet("launch --safe-mode", "safe mode, #342");
        if (command == "refresh" && !string.IsNullOrWhiteSpace(request.Game))
            return ControlErrors.NotYet("refresh <game>", "refreshing one game, #345; plain refresh rescans the library");
        if (command == "cache-clear" && ControlTargets.Normalize(request.Value ?? "") is "nvidiashaders" or "nvidiashadercache")
            return ControlErrors.NotYet("cache clear nvidia-shaders", "clearing NVIDIA's shader caches");
        if (command == "dlss-batch-deploy" && (Has("sr-preset") || Has("rr-preset") || Has("fg-preset")))
            return ControlErrors.NotYet("dlss batch-deploy --sr-preset/--rr-preset/--fg-preset", "DLSS presets from rhi-cli");
        return null;
    }
}
