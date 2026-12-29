namespace StripWolf.Server.Domain;

/// <summary>
/// <c>GET /api/stripwolf/v1/capabilities</c>: lets a client detect this server, its optional features and its limits.
/// </summary>
/// <param name="Server">Always <c>StripWolf</c></param>
/// <param name="Version">The server version (same as <c>actuator/info</c>)</param>
/// <param name="Api">The StripWolf extension API version (1)</param>
/// <param name="Features">Feature flags, see <see cref="StripWolfFeatures"/></param>
/// <param name="Limits">Bounds of the batch endpoints</param>
/// <param name="Uploads">What the caller may upload (feature <c>uploads</c>)</param>
/// <param name="PublicUrl">The server's public address (StripWolf:PublicUrl) when configured, else null</param>
/// <param name="HomeKeyHash">SHA-256 of the public key (SubjectPublicKeyInfo, 64 lowercase hex characters) with which the server answers
/// TLS on its plain HTTP addresses: a client that has it from the public address can check that a home address is this server before
/// it sends its credentials there. Null when the server does not (an HTTPS address is configured), or is older</param>
public sealed record ServerCapabilities(string Server, string Version, int Api, IReadOnlyList<string> Features, CapabilitiesLimits Limits, UploadCapabilities? Uploads = null,
    string? PublicUrl = null, string? HomeKeyHash = null);

/// <summary>Bounds of the StripWolf endpoints (requests beyond them are answered 400)</summary>
/// <param name="SyncDefaultLimit">Entities per <c>sync</c> page when <c>limit</c> is absent</param>
/// <param name="SyncMaxLimit">Largest accepted <c>limit</c> of <c>sync</c> (larger values are capped)</param>
/// <param name="ThumbnailBatchMaxItems">Items per <c>POST thumbnails</c></param>
/// <param name="ReadProgressBatchMaxItems">Items per <c>PUT read-progress</c></param>
/// <param name="ThumbnailUploadMaxBytes">Size limit of an uploaded poster (<c>POST /api/v1/.../thumbnails</c>)</param>
public sealed record CapabilitiesLimits(int SyncDefaultLimit, int SyncMaxLimit, int ThumbnailBatchMaxItems, int ReadProgressBatchMaxItems, long ThumbnailUploadMaxBytes);

/// <summary>Feature flags of <see cref="ServerCapabilities"/></summary>
public static class StripWolfFeatures
{
    public const string Sync = "sync";
    public const string LibrarySeries = "librarySeries";
    public const string ThumbnailBatch = "thumbnailBatch";
    public const string ReadProgressBatch = "readProgressBatch";

    /// <summary>The books of a series as compact rows: <c>GET series/{id}/books</c></summary>
    public const string SeriesBooks = "seriesBooks";

    /// <summary>Resumable uploads, replacing and deleting files of writable libraries (docs/stripwolf-api.md, "Uploads")</summary>
    public const string Uploads = "uploads";

    /// <summary>PDF and comic EPUB pages are served by the server (rendered or extracted), like archive pages</summary>
    public const string PdfPages = "pdfPages";

    /// <summary>PDFs and comic EPUBs as CBZ: <c>GET books/{id}/file?format=cbz</c>, <c>GET</c>/<c>POST books/{id}/conversion</c></summary>
    public const string CbzConversion = "cbzConversion";

    /// <summary>Connecting an app with a one-time code (QR code): <c>pairing</c>, <c>pairing/redeem</c></summary>
    public const string Pairing = "pairing";

    /// <summary>Totals per library (series, books, pages, file size, the caller's reading): <c>GET libraries/stats</c></summary>
    public const string LibraryStats = "libraryStats";

    /// <summary>Groups of books that are the same comic (identical files, same ISBN): <c>GET duplicates</c></summary>
    public const string Duplicates = "duplicates";

    /// <summary>
    /// ISBNs read from the barcode on a book's last page (library option <c>importBarcodeIsbn</c>), with <c>metadata.isbnSource</c>
    /// telling where a book's ISBN came from
    /// </summary>
    public const string BarcodeIsbn = "barcodeIsbn";

    /// <summary>
    /// Empty book metadata filled from online catalogues by ISBN (library option <c>lookupIsbnMetadata</c>), and
    /// <c>POST books/{id}/isbn-lookup</c> to look up one book now
    /// </summary>
    public const string IsbnLookup = "isbnLookup";

    /// <summary>The sync source API (<c>sync-source</c>): another server copies the books of shared libraries (docs/remote-sync.md)</summary>
    public const string ServerSync = "serverSync";

    /// <summary>Import folders (<c>imports</c>, admins only): new files put into a library's import folder are identified and placed into its write folder (docs/imports.md)</summary>
    public const string Imports = "imports";

    /// <summary>
    /// ISBNs read by text recognition (OCR) on a book's imprint page (library option <c>importOcrIsbn</c>), with
    /// <c>metadata.isbnSource</c> <c>OCR</c>; only listed when this server can run OCR (models and ONNX Runtime for its platform)
    /// </summary>
    public const string OcrIsbn = "ocrIsbn";

    /// <summary>Shelves (<c>GET shelves</c>, <c>users/{id}/shelves</c>): named rules over series labels that users can be limited to</summary>
    public const string Shelves = "shelves";

    /// <summary>
    /// Repeated pages (library option <c>hashPages</c>): a page an admin marked carries <c>skip: true</c> in <c>books/{id}/pages</c>
    /// and readers leave it out; <c>page-hashes</c> lists and decides them (admins)
    /// </summary>
    public const string RepeatedPages = "repeatedPages";

    /// <summary><c>POST uploads/check</c>: the books the caller sees that an upload would duplicate (the same file, ISBN or barcode number)</summary>
    public const string UploadCheck = "uploadCheck";

    /// <summary>
    /// Chosen covers (docs/stripwolf-api.md, "Covers"): <c>books/{id}/cover</c> (the cover page and the part of it the cover shows) and
    /// <c>series/{id}/cover</c> (the book whose cover a series shows); changing them needs an admin
    /// </summary>
    public const string Covers = "covers";

    /// <summary>
    /// The recent lists per user (docs/stripwolf-api.md, "Recent lists"): <c>books/new</c>, and <c>recent/seen</c> with which a user
    /// marks <c>books/new</c>, <c>series/new</c> and <c>series/updated</c> as seen
    /// </summary>
    public const string RecentLists = "recentLists";

    /// <summary>The caller's own bookmarks on pages (docs/stripwolf-api.md, "Page bookmarks"), also in <c>sync</c></summary>
    public const string PageBookmarks = "pageBookmarks";

    /// <summary>What the caller still wants to read and the series they set aside (docs/stripwolf-api.md, "Want to read and set aside")</summary>
    public const string ReadingMarks = "readingMarks";

    /// <summary>What the caller read and when (docs/stripwolf-api.md, "Reading history")</summary>
    public const string ReadingHistory = "readingHistory";

    /// <summary>The series and book lists as compact rows: <c>books/list/rows</c>, <c>series/new/rows</c>, ... (docs/stripwolf-api.md, "List rows")</summary>
    public const string ListRows = "listRows";
}

/// <summary>
/// Answer of <c>POST /api/stripwolf/v1/books/{id}/isbn-lookup</c> (docs/stripwolf-api.md, "ISBN lookup")
/// </summary>
/// <param name="Result"><c>APPLIED</c> (a catalogue knew the ISBN; <paramref name="Fields"/> lists what was filled, possibly nothing),
/// <c>NONE</c> (no catalogue knew it), <c>FAILED</c> (a catalogue could not be asked; tried again later), or null when the book has no ISBN</param>
/// <param name="Fields">The filled fields: <c>title</c>, <c>summary</c>, <c>number</c>, <c>releaseDate</c>, <c>authors</c>, <c>links</c>,
/// <c>seriesPublisher</c>, <c>seriesLanguage</c></param>
/// <param name="Sources">The catalogues that knew the ISBN: <c>DNB</c>, <c>BNF</c>, <c>KB</c>, <c>LOC</c>, <c>OPENLIBRARY</c>, <c>GOOGLEBOOKS</c></param>
/// <param name="FieldSources">The catalogue each filled field came from (<c>{"title": "DNB", "summary": "GOOGLEBOOKS"}</c>; links: several joined by <c>+</c>)</param>
public sealed record IsbnLookupResult(string? Result, IReadOnlyList<string> Fields, IReadOnlyList<string> Sources, IReadOnlyDictionary<string, string>? FieldSources = null)
{
    /// <summary>The catalogues that could not be asked (why a result is <c>PARTIAL</c> or <c>FAILED</c>)</summary>
    public IReadOnlyList<IsbnUnavailableCatalogue> Unavailable { get; init; } = [];
}

/// <summary><c>GET /api/stripwolf/v1/books/{id}/isbn-lookup</c>: the book's last ISBN lookup (admins), docs/stripwolf-api.md</summary>
/// <param name="Isbn">The ISBN looked up</param>
/// <param name="Result"><c>APPLIED</c>, <c>NONE</c> or <c>FAILED</c> (see <see cref="IsbnLookupResult"/>)</param>
/// <param name="LookedUpDate">When</param>
/// <param name="Fields">The fields it filled, each with the catalogues it came from (none for lookups from before sources were kept)</param>
public sealed record BookIsbnLookup(string Isbn, string Result, DateTime LookedUpDate, IReadOnlyList<IsbnFilledField> Fields)
{
    /// <summary>The catalogues that cannot be asked about this ISBN now (why the result is <c>PARTIAL</c> or <c>FAILED</c>)</summary>
    public IReadOnlyList<IsbnUnavailableCatalogue> Unavailable { get; init; } = [];
}

/// <summary>A catalogue an ISBN lookup could not ask: <c>RATE_LIMITED</c> until <paramref name="Until"/>, or <c>FAILED</c> (<paramref name="Problem"/>)</summary>
public sealed record IsbnUnavailableCatalogue(string Source, string Reason, string? Problem, DateTimeOffset? Until);

/// <summary>A field an ISBN lookup filled (<c>title</c>, <c>summary</c>, ...) and the catalogues it came from</summary>
public sealed record IsbnFilledField(string Field, IReadOnlyList<string> Sources);

/// <summary>
/// <c>GET /api/stripwolf/v1/isbn-lookup/catalogues</c>: how each online catalogue in use has answered since the server started
/// (admins), docs/isbn-lookup.md "Catalogue health"
/// </summary>
/// <param name="Source">The catalogue (<c>DNB</c>, <c>BNF</c>, <c>KB</c>, <c>LOC</c>, <c>OPENLIBRARY</c>, <c>GOOGLEBOOKS</c>)</param>
/// <param name="Prefixes">The ISBN prefixes whose lists ask it (<c>978-3</c>; <c>*</c>: every other ISBN)</param>
/// <param name="Status"><c>OK</c>, <c>NOT_ASKED</c> (not asked since the start), <c>RATE_LIMITED</c> (asked us to wait, see
/// <paramref name="BlockedUntil"/>), <c>FAILING</c> (the last answers failed), <c>UNREADABLE</c> (the last answer could not be read:
/// its interface may have changed), <c>NOTHING_FOUND</c> (asked often, never found anything: worth a look)</param>
/// <param name="ProblemsInARow">Failed or unreadable answers since the last good one</param>
public sealed record IsbnCatalogue(
    string Source,
    IReadOnlyList<string> Prefixes,
    string Status,
    int Asked,
    int Found,
    int NotFound,
    int Failed,
    int Unreadable,
    int RateLimited,
    int ProblemsInARow,
    DateTimeOffset? LastAskedDate,
    DateTimeOffset? LastFoundDate,
    DateTimeOffset? LastProblemDate,
    string? LastProblem,
    DateTimeOffset? BlockedUntil);

/// <summary>
/// <c>GET /api/stripwolf/v1/sync</c>. Without <c>since</c> (or with <c>continuation</c>) one page of a full pass over everything the
/// caller can see (<see cref="Full"/> true); with <c>since</c> what changed after that cursor. When <see cref="Resync"/> is true (the
/// cursor is older than the retained change log, or the caller's access changed) the lists are empty: drop local state and start a
/// full pass. When <see cref="HasMore"/> is true, call again at once (with <see cref="Continuation"/> in a full pass, otherwise with
/// <c>since</c> = <see cref="Cursor"/>). See docs/stripwolf-api.md.
/// </summary>
public sealed record SyncResult
{
    public long Cursor { get; init; }
    public bool HasMore { get; init; }
    public bool Resync { get; init; }

    /// <summary>true for a page of a full pass</summary>
    public bool Full { get; init; }

    /// <summary>The token of the next page of a full pass (null otherwise)</summary>
    public string? Continuation { get; init; }
    public IReadOnlyList<Series> Series { get; init; } = [];
    public IReadOnlyList<Book> Books { get; init; } = [];
    public IReadOnlyList<SyncReadProgress> ReadProgress { get; init; } = [];
    public IReadOnlyList<ReadList> ReadLists { get; init; } = [];
    public IReadOnlyList<Collection> Collections { get; init; } = [];
    public SyncDeleted Deleted { get; init; } = new();

    /// <summary>The caller's own page bookmarks: per book the whole list, which replaces the one the client has</summary>
    public IReadOnlyList<SyncBookmarks> Bookmarks { get; init; } = [];
}

/// <summary>The caller's progress on one book</summary>
public sealed record SyncReadProgress(string BookId, ReadProgress Progress);

/// <summary>Ids that were deleted (or became invisible to the caller); <see cref="ReadProgress"/> holds book ids whose progress was removed</summary>
public sealed record SyncDeleted
{
    public IReadOnlyList<string> Series { get; init; } = [];
    public IReadOnlyList<string> Books { get; init; } = [];
    public IReadOnlyList<string> ReadProgress { get; init; } = [];
    public IReadOnlyList<string> ReadLists { get; init; } = [];
    public IReadOnlyList<string> Collections { get; init; } = [];
}

/// <summary><c>GET /api/stripwolf/v1/libraries/{id}/series</c>: the whole library as compact rows, plus the sync cursor to continue from</summary>
public sealed record LibrarySeriesList(string LibraryId, long Cursor, IReadOnlyList<LibrarySeriesRow> Series);

/// <summary>
/// One series in compact form.
/// </summary>
/// <param name="Id">Series id</param>
/// <param name="Title">metadata.title</param>
/// <param name="TitleSort">metadata.titleSort</param>
/// <param name="Books">booksCount</param>
/// <param name="Read">booksReadCount of the caller</param>
/// <param name="InProgress">booksInProgressCount of the caller</param>
/// <param name="LastModified">lastModified of the series</param>
/// <param name="CoverETag">ETag of the cover thumbnail (the thumbnail id), null when there is none yet</param>
/// <param name="Oneshot">oneshot</param>
public sealed record LibrarySeriesRow(
    string Id,
    string Title,
    string TitleSort,
    int Books,
    int Read,
    int InProgress,
    DateTime LastModified,
    string? CoverETag,
    bool Oneshot);

/// <summary>
/// <c>GET /api/stripwolf/v1/series/{id}/books</c>: every book of a series as compact rows, in reading order (the books
/// <c>GET /api/v1/series/{id}/books</c> lists, without their metadata details), for a fast series screen
/// </summary>
public sealed record SeriesBookList(string SeriesId, IReadOnlyList<SeriesBookRow> Books);

/// <summary>
/// One book in compact form.
/// </summary>
/// <param name="Id">Book id</param>
/// <param name="Number">metadata.number</param>
/// <param name="NumberSort">metadata.numberSort</param>
/// <param name="Title">metadata.title</param>
/// <param name="Pages">media.pagesCount</param>
/// <param name="MediaStatus">media.status</param>
/// <param name="ReleaseDate">metadata.releaseDate</param>
/// <param name="ReadPage">readProgress.page of the caller, null without read progress</param>
/// <param name="Completed">readProgress.completed of the caller (false without read progress)</param>
/// <param name="Deleted">deleted</param>
/// <param name="CoverETag">ETag of the cover thumbnail (the thumbnail id), null when there is none yet</param>
public sealed record SeriesBookRow(
    string Id,
    string Number,
    float NumberSort,
    string Title,
    int Pages,
    string MediaStatus,
    DateOnly? ReleaseDate,
    int? ReadPage,
    bool Completed,
    bool Deleted,
    string? CoverETag);

/// <summary><c>PUT /api/stripwolf/v1/read-progress</c>: several progress updates; each wins only if its timestamp is newer (last writer wins)</summary>
public sealed record ReadProgressBatchRequest(IReadOnlyList<ReadProgressBatchItem> Items);

/// <summary>
/// One update: <see cref="Page"/> (1-based) or <see cref="Completed"/> true, like <c>ReadProgressRequest</c>;
/// <see cref="Deleted"/> true removes the progress (marks unread). <see cref="Timestamp"/> is when the client made the change.
/// </summary>
public sealed record ReadProgressBatchItem(
    string BookId,
    int? Page,
    bool? Completed,
    DateTime Timestamp,
    bool Deleted = false,
    string? DeviceId = null,
    string? DeviceName = null);

/// <summary>The outcome of each item, in request order</summary>
public sealed record ReadProgressBatchResponse(IReadOnlyList<ReadProgressBatchResult> Results);

/// <summary>
/// Outcome of one item: <c>applied</c>, <c>stale</c> (the server has a newer change; <see cref="Current"/> holds it),
/// <c>notFound</c> (no such book for the caller) or <c>invalid</c> (bad page). <see cref="Current"/> is the progress after the
/// operation (null when unread).
/// </summary>
public sealed record ReadProgressBatchResult(string BookId, string Status, ReadProgress? Current);

/// <summary>Status values of <see cref="ReadProgressBatchResult"/></summary>
public static class ReadProgressBatchStatus
{
    public const string Applied = "applied";
    public const string Stale = "stale";
    public const string NotFound = "notFound";
    public const string Invalid = "invalid";
}

/// <summary>
/// <c>POST /api/stripwolf/v1/thumbnails</c>: covers of several series or books in one binary response (framing in
/// docs/stripwolf-api.md). Items whose <see cref="ThumbnailBatchItem.ETag"/> still matches are answered without bytes.
/// </summary>
public sealed record ThumbnailBatchRequest(IReadOnlyList<ThumbnailBatchItem> Items);

/// <summary>One requested cover: <see cref="Kind"/> <c>series</c> or <c>book</c>, its id, and the ETag the client already has (if any)</summary>
public sealed record ThumbnailBatchItem(string Kind, string Id, string? ETag = null);

/// <summary>
/// <c>GET</c>/<c>POST /api/stripwolf/v1/books/{id}/conversion</c>, and the body of a 202 from <c>GET books/{id}/file?format=cbz</c>:
/// the state of a book's conversion to CBZ
/// </summary>
/// <param name="BookId">The book</param>
/// <param name="State"><c>none</c> (not started), <c>queued</c>, <c>running</c>, <c>ready</c> (download it), <c>failed</c> (see
/// <see cref="Error"/>; a POST retries), <c>unsupported</c> (not a READY PDF, comic EPUB or solid RAR/7z archive)</param>
/// <param name="PagesDone">Pages written so far</param>
/// <param name="PagesTotal">Pages of the book</param>
/// <param name="Size">Size of the CBZ in bytes when ready</param>
/// <param name="Error">Why the last attempt failed</param>
public sealed record ConversionStatus(string BookId, string State, int PagesDone, int PagesTotal, long? Size = null, string? Error = null);

/// <summary>
/// <c>GET /api/stripwolf/v1/libraries/stats</c>: totals of one library the caller can see, counted over what the caller sees (the
/// same books and series as the Komga lists: no ignored files, no books hidden by a replacement, content restrictions applied). Field
/// names follow Komga's <c>Series</c> (<c>booksCount</c>, <c>booksReadCount</c>, ...).
/// </summary>
/// <param name="LibraryId">The library</param>
/// <param name="SeriesCount">Series not in the trash</param>
/// <param name="BooksCount">Books not in the trash</param>
/// <param name="PagesCount">Pages of those books (0 for books not analyzed yet)</param>
/// <param name="FileSize">Bytes of those books' files, from the database (no file is read)</param>
/// <param name="BooksReadCount">Of those books, the ones the caller has read</param>
/// <param name="BooksInProgressCount">Of those books, the ones the caller has started and not finished</param>
/// <param name="BooksUnreadCount">Of those books, the ones the caller has not started</param>
/// <param name="BooksNotAnalyzedCount">Of those books, the ones waiting for (re)analysis (media status <c>UNKNOWN</c>, <c>OUTDATED</c>)</param>
/// <param name="BooksErrorCount">Of those books, the ones the server cannot show (media status <c>ERROR</c>, <c>UNSUPPORTED</c>)</param>
/// <param name="BooksInTrashCount">Books whose file is gone and that wait in the trash ("Empty trash" removes them)</param>
/// <param name="FileSizeOnDisk">Admins only (null for others): bytes of every file of the library the server knows, also ignored files,
/// originals hidden by a replacement and files only admins may see; books in the trash do not count (their files are gone)</param>
/// <param name="LastScanDate">When the last scan of the library ended, null when it was never scanned</param>
/// <param name="BooksIsbnComicInfoCount">Of the books counted, those whose ISBN comes from the file (ComicInfo.xml <c>GTIN</c>, EPUB metadata)</param>
/// <param name="BooksIsbnBarcodeCount">Of the books counted, those whose ISBN was read from the barcode on the last page</param>
/// <param name="BooksIsbnUserCount">Of the books counted, those whose ISBN was set by an edit</param>
/// <param name="BooksWithoutIsbnCount">Of the books counted, those without an ISBN</param>
/// <param name="BooksBarcodePendingCount">Of the books without an ISBN, those whose last page was not searched for a barcode yet (0 when the
/// library does not import barcode ISBNs)</param>
/// <param name="BooksIsbnLookupPendingCount">Admins only: books with an ISBN whose metadata was not looked up in the online catalogues
/// yet, or is due for another try (0 when the library's <c>lookupIsbnMetadata</c> is off)</param>
/// <param name="DuplicateGroupsCount">Groups of duplicates (<c>GET duplicates</c>) with a book of this library, among the books the caller sees</param>
public sealed record LibraryStats(
    string LibraryId,
    int SeriesCount,
    int BooksCount,
    long PagesCount,
    long FileSize,
    int BooksReadCount,
    int BooksInProgressCount,
    int BooksUnreadCount,
    int BooksNotAnalyzedCount,
    int BooksErrorCount,
    int BooksInTrashCount,
    long? FileSizeOnDisk,
    DateTime? LastScanDate,
    int BooksIsbnComicInfoCount = 0,
    int BooksIsbnBarcodeCount = 0,
    int BooksIsbnUserCount = 0,
    int BooksWithoutIsbnCount = 0,
    int BooksBarcodePendingCount = 0,
    int DuplicateGroupsCount = 0,
    int BooksIsbnLookupPendingCount = 0)
{
    /// <summary>Of the books counted, those whose ISBN was read by OCR on the imprint page</summary>
    public int BooksIsbnOcrCount { get; init; }

    /// <summary>
    /// Of the books counted without an ISBN, those whose barcode (or ComicInfo GTIN) is the UPC of a single issue with its 5-digit
    /// add-on: the comics the online lookup can ask Metron about (docs/isbn-lookup.md, "UPC lookup")
    /// </summary>
    public int BooksUpcCount { get; init; }

    /// <summary>
    /// Admins only: of the books without an ISBN, those whose imprint pages were not searched by OCR yet (0 when the library's
    /// <c>importOcrIsbn</c> is off, or OCR is not available on this server)
    /// </summary>
    public int BooksOcrPendingCount { get; init; }
}
