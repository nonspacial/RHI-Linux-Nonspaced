using System.Net;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #279 (upstream 2.8.9 / 2.9.2): MFG Unlock (formerly MFG Ada Unlock) — the row name, the ⚙'s frame generation method
/// and DLSS-SR input in MFGAdaUnlock.ini, Intel's XeSS files in the game folder with the game's own copies backed up and
/// restored, and the graphics-API warning.
/// </summary>
public sealed class MfgUnlockTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rhi-mfgu-" + Guid.NewGuid().ToString("N"));

    public MfgUnlockTests() => Directory.CreateDirectory(_root);

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private string Bin(string name) => Directory.CreateDirectory(Path.Combine(_root, name, "bin")).FullName;

    // The ⚙ rows' writers (the app passes the managed service's journaled writes, w14 final review M5).
    private static Func<MfgUnlockMethod, ComponentOperationResult> WriteMethod(string bin)
        => method => { MfgUnlockIni.WriteMethod(bin, method); return ComponentOperationResult.Ok(""); };

    private static Func<bool, ComponentOperationResult> WriteDlssSr(string bin)
        => on => { MfgUnlockIni.WriteDlssSr(bin, on); return ComponentOperationResult.Ok(""); };

    private static Func<bool, ComponentOperationResult> WriteAddFg(string bin)
        => on => { MfgUnlockIni.WriteAddFrameGeneration(bin, on); return ComponentOperationResult.Ok(""); };

    // Upstream's keys and values (BuildMfgAdaCogContent): [Backend] Selected + [DLSSG] XmxGenerator, [Adapters] DlssSr.
    [Fact]
    public void Ini_MethodAndDlssSr_AsUpstreamWritesThem_KeepingTheRest()
    {
        var bin = Bin("ini");
        Assert.Equal(MfgUnlockMethod.DlssG, MfgUnlockIni.ReadMethod(bin));
        Assert.False(MfgUnlockIni.ReadDlssSr(bin));
        File.WriteAllText(MfgUnlockIni.PathIn(bin), "; written by the mod\n[Backend]\nSelected=DLSSG\nOther=7\n");

        MfgUnlockIni.WriteMethod(bin, MfgUnlockMethod.XeMfgCuda);
        var lines = IniLines.Read(MfgUnlockIni.PathIn(bin));
        Assert.Equal("XeMFG", IniLines.Get(lines, "Backend", "Selected"));
        Assert.Equal("0", IniLines.Get(lines, "DLSSG", "XmxGenerator"));
        Assert.Equal("7", IniLines.Get(lines, "Backend", "Other"));
        Assert.Contains("; written by the mod", lines);
        Assert.Equal(MfgUnlockMethod.XeMfgCuda, MfgUnlockIni.ReadMethod(bin));

        MfgUnlockIni.WriteMethod(bin, MfgUnlockMethod.XeMfgViaDlssG);
        lines = IniLines.Read(MfgUnlockIni.PathIn(bin));
        Assert.Equal(("DLSSG", "1"), (IniLines.Get(lines, "Backend", "Selected"), IniLines.Get(lines, "DLSSG", "XmxGenerator")));
        Assert.Equal(MfgUnlockMethod.XeMfgViaDlssG, MfgUnlockIni.ReadMethod(bin));

        MfgUnlockIni.WriteDlssSr(bin, true);
        Assert.Equal("1", IniLines.Get(IniLines.Read(MfgUnlockIni.PathIn(bin)), "Adapters", "DlssSr"));
        Assert.True(MfgUnlockIni.ReadDlssSr(bin));
    }

    [Fact]
    public void ApiSupport_Dx12OrDualApiOk_VulkanExperimental_OlderNot()
    {
        DetectedGame Game(GraphicsApi primary, params GraphicsApi[] all) => new() { Name = "api", InstallPath = _root, Source = "Test", GraphicsApi = primary, GraphicsApis = all };
        Assert.Equal(MfgUnlockApiSupport.Supported, MfgUnlockIni.ApiSupport(Game(GraphicsApi.DirectX12)));
        Assert.Equal(MfgUnlockApiSupport.Supported, MfgUnlockIni.ApiSupport(Game(GraphicsApi.DirectX11, GraphicsApi.DirectX11, GraphicsApi.DirectX12)));
        Assert.Equal(MfgUnlockApiSupport.VulkanExperimental, MfgUnlockIni.ApiSupport(Game(GraphicsApi.Vulkan)));
        Assert.Equal(MfgUnlockApiSupport.NotSupported, MfgUnlockIni.ApiSupport(Game(GraphicsApi.DirectX11)));
        Assert.Equal(MfgUnlockApiSupport.Supported, MfgUnlockIni.ApiSupport(Game(GraphicsApi.Unknown)));
        Assert.Equal("DirectX 11", FgSettingsBuilder.ApiName(Game(GraphicsApi.DirectX11)));
    }

    private (IntelXessFiles Xess, byte[] Fg, byte[] Xell) FakeXess()
    {
        var fgPath = Path.Combine(_root, "fg.dll");
        var xellPath = Path.Combine(_root, "xell.dll");
        PeArchitectureDetectorTests.WritePe(fgPath, 0x8664, 3000);
        PeArchitectureDetectorTests.WritePe(xellPath, 0x8664, 3001);
        var fg = File.ReadAllBytes(fgPath);
        var xell = File.ReadAllBytes(xellPath);
        var http = new HttpClient(new Handler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(request.RequestUri!.AbsolutePath.EndsWith("libxess_fg.dll", StringComparison.Ordinal) ? fg : xell),
            RequestMessage = request
        }));
        var xess = new IntelXessFiles(http, Path.Combine(_root, "cache"))
        {
            FrameGenerationFiles =
            [
                IntelXessFiles.LibXessFg with { Size = fg.Length, Sha256 = FileHash.Sha256Hex(fgPath) },
                IntelXessFiles.LibXell with { Size = xell.Length, Sha256 = FileHash.Sha256Hex(xellPath) }
            ]
        };
        return (xess, fg, xell);
    }

    private static DetectedGame GameIn(string bin) => new() { Name = "Of Ash and Steel " + Path.GetFileName(Path.GetDirectoryName(bin)), InstallPath = Path.GetDirectoryName(bin)!, BinaryDirectory = bin, Source = "Test" };

    private static LinuxDeploymentRecord AddonRecord(DetectedGame game, string bin) => new()
    {
        GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.MfgAdaUnlock, BinaryDirectory = bin,
        Version = "1.10.0", Files = [new LinuxDeployedFile { Path = Path.Combine(bin, "renodx-mfgunlock.addon64"), Sha256 = "00" }]
    };

    // "If the game ships its own older copies (for example Of Ash and Steel), RHI backs them up and puts them back when you
    // remove the mod" (upstream 2.8.9); the files RHI added go on removal.
    [Fact]
    public async Task Files_BackUpTheGamesCopies_AndPutThemBack()
    {
        var bin = Bin("oas");
        var game = GameIn(bin);
        File.WriteAllText(Path.Combine(bin, "libxell.dll"), "the game's libxell 1.3.0.4");
        var records = new LinuxDeploymentRecordStore(Path.Combine(_root, "oas", "deployments.json"));
        records.Upsert(AddonRecord(game, bin));
        var (xess, fg, xell) = FakeXess();
        var files = new MfgUnlockFiles(xess, records, journal: null);

        Assert.True(files.NeedsFiles(records.Find(game, ManagedComponentKind.MfgAdaUnlock)!));
        var placed = await files.PlaceAsync(game);

        Assert.StartsWith(MfgUnlockFiles.PlacedMessage, placed, StringComparison.Ordinal);
        Assert.Equal(fg, File.ReadAllBytes(Path.Combine(bin, "libxess_fg.dll")));
        Assert.Equal(xell, File.ReadAllBytes(Path.Combine(bin, "libxell.dll")));
        Assert.Equal("the game's libxell 1.3.0.4", File.ReadAllText(Path.Combine(bin, "libxell.dll.mfgada-original")));
        Assert.False(files.NeedsFiles(records.Find(game, ManagedComponentKind.MfgAdaUnlock)!));
        Assert.All(files.State(bin), file => Assert.Equal(IntelXessFileState.Accepted, file.State));
        Assert.Equal("", await files.PlaceAsync(game)); // done once; never placed again by an update

        var (refusal, _) = await files.RestoreAsync(game);

        Assert.Null(refusal);
        Assert.Equal("the game's libxell 1.3.0.4", File.ReadAllText(Path.Combine(bin, "libxell.dll")));
        Assert.False(File.Exists(Path.Combine(bin, "libxell.dll.mfgada-original")));
        Assert.False(File.Exists(Path.Combine(bin, "libxess_fg.dll")));
    }

    // An update rebuilds the add-on's record: the XeSS list goes with it, so removal still knows what to put back.
    [Fact]
    public void ARebuiltRecord_KeepsTheXessList()
    {
        var previous = new LinuxDeploymentRecord();
        IntelXessFiles.Save(previous.Metadata, "MfgUnlock", [new IntelXessEntry { File = "libxell.dll", Path = "/g/libxell.dll", Sha256 = "AA" }]);
        var rebuilt = new LinuxDeploymentRecord();
        IntelXessFiles.CarryMetadata(previous, rebuilt);
        Assert.Equal("/g/libxell.dll", Assert.Single(IntelXessFiles.Load(rebuilt.Metadata, "MfgUnlock")).Path);
    }

    [Fact]
    public void Settings_MethodThenDlssSr_WriteTheIni_AndDlssSrNeedsXeMfgCuda()
    {
        var bin = Bin("cog");
        var game = new DetectedGame { Name = "Cog", InstallPath = bin, BinaryDirectory = bin, Source = "Test", GraphicsApi = GraphicsApi.DirectX12 };
        string? shown = null;
        var content = FgSettingsBuilder.MfgUnlock(game, bin, [], installed: true, line => shown = line, WriteMethod(bin), WriteDlssSr(bin), WriteAddFg(bin));
        // #362: MFG Unlock 1.10's method names, then Add frame generation, then DLSS-SR input (upstream's order).
        var (method, addFg, dlssSr) = (content.Sections[0].Rows[0], content.Sections[0].Rows[1], content.Sections[0].Rows[2]);
        foreach (var row in content.Sections[0].Rows) { row.Changed = line => shown = line; row.Refresh(); }

        Assert.Equal(UiLocalizationService.Text("Win.FrameGeneration"), content.Sections[0].Title);
        Assert.Equal(FgSettingsBuilder.MfgUnlockMethods, method.Options);
        Assert.Equal(["DLSS-G", "XeMFG", "XeMFG DLSS-G"], method.Options);
        Assert.Equal(UiLocalizationService.Text("Mfgu.AddFg"), addFg.Label);
        Assert.True(addFg.IsEnabled);
        Assert.False(dlssSr.IsEnabled);
        Assert.False(content.Files[0].Exists);

        method.SelectedIndex = (int)MfgUnlockMethod.XeMfgCuda;
        foreach (var row in content.Sections[0].Rows) row.Refresh();

        Assert.Equal(UiLocalizationService.Text("Fg.Saved"), shown);
        Assert.Equal(MfgUnlockMethod.XeMfgCuda, MfgUnlockIni.ReadMethod(bin));
        Assert.True(dlssSr.IsEnabled);
        dlssSr.SelectedIndex = 1;
        Assert.True(MfgUnlockIni.ReadDlssSr(bin));
        addFg.SelectedIndex = 1;
        Assert.True(MfgUnlockIni.ReadAddFrameGeneration(bin));
        Assert.Contains("AddFrameGeneration=1", File.ReadAllText(MfgUnlockIni.PathIn(bin)), StringComparison.Ordinal);
        Assert.Equal(MfgUnlockMethod.XeMfgCuda, MfgUnlockIni.ReadMethod(bin)); // the other keys are kept
        content.Files[0].Refresh();
        Assert.True(content.Files[0].Exists);
        Assert.Equal(UiLocalizationService.Format("Fg.OpenFile", "MFGAdaUnlock.ini"), content.Files[0].Label);
        Assert.Equal(UiLocalizationService.Text("Mfgu.OtherSettings"), content.Lines[^1].Text);
    }

    // The row's Remove puts the game's own copies back first (w14/extras-fg hook in the managed service).
    [Fact]
    public async Task RowRemove_PutsTheGamesCopiesBackFirst()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var bin = Bin("remove");
        var game = GameIn(bin);
        PeArchitectureDetectorTests.WritePe(Path.Combine(bin, "Game.exe"), 0x8664, 4096);
        game.ExecutablePath = Path.Combine(bin, "Game.exe");
        var addon = Path.Combine(bin, "renodx-mfgunlock.addon64");
        File.WriteAllText(addon, "addon");
        File.WriteAllText(Path.Combine(bin, "libxell.dll"), "the game's libxell");
        var record = AddonRecord(game, bin);
        record.Files[0].Sha256 = FileHash.Sha256Hex(addon);
        fx.Records.Upsert(record);
        var (xess, _, _) = FakeXess();
        fx.Managed.MfgUnlockFiles = new MfgUnlockFiles(xess, fx.Records, journal: null);
        await fx.Managed.MfgUnlockFiles.PlaceAsync(game);

        var removed = await fx.Managed.RemoveAsync(game, ManagedComponentKind.MfgAdaUnlock);

        Assert.True(removed.Success, removed.Message);
        Assert.Equal("the game's libxell", File.ReadAllText(Path.Combine(bin, "libxell.dll")));
        Assert.False(File.Exists(Path.Combine(bin, "libxess_fg.dll")));
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.MfgAdaUnlock));
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }
}
