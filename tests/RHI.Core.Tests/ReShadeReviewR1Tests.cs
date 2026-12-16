using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// w15/reshade review round 1: S1 (a fresh anti-cheat game never gets add-on ReShade from the Shaders/Add-ons manager) and
/// S2 (every user-started install or change asks through the one confirmation, so the VAC notice is never skipped).
/// </summary>
[Collection(UiLanguageCollection.Name)]
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class ReShadeReviewR1Tests
{
    private static async Task<(ViewModelFixture Fx, DetectedGame Game)> StartAsync()
    {
        UiLocalizationService.Apply("en-US");
        var fx = await ViewModelFixture.StartAsync([]);
        var game = fx.Game("Helldivers");
        var (added, message) = await fx.Vm.ManualGames.TryAddManualGameAsync(new()
        {
            Name = game.Name, InstallPath = game.InstallPath, ExecutablePath = game.ExecutablePath, Runner = "Manual Windows"
        });
        Assert.True(added, message);
        await fx.WhenSelectionProbeIdleAsync(TimeSpan.FromSeconds(60));
        return (fx, fx.Vm.SelectedGame!);
    }

    private static ShaderAddonManagerUiSnapshot Catalog() => new(
        [new ReShadeShaderPackInfo("Lilium", "Lilium HDR Shaders", "", "Essential"), new ReShadeShaderPackInfo("Prod80", "prod80", "", "Extra")], [],
        [new ReShadeAddonCatalogItem("01", "Generic Depth", "", null, false, false, true, true), new ReShadeAddonCatalogItem("02", "Two", "", null, false, false, true, true)],
        [], "/tmp/custom-shaders", "/tmp/custom-addons");

    private static ShaderAddonsDialogViewModel Dialog(ViewModelFixture fx)
        => ShaderAddonsDialogViewModel.For(fx.Vm, Catalog(), _ => (true, null), _ => Task.CompletedTask);

    private static void GiveReShade(ViewModelFixture fx, DetectedGame game)
        => fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.ReShade,
            BinaryDirectory = game.BinaryDirectory!, Version = "6.8.0",
            Metadata = { ["ReShade.Channel"] = "Stable", ["ReShade.ShaderPacks"] = "[]" },
        });

    // S1: GetReShadeOptions read an empty record as plain Stable; the manager's install now starts from the game's defaults.
    [Fact]
    public async Task S1_AFreshAntiCheatGame_GetsNoAddonsReShade_FromTheShaderAddonManagersApply()
    {
        var (fx, game) = await StartAsync();
        using var _ = fx;
        game.ManifestNoAddonReShade = true;
        ReShadeInstallOptions? installed = null;
        fx.Managed.ReShadeApplyForTesting = (_, options, _) => { installed = options; return Task.FromResult(ComponentOperationResult.Ok("installed")); };
        var dialog = Dialog(fx);
        dialog.ShaderChoose = true;
        dialog.TickShaders(["Lilium"]);

        await dialog.ApplyCommand.ExecuteAsync(null);

        Assert.NotNull(installed);
        Assert.Equal(ReShadeChannel.NoAddons, installed!.Channel);
        Assert.Equal(ReShadeChannel.NoAddons, fx.Managed.GetReShadeOptions(game).Channel);

        // A game with RHI's ReShade keeps its installed profile.
        GiveReShade(fx, game);
        Assert.Equal(ReShadeChannel.Stable, fx.Managed.GetReShadeOptions(game).Channel);
    }

    // S2: the ReShade ⚙'s Apply, the manager's install (no ReShade yet) and the manager's Apply (ReShade there) each ask
    // the VAC question; Cancel changes nothing.
    [Fact]
    public async Task S2_EveryUserStartedReShadePath_AsksTheVacQuestion_AndCancelChangesNothing()
    {
        var (fx, game) = await StartAsync();
        using var _ = fx;
        game.Vac = GameVacStatus.Yes;
        var asked = new List<string>();
        fx.Vm.ConfirmDismissibleAsync = notice => { asked.Add(notice.Key); return Task.FromResult(new DismissibleNoticeAnswer(false, false)); };
        var installs = 0;
        fx.Managed.ReShadeApplyForTesting = (_, _, _) => { installs++; return Task.FromResult(ComponentOperationResult.Ok("installed")); };

        await fx.Vm.ReShadeProfile.ApplyReShadeProfileCommand.ExecuteAsync(null); // the ⚙'s Setup › Apply
        Assert.Equal([InstallNoticePresenter.VacKey(game)], asked);

        var install = Dialog(fx);
        install.ShaderChoose = true;
        install.TickShaders(["Lilium"]);
        await install.ApplyCommand.ExecuteAsync(null); // the manager's install
        Assert.Equal(2, asked.Count);

        GiveReShade(fx, game);
        var apply = Dialog(fx);
        apply.ShaderChoose = true;
        apply.TickShaders(["Lilium"]);
        await apply.ApplyCommand.ExecuteAsync(null); // the manager's Apply with ReShade there
        Assert.Equal(3, asked.Count);
        Assert.All(asked, key => Assert.Equal(InstallNoticePresenter.VacKey(game), key));
        Assert.Equal(0, installs);
        var choice = fx.Managed.ShaderSets!.ChoiceFor(game)!;
        Assert.False(choice.Saved); // nothing saved on Cancel (the record's migration rule answers until then)
        Assert.DoesNotContain("Lilium", choice.ShaderPackIds);
    }

    // S3: a Global + Select pick that later turns global stays the game's own, through the dialog and the store, so
    // removing it from the global set afterwards leaves it in the game.
    [Fact]
    public async Task S3_GlobalSelect_KeepsAPerGamePickThatLaterTurnsGlobal()
    {
        var (fx, game) = await StartAsync();
        using var _ = fx;
        GiveReShade(fx, game);
        var sets = fx.Managed.ShaderSets!;
        sets.SetGlobalShaderPackIds(["Lilium"]);
        sets.SetGlobalAddonIds([]);

        var first = Dialog(fx);
        first.ShaderGlobalSelect = true;
        first.TickShaders(["Prod80"]);
        first.AddonGlobalSelect = true;
        first.Addons.Single(row => row.Id == "02").IsChecked = true;
        await first.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(["Prod80"], sets.ChoiceFor(game)!.ShaderPackIds);
        Assert.Equal(["02"], sets.ChoiceFor(game)!.AddonIds);

        sets.SetGlobalShaderPackIds(["Lilium", "Prod80"]); // the game's picks become global too
        sets.SetGlobalAddonIds(["02"]);
        var second = Dialog(fx); // shows them locked; Apply must not drop them
        Assert.False(second.ShaderItems.OfType<ShaderPackRow>().Single(row => row.Id == "Prod80").CanToggle);
        await second.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(["Prod80"], sets.ChoiceFor(game)!.ShaderPackIds);
        Assert.Equal(["02"], sets.ChoiceFor(game)!.AddonIds);

        sets.SetGlobalShaderPackIds(["Lilium"]); // and global again without them: the game keeps its own
        sets.SetGlobalAddonIds([]);
        Assert.Contains("Prod80", fx.Managed.EffectiveShaderPacks(game)!);
        Assert.Equal(["02"], fx.Managed.EffectiveAddons(game)!.Ids);
    }

    // Review round 2, S5: a saved pick the user unticks in Select during this dialog is not brought back as the game's own
    // when they then switch to Global + Select (the global set has it too) and Apply.
    [Fact]
    public async Task S5_APickUntickedInSelect_IsNotSavedAsTheGamesOwn_AfterSwitchingToGlobalSelect()
    {
        var (fx, game) = await StartAsync();
        using var _ = fx;
        GiveReShade(fx, game);
        var sets = fx.Managed.ShaderSets!;
        sets.SetGlobalShaderPackIds(["Lilium", "Prod80"]);
        sets.SetGlobalAddonIds(["02"]);
        sets.SetShaderMode(game, ShaderAddonMode.Select, ["Prod80"]);
        sets.SetAddonMode(game, ShaderAddonMode.Select, ["02"]);
        var dialog = Dialog(fx);
        Assert.True(dialog.ShaderChoose && dialog.AddonChoose);

        dialog.TickShaders([]); // untick Prod80
        dialog.Addons.Single(row => row.Id == "02").IsChecked = false;
        dialog.ShaderGlobalSelect = true;
        dialog.AddonGlobalSelect = true;
        await dialog.ApplyCommand.ExecuteAsync(null);

        var choice = sets.ChoiceFor(game)!;
        Assert.Equal((ShaderAddonMode.GlobalSelect, ShaderAddonMode.GlobalSelect), (choice.ShaderMode, choice.AddonMode));
        Assert.Empty(choice.ShaderPackIds);
        Assert.Empty(choice.AddonIds);
    }
}
