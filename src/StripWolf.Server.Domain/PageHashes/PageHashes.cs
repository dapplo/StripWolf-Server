namespace StripWolf.Server.Domain;

/// <summary>
/// What an admin decided about a repeated page image (Komga's <c>PageHashKnown.Action</c>, the same names). The server never
/// changes a file: the two DELETE actions make readers skip the page (like a ComicInfo <c>Deleted</c> page) in every book of a
/// library with <c>hashPages</c>; IGNORE keeps the page and takes it off the list of repeated pages (docs/architecture.md,
/// "Repeated pages").
/// </summary>
public static class PageHashActions
{
    /// <summary>Skip the page, in the books there are now and the ones found later (Komga: deleted from the files during scans)</summary>
    public const string DeleteAuto = "DELETE_AUTO";

    /// <summary>Skip the page as well (Komga: deleted from the files when an admin asks); this server treats it like <see cref="DeleteAuto"/></summary>
    public const string DeleteManual = "DELETE_MANUAL";

    /// <summary>Not a page to skip: it stays and leaves the list of repeated pages</summary>
    public const string Ignore = "IGNORE";

    public static readonly IReadOnlyList<string> All = [DeleteAuto, DeleteManual, Ignore];

    /// <summary>Readers skip pages with this action</summary>
    public static bool Skips(string action) => action is DeleteAuto or DeleteManual;
}

/// <summary>
/// A page image an admin decided on (Komga's <c>PageHashKnownDto</c>, plus a page that shows it for the StripWolf API).
/// </summary>
/// <param name="Hash">XXH3-128 of the page's bytes, 32 lowercase hex characters (as Komga)</param>
/// <param name="Size">The page's size in bytes, null when unknown</param>
/// <param name="Action">One of <see cref="PageHashActions"/></param>
/// <param name="DeleteCount">Always 0: no page is ever deleted from a file</param>
/// <param name="MatchCount">Pages with this image in the libraries with <c>hashPages</c></param>
/// <param name="BookId">A book with the page (for its thumbnail), null when no book has it any more</param>
/// <param name="PageNumber">The page's number in <see cref="BookId"/>, 0 when none</param>
/// <param name="MediaType">The page's media type, "" when no book has it</param>
public sealed record PageHashKnown(string Hash, long? Size, string Action, int DeleteCount, int MatchCount, DateTime Created, DateTime LastModified,
    string? BookId = null, int PageNumber = 0, string MediaType = "", int? Width = null, int? Height = null);

/// <summary>
/// A page image found in several books of the libraries with <c>hashPages</c> that no admin decided on yet (Komga's
/// <c>PageHashUnknownDto</c>, plus the counts and a page that shows it for the StripWolf API)
/// </summary>
/// <param name="MatchCount">Pages with this image (Komga counts pages)</param>
/// <param name="BookCount">Books with the page</param>
/// <param name="SeriesCount">Series with the page</param>
public sealed record PageHashUnknown(string Hash, long? Size, int MatchCount, int BookCount, int SeriesCount, string BookId, int PageNumber,
    string MediaType, int? Width, int? Height);

/// <summary>One page with a given image (Komga's <c>PageHashMatchDto</c>, plus the book and series for the StripWolf API)</summary>
/// <param name="Url">The book file's path on the server</param>
/// <param name="PageNumber">1-based</param>
public sealed record PageHashMatch(string BookId, string Url, int PageNumber, string FileName, long FileSize, string MediaType,
    string SeriesId, string SeriesTitle, string BookTitle, string LibraryId, bool Skipped);

/// <summary>A page whose bytes must be hashed: its CRC-32 and size repeat in other books (see docs/architecture.md, "Repeated pages")</summary>
public sealed record PageToHash(string BookId, int Number);
