namespace StripWolf.Server.Application.Reading;

/// <summary>
/// The pages a background search (barcodes, OCR) may need of a book whose archive can only be read from the start (a solid RAR or
/// 7z without its converted CBZ, a standalone ACBF): to read page 40 of such a file the 39 before it are decompressed, so a
/// search that takes its pages one by one decompresses the start of the file once per page. Here the first page asked for
/// fetches, in one pass through the file, every wanted page of its group and keeps them encoded in memory; the search then
/// takes its pages in the order it prefers (the likeliest first) and still stops at its first find.
/// <para>
/// The wanted pages fall into two groups at their widest gap: the pages at the front and the pages at the back of the book. A
/// search that finds what it looks for in the front pages has then decompressed only those, and a search that goes on to the
/// back pages makes one more pass: two passes at most per search, where it was one per page.
/// </para>
/// One search uses it, from one thread at a time. What is kept is bounded (<see cref="MaxBytes"/>); a page that is not held
/// (over the bound, unreadable, not wanted) is simply read the usual way by <see cref="PageReader.ReadPageAsync"/>.
/// </summary>
public sealed class PagesAhead : IAsyncDisposable
{
    /// <summary>The most encoded bytes kept for one book (the pages a search wants are some 20 of 0.3 to 2 MB each)</summary>
    public const long MaxBytes = 64L * 1024 * 1024;

    private readonly PageReader _reader;
    private readonly ReadableBook _book;
    private readonly IReadOnlyList<BookPageInfo>[] _groups;
    private readonly bool[] _fetched;
    private readonly Dictionary<int, PooledBufferStream> _held = [];
    private long _heldBytes;

    internal PagesAhead(PageReader reader, ReadableBook book, IEnumerable<BookPageInfo> wanted)
    {
        _reader = reader;
        _book = book;
        _groups = Groups([.. wanted.DistinctBy(page => page.Number).OrderBy(page => page.Number)]);
        _fetched = new bool[_groups.Length];
    }

    /// <summary>Passes through the file made so far</summary>
    public int Passes { get; private set; }

    /// <summary>
    /// The pages (in page order) as one group, or as two split at their widest gap when some pages lie between them (the front
    /// and the back pages of a book; of two gaps as wide the first counts)
    /// </summary>
    public static IReadOnlyList<BookPageInfo>[] Groups(IReadOnlyList<BookPageInfo> pages)
    {
        int split = 0, widest = 1;
        for (var index = 1; index < pages.Count; index++)
        {
            var gap = pages[index].Number - pages[index - 1].Number;
            if (gap > widest)
            {
                widest = gap;
                split = index;
            }
        }
        return split == 0 ? [pages] : [[.. pages.Take(split)], [.. pages.Skip(split)]];
    }

    /// <summary>
    /// The encoded bytes of <paramref name="page"/> (positioned at the start; the caller disposes them), fetched with the other
    /// wanted pages of its group when it is the first of them asked for; null when the page is not held
    /// </summary>
    public async Task<PooledBufferStream?> TakeAsync(BookPageInfo page, CancellationToken cancellationToken)
    {
        for (var group = 0; group < _groups.Length; group++)
        {
            if (_fetched[group] || !_groups[group].Any(wanted => wanted.Number == page.Number))
            {
                continue;
            }
            _fetched[group] = true;
            Passes++;
            foreach (var (number, bytes) in await _reader.ReadPagesAsync(_book, _groups[group], MaxBytes - _heldBytes, cancellationToken))
            {
                _held[number] = bytes;
                _heldBytes += bytes.Length;
            }
        }
        if (!_held.Remove(page.Number, out var held))
        {
            return null;
        }
        _heldBytes -= held.Length;
        return held;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var bytes in _held.Values)
        {
            await bytes.DisposeAsync();
        }
        _held.Clear();
        _heldBytes = 0;
    }
}
