using StripWolf.Server.Domain;

namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>LibraryRepository</c></summary>
public interface ILibraryRepository
{
    /// <summary>The libraries the caller can see, sorted by name. Remember Komga hides <c>root</c> from non-admins.</summary>
    Task<List<Library>> ListAsync(LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>One library, null when unknown or not visible</summary>
    Task<Library?> GetAsync(string libraryId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>Creates a library (the host validates name/root and checks for overlapping roots)</summary>
    Task<Library> CreateAsync(LibraryCreation creation, CancellationToken cancellationToken = default);

    /// <summary>Applies a PATCH (null/absent fields kept); null when the library does not exist</summary>
    Task<Library?> UpdateAsync(string libraryId, LibraryUpdate update, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a library with all its series, books, progress and thumbnails rows. Returns the thumbnail file names that were
    /// referenced (relative to the thumbnails folder) so the host can delete the files, or null when the library did not exist.
    /// </summary>
    Task<List<string>?> DeleteAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>Marks a library unavailable (root missing) or available again; false when it does not exist</summary>
    Task<bool> SetUnavailableAsync(string libraryId, bool unavailable, CancellationToken cancellationToken = default);

    /// <summary>
    /// <c>GET /api/stripwolf/v1/libraries/stats</c>: totals of every library <paramref name="access"/> can see, sorted by name, counted
    /// over what the caller sees (the books and series of the Komga lists) with the read state of <paramref name="userId"/>. Two grouped
    /// queries (books with their media and the caller's progress, series); no file is touched. <paramref name="withDiskSize"/> (admins)
    /// adds the size of every known file of the library, hidden ones included.
    /// </summary>
    Task<List<LibraryStats>> StatsAsync(string userId, LibraryAccess access, bool withDiskSize, CancellationToken cancellationToken = default);

    /// <summary>
    /// <c>GET admin/libraries/{id}/details</c>: the detailed statistics of a library (file formats, file sizes, pages, page images) over
    /// every file of it the server knows; null when the library does not exist. Reads every book and page of the library: on demand only.
    /// </summary>
    Task<LibraryDetailStats?> DetailStatsAsync(string libraryId, CancellationToken cancellationToken = default);

    /// <summary>Records the end of a completed scan (the "last seen" of the library's ignored files)</summary>
    Task SetLastScanAsync(string libraryId, CancellationToken cancellationToken = default);
}
