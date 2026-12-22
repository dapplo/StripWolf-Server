using System.Numerics;
using System.Runtime.Intrinsics;
using StripWolf.Formats.Images;

namespace StripWolf.Formats.Ocr;

/// <summary>
/// Where the bars of a barcode are on a page, in its pixels; <paramref name="Sideways"/>: the bars lie flat (the code reads up or down)
/// </summary>
public readonly record struct BarcodeBox(int Left, int Top, int Right, int Bottom, bool Sideways)
{
    /// <summary>The page is looked at in squares of this many pixels: a row of one is a vector</summary>
    private const int Cell = 16;

    /// <summary>Every second row of a square is enough</summary>
    private const int RowStep = 2;

    /// <summary>Two neighbouring pixels differ by more than this at the edge of a bar</summary>
    private const int EdgeContrast = 40;

    /// <summary>Of the pixel pairs of a square across the bars at least one in this many is an edge (59 edges in 95 modules, up to 6 pixels each)</summary>
    private const int EdgesPerSquare = 8;

    /// <summary>Across the bars there are at least this many times the edges there are along them</summary>
    private const int AcrossToAlong = 4;

    /// <summary>The fewest squares a barcode is long (about 1.3 pixels per module) and high</summary>
    private const int MinLength = 8;
    private const int MinHeight = 3;

    /// <summary>The share of the box its squares fill, in percent</summary>
    private const int MinFilled = 65;

    /// <summary>
    /// What <see cref="MayShow"/> asks of an area instead: low bars, and a box with holes or something beside the bars grown onto them
    /// (measured on 441 front covers with a code: docs/benchmarks.md, "Barcodes")
    /// </summary>
    private const int MinHeightToShow = 2;
    private const int MinFilledToShow = 30;

    /// <summary>Along the code, across the bars</summary>
    public int Length => Sideways ? Bottom - Top : Right - Left;

    /// <summary>
    /// The largest area of the page that looks like the bars of a barcode: a filled rectangle of squares with many edges in one
    /// direction and hardly any in the other. It says nothing about what the barcode holds; null when there is none.
    /// </summary>
    public static BarcodeBox? Find(LuminanceImage page) => Find(page, MinHeight, MinFilled);

    /// <summary>
    /// Whether anything on the page may be the bars of a barcode: also areas too ragged to say where the barcode is, as on small or
    /// blurred scans. False means that there is none; true that it is worth a look (many covers with fine lines give true as well).
    /// </summary>
    public static bool MayShow(LuminanceImage page) => Find(page, MinHeightToShow, MinFilledToShow) is not null;

    private static BarcodeBox? Find(LuminanceImage page, int minHeight, int minFilled)
    {
        int columns = (page.Width - 1) / Cell, rows = (page.Height - 1) / Cell;
        if (columns < MinLength || rows < MinLength)
        {
            return null;
        }
        // per square: 1 for upright bars, 2 for bars lying flat, 0 for anything else
        var squares = new byte[columns * rows];
        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                squares[row * columns + column] = Direction(page, column * Cell, row * Cell);
            }
        }
        BarcodeBox? best = null;
        var pending = new Stack<int>();
        for (var start = 0; start < squares.Length; start++)
        {
            var direction = squares[start];
            if (direction == 0)
            {
                continue;
            }
            int left = columns, right = 0, top = rows, bottom = 0, count = 0;
            squares[start] = 0;
            pending.Push(start);
            while (pending.TryPop(out var square))
            {
                int column = square % columns, row = square / columns;
                (left, right, top, bottom) = (Math.Min(left, column), Math.Max(right, column + 1), Math.Min(top, row), Math.Max(bottom, row + 1));
                count++;
                Visit(column > 0, square - 1);
                Visit(column < columns - 1, square + 1);
                Visit(row > 0, square - columns);
                Visit(row < rows - 1, square + columns);
            }
            var sideways = direction == 2;
            var (length, height) = sideways ? (bottom - top, right - left) : (right - left, bottom - top);
            if (length >= MinLength && height >= minHeight && height <= 2 * length && count * 100 >= length * height * minFilled
                && (best is not { } other || length * Cell > other.Length))
            {
                best = new BarcodeBox(left * Cell, top * Cell, right * Cell, bottom * Cell, sideways);
            }

            void Visit(bool inside, int square)
            {
                if (inside && squares[square] == direction)
                {
                    squares[square] = 0;
                    pending.Push(square);
                }
            }
        }
        return best;
    }

    private static byte Direction(LuminanceImage page, int left, int top)
    {
        int across = 0, down = 0;
        for (var y = top; y < top + Cell; y += RowStep)
        {
            var at = y * page.Width + left;
            var row = Vector128.Create(page.Pixels.AsSpan(at, Cell));
            across += Edges(row, Vector128.Create(page.Pixels.AsSpan(at + 1, Cell)));
            down += Edges(row, Vector128.Create(page.Pixels.AsSpan(at + page.Width, Cell)));
        }
        const int enough = Cell * Cell / RowStep / EdgesPerSquare;
        return across >= enough && across >= AcrossToAlong * down ? (byte)1 : down >= enough && down >= AcrossToAlong * across ? (byte)2 : (byte)0;
    }

    /// <summary>How many of the pixels differ from their neighbours as much as at the edge of a bar</summary>
    private static int Edges(Vector128<byte> pixels, Vector128<byte> neighbours)
    {
        var difference = Vector128.Max(pixels, neighbours) - Vector128.Min(pixels, neighbours);
        return BitOperations.PopCount(Vector128.GreaterThan(difference, Vector128.Create((byte)EdgeContrast)).ExtractMostSignificantBits());
    }
}
