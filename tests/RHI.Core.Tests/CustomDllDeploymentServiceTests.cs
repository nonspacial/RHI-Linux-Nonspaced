using RHI.Core.Services;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #348: the user's own DLLs go into a game under the name they pick, beside its executable: the game's own file is kept and
/// put back, each name carries its Wine override (native,builtin) and loses it with the DLL, several fit one game, no other
/// component overwrites one, and a newer file of the same name reaches every game that has it, except a copy replaced or
/// deleted by hand. Real files, a real prefix registry and the real ledger and journal; nothing is faked but the folder.
/// </summary>
public sealed class CustomDllDeploymentServiceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-cdll-").FullName;
    private readonly LinuxDeploymentRecordStore _records;
    private readonly WineDllOverrideService _overrides = new();
    private readonly CustomDllDeploymentService _service;
    private string Folder => Path.Combine(_root, "Custom", "DLLs");

    public CustomDllDeploymentServiceTests()
    {
        _records = new LinuxDeploymentRecordStore(Path.Combine(_root, "deployments.json"));
        var journal = new DeploymentJournal(Path.Combine(_root, "journal"));
        _service = new CustomDllDeploymentService(_records, _overrides, Folder, journal, new NotRunning());
        Directory.CreateDirectory(Folder);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private sealed class NotRunning : IGameRunningProbe
    {
        public bool IsRunning(DetectedGame game) => false;
    }

    /// <summary>A PE DLL (IMAGE_FILE_DLL set) for <paramref name="machine"/>, its bytes marked so versions differ.</summary>
    /// <summary>
    /// A whole PE DLL image for <paramref name="machine"/>: file header (one section, IMAGE_FILE_DLL), an optional header of the
    /// machine's kind and a section whose raw data ends <paramref name="sectionEnd"/> bytes into the file (the file's end when
    /// null; past it for a cut-off copy). The rest is <paramref name="marker"/> bytes, so versions differ.
    /// </summary>
    internal static byte[] Dll(ushort machine, byte marker, int size = 64 * 1024, int? sectionEnd = null)
    {
        var bytes = CacheForeignFileRejectionTests.Pe(machine, size, marker);
        var x64 = machine == 0x8664;
        BitConverter.GetBytes((ushort)1).CopyTo(bytes, 0x86);                        // NumberOfSections
        BitConverter.GetBytes((ushort)(x64 ? 0xF0 : 0xE0)).CopyTo(bytes, 0x94);       // SizeOfOptionalHeader
        BitConverter.GetBytes((ushort)0x2022).CopyTo(bytes, 0x96);                    // Characteristics: DLL
        BitConverter.GetBytes((ushort)(x64 ? 0x20B : 0x10B)).CopyTo(bytes, 0x98);     // optional header magic
        var section = 0x98 + (x64 ? 0xF0 : 0xE0);
        System.Text.Encoding.ASCII.GetBytes(".text\0\0\0").CopyTo(bytes, section);
        var end = sectionEnd ?? size;
        BitConverter.GetBytes(0x400).CopyTo(bytes, section + 20);                     // PointerToRawData
        BitConverter.GetBytes(end - 0x400).CopyTo(bytes, section + 16);               // SizeOfRawData
        return bytes;
    }

    private DetectedGame Game(string name, bool x86 = false)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "games", name, "bin")).FullName;
        var exe = Path.Combine(dir, "Game.exe");
        File.WriteAllBytes(exe, CacheForeignFileRejectionTests.Pe(x86 ? (ushort)0x014C : (ushort)0x8664, 64 * 1024, 0x11));
        var prefix = Directory.CreateDirectory(Path.Combine(_root, "prefixes", name)).FullName;
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n\n[Software\\\\Wine\\\\Other] 1\n\"x\"=\"y\"\n");
        return new DetectedGame
        {
            Name = name, Source = "Manual", Runner = "Wine", InstallPath = Path.GetDirectoryName(dir)!, ExecutablePath = exe, BinaryDirectory = dir,
            PrefixPath = prefix, GraphicsApi = GraphicsApi.DirectX11,
        };
    }

    private static string Hive(DetectedGame game) => File.ReadAllText(Path.Combine(game.PrefixPath!, "user.reg"));

    [Fact]
    public async Task UnderAChosenName_TheGamesFileIsKept_TheWineOverrideComes_AndBothGoBack()
    {
        File.WriteAllBytes(Path.Combine(Folder, "SpecialK64.dll"), Dll(0x8664, 0x51));
        var game = Game("Kept");
        var target = Path.Combine(game.BinaryDirectory!, "dxgi.dll");
        File.WriteAllText(target, "the game's own dxgi");
        var hiveBefore = Hive(game);

        var installed = await _service.InstallAsync(game, "SpecialK64.dll", "dxgi.dll");

        Assert.True(installed.Success, installed.Message);
        Assert.Equal(File.ReadAllBytes(Path.Combine(Folder, "SpecialK64.dll")), File.ReadAllBytes(target));
        Assert.Equal("the game's own dxgi", File.ReadAllText(target + ".original"));
        Assert.Contains("\"dxgi\"=\"native,builtin\"", Hive(game));
        Assert.Contains("[Software\\\\Wine\\\\AppDefaults\\\\Game.exe\\\\DllOverrides]", Hive(game)); // per game, not the whole prefix
        var install = Assert.Single(_service.Installed(game));
        Assert.Equal(("SpecialK64.dll", "dxgi.dll", true), (install.Source, install.InstalledAs, install.KeptGameFile));
        Assert.Equal(CustomDllState.UpToDate, Assert.Single(_service.States(game)).State);

        var removed = await _service.RemoveAsync(game, "SpecialK64.dll");

        Assert.True(removed.Success, removed.Message);
        Assert.Equal("the game's own dxgi", File.ReadAllText(target));
        Assert.False(File.Exists(target + ".original"));
        Assert.Null(_records.Find(game, ManagedComponentKind.CustomDll));
        Assert.DoesNotContain("\"dxgi\"=\"native,builtin\"", Hive(game));
        Assert.DoesNotContain("AppDefaults\\\\Game.exe", Hive(game)); // the section RHI made is gone again
        Assert.Contains("\"x\"=\"y\"", hiveBefore);
    }

    [Fact]
    public async Task SeveralGoIntoOneGame_AndTakingOneOut_LeavesTheOtherWithItsOverride()
    {
        File.WriteAllBytes(Path.Combine(Folder, "SpecialK64.dll"), Dll(0x8664, 0x51));
        File.WriteAllBytes(Path.Combine(Folder, "Reshade-custom.dll"), Dll(0x8664, 0x61));
        var game = Game("Several");

        Assert.True((await _service.InstallAsync(game, "SpecialK64.dll", "dxgi.dll")).Success);
        Assert.True((await _service.InstallAsync(game, "Reshade-custom.dll", "version.dll")).Success);
        var refused = await _service.InstallAsync(game, "SpecialK64.dll", "winmm.dll");
        Assert.StartsWith(CustomDllDeploymentService.AlreadyInstalledPrefix, refused.Message);
        Assert.Equal(2, _service.Installed(game).Count);

        Assert.True((await _service.RemoveAsync(game, "SpecialK64.dll")).Success);

        Assert.False(File.Exists(Path.Combine(game.BinaryDirectory!, "dxgi.dll")));
        Assert.True(File.Exists(Path.Combine(game.BinaryDirectory!, "version.dll")));
        Assert.DoesNotContain("\"dxgi\"=", Hive(game));
        Assert.Contains("\"version\"=\"native,builtin\"", Hive(game));
        Assert.Equal("Reshade-custom.dll", Assert.Single(_service.Installed(game)).Source);
    }

    [Fact]
    public async Task NoOtherComponent_OverwritesACustomDll_AndACustomDllNeverTakesAComponentsName()
    {
        File.WriteAllBytes(Path.Combine(Folder, "SpecialK64.dll"), Dll(0x8664, 0x51));
        var game = Game("Guarded");
        Assert.True((await _service.InstallAsync(game, "SpecialK64.dll", "version.dll")).Success);
        var ours = File.ReadAllBytes(Path.Combine(game.BinaryDirectory!, "version.dll"));

        // DLSS Enabler's default name is version.dll: refused before anything is downloaded or written
        using var http = new HttpClient(new Refuse());
        var enabler = new StandaloneDlssEnablerDeploymentService(http, _records, _overrides, new RHI.Platform.Linux.Paths.StandaloneDlssEnablerPreferenceStore(Path.Combine(_root, "de.json")), Path.Combine(_root, "cache"));
        var result = await enabler.InstallAsync(game, "version.dll");
        Assert.False(result.Success);
        Assert.Contains("version.dll", result.Message);
        Assert.Equal(ours, File.ReadAllBytes(Path.Combine(game.BinaryDirectory!, "version.dll")));

        // A file of another RHI component: the custom DLL can't take its name
        var other = Path.Combine(game.BinaryDirectory!, "winmm.dll");
        File.WriteAllText(other, "another component");
        _records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.Rtx40MfgStandalone,
            BinaryDirectory = game.BinaryDirectory!, Files = [new LinuxDeployedFile { Path = other, Sha256 = FileHash.Sha256Hex(other) }],
        });
        File.WriteAllBytes(Path.Combine(Folder, "Other.dll"), Dll(0x8664, 0x71));
        var held = await _service.InstallAsync(game, "Other.dll", "winmm.dll");
        Assert.StartsWith(CustomDllDeploymentService.NameHeldPrefix, held.Message);
        Assert.DoesNotContain("winmm.dll", _service.FreeNames(game));
        Assert.Equal("another component", File.ReadAllText(other));
    }

    private sealed class Refuse : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("offline test");
    }

    [Fact]
    public async Task ANewerFile_UpdatesEveryGame_ButNotACopyReplacedByHand_AndADeletedCopyIsNotPutBack()
    {
        var source = Path.Combine(Folder, "SpecialK64.dll");
        File.WriteAllBytes(source, Dll(0x8664, 0x51));
        var a = Game("Updated");
        var b = Game("Hand replaced");
        var c = Game("Deleted");
        File.WriteAllText(Path.Combine(c.BinaryDirectory!, "dxgi.dll"), "c's own dxgi");
        foreach (var g in new[] { a, b, c }) Assert.True((await _service.InstallAsync(g, "SpecialK64.dll", "dxgi.dll")).Success);
        File.WriteAllText(Path.Combine(b.BinaryDirectory!, "dxgi.dll"), "the user's own build");
        File.Delete(Path.Combine(c.BinaryDirectory!, "dxgi.dll"));
        Assert.Equal(CustomDllState.ChangedOutsideRhi, _service.States(b).Single().State);

        var newer = Dll(0x8664, 0x52);
        File.WriteAllBytes(source, newer);
        Assert.Equal(CustomDllState.UpdatePending, _service.States(a).Single().State);
        var result = await _service.UpdateAllAsync([a, b, c]);

        Assert.Equal((3, 1, 0, 1), (result.GamesChecked, result.Updated, result.Failed, result.Dropped));
        Assert.Equal(newer, File.ReadAllBytes(Path.Combine(a.BinaryDirectory!, "dxgi.dll")));
        Assert.Equal(CustomDllState.UpToDate, _service.States(a).Single().State);
        Assert.Equal("the user's own build", File.ReadAllText(Path.Combine(b.BinaryDirectory!, "dxgi.dll")));
        Assert.Equal("c's own dxgi", File.ReadAllText(Path.Combine(c.BinaryDirectory!, "dxgi.dll"))); // the game's file is back
        Assert.Empty(_service.Installed(c));
        Assert.DoesNotContain("\"dxgi\"=", Hive(c));

        // The hand-replaced copy is the user's now: removal keeps it, with the override it needs
        var removed = await _service.RemoveAsync(b, "SpecialK64.dll");
        Assert.True(removed.Success);
        Assert.Contains(CustomDllDeploymentService.ChangedKeptNote.Trim(), removed.Message);
        Assert.Equal("the user's own build", File.ReadAllText(Path.Combine(b.BinaryDirectory!, "dxgi.dll")));
    }

    [Fact]
    public async Task Refusals_ChangeNothing()
    {
        File.WriteAllBytes(Path.Combine(Folder, "SpecialK64.dll"), Dll(0x8664, 0x51));
        var program = Dll(0x8664, 0x51);
        BitConverter.GetBytes((ushort)0x0022).CopyTo(program, 0x96); // a program, not a DLL
        File.WriteAllBytes(Path.Combine(Folder, "NotADll.dll"), program);
        var x86 = Game("Thirty-two", x86: true);
        Assert.StartsWith(CustomDllDeploymentService.WrongBitnessPrefix, (await _service.InstallAsync(x86, "SpecialK64.dll", "dxgi.dll")).Message);
        var game = Game("Refusing");
        Assert.StartsWith(CustomDllDeploymentService.BadNamePrefix, (await _service.InstallAsync(game, "SpecialK64.dll", "../dxgi.dll")).Message);
        Assert.StartsWith(CustomDllDeploymentService.UnusablePrefix, (await _service.InstallAsync(game, "NotADll.dll", "dxgi.dll")).Message);
        Assert.StartsWith(CustomDllDeploymentService.NotInFolderPrefix, (await _service.InstallAsync(game, "../SpecialK64.dll", "dxgi.dll")).Message);
        var target = Path.Combine(game.BinaryDirectory!, "dxgi.dll");
        File.WriteAllText(target, "game");
        File.WriteAllText(target + ".original", "older");
        Assert.Equal(CustomDllDeploymentService.BothThereMessage, (await _service.InstallAsync(game, "SpecialK64.dll", "dxgi.dll")).Message);
        var native = Game("Native");
        native.Runner = "Native Linux";
        Assert.Equal(CustomDllDeploymentService.NativeLinuxMessage, (await _service.InstallAsync(native, "SpecialK64.dll", "dxgi.dll")).Message);
        Assert.Empty(_records.All());
        Assert.Equal("game", File.ReadAllText(target));
    }

    [Fact]
    public async Task S6_AHalfCopiedDll_ValidHeaderCutOffSections_IsRefused_AndNoGameChanges()
    {
        var source = Path.Combine(Folder, "SpecialK64.dll");
        File.WriteAllBytes(source, Dll(0x8664, 0x51));
        var game = Game("Half Copied");
        Assert.True((await _service.InstallAsync(game, "SpecialK64.dll", "dxgi.dll")).Success);
        var installed = File.ReadAllBytes(Path.Combine(game.BinaryDirectory!, "dxgi.dll"));

        // A copy into the folder caught half way: its header says the section runs to 64 KiB, only 16 KiB are there
        File.WriteAllBytes(source, Dll(0x8664, 0x52, size: 16 * 1024, sectionEnd: 64 * 1024));
        Assert.StartsWith("its sections run past", CustomDllDeploymentService.ReadPe(source).Problem);
        var result = await _service.UpdateAllAsync([game]);

        Assert.Equal(0, result.Updated);
        Assert.Equal(installed, File.ReadAllBytes(Path.Combine(game.BinaryDirectory!, "dxgi.dll")));
        var other = Game("Fresh");
        Assert.StartsWith(CustomDllDeploymentService.UnusablePrefix, (await _service.InstallAsync(other, "SpecialK64.dll", "dxgi.dll")).Message);
        Assert.False(File.Exists(Path.Combine(other.BinaryDirectory!, "dxgi.dll")));
    }

    [Fact]
    public async Task S7_AnUpdateOfTheOtherBitness_IsNotPushedIntoTheGame()
    {
        var source = Path.Combine(Folder, "SpecialK64.dll");
        File.WriteAllBytes(source, Dll(0x8664, 0x51));
        var game = Game("Sixty-four");
        Assert.True((await _service.InstallAsync(game, "SpecialK64.dll", "dxgi.dll")).Success);
        var installed = File.ReadAllBytes(Path.Combine(game.BinaryDirectory!, "dxgi.dll"));

        File.WriteAllBytes(source, Dll(0x014C, 0x61)); // the 32-bit build dropped in under the same name
        var result = await _service.UpdateAllAsync([game]);

        Assert.Equal((0, 1), (result.Updated, result.Failed));
        Assert.Equal(installed, File.ReadAllBytes(Path.Combine(game.BinaryDirectory!, "dxgi.dll")));
        Assert.Equal(CustomDllState.UpdatePending, _service.States(game).Single().State); // shown, never forced in
    }

    [Fact]
    public async Task CouncilR1_TheUpdatePass_NeverChangesAGameNowNative_NeitherItsFilesNorItsWineOverrides()
    {
        var source = Path.Combine(Folder, "SpecialK64.dll");
        File.WriteAllBytes(source, Dll(0x8664, 0x51));
        var (newer, gone) = (Game("Now Native"), Game("Now Native, Copy Gone"));
        Assert.True((await _service.InstallAsync(newer, "SpecialK64.dll", "dxgi.dll")).Success);
        Assert.True((await _service.InstallAsync(gone, "SpecialK64.dll", "dxgi.dll")).Success);
        newer.Runner = gone.Runner = GameRunners.NativeLinux; // switched to the native build (same record key)
        File.Delete(Path.Combine(gone.BinaryDirectory!, "dxgi.dll"));
        File.WriteAllBytes(source, Dll(0x8664, 0x52));
        var installed = File.ReadAllBytes(Path.Combine(newer.BinaryDirectory!, "dxgi.dll"));
        var (hives, records) = ((Hive(newer), Hive(gone)), _records.All().Count);

        var result = await _service.UpdateAllAsync([newer, gone]);

        Assert.Equal(new CustomDllUpdateResult(0, 0, 0, 0), result);
        Assert.Equal(installed, File.ReadAllBytes(Path.Combine(newer.BinaryDirectory!, "dxgi.dll")));
        Assert.Equal(hives, (Hive(newer), Hive(gone))); // no Wine override taken away either
        Assert.Equal(records, _records.All().Count);
    }

    [Fact]
    public async Task CouncilR1_AGameOfUnknownBitness_TakesNoCustomDll_AndNoUpdate()
    {
        var source = Path.Combine(Folder, "SpecialK64.dll");
        File.WriteAllBytes(source, Dll(0x8664, 0x51));
        var game = Game("Unknown Bitness");
        Assert.True((await _service.InstallAsync(game, "SpecialK64.dll", "dxgi.dll")).Success);
        var installed = File.ReadAllBytes(Path.Combine(game.BinaryDirectory!, "dxgi.dll"));
        File.WriteAllText(game.ExecutablePath!, "not a PE any more"); // RHI can't tell its bitness now
        Assert.Equal(PeArchitecture.Unknown, GameArchitecture.Of(game));
        File.WriteAllBytes(source, Dll(0x8664, 0x52));

        var result = await _service.UpdateAllAsync([game]);

        Assert.Equal((0, 1), (result.Updated, result.Failed));
        Assert.Equal(installed, File.ReadAllBytes(Path.Combine(game.BinaryDirectory!, "dxgi.dll")));
        var fresh = Game("Unknown Fresh");
        File.WriteAllText(fresh.ExecutablePath!, "not a PE");
        Assert.Equal(CustomDllDeploymentService.UnknownBitnessMessage, (await _service.InstallAsync(fresh, "SpecialK64.dll", "dxgi.dll")).Message);
        Assert.False(File.Exists(Path.Combine(fresh.BinaryDirectory!, "dxgi.dll")));
    }
}
