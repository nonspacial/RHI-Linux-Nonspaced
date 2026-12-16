using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// w15/extras-fg fix round 5 (Sol r5 S17): HSF's Generic Depth edit (install), its restore (removal) and the removal's
/// pre-check follow one ReShade.ini link rule, the shared one (<c>ReShadeIniManager.LinkPolicy</c>): a link to a
/// same-name file in the game or in the user's ReShade config folder is written through; any other link refuses before
/// anything changes.
/// </summary>
public sealed partial class HsfDeploymentServiceTests
{
    private const string GenericDepthOff = "[ADDON]\nDisabledAddons=Generic Depth,Effect Runtime Sync\n[GENERAL]\nEffectSearchPaths=.\\reshade-shaders\\Shaders\\**\n";

    // A ReShade.ini moved to the user's ReShade config folder (isolated in tests) and linked back: HSF turns Generic Depth
    // on through the link and its removal turns it off again through it; the link stays a link both times.
    [Fact]
    public async Task GenericDepth_ThroughALinkToTheSharedReShadeFolder_IsEditedAndRestored_AndTheLinkStays()
    {
        var shared = Path.Combine(RenoDxIniOverrideManager.UserReShadeConfigDirectories[0], "hsf-" + Guid.NewGuid().ToString("N"));
        try
        {
            var fx = Fixture("gd-shared", GraphicsApi.DirectX12);
            var target = Path.Combine(Directory.CreateDirectory(shared).FullName, "ReShade.ini");
            File.WriteAllText(target, GenericDepthOff);
            var ini = Path.Combine(fx.Bin, "ReShade.ini");
            File.Delete(ini);
            File.CreateSymbolicLink(ini, target);

            var install = await fx.Service.InstallAsync(fx.Game, launchpadOn: false);

            Assert.True(install.Success, install.Message);
            Assert.NotNull(new FileInfo(ini).LinkTarget);
            Assert.Contains("DisabledAddons=Effect Runtime Sync", File.ReadAllText(target));

            var removal = await fx.Service.RemoveAsync(fx.Game);

            Assert.True(removal.Success, removal.Message);
            Assert.NotNull(new FileInfo(ini).LinkTarget);
            Assert.Contains("DisabledAddons=Generic Depth,Effect Runtime Sync", File.ReadAllText(target));
        }
        finally { try { Directory.Delete(shared, true); } catch (IOException) { } }
    }

    // A link to a file outside both the game and the ReShade config folder: the Generic Depth restore can't go through
    // it, so the removal refuses in its checks, before deleting anything (not afterwards, rolling back). Another component
    // still lists Launchpad's files here, so Launchpad's own search-path check leaves ReShade.ini alone.
    [Fact]
    public async Task GenericDepth_ThroughALinkOutsideBothRules_RefusesBeforeAnythingChanges()
    {
        var fx = Fixture("gd-outside", GraphicsApi.DirectX12);
        var ini = Path.Combine(fx.Bin, "ReShade.ini");
        File.WriteAllText(ini, GenericDepthOff);
        Assert.True((await fx.Service.InstallAsync(fx.Game, launchpadOn: false)).Success);
        var launchpad = Path.Combine(fx.Bin, "reshade-shaders", "RHI", ImmerseLaunchpadService.TreeName, "Shaders", "Launchpad.fx");
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(fx.Game), GameName = fx.Game.Name, Component = ManagedComponentKind.GitcUplift,
            BinaryDirectory = fx.Bin, Files = [new LinuxDeployedFile { Path = launchpad }]
        });
        var elsewhere = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "gd-elsewhere")).FullName, "ReShade.ini");
        File.Move(ini, elsewhere);
        File.CreateSymbolicLink(ini, elsewhere);
        var outside = File.ReadAllText(elsewhere);
        var addon = Path.Combine(fx.Bin, HsfPackage.Addon64);
        Assert.True(File.Exists(addon));

        var removal = await fx.Service.RemoveAsync(fx.Game);

        Assert.False(removal.Success);
        Assert.StartsWith(RenoDxIniOverrideManager.LinkRefusalPrefix, removal.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(addon)); // nothing deleted
        Assert.NotNull(fx.Records.Find(fx.Game, ManagedComponentKind.Hsf));
        Assert.Equal(outside, File.ReadAllText(elsewhere));
        Assert.NotNull(new FileInfo(ini).LinkTarget);
    }
}
