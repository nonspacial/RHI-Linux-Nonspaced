using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// w15/nr-optiscaler (#369, upstream 2.9.6.4 c988a673 / dd763b40, 2.9.6.6 0469eed7): the Neural Rendering section's method —
/// GITC Uplift where nothing is chosen or installed; the DX11 Bridge no longer offered but removed cleanly where it is
/// installed — and DLSS 5 Neural Sliders on and off beside every 64-bit method, updated, and taken out with the method.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class NeuralRenderingMethodTests
{
    private const string SlidersUrl = "https://github.com/speedlemur/dlss5-neural-sliders/releases/download/v0.2/renodx-dlss5sliders.addon64";
    private const string SlidersUrl3 = "https://github.com/speedlemur/dlss5-neural-sliders/releases/download/v0.3/renodx-dlss5sliders.addon64";

    private sealed class SlidersRelease
    {
        public string Tag = "v0.2";
        public byte[] Addon = CacheForeignFileRejectionTests.Pe(0x8664, 64 * 1024, 9);
        public string Url => Tag == "v0.2" ? SlidersUrl : SlidersUrl3;

        public HttpResponseMessage? Answer(HttpRequestMessage request)
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url == LinuxManagedComponentService.NeuralSlidersReleasesApi)
                return Json(JsonSerializer.Serialize(new[]
                {
                    new { tag_name = Tag, draft = false, prerelease = false, assets = new[]
                    {
                        new { name = LinuxManagedComponentService.NeuralSlidersAddonFileName, browser_download_url = Url,
                              digest = "sha256:" + Convert.ToHexString(SHA256.HashData(Addon)).ToLowerInvariant() }
                    } }
                }));
            return url == Url ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Addon) } : null;
        }

        private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    // A DirectX 12 game with ReShade beside it (the add-on's folder), 64-bit unless asked otherwise.
    private static DetectedGame Game(ViewModelFixture fx, string name, ushort machine = 0x8664)
    {
        var game = MfgUpdateAllTests.StreamlineGame(fx.Root, name);
        File.WriteAllBytes(game.ExecutablePath!, CacheForeignFileRejectionTests.Pe(machine, 64 * 1024, 0x11));
        var reShade = CacheForeignFileRejectionTests.Pe(0x8664, 2 * 1024 * 1024, 3);
        Encoding.ASCII.GetBytes("ReShade reshade.me crosire").CopyTo(reShade, 1024);
        File.WriteAllBytes(Path.Combine(game.BinaryDirectory!, "dxgi.dll"), reShade);
        return game;
    }

    // A method's record (the section reads only that a method is installed).
    private static void Seed(ViewModelFixture fx, DetectedGame game, ManagedComponentKind kind, string? file = null)
    {
        var files = new List<LinuxDeployedFile>();
        if (file is not null)
        {
            var path = Path.Combine(game.BinaryDirectory!, file);
            File.WriteAllBytes(path, CacheForeignFileRejectionTests.Pe(0x8664, 64 * 1024, 7));
            files.Add(new LinuxDeployedFile { Path = path, Sha256 = FileHash.Sha256Hex(path) });
        }
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = kind,
            BinaryDirectory = game.BinaryDirectory!, Version = "1.0", Files = files
        });
    }

    [Theory]
    [InlineData(0x8664, GraphicsApi.DirectX12, true)]
    [InlineData(0x8664, GraphicsApi.DirectX11, true)]
    [InlineData(0x8664, GraphicsApi.OpenGL, false)]
    [InlineData(0x8664, GraphicsApi.DirectX9, false)]
    [InlineData(0x014C, GraphicsApi.DirectX11, false)]
    public async Task GitcUplift_IsTheMethod_WhereNothingIsChosenOrInstalled_AndFirstInTheList(ushort machine, GraphicsApi api, bool withDlss)
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var game = Game(fx, $"Default {machine} {api} {withDlss}", machine);
        game.GraphicsApi = api;
        if (!withDlss) File.Delete(Path.Combine(game.BinaryDirectory!, "nvngx_dlssg.dll"));

        Assert.Equal(ManagedComponentKind.GitcUplift, fx.Managed.SelectedNeuralRenderingMethod(game));
        Assert.Equal(ManagedComponentKind.GitcUplift, fx.Managed.NeuralRenderingMethodsFor(game)[0]);
        Assert.Equal([ManagedComponentKind.GitcUplift, ManagedComponentKind.ShortFuse, ManagedComponentKind.Dlss5Tool, ManagedComponentKind.Dlss5Feeder],
            fx.Managed.NeuralRenderingMethodsFor(game));
    }

    [Fact]
    public async Task AMethodChosenOrInstalled_IsKept_AndAChoiceWinsOverTheInstalledOne()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var installed = Game(fx, "Installed ShortFuse");
        Seed(fx, installed, ManagedComponentKind.ShortFuse);
        var chosen = Game(fx, "Chose Feeder");

        Assert.Equal(ManagedComponentKind.ShortFuse, fx.Managed.SelectedNeuralRenderingMethod(installed));
        fx.Managed.SetSelectedNeuralRenderingMethod(chosen, ManagedComponentKind.Dlss5Feeder);
        Assert.Equal(ManagedComponentKind.Dlss5Feeder, fx.Managed.SelectedNeuralRenderingMethod(chosen));
        fx.Managed.SetSelectedNeuralRenderingMethod(installed, ManagedComponentKind.GitcUplift); // a card picked, not installed yet
        Assert.Equal(ManagedComponentKind.GitcUplift, fx.Managed.SelectedNeuralRenderingMethod(installed));
        Assert.Equal(ManagedComponentKind.ShortFuse, fx.Managed.InstalledNeuralRenderingMethod(installed));
    }

    [Fact]
    public async Task TheDx11Bridge_IsNotOffered_ItsInstallIsRefused_AndItsRowIsHidden()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var game = Game(fx, "No Bridge");
        game.GraphicsApi = GraphicsApi.DirectX11;

        Assert.DoesNotContain(ManagedComponentKind.Dlss5Dx11Bridge, fx.Managed.NeuralRenderingMethodsFor(game));
        Assert.Throws<ArgumentOutOfRangeException>(() => fx.Managed.SetSelectedNeuralRenderingMethod(game, ManagedComponentKind.Dlss5Dx11Bridge));
        var install = await fx.Managed.InstallAsync(game, ManagedComponentKind.Dlss5Dx11Bridge, []);
        Assert.False(install.Success);
        Assert.Equal(LinuxManagedComponentService.BridgeRetiredMessage, install.Message);
        Assert.False(File.Exists(Path.Combine(game.BinaryDirectory!, "dlss5-bridge.addon64")));
        var row = MfgUpdateAllTests.Row(fx, game, ManagedComponentKind.Dlss5Dx11Bridge);
        Assert.False(ComponentRowViewModel.IsShown(row));
    }

    [Fact]
    public async Task AnInstalledDx11Bridge_IsStillListedAndShown_AndItsRemovalLeavesNothingBehind()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var game = Game(fx, "Has Bridge");
        game.GraphicsApi = GraphicsApi.DirectX11;
        Seed(fx, game, ManagedComponentKind.Dlss5Dx11Bridge, "dlss5-bridge.addon64");
        var before = Directory.GetFiles(game.BinaryDirectory!).Where(f => !f.EndsWith("dlss5-bridge.addon64", StringComparison.Ordinal)).Order().ToArray();

        Assert.Equal(ManagedComponentKind.Dlss5Dx11Bridge, fx.Managed.NeuralRenderingMethodsFor(game)[^1]);
        Assert.Equal(ManagedComponentKind.Dlss5Dx11Bridge, fx.Managed.SelectedNeuralRenderingMethod(game));
        Assert.True(ComponentRowViewModel.IsShown(MfgUpdateAllTests.Row(fx, game, ManagedComponentKind.Dlss5Dx11Bridge)));

        var removed = await fx.Managed.RemoveAsync(game, ManagedComponentKind.Dlss5Dx11Bridge);

        Assert.True(removed.Success, removed.Message);
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.Dlss5Dx11Bridge));
        Assert.Equal(before, Directory.GetFiles(game.BinaryDirectory!).Order().ToArray());
        Assert.Equal(ManagedComponentKind.GitcUplift, fx.Managed.SelectedNeuralRenderingMethod(game)); // back to the default
        Assert.DoesNotContain(ManagedComponentKind.Dlss5Dx11Bridge, fx.Managed.NeuralRenderingMethodsFor(game));
    }

    [Theory]
    [InlineData(ManagedComponentKind.GitcUplift)]
    [InlineData(ManagedComponentKind.ShortFuse)]
    [InlineData(ManagedComponentKind.Dlss5Tool)]
    [InlineData(ManagedComponentKind.Dlss5Feeder)]
    [InlineData(ManagedComponentKind.Dlss5Dx11Bridge)]
    public async Task NeuralSliders_OnAndOff_BesideEvery64BitMethod_LeavesTheFolderAsItWas(ManagedComponentKind method)
    {
        var release = new SlidersRelease();
        using var fx = await ViewModelFixture.StartAsync([], httpResponse: release.Answer);
        var game = Game(fx, "Sliders " + method);
        Assert.Equal(LinuxManagedComponentService.NeuralSlidersNeedsMethodMessage, fx.Managed.NeuralSlidersRefusal(game));
        Assert.False((await fx.Managed.SetNeuralSlidersAsync(game, true)).Success); // no method yet: nothing installed
        Seed(fx, game, method);
        var before = Directory.GetFiles(game.BinaryDirectory!, "*", SearchOption.AllDirectories).Order().ToArray();

        var on = await fx.Managed.SetNeuralSlidersAsync(game, true);

        Assert.True(on.Success, on.Message);
        var addon = Path.Combine(game.BinaryDirectory!, LinuxManagedComponentService.NeuralSlidersAddonFileName);
        Assert.Equal(release.Addon, File.ReadAllBytes(addon));
        Assert.True(fx.Managed.NeuralSlidersInstalled(game));

        var off = await fx.Managed.SetNeuralSlidersAsync(game, false);

        Assert.True(off.Success, off.Message);
        Assert.False(fx.Managed.NeuralSlidersInstalled(game));
        Assert.Equal(before, Directory.GetFiles(game.BinaryDirectory!, "*", SearchOption.AllDirectories).Order().ToArray());
    }

    [Fact]
    public async Task NeuralSliders_IsRefusedOnA32BitGame()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var game = Game(fx, "Sliders x86", 0x014C);
        Seed(fx, game, ManagedComponentKind.GitcUplift);

        Assert.Equal(LinuxManagedComponentService.NeuralSlidersNeeds64BitMessage, fx.Managed.NeuralSlidersRefusal(game));
        var on = await fx.Managed.SetNeuralSlidersAsync(game, true);
        Assert.False(on.Success);
        Assert.False(File.Exists(Path.Combine(game.BinaryDirectory!, LinuxManagedComponentService.NeuralSlidersAddonFileName)));
    }

    [Fact]
    public async Task NeuralSliders_IsUpdatedByUpdateAll_AndGoesFirstWhenTheMethodIsRemoved()
    {
        var release = new SlidersRelease();
        using var fx = await ViewModelFixture.StartAsync([], httpResponse: release.Answer);
        var game = Game(fx, "Sliders update");
        game.GraphicsApi = GraphicsApi.DirectX11;
        Seed(fx, game, ManagedComponentKind.Dlss5Dx11Bridge, "dlss5-bridge.addon64");
        Assert.True((await fx.Managed.SetNeuralSlidersAsync(game, true)).Success);
        Assert.False((await fx.Managed.CheckManagedUpdateAsync(game, ManagedComponentKind.NeuralSliders, [])).UpdateAvailable);

        release.Tag = "v0.3";
        release.Addon = CacheForeignFileRejectionTests.Pe(0x8664, 64 * 1024, 21);
        var check = await fx.Managed.CheckManagedUpdateAsync(game, ManagedComponentKind.NeuralSliders, []);
        Assert.True(check.UpdateAvailable, check.Message);
        Assert.Contains(ManagedComponentKind.NeuralSliders, LinuxUpdateAllService.SupportedComponents);
        var updated = await fx.Managed.UpdateManagedAsync(game, ManagedComponentKind.NeuralSliders, []);
        Assert.True(updated.Success, updated.Message);
        var addon = Path.Combine(game.BinaryDirectory!, LinuxManagedComponentService.NeuralSlidersAddonFileName);
        Assert.Equal(release.Addon, File.ReadAllBytes(addon));
        Assert.EndsWith("0.3", fx.Records.Find(game, ManagedComponentKind.NeuralSliders)!.Version);

        // Upstream's method removal takes Neural Sliders out first.
        var removed = await fx.Managed.RemoveAsync(game, ManagedComponentKind.Dlss5Dx11Bridge);

        Assert.True(removed.Success, removed.Message);
        Assert.False(File.Exists(addon));
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.NeuralSliders));
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.Dlss5Dx11Bridge));
    }

    // w15 merge with lane library (#341): Uninstall game removes every component through its own removal, its pre-check
    // (a dry run of the same removals) first. Neural Sliders goes before its Neural Rendering method, and the pre-check sees
    // Neural Sliders' own refusal: then nothing is removed.
    [Fact]
    public async Task UninstallGame_RemovesNeuralSlidersThenGitcUplift_AndItsPreCheckSeesTheSlidersRefusal()
    {
        var release = new SlidersRelease();
        using var fx = await ViewModelFixture.StartAsync([], httpResponse: release.Answer);
        var game = Game(fx, "Sliders uninstall");
        Seed(fx, game, ManagedComponentKind.GitcUplift, "GITC_Uplift.addon64");
        Assert.True((await fx.Managed.SetNeuralSlidersAsync(game, true)).Success);
        var addon = Path.Combine(game.BinaryDirectory!, LinuxManagedComponentService.NeuralSlidersAddonFileName);
        var uplift = Path.Combine(game.BinaryDirectory!, "GITC_Uplift.addon64");
        Assert.Equal([ManagedComponentKind.NeuralSliders, ManagedComponentKind.GitcUplift], fx.Managed.RemovableComponents(game));

        // The user replaced RHI's Neural Sliders add-on: its removal refuses, so the pre-check names it and nothing changes.
        File.WriteAllBytes(addon, CacheForeignFileRejectionTests.Pe(0x8664, 64 * 1024, 99));
        var ledger = File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json"));
        var blockers = await fx.Managed.RemovalBlockersAsync(game);
        Assert.Contains(blockers, b => b.Component == ManagedComponentKind.NeuralSliders && b.Reason.Length > 0);
        Assert.Equal(ledger, File.ReadAllText(Path.Combine(fx.DataDir, "deployments.json")));
        Assert.True(File.Exists(uplift));

        File.WriteAllBytes(addon, release.Addon); // RHI's copy again
        Assert.Empty(await fx.Managed.RemovalBlockersAsync(game)); // the dry run hides Neural Sliders before GITC Uplift asks

        var removed = await fx.Managed.RemoveAllComponentsAsync(game, stopAtFirstRefusal: true);

        Assert.True(removed.Success, string.Join("; ", removed.Kept.Select(k => k.Component + ": " + k.Reason)));
        Assert.Equal([ManagedComponentKind.NeuralSliders, ManagedComponentKind.GitcUplift], removed.Removed);
        Assert.False(File.Exists(addon));
        Assert.False(File.Exists(uplift));
        Assert.Empty(fx.Records.FindAll(game));
    }

    [Fact]
    public async Task NeuralSliders_TheReShadeAddonManager_LeavesItToTheNeuralRenderingSection()
    {
        Assert.True(ReShadeAddonManagerService.IsReservedCustomFileName(LinuxManagedComponentService.NeuralSlidersAddonFileName));
        using var fx = await ViewModelFixture.StartAsync([]);
        var game = Game(fx, "Sliders external");
        Seed(fx, game, ManagedComponentKind.GitcUplift);
        var foreign = Path.Combine(game.BinaryDirectory!, LinuxManagedComponentService.NeuralSlidersAddonFileName);
        File.WriteAllBytes(foreign, CacheForeignFileRejectionTests.Pe(0x8664, 64 * 1024, 5)); // the user's own copy

        var on = await fx.Managed.SetNeuralSlidersAsync(game, true);

        Assert.False(on.Success); // RHI does not take over a copy it did not install
        Assert.True(File.Exists(foreign));
    }

    // r1 R5: a Neural Sliders removal that says it worked but leaves its record refuses the method's removal once, with a
    // reason, instead of trying again for ever.
    [Fact]
    public async Task AMethodsRemoval_WhoseNeuralSlidersRecordSurvives_IsRefusedOnce()
    {
        var release = new SlidersRelease();
        using var fx = await ViewModelFixture.StartAsync([], httpResponse: release.Answer);
        var game = Game(fx, "Sliders stuck");
        game.GraphicsApi = GraphicsApi.DirectX11;
        Seed(fx, game, ManagedComponentKind.Dlss5Dx11Bridge, "dlss5-bridge.addon64");
        Assert.True((await fx.Managed.SetNeuralSlidersAsync(game, true)).Success);
        var calls = 0;
        fx.Managed.RemoveNeuralSlidersForTesting = (_, _) => { calls++; return Task.FromResult(ComponentOperationResult.Ok("removed (test)")); };

        var removed = await fx.Managed.RemoveAsync(game, ManagedComponentKind.Dlss5Dx11Bridge).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.False(removed.Success);
        Assert.StartsWith(LinuxManagedComponentService.NeuralSlidersRemoveFirstFailedPrefix, removed.Message);
        Assert.Equal(1, calls);
        Assert.NotNull(fx.Records.Find(game, ManagedComponentKind.Dlss5Dx11Bridge)); // the method stays
    }
}
