using Microsoft.Win32.SafeHandles;

namespace StripWolf.Server.Files.Archives;

/// <summary>
/// A read-only, seekable stream made of ranges of one file and byte arrays, one after the other (<see cref="CbzComicInfoPatch"/>).
/// The file is read at the asked positions (<see cref="RandomAccess"/>), nothing is buffered; the stream owns the file handle.
/// </summary>
internal sealed class SegmentStream : Stream
{
    /// <summary>A range of the file (<see cref="Bytes"/> null) or bytes held in memory</summary>
    internal readonly record struct Segment(long FileOffset, long Length, byte[]? Bytes)
    {
        public static Segment FromFile(long offset, long length) => new(offset, length, null);

        public static Segment FromBytes(byte[] bytes) => new(0, bytes.Length, bytes);
    }

    private readonly SafeFileHandle _handle;
    private readonly Segment[] _segments;
    private readonly long[] _starts;
    private readonly long _length;
    private long _position;

    public SegmentStream(SafeFileHandle handle, IReadOnlyList<Segment> segments)
    {
        _handle = handle;
        _segments = segments.Where(segment => segment.Length > 0).ToArray();
        _starts = new long[_segments.Length];
        long start = 0;
        for (var i = 0; i < _segments.Length; i++)
        {
            _starts[i] = start;
            start += _segments[i].Length;
        }
        _length = start;
    }

    public override bool CanRead => !_handle.IsClosed;

    public override bool CanSeek => !_handle.IsClosed;

    public override bool CanWrite => false;

    public override long Length => _length;

    public override long Position
    {
        get => _position;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _position = value;
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
        if (buffer.IsEmpty || _position >= _length)
        {
            return 0;
        }
        var (segment, within, available) = Locate();
        var count = (int)Math.Min(buffer.Length, available);
        int read;
        if (segment.Bytes is { } bytes)
        {
            bytes.AsSpan((int)within, count).CopyTo(buffer);
            read = count;
        }
        else
        {
            read = RandomAccess.Read(_handle, buffer[..count], segment.FileOffset + within);
            if (read <= 0)
            {
                throw new EndOfStreamException("The file is shorter than when its layout was read.");
            }
        }
        _position += read;
        return read;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
        if (buffer.IsEmpty || _position >= _length)
        {
            return 0;
        }
        var (segment, within, available) = Locate();
        var count = (int)Math.Min(buffer.Length, available);
        int read;
        if (segment.Bytes is { } bytes)
        {
            bytes.AsMemory((int)within, count).CopyTo(buffer);
            read = count;
        }
        else
        {
            read = await RandomAccess.ReadAsync(_handle, buffer[..count], segment.FileOffset + within, cancellationToken);
            if (read <= 0)
            {
                throw new EndOfStreamException("The file is shorter than when its layout was read.");
            }
        }
        _position += read;
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override long Seek(long offset, SeekOrigin origin)
    {
        var position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        Position = position;
        return position;
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _handle.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>The segment at the position, the position within it and the bytes left in it</summary>
    private (Segment Segment, long Within, long Available) Locate()
    {
        var index = Array.BinarySearch(_starts, _position);
        if (index < 0)
        {
            index = ~index - 1;
        }
        var segment = _segments[index];
        var within = _position - _starts[index];
        return (segment, within, segment.Length - within);
    }
}
