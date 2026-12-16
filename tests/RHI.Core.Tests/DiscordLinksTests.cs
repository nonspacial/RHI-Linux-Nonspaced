using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Network;
using RHI.Platform.Linux.Paths;

namespace RHI.Core.Tests;

/// <summary>
/// #356 (upstream 2.9.6.6 <c>3423d2cd</c>, 2.9.6.10 <c>500d731f</c>): Discord links open in the Discord app when it is
/// installed, else in the browser. Linux: the app is "installed" when the desktop has a <c>discord://</c> handler
/// (<c>xdg-mime query default x-scheme-handler/discord</c> names a .desktop file that exists); the link is then opened as
/// <c>discord://-/…</c> through the desktop opener, and the web link is the fallback.
/// </summary>
public sealed class DiscordLinksTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rhi-discord-links-" + Guid.NewGuid().ToString("N"));

    public DiscordLinksTests() => Directory.CreateDirectory(_root);

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [Theory]
    [InlineData("https://discord.com/channels/1408098019194310818/1543802634991968366", "discord://-/channels/1408098019194310818/1543802634991968366")]
    [InlineData("https://discordapp.com/channels/1/2/3", "discord://-/channels/1/2/3")]
    [InlineData("https://www.discord.com/invite/abc", "discord://-/invite/abc")]
    [InlineData("https://discord.gg/ultraplace", "discord://-/invite/ultraplace")]
    // A thread opened beside its channel becomes the thread's own link (upstream 500d731f).
    [InlineData("https://discord.com/channels/10/20/threads/30/40", "discord://-/channels/10/30/40")]
    public void AppLink_OfEachDiscordLinkShape(string web, string app)
        => Assert.Equal(app, DiscordLinks.TryToAppUri(web)?.AbsoluteUri);

    [Theory]
    [InlineData("https://discord.com/")]
    [InlineData("https://discord.com/download")]
    [InlineData("https://discord.gg/")]
    [InlineData("https://github.com/channels/1/2")]
    [InlineData("discord://-/channels/1/2")]
    [InlineData("http://evil.example/discord.gg/x")]
    [InlineData("not a link")]
    public void NotADiscordPageLink_HasNoAppLink(string url) => Assert.Null(DiscordLinks.TryToAppUri(url));

    [Fact]
    public void Opener_TriesTheAppFirst_WhenAHandlerIsRegistered_ThenTheWebLink()
    {
        var web = "https://discord.com/channels/1/2";

        Assert.Equal(["discord://-/channels/1/2", web], LinuxDesktopOpener.UriTargets(web, discordAppRegistered: () => true).Select(u => u.AbsoluteUri));
        Assert.Equal([web], LinuxDesktopOpener.UriTargets(web, discordAppRegistered: () => false).Select(u => u.AbsoluteUri));
        // Any other link is opened as it is, and the handler is never asked.
        Assert.Equal(["https://github.com/x"], LinuxDesktopOpener.UriTargets("https://github.com/x", () => throw new InvalidOperationException("asked")).Select(u => u.AbsoluteUri));
    }

    // r1 C3: a Discord link never waits on the caller's (UI) thread: the handler check and the app's start run in the
    // background, and the call returns at once.
    [Fact]
    public void Opener_HandsDiscordLinksToTheBackground_AndReturnsAtOnce()
    {
        var scheduled = new List<Action>();
        var asked = false;
        var (background, registered, start) = (LinuxDesktopOpener.Background, LinuxDesktopOpener.DiscordAppRegistered, LinuxDesktopOpener.StartProcess);
        var started = new List<string>();
        try
        {
            LinuxDesktopOpener.StartProcess = info => { started.Add(info.FileName); return null; }; // nothing ever opens
            LinuxDesktopOpener.Background = scheduled.Add;
            LinuxDesktopOpener.DiscordAppRegistered = () => { asked = true; return false; };

            Assert.True(LinuxDesktopOpener.TryOpenUri("https://discord.gg/ultraplace", out var error));

            Assert.Null(error);
            Assert.False(asked); // nothing was asked on this thread
            Assert.Single(scheduled);
            Assert.Empty(started);
        }
        finally
        {
            LinuxDesktopOpener.Background = background;
            LinuxDesktopOpener.DiscordAppRegistered = registered;
            LinuxDesktopOpener.StartProcess = start;
        }
    }

    [Fact]
    public void Opener_StillRefusesEverythingButWebLinks()
    {
        Assert.False(LinuxDesktopOpener.TryOpenUri("discord://-/channels/1/2", out var error));
        Assert.StartsWith(LinuxDesktopOpener.UnsupportedLinkPrefix, error);
        Assert.Empty(LinuxDesktopOpener.UriTargets("file:///etc/passwd", () => true));
    }

    [Fact]
    public void Handler_IsRegistered_OnlyWhenXdgMimeNamesADesktopFileThatExists()
    {
        var apps = Path.Combine(_root, "share", "applications");
        Directory.CreateDirectory(apps);
        var dataDirs = new[] { Path.Combine(_root, "missing"), Path.Combine(_root, "share") };

        Assert.False(DiscordLinks.IsAppRegistered(() => "", dataDirs)); // xdg-mime prints nothing without a handler
        Assert.False(DiscordLinks.IsAppRegistered(() => null, dataDirs)); // xdg-mime not there
        Assert.False(DiscordLinks.IsAppRegistered(() => "discord.desktop\n", dataDirs)); // a stale default: the app is gone
        Assert.False(DiscordLinks.IsAppRegistered(() => "../../etc/passwd", dataDirs)); // never a path

        File.WriteAllText(Path.Combine(apps, "discord.desktop"), "[Desktop Entry]\nExec=/usr/bin/discord --url -- %u\nMimeType=x-scheme-handler/discord;\n");
        Assert.True(DiscordLinks.IsAppRegistered(() => "discord.desktop\n", dataDirs));
    }

    [Fact]
    public void ApplicationDirs_FollowTheXdgBaseDirectorySpec()
    {
        Assert.Equal(["/h/.local/share/applications", "/usr/local/share/applications", "/usr/share/applications"],
            DiscordLinks.ApplicationDataDirs(home: "/h", dataHome: null, dataDirs: null).Select(d => Path.Combine(d, "applications")));
        Assert.Equal(["/xh/applications", "/a/applications", "/b/applications"],
            DiscordLinks.ApplicationDataDirs(home: "/h", dataHome: "/xh", dataDirs: "/a::/b").Select(d => Path.Combine(d, "applications")));
    }

    // Help › Discord (upstream 2.9.5 05573b93, issue #130): an invite, not a channel link, which shows an empty server to
    // anyone not already in it.
    [Fact]
    public void HelpDiscord_IsTheUltraPlaceInvite()
        => Assert.Equal("https://discord.gg/ultraplace", TopBarPresenter.HelpMenu.Single(item => item.Action == HelpAction.Discord).Url);
}
