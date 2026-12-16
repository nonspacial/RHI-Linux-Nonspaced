using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using RHI.CliProtocol;
using RHI.Core.Models;
using RHI.Desktop.Cli;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;

namespace RHI.Core.Tests;

/// <summary>
/// #329: rhi-cli requests run by a real, offline RHI view model, sent over its control socket as rhi-cli sends them:
/// upstream's reply shapes, the refusals (native Linux games, names RHI only resembles), the confirmations an install
/// asks first coming back as needs_confirmation, the commands RHI Linux doesn't have yet answering not_available under
/// their own name, and the Settings › General › RHI.Cli row starting and stopping the socket.
/// </summary>
[Collection(UiLanguageCollection.Name)] // sets RHI's UI language (process-wide)
public sealed class CliRequestTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-cli-requests-").FullName;
    private readonly string _run = ShortTempDir.Create("rc-"); // only the socket: short enough for a socket path
    private string SocketPath => Path.Combine(_run, "rhi-linux", ControlSocket.SocketFileName);

    public void Dispose()
    {
        foreach (var dir in new[] { _root, _run })
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    private DetectedGame WineGame(string name, string store = "Heroic")
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, "games", name + " " + store)).FullName;
        var exe = Path.Combine(bin, "Game.exe");
        PeArchitectureDetectorTests.WritePe(exe, 0x8664);
        var prefix = Directory.CreateDirectory(Path.Combine(_root, "prefixes", name + " " + store, "drive_c")).Parent!.FullName;
        return new DetectedGame
        {
            Name = name, InstallPath = bin, BinaryDirectory = bin, ExecutablePath = exe, Runner = "Proton", Source = store,
            GraphicsApi = GraphicsApi.DirectX11, PrefixPath = prefix,
        };
    }

    private DetectedGame NativeGame(string name)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "games", name)).FullName;
        var binary = Path.Combine(folder, "game.x86_64");
        File.WriteAllText(binary, "#!/bin/sh\n");
        return new DetectedGame { Name = name, InstallPath = folder, BinaryDirectory = folder, ExecutablePath = binary, Runner = "Native Linux", Source = "Steam" };
    }

    private async Task<(ViewModelFixture Fx, ControlService Service)> StartAsync(params DetectedGame[] games)
    {
        UiLocalizationService.Apply("en-US");
        var fx = await ViewModelFixture.StartAsync(games);
        var service = new ControlService(fx.Vm, SocketPath, run => run());
        Assert.True(service.Listening);
        return (fx, service);
    }

    private async Task<ControlReply> Send(string command, string? game = null, string? store = null, string? component = null,
                                          string? value = null, Dictionary<string, string>? options = null)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var reply = await ControlSocketClient.RequestAsync(new ControlRequest(ControlPipe.ProtocolVersion, command, game, store, component, value, options),
            TimeSpan.FromSeconds(2), cts.Token, SocketPath);
        Assert.NotNull(reply);
        return reply!;
    }

    [Fact]
    public async Task ListAndStatus_AnswerInUpstreamsShape_ForTheGamesInRhi()
    {
        var (fx, service) = await StartAsync(WineGame("Cloudpunk"), NativeGame("Tux Kart"));
        using var _ = fx;
        using var __ = service;

        var ping = await Send("ping");
        Assert.False(ping.Result!["loading"]!.GetValue<bool>());
        Assert.Equal(2, ping.Result["games"]!.GetValue<int>());

        var list = (await Send("list")).Result!["games"]!.AsArray();
        Assert.Equal(["Cloudpunk", "Tux Kart"], list.Select(g => g!["name"]!.GetValue<string>()));
        Assert.Equal("Heroic", list[0]!["store"]!.GetValue<string>());
        Assert.Empty(list[0]!["installed"]!.AsArray());
        Assert.True(list[1]!["nativeLinux"]!.GetValue<bool>());

        var status = await Send("status", "cloudpunk"); // case aside, the name RHI shows
        Assert.True(status.Ok, status.Error?.Message);
        Assert.True(status.Result!["folderFound"]!.GetValue<bool>());
        Assert.Equal(64, status.Result["bitness"]!.GetValue<int>());
        var components = status.Result["components"]!.AsArray().Select(c => c!["id"]!.GetValue<string>()).ToArray();
        Assert.Equal(["reshade", "renodx", "luma", "relimiter", "display-commander", "optiscaler", "re-framework", "dof-fix"], components);
        Assert.All(status.Result["components"]!.AsArray(), c => Assert.False(c!["installed"]!.GetValue<bool>()));
        var extras = status.Result["extras"]!.AsArray().Select(c => c!["id"]!.GetValue<string>()).ToArray();
        Assert.Contains("20-30-fg-unlock", extras);
        Assert.Contains("universal-mfg-unlocker", extras);
        // RHI's own reason, in English (some of RHI's rows keep their reasons in Portuguese and translate them for the window)
        var fgUnlock = status.Result["extras"]!.AsArray().Single(c => c!["id"]!.GetValue<string>() == "20-30-fg-unlock")!;
        Assert.Contains("DirectX 12", fgUnlock["blocked"]!.GetValue<string>());
        Assert.DoesNotContain("somente", fgUnlock["blocked"]!.GetValue<string>());
        Assert.Equal("gitc-uplift", status.Result["neuralRendering"]!["selectedMethod"]!.GetValue<string>());
    }

    [Fact]
    public async Task ANameRhiOnlyResembles_IsNeverActedOn_AndTwoStoresNeedTheStore()
    {
        var (fx, service) = await StartAsync(WineGame("Cloudpunk", "Heroic"), WineGame("Cloudpunk", "Lutris"));
        using var _ = fx;
        using var __ = service;

        var partial = await Send("status", "Cloud");
        Assert.Equal(ControlErrorCodes.NotFound, partial.Error!.Code);
        Assert.Contains("Cloudpunk (Heroic)", partial.Error.Hint);

        var both = await Send("game-pin", "Cloudpunk");
        Assert.Equal(ControlErrorCodes.Ambiguous, both.Error!.Code);
        Assert.Contains("Lutris", both.Error.Hint);

        var pinned = await Send("game-pin", "Cloudpunk", "lutris");
        Assert.True(pinned.Ok, pinned.Error?.Message);
        Assert.True(fx.Vm.AllLibraryGames.Single(g => g.Source == "Lutris").IsFavourite);
        Assert.False(fx.Vm.AllLibraryGames.Single(g => g.Source == "Heroic").IsFavourite);
        Assert.Single(fx.Library.Load(out var _).FavouriteGames); // saved, the way the ★ button saves it
    }

    [Fact]
    public async Task ANativeLinuxGame_GetsNoWindowsComponent()
    {
        var (fx, service) = await StartAsync(NativeGame("Tux Kart"));
        using var _ = fx;
        using var __ = service;

        var reply = await Send("install", "Tux Kart", component: "reshade", options: new() { ["force"] = "true" });

        Assert.Equal(ControlErrorCodes.Refused, reply.Error!.Code);
        Assert.Contains("natively on Linux", reply.Error.Message);
        Assert.Empty(fx.Records.FindAll(fx.Vm.AllLibraryGames.Single()));
    }

    [Fact]
    public async Task AnInstallRhiWouldAskAbout_RepliesNeedsConfirmation_WithRhisQuestion_AndChangesNothing()
    {
        var game = WineGame("Warned Game");
        game.ManifestInstallWarnings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["reshade"] = "This game bans ReShade online." };
        var (fx, service) = await StartAsync(game);
        using var _ = fx;
        using var __ = service;
        var asked = 0;
        fx.Vm.ConfirmInstallWarningAsync = (_, _, _) => { asked++; return Task.FromResult(true); }; // RHI's window

        var reply = await Send("install", "Warned Game", component: "ReShade");

        Assert.True(reply.Error!.Code == ControlErrorCodes.NeedsConfirmation, reply.Error.Code + ": " + reply.Error.Message);
        Assert.Contains("This game bans ReShade online.", reply.Error.Message);
        Assert.Contains("--force", reply.Error.Hint);
        Assert.Equal(0, asked); // the request answered it; RHI's window never opened a dialog
        Assert.Empty(fx.Records.FindAll(fx.Vm.AllLibraryGames.Single()));
        Assert.False(File.Exists(Path.Combine(fx.Vm.AllLibraryGames.Single().InstallPath, "dxgi.dll")));
    }

    [Fact]
    public async Task ARequestsAnswer_StaysInItsOwnFlow_AndAClickInTheWindowStillGetsTheDialog()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        Func<string, string, string, Task<bool>> window = (_, _, _) => Task.FromResult(true);
        fx.Vm.ConfirmAsync = window;
        var go = new TaskCompletionSource();
        var click = Task.Run(async () => { await go.Task; return fx.Vm.ConfirmAsync; }); // a flow that began before the request

        using (var scope = ControlPromptScope.Begin(force: false))
        {
            Assert.NotSame(window, fx.Vm.ConfirmAsync);
            Assert.False(await fx.Vm.ConfirmAsync!("Title", "Question", "OK"));
            Assert.Equal(["Title: Question"], scope.Asked);
            go.SetResult();
            Assert.Same(window, await click);
        }
        Assert.Same(window, fx.Vm.ConfirmAsync);
        using (ControlPromptScope.Begin(force: true))
            Assert.True(await fx.Vm.ConfirmAsync!("Title", "Question", "OK"));
    }

    [Fact]
    public async Task ANoticeWhoseTextStartsWithItsTitle_IsAskedOnce_NotTitleColonTitle()
    {
        // RTX Encore's closed-source notice: title "RTX Encore is closed source", text "RTX Encore is closed source: …".
        using var scope = ControlPromptScope.Begin(force: false);
        var notice = InstallNoticePresenter.ClosedSource(ClosedSourceMod.RtxEncore);
        Assert.StartsWith(notice.Title, notice.Paragraphs[0]);

        await scope.ConfirmDismissible(notice);

        var asked = Assert.Single(scope.Asked);
        Assert.Equal(string.Join(" ", notice.Paragraphs), asked);
        Assert.DoesNotContain(notice.Title + ": " + notice.Title, asked);
    }

    [Theory]
    [InlineData("install", "dxvk", null, "not available on Linux")]
    [InlineData("app-update", null, null, "not available yet")] // w15/tune: Tune and custom DLLs run now (#347 #348); w15/library: game uninstall (#341); w15/extras-fg: gyro4all (#365)
    [InlineData("driver-settings", null, "reset", "not available on Linux")]
    [InlineData("zerohook", null, null, "not available on Linux")] // #368: it does not start under Wine/Proton
    public async Task UpstreamsCommandsRhiLinuxCantRun_AnswerNotAvailable_UnderTheirOwnName(string command, string? component, string? option, string why)
    {
        var (fx, service) = await StartAsync(WineGame("Cloudpunk"));
        using var _ = fx;
        using var __ = service;

        var reply = await Send(command, "Cloudpunk", component: component, options: option is null ? null : new() { [option] = "true" });

        Assert.Equal(ControlErrorCodes.NotAvailable, reply.Error!.Code);
        Assert.Contains(why, reply.Error.Message);
        Assert.Contains(component ?? command.Replace("-list", ""), reply.Error.Message);
    }

    [Fact]
    public async Task UnknownCommandsAndComponents_AreUsageErrors_AndSettingsSetChecksBeforeSaving()
    {
        var (fx, service) = await StartAsync(WineGame("Cloudpunk"));
        using var _ = fx;
        using var __ = service;

        Assert.Equal(ControlErrorCodes.Usage, (await Send("frobnicate")).Error!.Code);
        var component = await Send("install", "Cloudpunk", component: "reshadez");
        Assert.Equal(ControlErrorCodes.Usage, component.Error!.Code);
        Assert.Contains("display-commander", component.Error.Hint);

        var branch = await Send("settings-set", options: new() { ["driver-branch"] = "Studio", ["language"] = "pt" });
        Assert.Equal(ControlErrorCodes.NotAvailable, branch.Error!.Code);
        Assert.Equal("en-US", fx.Settings.Load().UiLanguage); // nothing saved

        var language = await Send("settings-set", options: new() { ["language"] = "pt" });
        Assert.True(language.Ok, language.Error?.Message);
        Assert.Equal("pt-BR", fx.Settings.Load().UiLanguage);
        Assert.Equal("pt-BR", (await Send("settings-get")).Result!["language"]!.GetValue<string>());
        UiLocalizationService.Apply("en-US");
    }

    [Fact]
    public async Task LaunchArguments_AreSetReadAndCleared_LikeTheGamesBox()
    {
        var (fx, service) = await StartAsync(WineGame("Cloudpunk"));
        using var _ = fx;
        using var __ = service;

        var set = await Send("game-launch-args", "Cloudpunk", value: "-dx12 -skipintro");
        Assert.Equal("-dx12 -skipintro", set.Result!["launchArgs"]!.GetValue<string>());
        Assert.Equal("-dx12 -skipintro", (await Send("game-launch-args", "Cloudpunk")).Result!["launchArgs"]!.GetValue<string>());
        Assert.Equal(ControlErrorCodes.Usage, (await Send("game-launch-args", "Cloudpunk", value: "-a\n-b")).Error!.Code);
        var cleared = await Send("game-launch-args", "Cloudpunk", options: new() { ["clear"] = "true" });
        Assert.Null(cleared.Result!["launchArgs"]);
    }

    [Fact]
    public async Task DisplayModes_AreListed_AndSwitchingAsksForThemToBeOn()
    {
        var (fx, service) = await StartAsync(WineGame("Cloudpunk"));
        using var _ = fx;
        using var __ = service;
        fx.Vm.DisplayModes.Enabled = false;

        var list = await Send("display-mode-list");
        Assert.False(list.Result!["enabled"]!.GetValue<bool>());
        Assert.NotEmpty(list.Result["modes"]!.AsArray());
        var off = await Send("display-mode-set", "Cloudpunk", value: list.Result["modes"]![0]!["name"]!.GetValue<string>());
        Assert.Equal(ControlErrorCodes.Refused, off.Error!.Code);

        Assert.True((await Send("display-mode-edit", value: "enable")).Ok);
        Assert.True(fx.Vm.DisplayModes.Enabled);
        var unknown = await Send("display-mode-set", "Cloudpunk", value: "No Such Mode");
        Assert.Equal(ControlErrorCodes.NotFound, unknown.Error!.Code); // upstream's code for a mode that doesn't exist
        var badValue = await Send("display-mode-edit", value: "edit", options: new() { ["mode"] = list.Result["modes"]![0]!["name"]!.GetValue<string>(), ["set"] = "NoSuchSetting=1" });
        Assert.Equal(ControlErrorCodes.Usage, badValue.Error!.Code);
    }

    [Fact]
    public async Task TheRhiCliRow_InSettingsGeneral_StopsAndStartsTheSocketAtOnce()
    {
        var (fx, service) = await StartAsync(WineGame("Cloudpunk"));
        using var _ = fx;
        using var __ = service;
        var model = new SettingsDialogViewModel(fx.Vm, _ => null, _ => Task.FromResult<string?>(null));
        RHI.Desktop.Views.SettingsLayout.RunOnUi = sync => sync();
        try
        {
            var view = new RHI.Desktop.Views.Dialogs.SettingsDialogView { DataContext = model };
            var row = view.GetLogicalDescendants().OfType<ComboBox>().Single(c => c.Name == "ControlSocket");
            Assert.Equal("On", row.SelectedItem);

            row.SelectedItem = "Off";
            Assert.False(service.Listening);
            Assert.False(File.Exists(SocketPath));
            Assert.False(fx.Settings.Load().ControlSocketEnabled);
            await Assert.ThrowsAsync<TimeoutException>(() => Send("ping"));

            row.SelectedItem = "On";
            Assert.True(service.Listening);
            Assert.True((await Send("ping")).Ok);
            Assert.True(fx.Settings.Load().ControlSocketEnabled);
        }
        finally { RHI.Desktop.Views.SettingsLayout.RunOnUi = sync => Avalonia.Threading.Dispatcher.UIThread.Post(sync); }
    }

    [Fact]
    public void EveryTarget_HasItsOwnNames()
    {
        var aliases = ControlTargets.All.SelectMany(t => t.Aliases.Select(a => (Alias: a, t.Name))).ToList();
        Assert.Equal(aliases.Count, aliases.Select(a => a.Alias).Distinct().Count());
        Assert.Equal("20-30-fg-unlock", ControlTargets.Find("20/30 FG Unlock")!.Name);
        Assert.Equal("universal-mfg-unlocker", ControlTargets.Find("UniversalMfg")!.Name);
        Assert.Equal("display-commander", ControlTargets.Find("display_commander")!.Name);
        Assert.Equal("gitc-uplift", ControlTargets.FindNrMethod("Uplift")!.Name);
        Assert.All(ControlAvailability.UpstreamCommands, c => Assert.True(ControlAvailability.Known(c)));
    }

    // #349 (upstream 2.9.6.10): settings set --reshade-banner and reshade-write-all.
    [Fact]
    public async Task ReShadeBanner_IsASetting_AndReShadeWriteAll_WritesEveryGamesReShadeIni()
    {
        var game = WineGame("Cloudpunk");
        var (fx, service) = await StartAsync(game);
        using var _ = fx;
        using var __ = service;
        Assert.Equal("shown", (await Send("settings-get")).Result!["reshadeStartupBanner"]!.GetValue<string>());

        Assert.Equal(ControlErrorCodes.Usage, (await Send("settings-set", options: new() { ["reshade-banner"] = "maybe" })).Error!.Code);
        var set = await Send("settings-set", options: new() { ["reshade-banner"] = "hidden" });
        Assert.True(set.Ok, set.Error?.Message);
        Assert.Equal("hidden", set.Result!["updated"]!["reshadeStartupBanner"]!.GetValue<string>());
        Assert.True(fx.Settings.Load().ReShadeStartupBannerHidden);

        var ini = Path.Combine(game.BinaryDirectory!, "ReShade.ini");
        File.WriteAllText(ini, "[OVERLAY]\nTutorialProgress=4\n");
        fx.Records.Manage(fx.Vm.AllLibraryGames.Single(), ManagedComponentKind.ReShade);
        var written = await Send("reshade-write-all");

        Assert.True(written.Ok, written.Error?.Message);
        Assert.Equal(1, written.Result!["written"]!.GetValue<int>());
        Assert.Contains("TutorialProgress=5", File.ReadAllText(ini));
    }
}
