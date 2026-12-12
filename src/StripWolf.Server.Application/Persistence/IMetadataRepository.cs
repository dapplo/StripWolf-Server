using StripWolf.Server.Domain;

namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>MetadataRepository</c></summary>
public interface IMetadataRepository
{
    /// <summary>
    /// Applies a series metadata patch with Komga's semantics (see <see cref="SeriesMetadataUpdate"/>). Returns false when the
    /// series is not accessible. Throws <see cref="ArgumentException"/> for invalid values (blank title, negative age rating ...).
    /// </summary>
    Task<bool> PatchSeriesAsync(string seriesId, SeriesMetadataUpdate patch, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies a book metadata patch with Komga's semantics (see <see cref="BookMetadataUpdate"/>; ISBN keeps digits only).
    /// A patched number/numberSort is kept on later renumbering. Returns false when the book is not accessible.
    /// </summary>
    Task<bool> PatchBookAsync(string bookId, BookMetadataUpdate patch, LibraryAccess access, CancellationToken cancellationToken = default);
}
