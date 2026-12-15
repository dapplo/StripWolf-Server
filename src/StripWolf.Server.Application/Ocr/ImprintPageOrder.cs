namespace StripWolf.Server.Application.Ocr;

/// <summary>Where an ISBN was found, counted from the front (page 2, 3 …) or from the back (1: the last inner page, 0: the back cover)</summary>
/// <param name="FromBack">Counted from the back: the page lies after the front pages <see cref="ImprintPages.Candidates"/> looks at</param>
/// <param name="Offset">From the front: the page number; from the back: pages before the end (0 is the back cover)</param>
public readonly record struct ImprintSlot(bool FromBack, int Offset)
{
    /// <summary>The slot of page <paramref name="page"/> (1-based) of a book of <paramref name="pageCount"/> pages</summary>
    public static ImprintSlot Of(int page, int pageCount) =>
        page < pageCount && page <= ImprintPages.FrontPages + 1 ? new ImprintSlot(false, page) : new ImprintSlot(true, Math.Max(0, pageCount - page));

    /// <summary>The back cover (read last, as a whole page, after every candidate)</summary>
    public bool IsBackCover => FromBack && Offset == 0;
}

/// <summary>
/// The order in which the OCR tries a library's imprint page candidates (docs/ocr.md, "Which pages"): learned from where it found
/// the library's ISBNs so far. Below <see cref="MinFinds"/> finds on candidate pages the fixed order of
/// <see cref="ImprintPages.Candidates"/> is kept; from then on the candidates are tried by how often their slot held the ISBN, most
/// often first (ties keep the fixed order). Only the order changes: the same pages are looked at, so nothing is missed that the fixed
/// order would find, it is just found sooner.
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
        Finds = hits.Where(hit => !hit.Key.IsBackCover).Sum(hit => hit.Value);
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

    /// <summary>ISBNs found on candidate pages (the back cover not counted: it is always read last)</summary>
    public int Finds { get; }

    /// <summary>True when the learned order is used</summary>
    public bool Learned => Finds >= MinFinds;

    /// <summary>The finds per slot, back cover included</summary>
    public IReadOnlyDictionary<ImprintSlot, int> Hits => _hits;

    /// <summary>The candidate pages of a book of <paramref name="pageCount"/> pages, in the order to try them</summary>
    public IReadOnlyList<int> Candidates(int pageCount)
    {
        var candidates = ImprintPages.Candidates(pageCount);
        if (!Learned || candidates.Count < 2)
        {
            return candidates;
        }
        return candidates
            .Select((page, index) => (Page: page, Index: index, Hits: _hits.GetValueOrDefault(ImprintSlot.Of(page, pageCount))))
            .OrderByDescending(candidate => candidate.Hits)
            .ThenBy(candidate => candidate.Index)
            .Select(candidate => candidate.Page)
            .ToList();
    }
}
