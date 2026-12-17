using System.Diagnostics;
using RHI.Platform.Linux.Overlay;

namespace RHI.Core.Tests;

/// <summary>
/// The test assembly's entry point (the test SDK's empty one is turned off). The test runner never calls it; a test that
/// needs a second real process starts this assembly again (<see cref="Start"/>) with one of the helpers below, so it needs
/// nothing on the machine beyond the .NET host it already runs on.
/// </summary>
internal static class TestHelperProgram
{
    public static async Task<int> Main(string[] args) => args switch
    {
        ["hold-overlay-key", var address] => await HoldOverlayKeyAsync(address),
        _ => 2,
    };

    /// <summary>
    /// Another RHI on the bus at <paramref name="address"/>: it takes the overlay key's name with RHI's own
    /// <see cref="OverlayKeyOwner"/>, prints "owned" once the bus has answered, and holds it until it is killed (or its
    /// test goes away: standard input closes).
    /// </summary>
    private static async Task<int> HoldOverlayKeyAsync(string address)
    {
        await using var owner = new OverlayKeyOwner(async () =>
        {
            var connection = new Tmds.DBus.Protocol.DBusConnection(address);
            await connection.ConnectAsync();
            return connection;
        });
        var owned = await owner.TryOwnAsync();
        Console.WriteLine(owned ? "owned" : "refused");
        Console.Out.Flush();
        if (!owned) return 1;
        await Console.In.ReadToEndAsync();
        return 0;
    }

    /// <summary>Starts this assembly as its own process running <paramref name="arguments"/> (output and input redirected).</summary>
    public static Process Start(params string[] arguments)
    {
        var start = new ProcessStartInfo(DotnetHost()) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardInput = true };
        start.ArgumentList.Add("exec");
        start.ArgumentList.Add(typeof(TestHelperProgram).Assembly.Location);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return Process.Start(start) ?? throw new InvalidOperationException("the test helper did not start");
    }

    // The dotnet host running these tests: the SDK names it for its child processes; else this process is it (vstest's
    // testhost runs under it); else the one on PATH.
    private static string DotnetHost()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host && File.Exists(host)) return host;
        if (Environment.ProcessPath is { } self && Path.GetFileNameWithoutExtension(self) == "dotnet") return self;
        return "dotnet";
    }
}
