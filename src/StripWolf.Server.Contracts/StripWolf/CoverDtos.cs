namespace StripWolf.Server.Contracts.StripWolf;

/// <summary>A part of a book's cover page, as fractions (0 to 1) of the page as it is shown: the corner and the size</summary>
public sealed record CoverCropDto(double Left, double Top, double Width, double Height);

/// <summary>The values of <see cref="BookCoverDto.Mode"/> and <see cref="BookCoverUpdateDto.Mode"/></summary>
public static class BookCoverModes
{
    /// <summary>The server chooses: a wrap-around scan (back cover, spine and front cover side by side) shows its front cover, any other page all of it</summary>
    public const string Automatic = "AUTOMATIC";

    /// <summary>A person chose the whole page</summary>
    public const string WholePage = "WHOLE_PAGE";

    /// <summary>A person chose a part of the page (<c>crop</c>)</summary>
    public const string Crop = "CROP";
}

/// <summary>
/// <c>GET /api/stripwolf/v1/books/{id}/cover[?page=n]</c>: which page a book's generated cover is made from (the first page typed
/// FrontCover, else 1) and which part of it. An uploaded or local-artwork poster may be the one shown instead (<c>books/{id}/thumbnails</c>).
/// </summary>
/// <param name="Page">The cover page, 1-based</param>
/// <param name="Mode">One of <see cref="BookCoverModes"/></param>
/// <param name="Crop">The part of the page the cover is made from now, also when the server chose it; null: the whole page</param>
/// <param name="AutomaticCrop">The part the server would choose (mode AUTOMATIC) for page <c>page</c> of the query, else for the
/// cover page; null: the whole page</param>
public sealed record BookCoverDto(int Page, string Mode, CoverCropDto? Crop, CoverCropDto? AutomaticCrop = null);

/// <summary>
/// <c>PUT /api/stripwolf/v1/books/{id}/cover</c> (admins): makes <see cref="Page"/> the front cover (its page type becomes FrontCover,
/// as a page type set in the panel editor) and the cover from the part <see cref="Mode"/> says; the generated cover becomes the shown
/// one again (uploaded posters stay offered). Answers the new <see cref="BookCoverDto"/>.
/// </summary>
/// <param name="Page">The cover page, 1-based</param>
/// <param name="Mode">One of <see cref="BookCoverModes"/></param>
/// <param name="Crop">With mode CROP: the part of the page, at least 5 % wide and high, inside the page</param>
public sealed record BookCoverUpdateDto(int Page, string Mode, CoverCropDto? Crop = null);

/// <summary>
/// <c>GET</c> and <c>PUT /api/stripwolf/v1/series/{id}/cover</c> (PUT for admins): the book whose cover the series shows, chosen by a
/// person; null: none. Choosing a book unselects the series' own posters (they stay offered); selecting or uploading a series poster
/// drops the chosen book. A PUT of null goes back to the automatic choice: uploaded posters are unselected (they stay offered), an image
/// next to the files (cover.jpg) shows if there is one, else the book the library's seriesCover setting picks.
/// </summary>
/// <param name="BookId">One of the series' books, or null</param>
public sealed record SeriesCoverDto(string? BookId);

/// <summary>
/// <c>POST /api/stripwolf/v1/covers/automatic</c> (admins): the covers of many books go back to the automatic choice, as mode AUTOMATIC
/// on their cover page in <c>PUT books/{id}/cover</c> (a wrap-around scan shows its front cover, any other page all of it; the generated
/// cover becomes the shown one again, uploaded posters stay offered). The books given and every book of the series given, at most 1000
/// ids in all; ids the caller cannot see are skipped.
/// </summary>
/// <param name="BookIds">Books</param>
/// <param name="SeriesIds">Series, for all their books</param>
public sealed record AutomaticCoversDto(IReadOnlyList<string>? BookIds = null, IReadOnlyList<string>? SeriesIds = null);

/// <summary>The answer of <c>POST covers/automatic</c> (202): how many books' covers are made again in the background</summary>
/// <param name="Books">The books queued</param>
public sealed record AutomaticCoversResultDto(int Books);
