namespace StripWolf.Server.Domain;

/// <summary>What the quality comparison of an imported file with the library's copy says (<see cref="ImportQualityComparison.Verdict"/>)</summary>
public static class ImportQualityVerdicts
{
    /// <summary>The imported file is clearly better: it may replace the library's copy</summary>
    public const string Better = "BETTER";

    /// <summary>About the same quality</summary>
    public const string Same = "SAME";

    /// <summary>The library's copy is better</summary>
    public const string Worse = "WORSE";

    /// <summary>Not comparable (a PDF, page sizes unknown)</summary>
    public const string Unknown = "UNKNOWN";
}

/// <summary>Why the comparison came out as it did (<see cref="ImportQualityComparison.Reason"/>)</summary>
public static class ImportQualityReasons
{
    /// <summary>The imported pages have clearly more pixels</summary>
    public const string HigherResolution = "HIGHER_RESOLUTION";

    /// <summary>The same resolution and image type, but clearly more bytes per page (less compressed)</summary>
    public const string LessCompressed = "LESS_COMPRESSED";

    /// <summary>The imported pages have clearly fewer pixels</summary>
    public const string LowerResolution = "LOWER_RESOLUTION";

    /// <summary>The same resolution and image type, but clearly fewer bytes per page (more compressed)</summary>
    public const string MoreCompressed = "MORE_COMPRESSED";

    /// <summary>The imported file has pages fewer than the library's copy (more than <see cref="ImportQuality.MissingPagesAllowed"/>)</summary>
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
    public long Pixels => (long)Width * Height;
}

/// <summary>An imported file compared with the book of the library it duplicates</summary>
/// <param name="Verdict">One of <see cref="ImportQualityVerdicts"/></param>
/// <param name="Reason">One of <see cref="ImportQualityReasons"/></param>
public sealed record ImportQualityComparison(BookQuality? Import, BookQuality? Library, string Verdict, string Reason);

/// <summary>
/// Compares an imported file with the library's copy of the same book (docs/imports.md, "Better copies"): the resolution of the
/// median page first, then, at about the same resolution and the same image type, the bytes per page. A file that misses pages is
/// never better. Pure.
/// </summary>
public static class ImportQuality
{
    /// <summary>Pages the imported file may have fewer than the library's copy (scanner credit pages, a missing back cover)</summary>
    public const int MissingPagesAllowed = 2;

    /// <summary>The median page has at least this many times the pixels: better (1.2 = 20 % more, about 10 % wider and taller)</summary>
    public const double ResolutionGain = 1.2;

    /// <summary>At about the same resolution (within <see cref="ResolutionGain"/>) and image type: this many times the bytes per page is better</summary>
    public const double CompressionGain = 1.5;

    /// <summary>
    /// Measures a book from its pages (width, height, size, media type). Page sizes count only when at least half the pages have one;
    /// otherwise <see cref="BookQuality.Width"/> and <see cref="BookQuality.Height"/> are 0.
    /// </summary>
    public static BookQuality Measure(IReadOnlyList<(int? Width, int? Height, long Size, string? MediaType)> pages, long fileSize)
    {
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

    /// <summary>Compares the imported file with the library's copy; <paramref name="pdf"/>: one of them is (or was) a PDF</summary>
    public static ImportQualityComparison Compare(BookQuality? import, BookQuality? library, bool pdf)
    {
        if (pdf)
        {
            return new ImportQualityComparison(import, library, ImportQualityVerdicts.Unknown, ImportQualityReasons.Pdf);
        }
        if (import is null || library is null || import.Pixels == 0 || library.Pixels == 0)
        {
            return new ImportQualityComparison(import, library, ImportQualityVerdicts.Unknown, ImportQualityReasons.NoSizes);
        }
        if (import.Pages + MissingPagesAllowed < library.Pages)
        {
            return new ImportQualityComparison(import, library, ImportQualityVerdicts.Worse, ImportQualityReasons.FewerPages);
        }
        var ratio = (double)import.Pixels / library.Pixels;
        if (ratio >= ResolutionGain)
        {
            return new ImportQualityComparison(import, library, ImportQualityVerdicts.Better, ImportQualityReasons.HigherResolution);
        }
        if (ratio * ResolutionGain <= 1)
        {
            return new ImportQualityComparison(import, library, ImportQualityVerdicts.Worse, ImportQualityReasons.LowerResolution);
        }
        // about the same resolution: the bytes per page say something only for the same kind of image (a PNG is larger than a JPEG)
        if (string.Equals(import.MediaType, library.MediaType, StringComparison.OrdinalIgnoreCase) && import.BytesPerPage > 0 && library.BytesPerPage > 0)
        {
            var bytes = (double)import.BytesPerPage / library.BytesPerPage;
            if (bytes >= CompressionGain)
            {
                return new ImportQualityComparison(import, library, ImportQualityVerdicts.Better, ImportQualityReasons.LessCompressed);
            }
            if (bytes * CompressionGain <= 1)
            {
                return new ImportQualityComparison(import, library, ImportQualityVerdicts.Worse, ImportQualityReasons.MoreCompressed);
            }
        }
        return new ImportQualityComparison(import, library, ImportQualityVerdicts.Same, ImportQualityReasons.SameQuality);
    }
}
