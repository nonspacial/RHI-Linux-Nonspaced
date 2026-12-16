using RHI.Core.Deployment;
using RHI.Core.Services;
using RHI.Platform.Linux.Network;

namespace RHI.Platform.Linux.Paths;

/// <summary>Where RHI keeps its data: the user folders (XDG, the default) or the Data folder beside the app (self-contained).</summary>
public enum RhiDataMode { UserFolders, SelfContained }

/// <summary>
/// #321 (upstream 2.9.6.6 <c>RhiPaths</c>): self-contained mode. With a <c>portable.mode</c> file beside the AppImage (or in
/// the .tar.gz folder, beside <c>RHI</c>), RHI keeps everything (settings, records, caches, downloaded mods, logs) in the
/// <c>Data</c> folder beside it, as <c>config</c>, <c>data</c>, <c>cache</c> and <c>state</c>; otherwise in the XDG user folders
/// (<c>~/.config/rhi-linux</c>, <c>~/.local/share/rhi-linux</c>, <c>~/.cache/rhi-linux</c>, <c>~/.local/state/rhi-linux</c>).
/// The choice is read once per process (<see cref="LinuxPaths.RhiConfig"/> and the other three ask here); a move between
/// the two restarts RHI. .deb/.rpm installs (in /opt, owned by root) always use the user folders.
/// </summary>
public static class RhiDataLocation
{
    /// <summary>The marker beside RHI that turns self-contained mode on (upstream's own name).</summary>
    public const string MarkerFileName = "portable.mode";

    /// <summary>The self-contained data folder beside RHI.</summary>
    public const string DataFolderName = "Data";
    public const string ConfigFolder = "config", DataFolder = "data", CacheFolder = "cache", StateFolder = "state";

    /// <summary>The four folder names, in the order <see cref="Folders"/> lists them.</summary>
    public static readonly string[] FolderNames = [ConfigFolder, DataFolder, CacheFolder, StateFolder];

    /// <summary>The places of the four folders in <see cref="FolderNames"/> and <see cref="FoldersOf"/>.</summary>
    public const int ConfigIndex = 0, DataIndex = 1, CacheIndex = 2, StateIndex = 3;

    private static readonly AsyncLocal<Resolved?> FlowOverride = new();
    private static readonly Lazy<Resolved> Process = new(() => Resolve(AppInstallation.Current));

    private sealed record Resolved(string? AppFolder, string? PortableRoot);

    /// <summary>The self-contained Data folder in use, or null in the user folders.</summary>
    public static string? PortableRoot => (FlowOverride.Value ?? Process.Value).PortableRoot;

    /// <summary>The folder the Data folder and portable.mode sit in (the AppImage's folder or the .tar.gz folder); null for packages.</summary>
    public static string? AppFolder => (FlowOverride.Value ?? Process.Value).AppFolder;

    public static RhiDataMode Mode => PortableRoot is null ? RhiDataMode.UserFolders : RhiDataMode.SelfContained;

    /// <summary>
    /// w15/settings-ui-rest round 5 (S12): the place portable.mode beside <paramref name="appFolder"/> says now, as a start resolves it.
    /// A start compares it with the place it resolved (<see cref="Mode"/>) under the first-run lock: a welcome that finished into
    /// another place meanwhile means a restart into that place.
    /// </summary>
    public static RhiDataMode ModeOnDisk(string? appFolder)
        => ResolveFolder(appFolder).PortableRoot is null ? RhiDataMode.UserFolders : RhiDataMode.SelfContained;

    /// <summary>Test seam: this async flow sees <paramref name="appFolder"/> as the app's folder (self-contained when its marker is there).</summary>
    public static IDisposable UseAppFolderInThisFlow(string? appFolder)
    {
        var previous = FlowOverride.Value;
        FlowOverride.Value = ResolveFolder(appFolder);
        return new Restore(previous);
    }

    private sealed class Restore(Resolved? previous) : IDisposable
    {
        public void Dispose() => FlowOverride.Value = previous;
    }

    private static Resolved Resolve(AppInstallation installation)
        => installation.Kind == AppInstallKind.Package ? new Resolved(null, null) : ResolveFolder(installation.AppFolder);

    private static Resolved ResolveFolder(string? appFolder)
    {
        if (appFolder is null) return new Resolved(null, null);
        try
        {
            return File.Exists(Path.Combine(appFolder, MarkerFileName))
                ? new Resolved(appFolder, Path.Combine(appFolder, DataFolderName))
                : new Resolved(appFolder, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            AppLog.Warn("data-location", $"Could not look for {MarkerFileName} in {appFolder}; using the user folders", ex);
            return new Resolved(appFolder, null);
        }
    }

    /// <summary>
    /// The one resolver of RHI's four folders (config, data, cache, state) in <paramref name="mode"/>: the XDG folders'
    /// rhi-linux, or the Data folder of <paramref name="appFolder"/>.
    /// </summary>
    public static IReadOnlyList<string> FoldersOf(RhiDataMode mode, string? appFolder)
    {
        if (mode == RhiDataMode.UserFolders)
            return [Path.Combine(LinuxPaths.ConfigHome, "rhi-linux"), Path.Combine(LinuxPaths.DataHome, "rhi-linux"),
                Path.Combine(LinuxPaths.CacheHome, "rhi-linux"), Path.Combine(LinuxPaths.StateHome, "rhi-linux")];
        var root = PortableRootFor(appFolder ?? throw new InvalidOperationException("This RHI has no folder of its own for a Data folder."));
        return FolderNames.Select(name => Path.Combine(root, name)).ToList();
    }

    /// <summary>One of RHI's folders now (index into <see cref="FolderNames"/>): what LinuxPaths.RhiConfig and the others return.</summary>
    internal static string Current(int index) => PortableRoot is { } root ? Path.Combine(root, FolderNames[index]) : FoldersOf(RhiDataMode.UserFolders, null)[index];

    public static string PortableRootFor(string appFolder) => Path.Combine(appFolder, DataFolderName);

    /// <summary>What portable.mode says to someone who opens it.</summary>
    public const string MarkerText = "RHI self-contained mode: RHI keeps all of its data in the Data folder beside it.\n"
        + "Switch in Settings › Tools & Maintenance › Data location to go back to the user folders.\n";

    /// <summary>
    /// #335 (upstream 2.9.6.6 RhiPaths.CommitFirstRunChoice): the first-run welcome's data location. Self-contained puts the marker
    /// beside RHI (AtomicFile, with an explanation inside, as the data move writes it); the user folders take an existing marker
    /// away. The folder is fsynced either way. RHI starts again when the choice differs from the folders this run uses (every
    /// folder is resolved once a run). Returns the four folders (config, data, cache, state) to write to.
    /// </summary>
    public static IReadOnlyList<string> CommitFirstRunChoice(RhiDataMode mode, string? appFolder)
    {
        if (mode == RhiDataMode.SelfContained)
        {
            ArgumentNullException.ThrowIfNull(appFolder);
            AtomicFile.WriteAllText(Path.Combine(appFolder, MarkerFileName), MarkerText);
            AtomicFile.FsyncDirectory(appFolder);
        }
        else if (appFolder is not null && File.Exists(Path.Combine(appFolder, MarkerFileName)))
        {
            File.Delete(Path.Combine(appFolder, MarkerFileName));
            AtomicFile.FsyncDirectory(appFolder);
        }
        return FoldersOf(mode, appFolder);
    }
}
