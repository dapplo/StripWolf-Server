using StripWolf.Server.Domain;

namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>IsbnLookupRepository</c></summary>
public interface IIsbnLookupRepository
{
    /// <summary>
    /// The books of a library that need a lookup, with the code they are looked up by, oldest first: never looked up, the ISBN changed since, the last lookup
    /// failed before <paramref name="retryFailedBefore"/>, or found nothing before <paramref name="retryNoneBefore"/>; with
    /// <paramref name="withUpcs"/> also books without an ISBN that have an issue UPC (<see cref="IssueCodes"/>), looked up by that
    /// </summary>
    Task<List<(string Id, string Code)>> ListPendingAsync(string libraryId, DateTime retryFailedBefore, DateTime retryNoneBefore, bool withUpcs, CancellationToken cancellationToken = default);

    /// <summary>Books that need a lookup per library, of the libraries with the option on (libraries without such books are left out)</summary>
    Task<Dictionary<string, int>> CountPendingAsync(DateTime retryFailedBefore, DateTime retryNoneBefore, bool withUpcs, CancellationToken cancellationToken = default);

    /// <summary>
    /// The code (ISBN, or with <paramref name="withUpcs"/> an issue UPC for a book without one), file name and library of a book that
    /// may be looked up (not deleted, with a code), or null
    /// </summary>
    Task<(string Isbn, string Name, string LibraryId)?> GetIsbnAsync(string bookId, bool withUpcs, CancellationToken cancellationToken = default);

    /// <summary>
    /// The ISBNs the lookup may choose from (docs/isbn-lookup.md, "Several ISBNs"): the primary ISBN and the other ISBNs the OCR read
    /// on the same page, in the OCR's order of preference, with the book's number; null when the book has fewer than two, or its ISBN
    /// is not the OCR's (an ISBN from the file, a barcode or a person is never replaced) or is locked
    /// </summary>
    Task<IsbnChoice?> GetIsbnChoiceAsync(string bookId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes <paramref name="to"/>, one of the book's other ISBNs, its primary ISBN while it still is <paramref name="from"/>, read by
    /// the OCR and not locked; true when it changed
    /// </summary>
    Task<bool> SwitchIsbnAsync(string bookId, string from, string to, CancellationToken cancellationToken = default);

    /// <summary>The ISBNs of the other books of a series (not deleted), at most 500: their publisher prefixes score catalogue search candidates</summary>
    Task<List<string>> SeriesIsbnsAsync(string seriesId, string exceptBookId, CancellationToken cancellationToken = default);

    /// <summary>The cached answer of <paramref name="source"/> for <paramref name="isbn"/>, or null</summary>
    Task<CachedLookup?> GetCachedAsync(string isbn, string source, CancellationToken cancellationToken = default);

    /// <summary>Stores the answer of <paramref name="source"/> for <paramref name="isbn"/> (replacing an older one)</summary>
    Task CacheAsync(string isbn, string source, string result, string? record, CancellationToken cancellationToken = default);

    /// <summary>Records a lookup that found nothing to fill (<see cref="IsbnLookupResults.None"/> or <see cref="IsbnLookupResults.Failed"/>)</summary>
    Task RecordAsync(string bookId, string isbn, string result, CancellationToken cancellationToken = default);

    /// <summary>
    /// Fills the book's empty fields from <paramref name="input"/>, if the book still has the ISBN <paramref name="isbn"/> (else nothing
    /// is written: the next run looks up the new one), and records the lookup. Never overwrites a value from ComicInfo.xml, EPUB
    /// metadata or an edit, and never a locked field:
    /// <list type="bullet">
    /// <item>title: only while it is still the plain file name the scanner set (<c>book.name</c>, or <paramref name="placeholderTitle"/>:
    /// the readable file name when the name holds no title of its own); a title read from the file name stays</item>
    /// <item>summary: only while empty; release date: only while unset; authors: only while the book has none</item>
    /// <item>number: only while it is the position in the series (not imported, not locked, no number in the file name) and the
    /// catalogue's series matches the book's series title (a publisher's collection numbers its volumes differently)</item>
    /// <item>links: the catalogue pages are added when not there yet</item>
    /// <item>the series' publisher and language: only while empty</item>
    /// </list>
    /// Filled values are not locked, so a ComicInfo.xml added later still wins. Returns the names of the filled fields
    /// (<see cref="IsbnLookupFields"/>), or null when the book is gone or its ISBN changed.
    /// </summary>
    Task<List<string>?> ApplyAsync(string bookId, string isbn, IsbnMetadataInput input, string? placeholderTitle = null, string result = IsbnLookupResults.Applied, CancellationToken cancellationToken = default);

    /// <summary>The book's last lookup: its ISBN, result, when, and the filled fields with their catalogues; null when never looked up</summary>
    Task<BookLookupRecord?> GetBookLookupAsync(string bookId, CancellationToken cancellationToken);
}
