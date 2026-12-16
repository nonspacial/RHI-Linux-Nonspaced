namespace RHI.Core.Tests;

/// <summary>The test UI-thread stand-in must never take the test host down.</summary>
public sealed class UiThreadStandInTests
{
    [Fact]
    public void APostAfterDispose_IsDropped_NotThrown()
    {
        var ui = new UiThreadStandIn();
        ui.Dispose();
        var ran = false;

        var posted = Record.Exception(() => ui.Post(_ => ran = true, null));

        Assert.Null(posted); // thrown on a pool thread, this crashed the host in a full gate run
        Assert.False(ran);
    }
}
