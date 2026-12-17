using RHI.Core.Models;
using RHI.Platform.Linux.Overlay;

namespace RHI.Core.Tests;

/// <summary>
/// Council r1, item 14 (the owner's real-game test): a game the Xbox app installed, in front, was refused as NotAGame. Wine
/// gave the game's process its NT object path, <c>\??\Z:\…\Game.exe</c>, as argv[0], and the app's launcher names the
/// game's payload folder itself (<c>launcher run &lt;folder&gt; … --exe Game.exe</c>). Both are the game: the
/// <c>\??\</c> and <c>\\?\</c> prefixes are taken off before the Z: drive is read, and an argument equal to a game's folder
/// counts as in it (the most specific folder still wins). The pause's tree uses the same rule.
/// </summary>
public sealed class OverlayNtPathTests
{
    private const string Folder = "/games/payloads/ABC";
    private const string Exe = Folder + "/Game.exe";

    private sealed class Table(params (ProcessEntry Entry, string[] Args)[] rows) : IProcessTable
    {
        private readonly Dictionary<int, (ProcessEntry Entry, string[] Args)> _rows = rows.ToDictionary(r => r.Entry.Pid);
        public ProcessEntry? Get(int pid) => _rows.TryGetValue(pid, out var r) ? r.Entry : null;
        public IReadOnlyList<ProcessEntry> All() => _rows.Values.Select(r => r.Entry).ToList();
        public IReadOnlyList<string> CommandLine(int pid) => _rows.TryGetValue(pid, out var r) ? r.Args : [];
        public bool SignalIfSame(ProcessEntry entry, int signal) => false;
    }

    private static (ProcessEntry, string[]) P(int pid, int parent, string name, params string[] args) => (new ProcessEntry(pid, parent, 'S', (ulong)pid, name), args);

    private static DetectedGame PayloadGame => new() { Name = "A Payload Game", Source = "Xbox", InstallPath = Folder, ExecutablePath = Exe };

    [Theory]
    [InlineData(@"\??\Z:\games\payloads\ABC\Game.exe")]
    [InlineData(@"\\?\Z:\games\payloads\ABC\Game.exe")]
    [InlineData(@"Z:\games\payloads\ABC\Game.exe")]
    public void WinesNtObjectPath_IsTheGamesExe_InTheResolverAndThePausesTree(string argv0)
    {
        Assert.Equal(Exe, WinePaths.FromZDrive(argv0));
        var table = new Table(P(1, 0, "systemd"), P(5, 1, "RHI"), P(1916889, 5, "Game.exe", argv0));

        Assert.Same(PayloadGame.Name, OverlayGameResolver.MatchProcess(table, 1916889, [PayloadGame])?.Name);
        Assert.True(GameProcessTree.Names([argv0], Exe));
        Assert.Equal([1916889], GameProcessTree.Find(table, Exe, ownPid: 5).Select(p => p.Pid)); // a paused game's own tree
    }

    [Fact]
    public void OtherDrivesAndPrefixesStayWindowsPaths()
    {
        Assert.Null(WinePaths.FromZDrive(@"\??\C:\windows\system32\steam.exe"));
        Assert.Null(WinePaths.FromZDrive(@"\??\"));
        Assert.Null(WinePaths.FromZDrive(@"\\.\Z:\pipe"));
    }

    [Fact]
    public void AnArgumentEqualToTheGamesFolder_IsInIt_AndTheMostSpecificFolderWins()
    {
        var payloads = new DetectedGame { Name = "Every payload", Source = "Manual", InstallPath = "/games/payloads" };
        string[] launcher = ["launcher", "run", Folder, "/opt/launcher/runtime/bin/wine", "--exe", "Game.exe"];

        Assert.Equal("A Payload Game", OverlayGameResolver.MatchArguments(launcher, [payloads, PayloadGame])?.Name);
        Assert.Equal("A Payload Game", OverlayGameResolver.MatchArguments(launcher, [PayloadGame, payloads])?.Name);
        Assert.Equal("A Payload Game", OverlayGameResolver.MatchArguments(["run", Folder + "/"], [PayloadGame])?.Name); // with its slash too
        Assert.Null(OverlayGameResolver.MatchArguments(["run", Folder + "-other"], [PayloadGame])); // a sibling's name isn't it

        // The game's process is a child of the launcher: found through the parent when its own argv says nothing
        var table = new Table(P(1, 0, "systemd"), P(99, 1, "launcher", launcher), P(100, 99, "Game.exe", "Game.exe"));
        Assert.Equal("A Payload Game", OverlayGameResolver.MatchProcess(table, 100, [PayloadGame])?.Name);
    }
}
