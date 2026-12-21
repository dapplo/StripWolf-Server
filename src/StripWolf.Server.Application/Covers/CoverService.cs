namespace StripWolf.Server.Application.Covers;

/// <summary>The cover of a book as the "Change cover" dialog shows it</summary>
/// <param name="Page">The cover page (1-based: the first page typed FrontCover, else 1)</param>
/// <param name="Chosen">A person chose the part of the page (<see cref="Crop"/>); false: the automatic choice</param>
/// <param name="Crop">The part of the page the cover is made from now (chosen or automatic); null: the whole page</param>
/// <param name="AutomaticCrop">The automatic choice for the page asked about (the cover page when none was); null: the whole page</param>
public sealed record BookCoverState(int Page, bool Chosen, CoverCrop? Crop, CoverCrop? AutomaticCrop);


/// <summary>
/// Covers a person chooses (docs/architecture.md, "Covers"): the page and the part of it a book's cover is made from, and the book whose
/// cover a series shows. Uploaded posters and their selection stay with the thumbnail endpoints. Also brings the covers of wrap-around
/// scans made before the automatic crop existed in line (<see cref="CropWideCoversTask"/>).
/// </summary>
public sealed class CoverService(
    ILibraryRepository libraries,
    IBookRepository books,
    IThumbnailRepository thumbnails,
    IPanelRepository panels,
    PageReader pageReader,
    BookProcessor processor,
    TaskQueue queue,
    ScanProgressTracker progressTracker,
    ILogger<CoverService> logger)
{
    /// <summary>Books per database round of <see cref="CropWideCoversAsync"/></summary>
    private const int Batch = 100;

    /// <summary>
    /// The cover of a book, with the automatic choice for page <paramref name="forPage"/> (null: the cover page) so a person can see it
    /// before choosing that page; null when the book is not accessible, has no pages or no such page
    /// </summary>
    public async Task<BookCoverState?> GetBookCoverAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken, int? forPage = null)
    {
        if (await books.GetFileInfoAsync(bookId, access, cancellationToken) is null
            || await books.GetPageInfosAsync(bookId, LibraryAccess.System, cancellationToken) is not { Count: > 0 } pages
            || forPage is < 1 || forPage > pages.Count)
        {
            return null;
        }
        var setting = await thumbnails.GetBookCoverSettingAsync(bookId, cancellationToken);
        var page = ComicInfoPages.CoverPage(pages.Select(p => p.PageType).ToList());
        var sizes = Sizes(pages);
        var automatic = BookProcessor.ChooseCrop(setting is null ? null : setting with { Chosen = false }, forPage ?? page, sizes);
        return new BookCoverState(page, setting?.Chosen == true, BookProcessor.ChooseCrop(setting, page, sizes), automatic);
    }

    /// <summary>
    /// Makes page <paramref name="page"/> the book's front cover (its page type FrontCover, as a person's page type that wins over
    /// ComicInfo's; other pages lose FrontCover) and its cover from <paramref name="crop"/> of it (null: the whole page) or, with
    /// <paramref name="automatic"/>, from the automatic choice; the generated cover becomes the selected one again (an uploaded poster
    /// stays offered). Null when the book is not accessible or has no such page; false when the cover could not be made (the file is
    /// gone or the page unreadable).
    /// </summary>
    public async Task<bool?> SetBookCoverAsync(string bookId, int page, bool automatic, CoverCrop? crop, LibraryAccess access, CancellationToken cancellationToken)
    {
        if (await books.GetFileInfoAsync(bookId, access, cancellationToken) is not { } info
            || await books.GetPageInfosAsync(bookId, LibraryAccess.System, cancellationToken) is not { Count: > 0 } pages
            || page < 1 || page > pages.Count
            || await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken) is not { } library)
        {
            return null;
        }
        if (ComicInfoPages.CoverPage(pages.Select(p => p.PageType).ToList()) != page)
        {
            var names = await pageReader.EntryNamesAsync(bookId, cancellationToken);
            foreach (var other in pages.Where(p => p.Number != page && ComicPageTypes.Contains(p.PageType, ComicPageTypes.FrontCover)))
            {
                await panels.SavePageTypeAsync(bookId, other.Number, Without(other.PageType, ComicPageTypes.FrontCover), other.DoublePage,
                    names.GetValueOrDefault(other.Number, ""), cancellationToken);
            }
            var target = pages[page - 1];
            if (!ComicPageTypes.Contains(target.PageType, ComicPageTypes.FrontCover))
            {
                // the front cover's other types (a Story page) make no sense on a cover; a double page stays one
                await panels.SavePageTypeAsync(bookId, page, ComicPageTypes.FrontCover, target.DoublePage, names.GetValueOrDefault(page, ""), cancellationToken);
            }
        }
        await thumbnails.SetBookCoverSettingAsync(bookId, !automatic, automatic ? null : crop, cancellationToken);
        if (!await processor.RegenerateCoverAsync(info, library, page, cancellationToken))
        {
            return false;
        }
        var generated = (await thumbnails.ListAsync(ThumbnailOwner.Book, bookId, cancellationToken)).Find(t => t.Type == ThumbnailType.Generated);
        if (generated is { Selected: false })
        {
            await thumbnails.SelectAsync(ThumbnailOwner.Book, bookId, generated.Id, cancellationToken);
        }
        logger.LogInformation("Cover of book {BookId}: page {Page}, {Crop}", bookId, page, automatic ? "automatic" : crop is null ? "whole page" : "cropped");
        return true;
    }

    /// <summary>
    /// Queues making the covers of <paramref name="bookIds"/> and of every book of <paramref name="seriesIds"/> again from the
    /// automatic choice (<see cref="AutomaticCoversTask"/>, one per library); books and series the caller cannot see are skipped.
    /// Answers how many books were queued.
    /// </summary>
    public async Task<int> QueueAutomaticCoversAsync(IReadOnlyList<string> bookIds, IReadOnlyList<string> seriesIds, string userId,
        LibraryAccess access, CancellationToken cancellationToken)
    {
        var byLibrary = new Dictionary<string, List<string>>();
        var seen = new HashSet<string>();
        void Add(string libraryId, string bookId)
        {
            if (seen.Add(bookId))
            {
                (byLibrary.TryGetValue(libraryId, out var list) ? list : byLibrary[libraryId] = []).Add(bookId);
            }
        }
        foreach (var id in bookIds)
        {
            if (await books.GetFileInfoAsync(id, access, cancellationToken) is { } info)
            {
                Add(info.LibraryId, info.Id);
            }
        }
        foreach (var seriesId in seriesIds)
        {
            if (await books.SeriesRowsAsync(seriesId, userId, access, cancellationToken) is not { } list)
            {
                continue;
            }
            foreach (var row in list.Books)
            {
                if (await books.GetFileInfoAsync(row.Id, access, cancellationToken) is { } info)
                {
                    Add(info.LibraryId, info.Id);
                }
            }
        }
        var request = Guid.NewGuid();
        foreach (var (libraryId, ids) in byLibrary)
        {
            queue.Enqueue(new AutomaticCoversTask(libraryId, ids, request));
        }
        return seen.Count;
    }

    /// <summary>
    /// A run of <see cref="AutomaticCoversTask"/>: each book's cover again from the automatic choice of its cover page, as mode
    /// AUTOMATIC in the "Change cover" dialog (the generated cover is selected again); a book that is gone or unreadable is skipped
    /// </summary>
    public async Task MakeAutomaticCoversAsync(AutomaticCoversTask task, CancellationToken cancellationToken)
    {
        var made = 0;
        foreach (var id in task.BookIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await books.GetPageInfosAsync(id, LibraryAccess.System, cancellationToken) is not { Count: > 0 } pages)
            {
                continue;
            }
            var page = ComicInfoPages.CoverPage(pages.Select(p => p.PageType).ToList());
            if (await SetBookCoverAsync(id, page, automatic: true, crop: null, LibraryAccess.System, cancellationToken) == true)
            {
                made++;
            }
        }
        logger.LogInformation("Automatic covers: {Made} of {Count} books made again", made, task.BookIds.Count);
    }

    /// <summary>The book a person chose for a series' cover; null when there is none (the series is checked by the caller)</summary>
    public Task<string?> GetSeriesCoverBookAsync(string seriesId, CancellationToken cancellationToken) =>
        thumbnails.GetSeriesCoverBookAsync(seriesId, cancellationToken);

    /// <summary>
    /// Shows the cover of <paramref name="bookId"/> (one of the series' books) as the series' cover, or with null goes back to the
    /// library's rule. False when the book is not a live book of the series.
    /// </summary>
    public Task<bool> SetSeriesCoverBookAsync(string seriesId, string? bookId, CancellationToken cancellationToken) =>
        thumbnails.SetSeriesCoverBookAsync(seriesId, bookId, cancellationToken);

    /// <summary>Whether <see cref="CropWideCoversAsync"/> would find covers to crop (<see cref="Scanning.UnfinishedWork"/>)</summary>
    public async Task<bool> HasWideCoversAsync(Library library, CancellationToken cancellationToken) =>
        library is { Unavailable: false } && await thumbnails.CountWideCoversAsync(library.Id, null, cancellationToken) > 0;

    /// <summary>
    /// Makes the covers of a library's wrap-around scans again from their front cover (<see cref="CoverCrop.Automatic"/>): books
    /// without a chosen crop whose cover page and generated cover are wide, or whose cover was cropped before the crop moved to the
    /// spine's fold (<see cref="CoverCrop.AlignToFold"/>), in id order after <paramref name="afterBookId"/> (where a
    /// run that gave way stopped). Nothing to do once every such cover is cropped; landscape albums are looked at and left as they are.
    /// Shown on the library's progress as a catch-up task (<see cref="MaintenanceTasks.WideCovers"/>, the books left). Gives way between
    /// books to a task that goes first (<see cref="TaskQueue.HasWaitingAhead"/>) and queues itself again to go on after the last book
    /// it looked at.
    /// </summary>
    public async Task CropWideCoversAsync(string libraryId, string? afterBookId, CancellationToken cancellationToken)
    {
        if (await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken) is not { Unavailable: false } library)
        {
            return;
        }
        var total = await thumbnails.CountWideCoversAsync(libraryId, afterBookId, cancellationToken);
        if (total == 0)
        {
            return;
        }
        var self = new CropWideCoversTask(libraryId);
        var progress = progressTracker.Find(libraryId);
        var own = progress is null;
        progress ??= progressTracker.Start(libraryId, ScanKinds.Maintenance, 1, ScanPhases.Analyzing);
        progress.MaintenanceStarted(MaintenanceTasks.WideCovers, total);
        var after = afterBookId;
        var cropped = 0;
        try
        {
            while (true)
            {
                var ids = await thumbnails.ListWideCoversAsync(libraryId, after, Batch, cancellationToken);
                if (ids.Count == 0)
                {
                    break;
                }
                foreach (var id in ids)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (await books.GetFileInfoAsync(id, LibraryAccess.System, cancellationToken) is { } info
                        && await books.GetPageInfosAsync(id, LibraryAccess.System, cancellationToken) is { Count: > 0 } pages)
                    {
                        var page = ComicInfoPages.CoverPage(pages.Select(p => p.PageType).ToList());
                        var setting = await thumbnails.GetBookCoverSettingAsync(id, cancellationToken);
                        if (BookProcessor.ChooseCrop(setting, page, Sizes(pages)) is not null && await processor.RegenerateCoverAsync(info, library, page, cancellationToken))
                        {
                            cropped++;
                        }
                    }
                    after = id;
                    progress.MaintenanceBookDone();
                    if (queue.HasWaitingAhead(self))
                    {
                        // gives way to the task that goes first; goes on after this book once that is done
                        queue.GiveWay(new CropWideCoversTask(libraryId, after));
                        return;
                    }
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
            LogCropped(library.Name, cropped);
        }
    }

    private void LogCropped(string library, int cropped)
    {
        if (cropped > 0)
        {
            logger.LogInformation("Library {Library}: {Count} wrap-around covers now show their front cover", library, cropped);
        }
    }

    private static List<(int? Width, int? Height)> Sizes(IReadOnlyList<BookPageInfo> pages) => pages.Select(p => (p.Width, p.Height)).ToList();

    private static string? Without(string? types, string type)
    {
        var rest = (types ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => !string.Equals(t, type, StringComparison.OrdinalIgnoreCase)).ToList();
        return rest.Count == 0 ? null : string.Join(' ', rest);
    }
}
