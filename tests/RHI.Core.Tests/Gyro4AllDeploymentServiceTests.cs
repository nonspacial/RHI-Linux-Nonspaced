using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #365 (upstream 2.9.6.6 Gyro4AllService): Gyro4All installs beside the game's exe as winmm.dll / version.dll /
/// gyro4all.asi from the release checked against its SHA256SUMS.txt, keeps its settings on update, takes over a copy
/// installed by hand (Manage with RHI), and renames the game's old Visual C++ runtime files (put back on removal).
/// </summary>
public sealed class Gyro4AllDeploymentServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rhi-gyro-" + Guid.NewGuid().ToString("N"));

    public Gyro4AllDeploymentServiceTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    internal static byte[] Dll(string version, string product = "Gyro4All")
        => PeVersionReaderTests.BuildVersionedPe(version, version, 8192, extraStrings: [("ProductName", product)]);

    internal sealed class Server : HttpMessageHandler
    {
        public string Version = "1.2.0";
        public bool BadSum;
        public int Requests;
        /// <summary>Sol r1 S7: the zip's GitHub digest in the release list (null: none; "match": the zip's own).</summary>
        public string? Digest;

        public byte[] Zip()
        {
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                void Add(string name, byte[] bytes) { using var s = zip.CreateEntry(name).Open(); s.Write(bytes); }
                Add("winmm.dll", Dll(Version + ".0"));
                Add("Gyro4All/gyrolib.dll", Encoding.ASCII.GetBytes("gyrolib " + Version));
                Add("Gyro4All/Gyro4All.ini", Encoding.ASCII.GetBytes("[Gyro]\nSensitivity=1.0\n")); // settings: never over the player's
                Add("README.md", Encoding.ASCII.GetBytes("not placed"));
            }
            return buffer.ToArray();
        }

        private string DigestJson(byte[] zip) => Digest switch
        {
            null => "",
            "match" => $$""","digest":"sha256:{{Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant()}}" """.TrimEnd(),
            var other => $$""","digest":"sha256:{{other}}" """.TrimEnd(),
        };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Requests);
            var url = request.RequestUri!.ToString();
            var zipName = $"Gyro4All-v{Version}.zip";
            var zip = Zip();
            var sha = BadSum ? new string('0', 64) : Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant();
            HttpResponseMessage response = url switch
            {
                Gyro4AllDeploymentService.ReleasesApiUrl => new(HttpStatusCode.OK)
                {
                    Content = new StringContent($$"""{"tag_name":"v{{Version}}","assets":[{"name":"{{zipName}}","browser_download_url":"https://github.com/gfgerard/Gyro4All/releases/download/v{{Version}}/{{zipName}}"{{DigestJson(zip)}}},{"name":"SHA256SUMS.txt","browser_download_url":"https://github.com/gfgerard/Gyro4All/releases/download/v{{Version}}/SHA256SUMS.txt"}]}""", Encoding.UTF8, "application/json")
                },
                _ when url.EndsWith("/SHA256SUMS.txt", StringComparison.Ordinal) => new(HttpStatusCode.OK) { Content = new StringContent($"{sha}  {zipName}\n") },
                _ when url.EndsWith(zipName, StringComparison.Ordinal) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) },
                _ => new(HttpStatusCode.NotFound)
            };
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }

    private (DetectedGame Game, string Bin, string Prefix, LinuxDeploymentRecordStore Records, Gyro4AllDeploymentService Service, Server Server) Fixture(string name)
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, name, "game")).FullName;
        var prefix = Directory.CreateDirectory(Path.Combine(_root, name, "pfx")).FullName;
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n");
        var exe = Path.Combine(bin, "Game.exe");
        PeArchitectureDetectorTests.WritePe(exe, 0x8664);
        var game = new DetectedGame { Name = "Gyro " + name, InstallPath = Path.Combine(_root, name), BinaryDirectory = bin, ExecutablePath = exe, PrefixPath = prefix, Runner = "Proton", Source = "Test" };
        var records = new LinuxDeploymentRecordStore(Path.Combine(_root, name + "-records.json"));
        var server = new Server();
        var service = new Gyro4AllDeploymentService(new HttpClient(server), records, new WineDllOverrideService(), cacheRoot: Path.Combine(_root, name + "-cache"));
        return (game, bin, prefix, records, service, server);
    }

    // w15/tune merge: an install inside a Tune step's NewInstallsCarry gives Gyro4All's record the step's identity.
    [Fact]
    public async Task AnInstallInsideATuneStep_CarriesTheStepsIdentity()
    {
        var fx = Fixture("tune-id");
        using (LinuxDeploymentRecordStore.NewInstallsCarry(fx.Game, "tune-step-gyro"))
            Assert.True((await fx.Service.InstallAsync(fx.Game, Gyro4AllDeploymentService.DefaultName)).Success);

        Assert.Equal("tune-step-gyro", fx.Records.Find(fx.Game, ManagedComponentKind.Gyro4All)!.InstallId);
    }

    [Fact]
    public async Task Install_PlacesItBesideTheExe_WithItsWineOverride_AndUpdateKeepsItsSettings_AndRemoveTakesRhisFiles()
    {
        var fx = Fixture("install");

        var install = await fx.Service.InstallAsync(fx.Game, "winmm.dll");

        Assert.True(install.Success, install.Message);
        Assert.Equal(Gyro4AllDeploymentService.InstalledPrefix + "1.2.0 (winmm.dll)", install.Message);
        Assert.True(Gyro4AllDeploymentService.IsGyro4AllFile(Path.Combine(fx.Bin, "winmm.dll")));
        Assert.Equal("gyrolib 1.2.0", File.ReadAllText(Path.Combine(fx.Bin, "Gyro4All", "gyrolib.dll")));
        Assert.False(File.Exists(Path.Combine(fx.Bin, "README.md")));
        Assert.Contains("\"winmm\"=\"native,builtin\"", File.ReadAllText(Path.Combine(fx.Prefix, "user.reg")));
        var settings = Path.Combine(fx.Bin, "Gyro4All", "Gyro4All.ini");
        File.WriteAllText(settings, "[Gyro]\nSensitivity=2.5\n"); // the player's choice

        fx.Server.Version = "1.3.0";
        Assert.True((await fx.Service.CheckUpdateAsync(fx.Game)).UpdateAvailable);
        var update = await fx.Service.UpdateAsync(fx.Game);

        Assert.True(update.Success, update.Message);
        Assert.Equal("gyrolib 1.3.0", File.ReadAllText(Path.Combine(fx.Bin, "Gyro4All", "gyrolib.dll")));
        Assert.Equal("[Gyro]\nSensitivity=2.5\n", File.ReadAllText(settings)); // kept on update
        Assert.Equal("1.3.0", fx.Records.Find(fx.Game, ManagedComponentKind.Gyro4All)!.Version);

        var remove = await fx.Service.RemoveAsync(fx.Game);
        Assert.True(remove.Success, remove.Message);
        Assert.False(File.Exists(Path.Combine(fx.Bin, "winmm.dll")));
        Assert.False(File.Exists(Path.Combine(fx.Bin, "Gyro4All", "gyrolib.dll")));
        Assert.True(File.Exists(settings)); // the player's settings stay, named
        Assert.Contains(settings, remove.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("\"winmm\"=\"native,builtin\"", File.ReadAllText(Path.Combine(fx.Prefix, "user.reg")));
    }

    [Fact]
    public async Task Install_IsRefused_ForAFileInTheWay_ABadChecksum_AndCyberpunksNames()
    {
        var fx = Fixture("refusals");
        File.WriteAllBytes(Path.Combine(fx.Bin, "version.dll"), Dll("1.0.0.0", "Some other mod"));
        Assert.StartsWith(Gyro4AllDeploymentService.InTheWayPrefix, (await fx.Service.InstallAsync(fx.Game, "version.dll")).Message, StringComparison.Ordinal);
        Assert.StartsWith(Gyro4AllDeploymentService.NameNotOfferedPrefix, (await fx.Service.InstallAsync(fx.Game, "dxgi.dll")).Message, StringComparison.Ordinal);

        fx.Server.BadSum = true;
        var bad = await fx.Service.InstallAsync(fx.Game, "winmm.dll");
        Assert.StartsWith(Gyro4AllDeploymentService.DownloadFailedPrefix, bad.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(fx.Bin, "winmm.dll")));
        Assert.Null(fx.Records.Find(fx.Game, ManagedComponentKind.Gyro4All));

        fx.Game.Name = "Cyberpunk 2077";
        Assert.StartsWith(UltimateAsiLoaderDeploymentService.ReservedNamePrefix, (await fx.Service.InstallAsync(fx.Game, "winmm.dll")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ManageWithRhi_TakesOverAHandInstalledCopy_ThenUpdateBringsTheNewest_AndRemoveTakesIt()
    {
        var fx = Fixture("adopt");
        File.WriteAllBytes(Path.Combine(fx.Bin, "version.dll"), Dll("1.0.0.0"));
        Directory.CreateDirectory(Path.Combine(fx.Bin, "Gyro4All"));
        File.WriteAllText(Path.Combine(fx.Bin, "Gyro4All", "gyrolib.dll"), "gyrolib 1.0.0");
        File.WriteAllText(Path.Combine(fx.Bin, "Gyro4All", "gyrolib.ini"), "[mine]\n");

        Assert.Equal(new Gyro4AllManualInstall("version.dll", "1.0.0.0"), fx.Service.FindManualInstall(fx.Game));
        // Install under that name says to take it over instead.
        Assert.StartsWith(Gyro4AllDeploymentService.HandInstalledPrefix, (await fx.Service.InstallAsync(fx.Game, "version.dll")).Message, StringComparison.Ordinal);

        var adopt = await fx.Service.AdoptAsync(fx.Game);

        Assert.True(adopt.Success, adopt.Message);
        Assert.Equal("version.dll", fx.Service.InstalledName(fx.Game));
        Assert.Null(fx.Service.FindManualInstall(fx.Game));
        var update = await fx.Service.UpdateAsync(fx.Game);
        Assert.True(update.Success, update.Message);
        Assert.Equal("gyrolib 1.2.0", File.ReadAllText(Path.Combine(fx.Bin, "Gyro4All", "gyrolib.dll")));
        Assert.Equal("1.2.0.0", PeVersionReader.Read(Path.Combine(fx.Bin, "version.dll"))!.FileVersion);
        Assert.Equal("[mine]\n", File.ReadAllText(Path.Combine(fx.Bin, "Gyro4All", "gyrolib.ini")));

        Assert.True((await fx.Service.RemoveAsync(fx.Game)).Success);
        Assert.False(File.Exists(Path.Combine(fx.Bin, "version.dll")));
    }

    [Fact]
    public async Task OldVisualCppRuntime_IsRenamedWhenThePrefixHasANewerOne_AndPutBackOnRemoval()
    {
        var fx = Fixture("runtime");
        var system32 = Directory.CreateDirectory(Path.Combine(fx.Prefix, "drive_c", "windows", "system32")).FullName;
        var old = Dll("14.34.31938.0", "Microsoft® Visual Studio®");
        File.WriteAllBytes(Path.Combine(fx.Bin, "msvcp140.dll"), old);
        File.WriteAllBytes(Path.Combine(fx.Bin, "msvcp140_2.dll"), old);
        Assert.True((await fx.Service.InstallAsync(fx.Game, "winmm.dll")).Success);

        // The prefix has none yet: nothing renamed, and RHI says how to get it.
        var status = fx.Service.CheckRuntimes(fx.Game);
        Assert.Equal(["msvcp140.dll", "msvcp140_2.dll"], status.Old.Select(o => o.Name));
        Assert.False(status.SystemOk);
        Assert.Equal(Gyro4AllDeploymentService.RuntimesSystemOldMessage, (await fx.Service.RenameOldRuntimesAsync(fx.Game)).Message);

        // A Proton prefix's own copies (Wine builtins report 14.42).
        File.WriteAllBytes(Path.Combine(system32, "msvcp140.dll"), Dll("14.42.34433.0", "Wine"));
        File.WriteAllBytes(Path.Combine(system32, "msvcp140_2.dll"), Dll("14.42.34433.0", "Wine"));
        Assert.True(fx.Service.CheckRuntimes(fx.Game).SystemOk);
        var renamed = await fx.Service.RenameOldRuntimesAsync(fx.Game);

        Assert.True(renamed.Success, renamed.Message);
        Assert.False(File.Exists(Path.Combine(fx.Bin, "msvcp140.dll")));
        Assert.Equal(old, File.ReadAllBytes(Path.Combine(fx.Bin, "msvcp140.dll" + Gyro4AllDeploymentService.RuntimeBackupSuffix)));
        Assert.Empty(fx.Service.CheckRuntimes(fx.Game).Old);

        var remove = await fx.Service.RemoveAsync(fx.Game);
        Assert.True(remove.Success, remove.Message);
        Assert.Contains(Gyro4AllDeploymentService.RuntimesRestoredNote, remove.Message, StringComparison.Ordinal);
        Assert.Equal(old, File.ReadAllBytes(Path.Combine(fx.Bin, "msvcp140.dll")));
        Assert.Equal(old, File.ReadAllBytes(Path.Combine(fx.Bin, "msvcp140_2.dll")));
        Assert.False(File.Exists(Path.Combine(fx.Bin, "msvcp140.dll" + Gyro4AllDeploymentService.RuntimeBackupSuffix)));
    }

    [Fact]
    public void Checksums_AreReadAsUpstreamReadsThem()
    {
        var sums = $"{new string('a', 64)}  Gyro4All-v1.2.0.zip\n{new string('b', 64)} *Gyro4All-v1.2.0-x86.zip\nnot a line\n";
        Assert.Equal(new string('a', 64), Gyro4AllDeploymentService.FindHash(sums, "Gyro4All-v1.2.0.zip"));
        Assert.Equal(new string('b', 64), Gyro4AllDeploymentService.FindHash(sums, "Gyro4All-v1.2.0-x86.zip"));
        Assert.Null(Gyro4AllDeploymentService.FindHash(sums, "other.zip"));
    }

    // Sol r1 S7: GitHub's digest for the zip, the SHA256SUMS.txt line and the bytes must all agree: a digest that disagrees
    // with the sums line is refused before anything is placed; a matching one installs.
    [Fact]
    public async Task AGitHubDigestThatDisagreesWithTheSumsLine_IsRefused()
    {
        var fx = Fixture("digest");
        fx.Server.Digest = new string('b', 64);

        var refused = await fx.Service.InstallAsync(fx.Game, "winmm.dll");

        Assert.False(refused.Success);
        Assert.Contains(Gyro4AllDeploymentService.DigestMismatchMessage, refused.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(fx.Bin, "winmm.dll")));
        fx.Server.Digest = "match";
        var install = await fx.Service.InstallAsync(fx.Game, "winmm.dll");
        Assert.True(install.Success, install.Message);
    }
}
