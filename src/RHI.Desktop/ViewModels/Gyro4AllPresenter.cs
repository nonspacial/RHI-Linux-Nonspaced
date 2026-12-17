using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Launch.LauncherOptions;

namespace RHI.Desktop.ViewModels;

/// <summary>What the Controller group shows for the selected game's Gyro4All.</summary>
public sealed record Gyro4AllState(bool Applies, string? Refusal, bool Installed, string? Version, string? Name, Gyro4AllManualInstall? Manual,
    Gyro4AllRuntimeStatus? Runtimes, SteamInputState SteamInput, Gyro4AllRefusal RefusalKind = Gyro4AllRefusal.None);

/// <summary>
/// #365 (upstream 2.9.6.6 MainViewModel.Gyro4All): the game ⚙ › Controller › Gyro4All — install as winmm.dll / version.dll /
/// gyro4all.asi, Update, Remove, Manage with RHI (a copy installed by hand), the old Visual C++ runtime rename, the games
/// list, and on Linux a line about Steam Input, which takes the controller (and its gyro) for Steam games unless it is off.
/// </summary>
public sealed class Gyro4AllPresenter(LinuxManagedComponentService components, SteamInputProbe? steamInput = null)
{
    private static string T(string key) => UiLocalizationService.Text(key);

    private readonly SteamInputProbe _steamInput = steamInput ?? new SteamInputProbe();

    public Gyro4AllState StateFor(DetectedGame? game)
    {
        if (game is null || components.Gyro4All is not { } gyro) return new(false, null, false, null, null, null, null, SteamInputState.NotSteam);
        var kind = Gyro4AllDeploymentService.Refusal(game);
        var refusal = Gyro4AllDeploymentService.EligibilityRefusal(game);
        var record = gyro.GetRecord(game);
        return new(refusal is null, refusal, record is not null, record?.Version, gyro.InstalledName(game), gyro.FindManualInstall(game),
            refusal is null ? gyro.CheckRuntimes(game) : null, SteamInput(game), kind);
    }

    /// <summary>Steam Input for the game (read by the platform's <see cref="SteamInputProbe"/>).</summary>
    public SteamInputState SteamInput(DetectedGame game) => _steamInput.Read(game);

    /// <summary>
    /// Council r1: the game's first Gyro4All asks the shared install notice first (the manifest's warnings, Valve Anti-Cheat,
    /// as every other first install), after Gyro4All's own refusals (native, the anti-cheat list, bitness); Cancel changes
    /// nothing and downloads nothing.
    /// </summary>
    public async Task<bool> InstallAsync(MainWindowViewModel vm, string name)
    {
        if (vm.SelectedGame is { } game && components.Gyro4All is { } gyro && gyro.GetRecord(game) is null
            && Gyro4AllDeploymentService.EligibilityRefusal(game) is null
            && !await vm.ConfirmUserInstallAsync(game, ManagedComponentKind.Gyro4All, Gyro4AllDeploymentService.DisplayName, installsTarget: true, null))
            return false;
        return await RunAsync(vm, "gyro4all", (game, token) => components.InstallGyro4AllAsync(game, name, token));
    }
    public Task<bool> UpdateAsync(MainWindowViewModel vm) => RunAsync(vm, "gyro4all", (game, token) => components.UpdateGyro4AllAsync(game, token));
    public Task<bool> RemoveAsync(MainWindowViewModel vm) => RunAsync(vm, "gyro4all", (game, token) => components.RemoveGyro4AllAsync(game, token));
    public Task<bool> AdoptAsync(MainWindowViewModel vm) => RunAsync(vm, "gyro4all", (game, token) => components.AdoptGyro4AllAsync(game, token));
    public Task<bool> RenameRuntimesAsync(MainWindowViewModel vm) => RunAsync(vm, "gyro4all", (game, token) => components.RenameGyro4AllRuntimesAsync(game, token));

    private static async Task<bool> RunAsync(MainWindowViewModel vm, string kind, Func<DetectedGame, CancellationToken, Task<ComponentOperationResult>> run)
    {
        if (vm.SelectedGame is not { } game) return false;
        using var op = vm.Operations.TryBegin(kind, cancellable: false);
        if (op is null)
        {
            vm.StatusText = T("Vm.AnotherRHIOperationAlreadyRunning");
            return false;
        }
        var result = await run(game, op.Token);
        vm.StatusText = UiLocalizationService.Present(result.Message);
        return result.Success;
    }
}
