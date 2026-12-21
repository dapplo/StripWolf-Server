namespace StripWolf.Server.Application.Persistence;

/// <summary>Results of a book's background title search (<c>book_title_match.result</c>, docs/isbn-lookup.md, "Matching by title")</summary>
public static class TitleMatchResults
{
    /// <summary>A sure match became the book's ISBN (source <c>MATCHED</c>); the book is never searched again</summary>
    public const string Matched = "MATCHED";

    /// <summary>No candidate was sure enough (or none was found); searched again after <c>TitleMatchRetryDays</c></summary>
    public const string None = "NONE";

    /// <summary>Nothing to search: the book has no title of its own, or no catalogue for its language; looked at again after <c>TitleMatchRetryDays</c></summary>
    public const string Skipped = "SKIPPED";

    /// <summary>A catalogue could not be asked (a rate limit, the network); searched again after <c>FailedRetryHours</c></summary>
    public const string Failed = "FAILED";
}

/// <summary>Port: see the adapter <c>TitleMatchRepository</c></summary>
public interface ITitleMatchRepository
{
    /// <summary>
    /// The books of a library that wait for a title search, oldest first, at most <paramref name="limit"/>: in the catalogue, no ISBN,
    /// none locked, no GTIN in ComicInfo.xml, no barcode code; their barcode search (by reader <paramref name="barcodeVersion"/>) and
    /// OCR search (by reader <paramref name="ocrVersion"/>) done where the library has them on, so the exact evidence always comes
    /// first; and never searched, or due again (<see cref="TitleMatchResults"/>: FAILED before <paramref name="retryFailedBefore"/>,
    /// NONE or SKIPPED before <paramref name="retryNoneBefore"/>)
    /// </summary>
    Task<List<string>> ListPendingAsync(string libraryId, int barcodeVersion, int ocrVersion, DateTime retryFailedBefore, DateTime retryNoneBefore, int limit,
        CancellationToken cancellationToken = default);

    /// <summary>Stores the result of a search that changed nothing (<see cref="TitleMatchResults.None"/>, <c>SKIPPED</c>, <c>FAILED</c>)</summary>
    Task RecordAsync(string bookId, string result, string? isbn, double? score, CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes <paramref name="isbn"/> the book's ISBN with the source <c>MATCHED</c>, but only while it still has none, none is locked and
    /// it has no code from its file or barcode (a find of the searches meanwhile wins), and records the match; false when the book
    /// changed meanwhile (then only the search is recorded, as <see cref="TitleMatchResults.None"/>)
    /// </summary>
    Task<bool> ApplyAsync(string bookId, string isbn, double score, CancellationToken cancellationToken = default);

    /// <summary>The title search results of the books of a series (not deleted), by book (docs/isbn-lookup.md, "Find in catalogue")</summary>
    Task<Dictionary<string, BookTitleMatch>> SeriesResultsAsync(string seriesId, CancellationToken cancellationToken = default);
}

/// <summary>A book's last title search: its result, the best candidate (also when it was not sure enough) and when</summary>
public sealed record BookTitleMatch(string BookId, string Result, string? Isbn, double? Score, DateTime SearchedDate);
