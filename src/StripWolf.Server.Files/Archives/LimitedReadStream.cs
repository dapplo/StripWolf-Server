namespace StripWolf.Server.Files.Archives;

/// <summary>
/// A read-only, forward-only wrapper that throws <see cref="ArchiveLimitExceededException"/> as soon as more than
/// <c>maxBytes</c> have been read, whatever the archive header claimed. Disposes the inner stream and an optional owner
/// (e.g. the SharpCompress reader of a solid archive).
/// </summary>
internal sealed class LimitedReadStream(Stream inner, long maxBytes, long declaredLength, IDisposable? owner = null) : Stream
{
    private long _read;

    /// <summary>The length the archive declared for the entry.</summary>
    public long DeclaredLength => declaredLength;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => _read;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        // Ask for one byte more than allowed, so an entry of exactly maxBytes passes and one byte more is detected
        var allowed = (int)Math.Min(buffer.Length, maxBytes - _read + 1);
        var read = inner.Read(buffer[..Math.Max(allowed, 0)]);
        return Count(read);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var allowed = (int)Math.Min(buffer.Length, maxBytes - _read + 1);
        var read = await inner.ReadAsync(buffer[..Math.Max(allowed, 0)], cancellationToken).ConfigureAwait(false);
        return Count(read);
    }

    public override int ReadByte()
    {
        Span<byte> one = stackalloc byte[1];
        return Read(one) == 0 ? -1 : one[0];
    }

    private int Count(int read)
    {
        _read += read;
        if (_read > maxBytes)
        {
            throw new ArchiveLimitExceededException($"The archive entry is larger than the limit of {maxBytes} bytes.");
        }

        return read;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
            owner?.Dispose();
        }

        base.Dispose(disposing);
    }
}
