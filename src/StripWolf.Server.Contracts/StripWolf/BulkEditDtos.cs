using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Contracts.StripWolf;

/// <summary>
/// <c>POST /api/stripwolf/v1/series/metadata/bulk</c> (admin): one change for many series (at most 1000 ids). The add and remove
/// lists change single genres, tags and sharing labels and keep the others; a set field replaces the value. Null or empty: unchanged.
/// Every changed field is locked, as an edit in the metadata editor locks it.
/// </summary>
public sealed record SeriesBulkEditDto(
    IReadOnlyList<string> SeriesIds,
    IReadOnlyList<string>? AddTags = null,
    IReadOnlyList<string>? RemoveTags = null,
    IReadOnlyList<string>? AddGenres = null,
    IReadOnlyList<string>? RemoveGenres = null,
    IReadOnlyList<string>? AddSharingLabels = null,
    IReadOnlyList<string>? RemoveSharingLabels = null,
    SeriesStatus? Status = null,
    string? Publisher = null,
    string? Language = null,
    int? AgeRating = null,
    ReadingDirection? ReadingDirection = null);

/// <summary>
/// <c>POST /api/stripwolf/v1/books/metadata/bulk</c> (admin): one change for many books (at most 1000 ids). Tags and authors are
/// added or removed one by one; <see cref="NumberShift"/> moves each book's number and sort number by the same amount (a number
/// that is not a plain number keeps its text). Every changed field is locked.
/// </summary>
public sealed record BookBulkEditDto(
    IReadOnlyList<string> BookIds,
    IReadOnlyList<string>? AddTags = null,
    IReadOnlyList<string>? RemoveTags = null,
    IReadOnlyList<AuthorDto>? AddAuthors = null,
    IReadOnlyList<AuthorDto>? RemoveAuthors = null,
    float? NumberShift = null);

/// <summary>The answer of a bulk edit: items changed, items that already had every value, ids not found (or not accessible)</summary>
public sealed record BulkEditResultDto(int Changed, int Unchanged, int NotFound);

/// <summary><c>PUT /api/stripwolf/v1/series/read-progress</c>: marks many series (at most 1000) read or unread for the caller</summary>
public sealed record SeriesReadProgressBulkDto(IReadOnlyList<string> SeriesIds, bool Completed);
