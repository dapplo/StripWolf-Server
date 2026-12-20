namespace StripWolf.Server.Application.Identification;

/// <summary>
/// Read-ahead for the barcode search and the OCR (<c>StripWolf:IdentificationReadAhead</c>, off by default): while a worker
/// searches a book, the operating system already reads the worker's next book into its file cache, whole and in file order
/// (<see cref="IComicFiles.ReadAheadFile"/>). A search reads a few pages from all over the archive, on a hard disk one seek each;
/// from the cache they cost none. It reads more than the search needs (the whole file), so whether it gains depends on the disks:
/// the identification test measures it (<see cref="IdentificationTestService"/>). Linux only; the file leaves the cache again when
/// its search is done, like every book of background work.
/// </summary>
public sealed class BookReadAhead(IBookRepository books, IComicFiles files, StripWolfOptions options, ILogger<BookReadAhead> logger)
{
    /// <summary>What a search calls with the next book of a worker: starts the read-ahead while the setting is on (read at every book)</summary>
    public Action<string> WhenOn(Library library) => bookId =>
    {
        if (options.IdentificationReadAhead)
        {
            Start(library, bookId);
        }
    };

    /// <summary>Starts reading the file of a book of <paramref name="library"/> into the cache; returns at once, never throws</summary>
    public void Start(Library library, string bookId) => _ = Task.Run(async () =>
    {
        try
        {
            if (await books.GetFileInfoAsync(bookId, LibraryAccess.System, CancellationToken.None) is { } info
                && LibraryRoots.ResolveBookPath(info.Url, library) is { } path)
            {
                files.ReadAheadFile(path);
            }
        }
        catch (Exception exception)
        {
            logger.LogDebug("Book {BookId} could not be read ahead: {Reason}", bookId, exception.Message);
        }
    });
}
