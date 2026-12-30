
namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>ConversionRepository</c></summary>
public interface IConversionRepository
{
    /// <summary>
    /// READY PDFs and comic EPUBs (and text PDFs with <paramref name="includeText"/>; text EPUBs never; solid RAR/7z archives with
    /// <paramref name="includeSolid"/>, the other RAR, 7z and TAR archives with <paramref name="includeArchives"/>) of a library, not deleted, without a live CBZ made from their current file state, and not
    /// superseded by an upload. Ordered by id.
    /// </summary>
    Task<List<ConversionCandidate>> ListCandidatesAsync(string libraryId, bool includeText, bool includeSolid, bool includeArchives, CancellationToken cancellationToken = default);

    /// <summary>
    /// The books <see cref="ListCandidatesAsync"/> considers, converted or not (with whether a library conversion of their current
    /// file exists): what the admin's library list counts. One indexed pass over the library's books, no file is touched.
    /// </summary>
    Task<List<ConvertibleBook>> ListConvertibleAsync(string libraryId, bool includeText, bool includeSolid, bool includeArchives, CancellationToken cancellationToken = default);

    /// <summary>The source file's current stamp (size:modification time), null when the book is gone or deleted</summary>
    Task<string?> GetStampAsync(string bookId, CancellationToken cancellationToken = default);

    /// <summary>The CBZ recorded for a book (made from its current file or an earlier state), or null</summary>
    Task<StoredConversion?> GetStoredAsync(string bookId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records that the CBZ <paramref name="file"/> (in the library's write folder) was made from <paramref name="bookId"/> in the
    /// state <paramref name="stamp"/>; from now on the book's pages and its <c>?format=cbz</c> download come from it. False when the
    /// book is gone. A file belongs to one book: another book that still names it (its original is gone) forgets it.
    /// <paramref name="smaller"/>: it is a smaller copy an admin asked for, not a library conversion.
    /// </summary>
    Task<bool> RecordAsync(string bookId, string file, string stamp, long size, CancellationToken cancellationToken = default, bool smaller = false);

    /// <summary>
    /// The CBZs recorded for the books of a library whose file is there (not deleted), current or outdated; also of books
    /// whose original is gone when the CBZ takes its place with the next scan (<see cref="ListReplacingAsync"/>)
    /// </summary>
    Task<List<StoredBookFile>> ListStoredAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>The paths of the CBZs of <see cref="ListStoredAsync"/> in <paramref name="folder"/> (and the folders in it), without reading the others</summary>
    Task<List<string>> ListStoredFilesAsync(string libraryId, string folder, CancellationToken cancellationToken = default);

    /// <summary>
    /// The books after <paramref name="after"/> (by id) with a recorded CBZ whose size is not known yet (stored before the size was
    /// recorded), at most <paramref name="limit"/>
    /// </summary>
    Task<List<StoredConversion>> ListWithoutSizeAsync(string after, int limit, CancellationToken cancellationToken = default);

    /// <summary>Records the size of a book's CBZ, if <paramref name="file"/> is still the recorded one</summary>
    Task SetSizeAsync(string bookId, string file, long size, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks the CBZ recorded for a book as taking the original's place: written before the server deletes the original, so a CBZ whose
    /// original is gone is never taken for a leftover. False takes the mark back (the original could not be deleted).
    /// </summary>
    Task SetReplacesAsync(string bookId, bool replaces, CancellationToken cancellationToken = default);

    /// <summary>
    /// The books of a library whose original the recorded CBZ could replace: READY, the CBZ made from the original as the last scan saw
    /// it, not ignored, not deleted and not hidden by an upload that replaces them, by id. No file is touched.
    /// </summary>
    Task<List<ReplaceableOriginal>> ListReplaceableAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The CBZs of a library that take their original's place when it is gone (smaller copies, and those marked by
    /// <see cref="SetReplacesAsync"/>), also of books whose original is gone already, by book id
    /// </summary>
    Task<List<ReplacingCopy>> ListReplacingAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>Forgets the CBZ recorded for a book (its file was deleted)</summary>
    Task ClearAsync(string bookId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks the CBZ recorded for a book as made from an older state, so the next library conversion makes it again (it keeps its
    /// file and is overwritten then); false when the book has no recorded CBZ
    /// </summary>
    Task<bool> MarkOutdatedAsync(string bookId, CancellationToken cancellationToken = default);
}
