using System.Text.RegularExpressions;
using RHI.Core.Models;
using RHI.Core.Services;
using RHI.Platform.Linux.Paths;

namespace RHI.Platform.Linux.Detection;

public sealed partial class SteamGameDetector : IGameDetector
{
    public string Name => "Steam";

    public Task<IReadOnlyList<DetectedGame>> DetectAsync(CancellationToken cancellationToken = default)
        => Task.Run<IReadOnlyList<DetectedGame>>(() => Detect(cancellationToken), cancellationToken);

    private IReadOnlyList<DetectedGame> Detect(CancellationToken cancellationToken)
        => DetectIn(LinuxPaths.SteamRoots(), cancellationToken);

    /// <summary>
    /// Test seam: every library of the given Steam roots, each real library folder walked once however
    /// many roots or <c>libraryfolders.vdf</c> entries (symlinked or not) point at it.
    /// </summary>
    internal static IReadOnlyList<DetectedGame> DetectIn(IEnumerable<string> steamRoots, CancellationToken cancellationToken)
    {
        var games = new List<DetectedGame>();
        var seenLibraries = new HashSet<string>(StringComparer.Ordinal);
        var hostSteam = IsOnPath("steam");
        foreach (var steamRoot in LinuxPaths.DistinctExisting(steamRoots))
        {
            var libraries = FindLibraries(steamRoot).ToList();
            var classifier = SteamAppClassifier.Load(steamRoot, libraries);
            foreach (var library in libraries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!seenLibraries.Add(PathIdentity.Canonicalize(library))) continue;
                var steamapps = Path.Combine(library, "steamapps");
                if (!Directory.Exists(steamapps)) continue;
                string[] manifests;
                try { manifests = Directory.GetFiles(steamapps, "appmanifest_*.acf"); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // One unreadable library (EACCES/EIO on a mount) must not hide every other library.
                    DetectorDiagnostics.Warn($"Steam library skipped: {library}", ex);
                    continue;
                }
                foreach (var acf in manifests)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        var fields = DetectionHelpers.ParseFlatVdf(File.ReadAllText(acf));
                        if (!fields.TryGetValue("installdir", out var installDir)) continue;
                        var appId = ExtractAppIdFromAcfFilename(Path.GetFileName(acf));
                        fields.TryGetValue("name", out var manifestName);
                        if (manifestName is null && appId is null) continue;
                        var name = classifier.NameFor(appId, manifestName, installDir); // #346: appid_<id> placeholders
                        if (!SteamAppClassifier.IsFullyInstalled(fields.GetValueOrDefault("StateFlags")))
                            continue;
                        if (classifier.IsNotAGame(appId, name, installDir))
                            continue;
                        var gameRoot = Path.Combine(steamapps, "common", installDir);
                        // An empty installdir names steamapps/common itself.
                        if (!GameRootGuard.IsAcceptable(gameRoot)) continue;
                        var prefix = appId is int id ? Path.Combine(steamapps, "compatdata", id.ToString(), "pfx") : null;
                        if (prefix is not null && !Directory.Exists(prefix)) prefix = null;
                        // What Steam will actually run: the per-app compatibility tool, else the native build when
                        // the app ships one, else the global default tool. Unknown falls back to the prefix test.
                        var platform = classifier.Platform(appId);
                        if (platform == SteamAppClassifier.LaunchPlatform.Native) prefix = null;
                        var lookForNative = platform != SteamAppClassifier.LaunchPlatform.Windows && prefix is null;
                        // Bounded scan-time list; the full index is built for the selected game only (Refs #48).
                        var index = DetectionHelpers.ScanIndex(gameRoot, cancellationToken, nativeTargets: lookForNative);
                        var nativeExecutable = lookForNative
                            ? DetectionHelpers.FindLikelyNativeExecutable(gameRoot, index, cancellationToken)
                            : null;
                        var windowsExecutable = DetectionHelpers.FindLikelyExecutable(gameRoot, index, cancellationToken);

                        string? executable;
                        string runner;
                        if (nativeExecutable is not null)
                        {
                            executable = nativeExecutable;
                            runner = "Native Linux";
                        }
                        else
                        {
                            executable = windowsExecutable;
                            runner = prefix is not null
                                ? "Proton"
                                : windowsExecutable is not null
                                    ? "Windows/Proton (prefix not created)"
                                    : "Native/Unknown";
                        }

                        var game = new DetectedGame
                        {
                            Name = name,
                            InstallPath = gameRoot,
                            Source = "Steam",
                            SteamAppId = appId,
                            PrefixPath = prefix,
                            ExecutablePath = executable,
                            LaunchExecutablePath = executable,
                            Runner = runner,
                            CompatibilityTool = nativeExecutable is null ? classifier.CompatTool(appId) : null,
                            Vac = classifier.GameVac(appId), // #353, #386: Yes, No, Unknown (cache there, no answer) or NotRead (no cache)
                            LaunchCommand = appId is int launchId ? LaunchCommandFor(launchId, steamRoot, hostSteam) : null
                        };
                        games.Add(game);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        // One unreadable manifest or game folder skips that app, not the whole Steam scan.
                        DetectorDiagnostics.Warn($"Steam manifest {acf} skipped", ex);
                    }
                }
            }
            // #176: the games Steam's users added as non-Steam shortcuts.
            games.AddRange(ShortcutGames(steamRoot, libraries, classifier, hostSteam, cancellationToken));
        }
        return games;
    }

    /// <summary>
    /// How to ask the Steam client that owns <paramref name="steamRoot"/> to start an app: Flatpak Steam
    /// through <c>flatpak run</c> (there is no host <c>steam</c> binary), host Steam through its binary,
    /// else the <c>steam://</c> URL handler. The root is judged by its spelling and by its real path, so a
    /// host symlink into <c>~/.var/app/com.valvesoftware.Steam</c> still reaches the Flatpak client.
    /// </summary>
    internal static string LaunchCommandFor(int appId, string steamRoot, bool hostSteamOnPath)
    {
        static bool IsFlatpak(string root)
            => (root.Replace('\\', '/').TrimEnd('/') + "/").Contains("/.var/app/com.valvesoftware.Steam/", StringComparison.Ordinal);
        if (IsFlatpak(steamRoot) || IsFlatpak(PathIdentity.Canonicalize(steamRoot)))
            return $"flatpak run com.valvesoftware.Steam -applaunch {appId}";
        return hostSteamOnPath ? $"steam -applaunch {appId}" : $"xdg-open steam://rungameid/{appId}";
    }

    private static bool IsOnPath(string program)
        => (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(dir => File.Exists(Path.Combine(dir, program)));

    public static int? ExtractAppIdFromAcfFilename(string filename)
    {
        var stem = Path.GetFileNameWithoutExtension(filename);
        return stem.StartsWith("appmanifest_", StringComparison.OrdinalIgnoreCase) &&
               int.TryParse(stem["appmanifest_".Length..], out var id) ? id : null;
    }

    private static IEnumerable<string> FindLibraries(string steamRoot)
    {
        var roots = new List<string> { steamRoot };
        var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
        {
            string text;
            try { text = File.ReadAllText(vdf); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                DetectorDiagnostics.Warn($"Steam library list unreadable: {vdf}", ex);
                return roots;
            }
            foreach (Match match in LibraryPathRegex().Matches(text))
                roots.Add(match.Groups[1].Value.Replace("\\\\", "\\"));
        }
        // The vdf names the root's own library too, often by another spelling of the same folder.
        return LinuxPaths.DistinctExisting(roots);
    }

    [GeneratedRegex("\\\"path\\\"\\s+\\\"([^\\\"]+)\\\"", RegexOptions.IgnoreCase)]
    private static partial Regex LibraryPathRegex();
}
