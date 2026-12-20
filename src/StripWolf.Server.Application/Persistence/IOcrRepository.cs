namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>OcrRepository</c></summary>
public interface IOcrRepository
{
    /// <summary>
    /// The books of a library that need a search by reader <paramref name="readerVersion"/>, series by series (oldest first) and in
    /// the order of their series, each with whether a book of its series has a code already (an ISBN that is not a guess from a title
    /// search, or a barcode number); with barcodes on, only books whose barcode search by reader <paramref name="barcodeVersion"/> is done
    /// </summary>
    Task<List<PendingBook>> ListPendingAsync(string libraryId, int readerVersion, int barcodeVersion, CancellationToken cancellationToken = default);

    /// <summary>Books that need a search per library with the option on (libraries without such books are left out), as <see cref="ListPendingAsync"/></summary>
    Task<Dictionary<string, int>> CountPendingAsync(int readerVersion, int barcodeVersion, CancellationToken cancellationToken = default);

    /// <summary>
    /// Where the OCR search of a library stands by reader <paramref name="readerVersion"/> (searched, found, still to search as
    /// <see cref="ListPendingAsync"/>)
    /// </summary>
    Task<IsbnSearchCounts> CountAsync(string libraryId, int readerVersion, int barcodeVersion, CancellationToken cancellationToken = default);

    /// <summary>Where the library's ISBNs were found by OCR: per found page and page count of its book, how many books</summary>
    Task<List<(int Page, int PageCount, int Count)>> FoundPagesAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>
    /// What the library's stored searches cost, per result (<see cref="OcrResults"/>): the books, the text pages read by OCR and the
    /// seconds the searches took in all (page reads, text page tests and OCR)
    /// </summary>
    Task<List<OcrTimes>> TimesAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The stored search of a book, null when it was never searched; with a file state, only a search of that state (null when the
    /// file changed since)
    /// </summary>
    /// <summary>
    /// The UPCs (13 digits with the leading 0) known in a library from barcodes read by the barcode search and from GTINs of every
    /// source, without add-on and each once: the series codes that ten digits read under the bars can be completed from
    /// </summary>
    Task<List<string>> KnownUpcsAsync(string libraryId, CancellationToken cancellationToken = default);

    Task<OcrScanState?> GetAsync(string bookId, CancellationToken cancellationToken = default, long? fileSize = null, DateTime? fileLastModified = null);

    /// <summary>
    /// What earlier searches of the book kept per page, by page number: the lines of pages read with <paramref name="readVersion"/>
    /// and the pages the text page test of <paramref name="textVersion"/> turned down. Only of searches of this file state (empty
    /// when the file changed since or the book was never searched).
    /// </summary>
    Task<Dictionary<int, OcrPageText>> GetPagesAsync(string bookId, long fileSize, DateTime fileLastModified, int readVersion, int textVersion,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores the result of a search of the file state <paramref name="fileSize"/>/<paramref name="fileLastModified"/> (nothing is
    /// stored when the file changed meanwhile: the book is read again). With an ISBN the book's ISBN is set with the source
    /// <c>OCR</c>, but only while it has none and it is not locked (an ISBN from the file, a barcode or a user always wins). True
    /// when the ISBN was set. The barcode number (<see cref="OcrScan.Code"/>) goes to the book's GTINs with the source <c>OCR</c>
    /// (duplicates, the UPC lookup), or the one of an earlier search is removed. The pages of <see cref="OcrScan.PageTexts"/> are kept
    /// beside those of earlier searches of the same file state (those of another state are dropped).
    /// </summary>
    Task<bool> SaveAsync(string bookId, long fileSize, DateTime fileLastModified, int readerVersion, OcrScan scan, CancellationToken cancellationToken = default);

    /// <summary>
    /// Forgets the stored search of a book and the pages kept of it, so the next search of its library reads it again from its file
    /// (when it still needs one: no ISBN, or one matched by title); false when it had none
    /// </summary>
    Task<bool> ForgetAsync(string bookId, CancellationToken cancellationToken = default);
}
