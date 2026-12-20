namespace StripWolf.Server.Contracts.Admin;

/// <summary>How a finished scan or test run ended (<see cref="ScanHistoryEntryDto.Outcome"/>)</summary>
public static class ScanOutcomes
{
    public const string Done = "DONE";
    public const string Cancelled = "CANCELLED";
    public const string Failed = "FAILED";
}

/// <summary>
/// One finished scan or analysis of a library, or one run of a scan test, with the settings it ran with
/// (<c>GET /api/stripwolf/v1/libraries/{id}/scan-history</c>, docs/scan-speed.md)
/// </summary>
/// <param name="Id">Grows with every entry</param>
/// <param name="LibraryId">The library</param>
/// <param name="Kind">One of <see cref="ScanKinds"/>; <see cref="ScanKinds.Test"/> for a run of a test</param>
/// <param name="Outcome">One of <see cref="ScanOutcomes"/></param>
/// <param name="StartedAt">When it started (UTC)</param>
/// <param name="Seconds">How long it took in all (walk, comparison, analysis, finishing)</param>
/// <param name="FilesFound">Book files the walk found (0 for an analysis and a test run)</param>
/// <param name="BooksAnalyzed">Books read and analyzed</param>
/// <param name="BytesRead">Size of the books analyzed</param>
/// <param name="Errors">Books that could not be read, and folders that could not be walked</param>
/// <param name="AnalysisSeconds">Of <paramref name="Seconds"/>, the analysis of books (what the settings change)</param>
/// <param name="CpuSeconds">Processor time the server used meanwhile (all its work)</param>
/// <param name="Workers">Books analyzed at the same time</param>
/// <param name="DiskReads">Whole-file reads at the same time, 0: no limit</param>
/// <param name="ReadKilobytes">Size of each read in KiB</param>
/// <param name="HashFiles">The library hashes files</param>
/// <param name="Slowed">Readers used the server meanwhile or an admin paused it: its speed says less</param>
/// <param name="TestId">The test this run belongs to, null for a scan</param>
/// <param name="TestStep">What the run of a test tried, one of <see cref="ScanTestSteps"/></param>
/// <param name="BytesPerSecond">Bytes per second of the analysis, null without analyzed books</param>
/// <param name="BooksPerSecond">Books per second of the analysis</param>
public sealed record ScanHistoryEntryDto(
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
    string? TestId,
    string? TestStep,
    double? BytesPerSecond,
    double? BooksPerSecond);

/// <summary>What a run of a scan test tries (<see cref="ScanTestRunDto.Step"/>)</summary>
public static class ScanTestSteps
{
    /// <summary>The settings the library's scans use now (the baseline)</summary>
    public const string Current = "CURRENT";

    /// <summary>How many books the disk reads best at once (1, 2, 4, 8, 16, each with its own worker)</summary>
    public const string DiskReads = "DISK_READS";

    /// <summary>More workers than disk reads</summary>
    public const string Workers = "WORKERS";

    /// <summary>Larger or smaller reads</summary>
    public const string ReadSize = "READ_SIZE";
}

/// <summary>States of a scan test (<see cref="ScanTestDto.State"/>)</summary>
public static class ScanTestStates
{
    public const string Queued = "QUEUED";
    public const string Running = "RUNNING";
    public const string Done = "DONE";
    public const string Cancelled = "CANCELLED";
    public const string Failed = "FAILED";
}

/// <summary>Why a scan test failed (<see cref="ScanTestDto.Problem"/>)</summary>
public static class ScanTestProblems
{
    /// <summary>The library has no analyzed books to read</summary>
    public const string NoBooks = "NO_BOOKS";

    /// <summary>The library's folder is not there</summary>
    public const string Unavailable = "UNAVAILABLE";

    /// <summary>The library was deleted</summary>
    public const string LibraryGone = "LIBRARY_GONE";

    /// <summary>Other background work came first or an admin paused it while the test ran (an identification test stops then)</summary>
    public const string Interrupted = "INTERRUPTED";

    /// <summary>Something unexpected went wrong (the server's log says what)</summary>
    public const string Error = "ERROR";
}

/// <summary>
/// Settings of a scan, as the library fields <c>scanWorkers</c>, <c>scanDiskReads</c> and <c>scanReadKilobytes</c> take them
/// </summary>
/// <param name="Workers">Books analyzed at the same time</param>
/// <param name="DiskReads">Whole-file reads at the same time, 0: no limit</param>
/// <param name="ReadKilobytes">Size of each read in KiB</param>
public sealed record ScanSettingValuesDto(int Workers, int DiskReads, int ReadKilobytes);

/// <summary>One measured run of a scan test: the sample read and analyzed once with <paramref name="Settings"/></summary>
/// <param name="Step">One of <see cref="ScanTestSteps"/></param>
/// <param name="Settings">What it ran with</param>
/// <param name="Seconds">How long the sample took</param>
/// <param name="Books">Books of the sample done</param>
/// <param name="Bytes">Their size</param>
/// <param name="CpuSeconds">Processor time the server used meanwhile</param>
/// <param name="Slowed">Readers used the server, an admin paused the background work, or a conversion ran meanwhile</param>
/// <param name="Reused">Not run again: the same settings were measured earlier in this test</param>
/// <param name="BytesPerSecond">Bytes per second</param>
/// <param name="BooksPerSecond">Books per second</param>
/// <param name="KernelSeconds">The part of <paramref name="CpuSeconds"/> spent in the operating system (reading files, the file system), not in the server's own code</param>
/// <param name="ReadSeconds">Time the books' whole-file reads took, added up over all books (with several workers more than <paramref name="Seconds"/>)</param>
/// <param name="AnalysisSeconds">Time the analyses took, added up over all books</param>
/// <param name="CoverSeconds">Time the covers took, added up over all books</param>
public sealed record ScanTestRunDto(string Step, ScanSettingValuesDto Settings, double Seconds, int Books, long Bytes, double CpuSeconds, bool Slowed,
    bool Reused, double? BytesPerSecond, double? BooksPerSecond, double KernelSeconds = 0, double ReadSeconds = 0, double AnalysisSeconds = 0,
    double CoverSeconds = 0);

/// <summary>
/// A scan test of a library (<c>GET</c>, <c>POST</c> and <c>DELETE /api/stripwolf/v1/libraries/{id}/scan-test</c>, docs/scan-speed.md)
/// </summary>
/// <param name="Id">The test</param>
/// <param name="LibraryId">The library</param>
/// <param name="State">One of <see cref="ScanTestStates"/></param>
/// <param name="SampleSize">Books asked for</param>
/// <param name="Books">Books in the sample</param>
/// <param name="SampleBytes">Their size</param>
/// <param name="QueuedAt">When it was asked for</param>
/// <param name="StartedAt">When it started reading</param>
/// <param name="EndedAt">When it ended</param>
/// <param name="Current">The settings the library's scans use now</param>
/// <param name="Runs">The measured runs, in order</param>
/// <param name="Running">The settings being measured now</param>
/// <param name="RunningStep">What the running measurement tries</param>
/// <param name="RunningBooksDone">Books of the sample the running measurement has done</param>
/// <param name="Recommended">Once done: the settings to use (equal to <paramref name="Current"/> when no change was faster by 5 %)</param>
/// <param name="GainPercent">How much faster <paramref name="Recommended"/> read the sample than <paramref name="Current"/></param>
/// <param name="CacheDropped">Books were dropped from the operating system's file cache before every run (Linux only)</param>
/// <param name="Problem">Why it failed, one of <see cref="ScanTestProblems"/></param>
public sealed record ScanTestDto(
    string Id,
    string LibraryId,
    string State,
    int SampleSize,
    int Books,
    long SampleBytes,
    DateTime QueuedAt,
    DateTime? StartedAt,
    DateTime? EndedAt,
    ScanSettingValuesDto Current,
    IReadOnlyList<ScanTestRunDto> Runs,
    ScanSettingValuesDto? Running,
    string? RunningStep,
    int RunningBooksDone,
    ScanSettingValuesDto? Recommended,
    double GainPercent,
    bool CacheDropped,
    string? Problem);

/// <summary>Body of <c>POST /api/stripwolf/v1/libraries/{id}/scan-test</c></summary>
/// <param name="SampleSize">Books to read in every run (5 to 1,000; default 100)</param>
public sealed record ScanTestRequestDto(int? SampleSize = null);

/// <summary>
/// Body of <c>POST /api/stripwolf/v1/admin/libraries/scan-test</c>: a scan test of a library that is not created yet, with the
/// settings of the new-library form (only the folders, formats, excluded folders and scan settings matter; the name may be empty)
/// </summary>
/// <param name="Library">The library as it would be created</param>
/// <param name="SampleSize">Books to read in every run (5 to 1,000; default 100)</param>
public sealed record NewLibraryScanTestRequestDto(LibraryCreationDto Library, int? SampleSize = null);
