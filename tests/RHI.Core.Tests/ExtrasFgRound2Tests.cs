using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>w15/extras-fg fix round 2 (Sol r2 S11, S12): the conflict probe looks where each extra loads from.</summary>
[Collection(UiLanguageCollection.Name)]
public sealed class ExtrasFgRound2Tests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-xfg-r2-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private DetectedGame Game(string name)
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, name, "game")).FullName;
        var exe = Path.Combine(bin, "Game.exe");
        PeArchitectureDetectorTests.WritePe(exe, 0x8664);
        var prefix = Directory.CreateDirectory(Path.Combine(_root, name, "pfx")).FullName;
        Directory.CreateDirectory(Path.Combine(prefix, "drive_c"));
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n");
        return new DetectedGame { Name = name, InstallPath = Path.Combine(_root, name), BinaryDirectory = bin, ExecutablePath = exe, Runner = "Proton",
            GraphicsApi = GraphicsApi.DirectX12, UserGraphicsApiOverride = GraphicsApi.DirectX12, Source = "Test", PrefixPath = prefix };
    }

    private static string MfgUnlockBlocked(string path)
        => ExtrasConflicts.BlockedPrefix + LinuxManagedComponentService.DisplayDependencyName(ManagedComponentKind.MfgAdaUnlock) + ExtrasConflicts.ByHandPrefix + path;

    private static async Task<ManagedComponent> EncoreRowAsync(ViewModelFixture fx, DetectedGame game)
    {
        var rows = ComponentProbe.Probe(game, GameFileIndexer.Build(game.InstallPath!, 8));
        await fx.Managed.PrepareGameAsync(game, GameFileIndexer.Build(game.InstallPath!, 8));
        fx.Managed.Decorate(game, rows);
        return rows.Single(row => row.Kind == ManagedComponentKind.RtxEncore);
    }

    // S11: an inactive copy (a backup in a subfolder) blocks neither the install nor the row; the active one beside the
    // game does, and the refusal names the file so it can be removed.
    [Fact]
    public async Task AnInactiveCopy_BlocksNothing_AndTheActiveOneNamesItsFile()
    {
        var game = Game("inactive-copy");
        using var fx = await ViewModelFixture.StartAsync([game]);
        var backups = Directory.CreateDirectory(Path.Combine(game.InstallPath!, "mod-backups")).FullName;
        File.WriteAllBytes(Path.Combine(backups, "mfgunlock.addon64"), [1, 2, 3]);

        var install = await fx.Managed.InstallAsync(game, ManagedComponentKind.RtxEncore, []);
        Assert.DoesNotContain(ExtrasConflicts.BlockedPrefix, install.Message, StringComparison.Ordinal);
        Assert.Null((await EncoreRowAsync(fx, game)).ExtraBlocker);

        var active = Path.Combine(game.BinaryDirectory!, "mfgunlock.addon64");
        File.WriteAllBytes(active, [1, 2, 3]);
        Assert.Equal(MfgUnlockBlocked(active), (await fx.Managed.InstallAsync(game, ManagedComponentKind.RtxEncore, [])).Message);
        var row = await EncoreRowAsync(fx, game);
        Assert.Equal(ManagedComponentKind.MfgAdaUnlock, row.ExtraBlocker);
        Assert.Equal(MfgUnlockBlocked(active), row.Note);

        File.Delete(active); // a 32-bit add-on in a 64-bit game isn't loaded either
        File.WriteAllBytes(Path.Combine(game.BinaryDirectory!, "mfgunlock.addon32"), [1, 2, 3]);
        Assert.DoesNotContain(ExtrasConflicts.BlockedPrefix, (await fx.Managed.InstallAsync(game, ManagedComponentKind.RtxEncore, [])).Message, StringComparison.Ordinal);
    }

    // S12: MFG Unlock in ReShade's external AddonPath (where ReShade loads add-ons) blocks a conflicting install, as the
    // rows see it.
    [Fact]
    public async Task MfgUnlock_InAnExternalAddonPath_BlocksTheInstall()
    {
        var game = Game("external-addonpath");
        using var fx = await ViewModelFixture.StartAsync([game]);
        var addons = Directory.CreateDirectory(Path.Combine(game.PrefixPath!, "drive_c", "ReShadeAddons")).FullName;
        File.WriteAllText(Path.Combine(game.BinaryDirectory!, "ReShade.ini"), "[ADDON]\nAddonPath=C:\\ReShadeAddons\n");
        var addon = Path.Combine(addons, "mfgunlock.addon64");
        File.WriteAllBytes(addon, [1, 2, 3]);

        Assert.Equal(MfgUnlockBlocked(addon), (await fx.Managed.InstallAsync(game, ManagedComponentKind.RtxEncore, [])).Message);
        Assert.Equal(ManagedComponentKind.MfgAdaUnlock, (await EncoreRowAsync(fx, game)).ExtraBlocker);
    }

    // Sol r3 S14: RTX Encore put there by hand as rtx-encore.asi in an ASI loader's plugins/ or scripts/ folder (where the
    // loader loads it) blocks OptiScaler, naming the file; the same file in mod-backups/ doesn't.
    [Theory]
    [InlineData("plugins")]
    [InlineData("scripts")]
    public async Task RtxEncoreAsAnAsi_InTheLoadersFolder_BlocksOptiScaler_AndABackupDoesnt(string folder)
    {
        var game = Game("encore-asi-" + folder);
        using var fx = await ViewModelFixture.StartAsync([game]);
        var encore = PeVersionReaderTests.BuildVersionedPe("2.0.0.0", "2.0.0", 80 * 1024,
            extraStrings: [("CompanyName", "SilyNoMeta"), ("FileDescription", "RTX Encore")]);
        File.WriteAllBytes(Path.Combine(game.BinaryDirectory!, "dinput8.dll"), PeVersionReaderTests.BuildVersionedPe("8.0.0.0", "8.0.0", 80 * 1024)); // the ASI loader
        var backup = Path.Combine(Directory.CreateDirectory(Path.Combine(game.InstallPath!, "mod-backups", folder)).FullName, RtxEncoreNames.AsiName);
        File.WriteAllBytes(backup, encore);
        Assert.DoesNotContain(ExtrasConflicts.BlockedPrefix, (await fx.Managed.InstallAsync(game, ManagedComponentKind.OptiScaler, [])).Message, StringComparison.Ordinal);

        var active = Path.Combine(Directory.CreateDirectory(Path.Combine(game.BinaryDirectory!, folder)).FullName, RtxEncoreNames.AsiName);
        File.WriteAllBytes(active, encore);

        Assert.Equal(ExtrasConflicts.BlockedPrefix + LinuxManagedComponentService.DisplayDependencyName(ManagedComponentKind.RtxEncore) + ExtrasConflicts.ByHandPrefix + active,
            (await fx.Managed.InstallAsync(game, ManagedComponentKind.OptiScaler, [])).Message);
        Assert.Equal(active, ExtrasConflictProbe.Detect(game)[ManagedComponentKind.RtxEncore]);
    }
}
