namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>UploadRepository</c></summary>
public interface IUploadRepository
{
    /// <summary>Creates a session unless the user or the server already has the maximum number of sessions (checked in the same transaction)</summary>
    Task<(UploadCreateResult Result, UploadSessionRow? Row)> CreateAsync(string userId, string libraryId, string? series, string fileName, long size, string? xxh128, string? replacesBookId, string? placement, int maxPerUser, int maxTotal, CancellationToken cancellationToken = default);

    /// <summary>A session, null when unknown</summary>
    Task<UploadSessionRow?> GetAsync(string id, CancellationToken cancellationToken = default);

    /// <summary>Stores the number of bytes received (and touches the session); false when the session is gone</summary>
    Task<bool> SetReceivedAsync(string id, long received, CancellationToken cancellationToken = default);

    /// <summary>Deletes a session row; false when it did not exist</summary>
    Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default);

    /// <summary>Deletes the sessions untouched since <paramref name="idleBefore"/>; returns their ids (the host deletes the temp files)</summary>
    Task<List<string>> DeleteExpiredAsync(DateTime idleBefore, CancellationToken cancellationToken = default);

    /// <summary>The ids of all sessions (to find orphaned temp files)</summary>
    Task<HashSet<string>> ListIdsAsync(CancellationToken cancellationToken = default);

    /// <summary>The non-deleted, non-one-shot series folder names of a library (upload form autocomplete)</summary>
    Task<List<string>> ListSeriesFoldersAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>The folder (url) of the library's series named <paramref name="name"/> (its folder name, case ignored), or null</summary>
    Task<string?> FindSeriesUrlAsync(string libraryId, string name, CancellationToken cancellationToken = default);

    /// <summary>
    /// The file state of a book the caller can see (null otherwise). <see cref="BookFileState.Supersedes"/> and
    /// <see cref="BookFileState.SupersededBy"/> are only filled when the caller can see that other book.
    /// </summary>
    Task<BookFileState?> GetFileStateAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>The live (not deleted) replacement of a book, whoever can see it; null when there is none</summary>
    Task<string?> FindLiveReplacementAsync(string originalId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records an upload on its book: uploader and time; for a replacement also the link to the book it supersedes (hidden while the
    /// replacement lives) and everything that makes the replacement take the original's place (<c>UploadRepository.CarryOver</c>).
    /// </summary>
    /// <param name="receivedHash">
    /// The XXH128 of the file as it was uploaded, when the server stored a changed file (converted to CBZ, or its ComicInfo.xml
    /// filled in by placement <c>AUTO</c>): <c>POST uploads/check</c> then still finds the book by the file the client has
    /// </param>
    Task RecordUploadAsync(string bookId, string userId, string? supersedesBookId, int pageCount, string? receivedHash = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes <paramref name="bookId"/> (an imported better copy, docs/imports.md "Better copies") supersede <paramref name="originalId"/>
    /// like a replacing upload, without an uploader: the original is hidden while it lives, and everything that makes it take the
    /// original's place is carried over. False when the book is gone or is the original.
    /// </summary>
    Task<bool> SupersedeAsync(string bookId, string originalId, int pageCount, CancellationToken cancellationToken = default);

    /// <summary>
    /// Hard-deletes a book whose file was deleted (progress, list memberships and thumbnail rows go with it; sync lists the deletion).
    /// Its series goes too when no book is left, otherwise it is renumbered. An original it superseded is listed again; a book that
    /// superseded it (it was itself a hidden original) now supersedes that original instead, so a chain stays hidden.
    /// Returns the thumbnail file names to delete, or null when the book did not exist.
    /// </summary>
    Task<List<string>?> DeleteBookAsync(string bookId, CancellationToken cancellationToken = default);
}
