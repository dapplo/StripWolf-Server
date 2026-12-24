using StripWolf.Formats.Metadata;

namespace StripWolf.Formats.Images;

/// <summary>
/// The rules for showing a book's cover as a 3D book, shared by StripWolf Server's browser UI and the StripWolf app: which page is
/// the back cover, how thick the book is, and how a wrap-around scan (back cover, spine and front cover on one page) splits into its
/// parts.
/// </summary>
public static class BookCovers
{
    /// <summary>The thinnest book, as a part of the cover's width (a few pages)</summary>
    public const double MinDepth = 0.02;

    /// <summary>The thickest book, as a part of the cover's width (about 400 pages and more)</summary>
    public const double MaxDepth = 0.12;

    /// <summary>The page count assumed when it is unknown: a 48-page album</summary>
    public const int UnknownPages = 48;

    /// <summary>
    /// The book's thickness as a part of the cover's width, from its page count: a 48-page album is a thin book, a 500-page omnibus a
    /// thick one (<see cref="MinDepth"/> to <see cref="MaxDepth"/>); an unknown count (0 or less) is taken as <see cref="UnknownPages"/>
    /// </summary>
    public static double Depth(int pageCount) => Math.Clamp(0.0125 + (pageCount > 0 ? pageCount : UnknownPages) * 0.00027, MinDepth, MaxDepth);

    /// <summary>
    /// A turning 3D book is seen from this many book widths in front of its centre (its perspective): smaller is a stronger
    /// perspective. The StripWolf app and StripWolf Server's browser UI show the book the same way.
    /// </summary>
    public const double ViewDistance = 4;

    /// <summary>A turning 3D book, turned any way, takes at most this share of the space it is shown in</summary>
    public const double TurnFill = 0.94;

    /// <summary>
    /// How much larger than at rest a turning book can look (<see cref="ViewDistance"/> away): a corner of the box is at most half
    /// its diagonal seen from above (<c>r</c>, in book widths) from the axis it turns about, comes at most that much nearer and so
    /// looks <c>distance / (distance - r)</c> times as large.
    /// </summary>
    /// <param name="depth">The book's thickness as a part of its width (<see cref="ClampDepth"/>)</param>
    public static double TurnEnlargement(double depth)
    {
        var radius = HalfDiagonal(depth);
        return ViewDistance / (ViewDistance - radius);
    }

    /// <summary>
    /// The largest share of the space's width the cover (at rest, facing the user) may take, so the book stays within
    /// <see cref="TurnFill"/> of it at every angle: turned, the book reaches up to its half diagonal each side of the axis, enlarged.
    /// </summary>
    public static double TurnWidthShare(double depth) => TurnFill / (2 * HalfDiagonal(depth) * TurnEnlargement(depth));

    /// <summary>The largest share of the space's height the cover may take, so the book stays within <see cref="TurnFill"/> of it at every angle</summary>
    public static double TurnHeightShare(double depth) => TurnFill / TurnEnlargement(depth);

    /// <summary>Half the diagonal of the book seen from above, in book widths</summary>
    private static double HalfDiagonal(double depth)
    {
        var d = ClampDepth(depth);
        return 0.5 * Math.Sqrt(1 + d * d);
    }

    /// <summary>A thickness given as a part of the cover's width (a scanned spine) kept between <see cref="MinDepth"/> and <see cref="MaxDepth"/></summary>
    public static double ClampDepth(double depth) => Math.Clamp(double.IsFinite(depth) ? depth : MinDepth, MinDepth, MaxDepth);

    /// <summary>
    /// The 1-based number of the back cover: the last page ComicInfo calls BackCover, else the last page a reader shows (not Deleted,
    /// not one of <paramref name="hiddenPages"/>, such as a scanner's credit page a server marks as skipped). Null when there is no such
    /// page apart from the front cover (<see cref="ComicInfoPages.CoverPage(IReadOnlyList{string?}, IReadOnlySet{int}?)"/>).
    /// </summary>
    /// <param name="pageTypes">The ComicInfo types of each page in order (null where none is stated)</param>
    /// <param name="hiddenPages">1-based numbers of further pages a reader skips</param>
    public static int? BackCoverPage(IReadOnlyList<string?> pageTypes, IReadOnlySet<int>? hiddenPages = null) =>
        BackCoverPage(pageTypes, hiddenPages, skipAdvertisements: false);

    /// <summary>
    /// The 1-based number of the back cover for a reader that can skip advertisements: as
    /// <see cref="BackCoverPage(IReadOnlyList{string?}, IReadOnlySet{int}?)"/>, but with <paramref name="skipAdvertisements"/> a page
    /// typed Advertisement (such as a scanner's credit page at the end) is not taken for the back cover. A page that is typed BackCover
    /// as well is one: the back of many comics is printed with an advertisement.
    /// </summary>
    /// <param name="pageTypes">The ComicInfo types of each page in order (null where none is stated)</param>
    /// <param name="hiddenPages">1-based numbers of further pages a reader skips</param>
    /// <param name="skipAdvertisements">The reader skips pages typed Advertisement</param>
    public static int? BackCoverPage(IReadOnlyList<string?> pageTypes, IReadOnlySet<int>? hiddenPages, bool skipAdvertisements)
    {
        if (pageTypes.Count < 2)
        {
            return null;
        }
        var front = ComicInfoPages.CoverPage(pageTypes, hiddenPages);
        bool Shown(int number) =>
            hiddenPages?.Contains(number) != true && !ComicPageTypes.Contains(pageTypes[number - 1], ComicPageTypes.Deleted);
        int? back = null;
        for (var number = pageTypes.Count; number >= 1 && back is null; number--)
        {
            if (Shown(number) && ComicPageTypes.Contains(pageTypes[number - 1], ComicPageTypes.BackCover))
            {
                back = number;
            }
        }
        for (var number = pageTypes.Count; number >= 1 && back is null; number--)
        {
            if (Shown(number) && !(skipAdvertisements && ComicPageTypes.Contains(pageTypes[number - 1], ComicPageTypes.Advertisement)))
            {
                back = number;
            }
        }
        return back == front ? null : back;
    }

    /// <summary>How much the shapes (width : height) of two covers of one book may differ, in percent of the front cover's: scans are cropped by hand</summary>
    public const int ShapeTolerancePercent = 8;

    /// <summary>How many pages of another shape at the end of a book are looked behind for its back cover (scanners add one to three)</summary>
    public const int MaxAddedPages = 3;

    /// <summary>
    /// Whether a page has the shape of the front cover, as the back cover of a printed book does (a scanner's credit page is often
    /// landscape). True when a size is unknown: nothing speaks against the page then.
    /// </summary>
    public static bool HasShapeOf(BookPageShape page, BookPageShape front)
    {
        if (page is not { Width: > 0 and var width, Height: > 0 and var height } || front is not { Width: > 0 and var frontWidth, Height: > 0 and var frontHeight })
        {
            return true;
        }
        long shape = (long)width * frontHeight, expected = (long)frontWidth * height;
        return Math.Abs(shape - expected) * 100 <= expected * ShapeTolerancePercent;
    }

    /// <summary>How much narrower or wider than the front cover a back cover of the same height may be scanned, in percent (with its spine, or cropped)</summary>
    public const int WidthTolerancePercent = 15;

    /// <summary>
    /// Whether a page of another shape is still about as large as the front cover, as only a page scanned from the same book is: the
    /// same height (within <see cref="ShapeTolerancePercent"/>) and nearly the same width (within <see cref="WidthTolerancePercent"/>).
    /// A scanner's picture seldom has that height; a spine scanned alone, a double page or a picture across the spines does not have
    /// that width.
    /// </summary>
    public static bool IsAboutTheSizeOf(BookPageShape page, BookPageShape front) =>
        page is { Width: > 0 and var width, Height: > 0 and var height } && front is { Width: > 0 and var frontWidth, Height: > 0 and var frontHeight }
        && Math.Abs((long)height - frontHeight) * 100 <= (long)frontHeight * ShapeTolerancePercent
        && Math.Abs((long)width - frontWidth) * 100 <= (long)frontWidth * WidthTolerancePercent;

    /// <summary>
    /// The 1-based numbers of the pages that may be the back cover, likeliest first, for a search that can look at more than one
    /// (barcodes, OCR); the first one is the back cover to show (the 3D book). Starts from
    /// <see cref="BackCoverPage(IReadOnlyList{string?}, IReadOnlySet{int}?, bool)"/>. When nobody marked that page a BackCover and it
    /// has another shape than the front cover, it is probably a page a scanner added: the nearest page before it with the front
    /// cover's shape comes first then (at most <see cref="MaxAddedPages"/> pages back), and the pages after that one follow. A page
    /// about as large as the front cover (<see cref="IsAboutTheSizeOf"/>: a back cover scanned with its spine, or cropped tighter)
    /// stays first and the others follow it. When no page near the end has the front cover's shape, the front cover is the
    /// odd one (a wrap-around scan) and only the last page is returned. Empty when the book has no page apart from the front cover.
    /// </summary>
    /// <param name="pages">The book's pages in order</param>
    /// <param name="skipAdvertisements">Pages typed Advertisement are not taken for the back cover (false: a reader who sees them)</param>
    public static IReadOnlyList<int> BackCoverCandidates(IReadOnlyList<BookPageShape> pages, bool skipAdvertisements = true)
    {
        var types = pages.Select(page => page.Types).ToList();
        var hidden = pages.Select((page, index) => (page.Hidden, Number: index + 1)).Where(page => page.Hidden).Select(page => page.Number).ToHashSet();
        if (BackCoverPage(types, hidden, skipAdvertisements) is not { } last)
        {
            return [];
        }
        var front = ComicInfoPages.CoverPage(types, hidden);
        if (ComicPageTypes.Contains(types[last - 1], ComicPageTypes.BackCover) || HasShapeOf(pages[last - 1], pages[front - 1]))
        {
            return [last];
        }
        var added = new List<int> { last };
        for (var number = last - 1; number > 1 && number != front && added.Count <= MaxAddedPages; number--)
        {
            if (hidden.Contains(number) || ComicPageTypes.Contains(types[number - 1], ComicPageTypes.Deleted)
                || (skipAdvertisements && ComicPageTypes.Contains(types[number - 1], ComicPageTypes.Advertisement)))
            {
                continue;
            }
            if (HasShapeOf(pages[number - 1], pages[front - 1]))
            {
                if (IsAboutTheSizeOf(pages[last - 1], pages[front - 1]))
                {
                    return [.. added, number];
                }
                // the page nearest to the back cover first
                added.Reverse();
                return [number, .. added];
            }
            added.Add(number);
        }
        return [last];
    }

    /// <summary>
    /// The parts of a wrap-around scan whose front cover is <paramref name="front"/> (the crop the cover is made from: a person's, or
    /// <see cref="CoverCrop.Automatic"/>). The back is the same strip at the other edge (mirrored, so a margin around the front is left
    /// around the back too), the spine lies between them. Null for any other page: not at least <see cref="CoverCrop.WideRatio"/> times
    /// wider than high, sizes unknown, or a crop that is not within one half of the page (then there is no other half to be the back).
    /// </summary>
    public static WrapAroundParts? SplitWrapAround(int pageWidth, int pageHeight, CoverCrop? front)
    {
        if (pageWidth <= 0 || pageHeight <= 0 || front is null || pageWidth < pageHeight * CoverCrop.WideRatio
            || !double.IsFinite(front.Left) || !double.IsFinite(front.Top) || !double.IsFinite(front.Width) || !double.IsFinite(front.Height)
            || front.Width <= 0 || front.Height <= 0 || front.Left < 0 || front.Left + front.Width > 1 + 1e-9)
        {
            return null;
        }
        const double tolerance = 1e-6;
        var right = front.Left + front.Width;
        bool spineOnRight;
        if (front.Left >= 0.5 - tolerance)
        {
            spineOnRight = false;
        }
        else if (right <= 0.5 + tolerance)
        {
            spineOnRight = true;
        }
        else
        {
            return null;
        }
        var back = front with { Left = Math.Max(0, 1 - right) };
        var gapLeft = spineOnRight ? right : back.Left + back.Width;
        var gapRight = spineOnRight ? back.Left : front.Left;
        var gap = gapRight - gapLeft;
        var spine = gap >= front.Width * WrapAroundParts.MinSpine && gap <= front.Width * WrapAroundParts.MaxSpine
            ? front with { Left = gapLeft, Width = gap }
            : null;
        return new WrapAroundParts(front, back, spine, spineOnRight);
    }
}

/// <summary>What is known of a page without reading it, to find the back cover (<see cref="BookCovers.BackCoverCandidates"/>)</summary>
/// <param name="Width">Width in pixels, null when unknown</param>
/// <param name="Height">Height in pixels, null when unknown</param>
/// <param name="Types">The page's ComicInfo types (null where none is stated)</param>
/// <param name="Hidden">A reader skips the page (a scanner's credit page a server marks as skipped)</param>
public readonly record struct BookPageShape(int? Width, int? Height, string? Types = null, bool Hidden = false);

/// <summary>
/// A wrap-around scan split into its parts (<see cref="BookCovers.SplitWrapAround"/>), each as fractions of the page.
/// </summary>
/// <param name="Front">The front cover's part of the page</param>
/// <param name="Back">The back cover's part of the page</param>
/// <param name="Spine">The spine's part of the page; null when the parts meet or the gap is too wide to be a spine</param>
/// <param name="SpineOnRight">The spine is on the front cover's right (the front is the left part of the scan: a right-to-left book)</param>
public sealed record WrapAroundParts(CoverCrop Front, CoverCrop Back, CoverCrop? Spine, bool SpineOnRight)
{
    /// <summary>
    /// The widest spine as a part of the front cover's width: a wider gap between back and front is not a spine (a person cropped a
    /// small part of the page, or the scan has wide margins)
    /// </summary>
    public const double MaxSpine = 0.25;

    /// <summary>A gap narrower than this part of the front cover's width is no spine (the parts meet): about a pixel per 400</summary>
    public const double MinSpine = 0.0025;

    /// <summary>The book's thickness as a part of the front cover's width: the scanned spine's width; null without a spine</summary>
    public double? Depth => Spine is { } spine ? spine.Width / Front.Width : null;
}
