using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace StripWolf.Server.Imaging;

/// <summary>
/// Reads a PNG at a half, a quarter or an eighth of its size, row by row: every pixel is the mean of a square of the picture's. ImageSharp
/// decodes a PNG only whole, 440 MB for a page of 146 megapixels; this holds two rows of the picture and the small result.
/// <para>Pictures with transparency and interlaced ones are left to ImageSharp.</para>
/// </summary>
internal static class ReducedPng
{
    /// <summary>A row is held in memory twice: no page is this wide</summary>
    private const int MaxWidth = 100_000;

    private static ReadOnlySpan<byte> Signature => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    /// The picture as <see cref="L8"/> (a PNG of greys) or <see cref="Rgb24"/>, each side divided by <paramref name="divisor"/> and rounded
    /// down; null for a kind that is not read here
    /// </summary>
    /// <exception cref="InvalidDataException">The file is damaged.</exception>
    public static Image? Decode(Stream source, int divisor, Configuration configuration)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(divisor, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(divisor, 8);
        try
        {
            return ReadHeader(source) is { } header && header.Width / divisor > 0 && header.Height / divisor > 0
                ? header.Grey ? Reduce<L8>(source, header, divisor, configuration) : Reduce<Rgb24>(source, header, divisor, configuration)
                : null;
        }
        catch (EndOfStreamException exception)
        {
            throw new InvalidDataException("The PNG ends early", exception);
        }
    }

    /// <summary>What comes before the picture's data</summary>
    /// <param name="Samples">The samples stored per pixel: 3 for RGB, else 1</param>
    /// <param name="Colours">The palette (RGB, 256 entries), null without one</param>
    /// <param name="DataLength">The length of the first IDAT chunk, at whose data the stream stands</param>
    private sealed record Header(int Width, int Height, int BitDepth, int Samples, byte[]? Colours, long DataLength)
    {
        public bool Grey => Samples == 1 && Colours is null;

        public int RowBytes => checked((int)((((long)Width * Samples * BitDepth) + 7) / 8));

        /// <summary>The distance to the byte left of one, for the row filters</summary>
        public int FilterStep => Math.Max(1, Samples * BitDepth / 8);
    }

    private static Header? ReadHeader(Stream source)
    {
        Span<byte> bytes = stackalloc byte[13];
        source.ReadExactly(bytes[..8]);
        if (!bytes[..8].SequenceEqual(Signature) || ReadChunk(source) is not (13, Chunk.Header))
        {
            return null;
        }
        source.ReadExactly(bytes);
        var (width, height) = (BinaryPrimitives.ReadUInt32BigEndian(bytes), BinaryPrimitives.ReadUInt32BigEndian(bytes[4..]));
        var (depth, colour, interlaced) = (bytes[8], bytes[9], bytes[12] != 0);
        var known = colour switch
        {
            0 => depth is 1 or 2 or 4 or 8 or 16,
            2 => depth is 8 or 16,
            3 => depth is 1 or 2 or 4 or 8,
            _ => false,
        };
        if (!known || interlaced || width is 0 or > MaxWidth || height is 0 or > int.MaxValue)
        {
            return null;
        }
        Skip(source, 4);
        byte[]? colours = null;
        while (true)
        {
            var (length, type) = ReadChunk(source);
            switch (type)
            {
                case Chunk.Data:
                    return colour == 3 && colours is null ? null : new Header((int)width, (int)height, depth, colour == 2 ? 3 : 1, colour == 3 ? colours : null, length);
                case Chunk.Transparency or Chunk.End:
                    return null;
                case Chunk.Palette when length <= 768:
                    colours = new byte[768];
                    source.ReadExactly(colours.AsSpan(0, (int)length));
                    Skip(source, 4);
                    break;
                default:
                    Skip(source, length + 4);
                    break;
            }
        }
    }

    private static Image<TPixel> Reduce<TPixel>(Stream source, Header header, int divisor, Configuration configuration)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        var channels = header.Grey ? 1 : 3;
        int width = header.Width / divisor, height = header.Height / divisor, area = divisor * divisor;
        var rowBytes = header.RowBytes;
        var row = ArrayPool<byte>.Shared.Rent(rowBytes);
        var above = ArrayPool<byte>.Shared.Rent(rowBytes);
        var pixels = ArrayPool<byte>.Shared.Rent(header.Width * channels);
        var sums = ArrayPool<int>.Shared.Rent(width * channels);
        var image = new Image<TPixel>(configuration, width, height);
        try
        {
            using var data = new DataStream(source, header.DataLength);
            using var inflated = new ZLibStream(data, CompressionMode.Decompress);
            Array.Clear(above, 0, rowBytes);
            image.ProcessPixelRows(rows =>
            {
                Span<byte> filter = stackalloc byte[1];
                for (var y = 0; y < height; y++)
                {
                    Array.Clear(sums, 0, width * channels);
                    for (var line = 0; line < divisor; line++)
                    {
                        inflated.ReadExactly(filter);
                        inflated.ReadExactly(row, 0, rowBytes);
                        Unfilter(filter[0], row.AsSpan(0, rowBytes), above.AsSpan(0, rowBytes), header.FilterStep);
                        Add(ToPixels(header, row, pixels), sums.AsSpan(0, width * channels), channels, divisor);
                        (row, above) = (above, row);
                    }
                    var target = MemoryMarshal.AsBytes(rows.GetRowSpan(y));
                    for (var x = 0; x < target.Length; x++)
                    {
                        target[x] = (byte)((sums[x] + (area / 2)) / area);
                    }
                }
            });
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(row);
            ArrayPool<byte>.Shared.Return(above);
            ArrayPool<byte>.Shared.Return(pixels);
            ArrayPool<int>.Shared.Return(sums);
        }
    }

    /// <summary>Takes back the filter of a row (PNG specification, 9.2); <paramref name="above"/> is the row before it, zeros for the first</summary>
    private static void Unfilter(byte filter, Span<byte> row, ReadOnlySpan<byte> above, int step)
    {
        switch (filter)
        {
            case 0:
                return;
            case 1:
                for (var x = step; x < row.Length; x++)
                {
                    row[x] += row[x - step];
                }
                return;
            case 2:
                for (var x = 0; x < row.Length; x++)
                {
                    row[x] += above[x];
                }
                return;
            case 3:
                for (var x = 0; x < row.Length; x++)
                {
                    row[x] += (byte)(((x < step ? 0 : row[x - step]) + above[x]) / 2);
                }
                return;
            case 4:
                for (var x = 0; x < row.Length; x++)
                {
                    row[x] += x < step ? above[x] : Paeth(row[x - step], above[x], above[x - step]);
                }
                return;
            default:
                throw new InvalidDataException("The PNG has a row of an unknown filter");
        }
    }

    private static byte Paeth(int left, int up, int corner)
    {
        var (byLeft, byUp, byCorner) = (Math.Abs(up - corner), Math.Abs(left - corner), Math.Abs(left + up - (2 * corner)));
        return (byte)(byLeft <= byUp && byLeft <= byCorner ? left : byUp <= byCorner ? up : corner);
    }

    /// <summary>The row as 8-bit greys or RGB, in <paramref name="pixels"/> unless it is that already</summary>
    private static ReadOnlySpan<byte> ToPixels(Header header, byte[] row, byte[] pixels)
    {
        var samples = header.Width * header.Samples;
        if (header.BitDepth == 8 && header.Colours is null)
        {
            return row.AsSpan(0, samples);
        }
        if (header.BitDepth == 16)
        {
            for (var i = 0; i < samples; i++)
            {
                pixels[i] = row[i * 2];
            }
            return pixels.AsSpan(0, samples);
        }
        var (depth, most) = (header.BitDepth, (1 << header.BitDepth) - 1);
        for (var x = 0; x < header.Width; x++)
        {
            var bit = (long)x * depth;
            var value = (row[bit >> 3] >> (8 - depth - (int)(bit & 7))) & most;
            if (header.Colours is { } colours)
            {
                colours.AsSpan(value * 3, 3).CopyTo(pixels.AsSpan(x * 3));
            }
            else
            {
                pixels[x] = (byte)(value * 255 / most);
            }
        }
        return pixels.AsSpan(0, header.Width * (header.Colours is null ? 1 : 3));
    }

    private static void Add(ReadOnlySpan<byte> pixels, Span<int> sums, int channels, int divisor)
    {
        var at = 0;
        for (var x = 0; x < sums.Length; x += channels)
        {
            for (var i = 0; i < divisor; i++)
            {
                for (var channel = 0; channel < channels; channel++)
                {
                    sums[x + channel] += pixels[at++];
                }
            }
        }
    }

    private enum Chunk
    {
        Other,
        Header,
        Palette,
        Transparency,
        Data,
        End,
    }

    private static (long Length, Chunk Type) ReadChunk(Stream source)
    {
        Span<byte> bytes = stackalloc byte[8];
        source.ReadExactly(bytes);
        var type = bytes[4..];
        return (BinaryPrimitives.ReadUInt32BigEndian(bytes),
            type.SequenceEqual("IHDR"u8) ? Chunk.Header
            : type.SequenceEqual("PLTE"u8) ? Chunk.Palette
            : type.SequenceEqual("tRNS"u8) ? Chunk.Transparency
            : type.SequenceEqual("IDAT"u8) ? Chunk.Data
            : type.SequenceEqual("IEND"u8) ? Chunk.End
            : Chunk.Other);
    }

    private static void Skip(Stream source, long bytes)
    {
        if (bytes > source.Length - source.Position)
        {
            throw new EndOfStreamException();
        }
        source.Position += bytes;
    }

    /// <summary>The data of the IDAT chunks, which follow each other, as one stream</summary>
    private sealed class DataStream(Stream source, long left) : Stream
    {
        private long _left = left;
        private bool _ended;

        public override int Read(Span<byte> buffer)
        {
            while (_left == 0 && !_ended)
            {
                Skip(source, 4);
                var (length, type) = ReadChunk(source);
                _ended = type != Chunk.Data;
                _left = _ended ? 0 : length;
            }
            if (_ended || buffer.Length == 0)
            {
                return 0;
            }
            var read = source.Read(buffer[..(int)Math.Min(buffer.Length, _left)]);
            _left -= read;
            return read;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush()
        {
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
