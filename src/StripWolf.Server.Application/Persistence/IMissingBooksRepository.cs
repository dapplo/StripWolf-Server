namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>MissingBooksRepository</c> (docs/missing-books.md)</summary>
public interface IMissingBooksRepository
{
    /// <summary>The series (no one-shots, nothing deleted) of a library, or of all when null, that the caller can see, by title, with their books' numbers</summary>
    Task<List<SeriesNumbers>> SeriesAsync(string? libraryId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>One series as <see cref="SeriesAsync"/> lists it, null when it is not among those</summary>
    Task<SeriesNumbers?> OneSeriesAsync(string seriesId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>The decisions about series, by series id</summary>
    Task<Dictionary<string, MissingChoice>> ChoicesAsync(CancellationToken cancellationToken = default);

    /// <summary>Stores a decision; <see cref="MissingChoice.None"/>'s values delete it</summary>
    Task SaveChoiceAsync(string seriesId, MissingChoice choice, CancellationToken cancellationToken = default);

    /// <summary>The look-ups on remotes: of one series when set, else of every series</summary>
    Task<List<MissingRemoteCheck>> ChecksAsync(string? seriesId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores a look-up and, when it worked, the books it found in place of the earlier ones (a failed one keeps them). Nothing when
    /// the series or the remote is gone meanwhile.
    /// </summary>
    Task SaveCheckAsync(MissingRemoteCheck check, IReadOnlyList<MissingRemoteBook> books, CancellationToken cancellationToken = default);

    /// <summary>The books found on remotes (of one series when set), each with the state of its newest retrieval</summary>
    Task<List<MissingRemoteBook>> BooksAsync(string? seriesId, CancellationToken cancellationToken = default);
}
