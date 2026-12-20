
namespace StripWolf.Server.Application.Reading;

/// <summary>Exclusive use of an open archive; dispose to release it</summary>
public sealed class ArchiveLease : IDisposable
{
    private ArchiveCache.Entry? _entry;

    internal ArchiveLease(ArchiveCache.Entry entry, IComicArchive archive)
    {
        _entry = entry;
        Archive = archive;
    }

    public IComicArchive Archive { get; }

    public void Dispose()
    {
        var entry = Interlocked.Exchange(ref _entry, null);
        if (entry is not null)
        {
            Volatile.Write(ref entry.LastUsed, Environment.TickCount64);
            entry.Lock.Release();
        }
    }
}

/// <summary>
/// Keeps the last few book archives open so consecutive page requests do not reopen (and re-read the directory of) the file.
/// Bounded LRU (<c>StripWolf:OpenArchives</c>, default 4), idle archives are closed after <c>ArchiveIdleSeconds</c>. Archives are
/// not thread-safe, so each has an async lock held for the whole read of an entry. The key includes the file size and
/// modification time: a changed file gets a fresh archive and the stale one ages out. Evicted archives are disposed as soon as
/// their current reader releases them.
/// </summary>
public sealed class ArchiveCache : IDisposable
{
    internal sealed class Entry(string key, string path, BookFormat? format)
    {
        public readonly string Key = key;
        public readonly string Path = path;
        public readonly BookFormat? Format = format;
        public readonly SemaphoreSlim Lock = new(1, 1);
        public IComicArchive? Archive;
        public bool Evicted;
        public long LastUsed = Environment.TickCount64;
    }

    private readonly object _sync = new();
    private readonly LinkedList<Entry> _lru = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _entries = new(StringComparer.Ordinal);
    private readonly int _capacity;
    private readonly long _idleMilliseconds;
    private readonly Timer _idleTimer;
    private readonly ILogger<ArchiveCache> _logger;
    private readonly IComicFiles _comicFiles;
    private bool _disposed;
    private int _backgroundBooks;

    public ArchiveCache(IComicFiles comicFiles, StripWolfOptions options, ILogger<ArchiveCache> logger)
    {
        _capacity = Math.Clamp(options.OpenArchives, 1, 64);
        _idleMilliseconds = Math.Max(5, options.ArchiveIdleSeconds) * 1000L;
        _logger = logger;
        _comicFiles = comicFiles;
        var period = TimeSpan.FromMilliseconds(Math.Min(_idleMilliseconds, 30_000));
        _idleTimer = new Timer(_ => CloseIdle(), null, period, period);
    }

    /// <summary>Number of cached archives (for tests)</summary>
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

    /// <summary>Opens (or reuses) the archive of a file and locks it for the caller</summary>
    public async Task<ArchiveLease> AcquireAsync(string path, long size, DateTime lastModified, BookFormat? format, CancellationToken cancellationToken)
    {
        var key = string.Concat(path, "|", size.ToString(System.Globalization.CultureInfo.InvariantCulture), "|", lastModified.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
        while (true)
        {
            Entry entry;
            List<Entry>? evicted = null;
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_entries.TryGetValue(key, out var node))
                {
                    _lru.Remove(node);
                    _lru.AddFirst(node);
                    entry = node.Value;
                }
                else
                {
                    entry = new Entry(key, path, format);
                    _entries[key] = _lru.AddFirst(entry);
                    while (_entries.Count > _capacity + _backgroundBooks)
                    {
                        var last = _lru.Last!.Value;
                        RemoveLocked(last);
                        (evicted ??= []).Add(last);
                    }
                }
            }
            if (evicted is not null)
            {
                foreach (var old in evicted)
                {
                    _ = DisposeWhenFreeAsync(old, forget: true);
                }
            }

            await entry.Lock.WaitAsync(cancellationToken);
            if (entry.Evicted)
            {
                entry.Lock.Release();
                continue;
            }
            try
            {
                entry.Archive ??= _comicFiles.Open(entry.Path, null, entry.Format);
            }
            catch
            {
                lock (_sync)
                {
                    RemoveLocked(entry);
                }
                entry.Lock.Release();
                throw;
            }
            return new ArchiveLease(entry, entry.Archive);
        }
    }

    /// <summary>Whether an archive of the file is cached (any version)</summary>
    public bool Contains(string path)
    {
        lock (_sync)
        {
            return _lru.Any(entry => entry.Path == path);
        }
    }

    /// <summary>Closes every cached archive of a file (e.g. after it changed)</summary>
    public void Invalidate(string path)
    {
        List<Entry> removed;
        lock (_sync)
        {
            removed = _lru.Where(entry => entry.Path == path).ToList();
            foreach (var entry in removed)
            {
                RemoveLocked(entry);
            }
        }
        foreach (var entry in removed)
        {
            _ = DisposeWhenFreeAsync(entry);
        }
    }

    /// <summary>
    /// Background work (barcodes, OCR) that opened a book only for itself is done with it: closes its archive and lets the
    /// operating system drop the file from its cache (<see cref="IComicFiles.ForgetCachedFile"/>). Not for a book a reader has open.
    /// </summary>
    public void ReleaseAfterBackgroundWork(string path)
    {
        Invalidate(path);
        _comicFiles.ForgetCachedFile(path);
    }

    /// <summary>
    /// Background work (barcodes, OCR) starts on a book: the cache holds one archive more until the result is disposed, so the books
    /// searched at the same time neither push out the archives readers have open nor each other's. The work still closes its archive
    /// itself (<see cref="ReleaseAfterBackgroundWork"/>).
    /// </summary>
    public IDisposable ReserveForBackgroundWork()
    {
        lock (_sync)
        {
            _backgroundBooks++;
        }
        return new Reservation(this);
    }

    private sealed class Reservation(ArchiveCache cache) : IDisposable
    {
        private ArchiveCache? _cache = cache;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _cache, null) is { } cache)
            {
                lock (cache._sync)
                {
                    cache._backgroundBooks--;
                }
            }
        }
    }

    private void RemoveLocked(Entry entry)
    {
        if (_entries.Remove(entry.Key, out var node))
        {
            _lru.Remove(node);
        }
    }

    /// <summary>Closes every cached archive that no one is reading now (the server is idle); returns how many were closed</summary>
    public int CloseUnused() => CloseIdle(0);

    private int CloseIdle() => CloseIdle(_idleMilliseconds);

    private int CloseIdle(long idleMilliseconds)
    {
        var now = Environment.TickCount64;
        List<Entry> idle;
        lock (_sync)
        {
            if (_disposed)
            {
                return 0;
            }
            idle = _lru.Where(entry => now - Volatile.Read(ref entry.LastUsed) >= idleMilliseconds && entry.Lock.CurrentCount == 1).ToList();
            foreach (var entry in idle)
            {
                RemoveLocked(entry);
            }
        }
        foreach (var entry in idle)
        {
            _ = DisposeWhenFreeAsync(entry, forget: true);
        }
        return idle.Count;
    }

    /// <summary>
    /// Closes an archive once its reader is done. With <paramref name="forget"/> (pushed out by other books, or no one read it for a
    /// while) the operating system may also drop the file from its cache: no one reads it any more, and Docker and Synology count the
    /// cache of every book once read as the container's memory.
    /// </summary>
    private async Task DisposeWhenFreeAsync(Entry entry, bool forget = false)
    {
        await entry.Lock.WaitAsync();
        try
        {
            entry.Evicted = true;
            entry.Archive?.Dispose();
            entry.Archive = null;
            if (forget)
            {
                _comicFiles.ForgetCachedFile(entry.Path);
            }
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "Closing an archive failed");
        }
        finally
        {
            entry.Lock.Release();
        }
    }

    public void Dispose()
    {
        List<Entry> all;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            all = [.. _lru];
            _lru.Clear();
            _entries.Clear();
        }
        _idleTimer.Dispose();
        foreach (var entry in all)
        {
            // At shutdown, wait briefly for a running read; dispose anyway afterwards
            var free = entry.Lock.Wait(TimeSpan.FromSeconds(2));
            entry.Evicted = true;
            entry.Archive?.Dispose();
            entry.Archive = null;
            if (free)
            {
                entry.Lock.Release();
            }
        }
    }
}
