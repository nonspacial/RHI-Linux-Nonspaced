using RHI.CliProtocol;
using RHI.Core.Deployment;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Backup;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Hdr;

namespace RHI.Core.Tests;

/// <summary>
/// Council r3 (A4): a custom DLL whose bytes in the folder came from a backup goes into a game from the Custom DLLs picker only
/// once the user confirms it (the dialog names the file and says it came from a backup), a first tick and a new name alike;
/// No leaves the game as it was. rhi-cli never approves for the user: it refuses before anything changes.
/// </summary>
public sealed partial class TuneDesktopTests
{
    private const string HeldDll = "SpecialK64.dll";

    // The app's composition: the custom DLL service reads the restore's hold list. The folder has the backup's bytes.
    private static (RestoredCustomDlls Holds, string Source) HoldRestoredDll(ViewModelFixture fx, byte fill)
    {
        var holds = new RestoredCustomDlls(Path.Combine(fx.Root, "state", RestoredCustomDlls.FileName));
        Directory.CreateDirectory(Path.GetDirectoryName(holds.FilePath)!);
        fx.Managed.CustomDlls = new CustomDllDeploymentService(fx.Records, new WineDllOverrideService(), fx.Vm.CustomDlls.FolderPath, restored: holds);
        var source = Path.Combine(fx.Vm.CustomDlls.EnsureFolder(), HeldDll);
        File.WriteAllBytes(source, CustomDllDeploymentServiceTests.Dll(0x8664, fill));
        holds.Mark([(RestoredCustomDlls.DllSource(HeldDll), FileHash.Sha256Hex(source))]);
        return (holds, source);
    }

    private static List<(string Title, string Text)> Answer(ViewModelFixture fx, Func<bool> yes)
    {
        var asked = new List<(string, string)>();
        fx.Vm.ConfirmAsync = (title, text, _) => { asked.Add((title, text)); return Task.FromResult(yes()); };
        return asked;
    }

    [Fact]
    public async Task Restored_PickerAsksNamingTheFileAndTheBackup_NoLeavesTheGame_YesPutsItIn()
    {
        var game = Game("Restored Pick");
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        var (_, source) = HoldRestoredDll(fx, 0x52);
        var yes = false;
        var asked = Answer(fx, () => yes);
        CustomDllChoice[] tick = [new(HeldDll, true, "dxgi.dll")];
        var target = Path.Combine(game.BinaryDirectory!, "dxgi.dll");

        Assert.Equal(["Nothing was changed. The custom DLL from the backup stays out of this game."], await fx.Vm.ApplyCustomDllsAsync(game, tick));
        Assert.Equal("Nothing was changed. The custom DLL from the backup stays out of this game.", fx.Vm.StatusText); // after the page reloads
        var (title, text) = Assert.Single(asked);
        Assert.Equal("Use a custom DLL from a backup?", title);
        Assert.Equal($"{HeldDll} came from a backup: RHI restored it into your custom DLL folder, and it isn't one you added on this PC. Put it into {game.Name}?", text);
        Assert.Empty(fx.Vm.CustomDlls.Installed(game));
        Assert.False(File.Exists(target));

        yes = true;
        Assert.Contains("Custom DLL installed as dxgi.dll", Assert.Single(await fx.Vm.ApplyCustomDllsAsync(game, tick)));
        Assert.Equal(2, asked.Count);
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(target)); // the backup's bytes, approved for this game
        Assert.Empty(fx.Vm.CustomDlls.HeldToInstall(game, [HeldDll]));
    }

    [Fact]
    public async Task Restored_ADeclinedNewName_KeepsTheOldInstall()
    {
        var game = Game("Restored Rename");
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        Answer(fx, () => true);
        File.WriteAllBytes(Path.Combine(fx.Vm.CustomDlls.EnsureFolder(), HeldDll), CustomDllDeploymentServiceTests.Dll(0x8664, 0x51));
        Assert.Single(await fx.Vm.ApplyCustomDllsAsync(game, [new(HeldDll, true, "dxgi.dll")])); // this PC's own bytes
        var old = Path.Combine(game.BinaryDirectory!, "dxgi.dll");
        var mine = File.ReadAllBytes(old);
        HoldRestoredDll(fx, 0x53); // then a restore brings other bytes of it
        var asked = Answer(fx, () => false);

        Assert.Equal(["Nothing was changed. The custom DLL from the backup stays out of this game."],
            await fx.Vm.ApplyCustomDllsAsync(game, [new(HeldDll, true, "winmm.dll")]));

        Assert.Single(asked);
        Assert.Equal("dxgi.dll", Assert.Single(fx.Vm.CustomDlls.Installed(game)).InstalledAs);
        Assert.Equal(mine, File.ReadAllBytes(old));
        Assert.False(File.Exists(Path.Combine(game.BinaryDirectory!, "winmm.dll")));
    }

    [Fact]
    public async Task Restored_RhiCliRefuses_AFirstInstallAndANewName_BeforeAnythingChanges()
    {
        var game = Game("Restored Cli");
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        async Task<ControlReply> Install(string name) => await fx.Vm.RunControlRequestAsync(R("custom-dll-install", game.Name, "SpecialK64",
            options: new() { ["as"] = name, ["force"] = "true" }), CancellationToken.None);
        HoldRestoredDll(fx, 0x52);
        var asked = Answer(fx, () => true);

        var refused = await Install("dxgi");
        Assert.Equal(ControlErrorCodes.Refused, refused.Error!.Code);
        Assert.Equal(CustomDllDeploymentService.RestoredHeldPrefix + HeldDll, refused.Error.Message);
        Assert.Empty(fx.Vm.CustomDlls.Installed(game));
        Assert.Empty(asked); // rhi-cli never asks the window, and never approves for the user

        // Installed from the window (approved), then a restore brings other bytes: a new name from rhi-cli is refused too,
        // and the game keeps the old install
        Assert.Single(await fx.Vm.ApplyCustomDllsAsync(game, [new(HeldDll, true, "dxgi.dll")]));
        HoldRestoredDll(fx, 0x54);
        var old = File.ReadAllBytes(Path.Combine(game.BinaryDirectory!, "dxgi.dll"));
        Assert.Equal(ControlErrorCodes.Refused, (await Install("winmm")).Error!.Code);
        Assert.Equal("dxgi.dll", Assert.Single(fx.Vm.CustomDlls.Installed(game)).InstalledAs);
        Assert.Equal(old, File.ReadAllBytes(Path.Combine(game.BinaryDirectory!, "dxgi.dll")));
    }
}
