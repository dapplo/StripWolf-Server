using StripWolf.Server.Domain;

namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>CollectionRepository</c></summary>
public interface ICollectionRepository
{
    /// <summary>Visible collections sorted by name, optionally only those containing series of <paramref name="libraryIds"/> or whose name contains <paramref name="search"/></summary>
    Task<ResultPage<Collection>> ListAsync(LibraryAccess access, PageRequest page, string? search = null, IReadOnlyCollection<string>? libraryIds = null, CancellationToken cancellationToken = default);

    /// <summary>One collection, null when unknown or not visible</summary>
    Task<Collection?> GetAsync(string collectionId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>The visible collections containing a series (<c>GET /api/v1/series/{id}/collections</c>)</summary>
    Task<List<Collection>> ListForSeriesAsync(string seriesId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>Creates a collection; throws <see cref="DataConflictException"/> when the name exists (case-insensitive). Unknown series ids are ignored.</summary>
    Task<Collection> CreateAsync(CollectionCreation creation, CancellationToken cancellationToken = default);

    /// <summary>Applies a PATCH (null fields kept; seriesIds replaces the members); false when unknown</summary>
    Task<bool> UpdateAsync(string collectionId, CollectionUpdate update, CancellationToken cancellationToken = default);

    /// <summary>Deletes a collection; returns its thumbnail file names, null when unknown</summary>
    Task<List<string>?> DeleteAsync(string collectionId, CancellationToken cancellationToken = default);

    /// <summary>For the scanner (ComicInfo <c>SeriesGroup</c>): adds a series to the collection with this name, creating it when needed. Returns the collection id.</summary>
    Task<string> AddSeriesByNameAsync(string name, string seriesId, CancellationToken cancellationToken = default);
}
