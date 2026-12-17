using StripWolf.Formats.Quality;

namespace StripWolf.Server.Domain;

/// <summary>What the quality comparison of an imported file with the library's copy says (<see cref="ImportQualityComparison.Verdict"/>)</summary>
public static class ImportQualityVerdicts
{
    /// <summary>The imported file is clearly better: it may replace the library's copy</summary>
    public const string Better = CopyQualityVerdicts.Better;

    /// <summary>About the same quality</summary>
    public const string Same = CopyQualityVerdicts.Same;

    /// <summary>The library's copy is better</summary>
    public const string Worse = CopyQualityVerdicts.Worse;

    /// <summary>Not comparable (a PDF, page sizes unknown)</summary>
    public const string Unknown = CopyQualityVerdicts.Unknown;
}

/// <summary>Why the comparison came out as it did (<see cref="ImportQualityComparison.Reason"/>)</summary>
public static class ImportQualityReasons
{
    /// <summary>The imported pages have clearly more pixels</summary>
    public const string HigherResolution = CopyQualityReasons.HigherResolution;

    /// <summary>The same resolution and image type, but clearly more bytes per page (less compressed)</summary>
    public const string LessCompressed = CopyQualityReasons.LessCompressed;

    /// <summary>The imported pages have clearly fewer pixels</summary>
    public const string LowerResolution = CopyQualityReasons.LowerResolution;

    /// <summary>The same resolution and image type, but clearly fewer bytes per page (more compressed)</summary>
    public const string MoreCompressed = CopyQualityReasons.MoreCompressed;

    /// <summary>The imported file has pages fewer than the library's copy (more than <see cref="ImportQuality.MissingPagesAllowed"/>)</summary>
    public const string FewerPages = CopyQualityReasons.FewerPages;

    /// <summary>Resolution and compression about the same</summary>
    public const string SameQuality = CopyQualityReasons.SameQuality;

    /// <summary>One of the two is a PDF (its pages have no pixel size of their own)</summary>
    public const string Pdf = CopyQualityReasons.Pdf;

    /// <summary>The page sizes of one of the two are not known (not analyzed yet, or unreadable image headers)</summary>
    public const string NoSizes = CopyQualityReasons.NoSizes;
}

/// <summary>An imported file compared with the book of the library it duplicates</summary>
/// <param name="Verdict">One of <see cref="ImportQualityVerdicts"/></param>
/// <param name="Reason">One of <see cref="ImportQualityReasons"/></param>
public sealed record ImportQualityComparison(BookQuality? Import, BookQuality? Library, string Verdict, string Reason);

/// <summary>
/// Compares an imported file with the library's copy of the same book (docs/imports.md, "Better copies"): the rules of
/// <see cref="CopyQuality"/> (package Dapplo.StripWolf.Formats, shared with the app), kept in the server's stored shape. Pure.
/// </summary>
public static class ImportQuality
{
    /// <summary>Pages the imported file may have fewer than the library's copy (<see cref="CopyQuality.MissingPagesAllowed"/>)</summary>
    public const int MissingPagesAllowed = CopyQuality.MissingPagesAllowed;

    /// <summary>Measures a book from its pages (width, height, size, media type): <see cref="CopyQuality.Measure"/></summary>
    public static BookQuality Measure(IReadOnlyList<(int? Width, int? Height, long Size, string? MediaType)> pages, long fileSize) =>
        CopyQuality.Measure([.. pages.Select(page => new PageQuality(page.Width, page.Height, page.Size, page.MediaType))], fileSize);

    /// <summary>Compares the imported file with the library's copy; <paramref name="pdf"/>: one of them is (or was) a PDF</summary>
    public static ImportQualityComparison Compare(BookQuality? import, BookQuality? library, bool pdf)
    {
        var result = CopyQuality.Compare(import, library, pdf);
        return new ImportQualityComparison(import, library, result.Verdict, result.Reason);
    }
}
