namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>ReadingMarkRepository</c></summary>
public interface IReadingMarkRepository
{
    /// <summary>The marks the user has now, newest first (those that ended by reading are left out)</summary>
    Task<IReadOnlyList<ReadingMark>> ListAsync(string userId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>The books and series the user wants to read, the one marked last first. <paramref name="libraryIds"/> narrows to some libraries.</summary>
    Task<ResultPage<WantToReadEntry>> WantToReadAsync(string userId, LibraryAccess access, PageRequest page, IReadOnlyCollection<string>? libraryIds = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies changes in one transaction and in order; each wins only when its timestamp is not older than the stored change of that
    /// mark (last writer wins). Results are in request order.
    /// </summary>
    Task<IReadOnlyList<ReadingMarkOutcome>> ApplyAsync(string userId, IReadOnlyList<ReadingMarkChange> changes, LibraryAccess access, CancellationToken cancellationToken = default);
}

/// <summary>Outcome of a mark change</summary>
public enum ReadingMarkOutcome
{
    /// <summary>Stored</summary>
    Applied,
    /// <summary>The stored change is newer; nothing changed</summary>
    Stale,
    /// <summary>No such book or series for the caller</summary>
    NotFound,
}

/// <summary>A change of a user's mark on a series or a book (exactly one of them)</summary>
/// <param name="Set">Sets the mark, or takes it away</param>
/// <param name="Timestamp">When the change was made (UTC)</param>
public sealed record ReadingMarkChange(ReadingMarkKind Kind, string? SeriesId, string? BookId, bool Set, DateTime Timestamp);
