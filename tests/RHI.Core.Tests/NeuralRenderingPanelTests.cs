using System.Text;
using System.Xml.Linq;
using RHI.CliProtocol;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Desktop.Cli;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// w15/nr-optiscaler (#369, upstream 2.9.6.6 0469eed7 ArrangeNeuralRendering): the redesigned Neural Rendering section —
/// 2×2 method cards with the Installed badge, then the Setup card (status pills, the action row, the guide callout,
/// versions) and the Add-ons &amp; Options card with DLSS 5 Neural Sliders first — and rhi-cli's neural-sliders and Neural
/// Rendering version pins, which run the section's own steps.
/// </summary>
[Collection(UiLanguageCollection.Name)]
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class NeuralRenderingPanelTests : IDisposable
{
    private readonly string _run = ShortTempDir.Create("nr-");
    private string SocketPath => Path.Combine(_run, "rhi-linux", ControlSocket.SocketFileName);

    public void Dispose()
    {
        UiLocalizationService.Apply("en-US");
        try { Directory.Delete(_run, recursive: true); } catch (IOException) { }
    }

    // ── rhi-cli ───────────────────────────────────────────────────────────────

    private static DetectedGame WineGame(string root, string name)
    {
        var game = MfgUpdateAllTests.StreamlineGame(root, name);
        var reShade = CacheForeignFileRejectionTests.Pe(0x8664, 2 * 1024 * 1024, 3);
        Encoding.ASCII.GetBytes("ReShade reshade.me crosire").CopyTo(reShade, 1024);
        File.WriteAllBytes(Path.Combine(game.BinaryDirectory!, "dxgi.dll"), reShade);
        game.Source = "Heroic";
        return game;
    }

    private async Task<ControlReply> Send(string command, string game, string component, Dictionary<string, string>? options = null)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var reply = await ControlSocketClient.RequestAsync(new ControlRequest(ControlPipe.ProtocolVersion, command, game, null, component, null, options),
            TimeSpan.FromSeconds(2), cts.Token, SocketPath);
        return reply!;
    }

    [Fact]
    public async Task Cli_NeuralSliders_IsRefusedWithoutAMethod_InstallsAndUninstallsBesideOne()
    {
        UiLocalizationService.Apply("en-US");
        var addon = CacheForeignFileRejectionTests.Pe(0x8664, 64 * 1024, 9);
        const string url = "https://github.com/speedlemur/dlss5-neural-sliders/releases/download/v0.2/renodx-dlss5sliders.addon64";
        HttpResponseMessage? Answer(HttpRequestMessage request) => request.RequestUri!.AbsoluteUri switch
        {
            LinuxManagedComponentService.NeuralSlidersReleasesApi => new(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent($$"""[{"tag_name":"v0.2","draft":false,"assets":[{"name":"renodx-dlss5sliders.addon64","browser_download_url":"{{url}}"}]}]""",
                    Encoding.UTF8, "application/json")
            },
            url => new(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(addon) },
            _ => null
        };
        var root = Directory.CreateTempSubdirectory("rhi-nr-cli-").FullName;
        try
        {
            var game = WineGame(root, "Sliders Cli");
            using var fx = await ViewModelFixture.StartAsync([game], httpResponse: Answer);
            using var service = new ControlService(fx.Vm, SocketPath, run => run());

            var refused = await Send("install", "Sliders Cli", "neural-sliders");
            Assert.Equal(ControlErrorCodes.Refused, refused.Error!.Code);
            Assert.Contains("install neural-rendering first", refused.Error.Message);

            var known = fx.Vm.Games.Single(row => row.Name == "Sliders Cli").Game;
            fx.Records.Upsert(new LinuxDeploymentRecord
            {
                GameKey = LinuxDeploymentRecordStore.GameKey(known), GameName = known.Name, Component = ManagedComponentKind.GitcUplift,
                BinaryDirectory = known.BinaryDirectory!, Version = "2.0.0", Files = []
            });

            var installed = await Send("install", "Sliders Cli", "neural-sliders");
            Assert.True(installed.Ok, installed.Error?.Message);
            Assert.Equal(true, (bool?)installed.Result!["installed"]);
            Assert.Equal(true, (bool?)installed.Result["changed"]);
            Assert.True(File.Exists(Path.Combine(known.BinaryDirectory!, LinuxManagedComponentService.NeuralSlidersAddonFileName)));
            Assert.Equal(false, (bool?)(await Send("install", "Sliders Cli", "neural-sliders")).Result!["changed"]);

            var removed = await Send("uninstall", "Sliders Cli", "neural-sliders");
            Assert.True(removed.Ok, removed.Error?.Message);
            Assert.Equal(false, (bool?)removed.Result!["installed"]);
            Assert.False(File.Exists(Path.Combine(known.BinaryDirectory!, LinuxManagedComponentService.NeuralSlidersAddonFileName)));
        }
        finally { try { Directory.Delete(root, recursive: true); } catch (IOException) { } }
    }

    [Fact]
    public async Task Cli_NeuralRenderingVersionPins_AreChecked_AndAFailedInstallPutsThemBack()
    {
        UiLocalizationService.Apply("en-US");
        var root = Directory.CreateTempSubdirectory("rhi-nr-pins-").FullName;
        try
        {
            var game = WineGame(root, "Pins Cli");
            using var fx = await ViewModelFixture.StartAsync([game]);
            using var service = new ControlService(fx.Vm, SocketPath, run => run());
            var known = fx.Vm.Games.Single(row => row.Name == "Pins Cli").Game;

            var badDll = await Send("install", "Pins Cli", "neural-rendering", new() { ["nr-dll-version"] = "999.9" });
            Assert.Equal(ControlErrorCodes.Usage, badDll.Error!.Code);
            var badTag = await Send("install", "Pins Cli", "neural-rendering", new() { ["addon-version"] = "v1 ; rm" });
            Assert.Equal(ControlErrorCodes.Usage, badTag.Error!.Code);
            Assert.Null(fx.Managed.GetNeuralAddonVersionPin(known, ManagedComponentKind.GitcUplift));

            // Offline, so the install fails: the pin it named is put back (r1 S2), so a retry asks again.
            var failed = await Send("install", "Pins Cli", "neural-rendering", new() { ["method"] = "gitc-uplift", ["addon-version"] = "v2.0.0" });
            Assert.False(failed.Ok);
            Assert.Null(fx.Managed.GetNeuralAddonVersionPin(known, ManagedComponentKind.GitcUplift));
        }
        finally { try { Directory.Delete(root, recursive: true); } catch (IOException) { } }
    }

    // ── r1 S2: a pin that didn't land is put back ─────────────────────────────

    private async Task<(ViewModelFixture Fx, ControlService Service, DetectedGame Game, string Root)> PinsAsync(string name, bool upliftInstalled, bool withDlss = true)
    {
        UiLocalizationService.Apply("en-US");
        var root = Directory.CreateTempSubdirectory("rhi-nr-pins-").FullName;
        var game = WineGame(root, name);
        if (!withDlss)
        {
            File.Delete(Path.Combine(game.BinaryDirectory!, "nvngx_dlssg.dll"));
            File.Delete(Path.Combine(game.BinaryDirectory!, "sl.interposer.dll"));
        }
        var fx = await ViewModelFixture.StartAsync([game]);
        var service = new ControlService(fx.Vm, SocketPath, run => run());
        var known = fx.Vm.Games.Single(row => row.Name == name).Game;
        if (upliftInstalled)
            fx.Records.Upsert(new LinuxDeploymentRecord
            {
                GameKey = LinuxDeploymentRecordStore.GameKey(known), GameName = known.Name, Component = ManagedComponentKind.GitcUplift,
                BinaryDirectory = known.BinaryDirectory!, Version = "2.0.0", Files = []
            });
        return (fx, service, known, root);
    }

    [Fact]
    public async Task Cli_APinForARefusedInstall_IsPutBack()
    {
        var (fx, service, game, root) = await PinsAsync("Pins Refused", upliftInstalled: false, withDlss: false);
        try
        {
            // DLSS5 Tool needs the game's own DLSS: refused before anything changes, and the pin with it.
            var refused = await Send("install", "Pins Refused", "neural-rendering", new() { ["method"] = "dlss5-tool", ["addon-version"] = "renodx-dlss5-10.8.0" });
            Assert.Equal(ControlErrorCodes.Refused, refused.Error!.Code);
            Assert.Null(fx.Managed.GetNeuralAddonVersionPin(game, ManagedComponentKind.Dlss5Tool));
        }
        finally { service.Dispose(); fx.Dispose(); try { Directory.Delete(root, recursive: true); } catch (IOException) { } }
    }

    [Fact]
    public async Task Cli_APinWhoseSwapFails_IsPutBack_SoARetrySwapsAgain()
    {
        var (fx, service, game, root) = await PinsAsync("Pins Swap", upliftInstalled: true);
        try
        {
            var first = await Send("install", "Pins Swap", "neural-rendering", new() { ["addon-version"] = "v2.1.0" });
            Assert.False(first.Ok); // offline: Uplift's v2.1.0 can't be fetched
            Assert.Null(fx.Managed.GetNeuralAddonVersionPin(game, ManagedComponentKind.GitcUplift));

            var retry = await Send("install", "Pins Swap", "neural-rendering", new() { ["addon-version"] = "v2.1.0" });
            Assert.False(retry.Ok); // tried again, never "changed: false" over the old add-on
            Assert.Null(fx.Managed.GetNeuralAddonVersionPin(game, ManagedComponentKind.GitcUplift));
        }
        finally { service.Dispose(); fx.Dispose(); try { Directory.Delete(root, recursive: true); } catch (IOException) { } }
    }

    [Fact]
    public async Task Cli_BothPins_WhenTheAddonSwapFails_NeitherIsKept()
    {
        var (fx, service, game, root) = await PinsAsync("Pins Both", upliftInstalled: true);
        try
        {
            fx.Managed.SetNeuralRenderingDllVersionPin(game, "310.9.16");
            var reply = await Send("install", "Pins Both", "neural-rendering", new() { ["addon-version"] = "v2.1.0", ["nr-dll-version"] = "latest" });
            Assert.False(reply.Ok);
            Assert.Null(fx.Managed.GetNeuralAddonVersionPin(game, ManagedComponentKind.GitcUplift));
            Assert.Equal("310.9.16", fx.Managed.GetNeuralRenderingDllVersionPin(game)); // its swap never ran
        }
        finally { service.Dispose(); fx.Dispose(); try { Directory.Delete(root, recursive: true); } catch (IOException) { } }
    }

    [Fact]
    public async Task Cli_APinWhoseSwapIsCancelled_IsPutBack()
    {
        var (fx, service, game, root) = await PinsAsync("Pins Cancel", upliftInstalled: true);
        try
        {
            var hung = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            fx.HangWhen = request => // the swap's lookup of Uplift's releases stalls
            {
                if (!request.RequestUri!.AbsoluteUri.Contains("GITC-Uplift", StringComparison.OrdinalIgnoreCase)) return false;
                hung.TrySetResult();
                return true;
            };
            var send = Send("install", "Pins Cancel", "neural-rendering", new() { ["addon-version"] = "v2.1.0" });
            await hung.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal("v2.1.0", fx.Managed.GetNeuralAddonVersionPin(game, ManagedComponentKind.GitcUplift)); // saved while it runs
            fx.Vm.Operations.Cancel(); // the busy overlay's Cancel

            var reply = await send;
            Assert.False(reply.Ok);
            Assert.Null(fx.Managed.GetNeuralAddonVersionPin(game, ManagedComponentKind.GitcUplift));
        }
        finally { service.Dispose(); fx.Dispose(); try { Directory.Delete(root, recursive: true); } catch (IOException) { } }
    }

    // r2 S3: the add-on pin is saved, then saving the NR DLL pin fails (a full disk): no swap runs, and both pins are as
    // they were, so a retry swaps again.
    [Fact]
    public async Task Cli_TheSecondPinsSaveFails_BothPinsAreAsTheyWere()
    {
        var (fx, service, game, root) = await PinsAsync("Pins Disk", upliftInstalled: true);
        try
        {
            fx.Managed.SetNeuralRenderingDllVersionPin(game, "310.9.16");
            fx.Vm.ControlNrPinSaveFaultForTesting = which => { if (which == "dll") throw new IOException("disk full (test)"); };

            var reply = await Send("install", "Pins Disk", "neural-rendering", new() { ["addon-version"] = "v2.1.0", ["nr-dll-version"] = "latest" });

            Assert.False(reply.Ok);
            Assert.Null(fx.Managed.GetNeuralAddonVersionPin(game, ManagedComponentKind.GitcUplift));
            Assert.Equal("310.9.16", fx.Managed.GetNeuralRenderingDllVersionPin(game));
        }
        finally { service.Dispose(); fx.Dispose(); try { Directory.Delete(root, recursive: true); } catch (IOException) { } }
    }
}
