using System.Buffers.Binary;

namespace StripWolf.Server.Imaging;

/// <summary>
/// Takes a sequential Huffman JPEG of four inks apart into two JPEGs, one of the three colour inks and one of the black ink, without
/// decoding the pictures: the codes of every block are copied bit by bit into the file of their component, so nothing is lost.
/// <para>
/// ImageSharp decodes a CMYK JPEG only into colours: it mixes the four inks itself, with the rules for a JPEG file of its own
/// (inverted ink, its own colour profile), and offers neither the inks nor the rules of a PDF. The two parts it decodes as what they
/// are, a three-channel and a grey picture, also scaled down.
/// </para>
/// </summary>
internal static class JpegInks
{
    /// <summary>Bits looked up at once: most codes are shorter</summary>
    private const int QuickBits = 10;

    private const int Black = 3;

    /// <summary>The two JPEGs written: their lengths and what they show</summary>
    /// <param name="Ycc">Whether the colour inks are stored as YCbCr (YCCK, Adobe's transform 2). The colour JPEG is then the usual YCbCr
    /// one, whose red, green and blue are 255 minus cyan, magenta and yellow; else its red, green and blue are the inks themselves.</param>
    public readonly record struct Parts(int ColourLength, int BlackLength, int Width, int Height, bool Ycc);

    /// <summary>
    /// Writes the first three components of <paramref name="jpeg"/> to <paramref name="colour"/> and the fourth to
    /// <paramref name="black"/>. False (with part of it written) for a JPEG that is not one sequential Huffman frame of four 8-bit
    /// components of the same size in one scan, or that is damaged.
    /// </summary>
    /// <remarks>Neither part is longer than the whole (but for headers and stuffed bytes, which move): a part that does not fit is refused</remarks>
    public static bool TrySplit(ReadOnlySpan<byte> jpeg, Span<byte> colour, Span<byte> black, out Parts parts)
    {
        parts = default;
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
        {
            return false;
        }
        var colourWriter = new Writer(colour);
        var blackWriter = new Writer(black);
        colourWriter.Write(jpeg[..2]);
        blackWriter.Write(jpeg[..2]);
        var ycc = false;
        var tables = new HuffmanTable?[8];
        var components = new Component[Black + 1];
        int width = 0, height = 0, restartInterval = 0;
        var position = 2;
        while (position + 4 <= jpeg.Length)
        {
            if (jpeg[position] != 0xFF)
            {
                return false;
            }
            var marker = jpeg[position + 1];
            if (marker == 0xFF)
            {
                position++;
                continue;
            }
            int length = BinaryPrimitives.ReadUInt16BigEndian(jpeg[(position + 2)..]);
            if (length < 2 || position + 2 + length > jpeg.Length)
            {
                return false;
            }
            var whole = jpeg.Slice(position, length + 2);
            var segment = whole[4..];
            position += whole.Length;
            switch (marker)
            {
                case 0xC4:
                    if (!ReadTables(segment, tables))
                    {
                        return false;
                    }
                    break;
                case 0xC0 or 0xC1:
                    if (width != 0 || segment.Length != 6 + (3 * components.Length) || segment[0] != 8 || segment[5] != components.Length)
                    {
                        return false;
                    }
                    height = BinaryPrimitives.ReadUInt16BigEndian(segment[1..]);
                    width = BinaryPrimitives.ReadUInt16BigEndian(segment[3..]);
                    for (var i = 0; i < components.Length; i++)
                    {
                        // other samplings would put the black blocks in another order than a grey JPEG has them
                        if (segment[7 + (3 * i)] != 0x11)
                        {
                            return false;
                        }
                        components[i] = new Component { Id = segment[6 + (3 * i)] };
                    }
                    // what the three channels are, said by Adobe's marker: without it, or with it after the frame header, they mean YCbCr
                    colourWriter.Write([0xFF, 0xEE, 0, 14, (byte)'A', (byte)'d', (byte)'o', (byte)'b', (byte)'e', 0, 100, 0, 0, 0, 0, ycc ? (byte)1 : (byte)0]);
                    WritePart(marker, segment[..5], segment.Slice(6, 3 * Black), Black, [], ref colourWriter);
                    WritePart(marker, segment[..5], segment.Slice(6 + (3 * Black), 3), 1, [], ref blackWriter);
                    continue;
                case >= 0xC2 and <= 0xCF:
                    // progressive, lossless or arithmetic
                    return false;
                case 0xDB:
                    break;
                case 0xDD:
                    if (segment.Length < 2)
                    {
                        return false;
                    }
                    restartInterval = BinaryPrimitives.ReadUInt16BigEndian(segment);
                    break;
                case 0xEE when segment.Length >= 12 && segment.StartsWith("Adobe"u8):
                    if (width != 0)
                    {
                        // too late: the frame is written
                        return false;
                    }
                    ycc = segment[11] == 2;
                    continue;
                case 0xDA:
                    if (width == 0 || height == 0 || segment.Length != 4 + (2 * components.Length) || segment[0] != components.Length)
                    {
                        return false;
                    }
                    for (var i = 0; i < components.Length; i++)
                    {
                        var selector = segment[2 + (2 * i)];
                        if (segment[1 + (2 * i)] != components[i].Id || (selector >> 4) > 3 || (selector & 15) > 3
                            || tables[selector >> 4] is not { } dc || tables[4 + (selector & 15)] is not { } ac)
                        {
                            return false;
                        }
                        components[i].Dc = dc;
                        components[i].Ac = ac;
                    }
                    WritePart(marker, [], segment.Slice(1, 2 * Black), Black, segment[^3..], ref colourWriter);
                    WritePart(marker, [], segment.Slice(1 + (2 * Black), 2), 1, segment[^3..], ref blackWriter);
                    if (!CopyScan(jpeg[position..], components, ((width + 7) / 8) * (long)((height + 7) / 8), restartInterval, ref colourWriter, ref blackWriter)
                        || colourWriter.Full || blackWriter.Full)
                    {
                        return false;
                    }
                    parts = new Parts(colourWriter.Length, blackWriter.Length, width, height, ycc);
                    return true;
                default:
                    // metadata: not needed for the pixels
                    continue;
            }
            colourWriter.Write(whole);
            blackWriter.Write(whole);
        }
        return false;
    }

    /// <summary>A frame or scan header for some of the components</summary>
    private static void WritePart(byte marker, ReadOnlySpan<byte> before, ReadOnlySpan<byte> components, int count, ReadOnlySpan<byte> after, ref Writer output)
    {
        var length = 3 + before.Length + components.Length + after.Length;
        output.Write([0xFF, marker, (byte)(length >> 8), (byte)length]);
        output.Write(before);
        output.Write([(byte)count]);
        output.Write(components);
        output.Write(after);
    }

    private static bool ReadTables(ReadOnlySpan<byte> segment, HuffmanTable?[] tables)
    {
        while (segment.Length >= 17)
        {
            int kind = segment[0] >> 4, id = segment[0] & 15, symbols = 0;
            for (var i = 1; i <= 16; i++)
            {
                symbols += segment[i];
            }
            if (kind > 1 || id > 3 || symbols > 256 || segment.Length < 17 + symbols
                || HuffmanTable.Create(segment.Slice(1, 16), segment.Slice(17, symbols)) is not { } table)
            {
                return false;
            }
            tables[(kind * 4) + id] = table;
            segment = segment[(17 + symbols)..];
        }
        return segment.IsEmpty;
    }

    private static bool CopyScan(ReadOnlySpan<byte> data, Component[] components, long units, int restartInterval, ref Writer colour,
        ref Writer black)
    {
        var input = new BitReader(data);
        for (long unit = 0; unit < units; unit++)
        {
            if (restartInterval > 0 && unit > 0 && unit % restartInterval == 0)
            {
                if (!input.Restart(out var marker))
                {
                    return false;
                }
                colour.WriteMarker(marker);
                black.WriteMarker(marker);
            }
            for (var i = 0; i < Black; i++)
            {
                if (!CopyBlock(ref input, ref colour, components[i].Dc, components[i].Ac))
                {
                    return false;
                }
            }
            if (!CopyBlock(ref input, ref black, components[Black].Dc, components[Black].Ac))
            {
                return false;
            }
        }
        const byte endOfImage = 0xD9;
        colour.WriteMarker(endOfImage);
        black.WriteMarker(endOfImage);
        return true;
    }

    private static bool CopyBlock(ref BitReader input, ref Writer output, HuffmanTable dc, HuffmanTable ac)
    {
        var symbol = input.CopyCoefficient(dc, ref output);
        if (symbol is < 0 or > 15)
        {
            return false;
        }
        for (var i = 1; i < 64; i++)
        {
            symbol = input.CopyCoefficient(ac, ref output);
            if (symbol < 0)
            {
                return false;
            }
            var zeros = symbol >> 4;
            if ((symbol & 15) == 0 && zeros < 15)
            {
                return true;
            }
            i += zeros;
            if (i > 63)
            {
                return false;
            }
        }
        return true;
    }

    private struct Component
    {
        public byte Id;
        public HuffmanTable Dc;
        public HuffmanTable Ac;
    }

    private sealed class HuffmanTable
    {
        /// <summary>For the next <see cref="QuickBits"/> bits: the code's length shifted left by 8, and its symbol; 0 for a longer code</summary>
        private readonly ushort[] _quick = new ushort[1 << QuickBits];

        /// <summary>For each code length, the first 16-bit value (left aligned) past its codes</summary>
        private readonly int[] _end = new int[17];
        private readonly int[] _offset = new int[17];
        private readonly byte[] _symbols;

        private HuffmanTable(ReadOnlySpan<byte> symbols) => _symbols = symbols.ToArray();

        /// <summary>Null when the lengths do not make a code</summary>
        public static HuffmanTable? Create(ReadOnlySpan<byte> lengths, ReadOnlySpan<byte> symbols)
        {
            var table = new HuffmanTable(symbols);
            int code = 0, index = 0;
            for (var length = 1; length <= 16; length++)
            {
                var count = lengths[length - 1];
                table._offset[length] = index - code;
                if (code + count > 1 << length)
                {
                    return null;
                }
                if (length <= QuickBits)
                {
                    for (var i = 0; i < count; i++)
                    {
                        table._quick.AsSpan((code + i) << (QuickBits - length), 1 << (QuickBits - length)).Fill((ushort)((length << 8) | symbols[index + i]));
                    }
                }
                code += count;
                index += count;
                table._end[length] = code << (16 - length);
                code <<= 1;
            }
            return table;
        }

        /// <summary>The length (shifted left by 8) and symbol of the code that <paramref name="next"/> (16 bits) starts with; 0 for none</summary>
        public int Find(int next)
        {
            var quick = _quick[next >> (16 - QuickBits)];
            if (quick != 0)
            {
                return quick;
            }
            for (var length = QuickBits + 1; length <= 16; length++)
            {
                if (next < _end[length])
                {
                    return (length << 8) | _symbols[(next >> (16 - length)) + _offset[length]];
                }
            }
            return 0;
        }
    }

    /// <summary>Whether one of the four bytes is 0xFF</summary>
    private static bool HasMarkerByte(uint bytes) => ((~bytes - 0x01010101u) & bytes & 0x80808080u) != 0;

    /// <summary>Reads the entropy-coded data bit by bit</summary>
    private ref struct BitReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _position;

        /// <summary>The bits read but not used yet, left aligned</summary>
        private ulong _bits;
        private int _count;

        /// <summary>Bits invented after the end of the data (a marker): using them means the data is damaged</summary>
        private int _padding;

        /// <summary>Copies a code and the coefficient bits after it; the symbol, or -1 for damaged data</summary>
        public int CopyCoefficient(HuffmanTable table, ref Writer output)
        {
            if (_count < 32)
            {
                Fill();
            }
            var found = table.Find((int)(_bits >> 48));
            var length = found >> 8;
            var symbol = found & 0xFF;
            var total = length + (symbol & 15);
            if (length == 0 || _count - _padding < total)
            {
                return -1;
            }
            output.WriteBits(_bits >> (64 - total), total);
            _bits <<= total;
            _count -= total;
            return symbol;
        }

        /// <summary>Goes on after the restart marker that must follow here</summary>
        public bool Restart(out byte marker)
        {
            marker = 0;
            // less than a byte of padding may be left before the marker
            if (_count - _padding >= 8 || _position + 1 >= _data.Length || _data[_position] != 0xFF || _data[_position + 1] is < 0xD0 or > 0xD7)
            {
                return false;
            }
            marker = _data[_position + 1];
            _position += 2;
            _bits = 0;
            _count = 0;
            _padding = 0;
            return true;
        }

        private void Fill()
        {
            // four bytes at once when none is 0xFF (at most 31 bits are left here)
            if (_position + 4 <= _data.Length && BinaryPrimitives.ReadUInt32BigEndian(_data[_position..]) is var next && !HasMarkerByte(next))
            {
                _bits |= (ulong)next << (32 - _count);
                _count += 32;
                _position += 4;
                return;
            }
            while (_count <= 56)
            {
                if (_position >= _data.Length || (_data[_position] == 0xFF && (_position + 1 >= _data.Length || _data[_position + 1] != 0)))
                {
                    // a marker or the end: zeros from here on
                    _padding += 8;
                    _count += 8;
                    continue;
                }
                var value = _data[_position];
                _position += value == 0xFF ? 2 : 1;
                _bits |= (ulong)value << (56 - _count);
                _count += 8;
            }
        }
    }

    /// <summary>Writes a JPEG into memory of a fixed size; what does not fit is dropped and makes it <see cref="Full"/></summary>
    private ref struct Writer(Span<byte> memory)
    {
        private readonly Span<byte> _memory = memory;

        /// <summary>The bits of entropy-coded data not written yet, right aligned</summary>
        private ulong _bits;
        private int _count;

        public int Length { get; private set; }

        public bool Full { get; private set; }

        public void Write(scoped ReadOnlySpan<byte> values)
        {
            if (values.TryCopyTo(_memory[Length..]))
            {
                Length += values.Length;
            }
            else
            {
                Full = true;
            }
        }

        /// <summary>Entropy-coded data, at most 31 bits at once</summary>
        public void WriteBits(ulong value, int count)
        {
            _bits = (_bits << count) | value;
            _count += count;
            if (_count >= 32)
            {
                Flush();
            }
        }

        /// <summary>Fills the last byte of entropy-coded data up with ones, and writes a marker after it</summary>
        public void WriteMarker(byte marker)
        {
            if (_count % 8 is var used and > 0)
            {
                WriteBits((1UL << (8 - used)) - 1, 8 - used);
            }
            Flush();
            Write([0xFF, marker]);
        }

        private void Flush()
        {
            if (_memory.Length - Length < 16)
            {
                Full = true;
                _count &= 7;
                return;
            }
            if (_count >= 32 && (uint)(_bits >> (_count - 32)) is var next && !HasMarkerByte(next))
            {
                BinaryPrimitives.WriteUInt32BigEndian(_memory[Length..], next);
                Length += 4;
                _count -= 32;
            }
            while (_count >= 8)
            {
                _count -= 8;
                var value = (byte)(_bits >> _count);
                _memory[Length++] = value;
                if (value == 0xFF)
                {
                    // a data byte like a marker's first is followed by a zero
                    _memory[Length++] = 0;
                }
            }
        }
    }
}
