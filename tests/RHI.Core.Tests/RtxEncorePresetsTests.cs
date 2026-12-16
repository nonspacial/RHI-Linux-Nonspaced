using RHI.Core.Deployment;
using RHI.Core.Models;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// #363 (upstream 2.9.5 37a9fd8d): RTX Encore presets — six named slots shared by every game: Save current stores this game's
/// ⚙ settings, Apply writes them into another game's rtx-encore.jsonc (one journaled write on its record), rename and clear.
/// </summary>
public sealed partial class RtxEncoreDeploymentServiceTests
{
    [Fact]
    public async Task Presets_SaveFromOneGame_ApplyToAnother_KeepTheNeuralRenderingChoiceAndTheName()
    {
        var service = Service(new EncoreHandler());
        Assert.True((await service.InstallAsync(_game)).Success);
        Assert.True((await service.SetConfigValueAsync(_game, "frameGeneration", "multiplier", "6")).Success);
        Assert.True((await service.SetConfigValueAsync(_game, "renderingEngines", "frameGenerationEngine", "xefg")).Success);
        var saved = service.PresetValues(_game)!;
        Assert.Equal(RtxEncoreSettings.All.Count, saved.Count);
        Assert.Equal("6", saved["frameGeneration|multiplier"]);
        Assert.Equal("true", saved["imageQuality|frameProtection"]); // a setting the file lacks: its default, as upstream

        var store = new RtxEncorePresetStore(Path.Combine(_root, "presets.json"));
        var slots = store.Load();
        Assert.Equal(RtxEncorePresetStore.SlotCount, slots.Length);
        slots[2] = new RtxEncorePreset { Name = "High FG", Values = new Dictionary<string, string>(saved) };
        store.Save(slots);
        var reloaded = new RtxEncorePresetStore(Path.Combine(_root, "presets.json")).Load();
        Assert.Equal("High FG", reloaded[2]!.Name);
        Assert.Null(reloaded[0]);

        // Another game: its own file goes to the preset's values; a value the ⚙ could never write is not copied.
        Assert.True((await service.SetConfigValueAsync(_game, "frameGeneration", "multiplier", "2")).Success);
        reloaded[2]!.Values["frameGeneration|mode"] = "not-a-mode";
        var applied = await service.ApplyPresetAsync(_game, reloaded[2]!);

        Assert.True(applied.Success, applied.Message);
        var text = File.ReadAllText(service.ConfigPath(_game)!);
        Assert.Equal("6", RtxEncoreConfig.Get(text, "frameGeneration", "multiplier"));
        Assert.Equal("xefg", RtxEncoreConfig.Get(text, "renderingEngines", "frameGenerationEngine"));
        Assert.NotEqual("not-a-mode", RtxEncoreConfig.Get(text, "frameGeneration", "mode"));
        var record = _records.Find(_game, ManagedComponentKind.RtxEncore)!;
        Assert.Equal(FileHash.Sha256Hex(service.ConfigPath(_game)!), record.Files.Single(f => f.Path == service.ConfigPath(_game)).Sha256);
    }

    [Fact]
    public async Task Presets_RefusedWhileRtxEncoreIsNotInstalled()
    {
        var service = Service(new EncoreHandler());
        Assert.Null(service.PresetValues(_game));
        var result = await service.ApplyPresetAsync(_game, new RtxEncorePreset { Values = { ["frameGeneration|multiplier"] = "6" } });
        Assert.False(result.Success);
        Assert.StartsWith(ComponentSettingsFile.NotInstalledPrefix, result.Message, StringComparison.Ordinal);
    }
}

[Collection(UiLanguageCollection.Name)]
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class RtxEncorePresetsPresenterTests
{
    [Fact]
    public async Task Slots_AreLabelledAndRenamed_AndSaveIsRefusedWithoutRtxEncore()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var presenter = new RtxEncorePresetsPresenter(fx.Vm, new RtxEncorePresetStore(Path.Combine(fx.Root, "presets.json")));

        Assert.Equal(["Slot 1 (empty)", "Slot 2 (empty)", "Slot 3 (empty)", "Slot 4 (empty)", "Slot 5 (empty)", "Slot 6 (empty)"], presenter.SlotLabels);
        Assert.False(presenter.CanEdit);
        Assert.Equal(RHI.Desktop.Localization.UiLocalizationService.Text("Rep.InstallFirst"), await presenter.SaveSlotAsync(0));
        Assert.Null(presenter.Slot(0));
        Assert.Null(presenter.Rename(0, "Nothing here")); // an empty slot has no name to change
        Assert.Equal("Slot 1 (empty)", presenter.Label(0));
    }

    // Sol r4 S16: Save current / Overwrite reads the game's settings through RTX Encore's gate, after the ⚙ writes queued
    // before it, and is greyed out while one is in flight; a preset saved right after a change holds the new value.
    [Fact]
    public async Task SaveCurrent_WhileASettingWaitsForTheGate_IsGreyedOut_AndSavesTheNewValue()
    {
        var root = Path.Combine(Path.GetTempPath(), $"rhi-rep-s16-{Guid.NewGuid():N}");
        var folder = Directory.CreateDirectory(Path.Combine(root, "Hades")).FullName;
        File.WriteAllText(Path.Combine(folder, "Hades.exe"), "MZ");
        try
        {
            using var fx = await ViewModelFixture.StartAsync([new DetectedGame { Name = "Hades", Source = "Steam", SteamAppId = 1145360, InstallPath = folder, BinaryDirectory = folder }]);
            fx.Vm.SelectedGame = fx.Vm.Games.Single().Game;
            var game = fx.Vm.SelectedGame!;
            var proxy = Path.Combine(folder, "winmm.dll");
            File.WriteAllText(proxy, "RTX Encore");
            var record = new LinuxDeploymentRecord
            {
                GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = ManagedComponentKind.RtxEncore, BinaryDirectory = folder,
                Files = [new LinuxDeployedFile { Path = proxy, Sha256 = FileHash.Sha256Hex(proxy) }]
            };
            record.Metadata["RtxEncore.Name"] = "winmm.dll";
            fx.Records.Upsert(record);
            var presenter = new RtxEncorePresetsPresenter(fx.Vm, new RtxEncorePresetStore(Path.Combine(fx.Root, "presets.json")));
            var configPath = fx.Managed.RtxEncore!.ConfigPath(game)!;
            var frameLimit = FgSettingsBuilder.RtxEncore(configPath, fx.Vm.SetRtxEncoreSettingAsync)[0].Rows
                .Single(row => row.IsNumber && row.Label == RHI.Desktop.Localization.UiLocalizationService.Text("Enc.FrameLimit"));
            Assert.True(presenter.CanSave);

            var hold = await fx.Managed.RtxEncore.HoldMutationsForTestingAsync(); // another RTX Encore change is under way
            frameLimit.NumberText = "141";
            Assert.False(presenter.CanSave); // Save current / Overwrite greyed while the write waits
            var save = presenter.SaveSlotAsync(0);
            await Task.Delay(200);
            Assert.False(save.IsCompleted);
            hold.Dispose();
            var line = await save.WaitAsync(TimeSpan.FromSeconds(30));
            await frameLimit.Pending!.WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Equal(RHI.Desktop.Localization.UiLocalizationService.Format("Rep.Saved", presenter.Label(0)), line);
            Assert.Equal("141", presenter.Slot(0)!.Values["nativeMenuFeatures|reflexFrameLimit"]);
            Assert.True(presenter.CanSave);
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    // Gate (LibraryState contract): the presets file goes through the view models' one save path, so a refused save is
    // reported with what was not saved, and the slot stays as it was.
    [Fact]
    public async Task ARefusedPresetsSave_IsReported_AndTheSlotStays()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var blocker = Path.Combine(fx.Root, "not-a-folder");
        File.WriteAllText(blocker, "a file where the presets folder would be");
        var presenter = new RtxEncorePresetsPresenter(fx.Vm, new RtxEncorePresetStore(Path.Combine(blocker, "presets.json")));

        var refused = presenter.Clear(0);

        Assert.NotNull(refused);
        Assert.Contains(RHI.Desktop.Localization.UiLocalizationService.Text("Rep.WhatPresets"), refused, StringComparison.Ordinal);
        Assert.Null(presenter.Slot(0));
    }
}
