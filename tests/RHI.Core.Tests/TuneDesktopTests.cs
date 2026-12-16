using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using RHI.CliProtocol;
using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Desktop.Tune;
using RHI.Desktop.ViewModels;
using RHI.Desktop.Views;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Hdr;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// #347 #348 through the view model, rhi-cli and the views: Tune then Untune leaves the game exactly as it was (its files, its
/// Wine registry, the ledger and its launch settings, the NVIDIA Override off again); Untune keeps what the user installed
/// before or changed after; rhi-cli's tune / untune / tune-preset / custom-dll routes; the plan preview, the Settings card and
/// the Custom DLLs row laid out headless. The DLSS list and Universal MFG Unlocker are served offline.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed partial class TuneDesktopTests : IDisposable
{
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(60);
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-tune-vm-").FullName;

    public TuneDesktopTests() => UiLocalizationService.Apply("en-US");

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static byte[] DlssManifest() => Encoding.UTF8.GetBytes("""
        {
          "dlss": [{ "version": "9.9.9", "url": "https://github.com/RankFTW/rhi-repo/releases/download/test/dlss.zip" }],
          "dlssg": [{ "version": "9.9.9", "url": "https://github.com/RankFTW/rhi-repo/releases/download/test/dlssg.zip" }]
        }
        """);

    private static byte[] DlssZip()
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var name in new[] { "nvngx_dlss.dll", "nvngx_dlssg.dll" })
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(DlssAutoFollowServiceTests.Pe("9.9.9.0"));
            }
        return output.ToArray();
    }

    /// <summary>Serves the DLSS list and its files (and Universal MFG). With <paramref name="zipGate"/>, a DLSS file download waits
    /// for it and then fails, like a download cut off when RHI quits. With <paramref name="mfgGate"/>, the Universal MFG
    /// download waits for it and then goes through.</summary>
    private static Func<HttpRequestMessage, HttpResponseMessage?> Http(MfgUpdateAllTests.UniversalMfgRelease? mfg = null, DownloadGate? zipGate = null,
        DownloadGate? mfgGate = null) => request =>
    {
        if (mfgGate is not null && request.RequestUri!.AbsoluteUri.StartsWith("https://github.com/rhi-tests/mfg-unlocker/", StringComparison.Ordinal))
        {
            mfgGate.Reached.Set();
            mfgGate.Release.Wait(HangGuard);
            if (mfgGate.Fail) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }
        if (mfg?.Answer(request) is { } answer) return answer;
        var url = request.RequestUri!.AbsoluteUri;
        if (url == DlssManagerService.ManifestUrl) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(DlssManifest()) };
        if (url.StartsWith("https://github.com/RankFTW/rhi-repo/releases/download/test/", StringComparison.Ordinal))
        {
            if (zipGate is not null)
            {
                zipGate.Reached.Set();
                zipGate.Release.Wait(HangGuard);
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(DlssZip()) };
        }
        return null;
    };

    internal sealed class DownloadGate
    {
        public ManualResetEventSlim Reached { get; } = new();
        public ManualResetEventSlim Release { get; } = new();
        /// <summary>The MFG download fails once released (it never lands).</summary>
        public bool Fail { get; set; }
    }

    /// <summary>A Proton game started through umu-run (it takes launch variables), with DLSS SR and FG files and a prefix.</summary>
    private DetectedGame Game(string name)
    {
        var game = MfgUpdateAllTests.StreamlineGame(_root, name);
        File.WriteAllBytes(Path.Combine(game.InstallPath!, "nvngx_dlss.dll"), DlssAutoFollowServiceTests.Pe("310.4.0.0"));
        File.WriteAllBytes(Path.Combine(game.InstallPath!, "nvngx_dlssg.dll"), DlssAutoFollowServiceTests.Pe("310.4.0.0"));
        game.Runner = "Proton";
        game.CompatibilityTool = "GE-Proton10-25";
        game.CompatibilityLayerType = "proton";
        game.LaunchCommand = "umu-run Game.exe";
        game.LaunchExecutablePath = game.ExecutablePath;
        game.GraphicsApi = GraphicsApi.DirectX11;
        return game;
    }

    private static LinuxHdrLaunchProfileService Host(NvidiaGpuFacts gpu) => new(
        environment: name => name switch { "XDG_SESSION_TYPE" => "wayland", "WAYLAND_DISPLAY" => "wayland-0", "XDG_CURRENT_DESKTOP" => "KDE", _ => null },
        commandExists: _ => false, nvidiaVersion: () => null, nvidiaGpu: () => gpu);

    private static async Task<ViewModelFixture> StartAsync(DetectedGame game, NvidiaGpuFacts gpu, MfgUpdateAllTests.UniversalMfgRelease? mfg = null,
        DownloadGate? zipGate = null, Action<LinuxGameLibraryStore>? seed = null, DownloadGate? mfgGate = null)
    {
        var fx = await ViewModelFixture.StartAsync([game], httpResponse: Http(mfg, zipGate, mfgGate), hdrProfiles: Host(gpu), nvidiaGpu: () => gpu, seed: seed);
        fx.Vm.SelectedGame = fx.Vm.Games.Single().Game;
        await fx.WhenSelectionProbeIdleAsync(HangGuard);
        for (var i = 0; i < 200 && fx.Vm.Runtime.LastHdrHost is null; i++) await Task.Delay(25);
        return fx;
    }

    /// <summary>Everything about the game Tune may touch: its files, its Wine registry, its ledger records, its launch settings.</summary>
    private static string Snapshot(ViewModelFixture fx, DetectedGame game)
    {
        var files = Directory.EnumerateFiles(game.InstallPath!, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(f => $"{Path.GetRelativePath(game.InstallPath!, f)} {FileHash.Sha256Hex(f)}");
        var key = LinuxGameLibraryStore.GameKey(game);
        var state = fx.Library.Load();
        var launch = JsonSerializer.Serialize(new
        {
            hdr = state.HdrProfiles.GetValueOrDefault(key),
            fps = state.FpsLimits?.GetValueOrDefault(key),
            driver = state.DriverDisplay?.GetValueOrDefault(key),
        });
        var records = string.Join(",", fx.Records.FindAll(game).Select(r => r.Component));
        return string.Join("\n", files) + "\n" + File.ReadAllText(Path.Combine(game.PrefixPath!, "user.reg")) + "\n" + launch + "\n" + records;
    }

    private static NvidiaGameSettings? Nvidia(ViewModelFixture fx, DetectedGame game)
        => fx.Library.Load().HdrProfiles.TryGetValue(LinuxGameLibraryStore.GameKey(game), out var p) ? p.Nvidia : null;

    [Fact]
    public async Task TuneThenUntune_LeavesTheGameExactlyAsBefore_DlssFilesAndLaunchSettingsIncluded_AndTheOverrideOffAgain()
    {
        var game = Game("Round Trip");
        using var fx = await StartAsync(game, new NvidiaGpuFacts(true, true, "NVIDIA GeForce RTX 5090"));
        game = fx.Vm.SelectedGame!;
        var before = Snapshot(fx, game);
        var preset = new TunePreset { Id = "t1", Name = "Everything", DlssSr = "9.9.9", DlssFg = TuneDll.DriverOverride };
        preset.Nvidia[TuneItemKeys.SrPreset] = "13";
        preset.Nvidia[TuneItemKeys.FpsLimit] = "60";
        preset.Nvidia[TuneItemKeys.LodBias] = "-5";
        preset.Nvidia[TuneItemKeys.Aniso] = "16";
        preset.Nvidia[TuneItemKeys.MfgMode] = TuneItems.MfgFixed.ToString();
        preset.Nvidia[TuneItemKeys.MfgFrameCount] = "3";

        var plan = await fx.Vm.PlanSelectedTuneAsync(game, preset);
        Assert.Empty(plan.Skipped.Select(s => s.SkipLine));
        var outcome = await fx.Vm.TuneWithGateAsync(game, preset, plan);

        Assert.NotNull(outcome);
        Assert.Empty(outcome!.Failed);
        Assert.Equal("9.9.9.0", PeVersionReader.Read(Path.Combine(game.InstallPath!, "nvngx_dlss.dll"))?.FileVersion);
        var nv = Nvidia(fx, game)!;
        Assert.Equal((13u, true, NvidiaFrameGenerationModes.Fixed, 3u), (nv.SuperResolutionPreset, nv.NewestDlss, nv.FrameGenerationMode, nv.FrameCount));
        Assert.Equal(60u, fx.Library.Load().FpsLimits![LinuxGameLibraryStore.GameKey(game)]);
        Assert.True(fx.Vm.SelectedGameTuned);
        Assert.Equal("Tuned", fx.Vm.TuneButtonText);

        var undo = TunePlanner.DescribeUndo(fx.Vm.TunedStateFor(game)!);
        Assert.Contains("NVIDIA Override off for DLSS Frame Generation", undo);
        Assert.Contains("DLSS Super Resolution back to the game's own file", undo);
        var untuned = await fx.Vm.UntuneWithGateAsync(game);

        Assert.Empty(untuned!.Failed);
        Assert.Contains("NVIDIA Override off again", untuned.Done);
        Assert.Null(Nvidia(fx, game)); // NewestDlss off again: nothing of the game's own left
        Assert.Equal(before, Snapshot(fx, game));
        Assert.Null(fx.Vm.TunedStateFor(game));
        Assert.False(fx.Vm.SelectedGameTuned);
    }

    [Fact]
    public async Task Untune_KeepsWhatTheUserInstalledBefore_OrChangedAfter()
    {
        var game = Game("Keeps Mine");
        game.GraphicsApi = GraphicsApi.DirectX12; // Universal MFG Unlocker's main path
        // ReLimiter as RHI wrote it, before Tune: the preset's ReLimiter is skipped and Untune leaves it
        var addon = Path.Combine(game.InstallPath!, "relimiter.addon64");
        File.WriteAllText(addon, "relimiter as RHI wrote it");
        var mfg = new MfgUpdateAllTests.UniversalMfgRelease().Add("1.7.0", "MFGUnlocker-", "MFGUnlocker.dll", 0x52);
        using var fx = await StartAsync(game, new NvidiaGpuFacts(true, false, "NVIDIA GeForce RTX 4090"), mfg);
        game = fx.Vm.SelectedGame!;
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.ReLimiter, BinaryDirectory = game.InstallPath!,
            Files = [new LinuxDeployedFile { Path = addon, Sha256 = FileHash.Sha256Hex(addon) }],
        });
        Assert.True(fx.Managed.SetRtx40MfgPreferences(game, "dinput8.dll").Success);
        var preset = new TunePreset { Id = "t2", Name = "Mixed", FrameLimiter = TuneLimiter.ReLimiter, DlssSr = "9.9.9" };
        preset.Extras["UniversalMfg"] = "";
        preset.Nvidia[TuneItemKeys.FpsLimit] = "60";
        preset.Nvidia[TuneItemKeys.SrPreset] = "13";

        var plan = await fx.Vm.PlanSelectedTuneAsync(game, preset);
        Assert.Equal(["ReLimiter: Already installed"], plan.Skipped.Select(s => s.SkipLine));
        var outcome = await fx.Vm.TuneWithGateAsync(game, preset, plan);
        Assert.Empty(outcome!.Failed);
        Assert.NotNull(fx.Records.Find(game, ManagedComponentKind.Rtx40MfgStandalone));
        Assert.Equal(["Extra:UniversalMfg"], fx.Vm.TunedStateFor(game)!.Entries.Where(e => e.Kind == TuneEntryKind.Component).Select(e => e.Id));

        // After tuning the user sets their own FPS limit and drops in their own DLSS build
        Assert.True(fx.Vm.FrameRateLimit.Save(game, 90));
        File.WriteAllBytes(Path.Combine(game.InstallPath!, "nvngx_dlss.dll"), DlssAutoFollowServiceTests.Pe("310.6.0.0"));
        fx.Vm.Session.Invalidate(game);

        var untuned = await fx.Vm.UntuneWithGateAsync(game);

        Assert.Contains("FPS limit left as it is (changed since tuning)", untuned!.Failed);
        Assert.Contains("DLSS Super Resolution (nvngx_dlss.dll) left on 310.6.0.0 (changed since tuning)", untuned.Failed); // by its path (Sol r1 S2)
        Assert.Contains("Removed Universal MFG Unlocker", untuned.Done);
        // The SR preset was put back while the FPS limit stayed: the summary says both (it used to drop the put-back line)
        Assert.Contains(untuned.Done, l => l.EndsWith(" back to Default", StringComparison.Ordinal));
        Assert.Contains("NVIDIA settings put back", untuned.Done);
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.Rtx40MfgStandalone));
        Assert.NotNull(fx.Records.Find(game, ManagedComponentKind.ReLimiter)); // installed before Tune: stays
        Assert.Equal("relimiter as RHI wrote it", File.ReadAllText(addon));
        Assert.Equal(90u, fx.Library.Load().FpsLimits![LinuxGameLibraryStore.GameKey(game)]);
        Assert.Equal("310.6.0.0", PeVersionReader.Read(Path.Combine(game.InstallPath!, "nvngx_dlss.dll"))?.FileVersion);
        Assert.Equal(0u, Nvidia(fx, game)?.SuperResolutionPreset ?? 0); // this one was Tune's: back to Default
        Assert.Null(fx.Vm.TunedStateFor(game));
    }

    private static ControlRequest R(string command, string? game = null, string? component = null, string? value = null, Dictionary<string, string>? options = null)
        => new(ControlPipe.ProtocolVersion, command, game, null, component, value, options);

    [Fact]
    public async Task RhiCli_TunesAndUntunes_EditsPresets_AndInstallsCustomDlls_ThroughTheSameSteps()
    {
        var game = Game("Scripted");
        using var fx = await StartAsync(game, new NvidiaGpuFacts(true, true, "NVIDIA GeForce RTX 5090"));
        game = fx.Vm.SelectedGame!;
        async Task<ControlReply> Send(ControlRequest r) => await fx.Vm.RunControlRequestAsync(r, CancellationToken.None);

        var added = await Send(R("tune-preset", value: "add", options: new() { ["preset"] = "Quick", ["copy-from"] = "empty", ["set"] = "DlssSr=9.9.9\nDlssSrPreset=M\nDrvVSync=1" }));
        Assert.False(added.Ok);
        Assert.StartsWith("DrvVSync is an NVIDIA driver profile setting", added.Error!.Message); // nothing added
        Assert.Single(fx.Vm.TunePresets.Presets);
        added = await Send(R("tune-preset", value: "add", options: new() { ["preset"] = "Quick", ["copy-from"] = "empty", ["set"] = "DlssSr=9.9.9\nDlssSrPreset=M" }));
        Assert.True(added.Ok, added.Error?.Message);
        Assert.True((await Send(R("tune-preset", value: "move", options: new() { ["preset"] = "Quick", ["direction"] = "up" }))).Ok);
        Assert.Equal("Quick", fx.Vm.TunePresets.Presets[0].Name);
        Assert.True((await Send(R("tune-preset", value: "hide", options: new() { ["preset"] = "RHI Tuned" }))).Ok);
        Assert.Equal(ControlErrorCodes.NeedsConfirmation, (await Send(R("tune-preset", value: "delete", options: new() { ["preset"] = "Quick" }))).Error!.Code);
        Assert.Equal(ControlErrorCodes.Refused, (await Send(R("tune-preset", value: "delete", options: new() { ["preset"] = "RHI Tuned", ["force"] = "true" }))).Error!.Code);

        var dry = await Send(R("tune", game.Name, options: new() { ["dry-run"] = "true" }));
        Assert.True(dry.Ok, dry.Error?.Message);
        Assert.Equal(["DLSS Super Resolution: 310.4.0.0 → 9.9.9", "DLSS Super Resolution preset: Default → M - TF2"],
            dry.Result!["plan"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Null(fx.Vm.TunedStateFor(game));

        var tuned = await Send(R("tune", game.Name));
        Assert.True(tuned.Ok, tuned.Error?.Message);
        Assert.True(tuned.Result!["tuned"]!.GetValue<bool>());
        Assert.Equal(ControlErrorCodes.Refused, (await Send(R("tune", game.Name))).Error!.Code); // untune first
        var list = await Send(R("tune-list"));
        Assert.Equal("Quick", list.Result!["tunedGames"]![0]!["preset"]!.GetValue<string>());

        var untuned = await Send(R("untune", game.Name));
        Assert.True(untuned.Ok, untuned.Error?.Message);
        Assert.False(untuned.Result!["tuned"]!.GetValue<bool>());
        Assert.Equal("310.4.0.0", PeVersionReader.Read(Path.Combine(game.InstallPath!, "nvngx_dlss.dll"))?.FileVersion);

        // Custom DLLs: list, install under a name, uninstall
        File.WriteAllBytes(Path.Combine(fx.Vm.CustomDlls.EnsureFolder(), "SpecialK64.dll"), CustomDllDeploymentServiceTests.Dll(0x8664, 0x51));
        var listed = await Send(R("custom-dll-list", game.Name));
        Assert.Equal(64, listed.Result!["dlls"]![0]!["bitness"]!.GetValue<int>());
        var installed = await Send(R("custom-dll-install", game.Name, "SpecialK64", options: new() { ["as"] = "dxgi" }));
        Assert.True(installed.Ok, installed.Error?.Message);
        Assert.Equal("dxgi.dll", installed.Result!["installed"]![0]!["installedAs"]!.GetValue<string>());
        Assert.True(File.Exists(Path.Combine(game.BinaryDirectory!, "dxgi.dll")));
        var removed = await Send(R("custom-dll-uninstall", game.Name, "all"));
        Assert.True(removed.Ok, removed.Error?.Message);
        Assert.False(File.Exists(Path.Combine(game.BinaryDirectory!, "dxgi.dll")));
    }

    [Fact]
    public async Task ThePreview_TheSettingsCard_AndTheCustomDllsRow_LayOutHeadless()
    {
        var game = Game("Laid Out");
        using var fx = await StartAsync(game, NvidiaGpuFacts.None);
        game = fx.Vm.SelectedGame!;
        var plan = await fx.Vm.PlanSelectedTuneAsync(game, TunePresetStore.CreateBuiltIn());
        Assert.True(fx.Vm.ShowTuneButton);
        Assert.Equal("Tune", fx.Vm.TuneButtonText);
        Assert.Equal("Tune this game with RHI Tuned: installs and applies everything in the preset in one go. You see the plan first.", fx.Vm.TuneButtonTip);

        // The preview: Changes and Skipped with why, every line inside the dialog's width
        var body = TuneDialogs.PlanBody(game.DisplayName(), TunePresetStore.CreateBuiltIn(), plan);
        var skipped = body.GetLogicalDescendants().OfType<StackPanel>().Single(p => p.Name == "TuneSkipped");
        Assert.Contains(skipped.Children.OfType<TextBlock>(), t => t.Text == "• DLSS Super Resolution preset: The game's NVIDIA settings aren't offered (an NVIDIA card, and a launch that takes launch variables)");
        Assert.All(body.GetLogicalDescendants().OfType<TextBlock>(), t => Assert.Equal(Avalonia.Media.TextWrapping.Wrap, t.TextWrapping)); // long reasons wrap
        Assert.Equal("Tune Laid Out", TuneDialogs.PlanTitle(game.DisplayName()));

        // Settings › Launch & presets › Tune presets: Show on game pages, a row per preset with Edit... and ⋯, Add preset
        var card = new TunePresetsSettingsCard(fx.Vm, () => null);
        var names = card.Control.GetLogicalDescendants().OfType<Control>().Select(c => c.Name).Where(n => n is not null).ToHashSet();
        Assert.Superset(new HashSet<string?> { "TunePresetsEnabled", "TuneEdit-rhi-tuned", "TuneMenu-rhi-tuned", "TuneAdd" }, names);
        Assert.Contains(card.Control.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "RHI Tuned  (11 steps)");
        Assert.Null(fx.Vm.SetTunePresetHidden(TunePresetStore.BuiltInId, true));
        card.Rebuild();
        Assert.Contains(card.Control.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "RHI Tuned  (11 steps)  hidden");
        Assert.False(fx.Vm.ShowTuneButton); // no preset shown on game pages, and the game isn't tuned

        // The editor offers only the Linux driver settings, with the note naming what isn't on Linux
        var editor = TunePresetEditor.Build(fx.Vm, TunePresetStore.BuiltInId)!;
        var comboNames = editor.Body.GetLogicalDescendants().OfType<ComboBox>().Select(c => c.Name).ToList();
        Assert.Contains("TuneItem-" + TuneItemKeys.LodBias, comboNames);
        Assert.DoesNotContain("TuneItem-" + TuneItemKeys.VSync, comboNames);
        Assert.Contains("TuneExtra-UniversalMfg", comboNames);
        Assert.DoesNotContain("TuneExtra-DXVK", comboNames);

        // The Custom DLLs row in Extras, for a Wine / Proton game
        var row = new CustomDllsRow { DataContext = fx.Vm };
        Assert.True(row.IsVisible);
        Assert.Equal("Ready", row.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Name == "CustomDllsStatus").Text);
        Assert.False(row.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "CustomDllsRemove").IsVisible);
    }

    /// <summary>Upstream's place: Tune after the game's ⚙ beside its name, in Classic+ and in the Tabs / Spotlight header, and
    /// Custom DLLs last in Extras. Its accessible name follows its text (Tune / Tuned / Working...).</summary>
    [Fact]
    public void TheTuneButtons_SitAfterTheGameSettingsCog_AndCustomDllsEndsExtras()
    {
        var axaml = File.ReadAllText(Path.Combine(LocalizationKeyUsageTests.RepoRoot(), "src", "RHI.Desktop", "Views", "MainWindow.axaml"));
        // Classic+: both are docked right in the title's DockPanel, so the one declared first is rightmost (after the ⚙)
        Assert.True(axaml.IndexOf("x:Name=\"TuneButton\"", StringComparison.Ordinal) < axaml.IndexOf("x:Name=\"GameSettingsButton\"", StringComparison.Ordinal));
        Assert.True(axaml.IndexOf("x:Name=\"TabsGameSettings\"", StringComparison.Ordinal) < axaml.IndexOf("x:Name=\"TabsTune\"", StringComparison.Ordinal));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(axaml, "AutomationProperties.Name=\"\\{Binding TuneButtonText\\}\" Click=\"Tune_Click\""));
        // w15/settings-ui-rest (#334, upstream 2.9.6.10): the Tabs / Spotlight header's button reads "Tune game" until the game is tuned.
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(axaml, "AutomationProperties.Name=\"\\{Binding TuneHeaderText\\}\" Click=\"Tune_Click\""));
        Assert.True(axaml.IndexOf("<views:HsfRow/>", StringComparison.Ordinal) < axaml.IndexOf("<views:CustomDllsRow/>", StringComparison.Ordinal));
    }
}
