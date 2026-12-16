using System.IO.Compression;
using System.Text;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #355 (upstream 2.9.6.4 <c>7a33fcd3</c>, "Luma 2"): Luma's standalone builds are the game's dxgi.dll and load ReShade from
/// beside them as ReShade64.dll / ReShade32.dll. RHI reads the format from each package; installs Luma's dxgi.dll and moves
/// RHI's ReShade beside it (its dxgi Wine override passes to Luma) or installs Luma alone with its own override; keeps Luma's
/// settings in Luma.toml (HDR on, the menu key, peak brightness); moves a game between the two kinds on update; and on
/// removal puts ReShade back as dxgi.dll with its override. A dxgi.dll RHI did not place is never replaced.
/// </summary>
public sealed partial class LumaStandaloneTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rhi-luma-standalone-" + Guid.NewGuid().ToString("N"));

    public LumaStandaloneTests() => Directory.CreateDirectory(_root);

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    // ── the format and Luma.toml ───────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(new[] { "Luma-Game.addon64", "dxgi.dll" }, false, LumaFormat.ReShadeAddon)]
    [InlineData(new[] { "dxgi.dll", "Luma.toml" }, false, LumaFormat.Standalone)]
    [InlineData(new[] { "dxgi.dll" }, true, LumaFormat.ReShadeAddon)] // the root dxgi.dll is ReShade: the add-on format
    [InlineData(new[] { "readme.txt" }, false, LumaFormat.ReShadeAddon)]
    public void Format_IsReadFromThePackagesRoot(string[] names, bool dxgiIsReShade, LumaFormat expected)
        => Assert.Equal(expected, LumaFrameworkDeploymentService.DetectFormat(names, dxgiIsReShade));

    [Fact]
    public void LumaToml_ChangesOnlyTheKeysLine_AndAddsTheTableWhenMissing()
    {
        const string toml = "# Luma settings\n[Luma]\nDisplayMode = 0\n\n[Other]\nDisplayMode = 7\n";

        var updated = LumaFrameworkDeploymentService.SetTomlValue(toml, "Luma", "DisplayMode", "1");
        updated = LumaFrameworkDeploymentService.SetTomlValue(updated, "Luma", "OverlayKey", "45");

        Assert.Equal("# Luma settings\n[Luma]\nDisplayMode = 1\nOverlayKey = 45\n\n[Other]\nDisplayMode = 7\n", updated);
        Assert.Equal("[Luma]\nScenePeakWhite = 1000\n", LumaFrameworkDeploymentService.SetTomlValue("", "Luma", "ScenePeakWhite", "1000"));
        Assert.Equal("# Luma settings\n[Luma]\nDisplayMode = 1\n\n[Other]\nDisplayMode = 7\n", LumaFrameworkDeploymentService.RemoveTomlValue(updated, "Luma", "OverlayKey"));
        Assert.Equal("45", LumaFrameworkDeploymentService.GetTomlValue(updated, "Luma", "OverlayKey"));
    }

    // ── installs ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Standalone_OverRhisReShade_MovesReShadeBesideLuma_AndRemovalPutsItBackWithItsOverride()
    {
        var fx = Fixture(withReShade: true);
        File.WriteAllText(Path.Combine(fx.Bin, "ReShade.ini"), "[GENERAL]\nPresetPath=x\n");
        var iniBefore = File.ReadAllText(Path.Combine(fx.Bin, "ReShade.ini"));
        fx.Service.MenuKey = () => 0x2D;
        fx.Service.PeakNits = () => 800;

        var install = await fx.Service.InstallLocalPackageAsync(fx.Game, fx.Zip(Standalone()));

        Assert.True(install.Success, install.Message);
        Assert.Equal(LumaBytes, File.ReadAllBytes(Path.Combine(fx.Bin, "dxgi.dll")));
        Assert.Equal(fx.ReShadeBytes, File.ReadAllBytes(Path.Combine(fx.Bin, "ReShade64.dll")));
        Assert.True(File.Exists(Path.Combine(fx.Bin, "Luma", "Luma_Shaders.fx")));
        var luma = fx.Records.Find(fx.Game, ManagedComponentKind.LumaFramework)!;
        var reShade = fx.Records.Find(fx.Game, ManagedComponentKind.ReShade)!;
        Assert.True(LumaFrameworkDeploymentService.IsStandalone(luma));
        Assert.Equal(Path.Combine(fx.Bin, "ReShade64.dll"), Assert.Single(reShade.Files).Path);
        Assert.Null(reShade.WineOverride); // the override passed to Luma's dxgi.dll with the name
        Assert.Equal("dxgi", luma.WineOverride!.DllName);
        var toml = File.ReadAllText(Path.Combine(fx.Bin, "Luma.toml"));
        Assert.Equal("1", LumaFrameworkDeploymentService.GetTomlValue(toml, "Luma", "DisplayMode"));
        Assert.Equal("45", LumaFrameworkDeploymentService.GetTomlValue(toml, "Luma", "OverlayKey"));
        Assert.Equal("800", LumaFrameworkDeploymentService.GetTomlValue(toml, "Luma", "ScenePeakWhite"));
        Assert.Equal(iniBefore, File.ReadAllText(Path.Combine(fx.Bin, "ReShade.ini"))); // no [Luma] keys in ReShade.ini
        Assert.True(LumaFrameworkDeploymentService.HostsReShade(fx.Records, fx.Game));

        var remove = await fx.Service.RemoveAsync(fx.Game);

        Assert.True(remove.Success, remove.Message);
        Assert.Equal(fx.ReShadeBytes, File.ReadAllBytes(Path.Combine(fx.Bin, "dxgi.dll")));
        Assert.False(File.Exists(Path.Combine(fx.Bin, "ReShade64.dll")));
        Assert.False(File.Exists(Path.Combine(fx.Bin, "Luma.toml"))); // RHI made it and Luma never changed it
        Assert.False(File.Exists(Path.Combine(fx.Bin, "Luma", "Luma_Shaders.fx")));
        reShade = fx.Records.Find(fx.Game, ManagedComponentKind.ReShade)!;
        Assert.Equal(Path.Combine(fx.Bin, "dxgi.dll"), Assert.Single(reShade.Files).Path);
        Assert.Equal("dxgi", reShade.WineOverride!.DllName);
        Assert.Null(fx.Records.Find(fx.Game, ManagedComponentKind.LumaFramework));
    }

    [Fact]
    public async Task Standalone_WithoutReShade_InstallsLumaAlone_WithItsOwnOverride_AndRemovalTakesItBack()
    {
        var fx = Fixture(withReShade: false);

        var install = await fx.Service.InstallLocalPackageAsync(fx.Game, fx.Zip(Standalone()), allowWithoutReShade: true);

        Assert.True(install.Success, install.Message);
        Assert.Equal(LumaBytes, File.ReadAllBytes(Path.Combine(fx.Bin, "dxgi.dll")));
        Assert.False(File.Exists(Path.Combine(fx.Bin, "ReShade64.dll")));
        Assert.Equal("native,builtin", WineDllOverrideService.TryReadOverride(File.ReadAllText(fx.UserReg), "dxgi", "game.exe"));
        // A Luma.toml that Luma changed since is Luma's own settings: removal leaves it.
        File.AppendAllText(Path.Combine(fx.Bin, "Luma.toml"), "Brightness = 3\n");

        var remove = await fx.Service.RemoveAsync(fx.Game);

        Assert.True(remove.Success, remove.Message);
        Assert.False(File.Exists(Path.Combine(fx.Bin, "dxgi.dll")));
        Assert.Null(WineDllOverrideService.TryReadOverride(File.ReadAllText(fx.UserReg), "dxgi", "game.exe"));
        Assert.Contains("Brightness = 3", File.ReadAllText(Path.Combine(fx.Bin, "Luma.toml")));
    }

    [Fact]
    public async Task AddonBuild_WithoutReShade_SaysItNeedsReShade_AndChangesNothing()
    {
        var fx = Fixture(withReShade: false);

        var install = await fx.Service.InstallLocalPackageAsync(fx.Game, fx.Zip(Addon()), allowWithoutReShade: true);

        Assert.False(install.Success);
        Assert.Equal(LumaFrameworkDeploymentService.NeedsReShadeMessage, install.Message);
        Assert.Equal(["game.exe"], Directory.GetFiles(fx.Bin).Select(Path.GetFileName));
    }

    // r1 C1 (upstream PrepareStandaloneLumaAsync / SentinelBackup): a dxgi.dll RHI did not place is kept as dxgi.dll.original
    // while Luma holds the name, and removal puts it back byte for byte.
    [Fact]
    public async Task ADxgiThatIsNotRhis_IsKeptAsOriginal_AndRemovalPutsItBack()
    {
        var fx = Fixture(withReShade: false);
        var foreign = Path.Combine(fx.Bin, "dxgi.dll");
        File.WriteAllText(foreign, "another mod's dxgi");

        var install = await fx.Service.InstallLocalPackageAsync(fx.Game, fx.Zip(Standalone()), allowWithoutReShade: true);

        Assert.True(install.Success, install.Message);
        Assert.Equal(LumaBytes, File.ReadAllBytes(foreign));
        Assert.Equal("another mod's dxgi", File.ReadAllText(foreign + ".original"));
        Assert.True((await fx.Service.RemoveAsync(fx.Game)).Success);
        Assert.Equal("another mod's dxgi", File.ReadAllText(foreign));
        Assert.False(File.Exists(foreign + ".original"));
    }

    // r1 S1: a dxgi.dll that appears after the checks (another tool writing at the same moment) is never replaced: the
    // install rolls back and that file keeps its bytes.
    [Fact]
    public async Task ADxgiThatAppearsAfterTheChecks_IsNeverOverwritten()
    {
        var fx = Fixture(withReShade: false);
        fx.Service.BeforeStandalonePlacementForTesting = target => File.WriteAllText(target, "written meanwhile");

        var install = await fx.Service.InstallLocalPackageAsync(fx.Game, fx.Zip(Standalone()), allowWithoutReShade: true);

        Assert.False(install.Success);
        Assert.Equal("written meanwhile", File.ReadAllText(Path.Combine(fx.Bin, "dxgi.dll")));
        Assert.Null(fx.Records.Find(fx.Game, ManagedComponentKind.LumaFramework));
    }

    // r1 C1: a backup RHI did not make is never overwritten: refused before any change.
    [Fact]
    public async Task AForeignDxgiWithABackupAlreadyThere_IsRefused_AndBothStay()
    {
        var fx = Fixture(withReShade: false);
        var foreign = Path.Combine(fx.Bin, "dxgi.dll");
        File.WriteAllText(foreign, "another mod's dxgi");
        File.WriteAllText(foreign + ".original", "an older backup");

        var install = await fx.Service.InstallLocalPackageAsync(fx.Game, fx.Zip(Standalone()), allowWithoutReShade: true);

        Assert.False(install.Success);
        Assert.Equal(LumaFrameworkDeploymentService.StandaloneBackupTakenPrefix + foreign + ".original", install.Message);
        Assert.Equal("another mod's dxgi", File.ReadAllText(foreign));
        Assert.Equal("an older backup", File.ReadAllText(foreign + ".original"));
        Assert.False(Directory.Exists(Path.Combine(fx.Bin, "Luma")));
    }

    // r1 S1: on a case-sensitive disk RHI's ReShade dxgi.dll and another mod's DXGI.dll can sit side by side. The move takes
    // RHI's file only; the other is kept as DXGI.dll.original (never overwritten) and comes back on removal.
    [Fact]
    public async Task RhisReShadeBesideAForeignCaseVariant_TheForeignFileSurvives()
    {
        var fx = Fixture(withReShade: true);
        File.WriteAllText(Path.Combine(fx.Bin, "ReShade.ini"), "[GENERAL]\n");
        var foreign = Path.Combine(fx.Bin, "DXGI.dll");
        File.WriteAllText(foreign, "another mod's DXGI");

        var install = await fx.Service.InstallLocalPackageAsync(fx.Game, fx.Zip(Standalone()));

        Assert.True(install.Success, install.Message);
        Assert.Equal(LumaBytes, File.ReadAllBytes(Path.Combine(fx.Bin, "dxgi.dll")));
        Assert.Equal(fx.ReShadeBytes, File.ReadAllBytes(Path.Combine(fx.Bin, "ReShade64.dll")));
        Assert.False(File.Exists(foreign));
        Assert.Equal("another mod's DXGI", File.ReadAllText(foreign + ".original"));

        Assert.True((await fx.Service.RemoveAsync(fx.Game)).Success);
        Assert.Equal("another mod's DXGI", File.ReadAllText(foreign));
        Assert.Equal(fx.ReShadeBytes, File.ReadAllBytes(Path.Combine(fx.Bin, "dxgi.dll")));
        Assert.False(File.Exists(foreign + ".original"));
    }

    [Fact]
    public async Task Update_MovesTheGameBetweenTheTwoKinds_AndBack()
    {
        var fx = Fixture(withReShade: true);
        File.WriteAllText(Path.Combine(fx.Bin, "ReShade.ini"), "[GENERAL]\nPresetPath=x\n");
        Assert.True((await fx.Service.InstallLocalPackageAsync(fx.Game, fx.Zip(Addon()))).Success);
        Assert.True(File.Exists(Path.Combine(fx.Bin, "Luma-Game.addon64")));
        Assert.Contains("[Luma]", File.ReadAllText(Path.Combine(fx.Bin, "ReShade.ini")));

        var toStandalone = await fx.Service.InstallLocalPackageAsync(fx.Game, fx.Zip(Standalone()));

        Assert.True(toStandalone.Success, toStandalone.Message);
        Assert.False(File.Exists(Path.Combine(fx.Bin, "Luma-Game.addon64")));
        Assert.Equal(LumaBytes, File.ReadAllBytes(Path.Combine(fx.Bin, "dxgi.dll")));
        Assert.Equal(fx.ReShadeBytes, File.ReadAllBytes(Path.Combine(fx.Bin, "ReShade64.dll")));
        Assert.DoesNotContain("EnableHDR", File.ReadAllText(Path.Combine(fx.Bin, "ReShade.ini"))); // the add-on kind's keys went back

        var back = await fx.Service.InstallLocalPackageAsync(fx.Game, fx.Zip(Addon()));

        Assert.True(back.Success, back.Message);
        Assert.Equal(fx.ReShadeBytes, File.ReadAllBytes(Path.Combine(fx.Bin, "dxgi.dll")));
        Assert.False(File.Exists(Path.Combine(fx.Bin, "ReShade64.dll")));
        Assert.True(File.Exists(Path.Combine(fx.Bin, "Luma-Game.addon64")));
        var reShade = fx.Records.Find(fx.Game, ManagedComponentKind.ReShade)!;
        Assert.Equal(Path.Combine(fx.Bin, "dxgi.dll"), Assert.Single(reShade.Files).Path);
        Assert.Equal("dxgi", reShade.WineOverride!.DllName);
        Assert.False(LumaFrameworkDeploymentService.IsStandalone(fx.Records.Find(fx.Game, ManagedComponentKind.LumaFramework)));
    }

    [Fact]
    public async Task ReShadeUnderAnotherName_IsRefusedWithTheReason()
    {
        var fx = Fixture(withReShade: true, reShadeName: "d3d11.dll");
        File.WriteAllText(Path.Combine(fx.Bin, "ReShade.ini"), "[GENERAL]\n");

        var install = await fx.Service.InstallLocalPackageAsync(fx.Game, fx.Zip(Standalone()));

        Assert.False(install.Success);
        Assert.Equal(LumaFrameworkDeploymentService.StandaloneReShadeNamePrefix + "d3d11.dll", install.Message);
        Assert.True(File.Exists(Path.Combine(fx.Bin, "d3d11.dll")));
        Assert.False(File.Exists(Path.Combine(fx.Bin, "dxgi.dll")));
    }

    // Peak brightness (upstream 2.9.6.4): the add-on kind gets ScenePeakWhite in ReShade.ini [Luma], owned (removal puts the
    // earlier value back); Write peak brightness to all games reaches standalone Luma through Luma.toml.
    [Fact]
    public async Task PeakBrightness_IntoTheAddonKindsReShadeIni_AndIntoLumaToml()
    {
        var fx = Fixture(withReShade: true);
        var ini = Path.Combine(fx.Bin, "ReShade.ini");
        File.WriteAllText(ini, "[GENERAL]\nPresetPath=x\n[Luma]\nScenePeakWhite=400\n");
        fx.Service.PeakNits = () => 1000;

        Assert.True((await fx.Service.InstallLocalPackageAsync(fx.Game, fx.Zip(Addon()))).Success);
        Assert.Contains("ScenePeakWhite=1000", File.ReadAllText(ini));
        Assert.True((await fx.Service.SetPeakNitsAsync(fx.Game, 1200)).Success);
        Assert.Contains("ScenePeakWhite=1200", File.ReadAllText(ini));
        Assert.True((await fx.Service.RemoveAsync(fx.Game)).Success);
        Assert.Contains("ScenePeakWhite=400", File.ReadAllText(ini));

        Assert.True((await fx.Service.InstallLocalPackageAsync(fx.Game, fx.Zip(Standalone()))).Success);
        var batch = await fx.Service.PeakNitsToAllAsync([fx.Game], 900);
        Assert.Equal(1, batch.Updated);
        Assert.Equal("900", LumaFrameworkDeploymentService.GetTomlValue(File.ReadAllText(Path.Combine(fx.Bin, "Luma.toml")), "Luma", "ScenePeakWhite"));
        // A running game is skipped (Luma saves its settings on exit), for the peak brightness and the menu key alike.
        fx.Running.Running = true;
        Assert.Equal(0, (await fx.Service.PeakNitsToAllAsync([fx.Game], 950)).Updated);
        Assert.Equal(0, (await fx.Service.MenuKeyToAllAsync([fx.Game], 0x24)).Updated);
        var toml = File.ReadAllText(Path.Combine(fx.Bin, "Luma.toml"));
        Assert.Equal("900", LumaFrameworkDeploymentService.GetTomlValue(toml, "Luma", "ScenePeakWhite"));
        Assert.Null(LumaFrameworkDeploymentService.GetTomlValue(toml, "Luma", "OverlayKey"));
        fx.Running.Running = false;
        Assert.Equal(1, (await fx.Service.MenuKeyToAllAsync([fx.Game], 0x24)).Updated);
        Assert.Equal("36", LumaFrameworkDeploymentService.GetTomlValue(File.ReadAllText(Path.Combine(fx.Bin, "Luma.toml")), "Luma", "OverlayKey"));
    }

    // r1 C9: Write key to all Luma games writes Luma.toml through a journaled operation: a Luma.toml it creates is on Luma's
    // record (so removal takes it while unchanged), and a crash leaves nothing half-done.
    [Fact]
    public async Task MenuKeyToAll_ALumaTomlItCreates_IsOnTheRecord_AndRemovalTakesIt()
    {
        var fx = Fixture(withReShade: false);
        Assert.True((await fx.Service.InstallLocalPackageAsync(fx.Game, fx.Zip(Standalone()), allowWithoutReShade: true)).Success);
        var toml = Path.Combine(fx.Bin, "Luma.toml");
        File.Delete(toml); // Luma moved its settings away (or the user deleted them)
        var record = fx.Records.Find(fx.Game, ManagedComponentKind.LumaFramework)!;
        record.Files.RemoveAll(file => file.Path == toml);
        fx.Records.Upsert(record);

        Assert.Equal(1, (await fx.Service.MenuKeyToAllAsync([fx.Game], 0x24)).Updated);

        Assert.Equal("36", LumaFrameworkDeploymentService.GetTomlValue(File.ReadAllText(toml), "Luma", "OverlayKey"));
        var file = Assert.Single(fx.Records.Find(fx.Game, ManagedComponentKind.LumaFramework)!.Files, f => f.Path == toml);
        Assert.True(file.AllowUserChanges);
        Assert.True((await fx.Service.RemoveAsync(fx.Game)).Success);
        Assert.False(File.Exists(toml));
    }

    [Fact]
    public async Task ReShadeInstallsBesideStandaloneLuma_AndItsNameCannotBeChanged()
    {
        var fx = Fixture(withReShade: false);
        Assert.True((await fx.Service.InstallLocalPackageAsync(fx.Game, fx.Zip(Standalone()), allowWithoutReShade: true)).Success);
        var reShade = new ReShadeDeploymentService(new HttpClient(), new RHI.Core.Services.TransactionalFileDeploymentService(), fx.Records,
            new WineDllOverrideService(), new ReShadeArchiveExtractor(), Path.Combine(fx.Root, "reshade-cache"));

        Assert.Equal("ReShade64.dll", reShade.ResolveProxyName(fx.Game)!.Name);
        Assert.Equal("ReShade32.dll", LumaFrameworkDeploymentService.ReShadeHostName(new DetectedGame { ExecutablePath = fx.Exe32 }));
    }

    // ── fixture ────────────────────────────────────────────────────────────────────────────────────────────────

    private static readonly byte[] LumaBytes = Pe(64 * 1024, "Luma Framework standalone");

    private static (string Name, byte[] Bytes)[] Standalone() =>
    [
        ("dxgi.dll", LumaBytes),
        ("Luma/Luma_Shaders.fx", Encoding.UTF8.GetBytes("// luma shader\n" + new string('x', 4096))),
        ("ReShade64.dll", Encoding.UTF8.GetBytes("a bundled ReShade is never placed")),
        ("ReShade.ini", Encoding.UTF8.GetBytes("never placed")),
    ];

    private static (string Name, byte[] Bytes)[] Addon() =>
    [
        ("Luma-Game.addon64", Pe(96 * 1024, "Luma add-on")),
        ("dxgi.dll", Pe(8192, "ReShade crosire reshade.me")),
    ];

    private sealed class Probe : IGameRunningProbe
    {
        public bool Running { get; set; }
        public bool IsRunning(DetectedGame game) => Running;
    }

    private sealed record Fx(LumaFrameworkDeploymentService Service, LinuxDeploymentRecordStore Records, DetectedGame Game, string Bin, string UserReg,
        byte[] ReShadeBytes, string Root, Probe Running, string Exe32)
    {
        public string Zip((string Name, byte[] Bytes)[] entries)
        {
            var path = Path.Combine(Root, $"Luma-Test-{Guid.NewGuid():N}.zip");
            using var file = File.Create(path);
            using var zip = new ZipArchive(file, ZipArchiveMode.Create);
            foreach (var (name, bytes) in entries)
            {
                using var stream = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
                stream.Write(bytes);
            }
            return path;
        }
    }

    private Fx Fixture(bool withReShade, string reShadeName = "dxgi.dll")
    {
        var root = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        var bin = Path.Combine(root, "game");
        Directory.CreateDirectory(bin);
        var exe = Path.Combine(bin, "game.exe");
        File.WriteAllBytes(exe, Pe(4096, "game", 0x8664));
        var exe32 = Path.Combine(root, "game32.exe");
        File.WriteAllBytes(exe32, Pe(4096, "game", 0x14c));
        var prefix = Path.Combine(root, "pfx");
        Directory.CreateDirectory(prefix);
        var userReg = Path.Combine(prefix, "user.reg");
        File.WriteAllText(userReg, "WINE REGISTRY Version 2\n");
        File.WriteAllText(Path.Combine(prefix, "system.reg"), "WINE REGISTRY Version 2\n");
        var game = new DetectedGame
        {
            Name = "Luma Standalone Test", InstallPath = bin, BinaryDirectory = bin, ExecutablePath = exe, PrefixPath = prefix,
            Source = "Steam", Runner = "Proton", GraphicsApi = GraphicsApi.DirectX11
        };
        var records = new LinuxDeploymentRecordStore(Path.Combine(root, "records.json"));
        var reShadeBytes = Pe(8192, "ReShade crosire reshade.me");
        if (withReShade)
        {
            var dll = Path.Combine(bin, reShadeName);
            File.WriteAllBytes(dll, reShadeBytes);
            records.Upsert(new LinuxDeploymentRecord
            {
                GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.ReShade,
                BinaryDirectory = bin, Version = "6.7.3",
                Files = [new LinuxDeployedFile { Path = dll, Sha256 = FileHash.Sha256Hex(dll) }],
                WineOverride = new WineOverrideRecord { DllName = Path.GetFileNameWithoutExtension(reShadeName), ChangedByRhi = true, WrittenValue = "native,builtin" }
            });
        }
        var running = new Probe();
        var service = new LumaFrameworkDeploymentService(new HttpClient(new NoNetwork()), records, Path.Combine(root, "cache"))
        {
            Overrides = new WineDllOverrideService(),
            Running = running,
        };
        return new Fx(service, records, game, bin, userReg, reShadeBytes, root, running, exe32);
    }

    private static byte[] Pe(int size, string text, ushort machine = 0x8664)
    {
        var bytes = new byte[Math.Max(size, 1024)];
        bytes[0] = (byte)'M'; bytes[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(bytes, 0x3C);
        bytes[0x80] = (byte)'P'; bytes[0x81] = (byte)'E';
        BitConverter.GetBytes(machine).CopyTo(bytes, 0x84);
        Encoding.ASCII.GetBytes(text).CopyTo(bytes, 512);
        return bytes;
    }

    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new InvalidOperationException("A local Luma package never uses the network: " + request.RequestUri);
    }
}
