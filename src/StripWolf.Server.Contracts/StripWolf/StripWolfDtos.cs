using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Contracts.StripWolf;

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
public sealed record CapabilitiesDto(string Server, string Version, int Api, IReadOnlyList<string> Features, CapabilitiesLimitsDto Limits, UploadCapabilitiesDto? Uploads = null,
    string? PublicUrl = null);

/// <summary>Bounds of the StripWolf endpoints (requests beyond them are answered 400)</summary>
/// <param name="SyncDefaultLimit">Entities per <c>sync</c> page when <c>limit</c> is absent</param>
/// <param name="SyncMaxLimit">Largest accepted <c>limit</c> of <c>sync</c> (larger values are capped)</param>
/// <param name="ThumbnailBatchMaxItems">Items per <c>POST thumbnails</c></param>
/// <param name="ReadProgressBatchMaxItems">Items per <c>PUT read-progress</c></param>
/// <param name="ThumbnailUploadMaxBytes">Size limit of an uploaded poster (<c>POST /api/v1/.../thumbnails</c>)</param>
public sealed record CapabilitiesLimitsDto(int SyncDefaultLimit, int SyncMaxLimit, int ThumbnailBatchMaxItems, int ReadProgressBatchMaxItems, long ThumbnailUploadMaxBytes);

/// <summary>Feature flags of <see cref="CapabilitiesDto"/></summary>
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

    /// <summary>
    /// The sync source API (<c>sync-source</c>): another server copies the books of shared libraries with the key of a user who has
    /// SERVER_SYNC (docs/remote-sync.md)
    /// </summary>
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
public sealed record IsbnLookupResultDto(string? Result, IReadOnlyList<string> Fields, IReadOnlyList<string> Sources, IReadOnlyDictionary<string, string>? FieldSources = null)
{
    /// <summary>The catalogues that could not be asked (why a result is <c>PARTIAL</c> or <c>FAILED</c>); empty otherwise</summary>
    public IReadOnlyList<IsbnUnavailableCatalogueDto> Unavailable { get; init; } = [];
}

/// <summary><c>GET /api/stripwolf/v1/books/{id}/isbn-lookup</c>: the book's last ISBN lookup (admins), docs/stripwolf-api.md</summary>
/// <param name="Isbn">The ISBN looked up</param>
/// <param name="Result"><c>APPLIED</c>, <c>NONE</c> or <c>FAILED</c> (see <see cref="IsbnLookupResultDto"/>)</param>
/// <param name="LookedUpDate">When</param>
/// <param name="Fields">The fields it filled, each with the catalogues it came from (none for lookups from before sources were kept)</param>
public sealed record BookIsbnLookupDto(string Isbn, string Result, DateTime LookedUpDate, IReadOnlyList<IsbnFilledFieldDto> Fields)
{
    /// <summary>The catalogues that cannot be asked about this ISBN now (why the result is <c>PARTIAL</c> or <c>FAILED</c>); empty otherwise</summary>
    public IReadOnlyList<IsbnUnavailableCatalogueDto> Unavailable { get; init; } = [];
}

/// <summary>A catalogue an ISBN lookup could not ask</summary>
/// <param name="Source">The catalogue (<c>DNB</c>, <c>BNF</c>, <c>KB</c>, <c>LOC</c>, <c>OPENLIBRARY</c>, <c>GOOGLEBOOKS</c>)</param>
/// <param name="Reason"><c>RATE_LIMITED</c> (it asked us to wait until <paramref name="Until"/>; Google Books without an API key runs out of
/// its daily quota quickly) or <c>FAILED</c> (no answer, an error status or an unreadable answer: <paramref name="Problem"/>)</param>
/// <param name="Problem">What went wrong, when known ("HTTP 500", "no answer in time", "daily quota used up")</param>
/// <param name="Until">When it may be asked again, for <c>RATE_LIMITED</c></param>
public sealed record IsbnUnavailableCatalogueDto(string Source, string Reason, string? Problem, DateTimeOffset? Until);

/// <summary>A field an ISBN lookup filled (<c>title</c>, <c>summary</c>, ...) and the catalogues it came from</summary>
public sealed record IsbnFilledFieldDto(string Field, IReadOnlyList<string> Sources);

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
public sealed record IsbnCatalogueDto(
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
public sealed record SyncResponseDto
{
    public long Cursor { get; init; }
    public bool HasMore { get; init; }
    public bool Resync { get; init; }

    /// <summary>true for a page of a full pass</summary>
    public bool Full { get; init; }

    /// <summary>The token of the next page of a full pass (null otherwise)</summary>
    public string? Continuation { get; init; }
    public IReadOnlyList<SeriesDto> Series { get; init; } = [];
    public IReadOnlyList<BookDto> Books { get; init; } = [];
    public IReadOnlyList<SyncReadProgressDto> ReadProgress { get; init; } = [];
    public IReadOnlyList<ReadListDto> ReadLists { get; init; } = [];
    public IReadOnlyList<CollectionDto> Collections { get; init; } = [];
    public SyncDeletedDto Deleted { get; init; } = new();
}

/// <summary>The caller's progress on one book</summary>
public sealed record SyncReadProgressDto(string BookId, ReadProgressDto Progress);

/// <summary>Ids that were deleted (or became invisible to the caller); <see cref="ReadProgress"/> holds book ids whose progress was removed</summary>
public sealed record SyncDeletedDto
{
    public IReadOnlyList<string> Series { get; init; } = [];
    public IReadOnlyList<string> Books { get; init; } = [];
    public IReadOnlyList<string> ReadProgress { get; init; } = [];
    public IReadOnlyList<string> ReadLists { get; init; } = [];
    public IReadOnlyList<string> Collections { get; init; } = [];
}

/// <summary><c>GET /api/stripwolf/v1/libraries/{id}/series</c>: the whole library as compact rows, plus the sync cursor to continue from</summary>
public sealed record LibrarySeriesListDto(string LibraryId, long Cursor, IReadOnlyList<LibrarySeriesRowDto> Series);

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
public sealed record LibrarySeriesRowDto(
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
public sealed record SeriesBookListDto(string SeriesId, IReadOnlyList<SeriesBookRowDto> Books);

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
public sealed record SeriesBookRowDto(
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
public sealed record ReadProgressBatchRequestDto(IReadOnlyList<ReadProgressBatchItemDto> Items);

/// <summary>
/// One update: <see cref="Page"/> (1-based) or <see cref="Completed"/> true, like <c>ReadProgressUpdateDto</c>;
/// <see cref="Deleted"/> true removes the progress (marks unread). <see cref="Timestamp"/> is when the client made the change.
/// </summary>
public sealed record ReadProgressBatchItemDto(
    string BookId,
    int? Page,
    bool? Completed,
    DateTime Timestamp,
    bool Deleted = false,
    string? DeviceId = null,
    string? DeviceName = null);

/// <summary>The outcome of each item, in request order</summary>
public sealed record ReadProgressBatchResponseDto(IReadOnlyList<ReadProgressBatchResultDto> Results);

/// <summary>
/// Outcome of one item: <c>applied</c>, <c>stale</c> (the server has a newer change; <see cref="Current"/> holds it),
/// <c>notFound</c> (no such book for the caller) or <c>invalid</c> (bad page). <see cref="Current"/> is the progress after the
/// operation (null when unread).
/// </summary>
public sealed record ReadProgressBatchResultDto(string BookId, string Status, ReadProgressDto? Current);

/// <summary>Status values of <see cref="ReadProgressBatchResultDto"/></summary>
public static class ReadProgressBatchStatus
{
    public const string Applied = "applied";
    public const string Stale = "stale";
    public const string NotFound = "notFound";
    public const string Invalid = "invalid";
}

/// <summary>
/// <c>POST /api/stripwolf/v1/thumbnails</c>: covers of several series or books in one binary response (framing in
/// docs/stripwolf-api.md). Items whose <see cref="ThumbnailBatchItemDto.ETag"/> still matches are answered without bytes.
/// </summary>
public sealed record ThumbnailBatchRequestDto(IReadOnlyList<ThumbnailBatchItemDto> Items);

/// <summary>One requested cover: <see cref="Kind"/> <c>series</c> or <c>book</c>, its id, and the ETag the client already has (if any)</summary>
public sealed record ThumbnailBatchItemDto(string Kind, string Id, string? ETag = null);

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
public sealed record ConversionStatusDto(string BookId, string State, int PagesDone, int PagesTotal, long? Size = null, string? Error = null);

/// <summary>
/// <c>GET /api/stripwolf/v1/libraries/stats</c>: totals of one library the caller can see, counted over what the caller sees (the
/// same books and series as the Komga lists: no ignored files, no books hidden by a replacement, content restrictions applied). Field
/// names follow Komga's <c>SeriesDto</c> (<c>booksCount</c>, <c>booksReadCount</c>, ...).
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
public sealed record LibraryStatsDto(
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
    /// Admins only: of the books without an ISBN, those whose imprint pages were not searched by OCR yet (0 when the library's
    /// <c>importOcrIsbn</c> is off, or OCR is not available on this server)
    /// </summary>
    public int BooksOcrPendingCount { get; init; }
}
