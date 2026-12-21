namespace StripWolf.Server.Application.Identification;

/// <summary>
/// Read-ahead for the barcode search and the OCR (<c>StripWolf:IdentificationReadAhead</c>, off by default): while a worker
/// searches a book, the operating system already reads the worker's next book into its file cache, whole and in file order
/// (<see cref="IComicFiles.ReadAheadFile"/>). A search reads a few pages from all over the archive, on a hard disk one seek each;
/// from the cache they cost none. It reads more than the search needs (the whole file), so whether it gains depends on the disks:
/// the identification test measures it (<see cref="IdentificationTestService"/>). Linux only.
/// A search run reads ahead through a <see cref="ReadAheadRun"/> (<see cref="Begin"/>), which makes sure every file it read ahead
/// leaves the cache again: when the book's search is over (also one that opened no file, such as an OCR search that took every page
/// from what earlier searches kept), when the book did not come next after all (a found series moved ahead of it) and when the run ends.
/// </summary>
public sealed class BookReadAhead(IBookRepository books, IComicFiles files, ArchiveCache archives, StripWolfOptions options, ILogger<BookReadAhead> logger)
{
    /// <summary>
    /// The read-ahead of one search run over <paramref name="library"/> with <paramref name="workers"/> books at the same time; the
    /// setting is read at every book. Dispose it when the run ends.
    /// </summary>
    public ReadAheadRun Begin(Library library, int workers) => new(
        id => PathOfAsync(library, id),
        path => files.ReadAheadFile(path),
        // a book a reader has open keeps its cache
        path =>
        {
            if (!archives.Contains(path))
            {
                files.ForgetCachedFile(path);
            }
        },
        () => options.IdentificationReadAhead,
        ReadAheadRun.LimitFor(workers),
        logger);

    /// <summary>
    /// Starts reading the file of a book of <paramref name="library"/> into the cache; returns at once, never throws. The caller
    /// drops the file from the cache again (the identification test, which drops its sample before and after each run).
    /// </summary>
    public void Start(Library library, string bookId) => _ = Task.Run(async () =>
    {
        try
        {
            if (await PathOfAsync(library, bookId) is { } path)
            {
                files.ReadAheadFile(path);
            }
        }
        catch (Exception exception)
        {
            logger.LogDebug("Book {BookId} could not be read ahead: {Reason}", bookId, exception.Message);
        }
    });

    private async Task<string?> PathOfAsync(Library library, string bookId) =>
        await books.GetFileInfoAsync(bookId, LibraryAccess.System, CancellationToken.None) is { } info
            ? LibraryRoots.ResolveBookPath(info.Url, library)
            : null;
}

/// <summary>
/// The books one search run read ahead and has not searched yet (<see cref="BookReadAhead.Begin"/>). <see cref="Next"/> reads a book
/// ahead, <see cref="Done"/> ends its search and drops its file from the cache, <see cref="Dispose"/> drops every file still read
/// ahead. At most <see cref="Limit"/> books are read ahead at a time: the oldest one is dropped when another comes (it was pushed back
/// by a found series; it is read from the disk again when its turn comes). Thread-safe: the workers of a run call it side by side.
/// </summary>
public sealed class ReadAheadRun : IDisposable
{
    private readonly Func<string, Task<string?>> _resolve;
    private readonly Action<string> _readAhead;
    private readonly Action<string> _forget;
    private readonly Func<bool> _enabled;
    private readonly ILogger _logger;
    private readonly object _sync = new();

    /// <summary>The books read ahead in the order they were, each with its file once known</summary>
    private readonly List<Entry> _entries = [];

    private bool _disposed;

    private sealed class Entry(string bookId)
    {
        public readonly string BookId = bookId;
        public string? Path;
    }

    internal ReadAheadRun(Func<string, Task<string?>> resolve, Action<string> readAhead, Action<string> forget, Func<bool> enabled, int limit, ILogger logger)
    {
        _resolve = resolve;
        _readAhead = readAhead;
        _forget = forget;
        _enabled = enabled;
        _logger = logger;
        Limit = Math.Max(1, limit);
    }

    /// <summary>The most books read ahead at the same time</summary>
    public int Limit { get; }

    /// <summary>Twice the workers: each worker's next book, and room for the books a found series pushed back by a few places</summary>
    public static int LimitFor(int workers) => Math.Max(2, 2 * workers);

    /// <summary>Books read ahead and neither searched nor dropped yet</summary>
    public int Count
    {
        get
        {
            lock (_sync)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>
    /// Reads <paramref name="bookId"/> ahead while the setting is on (for <see cref="BookSearchRunner"/>'s <c>ahead</c>); returns at
    /// once, never throws
    /// </summary>
    public void Next(string bookId)
    {
        if (!_enabled())
        {
            return;
        }
        Entry entry;
        string? dropped = null;
        lock (_sync)
        {
            if (_disposed || _entries.Any(existing => existing.BookId == bookId))
            {
                return;
            }
            entry = new Entry(bookId);
            _entries.Add(entry);
            if (_entries.Count > Limit)
            {
                // the oldest was pushed back (or its search never reported): its file leaves the cache
                var oldest = _entries[0];
                _entries.RemoveAt(0);
                dropped = oldest.Path;
            }
        }
        if (dropped is not null)
        {
            Forget(dropped);
        }
        _ = Task.Run(async () =>
        {
            try
            {
                if (await _resolve(bookId) is not { } path)
                {
                    Remove(entry);
                    return;
                }
                _readAhead(path);
                bool kept;
                lock (_sync)
                {
                    kept = _entries.Contains(entry);
                    if (kept)
                    {
                        entry.Path = path;
                    }
                }
                if (!kept)
                {
                    // searched, pushed out or the run ended while the file was found: nobody drops it but this
                    Forget(path);
                }
            }
            catch (Exception exception)
            {
                Remove(entry);
                _logger.LogDebug("Book {BookId} could not be read ahead: {Reason}", bookId, exception.Message);
            }
        });
    }

    /// <summary>The search of <paramref name="bookId"/> is over: when it was read ahead, its file leaves the cache</summary>
    public void Done(string bookId)
    {
        string? path = null;
        lock (_sync)
        {
            var index = _entries.FindIndex(entry => entry.BookId == bookId);
            if (index < 0)
            {
                return;
            }
            path = _entries[index].Path;
            _entries.RemoveAt(index);
        }
        if (path is not null)
        {
            Forget(path);
        }
    }

    /// <summary>The run ended: every file still read ahead leaves the cache</summary>
    public void Dispose()
    {
        List<string> paths;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            paths = [.. _entries.Select(entry => entry.Path).OfType<string>()];
            _entries.Clear();
        }
        foreach (var path in paths)
        {
            Forget(path);
        }
    }

    private void Remove(Entry entry)
    {
        lock (_sync)
        {
            _entries.Remove(entry);
        }
    }

    private void Forget(string path)
    {
        try
        {
            _forget(path);
        }
        catch (Exception exception)
        {
            _logger.LogDebug("{Path} could not be dropped from the file cache: {Reason}", path, exception.Message);
        }
    }
}
