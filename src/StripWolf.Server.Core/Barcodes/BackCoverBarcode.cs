using StripWolf.Server.Core.Metadata;
using ZXing;
using ZXing.Common;
using ZXing.OneD;

namespace StripWolf.Server.Core.Barcodes;

/// <summary>An 8-bit greyscale image, row by row without padding (<see cref="Pixels"/> may be longer than Width × Height: a reused buffer)</summary>
public readonly record struct LuminanceImage(byte[] Pixels, int Width, int Height);

/// <summary>An EAN-13 found on a page: <see cref="Code"/> its 13 digits, <see cref="Isbn"/> the same when it is an ISBN (978/979)</summary>
public sealed record BarcodeResult(string Code, string? Isbn);

/// <summary>
/// Finds the EAN-13 barcode on a back cover (the last page of a book), with ZXing's one-dimensional EAN-13 reader on a greyscale
/// image (<see cref="LuminanceImage"/>, reduced by the caller while its longest edge stays at least <see cref="MinLongEdge"/> pixels). Only EAN-13 (which
/// includes UPC-A, read with a leading 0): ISBNs are printed as EAN-13 ("Bookland", 978/979). Search order, likeliest first: the
/// lower half of the page (where back cover barcodes almost always are) with ZXing's "try harder" row scan (rows from the middle
/// outwards, each read both ways, so upside down works too), then the upper half, then the whole page turned by 90° (a barcode
/// printed sideways). A result must have a valid check digit (ZXing checks it, and so
/// does <see cref="Isbn.IsValidEan13"/>). Allocation: a few hundred KiB per page (ZXing's rows, its binarizer and reader); the page itself is
/// never copied, also not to turn it. Thread-safe:
/// no shared state.
/// </summary>
public static class BackCoverBarcode
{
    /// <summary>
    /// The version of this reader. Stored with every result, so a book scanned without success by an older version is scanned once more
    /// by a better one; raise it when detection improves.
    /// </summary>
    public const int Version = 1;

    /// <summary>
    /// The page is reduced by halves only while its longest edge stays at least this long (<c>ImageService.ReadLuminanceAsync</c>;
    /// measured in docs/benchmarks.md, "Barcodes")
    /// </summary>
    public const int MinLongEdge = 1800;

    private static readonly Dictionary<DecodeHintType, object> Hints = new()
    {
        [DecodeHintType.TRY_HARDER] = true,
        [DecodeHintType.POSSIBLE_FORMATS] = new List<BarcodeFormat> { BarcodeFormat.EAN_13 },
    };

    /// <summary>The barcode, or null when the page has none that can be read</summary>
    public static BarcodeResult? Find(LuminanceImage image)
    {
        if (image.Width < 32 || image.Height < 32 || image.Pixels.Length < image.Width * image.Height)
        {
            return null;
        }
        var source = new GreySource(image.Pixels, image.Width, 0, 0, image.Width, image.Height);
        var half = image.Height / 2;
        return Scan(source.crop(0, half, image.Width, image.Height - half))
            ?? Scan(source.crop(0, 0, image.Width, half))
            ?? Scan(source.rotateCounterClockwise());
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
    /// ZXing's "try harder" row scan (as <c>OneDReader.doDecode</c>: rows from the middle outwards, every
    /// <see cref="RowStep"/>th row, each read left to right and right to left, so upside down works too), with one change: a code
    /// counts only when <see cref="Agreeing"/> rows read it. A printed barcode is many rows high and reads the same in each, while a
    /// misread (a wrong digit pair that still fits the check digit, measured at about 1 % of single reads on noisy pages) comes from
    /// one row.
    /// </summary>
    private static BarcodeResult? Scan(LuminanceSource source)
    {
        // ZXing's EAN-13 reader used alone fails with a NullReferenceException in ZXing.Net 0.16; the UPC/EAN reader limited to EAN-13 works
        var reader = new MultiFormatUPCEANReader(Hints);
        var binarizer = new GlobalHistogramBinarizer(source);
        var width = source.Width;
        var height = source.Height;
        var step = RowStep(height);
        var middle = height / 2;
        var row = new BitArray(width);
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var x = 0; ; x++)
        {
            var offset = (x + 1) / 2 * step;
            var y = middle + (x % 2 == 0 ? offset : -offset);
            if (y < 0 || y >= height)
            {
                break;
            }
            row = binarizer.getBlackRow(y, row);
            if (row is null)
            {
                row = new BitArray(width);
                continue;
            }
            for (var attempt = 0; attempt < 2; attempt++)
            {
                if (attempt == 1)
                {
                    row.reverse();
                }
                var result = reader.decodeRow(y, row, Hints);
                if (result?.Text is { } text && Isbn.IsValidEan13(text))
                {
                    var count = seen.GetValueOrDefault(text) + 1;
                    if (count >= Agreeing)
                    {
                        return new BarcodeResult(text, Isbn.IsIsbn13(text) ? text : null);
                    }
                    seen[text] = count;
                }
            }
        }
        return null;
    }

    /// <summary>Rows that must read the same code</summary>
    private const int Agreeing = 3;

    /// <summary>ZXing's row step with "try harder": about 256 rows over the height, at least every row</summary>
    private static int RowStep(int height) => Math.Max(1, height >> 8);

    /// <summary>
    /// A view of a greyscale buffer for ZXing: rows are copied out, crops and the turned view share the buffer (a row of the turned
    /// view is a column of the region, read top down, so turning a page costs no copy of it: 6 MB on the large object heap per page
    /// before, which let the GC heap grow by 100 MB during a library's barcode search). Called by us only: <see cref="RotateSupported"/> is
    /// false so that ZXing does not turn a region on its own.
    /// </summary>
    private sealed class GreySource : LuminanceSource
    {
        private readonly byte[] _pixels;
        private readonly int _stride;
        private readonly int _left;
        private readonly int _top;

        /// <summary>true: this view is the region turned counterclockwise by 90° (Width and Height are the turned ones)</summary>
        private readonly bool _turned;

        public GreySource(byte[] pixels, int stride, int left, int top, int width, int height, bool turned = false) : base(width, height)
        {
            _pixels = pixels;
            _stride = stride;
            _left = left;
            _top = top;
            _turned = turned;
        }

        public override byte[] getRow(int y, byte[] row)
        {
            if (row is null || row.Length < Width)
            {
                row = new byte[Width];
            }
            CopyRow(_pixels, y, row);
            return row;
        }

        /// <summary>Row <paramref name="y"/> of this view into <paramref name="row"/></summary>
        private void CopyRow(byte[] pixels, int y, Span<byte> row)
        {
            if (!_turned)
            {
                pixels.AsSpan((_top + y) * _stride + _left, Width).CopyTo(row);
                return;
            }
            // turned counterclockwise: row y is the region's column (regionWidth - 1 - y), its pixels from the region's top down;
            // the region is Height wide and Width high
            var from = _top * _stride + _left + Height - 1 - y;
            for (var x = 0; x < Width; x++, from += _stride)
            {
                row[x] = pixels[from];
            }
        }

        public override byte[] Matrix
        {
            get
            {
                var matrix = new byte[Width * Height];
                for (var y = 0; y < Height; y++)
                {
                    CopyRow(_pixels, y, matrix.AsSpan(y * Width, Width));
                }
                return matrix;
            }
        }

        public override bool CropSupported => !_turned;

        public override LuminanceSource crop(int left, int top, int width, int height) => _turned
            ? throw new NotSupportedException("A turned view cannot be cropped")
            : new GreySource(_pixels, _stride, _left + left, _top + top, width, height);

        public override bool RotateSupported => false;

        public override LuminanceSource rotateCounterClockwise() => _turned
            ? throw new NotSupportedException("A turned view cannot be turned again")
            : new GreySource(_pixels, _stride, _left, _top, Height, Width, turned: true);
    }
}
