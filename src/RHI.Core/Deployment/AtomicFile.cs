using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using RHI.Core.Services;

namespace RHI.Core.Deployment;

/// <summary>
/// Durable, verified file writes for the deployment layer. Every write goes to a uniquely named
/// temporary file in the target's directory (<c>&lt;target&gt;.rhi-tmp-&lt;id&gt;</c>), is flushed to disk
/// (fsync), re-read and compared in full against what was meant to be written (never length only),
/// renamed over the target in one step and followed by an fsync of the directory so the rename
/// itself survives a power loss. A failure removes the temporary file and leaves the target as it was.
/// <para>
/// What the re-read verifies: it runs straight after the fsync, so it is normally served from the
/// page cache. It catches software faults (short or misdirected writes, a FUSE or network file
/// system returning other bytes, a concurrent writer), not media corruption that only shows once
/// the cached pages are evicted. The cost is one extra SHA-256 pass per write.
/// </para>
/// </summary>
public static class AtomicFile
{
    /// <summary>Marker of a toolkit temporary file; a crash can leave one behind for the start-up sweep.</summary>
    public const string TempMarker = ".rhi-tmp-";

    // Fixed message fragments (localisation keys: PT-BR presentation pairs match them); the path follows each.
    public const string ReadOnlyRefusalPrefix = "Read-only file not replaced (RHI never overwrites a file you locked; make it writable to let RHI change it): ";
    public const string LinkRefusalPrefix = "Symbolic link not followed (RHI does not write through this link): ";
    /// <summary>S13 (#341): a write would create its temp file (and a removal its copy) in a folder that takes no new file.</summary>
    public const string FolderNotWritablePrefix = "RHI can't create files in this folder, so it can't change the file there: ";
    public const string VerifyFailurePrefix = "Written content did not verify; the original file was kept: ";
    public const string TempLeftoverFragment = " A temporary file could not be removed: ";
    public const string NoFolderPrefix = "Cannot resolve the folder of this path: ";
    public const string SizeLimitPrefix = "Content is over the size limit (";
    public const string SizeLimitMiddle = " bytes): ";
    public const string CopyVerifyFailurePrefix = "Copy verification failed (the written file does not match what was read): ";
    public const string ShaMismatchPrefix = "SHA-256 mismatch (expected ";
    public const string ShaMismatchMiddle = ", actual ";
    public const string SameFilePrefix = "Source and target are the same file: ";
    public const string MoveTargetExistsPrefix = "Move refused, the target already exists: ";
    public const string MoveFailedPrefix = "Could not move the file (errno ";

    private const int BufferSize = FileHash.BufferSize;

    public static string TempPathFor(string target, string? id = null)
        => target + TempMarker + (string.IsNullOrEmpty(id) ? Guid.NewGuid().ToString("N") : id);

    /// <summary>
    /// Every primitive here that places, replaces, renames or deletes a file passes its game-side paths through this
    /// first: an Xbox package file RHI must never change is refused before anything is written (Refs #90,
    /// <see cref="PackageFileProtection"/>). Store files (<see cref="WriteStoreFile"/>, <see cref="WriteNew"/>) are RHI's own.
    /// </summary>
    private static string Checked(string path)
    {
        var target = PackageFileProtection.Checked(path); // w3/scan hook (Refs #90)
        RemovalDryRun.ThrowIfActive("a file write"); // S10: nothing changes under a dry run
        return target;
    }

    // ---- whole-content writes -------------------------------------------------------------------

    public static void WriteAllBytes(string path, ReadOnlySpan<byte> bytes) => WriteVerified(Checked(path), bytes, null, null);

    /// <summary>
    /// <see cref="WriteAllBytes"/> off the calling thread: the same single write path (<see cref="WriteVerified"/>:
    /// unique temp, fsync, full verify, rename, directory fsync, a temp that cannot be removed reported), so the
    /// async variant has no second implementation. Cancellation is honoured before the write starts.
    /// </summary>
    public static Task WriteAllBytesAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Checked(path);
        return Task.Run(() => { WriteVerified(path, bytes.Span, null, null); }, cancellationToken);
    }

    /// <summary>Same encoding semantics as <see cref="File.WriteAllText(string, string?)"/> (UTF-8, no BOM).</summary>
    public static void WriteAllText(string path, string text) => WriteAllBytes(path, Encoding.UTF8.GetBytes(text));

    /// <summary>Same semantics as <see cref="File.WriteAllText(string, string?, Encoding)"/>: the encoding's preamble is written.</summary>
    public static void WriteAllText(string path, string text, Encoding encoding) => WriteAllBytes(path, Encode(text, encoding));

    public static Task WriteAllTextAsync(string path, string text, CancellationToken cancellationToken = default)
        => WriteAllBytesAsync(path, Encoding.UTF8.GetBytes(text), cancellationToken);

    private static byte[] Encode(string text, Encoding encoding)
    {
        var preamble = encoding.GetPreamble();
        var body = encoding.GetBytes(text);
        if (preamble.Length == 0) return body;
        var all = new byte[preamble.Length + body.Length];
        preamble.CopyTo(all, 0);
        body.CopyTo(all, preamble.Length);
        return all;
    }

    // ---- store files -----------------------------------------------------------------------------

    /// <summary>
    /// Replaces a store file (settings, library, preferences, caches) durably and verified. A symlinked
    /// store file (dotfiles kept in a repository, a config folder shared across machines) stays a link:
    /// the file the chain ends at is replaced. That file keeps its Unix mode unless <paramref name="mode"/>
    /// asks for another (e.g. 0600). The folder is created when missing.
    /// </summary>
    public static void WriteStoreFile(string path, ReadOnlySpan<byte> bytes, UnixFileMode? mode = null)
        => WriteStoreFile(path, bytes, mode, renamed: null);

    /// <param name="renamed">
    /// Runs right after the new file was renamed into place, before the folder's fsync (#204: a store that must tell a
    /// write that landed from one that never got there counts here; nothing before the rename changes the file, and
    /// nothing after it throws — a failed folder fsync is reported by its return value, see <see cref="FsyncDirectory"/>).
    /// </param>
    public static void WriteStoreFile(string path, ReadOnlySpan<byte> bytes, UnixFileMode? mode, Action? renamed)
    {
        RemovalDryRun.ThrowIfActive("a store write");
        var target = FinalLinkTarget(Path.GetFullPath(path));
        mode ??= ExistingMode(target);
        var directory = Path.GetDirectoryName(target) ?? throw new IOException(NoFolderPrefix + target);
        CreateDirectoryDurable(directory);
        WriteVerified(target, bytes, mode, null, renamed);
    }

    /// <summary>
    /// Writes <paramref name="bytes"/> to a new file that must not exist yet (a quarantine copy), fsyncs and
    /// verifies it and fsyncs its folder. The file is created with <paramref name="mode"/> when given (a copy of a
    /// 0600 store stays private) and gets exactly those bits. Any failure after the file was created (write, flush,
    /// verify) removes it, so no partial copy is left; an existing file at <paramref name="path"/> is never touched.
    /// </summary>
    public static void WriteNew(string path, ReadOnlySpan<byte> bytes, UnixFileMode? mode = null)
        => WriteNew(path, bytes, mode, null);

    /// <summary>
    /// w15/settings-ui-rest round 2 (S1 / C6): publishes a complete file at <paramref name="path"/> only while nothing is there, in one
    /// step: the bytes go to a temp file beside it (fsynced and verified), which is then hard-linked in (link(2) refuses a name that
    /// exists), and the folder is fsynced. Nobody ever reads a half-written file and an existing one is never replaced. Round 4: where
    /// the file system has no hard links (FAT, exFAT: a Data folder on a USB stick; FUSE) the temp file is renamed in without
    /// replacing (renameat2 RENAME_NOREPLACE), and where that isn't there either, renamed in after a look for the name: callers hold
    /// the first-run lock (<c>FirstRunLock</c>), so no other first-run writer comes between. True when this call published it;
    /// false when a file was already there (left byte for byte as it was).
    /// </summary>
    public static bool PublishNew(string path, ReadOnlySpan<byte> bytes, UnixFileMode? mode = null)
    {
        RemovalDryRun.ThrowIfActive("a file write");
        var target = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(target) ?? throw new IOException(NoFolderPrefix + target);
        CreateDirectoryDurable(directory);
        if (File.Exists(target) || Directory.Exists(target)) return false;
        var temp = TempPathFor(target);
        WriteNew(temp, bytes, mode);
        try
        {
            var simulated = Simulated.Value;
            var linked = simulated?.NoHardLinks == true ? null : Link(temp, target);
            if (linked is null) // no hard links here: the whole file renamed in, never replacing
            {
                linked = simulated?.NoRenameNoReplace == true ? null : RenameNoReplace(temp, target);
                if (linked is null) // no renameat2 either: a look, then rename(2), under the caller's first-run lock
                {
                    if (File.Exists(target) || Directory.Exists(target)) return false;
                    try { File.Move(temp, target); }
                    catch (IOException) when (File.Exists(target)) { return false; }
                    linked = true;
                }
            }
            if (linked == false) return false;
            FsyncDirectory(directory);
            return true;
        }
        finally
        {
            try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private sealed record Simulation(bool NoHardLinks, bool NoRenameNoReplace);

    private static readonly AsyncLocal<Simulation?> Simulated = new();

    /// <summary>Test seam: <see cref="PublishNew"/> as on a file system without hard links (and without renameat2), for this flow.</summary>
    internal static IDisposable SimulateForTesting(bool noHardLinks, bool noRenameNoReplace)
    {
        var before = Simulated.Value;
        Simulated.Value = new Simulation(noHardLinks, noRenameNoReplace);
        return new Undo(() => Simulated.Value = before);
    }

    private sealed class Undo(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    /// <summary>renameat2(RENAME_NOREPLACE): true renamed in, false the name exists, null not there (kernel, file system or C library).</summary>
    private static bool? RenameNoReplace(string from, string to)
    {
        const int AT_FDCWD = -100, RENAME_NOREPLACE = 1, EEXIST = 17, EINVAL = 22, ENOSYS = 38, EOPNOTSUPP = 95;
        int result;
        try { result = Libc.renameat2(AT_FDCWD, from, AT_FDCWD, to, RENAME_NOREPLACE); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            try { result = Glibc.renameat2(AT_FDCWD, from, AT_FDCWD, to, RENAME_NOREPLACE); }
            catch (Exception inner) when (inner is DllNotFoundException or EntryPointNotFoundException) { return null; }
        }
        if (result == 0) return true;
        var errno = Marshal.GetLastPInvokeError();
        return errno switch
        {
            EEXIST => false,
            EINVAL or ENOSYS or EOPNOTSUPP => null,
            _ => throw new IOException($"Could not publish {to} (errno {errno})"),
        };
    }

    /// <summary>link(2): true linked, false the name exists, null this file system (or C library) has no hard links.</summary>
    private static bool? Link(string from, string to)
    {
        const int EEXIST = 17, EPERM = 1, EOPNOTSUPP = 95, EMLINK = 31;
        int result;
        try { result = Libc.link(from, to); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            try { result = Glibc.link(from, to); }
            catch (Exception inner) when (inner is DllNotFoundException or EntryPointNotFoundException) { return null; }
        }
        if (result == 0) return true;
        var errno = Marshal.GetLastPInvokeError();
        return errno switch
        {
            EEXIST => false,
            EPERM or EOPNOTSUPP or EMLINK => null,
            _ => throw new IOException($"Could not publish {to} (errno {errno})"),
        };
    }

    /// <param name="wrapOutput">Test seam: wraps the file stream (e.g. to fail mid-write like a full disk).</param>
    internal static void WriteNew(string path, ReadOnlySpan<byte> bytes, UnixFileMode? mode, Func<Stream, Stream>? wrapOutput)
    {
        RemovalDryRun.ThrowIfActive("a file write");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (mode is { } createMode && !OperatingSystem.IsWindows()) options.UnixCreateMode = createMode;
        var file = new FileStream(path, options); // throws when the name is taken: nothing of ours to remove
        try
        {
            using (file)
            {
                var output = wrapOutput?.Invoke(file) ?? file;
                output.Write(bytes);
                output.Flush();
                file.Flush(flushToDisk: true);
            }
            if (mode is { } exact && !OperatingSystem.IsWindows()) File.SetUnixFileMode(path, exact);
            if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes), FileHash.Sha256(path)))
                throw new IOException(VerifyFailurePrefix + path);
        }
        catch
        {
            FileCleanup.TryDelete(path);
            throw;
        }
        FsyncDirectoryOf(path);
    }

    /// <summary>
    /// The one write path: unique temp beside <paramref name="target"/>, write (through
    /// <paramref name="wrapOutput"/> when given — a test seam), fsync, full verify, exact mode, rename,
    /// directory fsync. Returns whether the directory fsync succeeded (the data is durable either way).
    /// </summary>
    private static bool WriteVerified(string target, ReadOnlySpan<byte> bytes, UnixFileMode? exactMode, Func<Stream, Stream>? wrapOutput, Action? renamed = null)
    {
        var temp = TempPathFor(target);
        try
        {
            var file = CreateTemp(temp, FileOptions.None, exactMode);
            Stream output = file;
            try
            {
                output = IoMeter.Wrap(file);
                if (wrapOutput is not null) output = wrapOutput(output);
                output.Write(bytes);
                output.Flush();
                file.Flush(flushToDisk: true);
            }
            finally
            {
                if (!ReferenceEquals(output, file)) output.Dispose();
                file.Dispose();
            }
            if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes), FileHash.Sha256(temp)))
                throw new IOException(VerifyFailurePrefix + target);
            // The create mode is filtered by the umask; set the exact bits asked for.
            if (exactMode is { } mode && !OperatingSystem.IsWindows())
                File.SetUnixFileMode(temp, mode);
            File.Move(temp, target, overwrite: true);
        }
        catch (Exception failure)
        {
            // The target is untouched; a temp that cannot be removed is reported, never swallowed.
            if (!FileCleanup.TryDelete(temp, out var leftover))
                throw new IOException($"{failure.Message}{TempLeftoverFragment}{temp} ({leftover!.Message})", failure);
            throw;
        }
        renamed?.Invoke();
        // A failed folder fsync is returned, never thrown: the new file is in place, so a throw here would report a write
        // that landed as failed (#204), and some file systems refuse directory fsync outright (FUSE/network: EINVAL).
        return FsyncDirectoryOf(target);
    }

    /// <summary>The file a symlink chain ends at (absolute), or <paramref name="fullPath"/> itself.</summary>
    private static string FinalLinkTarget(string fullPath)
    {
        try
        {
            var info = new FileInfo(fullPath);
            if (info.LinkTarget is null) return fullPath;
            return info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? fullPath;
        }
        catch (IOException)
        {
            // A link loop or an unreadable link: write the path as given (replaces the link).
            return fullPath;
        }
    }

    private static UnixFileMode? ExistingMode(string fullPath)
    {
        if (OperatingSystem.IsWindows()) return null;
        try { return File.Exists(fullPath) ? File.GetUnixFileMode(fullPath) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    // ---- user files ------------------------------------------------------------------------------

    /// <summary>
    /// Replaces a file the user owns (a game's ReShade.ini edited by RenoDX, a rollback restore of it) through the
    /// one write path (unique temp, fsync, full read-back verify, rename, directory fsync). The file keeps its Unix
    /// mode. A read-only target is refused and left alone, unless <paramref name="readOnly"/> is
    /// <see cref="ReadOnlyUserFile.WriteKeepingLock"/>: then it is written and stays read-only (upstream RHI's
    /// Engine.ini handling: clear read-only, write, lock again). A symlinked path is written through only when
    /// <paramref name="linkPolicy"/> allows its final target (name and containment); any other link is refused.
    /// </summary>
    /// <param name="wrapOutput">Test seam: wraps the temp-file stream (e.g. to fail mid-write like a full disk).</param>
    public static UserFileWriteResult ReplaceUserFile(
        string path, byte[] bytes, UserFileLinkPolicy? linkPolicy = null, Func<Stream, Stream>? wrapOutput = null,
        ReadOnlyUserFile readOnly = ReadOnlyUserFile.Refuse)
    {
        var target = Checked(ResolveUserFileTarget(path, linkPolicy));
        if (string.IsNullOrEmpty(Path.GetDirectoryName(target))) throw new IOException(NoFolderPrefix + path);
        UnixFileMode? mode = null;
        var relockWindowsFile = false;
        if (File.Exists(target))
        {
            if (OperatingSystem.IsWindows())
            {
                var attributes = File.GetAttributes(target);
                if (attributes.HasFlag(FileAttributes.ReadOnly))
                {
                    if (readOnly != ReadOnlyUserFile.WriteKeepingLock) throw new IOException(ReadOnlyRefusalPrefix + target);
                    File.SetAttributes(target, attributes & ~FileAttributes.ReadOnly);
                    relockWindowsFile = true;
                }
            }
            else
            {
                var current = File.GetUnixFileMode(target);
                // A locked file kept locked: the replacement gets the same mode, write bit still off (rename needs
                // only the folder to be writable, so the lock is never lifted on disk).
                if (IsLocked(current) && readOnly != ReadOnlyUserFile.WriteKeepingLock)
                    throw new IOException(ReadOnlyRefusalPrefix + target);
                mode = current;
            }
        }
        try
        {
            var synced = WriteVerified(target, bytes, mode, wrapOutput);
            return new UserFileWriteResult(target, synced);
        }
        finally
        {
            if (relockWindowsFile && File.Exists(target))
                File.SetAttributes(target, File.GetAttributes(target) | FileAttributes.ReadOnly);
        }
    }

    private static bool IsLocked(UnixFileMode mode) => !mode.HasFlag(UnixFileMode.UserWrite);

    /// <summary>
    /// w15/library review round 4 (S13, #341): the refusal <see cref="ReplaceUserFile"/> (or <see cref="ReplaceUserFileLines"/>)
    /// would give for <paramref name="path"/> now, with the same <paramref name="linkPolicy"/> and
    /// <paramref name="readOnly"/>: a link the policy refuses, a read-only file, no folder. Null when the write would go
    /// ahead (or there is no file yet). Writes nothing: a remover asks it before its first write, so a refusal comes before
    /// anything changed (and an uninstall's dry run, stopped at the first write, sees it).
    /// </summary>
    public static string? UserFileWriteRefusal(string path, UserFileLinkPolicy? linkPolicy = null, ReadOnlyUserFile readOnly = ReadOnlyUserFile.Refuse)
    {
        try
        {
            var target = ResolveUserFileTarget(path, linkPolicy);
            if (Path.GetDirectoryName(Path.GetFullPath(target)) is not { Length: > 0 } folder) return NoFolderPrefix + path;
            if (Directory.Exists(folder) && !CanCreateFilesIn(folder)) return FolderNotWritablePrefix + folder;
            if (readOnly == ReadOnlyUserFile.WriteKeepingLock || !File.Exists(target)) return null;
            var locked = OperatingSystem.IsWindows()
                ? File.GetAttributes(target).HasFlag(FileAttributes.ReadOnly)
                : IsLocked(File.GetUnixFileMode(target));
            return locked ? ReadOnlyRefusalPrefix + target : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// <see cref="ReplaceUserFile"/> for text kept as lines (INI files): each line followed by
    /// <see cref="Environment.NewLine"/>, as <see cref="File.WriteAllLines(string, IEnumerable{string})"/> writes them,
    /// in <paramref name="encoding"/> (default UTF-8 without BOM).
    /// </summary>
    public static UserFileWriteResult ReplaceUserFileLines(
        string path, IEnumerable<string> lines, Encoding? encoding = null, UserFileLinkPolicy? linkPolicy = null,
        ReadOnlyUserFile readOnly = ReadOnlyUserFile.Refuse)
    {
        var text = new StringBuilder();
        foreach (var line in lines) text.Append(line).Append(Environment.NewLine);
        return ReplaceUserFile(path, Encode(text.ToString(), encoding ?? new UTF8Encoding(false)), linkPolicy, readOnly: readOnly);
    }

    /// <summary>
    /// The file a write to <paramref name="path"/> replaces: the path itself, or the final target of a symlink the
    /// policy allows (name equal to <see cref="UserFileLinkPolicy.RequiredFileName"/>, inside one of its roots with
    /// every symlink resolved on both sides, not a folder). Throws <see cref="IOException"/> for any other link.
    /// With a policy, every component of the path counts, not only the last: a symlinked parent folder that takes the
    /// file outside the policy's roots (<c>Saved/Config/Windows</c> linked to a folder outside the prefix) is refused
    /// like a symlinked file (w2-trust re-review, finding 1). Links that keep it inside (a whole prefix or games folder
    /// on another drive, which the roots resolve through as well) are fine.
    /// </summary>
    public static string ResolveUserFileTarget(string path, UserFileLinkPolicy? linkPolicy)
    {
        var fileIsLink = new FileInfo(path).LinkTarget is not null;
        if (linkPolicy is null)
        {
            if (fileIsLink) throw new IOException(LinkRefusalPrefix + path);
            return path;
        }

        var final = PathIdentity.Canonicalize(path);
        // No link anywhere on the path: nothing to contain.
        if (!fileIsLink && final.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), StringComparison.Ordinal)) return path;
        var nameAllowed = Path.GetFileName(final).Equals(linkPolicy.RequiredFileName, StringComparison.OrdinalIgnoreCase);
        var inside = linkPolicy.AllowedRoots
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Any(root => PathIdentity.IsSameOrInside(final, root));
        // A link loop leaves a link at the end of the "canonical" path: refused like any other unresolvable link.
        if (!nameAllowed || !inside || Directory.Exists(final) || new FileInfo(final).LinkTarget is not null)
            throw new IOException($"{linkPolicy.RefusalPrefix}{path} -> {final}");
        return fileIsLink ? final : path;
    }

    // ---- copies ----------------------------------------------------------------------------------

    /// <summary>
    /// Copies <paramref name="source"/> over <paramref name="target"/> durably, reading the source once
    /// (hashed while copying) and verifying the written copy in full.
    /// </summary>
    /// <param name="expectedSha256">When given, the source content must hash to it.</param>
    /// <param name="overwrite">False refuses (IOException) when <paramref name="target"/> already exists at rename time.</param>
    /// <returns>SHA-256 (upper-case hex) of the content now at <paramref name="target"/>.</returns>
    public static async Task<string> CopyAsync(string source, string target, string? expectedSha256 = null, CancellationToken cancellationToken = default, bool overwrite = true)
    {
        var staged = await StageCopyAsync(source, target, expectedSha256, null, cancellationToken).ConfigureAwait(false);
        try
        {
            MoveIntoPlace(staged.Path, target, overwrite);
        }
        catch
        {
            FileCleanup.TryDelete(staged.Path);
            throw;
        }
        return staged.Sha256;
    }

    /// <summary>Synchronous <see cref="CopyAsync"/>.</summary>
    public static string Copy(string source, string target, string? expectedSha256 = null, bool overwrite = true)
    {
        Checked(target);
        EnsureDistinct(source, target);
        using var input = FileHash.OpenRead(source);
        var staged = StageStream(input, target, expectedSha256, null, long.MaxValue);
        try
        {
            MoveIntoPlace(staged.Path, target, overwrite);
        }
        catch
        {
            FileCleanup.TryDelete(staged.Path);
            throw;
        }
        return staged.Sha256;
    }

    /// <summary>
    /// Writes a verified, fsynced copy of <paramref name="source"/> beside <paramref name="target"/>
    /// without touching the target. The caller places it with <see cref="MoveIntoPlace"/> (or deletes it).
    /// </summary>
    /// <param name="tempId">Suffix of the temporary name; pass a transaction id so a crash recovery can find it.</param>
    public static async Task<StagedFile> StageCopyAsync(
        string source, string target, string? expectedSha256, string? tempId, CancellationToken cancellationToken)
    {
        Checked(target);
        EnsureDistinct(source, target);
        await using var input = FileHash.OpenRead(source, asynchronous: true);
        return await StageStreamAsync(input, target, expectedSha256, tempId, long.MaxValue, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes <paramref name="content"/> to a verified, fsynced temporary file beside
    /// <paramref name="target"/> (download bodies, archive members). Fails if more than
    /// <paramref name="maxBytes"/> arrive or the content does not hash to <paramref name="expectedSha256"/>.
    /// </summary>
    /// <param name="createMode">Unix mode of the new file (less umask); null keeps the default 0666 less umask.
    /// The content's own mode bits (e.g. an archive member's) are never applied.</param>
    public static async Task<StagedFile> StageStreamAsync(
        Stream content, string target, string? expectedSha256, string? tempId, long maxBytes, CancellationToken cancellationToken,
        UnixFileMode? createMode = null)
    {
        Checked(target);
        var temp = TempPathFor(target, tempId);
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long length = 0;
            var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
            try
            {
                var file = CreateTemp(temp, FileOptions.Asynchronous | FileOptions.SequentialScan, createMode);
                await using (file.ConfigureAwait(false))
                {
                    var output = IoMeter.Wrap(file);
                    int read;
                    while ((read = await content.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        length += read;
                        if (length > maxBytes)
                            throw new InvalidDataException($"{SizeLimitPrefix}{maxBytes}{SizeLimitMiddle}{Path.GetFileName(target)}");
                        hash.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    }
                    await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                    file.Flush(flushToDisk: true);
                    await output.DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            var sha = Convert.ToHexString(hash.GetHashAndReset());
            CheckExpected(target, sha, expectedSha256);
            var written = await FileHash.Sha256HexAsync(temp, cancellationToken).ConfigureAwait(false);
            if (!FileHash.HexEquals(sha, written))
                throw new IOException(CopyVerifyFailurePrefix + target);
            return new StagedFile(temp, sha, length);
        }
        catch
        {
            FileCleanup.TryDelete(temp);
            throw;
        }
    }

    private static StagedFile StageStream(Stream content, string target, string? expectedSha256, string? tempId, long maxBytes)
    {
        var temp = TempPathFor(target, tempId);
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long length = 0;
            var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
            try
            {
                using var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, FileOptions.SequentialScan);
                var output = IoMeter.Wrap(file);
                int read;
                while ((read = content.Read(buffer, 0, BufferSize)) > 0)
                {
                    length += read;
                    if (length > maxBytes)
                        throw new InvalidDataException($"{SizeLimitPrefix}{maxBytes}{SizeLimitMiddle}{Path.GetFileName(target)}");
                    hash.AppendData(buffer, 0, read);
                    output.Write(buffer, 0, read);
                }
                output.Flush();
                file.Flush(flushToDisk: true);
                output.Dispose();
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            var sha = Convert.ToHexString(hash.GetHashAndReset());
            CheckExpected(target, sha, expectedSha256);
            if (!FileHash.HexEquals(sha, FileHash.Sha256Hex(temp)))
                throw new IOException(CopyVerifyFailurePrefix + target);
            return new StagedFile(temp, sha, length);
        }
        catch
        {
            FileCleanup.TryDelete(temp);
            throw;
        }
    }

    /// <summary>Creates a new temporary file (never an existing one), optionally with a fixed Unix mode.</summary>
    private static FileStream CreateTemp(string temp, FileOptions options, UnixFileMode? createMode)
    {
        var settings = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            BufferSize = BufferSize,
            Options = options
        };
        if (createMode is { } mode && !OperatingSystem.IsWindows()) settings.UnixCreateMode = mode;
        return new FileStream(temp, settings);
    }

    private static void CheckExpected(string target, string actual, string? expected)
    {
        if (!string.IsNullOrWhiteSpace(expected) && !FileHash.HexEquals(actual, expected))
            throw new InvalidDataException($"{ShaMismatchPrefix}{expected}{ShaMismatchMiddle}{actual}): {Path.GetFileName(target)}");
    }

    private static void EnsureDistinct(string source, string target)
    {
        if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.Ordinal))
            throw new ArgumentException(SameFilePrefix + source);
    }

    // ---- placing and renaming --------------------------------------------------------------------

    /// <summary>Renames <paramref name="staged"/> onto <paramref name="target"/> and fsyncs the directory.</summary>
    public static void MoveIntoPlace(string staged, string target, bool overwrite = true)
    {
        Checked(target);
        File.Move(staged, target, overwrite);
        FsyncDirectoryOf(target);
    }

    /// <summary>Durable rename within one directory (or file system): rename, then fsync both directories.</summary>
    public static void Rename(string from, string to, bool overwrite = false)
    {
        Checked(from);
        Checked(to);
        File.Move(from, to, overwrite);
        FsyncDirectoryOf(to);
        var fromDir = Path.GetDirectoryName(Path.GetFullPath(from));
        var toDir = Path.GetDirectoryName(Path.GetFullPath(to));
        if (fromDir is not null && !string.Equals(fromDir, toDir, StringComparison.Ordinal))
            FsyncDirectory(fromDir);
    }

    /// <summary>
    /// Moves a file without ever holding it only in unflushed memory. Within one file system this is
    /// a rename (never replacing an existing <paramref name="to"/>) plus an fsync of both directories.
    /// Across file systems (EXDEV), where <see cref="File.Move(string, string)"/> would copy without
    /// fsync and unlink the source, it writes a verified, fsynced copy and deletes the source only
    /// after that copy is in place; a failed copy leaves the source untouched.
    /// </summary>
    public static void MoveDurable(string from, string to)
    {
        Checked(from);
        Checked(to);
        if (File.Exists(to) || Directory.Exists(to))
            throw new IOException($"{MoveTargetExistsPrefix}{from} -> {to}");
        if (!SimulateCrossDeviceForTesting.Value && TryRenameNoCopy(from, to))
        {
            FsyncDirectoryOf(to);
            FsyncDirectoryOf(from);
            return;
        }
        Copy(from, to);
        CopyCompletedForTesting.Value?.Invoke(to);
        Delete(from);
    }

    /// <summary>Test seam: makes <see cref="MoveDurable"/> take its cross-file-system path.</summary>
    internal static readonly AsyncLocal<bool> SimulateCrossDeviceForTesting = new();

    /// <summary>Test seam: runs after the cross-file-system copy is placed, before the source is deleted.</summary>
    internal static readonly AsyncLocal<Action<string>?> CopyCompletedForTesting = new();

    /// <summary>
    /// rename(2) that reports EXDEV as false instead of falling back to a copy. Off Linux (or with
    /// no C library to call) it uses <see cref="File.Move(string, string)"/> only when both paths are
    /// in the same directory, where a rename cannot cross a file system.
    /// </summary>
    private static bool TryRenameNoCopy(string from, string to)
    {
        const int exdev = 18;
        if (OperatingSystem.IsLinux())
        {
            int result, errno;
            try
            {
                result = Libc.rename(from, to);
                errno = Marshal.GetLastPInvokeError();
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                try
                {
                    result = Glibc.rename(from, to);
                    errno = Marshal.GetLastPInvokeError();
                }
                catch (Exception inner) when (inner is DllNotFoundException or EntryPointNotFoundException)
                {
                    return false; // no C library: take the verified-copy path
                }
            }
            if (result == 0) return true;
            if (errno == exdev) return false;
            throw new IOException($"{MoveFailedPrefix}{errno}): {from} -> {to}");
        }
        if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(from)), Path.GetDirectoryName(Path.GetFullPath(to)), StringComparison.Ordinal))
            return false;
        File.Move(from, to, overwrite: false);
        return true;
    }

    /// <summary>
    /// <see cref="Directory.CreateDirectory(string)"/> that also fsyncs the parent of every directory
    /// it had to create, so the new folders survive a power loss together with what is put in them.
    /// </summary>
    public static void CreateDirectoryDurable(string directory)
    {
        var full = Path.GetFullPath(directory);
        var missing = new Stack<string>();
        for (var current = full; !string.IsNullOrEmpty(current) && !Directory.Exists(current); current = Path.GetDirectoryName(current)!)
            missing.Push(current);
        if (missing.Count == 0) return;
        RemovalDryRun.ThrowIfActive("a new folder");
        Directory.CreateDirectory(full);
        foreach (var created in missing) FsyncDirectoryOf(created);
    }

    /// <summary>Deletes a file and makes the removal durable.</summary>
    public static void Delete(string path)
    {
        Checked(path);
        if (!File.Exists(path)) return;
        File.Delete(path);
        FsyncDirectoryOf(path);
    }

    public static bool FsyncDirectoryOf(string path)
        => Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } dir && FsyncDirectory(dir);

    /// <summary>
    /// fsync on a directory so renames, creations and deletions in it are durable. Returns false where
    /// the file system refuses directory fsync (some FUSE/network mounts return EINVAL); the data
    /// itself was already flushed, so callers carry on. No-op outside Linux.
    /// </summary>
    public static bool FsyncDirectory(string directory)
    {
        if (!OperatingSystem.IsLinux()) return true;
        try
        {
            return FsyncDirectory(directory, Libc.open, Libc.fsync, Libc.close);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // "libc" does not resolve everywhere; glibc's soname always does.
        }
        try
        {
            return FsyncDirectory(directory, Glibc.open, Glibc.fsync, Glibc.close);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false; // no C library to call: the file data itself was already flushed
        }
    }

    private static bool FsyncDirectory(string directory, Func<string, int, int> open, Func<int, int> fsync, Func<int, int> close)
    {
        var fd = open(directory, 0 /* O_RDONLY */);
        if (fd < 0) return false;
        try
        {
            return fsync(fd) == 0;
        }
        finally
        {
            close(fd);
        }
    }

    /// <summary>
    /// Whether this process may create, rename and delete files in <paramref name="directory"/> (<c>access(W_OK | X_OK)</c>:
    /// the kernel's answer, ACLs and read-only mounts included; nothing is written). True outside Linux or without a C
    /// library to ask (the write itself then reports).
    /// </summary>
    public static bool CanCreateFilesIn(string directory)
    {
        if (!OperatingSystem.IsLinux()) return true;
        const int WriteAndSearch = 2 | 1; // W_OK | X_OK
        try
        {
            return Libc.access(directory, WriteAndSearch) == 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // "libc" does not resolve everywhere; glibc's soname always does.
        }
        try
        {
            return Glibc.access(directory, WriteAndSearch) == 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return true;
        }
    }

    private static class Libc
    {
        [DllImport("libc", SetLastError = true)]
        public static extern int access([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);

        [DllImport("libc", SetLastError = true)]
        public static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

        [DllImport("libc", SetLastError = true)]
        public static extern int fsync(int fd);

        [DllImport("libc", SetLastError = true)]
        public static extern int close(int fd);

        [DllImport("libc", SetLastError = true)]
        public static extern int rename([MarshalAs(UnmanagedType.LPUTF8Str)] string from, [MarshalAs(UnmanagedType.LPUTF8Str)] string to);

        [DllImport("libc", SetLastError = true)]
        public static extern int renameat2(int oldDirectory, [MarshalAs(UnmanagedType.LPUTF8Str)] string from, int newDirectory,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string to, uint flags);

        [DllImport("libc", SetLastError = true)]
        public static extern int link([MarshalAs(UnmanagedType.LPUTF8Str)] string from, [MarshalAs(UnmanagedType.LPUTF8Str)] string to);
    }

    private static class Glibc
    {
        [DllImport("libc.so.6", SetLastError = true)]
        public static extern int access([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);

        [DllImport("libc.so.6", SetLastError = true)]
        public static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

        [DllImport("libc.so.6", SetLastError = true)]
        public static extern int fsync(int fd);

        [DllImport("libc.so.6", SetLastError = true)]
        public static extern int close(int fd);

        [DllImport("libc.so.6", SetLastError = true)]
        public static extern int rename([MarshalAs(UnmanagedType.LPUTF8Str)] string from, [MarshalAs(UnmanagedType.LPUTF8Str)] string to);

        [DllImport("libc.so.6", SetLastError = true)]
        public static extern int renameat2(int oldDirectory, [MarshalAs(UnmanagedType.LPUTF8Str)] string from, int newDirectory,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string to, uint flags);

        [DllImport("libc.so.6", SetLastError = true)]
        public static extern int link([MarshalAs(UnmanagedType.LPUTF8Str)] string from, [MarshalAs(UnmanagedType.LPUTF8Str)] string to);
    }
}

/// <summary>A verified, fsynced temporary file waiting to be placed.</summary>
public sealed record StagedFile(string Path, string Sha256, long Length);

/// <summary>
/// Which symlinked user file <see cref="AtomicFile.ReplaceUserFile"/> may write through: the link's final target must
/// be named <paramref name="RequiredFileName"/> (case-insensitive) and lie, with every symlink resolved, inside one of
/// <paramref name="AllowedRoots"/>. <paramref name="RefusalPrefix"/> starts the refusal message (localisation key); the
/// link and its target follow it.
/// </summary>
public sealed record UserFileLinkPolicy(string RequiredFileName, IReadOnlyList<string> AllowedRoots, string RefusalPrefix);

/// <summary>What <see cref="AtomicFile.ReplaceUserFile"/> does with a target the user made read-only.</summary>
public enum ReadOnlyUserFile
{
    /// <summary>Refuse with <see cref="AtomicFile.ReadOnlyRefusalPrefix"/>; the file is left as it is.</summary>
    Refuse,

    /// <summary>
    /// Write it and keep it read-only (the user's lock stays). For files whose lock means "the game must not
    /// rewrite this" rather than "RHI must not": Engine.ini (upstream 2.8.5 clears, writes, locks again), and a
    /// removal that must never be blocked.
    /// </summary>
    WriteKeepingLock
}

/// <summary>What <see cref="AtomicFile.ReplaceUserFile"/> did: the file actually replaced and whether its folder was fsynced.</summary>
public sealed record UserFileWriteResult(string WrittenPath, bool DirectorySynced);
