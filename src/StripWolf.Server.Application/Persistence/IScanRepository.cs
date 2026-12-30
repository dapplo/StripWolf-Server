namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>ScanRepository</c></summary>
public interface IScanRepository
{
    /// <summary>All series of a library (including soft-deleted ones), for diffing with the file system</summary>
    Task<List<SeriesFileRow>> ListSeriesFilesAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>All books of a library (including soft-deleted ones), for diffing with the file system</summary>
    Task<List<BookFileRow>> ListBookFilesAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>A series by its path, null when unknown</summary>
    Task<SeriesFileRow?> FindSeriesByUrlAsync(string libraryId, string url, CancellationToken cancellationToken = default);

    /// <summary>A book by its path, null when unknown</summary>
    Task<BookFileRow?> FindBookByUrlAsync(string libraryId, string url, CancellationToken cancellationToken = default);

    /// <summary>
    /// Synchronizes one series folder: creates or updates (and restores) the series, adds/updates/restores its books by path,
    /// soft-deletes its books that are gone, renumbers the books (natural order of names) and refreshes the aggregates.
    /// A book found under a different series' folder before is moved here (same library and path never happens twice).
    /// A changed file (size or modification time) gets media status OUTDATED and an empty hash.
    /// <para>
    /// Moves and renames: with <paramref name="fileGone"/>, a path the library does not know yet is matched with a book of the library
    /// that has the same file size and modification time and whose file is gone (<paramref name="fileGone"/> answers true for its
    /// path; soft-deleted or not yet noticed). That book takes the new path (same id, so read progress, metadata, thumbnails and list
    /// memberships stay; restored when it was soft-deleted) instead of a new book being added. A move keeps size and time (a rename
    /// in the same file system always does). Several candidates: the one with the same file name, else the one whose file vanished
    /// last. With <paramref name="folderExists"/>, books of other libraries are candidates too (a move between libraries; the book
    /// takes this library), but only from a library that is available and whose root <paramref name="folderExists"/> confirms, so an
    /// unmounted share never hands its books to copies elsewhere.
    /// </para>
    /// <para>
    /// Series follow their books: a folder the library does not know whose books are all such known books takes over the series that
    /// held most of them when that series has no other live book (same id; path, library and name follow the folder), so labels,
    /// collections, edited metadata and covers stay. Labels also follow books into an existing or new series: a series left without
    /// live books hands its labels to the series its books went to, and a new series made only of moved books (a split) gets the
    /// labels of the series they came from.
    /// </para>
    /// </summary>
    Task<SeriesScanResult> ScanSeriesAsync(string libraryId, ScannedSeries series, IReadOnlyList<ScannedBook> books, CancellationToken cancellationToken = default,
        Func<string, bool>? fileGone = null, Func<string, bool>? folderExists = null);

    /// <summary>Soft-deletes the library's series (and their books) whose path is not in <paramref name="presentSeriesUrls"/>; returns their ids</summary>
    Task<List<string>> SoftDeleteMissingSeriesAsync(string libraryId, IReadOnlyCollection<string> presentSeriesUrls, CancellationToken cancellationToken = default);

    /// <summary>Soft-deletes series and all their books</summary>
    Task SoftDeleteSeriesAsync(IReadOnlyCollection<string> seriesIds, CancellationToken cancellationToken = default);

    /// <summary>Soft-deletes books (and refreshes their series)</summary>
    Task SoftDeleteBooksAsync(IReadOnlyCollection<string> bookIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Empties the trash of a library (or of all libraries when null): hard-deletes soft-deleted books and series (progress,
    /// thumbnails rows, list memberships go with them). Returns the thumbnail file names to delete from disk.
    /// </summary>
    Task<List<string>> EmptyTrashAsync(string? libraryId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Hard-deletes the library's soft-deleted series that hold no book at all (their books all moved to other series): nothing of them
    /// is left to restore. Returns the thumbnail file names to delete from disk.
    /// </summary>
    Task<List<string>> RemoveEmptySeriesAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>Non-deleted books whose media is UNKNOWN or OUTDATED (need analysis), oldest first; all of them unless <paramref name="limit"/> is given</summary>
    Task<List<string>> ListBooksToAnalyzeAsync(string? libraryId, int limit = int.MaxValue, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores the result of analyzing a book (media and pages); null when the book does not exist, or with
    /// <paramref name="onlyIfPending"/> when its media is no longer UNKNOWN or OUTDATED (a failure recorded after the analysis was
    /// stored must not replace it)
    /// </summary>
    Task<SavedAnalysis?> SaveAnalysisAsync(string bookId, MediaAnalysis analysis, CancellationToken cancellationToken = default, bool onlyIfPending = false);

    /// <summary>
    /// Applies ComicInfo's page information to the stored pages of a book (metadata refresh without a new analysis): every page's
    /// type, double page and bookmark are replaced (pages not listed are cleared); declared dimensions only fill unknown ones.
    /// Returns the cover page (first FrontCover, else 1) before and after, so the host can regenerate the cover.
    /// </summary>
    Task<PageMetadataResult> ApplyPageMetadataAsync(string bookId, IReadOnlyList<PageMetadataInput> pages, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the ComicInfo values of a book that Komga's metadata does not hold (<see cref="ComicInfoInput"/>); null removes them
    /// (the file has no ComicInfo.xml, or the library does not import it). false when the book does not exist.
    /// </summary>
    Task<bool> SaveComicInfoAsync(string bookId, ComicInfoInput? input, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores the file hash (XXH128 hex) of a book, with what the hash tells: a book of a labelled series that was deleted for good is back
    /// (its series gets the labels again), or a file the server had written was replaced by someone else (the record of that write goes).
    /// Returns whether the stored hash changed.
    /// </summary>
    Task<bool> ApplyFileHashAsync(string bookId, string fileHash, CancellationToken cancellationToken = default);

    /// <summary>
    /// A new book whose file hash equals the hash of a book in the trash, with no other live copy and no state of its own yet: the
    /// trashed book takes over its file and is restored (same id, progress, metadata, lists); the new row is removed. Labels of a
    /// series left empty follow, as in a scan. Null when nothing was taken over.
    /// </summary>
    Task<HashTakeOver?> TakeOverTrashedTwinAsync(string bookId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies metadata read from the book file, field by field unless locked. An imported number/numberSort is kept on later
    /// renumbering. Refreshes the series aggregates unless <paramref name="refreshSeries"/> is false (a scan analyzing many books of
    /// a series refreshes them once afterwards with <see cref="RefreshSeriesAggregatesAsync"/>). false when the book does not exist.
    /// </summary>
    Task<bool> ApplyBookMetadataAsync(string bookId, BookMetadataInput input, CancellationToken cancellationToken = default, bool refreshSeries = true);

    /// <summary>
    /// Fills empty book fields from a PDF's document information (<see cref="Pdf.PdfMetadataFallback"/>; docs/architecture.md, "PDF
    /// metadata"), never a locked field: the title only while it is the plain file name the scanner set (<c>book.name</c>, or
    /// <paramref name="placeholderTitle"/>: the readable file name when the name holds no title of its own), the summary only while
    /// empty, writers and tags only while the book has no authors or tags. A field that still holds what the PDF filled before
    /// counts as empty, so a changed PDF updates it; a value from ComicInfo.xml, a catalogue or an edit is never replaced. Filled
    /// fields are remembered, so a later ISBN lookup may replace them. Returns the filled fields (title, summary, authors, tags), or
    /// null when the book does not exist.
    /// </summary>
    Task<List<string>?> ApplyPdfMetadataAsync(string bookId, BookMetadataInput input, string? placeholderTitle, CancellationToken cancellationToken = default,
        bool refreshSeries = true);

    /// <summary>Applies series metadata read from files, field by field unless locked; false when the series does not exist</summary>
    Task<bool> ApplySeriesMetadataAsync(string seriesId, SeriesMetadataInput input, CancellationToken cancellationToken = default);

    /// <summary>Renumbers the books of a series and refreshes its aggregates (normally done by <see cref="ScanSeriesAsync"/>)</summary>
    Task SortBooksAsync(string seriesId, CancellationToken cancellationToken = default);

    /// <summary>Recomputes booksCount, the books metadata aggregation and the read counters of a series</summary>
    Task RefreshSeriesAggregatesAsync(string seriesId, CancellationToken cancellationToken = default);
}
