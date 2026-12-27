namespace StripWolf.Server.Application.Persistence;

/// <summary>
/// Port: the server's own writes into book files (table <c>book_file_write</c>, docs/comicinfo.md "Writing details into the files"),
/// see the adapter <c>FileWriteRepository</c>
/// </summary>
public interface IFileWriteRepository
{
    /// <summary>
    /// Records that the server rewrote a book's own file (its details or panels; the pages are the same): the book takes the file's new
    /// size and time, so a scan sees no changed file, and keeps its file hash (the hash before the server's first write, which
    /// clients and the duplicates know it by); <paramref name="writtenHash"/> (the new file's) tells a later hash of this file from
    /// one of a file someone else put there. <paramref name="detailsChecked"/>: the book's details are in the file now.
    /// </summary>
    Task RecordWriteAsync(string bookId, string writtenHash, long fileSize, DateTime fileLastModified, bool detailsChecked,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The book's smaller copy is its own file from now on (its original is gone): the book takes the copy's size and time, by which
    /// the next comparison with the files finds it at its new place with everything the book has, keeps its file hash like after
    /// <see cref="RecordWriteAsync"/>, and is analyzed again. <paramref name="pageNames"/>: the copy's entry names by page number, so
    /// the panels and page types people made stay on their pages.
    /// </summary>
    Task TakeOriginalsPlaceAsync(string bookId, string hash, long fileSize, DateTime fileLastModified, IReadOnlyDictionary<int, string> pageNames,
        CancellationToken cancellationToken = default);

    /// <summary>Notes that the book's file holds its details as they are now (or cannot take them), until they change again</summary>
    Task MarkDetailsCheckedAsync(string bookId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Books of a library (of one series, when given) that are analyzed and whose details or series details changed since they were
    /// last compared with their file (or never were), by id after <paramref name="afterId"/> ("" for the first), at most
    /// <paramref name="limit"/>
    /// </summary>
    Task<List<string>> ListDetailsDueAsync(string libraryId, string? seriesId, string afterId, int limit, CancellationToken cancellationToken = default);

    /// <summary>How many books <see cref="ListDetailsDueAsync"/> would list for the library</summary>
    Task<int> CountDetailsDueAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>When the server last wrote into the book's own file; null when it never did</summary>
    Task<DateTime?> WrittenDateAsync(string bookId, CancellationToken cancellationToken = default);
}
