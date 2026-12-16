using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #357 (upstream 2.9.5 <c>77fba310</c>): boostedwarr's Batman: Arkham City RenoDX mod is a zip (the 32-bit add-on, a 64-bit
/// DLAA / FSR helper and its PhysX shader cache). RHI installs all of it beside the add-on, adds the newest DLSS and AMD's
/// FSR files the helper needs, sets BmLauncher's options in the game's config in the Wine prefix (DirectX 11, MSAA and
/// FXAA off, Depth of Field on; UTF-16 kept) and asks first with upstream's pop-up. Removal takes every file RHI placed; the
/// launcher options stay, as upstream.
/// </summary>
public sealed class BatmanArkhamCityTests : IDisposable
{
    private const string ZipUrl = "https://github.com/ldavid1994/renodx/releases/download/batmanac-snapshot/renodx-batmanac.zip";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rhi-batman-ac-" + Guid.NewGuid().ToString("N"));

    public BatmanArkhamCityTests() => Directory.CreateDirectory(_root);

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    // ── the pure parts ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void SetInSection_ChangesOnlyTheKeysOfSystemSettings_AndKeepsTheRest()
    {
        const string ini = "[Engine.Engine]\r\nAllowD3D11=False\r\n\r\n[SystemSettings]\r\nAllowD3D11=False\r\nmultisamplemode=4xMSAA\r\nBloom=True\r\n[TextureStreaming]\r\nPoolSize=4096\r\n";

        var updated = BatmanArkhamCitySetup.SetInSection(ini, "SystemSettings", BatmanArkhamCitySetup.ValuesFor(maxMultisamples: true));

        Assert.Equal("[Engine.Engine]\r\nAllowD3D11=False\r\n\r\n[SystemSettings]\r\nAllowD3D10=False\r\nPostProcessAAType=0\r\nDepthOfField=True\r\nMaxMultisamples=1\r\n" +
                     "AllowD3D11=True\r\nMultisampleMode=1xMSAA\r\nBloom=True\r\n[TextureStreaming]\r\nPoolSize=4096\r\n", updated);
        Assert.Equal(updated, BatmanArkhamCitySetup.SetInSection(updated, "SystemSettings", BatmanArkhamCitySetup.ValuesFor(maxMultisamples: true)));
        Assert.EndsWith("[SystemSettings]\nAllowD3D10=False\nAllowD3D11=True\nMultisampleMode=1xMSAA\nPostProcessAAType=0\nDepthOfField=True\n",
            BatmanArkhamCitySetup.SetInSection("[Other]\nx=1\n", "SystemSettings", BatmanArkhamCitySetup.LauncherSettings));
    }

    [Theory]
    [InlineData("Batman: Arkham City - Game of the Year Edition", true)]
    [InlineData("Batman™: Arkham City GOTY", true)]
    [InlineData("Batman: Arkham Knight", false)]
    [InlineData("Batman: Arkham Asylum GOTY Edition", false)]
    public void ArkhamCity_IsTheGameByAnyOfItsNames(string name, bool expected)
        => Assert.Equal(expected, BatmanArkhamCitySetup.IsArkhamCity(new DetectedGame { Name = name }));

    [Fact]
    public void Package_RefusesUnsafePaths()
    {
        Assert.Null(RenoDxZipPackage.SafeRelative("../evil.dll"));
        Assert.Null(RenoDxZipPackage.SafeRelative("/etc/evil.dll"));
        Assert.Null(RenoDxZipPackage.SafeRelative("C:/evil.dll"));
        Assert.Equal("a.dll", RenoDxZipPackage.SafeRelative("a.dll"));
        Assert.Equal("renodx-batmanac.addon32", RenoDxZipPackage.AddonNameFor("renodx-batmanac.zip"));
        Assert.Equal("renodx-other.addon64", RenoDxZipPackage.AddonNameFor("renodx-other.zip?x=1"));
    }

    [Fact]
    public void AmdFiles_AreUpstreamsPins_AndTheirPolicyAllowsOnlyThosePaths()
    {
        Assert.Equal(["amd_fidelityfx_loader_dx12.dll", "amd_fidelityfx_upscaler_dx12.dll", "amd_fidelityfx_license.md"],
            BatmanArkhamCitySetup.AmdFiles.Select(file => file.Name));
        foreach (var file in BatmanArkhamCitySetup.AmdFiles)
            Assert.True(DownloadSources.AmdFidelityFx.IsTrusted(file.Url), file.Url);
        Assert.False(DownloadSources.AmdFidelityFx.IsTrusted("https://raw.githubusercontent.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/main/Kits/FidelityFX/signedbin/amd_fidelityfx_loader_dx12.dll"));
        Assert.False(DownloadSources.AmdFidelityFx.IsTrusted("https://raw.githubusercontent.com/someone/else/v2.4.0/Kits/FidelityFX/signedbin/amd_fidelityfx_loader_dx12.dll"));
    }

    // ── the install ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Install_PlacesThePackage_DlssAndFsr_SetsTheLauncherOptions_AndRemovalTakesTheFilesButKeepsTheOptions()
    {
        var fx = Fixture();
        var userEngine = fx.ConfigFile("UserEngine.ini", "[SystemSettings]\r\nAllowD3D11=False\r\nMultisampleMode=4xMSAA\r\n[Other]\r\nAllowD3D11=False\r\n");
        var bmEngine = fx.ConfigFile("BmEngine.ini", "[SystemSettings]\r\nDepthOfField=False\r\nPostProcessAAType=2\r\n");
        var userBefore = File.ReadAllBytes(userEngine);
        var bmBefore = File.ReadAllBytes(bmEngine);

        var install = await fx.Service.InstallAsync(fx.Game, fx.Files);

        Assert.True(install.Success, install.Message);
        string[] placed = ["renodx-batmanac.addon32", BatmanArkhamCitySetup.HelperExe, "renodx-batmanac-physx-host64.cache",
            BatmanArkhamCitySetup.DlssName, "amd_fidelityfx_loader_dx12.dll", "amd_fidelityfx_upscaler_dx12.dll", "amd_fidelityfx_license.md"];
        foreach (var name in placed) Assert.True(File.Exists(Path.Combine(fx.Bin, name)), name);
        Assert.Equal(fx.DlssBytes, File.ReadAllBytes(Path.Combine(fx.Bin, BatmanArkhamCitySetup.DlssName)));
        var record = fx.Store.Find(fx.Game, ManagedComponentKind.RenoDX)!;
        Assert.Equal(placed, record.Files.Select(file => Path.GetFileName(file.Path)));
        Assert.Equal("1", record.Metadata[BatmanArkhamCitySetup.MetadataKey]);
        Assert.Equal("renodx-batmanac.zip", record.Metadata[RenoDxDeploymentService.PackageMetadataKey]);
        Assert.Equal(ZipUrl, record.SourceUrl);
        // r1 C7: each AMD file is a download of RenoDX's record (Download.<part>.Sha256, published-digest: the pin).
        foreach (var (part, name) in BatmanArkhamCitySetup.AmdParts)
            Assert.Equal(FileHash.Sha256Hex(Path.Combine(fx.Bin, name)), record.Metadata["Download." + part + ".Sha256"], StringComparer.OrdinalIgnoreCase);

        // UTF-16 LE with its BOM, as UE3 writes it; only [SystemSettings] changed.
        var (userText, userEncoding) = BatmanArkhamCitySetup.Decode(File.ReadAllBytes(userEngine));
        Assert.Equal(Encoding.Unicode.WebName, userEncoding.WebName);
        Assert.Equal([0xFF, 0xFE], File.ReadAllBytes(userEngine)[..2]);
        Assert.Contains("[SystemSettings]\r\nAllowD3D10=False\r\nPostProcessAAType=0\r\nDepthOfField=True\r\nAllowD3D11=True\r\nMultisampleMode=1xMSAA\r\n", userText);
        Assert.EndsWith("[Other]\r\nAllowD3D11=False\r\n", userText);
        Assert.Contains("MaxMultisamples=1", BatmanArkhamCitySetup.Decode(File.ReadAllBytes(bmEngine)).Text);
        Assert.Contains(BatmanArkhamCitySetup.ConfigSetMessage, install.Message);
        var remove = await fx.Service.RemoveAsync(fx.Game);

        Assert.True(remove.Success, remove.Message);
        foreach (var name in placed) Assert.False(File.Exists(Path.Combine(fx.Bin, name)), name);
        // r1 C5: the launcher files are put back byte for byte (upstream keeps a .rhi-backup of each).
        Assert.Equal(userBefore, File.ReadAllBytes(userEngine));
        Assert.Equal(bmBefore, File.ReadAllBytes(bmEngine));
        Assert.Null(fx.Store.Find(fx.Game, ManagedComponentKind.RenoDX));
    }

    [Fact]
    public async Task UsersOwnDlss_IsKept_AndADlssTheUserSwappedLaterIsLeftByRemoval()
    {
        var fx = Fixture();
        var own = Path.Combine(fx.Bin, BatmanArkhamCitySetup.DlssName);
        File.WriteAllBytes(own, Pe(4096, x64: true, seed: 9));
        var before = File.ReadAllBytes(own);

        var install = await fx.Service.InstallAsync(fx.Game, fx.Files);

        Assert.True(install.Success, install.Message);
        Assert.Equal(before, File.ReadAllBytes(own));
        Assert.Contains(BatmanArkhamCitySetup.KeptUserFilePrefix + own, install.Message);
        Assert.DoesNotContain(fx.Store.Find(fx.Game, ManagedComponentKind.RenoDX)!.Files, file => file.Path == own);
        Assert.Contains(BatmanArkhamCitySetup.ConfigNotFoundMessage, install.Message); // the game never started: no config yet
        Assert.True((await fx.Service.RemoveAsync(fx.Game)).Success);
        Assert.Equal(before, File.ReadAllBytes(own));

        // RHI's DLSS, swapped by the user afterwards (the DLSS panel), is theirs: removal leaves it and still succeeds.
        File.Delete(own);
        Assert.True((await fx.Service.InstallAsync(fx.Game, fx.Files)).Success);
        var swapped = Pe(4096, x64: true, seed: 3);
        File.WriteAllBytes(own, swapped);
        var removal = await fx.Service.RemoveAsync(fx.Game);
        Assert.True(removal.Success, removal.Message);
        Assert.Equal(swapped, File.ReadAllBytes(own));
        Assert.False(File.Exists(Path.Combine(fx.Bin, BatmanArkhamCitySetup.HelperExe)));
    }

    [Fact]
    public async Task AFileThatIsNotRhisWhereThePackageGoes_RefusesBeforeAnyChange()
    {
        var fx = Fixture();
        var foreign = Path.Combine(fx.Bin, BatmanArkhamCitySetup.HelperExe);
        File.WriteAllText(foreign, "someone else's helper");
        var userEngine = fx.ConfigFile("UserEngine.ini", "[SystemSettings]\r\nAllowD3D11=False\r\n");
        var configBefore = File.ReadAllBytes(userEngine);

        var install = await fx.Service.InstallAsync(fx.Game, fx.Files);

        Assert.False(install.Success);
        Assert.Equal(RenoDxDeploymentService.PackageFileTakenPrefix + foreign, install.Message);
        Assert.Equal("someone else's helper", File.ReadAllText(foreign));
        Assert.False(File.Exists(Path.Combine(fx.Bin, "renodx-batmanac.addon32")));
        Assert.False(File.Exists(Path.Combine(fx.Bin, BatmanArkhamCitySetup.DlssName)));
        Assert.Equal(configBefore, File.ReadAllBytes(userEngine));
        Assert.Null(fx.Store.Find(fx.Game, ManagedComponentKind.RenoDX));
    }

    [Fact]
    public async Task APackageWithoutTheAddonItNames_IsRefused_AndNothingIsPlaced()
    {
        var fx = Fixture(zip: Zip(("renodx-other.addon32", Pe(120 * 1024, x64: false, seed: 1))));

        var install = await fx.Service.InstallAsync(fx.Game, fx.Files);

        Assert.False(install.Success);
        Assert.Equal(RenoDxZipPackage.NoAddonPrefix + "renodx-batmanac.zip", install.Message);
        Assert.Equal(["BatmanAC.exe", "ReShade32.dll"], Directory.EnumerateFiles(fx.Bin).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task FsrFilesUnavailable_TheModStillInstalls_AndSaysFsrIsNotAvailable()
    {
        var fx = Fixture(amdUp: false);

        var install = await fx.Service.InstallAsync(fx.Game, fx.Files);

        Assert.True(install.Success, install.Message);
        Assert.Contains(BatmanArkhamCitySetup.AmdFailedMessage, install.Message); // r1 C8: a fixed sentence; the reason is in rhi.log
        Assert.DoesNotContain("503", install.Message);
        Assert.True(File.Exists(Path.Combine(fx.Bin, BatmanArkhamCitySetup.DlssName)));
        Assert.False(File.Exists(Path.Combine(fx.Bin, "amd_fidelityfx_loader_dx12.dll")));
    }

    // r1 S5: a cached package is current like a cached add-on (same link, stamp and validators): a reinstall downloads nothing.
    [Fact]
    public async Task AReinstall_ReusesTheCachedZip_WithoutDownloadingItAgain()
    {
        var fx = Fixture();
        Assert.True((await fx.Service.InstallAsync(fx.Game, fx.Files)).Success);
        Assert.Equal(1, zipGets);

        var again = await fx.Service.InstallAsync(fx.Game, fx.Files);

        Assert.True(again.Success, again.Message);
        Assert.Equal(1, zipGets);
    }

    // r1 C5: a launcher file the user changed after the install is theirs: removal leaves it and says so.
    [Fact]
    public async Task ALauncherFileTheUserChangedSince_IsLeftByRemoval()
    {
        var fx = Fixture();
        var userEngine = fx.ConfigFile("UserEngine.ini", "[SystemSettings]\r\nAllowD3D11=False\r\n");
        Assert.True((await fx.Service.InstallAsync(fx.Game, fx.Files)).Success);
        var mine = fx.ConfigFile("UserEngine.ini", "[SystemSettings]\r\nAllowD3D11=True\r\nBloom=False\r\n");
        var changed = File.ReadAllBytes(mine);

        var remove = await fx.Service.RemoveAsync(fx.Game);

        Assert.True(remove.Success, remove.Message);
        Assert.Equal(changed, File.ReadAllBytes(userEngine));
        Assert.Contains(BatmanArkhamCitySetup.LauncherChangedSincePrefix + userEngine, remove.Message);
    }

    // Sol r2 C5: a reinstall after the user edited a launcher file keeps that edit theirs: removal leaves the file instead of
    // putting back the bytes from before RHI's first install (and with them losing the edit).
    [Fact]
    public async Task ALauncherFileTheUserEditedBeforeAReinstall_IsLeftByRemoval_SoTheirBloomStays()
    {
        var fx = Fixture();
        var userEngine = fx.ConfigFile("UserEngine.ini", "[SystemSettings]\r\nAllowD3D11=False\r\nBloom=True\r\n");
        Assert.True((await fx.Service.InstallAsync(fx.Game, fx.Files)).Success);
        var installed = File.ReadAllText(userEngine, Encoding.Unicode);
        fx.ConfigFile("UserEngine.ini", installed.Replace("Bloom=True", "Bloom=False", StringComparison.Ordinal)
            .Replace("MultisampleMode=1xMSAA", "MultisampleMode=4xMSAA", StringComparison.Ordinal));

        var reinstall = await fx.Service.InstallAsync(fx.Game, fx.Files);
        var remove = await fx.Service.RemoveAsync(fx.Game);

        Assert.True(reinstall.Success, reinstall.Message);
        Assert.True(remove.Success, remove.Message);
        var left = File.ReadAllText(userEngine, Encoding.Unicode);
        Assert.Contains("Bloom=False", left, StringComparison.Ordinal);
        Assert.Contains(BatmanArkhamCitySetup.LauncherChangedSincePrefix + userEngine, remove.Message);
    }

    // r1 S6: a file not in an encoding RHI reads strictly (here Windows-1252 with a non-ASCII value) is left byte for byte.
    [Fact]
    public async Task ALauncherFileInAnUnknownEncoding_IsLeftByteForByte_WithANote()
    {
        var fx = Fixture();
        Directory.CreateDirectory(fx.ConfigDir);
        var path = Path.Combine(fx.ConfigDir, "UserEngine.ini");
        byte[] cp1252 = [.. Encoding.ASCII.GetBytes("[SystemSettings]\r\nAllowD3D11=False\r\nPlayerName=Jos"), 0xE9, .. Encoding.ASCII.GetBytes("\r\n")];
        File.WriteAllBytes(path, cp1252);

        var install = await fx.Service.InstallAsync(fx.Game, fx.Files);

        Assert.True(install.Success, install.Message);
        Assert.Equal(cp1252, File.ReadAllBytes(path));
        Assert.Contains(BatmanArkhamCitySetup.ConfigEncodingPrefix + path, install.Message);
        Assert.Null(BatmanArkhamCitySetup.DecodeStrict(cp1252));
    }

    // r1 S3: the launcher bytes are declared before they are written, so a crash right after the write is undone at the next
    // start (the original comes back) instead of the edit being taken for the user's.
    [Fact]
    public async Task ACrashRightAfterTheLauncherWrite_RecoveryPutsTheOriginalBack()
    {
        var parts = RenoDxJournalTests.JournalParts.Create(Path.Combine(_root, "journal-state"));
        var fx = Fixture(records: parts.Records, journal: parts.Journal);
        var userEngine = fx.ConfigFile("UserEngine.ini", "[SystemSettings]\r\nAllowD3D11=False\r\n");
        var before = File.ReadAllBytes(userEngine);
        using var death = new SimulatedDeath(parts.Journal);
        fx.Service.AfterLauncherWriteForTesting = _ => throw death.Die();

        var (died, _) = await death.RunUntilDeathAsync(() => fx.Service.InstallAsync(fx.Game, fx.Files));

        Assert.True(died);
        Assert.NotEqual(before, File.ReadAllBytes(userEngine)); // RHI's edit is on disk
        var report = await SimulatedDeath.RecoverAsync(parts.JournalDir, parts.LedgerPath);
        Assert.Equal(JournalRecoveryOutcome.RolledBack, Assert.Single(report!.Entries).Outcome);
        Assert.Equal(before, File.ReadAllBytes(userEngine));
    }

    // Upstream's pop-up before the install; Cancel installs nothing.
    [Fact]
    public async Task Row_AsksWithUpstreamsPopUpFirst_AndCancelInstallsNothing()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var game = fx.Game("Batman: Arkham City - Game of the Year Edition");
        string? title = null, message = null;
        fx.Vm.ConfirmAsync = (t, m, _) => { title = t; message = m; return Task.FromResult(false); };

        var (accepted, _) = await fx.Vm.ConfirmComponentInstallAsync(game, ManagedComponentKind.RenoDX, "RenoDX", [], OptiScalerVariant.Stable);

        Assert.False(accepted);
        Assert.Equal("Batman: Arkham City — RenoDX Mod", title);
        Assert.Contains("renodx-batmanac-dlaa-host64.exe", message);
        Assert.Contains("DirectX 11, MSAA off, FXAA off, Depth of Field on", message);
        Assert.Contains("puts the launcher options back as they were", message);
        var other = fx.Game("Batman: Arkham Knight");
        title = null;
        Assert.True((await fx.Vm.ConfirmComponentInstallAsync(other, ManagedComponentKind.RenoDX, "RenoDX", [], OptiScalerVariant.Stable)).Accepted);
        Assert.Null(title);
    }

    // ── fixture ────────────────────────────────────────────────────────────────────────────────────────────────

    private sealed record Fx(RenoDxDeploymentService Service, LinuxDeploymentRecordStore Store, DetectedGame Game, string Bin, string[] Files,
        string ConfigDir, byte[] DlssBytes)
    {
        public string ConfigFile(string name, string text)
        {
            Directory.CreateDirectory(ConfigDir);
            var path = Path.Combine(ConfigDir, name);
            File.WriteAllBytes(path, [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text)]);
            return path;
        }
    }

    private int zipGets;

    private Fx Fixture(byte[]? zip = null, bool amdUp = true, LinuxDeploymentRecordStore? records = null, DeploymentJournal? journal = null)
    {
        var root = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        var bin = Path.Combine(root, "game", "Binaries", "Win32");
        Directory.CreateDirectory(bin);
        var exe = Path.Combine(bin, "BatmanAC.exe");
        PeArchitectureDetectorTests.WritePe(exe, 0x14c);
        File.WriteAllText(Path.Combine(bin, "ReShade32.dll"), "MZ ReShade crosire");
        var prefix = Path.Combine(root, "pfx");
        Directory.CreateDirectory(Path.Combine(prefix, "drive_c", "users", "steamuser", "Documents"));
        var game = new DetectedGame
        {
            Name = "Batman: Arkham City GOTY", InstallPath = Path.Combine(root, "game"), BinaryDirectory = bin, ExecutablePath = exe,
            PrefixPath = prefix, Runner = "Proton", SteamAppId = 200260
        };
        var amd = BatmanArkhamCitySetup.AmdFiles.Select((file, i) =>
        {
            var bytes = file.IsDll ? Pe(8192, x64: true, seed: 20 + i) : Encoding.UTF8.GetBytes("MIT licence " + i);
            return (File: file with { Size = bytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() }, Bytes: bytes);
        }).ToArray();
        var package = zip ?? Zip(("renodx-batmanac.addon32", Pe(120 * 1024, x64: false, seed: 1)),
            (BatmanArkhamCitySetup.HelperExe, Pe(64 * 1024, x64: true, seed: 2)),
            ("renodx-batmanac-physx-host64.cache", Encoding.UTF8.GetBytes("kernel shapes")),
            ("README.md", Encoding.UTF8.GetBytes("docs are left out")));
        var db = $$"""[{ "name": "Batman: Arkham City GOTY", "status": "Done", "author": "boostedwarr", "snapshotUrl": "{{ZipUrl}}" }]""";
        var http = new HttpClient(new Handler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url == RenoDxCatalogService.StructuredDbUrl) return Ok(Encoding.UTF8.GetBytes(db));
            if (url == ZipUrl)
            {
                if (request.Method == HttpMethod.Get) Interlocked.Increment(ref zipGets);
                return Ok(package, lastModified: true);
            }
            if (amd.FirstOrDefault(item => item.File.Url == url) is { File: not null } hit)
                return amdUp ? Ok(hit.Bytes) : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        var dlss = Path.Combine(root, "dlss", "nvngx_dlss.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(dlss)!);
        var dlssBytes = Pe(16 * 1024, x64: true, seed: 7);
        File.WriteAllBytes(dlss, dlssBytes);
        var store = records ?? new LinuxDeploymentRecordStore(Path.Combine(root, "records.json"));
        var service = new RenoDxDeploymentService(http, store, new RenoDxCatalogService(http), Path.Combine(root, "cache"), journal: journal)
        {
            NewestDlss = _ => Task.FromResult<(string Path, string Version)?>((dlss, "310.5.0")),
            AmdFiles = amd.Select(item => item.File).ToArray(),
            AmdCacheRoot = Path.Combine(root, "amd-cache"),
        };
        var configDir = Path.Combine(prefix, "drive_c", "users", "steamuser", "Documents", "WB Games", "Batman Arkham City GOTY", "BmGame", "Config");
        return new Fx(service, store, game, bin, [exe, Path.Combine(bin, "ReShade32.dll")], configDir, dlssBytes);
    }

    private static byte[] Zip(params (string Name, byte[] Bytes)[] entries)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, bytes) in entries)
            {
                using var stream = archive.CreateEntry(name).Open();
                stream.Write(bytes);
            }
        return memory.ToArray();
    }

    private static byte[] Pe(int size, bool x64, int seed)
    {
        var path = Path.Combine(Path.GetTempPath(), "rhi-batman-pe-" + Guid.NewGuid().ToString("N"));
        try
        {
            PeArchitectureDetectorTests.WritePe(path, x64 ? (ushort)0x8664 : (ushort)0x14c, size);
            var bytes = File.ReadAllBytes(path);
            bytes[^1] = (byte)seed;
            return bytes;
        }
        finally { File.Delete(path); }
    }

    private static HttpResponseMessage Ok(byte[] bytes, bool lastModified = false)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        if (lastModified) response.Content.Headers.LastModified = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"" + Convert.ToHexString(SHA256.HashData(bytes))[..16] + "\"");
        return response;
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }
}
