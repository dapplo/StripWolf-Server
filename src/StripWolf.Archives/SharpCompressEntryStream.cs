using ArchiveException = StripWolf.Formats.Archives.ArchiveException;

namespace StripWolf.Archives;

/// <summary>
/// An entry as SharpCompress decompresses it. Damage often shows only while the entry is read (a wrong checksum at its end), so the
/// exceptions of reading are translated like those of opening it: the reader of a page sees an
/// <see cref="ArchiveException"/> for a damaged page, whenever the damage shows.
/// </summary>
internal sealed class SharpCompressEntryStream(Stream inner) : Stream
{
    private bool _failed;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        try
        {
            return inner.Read(buffer);
        }
        catch (Exception exception) when (Translate(exception) is { } translated)
        {
            _failed = true;
            throw translated;
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        try
        {
            return await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (Translate(exception) is { } translated)
        {
            _failed = true;
            throw translated;
        }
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
            try
            {
                // in a solid archive this decompresses what was not read of the entry
                inner.Dispose();
            }
            catch (Exception exception) when (Translate(exception) is { } translated)
            {
                // the reader knows already when reading failed; a second exception would hide the first
                if (!_failed)
                {
                    throw translated;
                }
            }
        }
        base.Dispose(disposing);
    }

    private static ArchiveException? Translate(Exception exception) => SharpCompressComicArchive.Translate(exception, onlySharpCompress: true);
}
