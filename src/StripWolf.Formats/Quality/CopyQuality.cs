namespace StripWolf.Formats.Quality;

/// <summary>What the quality comparison of two copies of one book says (<see cref="CopyComparison.Verdict"/>)</summary>
public static class CopyQualityVerdicts
{
    /// <summary>The candidate is clearly better: it may replace the existing copy</summary>
    public const string Better = "BETTER";

    /// <summary>About the same quality</summary>
    public const string Same = "SAME";

    /// <summary>The existing copy is better</summary>
    public const string Worse = "WORSE";

    /// <summary>Not comparable (a PDF, page sizes unknown)</summary>
    public const string Unknown = "UNKNOWN";
}

/// <summary>Why the comparison came out as it did (<see cref="CopyComparison.Reason"/>)</summary>
public static class CopyQualityReasons
{
    /// <summary>The candidate's pages have clearly more pixels</summary>
    public const string HigherResolution = "HIGHER_RESOLUTION";

    /// <summary>The same resolution and image type, but clearly more bytes per page (less compressed)</summary>
    public const string LessCompressed = "LESS_COMPRESSED";

    /// <summary>The candidate's pages have clearly fewer pixels</summary>
    public const string LowerResolution = "LOWER_RESOLUTION";

    /// <summary>The same resolution and image type, but clearly fewer bytes per page (more compressed)</summary>
    public const string MoreCompressed = "MORE_COMPRESSED";

    /// <summary>The candidate has fewer pages than the existing copy (more than <see cref="CopyQuality.MissingPagesAllowed"/>)</summary>
    public const string FewerPages = "FEWER_PAGES";

    /// <summary>Resolution and compression about the same</summary>
    public const string SameQuality = "SAME_QUALITY";

    /// <summary>One of the two is a PDF (its pages have no pixel size of their own)</summary>
    public const string Pdf = "PDF";

    /// <summary>The page sizes of one of the two are not known (not analyzed yet, or unreadable image headers)</summary>
    public const string NoSizes = "NO_SIZES";
}

/// <summary>The quality of one book file, measured on its image pages</summary>
/// <param name="Pages">The number of pages</param>
/// <param name="Width">Width of the median page (by pixel count), 0 when unknown</param>
/// <param name="Height">Height of the median page, 0 when unknown</param>
/// <param name="BytesPerPage">Average size of a page image in bytes</param>
/// <param name="MediaType">The most common page image type (<c>image/jpeg</c> ...)</param>
/// <param name="FileSize">The whole file in bytes</param>
public sealed record BookQuality(int Pages, int Width, int Height, long BytesPerPage, string? MediaType, long FileSize)
{
    /// <summary>The pixels of the median page, 0 when unknown</summary>
    public long Pixels => (long)Width * Height;
}

/// <summary>One page as <see cref="CopyQuality.Measure"/> sees it</summary>
/// <param name="Width">Pixel width, null or 0 when unknown</param>
/// <param name="Height">Pixel height, null or 0 when unknown</param>
/// <param name="Size">The page image in bytes</param>
/// <param name="MediaType">The image type, null when unknown</param>
public readonly record struct PageQuality(int? Width, int? Height, long Size, string? MediaType);

/// <summary>A candidate copy compared with the existing copy of the same book</summary>
/// <param name="Candidate">The copy that might replace the other one (an import, an upload)</param>
/// <param name="Existing">The copy there is now (the library's, the server's)</param>
/// <param name="Verdict">One of <see cref="CopyQualityVerdicts"/>, said of the candidate</param>
/// <param name="Reason">One of <see cref="CopyQualityReasons"/></param>
public sealed record CopyComparison(BookQuality? Candidate, BookQuality? Existing, string Verdict, string Reason);

/// <summary>
/// Compares two copies of the same book, as StripWolf Server does before a better import replaces a library's copy and the app before
/// it offers to replace the server's copy: the resolution of the median page first, then, at about the same resolution and the same
/// image type, the bytes per page. A copy that misses pages is never better. Pure; a rough check from file headers, nothing is decoded.
/// </summary>
public static class CopyQuality
{
    /// <summary>Pages the candidate may have fewer than the existing copy (scanner credit pages, a missing back cover)</summary>
    public const int MissingPagesAllowed = 2;

    /// <summary>The median page has at least this many times the pixels: better (1.2 = 20 % more, about 10 % wider and taller)</summary>
    public const double ResolutionGain = 1.2;

    /// <summary>At about the same resolution (within <see cref="ResolutionGain"/>) and image type: this many times the bytes per page is better</summary>
    public const double CompressionGain = 1.5;

    /// <summary>
    /// Measures a book from its pages. Page sizes count only when at least half the pages have one; otherwise
    /// <see cref="BookQuality.Width"/> and <see cref="BookQuality.Height"/> are 0.
    /// </summary>
    public static BookQuality Measure(IReadOnlyList<PageQuality> pages, long fileSize)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var sized = pages.Where(page => page.Width is > 0 && page.Height is > 0)
            .Select(page => (Width: page.Width!.Value, Height: page.Height!.Value))
            .OrderBy(page => (long)page.Width * page.Height)
            .ToList();
        var (width, height) = sized.Count > 0 && sized.Count * 2 >= pages.Count ? sized[sized.Count / 2] : (0, 0);
        var bytes = pages.Count == 0 ? 0 : pages.Sum(page => Math.Max(0, page.Size)) / pages.Count;
        var mediaType = pages.Where(page => !string.IsNullOrEmpty(page.MediaType))
            .GroupBy(page => page.MediaType, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Count())
            .Select(group => group.Key)
            .FirstOrDefault();
        return new BookQuality(pages.Count, width, height, bytes, mediaType, fileSize);
    }

    /// <summary>Compares the candidate with the existing copy; <paramref name="pdf"/>: one of them is (or was) a PDF</summary>
    public static CopyComparison Compare(BookQuality? candidate, BookQuality? existing, bool pdf)
    {
        if (pdf)
        {
            return new CopyComparison(candidate, existing, CopyQualityVerdicts.Unknown, CopyQualityReasons.Pdf);
        }
        if (candidate is null || existing is null || candidate.Pixels == 0 || existing.Pixels == 0)
        {
            return new CopyComparison(candidate, existing, CopyQualityVerdicts.Unknown, CopyQualityReasons.NoSizes);
        }
        if (candidate.Pages + MissingPagesAllowed < existing.Pages)
        {
            return new CopyComparison(candidate, existing, CopyQualityVerdicts.Worse, CopyQualityReasons.FewerPages);
        }
        var ratio = (double)candidate.Pixels / existing.Pixels;
        if (ratio >= ResolutionGain)
        {
            return new CopyComparison(candidate, existing, CopyQualityVerdicts.Better, CopyQualityReasons.HigherResolution);
        }
        if (ratio * ResolutionGain <= 1)
        {
            return new CopyComparison(candidate, existing, CopyQualityVerdicts.Worse, CopyQualityReasons.LowerResolution);
        }
        // about the same resolution: the bytes per page say something only for the same kind of image (a PNG is larger than a JPEG)
        if (string.Equals(candidate.MediaType, existing.MediaType, StringComparison.OrdinalIgnoreCase) && candidate.BytesPerPage > 0 && existing.BytesPerPage > 0)
        {
            var bytes = (double)candidate.BytesPerPage / existing.BytesPerPage;
            if (bytes >= CompressionGain)
            {
                return new CopyComparison(candidate, existing, CopyQualityVerdicts.Better, CopyQualityReasons.LessCompressed);
            }
            if (bytes * CompressionGain <= 1)
            {
                return new CopyComparison(candidate, existing, CopyQualityVerdicts.Worse, CopyQualityReasons.MoreCompressed);
            }
        }
        return new CopyComparison(candidate, existing, CopyQualityVerdicts.Same, CopyQualityReasons.SameQuality);
    }
}
