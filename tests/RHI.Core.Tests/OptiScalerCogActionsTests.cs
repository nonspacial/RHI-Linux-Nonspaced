using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// w15/nr-optiscaler (#370, upstream 2.9.6.4 3bbe3271 / 110ea974, 2.9.6.10): the OptiScaler ⚙'s Install / Reinstall and
/// Uninstall beside Check now (the row's own steps, run with the ⚙ closed; the ⚙ opens again only for the same game) and
/// its Load as ASI row beside the DLL name, which it greys out.
/// </summary>
[Collection(UiLanguageCollection.Name)]
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class OptiScalerCogActionsTests
{
    private static DetectedGame Dx12(ViewModelFixture fx, string name)
    {
        var game = fx.Game(name);
        game.GraphicsApi = GraphicsApi.DirectX12;
        File.WriteAllBytes(game.ExecutablePath!, CacheForeignFileRejectionTests.Pe(0x8664, 4096, 1));
        return game;
    }

    [Fact]
    public async Task TheVersionCard_HasInstallThenUninstallAfterCheckNow_AndInstallRunsTheRowsStep_ReopeningOnlyForTheSameGame()
    {
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        var alpha = Dx12(fx, "Alpha Os");
        var beta = Dx12(fx, "Beta Os");
        foreach (var game in new[] { alpha, beta })
            Assert.True((await fx.Vm.ManualGames.TryAddManualGameAsync(new()
            {
                Name = game.Name, InstallPath = game.InstallPath, ExecutablePath = game.ExecutablePath, Runner = "Manual Windows"
            })).Added);
        fx.Vm.SelectedGame = fx.Vm.Games.Single(row => row.Name == alpha.Name).Game;
        await fx.WhenSelectionProbeIdleAsync(TimeSpan.FromSeconds(60));
        var selected = fx.Vm.SelectedGame!;

        using var model = new OptiScalerSettingsDialogViewModel(fx.Vm, fx.Vm.GetOptiScalerAdvancedSettings());
        Assert.Equal("Install", model.InstallText);
        Assert.False(model.ShowUninstall); // RHI's OptiScaler is not installed
        Assert.False(model.AsiOn);

        // Upstream's row: [version line] Check now, Update (only with an update), Install / Reinstall, Uninstall; Load as ASI
        // right after the DLL name. Read from the ⚙'s layout (Views/Dialogs/OptiScalerSettingsDialogView.axaml).
        var doc = System.Xml.Linq.XDocument.Load(Path.Combine(LocalizationKeyUsageTests.RepoRoot(), "src", "RHI.Desktop", "Views", "Dialogs", "OptiScalerSettingsDialogView.axaml"));
        System.Xml.Linq.XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var install = doc.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "OptiScalerCogInstall");
        var uninstall = doc.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "OptiScalerCogUninstall");
        var row = install.Parent!;
        Assert.Same(row, uninstall.Parent);
        var columns = row.Elements().Select(e => (e.Name.LocalName, (string?)e.Attribute("Content"), (string?)e.Attribute("Grid.Column"))).ToList();
        Assert.Equal(("Button", "{l:T Osv.CheckNow}", "1"), columns[1]);
        Assert.Equal(("Button", "{l:T Vm.Update}", "2"), columns[2]);
        Assert.Equal(("Button", "{Binding InstallText}", "3"), columns[3]);
        Assert.Equal(("Button", "{l:T Osv.Uninstall}", "4"), columns[4]);
        Assert.Equal("{Binding !VersionLine.CanUpdate}", (string?)install.Attribute("IsVisible")); // Update does it then
        Assert.Equal("{Binding ShowUninstall}", (string?)uninstall.Attribute("IsVisible"));
        var rows = doc.Descendants().Where(e => e.Name.LocalName == "CogRow").Select(e => (string?)e.Attribute("Label")).ToList();
        Assert.Equal("{l:T Osv.LoadAsAsi}", rows[rows.IndexOf("{l:T Names.DllNameLabel}") + 1]);

        // Install asks the host to close the ⚙, run the row's own install, then reopen.
        Func<Task>? step = null;
        model.CloseRunAndReopenRequested += requested => step = requested;
        model.InstallFromCogCommand.Execute(null);
        Assert.NotNull(step);
        fx.Vm.StatusText = "";
        await step!();
        Assert.NotEqual("", fx.Vm.StatusText); // the row's step ran (offline: it says why it could not install)
        Assert.True(fx.Vm.IsStillSelected(selected));

        // Another game picked meanwhile: the ⚙ does not open again over it.
        fx.Vm.SelectedGame = fx.Vm.Games.Single(row => row.Name == beta.Name).Game;
        Assert.False(fx.Vm.IsStillSelected(selected));
    }

    [Fact]
    public async Task LoadAsAsi_On_SavesIt_AndGreysTheDllNameOutOnOptiScalerAsi_OffGivesTheNamesBack()
    {
        UiLocalizationService.Apply("en-US");
        using var fx = await ViewModelFixture.StartAsync([]);
        var game = Dx12(fx, "Asi Os");
        Assert.True((await fx.Vm.ManualGames.TryAddManualGameAsync(new()
        {
            Name = game.Name, InstallPath = game.InstallPath, ExecutablePath = game.ExecutablePath, Runner = "Manual Windows"
        })).Added);
        fx.Vm.SelectedGame = fx.Vm.Games.Single(row => row.Name == game.Name).Game;
        await fx.WhenSelectionProbeIdleAsync(TimeSpan.FromSeconds(60));
        using var model = new OptiScalerSettingsDialogViewModel(fx.Vm, fx.Vm.GetOptiScalerAdvancedSettings());
        Assert.True(model.CanChooseDll);
        // r1 R4: the tip says what RHI Linux does (Wine override, the name Off goes back to), not upstream's "default DLL name".
        Assert.Contains("OptiScaler.asi", model.AsiHelp);
        Assert.Contains("Wine override", model.AsiHelp);
        Assert.Contains("the DLL name saved for this game while it is free, else Automatic", model.AsiHelp);
        Assert.DoesNotContain("Off goes back to the default DLL name", model.AsiHelp);

        model.AsiIndex = 1;
        await model.AsiChanged;

        Assert.True(model.AsiOn);
        Assert.True(fx.Managed.OptiScalerAsiMode(fx.Vm.SelectedGame!));
        Assert.StartsWith(UiLocalizationService.Present(LinuxManagedComponentService.OptiScalerAsiSavedMessage), model.Message);
        Assert.Contains(UiLocalizationService.Present(LinuxManagedComponentService.OptiScalerAsiNoLoaderNote).Trim(), model.Message);
        Assert.False(model.CanChooseDll);
        Assert.Equal(OptiScalerDeploymentService.AsiName, Assert.Single(model.DllOptions).Display);

        model.AsiIndex = 0;
        await model.AsiChanged;

        Assert.False(fx.Managed.OptiScalerAsiMode(fx.Vm.SelectedGame!));
        Assert.True(model.CanChooseDll);
        Assert.Contains(model.DllOptions, option => option.Value == "dxgi.dll");
    }
}
