using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Client.Logic;

/// <summary>
/// Which comics this browser keeps for reading offline (js/offline.js): the ones opened last, as many as fit into the space the user
/// gives them
/// </summary>
public static class OfflineReading
{
    /// <summary>Nothing is kept</summary>
    public const int Off = 0;

    /// <summary>Until the user chooses: about 25 comics</summary>
    public const int DefaultMegabytes = 1024;

    /// <summary>The choices offered, in MB</summary>
    public static IReadOnlyList<int> Choices { get; } = [Off, 512, 1024, 2048, 5120, 10240];

    /// <summary>A stored value as one of the <see cref="Choices"/>: anything else becomes the next smaller choice</summary>
    public static int Normalized(int megabytes) => Choices.Where(c => c <= Math.Max(Off, megabytes)).Max();

    /// <summary>The API answers the reader opens a book with, as <see cref="Services.ApiClient"/> asks for them</summary>
    public static string[] Answers(BookDto book)
    {
        var url = $"api/stripwolf/v1/books/{Uri.EscapeDataString(book.Id)}";
        return [url, url + "/pages", url + "/panels", $"api/stripwolf/v1/series/{Uri.EscapeDataString(book.SeriesId)}"];
    }

    /// <summary>The page images of a book, the ones read next first: from <paramref name="page"/> to the end, then the pages before it</summary>
    public static string[] Pages(BookDto book, IReadOnlyList<PageDto> pages, int page) =>
        [.. pages.Where(p => p.Number >= page).Concat(pages.Where(p => p.Number < page))
            .Select(p => PageImages.Url(book.Id, p.Number, p.MediaType, 0, PageImages.Version(book)))];
}
