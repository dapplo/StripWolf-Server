namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>PageBookmarkRepository</c></summary>
public interface IPageBookmarkRepository
{
    /// <summary>The user's bookmarks of a book in page order, null when the book is not accessible</summary>
    Task<IReadOnlyList<PageBookmark>?> ListAsync(string userId, string bookId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>The books with bookmarks of the user, the one bookmarked last first, each with its bookmarks</summary>
    Task<ResultPage<BookmarkedBook>> ListBooksAsync(string userId, LibraryAccess access, PageRequest page, CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies changes in one transaction and in order; each wins only when its timestamp is not older than the stored change of that
    /// page (last writer wins). Results are in request order.
    /// </summary>
    Task<IReadOnlyList<PageBookmarkResult>> ApplyAsync(string userId, IReadOnlyList<PageBookmarkChange> changes, LibraryAccess access, CancellationToken cancellationToken = default);
}

/// <summary>Outcome of a bookmark change</summary>
public enum PageBookmarkOutcome
{
    /// <summary>Stored</summary>
    Applied,
    /// <summary>The stored bookmark (or its removal) is newer than the change's timestamp; nothing changed</summary>
    Stale,
    /// <summary>No such book for the caller</summary>
    NotFound,
    /// <summary>The book has no such page</summary>
    Invalid,
}

/// <summary>A change of a user's bookmark on a page</summary>
/// <param name="Note">The reader's words; null keeps the note it has</param>
/// <param name="Timestamp">When the change was made (UTC)</param>
/// <param name="Deleted">Removes the bookmark</param>
public sealed record PageBookmarkChange(string BookId, int Page, string? Note, DateTime Timestamp, bool Deleted = false);

/// <summary>Result of a change: the outcome and the bookmark after it (null when the page has none)</summary>
public sealed record PageBookmarkResult(string BookId, int Page, PageBookmarkOutcome Outcome, PageBookmark? Current);
