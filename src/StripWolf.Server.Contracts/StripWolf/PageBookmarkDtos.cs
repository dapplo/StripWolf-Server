using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Contracts.StripWolf;

/// <summary>
/// The caller's own bookmark on a page (docs/stripwolf-api.md, "Page bookmarks"). The bookmarks inside the file are
/// <see cref="PageDto.Bookmark"/>.
/// </summary>
/// <param name="Page">1-based page number</param>
/// <param name="Note">The reader's words, empty without; at most <see cref="PageBookmarkLimits.NoteMaxLength"/> characters</param>
/// <param name="Created">When it was set</param>
/// <param name="LastModified">When it was set or its note changed last</param>
public sealed record PageBookmarkDto(int Page, string Note, DateTimeOffset Created, DateTimeOffset LastModified);

/// <summary>All bookmarks the caller has in a book, in page order (<c>bookmarks</c> of <see cref="SyncResponseDto"/>)</summary>
public sealed record BookBookmarksDto(string BookId, IReadOnlyList<PageBookmarkDto> Bookmarks);

/// <summary>An entry of <c>GET /api/stripwolf/v1/bookmarks</c>: a book and the caller's bookmarks in it</summary>
public sealed record BookmarkedBookDto(BookDto Book, IReadOnlyList<PageBookmarkDto> Bookmarks);

/// <summary><c>PUT /api/stripwolf/v1/books/{id}/bookmarks/{page}</c>: sets the bookmark or changes its note</summary>
/// <param name="Note">The reader's words; null keeps the note the bookmark has</param>
public sealed record PageBookmarkUpdateDto(string? Note = null);

/// <summary><c>PUT /api/stripwolf/v1/bookmarks</c>: changes made offline; each wins only if its timestamp is newer (last writer wins)</summary>
/// <param name="Items">At most <see cref="PageBookmarkLimits.BatchMaxItems"/> changes</param>
public sealed record PageBookmarkBatchRequestDto(IReadOnlyList<PageBookmarkBatchItemDto> Items);

/// <summary>One change of <see cref="PageBookmarkBatchRequestDto"/></summary>
/// <param name="BookId">The book</param>
/// <param name="Page">1-based page number</param>
/// <param name="Timestamp">When the change was made on the device</param>
/// <param name="Note">The reader's words; null keeps the note the bookmark has</param>
/// <param name="Deleted">Removes the bookmark</param>
public sealed record PageBookmarkBatchItemDto(string BookId, int Page, DateTimeOffset Timestamp, string? Note = null, bool Deleted = false);

/// <summary>The outcome of each change, in request order</summary>
public sealed record PageBookmarkBatchResponseDto(IReadOnlyList<PageBookmarkBatchResultDto> Results);

/// <summary>The outcome of one change</summary>
/// <param name="BookId">The book</param>
/// <param name="Page">The page</param>
/// <param name="Status">One of <see cref="ReadProgressBatchStatus"/>: <c>applied</c>, <c>stale</c> (the server has a newer change),
/// <c>notFound</c> (no such book for the caller) or <c>invalid</c> (no such page)</param>
/// <param name="Current">The bookmark after the operation, null when the page has none</param>
public sealed record PageBookmarkBatchResultDto(string BookId, int Page, string Status, PageBookmarkDto? Current);

/// <summary>Bounds of the bookmark endpoints (requests beyond them are answered 400)</summary>
public static class PageBookmarkLimits
{
    /// <summary>Characters of a note</summary>
    public const int NoteMaxLength = 500;

    /// <summary>Changes per <c>PUT bookmarks</c></summary>
    public const int BatchMaxItems = 1000;
}
