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
