using RHI.Core.Models;

namespace RHI.Core.Tests;

/// <summary>
/// #352 (upstream 2.9.6.6 "Automatic prerequisite installs"): installing RenoDX HDR, ReLimiter, Display Commander, DOF Fix
/// or MFG Unlock never stops at "ReShade required": the plan installs ReShade first, and RE Framework before it on an
/// RE Engine game; Luma installs its own ReShade (2.9.6.4). The row and rhi-cli both read this one plan.
/// </summary>
public sealed partial class ReShadeChannelTests
{
    [Theory]
    [InlineData(ManagedComponentKind.RenoDX)]
    [InlineData(ManagedComponentKind.ReLimiter)]
    [InlineData(ManagedComponentKind.DisplayCommander)]
    [InlineData(ManagedComponentKind.DofFix)]
    [InlineData(ManagedComponentKind.MfgAdaUnlock)]
    [InlineData(ManagedComponentKind.LumaFramework)]
    public void Prerequisites_ReShadeComesFirst_AndREFrameworkBeforeItOnAnREEngineGame(ManagedComponentKind target)
    {
        var (game, store) = CreateGame("prereq-" + target);
        var components = ManagedComponents(store, NewService(store, new MutableHandler(), Path.Combine(_root, "prereq-" + target + "-cache")));
        Assert.Equal([ManagedComponentKind.ReShade], components.PendingAutoDependencies(game, target));

        var (re, reStore) = CreateGame("prereq-re-" + target);
        re.EngineHint = "RE Engine";
        var reComponents = ManagedComponents(reStore, NewService(reStore, new MutableHandler(), Path.Combine(_root, "prereq-re-" + target + "-cache")));
        Assert.Equal([ManagedComponentKind.REFramework, ManagedComponentKind.ReShade], reComponents.PendingAutoDependencies(re, target));
    }

    [Fact]
    public async Task Prerequisites_AreInstalledBeforeTheComponent_InThePlansOrder()
    {
        var (game, store) = CreateGame("prereq-order");
        var components = ManagedComponents(store, NewService(store, new MutableHandler(), Path.Combine(_root, "prereq-order-cache")));
        IReadOnlyList<ManagedComponentKind>? installedBeforeTarget = null;

        var result = await components.InstallWithManagedDependenciesAsync(game, ManagedComponentKind.ReLimiter, null,
            () =>
            {
                installedBeforeTarget = store.FindAll(game).Select(record => record.Component).ToArray();
                return Task.FromResult(ComponentOperationResult.Ok("target installed"));
            }, CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.Equal([ManagedComponentKind.ReShade], installedBeforeTarget); // ReShade was there when ReLimiter's install ran
        Assert.Empty(components.PendingAutoDependencies(game, ManagedComponentKind.ReLimiter));
    }

    // w15/reshade review S4: on an anti-cheat game (#350) the prerequisite ReShade would be No Addons, which cannot load an
    // add-on: the install is refused while planning, and nothing is installed.
    [Theory]
    [InlineData(ManagedComponentKind.ReLimiter)]
    [InlineData(ManagedComponentKind.RenoDX)]
    public async Task Prerequisites_OnAnAntiCheatGame_RefuseAnAddonBesideNoAddonsReShade_AndInstallNothing(ManagedComponentKind target)
    {
        var (game, store) = CreateGame("prereq-noaddons-" + target);
        game.ManifestNoAddonReShade = true;
        var service = NewService(store, new MutableHandler(), Path.Combine(_root, "prereq-noaddons-" + target + "-cache"));
        service.NoAddonDefaults = new RHI.Platform.Linux.Deployment.NoAddonReShadeDefaults(Path.Combine(_root, "prereq-noaddons-" + target + ".json"));
        var components = ManagedComponents(store, service);
        var targetRan = false;

        Assert.Empty(components.PendingAutoDependencies(game, target));
        var result = await components.InstallWithManagedDependenciesAsync(game, target, null,
            () => { targetRan = true; return Task.FromResult(ComponentOperationResult.Ok("target installed")); }, CancellationToken.None);

        Assert.False(result.Success);
        Assert.StartsWith(RHI.Platform.Linux.Deployment.ManagedDependencyPlanner.NewReShadeNoAddonsPrefix, result.Message);
        Assert.False(targetRan);
        Assert.Empty(store.FindAll(game));
        Assert.False(File.Exists(Path.Combine(game.BinaryDirectory!, "dxgi.dll")));
    }
}
