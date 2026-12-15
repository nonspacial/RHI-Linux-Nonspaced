using System.Text.Json.Nodes;
using RHI.CliProtocol;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Cli;
using RHI.Desktop.Localization;

namespace RHI.Core.Tests;

/// <summary>
/// #329 review round 1: the rules rhi-cli requests keep on a real, offline RHI view model over its control socket:
/// turning RHI.Cli off stops queued requests (S2), a Neural Rendering switch changes nothing until the new method is
/// allowed (S3), launch reports what Play did and Play waits for rhi-cli's changes (S4), flags are true or false (S7), a
/// batch carries on past a name it can't find (S8), Streamline "latest" is checked first (S9), a display mode edit is
/// checked whole (S10), and the features RHI Linux has answer instead of not_available (C3).
/// </summary>
[Collection(UiLanguageCollection.Name)] // sets RHI's UI language (process-wide)
public sealed class CliRequestRulesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-cli-rules-").FullName;
    private readonly string _run = ShortTempDir.Create("rr-");
    private string SocketPath => Path.Combine(_run, "rhi-linux", ControlSocket.SocketFileName);

    public void Dispose()
    {
        foreach (var dir in new[] { _root, _run })
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    private DetectedGame WineGame(string name, string store = "Heroic", GraphicsApi api = GraphicsApi.DirectX11)
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, "games", name + " " + store)).FullName;
        var exe = Path.Combine(bin, "Game.exe");
        PeArchitectureDetectorTests.WritePe(exe, 0x8664);
        var prefix = Directory.CreateDirectory(Path.Combine(_root, "prefixes", name + " " + store, "drive_c")).Parent!.FullName;
        return new DetectedGame { Name = name, InstallPath = bin, BinaryDirectory = bin, ExecutablePath = exe, Runner = "Proton", Source = store, GraphicsApi = api, PrefixPath = prefix };
    }

    private async Task<(ViewModelFixture Fx, ControlService Service)> StartAsync(DetectedGame[] games, IGameLauncher? launcher = null,
        Func<Func<Task<ControlReply>>, Task<ControlReply>>? dispatch = null)
    {
        UiLocalizationService.Apply("en-US");
        var fx = await ViewModelFixture.StartAsync(games, launcher: launcher);
        var service = new ControlService(fx.Vm, SocketPath, dispatch ?? (run => run()));
        Assert.True(service.Listening);
        return (fx, service);
    }

    private Task<ControlReply?> SendRaw(string command, string? game = null, string? component = null, string? value = null, Dictionary<string, string>? options = null)
        => ControlSocketClient.RequestAsync(new ControlRequest(ControlPipe.ProtocolVersion, command, game, null, component, value, options),
            TimeSpan.FromSeconds(2), new CancellationTokenSource(TimeSpan.FromSeconds(60)).Token, SocketPath);

    private async Task<ControlReply> Send(string command, string? game = null, string? component = null, string? value = null, Dictionary<string, string>? options = null)
        => (await SendRaw(command, game, component, value, options))!;

    [Fact]
    public async Task S2_TurningRhiCliOff_StopsARequestStillWaitingForTheUiThread()
    {
        var release = new TaskCompletionSource();
        var waiting = new TaskCompletionSource();
        var (fx, service) = await StartAsync([WineGame("Cloudpunk")], dispatch: async run => { waiting.TrySetResult(); await release.Task; return await run(); });
        using var _ = fx;
        using var __ = service;

        var pending = SendRaw("game-pin", "Cloudpunk");
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(fx.Vm.SetControlSocketEnabled(false)); // the Settings row: Off
        release.SetResult();
        try { await pending; } catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException) { /* the connection may go with the socket */ }

        Assert.False(fx.Vm.AllLibraryGames.Single().IsFavourite);
        Assert.Empty(fx.Library.Load(out var _).FavouriteGames);
    }

    [Fact]
    public async Task S2_AChangeHoldingTheGate_NeverStartsOnceRhiCliIsOff()
    {
        var game = WineGame("Warned Game");
        game.ManifestInstallWarnings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["reshade"] = "Warned." };
        var (fx, service) = await StartAsync([game]);
        using var _ = fx;
        using var __ = service;
        var hold = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        fx.Vm.ControlChangeStartedForTesting = () => { started.TrySetResult(); return hold.Task; };

        var pending = SendRaw("install", "Warned Game", component: "reshade", options: new() { ["force"] = "true" });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(fx.Vm.SetControlSocketEnabled(false));
        hold.SetResult();
        ControlReply? reply = null;
        try { reply = await pending; } catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException) { }

        if (reply is not null) Assert.Contains("stopped listening", reply.Error!.Message);
        Assert.Empty(fx.Records.FindAll(fx.Vm.AllLibraryGames.Single()));
    }

    [Fact]
    public async Task S3_SwitchingToANeuralRenderingMethodTheGameCantTake_LeavesTheInstalledOneAlone()
    {
        var game = WineGame("NR Game");
        var uplift = Path.Combine(game.InstallPath, "gitc-uplift.addon64");
        File.WriteAllText(uplift, "installed method");
        var (fx, service) = await StartAsync([game]);
        using var _ = fx;
        using var __ = service;

        var reply = await Send("install", "NR Game", component: "neural-rendering", options: new() { ["method"] = "dlss5-tool", ["force"] = "true" });

        Assert.Equal(ControlErrorCodes.Usage, reply.Error!.Code); // review r4: no switch while another method is installed
        Assert.Contains("gitc-uplift", reply.Error.Message);
        Assert.True(File.Exists(uplift));
        var status = await Send("status", "NR Game");
        Assert.Equal("gitc-uplift", status.Result!["neuralRendering"]!["method"]!.GetValue<string>());
    }

    private sealed class FailingLauncher : IGameLauncher
    {
        public int Launches;
        public bool CanLaunch(DetectedGame game) => true;
        public Task LaunchAsync(DetectedGame game, CancellationToken cancellationToken = default)
        {
            Launches++;
            throw new GameLaunchFailedException(127, "proton: not found");
        }
    }

    [Fact]
    public async Task S4_Launch_SaysWhenTheGameDidntStart()
    {
        var launcher = new FailingLauncher();
        var (fx, service) = await StartAsync([WineGame("Cloudpunk")], launcher);
        using var _ = fx;
        using var __ = service;

        var reply = await Send("launch", "Cloudpunk");

        Assert.Equal(1, launcher.Launches);
        Assert.Equal(ControlErrorCodes.Failed, reply.Error!.Code);
        Assert.Contains("127", reply.Error.Message);
    }

    [Fact]
    public async Task S4_Play_WaitsWhileRhiCliIsWritingToThatGame()
    {
        var launcher = new FailingLauncher();
        var (fx, service) = await StartAsync([WineGame("Cloudpunk")], launcher);
        using var _ = fx;
        using var __ = service;
        var game = fx.Vm.AllLibraryGames.Single();
        var hold = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        fx.Vm.ControlChangeStartedForTesting = () => { started.TrySetResult(); return hold.Task; };

        var pending = Send("uninstall", "Cloudpunk", component: "reshade");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        fx.Vm.SelectedGame = game;
        var play = await fx.Vm.PlaySelectedAsync(); // the Play button, while rhi-cli holds the gate for this game

        Assert.Equal(RHI.Desktop.ViewModels.MainWindowViewModel.PlayOutcomeKind.Refused, play.Kind);
        Assert.Equal(0, launcher.Launches);
        hold.SetResult();
        Assert.True((await pending).Ok);
    }

    [Theory]
    [InlineData("yes")]
    [InlineData("1")]
    [InlineData("")]
    public async Task S7_AFlagThatIsntTrueOrFalse_IsAUsageError_AndNothingRuns(string force)
    {
        var (fx, service) = await StartAsync([WineGame("Cloudpunk")]);
        using var _ = fx;
        using var __ = service;

        var reply = await Send("game-pin", "Cloudpunk", options: new() { ["force"] = force });

        Assert.Equal(ControlErrorCodes.Usage, reply.Error!.Code);
        Assert.False(fx.Vm.AllLibraryGames.Single().IsFavourite);
    }

    [Fact]
    public async Task S8_ABatchCarriesOnPastANameItCantFind()
    {
        var (fx, service) = await StartAsync([WineGame("Cloudpunk")]);
        using var _ = fx;
        using var __ = service;

        var reply = await Send("bulk-uninstall", component: "relimiter", options: new() { ["games"] = "No Such Game;Cloudpunk" });

        Assert.True(reply.Ok, reply.Error?.Message);
        var results = reply.Result!["results"]!.AsArray();
        Assert.Equal(["failed", "unchanged"], results.Select(r => r!["status"]!.GetValue<string>()));
        Assert.Equal(ControlErrorCodes.NotFound, results[0]!["code"]!.GetValue<string>());
        Assert.Equal(1, reply.Result["failed"]!.GetValue<int>());
        Assert.Equal(1, reply.Result["unchanged"]!.GetValue<int>());
    }

    [Fact]
    public async Task S9_StreamlineLatest_IsTheManifestsNewest_AndAnUnknownOneStopsTheWholeSwap()
    {
        var (fx, service) = await StartAsync([WineGame("Cloudpunk")]);
        using var _ = fx;
        using var __ = service;

        // Offline: the manifest offers no Streamline, so "latest" names nothing; nothing is swapped
        var reply = await Send("dlss-swap", "Cloudpunk", options: new() { ["streamline"] = "latest" });

        Assert.Equal(ControlErrorCodes.Usage, reply.Error!.Code);
        Assert.Contains("Streamline", reply.Error.Message);
    }

    [Fact]
    public async Task S10_AddingADisplayMode_ChecksTheWholeEditFirst()
    {
        var (fx, service) = await StartAsync([WineGame("Cloudpunk")]);
        using var _ = fx;
        using var __ = service;
        var before = fx.Vm.DisplayModes.Store.Modes.Count;

        var reply = await Send("display-mode-edit", value: "add", options: new() { ["mode"] = "Couch", ["set"] = "NoSuchSetting=1" });

        Assert.Equal(ControlErrorCodes.Usage, reply.Error!.Code);
        Assert.Equal(before, fx.Vm.DisplayModes.Store.Modes.Count);
    }

    [Fact]
    public async Task C3_GameRemove_TakesTheGameOffTheList()
    {
        var (fx, service) = await StartAsync([WineGame("Cloudpunk"), WineGame("Other")]);
        using var _ = fx;
        using var __ = service;

        var reply = await Send("game-remove", "Cloudpunk");

        Assert.True(reply.Ok, reply.Error?.Message);
        Assert.True(reply.Result!["removed"]!.GetValue<bool>());
        Assert.DoesNotContain(fx.Vm.AllLibraryGames, g => g.Name == "Cloudpunk");
        Assert.Contains(fx.Library.Load(out var _).RemovedGames!, r => r.Name == "Cloudpunk");
    }

    [Fact]
    public async Task C3_CacheClear_AsksFirst_ThenEmptiesRhisDownloads()
    {
        var (fx, service) = await StartAsync([WineGame("Cloudpunk")]);
        using var _ = fx;
        using var __ = service;
        var cached = Path.Combine(fx.Settings.CacheRoot, "staging", "pkg.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
        File.WriteAllBytes(cached, new byte[2048]);

        Assert.Equal(ControlErrorCodes.NeedsConfirmation, (await Send("cache-clear", value: "staging")).Error!.Code);
        Assert.True(File.Exists(cached));
        var reply = await Send("cache-clear", value: "staging", options: new() { ["force"] = "true" });

        Assert.True(reply.Ok, reply.Error?.Message);
        Assert.True(reply.Result!["filesDeleted"]!.GetValue<int>() >= 1);
        Assert.False(File.Exists(cached));
        Assert.Equal(ControlErrorCodes.NotAvailable, (await Send("cache-clear", value: "nvidia-shaders", options: new() { ["force"] = "true" })).Error!.Code);
    }

    [Fact]
    public async Task C3_DisplayModeCustom_ReadsAndSetsAGamesOwnMode()
    {
        var (fx, service) = await StartAsync([WineGame("Cloudpunk")]);
        using var _ = fx;
        using var __ = service;
        fx.Vm.DisplayModes.Enabled = true;

        var read = await Send("display-mode-custom", "Cloudpunk");
        Assert.False(read.Result!["hasCustom"]!.GetValue<bool>());
        var set = await Send("display-mode-custom", "Cloudpunk", options: new() { ["set"] = "RdxPeakNits=800" });

        Assert.True(set.Ok, set.Error?.Message);
        Assert.True(set.Result!["hasCustom"]!.GetValue<bool>());
        Assert.True(fx.Vm.DisplayModes.Store.HasCustom(RHI.Desktop.ViewModels.DisplayModesPresenter.Key(fx.Vm.AllLibraryGames.Single())));
    }

    [Fact]
    public async Task C3_SettingsSetRestart_IsAccepted_SinceRhiLinuxAppliesSettingsAtOnce()
    {
        var (fx, service) = await StartAsync([WineGame("Cloudpunk")]);
        using var _ = fx;
        using var __ = service;

        var reply = await Send("settings-set", options: new() { ["language"] = "en", ["restart"] = "true" });

        Assert.True(reply.Ok, reply.Error?.Message);
        Assert.False(reply.Result!["restarting"]!.GetValue<bool>());
        Assert.Equal("en", reply.Result["updated"]!["language"]!.GetValue<string>()); // upstream's code for English
        Assert.Equal("en-US", fx.Vm.Settings.GetLinuxSettingsSnapshot().Settings.UiLanguage); // RHI Linux's setting for it

        // #328: any language file RHI has, by upstream's names too; an unknown one lists what there is
        var german = await Send("settings-set", options: new() { ["language"] = "german" });
        Assert.True(german.Ok, german.Error?.Message);
        Assert.Equal("de", german.Result!["updated"]!["language"]!.GetValue<string>());
        Assert.Equal("de", fx.Vm.Settings.GetLinuxSettingsSnapshot().Settings.UiLanguage);
        var unknown = await Send("settings-set", options: new() { ["language"] = "xx" });
        Assert.Equal(ControlErrorCodes.Usage, unknown.Error!.Code);
        Assert.Contains("pt-BR", unknown.Error.Hint);
        await Send("settings-set", options: new() { ["language"] = "en" });
    }

    [Fact]
    public async Task C3_GameSetFolder_MovesTheGameToItsNewFolder()
    {
        var game = WineGame("Mover");
        var (fx, service) = await StartAsync([game]);
        using var _ = fx;
        using var __ = service;
        var moved = Directory.CreateDirectory(Path.Combine(_root, "new place", "Mover")).FullName;
        PeArchitectureDetectorTests.WritePe(Path.Combine(moved, "Game.exe"), 0x8664);

        var reply = await Send("game-set-folder", "Mover", value: moved);

        Assert.True(reply.Ok, reply.Error?.Message);
        Assert.Equal(moved, reply.Result!["installPath"]!.GetValue<string>());
        Assert.Equal(moved, fx.Vm.AllLibraryGames.Single().InstallPath);
    }
}
