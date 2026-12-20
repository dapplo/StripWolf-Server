namespace StripWolf.Server.Domain;

/// <summary>How a finished scan or test run ended (<see cref="ScanHistoryEntry.Outcome"/>), the <see cref="ScanPhases"/> end values</summary>
public static class ScanOutcomes
{
    public const string Done = "DONE";
    public const string Cancelled = "CANCELLED";
    public const string Failed = "FAILED";
}

/// <summary>
/// One finished scan or analysis of a library, or one run of a scan test (docs/scan-speed.md), with the settings it ran with. The
/// newest 100 per library are kept.
/// </summary>
/// <param name="Id">Grows with every entry</param>
/// <param name="LibraryId">The library</param>
/// <param name="Kind">One of <see cref="ScanKinds"/>, or <see cref="ScanKinds.Test"/> for a run of a test</param>
/// <param name="Outcome">One of <see cref="ScanOutcomes"/></param>
/// <param name="StartedAt">When it started (UTC)</param>
/// <param name="Seconds">How long it took in all (walk, comparison, analysis, finishing)</param>
/// <param name="FilesFound">Book files the walk found (0 for an analysis and a test run)</param>
/// <param name="BooksAnalyzed">Books read and analyzed</param>
/// <param name="BytesRead">Size of the books analyzed</param>
/// <param name="Errors">Books that could not be read, and folders that could not be walked</param>
/// <param name="AnalysisSeconds">Of <paramref name="Seconds"/>, the analysis of books (what the settings change)</param>
/// <param name="CpuSeconds">Processor time the server used meanwhile (all its work, not only the scan's)</param>
/// <param name="Workers">Books analyzed at the same time</param>
/// <param name="DiskReads">Whole-file reads at the same time, 0: no limit (as many as <paramref name="Workers"/>)</param>
/// <param name="ReadKilobytes">Size of each read in KiB</param>
/// <param name="HashFiles">The library hashes files (the whole-file read computes the hash)</param>
/// <param name="Slowed">Readers used the server meanwhile (the scan ran fewer books at a time for a while) or an admin paused it: its speed says less</param>
/// <param name="TestId">The test this run belongs to, null for a scan</param>
/// <param name="TestStep">What the run of a test tried, one of <see cref="ScanTestSteps"/>; null for a scan</param>
public sealed record ScanHistoryEntry(
    long Id,
    string LibraryId,
    string Kind,
    string Outcome,
    DateTime StartedAt,
    double Seconds,
    int FilesFound,
    int BooksAnalyzed,
    long BytesRead,
    int Errors,
    double AnalysisSeconds,
    double CpuSeconds,
    int Workers,
    int DiskReads,
    int ReadKilobytes,
    bool HashFiles,
    bool Slowed,
    string? TestId = null,
    string? TestStep = null)
{
    /// <summary>Bytes per second of the analysis, null without analyzed books</summary>
    public double? BytesPerSecond => BooksAnalyzed > 0 && AnalysisSeconds > 0 ? Math.Round(BytesRead / AnalysisSeconds) : null;

    /// <summary>Books per second of the analysis, null without analyzed books</summary>
    public double? BooksPerSecond => BooksAnalyzed > 0 && AnalysisSeconds > 0 ? Math.Round(BooksAnalyzed / AnalysisSeconds, 2) : null;
}

/// <summary>What a run of a scan test tries (<see cref="ScanTestRun.Step"/>)</summary>
public static class ScanTestSteps
{
    /// <summary>The settings the library's scans use now (the baseline)</summary>
    public const string Current = "CURRENT";

    /// <summary>How many books the disk reads best at once: 1, 2, 4, 8, 16 books, each read and analyzed by its own worker</summary>
    public const string DiskReads = "DISK_READS";

    /// <summary>More workers than disk reads: the others analyze books already read while the disk reads the next</summary>
    public const string Workers = "WORKERS";

    /// <summary>Larger or smaller reads</summary>
    public const string ReadSize = "READ_SIZE";
}

/// <summary>States of a scan test (<see cref="ScanTest.State"/>)</summary>
public static class ScanTestStates
{
    /// <summary>Waits for the background tasks ahead of it</summary>
    public const string Queued = "QUEUED";
    public const string Running = "RUNNING";
    public const string Done = "DONE";
    public const string Cancelled = "CANCELLED";
    public const string Failed = "FAILED";
}

/// <summary>Why a scan test failed (<see cref="ScanTest.Problem"/>)</summary>
public static class ScanTestProblems
{
    /// <summary>The library has no analyzed books to read</summary>
    public const string NoBooks = "NO_BOOKS";

    /// <summary>The library's folder is not there</summary>
    public const string Unavailable = "UNAVAILABLE";

    /// <summary>The library was deleted</summary>
    public const string LibraryGone = "LIBRARY_GONE";

    /// <summary>Other background work came first or an admin paused it while the test ran (an identification test stops then; start it again)</summary>
    public const string Interrupted = "INTERRUPTED";

    /// <summary>Something unexpected went wrong (the server's log says what)</summary>
    public const string Error = "ERROR";
}

/// <summary>Settings of a scan: books analyzed at once, whole-file reads at once (0: no limit), read size in KiB</summary>
public sealed record ScanSettingValues(int Workers, int DiskReads, int ReadKilobytes);

/// <summary>One measured run of a scan test: the sample read and analyzed once with <paramref name="Settings"/></summary>
/// <param name="Step">One of <see cref="ScanTestSteps"/></param>
/// <param name="Settings">What it ran with</param>
/// <param name="Seconds">How long the sample took</param>
/// <param name="Books">Books of the sample done</param>
/// <param name="Bytes">Their size</param>
/// <param name="CpuSeconds">Processor time the server used meanwhile</param>
/// <param name="Slowed">Readers used the server, an admin paused the background work, or a conversion ran meanwhile: the result says less</param>
/// <param name="Reused">Not run again: the same settings were measured earlier in this test (the current settings, for example)</param>
/// <param name="KernelSeconds">The part of <paramref name="CpuSeconds"/> spent in the operating system (reading files, the file system) and not in the server's own code</param>
/// <param name="ReadSeconds">Time the books' whole-file reads took, added up over all books (with several workers more than <paramref name="Seconds"/>)</param>
/// <param name="AnalysisSeconds">Time the analyses took, added up over all books</param>
/// <param name="CoverSeconds">Time the covers took, added up over all books (reading the page, waiting for an image slot, decoding, encoding)</param>
public sealed record ScanTestRun(string Step, ScanSettingValues Settings, double Seconds, int Books, long Bytes, double CpuSeconds, bool Slowed, bool Reused = false,
    double KernelSeconds = 0, double ReadSeconds = 0, double AnalysisSeconds = 0, double CoverSeconds = 0)
{
    /// <summary>Bytes per second, null when nothing was read</summary>
    public double? BytesPerSecond => Seconds > 0 && Bytes > 0 ? Math.Round(Bytes / Seconds) : null;

    /// <summary>Books per second</summary>
    public double? BooksPerSecond => Seconds > 0 && Books > 0 ? Math.Round(Books / Seconds, 2) : null;
}

/// <summary>
/// A scan test of a library (docs/scan-speed.md): a sample of its books read and analyzed like a scan does, once per setting tried,
/// without changing the library; the settings to try are chosen from the measurements (more disk reads, workers or larger reads only
/// while each step makes the scan at least <see cref="MinGainPercent"/> % faster).
/// </summary>
/// <param name="Id">The test</param>
/// <param name="LibraryId">The library</param>
/// <param name="State">One of <see cref="ScanTestStates"/></param>
/// <param name="SampleSize">Books asked for</param>
/// <param name="Books">Books in the sample (fewer when the library has fewer analyzed books)</param>
/// <param name="SampleBytes">Their size</param>
/// <param name="QueuedAt">When it was asked for</param>
/// <param name="StartedAt">When it started reading, null while queued</param>
/// <param name="EndedAt">When it ended, null until then</param>
/// <param name="Current">The settings the library's scans use now</param>
/// <param name="Runs">The measured runs, in order</param>
/// <param name="Running">The settings being measured now, null when none</param>
/// <param name="RunningStep">What the running measurement tries</param>
/// <param name="RunningBooksDone">Books of the sample the running measurement has done</param>
/// <param name="Recommended">The fastest settings that each earned their place, once done; equal to <paramref name="Current"/> when no change is faster by <see cref="MinGainPercent"/> %</param>
/// <param name="GainPercent">How much faster <paramref name="Recommended"/> read the sample than <paramref name="Current"/> (0 when they are the same)</param>
/// <param name="CacheDropped">Each book was dropped from the operating system's file cache before every run (Linux); elsewhere a book read in an earlier run may come from memory and look faster</param>
/// <param name="Problem">Why it failed, one of <see cref="ScanTestProblems"/></param>
public sealed record ScanTest(
    string Id,
    string LibraryId,
    string State,
    int SampleSize,
    int Books,
    long SampleBytes,
    DateTime QueuedAt,
    DateTime? StartedAt,
    DateTime? EndedAt,
    ScanSettingValues Current,
    IReadOnlyList<ScanTestRun> Runs,
    ScanSettingValues? Running,
    string? RunningStep,
    int RunningBooksDone,
    ScanSettingValues? Recommended,
    double GainPercent,
    bool CacheDropped,
    string? Problem)
{
    /// <summary>How much faster a change must be to count (smaller differences are within what runs differ anyway)</summary>
    public const int MinGainPercent = 5;
}
