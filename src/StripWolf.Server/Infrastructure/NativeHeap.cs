using System.Runtime.InteropServices;

namespace StripWolf.Server.Infrastructure;

/// <summary>
/// glibc's native heap (SQLite's page cache, ImageSharp's buffers, PDFium, zlib, OpenSSL): giving free memory back to the
/// operating system (<c>malloc_trim(0)</c>: glibc keeps freed memory in its arenas and returns only what lies at the top of a
/// heap; trim releases the free pages in the middle too). Does nothing where glibc is not the C library (musl, other systems).
/// </summary>
internal static partial class NativeHeap
{
    private static readonly bool Available = OperatingSystem.IsLinux() && Probe();

    /// <summary>true when <see cref="Trim"/> can work (Linux with glibc)</summary>
    public static bool CanTrim => Available;

    /// <summary>Gives free heap pages back to the operating system; false when nothing was released or trimming is not available</summary>
    public static bool Trim() => Available && MallocTrim(0) != 0;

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
}
