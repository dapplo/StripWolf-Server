using StripWolf.Formats.Images;

namespace StripWolf.Server.Client.Logic;

/// <summary>
/// How thick the book page draws a book when it shows the cover as a 3D book: thicker with more pages, as a fraction of the cover's
/// width, so the phone's small cover and the desktop's large one look alike. A 48-page album is a thin book, a 500-page omnibus a
/// thick one; a book without a page count gets the thickness of an album.
/// </summary>
public static class BookCover3D
{
    /// <summary>The thinnest book, as a fraction of the cover's width (a few pages)</summary>
    public const double MinDepth = BookCovers.MinDepth;

    /// <summary>The thickest book, as a fraction of the cover's width (about 400 pages and more)</summary>
    public const double MaxDepth = BookCovers.MaxDepth;

    /// <summary>The thickness for a book whose page count is unknown: that of a 48-page album</summary>
    public const int UnknownPages = BookCovers.UnknownPages;

    /// <summary>The book's thickness as a fraction of the cover's width (Formats <see cref="BookCovers.Depth"/>, shared with the app)</summary>
    public static double Depth(int pages) => BookCovers.Depth(pages);

    /// <summary>The thickness steps the CSS knows, in thousandths of the width (<c>.book-depth-20</c> to <c>.book-depth-120</c>)</summary>
    public const int Step = 5;

    /// <summary>
    /// The class that hands the thickness to the CSS: <c>book-depth-N</c> sets <c>--book-depth</c> to N thousandths (app.css,
    /// used in <c>.book-3d</c> and <c>.viewer-book</c>). A class and not a style attribute, because the Content Security Policy
    /// (<c>style-src 'self'</c>) makes the browser ignore style attributes. Rounded to <see cref="Step"/>, which nobody sees.
    /// </summary>
    public static string DepthClass(int pages) => DepthClassFor(Depth(pages));

    /// <summary>
    /// The class for a thickness given as a part of the cover's width (a wrap-around scan's spine, <see cref="WrapAroundCover.Depth"/>),
    /// kept between <see cref="MinDepth"/> and <see cref="MaxDepth"/>
    /// </summary>
    public static string DepthClassFor(double depth) =>
        "book-depth-" + (int)(Math.Round(BookCovers.ClampDepth(depth) * 1000 / Step, MidpointRounding.AwayFromZero) * Step);

    /// <summary>The class for a book of <paramref name="pages"/> pages, or for the thickness its wrap-around scan's spine shows</summary>
    public static string DepthClass(int pages, WrapAroundCover? wrap) => wrap?.Depth is { } depth ? DepthClassFor(depth) : DepthClass(pages);

    /// <summary>The thickness of a book of <paramref name="pages"/> pages, or the one its wrap-around scan's spine shows, kept within limits</summary>
    public static double DepthOf(int pages, WrapAroundCover? wrap) => BookCovers.ClampDepth(wrap?.Depth ?? Depth(pages));
}
