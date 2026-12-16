using System.Net;
using System.Text;
using RHI.Core.Models;
using RHI.Core.Deployment;
using RHI.Core.Services;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;
using RHI.Platform.Linux.Detection;

namespace RHI.Core.Tests;

/// <summary>
/// #364 (upstream 2.9.5 / 2.9.6 <c>DetailPanelBuilder.Extras.Conflicts</c>, <c>.AntiCheat</c>): extras that can't go together
/// are refused through every install path with the name of the one to remove, and their rows say "Remove X first"; the
/// frame generation unlocks warn before they go into a game on RHI's anti-cheat list.
/// </summary>
[Collection(UiLanguageCollection.Name)]
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class ExtrasConflictsTests
{
    /// <summary>A Proton DX12 x64 game with its own Streamline DLSS Frame Generation (what the unlocks need).</summary>
    internal static DetectedGame FgGame(ViewModelFixture fx, string name)
    {
        var bin = Path.Combine(fx.Root, "games", name, "bin");
        var prefix = Path.Combine(fx.Root, "games", name, "pfx");
        Directory.CreateDirectory(bin);
        Directory.CreateDirectory(prefix);
        PeArchitectureDetectorTests.WritePe(Path.Combine(bin, "Game.exe"), 0x8664, 4096);
        File.WriteAllBytes(Path.Combine(bin, "nvngx_dlssg.dll"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(bin, "nvngx_dlss.dll"), [1, 2, 4]);
        File.WriteAllBytes(Path.Combine(bin, "sl.interposer.dll"), [1, 2, 5]);
        File.WriteAllText(Path.Combine(prefix, "user.reg"), "WINE REGISTRY Version 2\n");
        return new DetectedGame
        {
            Name = name, InstallPath = Path.GetDirectoryName(bin)!, BinaryDirectory = bin, ExecutablePath = Path.Combine(bin, "Game.exe"),
            PrefixPath = prefix, Runner = "Wine", Source = "Test", GraphicsApi = GraphicsApi.DirectX12
        };
    }

    /// <summary>RHI's record of <paramref name="kind"/> in the game, with one file it placed.</summary>
    internal static void Seed(ViewModelFixture fx, DetectedGame game, ManagedComponentKind kind, string file)
    {
        var path = Path.Combine(game.BinaryDirectory!, file);
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes(kind + " payload"));
        fx.Records.Upsert(new LinuxDeploymentRecord
        {
            GameKey = LinuxDeploymentRecordStore.GameKey(game), GameName = game.Name, Component = kind,
            BinaryDirectory = game.BinaryDirectory!, Version = "1.0",
            Files = [new LinuxDeployedFile { Path = path, Sha256 = FileHash.Sha256HexOf(File.ReadAllBytes(path)) }]
        });
    }

    private static string[] Files(DetectedGame game)
        => Directory.EnumerateFiles(game.InstallPath!, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void Table_IsUpstreamsPairs_CheckedBothWays_AndNeverBlocksAnInstalledExtra()
    {
        Assert.Equal(14, ExtrasConflicts.Pairs.Count);
        foreach (var (a, b) in ExtrasConflicts.Pairs)
        {
            Assert.Equal(a, ExtrasConflicts.Blocker(new HashSet<ManagedComponentKind> { a }, b));
            Assert.Equal(b, ExtrasConflicts.Blocker(new HashSet<ManagedComponentKind> { b }, a));
            // Updating or reinstalling an extra that is installed stays possible.
            Assert.Null(ExtrasConflicts.Blocker(new HashSet<ManagedComponentKind> { a, b }, a));
        }
        // HSF 0.12 leaves 3x–6x to Universal MFG Unlocker when it is there: they go together (upstream 2.9.6.10).
        Assert.Null(ExtrasConflicts.Blocker(new HashSet<ManagedComponentKind> { ManagedComponentKind.Hsf }, ManagedComponentKind.Rtx40MfgStandalone));
        Assert.Null(ExtrasConflicts.Blocker(new HashSet<ManagedComponentKind> { ManagedComponentKind.OptiScaler }, ManagedComponentKind.Rtx40MfgStandalone));
    }

    public static TheoryData<ManagedComponentKind, string, ManagedComponentKind> Refusals => new()
    {
        { ManagedComponentKind.RtxEncore, "version.dll", ManagedComponentKind.Dlssg2030Unlock },
        { ManagedComponentKind.Dlssg2030Unlock, "winmm.dll", ManagedComponentKind.RtxEncore },
        { ManagedComponentKind.Rtx40MfgStandalone, "version.dll", ManagedComponentKind.MfgAdaUnlock },
        { ManagedComponentKind.DlssEnablerStandalone, "version.dll", ManagedComponentKind.Rtx40MfgStandalone },
        { ManagedComponentKind.Hsf, "hsf.addon64", ManagedComponentKind.Dlssg2030Unlock },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task Install_NextToAnExtraItCantGoWith_IsRefusedNamingTheOneToRemove_BeforeAnyDownload(
        ManagedComponentKind installed, string file, ManagedComponentKind wanted)
    {
        var requests = 0;
        using var fx = await ViewModelFixture.StartAsync([], httpResponse: _ => { Interlocked.Increment(ref requests); return null; });
        var game = FgGame(fx, "Conflict " + wanted);
        Seed(fx, game, installed, file);
        var before = Files(game);
        var asked = Volatile.Read(ref requests);

        var result = await fx.Managed.InstallAsync(game, wanted, []);

        Assert.False(result.Success);
        Assert.Equal(ExtrasConflicts.BlockedPrefix + LinuxManagedComponentService.DisplayDependencyName(installed), result.Message);
        Assert.Null(fx.Records.Find(game, wanted));
        Assert.Equal(before, Files(game));
        Assert.Equal(asked, Volatile.Read(ref requests));
    }

    [Fact]
    public async Task OptiScalerAndHsf_TheirOwnInstallPaths_AreRefusedToo()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var game = FgGame(fx, "Conflict paths");
        Seed(fx, game, ManagedComponentKind.DlssEnablerStandalone, "version.dll");

        var optiScaler = await fx.Managed.InstallOptiScalerAsync(game, OptiScalerVariant.Stable);
        var hsf = await fx.Managed.InstallHsfAsync(game, launchpadOn: true);

        Assert.Equal(ExtrasConflicts.BlockedPrefix + "DLSS Enabler (Standalone)", optiScaler.Message);
        Assert.Equal(ExtrasConflicts.BlockedPrefix + "DLSS Enabler (Standalone)", hsf.Message);
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.OptiScaler));
        Assert.Null(fx.Records.Find(game, ManagedComponentKind.Hsf));
    }

    [Fact]
    public async Task Row_OfABlockedExtra_ReadsRemoveXFirst_AndSaysWhy_WhileTheInstalledOneKeepsItsRemove()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var game = FgGame(fx, "Conflict row");
        Seed(fx, game, ManagedComponentKind.Rtx40MfgStandalone, "version.dll");
        fx.Records.Find(game, ManagedComponentKind.Rtx40MfgStandalone)!.Metadata["UMFG.ProxyName"] = "version.dll";

        var components = ComponentProbe.Probe(game, Files(game));
        fx.Managed.Decorate(game, components);
        var mfgUnlock = components.Single(c => c.Kind == ManagedComponentKind.MfgAdaUnlock);
        var row = new ComponentRowViewModel(mfgUnlock, new CommunityToolkit.Mvvm.Input.RelayCommand(() => { }));

        Assert.False(mfgUnlock.ActionAllowed);
        Assert.Equal(ManagedComponentKind.Rtx40MfgStandalone, mfgUnlock.ExtraBlocker);
        Assert.Equal("Remove Universal MFG first", row.Action);
        Assert.False(row.IsActionEnabled);
        Assert.Equal(ExtrasConflicts.BlockedPrefix + "Universal MFG Unlocker", row.Note);
        var umfg = components.Single(c => c.Kind == ManagedComponentKind.Rtx40MfgStandalone);
        Assert.Null(umfg.ExtraBlocker);
    }

    // ── Anti-cheat warning ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ManifestsAntiCheatList_MarksTheGameByItsTitle()
    {
        const string manifest = """{ "version": 3, "dxvkBlacklist": ["Helldivers 2"] }""";
        using var http = new HttpClient(new JsonHandler(manifest));
        var service = new UpstreamGameLibraryPolicyService(new UpstreamRhiManifestService(http, "https://manifest.test/manifest.json"));
        var root = Path.Combine(Path.GetTempPath(), "rhi-ac-" + Guid.NewGuid().ToString("N"));
        try
        {
            var listed = new DetectedGame { Name = "Helldivers 2", InstallPath = Directory.CreateDirectory(Path.Combine(root, "hd2")).FullName, Source = "Steam", Runner = "Proton" };
            var other = new DetectedGame { Name = "Hades", InstallPath = Directory.CreateDirectory(Path.Combine(root, "hades")).FullName, Source = "Steam", Runner = "Proton" };

            var applied = await service.ApplyAsync([listed, other]);

            Assert.True(applied.Single(g => g.Name == "Helldivers 2").OnAntiCheatList);
            Assert.False(applied.Single(g => g.Name == "Hades").OnAntiCheatList);
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task Unlocks_WarnInAnAntiCheatGame_OnlyThere_AndDontShowAgainIsPerMod()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var shown = new List<DismissibleNotice>();
        var answer = new DismissibleNoticeAnswer(false, false);
        fx.Vm.ConfirmDismissibleAsync = notice => { shown.Add(notice); return Task.FromResult(answer); };
        var listed = FgGame(fx, "Anti-cheat game");
        listed.OnAntiCheatList = true;
        var free = FgGame(fx, "Offline game");

        // Not on the list: MFG Unlock asks nothing.
        Assert.True(await fx.Vm.InstallNotices.ConfirmBeforeInstallAsync(free, ManagedComponentKind.MfgAdaUnlock, "MFG Unlock"));
        Assert.Empty(shown);

        // On the list: the warning, with the game and the mod; Cancel stops the install.
        Assert.False(await fx.Vm.InstallNotices.ConfirmBeforeInstallAsync(listed, ManagedComponentKind.MfgAdaUnlock, "MFG Unlock"));
        var notice = Assert.Single(shown);
        Assert.Equal("Anti-cheat game", notice.Title);
        Assert.Equal("Anti-cheat game is on RHI's anti-cheat list.", notice.Paragraphs[0]);
        Assert.StartsWith("MFG Unlock isn't supported in games with online anti-cheat", notice.Paragraphs[1], StringComparison.Ordinal);
        Assert.Contains("cancelled", fx.Vm.StatusText, StringComparison.OrdinalIgnoreCase);

        // Continue with "Don't show this again": not asked again for MFG Unlock, still asked for 20/30 FG Unlock.
        answer = new DismissibleNoticeAnswer(true, true);
        Assert.True(await fx.Vm.InstallNotices.ConfirmBeforeInstallAsync(listed, ManagedComponentKind.MfgAdaUnlock, "MFG Unlock"));
        Assert.Equal(2, shown.Count);
        Assert.True(await fx.Vm.InstallNotices.ConfirmBeforeInstallAsync(listed, ManagedComponentKind.MfgAdaUnlock, "MFG Unlock"));
        Assert.Equal(2, shown.Count);
        answer = new DismissibleNoticeAnswer(false, false);
        Assert.False(await fx.Vm.InstallNotices.ConfirmBeforeInstallAsync(listed, ManagedComponentKind.Dlssg2030Unlock, "20/30 FG Unlock"));
        Assert.Equal(InstallNoticePresenter.AntiCheatKey(ManagedComponentKind.Dlssg2030Unlock), shown[^1].Key);

        // Components without the warning (ReShade) never show it, even on the list.
        var before = shown.Count;
        Assert.True(await fx.Vm.InstallNotices.ConfirmBeforeInstallAsync(listed, ManagedComponentKind.ReShade, "ReShade"));
        Assert.Equal(before, shown.Count);
    }

    private sealed class JsonHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
    }
}

/// <summary>#362 (upstream 2.9.5): MFG Unlock 1.10 can no longer be installed in 32-bit games, which it doesn't support.</summary>
[Collection(UiLanguageCollection.Name)]
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class MfgUnlockBitnessTests
{
    [Fact]
    public async Task MfgUnlock_InA32BitGame_IsRefusedBeforeAnything_ReShadeIncluded()
    {
        var requests = 0;
        using var fx = await ViewModelFixture.StartAsync([], httpResponse: _ => { Interlocked.Increment(ref requests); return null; });
        var game = ExtrasConflictsTests.FgGame(fx, "Thirty-two");
        PeArchitectureDetectorTests.WritePe(game.ExecutablePath!, 0x014c, 4096);
        var asked = Volatile.Read(ref requests);

        var result = await fx.Managed.InstallAsync(game, ManagedComponentKind.MfgAdaUnlock, []);

        Assert.False(result.Success);
        Assert.Equal(LinuxManagedComponentService.MfgUnlockNeeds64BitMessage, result.Message);
        Assert.Empty(fx.Records.FindAll(game));
        Assert.Equal(asked, Volatile.Read(ref requests));
    }
}

/// <summary>
/// #362 (upstream 2.9.5): DLSS Enabler's ⚙ has its frame generation settings in dlss-enabler.ini beside it; a change is one
/// journaled write on its record (the file created from DLSS Enabler's defaults the first time), and an update keeps it.
/// </summary>
[Collection(UiLanguageCollection.Name)]
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class DlssEnablerSettingsTests
{
    [Fact]
    public void SetInText_ChangesOneValue_KeepsComments_AndAddsAMissingKey()
    {
        var text = DlssEnablerConfig.DefaultText;
        Assert.Equal("0", DlssEnablerConfig.GetFromText(text, "Performance", "MFGOverrideMode"));
        Assert.Equal("4.10.0.23", DlssEnablerConfig.GetFromText(text, "Meta", "configVersion"));

        var changed = DlssEnablerConfig.SetInText(text, "Performance", "MFGOverrideMode", "4");
        Assert.Equal("4", DlssEnablerConfig.GetFromText(changed, "Performance", "MFGOverrideMode"));
        Assert.Equal(text.Split("\r\n").Length, changed.Split("\r\n").Length); // one line replaced, CRLF kept
        Assert.Contains("; Forced MFG multiplier:", changed, StringComparison.Ordinal);
        var added = DlssEnablerConfig.SetInText("[UI]\r\nMonitoring=true\r\n", "Performance", "DynamicMFG", "true");
        Assert.Equal("[UI]\r\nMonitoring=true\r\n\r\n[Performance]\r\nDynamicMFG=true\r\n", added);
    }

    [Fact]
    public async Task Settings_WriteTheIniBesideDlssEnabler_OnItsRecord_AndAreGreyedUntilInstalled()
    {
        using var fx = await ViewModelFixture.StartAsync([]);
        var game = ExtrasConflictsTests.FgGame(fx, "DLSS Enabler settings");
        Assert.Null(fx.Managed.DlssEnablerSettingsText(game));
        var greyed = FgSettingsBuilder.DlssEnabler(null, null, (_, _, _) => ComponentOperationResult.Fail("no"), _ => { });
        foreach (var row in greyed.Sections.SelectMany(section => section.Rows)) row.Refresh();
        Assert.All(greyed.Sections.SelectMany(section => section.Rows), row => Assert.False(row.IsEnabled));

        ExtrasConflictsTests.Seed(fx, game, ManagedComponentKind.DlssEnablerStandalone, "version.dll");
        var ini = DlssEnablerConfig.PathIn(game.BinaryDirectory!);
        var text = fx.Managed.DlssEnablerSettingsText(game);
        Assert.Equal(DlssEnablerConfig.DefaultText, text); // not there yet: DLSS Enabler's defaults
        var content = FgSettingsBuilder.DlssEnabler(text, game.BinaryDirectory, (section, key, value) => fx.Managed.SetDlssEnablerSetting(game, section, key, value), _ => { });
        var multiplier = content.Sections[0].Rows[1];
        foreach (var row in content.Sections.SelectMany(section => section.Rows)) row.Refresh();
        Assert.Equal([8, 2], content.Sections.Select(section => section.Rows.Count));
        Assert.Equal(0, multiplier.SelectedIndex); // Game decides

        multiplier.SelectedIndex = 4; // 4x

        Assert.True(File.Exists(ini));
        Assert.Equal("4", DlssEnablerConfig.GetFromText(File.ReadAllText(ini), "Performance", "MFGOverrideMode"));
        Assert.Contains("configVersion=4.10.0.23", File.ReadAllText(ini), StringComparison.Ordinal);
        var listed = fx.Records.Find(game, ManagedComponentKind.DlssEnablerStandalone)!.Files.Single(file => file.Path == ini);
        Assert.True(listed.AllowUserChanges);
        Assert.Equal(RHI.Core.Deployment.FileHash.Sha256Hex(ini), listed.Sha256);
    }
}
