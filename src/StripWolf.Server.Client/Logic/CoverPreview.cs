using StripWolf.Formats.Images;
using StripWolf.Formats.Metadata;
using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Client.Logic;

/// <summary>
/// Which picture the book page shows full size when a person clicks its cover. The cover thumbnail is small (the server's thumbnail
/// box), so a generated cover is shown as the page it was made from, at full size, the way the reader would show it: the first page
/// whose ComicInfo type holds FrontCover, else the first page the reader does not skip (the server's rule, <c>ComicInfoPages.CoverPage</c>). A poster a person uploaded or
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

    /// <summary>The front cover among <paramref name="pages"/>: the first FrontCover page, else the first page a reader shows; null without pages</summary>
    public static PageDto? CoverPage(IReadOnlyList<PageDto> pages)
    {
        if (pages.Count == 0)
        {
            return null;
        }
        var ordered = pages.OrderBy(page => page.Number).ToList();
        var hidden = ordered.Index().Where(page => page.Item.Skip).Select(page => page.Index + 1).ToHashSet();
        return ordered[ComicInfoPages.CoverPage(ordered.ConvertAll(page => page.Type), hidden) - 1];
    }

    /// <summary>
    /// The back cover among <paramref name="pages"/>, for turning the book over in the full-size view: the last BackCover page, else
    /// the last page a reader shows (not Deleted, not a skipped repeated page such as a scanner's credit page, and with
    /// <paramref name="skipAds"/> not an advertisement), or the page before it when that last page looks like a picture a scanner
    /// added (<see cref="BookCovers.BackCoverCandidates"/>, the rule the barcode search uses). Null when there is no
    /// such page apart from the front cover, or when the front cover page is wider than tall: a scan of back and front together
    /// already shows the back.
    /// </summary>
    public static PageDto? BackPage(IReadOnlyList<PageDto> pages, bool skipAds)
    {
        var front = CoverPage(pages);
        if (front is null || front.Width > front.Height)
        {
            return null;
        }
        // the rule of Formats' BookCovers works on the pages in order
        var ordered = pages.OrderBy(page => page.Number).ToList();
        var shapes = ordered.ConvertAll(page => new BookPageShape(page.Width, page.Height, page.Type, page.Skip));
        return BookCovers.BackCoverCandidates(shapes, skipAds) is [var number, ..] ? ordered[number - 1] : null;
    }

    /// <summary>The URL of a poster that is not a page (<c>GET books/{id}/thumbnails/{thumbnailId}</c>, the stored file as it was uploaded)</summary>
    public static string PosterUrl(string bookId, string thumbnailId) =>
        $"api/stripwolf/v1/books/{Uri.EscapeDataString(bookId)}/thumbnails/{Uri.EscapeDataString(thumbnailId)}";
}
