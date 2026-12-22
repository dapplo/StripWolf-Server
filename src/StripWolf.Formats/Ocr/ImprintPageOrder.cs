using StripWolf.Formats.Images;

namespace StripWolf.Formats.Ocr;

/// <summary>Where an ISBN was found, counted from the front (page 2, 3 …) or from the back (1: the last inner page, 0: the back cover)</summary>
/// <param name="FromBack">Counted from the back: the page lies after the front pages <see cref="ImprintPages.Candidates"/> looks at</param>
/// <param name="Offset">From the front: the page number; from the back: pages before the end (0 is the back cover)</param>
public readonly record struct ImprintSlot(bool FromBack, int Offset)
{
    /// <summary>The slot of page <paramref name="page"/> (1-based) of a book of <paramref name="pageCount"/> pages</summary>
    public static ImprintSlot Of(int page, int pageCount) =>
        page < pageCount && page <= ImprintPages.FrontPages + 1 ? new ImprintSlot(false, page) : new ImprintSlot(true, Math.Max(0, pageCount - page));

    /// <summary>The back cover (read as a whole page, without the text page test)</summary>
    public bool IsBackCover => FromBack && Offset == 0;
}

/// <summary>
/// The order in which the OCR tries a library's pages (docs/ocr.md, "Which pages"): learned from where it found the library's ISBNs
/// so far. Below <see cref="MinFinds"/> finds the fixed order is kept (<see cref="ImprintPages.Candidates"/>, then the back cover);
/// from then on the pages, the back cover included, are tried by how often their slot held the ISBN, most often first (ties keep the
/// fixed order). Only the order changes: the same pages are looked at, so nothing is missed that the fixed order would find, it is
/// just found sooner.
/// </summary>
public sealed class ImprintPageOrder
{
    /// <summary>Finds on candidate pages a library needs before its own order is used</summary>
    public const int MinFinds = 50;

    /// <summary>The fixed order (no finds known)</summary>
    public static ImprintPageOrder Default { get; } = new(new Dictionary<ImprintSlot, int>());

    private readonly IReadOnlyDictionary<ImprintSlot, int> _hits;

    public ImprintPageOrder(IReadOnlyDictionary<ImprintSlot, int> hits)
    {
        _hits = hits;
        Finds = hits.Sum(hit => hit.Value);
    }

    /// <summary>The order from stored finds: (page, page count of its book, books)</summary>
    public static ImprintPageOrder From(IEnumerable<(int Page, int PageCount, int Count)> finds)
    {
        var hits = new Dictionary<ImprintSlot, int>();
        foreach (var (page, pageCount, count) in finds)
        {
            if (page < 1 || pageCount < 1 || page > pageCount)
            {
                continue;
            }
            var slot = ImprintSlot.Of(page, pageCount);
            hits[slot] = hits.GetValueOrDefault(slot) + count;
        }
        return new ImprintPageOrder(hits);
    }

    /// <summary>ISBNs found (the back cover included)</summary>
    public int Finds { get; }

    /// <summary>True when the learned order is used</summary>
    public bool Learned => Finds >= MinFinds;

    /// <summary>The finds per slot</summary>
    public IReadOnlyDictionary<ImprintSlot, int> Hits => _hits;

    /// <summary>
    /// The pages of a book to read, in order, with its back cover found behind pages a scanner added after it
    /// (<see cref="BookCovers.BackCoverCandidates"/>): the plan of the book that ends at its likeliest back cover, then the other pages
    /// that may be the back cover. A page far from the end that ComicInfo calls the back cover does not end the book.
    /// </summary>
    public IReadOnlyList<(int Page, bool BackCover)> Plan(IReadOnlyList<BookPageShape> pages)
    {
        var backs = BookCovers.BackCoverCandidates(pages);
        var end = backs.Count > 0 && pages.Count - backs[0] <= MaxPagesAfterBack ? backs[0] : pages.Count;
        var plan = Plan(end).ToList();
        plan.AddRange(backs.Select(page => (page, true)).Where(entry => !plan.Contains(entry)));
        return plan;
    }

    /// <summary>A back cover with more pages than this after it is not where the book ends</summary>
    private const int MaxPagesAfterBack = 10;

    /// <summary>
    /// The pages of a book of <paramref name="pageCount"/> pages to read, in order: the imprint page candidates and (books of 2 pages
    /// or more) the back cover, last in the fixed order, in its learned place otherwise
    /// </summary>
    public IReadOnlyList<(int Page, bool BackCover)> Plan(int pageCount)
    {
        var plan = ImprintPages.Candidates(pageCount).Select(page => (Page: page, BackCover: false)).ToList();
        if (pageCount >= 2)
        {
            plan.Add((pageCount, true));
        }
        if (!Learned || plan.Count < 2)
        {
            return plan;
        }
        return plan
            .Select((entry, index) => (Entry: entry, Index: index, Hits: _hits.GetValueOrDefault(ImprintSlot.Of(entry.Page, pageCount))))
            .OrderByDescending(candidate => candidate.Hits)
            .ThenBy(candidate => candidate.Index)
            .Select(candidate => candidate.Entry)
            .ToList();
    }
}
