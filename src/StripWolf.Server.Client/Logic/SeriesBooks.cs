using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Client.Logic;

/// <summary>
/// The series page's books: compact rows (<c>GET /api/stripwolf/v1/series/{id}/book-rows</c>) turned into the <see cref="BookDto"/>s the
/// book cards and rows show, and how many of them are rendered at first. The cards need only id, number, title, page count, release
/// date and the caller's progress, so the rest of the DTO keeps its defaults.
/// </summary>
public static class SeriesBooks
{
    /// <summary>Cards rendered at first (ten rows of a wide window); more follow as the list scrolls into view</summary>
    public const int FirstRender = 60;

    /// <summary>Cards added each time the end of the rendered list comes near</summary>
    public const int RenderStep = 120;

    public static List<BookDto> ToBooks(SeriesBookListDto list) => list.Books.Select(row => ToBook(list.SeriesId, row)).ToList();

    public static BookDto ToBook(string seriesId, SeriesBookRowDto row) => new()
    {
        Id = row.Id,
        SeriesId = seriesId,
        Deleted = row.Deleted,
        Media = new MediaDto { Status = row.MediaStatus, PagesCount = row.Pages },
        Metadata = new BookMetadataDto { Title = row.Title, Number = row.Number, NumberSort = row.NumberSort, ReleaseDate = row.ReleaseDate },
        ReadProgress = row.ReadPage is { } page ? new ReadProgressDto { Page = page, Completed = row.Completed } : null,
        ThumbnailId = row.CoverETag,
    };

    /// <summary>What the book card shows of a book</summary>
    public static BookRowDto CardOf(BookDto book) => new(book.Id, book.SeriesId, book.SeriesTitle, book.Metadata.Number, book.Metadata.Title,
        book.Media.PagesCount, book.ReadProgress?.Page, book.ReadProgress?.Completed == true, book.ThumbnailId);

    /// <summary>How many cards to render: at least <see cref="FirstRender"/> (or what was shown before a reload), at most all</summary>
    public static int Shown(int total, int shownBefore) => Math.Min(total, Math.Max(FirstRender, shownBefore));
}
