namespace StripWolf.Server.Contracts.Admin;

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

/// <summary>
/// <c>GET /api/stripwolf/v1/admin/ocr/page-order</c>: per library, where the OCR found its ISBNs and the order it tries the imprint
/// page candidates in (docs/ocr.md, "Which pages")
/// </summary>
/// <param name="Finds">ISBNs found on candidate pages (the back cover not counted)</param>
/// <param name="Learned">True when the pages are tried most likely first; false: the fixed order, until <paramref name="MinFinds"/> finds</param>
/// <param name="Slots">Where the ISBNs were found, most often first (the back cover included)</param>
/// <param name="Times">What the library's searches cost so far, per result (absent from an older server)</param>
public sealed record OcrPageOrderDto(string LibraryId, string LibraryName, int Finds, bool Learned, int MinFinds, IReadOnlyList<OcrPageSlotDto> Slots,
    IReadOnlyList<OcrTimeDto>? Times = null);

/// <summary>What a library's OCR searches with one result cost (docs/ocr.md, "What it costs")</summary>
/// <param name="Result"><c>FOUND</c>, <c>NONE</c> (text pages read, no ISBN), <c>NO_TEXT_PAGE</c> (only the covers were read) or <c>FAILED</c></param>
/// <param name="Books">Books searched with this result</param>
/// <param name="TextPages">Text pages of those books read by OCR (the back cover, read as a whole, is not counted)</param>
/// <param name="Seconds">How long those searches took in all: reading the pages, the text page tests and the OCR</param>
/// <param name="Upcs">Of those books, how many got a barcode number (a UPC with its add-on, docs/ocr.md, "Finding UPCs") from the OCR</param>
public sealed record OcrTimeDto(string Result, int Books, int TextPages, double Seconds, int Upcs = 0);

/// <summary>Where ISBNs were found</summary>
/// <param name="Side"><c>FRONT</c>: page <paramref name="Offset"/>; <c>BACK</c>: <paramref name="Offset"/> pages before the end (1: the last inner page, 0: the back cover)</param>
/// <param name="Count">Books whose ISBN was found there</param>
public sealed record OcrPageSlotDto(string Side, int Offset, int Count);

/// <summary>
/// <c>GET /api/stripwolf/v1/admin/books/{id}/barcode</c>: the barcode the barcode search found in the book (docs/stripwolf-api.md,
/// "GET admin/books/{id}/barcode"), else the barcode number the OCR read; 404 when neither found one
/// </summary>
/// <param name="Code">The EAN-13 (or UPC-A with a leading 0), then a space and the 2- or 5-digit add-on when the barcode has one</param>
/// <param name="Page">The page it was read on (1-based)</param>
/// <param name="Prefix">What the first digits say about the code: <c>ISBN</c> (978/979), <c>ISSN</c> (977, a periodical), <c>UPC</c>
/// (a North American code, 00-13), <c>IN_STORE</c> (2), <c>COUPON</c> (98/99), else <c>EAN</c> (a product code of another country)</param>
/// <param name="Country">For <c>EAN</c>: the GS1 member organisation the prefix belongs to, as a two-letter code (<c>NL</c>, <c>BE</c>), when known</param>
/// <param name="Source"><c>BARCODE</c>: read by the barcode search; <c>OCR</c>: its numbers read as text by the OCR (docs/ocr.md, "Finding UPCs"), when the barcode search found none</param>
public sealed record BookBarcodeDto(string Code, int Page, string Prefix, string? Country = null, string Source = "BARCODE");

/// <summary>
/// <c>GET /api/stripwolf/v1/admin/books/{id}/ocr</c>: the stored OCR search of the book's imprint pages (docs/stripwolf-api.md,
/// "OCR"); 404 when it was never searched and is not being read
/// </summary>
/// <param name="Result"><c>FOUND</c>, <c>NONE</c> (text pages were read, no ISBN on them), <c>NO_TEXT_PAGE</c> (none of the pages looked
/// at holds only text) or <c>FAILED</c> (a page could not be read); null while a comic without a stored search is being read
/// (<paramref name="Reading"/>), and then the other fields are empty too</param>
/// <param name="ScannedDate">When the search ran</param>
/// <param name="ReaderVersion">The version of the OCR search it was made with</param>
/// <param name="Current">Made with the current version for the book's file as it is now: false means the book is read again
/// (when it still needs an ISBN)</param>
/// <param name="TextPages">How many text pages were read (the covers, read as a whole, are not counted)</param>
/// <param name="Seconds">How long the search took</param>
/// <param name="ReadPages">The pages read by OCR, in the order read (text pages and the covers read whole); empty for searches made
/// before this was kept</param>
/// <param name="FailedPages">The pages that could not be read</param>
/// <param name="Isbn">With <c>FOUND</c>: the ISBN read, its <paramref name="Page"/> and <paramref name="Line"/></param>
/// <param name="Page">The page the ISBN was read on</param>
/// <param name="Line">The line of text it was read from</param>
/// <param name="CanReadAgain">True when <c>POST</c> on the same path would read the book again: its library searches with OCR and the
/// book has no ISBN of its own</param>
/// <param name="Reading">A person asked to read it again: <c>QUEUED</c> or <c>RUNNING</c> (it runs at once, beside the background
/// work); null otherwise</param>
public sealed record BookOcrDto(string? Result, DateTime? ScannedDate, int ReaderVersion, bool Current, int TextPages, double Seconds,
    List<int> ReadPages, List<int> FailedPages, string? Isbn = null, int? Page = null, string? Line = null, bool CanReadAgain = false,
    string? Reading = null);
