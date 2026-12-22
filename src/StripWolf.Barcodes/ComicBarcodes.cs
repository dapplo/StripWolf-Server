using System.Globalization;

using StripWolf.Formats.Identifiers;
using StripWolf.Formats.Images;

namespace StripWolf.Barcodes;

/// <summary>
/// Finds the EAN-13 barcode on a page (the back cover, the front cover or an inner page with the indicia; which pages is
/// <c>BarcodePages</c>) in a greyscale image (<see cref="LuminanceImage"/>, reduced by the caller while its longest edge stays at
/// least <see cref="MinLongEdge"/> pixels). Only EAN-13 (which includes UPC-A, read with a leading 0): ISBNs are printed as EAN-13
/// ("Bookland", 978/979). About <see cref="Rows"/> rows over the height of the page are read by <see cref="EanRow"/>, each in both
/// directions (upside down works too), then as many columns (a barcode printed sideways). A code counts when its check digit is
/// valid and <see cref="Agreeing"/> rows read it: a printed barcode is many rows high, a misread comes from one or two. A 2- or
/// 5-digit add-on right of the code (the issue number of a US comic's UPC) is read with it. The page itself is never copied, also
/// not to turn it; the buffers of a search are a few times the length of a row. Thread-safe: no shared state.
/// </summary>
public static class ComicBarcodes
{
    /// <summary>
    /// The version of this reader. Stored with every result, so a book scanned without success by an older version is scanned once more
    /// by a better one; raise it when detection improves.
    /// </summary>
    /// <remarks>6: a decoder of our own instead of ZXing.Net's, which reads small, grey, thin and thick bars (docs/benchmarks.md, "Barcodes")</remarks>
    public const int Version = 6;

    /// <summary>
    /// The page is reduced by halves only while its longest edge stays at least this long (StripWolf Server: <c>ImageService.ReadLuminanceAsync</c>;
    /// measured in docs/benchmarks.md, "Barcodes"): <see cref="BarcodePages.MinLongEdge"/>, raised by reader version 4
    /// </summary>
    public const int MinLongEdge = BarcodePages.MinLongEdge;

    /// <summary>The rows read over the height of a page, and the columns over its width (at least every one of a smaller page)</summary>
    private const int Rows = 400;

    /// <summary>Rows that must read the same code</summary>
    private const int Agreeing = 3;

    /// <summary>Rows that must read the same code when the rows lie next to each other (they are nearly the same pixels)</summary>
    private const int AgreeingNeighbours = 5;

    /// <summary>Rows that must read the same add-on (it has a check of its own: the parity pattern of its digits)</summary>
    private const int AgreeingAddOn = 2;

    /// <summary>The barcode, or null when the page has none that can be read</summary>
    public static BarcodeResult? Find(LuminanceImage image)
    {
        if (image.Width < 32 || image.Height < 32 || image.Pixels.Length < image.Width * image.Height)
        {
            return null;
        }
        var row = new EanRow(Math.Max(image.Width, image.Height));
        return Search(image, row, turned: false) ?? Search(image, row, turned: true);
    }

    /// <summary>
    /// Searches rendered pixels (a PDF page: BGR or BGRA rows without padding, <paramref name="bytesPerPixel"/> 3 or 4) after turning
    /// them into luminance (ITU-R BT.601 weights, in a pooled array)
    /// </summary>
    public static BarcodeResult? FindInPixels(ReadOnlySpan<byte> pixels, int width, int height, int bytesPerPixel)
    {
        var length = width * height;
        if (width <= 0 || height <= 0 || pixels.Length < length * bytesPerPixel)
        {
            return null;
        }
        var grey = System.Buffers.ArrayPool<byte>.Shared.Rent(length);
        try
        {
            for (int i = 0, p = 0; i < length; i++, p += bytesPerPixel)
            {
                // B, G, R
                grey[i] = (byte)((pixels[p] * 29 + pixels[p + 1] * 150 + pixels[p + 2] * 77) >> 8);
            }
            return Find(new LuminanceImage(grey, width, height));
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(grey);
        }
    }

    /// <summary>
    /// Reads rows (<paramref name="turned"/>: columns) spread over the page. When only one or two of them read a code (a low
    /// barcode, or one the scan spoiled in places), every row around them is read too.
    /// </summary>
    private static BarcodeResult? Search(LuminanceImage image, EanRow row, bool turned)
    {
        var count = turned ? image.Width : image.Height;
        var step = Math.Max(1, count / Rows);
        var readings = new List<(int Row, EanRow.Reading Reading)>();
        Read(image, row, turned, step / 2, count, step, readings);
        if (readings.Count == 0)
        {
            return null;
        }
        if (Agreed(readings, Agreeing) is { } found)
        {
            return found;
        }
        if (step == 1)
        {
            return null;
        }
        foreach (var at in readings.ConvertAll(reading => reading.Row))
        {
            readings.Clear();
            Read(image, row, turned, Math.Max(0, at - 2 * step), Math.Min(count, at + 2 * step + 1), 1, readings);
            if (Agreed(readings, AgreeingNeighbours) is { } near)
            {
                return near;
            }
        }
        return null;
    }

    private static void Read(LuminanceImage image, EanRow row, bool turned, int from, int to, int step, List<(int Row, EanRow.Reading Reading)> readings)
    {
        var column = turned ? new byte[image.Height] : [];
        for (var y = from; y < to; y += step)
        {
            ReadOnlySpan<byte> pixels;
            if (turned)
            {
                for (int x = 0, at = y; x < column.Length; x++, at += image.Width)
                {
                    column[x] = image.Pixels[at];
                }
                pixels = column;
            }
            else
            {
                pixels = image.Pixels.AsSpan(y * image.Width, image.Width);
            }
            if (row.Read(pixels) is { } reading)
            {
                readings.Add((y, reading));
            }
        }
    }

    /// <summary>
    /// The code at least <paramref name="agreeing"/> rows read: the ISBN when there is one beside another code (a price code, the
    /// distributor's), otherwise the one most rows read. A code far fewer rows read than another one is a misread of it.
    /// </summary>
    private static BarcodeResult? Agreed(List<(int Row, EanRow.Reading Reading)> readings, int agreeing)
    {
        var codes = readings.GroupBy(reading => reading.Reading.Code).Select(group => (Code: group.Key.ToString("D13", CultureInfo.InvariantCulture), Rows: group.Count()))
            .OrderByDescending(group => group.Rows).ToList();
        var likely = codes.FindAll(code => code.Rows >= agreeing && code.Rows * 3 >= codes[0].Rows);
        if (likely.Count == 0)
        {
            return null;
        }
        var best = likely.Find(code => Isbn.IsIsbn13(code.Code)).Code ?? likely[0].Code;
        var value = long.Parse(best, CultureInfo.InvariantCulture);
        // a row that misses the 5 digits can still read the first two as a 2-digit add-on: 5 digits win
        var addOn = readings.Where(reading => reading.Reading.Code == value && reading.Reading.AddOnLength > 0)
            .GroupBy(reading => (reading.Reading.AddOn, reading.Reading.AddOnLength))
            .Where(group => group.Count() >= AgreeingAddOn)
            .OrderByDescending(group => group.Key.AddOnLength).ThenByDescending(group => group.Count())
            .Select(group => group.Key.AddOn.ToString("D" + group.Key.AddOnLength, CultureInfo.InvariantCulture)).FirstOrDefault();
        return new BarcodeResult(best, Isbn.IsIsbn13(best) ? best : null, addOn);
    }
}
