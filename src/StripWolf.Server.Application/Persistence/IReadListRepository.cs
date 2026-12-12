using StripWolf.Server.Domain;

namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>ReadListRepository</c></summary>
public interface IReadListRepository
{
    /// <summary>Visible read lists sorted by name, optionally only those with books of <paramref name="libraryIds"/> or whose name contains <paramref name="search"/></summary>
    Task<ResultPage<ReadList>> ListAsync(LibraryAccess access, PageRequest page, string? search = null, IReadOnlyCollection<string>? libraryIds = null, CancellationToken cancellationToken = default);

    /// <summary>One read list, null when unknown or not visible</summary>
    Task<ReadList?> GetAsync(string readListId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>The visible read lists containing a book (<c>GET /api/v1/books/{id}/readlists</c>)</summary>
    Task<List<ReadList>> ListForBookAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>Creates a read list; throws <see cref="DataConflictException"/> when the name exists (case-insensitive). Unknown book ids are ignored.</summary>
    Task<ReadList> CreateAsync(ReadListCreation creation, CancellationToken cancellationToken = default);

    /// <summary>Applies a PATCH (null fields kept; bookIds replaces the members); false when unknown</summary>
    Task<bool> UpdateAsync(string readListId, ReadListUpdate update, CancellationToken cancellationToken = default);

    /// <summary>Deletes a read list; returns its thumbnail file names, null when unknown</summary>
    Task<List<string>?> DeleteAsync(string readListId, CancellationToken cancellationToken = default);

    /// <summary>
    /// For the scanner (ComicInfo <c>StoryArc</c>/<c>StoryArcNumber</c>, <c>AlternateSeries</c>/<c>AlternateNumber</c>): adds a book to the
    /// read list with this name, creating it when needed. With <paramref name="number"/> the book takes that position when it is free,
    /// otherwise it goes to the end. Returns the read list id.
    /// </summary>
    Task<string> AddBookByNameAsync(string name, string bookId, int? number = null, CancellationToken cancellationToken = default);
}
