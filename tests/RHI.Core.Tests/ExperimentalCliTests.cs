using System.Text.Json.Nodes;
using RHI.CliProtocol;
using RHI.Core.Models;
using RHI.Desktop.Cli;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// w15/experimental round 3 (Sol S9): what an rhi-cli install accepted with <c>--force</c> (the manifest's warnings, the VAC
/// and other notices, URTI's notes) comes back in the success reply's <c>warnings</c>, for any component, without being
/// asked again; without <c>--force</c> it is still <c>needs_confirmation</c>.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class ExperimentalCliTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-exp-cli-").FullName;
    private readonly string _run = ShortTempDir.Create("ec-");
    private string SocketPath => Path.Combine(_run, "rhi-linux", ControlSocket.SocketFileName);

    public void Dispose()
    {
        foreach (var dir in new[] { _root, _run })
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    private async Task<ControlReply> Send(string command, string game, string component, Dictionary<string, string>? options = null)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var reply = await ControlSocketClient.RequestAsync(new ControlRequest(ControlPipe.ProtocolVersion, command, game, null, component, null, options),
            TimeSpan.FromSeconds(2), cts.Token, SocketPath);
        Assert.NotNull(reply);
        return reply!;
    }

    [Fact]
    public async Task ForcedInstall_ReturnsWhatItAccepted_AsWarnings_ForAnyComponent()
    {
        UiLocalizationService.Apply("en-US");
        var bin = Directory.CreateDirectory(Path.Combine(_root, "games", "Vac Hsf")).FullName;
        var exe = Path.Combine(bin, "Game.exe");
        PeArchitectureDetectorTests.WritePe(exe, 0x8664);
        var prefix = Directory.CreateDirectory(Path.Combine(_root, "prefixes", "Vac Hsf", "drive_c")).Parent!.FullName;
        var game = new DetectedGame { Name = "Vac Hsf", InstallPath = bin, BinaryDirectory = bin, ExecutablePath = exe, Runner = "Proton", Source = "Heroic",
            GraphicsApi = GraphicsApi.DirectX12, PrefixPath = prefix, UserGraphicsApiOverride = GraphicsApi.DirectX12 };
        File.WriteAllText(Path.Combine(bin, "ReShade.ini"), "[GENERAL]\nEffectSearchPaths=.\\reshade-shaders\\Shaders\\**\n");
        var hsfServer = new HsfDeploymentServiceTests.HsfServer(false);
        hsfServer.Publish("0.9.8.8", helperBytes: "helper 0.9.8.8");
        using var hsf = new HttpMessageInvoker(hsfServer);
        using var fx = await ViewModelFixture.StartAsync([game], httpResponse: request =>
            hsf.SendAsync(request, CancellationToken.None).GetAwaiter().GetResult() is { IsSuccessStatusCode: true } ok ? ok : null);
        using var service = new ControlService(fx.Vm, SocketPath, run => run());
        var listed = fx.Vm.AllLibraryGames.Single();
        listed.Vac = GameVacStatus.Yes;
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(listed), GameName = listed.Name, Component = ManagedComponentKind.ReShade,
            BinaryDirectory = bin, Version = "6.9.0", Files = [new LinuxDeployedFile { Path = Path.Combine(bin, "dxgi.dll") }]
        });

        var asked = await Send("install", "Vac Hsf", "HSF");
        Assert.Equal(ControlErrorCodes.NeedsConfirmation, asked.Error!.Code); // without --force: still asked

        var forced = await Send("install", "Vac Hsf", "HSF", new() { ["force"] = "true" });

        Assert.True(forced.Ok, forced.Error?.Code + ": " + forced.Error?.Message);
        var warnings = forced.Result!["warnings"]!.AsArray().Select(w => w!.GetValue<string>()).ToArray();
        Assert.Contains(warnings, w => w.Contains("Valve Anti-Cheat", StringComparison.Ordinal));
        Assert.NotNull(fx.Records.Find(listed, ManagedComponentKind.Hsf));
    }

    /// <summary>URTI's notes (an AMD / unknown card, HSF in the game) are among what a forced install accepts, so they reach the reply.</summary>
    [Fact]
    public async Task UrtisNotes_AreAcceptedUnderForce_AndRecordedForTheReply()
    {
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        var game = fx.Game("Urti Force");
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.Hsf,
            BinaryDirectory = game.BinaryDirectory!, Version = "0.12", Files = []
        });
        fx.Managed.Urti!.DisplayVendors = () => ["0x1002"]; // an AMD card: RHI can't read its ray tracing

        using var scope = ControlPromptScope.Begin(force: true);
        var (accepted, _) = await fx.Vm.ConfirmComponentInstallAsync(game, ManagedComponentKind.Urti, "URTI", [], OptiScalerVariant.Stable);

        Assert.True(accepted);
        Assert.Contains(scope.Asked, a => a.Contains(UrtiDeploymentService.CardUnknownNote.Trim(), StringComparison.Ordinal));
        Assert.Contains(scope.Asked, a => a.Contains(UrtiDeploymentService.HsfClashNote.Trim(), StringComparison.Ordinal));
        Assert.Equal(scope.Asked, MainWindowViewModel.ControlWarnings(scope));
    }
}
