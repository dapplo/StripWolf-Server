using StripWolf.Server.Domain;

namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>IgnoredFileRepository</c></summary>
public interface IIgnoredFileRepository
{
    /// <summary>
    /// One page of the list, ordered by library name and path. <paramref name="reason"/> filters by one of
    /// <see cref="IgnoredReasons"/>, <paramref name="search"/> by a part of the file name or path (case-insensitive).
    /// Only files of libraries (and series) <paramref name="access"/> can see are listed.
    /// </summary>
    Task<ResultPage<IgnoredFile>> ListAsync(LibraryAccess access, PageRequest page, string? libraryId = null, string? reason = null, string? search = null, CancellationToken cancellationToken = default);

    /// <summary>Counts per reason of the files <paramref name="access"/> can see</summary>
    Task<IgnoredSummary> SummaryAsync(LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>Counts per library (only libraries with entries) of the files <paramref name="access"/> can see, as <see cref="SummaryAsync"/></summary>
    Task<Dictionary<string, IgnoredSummary>> SummaryByLibraryAsync(LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets (or with null removes) the admin's decision for the file of a book that <paramref name="access"/> can see, ignored or not,
    /// and applies it at once (the book joins or leaves the catalogue). False when there is no such book.
    /// </summary>
    Task<bool> SetOverrideAsync(string bookId, FileOverride? action, string? userId, LibraryAccess access, CancellationToken cancellationToken = default);
}
