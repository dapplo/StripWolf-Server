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

    [LibraryImport("libc.so.6", EntryPoint = "posix_fadvise")]
    private static partial int PosixFadvise(int fileDescriptor, long offset, long length, int advice);
}
