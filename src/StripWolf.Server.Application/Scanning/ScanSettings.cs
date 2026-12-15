namespace StripWolf.Server.Application.Scanning;

/// <summary>
/// The settings that decide how fast a scan reads and analyzes the books of a library (docs/scan-speed.md): what a scan of the
/// library uses (<see cref="For"/>: the library's own values, else the server's), the limits of each, and what a test run tries.
/// </summary>
/// <param name="Workers">Books analyzed at the same time (1 to <see cref="MaxWorkers"/>)</param>
/// <param name="DiskReads">Whole-file reads in flight at once, 0: no limit (every worker reads when it wants to)</param>
/// <param name="ReadKilobytes">Size of each read of a whole-file read in KiB (<see cref="MinReadKilobytes"/> to <see cref="MaxReadKilobytes"/>)</param>
public sealed record ScanSettings(int Workers, int DiskReads, int ReadKilobytes)
{
    /// <summary>Most workers and disk reads a scan (and a library setting) may use</summary>
    public const int MaxWorkers = 16;

    /// <summary>Smallest read size in KiB</summary>
    public const int MinReadKilobytes = 64;

    /// <summary>Largest read size in KiB (16 MiB: one pooled buffer per worker reading)</summary>
    public const int MaxReadKilobytes = 16 * 1024;

    /// <summary>The read size when neither the library nor the server sets one (1 MiB, docs/benchmarks.md)</summary>
    public const int DefaultReadKilobytes = 1024;

    /// <summary>The read size in bytes</summary>
    public int ReadBytes => ReadKilobytes * 1024;

    /// <summary>Reads in flight at once in effect: the limit, or every worker without one</summary>
    public int EffectiveDiskReads => DiskReads > 0 && DiskReads < Workers ? DiskReads : Workers;

    /// <summary>What a scan of <paramref name="library"/> uses now: each of the library's own values, else the server's</summary>
    public static ScanSettings For(Library library, StripWolfOptions options) => new(
        library.ScanWorkers > 0 ? Math.Min(library.ScanWorkers, MaxWorkers) : options.EffectiveScanWorkers,
        Math.Min(library.ScanDiskReads > 0 ? library.ScanDiskReads : Math.Max(options.ScanDiskReads, 0), MaxWorkers),
        ClampReadKilobytes(library.ScanReadKilobytes > 0 ? library.ScanReadKilobytes : options.ScanReadKilobytes));

    /// <summary>A read size within the limits (0 or less: the default)</summary>
    public static int ClampReadKilobytes(int kilobytes) =>
        kilobytes <= 0 ? DefaultReadKilobytes : Math.Clamp(kilobytes, MinReadKilobytes, MaxReadKilobytes);

    /// <summary>
    /// Checks a library's scan settings as an API sets them (null: not changed); returns the problem in the API's words, or null.
    /// 0 always means "the server setting".
    /// </summary>
    public static string? ProblemWithLibraryValues(int? diskReads, int? workers, int? readKilobytes)
    {
        if (diskReads is < 0 or > MaxWorkers)
        {
            return $"scanDiskReads must be 0 (the server setting) to {MaxWorkers}";
        }
        if (workers is < 0 or > MaxWorkers)
        {
            return $"scanWorkers must be 0 (the server setting) to {MaxWorkers}";
        }
        if (readKilobytes is { } kb && kb != 0 && (kb < MinReadKilobytes || kb > MaxReadKilobytes))
        {
            return $"scanReadKilobytes must be 0 (the server setting) or {MinReadKilobytes} to {MaxReadKilobytes}";
        }
        return null;
    }
}
