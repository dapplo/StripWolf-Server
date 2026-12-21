using System.Runtime.InteropServices;

namespace StripWolf.Server.Files.Caching;

/// <summary>
/// The operating system's file cache (Linux page cache). Every file the server reads stays in it until the kernel needs the memory
/// back, and the kernel charges it to the process's control group: a scan that reads a whole library makes a container look as if it
/// held that library in RAM (Docker's and Synology's memory figures count the cache). <see cref="Forget"/> tells the kernel that the
/// server is done with a file (<c>posix_fadvise(POSIX_FADV_DONTNEED)</c>): its clean cached pages are dropped at once, dirty ones are
/// written first and stay until written. Background work calls it when it has finished a book; a reader's pages keep their cache.
/// Does nothing on other systems (Windows and macOS do not count the cache against the server).
/// </summary>
internal static partial class FileCache
{
    /// <summary><c>POSIX_FADV_DONTNEED</c> (Linux, every architecture)</summary>
    private const int DontNeed = 4;

    /// <summary><c>POSIX_FADV_WILLNEED</c> (Linux, every architecture)</summary>
    private const int WillNeed = 3;

    private static volatile bool _available = OperatingSystem.IsLinux();

    /// <summary>Drops the cached pages of a file; false when nothing could be done (not Linux, the file is gone or unreadable)</summary>
    public static bool Forget(string path) => Advise(path, DontNeed);

    /// <summary>
    /// Asks the kernel to read a whole file into its cache now (<c>posix_fadvise(POSIX_FADV_WILLNEED)</c>): it starts the reads in
    /// file order and the call returns without waiting for them, so the pages a search wants a moment later come from memory instead
    /// of one seek each. False when nothing could be done (not Linux, the file is gone or unreadable).
    /// </summary>
    public static bool ReadAhead(string path) => Advise(path, WillNeed);

    private static bool Advise(string path, int advice)
    {
        if (!_available)
        {
            return false;
        }
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var added = false;
            try
            {
                handle.DangerousAddRef(ref added);
                // offset 0 and length 0: the whole file
                return PosixFadvise((int)handle.DangerousGetHandle(), 0, 0, advice) == 0;
            }
            finally
            {
                if (added)
                {
                    handle.DangerousRelease();
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            // not glibc: never ask again
            _available = false;
            return false;
        }
    }

    /// <summary>
    /// <see cref="Forget"/> for every file in <paramref name="folder"/> and its subfolders; links and unreadable entries are skipped.
    /// Returns how many files were dropped (0 when not Linux or the folder is gone).
    /// </summary>
    public static int ForgetFolder(string folder)
    {
        if (!_available || !Directory.Exists(folder))
        {
            return 0;
        }
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            ReturnSpecialDirectories = false,
        };
        var forgotten = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*", options))
            {
                if (Forget(file))
                {
                    forgotten++;
                }
                else if (!_available)
                {
                    break;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // the folder went away meanwhile
        }
        return forgotten;
    }

    /// <summary>
    /// How many bytes of a file are in the cache right now (Linux: <c>mincore</c> over a read-only mapping of the file, which reads
    /// nothing from the disk); null when it cannot be told (not Linux, the file is gone or unreadable)
    /// </summary>
    public static long? CachedBytes(string path)
    {
        if (!_available)
        {
            return null;
        }
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = RandomAccess.GetLength(handle);
            if (length == 0)
            {
                return 0;
            }
            var added = false;
            try
            {
                handle.DangerousAddRef(ref added);
                var address = Mmap(0, (nuint)length, ProtRead, MapShared, (int)handle.DangerousGetHandle(), 0);
                if (address == MapFailed)
                {
                    return null;
                }
                try
                {
                    var pageSize = Environment.SystemPageSize;
                    // one byte per page; the lowest bit says whether it is in memory
                    var pages = new byte[(length + pageSize - 1) / pageSize];
                    if (Mincore(address, (nuint)length, pages) != 0)
                    {
                        return null;
                    }
                    long resident = 0;
                    foreach (var page in pages)
                    {
                        resident += page & 1;
                    }
                    return Math.Min(length, resident * pageSize);
                }
                finally
                {
                    _ = Munmap(address, (nuint)length);
                }
            }
            finally
            {
                if (added)
                {
                    handle.DangerousRelease();
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary><c>PROT_READ</c>, <c>MAP_SHARED</c> and <c>MAP_FAILED</c> (Linux, every architecture)</summary>
    private const int ProtRead = 1;
    private const int MapShared = 1;
    private static readonly nint MapFailed = -1;

    [LibraryImport("libc.so.6", EntryPoint = "mmap")]
    private static partial nint Mmap(nint address, nuint length, int protection, int flags, int fileDescriptor, long offset);

    [LibraryImport("libc.so.6", EntryPoint = "munmap")]
    private static partial int Munmap(nint address, nuint length);

    [LibraryImport("libc.so.6", EntryPoint = "mincore")]
    private static partial int Mincore(nint address, nuint length, [Out] byte[] vector);

    [LibraryImport("libc.so.6", EntryPoint = "posix_fadvise")]
    private static partial int PosixFadvise(int fileDescriptor, long offset, long length, int advice);
}
