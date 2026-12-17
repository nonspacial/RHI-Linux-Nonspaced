using RHI.Core.Services;
using RHI.Platform.Linux.Detection;

namespace RHI.Core.Tests;

/// <summary>
/// Owner rule (no Windows DLLs in native Linux games): a Lutris game on Lutris' <c>linux</c> runner is a native Linux game,
/// so every deploy path refuses it through <see cref="GameRunners.IsNativeLinux"/>. A <c>linux</c>-runner config that names a
/// Wine prefix or Wine version drives a Windows program through a script and keeps its Wine runner.
/// </summary>
public sealed class LutrisNativeRunnerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rhi-lutris-native-" + Guid.NewGuid().ToString("N"));
    private string Home => Path.Combine(_root, "home");
    private string ConfigRoot => Path.Combine(Home, ".local", "share", "lutris", "games");

    public LutrisNativeRunnerTests() => Directory.CreateDirectory(ConfigRoot);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string File(string directory, string name, byte[] bytes)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        System.IO.File.WriteAllBytes(path, bytes);
        return path;
    }

    [Theory]
    [InlineData("linux")]
    [InlineData("Linux")]
    public void LinuxRunner_IsNativeLinux(string runner)
    {
        var exe = File(Path.Combine(Home, "Games", "native-game"), "game.x86_64", [0x7F, (byte)'E', (byte)'L', (byte)'F']);
        System.IO.File.WriteAllText(Path.Combine(ConfigRoot, "native-game-1700000000.yml"), $"""
            game:
              exe: {exe}
            name: Native Game
            runner: {runner}
            """);

        var game = Assert.Single(LutrisGameDetector.DetectIn([ConfigRoot], Home, CancellationToken.None));

        Assert.True(GameRunners.IsNativeLinux(game), game.Runner);
        Assert.Null(game.PrefixPath);
        Assert.Null(game.CompatibilityLayerType);
    }

    [Fact]
    public void LinuxRunnerDrivingAWinePrefix_KeepsItsWineRunner()
    {
        var gameDir = Path.Combine(Home, "Games", "wrapped");
        File(gameDir, "Wrapped.exe", [(byte)'M', (byte)'Z', 0, 0]);
        var prefix = Path.Combine(Home, "Games", "wrapped-prefix");
        Directory.CreateDirectory(Path.Combine(prefix, "drive_c"));
        System.IO.File.WriteAllText(Path.Combine(ConfigRoot, "wrapped-1700000000.yml"), $"""
            game:
              exe: {Path.Combine(gameDir, "Wrapped.exe")}
              prefix: {prefix}
            name: Wrapped
            runner: linux
            """);

        var game = Assert.Single(LutrisGameDetector.DetectIn([ConfigRoot], Home, CancellationToken.None));

        Assert.False(GameRunners.IsNativeLinux(game));
        Assert.Equal("Lutris Wine", game.Runner);
    }
}
