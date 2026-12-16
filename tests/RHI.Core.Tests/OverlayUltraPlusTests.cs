using System.Text;
using RHI.Platform.Linux.UltraPlus;

namespace RHI.Core.Tests;

/// <summary>
/// w15/overlay (#404, upstream UltraPlusConfigTests / UltraPlusFiles): Ultra+ settings in the overlay. The text rules match
/// Ultra+ Manager's (only the changed Key=value lines change, inline comments kept, missing keys appended); the file writes go
/// through AtomicFile with a backup once and Ultra+'s config_modified flag, keep every other byte, and are refused (nothing
/// changed) when the file can't be written; presets Ultra+ shipped are never overwritten or deleted; the files are found
/// whatever the case of the UE4SS folder names.
/// </summary>
public sealed class OverlayUltraPlusTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"rhi-overlay-up-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(_root, "*", new EnumerationOptions { RecurseSubdirectories = true }))
                File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException) { }
    }

    /// <summary>A game folder with Ultra+ under "UE4SS" (Windows case), its schema, config, defaults and a shipped preset.</summary>
    private (string Game, string Config, string Data) Game()
    {
        var game = Path.Combine(_root, "Game", "Binaries", "Win64");
        var data = Path.Combine(game, "UE4SS", "Mods", "UltraPlusExtensions", "Scripts", "config");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, UltraPlusConfig.SchemaFileName),
            "Sharpness.Type=numeric\nSharpness.Min=0\nSharpness.Max=1\nSharpness.Step=0.05\nSharpness.Default=0.5\n"
            + "RTMode.Type=enum\nRTMode.Values=Off,On,Ultra\nRTMode.Default=Off\nRTMode.Comment=Off,On,Ultra; Ray traced lighting\n"
            + "AutoApplyConfig.Type=enum\nAutoApplyConfig.Values=off,on\nAutoApplyConfig.Default=off\n");
        var config = Path.Combine(data, UltraPlusConfig.ConfigFileName);
        File.WriteAllBytes(config, Encoding.Latin1.GetBytes("; Ultra+ settings été\r\nSharpness=0.5 ; how sharp\r\nRTMode=Off\r\nAutoApplyConfig=on\r\n"));
        File.WriteAllText(Path.Combine(data, UltraPlusConfig.DefaultsFileName), "Sharpness=0.5\nRTMode=Off\n");
        File.WriteAllText(Path.Combine(data, "preset_high.ini"), "RTMode=On\nSharpness=0.7\n");
        return (Path.Combine(_root, "Game", "Binaries", "Win64"), config, data);
    }

    [Fact]
    public void Find_And_Load_WhateverTheCaseOfTheUe4ssFolders()
    {
        var (game, config, data) = Game();
        var found = UltraPlusFiles.Find(game);
        Assert.NotNull(found);
        Assert.Equal(config, found!.Value.ConfigPath);
        var state = UltraPlusFiles.Load(game)!;
        Assert.Equal(["Sharpness", "RTMode", "AutoApplyConfig"], state.Settings.Select(s => s.Key));
        Assert.True(state.AutoApplyOn);
        Assert.Equal("0.5", state.ValueOf(state.Settings[0]));
        Assert.Equal("Ray traced lighting", state.Settings[1].ModDescription);
        Assert.Single(state.Presets);
        Assert.False(state.Presets[0].IsCustom);
        Assert.Null(UltraPlusFiles.Find(Path.Combine(_root, "nowhere")));
    }

    private static readonly UltraPlusWriteResult Done = new(true, true);

    [Fact]
    public void Write_ChangesOnlyTheLines_KeepsOtherBytesAndComments_BacksUpOnce_AndFlagsTheReload()
    {
        var (_, config, data) = Game();
        var original = File.ReadAllBytes(config);
        Assert.Equal(Done, UltraPlusFiles.Write(config, new Dictionary<string, string> { ["Sharpness"] = "0.75", ["NewKey"] = "1" }));
        var text = Encoding.Latin1.GetString(File.ReadAllBytes(config));
        Assert.Equal("; Ultra+ settings été\r\nSharpness=0.75 ; how sharp\r\nRTMode=Off\r\nAutoApplyConfig=on\r\nNewKey=1\r\n", text);
        Assert.Equal(original, File.ReadAllBytes(config + UltraPlusFiles.BackupSuffix));
        Assert.True(File.Exists(Path.Combine(data, UltraPlusConfig.ModifiedFlagFileName)));

        Assert.Equal(Done, UltraPlusFiles.Write(config, new Dictionary<string, string> { ["RTMode"] = "Ultra" }));
        Assert.Equal(original, File.ReadAllBytes(config + UltraPlusFiles.BackupSuffix)); // the first backup is kept
        Assert.Contains("RTMode=Ultra\r\n", Encoding.Latin1.GetString(File.ReadAllBytes(config)));
    }

    [Fact]
    public void Write_IsRefused_AndChangesNothing_WhenTheFolderCanNotTakeANewFile()
    {
        var (_, config, data) = Game();
        var before = File.ReadAllBytes(config);
        File.SetUnixFileMode(data, UnixFileMode.UserRead | UnixFileMode.UserExecute); // the folder is read-only: no new file can go in
        try
        {
            var waits = 0;
            Assert.Equal(new UltraPlusWriteResult(false, false), UltraPlusFiles.Write(config, new Dictionary<string, string> { ["Sharpness"] = "1" }, null, _ => waits++));
            Assert.Equal(0, waits); // a refusal is not tried again
            Assert.Equal(before, File.ReadAllBytes(config));
            Assert.False(File.Exists(config + UltraPlusFiles.BackupSuffix));
        }
        finally { File.SetUnixFileMode(data, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }

    [Fact]
    public void Write_RefusesAReadOnlyConfig_BeforeAnyBackup()
    {
        var (_, config, _) = Game();
        var before = File.ReadAllBytes(config);
        File.SetUnixFileMode(config, UnixFileMode.UserRead); // the user locked it
        Assert.False(UltraPlusFiles.Write(config, new Dictionary<string, string> { ["Sharpness"] = "1" }, null, _ => { }).ConfigWritten);
        Assert.Equal(before, File.ReadAllBytes(config));
        Assert.False(File.Exists(config + UltraPlusFiles.BackupSuffix)); // refused before the backup was made
        Assert.Equal(UnixFileMode.UserRead, File.GetUnixFileMode(config));
    }

    [Fact]
    public void Write_FollowsALinkOnlyToTheSameFileInsideTheGame()
    {
        var (game, config, data) = Game();
        var elsewhere = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;
        var outside = Path.Combine(elsewhere, UltraPlusConfig.ConfigFileName);
        File.Move(config, outside);
        File.CreateSymbolicLink(config, outside);
        Assert.False(UltraPlusFiles.Write(config, new Dictionary<string, string> { ["Sharpness"] = "1" }, game, _ => { }).ConfigWritten);
        Assert.DoesNotContain("Sharpness=1", File.ReadAllText(outside));

        File.Delete(config);
        var inside = Path.Combine(game, "kept", UltraPlusConfig.ConfigFileName);
        Directory.CreateDirectory(Path.GetDirectoryName(inside)!);
        File.Move(outside, inside);
        File.CreateSymbolicLink(config, inside);
        Assert.Equal(Done, UltraPlusFiles.Write(config, new Dictionary<string, string> { ["Sharpness"] = "1" }, game, _ => { }));
        Assert.Contains("Sharpness=1 ", File.ReadAllText(inside));
        Assert.True(new FileInfo(config).LinkTarget is not null); // still the user's link
        Assert.True(File.Exists(Path.Combine(data, UltraPlusConfig.ModifiedFlagFileName)));
    }

    [Fact]
    public void Write_TellsAReplacedConfigWithoutItsReloadFlag_AsAnIncompleteLiveChange()
    {
        var (_, config, data) = Game();
        Directory.CreateDirectory(Path.Combine(data, UltraPlusConfig.ModifiedFlagFileName)); // the flag can't be written
        var waits = 0;
        var result = UltraPlusFiles.Write(config, new Dictionary<string, string> { ["Sharpness"] = "1" }, null, _ => waits++);
        Assert.True(result.ConfigWritten);
        Assert.False(result.FlagWritten);
        Assert.True(result.LiveChangeIncomplete);
        Assert.Equal(4, waits); // the flag alone was tried again
        Assert.Contains("Sharpness=1 ", File.ReadAllText(config));
    }

    [Fact]
    public async Task WriteAsync_RunsOneAtATimePerFile_InTheOrderAsked_WhateverThePathsSpelling()
    {
        var (_, config, data) = Game();
        var link = Path.Combine(_root, "link");
        Directory.CreateSymbolicLink(link, data);
        var other = Path.Combine(link, UltraPlusConfig.ConfigFileName); // the same file through a linked folder
        var writes = new List<Task<UltraPlusWriteResult>>();
        for (var i = 0; i <= 20; i++)
            writes.Add(UltraPlusFiles.WriteAsync(i % 2 == 0 ? config : other, new Dictionary<string, string>
            {
                ["Sharpness"] = (i / 20.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
                ["Step" + i] = "1",
            }));
        await Task.WhenAll(writes);
        Assert.All(writes, w => Assert.True(w.Result.ConfigWritten));
        var text = File.ReadAllText(config);
        Assert.Contains("Sharpness=1 ", text); // the last change asked for
        for (var i = 0; i <= 20; i++) Assert.Contains($"Step{i}=1", text); // none lost to another's read
    }

    [Fact]
    public void Presets_TheUsersOwnOnly_AreWrittenAndDeleted_AndNamesKeepWindowsRules()
    {
        var (_, _, data) = Game();
        var values = new[] { new KeyValuePair<string, string>("RTMode", "On") };
        Assert.Equal(UltraPlusFiles.PresetRefusal.ShippedByUltraPlus, UltraPlusFiles.SavePreset(data, "high", null, values));
        Assert.Equal("RTMode=On\nSharpness=0.7\n", File.ReadAllText(Path.Combine(data, "preset_high.ini")));
        Assert.False(UltraPlusFiles.DeletePreset(data, "high"));
        Assert.True(File.Exists(Path.Combine(data, "preset_high.ini")));

        Assert.Equal(UltraPlusFiles.PresetRefusal.BadName, UltraPlusFiles.SavePreset(data, "my:rt", null, values)); // Windows' rules
        Assert.Equal(UltraPlusFiles.PresetRefusal.BadName, UltraPlusFiles.SavePreset(data, "uplus_defaults", null, values));
        Assert.Equal(UltraPlusFiles.PresetRefusal.None, UltraPlusFiles.SavePreset(data, "My RT", "Mine", values));
        var mine = File.ReadAllText(Path.Combine(data, "preset_My RT.ini"));
        Assert.Equal(";custom_preset\r\n;description=Mine\r\nRTMode=On\r\n", mine);
        Assert.Equal(UltraPlusFiles.PresetRefusal.None, UltraPlusFiles.SavePreset(data, "My RT", null, values)); // its own: replaced
        Assert.True(UltraPlusFiles.DeletePreset(data, "My RT"));
        Assert.False(File.Exists(Path.Combine(data, "preset_My RT.ini")));
    }

    [Fact]
    public void Numbers_AreNormalisedAndChecked_AsUltraPlusManagerDoes()
    {
        var s = new UltraPlusSetting { Key = "Sharpness", Type = "numeric", Min = 0, Max = 1, Step = 0.05, Default = "0.5" };
        Assert.Equal("0.6", UltraPlusConfig.NormalizeNumeric("0.60", 0.05));
        Assert.True(UltraPlusConfig.IsAllowed(s, "0.75"));
        Assert.False(UltraPlusConfig.IsAllowed(s, "1.5"));
        Assert.Equal(21, UltraPlusConfig.NumericChoices(s).Count);
    }

    [Fact]
    public void ManagerData_ExactKeyFirst_ThenTheCaseFolded_AndPlainKeysWithoutData()
    {
        var cache = Directory.CreateDirectory(Path.Combine(_root, "cache")).FullName;
        File.WriteAllText(Path.Combine(cache, "UltraPlusSettings_name_overrides.json"), "{\"RTSkyLight\": \"Sky light (RT)\", \"RTSkylight\": \"Other\"}");
        File.WriteAllText(Path.Combine(cache, "UltraPlusSettings_UI.json"), "{\"Ray tracing\": [\"RTMode\", \"RTSkyLight\"], \"Upscaling\": [\"Sharpness\"]}");
        UltraPlusData.UseCacheDir(cache);
        try
        {
            Assert.Equal("Sky light (RT)", UltraPlusData.NameOf("RTSkyLight"));
            Assert.Equal("Other", UltraPlusData.NameOf("RTSkylight"));
            Assert.Equal("Sky light (RT)", UltraPlusData.NameOf("rtskylight"));
            Assert.Equal("NoData", UltraPlusData.NameOf("NoData"));
            Assert.Equal(["Ray tracing", "Upscaling"], UltraPlusData.Categories.Select(c => c.Name));
            Assert.True(UltraPlusData.HasData);
        }
        finally { UltraPlusData.UseCacheDir(null); }
    }

    [Fact]
    public void ManagerData_IsFetchedOnlyFromItsFourFiles_OnGitLab()
    {
        var policy = RHI.Platform.Linux.Deployment.DownloadSources.UltraPlusManagerData;
        foreach (var file in new[] { "name_overrides", "description_overrides", "UI", "performance" })
            Assert.True(policy.IsTrusted(UltraPlusData.BaseUrl + $"UltraPlusSettings_{file}.json"), file);
        Assert.False(policy.IsTrusted(UltraPlusData.BaseUrl + "UltraPlusSettings_other.json"));
        Assert.False(policy.IsTrusted("https://gitlab.com/someone/else/-/raw/main/src/Data/UltraPlusSettings_UI.json"));
        Assert.False(policy.IsTrusted("https://gitlab.com/ultra-plus/ultraplus-manager/-/archive/main/x.zip"));
        Assert.False(policy.IsTrusted("http://gitlab.com" + UltraPlusData.BasePath + "UltraPlusSettings_UI.json"));
    }

    // ---- what the panel shows while writes wait their turn (Sol round 2, S14) ------------------------------------------

    private static Dictionary<string, string> D(params (string K, string V)[] kv) => kv.ToDictionary(x => x.K, x => x.V, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void Edits_TwoQueuedChangesThatBothFail_ShowWhatTheFileHas_NeverAValueThatWasNotSaved()
    {
        var edits = new UltraPlusEdits();
        edits.Load(D(("RTMode", "Off")));
        var on = edits.Begin(D(("RTMode", "On")));
        var ultra = edits.Begin(D(("RTMode", "Ultra")));
        Assert.Equal("Ultra", edits.Shown["RTMode"]); // what was picked last, while both wait
        edits.Failed(on);
        Assert.Equal("Ultra", edits.Shown["RTMode"]); // the later edit still waits
        edits.Failed(ultra);
        Assert.Equal("Off", edits.Shown["RTMode"]);   // both failed: the file's value
    }

    [Fact]
    public void Edits_AFailedEarlierChange_KeepsALaterOneThatWasSaved_AndAReloadKeepsWhatWaits()
    {
        var edits = new UltraPlusEdits();
        edits.Load(D(("RTMode", "Off"), ("Sharpness", "0.5")));
        var first = edits.Begin(D(("RTMode", "On"), ("Sharpness", "0.7")));
        var second = edits.Begin(D(("Sharpness", "0.9")));
        edits.Succeeded(second);
        edits.Failed(first);
        Assert.Equal("Off", edits.Shown["RTMode"]);
        Assert.Equal("0.9", edits.Shown["Sharpness"]);

        var third = edits.Begin(D(("RTMode", "Ultra")));
        edits.Load(D(("RTMode", "Off"), ("Sharpness", "0.9"), ("NewKey", "1"))); // the watcher read the file meanwhile
        Assert.Equal("Ultra", edits.Shown["RTMode"]);                           // the waiting edit still shows
        Assert.Equal("1", edits.Shown["NewKey"]);
        edits.Succeeded(third);
        Assert.Equal("Ultra", edits.Confirmed["RTMode"]);
        Assert.False(edits.HasPending);
    }

    [Fact]
    public void Edits_TwoSavedWrites_ReportedInReverse_AreAppliedInTheOrderTheyWereMade()
    {
        // Sol round 3 (S17): the queue wrote Off → On → Ultra, the completions reached the panel Ultra first
        var edits = new UltraPlusEdits();
        edits.Load(D(("RTMode", "Off")));
        var on = edits.Begin(D(("RTMode", "On")));
        var ultra = edits.Begin(D(("RTMode", "Ultra")));
        edits.Succeeded(ultra);
        Assert.Equal("Off", edits.Confirmed["RTMode"]); // held: the earlier write's result isn't in
        Assert.Equal("Ultra", edits.Shown["RTMode"]);
        Assert.True(edits.HasPending);
        edits.Succeeded(on);
        Assert.Equal("Ultra", edits.Confirmed["RTMode"]); // what the file has
        Assert.Equal("Ultra", edits.Shown["RTMode"]);
        Assert.False(edits.HasPending);
    }

    [Fact]
    public void Edits_ASavedLaterWrite_WaitsForAnEarlierOneThatFails()
    {
        var edits = new UltraPlusEdits();
        edits.Load(D(("RTMode", "Off")));
        var on = edits.Begin(D(("RTMode", "On")));
        var ultra = edits.Begin(D(("RTMode", "Ultra")));
        edits.Succeeded(ultra);
        edits.Failed(on);
        Assert.Equal("Ultra", edits.Confirmed["RTMode"]);
        Assert.False(edits.HasPending);
    }
}
