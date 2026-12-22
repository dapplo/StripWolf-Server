using System.Collections.Concurrent;

namespace StripWolf.Server.Application.Identification;

/// <summary>The two searches for a book's codes</summary>
public enum SearchKind
{
    /// <summary>The barcode search (<see cref="Barcodes.BarcodeService"/>)</summary>
    Barcode,

    /// <summary>The text search (<see cref="OcrService"/>)</summary>
    Text,
}

/// <summary>
/// The books waiting for a search, one <see cref="SharedSearch"/> per library and kind: the server's own run and the helpers
/// (docs/helpers.md) take from the same one, so they share the work and no book is searched twice
/// </summary>
public sealed class SharedSearches(TimeProvider clock)
{
    private readonly ConcurrentDictionary<(SearchKind, string), SharedSearch> _searches = new();

    public SharedSearch Of(SearchKind kind, string libraryId) => _searches.GetOrAdd((kind, libraryId), static (_, time) => new SharedSearch(time), clock);

    /// <summary>Forgets the searches of a deleted library</summary>
    public void Remove(string libraryId)
    {
        _searches.TryRemove((SearchKind.Barcode, libraryId), out _);
        _searches.TryRemove((SearchKind.Text, libraryId), out _);
    }
}

/// <summary>
/// The waiting books of one search of one library. Whoever takes a book (<see cref="Take"/>, <see cref="TakeForHelper"/>) owns it until
/// <see cref="Done"/> or <see cref="Return"/>; nobody else gets it meanwhile, also not from a list read again from the database.
/// Thread-safe.
/// </summary>
public sealed class SharedSearch(TimeProvider clock) : IBookQueue
{
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _filling = new(1, 1);
    private readonly HashSet<string> _taken = new(StringComparer.Ordinal);
    private readonly Queue<string> _returned = new();
    private readonly Queue<string> _serverOnly = new();

    /// <summary>Books no helper can read, also when a new list names them again</summary>
    private readonly HashSet<string> _notForHelpers = new(StringComparer.Ordinal);
    private IBookQueue _books = new BookList([]);

    /// <summary>Books done since the current list was read from the database (it still names them)</summary>
    private HashSet<string> _done = new(StringComparer.Ordinal);

    /// <summary>Books done while the next list is read; null when none is</summary>
    private HashSet<string>? _doneMeanwhile;
    private long? _filled;

    /// <summary>
    /// Reads the waiting books again (<paramref name="read"/>: from the database). With <paramref name="olderThan"/> only when the
    /// list was read longer ago than that. False when it was not read.
    /// </summary>
    public async Task<bool> FillAsync(Func<Task<IBookQueue>> read, CancellationToken cancellationToken, TimeSpan? olderThan = null)
    {
        await _filling.WaitAsync(cancellationToken);
        try
        {
            lock (_gate)
            {
                if (olderThan is { } age && _filled is { } filled && clock.GetElapsedTime(filled) < age)
                {
                    return false;
                }
                _doneMeanwhile = new HashSet<string>(StringComparer.Ordinal);
            }
            try
            {
                var books = await read();
                lock (_gate)
                {
                    _books = books;
                    _done = _doneMeanwhile;
                    _filled = clock.GetTimestamp();
                    WasEmpty = books.Count == 0;
                    // the new list names them again
                    _returned.Clear();
                    _serverOnly.Clear();
                }
            }
            finally
            {
                lock (_gate)
                {
                    _doneMeanwhile = null;
                }
            }
            return true;
        }
        finally
        {
            _filling.Release();
        }
    }

    /// <summary>The list read last had no books: another one soon has none either, unless a scan or a setting changed something</summary>
    public bool WasEmpty { get; private set; }

    /// <summary>The books not taken yet (at most: some of the list may be taken or done already)</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _books.Count + _returned.Count + _serverOnly.Count;
            }
        }
    }

    /// <summary>The next book for the server's own search, null when all are taken</summary>
    public string? Take()
    {
        lock (_gate)
        {
            return TakeFrom(_serverOnly) ?? TakeNext(forHelper: false);
        }
    }

    /// <summary>The next book for a helper; the ones only the server can read (<see cref="LeaveToServer"/>) are left out</summary>
    public string? TakeForHelper()
    {
        lock (_gate)
        {
            return TakeNext(forHelper: true);
        }
    }

    public string? Peek(int places)
    {
        lock (_gate)
        {
            return _books.Peek(places);
        }
    }

    /// <summary>Takes this very book; false when someone else has it</summary>
    public bool TryTake(string bookId)
    {
        lock (_gate)
        {
            return _taken.Add(bookId);
        }
    }

    /// <summary>The search of a taken book ended, whatever its result: it does not come again from the current list</summary>
    public void Done(string bookId)
    {
        lock (_gate)
        {
            _taken.Remove(bookId);
            _notForHelpers.Remove(bookId);
            _done.Add(bookId);
            _doneMeanwhile?.Add(bookId);
        }
    }

    /// <summary>A taken book was not searched: it comes next</summary>
    public void Return(string bookId)
    {
        lock (_gate)
        {
            if (_taken.Remove(bookId))
            {
                _returned.Enqueue(bookId);
            }
        }
    }

    /// <summary>A taken book that no helper can read: only the server's own search gets it again</summary>
    public void LeaveToServer(string bookId)
    {
        lock (_gate)
        {
            if (_taken.Remove(bookId))
            {
                _notForHelpers.Add(bookId);
                _serverOnly.Enqueue(bookId);
            }
        }
    }

    /// <summary>A code was found in the book: with an <see cref="EvidenceOrder"/> the books of its series come next</summary>
    public void Found(string bookId)
    {
        lock (_gate)
        {
            (_books as EvidenceOrder)?.Found(bookId);
        }
    }

    private string? TakeNext(bool forHelper)
    {
        if (TakeFrom(_returned) is { } returned)
        {
            return returned;
        }
        while (_books.Take() is { } book)
        {
            if (_done.Contains(book) || _taken.Contains(book))
            {
                continue;
            }
            if (forHelper && _notForHelpers.Contains(book))
            {
                _serverOnly.Enqueue(book);
                continue;
            }
            _taken.Add(book);
            return book;
        }
        return null;
    }

    private string? TakeFrom(Queue<string> queue)
    {
        while (queue.TryDequeue(out var book))
        {
            if (!_done.Contains(book) && _taken.Add(book))
            {
                return book;
            }
        }
        return null;
    }
}
