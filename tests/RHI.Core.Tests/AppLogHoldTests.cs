using RHI.Core.Services;

namespace RHI.Core.Tests;

/// <summary>#323 S27: a write that passed the hold check just before a hold began never recreates the log folder during the hold.</summary>
public sealed class AppLogHoldTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rhi-applog-hold-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    [Fact]
    public void S27_AWriteThatRacesAHold_IsHeld_NotWrittenIntoARecreatedFolder()
    {
        var state = Path.Combine(_root, "state");
        var log = new AppLog(Path.Combine(state, "logs", "rhi.log"));
        log.Write("before", "the log folder exists");
        IDisposable? hold = null;
        // The hold begins (and the folder moves away, as in the tarball swap) after this write's first check.
        log.AfterHoldCheckForTesting = () =>
        {
            hold = log.HoldWrites();
            Directory.Delete(state, recursive: true);
        };

        log.Write("racing", "written while the folder was away");

        Assert.False(Directory.Exists(state)); // not recreated during the hold
        log.AfterHoldCheckForTesting = null;
        Directory.CreateDirectory(Path.Combine(state, "logs"));
        hold!.Dispose();
        Assert.Contains("written while the folder was away", File.ReadAllText(Path.Combine(state, "logs", "rhi.log")), StringComparison.Ordinal);
    }
}
