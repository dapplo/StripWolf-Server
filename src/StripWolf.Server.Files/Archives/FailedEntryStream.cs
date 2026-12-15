using System.Runtime.ExceptionServices;

namespace StripWolf.Server.Files.Archives;

/// <summary>
/// The stream <see cref="Application.ComicFiles.IBookArchive.ReadEntries"/> hands a visitor for an entry of a non-solid archive
/// that could not be opened (its decompression failed): the first read throws that failure. So one damaged entry fails where it
/// is read, like a damaged page, and the visit goes on with the next entry instead of failing the whole book.
/// </summary>
internal sealed class FailedEntryStream(Exception failure) : Stream
{
    public Exception Failure { get; } = failure;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => Throw();

    public override int Read(Span<byte> buffer) => Throw();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private int Throw()
    {
        ExceptionDispatchInfo.Capture(Failure).Throw();
        return 0;
    }
}
