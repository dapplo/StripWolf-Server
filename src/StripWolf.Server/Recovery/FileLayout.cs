using System.Runtime.InteropServices;

namespace StripWolf.Server.Recovery;

/// <summary>
/// How a file lies on disk, for the database on btrfs (Synology's default file system): btrfs writes every changed page of a
/// copy-on-write file to a new place, so a SQLite database that changes all day ends up in thousands of pieces and a cold read of it
/// crawls (530 MB took 126 s on a NAS). Copy-on-write off (<c>chattr +C</c>) keeps it in place. Linux only; elsewhere, and on file
/// systems without these calls, every method answers "unknown" and changes nothing.
/// </summary>
public static partial class FileLayout
{
    // FS_IOC_GETFLAGS / FS_IOC_SETFLAGS (_IOR / _IOW('f', 1 / 2, long)), FS_NOCOW_FL, FS_IOC_FIEMAP (_IOWR('f', 11, struct fiemap))
    private const ulong GetFlags = 0x80086601;
    private const ulong SetFlags = 0x40086602;
    private const int NoCowFlag = 0x00800000;
    private const ulong Fiemap = 0xC020660B;

    /// <summary>Whether copy-on-write is off for the open file; null when the file system does not say</summary>
    internal static bool? IsNoCow(SafeHandle file)
    {
        var flags = 0;
        return OperatingSystem.IsLinux() && IoctlFlags(Fd(file), GetFlags, ref flags) == 0 ? (flags & NoCowFlag) != 0 : null;
    }

    /// <summary>Turns copy-on-write off for an open file; btrfs takes it only while the file is empty. False when not taken.</summary>
    internal static bool TrySetNoCow(SafeHandle file)
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }
        var flags = 0;
        if (IoctlFlags(Fd(file), GetFlags, ref flags) != 0)
        {
            return false;
        }
        flags |= NoCowFlag;
        return IoctlFlags(Fd(file), SetFlags, ref flags) == 0;
    }

    /// <summary>
    /// Creates <paramref name="file"/> empty with copy-on-write off, so a new database never fragments on btrfs (SQLite takes an
    /// empty file as a new database). False when the file system does not have the setting; the empty file stays either way.
    /// </summary>
    public static bool CreateEmptyNoCow(string file)
    {
        using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        try
        {
            return TrySetNoCow(stream.SafeFileHandle);
        }
        catch (Exception exception) when (exception is EntryPointNotFoundException or DllNotFoundException)
        {
            return false;
        }
    }

    /// <summary>How the file lies on disk: the number of pieces (extents) and whether copy-on-write is off; null when unknown</summary>
    public static (long Extents, bool? NoCow)? Inspect(string file)
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            // struct fiemap with fm_extent_count 0: the kernel only counts the extents into fm_mapped_extents
            var map = new FiemapHeader { Start = 0, Length = ulong.MaxValue };
            if (IoctlFiemap(Fd(stream.SafeFileHandle), Fiemap, ref map) != 0)
            {
                return null;
            }
            return (map.MappedExtents, IsNoCow(stream.SafeFileHandle));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or EntryPointNotFoundException or DllNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Whether a file of this size in this many pieces reads much slower than it should (on average under 1 MiB a piece)</summary>
    public static bool IsFragmented(long bytes, long extents) => bytes >= 64L * 1024 * 1024 && extents > Math.Max(256, bytes / (1024 * 1024));

    private static int Fd(SafeHandle handle) => (int)handle.DangerousGetHandle();

    [StructLayout(LayoutKind.Sequential)]
    private struct FiemapHeader
    {
        public ulong Start;
        public ulong Length;
        public uint Flags;
        public uint MappedExtents;
        public uint ExtentCount;
        public uint Reserved;
    }

    [LibraryImport("libc.so.6", EntryPoint = "ioctl", SetLastError = true)]
    private static partial int IoctlFlags(int fileDescriptor, ulong request, ref int flags);

    [LibraryImport("libc.so.6", EntryPoint = "ioctl", SetLastError = true)]
    private static partial int IoctlFiemap(int fileDescriptor, ulong request, ref FiemapHeader map);
}
