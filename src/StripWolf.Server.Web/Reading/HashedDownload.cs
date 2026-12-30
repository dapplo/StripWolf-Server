using System.IO.Hashing;

namespace StripWolf.Server.Web.Reading;

/// <summary>
/// A download that computes the checksum (XXH3-128) of what it sends, so a file that was given out is known when it comes back
/// (<see cref="IBookHashRepository"/>): the bytes pass through unchanged. Only a download of the whole file from its start gives one.
/// </summary>
/// <param name="content">The file's bytes (seekable; disposed with this stream)</param>
internal sealed class HashedDownload(Stream content) : Stream
{
    private readonly XxHash128 _hash = new();
    private long _hashed;
    private bool _sequential = true;

    /// <summary>The checksum in lowercase hex when everything was read, else null; set once the stream is disposed (the result does that before the response is completed)</summary>
    public string? Hash { get; private set; }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => content.Length;
    public override long Position { get => content.Position; set => content.Position = value; }

    public override int Read(Span<byte> buffer)
    {
        var at = content.Position;
        var read = content.Read(buffer);
        Append(at, buffer[..read]);
        return read;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var at = content.Position;
        var read = await content.ReadAsync(buffer, cancellationToken);
        Append(at, buffer.Span[..read]);
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override long Seek(long offset, SeekOrigin origin) => content.Seek(offset, origin);
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private void Append(long at, ReadOnlySpan<byte> bytes)
    {
        _sequential &= at == _hashed;
        if (_sequential)
        {
            _hash.Append(bytes);
            _hashed += bytes.Length;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Hash ??= _sequential && _hashed > 0 && content.CanRead && _hashed == content.Length ? Convert.ToHexStringLower(_hash.GetCurrentHash()) : null;
            content.Dispose();
        }
        base.Dispose(disposing);
    }
}
