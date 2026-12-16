using RHI.CliProtocol;
using RHI.Core.Models;
using RHI.Desktop.Cli;
using RHI.Desktop.Localization;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #365: rhi-cli's gyro4all (upstream 2.9.6.10 RunGyro4AllForControlAsync) runs on Linux through the control socket:
/// status, install (--dll-name, an update when one is out, nothing when current), uninstall, and its usage errors.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class Gyro4AllControlTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-gyro-cli-").FullName;
    private readonly string _run = ShortTempDir.Create("gy-");
    private string SocketPath => Path.Combine(_run, "rhi-linux", ControlSocket.SocketFileName);

    public Gyro4AllControlTests() => UiLocalizationService.Apply("en-US");

    public void Dispose()
    {
        UiLocalizationService.Apply("en-US");
        foreach (var dir in new[] { _root, _run })
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    private async Task<ControlReply> Send(string command, string? game, string? value, Dictionary<string, string>? options = null)
        => (await ControlSocketClient.RequestAsync(new ControlRequest(ControlPipe.ProtocolVersion, command, game, null, null, value, options),
            TimeSpan.FromSeconds(2), new CancellationTokenSource(TimeSpan.FromSeconds(60)).Token, SocketPath))!;

    [Fact]
    public async Task Gyro4All_StatusInstallUpdateAndUninstall_RunThroughRhiCli()
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, "games", "Gyro Game")).FullName;
        var exe = Path.Combine(bin, "Game.exe");
        PeArchitectureDetectorTests.WritePe(exe, 0x8664);
        var prefix = Directory.CreateDirectory(Path.Combine(_root, "prefixes", "Gyro Game")).FullName;
        Directory.CreateDirectory(Path.Combine(prefix, "drive_c"));
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n");
        var game = new DetectedGame { Name = "Gyro Game", InstallPath = bin, BinaryDirectory = bin, ExecutablePath = exe, Runner = "Proton", Source = "Heroic", PrefixPath = prefix };
        using var fx = await ViewModelFixture.StartAsync([game]);
        var server = new Gyro4AllDeploymentServiceTests.Server();
        fx.Managed.Gyro4All = new Gyro4AllDeploymentService(new HttpClient(server), fx.Records, new WineDllOverrideService(), cacheRoot: Path.Combine(_root, "cache"));
        using var service = new ControlService(fx.Vm, SocketPath, run => run());

        var status = await Send("gyro4all", "Gyro Game", "status");
        Assert.True(status.Ok, status.Error?.Message);
        Assert.False(status.Result!["installed"]!.GetValue<bool>());
        Assert.Equal(["winmm.dll", "version.dll", "gyro4all.asi"], status.Result["dllNames"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Null(status.Result["blocked"]);

        Assert.Equal(ControlErrorCodes.Usage, (await Send("gyro4all", "Gyro Game", "install", new() { ["dll-name"] = "dxgi" })).Error!.Code);
        Assert.Equal(ControlErrorCodes.Usage, (await Send("gyro4all", "Gyro Game", "uninstall", new() { ["dll-name"] = "version" })).Error!.Code);
        Assert.Equal(ControlErrorCodes.Usage, (await Send("gyro4all", "Gyro Game", "calibrate")).Error!.Code);

        var install = await Send("gyro4all", "Gyro Game", "install", new() { ["dll-name"] = "version" });
        Assert.True(install.Ok, install.Error?.Message);
        Assert.True(install.Result!["changed"]!.GetValue<bool>());
        Assert.Equal("version.dll", install.Result["dllName"]!.GetValue<string>());
        Assert.Equal("1.2.0", install.Result["version"]!.GetValue<string>());
        Assert.True(Gyro4AllDeploymentService.IsGyro4AllFile(Path.Combine(bin, "version.dll")));

        var again = await Send("gyro4all", "Gyro Game", "install");
        Assert.True(again.Ok, again.Error?.Message);
        Assert.False(again.Result!["changed"]!.GetValue<bool>()); // current: nothing to do
        Assert.Equal(ControlErrorCodes.Refused, (await Send("gyro4all", "Gyro Game", "install", new() { ["dll-name"] = "winmm" })).Error!.Code);

        server.Version = "1.3.0";
        var check = await Send("gyro4all", "Gyro Game", "status");
        Assert.True(check.Result!["updateAvailable"]!.GetValue<bool>());
        Assert.Equal("1.3.0", check.Result["latestVersion"]!.GetValue<string>());
        var update = await Send("gyro4all", "Gyro Game", "install");
        Assert.True(update.Ok, update.Error?.Message);
        Assert.Equal("1.3.0", update.Result!["version"]!.GetValue<string>());

        var remove = await Send("gyro4all", "Gyro Game", "uninstall");
        Assert.True(remove.Ok, remove.Error?.Message);
        Assert.False(remove.Result!["installed"]!.GetValue<bool>());
        Assert.False(File.Exists(Path.Combine(bin, "version.dll")));
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.Gyro4All));
    }
}
