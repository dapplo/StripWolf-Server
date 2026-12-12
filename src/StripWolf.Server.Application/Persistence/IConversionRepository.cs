
namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>ConversionRepository</c></summary>
public interface IConversionRepository
{
    /// <summary>
    /// READY PDFs and comic EPUBs (and text PDFs with <paramref name="includeText"/>; text EPUBs never; solid RAR/7z archives with
    /// <paramref name="includeSolid"/>) of a library, not deleted, without a live CBZ made from their current file state, and not
    /// superseded by an upload. Ordered by id.
    /// </summary>
    Task<List<ConversionCandidate>> ListCandidatesAsync(string libraryId, bool includeText, bool includeSolid, CancellationToken cancellationToken = default);

    /// <summary>
    /// The books <see cref="ListCandidatesAsync"/> considers, converted or not (with whether a library conversion of their current
    /// file exists): what the admin's library list counts. One indexed pass over the library's books, no file is touched.
    /// </summary>
    Task<List<ConvertibleBook>> ListConvertibleAsync(string libraryId, bool includeText, bool includeSolid, CancellationToken cancellationToken = default);

    /// <summary>The source file's current stamp (size:modification time), null when the book is gone or deleted</summary>
    Task<string?> GetStampAsync(string bookId, CancellationToken cancellationToken = default);

    /// <summary>The CBZ recorded for a book (made from its current file or an earlier state), or null</summary>
    Task<StoredConversion?> GetStoredAsync(string bookId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records that the CBZ <paramref name="file"/> (in the library's write folder) was made from <paramref name="bookId"/> in the
    /// state <paramref name="stamp"/>; from now on the book's pages and its <c>?format=cbz</c> download come from it. False when the
    /// book is gone.
    /// </summary>
    Task<bool> RecordAsync(string bookId, string file, string stamp, CancellationToken cancellationToken = default);

    /// <summary>Forgets the CBZ recorded for a book (its file was deleted)</summary>
    Task ClearAsync(string bookId, CancellationToken cancellationToken = default);
}
