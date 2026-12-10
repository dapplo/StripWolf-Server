namespace StripWolf.Server.Reading;

/// <summary>
/// A bounded folder of cache files with least-recently-used eviction (rendered PDF pages, converted CBZ files).
/// <list type="bullet">
/// <item>Names are made by the server from ids and hashes; anything that is not <c>[A-Za-z0-9._-]</c> (or starts with a dot) is
/// refused, so a name can never leave the folder.</item>
/// <item>Writes are atomic: a hidden temp file in the same folder, flushed, then renamed into place. Readers never see half a file.</item>
/// <item>The index (name, size, last use) is in memory. At startup the folder is swept: leftover temp files are deleted, the files
/// are indexed with their modification time as last use, and the cache is trimmed to its limit. A hit refreshes the file's
/// modification time at most every ten minutes, so the order survives a restart approximately.</item>
/// <item>Beyond <c>maxBytes</c> the least recently used files are deleted down to 90 %. A file deleted while a response streams it
/// stays readable for that response (Linux keeps an open file).</item>
/// </list>
/// Thread-safe.
/// </summary>
public sealed class DiskCache
{
    private const string TempPrefix = ".tmp-";
    private static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(10);

    private readonly object _lock = new();
    private readonly Dictionary<string, Item> _items = new(StringComparer.Ordinal);
    private readonly ILogger _logger;
    private long _total;

    private sealed class Item(long size, DateTime lastUse)
    {
        public long Size = size;
        public DateTime LastUse = lastUse;
        public DateTime Touched = lastUse;
    }

    public DiskCache(string folder, long maxBytes, ILogger logger)
    {
        Folder = folder;
        MaxBytes = Math.Max(0, maxBytes);
        _logger = logger;
        Directory.CreateDirectory(folder);
        Sweep();
    }

    public string Folder { get; }

    public long MaxBytes { get; }

    /// <summary>Bytes in the cache</summary>
    public long TotalBytes
    {
        get
        {
            lock (_lock)
            {
                return _total;
            }
        }
    }

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _items.Count;
            }
        }
    }

    /// <summary>True for names the cache accepts</summary>
    public static bool IsValidName(string name) =>
        name.Length is > 0 and <= 160 && name[0] != '.' && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    /// <summary>The path of a cached file (its use recorded), or null when it is not cached</summary>
    public string? TryGet(string name)
    {
        if (!IsValidName(name))
        {
            return null;
        }
        var path = Path.Join(Folder, name);
        bool touch;
        lock (_lock)
        {
            if (!_items.TryGetValue(name, out var item))
            {
                return null;
            }
            var now = DateTime.UtcNow;
            item.LastUse = now;
            touch = now - item.Touched > TouchInterval;
            if (touch)
            {
                item.Touched = now;
            }
        }
        if (!File.Exists(path))
        {
            Forget(name);
            return null;
        }
        if (touch)
        {
            try
            {
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            }
            catch (IOException)
            {
                // only the order after a restart suffers
            }
        }
        return path;
    }

    /// <summary>A new temp file path in the cache folder for <see cref="Commit"/> (deleted by the next sweep if never committed)</summary>
    public string NewTempPath() => Path.Join(Folder, TempPrefix + Guid.NewGuid().ToString("N"));

    /// <summary>Writes a file atomically; false when it is larger than the whole cache (then nothing is stored)</summary>
    public async Task<bool> WriteAsync(string name, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        var temp = NewTempPath();
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16 * 1024, FileOptions.Asynchronous))
            {
                await stream.WriteAsync(content, cancellationToken);
            }
            return Commit(name, temp);
        }
        finally
        {
            DeleteQuietly(temp);
        }
    }

    /// <summary>
    /// Moves a finished temp file (from <see cref="NewTempPath"/>) into the cache under <paramref name="name"/>, replacing an older
    /// file of that name; false (and the temp file deleted) when it is larger than the whole cache
    /// </summary>
    public bool Commit(string name, string tempPath)
    {
        if (!IsValidName(name))
        {
            throw new ArgumentException("Invalid cache file name", nameof(name));
        }
        var size = new FileInfo(tempPath).Length;
        if (size > MaxBytes)
        {
            DeleteQuietly(tempPath);
            return false;
        }
        var path = Path.Join(Folder, name);
        File.Move(tempPath, path, overwrite: true);
        lock (_lock)
        {
            if (_items.Remove(name, out var old))
            {
                _total -= old.Size;
            }
            _items[name] = new Item(size, DateTime.UtcNow);
            _total += size;
        }
        Trim(keep: name);
        return true;
    }

    /// <summary>Deletes the files whose name starts with <paramref name="prefix"/> (e.g. every page of a book)</summary>
    public int RemoveByPrefix(string prefix)
    {
        List<string> names;
        lock (_lock)
        {
            names = _items.Keys.Where(name => name.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        }
        foreach (var name in names)
        {
            Remove(name);
        }
        return names.Count;
    }

    public void Remove(string name)
    {
        if (!IsValidName(name))
        {
            return;
        }
        Forget(name);
        DeleteQuietly(Path.Join(Folder, name));
    }

    /// <summary>Deletes temp leftovers, indexes the files and trims to the limit</summary>
    public void Sweep()
    {
        var files = new List<(string Name, long Size, DateTime Time)>();
        foreach (var file in new DirectoryInfo(Folder).EnumerateFiles())
        {
            if (file.Name.StartsWith(TempPrefix, StringComparison.Ordinal) || !IsValidName(file.Name) || file.LinkTarget is not null)
            {
                DeleteQuietly(file.FullName);
                continue;
            }
            files.Add((file.Name, file.Length, file.LastWriteTimeUtc));
        }
        lock (_lock)
        {
            _items.Clear();
            _total = 0;
            foreach (var (name, size, time) in files)
            {
                _items[name] = new Item(size, time);
                _total += size;
            }
        }
        Trim(keep: null);
    }

    private void Trim(string? keep)
    {
        List<string> evicted = [];
        lock (_lock)
        {
            if (_total <= MaxBytes)
            {
                return;
            }
            var target = MaxBytes / 10 * 9;
            foreach (var (name, item) in _items.OrderBy(pair => pair.Value.LastUse).ToList())
            {
                if (_total <= target)
                {
                    break;
                }
                if (name == keep)
                {
                    continue;
                }
                _items.Remove(name);
                _total -= item.Size;
                evicted.Add(name);
            }
        }
        foreach (var name in evicted)
        {
            DeleteQuietly(Path.Join(Folder, name));
        }
        if (evicted.Count > 0)
        {
            _logger.LogDebug("Cache {Folder}: evicted {Count} files", Path.GetFileName(Folder), evicted.Count);
        }
    }

    private void Forget(string name)
    {
        lock (_lock)
        {
            if (_items.Remove(name, out var item))
            {
                _total -= item.Size;
            }
        }
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // swept later
        }
    }
}
