namespace StripWolf.Formats.Images;

/// <summary>
/// The part of a book's cover page its cover is made from, as fractions (0 to 1) of the page as it is shown (EXIF orientation
/// applied): <see cref="Left"/> and <see cref="Top"/> are the corner, <see cref="Width"/> and <see cref="Height"/> the size.
/// </summary>
public sealed record CoverCrop(double Left, double Top, double Width, double Height)
{
    /// <summary>The smallest width or height of a crop (5 % of the page): a cover is never made from a sliver</summary>
    public const double MinSize = 0.05;

    /// <summary>
    /// A cover page counts as a wrap-around scan (back cover, spine and front cover side by side) when it is at least this much wider
    /// than high and the book's other pages are upright
    /// </summary>
    public const double WideRatio = 1.2;

    /// <summary>The other pages are upright when their typical width is at most this part of their height</summary>
    public const double UprightRatio = 0.9;

    /// <summary>A front cover that would take at least this part of the page is not cropped (nothing worth cutting away)</summary>
    public const double KeepWholeAbove = 0.9;

    /// <summary>The crop lies inside the page, is at least <see cref="MinSize"/> wide and high, and has only finite numbers</summary>
    public bool IsValid =>
        double.IsFinite(Left) && double.IsFinite(Top) && double.IsFinite(Width) && double.IsFinite(Height)
        && Left >= 0 && Top >= 0 && Width >= MinSize && Height >= MinSize
        && Left + Width <= 1 + 1e-9 && Top + Height <= 1 + 1e-9;

    /// <summary>The whole page (no crop)</summary>
    public bool IsWholePage => Left <= 1e-9 && Top <= 1e-9 && Width >= 1 - 1e-9 && Height >= 1 - 1e-9;

    /// <summary>The crop in pixels of an image of <paramref name="width"/> × <paramref name="height"/>, at least 1 × 1 and inside it</summary>
    public (int X, int Y, int Width, int Height) ToPixels(int width, int height)
    {
        var x = Math.Clamp((int)Math.Round(Left * width), 0, width - 1);
        var y = Math.Clamp((int)Math.Round(Top * height), 0, height - 1);
        var w = Math.Clamp((int)Math.Round(Width * width), 1, width - x);
        var h = Math.Clamp((int)Math.Round(Height * height), 1, height - y);
        return (x, y, w, h);
    }

    /// <summary>
    /// The crop a cover gets when nobody chose one: for a wrap-around scan (the cover page is at least <see cref="WideRatio"/> times
    /// wider than high, the book's other pages are upright), the front cover alone: a strip at the right edge (the left edge for a
    /// right-to-left book) as wide as one of the other pages would be at the cover page's height, so the spine and the back cover stay
    /// out wherever the middle is. Null (the whole page) for every other book, also when the sizes are unknown.
    /// </summary>
    /// <param name="coverWidth">Width of the cover page in pixels</param>
    /// <param name="coverHeight">Height of the cover page in pixels</param>
    /// <param name="otherPages">Width and height of the book's other pages (unknown ones are skipped)</param>
    /// <param name="rightToLeft">The book is read from right to left (its front cover is on the left of a wrap-around)</param>
    public static CoverCrop? Automatic(int? coverWidth, int? coverHeight, IEnumerable<(int? Width, int? Height)> otherPages, bool rightToLeft)
    {
        if (coverWidth is not > 0 || coverHeight is not > 0 || coverWidth < coverHeight * WideRatio)
        {
            return null;
        }
        var ratios = otherPages
            .Where(page => page.Width > 0 && page.Height > 0)
            .Select(page => (double)page.Width!.Value / page.Height!.Value)
            .Order()
            .ToList();
        if (ratios.Count == 0)
        {
            return null;
        }
        // the median: a few double pages or odd inserts do not change it
        var typical = ratios[ratios.Count / 2];
        if (typical > UprightRatio)
        {
            // a landscape album: every page is wide, the cover too
            return null;
        }
        var width = typical * coverHeight.Value / coverWidth.Value;
        if (width >= KeepWholeAbove || width < MinSize)
        {
            return null;
        }
        return new CoverCrop(rightToLeft ? 0 : 1 - width, 0, width, 1);
    }
}
