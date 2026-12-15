namespace StripWolf.Server.Contracts.StripWolf;

/// <summary>
/// <c>GET /api/stripwolf/v1/page-hashes</c>: a page image an admin decided on (Komga's <c>PageHashKnownDto</c>, then a page that
/// shows it). Actions as Komga: <c>DELETE_AUTO</c> and <c>DELETE_MANUAL</c> make readers skip the page (<see cref="Komga.PageDto.Skip"/>),
/// <c>IGNORE</c> keeps it; files are never changed.
/// </summary>
/// <param name="Hash">XXH3-128 of the page's bytes, lowercase hex</param>
/// <param name="DeleteCount">Always 0: no page is ever deleted from a file</param>
/// <param name="MatchCount">Pages with this image in the libraries with <c>hashPages</c></param>
/// <param name="BookId">A book with the page (for <c>books/{bookId}/pages/{pageNumber}/thumbnail</c>), null when none has it</param>
public sealed record PageHashKnownDto(string Hash, long? Size, string Action, int DeleteCount, int MatchCount, DateTime Created, DateTime LastModified,
    string? BookId, int PageNumber, string MediaType, int? Width, int? Height);

/// <summary>
/// <c>GET /api/stripwolf/v1/page-hashes/unknown</c>: a page image found in several books that no admin decided on (Komga's
/// <c>PageHashUnknownDto</c>, then the book and series counts and a page that shows it)
/// </summary>
/// <param name="MatchCount">Pages with this image</param>
public sealed record PageHashUnknownDto(string Hash, long? Size, int MatchCount, int BookCount, int SeriesCount, string BookId, int PageNumber,
    string MediaType, int? Width, int? Height);

/// <summary><c>GET /api/stripwolf/v1/page-hashes/{hash}</c>: one page with the image (Komga's <c>PageHashMatchDto</c>, then the book's names)</summary>
/// <param name="Url">The book file's path on the server</param>
/// <param name="PageNumber">1-based</param>
/// <param name="Skipped">Readers skip the page</param>
public sealed record PageHashMatchDto(string BookId, string Url, int PageNumber, string FileName, long FileSize, string MediaType,
    string SeriesId, string SeriesTitle, string BookTitle, string LibraryId, bool Skipped);

/// <summary>Body of <c>PUT /api/stripwolf/v1/page-hashes</c> (Komga's <c>PageHashCreationDto</c>)</summary>
/// <param name="Action"><c>DELETE_AUTO</c>, <c>DELETE_MANUAL</c> (both: skip the page) or <c>IGNORE</c></param>
public sealed record PageHashCreationDto(string? Hash, long? Size, string? Action);

/// <summary>The actions of <see cref="PageHashCreationDto.Action"/> and <see cref="PageHashKnownDto.Action"/> (Komga's names)</summary>
public static class PageHashActionNames
{
    /// <summary>Readers skip the page in every book, also in books added later</summary>
    public const string DeleteAuto = "DELETE_AUTO";

    /// <summary>Readers skip the page as well (Komga deletes it only when asked; this server never changes a file)</summary>
    public const string DeleteManual = "DELETE_MANUAL";

    /// <summary>Not a page to skip: it stays and leaves the list of repeated pages</summary>
    public const string Ignore = "IGNORE";
}
