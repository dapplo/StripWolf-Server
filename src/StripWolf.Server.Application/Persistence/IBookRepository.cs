namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>BookRepository</c></summary>
public interface IBookRepository
{
    /// <summary>
    /// <c>GET /api/v1/books</c>, <c>POST /api/v1/books/list</c>, <c>GET /api/v1/series/{id}/books</c>, <c>GET /api/v1/readlists/{id}/books</c>:
    /// condition, full-text search, paging and Komga sorts (<c>readList.number</c> works when the condition has a readListId <c>is</c>).
    /// With a full-text search and no sort the result is sorted by relevance (as Komga).
    /// </summary>
    Task<ResultPage<Book>> SearchAsync(SearchRequest search, string userId, LibraryAccess access, PageRequest page, CancellationToken cancellationToken = default, SupersededFilter superseded = SupersededFilter.Hide);

    /// <summary><c>GET /api/v1/books/latest</c>: all books sorted by lastModifiedDate desc</summary>
    Task<ResultPage<Book>> LatestAsync(string userId, LibraryAccess access, PageRequest page, CancellationToken cancellationToken = default);

    /// <summary>
    /// <c>GET /api/stripwolf/v1/books/new</c>: sorted by createdDate desc, only the books added after <paramref name="since"/> (UTC)
    /// when given
    /// </summary>
    Task<ResultPage<Book>> NewAsync(SearchCondition? filter, string userId, LibraryAccess access, PageRequest page, CancellationToken cancellationToken = default, DateTime? since = null);

    /// <summary>
    /// "Keep reading": books in progress, most recently read first, without the series the user set aside.
    /// <paramref name="libraryIds"/> narrows to some libraries.
    /// </summary>
    Task<ResultPage<Book>> InProgressAsync(string userId, LibraryAccess access, PageRequest page, IReadOnlyCollection<string>? libraryIds = null, CancellationToken cancellationToken = default);

    /// <summary>The books of a series in reading order (metadata.numberSort unless the request has its own sort)</summary>
    Task<ResultPage<Book>> OfSeriesAsync(string seriesId, SearchCondition? filter, string userId, LibraryAccess access, PageRequest page, CancellationToken cancellationToken = default);

    /// <summary>
    /// <c>GET /api/stripwolf/v1/series/{id}/books</c>: the books <see cref="OfSeriesAsync"/> lists (same visibility, same default order:
    /// numberSort, then id) as compact rows, one query without the per-book children. Null when the series is not accessible.
    /// </summary>
    Task<SeriesBookList?> SeriesRowsAsync(string seriesId, string userId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>The books of a read list: in list order when it is ordered, else by release date (as Komga)</summary>
    Task<ResultPage<Book>> OfReadListAsync(string readListId, SearchCondition? filter, string userId, LibraryAccess access, PageRequest page, CancellationToken cancellationToken = default);

    /// <summary>One book, null when it does not exist or is not accessible</summary>
    Task<Book?> GetAsync(string bookId, string userId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>Several books by id (inaccessible or unknown ids are left out), in no particular order</summary>
    Task<List<Book>> GetManyAsync(IReadOnlyCollection<string> bookIds, string userId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>
    /// <c>GET /api/v1/books/ondeck</c> (Komga's definition): for each series the user has read at least one book of, has no book in
    /// progress and has not finished, the first unread book by numberSort; most recently read series first.
    /// Deleted books and series are left out. <paramref name="libraryIds"/> narrows to some libraries, and without
    /// <paramref name="withSetAside"/> the series the user set aside are left out too (Komga knows no such thing).
    /// </summary>
    Task<ResultPage<Book>> OnDeckAsync(string userId, LibraryAccess access, PageRequest page, IReadOnlyCollection<string>? libraryIds = null, bool withSetAside = true, CancellationToken cancellationToken = default);

    /// <summary><c>GET /api/v1/books/{id}/previous</c> and <c>/next</c>: the neighbour in the series by numberSort (deleted books skipped)</summary>
    Task<Book?> SiblingInSeriesAsync(string bookId, bool next, string userId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>
    /// <c>GET /api/v1/readlists/{id}/books/{bookId}/previous|next</c>: the neighbour in the read list (list order when ordered,
    /// else release date), among the books the caller can see.
    /// </summary>
    Task<Book?> SiblingInReadListAsync(string readListId, string bookId, bool next, string userId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>File details for streaming, null when not accessible</summary>
    Task<BookFileInfo?> GetFileInfoAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary><c>GET /api/v1/books/{id}/pages</c>: null when the book is not accessible; width/height/size are 0 when unknown</summary>
    Task<List<PageDetails>?> GetPagesAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>The stored pages (1-based), null when the book is not accessible</summary>
    Task<List<BookPageInfo>?> GetPageInfosAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken = default);
}
