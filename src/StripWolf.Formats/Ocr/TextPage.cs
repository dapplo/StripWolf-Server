using System.Buffers;
using StripWolf.Formats.Images;

namespace StripWolf.Formats.Ocr;

/// <summary>
/// What <see cref="TextPage.Measure"/> saw on a page: the share of plain paper, of ink, of tiles that are mostly picture, and the
/// tiles with some ink (all without the outer border of the page); <see cref="Picture"/> is the share of the page taken by the one
/// picture left out of them (a photo of the authors above an imprint), 0 when none was
/// </summary>
public readonly record struct TextPageMeasure(double Paper, double Ink, double BusyTiles, int InkTiles, bool IsText, double Picture = 0);

/// <summary>
/// The cheap test that decides which pages are read by OCR (docs/ocr.md, "Which pages"): a page of text only, like an imprint page
/// (publisher, credits, copyright, the ISBN), is mostly plain paper with a little ink in small pieces; a page with panels or a
/// picture has large areas of colour or grey. Works on a small greyscale copy of the page (<see cref="MinLongEdge"/>), in one pass
/// and a few counters per 16 px tile. The paper may be of any shade (a dark page with light text works the same way). A page with one
/// picture beside its text (Robin's Aglaya 2, 2026-12-19: a photo of the authors above their biographies and the imprint) counts
/// too: the picture's tiles are left out when they form one solid block of at most half the page and the rest is text.
/// Thread-safe.
/// </summary>
public static class TextPage
{
    /// <summary>
    /// The version of this test. Stored with every page it turned down (<c>book_ocr_page</c>), so a later search of the book tests
    /// again only the pages an older test turned down; raise it when the test lets other pages pass.
    /// </summary>
    public const int Version = 1;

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

    /// <summary>The largest share of the page one picture beside the text may take (its bounding box of tiles)</summary>
    internal const double MaxPicture = 0.50;

    /// <summary>How solid the picture must be: the share of its bounding box that its tiles fill (panels with gutters fill less)</summary>
    internal const double MinPictureFill = 0.70;

    /// <summary>The fewest tiles with some ink beside the picture: a caption under a picture is no imprint page</summary>
    internal const int MinInkTilesBesidePicture = 30;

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

        int columns = (right - left + TileSize - 1) / TileSize, rows = (bottom - top + TileSize - 1) / TileSize, tiles = rows * columns;
        // per tile: paper and ink pixels, all pixels; small pages give at most a few thousand tiles
        var counts = ArrayPool<int>.Shared.Rent(3 * tiles);
        try
        {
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
                    var tile = 3 * (row * columns + column);
                    counts[tile] = tilePaper;
                    counts[tile + 1] = tileInk;
                    counts[tile + 2] = tileTotal;
                }
            }
            var whole = Verdict(counts, rows, columns, default, MinInkTiles);
            if (whole.IsText || whole.InkTiles == 0)
            {
                return whole;
            }
            // one picture beside the text: its tiles are left out when it is one solid block of at most half the page
            if (LargestPicture(counts, rows, columns) is { } picture)
            {
                var share = (double)picture.Area / tiles;
                if (share <= MaxPicture && picture.Fill >= MinPictureFill)
                {
                    var rest = Verdict(counts, rows, columns, picture, MinInkTilesBesidePicture);
                    if (rest.IsText)
                    {
                        return rest with { Picture = share };
                    }
                }
            }
            return whole;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(counts);
        }
    }

    /// <summary>A block of tiles: rows <see cref="Top"/> to <see cref="Bottom"/> and columns <see cref="Left"/> to <see cref="Right"/> (inclusive)</summary>
    private readonly record struct TileBox(int Top, int Left, int Bottom, int Right, double Fill)
    {
        public int Area => (Bottom - Top + 1) * (Right - Left + 1);

        public bool Contains(int row, int column) => Area > 0 && row >= Top && row <= Bottom && column >= Left && column <= Right;
    }

    private static bool IsBusy(int[] counts, int tile) => counts[tile + 2] - counts[tile] > BusyShare * counts[tile + 2];

    /// <summary>The measures and the verdict for the tiles outside <paramref name="leftOut"/></summary>
    private static TextPageMeasure Verdict(int[] counts, int rows, int columns, TileBox leftOut, int minInkTiles)
    {
        long paper = 0, ink = 0, total = 0;
        int busyTiles = 0, inkTiles = 0, used = 0;
        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                if (leftOut.Contains(row, column))
                {
                    continue;
                }
                var tile = 3 * (row * columns + column);
                paper += counts[tile];
                ink += counts[tile + 1];
                total += counts[tile + 2];
                used++;
                if (IsBusy(counts, tile))
                {
                    busyTiles++;
                }
                if (counts[tile + 1] >= InkTileShare * counts[tile + 2])
                {
                    inkTiles++;
                }
            }
        }
        if (total == 0)
        {
            return default;
        }
        double paperShare = (double)paper / total, inkShare = (double)ink / total, busyShare = (double)busyTiles / used;
        var isText = paperShare >= MinPaper && busyShare <= MaxBusyTiles && inkShare <= MaxInk && inkTiles >= minInkTiles;
        return new TextPageMeasure(paperShare, inkShare, busyShare, inkTiles, isText);
    }

    /// <summary>The bounding box of the largest group of busy tiles that touch at their sides, and how much of it they fill</summary>
    private static TileBox? LargestPicture(int[] counts, int rows, int columns)
    {
        var tiles = rows * columns;
        var seen = ArrayPool<bool>.Shared.Rent(tiles);
        var queue = ArrayPool<int>.Shared.Rent(tiles);
        try
        {
            Array.Clear(seen, 0, tiles);
            TileBox? best = null;
            var bestCount = 0;
            for (var start = 0; start < tiles; start++)
            {
                if (seen[start] || !IsBusy(counts, 3 * start))
                {
                    continue;
                }
                int head = 0, tail = 0, count = 0;
                int top = rows, leftmost = columns, bottom = -1, rightmost = -1;
                seen[start] = true;
                queue[tail++] = start;
                while (head < tail)
                {
                    var tile = queue[head++];
                    int row = tile / columns, column = tile % columns;
                    count++;
                    top = Math.Min(top, row);
                    bottom = Math.Max(bottom, row);
                    leftmost = Math.Min(leftmost, column);
                    rightmost = Math.Max(rightmost, column);
                    Visit(row - 1, column);
                    Visit(row + 1, column);
                    Visit(row, column - 1);
                    Visit(row, column + 1);
                }
                if (count > bestCount)
                {
                    bestCount = count;
                    var box = new TileBox(top, leftmost, bottom, rightmost, 0);
                    best = box with { Fill = (double)count / box.Area };
                }

                void Visit(int row, int column)
                {
                    if (row < 0 || row >= rows || column < 0 || column >= columns)
                    {
                        return;
                    }
                    var next = row * columns + column;
                    if (!seen[next] && IsBusy(counts, 3 * next))
                    {
                        seen[next] = true;
                        queue[tail++] = next;
                    }
                }
            }
            return best;
        }
        finally
        {
            ArrayPool<bool>.Shared.Return(seen);
            ArrayPool<int>.Shared.Return(queue);
        }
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
