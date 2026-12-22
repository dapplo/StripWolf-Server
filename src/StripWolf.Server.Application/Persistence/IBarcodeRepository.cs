namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>BarcodeRepository</c></summary>
public interface IBarcodeRepository
{
    /// <summary>The ids of the books of a library that need a scan by reader <paramref name="readerVersion"/>, in id order (oldest first)</summary>
    Task<List<string>> ListPendingAsync(string libraryId, int readerVersion, CancellationToken cancellationToken = default);

    /// <summary>Books that need a scan per library (libraries without such books are left out)</summary>
    Task<Dictionary<string, int>> CountPendingAsync(int readerVersion, CancellationToken cancellationToken = default);

    /// <summary>Where the barcode search of a library stands by reader <paramref name="readerVersion"/> (searched, found, still to search)</summary>
    Task<IsbnSearchCounts> CountAsync(string libraryId, int readerVersion, CancellationToken cancellationToken = default);

    /// <summary>
    /// The barcode the search found in the book (the code as stored, "&lt;EAN-13&gt;" or "&lt;EAN-13&gt; &lt;add-on&gt;", and its 1-based page);
    /// null when the search found none or never ran
    /// </summary>
    Task<(string Code, int Page)?> GetFoundAsync(string bookId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The 1-based page on which the search saw a barcode it could not read (<c>BarcodeBox</c>), for the OCR; null when it read a
    /// barcode, saw none or never ran at the file state <paramref name="fileSize"/>/<paramref name="fileLastModified"/>
    /// </summary>
    Task<int?> GetUnreadPageAsync(string bookId, long fileSize, DateTime fileLastModified, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores the result of a scan of the file state <paramref name="fileSize"/>/<paramref name="fileLastModified"/> (nothing is stored
    /// when the file changed meanwhile: the book is scanned again). With an <paramref name="isbn"/> the book's ISBN is set with the
    /// source <c>BARCODE</c>, but only while it has none and it is not locked (an ISBN from the file or a user always wins). True when
    /// the ISBN was set. A barcode read before stays when a later search of the same file finds none.
    /// <paramref name="unreadPage"/>: as in <see cref="GetUnreadPageAsync"/>.
    /// </summary>
    Task<bool> SaveAsync(string bookId, long fileSize, DateTime fileLastModified, int readerVersion, string result, string? code, int page, string? isbn, int? unreadPage = null, CancellationToken cancellationToken = default);
}
