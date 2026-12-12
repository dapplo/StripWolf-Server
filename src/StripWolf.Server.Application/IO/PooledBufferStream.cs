using System.Buffers;

namespace StripWolf.Server.Application.IO;

/// <summary>
/// A seekable in-memory stream made of 64 KiB blocks rented from <see cref="ArrayPool{T}.Shared"/>, for buffering a page or an
/// encoded image. Unlike <see cref="MemoryStream"/> it never allocates an array of 85,000 bytes or more (those go to the large
/// object heap and are only reclaimed by a full collection), never copies its content to grow, and gives its blocks back to the pool
/// when disposed. Not thread-safe. Reading after disposal throws.
/// </summary>
public sealed class PooledBufferStream : Stream
{
    /// <summary>The block size: below the large object heap threshold and a bucket of the shared pool.</summary>
    public const int BlockSize = 64 * 1024;

    private readonly List<byte[]> _blocks = [];
    private long _length;
    private long _position;
    private bool _disposed;

    /// <inheritdoc />
    public override bool CanRead => !_disposed;

    /// <inheritdoc />
    public override bool CanSeek => !_disposed;

    /// <inheritdoc />
    public override bool CanWrite => !_disposed;

    /// <inheritdoc />
    public override long Length
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _length;
        }
    }

    /// <inheritdoc />
    public override long Position
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _position;
        }
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _position = value;
        }
    }

    /// <summary>
    /// Copies <paramref name="source"/> to its end into a new buffer (positioned at the start); throws <paramref name="tooLarge"/>'s
    /// exception once more than <paramref name="maxBytes"/> were read.
    /// </summary>
    public static async Task<PooledBufferStream> CopyFromAsync(Stream source, long maxBytes, Func<Exception> tooLarge, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(tooLarge);
        var buffer = new PooledBufferStream();
        try
        {
            while (true)
            {
                var block = buffer.WritableBlock();
                var read = await source.ReadAsync(block, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }
                if (buffer._length + read > maxBytes)
                {
                    throw tooLarge();
                }
                buffer.Advance(read);
            }
            buffer._position = 0;
            return buffer;
        }
        catch
        {
            await buffer.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var total = 0;
        while (buffer.Length > 0 && _position < _length)
        {
            var block = _blocks[(int)(_position / BlockSize)];
            var offset = (int)(_position % BlockSize);
            var count = (int)Math.Min(Math.Min(buffer.Length, BlockSize - offset), _length - _position);
            block.AsSpan(offset, count).CopyTo(buffer);
            buffer = buffer[count..];
            _position += count;
            total += count;
        }
        return total;
    }

    /// <inheritdoc />
    public override int ReadByte()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_position >= _length)
        {
            return -1;
        }
        var value = _blocks[(int)(_position / BlockSize)][_position % BlockSize];
        _position++;
        return value;
    }

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        cancellationToken.IsCancellationRequested ? Task.FromCanceled<int>(cancellationToken) : Task.FromResult(Read(buffer, offset, count));

    /// <inheritdoc />
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        cancellationToken.IsCancellationRequested ? ValueTask.FromCanceled<int>(cancellationToken) : new ValueTask<int>(Read(buffer.Span));

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    /// <inheritdoc />
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_position > _length)
        {
            // a seek past the end: the gap reads as zeros
            ZeroFill(_length, _position);
        }
        while (buffer.Length > 0)
        {
            EnsureBlocks(_position + 1);
            var block = _blocks[(int)(_position / BlockSize)];
            var offset = (int)(_position % BlockSize);
            var count = Math.Min(buffer.Length, BlockSize - offset);
            buffer[..count].CopyTo(block.AsSpan(offset));
            buffer = buffer[count..];
            _position += count;
            _length = Math.Max(_length, _position);
        }
    }

    /// <inheritdoc />
    public override void WriteByte(byte value) => Write([value]);

    /// <inheritdoc />
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }
        Write(buffer, offset, count);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled(cancellationToken);
        }
        Write(buffer.Span);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        if (target < 0)
        {
            throw new IOException("An attempt was made to move the position before the beginning of the stream.");
        }
        _position = target;
        return target;
    }

    /// <inheritdoc />
    public override void SetLength(long value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        if (value > _length)
        {
            ZeroFill(_length, value);
        }
        _length = value;
        var needed = (int)((value + BlockSize - 1) / BlockSize);
        while (_blocks.Count > needed)
        {
            ArrayPool<byte>.Shared.Return(_blocks[^1]);
            _blocks.RemoveAt(_blocks.Count - 1);
        }
    }

    /// <inheritdoc />
    public override void Flush()
    {
    }

    /// <inheritdoc />
    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public override void CopyTo(Stream destination, int bufferSize)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ObjectDisposedException.ThrowIf(_disposed, this);
        while (_position < _length)
        {
            var segment = CurrentSegment();
            destination.Write(segment.Span);
            _position += segment.Length;
        }
    }

    /// <inheritdoc />
    public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ObjectDisposedException.ThrowIf(_disposed, this);
        while (_position < _length)
        {
            var segment = CurrentSegment();
            await destination.WriteAsync(segment, cancellationToken).ConfigureAwait(false);
            _position += segment.Length;
        }
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            _disposed = true;
            foreach (var block in _blocks)
            {
                ArrayPool<byte>.Shared.Return(block);
            }
            _blocks.Clear();
            _length = 0;
            _position = 0;
        }
        base.Dispose(disposing);
    }

    /// <summary>The rest of the block at the position (not past the end)</summary>
    private ReadOnlyMemory<byte> CurrentSegment()
    {
        var offset = (int)(_position % BlockSize);
        var count = (int)Math.Min(BlockSize - offset, _length - _position);
        return _blocks[(int)(_position / BlockSize)].AsMemory(offset, count);
    }

    /// <summary>The free space after the end in the last block (a new block when it is full), for reading straight into it</summary>
    private Memory<byte> WritableBlock()
    {
        _position = _length;
        EnsureBlocks(_length + 1);
        var offset = (int)(_length % BlockSize);
        return _blocks[(int)(_length / BlockSize)].AsMemory(offset);
    }

    private void Advance(int count)
    {
        _length += count;
        _position = _length;
    }

    private void EnsureBlocks(long length)
    {
        while ((long)_blocks.Count * BlockSize < length)
        {
            _blocks.Add(ArrayPool<byte>.Shared.Rent(BlockSize));
        }
    }

    /// <summary>Zeros the bytes from <paramref name="from"/> to <paramref name="to"/> (rented blocks hold old data)</summary>
    private void ZeroFill(long from, long to)
    {
        EnsureBlocks(to);
        for (var position = from; position < to;)
        {
            var offset = (int)(position % BlockSize);
            var count = (int)Math.Min(BlockSize - offset, to - position);
            _blocks[(int)(position / BlockSize)].AsSpan(offset, count).Clear();
            position += count;
        }
    }
}
