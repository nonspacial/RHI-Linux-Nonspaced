// MainWindowViewModel.ControlGyro4All.cs -- rhi-cli's gyro4all request (#365): status, install, adopt, uninstall and
// fix-runtimes, through the same LinuxManagedComponentService calls as the game ⚙ › Controller buttons. The reply is
// upstream 2.9.6.10's Gyro4AllResultAsync shape (MainWindow.Control.Tools.cs), plus Linux's steamInput.

using System.Text.Json.Nodes;
using RHI.CliProtocol;
using RHI.Core.Models;
using RHI.Desktop.Cli;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Launch.LauncherOptions;

namespace RHI.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    private async Task<ControlReply> ControlGyro4AllAsync(ControlRequest request, CancellationToken cancellationToken)
    {
        var action = (request.Value ?? "status").Trim().ToLowerInvariant();
        if (action is not ("status" or "install" or "adopt" or "uninstall" or "fix-runtimes"))
            return ControlErrors.Usage($"Unknown Gyro4All action '{action}'.", "Use status, install, adopt, uninstall or fix-runtimes.");
        var force = ControlFlag(request, "force");
        string? name = null;
        if (ControlOption(request, "dll-name") is { } raw)
        {
            name = raw.Equals("asi", StringComparison.OrdinalIgnoreCase) ? Gyro4AllDeploymentService.AsiName
                : Gyro4AllDeploymentService.InstallNames.FirstOrDefault(n => n.Equals(raw, StringComparison.OrdinalIgnoreCase) || n.Equals(raw + ".dll", StringComparison.OrdinalIgnoreCase));
            if (name is null) return ControlErrors.Usage($"Gyro4All can't load as '{raw}'.", "Use " + string.Join(", ", Gyro4AllDeploymentService.InstallNames) + ".");
            if (action != "install") return ControlErrors.Usage("dll-name goes with install.");
        }
        if (FindControlGame(request, out var game) is { } error) return error;
        if (_managedComponents.Gyro4All is not { } gyro) return ControlErrors.Failed("Gyro4All isn't available in this build of RHI.");
        if (action == "status") return ControlReply.Success(await ControlGyro4AllJsonAsync(game, gyro, false, cancellationToken));

        var label = game.DisplayName();
        // Council r1: the game's first Gyro4All asks the window's question first (VAC, the manifest's warnings), after
        // Gyro4All's own refusals; --force answers it (named in the reply's warnings), else needs_confirmation. Nothing is
        // downloaded or written before.
        IReadOnlyList<string> warnings = [];
        if (action == "install" && gyro.GetRecord(game) is null && gyro.FindManualInstall(game) is null && Gyro4AllDeploymentService.EligibilityRefusal(game) is null)
        {
            using var prompts = ControlPromptScope.Begin(force);
            if (!await ConfirmUserInstallAsync(game, ManagedComponentKind.Gyro4All, Gyro4AllDeploymentService.DisplayName, installsTarget: true, null))
                return prompts.Asked.Count > 0
                    ? ControlErrors.NeedsConfirmation("install-warning", string.Join(" ", prompts.Asked.Select(En)))
                    : ControlErrors.Failed("The gyro4all install was cancelled.");
            warnings = ControlWarnings(prompts);
        }
        return await ControlChangeAsync($"gyro4all {action} {label}", [game], cancellationToken, async token =>
        {
            if (Updates.UpdateAll.IsRunning(game)) return ControlErrors.GameRunning(label);
            var record = gyro.GetRecord(game);
            var manual = record is null ? gyro.FindManualInstall(game) : null;
            ComponentOperationResult result;
            switch (action)
            {
                case "adopt":
                    if (record is not null) return ControlReply.Success(await ControlGyro4AllJsonAsync(game, gyro, false, token));
                    if (manual is null) return ControlErrors.Refused($"There's no Gyro4All installed by hand in {label}'s folder.", "Use install.");
                    result = await _managedComponents.AdoptGyro4AllAsync(game, token);
                    break;
                case "uninstall":
                    if (record is null)
                        return manual is null
                            ? ControlReply.Success(await ControlGyro4AllJsonAsync(game, gyro, false, token))
                            : ControlErrors.Refused($"The Gyro4All in {label} was installed by hand, so RHI doesn't remove it.", "Adopt it first, then uninstall.");
                    result = await _managedComponents.RemoveGyro4AllAsync(game, token);
                    break;
                case "fix-runtimes":
                    if (record is null) return ControlErrors.Refused($"Gyro4All isn't installed in {label}.");
                    var runtimes = gyro.CheckRuntimes(game);
                    if (runtimes.Old.Count == 0) return ControlReply.Success(await ControlGyro4AllJsonAsync(game, gyro, false, token));
                    if (!runtimes.SystemOk) return ControlErrors.Refused(En(Gyro4AllDeploymentService.RuntimesSystemOldMessage));
                    result = await _managedComponents.RenameGyro4AllRuntimesAsync(game, token);
                    break;
                default:
                    if (Gyro4AllDeploymentService.EligibilityRefusal(game) is { } refusal && record is null) return ControlErrors.Refused(En(refusal));
                    if (manual is not null)
                        return ControlErrors.Refused($"{label} already has Gyro4All {manual.Version ?? "?"}, installed by hand as {manual.Name}.",
                            "Use adopt: RHI then updates and uninstalls that copy.");
                    if (record is not null && name is not null && !name.Equals(gyro.InstalledName(game), StringComparison.OrdinalIgnoreCase))
                        return ControlErrors.Refused($"Gyro4All is installed in {label} as {gyro.InstalledName(game)}.",
                            $"Uninstall it, then install it with --dll-name {name}.");
                    if (record is not null)
                    {
                        if (!force && !(await gyro.CheckUpdateAsync(game, token)).UpdateAvailable)
                            return ControlReply.Success(await ControlGyro4AllJsonAsync(game, gyro, false, token));
                        result = await _managedComponents.UpdateGyro4AllAsync(game, token);
                    }
                    else result = await _managedComponents.InstallGyro4AllAsync(game, name ?? Gyro4AllDeploymentService.DefaultName, token);
                    break;
            }
            return result.Success
                ? ControlReply.Success(WithWarnings(await ControlGyro4AllJsonAsync(game, gyro, true, token), warnings))
                : ControlErrors.Failed(En(result.Message));
        });
    }

    private async Task<JsonObject> ControlGyro4AllJsonAsync(DetectedGame game, Gyro4AllDeploymentService gyro, bool changed, CancellationToken cancellationToken)
    {
        var record = gyro.GetRecord(game);
        var check = record is null ? null : await gyro.CheckUpdateAsync(game, cancellationToken);
        var result = new JsonObject
        {
            ["game"] = game.DisplayName(),
            ["store"] = game.Source,
            ["changed"] = changed,
            ["installed"] = record is not null,
            ["version"] = record?.Version,
            ["dllName"] = gyro.InstalledName(game),
            ["updateAvailable"] = check?.UpdateAvailable == true,
            ["latestVersion"] = check is { CouldNotCheck: false } ? check.LatestVersion : null,
            ["dllNames"] = JsonNames(Gyro4AllDeploymentService.InstallNames),
            ["hasAsiLoader"] = _managedComponents.GetUltimateAsiLoaderRecord(game) is not null || _managedComponents.FindBundledUltimateAsiLoader(game) is not null,
            ["steamInput"] = Gyro4All.SteamInput(game) switch
            {
                SteamInputState.Off => "off",
                SteamInputState.OnOrDefault => "on",
                SteamInputState.Unknown => "unknown",
                _ => null,
            },
        };
        if (Gyro4AllDeploymentService.EligibilityRefusal(game) is { } blocked) result["blocked"] = En(blocked);
        if (record is null && gyro.FindManualInstall(game) is { } manual)
            result["installedByHand"] = new JsonObject { ["dllName"] = manual.Name, ["version"] = manual.Version };
        if (record is not null && gyro.CheckRuntimes(game) is { Old.Count: > 0 } runtimes)
            result["oldRuntimes"] = new JsonObject
            {
                ["files"] = JsonNames(runtimes.Old.Select(o => $"{o.Name} {o.Version}")),
                ["canFix"] = runtimes.SystemOk,
                ["note"] = "Gyro4All turns gyro off with these old Visual C++ files. fix-runtimes renames them so the game uses the Wine prefix's copies.",
            };
        return result;
    }
}
