using System.Security.Cryptography;
using RHI.CliProtocol;
using RHI.Core.Models;
using RHI.Desktop.Cli;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.DisplayModes;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>#329 final batch (after Sol r5): each test fails on e6845897 through rhi-cli (or the text it shows).</summary>
[Collection(UiLanguageCollection.Name)]
public sealed class CliRound5Tests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-cli-r5-").FullName;
    private readonly string _run = ShortTempDir.Create("r5-");
    private string SocketPath => Path.Combine(_run, "rhi-linux", ControlSocket.SocketFileName);

    public CliRound5Tests() => UiLocalizationService.Apply("en-US");

    public void Dispose()
    {
        UiLocalizationService.StartupLanguage = null;
        UiLocalizationService.Apply("en-US");
        foreach (var dir in new[] { _root, _run })
            try
            {
                foreach (var d in Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories)) File.SetUnixFileMode(d, (UnixFileMode)0x1C0);
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException) { }
    }

    private Task<ControlReply?> SendRaw(string command, string? game = null, string? component = null, string? value = null, Dictionary<string, string>? options = null)
        => ControlSocketClient.RequestAsync(new ControlRequest(ControlPipe.ProtocolVersion, command, game, null, component, value, options),
            TimeSpan.FromSeconds(2), new CancellationTokenSource(TimeSpan.FromSeconds(60)).Token, SocketPath);

    private async Task<ControlReply> Send(string command, string? game = null, string? component = null, string? value = null, Dictionary<string, string>? options = null)
        => (await SendRaw(command, game, component, value, options))!;

    private DetectedGame WineGame(string name, GraphicsApi api = GraphicsApi.DirectX11)
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, "games", name)).FullName;
        var exe = Path.Combine(bin, "Game.exe");
        PeArchitectureDetectorTests.WritePe(exe, 0x8664);
        var prefix = Directory.CreateDirectory(Path.Combine(_root, "prefixes", name, "drive_c")).Parent!.FullName;
        return new DetectedGame { Name = name, InstallPath = bin, BinaryDirectory = bin, ExecutablePath = exe, Runner = "Proton", Source = "Heroic", GraphicsApi = api, PrefixPath = prefix };
    }

    private async Task<(ViewModelFixture Fx, ControlService Service)> StartAsync(DetectedGame[] games, RHI.Core.Services.IGameLauncher? launcher = null,
        RHI.Platform.Linux.Hdr.LinuxHdrLaunchProfileService? hdrProfiles = null)
    {
        var fx = await ViewModelFixture.StartAsync(games, launcher: launcher, hdrProfiles: hdrProfiles);
        return (fx, new ControlService(fx.Vm, SocketPath, run => run()));
    }

    // ── S32 ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task S32_SettingsSetLanguage_TakesEnUs_AndAnExactCodeBeforeTheAliases()
    {
        var dropIn = Directory.CreateDirectory(Path.Combine(_root, "dropin")).FullName;
        File.WriteAllText(Path.Combine(dropIn, "pt.json"), "{\n  \"_language\": \"Português (Portugal)\",\n  \"_translators\": [],\n  \"Settings\": \"Definições\"\n}\n");
        using var folders = Language.UseFoldersForTests(dropIn, Directory.CreateDirectory(Path.Combine(_root, "downloaded")).FullName);
        var (fx, service) = await StartAsync([WineGame("Cloudpunk")]);
        using var _ = fx;
        using var __ = service;

        var enUs = await Send("settings-set", options: new() { ["language"] = "en-US" });
        Assert.True(enUs.Ok, enUs.Error?.Message);
        Assert.Equal("en", enUs.Result!["updated"]!["language"]!.GetValue<string>());

        var pt = await Send("settings-set", options: new() { ["language"] = "pt" });
        Assert.True(pt.Ok, pt.Error?.Message);
        Assert.Equal("pt", pt.Result!["updated"]!["language"]!.GetValue<string>()); // the drop-in pt.json, not pt-BR
        Assert.Equal("pt", fx.Vm.Settings.GetLinuxSettingsSnapshot().Settings.UiLanguage);
    }

    // ── S33 ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task S33_Settings_ReportsTheLanguageInUse()
    {
        var (fx, service) = await StartAsync([WineGame("Cloudpunk")]);
        using var _ = fx;
        using var __ = service;
        Assert.True((await Send("settings-set", options: new() { ["language"] = "de" })).Ok);
        UiLocalizationService.Apply("en-US"); // RHI shows English (the saved German shows after a restart, say)

        var settings = await Send("settings-get");

        Assert.Equal(Language.Current, settings.Result!["language"]!.GetValue<string>());
        Assert.Equal("en", settings.Result["language"]!.GetValue<string>());
        Assert.Contains(settings.Result["languages"]!.AsArray(), l => l!.GetValue<string>() == "de");
    }

    // ── S34 ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task S34_ALanguageChange_SaysARestartIsRequired_AsSettingsDoes_AndRestartRestarts()
    {
        var (fx, service) = await StartAsync([WineGame("Cloudpunk")]);
        using var _ = fx;
        using var __ = service;
        UiLocalizationService.StartupLanguage = "en"; // RHI started in English
        var restarts = 0;
        fx.Vm.ControlRestart = () => { Interlocked.Increment(ref restarts); return true; };

        var german = await Send("settings-set", options: new() { ["language"] = "de" });
        Assert.True(german.Ok, german.Error?.Message);
        Assert.True(german.Result!["restartRequired"]!.GetValue<bool>()); // Settings offers Restart now for it
        Assert.False(german.Result["restarting"]!.GetValue<bool>());
        Assert.Equal(0, restarts);

        var restart = await Send("settings-set", options: new() { ["language"] = "de", ["restart"] = "true" });
        Assert.True(restart.Result!["restarting"]!.GetValue<bool>());
        for (var i = 0; i < 50 && restarts == 0; i++) await Task.Delay(50); // after the reply is on its way
        Assert.Equal(1, restarts);

        var english = await Send("settings-set", options: new() { ["language"] = "en", ["restart"] = "true" });
        Assert.False(english.Result!["restartRequired"]!.GetValue<bool>()); // back to the language RHI started in
        Assert.False(english.Result["restarting"]!.GetValue<bool>());
    }

    [Theory] // acceptance review: a restart never cuts off an install or a launch another request is running
    [InlineData("install")]
    [InlineData("launch")]
    public async Task S34_Restart_WaitsForNoOperation_ButTheLanguageIsSaved(string busyWith)
    {
        var game = WineGame("Busy Game");
        game.ManifestInstallWarnings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["reshade"] = "Warned." };
        var launcher = new CountingLauncher();
        var (fx, service) = await StartAsync([game], launcher);
        using var _ = fx;
        using var __ = service;
        UiLocalizationService.StartupLanguage = "en";
        var restarts = 0;
        fx.Vm.ControlRestart = () => { Interlocked.Increment(ref restarts); return true; };
        var hold = new TaskCompletionSource();
        var busy = new TaskCompletionSource();
        Task<ControlReply?> running;
        if (busyWith == "install")
        {
            fx.Vm.ControlChangeStartedForTesting = () => { busy.TrySetResult(); return hold.Task; };
            running = SendRaw("install", "Busy Game", component: "reshade", options: new() { ["force"] = "true" });
        }
        else
        {
            fx.Vm.PlayPreparedForTesting = async () => { busy.TrySetResult(); await hold.Task; };
            running = SendRaw("launch", "Busy Game");
        }
        await busy.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var reply = await Send("settings-set", options: new() { ["language"] = "de", ["restart"] = "true" });
        await Task.Delay(800); // past the moment a restart would have run
        var restartsWhileBusy = restarts;
        hold.SetResult();
        await running.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(reply.Ok, reply.Error?.Message);
        Assert.True(reply.Result!["restartRequired"]!.GetValue<bool>());
        Assert.False(reply.Result["restarting"]!.GetValue<bool>());
        Assert.Contains(busyWith == "install" ? "install" : "launch", reply.Result["problems"]![0]!.GetValue<string>());
        Assert.Equal(0, restartsWhileBusy);
        Assert.Equal("de", fx.Vm.Settings.GetLinuxSettingsSnapshot().Settings.UiLanguage); // saved; shows at the next restart
    }

    // ── S31 ──────────────────────────────────────────────────────────────────

    private static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    [Fact]
    public async Task S31_Status_ReportsABridgeOnlyInstall_AsInstalled()
    {
        var detected = WineGame("Bridge Game");
        var bridge = Path.Combine(detected.BinaryDirectory!, "dlss5-dx11-bridge.addon64");
        File.WriteAllText(bridge, "bridge");
        var (fx, service) = await StartAsync([detected]);
        using var _ = fx;
        using var __ = service;
        var game = fx.Vm.AllLibraryGames.Single();
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.Dlss5Dx11Bridge,
            BinaryDirectory = game.BinaryDirectory!, Version = "1.0", Files = [new LinuxDeployedFile { Path = bridge, Sha256 = Sha(bridge) }],
        });
        fx.Vm.Session.Invalidate(game);

        var nr = (await Send("status", "Bridge Game")).Result!["neuralRendering"]!;

        Assert.True(nr["installed"]!.GetValue<bool>());
        Assert.Equal("dlss5-dx11-bridge", nr["method"]!.GetValue<string>());
    }

    // ── S30 ──────────────────────────────────────────────────────────────────

    private sealed class CountingLauncher : RHI.Core.Services.IGameLauncher
    {
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Launched = new();
        public bool CanLaunch(DetectedGame game) => true;
        public Task LaunchAsync(DetectedGame game, CancellationToken cancellationToken = default)
        {
            Launched.Enqueue(game.Name);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task S30_ALaunchWaitingForTheGate_ForAGameRemovedMeanwhile_IsNotFound()
    {
        var launcher = new CountingLauncher();
        var (fx, service) = await StartAsync([WineGame("First Game"), WineGame("Gone Game"), WineGame("Third Game")], launcher);
        using var _ = fx;
        using var __ = service;
        var hold = new TaskCompletionSource();
        var firstPrepared = new TaskCompletionSource();
        fx.Vm.PlayPreparedForTesting = async () => { firstPrepared.TrySetResult(); await hold.Task; };

        var first = SendRaw("launch", "First Game");
        await firstPrepared.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second = SendRaw("launch", "Gone Game"); // waits for the first launch
        await Task.Delay(300);
        var removed = await fx.Vm.RemoveGameFromRhiCoreAsync(fx.Vm.AllLibraryGames.Single(g => g.Name == "Gone Game"), uninstall: false);
        Assert.True(removed.Removed, removed.Line);
        fx.Vm.PlayPreparedForTesting = null;
        hold.SetResult();
        var replies = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(replies[0]!.Ok, replies[0]!.Error?.Message);
        Assert.Equal(ControlErrorCodes.NotFound, replies[1]!.Error?.Code);
        Assert.Equal(["First Game"], launcher.Launched.ToArray());
    }

    // ── S29 ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task S29_DeletingTheActiveCustomMode_WhenTheLibraryCantBeSaved_KeepsTheRestorePending()
    {
        var (fx, service) = await StartAsync([WineGame("Custom Game")], hdrProfiles: new RHI.Platform.Linux.Hdr.LinuxHdrLaunchProfileService(
            environment: name => name == "XDG_SESSION_TYPE" ? "wayland" : name == "XDG_CURRENT_DESKTOP" ? "KDE" : null,
            commandExists: name => name == "kscreen-doctor", nvidiaVersion: () => null, nvidiaGpu: () => RHI.Platform.Linux.Hdr.NvidiaGpuFacts.None));
        using var _ = fx;
        using var __ = service;
        var game = fx.Vm.AllLibraryGames.Single();
        var key = DisplayModesPresenter.Key(game);
        var dm = fx.Vm.DisplayModes;
        dm.Enabled = true;
        dm.CreateCustom(game);
        await dm.SwitchAsync(game, DisplayModeStore.CustomId);
        Assert.Null(await dm.SetCustomItemAsync(game, DisplayModeItems.Get(DisplayModeItemKeys.DriverFpsCap)!, true, "90"));
        var libraryFolder = Path.GetDirectoryName(fx.Library.LibraryPath)!;
        Assert.NotEqual(libraryFolder, Path.GetDirectoryName(dm.FilePath)); // display-modes.json can still be saved
        var mode = File.GetUnixFileMode(libraryFolder);
        File.SetUnixFileMode(libraryFolder, UnixFileMode.UserRead | UnixFileMode.UserExecute); // game-library.json can't be
        ControlReply reply;
        try
        {
            reply = await Send("display-mode-custom", "Custom Game", options: new() { ["delete"] = "true", ["force"] = "true" });
        }
        finally { File.SetUnixFileMode(libraryFolder, mode); }

        Assert.True(reply.Ok, reply.Error?.Message);
        Assert.False(reply.Result!["restored"]!.GetValue<bool>());
        Assert.NotEmpty(reply.Result["problems"]!.AsArray()); // the reason
        Assert.False(dm.Store.HasCustom(key));
        Assert.True(dm.Store.HasRestorePending(key)); // Off puts the game's settings back once they can be saved
        Assert.True(new DisplayModeFileStore(dm.FilePath).Load(out var unreadable)!.Games[key].RestorePending); // and so says the file
    }

    // ── The socket error, translatable ──────────────────────────────────────

    public static TheoryData<string> SocketProblems => new() { "unset", "missing", "symlink", "open", "mode" };

    [Theory]
    [MemberData(nameof(SocketProblems))]
    public void TheReasonTheSocketIsntPrivate_ShowsInPortuguese_KeepingItsPath(string problem)
    {
        var folder = Path.Combine(_root, "rt", "rhi-linux");
        string? message;
        switch (problem)
        {
            case "unset":
                ControlSocket.ResolvePath(_ => null, out message);
                break;
            case "missing":
                message = ControlSocket.FolderProblem(folder, ControlSocket.CurrentUid);
                break;
            case "symlink":
                Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
                Directory.CreateSymbolicLink(folder, _root);
                message = ControlSocket.FolderProblem(folder, ControlSocket.CurrentUid);
                break;
            case "open":
                Directory.CreateDirectory(folder);
                File.SetUnixFileMode(folder, (UnixFileMode)0x1ED); // 0755
                message = ControlSocket.FolderProblem(folder, ControlSocket.CurrentUid);
                break;
            default:
                Directory.CreateDirectory(folder);
                File.SetUnixFileMode(Path.GetDirectoryName(folder)!, (UnixFileMode)0x1C0);
                File.SetUnixFileMode(folder, (UnixFileMode)0x140); // 0500
                message = ControlSocket.SocketFolderProblem(Path.Combine(folder, ControlSocket.SocketFileName), ControlSocket.CurrentUid);
                break;
        }
        Assert.NotNull(message);

        var shown = UiLocalizationService.PresentFor("pt-BR", message);

        Assert.NotEqual(message, shown); // translated, not shown in English
        Assert.NotEqual(UiLocalizationService.UnlocalizedFallbackFor("pt-BR"), shown);
        Assert.Empty(UiLocalizationService.EnglishMarkersIn(shown));
        if (problem != "unset") Assert.Contains(folder, shown);
    }
}
