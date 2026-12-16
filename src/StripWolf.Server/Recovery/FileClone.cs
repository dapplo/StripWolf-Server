using System.Runtime.InteropServices;

namespace StripWolf.Server.Recovery;

/// <summary>
/// A copy-on-write clone of a file (Linux <c>FICLONE</c>, the "reflink" of <c>cp --reflink</c>): on btrfs (Synology's default) and
/// XFS the clone shares the data blocks of the original and takes a moment whatever the size; the blocks are only copied once either
/// file changes them. Other file systems (ext4, a backup folder on another volume, Windows, macOS) refuse it, and the caller copies.
/// </summary>
public static partial class FileClone
{
    // _IOW(0x94, 9, int)
    private const ulong Ficlone = 0x40049409;

    /// <summary>Creates <paramref name="target"/> (must not exist) as a clone of <paramref name="source"/>; false (and no target) when the file system cannot</summary>
    public static bool TryClone(string source, string target)
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }
        var cloned = false;
        var created = false;
        try
        {
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            created = true;
            // btrfs clones only between files with the same copy-on-write setting: a database with copy-on-write off (chattr +C,
            // against fragmentation) gets a clone with it off too, wherever the backup folder is
            if (FileLayout.IsNoCow(input.SafeFileHandle) == true)
            {
                FileLayout.TrySetNoCow(output.SafeFileHandle);
            }
            cloned = Ioctl((int)output.SafeFileHandle.DangerousGetHandle(), Ficlone, (int)input.SafeFileHandle.DangerousGetHandle()) == 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or EntryPointNotFoundException or DllNotFoundException)
        {
            cloned = false;
        }
        if (!cloned && created)
        {
            try
            {
                File.Delete(target);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // the caller's copy fails on it and says so
            }
        }
        return cloned;
    }

    [LibraryImport("libc.so.6", EntryPoint = "ioctl", SetLastError = true)]
    private static partial int Ioctl(int fileDescriptor, ulong request, int sourceDescriptor);
}
