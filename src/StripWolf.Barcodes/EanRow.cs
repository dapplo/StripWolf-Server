using System.Numerics;
using System.Runtime.Intrinsics;

namespace StripWolf.Barcodes;

/// <summary>
/// Decodes the EAN-13 (and its 2- or 5-digit add-on) one row of pixels crosses. Made for scans: a module (the thinnest bar) may be
/// less than two pixels wide, and the printing or the scanner may have made every bar thinner or thicker than it should be. So the
/// edges between bars and gaps are placed between pixels, where the luminance crosses halfway between the darkest and the lightest
/// pixel of the surroundings, and how much too thick the bars are is measured on the guard bars (whose widths are known) and taken
/// off every bar before its digit is looked up. The edges are found 16 pixels at a time: they are what a page without a barcode
/// costs. The buffers are reused for every row; not thread-safe.
/// </summary>
internal sealed class EanRow
{
    /// <summary>The bars and gaps of an EAN-13: 3 guard, 6 × 4, 5 middle guard, 6 × 4, 3 guard</summary>
    private const int Elements = 59;

    /// <summary>The modules of an EAN-13</summary>
    private const int Modules = 95;

    /// <summary>The edges looked at around a pixel for the darkest and lightest one: about 50 pixels each way, in blocks</summary>
    private const int Block = 8;
    private const int BlocksAround = 6;

    /// <summary>Luminance between the darkest and the lightest pixel below which the surroundings have no bars</summary>
    private const int MinContrast = 40;

    /// <summary>A row with fewer edges than this has no grey bars that sharpening would bring out: at least the wide ones are seen without</summary>
    private const int MinEdgesToSharpen = 24;

    /// <summary>The narrowest module that can be told apart, in pixels</summary>
    private const double MinModule = 0.9;

    /// <summary>The bars may be this much too thick or thin, in modules, on each bar's two edges together</summary>
    private const double MaxGain = 0.75;

    /// <summary>The paper between a code and its add-on, in modules: the standard says 7 to 12, comics are printed with up to about 30</summary>
    private const double MaxAddOnGap = 35;

    /// <summary>The largest sum of squared differences (in modules) between a digit's four widths and its pattern</summary>
    private const double MaxDigitError = 0.9;

    /// <summary>How much worse the second best digit must fit</summary>
    private const double MinDigitLead = 0.15;

    /// <summary>The four widths of each digit in modules, as printed in odd parity ("L"); even parity ("G") is the same backwards, "R" is L with the colours swapped</summary>
    private static ReadOnlySpan<byte> Widths =>
    [
        3, 2, 1, 1, 2, 2, 2, 1, 2, 1, 2, 2, 1, 4, 1, 1, 1, 1, 3, 2,
        1, 2, 3, 1, 1, 1, 1, 4, 1, 3, 1, 2, 1, 2, 1, 3, 3, 1, 1, 2,
    ];

    /// <summary>The first digit, by the parity of the six digits after it (a bit per digit, 1 for even, the first digit highest)</summary>
    private static ReadOnlySpan<byte> FirstDigitParity => [0b000000, 0b001011, 0b001101, 0b001110, 0b010011, 0b011001, 0b011100, 0b010101, 0b010110, 0b011010];

    /// <summary>The checksum of a 5-digit add-on, by the parity of its digits</summary>
    private static ReadOnlySpan<byte> AddOnParity => [0b11000, 0b10100, 0b10010, 0b10001, 0b01100, 0b00110, 0b00011, 0b01010, 0b01001, 0b00101];

    private readonly byte[] _row;
    private readonly byte[] _sharpened;
    private readonly byte[] _darkest;
    private readonly byte[] _lightest;
    private readonly ushort[] _sums;
    private readonly byte[] _limits;
    private readonly double[] _forward;
    private readonly double[] _backward;

    /// <param name="longestRow">the longest row that will be read, in pixels</param>
    public EanRow(int longestRow)
    {
        var length = Padded(longestRow);
        var blocks = length / Block;
        _row = new byte[length];
        _sharpened = new byte[longestRow];
        _darkest = new byte[blocks + 2 * BlocksAround + Vector128<byte>.Count];
        _lightest = new byte[_darkest.Length];
        _darkest.AsSpan(0, BlocksAround).Fill(255);
        _sums = new ushort[blocks];
        _limits = new byte[blocks];
        _forward = new double[longestRow + 1];
        _backward = new double[longestRow + 1];
    }

    /// <summary>The length of a row in whole vectors</summary>
    private static int Padded(int length) => (length + Vector128<byte>.Count - 1) / Vector128<byte>.Count * Vector128<byte>.Count;

    /// <summary>What a row read: the 13 digits as a number, and the add-on with its length (0: none)</summary>
    internal readonly record struct Reading(long Code, int AddOn, int AddOnLength);

    /// <summary>
    /// Reads a row in both directions (a barcode may be upside down): the first code with valid check digit, or null.
    /// </summary>
    public Reading? Read(ReadOnlySpan<byte> row)
    {
        if (ReadEdges(row, out var edges) is { } reading)
        {
            return reading;
        }
        if (edges < MinEdgesToSharpen)
        {
            return null;
        }
        // bars of less than two pixels come out grey: sharpened, each pixel against its two neighbours, they are dark again
        var sharp = _sharpened.AsSpan(0, row.Length);
        sharp[0] = row[0];
        sharp[^1] = row[^1];
        var x = 1;
        for (; x + Vector128<byte>.Count < row.Length; x += Vector128<byte>.Count)
        {
            var pixels = Vector128.Create(row.Slice(x, Vector128<byte>.Count));
            var before = Vector128.Create(row.Slice(x - 1, Vector128<byte>.Count));
            var after = Vector128.Create(row.Slice(x + 1, Vector128<byte>.Count));
            // half their sum without a carry; then what the pixel is above it is added, or what it is below it taken off
            var between = (before & after) + ((before ^ after) >> 1);
            var sharper = Vector128.SubtractSaturate(Vector128.AddSaturate(pixels, Vector128.SubtractSaturate(pixels, between)), Vector128.SubtractSaturate(between, pixels));
            sharper.CopyTo(sharp[x..]);
        }
        for (; x < row.Length - 1; x++)
        {
            sharp[x] = (byte)Math.Clamp(2 * row[x] - (row[x - 1] + row[x + 1]) / 2, 0, 255);
        }
        return ReadEdges(sharp, out _);
    }

    private Reading? ReadEdges(ReadOnlySpan<byte> row, out int count)
    {
        count = FindEdges(row, out var startsWithBar);
        if (count <= Elements)
        {
            return null;
        }
        if (ReadFrom(_forward.AsSpan(0, count), startsWithBar) is { } reading)
        {
            return reading;
        }
        for (var i = 0; i < count; i++)
        {
            _backward[i] = row.Length - _forward[count - 1 - i];
        }
        // count edges have count - 1 bars and gaps between them: the last one is a bar when the first is and their number is odd
        return ReadFrom(_backward.AsSpan(0, count), startsWithBar == (count % 2 == 0));
    }

    /// <summary>
    /// The places where the row changes between dark and light, in pixels with fractions, into <see cref="_forward"/>; the number of them.
    /// </summary>
    private int FindEdges(ReadOnlySpan<byte> row, out bool startsWithBar)
    {
        // whole vectors: the pixels after the end repeat the last one, so the darkest and lightest stay the same
        var length = Padded(row.Length);
        row.CopyTo(_row);
        _row.AsSpan(row.Length, length - row.Length).Fill(row[^1]);
        FindLimits(length);
        var count = 0;
        startsWithBar = false;
        // a bit per pixel, the first one lowest
        uint dark = 0, last = 0;
        for (var start = 0; start < length; start += Vector128<byte>.Count)
        {
            var limits = Vector128.Create(Vector64.Create(_limits[start / Block]), Vector64.Create(_limits[start / Block + 1]));
            dark = Vector128.LessThan(Vector128.Create(_row.AsSpan(start, Vector128<byte>.Count)), limits).ExtractMostSignificantBits();
            for (var changes = (dark ^ (dark << 1 | last)) & 0xFFFF; changes != 0; changes &= changes - 1)
            {
                var bit = BitOperations.TrailingZeroCount(changes);
                var x = start + bit;
                if (x >= row.Length)
                {
                    break;
                }
                if (count == 0)
                {
                    startsWithBar = (dark >> bit & 1) != 0;
                }
                // a bar at the edge of the scan starts there
                _forward[count++] = x == 0 ? 0 : Edge(row[x - 1], row[x], x);
            }
            last = dark >> (Vector128<byte>.Count - 1);
        }
        if ((dark >> ((row.Length - 1) % Vector128<byte>.Count) & 1) != 0)
        {
            _forward[count++] = row.Length;
        }
        return count;
    }

    /// <summary>Where the luminance crosses halfway between the darkest and the lightest one, between the pixel <paramref name="x"/> and the one before it</summary>
    private double Edge(int before, int after, int x)
    {
        var halfway = _sums[x / Block] / 2.0;
        // halfway may have moved with the block: then the edge is taken between the two pixels
        return x - 0.5 + (before == after ? 0.5 : Math.Clamp((before - halfway) / (before - after), 0, 1));
    }

    /// <summary>
    /// For every block of <see cref="_row"/> the darkest and lightest pixel around it, added up (<see cref="_sums"/>), and the luminance
    /// below which its pixels are dark (<see cref="_limits"/>; 0, so none, where there are no bars)
    /// </summary>
    private void FindLimits(int length)
    {
        var blocks = length / Block;
        for (var block = 0; block < blocks; block += 2)
        {
            var pixels = Vector128.Create(_row.AsSpan(block * Block, Vector128<byte>.Count));
            var darkest = pixels;
            var lightest = pixels;
            // halves, quarters and eighths of the two blocks onto each other: the lowest byte of each has it in the end
            for (var shift = 32; shift >= 8; shift /= 2)
            {
                darkest = Vector128.Min(darkest, (darkest.AsUInt64() >> shift).AsByte());
                lightest = Vector128.Max(lightest, (lightest.AsUInt64() >> shift).AsByte());
            }
            (_darkest[BlocksAround + block], _darkest[BlocksAround + block + 1]) = (darkest[0], darkest[Block]);
            (_lightest[BlocksAround + block], _lightest[BlocksAround + block + 1]) = (lightest[0], lightest[Block]);
        }
        // beyond the row there is nothing (before it, the arrays keep what the constructor put there)
        _darkest.AsSpan(BlocksAround + blocks).Fill(255);
        _lightest.AsSpan(BlocksAround + blocks).Clear();
        for (var from = 0; from < blocks; from += Vector128<byte>.Count)
        {
            Vector128<byte> darkest = Vector128<byte>.AllBitsSet, lightest = Vector128<byte>.Zero;
            for (var near = from; near <= from + 2 * BlocksAround; near++)
            {
                darkest = Vector128.Min(darkest, Vector128.Create(_darkest.AsSpan(near, Vector128<byte>.Count)));
                lightest = Vector128.Max(lightest, Vector128.Create(_lightest.AsSpan(near, Vector128<byte>.Count)));
            }
            for (var i = 0; i < Vector128<byte>.Count && from + i < blocks; i++)
            {
                int dark = darkest[i], light = lightest[i];
                _sums[from + i] = (ushort)(dark + light);
                _limits[from + i] = light - dark < MinContrast ? (byte)0 : (byte)((dark + light + 1) / 2);
            }
        }
    }

    private static Reading? ReadFrom(ReadOnlySpan<double> edges, bool startsWithBar)
    {
        for (var start = startsWithBar ? 0 : 1; start + Elements < edges.Length; start += 2)
        {
            if (TryCode(edges, start, out var code, out var module))
            {
                var (addOn, length) = AddOn(edges, start + Elements, module);
                return new Reading(code, addOn, length);
            }
        }
        return null;
    }

    private static bool TryCode(ReadOnlySpan<double> edges, int start, out long code, out double module)
    {
        code = 0;
        module = (edges[start + Elements] - edges[start]) / Modules;
        var quiet = 3 * module;
        if (module < MinModule
            || !IsNear(edges, start, 3, 3 * module, module)
            || (start > 0 && edges[start] - edges[start - 1] < quiet)
            || (start + Elements + 1 < edges.Length && edges[start + Elements + 1] - edges[start + Elements] < quiet)
            || !IsNear(edges, start + 27, 5, 5 * module, 1.2 * module)
            || !IsNear(edges, start + 56, 3, 3 * module, module))
        {
            return false;
        }
        // every guard bar and gap is one module wide: what the bars have more than the gaps, they gained in print or scan
        var bars = (Width(edges, start) + Width(edges, start + 2) + Width(edges, start + 28) + Width(edges, start + 30)
            + Width(edges, start + 56) + Width(edges, start + 58)) / 6;
        var gaps = (Width(edges, start + 1) + Width(edges, start + 27) + Width(edges, start + 29) + Width(edges, start + 31) + Width(edges, start + 57)) / 5;
        var gain = (bars - gaps) / 2;
        if (Math.Abs(gain) > MaxGain * module)
        {
            return false;
        }
        var parity = 0;
        var sum = 0;
        for (var digit = 0; digit < 12; digit++)
        {
            var right = digit >= 6;
            var value = Digit(edges, start + 3 + 4 * digit + (right ? 5 : 0), module, gain, startsWithBar: right, evenToo: !right, out var even);
            if (value < 0)
            {
                return false;
            }
            code = code * 10 + value;
            // the digits after the first one: weights 3, 1, 3, 1 …
            sum += digit % 2 == 0 ? 3 * value : value;
            if (!right)
            {
                parity = parity * 2 + (even ? 1 : 0);
            }
        }
        var first = FirstDigitParity.IndexOf((byte)parity);
        if (first < 0 || (sum + first) % 10 != 0)
        {
            return false;
        }
        code += first * 1_000_000_000_000L;
        return true;
    }

    /// <summary>
    /// The add-on right of the code whose last bar ends at the edge <paramref name="end"/>; its length is 0 when there is none
    /// </summary>
    private static (int Value, int Length) AddOn(ReadOnlySpan<double> edges, int end, double module)
    {
        var start = end + 1;
        if (start >= edges.Length || edges[start] - edges[end] > MaxAddOnGap * module)
        {
            return (0, 0);
        }
        if (AddOnDigits(edges, start, 5, module, out var five, out var parity) && AddOnParity.IndexOf((byte)parity) == AddOnChecksum(five))
        {
            return (five, 5);
        }
        return AddOnDigits(edges, start, 2, module, out var two, out parity) && parity == two % 4 ? (two, 2) : (0, 0);
    }

    private static int AddOnChecksum(int value) =>
        (3 * (value / 10_000 + value / 100 % 10 + value % 10) + 9 * (value / 1_000 % 10 + value / 10 % 10)) % 10;

    /// <summary>
    /// The digits of an add-on: a guard of 1, 1 and 2 modules, then the digits with a gap and a bar of one module between them, and
    /// only paper after it. It is measured on its own: a US comic's or a pocket book's add-on is printed later than the code, its
    /// bars thinner or thicker than the code's (<paramref name="codeModule"/> only says about how wide a module is).
    /// </summary>
    private static bool AddOnDigits(ReadOnlySpan<double> edges, int start, int count, double codeModule, out int value, out int parity)
    {
        value = parity = 0;
        var digits = start + 3;
        var end = digits + 6 * count - 2;
        if (end >= edges.Length)
        {
            return false;
        }
        var module = (edges[end] - edges[start]) / (9 * count + 2);
        if (Math.Abs(module - codeModule) > codeModule / 3 || (end + 1 < edges.Length && Width(edges, end) < 3 * module))
        {
            return false;
        }
        // the first guard bar and the bars between the digits are one module wide, and so are the gaps before them
        double bars = Width(edges, start), gaps = Width(edges, start + 1);
        for (var digit = 1; digit < count; digit++)
        {
            gaps += Width(edges, digits + 6 * digit - 2);
            bars += Width(edges, digits + 6 * digit - 1);
        }
        var gain = (bars - gaps) / (2 * count);
        if (Math.Abs(gain) > MaxGain * module || !IsNear(edges, start, 3, 4 * module + gain, module))
        {
            return false;
        }
        for (var digit = 0; digit < count; digit++)
        {
            var at = digits + 6 * digit;
            if (digit > 0 && !IsNear(edges, at - 2, 2, 2 * module, module))
            {
                return false;
            }
            var read = Digit(edges, at, module, gain, startsWithBar: false, evenToo: true, out var even);
            if (read < 0)
            {
                return false;
            }
            value = value * 10 + read;
            parity = parity * 2 + (even ? 1 : 0);
        }
        return true;
    }

    /// <summary>The digit whose four bars and gaps start at the edge <paramref name="start"/>, -1 when none fits well</summary>
    private static int Digit(ReadOnlySpan<double> edges, int start, double module, double gain, bool startsWithBar, bool evenToo, out bool even)
    {
        even = false;
        var width = edges[start + 4] - edges[start];
        if (Math.Abs(width - 7 * module) > 1.1 * module)
        {
            return -1;
        }
        Span<double> modules = stackalloc double[4];
        for (var i = 0; i < 4; i++)
        {
            var isBar = i % 2 == 0 == startsWithBar;
            modules[i] = (Width(edges, start + i) + (isBar ? -gain : gain)) * 7 / width;
        }
        double best = double.MaxValue, second = double.MaxValue;
        var digit = -1;
        for (var candidate = 0; candidate < 10; candidate++)
        {
            var pattern = Widths.Slice(4 * candidate, 4);
            double odd = 0, backwards = 0;
            for (var i = 0; i < 4; i++)
            {
                odd += (modules[i] - pattern[i]) * (modules[i] - pattern[i]);
                backwards += (modules[i] - pattern[3 - i]) * (modules[i] - pattern[3 - i]);
            }
            Take(odd, false, ref even);
            if (evenToo)
            {
                Take(backwards, true, ref even);
            }

            void Take(double error, bool isEven, ref bool even)
            {
                if (error < best)
                {
                    (second, best, digit, even) = (best, error, candidate, isEven);
                }
                else if (error < second)
                {
                    second = error;
                }
            }
        }
        return best <= MaxDigitError && second - best >= MinDigitLead ? digit : -1;
    }

    /// <summary>The width of the bar or gap that starts at the edge</summary>
    private static double Width(ReadOnlySpan<double> edges, int start) => edges[start + 1] - edges[start];

    /// <summary>Whether <paramref name="count"/> bars and gaps together are about as wide as expected</summary>
    private static bool IsNear(ReadOnlySpan<double> edges, int start, int count, double expected, double tolerance) =>
        Math.Abs(edges[start + count] - edges[start] - expected) <= tolerance;
}
