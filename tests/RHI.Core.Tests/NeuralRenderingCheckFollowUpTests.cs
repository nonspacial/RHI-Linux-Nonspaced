using System.Text;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Hdr;
using static RHI.Core.Tests.NrGpuTestKit;

namespace RHI.Core.Tests;

/// <summary>
/// #234 follow-up (independent review of w11/nr-check, F1–F7; probes P1/P2/P3/P5/P7 adopted): the page gives Update All's
/// answer for an owner's DLL changed outside RHI (one rule), and every fix hint names only a control that is enabled and
/// does that for THIS game's state — checked here against the live controls of the selected game (the DLSS / Streamline
/// Neural rendering line, the NR DLL list, the component rows, the NR Cost Scaler row, the D3DCompiler 47 buttons) — or
/// gives a plain step naming no control.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class NeuralRenderingCheckFollowUpTests : IDisposable
{
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(60);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rhi-nrc-followup-" + Guid.NewGuid().ToString("N"));

    public NeuralRenderingCheckFollowUpTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        UiLocalizationService.Apply("en-US");
        try { Directory.Delete(_root, true); } catch { }
    }

    public static TheoryData<string> Languages => new() { "en-US", "pt-BR" };

    private sealed record Game(DetectedGame Detected, string Bin, string Nr);

    private Game MakeGame(string name, string? nrVersion, bool prefix = true, int? steamAppId = null)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        var bin = Directory.CreateDirectory(Path.Combine(folder, "Bin")).FullName;
        string? prefixPath = null;
        if (prefix)
        {
            prefixPath = Directory.CreateDirectory(Path.Combine(_root, name + "-prefix")).FullName;
            Directory.CreateDirectory(Path.Combine(prefixPath, "drive_c"));
        }
        var exe = Path.Combine(bin, "Game.exe");
        File.WriteAllBytes(exe, CacheForeignFileRejectionTests.Pe(0x8664, 4096, 7));
        var nr = Path.Combine(bin, "nvngx_dlssnr.dll");
        if (nrVersion is not null) File.WriteAllBytes(nr, Dll(nrVersion));
        return new(new DetectedGame
        {
            Name = name, Source = steamAppId is null ? "Manual" : "Steam", Runner = "Wine", InstallPath = folder, ExecutablePath = exe,
            BinaryDirectory = bin, PrefixPath = prefixPath, SteamAppId = steamAppId
        }, bin, nr);
    }

    private static DetectedGame Listed(ViewModelFixture fx) => fx.Vm.Games.Single().Game;

    private static async Task<ViewModelFixture> StartAsync(Game game, string language = "en-US", Action<ViewModelFixture>? seed = null,
        RtxGeneration card = RtxGeneration.Rtx40)
    {
        UiLocalizationService.Apply(language);
        var gpu = Facts(card);
        var fx = await ViewModelFixture.StartAsync([game.Detected], uiLanguage: language, httpResponse: NeuralRenderingGpuViewModelTests.Answer,
            hdrProfiles: Hdr(gpu), nvidiaGpu: () => gpu);
        UiLocalizationService.Apply(language);
        seed?.Invoke(fx);
        var listed = Listed(fx);
        var analysed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnCompleted(AnalysisOutcome o) { if (o.Game.Name == game.Detected.Name) analysed.TrySetResult(); }
        fx.Vm.Session.Completed += OnCompleted;
        try
        {
            fx.Vm.Session.Invalidate(listed);
            fx.Vm.SelectedGame = null;
            fx.Vm.SelectedGame = listed;
            await analysed.Task.WaitAsync(HangGuard);
        }
        finally { fx.Vm.Session.Completed -= OnCompleted; }
        await fx.WhenSelectionProbeIdleAsync(HangGuard);
        return fx;
    }

    private static async Task<NeuralRenderingCheckDialogViewModel> OpenAsync(ViewModelFixture fx)
    {
        var shown = new TaskCompletionSource<NeuralRenderingCheckDialogViewModel>(TaskCreationOptions.RunContinuationsAsynchronously);
        fx.Vm.NrCheck.ShowDialogAsync = m => { shown.TrySetResult(m); return Task.CompletedTask; };
        Assert.True(fx.Vm.NrCheck.IsAvailable);
        await fx.Vm.NrCheck.OpenCommand.ExecuteAsync(null).WaitAsync(HangGuard);
        return await shown.Task.WaitAsync(HangGuard);
    }

    private static void Record(ViewModelFixture fx, ManagedComponentKind kind, string bin, IEnumerable<string> files,
        IReadOnlyDictionary<string, string>? metadata = null)
    {
        var game = Listed(fx);
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = kind, BinaryDirectory = bin, Version = "1.0",
            Files = files.Select(path => new LinuxDeployedFile { Path = path, Sha256 = File.Exists(path) ? RHI.Core.Deployment.FileHash.Sha256Hex(path) : "00" }).ToList(),
            Metadata = new(metadata ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase)
        });
    }

    private static void FeederLog(Game game, string line)
        => File.WriteAllText(Path.Combine(game.Bin, "dlss5-feed.log"), "start\n" + line + "\n");

    private static string Text(string key) => UiLocalizationService.Text(key);

    // Every way a hint can name a control, checked against what that control does for the selected game right now.
    private static readonly string[] ControlWords = ["Apply", "Aplicar", "NR DLL", "on its row", "na linha dele", "Protontricks", "Winetricks", "Browse", "Procurar", "NR Cost Scaler"];

    /// <summary>
    /// The control <paramref name="hint"/> names for this game is enabled and does that action in the game's state, read
    /// from the live controls (never from the page's own facts). <paramref name="row"/>: the Managed components row a
    /// "remove it" hint must name, as the list shows it.
    /// </summary>
    private static void AssertHintIsUsable(ViewModelFixture fx, NeuralRenderingCheckDialogViewModel page, NrFixHint hint, ManagedComponentKind? row = null)
    {
        var control = NeuralRenderingCheckDialogViewModel.FixControl(hint, page.Diagnosis);
        var text = NeuralRenderingCheckDialogViewModel.FixText(hint, page.Diagnosis);
        var game = fx.Vm.SelectedGame!;
        Assert.Same(page.Game, game);
        void RowRemovable(ManagedComponentKind kind)
        {
            var rows = fx.Vm.Components.Where(r => r.Kind == kind).ToList();
            var shown = Assert.Single(rows);
            Assert.True(shown.HasAction && shown.IsRemoveAction && shown.IsActionEnabled && shown.Action == Text("Ui.ActionRemove"),
                $"{kind}'s row offers no enabled Remove ({shown.Action}, enabled={shown.IsActionEnabled})");
            Assert.Contains(shown.Name, text); // follow-up F7: the row as the list shows it
        }
        switch (control)
        {
            case "dlss-nr-line":
                Assert.True(fx.Vm.Dlss.CanSwapDlssNr, "the DLSS / Streamline Neural rendering line is disabled for this game");
                break;
            case "nr-dll-list":
                Assert.True(fx.Vm.Extras.CanConfigureNeuralRenderingDllVersion);
                Assert.True(fx.Vm.Dlss.OrchestratedDlssStackManaged, "the NR DLL list only saves the choice here (no in-place swap)");
                break;
            case "nr-dll-list+component-remove":
                Assert.True(fx.Vm.Extras.CanConfigureNeuralRenderingDllVersion);
                Assert.False(fx.Vm.Dlss.OrchestratedDlssStackManaged);
                Assert.Equal(NeuralPinChange.ReinstallNeeded, fx.Managed.PlanNeuralPinChange(game, ManagedComponentKind.Dlss5Feeder));
                RowRemovable(ManagedComponentKind.Dlss5Feeder);
                break;
            case "component-remove":
                RowRemovable(row ?? throw new Xunit.Sdk.XunitException("a remove hint without the row the test expects"));
                Assert.False(ExtrasListPresenter.IsExtrasRow(row.Value), $"{row} is shown in Extras, not in Components");
                break;
            case "extras-remove": // #364: the row is in the Extras section
                RowRemovable(row ?? throw new Xunit.Sdk.XunitException("a remove hint without the row the test expects"));
                Assert.True(ExtrasListPresenter.IsExtrasRow(row.Value), $"{row} is shown in Components, not in Extras");
                break;
            case "nr-cost-scaler-remove":
                var scaler = new NrCostScalerPresenter(fx.Managed).StateFor(fx.Vm);
                Assert.True(scaler is { Visible: true, Installed: true, CanAct: true }, $"the NR Cost Scaler row has no enabled Remove ({scaler})");
                Assert.Contains("NR Cost Scaler", text);
                break;
            case "d3dcompiler":
                Assert.Equal(fx.Vm.ReShadeProfile.CanInstallD3DCompilerWithProtontricks, text.Contains("Protontricks", StringComparison.Ordinal));
                Assert.Equal(fx.Vm.ReShadeProfile.CanInstallD3DCompilerWithWinetricks, text.Contains("Winetricks", StringComparison.Ordinal));
                break;
            case NeuralRenderingCheckDialogViewModel.NoControl:
                Assert.DoesNotContain(ControlWords, word => text.Contains(word, StringComparison.Ordinal));
                break;
            default:
                throw new Xunit.Sdk.XunitException($"unknown control {control}");
        }
        Assert.False(string.IsNullOrWhiteSpace(text));
    }

    // ---- F1: the page gives Update All's answer for an owner's DLL changed outside RHI ----------------------------------

    // P1: the owner's NR DLL was replaced by hand (the record keeps 310.8.3 (50xx)'s hash and metadata).
    [Theory]
    [MemberData(nameof(Languages))]
    public async Task F1_OwnerDllChangedOutsideRhi_PageAgreesWithUpdateAll(string language)
    {
        var g = MakeGame("P1 Game", For50);
        FeederLog(g, "NGX CreateFeature(18): 0xBAD00001 FeatureNotSupported");
        using var fx = await StartAsync(g, language, seed: fx =>
        {
            NrGpuGames.SeedOwner(fx.Records, Listed(fx), ManagedComponentKind.Dlss5Feeder, g.Nr,
                new Dictionary<string, string> { [NeuralRenderingDllSwap.MetaDllVersion] = For50 });
            File.WriteAllBytes(g.Nr, Dll(ForAll)); // replaced by hand
        });

        var page = await OpenAsync(fx);
        var check = await fx.Managed.CheckManagedUpdateAsync(Listed(fx), ManagedComponentKind.Dlss5Feeder, []);

        Assert.True(check.CouldNotCheck);
        Assert.Contains(LinuxManagedComponentService.NrChangedOutsideMessage, check.Message);
        Assert.Equal(NrDllFit.ChangedOutsideRhi, page.Diagnosis.Dll.Fit);
        Assert.Null(page.Diagnosis.Dll.Version); // never the record's version for another file
        var pt = language == "pt-BR";
        var dll = page.Sections[1].Lines;
        Assert.Equal(pt ? "Alterada ou removida fora do RHI, então o RHI não conseguiu verificá-la" : "Changed or removed outside RHI, so RHI could not check it", dll[0].Text);
        Assert.True(dll[0].IsWarning);
        Assert.Equal(pt ? "Colocada por DLSS5 Feeder e depois alterada fora do RHI" : "Put in by DLSS5 Feeder, then changed outside RHI", dll[1].Text);
        Assert.Contains(pt ? "Atualizar tudo o deixa como está" : "Update All leaves it as it is", dll[0].Tip);
        Assert.DoesNotContain(dll, line => line.Text.StartsWith(Text("Nrc.Fix").Split('{')[0], StringComparison.Ordinal)); // no swap hint
        // The log's "DLL made for this card" hint names no control: RHI leaves the file as it is.
        Assert.Equal(NeuralRenderingCheckDialogViewModel.NoControl, NeuralRenderingCheckDialogViewModel.FixControl(NrFixHint.NrDllForCard, page.Diagnosis));
        Assert.Contains(page.Sections[4].Lines, line => line.Text == UiLocalizationService.Format("Nrc.Fix", Text("Nrc.FixChangedOutside")));
        AssertHintIsUsable(fx, page, NrFixHint.NrDllForCard);
    }

    [Fact]
    public async Task F1_OwnerDllRemovedOutsideRhi_IsChangedOutside_Too()
    {
        var g = MakeGame("Removed Game", For50);
        using var fx = await StartAsync(g, seed: fx =>
        {
            NrGpuGames.SeedOwner(fx.Records, Listed(fx), ManagedComponentKind.ShortFuse, g.Nr,
                new Dictionary<string, string> { [NeuralRenderingDllSwap.MetaDllVersion] = For50 });
            File.Delete(g.Nr);
        });

        var page = await OpenAsync(fx);

        Assert.Equal(NrDllFit.ChangedOutsideRhi, page.Diagnosis.Dll.Fit);
        Assert.Null(page.Diagnosis.Dll.Version);
    }

    [Fact]
    public async Task F1_TheRecordedFileUnchanged_KeepsTheRecordsVersionAndItsSwapHint()
    {
        var g = MakeGame("Same Game", For50);
        using var fx = await StartAsync(g, seed: fx =>
            NrGpuGames.SeedOwner(fx.Records, Listed(fx), ManagedComponentKind.Dlss5Feeder, g.Nr,
                new Dictionary<string, string> { [NeuralRenderingDllSwap.MetaDllVersion] = For50 }));

        var page = await OpenAsync(fx);

        Assert.Equal(NrDllFit.NotForThisCard, page.Diagnosis.Dll.Fit);
        Assert.Equal(For50, page.Diagnosis.Dll.Version);
        Assert.Equal("nr-dll-list", NeuralRenderingCheckDialogViewModel.FixControl(NrFixHint.NrDllForCard, page.Diagnosis));
        AssertHintIsUsable(fx, page, NrFixHint.NrDllForCard);
    }

    // Behind the NR Cost Scaler the owner's content is nvngx_dlssnr_real.dll (Update All's helper reads it there): the proxy
    // under the owner's name is not "changed outside RHI"; and while the scaler wraps the DLL, the owner's list and row are
    // held, so the hint names the scaler's row first.
    [Fact]
    public async Task F1_F2_BehindTheNrCostScaler_TheRealDllIsChecked_AndTheScalerRowComesFirst()
    {
        var g = MakeGame("Scaled Game", For50);
        using var fx = await StartAsync(g, seed: fx =>
        {
            NrGpuGames.SeedOwner(fx.Records, Listed(fx), ManagedComponentKind.Dlss5Feeder, g.Nr,
                new Dictionary<string, string> { [NeuralRenderingDllSwap.MetaDllVersion] = For50 });
            File.Move(g.Nr, Path.Combine(g.Bin, NrCostScalerService.RealDllName));
            File.WriteAllBytes(g.Nr, CacheForeignFileRejectionTests.Pe(0x8664, 8192, 9)); // the scaler's proxy
            Record(fx, ManagedComponentKind.NrCostScaler, g.Bin, [g.Nr], new Dictionary<string, string> { ["NrCostScaler.Owner"] = "DLSS5 Feeder" });
        });

        var page = await OpenAsync(fx);

        Assert.Equal(NrDllFit.NotForThisCard, page.Diagnosis.Dll.Fit);
        Assert.Equal("nr-cost-scaler-remove", NeuralRenderingCheckDialogViewModel.FixControl(NrFixHint.NrDllForCard, page.Diagnosis));
        AssertHintIsUsable(fx, page, NrFixHint.NrDllForCard);
        Assert.NotNull(NrCostScalerService.OwnerChangeRefusal(fx.Records, Listed(fx), ManagedComponentKind.Dlss5Feeder)); // the list would be refused
    }
}
