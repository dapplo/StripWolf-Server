namespace StripWolf.Server.Contracts.StripWolf;

/// <summary>Kinds of tracked library tasks (<see cref="ScanProgressDto.Kind"/>)</summary>
public static class ScanKinds
{
    /// <summary>A scan: walk the folder, compare with the database, analyze new and changed books</summary>
    public const string Scan = "SCAN";

    /// <summary>A deep scan: like a scan, then every book is analyzed again</summary>
    public const string DeepScan = "DEEP_SCAN";

    /// <summary>"Analyze" of a library: every book is analyzed again, no walk</summary>
    public const string Analyze = "ANALYZE";

    /// <summary>A scan of the folders the file watcher saw change (no full walk), then analysis of new and changed books</summary>
    public const string Changes = "CHANGES";
}

/// <summary>Phases of a tracked library task (<see cref="ScanProgressDto.Phase"/>), in this order</summary>
public static class ScanPhases
{
    /// <summary>Walking the library folder; <see cref="ScanProgressDto.FilesFound"/> grows, the work ahead is not known yet</summary>
    public const string Discovering = "DISCOVERING";

    /// <summary>Comparing the files found with the database (<see cref="ScanProgressDto.FilesCompared"/> of <see cref="ScanProgressDto.FilesFound"/>)</summary>
    public const string Comparing = "COMPARING";

    /// <summary>Analyzing new and changed books and generating their covers (<see cref="ScanProgressDto.BooksDone"/> of <see cref="ScanProgressDto.BooksTotal"/>)</summary>
    public const string Analyzing = "ANALYZING";

    /// <summary>Series metadata, collections, aggregates and the trash</summary>
    public const string Finishing = "FINISHING";

    /// <summary>Ended normally</summary>
    public const string Done = "DONE";

    /// <summary>Ended with an error (for example the library folder is missing)</summary>
    public const string Failed = "FAILED";

    /// <summary>Stopped by a server shutdown</summary>
    public const string Cancelled = "CANCELLED";
}

/// <summary>
/// The progress of one library scan or analysis: <c>GET /api/stripwolf/v1/tasks/progress</c> and the server-sent event
/// <c>StripWolfScanProgress</c> (admins). Running tasks and the last finished one per library are reported.
/// </summary>
/// <param name="LibraryId">The library</param>
/// <param name="Kind">One of <see cref="ScanKinds"/></param>
/// <param name="Phase">One of <see cref="ScanPhases"/></param>
/// <param name="Running">False once the task ended (<see cref="ScanPhases.Done"/>, <see cref="ScanPhases.Failed"/>, <see cref="ScanPhases.Cancelled"/>)</param>
/// <param name="FilesFound">Book files the walk found so far (all of them once discovery is over)</param>
/// <param name="FilesCompared">Book files compared with the database</param>
/// <param name="BooksTotal">Books to analyze; null while not known yet (before discovery ends)</param>
/// <param name="BooksDone">Books analyzed</param>
/// <param name="BooksAdded">New books</param>
/// <param name="BooksChanged">Books whose file changed (or came back)</param>
/// <param name="BooksDeleted">Books whose file is gone (their series still exists)</param>
/// <param name="SeriesDeleted">Series whose folder is gone</param>
/// <param name="Errors">Folders or files that could not be read, and books whose analysis ended in ERROR or UNSUPPORTED</param>
/// <param name="BytesDone">Bytes of the analyzed book files</param>
/// <param name="StartedAt">When the task started</param>
/// <param name="EndedAt">When it ended, null while running</param>
/// <param name="ElapsedSeconds">Seconds since the start (until the end once ended)</param>
/// <param name="BooksPerSecond">Analyzed books per second over the last 30 seconds; null when not measurable yet</param>
/// <param name="BytesPerSecond">Analyzed bytes per second over the same window</param>
/// <param name="EtaSeconds">Seconds until the analysis is done at the current speed; null when the total or the speed is not known</param>
/// <param name="Throttled">True while the analysis runs one book at a time because someone reads (docs/architecture.md, "Readers before background work")</param>
/// <param name="Workers">Books analyzed at the same time while nobody reads (StripWolf:ScanWorkers)</param>
public sealed record ScanProgressDto(
    string LibraryId,
    string Kind,
    string Phase,
    bool Running,
    int FilesFound,
    int FilesCompared,
    int? BooksTotal,
    int BooksDone,
    int BooksAdded,
    int BooksChanged,
    int BooksDeleted,
    int SeriesDeleted,
    int Errors,
    long BytesDone,
    DateTime StartedAt,
    DateTime? EndedAt,
    double ElapsedSeconds,
    double? BooksPerSecond,
    double? BytesPerSecond,
    double? EtaSeconds,
    bool Throttled,
    int Workers);

/// <summary><c>GET /api/stripwolf/v1/tasks/progress</c> (admins): library tasks with their progress, and the queues behind them</summary>
/// <param name="Scans">Running scans and analyses, and the last finished one per library (libraries the admin can see), running first</param>
/// <param name="TasksPending">Background tasks queued or running (all kinds, the number of <c>TaskQueueStatus</c>)</param>
/// <param name="ConversionsWaiting">Conversions to CBZ waiting (details: <c>GET conversions</c>)</param>
/// <param name="ConversionRunning">A conversion is running</param>
public sealed record TasksProgressDto(IReadOnlyList<ScanProgressDto> Scans, int TasksPending, int ConversionsWaiting, bool ConversionRunning);

/// <summary>StripWolf's own server-sent events on Komga's stream (Komga clients ignore names they do not know)</summary>
public static class StripWolfSseEventNames
{
    /// <summary>Data: <see cref="ScanProgressDto"/>; admins only, about once a second while a scan runs and once when it ends</summary>
    public const string ScanProgress = "StripWolfScanProgress";
}
