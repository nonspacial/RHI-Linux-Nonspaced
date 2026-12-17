using RHI.CliProtocol;
using RHI.Platform.Linux.Overlay;
using RHI.Platform.Linux.Ux;

namespace RHI.Core.Tests;

/// <summary>
/// Council r1, item 15 (the owner's real-game test found /run/user/1000/rhi-linux at 0755, left by a test run): every folder
/// RHI makes in $XDG_RUNTIME_DIR is made 0700 (the overlay's session records and KWin's, the control socket's, the
/// hand-off's); a folder already there is never changed, and the hand-off and the control socket refuse one that isn't
/// private. The tests themselves run with XDG_RUNTIME_DIR redirected to a 0700 folder of their own.
/// </summary>
public sealed class RuntimeFolderModeTests : IDisposable
{
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private readonly string _runtime = Directory.CreateDirectory(Path.Combine(TestEnvironmentIsolation.RuntimeRoot, "fm-" + Guid.NewGuid().ToString("N")[..8]), Private).FullName;
    private string RhiFolder => Path.Combine(_runtime, "rhi-linux");

    public void Dispose()
    {
        try { Directory.Delete(_runtime, recursive: true); } catch (IOException) { }
    }

    private static UnixFileMode Mode(string folder) => new DirectoryInfo(folder).UnixFileMode;

    [Fact]
    public void TheTestRun_HasARuntimeFolderOfItsOwn_NeverTheSessions()
    {
        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR")!;
        Assert.Equal(TestEnvironmentIsolation.RuntimeRoot, runtime);
        Assert.Equal(Private, Mode(runtime));
        Assert.Contains($"/run/user/{ControlSocket.CurrentUid}/rhi-linux", TestEnvironmentIsolation.RealRhiDirectories);
        Assert.Equal(Path.Combine(runtime, "rhi-linux"), OverlaySessionFolder.Path());
        Assert.StartsWith(runtime + "/", KWinScripts.RecordFolder);
        Assert.StartsWith(runtime + "/", ControlSocket.DefaultPath(out _)!);
        Assert.StartsWith(runtime + "/", InstanceHandoff.DefaultSocketPath);
    }

    [Fact]
    public void KWinsRecords_AreMade0700_TheSessionFolderAboveThemToo()
    {
        var records = Path.Combine(OverlaySessionFolder.For(n => n == "XDG_RUNTIME_DIR" ? _runtime : null, "/unused"), "kwin-scripts");

        KWinScripts.NoteLoaded(records, "rhi-overlay-1-1");

        Assert.Equal(Private, Mode(RhiFolder));
        Assert.Equal(Private, Mode(records));
    }

    [Fact]
    public void TheHandoffsFolder_IsMade0700_AndOneThatIsntPrivate_IsRefusedAndLeftAsItIs()
    {
        using (var listener = InstanceHandoff.Listen(_ => { }, Path.Combine(RhiFolder, "handoff.sock")))
        {
            Assert.NotNull(listener);
            Assert.Equal(Private, Mode(RhiFolder));
        }

        File.SetUnixFileMode(RhiFolder, Private | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        Assert.Null(InstanceHandoff.Listen(_ => { }, Path.Combine(RhiFolder, "handoff.sock")));
        Assert.NotEqual(Private, Mode(RhiFolder)); // never chmodded
    }

    [Fact]
    public void TheControlSocketsFolder_IsMade0700_AndOneThatIsntPrivate_IsRefusedAndLeftAsItIs()
    {
        var socket = Path.Combine(RhiFolder, ControlSocket.SocketFileName);
        var logged = new List<string>();
        using (var server = ControlSocketServer.TryStart((_, _) => Task.FromResult(ControlReply.Success(null)), out var problem, socket, logged.Add))
        {
            Assert.True(server is not null, problem);
            Assert.Equal(Private, Mode(RhiFolder));
        }

        var open = Private | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        File.SetUnixFileMode(RhiFolder, open);
        Assert.Null(ControlSocketServer.TryStart((_, _) => Task.FromResult(ControlReply.Success(null)), out var refused, socket, logged.Add));
        Assert.Contains("Other users can open this folder", refused);
        Assert.Equal(open, Mode(RhiFolder)); // never chmodded
        Assert.Contains(logged, line => line.Contains("remove that folder", StringComparison.Ordinal));
    }
}
