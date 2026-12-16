using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;

namespace RHI.Desktop.ViewModels;

/// <summary>What BFI Presenter's Extras row shows for the selected game (#360).</summary>
/// <param name="Visible">False for a game it can never apply to (native Linux, no confirmed patch target).</param>
/// <param name="Refusal">Why it can't be installed in this game (the Vulkan layer isn't ported, DirectX 8/10…), or null.</param>
public sealed record BfiPresenterRowState(bool Visible, bool Installed, bool CanAct, string Status, bool UpdateAvailable, string? Refusal,
    string? IniPath);

/// <summary>
/// #360 (upstream 2.9.6.10 <c>DetailPanelBuilder.Extras.BfiPresenter</c>): BFI Presenter's row in Extras › Motion
/// Clarity, per game. Install goes through the shell's shared install step (<see cref="MainWindowViewModel.ConfirmComponentInstallAsync"/>
/// and <see cref="MainWindowViewModel.InstallComponentAsync"/>, as a component row, rhi-cli and Tune), which installs ReShade
/// first where RHI has none; Check, Update and Remove run under the operation gate with one status line.
/// </summary>
public sealed class BfiPresenterPresenter(LinuxManagedComponentService components)
{
    private static string T(string key) => UiLocalizationService.Text(key);
    private static string TF(string key, params object?[] args) => UiLocalizationService.Format(key, args);

    private bool? _updateAvailable;
    private string? _checkedFor;

    public BfiPresenterRowState StateFor(MainWindowViewModel vm) => StateFor(vm.SelectedGame, !vm.IsBusy && !vm.IsSelectionProbeBusy);

    public BfiPresenterRowState StateFor(DetectedGame? game, bool idle)
    {
        if (game is null || components.BfiPresenter is null || RHI.Core.Services.GameRunners.IsNativeLinux(game)
            || !game.HasConfirmedPatchTarget)
            return new(false, false, false, "", false, null, null);
        if (_checkedFor != Key(game)) (_updateAvailable, _checkedFor) = (null, Key(game));
        if (components.BfiPresenterInstalledVersion(game) is { } version)
            return new(true, true, idle, "v" + version, _updateAvailable == true, null, components.BfiPresenterIniPath(game));
        var refusal = components.BfiPresenterRefusal(game) is { } refused ? UiLocalizationService.Present(refused) : null;
        return new(true, false, idle && refusal is null, refusal is null ? T("Bfi.Ready") : T("Bfi.NotAvailable"), false, refusal, null);
    }

    /// <summary>Install: the shared step's questions (manifest warnings, notices), then the install with ReShade first if needed.</summary>
    public async Task InstallAsync(MainWindowViewModel vm)
    {
        if (vm.SelectedGame is not { } game) return;
        var (accepted, _) = await vm.ConfirmComponentInstallAsync(game, ManagedComponentKind.BfiPresenter, LinuxManagedComponentService.BfiPresenterDisplayName,
            null, OptiScalerVariant.Stable);
        if (!accepted) return;
        await RunAsync(vm, "bfi-install", "Vm.Installing", (g, token) => vm.InstallComponentAsync(g, ManagedComponentKind.BfiPresenter, [],
            OptiScalerVariant.Stable, Dlss5FeederConsumer.RenoDxDlss5, null, token));
    }

    public Task RemoveAsync(MainWindowViewModel vm)
        => RunAsync(vm, "bfi-remove", "Vm.RemovingRHIManaged", (game, token) => vm.RemoveComponentAsync(game, ManagedComponentKind.BfiPresenter, token));

    public Task UpdateAsync(MainWindowViewModel vm)
        => RunAsync(vm, "bfi-update", "Bfi.Updating", async (game, token) =>
        {
            var result = await components.UpdateManagedAsync(game, ManagedComponentKind.BfiPresenter, [], token);
            if (result.Success) _updateAvailable = false;
            return result;
        });

    /// <summary>Check for an update (the row's Check); the status line says what it found.</summary>
    public async Task CheckAsync(MainWindowViewModel vm)
    {
        if (vm.SelectedGame is not { } game) return;
        using var op = vm.Operations.TryBegin("bfi-check", cancellable: false);
        if (op is null)
        {
            vm.StatusText = T("Vm.AnotherRHIOperationAlreadyRunning");
            return;
        }
        var check = await components.CheckManagedUpdateAsync(game, ManagedComponentKind.BfiPresenter, [], op.Token);
        _updateAvailable = check.UpdateAvailable;
        _checkedFor = Key(game);
        vm.StatusText = UiLocalizationService.Present(check.Message);
    }

    /// <summary>r1 R7: the update state is kept per game key (two games can share a display name).</summary>
    private static string Key(DetectedGame game) => RHI.Platform.Linux.Settings.LinuxGameLibraryStore.GameKey(game);

    private static async Task RunAsync(MainWindowViewModel vm, string kind, string busyKey,
        Func<DetectedGame, CancellationToken, Task<ComponentOperationResult>> action)
    {
        if (vm.SelectedGame is not { } game) return;
        using var op = vm.Operations.TryBegin(kind);
        if (op is null)
        {
            vm.StatusText = T("Vm.AnotherRHIOperationAlreadyRunning");
            return;
        }
        vm.StatusText = TF(busyKey, LinuxManagedComponentService.BfiPresenterDisplayName);
        ComponentOperationResult result;
        try
        {
            result = await action(game, op.Token);
        }
        catch (OperationCanceledException) when (op.CancelRequested)
        {
            vm.StatusText = MainWindowViewModel.OperationCancelledText();
            return;
        }
        vm.StatusText = UiLocalizationService.Present(result.Message);
        await vm.ReprobeSelectedAsync(game);
    }
}
