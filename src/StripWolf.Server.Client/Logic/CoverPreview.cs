using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Client.Logic;

/// <summary>
/// Which picture the book page shows full size when a person clicks its cover. The cover thumbnail is small (the server's thumbnail
/// box), so a generated cover is shown as the page it was made from, at full size, the way the reader would show it: the first page
/// whose ComicInfo type holds FrontCover, else page 1 (the server's <c>ComicInfoPages.CoverPage</c>). A poster a person uploaded or
/// one found next to the file is not a page of the book, so it is shown itself.
/// </summary>
public static class CoverPreview
{
    /// <summary>The thumbnail type of a cover the server made from a page of the book</summary>
    public const string Generated = "GENERATED";

    /// <summary>
    /// True when the selected poster is a page of the book (or nothing is selected, so the server shows the generated one): the full
    /// page is the better picture then
    /// </summary>
    public static bool IsPage(IReadOnlyList<ThumbnailBookDto> thumbnails)
    {
        var selected = thumbnails.FirstOrDefault(thumbnail => thumbnail.Selected);
        return selected is null || selected.Type == Generated;
    }

    /// <summary>The selected poster that is not a page (uploaded or local artwork), null when the cover is a page</summary>
    public static ThumbnailBookDto? Poster(IReadOnlyList<ThumbnailBookDto> thumbnails) =>
        IsPage(thumbnails) ? null : thumbnails.First(thumbnail => thumbnail.Selected);

    /// <summary>The front cover among <paramref name="pages"/>: the first FrontCover page, else the first page; null without pages</summary>
    public static PageDto? CoverPage(IReadOnlyList<PageDto> pages)
    {
        if (pages.Count == 0)
        {
            return null;
        }
        return pages.FirstOrDefault(page => page.Type is { } type
                   && type.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("FrontCover", StringComparer.OrdinalIgnoreCase))
               ?? pages.MinBy(page => page.Number);
    }

    /// <summary>The URL of a poster that is not a page (<c>GET books/{id}/thumbnails/{thumbnailId}</c>, the stored file as it was uploaded)</summary>
    public static string PosterUrl(string bookId, string thumbnailId) =>
        $"api/stripwolf/v1/books/{Uri.EscapeDataString(bookId)}/thumbnails/{Uri.EscapeDataString(thumbnailId)}";
}
