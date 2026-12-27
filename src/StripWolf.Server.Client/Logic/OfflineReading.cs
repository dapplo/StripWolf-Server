using StripWolf.Server.Client.Services;
using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Client.Logic;

/// <summary>A comic on this device, or one that is to be stored on it (js/offline.js, <c>list</c>)</summary>
public sealed record OfflineBook
{
    public string Id { get; init; } = "";

    public string SeriesId { get; init; } = "";

    public string Title { get; init; } = "";

    public string SeriesTitle { get; init; } = "";

    public string Number { get; init; } = "";

    public float NumberSort { get; init; }

    /// <summary>The cover's address; its image is stored with the pages</summary>
    public string? Cover { get; init; }

    public int Pages { get; init; }

    /// <summary>Pages stored so far</summary>
    public int Stored { get; init; }

    public double Bytes { get; init; }

    /// <summary>When it was opened last (or chosen), in milliseconds since 1970</summary>
    public double Opened { get; init; }

    /// <summary>The user keeps it; otherwise it was opened in the reader and goes when others need the room</summary>
    public bool Pinned { get; init; }

    public bool Complete { get; init; }

    /// <summary>There was no room for (all of) it</summary>
    public bool Full { get; init; }

    /// <summary>Its turn to be stored is still to come</summary>
    public bool Waiting => Pinned && !Complete && !Full;

    /// <summary>What the list shows of a book, known before anything of it is stored</summary>
    public static OfflineBook Of(BookDto book, string? seriesTitle = null) => new()
    {
        Id = book.Id,
        SeriesId = book.SeriesId,
        Title = book.Metadata.Title,
        SeriesTitle = seriesTitle ?? book.SeriesTitle,
        Number = book.Metadata.Number,
        NumberSort = book.Metadata.NumberSort,
        Cover = LiveUpdates.CoverUrl("books", book.Id, book.ThumbnailId),
        Pages = book.Media.PagesCount,
    };
}

/// <summary>What js/offline.js is told about a book; the rest of <see cref="OfflineBook"/> is the store's own</summary>
public sealed record OfflineDescription(string Id, string SeriesId, string Title, string SeriesTitle, string Number, float NumberSort, string? Cover, int Pages)
{
    public OfflineDescription(OfflineBook book)
        : this(book.Id, book.SeriesId, book.Title, book.SeriesTitle, book.Number, book.NumberSort, book.Cover, book.Pages)
    {
    }
}

/// <summary>
/// Which comics this browser keeps for reading offline (js/offline.js): the ones the user chose, and the ones opened last, as many as
/// fit into the space the user gives them
/// </summary>
public static class OfflineReading
{
    /// <summary>Opened comics are not kept</summary>
    public const int Off = 0;

    /// <summary>Until the user chooses: about 25 comics</summary>
    public const int DefaultMegabytes = 1024;

    /// <summary>The choices offered, in MB</summary>
    public static IReadOnlyList<int> Choices { get; } = [Off, 512, 1024, 2048, 5120, 10240];

    /// <summary>A stored value as one of the <see cref="Choices"/>: anything else becomes the next smaller choice</summary>
    public static int Normalized(int megabytes) => Choices.Where(c => c <= Math.Max(Off, megabytes)).Max();

    /// <summary>Books the reader can show, so that can be kept</summary>
    public static bool CanKeep(BookDto book) => book is { Deleted: false, Media: { Status: "READY", PagesCount: > 0 } };

    /// <summary>
    /// The API answers the reader opens a book with, as <see cref="ApiClient"/> asks for them, and the cover for the list of kept comics
    /// </summary>
    public static string[] Answers(BookDto book)
    {
        var url = $"api/stripwolf/v1/books/{Uri.EscapeDataString(book.Id)}";
        string[] answers = [url, url + "/pages", url + "/panels", url + "/bookmarks", url + "/next", url + "/previous", $"api/stripwolf/v1/series/{Uri.EscapeDataString(book.SeriesId)}"];
        return LiveUpdates.CoverUrl("books", book.Id, book.ThumbnailId) is { } cover ? [.. answers, cover] : answers;
    }

    /// <summary>The page images of a book, the ones read next first: from <paramref name="page"/> to the end, then the pages before it</summary>
    public static string[] Pages(BookDto book, IReadOnlyList<PageDto> pages, int page) =>
        [.. pages.Where(p => p.Number >= page).Concat(pages.Where(p => p.Number < page))
            .Select(p => PageImages.Url(book.Id, p.Number, p.MediaType, 0, PageImages.Version(book)))];

    /// <summary>The books the user keeps, series by series</summary>
    public static IReadOnlyList<OfflineBook> Kept(IEnumerable<OfflineBook> books) =>
        [.. books.Where(b => b.Pinned).OrderBy(b => b.SeriesTitle, StringComparer.CurrentCultureIgnoreCase).ThenBy(b => b.SeriesId, StringComparer.Ordinal)
            .ThenBy(b => b.NumberSort).ThenBy(b => b.Title, StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>The books that are there because they were opened, the last one first</summary>
    public static IReadOnlyList<OfflineBook> Opened(IEnumerable<OfflineBook> books) => [.. books.Where(b => !b.Pinned).OrderByDescending(b => b.Opened)];
}
