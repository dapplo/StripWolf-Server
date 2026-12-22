namespace StripWolf.Server.Application.Helpers;

/// <summary>The pages a helper read</summary>
/// <param name="Bytes">Their encoded bytes</param>
/// <param name="FromServer">Of those, the bytes that came through the server instead of from a folder</param>
/// <param name="Time">How long the searches waited for them (reading, and unpacking or drawing them)</param>
public readonly record struct HelperReading(long Bytes, long FromServer, TimeSpan Time)
{
    public static HelperReading None => default;

    public static HelperReading operator +(HelperReading one, HelperReading other) =>
        new(one.Bytes + other.Bytes, one.FromServer + other.FromServer, one.Time + other.Time);
}

/// <summary>
/// The pages of a book on a helper: from the file on this computer, else from the server. A page is fetched once and kept until the
/// book is done, because the text search looks at the covers again that the barcode search read. <c>reading</c> is told when a search
/// begins and ends to wait for a page.
/// </summary>
internal sealed class HelperPages(IHelperServer server, HelperConnection connection, string bookId, ISearchPages? local, bool canAskServer, TimeProvider clock, ILogger logger, Action<bool> reading) : ISearchPages
{
    /// <summary>The most encoded bytes kept of one book (as <see cref="PagesAhead.MaxBytes"/>)</summary>
    private const long MaxBytes = PagesAhead.MaxBytes;

    private readonly Dictionary<int, Stream> _held = [];
    private long _heldBytes;

    /// <summary>The server could not be reached for a page: what the search found says nothing about the book</summary>
    public bool ServerLost { get; private set; }

    /// <summary>The file could not be read here and the server's pages are no way around it: the server has to search the book</summary>
    public bool Unreadable { get; private set; }

    /// <summary>What was read so far</summary>
    public HelperReading Reading { get; private set; } = HelperReading.None;

    public async Task<SearchPage> ReadAsync(BookPageInfo page, int pdfLongEdge, CancellationToken cancellationToken)
    {
        var started = clock.GetTimestamp();
        reading(true);
        try
        {
            return await GetAsync(page, pdfLongEdge, cancellationToken);
        }
        finally
        {
            Reading += new HelperReading(0, 0, clock.GetElapsedTime(started));
            reading(false);
        }
    }

    private async Task<SearchPage> GetAsync(BookPageInfo page, int pdfLongEdge, CancellationToken cancellationToken)
    {
        if (_held.TryGetValue(page.Number, out var held))
        {
            held.Position = 0;
            return new SearchPage(new KeptStream(held));
        }
        if (local is not null)
        {
            try
            {
                var read = await local.ReadAsync(page, pdfLongEdge, cancellationToken);
                // rendered pages are drawn for each search at the size it wants
                return read.Encoded is { } encoded ? Keep(page.Number, encoded, fromServer: false) : read;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogDebug("Page {Page} of book {BookId} could not be read from the folder: {Reason}", page.Number, bookId, exception.Message);
                if (!canAskServer)
                {
                    Unreadable = true;
                    throw;
                }
            }
        }
        try
        {
            // only what the server cannot read either is a page that cannot be read
            return Keep(page.Number, await server.ReadPageAsync(connection, bookId, page.Number, cancellationToken)
                ?? throw new InvalidDataException("The server cannot read the page"), fromServer: true);
        }
        catch (HelperServerException)
        {
            ServerLost = true;
            throw;
        }
    }

    private SearchPage Keep(int number, Stream encoded, bool fromServer)
    {
        Reading += new HelperReading(encoded.Length, fromServer ? encoded.Length : 0, TimeSpan.Zero);
        if (_heldBytes + encoded.Length > MaxBytes)
        {
            return new SearchPage(encoded);
        }
        _held[number] = encoded;
        _heldBytes += encoded.Length;
        return new SearchPage(new KeptStream(encoded));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var stream in _held.Values)
        {
            await stream.DisposeAsync();
        }
        _held.Clear();
        if (local is not null)
        {
            await local.DisposeAsync();
        }
    }

    /// <summary>A kept page as a search reads it: disposing it leaves the page</summary>
    private sealed class KeptStream(Stream page) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => page.Length;

        public override long Position
        {
            get => page.Position;
            set => page.Position = value;
        }

        public override int Read(byte[] buffer, int offset, int count) => page.Read(buffer, offset, count);

        public override int Read(Span<byte> buffer) => page.Read(buffer);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => page.ReadAsync(buffer, cancellationToken);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            page.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override long Seek(long offset, SeekOrigin origin) => page.Seek(offset, origin);

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
