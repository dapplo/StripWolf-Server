using System.Globalization;

namespace StripWolf.Server.Client.Logic;

/// <summary>
/// How thick the book page draws a book when it shows the cover as a 3D book: thicker with more pages, as a fraction of the cover's
/// width, so the phone's small cover and the desktop's large one look alike. A 48-page album is a thin book, a 500-page omnibus a
/// thick one; a book without a page count gets the thickness of an album.
/// </summary>
public static class BookCover3D
{
    /// <summary>The thinnest book, as a fraction of the cover's width (a few pages)</summary>
    public const double MinDepth = 0.02;

    /// <summary>The thickest book, as a fraction of the cover's width (about 400 pages and more)</summary>
    public const double MaxDepth = 0.12;

    /// <summary>The thickness for a book whose page count is unknown: that of a 48-page album</summary>
    public const int UnknownPages = 48;

    /// <summary>The book's thickness as a fraction of the cover's width</summary>
    public static double Depth(int pages) => Math.Clamp(0.0125 + (pages > 0 ? pages : UnknownPages) * 0.00027, MinDepth, MaxDepth);

    /// <summary>The style that hands the thickness to the CSS (<c>--book-depth</c>, used in <c>.book-3d</c>)</summary>
    public static string DepthStyle(int pages) => "--book-depth: " + Depth(pages).ToString("0.####", CultureInfo.InvariantCulture);
}
