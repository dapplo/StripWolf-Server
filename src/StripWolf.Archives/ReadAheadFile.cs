using System.Buffers;
using Microsoft.Win32.SafeHandles;

namespace StripWolf.Archives;

/// <summary>
/// A file as an archive reader uses it: a jump from header to header reads little, a page read from its start to its end is fetched in
/// ever larger pieces, up to <see cref="LargestRead"/>. The decompressors ask for 16 to 64 KB at a time, and on a network share each of
/// these is a trip to the other computer and back (a page of 3 MB took about a hundred of them, one after the other), on a disk that
/// several readers share as many moves of its heads. The operating system's own read-ahead does not do this: it cannot tell the
/// jumps from the pages, and not every network file system has one.
/// </summary>
internal sealed class ReadAheadFile : Stream
{
    /// <summary>What is read after a jump: an archive's header, or a small file</summary>
    internal const int SmallestRead = 16 * 1024;

    /// <summary>The most that is read at once, and kept in memory per open archive</summary>
    internal const int LargestRead = 1024 * 1024;

    /// <summary>How much larger the next piece of a file read on is</summary>
    private const int Growth = 4;

    private readonly SafeFileHandle _handle;
    private readonly long _length;
    private byte[]? _buffer;
    private long _bufferStart;
    private int _buffered;
    private long _position;

    /// <summary>Where the last read of the file ended, and how much it was allowed to read: one that goes on there may read more</summary>
    private long _readTo = -1;
    private int _readSize;

    public ReadAheadFile(string path)
    {
        // Linux: without the flag the system reads ahead past every header too. Windows: the flag switches its file cache to a mode
        // meant for small reads, which is not wanted for the pages of a file on a share
        _handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, OperatingSystem.IsWindows() ? FileOptions.None : FileOptions.RandomAccess);
        try
        {
            _length = RandomAccess.GetLength(_handle);
        }
        catch
        {
            _handle.Dispose();
            throw;
        }
    }

    /// <summary>Reads of the file, and their bytes (for tests)</summary>
    internal int Reads { get; private set; }

    internal long BytesRead { get; private set; }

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

    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
        if (buffer.IsEmpty)
        {
            return 0;
        }
        var held = _position - _bufferStart;
        if (held < 0 || held >= _buffered)
        {
            var size = Prepare(buffer.Length);
            if (size == 0)
            {
                return Passed(RandomAccess.Read(_handle, buffer, _position));
            }
            Hold(RandomAccess.Read(_handle, _buffer.AsSpan(0, size), _position));
        }
        return Take(buffer);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
        if (buffer.IsEmpty)
        {
            return 0;
        }
        var held = _position - _bufferStart;
        if (held < 0 || held >= _buffered)
        {
            var size = Prepare(buffer.Length);
            if (size == 0)
            {
                return Passed(await RandomAccess.ReadAsync(_handle, buffer, _position, cancellationToken).ConfigureAwait(false));
            }
            Hold(await RandomAccess.ReadAsync(_handle, _buffer.AsMemory(0, size), _position, cancellationToken).ConfigureAwait(false));
        }
        return Take(buffer.Span);
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        if (target < 0)
        {
            throw new IOException("Before the start of the file");
        }
        return _position = target;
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
            GiveBack();
        }
        base.Dispose(disposing);
    }

    /// <summary>
    /// How much to read ahead at the position: more than the last time when it goes on where that ended, little after a jump. 0 when
    /// the caller wants at least as much itself: then it is read straight into its buffer.
    /// </summary>
    private int Prepare(int wanted)
    {
        _readSize = _position == _readTo ? Math.Min(_readSize * Growth, LargestRead) : SmallestRead;
        // nothing is held until the read succeeded
        _buffered = 0;
        if (wanted >= _readSize)
        {
            _readSize = Math.Min(wanted, LargestRead);
            return 0;
        }
        // at the end of the file no more than there is
        var size = (int)Math.Clamp(_length - _position, 1, _readSize);
        // after a jump the large buffer goes back: an archive that is only open holds little
        if (_buffer is null || _buffer.Length < size || (_readSize == SmallestRead && _buffer.Length > SmallestRead))
        {
            GiveBack();
            _buffer = ArrayPool<byte>.Shared.Rent(size);
        }
        return size;
    }

    private void Hold(int read)
    {
        (_bufferStart, _buffered) = (_position, read);
        Count(read);
    }

    private int Passed(int read)
    {
        Count(read);
        _position += read;
        return read;
    }

    private void Count(int read)
    {
        _readTo = _position + read;
        Reads++;
        BytesRead += read;
    }

    private int Take(Span<byte> buffer)
    {
        var from = (int)(_position - _bufferStart);
        var count = Math.Min(buffer.Length, _buffered - from);
        if (count <= 0)
        {
            return 0;
        }
        _buffer.AsSpan(from, count).CopyTo(buffer);
        _position += count;
        return count;
    }

    private void GiveBack()
    {
        if (_buffer is { } buffer)
        {
            _buffer = null;
            _buffered = 0;
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
