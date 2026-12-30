namespace StripWolf.Server.Application.Persistence;

/// <summary>
/// Port: the other checksums (XXH3-128, lowercase hex) a book is known by, besides its <c>fileHash</c> (docs/data-layer.md, "Checksums of a
/// book"), so a file that comes back in any version this server had or gave out is recognised. See the adapter <c>BookHashRepository</c>.
/// </summary>
public interface IBookHashRepository
{
    /// <summary>Adds checksums to a book; the ones it has already, and a book that is gone, change nothing</summary>
    Task AddAsync(string bookId, IReadOnlyCollection<string> hashes, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds the checksums another server knew the book by, when the imported file (<paramref name="path"/>, relative to the library's import
    /// folder) was downloaded from one
    /// </summary>
    Task AddOfRemoteImportAsync(string bookId, string libraryId, string path, CancellationToken cancellationToken = default);
}
