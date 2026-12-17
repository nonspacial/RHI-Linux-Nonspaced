using RHI.Core.Models;
using RHI.Platform.Linux.Deployment;

namespace RHI.Core.Tests;

/// <summary>
/// GitHub #1 (pedroribeiro1718): Nexus Launcher runs a title from a temporary copy, so its ReShade search paths and add-on folder
/// are the payload's own Windows path; every other game keeps the relative paths.
/// </summary>
public sealed class NexusReShadeSearchPathsTests
{
    private static DetectedGame Nexus(string binary) => new()
    {
        Name = "Nexus", InstallPath = binary, Runner = "Nexus Launcher",
        PrefixPath = Path.Combine(Path.GetTempPath(), "rhi nexus prefix"), BinaryDirectory = binary,
    };

    [Fact]
    public void NexusShaderPath_UsesTheStablePayloadPathInsteadOfTheMaterializedLaunchChain()
    {
        var binary = Path.Combine(Path.GetTempPath(), "rhi nexus payload", "bin");

        var paths = NexusReShadeSearchPaths.For(Nexus(binary), [@".\reshade-shaders\RHI\Lilium\Shaders\**", @"D:\own\Shaders"]);

        var expected = "Z:" + Path.GetFullPath(Path.Combine(binary, "reshade-shaders", "RHI", "Lilium", "Shaders", "**")).Replace('/', '\\');
        Assert.Equal([expected, @"D:\own\Shaders"], paths);
    }

    [Fact]
    public void NexusAddonPath_UsesTheStablePayloadDirectory()
    {
        var binary = Path.Combine(Path.GetTempPath(), "rhi nexus payload", "bin");

        Assert.Equal("Z:" + Path.GetFullPath(binary).Replace('/', '\\'), NexusReShadeSearchPaths.AddonPathFor(Nexus(binary)));
    }

    [Fact]
    public void NonNexusShaderPath_StaysRelative()
    {
        var game = new DetectedGame { Name = "Proton", InstallPath = Path.GetTempPath(), Runner = "Proton", BinaryDirectory = Path.GetTempPath(), PrefixPath = "/p" };

        Assert.Equal(@".\reshade-shaders\RHI\Lilium\Shaders\**", Assert.Single(NexusReShadeSearchPaths.For(game, [@".\reshade-shaders\RHI\Lilium\Shaders\**"])));
        Assert.Null(NexusReShadeSearchPaths.AddonPathFor(game));
    }
}
