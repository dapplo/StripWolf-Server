namespace StripWolf.Server.Application.Barcodes;

/// <summary>
/// Which pages of a book the barcode search reads (docs/architecture.md, "Barcodes"), in this order, stopping at the first barcode:
/// the back cover (the last page: albums, trade paperbacks and manga print their ISBN there), the front cover (US comics of the
/// 1980s to 2000s print their UPC in a box in its lower left corner, often sideways), then pages 2 and 3 (the indicia of later US
/// comics, with the UPC next to the publisher's lines). Thread-safe.
/// </summary>
public static class BarcodePages
{
    /// <summary>The inner pages after the front cover that are read (2 and 3)</summary>
    public const int IndiciaPages = 2;

    /// <summary>The last reader version that read only the back cover</summary>
    public const int BackCoverOnlyVersion = 2;

    /// <summary>The first reader version that reads the front pages too, and that reads the back cover exactly as <see cref="BackCoverOnlyVersion"/> did</summary>
    public const int FrontPagesVersion = 3;

    /// <summary>The page numbers (1-based) to read, in order; each page once (a book of one page has only its cover)</summary>
    public static IReadOnlyList<int> Candidates(int pageCount)
    {
        if (pageCount < 1)
        {
            return [];
        }
        var pages = new List<int>(2 + IndiciaPages) { pageCount };
        for (var page = 1; page <= 1 + IndiciaPages && page < pageCount; page++)
        {
            pages.Add(page);
        }
        return pages;
    }

    /// <summary>
    /// True when the back cover need not be read again: the book's stored result at its current file state is "none" by the reader
    /// that read only the back cover (<paramref name="noneByVersion"/>), and the reader now (<paramref name="readerVersion"/>) reads
    /// back covers the same way. Saves re-reading the back covers of a library searched before the front pages were added.
    /// </summary>
    public static bool BackCoverDone(int? noneByVersion, int readerVersion) =>
        noneByVersion == BackCoverOnlyVersion && readerVersion == FrontPagesVersion;
}
