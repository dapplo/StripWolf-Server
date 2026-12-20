using ZXing;
using ZXing.Common;
using ZXing.OneD;

using StripWolf.Formats.Identifiers;
using StripWolf.Formats.Images;

namespace StripWolf.Barcodes;

/// <summary>
/// Finds the EAN-13 barcode on a page (the back cover, the front cover or an inner page with the indicia; which pages is
/// <c>BarcodePages</c>), with ZXing's one-dimensional EAN-13 reader on a greyscale
/// image (<see cref="LuminanceImage"/>, reduced by the caller while its longest edge stays at least <see cref="MinLongEdge"/> pixels). Only EAN-13 (which
/// includes UPC-A, read with a leading 0): ISBNs are printed as EAN-13 ("Bookland", 978/979). Search order, likeliest first: the
/// lower half of the page (where back cover barcodes almost always are) with ZXing's "try harder" row scan (rows from the middle
/// outwards, each read both ways, so upside down works too), then the upper half, then the whole page turned by 90° (a barcode
/// printed sideways); when all three fail, the same three for small barcodes on low-resolution scans (stretched rows, a local
/// threshold: <see cref="StretchedSource"/>, <see cref="LocalHistogramBinarizer"/>). A result must have a valid check digit (ZXing checks it, and so
/// does <see cref="Isbn.IsValidEan13"/>). A 2- or 5-digit add-on right of the code (the issue number of a US comic's UPC) is
/// read with it when rows agree on it (reader version 3). Allocation: a few hundred KiB per page (ZXing's rows, its binarizer and reader); the page itself is
/// never copied, also not to turn it. Thread-safe:
/// no shared state.
/// </summary>
public static class ComicBarcodes
{
    /// <summary>
    /// The version of this reader. Stored with every result, so a book scanned without success by an older version is scanned once more
    /// by a better one; raise it when detection improves.
    /// </summary>
    public const int Version = 4;

    /// <summary>
    /// The page is reduced by halves only while its longest edge stays at least this long (StripWolf Server: <c>ImageService.ReadLuminanceAsync</c>;
    /// measured in docs/benchmarks.md, "Barcodes"): <see cref="BarcodePages.MinLongEdge"/>, raised by reader version 4
    /// </summary>
    public const int MinLongEdge = BarcodePages.MinLongEdge;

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
        var lower = source.crop(0, half, image.Width, image.Height - half);
        var upper = source.crop(0, 0, image.Width, half);
        var turned = source.rotateCounterClockwise();
        return Scan(lower) ?? Scan(upper) ?? Scan(turned)
            // bars of about 2 pixels or less (a small barcode on a low-resolution scan): the thin bars come out grey, and one
            // threshold for a whole row (mostly picture) turns them white. Rows stretched to twice their width, each part of a row
            // against the threshold of its own surroundings.
            ?? Scan(new StretchedSource(lower), local: true)
            ?? Scan(new StretchedSource(upper), local: true)
            ?? Scan(new StretchedSource(turned), local: true);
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
    private static BarcodeResult? Scan(LuminanceSource source, bool local = false)
    {
        // ZXing's EAN-13 reader used alone fails with a NullReferenceException in ZXing.Net 0.16; the UPC/EAN reader limited to EAN-13 works
        var reader = new MultiFormatUPCEANReader(Hints);
        Binarizer binarizer = local ? new LocalHistogramBinarizer(source) : new GlobalHistogramBinarizer(source);
        var width = source.Width;
        var height = source.Height;
        var step = RowStep(height);
        var middle = height / 2;
        var row = new BitArray(width);
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        // add-ons read next to a code (code + " " + add-on), and the code the rows agreed on with the rows read since
        Dictionary<string, int>? addOns = null;
        string? agreed = null;
        int agreedSide = 0, misses = 0;
        for (var x = 0; ; x++)
        {
            var offset = (x + 1) / 2 * step;
            var y = middle + (x % 2 == 0 ? offset : -offset);
            if (y < 0 || y >= height)
            {
                break;
            }
            if (agreed is not null && x % 2 != agreedSide)
            {
                // once the code is agreed on, only the rows further into the barcode (away from the middle, on its side) are read
                continue;
            }
            var read = false;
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
                if (result?.Text is not { } text || !Isbn.IsValidEan13(text) || (agreed is not null && text != agreed))
                {
                    continue;
                }
                read = true;
                if (AddOn(result) is { } addOn)
                {
                    addOns ??= new Dictionary<string, int>(StringComparer.Ordinal);
                    var key = text + " " + addOn;
                    addOns[key] = addOns.GetValueOrDefault(key) + 1;
                }
                if (agreed is null)
                {
                    var count = seen.GetValueOrDefault(text) + 1;
                    seen[text] = count;
                    if (count >= Agreeing)
                    {
                        agreed = text;
                        agreedSide = x % 2;
                    }
                }
            }
            if (agreed is not null)
            {
                // the add-on's bars are shorter than the code's (its digits are printed above them) and small: the rows go on into
                // the barcode until rows agree on an add-on or the barcode ends (rows that no longer read it)
                misses = read ? 0 : misses + 1;
                if (AgreedAddOn(agreed, addOns, final: false) is not null || misses >= EndOfBarcode)
                {
                    break;
                }
            }
        }
        return agreed is null ? null : new BarcodeResult(agreed, Isbn.IsIsbn13(agreed) ? agreed : null, AgreedAddOn(agreed, addOns, final: true));
    }

    /// <summary>The 2- or 5-digit add-on ZXing read right of a code (the issue of a periodical, the price on a book), if any</summary>
    private static string? AddOn(Result result) =>
        result.ResultMetadata is { } metadata && metadata.TryGetValue(ResultMetadataType.UPC_EAN_EXTENSION, out var value)
            && value is string { Length: 2 or 5 } addOn && addOn.All(char.IsAsciiDigit)
            ? addOn
            : null;

    /// <summary>
    /// The add-on that <see cref="AddOnAgreeing"/> rows read with <paramref name="code"/>, if any. A 5-digit add-on wins; a 2-digit one
    /// counts only when no row read 5 digits (ZXing tries 5 digits first, and a row that misses them can still read the first two
    /// as a 2-digit add-on), and only once the search is <paramref name="final"/> (a later row may still read the 5).
    /// </summary>
    private static string? AgreedAddOn(string code, Dictionary<string, int>? addOns, bool final)
    {
        if (addOns is null)
        {
            return null;
        }
        string? five = null, two = null;
        int fiveCount = 0, twoCount = 0;
        var anyFive = false;
        foreach (var (key, count) in addOns)
        {
            if (key.Length <= code.Length + 1 || !key.StartsWith(code, StringComparison.Ordinal) || key[code.Length] != ' ')
            {
                continue;
            }
            var addOn = key[(code.Length + 1)..];
            if (addOn.Length == 5)
            {
                anyFive = true;
                if (count > fiveCount)
                {
                    (five, fiveCount) = (addOn, count);
                }
            }
            else if (count > twoCount)
            {
                (two, twoCount) = (addOn, count);
            }
        }
        if (fiveCount >= AddOnAgreeing)
        {
            return five;
        }
        return final && !anyFive && twoCount >= AddOnAgreeing ? two : null;
    }

    /// <summary>Rows that must read the same add-on (it has a check of its own: the parity pattern of its digits)</summary>
    private const int AddOnAgreeing = 2;

    /// <summary>Rows in a row that no longer read the agreed code: the barcode ended</summary>
    private const int EndOfBarcode = 3;

    /// <summary>Rows that must read the same code</summary>
    private const int Agreeing = 3;

    /// <summary>ZXing's row step with "try harder": about 256 rows over the height, at least every row</summary>
    private static int RowStep(int height) => Math.Max(1, height >> 8);

    /// <summary>
    /// ZXing's row binarizer (<see cref="GlobalHistogramBinarizer"/>: the threshold from the valley between the two highest peaks of
    /// a histogram of 32 buckets, a pixel compared after sharpening with its neighbours), with the histogram taken not over the whole
    /// row but over the <see cref="Radius"/> pixels on each side, for each block of <see cref="Block"/> pixels. Rows only.
    /// </summary>
    private sealed class LocalHistogramBinarizer(LuminanceSource source) : Binarizer(source)
    {
        /// <summary>Half the window, in stretched pixels: 50 pixels of the page, measured on a scan with 1.7 pixels per bar</summary>
        private const int Radius = 100;

        private const int Block = 8;

        private const int Buckets = 32;

        private byte[] _row = new byte[source.Width];
        private readonly int[] _histogram = new int[Buckets];

        public override BitArray getBlackRow(int y, BitArray row)
        {
            var width = Width;
            _row = LuminanceSource.getRow(y, _row);
            if (row is null || row.Size < width)
            {
                row = new BitArray(width);
            }
            else
            {
                row.clear();
            }
            var pixels = _row;
            Array.Clear(_histogram);
            // the window is [from, to): moved block by block
            int from = 0, to = 0;
            for (var start = 0; start < width; start += Block)
            {
                var center = start + Block / 2;
                var newFrom = Math.Max(0, center - Radius);
                var newTo = Math.Min(width, center + Radius);
                for (; to < newTo; to++)
                {
                    _histogram[pixels[to] >> 3]++;
                }
                for (; from < newFrom; from++)
                {
                    _histogram[pixels[from] >> 3]--;
                }
                var blackPoint = BlackPoint(_histogram);
                if (blackPoint < 0)
                {
                    continue;
                }
                var end = Math.Min(width, start + Block);
                for (var x = Math.Max(1, start); x < end && x < width - 1; x++)
                {
                    // ZXing's sharpening: a pixel against its two neighbours
                    if ((pixels[x] * 4 - pixels[x - 1] - pixels[x + 1]) / 2 < blackPoint)
                    {
                        row[x] = true;
                    }
                }
            }
            return row;
        }

        /// <summary>ZXing's <c>estimateBlackPoint</c>: the threshold in luminance, or -1 when the window has one peak only (no bars)</summary>
        private static int BlackPoint(int[] buckets)
        {
            int firstPeak = 0, firstPeakSize = 0;
            for (var x = 0; x < Buckets; x++)
            {
                if (buckets[x] > firstPeakSize)
                {
                    firstPeak = x;
                    firstPeakSize = buckets[x];
                }
            }
            int secondPeak = 0, secondPeakScore = 0;
            for (var x = 0; x < Buckets; x++)
            {
                var distance = x - firstPeak;
                var score = buckets[x] * distance * distance;
                if (score > secondPeakScore)
                {
                    secondPeak = x;
                    secondPeakScore = score;
                }
            }
            if (firstPeak > secondPeak)
            {
                (firstPeak, secondPeak) = (secondPeak, firstPeak);
            }
            if (secondPeak - firstPeak <= Buckets / 16)
            {
                return -1;
            }
            int bestValley = secondPeak - 1;
            long bestValleyScore = -1;
            for (var x = secondPeak - 1; x > firstPeak; x--)
            {
                long fromFirst = x - firstPeak;
                var score = fromFirst * fromFirst * (secondPeak - x) * (firstPeakSize - buckets[x]);
                if (score > bestValleyScore)
                {
                    bestValley = x;
                    bestValleyScore = score;
                }
            }
            return bestValley << 3;
        }

        public override BitMatrix BlackMatrix => throw new NotSupportedException("Rows only");

        public override Binarizer createBinarizer(LuminanceSource source) => new LocalHistogramBinarizer(source);
    }

    /// <summary>
    /// A view of another source with every row stretched to twice its width (linear interpolation: each pixel, then the mean of it and
    /// its right neighbour). Rows are made one at a time from a reused buffer of the source's width, so the page is not copied.
    /// Called by us only: neither crop nor rotate is supported.
    /// </summary>
    private sealed class StretchedSource(LuminanceSource source) : LuminanceSource(source.Width * 2, source.Height)
    {
        private byte[] _sourceRow = new byte[source.Width];

        public override byte[] getRow(int y, byte[] row)
        {
            if (row is null || row.Length < Width)
            {
                row = new byte[Width];
            }
            StretchRow(y, row);
            return row;
        }

        private void StretchRow(int y, Span<byte> row)
        {
            _sourceRow = source.getRow(y, _sourceRow);
            var last = source.Width - 1;
            for (var x = 0; x < last; x++)
            {
                row[2 * x] = _sourceRow[x];
                row[2 * x + 1] = (byte)((_sourceRow[x] + _sourceRow[x + 1] + 1) >> 1);
            }
            row[2 * last] = row[2 * last + 1] = _sourceRow[last];
        }

        public override byte[] Matrix
        {
            get
            {
                var matrix = new byte[Width * Height];
                for (var y = 0; y < Height; y++)
                {
                    StretchRow(y, matrix.AsSpan(y * Width, Width));
                }
                return matrix;
            }
        }
    }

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
