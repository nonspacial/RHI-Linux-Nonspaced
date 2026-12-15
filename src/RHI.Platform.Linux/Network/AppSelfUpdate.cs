using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using RHI.Core.Deployment;
using RHI.Core.Services;
using RHI.Platform.Linux.Paths;

namespace RHI.Platform.Linux.Network;

/// <summary>How this RHI was installed, which decides whether it can replace itself (#323).</summary>
public enum AppInstallKind
{
    /// <summary>The AppImage (<c>$APPIMAGE</c>): the file is replaced in place, so its path and shortcuts stay.</summary>
    AppImage,

    /// <summary>The <c>.tar.gz</c> folder (marked <c>rhi-install-kind</c> = <c>tarball</c>): the folder is swapped for the new one.</summary>
    Tarball,

    /// <summary>The <c>.deb</c> / <c>.rpm</c> (<c>/opt/rhi-linux</c>): never replaced by RHI; the package manager updates it.</summary>
    Package,

    /// <summary>A build from source (<c>run.sh</c>, <c>install-user.sh</c>): told about updates, never replaced.</summary>
    Unknown
}

/// <summary>
/// #323: this RHI's installation: its kind, the file or folder an update replaces (<see cref="Target"/>), and the folder RHI's
/// portable <c>Data</c> folder sits in (#321, <see cref="AppFolder"/>; null for packages, whose folder belongs to root).
/// </summary>
public sealed record AppInstallation(AppInstallKind Kind, string? Target, string? AppFolder, string? Executable)
{
    /// <summary>The marker file the release packaging writes beside the <c>RHI</c> executable.</summary>
    public const string MarkerFile = "rhi-install-kind";

    public bool CanSelfUpdate => Kind is AppInstallKind.AppImage or AppInstallKind.Tarball && Target is not null;

    /// <summary>The running RHI's installation (the process's environment and path).</summary>
    public static AppInstallation Current => Detect(Environment.GetEnvironmentVariable, Environment.ProcessPath);

    /// <summary>Works the installation out from <paramref name="environment"/> and the executable's path (a test seam).</summary>
    public static AppInstallation Detect(Func<string, string?> environment, string? processPath)
    {
        var appImage = environment("APPIMAGE");
        if (appImage is { Length: > 0 } && Path.IsPathRooted(appImage) && File.Exists(appImage))
            return new AppInstallation(AppInstallKind.AppImage, appImage, Path.GetDirectoryName(appImage), appImage);
        var folder = processPath is { Length: > 0 } ? Path.GetDirectoryName(Path.GetFullPath(processPath)) : null;
        if (folder is null) return new AppInstallation(AppInstallKind.Unknown, null, null, processPath);
        var marker = Path.Combine(folder, MarkerFile);
        var kind = File.Exists(marker) ? ReadMarker(marker) : null;
        if (kind == "tarball") return new AppInstallation(AppInstallKind.Tarball, folder, folder, processPath);
        if (kind == "package" || folder.StartsWith("/opt/", StringComparison.Ordinal) || folder.StartsWith("/usr/", StringComparison.Ordinal))
            return new AppInstallation(AppInstallKind.Package, null, null, processPath);
        return new AppInstallation(AppInstallKind.Unknown, null, folder, processPath);
    }

    private static string? ReadMarker(string path)
    {
        try { return File.ReadAllText(path).Trim().ToLowerInvariant(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The release file an update of this installation downloads (<c>RHI-Linux-v2.9.6.10-x86_64.AppImage</c> / <c>.tar.gz</c>).</summary>
    public string? AssetName(string version) => Kind switch
    {
        AppInstallKind.AppImage => $"RHI-Linux-v{version}-x86_64.AppImage",
        AppInstallKind.Tarball => $"RHI-Linux-v{version}-x86_64.tar.gz",
        _ => null
    };
}

/// <summary>Why an RHI update was not installed (the UI words it; upstream 2.9.6.10 <c>InstallerProblem</c> and more).</summary>
public enum AppUpdateProblem
{
    None,
    /// <summary>Installed from a .deb/.rpm (or a source build): the package manager or the owner updates it.</summary>
    NotSelfUpdatable,
    /// <summary>The release has no file for this kind of installation.</summary>
    NoFile,
    /// <summary>GitHub publishes no checksum for the file (no digest, no SHA256SUMS line): nothing is installed.</summary>
    NoChecksum,
    /// <summary>The download does not match GitHub's checksum (or GitHub's digest and SHA256SUMS disagree): deleted.</summary>
    ChecksumMismatch,
    /// <summary>The download failed or was cut short.</summary>
    DownloadFailed,
    /// <summary>The new files could not be put in place (a folder RHI cannot write, a damaged archive); nothing changed.</summary>
    InstallFailed,
    /// <summary>The release is not newer than this build: an update never downgrades (only Back to stable may).</summary>
    NotNewer,
    /// <summary>S26: an earlier update has not finished moving its Data folder into this installation yet.</summary>
    EarlierUpdateUnfinished
}

/// <summary>The outcome of an update: the problem (None when installed) and, once installed, what to start to reopen RHI.</summary>
public sealed record AppUpdateResult(AppUpdateProblem Problem, string? Relaunch = null, string? Detail = null, string? Warning = null)
{
    public bool Installed => Problem == AppUpdateProblem.None;
}

/// <summary>
/// #323 (upstream 2.9.6.3 quiet update, 2.9.6.10 checksum check, 2.9.5/2.9.6.3 betas and Back to stable): RHI Linux updates
/// itself from this project's GitHub releases. The AppImage file is replaced in place (one rename beside it, so its path and
/// shortcuts stay); the .tar.gz folder is extracted beside the folder and swapped in with two renames, its portable Data
/// folder carried over (#321). Every download is checked against the SHA-256 GitHub publishes for the file (the release
/// file's <c>digest</c>; the release's SHA256SUMS must agree when it lists the file) before anything is put in place; no
/// checksum = no install. A release that is not newer than this build is refused unless the user asked for it (Back to
/// stable). .deb/.rpm installs are never replaced. Progress is reported through <see cref="DownloadProgress"/>.
/// </summary>
public sealed class AppSelfUpdater
{
    /// <summary>The release file listing every file's SHA-256 (packaging/build-packages.sh, the release workflow).</summary>
    public const string ChecksumListName = "SHA256SUMS";

    private readonly HttpClient _http;
    private readonly AppInstallation _installation;
    private readonly string _currentVersion;

    public AppSelfUpdater(HttpClient http, AppInstallation installation, string currentVersion)
    {
        _http = http;
        _installation = installation;
        _currentVersion = currentVersion;
    }

    public AppInstallation Installation => _installation;

    /// <summary>
    /// Downloads <paramref name="release"/>'s file for this installation, checks it against GitHub's SHA-256 and puts it in
    /// place. <paramref name="allowOlder"/> is only for Back to stable (the user asked to leave a beta).
    /// </summary>
    public async Task<AppUpdateResult> InstallAsync(AppRelease release, bool allowOlder, CancellationToken cancellationToken = default)
    {
        if (!_installation.CanSelfUpdate) return new AppUpdateResult(AppUpdateProblem.NotSelfUpdatable);
        // S26: a second swap would leave the first one's old folder, the only copy of its Data, without its marker.
        if (_installation.Kind == AppInstallKind.Tarball && File.Exists(Path.Combine(_installation.Target!, SwappedMarker)))
            return new AppUpdateResult(AppUpdateProblem.EarlierUpdateUnfinished);
        var order = AppVersion.Comparer.Compare(AppVersion.TryParse(release.Version), AppVersion.TryParse(_currentVersion));
        if (order == 0 || (order < 0 && !allowOlder))
        {
            AppLog.Warn("app-update", $"Refused {release.Version}: not newer than the running {_currentVersion}");
            return new AppUpdateResult(AppUpdateProblem.NotNewer);
        }
        var name = _installation.AssetName(release.Version);
        var file = release.Files.FirstOrDefault(asset => asset.Name == name);
        if (file is null) return new AppUpdateResult(AppUpdateProblem.NoFile, Detail: name);

        string? expected;
        try { expected = await ExpectedSha256Async(release, file, cancellationToken).ConfigureAwait(false); }
        catch (ChecksumConflictException ex)
        {
            AppLog.Warn("app-update", ex.Message);
            return new AppUpdateResult(AppUpdateProblem.ChecksumMismatch);
        }
        if (expected is null)
        {
            AppLog.Warn("app-update", $"No SHA-256 for {file.Name} on GitHub; not downloaded");
            return new AppUpdateResult(AppUpdateProblem.NoChecksum);
        }

        // U2: one update or recovery of this installation at a time, across RHI processes.
        using var gate = TryLock(_installation);
        if (gate is null) return new AppUpdateResult(AppUpdateProblem.InstallFailed, Detail: "another RHI is updating this installation now");

        var stage = Path.Combine(StageParent(_installation), StagePrefix(_installation) + Guid.NewGuid().ToString("N"));
        var keepStage = false;
        try
        {
            var downloaded = Path.Combine(stage, file.Name);
            try
            {
                Directory.CreateDirectory(stage);
                using var download = await TrustedDownload.DownloadToTempAsync(_http, file.Url, downloaded,
                    TrustedDownloadPolicy.GitHubReleases, cancellationToken: cancellationToken).ConfigureAwait(false);
                if (!FileHash.HexEquals(download.Sha256, expected))
                {
                    AppLog.Warn("app-update", $"SHA-256 mismatch for {file.Name}: GitHub says {expected}, the download is {download.Sha256}; deleted");
                    return new AppUpdateResult(AppUpdateProblem.ChecksumMismatch);
                }
                download.MoveTo(downloaded);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UntrustedDownloadException or InvalidDataException)
            {
                AppLog.Warn("app-update", $"Downloading {file.Name} failed", ex);
                return new AppUpdateResult(AppUpdateProblem.DownloadFailed, Detail: ex.Message);
            }

            // U3: from here a failure is the placing, not the download.
            try
            {
                if (_installation.Kind == AppInstallKind.AppImage)
                    return new AppUpdateResult(AppUpdateProblem.None, PlaceAppImage(downloaded));
                var placed = await PlaceTarballAsync(downloaded, release.Version, stage, cancellationToken).ConfigureAwait(false);
                keepStage = placed.Warning is not null; // the old folder (with the Data folder) is still in the stage
                return placed;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InstallRefusedException or InvalidDataException)
            {
                AppLog.Warn("app-update", $"Putting RHI {release.Version} in place failed; nothing changed", ex);
                return new AppUpdateResult(AppUpdateProblem.InstallFailed, Detail: ex.Message);
            }
        }
        finally
        {
            if (!keepStage && !_crashedForTesting) FolderOps.TryDeleteTree(stage, "app-update");
            _crashedForTesting = false;
        }
    }

    /// <summary>Beside the file or folder that is replaced: the same file system, so putting it in place is a rename.</summary>
    private static string StageParent(AppInstallation installation) => installation.Kind == AppInstallKind.AppImage
        ? Path.GetDirectoryName(installation.Target!)!
        : Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(installation.Target!))!;

    /// <summary>
    /// The stages of this installation only (<c>.rhi-update-&lt;key&gt;-…</c>): two installations in one folder never clean each
    /// other's.
    /// </summary>
    private static string StagePrefix(AppInstallation installation) => $".rhi-update-{InstallKey(installation)}-";

    internal static string InstallKey(AppInstallation installation)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            Path.GetFullPath(Path.TrimEndingDirectorySeparator(installation.Target!)))), 0, 6).ToLowerInvariant();

    /// <summary>
    /// U2: the per-installation lock (an exclusive lock on <c>.rhi-update-&lt;key&gt;.lock</c> beside it, released when the process
    /// ends): an update and the start-up recovery of one installation never run at once. Null when another holds it.
    /// </summary>
    internal static IDisposable? TryLock(AppInstallation installation)
    {
        var path = Path.Combine(StageParent(installation), $".rhi-update-{InstallKey(installation)}.lock");
        try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// The SHA-256 GitHub publishes for <paramref name="file"/>: its <c>digest</c>, which the release's SHA256SUMS must agree with
    /// when it lists the file; SHA256SUMS alone when there is no digest; null when neither has it.
    /// </summary>
    internal async Task<string?> ExpectedSha256Async(AppRelease release, AppReleaseAsset file, CancellationToken cancellationToken)
    {
        string? listed = null;
        if (release.Files.FirstOrDefault(asset => asset.Name == ChecksumListName) is { } sums)
        {
            try
            {
                var text = await TrustedDownload.GetStringAsync(_http, sums.Url, TrustedDownloadPolicy.GitHubReleases, cancellationToken: cancellationToken).ConfigureAwait(false);
                listed = FromChecksumList(text, file.Name);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or UntrustedDownloadException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                AppLog.Warn("app-update", $"Could not read {ChecksumListName} of {release.Version}", ex);
            }
        }
        if (file.Sha256 is { } digest && listed is not null && !FileHash.HexEquals(digest, listed))
            throw new ChecksumConflictException($"GitHub's SHA-256 of {file.Name} ({digest}) and {ChecksumListName}'s ({listed}) disagree; not installed");
        return (file.Sha256 ?? listed)?.ToLowerInvariant();
    }

    /// <summary>The SHA-256 a <c>sha256sum</c> list gives <paramref name="name"/> (<c>&lt;hex&gt;  name</c> or <c>&lt;hex&gt; *name</c>).</summary>
    public static string? FromChecksumList(string text, string name)
    {
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length < 66 || line[64] != ' ') continue;
            var hex = line[..64];
            var listedName = line[65..].TrimStart('*', ' ');
            if (listedName == name && hex.All(Uri.IsHexDigit)) return hex.ToLowerInvariant();
        }
        return null;
    }

    private sealed class ChecksumConflictException(string message) : Exception(message);

    /// <summary>A new build that cannot be put in place (the archive is not RHI's, or holds a path outside its folder).</summary>
    public sealed class InstallRefusedException(string message) : Exception(message);

    /// <summary>Tests: runs at each step of a .tar.gz swap ("extracted", "exchanged", "data-carried"); throwing there is a crash.</summary>
    internal static Action<string>? StepForTesting { get; set; }

    // A crash simulated by a test leaves the stage as a real one would (no clean-up runs in a process that died).
    private static bool _crashedForTesting;

    private static void Step(string name)
    {
        try { StepForTesting?.Invoke(name); }
        catch
        {
            _crashedForTesting = true;
            throw;
        }
    }

    // The AppImage: the checked file is made executable and renamed over the running one (the running RHI keeps its open
    // copy until it exits). Its path, and so its shortcuts, stay.
    private string PlaceAppImage(string staged)
    {
        var target = _installation.Target!;
        File.SetUnixFileMode(staged, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        File.Move(staged, target, overwrite: true);
        return target;
    }

    /// <summary>
    /// Written into the new folder before the swap, holding the stage's own name; removed once its Data folder is in. Recovery
    /// acts only on the stage it names (rule 5: tied to the exact stage id).
    /// </summary>
    internal const string SwappedMarker = ".rhi-update-swapped";

    // The .tar.gz (U1): extracted into the stage as "swap", checked, marked with the stage's name, then exchanged with the
    // installation's folder in one atomic step (renameat2 RENAME_EXCHANGE): a crash sees either the old folder or the new
    // one, both launchable. After the exchange "swap" holds the old folder; its Data folder and portable.mode move across
    // (portable.mode last). RHI's log is held in memory from before the exchange until then, so nothing creates
    // Data/state/logs at the new path first. The stage, holding the old folder and so the original Data, is deleted only
    // once the carry is confirmed. A crash after the exchange is finished by the next start (FinishInterruptedUpdate).
    private async Task<AppUpdateResult> PlaceTarballAsync(string archive, string version, string stage, CancellationToken cancellationToken)
    {
        var extracted = Path.Combine(stage, "extracted");
        await ExtractAsync(archive, extracted, cancellationToken).ConfigureAwait(false);
        var top = Path.Combine(extracted, $"RHI-Linux-v{version}");
        if (!File.Exists(Path.Combine(top, "RHI")) || !File.Exists(Path.Combine(top, "libcoreclr.so")))
            throw new InstallRefusedException($"The archive does not hold RHI-Linux-v{version}/RHI");
        File.WriteAllText(Path.Combine(top, AppInstallation.MarkerFile), "tarball\n");
        var swap = Path.Combine(stage, "swap");
        Directory.Move(top, swap);
        File.WriteAllText(Path.Combine(swap, SwappedMarker), Path.GetFileName(stage));
        Step("extracted");

        var folder = Path.TrimEndingDirectorySeparator(_installation.Target!);
        string? notCarried;
        using (AppLog.Current?.HoldWrites())
        {
            FolderOps.Exchange(swap, folder); // refused (nothing changed) on a file system that cannot
            Step("exchanged");
            notCarried = Carry(swap, folder, Path.GetFileName(stage));
        }
        if (notCarried is not null)
        {
            // U3: the new build is in place; the Data folder waits in the stage and the next start moves it.
            AppLog.Warn("app-update", $"RHI {version} is in place, but its Data folder could not be moved into it yet: {notCarried}");
            return new AppUpdateResult(AppUpdateProblem.None, Path.Combine(folder, "RHI"), Warning: notCarried);
        }
        return new AppUpdateResult(AppUpdateProblem.None, Path.Combine(folder, "RHI"));
    }

    /// <summary>
    /// The portable data folder and its marker (#321) come from the old folder (<paramref name="from"/>) to the installation
    /// (portable.mode last). One already at the destination is a collision: it is set aside (kept) as
    /// <c>Data.from-update-&lt;stage&gt;</c> and the original goes in. The swap marker goes only when both are confirmed in place.
    /// Returns null when carried, else why not (the stage is then kept).
    /// </summary>
    private static string? Carry(string from, string to, string stageName)
    {
        try
        {
            foreach (var name in new[] { RhiDataLocation.DataFolderName, RhiDataLocation.MarkerFileName })
            {
                var source = Path.Combine(from, name);
                var target = Path.Combine(to, name);
                var sourceIsFolder = Directory.Exists(source);
                if (!sourceIsFolder && !File.Exists(source)) continue; // nothing to carry (or carried already)
                if (Directory.Exists(target) || File.Exists(target) || new FileInfo(target).LinkTarget is not null)
                {
                    var aside = $"{target}.from-update-{stageName}";
                    if (Directory.Exists(target)) Directory.Move(target, aside);
                    else File.Move(target, aside);
                }
                if (sourceIsFolder) Directory.Move(source, target);
                else File.Move(source, target);
                AtomicFile.FsyncDirectory(to);
                if (name == RhiDataLocation.DataFolderName) Step("data-carried");
            }
            if (Directory.Exists(Path.Combine(from, RhiDataLocation.DataFolderName)) || File.Exists(Path.Combine(from, RhiDataLocation.MarkerFileName)))
                return "the old folder still holds its data";
            File.Delete(Path.Combine(to, SwappedMarker));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// First thing at every start (RHI's Main), under the installation's lock (skipped while another RHI holds it): a swap a
    /// crash cut short is finished, from the exact stage the swap marker names (the Data folder and portable.mode come
    /// across from the old folder there), and this installation's own abandoned stages are deleted, except one that still
    /// holds data that could not be carried. Never throws.
    /// </summary>
    public static void FinishInterruptedUpdate(AppInstallation installation)
    {
        if (!installation.CanSelfUpdate) return;
        try
        {
            using var gate = TryLock(installation);
            if (gate is null) return; // an update of this installation is running in another RHI
            var parent = StageParent(installation);
            var folder = Path.TrimEndingDirectorySeparator(installation.Target!);
            var markerPath = Path.Combine(folder, SwappedMarker);
            var swappedFrom = installation.Kind == AppInstallKind.Tarball && File.Exists(markerPath) ? File.ReadAllText(markerPath).Trim() : null;
            foreach (var stage in Directory.EnumerateDirectories(parent, StagePrefix(installation) + "*"))
            {
                var name = Path.GetFileName(stage);
                if (name == swappedFrom)
                {
                    if (Carry(Path.Combine(stage, "swap"), folder, name) is { } why)
                    {
                        AppLog.Warn("app-update", $"An RHI update's data is still in {stage} ({why}); kept, tried again at the next start");
                        continue;
                    }
                    AppLog.Warn("app-update", "Finished an RHI update a crash had cut short");
                }
                // S26: a stage whose old folder still holds the Data folder or portable.mode is never deleted.
                var swapped = Path.Combine(stage, "swap");
                if (Directory.Exists(Path.Combine(swapped, RhiDataLocation.DataFolderName)) || File.Exists(Path.Combine(swapped, RhiDataLocation.MarkerFileName)))
                {
                    AppLog.Warn("app-update", $"Kept {stage}: it still holds RHI's data");
                    continue;
                }
                FolderOps.TryDeleteTree(stage, "app-update");
            }
            if (swappedFrom is not null && !Directory.Exists(Path.Combine(parent, swappedFrom))) File.Delete(markerPath); // its stage is gone
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            AppLog.Warn("app-update", "Could not finish tidying up after an RHI update", ex);
        }
    }

    // Only folders and plain files, each inside the folder (no links, no absolute or ".." paths); modes kept (RHI is executable).
    private static async Task ExtractAsync(string archive, string destination, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(destination);
        var root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
        await using var file = File.OpenRead(archive);
        await using var gzip = new GZipStream(file, CompressionMode.Decompress);
        await using var reader = new TarReader(gzip);
        while (await reader.GetNextEntryAsync(copyData: false, cancellationToken).ConfigureAwait(false) is { } entry)
        {
            var path = Path.GetFullPath(Path.Combine(destination, entry.Name));
            if (!path.StartsWith(root, StringComparison.Ordinal) && path + Path.DirectorySeparatorChar != root)
                throw new InstallRefusedException($"The archive holds a path outside its folder: {entry.Name}");
            switch (entry.EntryType)
            {
                case TarEntryType.Directory:
                    Directory.CreateDirectory(path);
                    break;
                case TarEntryType.RegularFile or TarEntryType.V7RegularFile:
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    await entry.ExtractToFileAsync(path, overwrite: false, cancellationToken).ConfigureAwait(false);
                    File.SetUnixFileMode(path, entry.Mode & (UnixFileMode)0b111_101_101 | UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    break;
                case TarEntryType.GlobalExtendedAttributes or TarEntryType.ExtendedAttributes:
                    break;
                default:
                    throw new InstallRefusedException($"The archive holds a {entry.EntryType} entry ({entry.Name}); RHI's archives hold only files and folders");
            }
        }
    }

    /// <summary>
    /// Reopens RHI from <paramref name="executable"/> once this process (<paramref name="processId"/>) has exited: a small
    /// <c>sh</c> waits for it, so the new RHI is not handed over to this one as a second instance.
    /// </summary>
    public static bool Relaunch(string executable, int processId, Func<ProcessStartInfo, Process?>? start = null)
    {
        var info = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("pid=$1; shift; while kill -0 \"$pid\" 2>/dev/null; do sleep 0.2; done; exec \"$@\"");
        info.ArgumentList.Add("rhi-relaunch");
        info.ArgumentList.Add(processId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        info.ArgumentList.Add(executable);
        try
        {
            using var process = (start ?? Process.Start)(info);
            return process is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AppLog.Warn("app-update", "Could not reopen RHI after the update", ex);
            return false;
        }
    }
}
