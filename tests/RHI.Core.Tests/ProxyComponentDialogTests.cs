using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// The FG 20/30 unlock, standalone DLSS Enabler and Universal MFG dialogs as view models (epic #89 unit 7): choices
/// save through the shell and go back when refused; Check / Update run under the busy gate, and the dialog's own
/// Cancel (the overlay's is behind the modal) shows only while its update can still stop, and stops it.
/// </summary>
[Collection(UiLanguageCollection.Name)]
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class ProxyComponentDialogTests
{
    [Fact]
    public async Task AChoice_IsSaved_AndARefusedSave_PutsTheDropdownBack()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        await AddAsync(fx, "Alpha Quest");
        using var dialog = new ProxyComponentDialogViewModel(fx.Vm, ProxyComponentDialogKind.DlssEnabler);
        Assert.True(dialog.CanChoose);
        Assert.False(dialog.IsInstalled);
        var other = dialog.ProxyOptions.First(name => name != dialog.SelectedProxy);

        dialog.SelectedProxy = other;
        Assert.Equal(other, fx.Vm.GetStandaloneDlssEnablerPreferences().ProxyName);

        var stored = dialog.SelectedProxy;
        using (fx.Vm.Operations.TryBegin("test"))
            dialog.SelectedProxy = dialog.ProxyOptions.First(name => name != stored);
        Assert.Equal(stored, dialog.SelectedProxy); // refused while busy: back to what is saved
        Assert.Equal(UiLocalizationService.Text("Vm.AnotherRHIOperationAlreadyRunning"), dialog.Message);
    }

    /// <summary>
    /// Review w3 minor 4: the TwoWay ComboBox writes null back when the stored value is not among its options (a Bink
    /// proxy Universal MFG no longer offers) or its items reset. An empty dropdown is not a choice: it must never save the
    /// component's default over the user's saved preference, and a later choice in the other dropdown keeps the stored value.
    /// </summary>
    [Theory]
    [InlineData(ProxyComponentDialogKind.Dlssg2030)]
    [InlineData(ProxyComponentDialogKind.DlssEnabler)]
    [InlineData(ProxyComponentDialogKind.UniversalMfg)]
    public async Task AnEmptySelection_NeverSavesTheDefault(ProxyComponentDialogKind kind)
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        await AddAsync(fx, "Alpha Quest");
        (string? Gpu, string Proxy) Stored() => kind switch
        {
            ProxyComponentDialogKind.Dlssg2030 => (fx.Vm.GetDlssg2030Preferences().GpuGeneration, fx.Vm.GetDlssg2030Preferences().ProxyName),
            ProxyComponentDialogKind.DlssEnabler => (null, fx.Vm.GetStandaloneDlssEnablerPreferences().ProxyName),
            _ => (fx.Vm.GetRtx40MfgPreferences().GpuGeneration, fx.Vm.GetRtx40MfgPreferences().ProxyName)
        };
        string chosenProxy, chosenGpu = "";
        using (var first = new ProxyComponentDialogViewModel(fx.Vm, kind))
        {
            chosenProxy = first.ProxyOptions.First(name => name != first.SelectedProxy);
            first.SelectedProxy = chosenProxy;
            if (first.HasGpu)
                first.SelectedGpu = chosenGpu = first.GpuOptions.FirstOrDefault(gpu => gpu != first.SelectedGpu) ?? first.SelectedGpu!;
        }
        var saved = Stored();
        Assert.Equal(chosenProxy, saved.Proxy);

        using var dialog = new ProxyComponentDialogViewModel(fx.Vm, kind);
        dialog.SelectedProxy = null;
        if (dialog.HasGpu) dialog.SelectedGpu = null;
        Assert.Equal(saved, Stored());
        Assert.Equal("", dialog.Message); // nothing was saved, so nothing to report

        if (!dialog.HasGpu) return;
        var otherGpu = dialog.GpuOptions.FirstOrDefault(gpu => gpu != chosenGpu) ?? chosenGpu; // FG 20/30 offers one generation
        dialog.SelectedGpu = otherGpu; // the proxy dropdown is still empty: its stored value stays
        Assert.Equal((otherGpu, chosenProxy), Stored());
    }

    [Theory]
    [InlineData(ProxyComponentDialogKind.Dlssg2030, ManagedComponentKind.Dlssg2030Unlock, "Ui.Dlssg2030Title", false)] // #281: no GPU generation
    [InlineData(ProxyComponentDialogKind.DlssEnabler, ManagedComponentKind.DlssEnablerStandalone, "Ui.DlssEnablerStandaloneTitle", false)]
    [InlineData(ProxyComponentDialogKind.UniversalMfg, ManagedComponentKind.Rtx40MfgStandalone, "Ui.Rtx40MfgTitle", false)] // #278: no GPU generation
    public async Task EachDialog_ShowsItsComponent_AndLocksItsChoicesOnceInstalled(ProxyComponentDialogKind kind, ManagedComponentKind component, string titleKey, bool hasGpu)
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var game = await AddAsync(fx, "Alpha Quest");
        using (var fresh = new ProxyComponentDialogViewModel(fx.Vm, kind))
        {
            Assert.Equal((UiLocalizationService.Text(titleKey), hasGpu, true, false), (fresh.Title, fresh.HasGpu, fresh.CanChoose, fresh.IsInstalled));
            Assert.EndsWith("— Alpha Quest", fresh.WindowTitle, StringComparison.Ordinal);
        }
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = component, BinaryDirectory = game.InstallPath, Version = "1.0"
        });
        using var installed = new ProxyComponentDialogViewModel(fx.Vm, kind);
        Assert.Equal((false, true), (installed.CanChoose, installed.IsInstalled));
        Assert.False(string.IsNullOrWhiteSpace(installed.InstalledText));
    }

    [Fact]
    public async Task AnUpdateCancelledWhileAStepThrows_SaysCancelled_AndFreesTheGate()
    {
        // The gate run's timing of the test below: Cancel lands while the update hashes a file, which throws instead of
        // returning a refusal. The command must not fault.
        using var fx = await ViewModelFixture.StartAsync([]);
        await AddAsync(fx, "Alpha Quest");
        using var cancel = new CancellationTokenSource();

        var (result, shown) = await fx.Vm.RunComponentUpdateAsync((_, token) =>
        {
            cancel.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(ComponentOperationResult.Ok("unreachable"));
        }, cancel.Token);

        Assert.False(result.Success);
        Assert.Equal(UiLocalizationService.Text("Vm.OperationCancelled"), shown);
        Assert.False(fx.Vm.IsBusy);
    }

    [Fact]
    public async Task AnInstalledComponent_UpdatesUnderTheGate_AndTheDialogsOwnCancelStopsIt()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var game = await AddAsync(fx, "Alpha Quest");
        var proxy = Path.Combine(game.InstallPath, "dxgi.dll");
        File.WriteAllBytes(proxy, [0x4D, 0x5A, 1, 2, 3]);
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.DlssEnablerStandalone,
            BinaryDirectory = game.InstallPath, Version = "1.0",
            Metadata = new(StringComparer.OrdinalIgnoreCase) { ["DLSSEnabler.ProxyName"] = "dxgi.dll" },
            Files = [new LinuxDeployedFile { Path = proxy, ExistedBeforeInstall = false, Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(proxy))) }]
        });
        using var dialog = new ProxyComponentDialogViewModel(fx.Vm, ProxyComponentDialogKind.DlssEnabler);
        Assert.False(dialog.ShowCancel);
        var stall = 1;
        fx.HangWhen = _ => Volatile.Read(ref stall) == 1;

        var update = dialog.UpdateCommand.ExecuteAsync(null);
        for (var i = 0; i < 400 && !dialog.ShowCancel && !update.IsCompleted; i++) await Task.Delay(25);
        Assert.True(dialog.ShowCancel, $"busy={fx.Vm.IsBusy} kind={fx.Vm.Operations.CurrentKind} msg={dialog.Message}");
        Assert.Equal("component-update", fx.Vm.Operations.CurrentKind);
        Volatile.Write(ref stall, 0);
        dialog.Operations.CancelCommand.Execute(null);
        await update.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(dialog.ShowCancel);
        Assert.False(dialog.IsUpdating);
        Assert.False(fx.Vm.IsBusy);
        Assert.Equal(UiLocalizationService.Text("Vm.OperationCancelled"), dialog.Message);
    }

    // #284: with ASI Loader as winmm.dll the list offers winmmHooked.dll after it; names in use are shown with their
    // component and cannot be chosen; choosing the Hooked name saves it.
    [Fact]
    public async Task ExtraNameList_GreysNamesInUse_AndOffersAsiLoadersHookedName()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var game = await AddAsync(fx, "Hooked Quest");
        LinuxDeploymentRecord Held(ManagedComponentKind kind, string name, string key) => new()
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = kind, BinaryDirectory = game.BinaryDirectory!,
            Version = "1", Files = [new LinuxDeployedFile { Path = Path.Combine(game.BinaryDirectory!, name) }],
            Metadata = new(StringComparer.OrdinalIgnoreCase) { [key] = name }
        };
        fx.Records.Upsert(Held(ManagedComponentKind.UltimateAsiLoader, "winmm.dll", "UAL.ProxyName"));
        fx.Records.Upsert(Held(ManagedComponentKind.Rtx40MfgStandalone, "dxgi.dll", "UniversalMFG.ProxyName"));
        using var dialog = new ProxyComponentDialogViewModel(fx.Vm, ProxyComponentDialogKind.DlssEnabler);

        var names = dialog.ProxyNameOptions.Select(o => o.Name).ToArray();
        Assert.Equal(names.ToList().IndexOf("winmm.dll") + 1, names.ToList().IndexOf("winmmHooked.dll"));
        var inUse = dialog.ProxyNameOptions.Single(o => o.Name == "dxgi.dll");
        Assert.False(inUse.IsFree);
        Assert.Equal("dxgi.dll — in use by Universal MFG Unlocker", inUse.Display);
        Assert.False(dialog.ProxyNameOptions.Single(o => o.Name == "winmm.dll").IsFree);
        var hooked = dialog.ProxyNameOptions.Single(o => o.Name == "winmmHooked.dll");
        Assert.True(hooked.IsFree);
        Assert.Equal("winmmHooked.dll — loaded by ASI Loader", hooked.Display);
        Assert.Equal("version.dll", dialog.SelectedProxyItem!.Name);

        dialog.SelectedProxyItem = inUse;
        Assert.Equal("version.dll", dialog.SelectedProxyItem!.Name); // a name in use is never chosen
        Assert.Equal("version.dll", fx.Vm.GetStandaloneDlssEnablerPreferences().ProxyName);

        dialog.SelectedProxyItem = hooked;
        Assert.Equal("winmmHooked.dll", fx.Vm.GetStandaloneDlssEnablerPreferences().ProxyName);
    }

    private static async Task<DetectedGame> AddAsync(ViewModelFixture fx, string name)
    {
        var game = fx.Game(name);
        var (added, message) = await fx.Vm.ManualGames.TryAddManualGameAsync(new()
        {
            Name = name, InstallPath = game.InstallPath, ExecutablePath = game.ExecutablePath, Runner = "Manual Windows"
        });
        Assert.True(added, message);
        await fx.WhenSelectionProbeIdleAsync(TimeSpan.FromSeconds(60));
        return fx.Vm.SelectedGame!;
    }

    // w13 final review m5: since #261 the 0.4 package picks its kernels itself and RHI writes no Router=; the dialog's
    // notes say so in both languages instead of the retired "Router=SM75" / "SM75 proxy" wording.
    [Theory]
    [InlineData("en-US")]
    [InlineData("pt-BR")]
    public void Dlssg2030Notes_DescribeThePackageDetectingTheCard_NotTheRetiredRouter(string language)
    {
        var route = UiLocalizationService.TextFor(language, "Ui.Dlssg2030RouteNote");
        var compatibility = UiLocalizationService.TextFor(language, "Ui.Dlssg2030CompatibilityNote");

        foreach (var note in new[] { route, compatibility })
        {
            Assert.DoesNotContain("Router=SM75", note, StringComparison.Ordinal);
            Assert.DoesNotContain("SM75", note, StringComparison.Ordinal);
        }
        Assert.Contains("Router=", route, StringComparison.Ordinal);
        Assert.Contains("0.4", route, StringComparison.Ordinal);
    }
}
