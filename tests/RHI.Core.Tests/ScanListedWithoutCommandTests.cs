using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Desktop.Localization;
using RHI.Desktop.ViewModels;
using RHI.Platform.Linux.Settings;

namespace RHI.Core.Tests;

/// <summary>
/// w12 follow-up (merge review nit 1): games a detector listed without a launch command (Lutris prefixes whose store entries
/// each start another game, Wine prefixes whose runtime markers cannot be read) get their own plain line in the scan notice,
/// naming the control that fixes it, EN + PT-BR; they are never counted in the "N item(s) skipped" line. w12 final review
/// m1: the line counts only games of the final library still without a command (Edit game's commands applied), and is left
/// out at 0; with nothing else to say there is no notice at all.
/// </summary>
[Collection(UiLanguageCollection.Name)]
public sealed class ScanListedWithoutCommandTests
{
    private static readonly string A = Path.Combine(Path.GetTempPath(), "rhi-listed-a");
    private static readonly string B = Path.Combine(Path.GetTempPath(), "rhi-listed-b");

    private static DetectedGame Listed(string path, string? command = null)
        => new() { Name = Path.GetFileName(path), Source = "Lutris", InstallPath = path, LaunchCommand = command };

    // The detector's paths are canonical (PathIdentity): a library game spelled with a trailing separator is the same game.
    [Fact]
    public void LibraryPaths_AreMatchedByIdentity()
    {
        UiLocalizationService.Apply("en-US");
        var scan = new GameLibraryScanResult([], [new DetectorScanStatus("Lutris", 1, null, [], ListedWithoutLaunchCommand: [PathIdentity.Canonicalize(A)])], []);

        Assert.Contains("Lutris: 1 game(s)", LibraryScanStatusText.Problems(scan, null, [Listed(A + Path.DirectorySeparatorChar)]), StringComparison.Ordinal);
        // A game whose install path Edit game re-pointed is still found by the folder it was detected in.
        var moved = Listed(B);
        moved.LibraryIdentityPath = A;
        Assert.Contains("Lutris: 1 game(s)", LibraryScanStatusText.Problems(scan, null, [moved]), StringComparison.Ordinal);
    }

    // A detector reports each path canonically (a folder reached through a symlink is its real folder) and once.
    [Fact]
    public async Task Diagnostics_CollectCanonicalPaths_EachOnce()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rhi-listed-canon-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var real = Directory.CreateDirectory(Path.Combine(root, "real", "Game")).FullName;
            Directory.CreateSymbolicLink(Path.Combine(root, "link"), Path.Combine(root, "real"));
            var viaLink = Path.Combine(root, "link", "Game");

            var (_, _, listed) = await DetectorDiagnostics.CollectScanAsync(() =>
            {
                DetectorDiagnostics.ListedWithoutLaunchCommand([viaLink, real], "test");
                return Task.FromResult(0);
            });

            Assert.Equal([PathIdentity.Canonicalize(real)], listed);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    /// <summary>A detector that lists two games without a launch command, as Lutris and Wine do (fresh games per scan).</summary>
    private sealed class CommandlessDetector(params string[] folders) : IGameDetector
    {
        public string Name => "Commandless";

        public IEnumerable<DetectedGame> Games() => folders.Select(folder => new DetectedGame
        {
            Name = Path.GetFileName(folder), Source = "Lutris", InstallPath = folder, Runner = "wine", RequiresExplicitPatchTarget = true
        });

        public Task<IReadOnlyList<DetectedGame>> DetectAsync(CancellationToken cancellationToken = default)
        {
            var games = Games().ToArray();
            DetectorDiagnostics.ListedWithoutLaunchCommand(games.Select(game => game.InstallPath).ToArray(), "test: listed without a launch command");
            return Task.FromResult<IReadOnlyList<DetectedGame>>(games);
        }
    }
}
