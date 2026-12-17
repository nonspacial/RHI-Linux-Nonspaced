using RHI.Core.Models;
using RHI.Platform.Linux.Detection.Xbox;

namespace RHI.Platform.Linux.Deployment;

/// <summary>
/// GitHub #1 (pedroribeiro1718): Nexus Launcher runs a title from a temporary <c>.xodus-chain-*</c> copy beside the payload,
/// so ReShade resolves <c>.\reshade-shaders\…</c> against that copy and finds no shaders, and add-ons put beside the payload
/// after the copy was made never load. For a Nexus title, RHI writes the search paths as the payload's own Windows path
/// (<c>Z:\home\…</c>) and, when the user set none, <c>[ADDON] AddonPath</c> to the payload folder. Other games are unchanged.
/// </summary>
internal static class NexusReShadeSearchPaths
{
    private static bool Applies(DetectedGame game, string? directory)
        => string.Equals(game.Runner, NexusLauncher.RunnerName, StringComparison.Ordinal)
           && !string.IsNullOrWhiteSpace(game.PrefixPath) && !string.IsNullOrWhiteSpace(directory);

    /// <summary>The payload folder (<paramref name="directory"/>, else the game's binary folder) as the game sees it, for an
    /// AddonPath the user did not set; null for any other game.</summary>
    internal static string? AddonPathFor(DetectedGame game, string? directory = null)
        => Applies(game, directory ??= game.BinaryDirectory) ? XnaGacReShade.WindowsPathOf(game.PrefixPath!, directory!) : null;

    /// <summary><paramref name="paths"/> with each entry relative to the ReShade.ini's folder (<paramref name="directory"/>, else
    /// the game's binary folder; <c>.\…</c>) as the payload's own Windows path.</summary>
    internal static IReadOnlyList<string> For(DetectedGame game, IReadOnlyList<string> paths, string? directory = null)
    {
        directory ??= game.BinaryDirectory;
        if (!Applies(game, directory)) return paths;
        return paths.Select(path => path.StartsWith(@".\", StringComparison.Ordinal)
                ? XnaGacReShade.WindowsPathOf(game.PrefixPath!, Path.Combine(directory!, path[2..].Replace('\\', Path.DirectorySeparatorChar)))
                : path)
            .ToArray();
    }
}
