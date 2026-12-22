using System.Buffers;
using StripWolf.Formats.Identifiers;
using StripWolf.Formats.Images;

namespace StripWolf.Formats.Ocr;

/// <summary>
/// Reads the digits printed at a barcode whose bars could not be read (docs/ocr.md, "Close-up of a barcode"): the part of the page
/// around the bars (<see cref="BarcodeBox"/>) is cut out, turned upright and enlarged until its digits are as high as the text
/// recognition reads best. The bars are taken out first: the long guard bars between the digit groups are read as a digit 1
/// otherwise. Thread-safe.
/// </summary>
public static class BarcodeCloseUp
{
    /// <summary>The modules of an EAN-13 or UPC-A from its first to its last bar: the scale everything around it is printed in</summary>
    private const int Modules = 95;

    /// <summary>
    /// A module becomes about this many pixels (a digit is 7 modules wide and about 8 high), in the order the sizes are tried. A digit
    /// lost or misread at one size is often read at another, so a number counts when two sizes give it.
    /// </summary>
    private static readonly double[] ModulePixels = [5, 6, 4.5, 4];

    /// <summary>After this many sizes without any number the barcode is turned</summary>
    private const int SizesWithoutNumber = 2;

    /// <summary>The most it is enlarged</summary>
    private const double MaxScale = 5;

    /// <summary>What is cut out around the bars, in modules: the first digit is left of them, the ISBN above, the digits below</summary>
    private const int Around = 32;

    /// <summary>A dark line longer than this, in modules, is a bar and no part of a digit</summary>
    private const int LongestStroke = 13;

    /// <summary>The digits reach into the box of the bars (between the guard bars) or lie up to this many modules below it</summary>
    private const int GuardBars = 14;

    /// <summary>
    /// The lines around the barcode when they hold an ISBN or a barcode number, null otherwise. Read upright, then upside down (a
    /// barcode printed sideways: read up, then down). A number counts when the readings at two sizes give it: at 1.5 pixels per
    /// module a misread number can still have a valid check digit. The groups of digits under the bars are one line.
    /// </summary>
    public static List<TextLine>? Read(ITextReader reader, LuminanceImage page, CancellationToken cancellationToken)
    {
        if (BarcodeBox.Find(page) is not { } box)
        {
            return null;
        }
        // one buffer for every size: a cut-out is about a megabyte
        var pixels = ArrayPool<byte>.Shared.Rent(ITextReader.MaxDetectionSide * ITextReader.MaxDetectionSide);
        try
        {
            return Read(reader, page, box, pixels, cancellationToken);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(pixels);
        }
    }

    private static List<TextLine>? Read(ITextReader reader, LuminanceImage page, BarcodeBox box, byte[] pixels, CancellationToken cancellationToken)
    {
        foreach (var turns in box.Sideways ? (int[])[1, 3] : [0, 2])
        {
            var numbers = new HashSet<string>(StringComparer.Ordinal);
            for (var size = 0; size < ModulePixels.Length && (size < SizesWithoutNumber || numbers.Count > 0); size++)
            {
                var lines = Rows(reader.Read(Cut(page, box, turns, ModulePixels[size], pixels), out _, cancellationToken));
                if (Number(lines) is { } number && !numbers.Add(number))
                {
                    return lines;
                }
            }
            if (numbers.Count > 0)
            {
                // this way up it is read, but never twice the same
                return null;
            }
        }
        return null;
    }

    /// <summary>The ISBN the lines hold, else the barcode number</summary>
    private static string? Number(List<TextLine> lines)
    {
        var texts = lines.ConvertAll(line => line.Text);
        return IsbnText.Find(texts, backCover: true)?.Isbn ?? IssueCodeText.Find(texts)?.Code;
    }

    /// <summary>The page around the bars, turned counterclockwise by <paramref name="turns"/> times 90 degrees and enlarged (bilinear), without the bars, in <paramref name="pixels"/></summary>
    private static LuminanceImage Cut(LuminanceImage page, BarcodeBox box, int turns, double modulePixels, byte[] pixels)
    {
        var module = (double)box.Length / Modules;
        var around = (int)(Around * module);
        int left = Math.Max(0, box.Left - around), top = Math.Max(0, box.Top - around);
        int right = Math.Min(page.Width, box.Right + around), bottom = Math.Min(page.Height, box.Bottom + around);
        int sourceWidth = right - left, sourceHeight = bottom - top;
        var scale = Math.Clamp(modulePixels / module, 1, MaxScale);
        scale = Math.Min(scale, (double)ITextReader.MaxDetectionSide / Math.Max(sourceWidth, sourceHeight));
        var sideways = turns % 2 == 1;
        int width = (int)((sideways ? sourceHeight : sourceWidth) * scale), height = (int)((sideways ? sourceWidth : sourceHeight) * scale);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                // where the pixel comes from
                double across = (x + 0.5) / scale - 0.5, down = (y + 0.5) / scale - 0.5;
                var (sx, sy) = turns switch
                {
                    0 => (across, down),
                    1 => (sourceWidth - 1 - down, across),
                    2 => (sourceWidth - 1 - across, sourceHeight - 1 - down),
                    _ => (down, sourceHeight - 1 - across),
                };
                pixels[y * width + x] = Sample(page, left, top, sourceWidth, sourceHeight, sx, sy);
            }
        }
        // the box in the new image
        double boxLeft = box.Left - left, boxTop = box.Top - top, boxRight = box.Right - left, boxBottom = box.Bottom - top;
        (boxLeft, boxTop, boxRight, boxBottom) = turns switch
        {
            0 => (boxLeft, boxTop, boxRight, boxBottom),
            1 => (boxTop, sourceWidth - boxRight, boxBottom, sourceWidth - boxLeft),
            2 => (sourceWidth - boxRight, sourceHeight - boxBottom, sourceWidth - boxLeft, sourceHeight - boxTop),
            _ => (sourceHeight - boxBottom, boxLeft, sourceHeight - boxTop, boxRight),
        };
        var cut = new LuminanceImage(pixels, width, height);
        RemoveBars(cut, (int)(boxLeft * scale), (int)(boxTop * scale), (int)(boxRight * scale), (int)(boxBottom * scale), module * scale);
        return cut;
    }

    private static byte Sample(LuminanceImage page, int left, int top, int width, int height, double x, double y)
    {
        x = Math.Clamp(x, 0, width - 1);
        y = Math.Clamp(y, 0, height - 1);
        int x0 = (int)x, y0 = (int)y;
        int x1 = Math.Min(x0 + 1, width - 1), y1 = Math.Min(y0 + 1, height - 1);
        int upper = (top + y0) * page.Width + left, lower = (top + y1) * page.Width + left;
        var a = page.Pixels[upper + x0] + (page.Pixels[upper + x1] - page.Pixels[upper + x0]) * (x - x0);
        var b = page.Pixels[lower + x0] + (page.Pixels[lower + x1] - page.Pixels[lower + x0]) * (x - x0);
        return (byte)Math.Round(a + (b - a) * (y - y0));
    }

    /// <summary>Every dark line down the image that is longer than a digit is high becomes paper, in the box of the bars and as far below it as guard bars reach</summary>
    private static void RemoveBars(LuminanceImage image, int left, int top, int right, int bottom, double module)
    {
        var margin = (int)(2 * module);
        left = Math.Max(0, left - 2 * margin);
        right = Math.Min(image.Width, right + 2 * margin);
        top = Math.Max(0, top - margin);
        bottom = Math.Min(image.Height, bottom + (int)(GuardBars * module));
        var longest = (int)(LongestStroke * module);
        byte dark = 255, paper = 0;
        for (var y = top; y < bottom; y++)
        {
            foreach (var pixel in image.Pixels.AsSpan(y * image.Width + left, right - left))
            {
                dark = Math.Min(dark, pixel);
                paper = Math.Max(paper, pixel);
            }
        }
        // the grey edge of a bar goes with it
        var threshold = paper - (paper - dark) / 4;
        for (var x = left; x < right; x++)
        {
            var start = top;
            for (var y = top; y <= bottom; y++)
            {
                if (y < bottom && image.Pixels[y * image.Width + x] < threshold)
                {
                    continue;
                }
                if (y - start > longest)
                {
                    for (var line = start; line < y; line++)
                    {
                        image.Pixels[line * image.Width + x] = paper;
                    }
                }
                start = y + 1;
            }
        }
    }

    /// <summary>
    /// The texts in reading order, those next to each other joined with a space: "9", "789031" and "418602" under the bars are one
    /// number. When its first digit was lost, the 9 every ISBN starts with is put back.
    /// </summary>
    internal static List<TextLine> Rows(List<TextLine> lines)
    {
        var rows = new List<List<TextLine>>();
        foreach (var line in lines.OrderBy(line => line.Box.Top + line.Box.Bottom))
        {
            var middle = (line.Box.Top + line.Box.Bottom) / 2;
            if (rows.Count > 0 && rows[^1][^1].Box is var last && middle < last.Bottom && middle > last.Top)
            {
                rows[^1].Add(line);
            }
            else
            {
                rows.Add([line]);
            }
        }
        return rows.ConvertAll(row =>
        {
            var text = string.Join(' ', row.OrderBy(line => line.Box.Left).Select(line => line.Text)).Trim();
            if ((text.StartsWith("78", StringComparison.Ordinal) || text.StartsWith("79", StringComparison.Ordinal)) && text.Count(char.IsAsciiDigit) == 12)
            {
                text = "9" + text;
            }
            return new TextLine(row[0].Box, text, row.Min(line => line.Score));
        });
    }
}
