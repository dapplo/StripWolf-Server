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

    /// <summary>A column is a fold when at least this part of the rows changes brightness across it</summary>
    public const double FoldMinRows = 0.4;

    /// <summary>... and at least this many times as many rows as a typical column in the middle of the page</summary>
    public const double FoldMinContrast = 1.5;

    /// <summary>How far past the automatic front cover's inner edge the fold may lie, as a part of the page width</summary>
    public const double FoldBeyond = 0.02;

    /// <summary>The narrowest spine left between the fold and the middle of the page, as a part of the page width</summary>
    public const double FoldMinSpine = 0.004;

    /// <summary>The brightness step (0-255) across a column that counts as an edge in a row</summary>
    private const int FoldStep = 20;

    /// <summary>
    /// This automatic front cover of a wrap-around scan (<see cref="Automatic"/>: a full-height strip at one edge, as wide as an inner
    /// page) moved to the fold between the spine and the front cover, found in the pixels. The size rule alone cuts the front when a
    /// cover is wider than the inner pages (a paperback whose pages were trimmed, or scanned without their margins), and then the gap
    /// left for the spine is too wide. The fold is the column between the middle of the page and a little beyond the size rule's
    /// inner edge that the most rows change brightness across: a straight line over the whole height, where the artwork's edges
    /// wander. It is used only when it is clearly such a line (<see cref="FoldMinRows"/>, <see cref="FoldMinContrast"/>); otherwise,
    /// and for a crop that is not at an edge, this crop is answered as it is.
    /// </summary>
    /// <param name="luminance">The page as it is shown (oriented), 8-bit brightness, row after row</param>
    /// <param name="width">Width of the page in <paramref name="luminance"/></param>
    /// <param name="height">Height of the page in <paramref name="luminance"/></param>
    public CoverCrop AlignToFold(ReadOnlySpan<byte> luminance, int width, int height)
    {
        var atRight = Left > 1e-9 && Left + Width >= 1 - 1e-9;
        var atLeft = Left <= 1e-9 && Width < 1 - 1e-9;
        if (width < 16 || height < 16 || luminance.Length < width * height || !IsValid || !(atRight || atLeft))
        {
            return this;
        }
        // the edge is measured over a few pixels at any size, as at a page 512 pixels wide
        var span = Math.Max(1, (int)Math.Round(width / 512.0));
        var inner = atRight ? Left : Left + Width;
        var (from, to) = atRight ? (0.5 + FoldMinSpine, inner + FoldBeyond) : (inner - FoldBeyond, 0.5 - FoldMinSpine);
        var first = Math.Max(span, (int)Math.Ceiling(from * width));
        var last = Math.Min(width - 1 - span, (int)Math.Floor(to * width));
        if (last < first)
        {
            return this;
        }
        // what a column in the middle of the page typically has: the median of the middle 40 %
        var middle = new List<int>();
        for (var x = Math.Max(span, (int)(width * 0.3)); x <= Math.Min(width - 1 - span, (int)(width * 0.7)); x++)
        {
            middle.Add(EdgeRows(luminance, width, height, span, x));
        }
        middle.Sort();
        var typical = middle.Count == 0 ? 0 : middle[middle.Count / 2];
        int best = -1, bestRows = -1;
        for (var x = first; x <= last; x++)
        {
            var rows = EdgeRows(luminance, width, height, span, x);
            // of columns as good, the last: the edge fires on the columns at either side of it, the later one is the fold itself
            if (rows >= bestRows)
            {
                (best, bestRows) = (x, rows);
            }
        }
        if (bestRows < FoldMinRows * height || bestRows < FoldMinContrast * typical)
        {
            return this;
        }
        var fold = (double)best / width;
        var moved = atRight ? this with { Left = fold, Width = 1 - fold } : this with { Width = fold };
        return moved.IsValid ? moved : this;
    }

    /// <summary>How many rows change brightness by more than <see cref="FoldStep"/> across column <paramref name="x"/></summary>
    private static int EdgeRows(ReadOnlySpan<byte> luminance, int width, int height, int span, int x)
    {
        var count = 0;
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            if (Math.Abs(luminance[row + x + span] - luminance[row + x - span]) > FoldStep)
            {
                count++;
            }
        }
        return count;
    }
}
