namespace StripWolf.Server.Application.Scanning;

/// <summary>
/// The files an admin asked to read again as a whole list ("Check all again" of the ignored files): kept here per library, read by one
/// <see cref="CheckFilesAgainTask"/> per library, which takes them in their order and shows how many are left. Files asked for while
/// the task waits or runs join it. A file is waiting, then being read, then done; one a person presses "Check again" on leaves the
/// list and is read at once (<see cref="CheckNow"/>). In memory only; what is left at a stop is saved with the tasks
/// (<see cref="PendingTasks"/>).
/// </summary>
public sealed class FileRechecks(TaskQueue queue)
{
    private sealed class LibraryFiles
    {
        /// <summary>The order to read in; a file that is no longer in <see cref="Waiting"/> is skipped</summary>
        public Queue<string> Order { get; } = new();

        public HashSet<string> Waiting { get; } = new(StringComparer.Ordinal);

        public HashSet<string> Reading { get; } = new(StringComparer.Ordinal);

        public int Done { get; set; }
    }

    private readonly object _lock = new();
    private readonly Dictionary<string, LibraryFiles> _libraries = new(StringComparer.Ordinal);

    /// <summary>
    /// Adds the books of a library and queues its task; a book that waits or is read already is not added twice. False when the task
    /// queue is full (nothing is read then).
    /// </summary>
    public bool Add(string libraryId, IEnumerable<string> bookIds)
    {
        lock (_lock)
        {
            if (!_libraries.TryGetValue(libraryId, out var files))
            {
                _libraries[libraryId] = files = new LibraryFiles();
            }
            foreach (var id in bookIds)
            {
                if (!files.Reading.Contains(id) && files.Waiting.Add(id))
                {
                    files.Order.Enqueue(id);
                }
            }
            RemoveFinished(libraryId, files);
            if (files.Waiting.Count == 0)
            {
                return true;
            }
        }
        // also while the task runs: it may have taken its last file just now; a task that finds nothing left ends at once
        var task = new CheckFilesAgainTask(libraryId);
        if (queue.Enqueue(task) || queue.IsQueued(task.Key) || queue.IsRunning(task.Key))
        {
            return true;
        }
        Clear(libraryId);
        return false;
    }

    /// <summary>
    /// A person asked for this one file: it is read at once on the quick lane (<see cref="AnalyzeSeriesTask.Asked"/>), not when its
    /// turn on the list comes. Nothing is queued while the file is being read already: that reads it as it is now.
    /// </summary>
    public void CheckNow(BookFileInfo book)
    {
        if (queue.IsRunning(AnalyzeSeriesTask.BookKey(book.Id)))
        {
            return;
        }
        lock (_lock)
        {
            if (_libraries.TryGetValue(book.LibraryId, out var files))
            {
                if (files.Reading.Contains(book.Id))
                {
                    return;
                }
                if (files.Waiting.Remove(book.Id))
                {
                    files.Done++;
                    RemoveFinished(book.LibraryId, files);
                }
            }
        }
        queue.Enqueue(new AnalyzeSeriesTask(book.LibraryId, book.SeriesId, book.Id, Asked: true));
    }

    /// <summary>The next book to read, null when none is left; it waits until <see cref="Begin"/></summary>
    public string? Next(string libraryId)
    {
        lock (_lock)
        {
            if (_libraries.TryGetValue(libraryId, out var files))
            {
                while (files.Order.TryDequeue(out var id))
                {
                    if (files.Waiting.Contains(id))
                    {
                        return id;
                    }
                }
            }
            return null;
        }
    }

    /// <summary>The book is read now; false when it left the list since <see cref="Next"/> (a person asked for it alone)</summary>
    public bool Begin(string libraryId, string bookId)
    {
        lock (_lock)
        {
            return _libraries.TryGetValue(libraryId, out var files) && files.Waiting.Remove(bookId) && files.Reading.Add(bookId);
        }
    }

    public void Done(string libraryId, string bookId)
    {
        lock (_lock)
        {
            if (_libraries.TryGetValue(libraryId, out var files) && files.Reading.Remove(bookId))
            {
                files.Done++;
                RemoveFinished(libraryId, files);
            }
        }
    }

    /// <summary>Forgets the files of a library (it is gone or unavailable, or its task failed)</summary>
    public void Clear(string libraryId)
    {
        lock (_lock)
        {
            _libraries.Remove(libraryId);
        }
    }

    /// <summary>The files of the running list: done and all of them (done ones included); (0, 0) when none is left</summary>
    public (int Done, int Total) Count(string libraryId)
    {
        lock (_lock)
        {
            return _libraries.TryGetValue(libraryId, out var files) ? (files.Done, files.Done + files.Waiting.Count + files.Reading.Count) : (0, 0);
        }
    }

    /// <summary>True while the book is read, false while it waits, null when it is not on a list</summary>
    public bool? IsReading(string bookId)
    {
        lock (_lock)
        {
            foreach (var files in _libraries.Values)
            {
                if (files.Reading.Contains(bookId))
                {
                    return true;
                }
                if (files.Waiting.Contains(bookId))
                {
                    return false;
                }
            }
            return null;
        }
    }

    /// <summary>The books not done yet, those being read first (saved at a stop)</summary>
    public IReadOnlyList<(string LibraryId, string BookId)> Left()
    {
        lock (_lock)
        {
            // Waiting, not Order: a book handed out by Next but not begun is in Waiting only
            return [.. _libraries.SelectMany(library => library.Value.Reading.Concat(library.Value.Waiting).Select(id => (library.Key, id)))];
        }
    }

    /// <summary>A finished list is forgotten, so the next one counts from zero. Under the lock.</summary>
    private void RemoveFinished(string libraryId, LibraryFiles files)
    {
        if (files.Waiting.Count + files.Reading.Count == 0)
        {
            _libraries.Remove(libraryId);
        }
    }
}
