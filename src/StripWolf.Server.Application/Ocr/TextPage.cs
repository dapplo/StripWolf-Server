using StripWolf.Server.Application.Imaging;

namespace StripWolf.Server.Application.Ocr;

/// <summary>
/// What <see cref="TextPage.Measure"/> saw on a page: the share of plain paper, of ink, of tiles that are mostly picture, and the
/// tiles with some ink (all without the outer border of the page)
/// </summary>
public readonly record struct TextPageMeasure(double Paper, double Ink, double BusyTiles, int InkTiles, bool IsText);

/// <summary>
/// The cheap test that decides which pages are read by OCR (docs/ocr.md, "Which pages"): a page of text only, like an imprint page
/// (publisher, credits, copyright, the ISBN), is mostly plain paper with a little ink in small pieces; a page with panels or a
/// picture has large areas of colour or grey. Works on a small greyscale copy of the page (<see cref="MinLongEdge"/>), in one pass
/// and a few hundred bytes of counters. The paper may be of any shade (a dark page with light text works the same way).
/// Thread-safe.
/// </summary>
public static class TextPage
{
    /// <summary>The page is reduced by halves only while its longest edge stays at least this long</summary>
    public const int MinLongEdge = 400;

    /// <summary>The share of the page (without its border) that must be plain paper</summary>
    internal const double MinPaper = 0.80;

    /// <summary>The largest share of tiles that are mostly ink or grey (a small logo or vignette is fine, a panel is not)</summary>
    internal const double MaxBusyTiles = 0.06;

    /// <summary>The largest share of ink: more is a picture or a page of dense text that has no imprint</summary>
    internal const double MaxInk = 0.15;

    /// <summary>The fewest tiles with some ink: an empty page has nothing to read</summary>
    internal const int MinInkTiles = 4;

    private const int PaperDistance = 28;
    private const int InkDistance = 70;
    private const int TileSize = 16;
    private const double BusyShare = 0.45;
    private const double InkTileShare = 0.01;

    /// <summary>True when the page looks like text only</summary>
    public static bool IsText(LuminanceImage page) => Measure(page).IsText;

    /// <summary>The measures of the page and the verdict</summary>
    public static TextPageMeasure Measure(LuminanceImage page)
    {
        int width = page.Width, height = page.Height;
        if (width < 2 * TileSize || height < 2 * TileSize || page.Pixels.Length < width * height)
        {
            return default;
        }
        // the border of a scan is often dark (the scanner lid, the shadow of the spine)
        int marginX = width * 4 / 100, marginY = height * 4 / 100;
        int left = marginX, top = marginY, right = width - marginX, bottom = height - marginY;
        Span<int> histogram = stackalloc int[256];
        for (var y = top; y < bottom; y++)
        {
            foreach (var value in page.Pixels.AsSpan(y * width + left, right - left))
            {
                histogram[value]++;
            }
        }
        var paperLevel = PaperLevel(histogram);

        int columns = (right - left + TileSize - 1) / TileSize, rows = (bottom - top + TileSize - 1) / TileSize;
        long paper = 0, ink = 0, total = 0;
        int busyTiles = 0, inkTiles = 0;
        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                int tileLeft = left + column * TileSize, tileTop = top + row * TileSize;
                int tileRight = Math.Min(tileLeft + TileSize, right), tileBottom = Math.Min(tileTop + TileSize, bottom);
                int tilePaper = 0, tileInk = 0, tileTotal = 0;
                for (var y = tileTop; y < tileBottom; y++)
                {
                    foreach (var value in page.Pixels.AsSpan(y * width + tileLeft, tileRight - tileLeft))
                    {
                        var distance = Math.Abs(value - paperLevel);
                        if (distance <= PaperDistance)
                        {
                            tilePaper++;
                        }
                        else if (distance >= InkDistance)
                        {
                            tileInk++;
                        }
                        tileTotal++;
                    }
                }
                paper += tilePaper;
                ink += tileInk;
                total += tileTotal;
                if (tileTotal - tilePaper > BusyShare * tileTotal)
                {
                    busyTiles++;
                }
                if (tileInk >= InkTileShare * tileTotal)
                {
                    inkTiles++;
                }
            }
        }
        if (total == 0)
        {
            return default;
        }
        double paperShare = (double)paper / total, inkShare = (double)ink / total, busyShare = (double)busyTiles / (rows * columns);
        var isText = paperShare >= MinPaper && busyShare <= MaxBusyTiles && inkShare <= MaxInk && inkTiles >= MinInkTiles;
        return new TextPageMeasure(paperShare, inkShare, busyShare, inkTiles, isText);
    }

    /// <summary>The most common shade, from a histogram smoothed over ±8 levels (paper is never one exact shade)</summary>
    private static int PaperLevel(ReadOnlySpan<int> histogram)
    {
        int best = 0, bestSum = -1, sum = 0;
        for (var i = 0; i < 17; i++)
        {
            sum += histogram[i];
        }
        for (var centre = 8; centre <= 247; centre++)
        {
            if (sum > bestSum)
            {
                bestSum = sum;
                best = centre;
            }
            if (centre < 247)
            {
                sum += histogram[centre + 9] - histogram[centre - 8];
            }
        }
        return best;
    }
}
