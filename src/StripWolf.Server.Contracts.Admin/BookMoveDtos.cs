namespace StripWolf.Server.Contracts.Admin;

/// <summary>Body of <c>POST /api/stripwolf/v1/admin/books/move/options</c>: the books to move (1 to 1000)</summary>
public sealed record BookMoveOptionsRequestDto(List<string> BookIds);

/// <summary>Where the books can go (docs/loose-books.md)</summary>
/// <param name="LibraryIds">The libraries the books are in: a series only takes books of its own library</param>
/// <param name="Series">The series of that library by title when it is one, else empty</param>
/// <param name="AwayFromFolder">How many of the books are in another series than the one of their folder; they can be moved back</param>
public sealed record BookMoveOptionsDto(List<string> LibraryIds, List<BookMoveSeriesDto> Series, int AwayFromFolder);

/// <param name="Folder">Its folder relative to the library's, to tell series of the same title apart</param>
public sealed record BookMoveSeriesDto(string Id, string Title, string Folder);

/// <summary>Body of <c>POST /api/stripwolf/v1/admin/books/move</c></summary>
/// <param name="BookIds">1 to 1000 books</param>
/// <param name="SeriesId">The series they go to; null: back to the series of the folder their files lie in</param>
public sealed record BookMoveRequestDto(List<string> BookIds, string? SeriesId);

/// <summary>What a move did: books moved, and books skipped (unknown, file gone, or in another library than the series)</summary>
public sealed record BookMoveResultDto(int Moved, int Skipped);
