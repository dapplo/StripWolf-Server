using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Contracts.StripWolf;

/// <summary>The marks of <see cref="ReadingMarkDto.Mark"/> (docs/stripwolf-api.md, "Want to read and set aside")</summary>
public static class ReadingMarks
{
    /// <summary>A book or series the caller still wants to read; ends when it is read</summary>
    public const string WantToRead = "wantToRead";

    /// <summary>A series that stays out of "Keep reading" and "Up next"; ends when the caller reads in it again</summary>
    public const string SetAside = "setAside";

    /// <summary>Items per <c>PUT reading-marks</c></summary>
    public const int BatchMaxItems = 500;
}

/// <summary>A mark the caller has now: <c>GET /api/stripwolf/v1/reading-marks</c></summary>
/// <param name="Mark">One of <see cref="ReadingMarks"/></param>
/// <param name="SeriesId">The marked series, null for a book</param>
/// <param name="BookId">The marked book, null for a series</param>
/// <param name="Date">When it was set</param>
public sealed record ReadingMarkDto(string Mark, string? SeriesId, string? BookId, DateTimeOffset Date);

/// <summary><c>PUT /api/stripwolf/v1/reading-marks</c>: sets marks or takes them away; each wins only if its timestamp is newer (last writer wins)</summary>
/// <param name="Items">At most <see cref="ReadingMarks.BatchMaxItems"/> changes</param>
public sealed record ReadingMarkBatchRequestDto(IReadOnlyList<ReadingMarkBatchItemDto> Items);

/// <summary>One change of <see cref="ReadingMarkBatchRequestDto"/>, of a series or a book</summary>
/// <param name="Mark">One of <see cref="ReadingMarks"/>; a book can only be <see cref="ReadingMarks.WantToRead"/></param>
/// <param name="Set">Sets the mark (again), or takes it away</param>
/// <param name="SeriesId">The series, null for a book</param>
/// <param name="BookId">The book, null for a series</param>
/// <param name="Timestamp">When the change was made on the device; null: now</param>
public sealed record ReadingMarkBatchItemDto(string Mark, bool Set, string? SeriesId = null, string? BookId = null, DateTimeOffset? Timestamp = null);

/// <summary>The outcome of each change, in request order</summary>
/// <param name="Results">Each one of <see cref="ReadProgressBatchStatus"/>: <c>applied</c>, <c>stale</c> (the server has a newer change) or
/// <c>notFound</c> (no such book or series for the caller)</param>
public sealed record ReadingMarkBatchResponseDto(IReadOnlyList<string> Results);

/// <summary>An entry of <c>GET /api/stripwolf/v1/want-to-read</c>: a book or a series</summary>
public sealed record WantToReadDto(BookDto? Book, SeriesDto? Series, DateTimeOffset Added);

/// <summary>An entry of <c>GET /api/stripwolf/v1/reading-history</c>: a time the caller read in a book</summary>
/// <param name="Id">The entry, for <c>DELETE reading-history/{id}</c></param>
/// <param name="Book">The book as it is now, with the caller's progress</param>
/// <param name="Started">When the first page of that time was saved</param>
/// <param name="Ended">When the last one was</param>
/// <param name="FromPage">The page it began at (1-based)</param>
/// <param name="ToPage">The page it ended at</param>
/// <param name="Completed">The book was read to its end</param>
public sealed record ReadingHistoryDto(string Id, BookDto Book, DateTimeOffset Started, DateTimeOffset Ended, int FromPage, int ToPage, bool Completed);
