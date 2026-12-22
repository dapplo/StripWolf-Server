namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>PageHashRepository</c> (repeated pages, docs/architecture.md, "Repeated pages")</summary>
public interface IPageHashRepository
{
    /// <summary>
    /// Books of the library (READY, not in the trash, a comic archive or comic EPUB) whose pages' CRC-32 were never read (analyzed
    /// before the server stored them), at most <paramref name="limit"/>
    /// </summary>
    Task<List<string>> ListBooksWithoutCrcsAsync(string libraryId, int limit, CancellationToken cancellationToken = default);

    /// <summary>How many books <see cref="ListBooksWithoutCrcsAsync"/> would list without a limit (for the progress)</summary>
    Task<int> CountBooksWithoutCrcsAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>Stores the CRC-32 of a book's pages by entry name (pages not in the map keep none) and marks its CRCs as read</summary>
    Task SaveCrcsAsync(string bookId, IReadOnlyDictionary<string, uint> crcByEntryName, CancellationToken cancellationToken = default);

    /// <summary>
    /// The pages of the library without a hash whose CRC-32 and size occur in at least <paramref name="minBooks"/> different books
    /// (identical files count once) of the libraries with <c>hashPages</c>, by book and page number
    /// </summary>
    Task<List<PageToHash>> ListPagesToHashAsync(string libraryId, int minBooks, CancellationToken cancellationToken = default);

    /// <summary>Stores a page's hash (XXH3-128, lowercase hex)</summary>
    Task SavePageHashAsync(string bookId, int number, string hash, CancellationToken cancellationToken = default);

    /// <summary>
    /// The images an admin decided on, with <paramref name="actions"/> when given (Komga's <c>GET /api/v1/page-hashes</c>); sorts:
    /// hash, matchCount, deleteCount, deleteSize, fileSize, created, lastModified (default: matchCount descending, hash).
    /// <paramref name="libraryId"/> keeps the images on a page of that library.
    /// </summary>
    Task<ResultPage<PageHashKnown>> ListKnownAsync(IReadOnlyCollection<string>? actions, PageRequest page, string? libraryId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Repeated images no admin decided on: hashes of pages in at least <paramref name="minBooks"/> different books of the libraries
    /// with <c>hashPages</c> (Komga's <c>GET /api/v1/page-hashes/unknown</c>); sorts: hash, size/fileSize, matchCount, totalSize
    /// (default: matchCount descending, hash). <paramref name="libraryId"/> keeps the images on a page of that library (their counts stay
    /// those of every library).
    /// </summary>
    Task<ResultPage<PageHashUnknown>> ListUnknownAsync(int minBooks, PageRequest page, string? libraryId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// How many images <see cref="ListUnknownAsync"/> lists: in all, and per library (an image in two libraries counts for both, so the
    /// libraries can add up to more than all)
    /// </summary>
    Task<LibraryTally> CountUnknownAsync(int minBooks, CancellationToken cancellationToken = default);

    /// <summary>The pages with an image in the libraries with <c>hashPages</c> (Komga's <c>GET /api/v1/page-hashes/{hash}</c>), by book path and page</summary>
    Task<ResultPage<PageHashMatch>> ListMatchesAsync(string hash, PageRequest page, CancellationToken cancellationToken = default);

    /// <summary>The decision on an image, null when there is none</summary>
    Task<PageHashKnown?> GetKnownAsync(string hash, CancellationToken cancellationToken = default);

    /// <summary>A page with the image (its first book by path), null when no book of a library with <c>hashPages</c> has it</summary>
    Task<PageToHash?> FindPageAsync(string hash, CancellationToken cancellationToken = default);

    /// <summary>Records or changes the decision on an image; the size is kept from the pages when not given</summary>
    Task SetKnownAsync(string hash, long? size, string action, CancellationToken cancellationToken = default);

    /// <summary>Forgets the decision on an image (it is a repeated page again); false when there was none</summary>
    Task<bool> DeleteKnownAsync(string hash, CancellationToken cancellationToken = default);
}
