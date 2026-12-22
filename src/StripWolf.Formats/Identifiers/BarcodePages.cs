using StripWolf.Formats.Images;

namespace StripWolf.Formats.Identifiers;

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
    /// The page numbers (1-based) to read, in order, when the pages' sizes and types are known: as <see cref="Candidates(int)"/>, but
    /// with the back cover found behind pages a scanner added after it (<see cref="BookCovers.BackCoverCandidates"/>)
    /// </summary>
    public static IReadOnlyList<int> Candidates(IReadOnlyList<BookPageShape> book)
    {
        var pages = new List<int>(BookCovers.BackCoverCandidates(book));
        for (var page = 1; page <= 1 + IndiciaPages && page <= book.Count; page++)
        {
            if (!pages.Contains(page))
            {
                pages.Add(page);
            }
        }
        return pages;
    }

    /// <summary>
    /// The reader version that looks for the back cover behind added pages (<see cref="Candidates(IReadOnlyList{BookPageShape})"/>):
    /// it reads other pages only of books whose last page is marked or has another shape than the front cover
    /// </summary>
    public const int AddedPagesVersion = 5;

    /// <summary>
    /// A page is reduced by halves for the barcode search only while its longest edge stays at least this long. 2400 since reader
    /// version <see cref="LargePagesVersion"/>: with 1800 before, a page of 3600 pixels (a digital album of 2560 x 3600) was halved to
    /// 1800 and its small barcode fell below two pixels per bar.
    /// </summary>
    public const int MinLongEdge = 2400;

    /// <summary>The value of <see cref="MinLongEdge"/> before reader version <see cref="LargePagesVersion"/></summary>
    public const int MinLongEdgeBefore = 1800;

    /// <summary>The reader version that raised <see cref="MinLongEdge"/>: it reads differently only the pages of <see cref="IsReadLarger"/></summary>
    public const int LargePagesVersion = 4;

    /// <summary>
    /// The long edges the old and the new <see cref="MinLongEdge"/> reduce differently: from a multiple of the old limit up to the
    /// same multiple of the new one, for each halving (the reduction stops at an eighth)
    /// </summary>
    public static IReadOnlyList<(int From, int To)> LargerRanges { get; } =
        [(MinLongEdgeBefore * 2, MinLongEdge * 2 - 1), (MinLongEdgeBefore * 4, MinLongEdge * 4 - 1), (MinLongEdgeBefore * 8, MinLongEdge * 8 - 1)];

    /// <summary>
    /// Whether a page with this long edge is searched at a larger size since reader version <see cref="LargePagesVersion"/>: the
    /// only pages a book searched without success by the version before is worth searching again for
    /// </summary>
    public static bool IsReadLarger(int longEdge)
    {
        foreach (var (from, to) in LargerRanges)
        {
            if (longEdge >= from && longEdge <= to)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// True when the back cover need not be read again: the book's stored result at its current file state is "none" by the reader
    /// that read only the back cover (<paramref name="noneByVersion"/>), and the reader now (<paramref name="readerVersion"/>) reads
    /// back covers the same way. Saves re-reading the back covers of a library searched before the front pages were added.
    /// </summary>
    public static bool BackCoverDone(int? noneByVersion, int readerVersion) =>
        noneByVersion == BackCoverOnlyVersion && readerVersion == FrontPagesVersion;

    /// <summary>
    /// <see cref="BackCoverDone(int?, int)"/> for every reader since: also true for a later reader, unless it reads a back cover with
    /// the long edge <paramref name="backCoverLongEdge"/> at a larger size than before (<see cref="IsReadLarger"/>)
    /// </summary>
    public static bool BackCoverDone(int? noneByVersion, int readerVersion, int backCoverLongEdge) =>
        noneByVersion == BackCoverOnlyVersion && readerVersion >= FrontPagesVersion
        && !(readerVersion >= LargePagesVersion && IsReadLarger(backCoverLongEdge));
}
