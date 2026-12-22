namespace StripWolf.Server.Application.Helpers;

/// <summary>
/// The files of lent books a helper reads page by page through the server: an archive stays open from the first page asked for until
/// the book comes back, because finding a page anew means a jump on the disk for every page of a CBR. At most <see cref="Most"/> stay
/// open: a result is sent some seconds after its search ended, so the ones not read for the longest time are the finished ones.
/// Thread-safe.
/// </summary>
internal sealed class HelperFiles(ArchiveCache archives)
{
    /// <summary>The most files kept open. A computer searches fewer books at the same time than that (<see cref="IdentificationWorkers.Max"/>)</summary>
    public const int Most = 32;

    private readonly object _sync = new();

    /// <summary>The one read last is the first</summary>
    private readonly LinkedList<OpenFile> _files = new();

    private sealed record OpenFile(string BookId, string Path, IDisposable Place);

    /// <summary>A page of the book is about to be read: its archive stays open from now on</summary>
    public void Use(string bookId, string path)
    {
        OpenFile? pushedOut = null;
        lock (_sync)
        {
            if (Find(bookId) is { } known)
            {
                _files.Remove(known);
                _files.AddFirst(known);
                return;
            }
            if (archives.Contains(path))
            {
                // someone reads the book: it is not closed under them
                return;
            }
            _files.AddFirst(new OpenFile(bookId, path, archives.ReserveForBackgroundWork()));
            if (_files.Count > Most)
            {
                pushedOut = _files.Last!.Value;
                _files.RemoveLast();
            }
        }
        Close(pushedOut);
    }

    /// <summary>The book is not lent any more</summary>
    public void Done(string bookId)
    {
        OpenFile? file = null;
        lock (_sync)
        {
            if (Find(bookId) is { } known)
            {
                file = known.Value;
                _files.Remove(known);
            }
        }
        Close(file);
    }

    private LinkedListNode<OpenFile>? Find(string bookId)
    {
        var node = _files.First;
        while (node is not null && node.Value.BookId != bookId)
        {
            node = node.Next;
        }
        return node;
    }

    private void Close(OpenFile? file)
    {
        if (file is not null)
        {
            archives.ReleaseAfterBackgroundWork(file.Path);
            file.Place.Dispose();
        }
    }
}
