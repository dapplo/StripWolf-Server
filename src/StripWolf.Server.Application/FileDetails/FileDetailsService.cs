using System.Diagnostics;

namespace StripWolf.Server.Application.FileDetails;

/// <summary>Whether a book's details can go into its file (<see cref="FileDetailsService.GetStateAsync"/>)</summary>
public enum FileDetailsState
{
    /// <summary>Its own CBZ takes them</summary>
    Writable,

    /// <summary>The CBZ its library keeps of it (another format) in the write folder takes them</summary>
    Converted,

    /// <summary>The same, but that CBZ is not made yet: writing starts its conversion, which takes the details</summary>
    Convert,

    /// <summary>That CBZ is being made</summary>
    Converting,

    /// <summary>The library is read-only and has no write folder that holds the file</summary>
    ReadOnly,

    /// <summary>Not a CBZ and no CBZ of it kept (a PDF, EPUB or RAR of a library that does not convert to CBZ)</summary>
    Format,

    /// <summary>The file is not there</summary>
    Missing,

    /// <summary>The CBZ cannot be changed safely (an odd ZIP, or a ComicInfo.xml that cannot be read): it is left as it is</summary>
    Unsupported,
}

/// <summary>A book's details against its file</summary>
/// <param name="State">Whether they can go into the file</param>
/// <param name="Changes">The ComicInfo.xml elements the file lacks or has otherwise (empty: up to date, or not known)</param>
/// <param name="WrittenDate">When the server last wrote into the book's own file; null when never</param>
public sealed record FileDetailsStatus(FileDetailsState State, IReadOnlyList<string> Changes, DateTime? WrittenDate);

/// <summary>
/// Writes the book's and its series' details into the book's file (docs/comicinfo.md, "Writing details into the files"), so a library
/// keeps them when it moves to another server or app: the ComicInfo.xml of its own CBZ where the server may change files (the write
/// folder, or a writable library), else of the CBZ its library keeps of another format. Which elements go in is the rule of the
/// downloads (<see cref="DownloadComicInfo"/>): what the file lacks, and what a person locked; the file's own values stay. Only the
/// ComicInfo.xml entry changes (<see cref="ICbzComicInfoPatch"/>: every other entry is copied byte for byte), and the book stays the
/// same book (<see cref="BookFileWriter"/>). On request for a book (at once) or a series (a task), and, with the library option
/// <see cref="Library.WriteDetailsToFiles"/>, by itself for every book whose details changed (<see cref="WriteDetailsTask"/>).
/// </summary>
public sealed class FileDetailsService(
    IBookRepository books,
    ISeriesRepository series,
    ILibraryRepository libraries,
    IScanRepository scans,
    IFileWriteRepository writes,
    WriteTargets targets,
    BookFileWriter writer,
    CbzDownloads details,
    ConversionService conversions,
    TaskQueue queue,
    BackgroundPause pause,
    ScanProgressTracker progressTracker,
    ServerActivity activity,
    TimeProvider clock,
    ILogger<FileDetailsService> logger)
{
    /// <summary>Books per database round of a run</summary>
    private const int Batch = 200;

    /// <summary>The longest pause before one book while someone reads</summary>
    private static readonly TimeSpan MaxReaderPause = TimeSpan.FromSeconds(10);

    /// <summary>Whether the book's details can go into its file and which are missing there; null when the book is not accessible</summary>
    public async Task<FileDetailsStatus?> GetStateAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken)
    {
        if (await books.GetFileInfoAsync(bookId, access, cancellationToken) is not { } info)
        {
            return null;
        }
        var target = await targets.ResolveAsync(info, cancellationToken);
        var written = await writes.WrittenDateAsync(bookId, cancellationToken);
        if (target.State is not (WriteTargetState.Writable or WriteTargetState.Converted or WriteTargetState.ReadOnly))
        {
            return new FileDetailsStatus(ToState(target.State), [], written);
        }
        var prepared = await details.PrepareAsync(info, target.Path!, cancellationToken);
        return new FileDetailsStatus(StateOf(target.State, prepared.State), Names(prepared), written);
    }

    /// <summary>
    /// Writes the book's details into its file (see the class). Null when the book is not accessible. The state says what happened:
    /// <see cref="FileDetailsState.Writable"/> or <see cref="FileDetailsState.Converted"/> with the elements written (none: the file
    /// had them already), <see cref="FileDetailsState.Converting"/> when a conversion was started that takes them, else why nothing
    /// was written. Throws <see cref="ServiceException"/> (409) when the file cannot be written.
    /// </summary>
    public async Task<FileDetailsStatus?> WriteBookAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken)
    {
        if (await books.GetFileInfoAsync(bookId, access, cancellationToken) is not { } info)
        {
            return null;
        }
        var outcome = await WriteAsync(info, startConversion: true, cancellationToken);
        if (outcome.Error is { } error)
        {
            throw new ServiceException(ServiceError.Conflict, "The book's file cannot be written: " + error);
        }
        return outcome.Status with { WrittenDate = await writes.WrittenDateAsync(bookId, cancellationToken) };
    }

    /// <summary>Queues the writing of the details of every book of a series; null when the series is not accessible, else its library</summary>
    public async Task<string?> QueueSeriesAsync(string seriesId, string userId, LibraryAccess access, CancellationToken cancellationToken)
    {
        if (await series.GetAsync(seriesId, userId, access, cancellationToken) is not { } found)
        {
            return null;
        }
        queue.Enqueue(new WriteDetailsTask(found.LibraryId, seriesId));
        return found.LibraryId;
    }

    /// <summary>
    /// Whether a run of the library option (<see cref="WriteDetailsTask"/> without a series) would find books whose details changed
    /// since their file was last compared with them (<see cref="Scanning.UnfinishedWork"/>)
    /// </summary>
    public async Task<bool> HasWorkAsync(Library library, CancellationToken cancellationToken) =>
        library is { Unavailable: false, WriteDetailsToFiles: true } && LibraryRoots.WriteFolder(library) is not null
        && await writes.CountDetailsDueAsync(library.Id, cancellationToken) > 0;

    /// <summary>
    /// A run (<see cref="WriteDetailsTask"/>): every book of a series, or (the library option) every book of the library whose details
    /// changed since its file was last compared with them. Pauses with the background work, gives way to readers.
    /// </summary>
    public async Task RunAsync(WriteDetailsTask task, CancellationToken cancellationToken)
    {
        if (await libraries.GetAsync(task.LibraryId, LibraryAccess.All, cancellationToken) is not { Unavailable: false } library
            || (task.SeriesId is null && (!library.WriteDetailsToFiles || LibraryRoots.WriteFolder(library) is null)))
        {
            return;
        }
        var bookIds = task.SeriesId is { } seriesId
            ? (await scans.ListBookFilesAsync(library.Id, cancellationToken)).Where(book => !book.Deleted && book.SeriesId == seriesId).Select(book => book.Id).ToList()
            : null;
        var total = bookIds?.Count ?? await writes.CountDetailsDueAsync(library.Id, cancellationToken);
        if (total == 0)
        {
            return;
        }
        var progress = progressTracker.Find(library.Id);
        var own = progress is null;
        progress ??= progressTracker.Start(library.Id, ScanKinds.Maintenance, 1, ScanPhases.Analyzing);
        progress.MaintenanceStarted(MaintenanceTasks.FileDetails, total);
        logger.LogInformation("Writing the details of {Count} books of library {Library} into their files", total, library.Name);
        var watch = Stopwatch.StartNew();
        int compared = 0, written = 0;
        try
        {
            var after = "";
            while (true)
            {
                var batch = bookIds is not null
                    ? bookIds.Skip(compared).Take(Batch).ToList()
                    : await writes.ListDetailsDueAsync(library.Id, null, after, Batch, cancellationToken);
                if (batch.Count == 0)
                {
                    return;
                }
                foreach (var bookId in batch)
                {
                    after = bookId;
                    await pause.WaitAsync(cancellationToken);
                    await WaitForReadersAsync(cancellationToken);
                    if (await books.GetFileInfoAsync(bookId, LibraryAccess.System, cancellationToken) is { Deleted: false } info)
                    {
                        // a person's series write starts the conversions it needs; the library option leaves them to its conversions
                        var outcome = await WriteAsync(info, startConversion: task.SeriesId is not null, cancellationToken);
                        if (outcome.Status.State is FileDetailsState.Writable or FileDetailsState.Converted && outcome.Status.Changes.Count > 0 && outcome.Error is null)
                        {
                            written++;
                        }
                    }
                    compared++;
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
            logger.LogInformation("Details of library {Library}: compared {Compared} books with their files, wrote {Written}, in {Seconds:0.0} s",
                library.Name, compared, written, watch.Elapsed.TotalSeconds);
        }
    }

    /// <summary>One book: compares and writes; marks it compared unless its file is still to be made</summary>
    private async Task<(FileDetailsStatus Status, string? Error)> WriteAsync(BookFileInfo info, bool startConversion, CancellationToken cancellationToken)
    {
        var target = await targets.ResolveAsync(info, cancellationToken);
        switch (target.State)
        {
            case WriteTargetState.Convert when startConversion:
                // the conversion writes the book's details into the CBZ it makes (and its checked panels)
                await conversions.ConvertNowAsync(info.Id, cancellationToken);
                return (new FileDetailsStatus(FileDetailsState.Converting, [], null), null);
            case WriteTargetState.Convert or WriteTargetState.Converting:
                return (new FileDetailsStatus(ToState(target.State), [], null), null);
            case not (WriteTargetState.Writable or WriteTargetState.Converted):
                await writes.MarkDetailsCheckedAsync(info.Id, cancellationToken);
                return (new FileDetailsStatus(ToState(target.State), [], null), null);
        }
        var prepared = await details.PrepareAsync(info, target.Path!, cancellationToken);
        var state = StateOf(target.State, prepared.State);
        if (prepared.State != CbzDetailsState.Changes)
        {
            await writes.MarkDetailsCheckedAsync(info.Id, cancellationToken);
            return (new FileDetailsStatus(state, [], null), null);
        }
        try
        {
            await writer.RewriteAsync(info, target, output =>
            {
                using var content = prepared.Patch!.Open(prepared.ComicInfo!);
                content.CopyTo(output, 1024 * 1024);
                return true;
            }, detailsWritten: true, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // LibraryWriteException is an IOException too; the file stays as it was (a run tries again when the details change)
            logger.LogWarning("Details of book {BookId} not written into its file: {Reason}", info.Id, exception.Message);
            await writes.MarkDetailsCheckedAsync(info.Id, cancellationToken);
            return (new FileDetailsStatus(state, Names(prepared), null), exception.Message);
        }
        if (target.State == WriteTargetState.Writable && await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken) is { ImportComicInfoBook: true }
            && ComicInfoParser.Parse(prepared.ComicInfo!) is { } comicInfo)
        {
            // the ComicInfo values the book's details do not hold (Count, LanguageISO, GTIN, Manga) as the file has them now
            await scans.SaveComicInfoAsync(info.Id, ComicInfoMapping.ToComicInfoInput(comicInfo), cancellationToken);
        }
        logger.LogInformation("Book {BookId}: wrote {Elements} into the ComicInfo.xml of {Path}", info.Id, string.Join(", ", Names(prepared)), target.Path);
        return (new FileDetailsStatus(state, Names(prepared), null), null);
    }

    private async Task WaitForReadersAsync(CancellationToken cancellationToken)
    {
        var start = clock.GetTimestamp();
        while (activity.IsInteractive && clock.GetElapsedTime(start) < MaxReaderPause)
        {
            var wait = activity.InteractiveRemaining;
            await Task.Delay(wait < TimeSpan.FromMilliseconds(50) ? TimeSpan.FromMilliseconds(50) : wait > TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait,
                clock, cancellationToken);
        }
    }

    private static List<string> Names(CbzDetails prepared) => prepared.Changes.Select(change => change.Name).Distinct(StringComparer.Ordinal).ToList();

    private static FileDetailsState StateOf(WriteTargetState target, CbzDetailsState prepared) => prepared switch
    {
        CbzDetailsState.CannotPatch or CbzDetailsState.UnreadableComicInfo => FileDetailsState.Unsupported,
        CbzDetailsState.Gone => FileDetailsState.Missing,
        _ => ToState(target),
    };

    private static FileDetailsState ToState(WriteTargetState state) => state switch
    {
        WriteTargetState.Writable => FileDetailsState.Writable,
        WriteTargetState.Converted => FileDetailsState.Converted,
        WriteTargetState.Convert => FileDetailsState.Convert,
        WriteTargetState.Converting => FileDetailsState.Converting,
        WriteTargetState.ReadOnly => FileDetailsState.ReadOnly,
        WriteTargetState.Format => FileDetailsState.Format,
        _ => FileDetailsState.Missing,
    };
}
