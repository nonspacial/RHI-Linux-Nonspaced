using RHI.Core.Models;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// #356 (upstream 2.9.6.6 <c>3423d2cd</c>): Luma mods the Luma wiki shares on Discord (Resident Evil 4 (2005), Dead Space,
/// the Yakuza remasters…) are Discord links, never downloads. RHI cannot download them: the install says where to get the
/// mod, and the Luma row's button reads "Get on Discord" and opens the thread (in the Discord app when it is installed).
/// Before, RHI took the Discord link for the mod's download and the install failed on the Luma trust policy.
/// </summary>
public sealed class LumaDiscordOnlyTests : IDisposable
{
    // Rows of https://github.com/Filoppi/Luma-Framework/wiki as served on 16 Dec 2026 (badge images removed).
    private const string WikiSnippet = """
        <table>
        <tr><th>Name</th><th>Author</th><th>Download Link</th><th>Status</th><th>Special Notes</th><th>Features</th></tr>
        <tr><td>Resident Evil 4 (2005)</td><td>DristoforColumb</td>
        <td><a href="https://discord.com/channels/1161035767917850784/1579524449210998794/1579524449210998794" rel="nofollow"></a></td>
        <td>✅</td><td></td><td></td></tr>
        <tr><td>Dead Space</td><td>DristoforColumb</td>
        <td><a href="https://discord.com/channels/1161035767917850784/1573653633076302015" rel="nofollow"></a></td>
        <td>✅</td><td></td><td></td></tr>
        <tr><td>Prey</td><td>Pumbo</td>
        <td><a href="https://github.com/Filoppi/Luma-Framework/releases/latest/download/Luma-Prey.zip"></a> · <a href="https://discord.com/channels/1/2"></a></td>
        <td>✅</td><td></td><td></td></tr>
        </table>
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "rhi-luma-discord-" + Guid.NewGuid().ToString("N"));

    public LumaDiscordOnlyTests() => Directory.CreateDirectory(_root);

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    [Fact]
    public void Wiki_DiscordRow_IsItsDiscordLink_NeverADownload()
    {
        var mods = LumaCatalogService.ParseCompletedMods(WikiSnippet).ToDictionary(mod => mod.Name);

        var re4 = mods["Resident Evil 4 (2005)"];
        Assert.Null(re4.DownloadUrl);
        Assert.Equal("https://discord.com/channels/1161035767917850784/1579524449210998794/1579524449210998794", re4.DiscordUrl);
        Assert.True(re4.IsDiscordOnly);
        Assert.False(re4.IsNexusOnly);
        // A GitHub mod that also links Discord keeps its download.
        Assert.Equal("https://github.com/Filoppi/Luma-Framework/releases/latest/download/Luma-Prey.zip", mods["Prey"].DownloadUrl);
        Assert.False(mods["Prey"].IsDiscordOnly);
    }

    [Fact]
    public void Merge_ADiscordRowTakesASameNamedReleaseBuild_AsUpstream()
    {
        var wiki = LumaCatalogService.ParseCompletedMods(WikiSnippet);
        var release = new LumaCatalogEntry("Dead Space", "", "https://github.com/Filoppi/Luma-Framework/releases/download/latest-800/Luma-Dead_Space.zip", "✅", null, null);

        var deadSpace = LumaCatalogService.MergeReleaseMods(wiki, [release]).Single(mod => mod.Name == "Dead Space");

        Assert.Equal(release.DownloadUrl, deadSpace.DownloadUrl);
        Assert.False(deadSpace.IsDiscordOnly);
    }

    [Fact]
    public void DiscordOnlyMod_IsNotOfferedForInstall_AndSaysWhereToGetIt()
    {
        var re4 = LumaCatalogService.ParseCompletedMods(WikiSnippet).Single(mod => mod.Name == "Resident Evil 4 (2005)");
        var exe = Path.Combine(_root, "bio4.exe");
        PeArchitectureDetectorTests.WritePe(exe, 0x14c, 4096);
        var game = new DetectedGame { Name = "Resident Evil 4", InstallPath = _root, BinaryDirectory = _root, ExecutablePath = exe, Runner = "Proton" };

        Assert.False(LumaFrameworkDeploymentService.IsNamedGameEligible(game, re4));
        Assert.Equal(LumaFrameworkDeploymentService.DiscordOnlyInstallMessage, LumaFrameworkDeploymentService.NamedEligibilityReason(game, re4));
        Assert.NotEqual(LumaFrameworkDeploymentService.DiscordOnlyInstallMessage,
            UiLocalizationService.PresentFor("pt-BR", LumaFrameworkDeploymentService.DiscordOnlyInstallMessage));
    }

    [Fact]
    public void Row_DiscordOnlyMod_ShowsGetOnDiscord_AndOpensTheThread()
    {
        var state = new LumaNexusRowState();
        var opened = new List<string?>();
        var command = new CommunityToolkit.Mvvm.Input.RelayCommand<string?>(opened.Add);

        state.SetDiscord("https://discord.com/channels/1161035767917850784/1573653633076302015", command);

        Assert.True(state.IsVisible);
        Assert.Equal(LumaNexusRowMode.Discord, state.Mode);
        Assert.Equal(UiLocalizationService.Text("Get on Discord"), state.Label);
        Assert.Equal(UiLocalizationService.Text("Lu.GetOnDiscordTip"), state.Tip);
        state.Command!.Execute(state.Url);
        Assert.Equal(["https://discord.com/channels/1161035767917850784/1573653633076302015"], opened);

        // A link that is not on Discord's own sites is never offered.
        var other = new LumaNexusRowState();
        other.SetDiscord("https://evil.example/channels/1/2", command);
        Assert.False(other.IsVisible);
    }
}
