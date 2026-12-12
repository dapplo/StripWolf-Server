using System.Runtime.InteropServices;

namespace StripWolf.Server.Application.Infrastructure;

/// <summary>
/// glibc's native heap (SQLite's page cache, ImageSharp's buffers, PDFium, zlib, OpenSSL): fewer arenas and giving free memory back
/// to the operating system (<c>malloc_trim(0)</c>: glibc keeps freed memory in its arenas and returns only what lies at the top of a
/// heap; trim releases the free pages in the middle too). Does nothing where glibc is not the C library (musl, other systems).
/// </summary>
public static partial class NativeHeap
{
    private static readonly bool Available = OperatingSystem.IsLinux() && Probe();

    /// <summary>true when <see cref="Trim"/> can work (Linux with glibc)</summary>
    public static bool CanTrim => Available;

    /// <summary>Gives free heap pages back to the operating system; false when nothing was released or trimming is not available</summary>
    public static bool Trim() => Available && MallocTrim(0) != 0;

    /// <summary>
    /// Limits glibc to two malloc arenas (unless <c>MALLOC_ARENA_MAX</c> is set). glibc creates up to eight per core, one for each
    /// thread that meets contention, and memory freed in one arena cannot serve another: with the scan's worker threads, PDFium and
    /// SQLite that is tens of MiB of free but resident heap. Call it first thing at startup; arenas that exist already stay.
    /// </summary>
    public static void LimitArenas()
    {
        if (Available && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MALLOC_ARENA_MAX")))
        {
            _ = MallOpt(MallocArenaMax, 2);
        }
    }

    /// <summary>glibc's <c>M_ARENA_MAX</c> (malloc.h)</summary>
    private const int MallocArenaMax = -8;

    private static bool Probe()
    {
        // Only glibc has malloc_trim: look it up in the C library the process already uses instead of letting the call fail
        if (!NativeLibrary.TryLoad("libc.so.6", out var libc))
        {
            return false;
        }
        return NativeLibrary.TryGetExport(libc, "malloc_trim", out _);
    }

    [LibraryImport("libc.so.6", EntryPoint = "malloc_trim")]
    private static partial int MallocTrim(nuint pad);

    [LibraryImport("libc.so.6", EntryPoint = "mallopt")]
    private static partial int MallOpt(int parameter, int value);
}
