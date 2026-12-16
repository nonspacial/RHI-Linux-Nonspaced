using RHI.Desktop.Localization;
using RHI.Desktop.Tune;
using RHI.Platform.Linux.Hdr;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// #347: the preset list (add, rename, order, hide, delete, reset; a file an older build saved), the plan preview (what Tune
/// does and what it skips, with why) and the Linux NVIDIA items (the game's launch settings, read and written back exactly).
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class TunePresetTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-tune-").FullName;

    public TunePresetTests() => UiLocalizationService.Apply("en-US");

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void Presets_AddRenameMoveHideDeleteAndReset_AsUpstream()
    {
        var store = new TunePresetStore();
        var builtIn = Assert.Single(store.Presets);
        Assert.Equal(TunePresetStore.BuiltInName, builtIn.Name);
        Assert.Equal(4 + 4 + 3, builtIn.StepCount); // ReShade, RenoDX, ReLimiter, DOF Fix; four files; three presets

        var a = store.Add("Competitive")!;
        var b = store.Add("Quality", copyFrom: a)!;
        Assert.Null(store.Add("competitive")); // names are unique, case aside
        Assert.Equal("A preset with that name already exists.", store.ValidateName(" competitive ", null));
        Assert.Equal("Enter a name.", store.ValidateName("  ", null));
        Assert.NotNull(store.ValidateName(new string('x', TunePresetStore.MaxNameLength + 1), null));
        Assert.Null(store.ValidateName("Competitive", a)); // its own name

        Assert.True(store.Rename(b, "Eye candy"));
        Assert.True(store.Move(b, -1));
        Assert.Equal([TunePresetStore.BuiltInName, "Eye candy", "Competitive"], store.Presets.Select(p => p.Name));
        Assert.False(store.Move(store.Presets[0].Id, -1)); // already first

        Assert.True(store.SetHidden(TunePresetStore.BuiltInId, true));
        Assert.Equal(["Eye candy", "Competitive"], store.Visible.Select(p => p.Name));

        Assert.False(store.Delete(TunePresetStore.BuiltInId)); // RHI Tuned is reset instead
        Assert.True(store.Delete(a));
        var changed = store.Get(TunePresetStore.BuiltInId)!;
        changed.ReShade = false;
        changed.Nvidia.Clear();
        Assert.True(store.Update(changed));
        Assert.True(store.ResetBuiltIn());
        var reset = store.Get(TunePresetStore.BuiltInId)!;
        Assert.True(reset.ReShade);
        Assert.Equal("13", reset.Nvidia[TuneItemKeys.SrPreset]);
        Assert.True(reset.Hidden); // its place and hidden state stay
        Assert.Equal(TunePresetStore.BuiltInId, store.Presets[0].Id);

        while (store.Presets.Count < TunePresetStore.MaxPresets) Assert.NotNull(store.Add("P" + store.Presets.Count));
        Assert.Null(store.Add("One too many"));
    }

    /// <summary>A file written by an older build (2.9.6.3's shape: no DOF Fix, no MFG, no Linux fields) still loads and plans.</summary>
    [Fact]
    public void AFileAnOlderBuildSaved_Loads_TheBuiltInComesBack_AndUnknownSettingsAreSkippedWithWhy()
    {
        var path = Path.Combine(_root, "tune-presets.json");
        File.WriteAllText(path, """
            {
              "Presets": [
                { "Id": "t1a2b3c4d", "Name": "  Old one  ", "ReShade": true, "HdrMod": "RenoDX", "DlssSr": "Newest",
                  "NrMethod": "DLSS5ToolBridge", "Extras": { "FutureExtra": "", "DXVK": "Development" },
                  "Nvidia": { "DrvVSync": "1", "DlssSrPreset": "11", "SomethingNew": "3" } }
              ]
            }
            """);
        var file = new TunePresetFile(path);
        var store = new TunePresetStore();
        store.Load(file.Load(out var unreadable));

        Assert.False(unreadable);
        Assert.True(store.ShowOnGamePages); // the switch didn't exist then: on, as upstream's default
        Assert.Equal([TunePresetStore.BuiltInId, "t1a2b3c4d"], store.Presets.Select(p => p.Id));
        var old = store.Get("t1a2b3c4d")!;
        Assert.Equal("Old one", old.Name);
        Assert.False(old.DofFix);

        var plan = TunePlanner.Build(old, Facts());
        Assert.Equal("Not in RHI Linux: not available on Linux: Wine and Proton already run Direct3D 8–11 through DXVK; RHI Linux's DXVK HDR build is dx9-hdr",
            Skip(plan, "Extra:DXVK"));
        Assert.Equal("This build of RHI doesn't know this Extra", Skip(plan, "Extra:FutureExtra"));
        Assert.Equal("DLSS5 Tool + DX11 Bridge isn't in RHI Linux", Skip(plan, "NeuralRendering"));
        Assert.Equal("An NVIDIA driver profile setting; there is none under Wine/Proton", Skip(plan, "DrvVSync"));
        Assert.Equal("This build of RHI doesn't know this setting", Skip(plan, "SomethingNew"));

        // Saving keeps what it doesn't know, so a later build still finds it
        file.Save(store.Snapshot());
        var again = new TunePresetStore();
        again.Load(file.Load(out _));
        Assert.Equal("3", again.Get("t1a2b3c4d")!.Nvidia["SomethingNew"]);
        Assert.True(again.Get("t1a2b3c4d")!.Extras.ContainsKey("FutureExtra"));
    }

    private static TuneGameFacts Facts(Action<TuneGameFacts>? change = null, bool nvidia = true, bool overrideOn = false,
        Dictionary<string, TuneComponentFacts>? components = null, Dictionary<string, string>? now = null)
    {
        var facts = new TuneGameFacts
        {
            GameName = "Game",
            Components = components ?? new(StringComparer.OrdinalIgnoreCase)
            {
                [TuneComponentIds.ReShade] = new(true, null),
                [TuneComponentIds.RenoDx] = new(false, "No RenoDX mod for this game."),
                [TuneComponentIds.Luma] = new(false, null),
                [TuneComponentIds.ReLimiter] = new(false, null),
                [TuneComponentIds.DisplayCommander] = new(false, null),
                [TuneComponentIds.OptiScaler] = new(false, null),
            },
            Dlls = new(StringComparer.OrdinalIgnoreCase)
            {
                [TuneDllSlots.Sr] = new(true, "310.1.0.0", ["310.5.3", "310.4.0"]),
                [TuneDllSlots.Rr] = new(false, null, ["310.5.3"]),
                [TuneDllSlots.Fg] = new(true, "310.5.3", ["310.5.3"]),
                [TuneDllSlots.Sl] = new(true, "2.7.0", ["2.9.0"]),
            },
            NvidiaWhyNot = nvidia ? null : "The game's NVIDIA settings aren't offered (an NVIDIA card, and a launch that takes launch variables)",
            FrameGenerationOffered = false,
            FrameGenerationPresetOffered = false,
            FpsLimitOffered = true,
            TextureFilteringOffered = false,
            OverrideOn = overrideOn,
            NvidiaNow = now ?? new(StringComparer.OrdinalIgnoreCase) { [TuneItemKeys.SrPreset] = "0", [TuneItemKeys.FpsLimit] = "global", [TuneItemKeys.MfgMode] = "0" },
        };
        change?.Invoke(facts);
        return facts;
    }

    private static string? Skip(TunePlan plan, string id) => plan.Steps.Single(s => s.Id == id).Skip;

    [Fact]
    public void ThePlan_SaysWhatRuns_AndWhatItSkips_AndWhy()
    {
        var preset = TunePresetStore.CreateBuiltIn();
        preset.DofFix = true;
        preset.Nvidia[TuneItemKeys.FpsLimit] = "60";
        preset.Nvidia[TuneItemKeys.LodBias] = "-5";
        preset.Nvidia[TuneItemKeys.MfgFrameCount] = "2";

        var plan = TunePlanner.Build(preset, Facts());

        Assert.Equal(["Install ReLimiter", "DLSS Super Resolution: 310.1.0.0 → 310.5.3", "Streamline: 2.7.0 → 2.9.0",
                      "DLSS Super Resolution preset: Default → M - TF2", "FPS limit: Follow global → 60 FPS"],
            plan.Running.Select(s => s.PlanLine));
        Assert.Equal([
            "ReShade: Already installed",
            "RenoDX: No RenoDX mod for this game.",
            "DOF Fix: Not an Unreal Engine game eligible for DOF Fix",
            "DLSS Ray Reconstruction: The game has no DLSS Ray Reconstruction file",
            "DLSS Frame Generation: Already 310.5.3",
            "DLSS Ray Reconstruction preset: The game has no DLSS Ray Reconstruction",
            "DLSS Frame Generation preset: The game's NVIDIA settings don't offer the Frame Generation preset",
            "MFG Frame Count (Fixed): The game's NVIDIA settings don't offer frame generation",
            "LOD bias: Texture filtering isn't offered (DirectX 8 to 11 games through DXVK only)",
        ], plan.Skipped.Select(s => s.SkipLine));

        // No NVIDIA settings for the game: its presets say why; an installed Luma keeps RenoDX out; the Override keeps files
        var other = TunePlanner.Build(preset, Facts(nvidia: false, overrideOn: true, components: new(StringComparer.OrdinalIgnoreCase)
        {
            [TuneComponentIds.RenoDx] = new(false, null),
            [TuneComponentIds.Luma] = new(true, null),
            [TuneComponentIds.ReLimiter] = new(false, null),
        }));
        Assert.Equal("Luma is installed", Skip(other, TuneComponentIds.RenoDx));
        Assert.Equal("RHI doesn't offer it for this game", Skip(other, TuneComponentIds.ReShade));
        Assert.Equal("NVIDIA Override is on for it", Skip(other, TuneDllSlots.Sr));
        Assert.Equal("2.7.0 → 2.9.0", other.Steps.Single(s => s.Id == TuneDllSlots.Sl).Detail); // Streamline has no Override
        Assert.StartsWith("The game's NVIDIA settings aren't offered", Skip(other, TuneItemKeys.SrPreset));
        Assert.Null(Skip(other, TuneItemKeys.FpsLimit)); // the FPS limit is DXVK's, not NVIDIA's
    }

    [Fact]
    public void MfgValues_NeedTheirMode_AndTheOverride_IsOneSwitch()
    {
        var preset = new TunePreset { Id = "x", Name = "MFG", DlssFg = TuneDll.DriverOverride, DlssSr = TuneDll.DriverOverride, Streamline = TuneDll.DriverOverride };
        preset.Nvidia[TuneItemKeys.MfgFrameCount] = "3";
        preset.Nvidia[TuneItemKeys.MfgDynamicMaxCount] = "3";
        var facts = Facts(f => { });
        var offered = new TuneGameFacts
        {
            Components = facts.Components, Dlls = facts.Dlls, FrameGenerationOffered = true, FrameGenerationPresetOffered = true,
            FpsLimitOffered = true, NvidiaNow = facts.NvidiaNow,
        };

        var plan = TunePlanner.Build(preset, offered);
        Assert.Equal("Needs FG Mode Fixed", Skip(plan, TuneItemKeys.MfgFrameCount));
        Assert.Equal("Needs FG Mode Dynamic", Skip(plan, TuneItemKeys.MfgDynamicMaxCount));
        Assert.Equal("Streamline has no NVIDIA Override", Skip(plan, TuneDllSlots.Sl));
        Assert.Equal("310.5.3 → NVIDIA Override", plan.Steps.Single(s => s.Id == TuneDllSlots.Fg).Detail);

        preset.Nvidia[TuneItemKeys.MfgMode] = TuneItems.MfgFixed.ToString();
        plan = TunePlanner.Build(preset, offered);
        Assert.Null(Skip(plan, TuneItemKeys.MfgFrameCount));
        Assert.Equal("Default → Fixed", plan.Steps.Single(s => s.Id == TuneItemKeys.MfgMode).Detail);
    }

    /// <summary>Every Linux item reads back what it wrote, and writing the values before puts the game's settings back exactly.</summary>
    [Fact]
    public void LinuxItems_WriteTheGamesLaunchSettings_AndThePreviousValuesPutThemBack()
    {
        var state = new LinuxGameLibraryState();
        const string key = "steam:42";
        state.HdrProfiles[key] = new LinuxHdrGameProfile { Mode = LinuxHdrModes.Off, Nvidia = new NvidiaGameSettings { FrameGenerationMode = NvidiaFrameGenerationModes.Fixed, FrameCount = 2 } };
        var before = System.Text.Json.JsonSerializer.Serialize(state);
        var values = new Dictionary<string, string>
        {
            [TuneItemKeys.SrPreset] = "13", [TuneItemKeys.RrPreset] = "6", [TuneItemKeys.FgPreset] = "2", [TuneItemKeys.SrScale] = "67",
            [TuneItemKeys.MfgMode] = "4", [TuneItemKeys.MfgDynamicMaxCount] = "3", [TuneItemKeys.MfgDynamicTargetFps] = "120",
            [TuneItemKeys.FpsLimit] = "60", [TuneItemKeys.LodBias] = "-5", [TuneItemKeys.Aniso] = "16",
        };
        var linked = values.Keys.SelectMany(TuneItems.Linked).Distinct().ToList();
        var old = linked.ToDictionary(k => k, k => TuneItems.Get(k)!.Read(state, key));
        foreach (var item in TuneItems.All.Where(i => values.ContainsKey(i.Key))) Assert.Null(item.Write(state, key, values[item.Key]));
        TuneItems.WriteOverride(state, key, true);
        TuneItems.Finish(state, key);

        foreach (var (k, v) in values) Assert.Equal(v, TuneItems.Get(k)!.Read(state, key));
        Assert.Equal("0", TuneItems.Get(TuneItemKeys.MfgFrameCount)!.Read(state, key)); // Dynamic keeps only its own values
        Assert.Equal("1", TuneItems.ReadOverride(state, key));
        Assert.Equal("DXVK takes −2.000 to +1.000.", TuneItems.Get(TuneItemKeys.LodBias)!.Write(state, key, "-20"));

        foreach (var item in TuneItems.All.Reverse().Where(i => old.ContainsKey(i.Key))) Assert.Null(item.Write(state, key, old[item.Key]));
        TuneItems.WriteOverride(state, key, false);
        TuneItems.Finish(state, key);
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(state));
    }

    [Fact]
    public void RhiCliValues_AreUpstreamsWords_AndABadOneChangesNothing()
    {
        var lists = new TuneControl.Lists
        {
            DllVersions = new Dictionary<string, IReadOnlyList<string>> { ["DlssSr"] = ["310.5.3"], ["Streamline"] = ["2.9.0"] },
            OsDllNames = ["dxgi.dll", "winmm.dll"],
            ExtraOptions = id => id == "UniversalMfg" ? ["dinput8.dll"] : null,
        };
        var p = new TunePreset();
        Assert.Null(TuneControl.Apply(p, "reshade", "on", lists));
        Assert.Null(TuneControl.Apply(p, "HdrMod", "renodx-else-luma", lists));
        Assert.Null(TuneControl.Apply(p, "dlss-sr", "nvidia-override", lists));
        Assert.Null(TuneControl.Apply(p, "Streamline", "2.9.0", lists));
        Assert.Null(TuneControl.Apply(p, "universal-mfg-unlocker", "dinput8.dll", lists));
        Assert.Null(TuneControl.Apply(p, "DlssSrPreset", "M", lists)); // a preset's letter
        Assert.Null(TuneControl.Apply(p, "NrMethod", "gitc-uplift", lists));
        Assert.Equal([true, true], new[] { p.ReShade, p.HdrMod == TuneHdrMod.RenoDxElseLuma });
        Assert.Equal((TuneDll.DriverOverride, "2.9.0", "dinput8.dll", "13", "Uplift"), (p.DlssSr, p.Streamline, p.Extras["UniversalMfg"], p.Nvidia["DlssSrPreset"], p.NrMethod));

        Assert.StartsWith("'nvidia-override' isn't a value of Streamline.", TuneControl.Apply(p, "Streamline", "nvidia-override", lists));
        Assert.StartsWith("DrvVSync is an NVIDIA driver profile setting", TuneControl.Apply(p, "DrvVSync", "1", lists));
        Assert.Equal("2.9.0", p.Streamline);
        Assert.Equal("on", TuneControl.PresetJson(p, 0)["settings"]!["ReShade"]!.GetValue<string>());
        Assert.Equal("gitc-uplift", TuneControl.PresetJson(p, 0)["settings"]!["NrMethod"]!.GetValue<string>());
    }

    /// <summary>R4: Auto is GITC Uplift by its id (never whichever method is listed first); Custom DLSS and NR pins skip with why.</summary>
    [Fact]
    public void NrAuto_IsGitcUplift_AndCustomDlssAndNrPins_AreSkippedWithWhy()
    {
        var preset = new TunePreset { Id = "x", Name = "NR", NrMethod = TuneNr.Auto, DlssSr = TuneDll.Custom };
        var plan = TunePlanner.Build(preset, Facts());
        var nr = plan.Steps.Single(s => s.Id == TuneComponentIds.NeuralRendering);
        Assert.Equal("Uplift", nr.Target);
        Assert.Equal("Uplift", TuneNrMethods.AutoKey);
        Assert.StartsWith("GITC Uplift, ", nr.Detail);
        Assert.Equal("RHI Linux has no Custom DLSS folder", Skip(plan, TuneDllSlots.Sr));

        preset.NrMethod = "ShortFuse";
        preset.NrAddonVersion = "1.2.3";
        Assert.Equal("Version pins in a preset aren't in RHI Linux yet", Skip(TunePlanner.Build(preset, Facts()), TuneComponentIds.NeuralRendering));
        preset.NrAddonVersion = "";
        preset.NrDllVersion = "310.9.16";
        Assert.Equal("Version pins in a preset aren't in RHI Linux yet", Skip(TunePlanner.Build(preset, Facts()), TuneComponentIds.NeuralRendering));
    }
}
