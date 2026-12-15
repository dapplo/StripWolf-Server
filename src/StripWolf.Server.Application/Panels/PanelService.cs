using System.Diagnostics;
using StripWolf.Server.Domain.Panels;

namespace StripWolf.Server.Application.Panels;

/// <summary>
/// The panels of book pages (docs/panels.md). The analysis stores the frames of a comic's ACBF document as the panels of its pages;
/// this service reads them for the books analyzed before panels were kept: only the archive's entry list and its <c>.acbf</c> entry
/// (no page is decompressed), once per book. Runs as a task of the lowest priority (<see cref="ReadPanelsTask"/>) at startup and gives
/// way to any other work and to readers, like the repeated pages. Files are never changed.
/// </summary>
public sealed class PanelService(
    ILibraryRepository libraries,
    IBookRepository books,
    IPanelRepository panels,
    IComicFiles comicFiles,
    ArchiveCache archives,
    TaskQueue queue,
    ServerActivity activity,
    TimeProvider clock,
    ILogger<PanelService> logger)
{
    /// <summary>The longest pause before one book while someone reads</summary>
    private static readonly TimeSpan MaxReaderPause = TimeSpan.FromSeconds(10);

    /// <summary>Books per database round</summary>
    private const int Batch = 200;

    /// <summary>This task as a task, for <see cref="TaskQueue.HasWaitingAhead"/></summary>
    private static readonly ReadPanelsTask Self = new(string.Empty);

    /// <summary>The pages of a book that have panels; null when the book is not accessible</summary>
    public async Task<IReadOnlyList<PagePanels>?> GetBookPanelsAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken)
    {
        if (await books.GetFileInfoAsync(bookId, access, cancellationToken) is null)
        {
            return null;
        }
        return await panels.GetBookPanelsAsync(bookId, cancellationToken);
    }

    /// <summary>
    /// Stores a person's panels for one page (docs/panels.md, the panel editor). Null when the book is not accessible or has no such
    /// page; the caller validated the panels (<see cref="PanelEdits.Clean"/>) and checked the PANEL_EDIT role.
    /// </summary>
    public async Task<PagePanels?> SavePageAsync(string bookId, int number, bool reviewed, IReadOnlyList<Panel> pagePanels, LibraryAccess access,
        CancellationToken cancellationToken)
    {
        if (number < 1 || await books.GetFileInfoAsync(bookId, access, cancellationToken) is null)
        {
            return null;
        }
        return await panels.SaveEditedPanelsAsync(bookId, number, reviewed, pagePanels, cancellationToken);
    }

    public async Task RunAsync(string libraryId, CancellationToken cancellationToken)
    {
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken);
        if (library is not { Unavailable: false })
        {
            return;
        }
        var watch = Stopwatch.StartNew();
        int read = 0, withPanels = 0;
        try
        {
            while (true)
            {
                var pending = await panels.ListBooksWithoutPanelsAsync(libraryId, Batch, cancellationToken);
                if (pending.Count == 0)
                {
                    return;
                }
                foreach (var bookId in pending)
                {
                    if (!await MayGoOnAsync(cancellationToken))
                    {
                        queue.Enqueue(new ReadPanelsTask(libraryId));
                        return;
                    }
                    if (await ReadAcbfPanelsAsync(library, bookId, cancellationToken))
                    {
                        withPanels++;
                    }
                    read++;
                }
            }
        }
        finally
        {
            if (withPanels > 0)
            {
                logger.LogInformation("Panels of library {Library}: read the ACBF panels of {Books} of {Read} books in {Seconds:0.0} s",
                    library.Name, withPanels, read, watch.Elapsed.TotalSeconds);
            }
        }
    }

    /// <summary>
    /// Stores the panels of a book's ACBF document; true when it has any. Also marks a book without ACBF (or one whose file cannot be
    /// read) as read, so it is not looked at again until it is analyzed again.
    /// </summary>
    internal async Task<bool> ReadAcbfPanelsAsync(Library library, string bookId, CancellationToken cancellationToken)
    {
        var found = new Dictionary<int, IReadOnlyList<Panel>>();
        if (await books.GetFileInfoAsync(bookId, LibraryAccess.System, cancellationToken) is { MediaStatus: "READY" } info
            && PageReader.FormatOf(info) is { } format && (BookFormats.IsComicArchive(format) || format == BookFormat.Acbf)
            && LibraryRoots.ResolveBookPath(info.Url, library) is { } path && File.Exists(path)
            && await books.GetPageInfosAsync(bookId, LibraryAccess.System, cancellationToken) is { Count: > 0 } pageList)
        {
            var cached = archives.Contains(path);
            try
            {
                using var lease = await archives.AcquireAsync(path, info.FileSize, info.FileLastModified, format, cancellationToken);
                var pages = pageList.ConvertAll(page => new BookPage(page.Number, page.FileName, page.MediaType, page.Width, page.Height, page.FileSize ?? 0));
                if (comicFiles.ReadPageFrames(lease.Archive, pages) is { } frames)
                {
                    for (var i = 0; i < frames.Count && i < pageList.Count; i++)
                    {
                        var pagePanels = AcbfPanels.FromFrames(frames[i], pageList[i].Width, pageList[i].Height);
                        if (pagePanels.Count > 0)
                        {
                            found[pageList[i].Number] = pagePanels;
                        }
                    }
                }
            }
            catch (Exception exception) when (exception is ArchiveException or InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // a broken or vanished file: the next scan sees it; it just has no panels
                logger.LogDebug("The ACBF panels of book {BookId} could not be read: {Reason}", bookId, exception.Message);
            }
            finally
            {
                if (!cached)
                {
                    archives.ReleaseAfterBackgroundWork(path);
                }
            }
        }
        await panels.SaveAcbfPanelsAsync(bookId, found, cancellationToken);
        return found.Count > 0;
    }

    /// <summary>
    /// False when other work is queued (the run gives way); waits while someone reads, at most <see cref="MaxReaderPause"/>
    /// </summary>
    private async Task<bool> MayGoOnAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var start = clock.GetTimestamp();
        while (activity.IsInteractive && clock.GetElapsedTime(start) < MaxReaderPause)
        {
            if (queue.HasWaitingAhead(Self))
            {
                return false;
            }
            var wait = activity.InteractiveRemaining;
            await Task.Delay(wait < TimeSpan.FromMilliseconds(50) ? TimeSpan.FromMilliseconds(50) : wait > TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait,
                clock, cancellationToken);
        }
        return !queue.HasWaitingAhead(Self);
    }
}
