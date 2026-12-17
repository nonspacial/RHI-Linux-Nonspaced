using System.Runtime.InteropServices;
using RHI.Core.Services;

namespace RHI.Platform.Linux.Paths;

/// <summary>
/// w15/platform (#321, #323): the folder operations the data move and the self-update share: a delete that never follows a
/// link out of the folder it was given, and an atomic exchange of two folders (Linux <c>renameat2(RENAME_EXCHANGE)</c>).
/// </summary>
public static class FolderOps
{
    /// <summary>
    /// Deletes <paramref name="path"/> and everything in it. A link is removed as a link (its target is never touched), and
    /// links inside are removed, not followed. Logged, never thrown.
    /// </summary>
    public static bool TryDeleteTree(string path, string area)
    {
        try
        {
            var info = new DirectoryInfo(path);
            if (info.LinkTarget is not null) { info.Delete(); return true; }
            if (!info.Exists) return true;
            DeleteInside(info);
            info.Delete();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn(area, $"Could not delete {path}", ex);
            return false;
        }
    }

    private static void DeleteInside(DirectoryInfo folder)
    {
        foreach (var entry in folder.EnumerateFileSystemInfos())
        {
            if (entry is DirectoryInfo sub && sub.LinkTarget is null)
            {
                DeleteInside(sub);
                sub.Delete();
            }
            else entry.Delete(); // a file, or a link (to a file or a folder): only the link goes
        }
    }

    private const int AtFdCwd = -100;
    private const uint RenameExchange = 2;

    [DllImport("libc", SetLastError = true, EntryPoint = "renameat2")]
    private static extern int RenameAt2(int oldDirFd, string oldPath, int newDirFd, string newPath, uint flags);

    /// <summary>Test seam: what the exchange does (default: renameat2). Return 0, or the errno.</summary>
    internal static Func<string, string, int>? ExchangeForTesting { get; set; }

    /// <summary>
    /// Swaps two folders in one step: after it, each path holds what the other held, and a crash can only see before or after.
    /// Throws <see cref="IOException"/> (with the errno) when the file system cannot (and then nothing changed).
    /// </summary>
    public static void Exchange(string first, string second)
    {
        int error;
        if (ExchangeForTesting is { } exchange) error = exchange(first, second);
        else error = RenameAt2(AtFdCwd, first, AtFdCwd, second, RenameExchange) == 0 ? 0 : Marshal.GetLastPInvokeError();
        if (error != 0) throw new IOException($"Could not swap {first} and {second} in one step (errno {error}); nothing was changed.");
    }

    [DllImport("libc", SetLastError = true, EntryPoint = "lstat")]
    private static extern int LStat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte[] buffer);

    /// <summary>
    /// The folder's device and inode (lstat: a link is itself, not its target), or null when it cannot be read. x86-64 Linux
    /// <c>struct stat</c>: <c>st_dev</c> then <c>st_ino</c>, 8 bytes each.
    /// </summary>
    public static (ulong Device, ulong Inode)? Identity(string path)
    {
        var buffer = new byte[256];
        if (LStat(path, buffer) != 0) return null;
        return (BitConverter.ToUInt64(buffer, 0), BitConverter.ToUInt64(buffer, 8));
    }

    /// <summary>
    /// What tells this folder from one made later at the same path, or null when it cannot be read. Device and inode alone
    /// cannot: a file system may give a deleted folder's inode number to the next new one (ext4 does at once). So the inode's
    /// generation number (<c>FS_IOC_GETVERSION</c>, as NFS file handles use it: ext4, XFS, btrfs) and the folder's birth time
    /// (statx <c>STATX_BTIME</c>: ext4, XFS, btrfs, tmpfs) are read too, each null where the file system does not report it.
    /// A link is itself, never its target.
    /// </summary>
    public static FolderFingerprint? Fingerprint(string path)
    {
        if (Identity(path) is not { } identity) return null;
        return new FolderFingerprint(identity.Device, identity.Inode, Generation(path), BirthNanoseconds(path));
    }

    private const int StatxMaskBirth = 0x800; // STATX_BTIME
    private const int StatxNoFollow = 0x100;  // AT_SYMLINK_NOFOLLOW

    [DllImport("libc", SetLastError = true, EntryPoint = "statx")]
    private static extern int StatX(int dirFd, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, [In, Out] byte[] buffer);

    // struct statx (the same on every architecture): stx_mask at 0, stx_btime at 80 (tv_sec 8 bytes, tv_nsec 4).
    private static long? BirthNanoseconds(string path)
    {
        var buffer = new byte[256];
        if (StatX(AtFdCwd, path, StatxNoFollow, StatxMaskBirth, buffer) != 0) return null;
        if ((BitConverter.ToUInt32(buffer, 0) & StatxMaskBirth) == 0) return null;
        return BitConverter.ToInt64(buffer, 80) * 1_000_000_000L + BitConverter.ToUInt32(buffer, 88);
    }

    private const int OpenDirectoryNoFollow = 0x0 | 0x10000 | 0x20000 | 0x80000; // O_RDONLY | O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC

    [DllImport("libc", SetLastError = true, EntryPoint = "open")]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", SetLastError = true, EntryPoint = "ioctl")]
    private static extern int Ioctl(int fd, nuint request, ref long value);

    // FS_IOC_GETVERSION = _IOR('v', 1, long); the kernel writes an int (i_generation), so only the low 32 bits count.
    private static uint? Generation(string path)
    {
        var descriptor = Open(path, OpenDirectoryNoFollow);
        if (descriptor < 0) return null;
        using var handle = new Microsoft.Win32.SafeHandles.SafeFileHandle(descriptor, ownsHandle: true);
        nuint request = IntPtr.Size == 8 ? 0x80087601u : 0x80047601u;
        long value = 0;
        return Ioctl(descriptor, request, ref value) == 0 ? (uint)(value & 0xffffffffL) : null; // ENOTTY: none here
    }

    /// <summary>The first directory link at or inside <paramref name="root"/> (the root itself included), or null.</summary>
    public static string? FirstDirectoryLink(string root)
    {
        if (new DirectoryInfo(root).LinkTarget is not null) return root;
        if (!Directory.Exists(root)) return null;
        // SafeFileEnumeration lists a folder link as an entry but never walks into it (#64: a z: -> / link stays outside).
        foreach (var entry in SafeFileEnumeration.Entries(root))
            if (entry.LinkTarget is not null && (entry is DirectoryInfo || Directory.Exists(entry.FullName))) return entry.FullName;
        return null;
    }
}

/// <summary>
/// A folder's identity: device and inode, with the inode's generation number and the folder's birth time (nanoseconds since
/// 1970) where the file system reports them (see <see cref="FolderOps.Fingerprint"/>).
/// </summary>
public readonly record struct FolderFingerprint(ulong Device, ulong Inode, uint? Generation, long? BirthNanoseconds)
{
    /// <summary>
    /// Whether <paramref name="now"/> is still this folder: the same device and inode, and the same generation and birth time,
    /// at least one of them known. With neither known, a new folder that got the old inode number cannot be told apart, so
    /// the answer is no.
    /// </summary>
    public bool IsStill(FolderFingerprint now)
        => (Generation is not null || BirthNanoseconds is not null) && this == now;
}
