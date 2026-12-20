namespace StripWolf.Server.Application.Identification;

/// <summary>A book waiting for a search, with its series and whether a book of that series has a code (an ISBN, a barcode number) already</summary>
public sealed record PendingBook(string Id, string SeriesId, bool SeriesHasCode);

/// <summary>
/// The books of a search in the order of evidence, for a search that is expensive per book and finds a code in few of them (the
/// OCR): a code is printed in the books of a series or in none of them far more often than in some (on Robin's libraries
/// about nine of ten OCR finds were in a series where another book had a code). So the books of series with a code come first,
/// then <see cref="Probes"/> books of every other series (its first, middle and last waiting book: a series that got its codes
/// late shows them in the last one), then the rest. A find (<see cref="Found"/>) in a series without a code moves the books of
/// that series still waiting to the front. Every book is searched in the end, only the order differs, so a run that is
/// interrupted or takes days has found most of what there is to find early.
/// </summary>
public sealed class EvidenceOrder : IBookQueue
{
    /// <summary>The books searched of a series without a code before its other books wait for the end</summary>
    public const int Probes = 3;

    private readonly Lock _gate = new();
    private readonly Queue<string> _first = new();
    private readonly Queue<string> _probes = new();
    private readonly Queue<string> _rest = new();
    private readonly Dictionary<string, string> _seriesOf = new(StringComparer.Ordinal);
    /// <summary>Per series without a code: its books not taken yet, in their order</summary>
    private readonly Dictionary<string, List<string>> _waiting = new(StringComparer.Ordinal);
    /// <summary>Books moved to the front after a find: their old places in the other queues no longer count</summary>
    private readonly HashSet<string> _moved = new(StringComparer.Ordinal);
    private int _count;

    /// <param name="books">The books, the ones of a series in their order in the series; series keep the order of their first book</param>
    public EvidenceOrder(IReadOnlyList<PendingBook> books)
    {
        var order = new List<string>();
        var bySeries = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var coded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var book in books)
        {
            if (!_seriesOf.TryAdd(book.Id, book.SeriesId))
            {
                continue;
            }
            if (!bySeries.TryGetValue(book.SeriesId, out var list))
            {
                bySeries[book.SeriesId] = list = [];
                order.Add(book.SeriesId);
            }
            list.Add(book.Id);
            if (book.SeriesHasCode)
            {
                coded.Add(book.SeriesId);
            }
        }
        foreach (var series in order)
        {
            var list = bySeries[series];
            if (coded.Contains(series))
            {
                foreach (var id in list)
                {
                    _first.Enqueue(id);
                }
                continue;
            }
            _waiting[series] = list;
            var probes = ProbeIndexes(list.Count);
            foreach (var index in probes)
            {
                _probes.Enqueue(list[index]);
            }
        }
        foreach (var series in order)
        {
            if (!_waiting.TryGetValue(series, out var list))
            {
                continue;
            }
            var probes = ProbeIndexes(list.Count);
            for (var index = 0; index < list.Count; index++)
            {
                if (!probes.Contains(index))
                {
                    _rest.Enqueue(list[index]);
                }
            }
        }
        _count = _seriesOf.Count;
    }

    /// <summary>The places of the books of a series of <paramref name="count"/> waiting books that are searched first: the first, the middle and the last</summary>
    public static IReadOnlyList<int> ProbeIndexes(int count) => count switch
    {
        <= 0 => [],
        1 => [0],
        2 => [0, 1],
        _ => [0, count / 2, count - 1],
    };

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _count;
            }
        }
    }

    public string? Take()
    {
        lock (_gate)
        {
            if (!_first.TryDequeue(out var book) && !TryTake(_probes, out book) && !TryTake(_rest, out book))
            {
                return null;
            }
            _count--;
            if (_waiting.TryGetValue(_seriesOf[book], out var list))
            {
                list.Remove(book);
            }
            return book;
        }
    }

    public string? Peek(int places)
    {
        if (places < 0)
        {
            return null;
        }
        lock (_gate)
        {
            foreach (var book in _first)
            {
                if (places-- == 0)
                {
                    return book;
                }
            }
            foreach (var queue in (ReadOnlySpan<Queue<string>>)[_probes, _rest])
            {
                foreach (var book in queue)
                {
                    if (!_moved.Contains(book) && places-- == 0)
                    {
                        return book;
                    }
                }
            }
            return null;
        }
    }

    /// <summary>
    /// A code was found in <paramref name="bookId"/>: the books of its series still waiting come next, after the books of the series
    /// that had a code before (nothing changes when its series had one already)
    /// </summary>
    public void Found(string bookId)
    {
        lock (_gate)
        {
            if (!_seriesOf.TryGetValue(bookId, out var series) || !_waiting.Remove(series, out var list))
            {
                return;
            }
            foreach (var book in list)
            {
                _first.Enqueue(book);
                _moved.Add(book);
            }
        }
    }

    /// <summary>The next book of a queue that was not moved to the front</summary>
    private bool TryTake(Queue<string> queue, out string book)
    {
        while (queue.TryDequeue(out var next))
        {
            // its place at the front was taken already: the book is gone from both
            if (!_moved.Remove(next))
            {
                book = next;
                return true;
            }
        }
        book = "";
        return false;
    }
}
