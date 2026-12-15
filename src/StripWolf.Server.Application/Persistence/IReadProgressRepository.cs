namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>ReadProgressRepository</c></summary>
public interface IReadProgressRepository
{
    /// <summary>The user's progress on a book, null when unread or not accessible</summary>
    Task<ReadProgress?> GetAsync(string userId, string bookId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary><c>PATCH /api/v1/books/{id}/read-progress</c> with Komga's rules (page in 1..pageCount; completed=true means the last page)</summary>
    Task<ReadProgressResult> UpdateAsync(string userId, string bookId, ReadProgressUpdate update, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary><c>DELETE /api/v1/books/{id}/read-progress</c> (mark unread). false when the book is not accessible.</summary>
    Task<bool> DeleteAsync(string userId, string bookId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary><c>POST /api/v1/series/{id}/read-progress</c>: every non-deleted book of the series becomes read. false when not accessible.</summary>
    Task<bool> MarkSeriesReadAsync(string userId, string seriesId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary><c>DELETE /api/v1/series/{id}/read-progress</c>: every book of the series becomes unread. false when not accessible.</summary>
    Task<bool> MarkSeriesUnreadAsync(string userId, string seriesId, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>
    /// <c>PUT /api/stripwolf/v1/read-progress</c>: applies a batch in one transaction; each item wins only when its timestamp is
    /// newer than the stored progress (last writer wins). Results are in request order.
    /// </summary>
    Task<ReadProgressBatchResponse> ApplyBatchAsync(string userId, IReadOnlyList<ReadProgressBatchItem> items, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>
    /// <c>PUT /api/stripwolf/v1/series/read-progress</c>: marks many series read or unread in one transaction; returns how many of
    /// them were accessible (the others are skipped)
    /// </summary>
    Task<int> MarkSeriesManyAsync(string userId, IReadOnlyList<string> seriesIds, bool completed, LibraryAccess access, CancellationToken cancellationToken = default);
}
