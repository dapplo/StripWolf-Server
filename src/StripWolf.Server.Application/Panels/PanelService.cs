using StripWolf.Formats.Panels;
using System.Diagnostics;
using StripWolf.Server.Domain.Panels;

namespace StripWolf.Server.Application.Panels;

/// <summary>
/// The panels of book pages (docs/panels.md). The analysis stores the frames of a comic's ACBF document as the panels of its pages;
/// this service reads them for the books analyzed before panels were kept: only the archive's entry list and its <c>.acbf</c> entry
/// (no page is decompressed), once per book. Runs as a task of the lowest priority (<see cref="ReadPanelsTask"/>) at startup and gives
/// way to any other work and to readers, like the repeated pages. A book file is changed only when a person asks for it
/// (<see cref="WriteFileAsync"/>, "Save panels into the file").
/// </summary>
public sealed class PanelService(
    ILibraryRepository libraries,
    IBookRepository books,
    PageReader pageReader,
    WriteTargets targets,
    BookFileWriter writer,
    IPanelRepository panels,
    IComicFiles comicFiles,
    ArchiveCache archives,
    ConversionService conversions,
    BookProcessor processor,
    TaskQueue queue,
    ScanProgressTracker progressTracker,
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
        var names = await pageReader.EntryNamesAsync(bookId, cancellationToken);
        return await panels.SaveEditedPanelsAsync(bookId, number, reviewed, pagePanels, names.GetValueOrDefault(number, ""), cancellationToken);
    }

    /// <summary>
    /// Whether the panels of a book can be saved into its file (docs/panels.md): a CBZ where the server may change files (the write
    /// folder, or a writable library), or for another format the CBZ its library stores in the write folder (made first when there is
    /// none yet). Null when the book is not accessible.
    /// </summary>
    public async Task<PanelFileState?> GetFileStateAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken)
    {
        if (await books.GetFileInfoAsync(bookId, access, cancellationToken) is not { } info)
        {
            return null;
        }
        return (await CheckFileAsync(info, cancellationToken)).State;
    }

    private async Task<(PanelFileState State, WriteTarget Target)> CheckFileAsync(BookFileInfo info, CancellationToken cancellationToken)
    {
        var target = await targets.ResolveAsync(info, cancellationToken);
        var state = target.State switch
        {
            WriteTargetState.Writable => PanelFileState.Writable,
            WriteTargetState.Converted => PanelFileState.Converted,
            WriteTargetState.Convert => PanelFileState.Convert,
            WriteTargetState.Converting => PanelFileState.Converting,
            WriteTargetState.ReadOnly => PanelFileState.ReadOnly,
            WriteTargetState.Format => PanelFileState.Format,
            _ => PanelFileState.Missing,
        };
        return (state, target);
    }

    /// <summary>
    /// Saves the panels of a book's checked pages into its CBZ (docs/panels.md, "Save panels into the file"): into the ACBF document it
    /// has (only the frames change) or a new <c>book.acbf</c>; pages that are not checked keep what the file has. The file is replaced
    /// as a whole (<see cref="BookFileWriter"/>); the book stays the same book, with its hash. A book of another format gets them in the
    /// CBZ its library stores in the write folder; without one yet, its conversion is started and writes them
    /// (<see cref="PanelFileState.Convert"/>). Null when the book is not accessible.
    /// </summary>
    public async Task<PanelFileWrite?> WriteFileAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken)
    {
        if (await books.GetFileInfoAsync(bookId, access, cancellationToken) is not { } info)
        {
            return null;
        }
        var (state, target) = await CheckFileAsync(info, cancellationToken);
        if (state is not (PanelFileState.Writable or PanelFileState.Converted or PanelFileState.Convert))
        {
            return new PanelFileWrite(state, null, false, 0);
        }
        var stored = await panels.GetBookPanelsAsync(bookId, cancellationToken);
        var edits = await panels.GetPageEditsAsync(bookId, cancellationToken);
        var pageList = await books.GetPageInfosAsync(bookId, LibraryAccess.System, cancellationToken) ?? [];
        if (pageList.Count == 0 || (!stored.Any(page => page.Reviewed) && edits.Count == 0))
        {
            return new PanelFileWrite(PanelFileState.NothingReviewed, null, false, 0);
        }
        if (state == PanelFileState.Convert)
        {
            // the conversion writes the checked panels into the CBZ it stores (CbzWriter.AddPanelsAsync)
            await conversions.ConvertNowAsync(bookId, cancellationToken);
            return new PanelFileWrite(PanelFileState.Converting, null, false, 0);
        }
        var names = state == PanelFileState.Writable ? await pageReader.EntryNamesAsync(bookId, cancellationToken) : null;
        if (names is not null && names.Count < pageList.Count)
        {
            throw new ServiceException(ServiceError.UnprocessableEntity, "The book's file cannot be read or has changed: scan its library first");
        }
        var pages = names is not null
            ? PanelFilePages.Of(pageList, stored, edits, page => names[page.Number])
            : info.Smaller
            ? PanelFilePages.Of(ConvertedPages.Read(comicFiles, target.Path!, pageList, cancellationToken), stored, edits, page => page.FileName)
            : PanelFilePages.Of(pageList, stored, edits, page => ConvertedPages.ConvertedEntryName(info, page.Number, page.MediaType));

        PanelFileResult result;
        try
        {
            // the book stays the same book: its own CBZ keeps its hash and takes the new size and time (the page images are the
            // same, so the panels stay with their pages); a stored CBZ keeps its stamp
            result = await writer.RewriteAsync(info, target, output => comicFiles.WritePanels(target.Path!, pages, output, cancellationToken),
                detailsWritten: false, cancellationToken);
        }
        catch (NothingToWriteException)
        {
            // only page types, and the CBZ has no ComicInfo.xml to take them
            return new PanelFileWrite(PanelFileState.NothingReviewed, null, false, 0);
        }
        catch (ArchiveException exception)
        {
            logger.LogWarning("Panels of book {BookId} not saved into its file: {Reason}", bookId, exception.Message);
            throw new ServiceException(ServiceError.UnprocessableEntity, "The book's file cannot be read: " + exception.Message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // LibraryWriteException is an IOException too; the file stays as it was
            logger.LogWarning("Panels of book {BookId} not saved into its file: {Reason}", bookId, exception.Message);
            throw new ServiceException(ServiceError.Conflict, "The book's file cannot be written: " + exception.Message);
        }
        logger.LogInformation("Panels of book {BookId}: {Pages} pages saved into {Document} of {Path}", bookId, result.Pages, result.DocumentName, target.Path);
        return new PanelFileWrite(state, result.DocumentName, result.Created, result.Pages, result.PageTypes);
    }

    /// <summary>
    /// Sets a page's type and double-page flag (the panel editor, docs/panels.md): they win over ComicInfo's, also after a new analysis;
    /// a new front cover makes the book's cover again. False when the book is not accessible or has no such page.
    /// </summary>
    /// <param name="pageType">One ComicInfo page type (<see cref="StripWolf.Formats.Metadata.ComicPageTypes"/>, any case) or null; the
    /// caller refuses others</param>
    public async Task<bool> SavePageTypeAsync(string bookId, int number, string? pageType, bool doublePage, LibraryAccess access, CancellationToken cancellationToken)
    {
        if (number < 1 || await books.GetFileInfoAsync(bookId, access, cancellationToken) is not { } info)
        {
            return false;
        }
        var names = await pageReader.EntryNamesAsync(bookId, cancellationToken);
        var result = await panels.SavePageTypeAsync(bookId, number, StripWolf.Formats.Metadata.ComicPageTypes.Canonical(pageType), doublePage,
            names.GetValueOrDefault(number, ""), cancellationToken);
        if (result.Found && result.CoverPage != result.PreviousCoverPage
            && await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken) is { } library)
        {
            await processor.RegenerateCoverAsync(info, library, result.CoverPage, cancellationToken);
        }
        return result.Found;
    }

    /// <summary>Whether a run would find books whose ACBF panels were not read yet (<see cref="Scanning.UnfinishedWork"/>)</summary>
    public async Task<bool> HasWorkAsync(Library library, CancellationToken cancellationToken) =>
        library is { Unavailable: false } && await panels.CountBooksWithoutPanelsAsync(library.Id, cancellationToken) > 0;

    public async Task RunAsync(string libraryId, CancellationToken cancellationToken)
    {
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken);
        if (library is not { Unavailable: false })
        {
            return;
        }
        var total = await panels.CountBooksWithoutPanelsAsync(libraryId, cancellationToken);
        if (total == 0)
        {
            return;
        }
        // shown on the library's progress (the last task's, else one of its own) while it runs: it can take hours on a large library
        var progress = progressTracker.Find(libraryId);
        var own = progress is null;
        progress ??= progressTracker.Start(libraryId, ScanKinds.Maintenance, 1, ScanPhases.Analyzing);
        progress.MaintenanceStarted(MaintenanceTasks.Panels, total);
        logger.LogInformation("Reading the ACBF panels of {Count} books of library {Library}", total, library.Name);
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
                        queue.GiveWay(new ReadPanelsTask(libraryId));
                        return;
                    }
                    if (await ReadAndStoreAcbfPanelsAsync(library, bookId, cancellationToken))
                    {
                        withPanels++;
                    }
                    read++;
                    progress.MaintenanceBookDone();
                }
            }
        }
        finally
        {
            progress.MaintenanceEnded();
            if (own)
            {
                progress.End(cancellationToken.IsCancellationRequested ? ScanPhases.Cancelled : ScanPhases.Done);
            }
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
    internal async Task<bool> ReadAndStoreAcbfPanelsAsync(Library library, string bookId, CancellationToken cancellationToken)
    {
        var found = new Dictionary<int, IReadOnlyList<Panel>>();
        if (await books.GetFileInfoAsync(bookId, LibraryAccess.System, cancellationToken) is { MediaStatus: "READY" } info
            && PageFiles.FormatOf(info) is { } format && (BookFormats.IsComicArchive(format) || format == BookFormat.Acbf)
            && LibraryRoots.ResolveBookPath(info.Url, library) is { } path && File.Exists(path)
            && await books.GetPageInfosAsync(bookId, LibraryAccess.System, cancellationToken) is { Count: > 0 } pageList)
        {
            var cached = archives.Contains(path);
            try
            {
                using var lease = await archives.AcquireAsync(path, info.FileSize, info.FileLastModified, format, cancellationToken);
                var pages = PageEntryFinder.Name(lease.Archive, pageList, info.PageCount).ConvertAll(page => new BookPage(page.Number, page.FileName, page.MediaType, page.Width, page.Height, page.FileSize ?? 0));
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

/// <summary>Whether a book's panels can be saved into its file (<see cref="PanelService.GetFileStateAsync"/>)</summary>
public enum PanelFileState
{
    /// <summary>A CBZ where the server may change files</summary>
    Writable,

    /// <summary>Not a CBZ (or not analyzed): only a CBZ gets panels written into it</summary>
    Format,

    /// <summary>The library is read-only (and the file is not in its write folder)</summary>
    ReadOnly,

    /// <summary>The file (or its library) is not there</summary>
    Missing,

    /// <summary>Not a CBZ, but its library stores a CBZ of it in the write folder: the panels go there (the original stays as it is)</summary>
    Converted,

    /// <summary>Like <see cref="Converted"/>, but that CBZ is not made yet: saving converts the book first and writes the panels then</summary>
    Convert,

    /// <summary>The book is being converted to its stored CBZ (the panels go into it when it is done)</summary>
    Converting,

    /// <summary>No page is marked as checked, so there is nothing to write</summary>
    NothingReviewed,
}

/// <summary>
/// What <see cref="PanelService.WriteFileAsync"/> did: <see cref="PanelFileState.Writable"/> or <see cref="PanelFileState.Converted"/>
/// when it wrote the file, <see cref="PanelFileState.Converting"/> when the conversion that writes them was started
/// </summary>
public sealed record PanelFileWrite(PanelFileState State, string? DocumentName, bool Created, int Pages, int PageTypes = 0);
