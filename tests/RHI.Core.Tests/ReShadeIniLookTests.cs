using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// #349 (upstream 2.9.5 / 2.9.6.3 / 2.9.6.10): Settings › ReShade, RenoDX &amp; Luma's Built-in add-ons, ReShade menu
/// position and Startup banner, as ReShade.ini edits, through an install and through "Write these to all games".
/// </summary>
public sealed class ReShadeIniLookTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rhi-ini-look-" + Guid.NewGuid().ToString("N"));

    public ReShadeIniLookTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private static List<string> Lines(string text) => text.Split('\n').ToList();
    private static string Text(List<string> lines) => string.Join("\n", lines);

    // ---- startup banner ---------------------------------------------------------------------------

    [Fact]
    public void StartupBanner_HiddenWritesTutorialProgress5_ShownPutsBack4_ATutorialPartWayThroughStays()
    {
        var lines = Lines("[GENERAL]\nA=1\n\n[OVERLAY]\nTutorialProgress=4\nVariableListUseTabs=1");
        Assert.True(ReShadeIniLook.SetStartupBanner(lines, hidden: true));
        Assert.Equal("5", IniLines.Get(lines, "OVERLAY", "TutorialProgress"));
        Assert.False(ReShadeIniLook.SetStartupBanner(lines, hidden: true));
        Assert.True(ReShadeIniLook.SetStartupBanner(lines, hidden: false));
        Assert.Equal("4", IniLines.Get(lines, "OVERLAY", "TutorialProgress"));
        Assert.Equal("1", IniLines.Get(lines, "OVERLAY", "VariableListUseTabs"));

        var tutorial = Lines("[OVERLAY]\nTutorialProgress=2");
        Assert.False(ReShadeIniLook.SetStartupBanner(tutorial, hidden: false));
        Assert.Equal("2", IniLines.Get(tutorial, "OVERLAY", "TutorialProgress"));

        var bare = Lines("[GENERAL]\nA=1");
        Assert.False(ReShadeIniLook.SetStartupBanner(bare, hidden: false));
        Assert.True(ReShadeIniLook.SetStartupBanner(bare, hidden: true));
        Assert.Equal("5", IniLines.Get(bare, "OVERLAY", "TutorialProgress"));
    }

    // ---- built-in add-ons -------------------------------------------------------------------------

    [Fact]
    public void BuiltInAddons_EnabledTakesOnlyTheTwoNamesOut_DisabledPutsThemBack()
    {
        var lines = Lines("[ADDON]\nDisabledAddons=Generic Depth@ReShade64.dll,My Addon,Effect Runtime Sync\n\n[GENERAL]\nA=1");
        Assert.True(ReShadeIniLook.SetBuiltInAddons(lines, enabled: true));
        Assert.Equal("My Addon", IniLines.Get(lines, "ADDON", "DisabledAddons"));
        Assert.True(ReShadeIniLook.SetBuiltInAddons(lines, enabled: false));
        Assert.Equal("My Addon,Generic Depth,Effect Runtime Sync", IniLines.Get(lines, "ADDON", "DisabledAddons"));
        Assert.False(ReShadeIniLook.SetBuiltInAddons(lines, enabled: false));

        var none = Lines("[GENERAL]\nA=1");
        Assert.False(ReShadeIniLook.SetBuiltInAddons(none, enabled: true));
        Assert.True(ReShadeIniLook.SetBuiltInAddons(none, enabled: false));
        Assert.Equal("Generic Depth,Effect Runtime Sync", IniLines.Get(none, "ADDON", "DisabledAddons"));
        Assert.Equal("1", IniLines.Get(none, "GENERAL", "A"));
    }

    // ---- menu position ----------------------------------------------------------------------------

    private const string LeftLayout =
        "[OVERLAY]\nDocking=[Docking][Data],DockSpace   ID=0xB0DF600F Pos=8,,8 Size=3424,,1424 Split=X,"
        + "  DockNode  ID=0x00000001 Parent=0xB0DF600F SizeRef=1203,,1440 Selected=0x495DD1F4,"
        + "  DockNode  ID=0x00000002 Parent=0xB0DF600F SizeRef=2235,,1440 CentralNode=1\n"
        + "Window=[Window][###home],Pos=8,,8,Size=1203,,1424,Collapsed=0,DockId=0x00000001,,0";

    [Fact]
    public void MenuPosition_RightSwapsThePlainSplit_LeftSwapsItBack_DefaultLeavesIt()
    {
        var lines = Lines(LeftLayout);
        Assert.False(ReShadeIniLook.SetMenuPosition(lines, ReShadeMenuPosition.Default));
        Assert.False(ReShadeIniLook.SetMenuPosition(lines, ReShadeMenuPosition.Left)); // already on the left
        Assert.True(ReShadeIniLook.SetMenuPosition(lines, ReShadeMenuPosition.Right));
        var docking = IniLines.Get(lines, "OVERLAY", "Docking")!;
        Assert.True(docking.IndexOf("ID=0x00000002", StringComparison.Ordinal) < docking.IndexOf("ID=0x00000001", StringComparison.Ordinal));
        Assert.Contains("Pos=8,,8", docking); // ",," commas stay as written
        Assert.True(ReShadeIniLook.SetMenuPosition(lines, ReShadeMenuPosition.Left));
        Assert.Equal(LeftLayout, Text(lines));
    }

    [Fact]
    public void MenuPosition_NoLayout_RightWritesReShadesDefaultTurnedRound_LeftWritesNothing()
    {
        var lines = Lines("[GENERAL]\nA=1");
        Assert.False(ReShadeIniLook.SetMenuPosition(lines, ReShadeMenuPosition.Left));
        Assert.Equal("[GENERAL]\nA=1", Text(lines));
        Assert.True(ReShadeIniLook.SetMenuPosition(lines, ReShadeMenuPosition.Right));
        var docking = IniLines.Get(lines, "OVERLAY", "Docking")!;
        Assert.StartsWith("[Docking][Data],DockSpace   ID=0xB0DF600F", docking);
        Assert.True(docking.IndexOf("CentralNode=1", StringComparison.Ordinal) < docking.IndexOf("ID=0x00000001", StringComparison.Ordinal));
        Assert.Contains("[Window][###home],Collapsed=0,DockId=0x00000001,,0", IniLines.Get(lines, "OVERLAY", "Window"));
        Assert.Contains("[Window][RenoDX]", IniLines.Get(lines, "OVERLAY", "Window"));
    }

    [Fact]
    public void MenuPosition_ALayoutTheUserArrangedAnotherWay_IsLeftAlone()
    {
        // The menu undocked: no split dock space.
        var floating = Lines("[OVERLAY]\nDocking=[Docking][Data],DockSpace   ID=0xB0DF600F Pos=8,,8 Size=3424,,1424 CentralNode=1\nWindow=[Window][###home],Pos=100,,100");
        var before = Text(floating);
        Assert.False(ReShadeIniLook.SetMenuPosition(floating, ReShadeMenuPosition.Right));
        Assert.Equal(before, Text(floating));
    }

    // ---- install and write-to-all -----------------------------------------------------------------

    private DetectedGame Game(string name)
    {
        var bin = Path.Combine(_root, "games", name, "bin");
        Directory.CreateDirectory(bin);
        return new DetectedGame { Name = name, InstallPath = Path.GetDirectoryName(bin)!, BinaryDirectory = bin, ExecutablePath = Path.Combine(bin, "Game.exe"), Runner = "Proton" };
    }

    private static string Ini(DetectedGame game, string name = "ReShade.ini") => Path.Combine(game.BinaryDirectory!, name);

    private static LinuxAppSettings Look() => new()
    {
        ReShadeBuiltInAddonsEnabled = true,
        ReShadeMenuPosition = nameof(ReShadeMenuPosition.Right),
        ReShadeStartupBannerHidden = true,
    };

    [Fact]
    public void Install_NewReShadeIni_GetsTheThreeLooks_TheDefaultsWriteNothingExtra()
    {
        var game = Game("Fresh");
        ReShadeIniManager.Apply(game.BinaryDirectory!, [], [], ReShadeGlobalSettingsApplier.InstallDefaults(Look(), game, null));
        var lines = IniLines.Read(Ini(game));
        Assert.Equal("5", IniLines.Get(lines, "OVERLAY", "TutorialProgress"));
        Assert.Equal("", IniLines.Get(lines, "ADDON", "DisabledAddons"));
        Assert.Contains("CentralNode=1", IniLines.Get(lines, "OVERLAY", "Docking"));

        var plain = Game("Plain");
        ReShadeIniManager.Apply(plain.BinaryDirectory!, [], [], ReShadeGlobalSettingsApplier.InstallDefaults(new LinuxAppSettings(), plain, null));
        var plainLines = IniLines.Read(Ini(plain));
        Assert.Equal("4", IniLines.Get(plainLines, "OVERLAY", "TutorialProgress"));
        Assert.Equal("Generic Depth,Effect Runtime Sync", IniLines.Get(plainLines, "ADDON", "DisabledAddons"));
        Assert.Null(IniLines.Get(plainLines, "OVERLAY", "Docking"));
    }

    private sealed class Running(params string[] names) : IGameRunningProbe
    {
        public bool IsRunning(DetectedGame game) => names.Contains(game.Name);
    }

    [Fact]
    public async Task WriteToAll_WritesTheLooksBothWays_SkipsRunningLockedAndHidden_NeverTouchesReShadePresetIni()
    {
        var a = Game("A");
        var numbered = Game("Numbered");
        var running = Game("Running");
        var locked = Game("Locked");
        var hidden = Game("Hidden");
        hidden.IsHidden = true;
        const string start = "[ADDON]\nDisabledAddons=Generic Depth,Effect Runtime Sync\n\n[OVERLAY]\nTutorialProgress=4\n";
        foreach (var game in new[] { a, numbered, running, locked, hidden })
        {
            File.WriteAllText(Ini(game), start);
            File.WriteAllText(Ini(game, "ReShadePreset.ini"), "[GENERAL]\nTechniques=Foo\n[OVERLAY]\nTutorialProgress=4\n");
        }
        File.WriteAllText(Ini(numbered, "ReShade2.ini"), start);
        var records = new LinuxDeploymentRecordStore(Path.Combine(_root, "records.json"));
        foreach (var game in new[] { a, numbered, running, locked, hidden }) records.Manage(game, ManagedComponentKind.ReShade);
        var service = new UserIniService(new UserIniTemplates(Path.Combine(_root, "inis")), records, game => game.Name == "Locked" ? "busy" : null)
        {
            RunningProbe = new Running("Running"),
        };
        var library = GameLibraryFilter.Unattended([a, numbered, running, locked, hidden]); // the presenter's list

        var result = await service.ApplyReShadeSettingsToAllAsync(library, Look());

        Assert.Equal(new IniBatchResult(2, 2, 0), result);
        foreach (var path in new[] { Ini(a), Ini(numbered), Ini(numbered, "ReShade2.ini") })
        {
            var lines = IniLines.Read(path);
            Assert.Equal("5", IniLines.Get(lines, "OVERLAY", "TutorialProgress"));
            Assert.Equal("", IniLines.Get(lines, "ADDON", "DisabledAddons"));
            Assert.Contains("CentralNode=1", IniLines.Get(lines, "OVERLAY", "Docking"));
        }
        foreach (var game in new[] { running, locked, hidden }) Assert.Equal(start, File.ReadAllText(Ini(game)));
        foreach (var game in new[] { a, numbered, running, locked, hidden })
            Assert.Equal("[GENERAL]\nTechniques=Foo\n[OVERLAY]\nTutorialProgress=4\n", File.ReadAllText(Ini(game, "ReShadePreset.ini")));

        // Back to the defaults: the add-ons go off again and the banner comes back; the menu stays where it was docked.
        await service.ApplyReShadeSettingsToAllAsync([a], new LinuxAppSettings());
        var back = IniLines.Read(Ini(a));
        Assert.Equal("4", IniLines.Get(back, "OVERLAY", "TutorialProgress"));
        Assert.Equal("Generic Depth,Effect Runtime Sync", IniLines.Get(back, "ADDON", "DisabledAddons"));
    }

    // ---- Select ReShade.ini (#349, upstream 2.9.6.10 ReShadeIniLibrary) ---------------------------------------------

    [Fact]
    public async Task SelectReShadeIni_ReplacesTheGamesFile_KeepsTheOldOneAsTheBackup_AndTheSameFileAgainKeepsThatBackup()
    {
        var game = Game("Selected");
        var library = Path.Combine(_root, "reshade-inis");
        Directory.CreateDirectory(library);
        File.WriteAllText(Path.Combine(library, "my look.ini"), "[GENERAL]\r\nMine=1\r\n");
        File.WriteAllText(Path.Combine(library, "other.ini"), "[GENERAL]\nOther=1\n");
        File.WriteAllText(Ini(game), "[GENERAL]\nOriginal=1\n");
        var records = new LinuxDeploymentRecordStore(Path.Combine(_root, "records.json"));
        records.Manage(game, ManagedComponentKind.ReShade);
        var service = new UserIniService(new UserIniTemplates(Path.Combine(_root, "inis")), records, _ => null);

        Assert.Equal(["my look.ini", "other.ini"], UserIniService.ReShadeIniLibraryFiles(library));
        var result = await service.SelectReShadeIniAsync(game, "my look.ini", library);

        Assert.True(result.Success, result.Message);
        Assert.Equal("[GENERAL]\r\nMine=1\r\n", File.ReadAllText(Ini(game))); // as the user wrote it, line endings too
        var backup = Ini(game) + UserIniService.ReShadeIniBackupSuffix;
        Assert.Equal("ReShade.ini.rhi-backup", Path.GetFileName(backup));
        Assert.Equal("[GENERAL]\nOriginal=1\n", File.ReadAllText(backup));

        Assert.True((await service.SelectReShadeIniAsync(game, "my look.ini", library)).Success);
        Assert.Equal("[GENERAL]\nOriginal=1\n", File.ReadAllText(backup)); // the same file again: the earlier backup stays

        Assert.True((await service.SelectReShadeIniAsync(game, "other.ini", library)).Success);
        Assert.Equal("[GENERAL]\r\nMine=1\r\n", File.ReadAllText(backup));
    }

    [Fact]
    public async Task SelectReShadeIni_RefusesARunningGame_AndANameOutsideTheFolder_ChangingNothing()
    {
        var game = Game("Refused");
        var library = Path.Combine(_root, "reshade-inis");
        Directory.CreateDirectory(library);
        File.WriteAllText(Path.Combine(library, "a.ini"), "[GENERAL]\nA=1\n");
        File.WriteAllText(Path.Combine(_root, "outside.ini"), "[GENERAL]\nOut=1\n");
        File.WriteAllText(Ini(game), "[GENERAL]\nOriginal=1\n");
        var service = new UserIniService(new UserIniTemplates(Path.Combine(_root, "inis")), new LinuxDeploymentRecordStore(Path.Combine(_root, "records.json")), _ => null)
        {
            RunningProbe = new Running("Refused"),
        };

        var running = await service.SelectReShadeIniAsync(game, "a.ini", library);
        Assert.False(running.Success);
        Assert.StartsWith(UserIniService.SelectRunningPrefix, running.Message);

        service.RunningProbe = null;
        foreach (var name in new[] { "../outside.ini", "missing.ini", "" })
        {
            var refused = await service.SelectReShadeIniAsync(game, name, library);
            Assert.False(refused.Success, name);
            Assert.StartsWith(UserIniService.SelectNotInFolderPrefix, refused.Message);
        }
        Assert.Equal("[GENERAL]\nOriginal=1\n", File.ReadAllText(Ini(game)));
        Assert.False(File.Exists(Ini(game) + UserIniService.ReShadeIniBackupSuffix));
    }
}
