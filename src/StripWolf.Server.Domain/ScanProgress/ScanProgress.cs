namespace StripWolf.Server.Domain;

/// <summary>Kinds of tracked library tasks (<see cref="ScanProgressInfo.Kind"/>)</summary>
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

    /// <summary>A run of a scan test (docs/scan-speed.md): a sample of books read and analyzed without changing the library</summary>
    public const string Test = "TEST";

    /// <summary>
    /// Reading barcodes only (<see cref="ScanProgressInfo.BarcodesTotal"/>): books left from before, when no scan of the library was
    /// tracked since the server started; otherwise the barcodes count for the library's last scan
    /// </summary>
    public const string Barcodes = "BARCODES";

    /// <summary>
    /// Reading imprint pages by OCR only (<see cref="ScanProgressInfo.OcrTotal"/>), like <see cref="Barcodes"/>: books left from before,
    /// when no task of the library was tracked since the server started
    /// </summary>
    public const string Ocr = "OCR";

    /// <summary>
    /// Only a catch-up task of the library (<see cref="ScanProgressInfo.Maintenance"/>: repeated pages or ACBF panels), when no other task of
    /// the library was tracked since the server started
    /// </summary>
    public const string Maintenance = "MAINTENANCE";
}

/// <summary>
/// The catch-up tasks shown in <see cref="ScanProgressInfo.Maintenance"/>: they run at the lowest priority for books analyzed before the
/// server stored what they read (a scan stores it for new books)
/// </summary>
public static class MaintenanceTasks
{
    /// <summary>Reading the page checksums (CRC-32) from the archives' entry lists, for the repeated pages</summary>
    public const string PageChecksums = "PAGE_CHECKSUMS";

    /// <summary>Hashing the pages whose checksum and size repeat in other books (the repeated pages)</summary>
    public const string PageHashes = "PAGE_HASHES";

    /// <summary>Reading the ACBF panels of the books</summary>
    public const string Panels = "PANELS";

    /// <summary>Writing the books' details into their files (docs/comicinfo.md, "Writing details into the files")</summary>
    public const string FileDetails = "FILE_DETAILS";

    /// <summary>Cropping the covers of wrap-around scans made before the automatic crop to their front cover (landscape albums are looked at and stay whole)</summary>
    public const string WideCovers = "WIDE_COVERS";

    /// <summary>Making covers again whose book has another cover page now (a page in front of the cover is skipped, or no longer)</summary>
    public const string OutdatedCovers = "OUTDATED_COVERS";

    /// <summary>Reading the files again that an admin asked for with "Check all again" on the ignored files (normal priority, not the lowest)</summary>
    public const string CheckAgain = "CHECK_AGAIN";

    /// <summary>Giving the CBZs that older versions stored as <c>Book.pdf.cbz</c> their plain name (<c>Book.cbz</c>), once after the update</summary>
    public const string PlainNames = "PLAIN_NAMES";

    /// <summary>Replacing the originals of converted books with their CBZs, because an admin asked for it</summary>
    public const string ReplaceOriginals = "REPLACE_ORIGINALS";

    /// <summary>Moving the books in the write folder into the library's root, because an admin asked for it</summary>
    public const string MoveIntoLibrary = "MOVE_INTO_LIBRARY";

    /// <summary>Moving series folders where the library's structure wants them, or back, because an admin asked for it</summary>
    public const string ArrangeFiles = "ARRANGE_FILES";
}

/// <summary>Phases of a tracked library task (<see cref="ScanProgressInfo.Phase"/>), in this order</summary>
public static class ScanPhases
{
    /// <summary>Walking the library folder; <see cref="ScanProgressInfo.FilesFound"/> grows, the work ahead is not known yet</summary>
    public const string Discovering = "DISCOVERING";

    /// <summary>Comparing the files found with the database (<see cref="ScanProgressInfo.FilesCompared"/> of <see cref="ScanProgressInfo.FilesFound"/>)</summary>
    public const string Comparing = "COMPARING";

    /// <summary>Analyzing new and changed books and generating their covers (<see cref="ScanProgressInfo.BooksDone"/> of <see cref="ScanProgressInfo.BooksTotal"/>)</summary>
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
/// <param name="BooksIgnored">Books this task analyzed that are now out of the catalogue (text books, files an admin ignored; see the ignored files list)</param>
/// <param name="ConversionsWaiting">Conversions to CBZ of this library queued after this task (and those still waiting from before) that wait</param>
/// <param name="ConversionsRunning">Of those, running now (0 or 1: one conversion runs at a time)</param>
/// <param name="ConversionsDone">Of those, converted</param>
/// <param name="ConversionsFailed">Of those, failed (details and retry: <c>GET conversions</c>)</param>
/// <param name="BarcodesTotal">The library's books whose last page the ISBN barcode search reads (library option <c>importBarcodeIsbn</c>):
/// searched already, also by earlier tasks, plus still to search, from the stored results (a rescan or a moved file keeps them, a deleted
/// book leaves, a new one adds); null when the search did not run or report since this task started</param>
/// <param name="BarcodesDone">Of those, searched</param>
/// <param name="BarcodesFound">Of those, the books whose ISBN came from their barcode</param>
public sealed record ScanProgressInfo(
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
    int Workers,
    int BooksIgnored = 0,
    int ConversionsWaiting = 0,
    int ConversionsRunning = 0,
    int ConversionsDone = 0,
    int ConversionsFailed = 0,
    int? BarcodesTotal = null,
    int BarcodesDone = 0,
    int BarcodesFound = 0)
{
    /// <summary>The book being converted now (counted for this task), null when none is</summary>
    public string? ConversionBook { get; init; }

    /// <summary>Pages of <see cref="ConversionBook"/> written so far</summary>
    public int ConversionPagesDone { get; init; }

    /// <summary>Pages of <see cref="ConversionBook"/>, 0 until known</summary>
    public int ConversionPagesTotal { get; init; }

    /// <summary>Seconds from the first conversion counted here until the last one ended (or now while some wait or run); null before one started</summary>
    public double? ConversionsElapsedSeconds { get; init; }

    /// <summary>Average seconds one converted book took; null before the first was converted</summary>
    public double? ConversionSecondsPerBook { get; init; }

    /// <summary>Seconds until the waiting and running conversions are done at that average; null when not known or nothing is left</summary>
    public double? ConversionsEtaSeconds { get; init; }

    /// <summary>
    /// The library's books whose imprint pages the OCR search reads (library option <c>importOcrIsbn</c>), counted like
    /// <c>BarcodesTotal</c>: searched already plus still to search; null when the search did not run or report since this task started
    /// </summary>
    public int? OcrTotal { get; init; }

    /// <summary>Of <see cref="OcrTotal"/>, searched</summary>
    public int OcrDone { get; init; }

    /// <summary>Of <see cref="OcrTotal"/>, the books whose ISBN came from their imprint page</summary>
    public int OcrFound { get; init; }

    /// <summary>
    /// The catch-up task of the library that runs now (<see cref="MaintenanceTasks"/>), null when none runs: it has no other progress
    /// and can take hours on a large library, so it is shown
    /// </summary>
    public string? Maintenance { get; init; }

    /// <summary>Of <see cref="MaintenanceTotal"/>, done</summary>
    public int MaintenanceDone { get; init; }

    /// <summary>The books (pages are hashed per book) the <see cref="Maintenance"/> task has to go through, done ones included</summary>
    public int? MaintenanceTotal { get; init; }

    /// <summary>
    /// While <c>Throttled</c>: how the latest reader signed in: <c>browser</c> (a browser session), <c>apiKey</c> (an API key, as
    /// the StripWolf app uses), <c>basic</c> (user name and password, as Komga apps use) or <c>anonymous</c>; null when not throttled
    /// or not known
    /// </summary>
    public string? ThrottledByClient { get; init; }

    /// <summary>While <c>Throttled</c>: the latest reader's e-mail, null when not signed in or not throttled</summary>
    public string? ThrottledByUser { get; init; }

    /// <summary>While <c>Throttled</c>: the first product of the latest reader's <c>User-Agent</c> (null for browsers)</summary>
    public string? ThrottledByAgent { get; init; }

    /// <summary>While <c>Throttled</c>: the latest reader's request, method and path without the query (shortened to 160 characters)</summary>
    public string? ThrottledByRequest { get; init; }

    /// <summary>While <c>Throttled</c>: the latest reader's IP address (behind a reverse proxy the proxy's, unless forwarded headers are on)</summary>
    public string? ThrottledByAddress { get; init; }

    /// <summary>Of <see cref="OcrDone"/>, the books without an ISBN that got an issue UPC (with its add-on) from the OCR (docs/ocr.md, "Finding UPCs")</summary>
    public int OcrUpcs { get; init; }

    /// <summary>Of the books searched for a barcode, those without an ISBN whose barcode is an issue UPC (with its add-on)</summary>
    public int BarcodesUpcs { get; init; }

    /// <summary>
    /// Seconds until the <see cref="Maintenance"/> task is done at its speed since it started or resumed; null until it has gone
    /// through a few books
    /// </summary>
    public double? MaintenanceEtaSeconds { get; init; }
}

/// <summary><c>GET /api/stripwolf/v1/tasks/progress</c> (admins): library tasks with their progress, and the queues behind them</summary>
/// <param name="Scans">Running scans and analyses, and the last finished one per library (libraries the admin can see), running first</param>
/// <param name="TasksPending">Background tasks queued or running (all kinds, the number of <c>TaskQueueStatus</c>)</param>
/// <param name="ConversionsWaiting">Conversions to CBZ waiting (details: <c>GET conversions</c>)</param>
/// <param name="ConversionRunning">A conversion is running</param>
/// <param name="Libraries">Conversion and ignored-file counts per library the admin can see (only with <c>?libraries=true</c>, else null)</param>
public sealed record TasksProgress(IReadOnlyList<ScanProgressInfo> Scans, int TasksPending, int ConversionsWaiting, bool ConversionRunning,
    IReadOnlyList<LibraryCounts>? Libraries = null)
{
    /// <summary>
    /// Set while an admin paused the scans, imports and conversions (<c>POST tasks/pause</c>): when they paused. Queued work waits and
    /// running work stops before its next book until <c>POST tasks/resume</c>; reading is not paused. Null while they run.
    /// </summary>
    public DateTime? BackgroundPausedSince { get; init; }

    /// <summary>
    /// What the temperature guard does now (<c>level</c> <c>SLOW</c> or <c>PAUSED</c> while the server runs warm or hot, see
    /// <c>GET admin/server</c>); null in a setup without one
    /// </summary>
    public HeatState? Heat { get; init; }

    /// <summary>
    /// The background tasks of the server's queue, running first, then the waiting ones in the order they would run (only with
    /// <c>?libraries=true</c>, else null): what <c>tasksPending</c> counts, so an admin can see what the server is busy with. Tasks of
    /// libraries the admin cannot see are left out.
    /// </summary>
    public IReadOnlyList<BackgroundTaskInfo>? Tasks { get; init; }
}

/// <summary>One background task of the queue (<c>tasks</c> of <c>GET tasks/progress?libraries=true</c>)</summary>
/// <param name="Type">The task's type, the names of the <c>TaskQueueStatus</c> event (<c>ScanLibrary</c>, <c>HashBooks</c>,
/// <c>ReadBarcodes</c>, <c>ReadIsbnText</c>, <c>LookupIsbn</c>, ...)</param>
/// <param name="LibraryId">The library it works on; null for a task of the whole server</param>
/// <param name="Running">Taken by a worker lane (see <c>Paused</c> for one that waits for an admin's resume); false while it waits in the queue</param>
/// <param name="Paused">Taken by a worker lane, but held by an admin's pause: nothing of it runs until the resume (a running task
/// is held once its current book is done)</param>
/// <param name="WaitingFor">Taken by a worker lane, but nothing of it runs until this other work is done: <c>CONVERSIONS</c> (the barcode
/// and text searches give way to the conversions to CBZ, which read the same disks); else null</param>
public sealed record BackgroundTaskInfo(string Type, string? LibraryId, bool Running, bool Paused = false, string? WaitingFor = null)
{
    /// <summary><see cref="WaitingFor"/>: the conversions to CBZ</summary>
    public const string Conversions = "CONVERSIONS";
}

/// <summary>
/// Totals of one library for the admin's library list (<c>GET tasks/progress?libraries=true</c>), whether a scan runs or not: its
/// conversions to CBZ (the queue in memory, and how many of the books the server converts have a current CBZ) and its entries on the
/// ignored files list
/// </summary>
/// <param name="ConversionsWaiting">Conversions of this library's books waiting (any kind: after a scan, ahead of time, requested)</param>
/// <param name="ConversionsRunning">Running now (0 or 1)</param>
/// <param name="ConversionsFailed">Recent failures (the failure list of <c>GET conversions</c>, in memory, cleared by a retry or a restart)</param>
/// <param name="Convertible">Books the server converts to CBZ with the library's options: comic PDFs and EPUBs, solid RAR/7z archives with
/// <c>convertSolidArchives</c>, text PDFs with <c>convertTextBooks</c> (and <c>includeTextBooks</c> for the cache); not superseded by an upload</param>
/// <param name="Converted">Of those, the books with a CBZ of their current file (a library conversion stored as a book, or a CBZ in the converted cache)</param>
/// <param name="NotPreConverted">Books not converted ahead of time because the pinned share of the converted cache is full</param>
/// <param name="Ignored">Files kept out of the catalogue (text books, ignored by an admin)</param>
/// <param name="NeedsALook">Unclassified PDFs/EPUBs nobody decided about yet</param>
/// <param name="Failed">Unreadable, damaged, encrypted and unsupported files nobody decided about yet</param>
/// <param name="ConversionsStartAfter">Set while the library's conversions are not queued yet because other work of the scan comes
/// first: one of <see cref="ConversionStartsAfter"/>; null otherwise</param>
public sealed record LibraryCounts(
    string LibraryId,
    int ConversionsWaiting,
    int ConversionsRunning,
    int ConversionsFailed,
    int Convertible,
    int Converted,
    int NotPreConverted,
    int Ignored,
    int NeedsALook,
    int Failed,
    string? ConversionsStartAfter = null);

/// <summary>Values of <see cref="LibraryCounts.ConversionsStartAfter"/></summary>
public static class ConversionStartsAfter
{
    /// <summary>The library's files are hashed first (library option <c>hashFiles</c>; it reads every file in full)</summary>
    public const string Hashing = "HASHING";

    /// <summary>Other background tasks run first (scans or analyses of this or other libraries)</summary>
    public const string Tasks = "TASKS";
}

/// <summary>StripWolf's own server-sent events on Komga's stream (Komga clients ignore names they do not know)</summary>
public static class StripWolfSseEventNames
{
    /// <summary>Data: <see cref="ScanProgressInfo"/>; admins only, about once a second while a scan runs and once when it ends</summary>
    public const string ScanProgress = "StripWolfScanProgress";
}
