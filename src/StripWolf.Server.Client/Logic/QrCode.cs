using System.Globalization;
using System.Text;

namespace StripWolf.Server.Client.Logic;

/// <summary>
/// A QR code encoder (ISO/IEC 18004) for the pairing link: byte mode, error correction level M, the smallest version (1 to 40)
/// that holds the data, and the mask with the lowest penalty score. Written after Project Nayuki's reference design (MIT); no
/// JavaScript and no package. <see cref="ToSvgPath"/> renders it for an inline SVG without any style attribute (CSP).
/// </summary>
public sealed class QrCode
{
    /// <summary>Error correction codewords per block, level M, by version (index 0 unused)</summary>
    private static readonly int[] EccCodewordsPerBlock =
        [-1, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26, 26, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28];

    /// <summary>Error correction blocks, level M, by version (index 0 unused)</summary>
    private static readonly int[] ErrorCorrectionBlocks =
        [-1, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16, 17, 17, 18, 20, 21, 23, 25, 26, 28, 29, 31, 33, 35, 37, 38, 40, 43, 45, 47, 49];

    /// <summary>The two format bits of level M</summary>
    private const int FormatBitsM = 0;

    private const int PenaltyN1 = 3, PenaltyN2 = 3, PenaltyN3 = 40, PenaltyN4 = 10;

    private readonly bool[,] _modules;
    private readonly bool[,] _isFunction;

    /// <summary>1 to 40</summary>
    public int Version { get; }

    /// <summary>Modules per side (17 + 4 × version), without the quiet zone</summary>
    public int Size { get; }

    /// <summary>The mask pattern (0 to 7)</summary>
    public int Mask { get; }

    /// <summary>True for a dark module (x = column, y = row, from the top left corner)</summary>
    public bool this[int x, int y] => x >= 0 && x < Size && y >= 0 && y < Size && _modules[y, x];

    /// <summary>True for modules of the finder, alignment and timing patterns and the format and version information</summary>
    public bool IsFunction(int x, int y) => _isFunction[y, x];

    /// <summary>Encodes text as UTF-8 bytes</summary>
    public static QrCode Encode(string text, int? mask = null) => Encode(Encoding.UTF8.GetBytes(text), mask);

    /// <summary>Encodes bytes; <paramref name="mask"/> forces a mask pattern (tests), else the one with the lowest penalty</summary>
    /// <exception cref="ArgumentException">More data than version 40-M holds (2331 bytes).</exception>
    public static QrCode Encode(byte[] data, int? mask = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (mask is < 0 or > 7)
        {
            throw new ArgumentOutOfRangeException(nameof(mask));
        }
        var version = 1;
        for (; ; version++)
        {
            if (version > 40)
            {
                throw new ArgumentException("Too much data for a QR code", nameof(data));
            }
            if (4 + CountBits(version) + data.Length * 8 <= DataCodewords(version) * 8)
            {
                break;
            }
        }

        // mode indicator (byte), character count, data, terminator, padding to a byte, pad codewords
        var bits = new BitBuffer();
        bits.Append(0b0100, 4);
        bits.Append(data.Length, CountBits(version));
        foreach (var b in data)
        {
            bits.Append(b, 8);
        }
        var capacity = DataCodewords(version) * 8;
        bits.Append(0, Math.Min(4, capacity - bits.Length));
        bits.Append(0, (8 - bits.Length % 8) % 8);
        for (var pad = 0xEC; bits.Length < capacity; pad ^= 0xEC ^ 0x11)
        {
            bits.Append(pad, 8);
        }
        return new QrCode(version, bits.ToBytes(), mask);
    }

    private QrCode(int version, byte[] dataCodewords, int? forcedMask)
    {
        Version = version;
        Size = version * 4 + 17;
        _modules = new bool[Size, Size];
        _isFunction = new bool[Size, Size];
        DrawFunctionPatterns();
        DrawCodewords(AddEccAndInterleave(dataCodewords));

        var mask = forcedMask ?? -1;
        if (mask < 0)
        {
            var best = int.MaxValue;
            for (var candidate = 0; candidate < 8; candidate++)
            {
                ApplyMask(candidate);
                DrawFormatBits(candidate);
                var penalty = PenaltyScore();
                if (penalty < best)
                {
                    best = penalty;
                    mask = candidate;
                }
                ApplyMask(candidate); // XOR again: undone
            }
        }
        Mask = mask;
        ApplyMask(mask);
        DrawFormatBits(mask);
    }

    /// <summary>
    /// An SVG path of the dark modules (one subpath per horizontal run), offset by <paramref name="quietZone"/> modules; use it
    /// with <c>viewBox="0 0 {Size + 2 × quietZone} …"</c>
    /// </summary>
    public string ToSvgPath(int quietZone = 4)
    {
        var path = new StringBuilder();
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                if (!_modules[y, x])
                {
                    continue;
                }
                var start = x;
                while (x + 1 < Size && _modules[y, x + 1])
                {
                    x++;
                }
                path.Append(CultureInfo.InvariantCulture, $"M{start + quietZone},{y + quietZone}h{x - start + 1}v1h-{x - start + 1}z");
            }
        }
        return path.ToString();
    }

    /// <summary>Bits of the character count of byte mode</summary>
    private static int CountBits(int version) => version <= 9 ? 8 : 16;

    /// <summary>Modules available for data and error correction (everything but function patterns)</summary>
    internal static int RawDataModules(int version)
    {
        var result = (16 * version + 128) * version + 64;
        if (version >= 2)
        {
            var alignments = version / 7 + 2;
            result -= (25 * alignments - 10) * alignments - 55;
            if (version >= 7)
            {
                result -= 36;
            }
        }
        return result;
    }

    /// <summary>Data codewords of a version at level M</summary>
    internal static int DataCodewords(int version) => RawDataModules(version) / 8 - EccCodewordsPerBlock[version] * ErrorCorrectionBlocks[version];

    private void DrawFunctionPatterns()
    {
        for (var i = 0; i < Size; i++)
        {
            SetFunction(6, i, i % 2 == 0);
            SetFunction(i, 6, i % 2 == 0);
        }
        DrawFinderPattern(3, 3);
        DrawFinderPattern(Size - 4, 3);
        DrawFinderPattern(3, Size - 4);

        var positions = AlignmentPatternPositions();
        var count = positions.Length;
        for (var i = 0; i < count; i++)
        {
            for (var j = 0; j < count; j++)
            {
                // not over the three finder patterns
                if (!((i == 0 && j == 0) || (i == 0 && j == count - 1) || (i == count - 1 && j == 0)))
                {
                    DrawAlignmentPattern(positions[i], positions[j]);
                }
            }
        }
        DrawFormatBits(0); // reserved now, written with the real mask at the end
        DrawVersion();
    }

    private void DrawFormatBits(int mask)
    {
        var data = FormatBitsM << 3 | mask;
        var remainder = data;
        for (var i = 0; i < 10; i++)
        {
            remainder = (remainder << 1) ^ ((remainder >> 9) * 0x537);
        }
        var bits = (data << 10 | remainder) ^ 0x5412;

        // around the top left finder
        for (var i = 0; i <= 5; i++)
        {
            SetFunction(8, i, Bit(bits, i));
        }
        SetFunction(8, 7, Bit(bits, 6));
        SetFunction(8, 8, Bit(bits, 7));
        SetFunction(7, 8, Bit(bits, 8));
        for (var i = 9; i < 15; i++)
        {
            SetFunction(14 - i, 8, Bit(bits, i));
        }
        // the copy next to the other two finders
        for (var i = 0; i < 8; i++)
        {
            SetFunction(Size - 1 - i, 8, Bit(bits, i));
        }
        for (var i = 8; i < 15; i++)
        {
            SetFunction(8, Size - 15 + i, Bit(bits, i));
        }
        SetFunction(8, Size - 8, true); // the dark module
    }

    private void DrawVersion()
    {
        if (Version < 7)
        {
            return;
        }
        var remainder = Version;
        for (var i = 0; i < 12; i++)
        {
            remainder = (remainder << 1) ^ ((remainder >> 11) * 0x1F25);
        }
        var bits = Version << 12 | remainder;
        for (var i = 0; i < 18; i++)
        {
            var bit = Bit(bits, i);
            var a = Size - 11 + i % 3;
            var b = i / 3;
            SetFunction(a, b, bit);
            SetFunction(b, a, bit);
        }
    }

    private void DrawFinderPattern(int x, int y)
    {
        for (var dy = -4; dy <= 4; dy++)
        {
            for (var dx = -4; dx <= 4; dx++)
            {
                var distance = Math.Max(Math.Abs(dx), Math.Abs(dy));
                int xx = x + dx, yy = y + dy;
                if (xx >= 0 && xx < Size && yy >= 0 && yy < Size)
                {
                    SetFunction(xx, yy, distance != 2 && distance != 4);
                }
            }
        }
    }

    private void DrawAlignmentPattern(int x, int y)
    {
        for (var dy = -2; dy <= 2; dy++)
        {
            for (var dx = -2; dx <= 2; dx++)
            {
                SetFunction(x + dx, y + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
            }
        }
    }

    /// <summary>Centre coordinates of the alignment patterns along one axis</summary>
    internal int[] AlignmentPatternPositions()
    {
        if (Version == 1)
        {
            return [];
        }
        var count = Version / 7 + 2;
        var step = (Version * 8 + count * 3 + 5) / (count * 4 - 4) * 2;
        var result = new int[count];
        result[0] = 6;
        for (int i = count - 1, position = Size - 7; i >= 1; i--, position -= step)
        {
            result[i] = position;
        }
        return result;
    }

    private void SetFunction(int x, int y, bool dark)
    {
        _modules[y, x] = dark;
        _isFunction[y, x] = true;
    }

    /// <summary>Splits the data into blocks, appends each block's Reed-Solomon codewords, and interleaves them</summary>
    private byte[] AddEccAndInterleave(byte[] data)
    {
        var blockCount = ErrorCorrectionBlocks[Version];
        var eccLength = EccCodewordsPerBlock[Version];
        var rawCodewords = RawDataModules(Version) / 8;
        var shortBlocks = blockCount - rawCodewords % blockCount;
        var shortBlockLength = rawCodewords / blockCount;

        var divisor = ReedSolomonDivisor(eccLength);
        var blocks = new byte[blockCount][];
        for (int i = 0, k = 0; i < blockCount; i++)
        {
            var dataLength = shortBlockLength - eccLength + (i < shortBlocks ? 0 : 1);
            var block = new byte[shortBlockLength + 1];
            Array.Copy(data, k, block, 0, dataLength);
            var ecc = ReedSolomonRemainder(data.AsSpan(k, dataLength), divisor);
            k += dataLength;
            Array.Copy(ecc, 0, block, block.Length - eccLength, eccLength);
            blocks[i] = block;
        }

        var result = new byte[rawCodewords];
        for (int i = 0, k = 0; i < blocks[0].Length; i++)
        {
            for (var j = 0; j < blockCount; j++)
            {
                // short blocks have no codeword at this position
                if (i != shortBlockLength - eccLength || j >= shortBlocks)
                {
                    result[k++] = blocks[j][i];
                }
            }
        }
        return result;
    }

    /// <summary>Places the codewords in the zigzag order (two columns at a time, from the bottom right, skipping column 6)</summary>
    private void DrawCodewords(byte[] codewords)
    {
        var i = 0;
        for (var right = Size - 1; right >= 1; right -= 2)
        {
            if (right == 6)
            {
                right = 5;
            }
            for (var vertical = 0; vertical < Size; vertical++)
            {
                for (var j = 0; j < 2; j++)
                {
                    var x = right - j;
                    var upward = ((right + 1) & 2) == 0;
                    var y = upward ? Size - 1 - vertical : vertical;
                    if (!_isFunction[y, x] && i < codewords.Length * 8)
                    {
                        _modules[y, x] = Bit(codewords[i >> 3], 7 - (i & 7));
                        i++;
                    }
                    // remainder bits stay light
                }
            }
        }
    }

    /// <summary>True when the mask pattern flips the module at (x, y)</summary>
    internal static bool MaskFlips(int mask, int x, int y) => mask switch
    {
        0 => (x + y) % 2 == 0,
        1 => y % 2 == 0,
        2 => x % 3 == 0,
        3 => (x + y) % 3 == 0,
        4 => (x / 3 + y / 2) % 2 == 0,
        5 => x * y % 2 + x * y % 3 == 0,
        6 => (x * y % 2 + x * y % 3) % 2 == 0,
        7 => ((x + y) % 2 + x * y % 3) % 2 == 0,
        _ => throw new ArgumentOutOfRangeException(nameof(mask)),
    };

    private void ApplyMask(int mask)
    {
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                if (!_isFunction[y, x] && MaskFlips(mask, x, y))
                {
                    _modules[y, x] = !_modules[y, x];
                }
            }
        }
    }

    /// <summary>The penalty of the current matrix (runs, 2×2 blocks, finder-like patterns, dark/light balance)</summary>
    private int PenaltyScore()
    {
        var result = 0;
        var history = new int[7];
        for (var pass = 0; pass < 2; pass++)
        {
            for (var a = 0; a < Size; a++)
            {
                var runColor = false;
                var run = 0;
                Array.Clear(history);
                for (var b = 0; b < Size; b++)
                {
                    var dark = pass == 0 ? _modules[a, b] : _modules[b, a];
                    if (dark == runColor)
                    {
                        run++;
                        if (run == 5)
                        {
                            result += PenaltyN1;
                        }
                        else if (run > 5)
                        {
                            result++;
                        }
                    }
                    else
                    {
                        AddHistory(run, history);
                        if (!runColor)
                        {
                            result += CountFinderPatterns(history) * PenaltyN3;
                        }
                        runColor = dark;
                        run = 1;
                    }
                }
                result += TerminateAndCount(runColor, run, history) * PenaltyN3;
            }
        }
        for (var y = 0; y < Size - 1; y++)
        {
            for (var x = 0; x < Size - 1; x++)
            {
                var color = _modules[y, x];
                if (color == _modules[y, x + 1] && color == _modules[y + 1, x] && color == _modules[y + 1, x + 1])
                {
                    result += PenaltyN2;
                }
            }
        }
        var darkCount = 0;
        foreach (var module in _modules)
        {
            if (module)
            {
                darkCount++;
            }
        }
        var total = Size * Size;
        var k = (Math.Abs(darkCount * 20 - total * 10) + total - 1) / total - 1;
        return result + k * PenaltyN4;
    }

    private static int CountFinderPatterns(int[] history)
    {
        var n = history[1];
        var core = n > 0 && history[2] == n && history[3] == n * 3 && history[4] == n && history[5] == n;
        return (core && history[0] >= n * 4 && history[6] >= n ? 1 : 0) + (core && history[6] >= n * 4 && history[0] >= n ? 1 : 0);
    }

    private int TerminateAndCount(bool runColor, int run, int[] history)
    {
        if (runColor)
        {
            AddHistory(run, history);
            run = 0;
        }
        run += Size; // the light quiet zone after the line
        AddHistory(run, history);
        return CountFinderPatterns(history);
    }

    private void AddHistory(int run, int[] history)
    {
        if (history[0] == 0)
        {
            run += Size; // the light quiet zone before the line
        }
        Array.Copy(history, 0, history, 1, history.Length - 1);
        history[0] = run;
    }

    /// <summary>The generator polynomial of degree <paramref name="degree"/> over GF(256), highest coefficient (1) omitted</summary>
    public static byte[] ReedSolomonDivisor(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;
        var root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < result.Length; j++)
            {
                result[j] = (byte)GfMultiply(result[j], root);
                if (j + 1 < result.Length)
                {
                    result[j] ^= result[j + 1];
                }
            }
            root = GfMultiply(root, 0x02);
        }
        return result;
    }

    /// <summary>The Reed-Solomon error correction codewords of <paramref name="data"/></summary>
    public static byte[] ReedSolomonRemainder(ReadOnlySpan<byte> data, byte[] divisor)
    {
        var result = new byte[divisor.Length];
        foreach (var b in data)
        {
            var factor = b ^ result[0];
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (var i = 0; i < result.Length; i++)
            {
                result[i] ^= (byte)GfMultiply(divisor[i], factor);
            }
        }
        return result;
    }

    /// <summary>Multiplication in GF(2^8) modulo x^8 + x^4 + x^3 + x^2 + 1</summary>
    public static int GfMultiply(int x, int y)
    {
        var z = 0;
        for (var i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return z;
    }

    private static bool Bit(int value, int index) => ((value >> index) & 1) != 0;

    private sealed class BitBuffer
    {
        private readonly List<bool> _bits = [];

        public int Length => _bits.Count;

        public void Append(int value, int length)
        {
            for (var i = length - 1; i >= 0; i--)
            {
                _bits.Add(((value >> i) & 1) != 0);
            }
        }

        public byte[] ToBytes()
        {
            var result = new byte[_bits.Count / 8];
            for (var i = 0; i < _bits.Count; i++)
            {
                if (_bits[i])
                {
                    result[i >> 3] |= (byte)(0x80 >> (i & 7));
                }
            }
            return result;
        }
    }
}
