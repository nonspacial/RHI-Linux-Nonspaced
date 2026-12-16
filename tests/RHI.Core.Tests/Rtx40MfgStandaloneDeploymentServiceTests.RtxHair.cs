using System.Net;
using System.Text;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #362 (upstream 2.9.6.x Rtx40MfgService.RtxHair, Universal MFG Unlocker 1.7.1): Microsoft's dxcompiler.dll and dxil.dll
/// beside a DirectX 12 game on an RTX 30/40 card (or an unknown one), from the DirectX Shader Compiler release checked
/// against GitHub's digest, placed with the mod and removed with it; the game's own copies and RTX 50 / RTX 20 / Vulkan
/// games get none; the ⚙'s RTX Hair On/Off writes RTXMFG.RtxHair.ini.
/// </summary>
public sealed partial class Rtx40MfgStandaloneDeploymentServiceTests
{
    private const string DxcZipUrl = "https://github.com/microsoft/DirectXShaderCompiler/releases/download/v1.10.2611/dxc_2026_11_26.zip";

    private sealed class DxcHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public byte[] Zip { get; } = CreateZip(("bin/x64/dxcompiler.dll", CreatePe(0x8664, 64 * 1024, 0x71)), ("bin/x64/dxil.dll", CreatePe(0x8664, 64 * 1024, 0x72)),
            ("bin/x86/dxil.dll", CreatePe(0x014C, 64 * 1024, 0x73)));
        public bool NoDigest { get; set; }
        public int ApiRequests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            if (url == Rtx40MfgStandaloneDeploymentService.DxcReleasesApiUrl)
            {
                ApiRequests++;
                var digest = NoDigest ? "" : $",\"digest\":\"sha256:{Sha256(Zip)}\"";
                var json = $$"""{"tag_name":"v1.10.2611","assets":[{"name":"linux_dxc_2026_11_25.x86_x64.tar.gz","browser_download_url":"https://github.com/x/y.tar.gz"},{"name":"dxc_2026_11_26.zip","browser_download_url":"{{DxcZipUrl}}"{{digest}}}]}""";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json"), RequestMessage = request });
            }
            if (url == DxcZipUrl)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Zip), RequestMessage = request });
            return base.SendAsync(request, cancellationToken);
        }
    }

    private (GameFixture Fixture, LinuxDeploymentRecordStore Records, Rtx40MfgStandaloneDeploymentService Service, DxcHandler Dxc, Rtx40Handler Mod) RtxHairSetup(
        string name, GraphicsApi api, RtxGeneration card)
    {
        var fixture = CreateGame(name, 0x8664, api);
        var mod = Rtx40Handler.WithVersions(("1.7.0", CreateZip(("MFGUnlocker.dll", CreatePe(0x8664, 512 * 1024, 0x4D)))),
            ("1.7.1", CreateZip(("MFGUnlocker.dll", CreatePe(0x8664, 512 * 1024, 0x4E)))));
        mod.Prefixes["1.7.0"] = "MFGUnlocker-";
        mod.Prefixes["1.7.1"] = "MFGUnlocker-";
        mod.ActiveVersion = "1.7.0";
        var dxc = new DxcHandler(mod);
        var records = new LinuxDeploymentRecordStore(Path.Combine(fixture.Root, "deployments.json"));
        var service = CreateService(fixture, new HttpClient(dxc), records);
        service.CardGeneration = () => card;
        return (fixture, records, service, dxc, mod);
    }

    [Fact]
    public async Task RtxHair_Dx12OnRtx40_GetsMicrosoftsFiles_WithTheMod_AndRemovalTakesThem()
    {
        var (fixture, records, service, _, _) = RtxHairSetup("hair", GraphicsApi.DirectX12, RtxGeneration.Rtx40);
        using var _f = fixture;

        var install = await service.InstallAsync(fixture.Game, "winmm.dll");

        Assert.True(install.Success, install.Message);
        Assert.Contains(Rtx40MfgStandaloneDeploymentService.RtxHairAddedPrefix + "v1.10.2611", install.Message, StringComparison.Ordinal);
        Assert.Equal(CreatePe(0x8664, 64 * 1024, 0x71), File.ReadAllBytes(Path.Combine(fixture.Bin, "dxcompiler.dll")));
        Assert.Equal(CreatePe(0x8664, 64 * 1024, 0x72), File.ReadAllBytes(Path.Combine(fixture.Bin, "dxil.dll"))); // bin/x64, not x86
        var record = records.Find(fixture.Game, ManagedComponentKind.Rtx40MfgStandalone)!;
        Assert.Equal(["dxcompiler.dll", "dxil.dll"], Rtx40MfgStandaloneDeploymentService.RtxHairNames(record));
        var status = service.ReadRtxHairStatus(fixture.Game)!;
        Assert.Contains(ComponentDialogLine.Plain(UiLocalizationService.Format("Umfg.RtxHairInstalled", " (v1.10.2611)")),
            ProxyComponentDialogViewModel.UniversalMfgRtxHairLines(status, installed: true));

        var removed = await service.RemoveAsync(fixture.Game);

        Assert.True(removed.Success, removed.Message);
        Assert.False(File.Exists(Path.Combine(fixture.Bin, "dxcompiler.dll")));
        Assert.False(File.Exists(Path.Combine(fixture.Bin, "dxil.dll")));
    }

    [Theory]
    [InlineData(GraphicsApi.DirectX12, RtxGeneration.Rtx50)]
    [InlineData(GraphicsApi.DirectX12, RtxGeneration.Rtx20)]
    [InlineData(GraphicsApi.Vulkan, RtxGeneration.Rtx40)]
    public async Task RtxHair_NoFiles_ForRtx50_Rtx20_OrAVulkanGame(GraphicsApi api, RtxGeneration card)
    {
        var (fixture, _, service, dxc, _) = RtxHairSetup("no-hair", api, card);
        using var _f = fixture;

        var install = await service.InstallAsync(fixture.Game, "winmm.dll");

        Assert.True(install.Success, install.Message);
        Assert.DoesNotContain("DirectX Shader Compiler", install.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(fixture.Bin, "dxcompiler.dll")));
        Assert.Equal(0, dxc.ApiRequests);
    }

    [Fact]
    public async Task RtxHair_TheGamesOwnCopies_Stay_AndARefusedDigest_NeverStopsTheMod()
    {
        var (fixture, records, service, dxc, _) = RtxHairSetup("own", GraphicsApi.DirectX12, RtxGeneration.Unknown);
        using var _f = fixture;
        File.WriteAllBytes(Path.Combine(fixture.Bin, "dxil.dll"), [5, 5, 5]); // the game's own

        var install = await service.InstallAsync(fixture.Game, "winmm.dll");

        Assert.True(install.Success, install.Message);
        Assert.Contains(Rtx40MfgStandaloneDeploymentService.RtxHairGameCopiesKeptPrefix + Path.Combine(fixture.Bin, "dxil.dll"), install.Message, StringComparison.Ordinal);
        Assert.Equal([5, 5, 5], File.ReadAllBytes(Path.Combine(fixture.Bin, "dxil.dll")));
        Assert.True(File.Exists(Path.Combine(fixture.Bin, "dxcompiler.dll")));
        Assert.True((await service.RemoveAsync(fixture.Game)).Success);
        Assert.Equal([5, 5, 5], File.ReadAllBytes(Path.Combine(fixture.Bin, "dxil.dll"))); // still the game's
        Assert.False(File.Exists(Path.Combine(fixture.Bin, "dxcompiler.dll")));

        dxc.NoDigest = true;
        File.Delete(Path.Combine(fixture.Bin, "dxil.dll"));
        foreach (var cached in Directory.EnumerateFiles(Path.Combine(fixture.Root, "cache", "dxc"), "*", SearchOption.AllDirectories)) File.Delete(cached);
        var refused = await service.InstallAsync(fixture.Game, "winmm.dll");
        Assert.True(refused.Success, refused.Message);
        Assert.Contains(Rtx40MfgStandaloneDeploymentService.RtxHairNotAddedPrefix + Rtx40MfgStandaloneDeploymentService.RtxHairNoDigestMessage, refused.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(fixture.Bin, "dxcompiler.dll")));
        Assert.False(records.Find(fixture.Game, ManagedComponentKind.Rtx40MfgStandalone)!.Metadata.ContainsKey(Rtx40MfgStandaloneDeploymentService.MetaRtxHairVersion));

        // An install without them (refused, or from before #362) gets them with Update, even when the mod is current.
        dxc.NoDigest = false;
        var update = await service.UpdateAsync(fixture.Game);
        Assert.True(update.Success, update.Message);
        Assert.Contains(Rtx40MfgStandaloneDeploymentService.RtxHairAddedPrefix, update.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(fixture.Bin, "dxil.dll")));
    }

    [Fact]
    public async Task RtxHair_OnOff_WritesTheModsIni_AndAnUpdateKeepsIt()
    {
        var (fixture, records, service, _, mod) = RtxHairSetup("toggle", GraphicsApi.DirectX12, RtxGeneration.Rtx30);
        using var _f = fixture;
        Assert.True((await service.InstallAsync(fixture.Game, "winmm.dll")).Success);
        var section = ProxyComponentDialogViewModel.UniversalMfgRtxHairSection(service.ReadRtxHairStatus(fixture.Game)!,
            on => { Rtx40MfgStandaloneDeploymentService.WriteRtxHairOn(fixture.Bin, on); return ComponentOperationResult.Ok(""); });
        var row = section.Rows.Single();
        Assert.Equal(0, row.SelectedIndex); // the mod's default: on

        row.SelectedIndex = 1;
        var ini = Path.Combine(fixture.Bin, Rtx40MfgStandaloneDeploymentService.RtxHairIniName);
        Assert.Contains("Universal=0", File.ReadAllText(ini), StringComparison.Ordinal);
        Assert.False(Rtx40MfgStandaloneDeploymentService.IsRtxHairOn(fixture.Bin));

        mod.ActiveVersion = "1.7.1";
        Assert.True((await service.UpdateAsync(fixture.Game)).Success);
        Assert.False(Rtx40MfgStandaloneDeploymentService.IsRtxHairOn(fixture.Bin)); // the player's setting stays

        row.SelectedIndex = 0;
        Assert.True(Rtx40MfgStandaloneDeploymentService.IsRtxHairOn(fixture.Bin));
        Assert.DoesNotContain("Universal", File.ReadAllText(ini), StringComparison.Ordinal);
        Assert.Equal("1.7.1", records.Find(fixture.Game, ManagedComponentKind.Rtx40MfgStandalone)!.Version);
    }

    // Upstream 2.9.6.10 b2e1cc3c: with RHI's HSF in the game the ⚙ says HSF 0.12 unlocks the cards itself and, in a 64-bit
    // game, that in DirectX 12 games with HSF the mod only loads as version.dll.
    [Fact]
    public void UsedWithHsf_TheCogSaysHsf012UnlocksItself_AndVersionDllIn64BitGames()
    {
        using var fixture = CreateGame("with-hsf", 0x8664, GraphicsApi.DirectX12);
        var records = new LinuxDeploymentRecordStore(Path.Combine(fixture.Root, "deployments.json"));
        var service = CreateService(fixture, new HttpClient(new DxcHandler(new HttpClientHandler())), records);
        Assert.False(service.Status(fixture.Game).HsfInstalled);
        Assert.DoesNotContain(ComponentDialogLine.Heading(UiLocalizationService.Text("Umfg.UsedWithHsf")),
            ProxyComponentDialogViewModel.UniversalMfgLines(service.Status(fixture.Game), installed: false));

        records.Upsert(new LinuxDeploymentRecord { GameKey = LinuxDeploymentRecordStore.GameKey(fixture.Game), GameName = fixture.Game.Name,
            Component = ManagedComponentKind.Hsf, BinaryDirectory = fixture.Bin, Version = "0.12" });
        var status = service.Status(fixture.Game);
        var lines = ProxyComponentDialogViewModel.UniversalMfgLines(status, installed: false);

        Assert.True(status.HsfInstalled);
        Assert.Contains(ComponentDialogLine.Heading(UiLocalizationService.Text("Umfg.UsedWithHsf")), lines);
        Assert.Contains(ComponentDialogLine.Plain(UiLocalizationService.Text("Umfg.HsfUnlocksItself")), lines);
        Assert.Contains(ComponentDialogLine.Plain(UiLocalizationService.Text("Umfg.HsfVersionDll")), lines);
        Assert.DoesNotContain(ComponentDialogLine.Plain(UiLocalizationService.Text("Umfg.HsfVersionDll")),
            ProxyComponentDialogViewModel.UniversalMfgLines(status with { Is32Bit = true }, installed: false));
    }

    // Sol r1 S4: moving into OptiScaler's plugins folder and back keeps every file the record owns besides the proxy (the
    // RTX Hair DLLs, the RTX Hair settings file), so removal still takes them.
    [Fact]
    public async Task RtxHairFiles_StayOwned_ThroughTheMovesIntoAndOutOfOptiScaler()
    {
        var (fixture, records, service, _, _) = RtxHairSetup("hair-moves", GraphicsApi.DirectX12, RtxGeneration.Rtx40);
        using var _f = fixture;
        Assert.True((await service.InstallAsync(fixture.Game, "winmm.dll")).Success);
        AddOptiScaler(records, fixture, OptiScalerVariant.Nightly);

        Assert.Equal(Rtx40MfgStandaloneDeploymentService.MovedIntoOptiScalerMessage, await service.MoveIntoOptiScalerAsync(fixture.Game));
        Assert.Contains(records.Find(fixture.Game, ManagedComponentKind.Rtx40MfgStandalone)!.Files, f => Path.GetFileName(f.Path) == "dxil.dll");
        records.Remove(fixture.Game, ManagedComponentKind.OptiScaler);
        Assert.StartsWith(Rtx40MfgStandaloneDeploymentService.MovedOutOfOptiScalerPrefix, await service.MoveOutOfOptiScalerAsync(fixture.Game), StringComparison.Ordinal);

        Assert.True((await service.RemoveAsync(fixture.Game)).Success);
        Assert.False(File.Exists(Path.Combine(fixture.Bin, "dxcompiler.dll")));
        Assert.False(File.Exists(Path.Combine(fixture.Bin, "dxil.dll")));
    }

    // Sol r1 S6: in Cyberpunk 2077 the move out of OptiScaler never lands on version.dll (Cyber Engine Tweaks) or winmm.dll
    // (RED4ext).
    [Fact]
    public async Task MovingOutOfOptiScaler_InCyberpunk_AvoidsTheReservedNames()
    {
        using var fixture = CreateGame("cyberpunk-move", 0x8664, GraphicsApi.DirectX12);
        fixture.Game.Name = "Cyberpunk 2077";
        using var http = new HttpClient(Release());
        var records = new LinuxDeploymentRecordStore(Path.Combine(fixture.Root, "deployments.json"));
        var service = CreateUnlocker(fixture, http, records, null);
        AddOptiScaler(records, fixture, OptiScalerVariant.Nightly);
        Assert.True((await service.InstallAsync(fixture.Game, "dinput8.dll")).Success); // into the plugins folder
        Assert.True(service.Status(fixture.Game).AsPlugin);
        records.Remove(fixture.Game, ManagedComponentKind.OptiScaler);

        var movedOut = await service.MoveOutOfOptiScalerAsync(fixture.Game);

        Assert.StartsWith(Rtx40MfgStandaloneDeploymentService.MovedOutOfOptiScalerPrefix, movedOut, StringComparison.Ordinal);
        var name = service.Status(fixture.Game).InstalledAs;
        Assert.NotNull(name);
        Assert.DoesNotContain(name, new[] { "version.dll", "winmm.dll" }, StringComparer.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(fixture.Bin, "version.dll")));
        Assert.False(File.Exists(Path.Combine(fixture.Bin, "winmm.dll")));
    }

    // Code review R2 (upstream DetailPanelBuilder.Extras.FrameGen): beside RHI's stable OptiScaler (0.9) a proxy install warns
    // that the mod doesn't support it; a plugin install says where the mod's menu is with a recent OptiScaler nightly.
    [Fact]
    public async Task TheCog_WarnsBesideStableOptiScaler_AndNamesTheMfgUnlockerTabAsAPlugin()
    {
        using var fixture = CreateGame("stable-os", 0x8664, GraphicsApi.DirectX12);
        using var http = new HttpClient(Release());
        var records = new LinuxDeploymentRecordStore(Path.Combine(fixture.Root, "deployments.json"));
        var service = CreateUnlocker(fixture, http, records, null);
        Assert.True((await service.InstallAsync(fixture.Game, "winmm.dll")).Success);
        var warning = ComponentDialogLine.Warning(UiLocalizationService.Text("Umfg.StableOptiScaler"));
        Assert.DoesNotContain(warning, ProxyComponentDialogViewModel.UniversalMfgLines(service.Status(fixture.Game), installed: true));

        AddOptiScaler(records, fixture, OptiScalerVariant.Stable, withFolder: false);
        Assert.True(service.Status(fixture.Game).BesideStableOptiScaler);
        Assert.Contains(warning, ProxyComponentDialogViewModel.UniversalMfgLines(service.Status(fixture.Game), installed: true));

        var plugin = ProxyComponentDialogViewModel.UniversalMfgLines(new UniversalMfgStatus(AsPlugin: true, null, false, "OptiScaler/plugins/MFGUnlocker.asi"), installed: true);
        Assert.Contains(ComponentDialogLine.Plain(UiLocalizationService.Text("Ui.UmfgPluginNote")), plugin);
        Assert.Contains("\"MFG Unlocker\" tab", UiLocalizationService.Text("Ui.UmfgPluginNote"), StringComparison.Ordinal);
    }
}
