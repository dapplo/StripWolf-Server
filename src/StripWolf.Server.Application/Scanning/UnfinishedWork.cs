using Microsoft.Extensions.DependencyInjection;

namespace StripWolf.Server.Application.Scanning;

/// <summary>
/// The passes of a library's background work that pick up what is left (docs/architecture.md, "Stopping and starting again"): file hashing, the
/// conversions to CBZ, the crop of wide covers, the barcode, repeated page, ACBF panel and OCR searches, the catalogue lookup and the
/// writing of details into the files. Each pass starts with a quick query for what is left and ends at once when there is nothing.
/// Instead of queuing every pass of every library just in case (a list of tasks that would only end at once), the same queries are
/// asked here first and only the passes with something to do are queued: once at the start (<see cref="FindUnfinishedWorkTask"/>),
/// after a scan or an analysis, and on the <see cref="Scheduler"/>'s periodic checks. A pass that waits already is not asked again,
/// nor is a library whose scan waits (the scan asks when it ends).
/// A pass that queues another when it finds something (the barcode search queues the OCR and the lookup) still does so itself.
/// </summary>
public sealed class UnfinishedWork(TaskQueue queue, ILibraryRepository libraries, IServiceProvider services, ILogger<UnfinishedWork> logger)
{
    /// <summary>
    /// Queues the passes of <paramref name="library"/> (those <paramref name="only"/> accepts, else all) that have something to do;
    /// returns them. The barcode and OCR searches with nothing to do show their counts on the library's last task instead.
    /// </summary>
    public async Task<List<ServerTask>> QueueAsync(Library library, CancellationToken cancellationToken, Func<ServerTask, bool>? only = null)
    {
        var queued = new List<ServerTask>();
        if (queue.IsQueued(new ScanLibraryTask(library.Id).Key) || queue.IsQueued(new ScanLibraryTask(library.Id, Deep: true).Key))
        {
            // left to the scan, which looks for the library's work when it ends
            return queued;
        }
        foreach (var (task, hasWork, showDone) in Passes(library))
        {
            if ((only is not null && !only(task)) || queue.IsQueued(task.Key))
            {
                continue;
            }
            bool found;
            try
            {
                found = await hasWork(cancellationToken);
                if (!found && showDone is not null)
                {
                    await showDone(cancellationToken);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // the pass asks again itself when it runs
                logger.LogWarning(exception, "Library {Library}: could not check whether {Task} has work; queued to be sure", library.Name, task.Key);
                found = true;
            }
            if (found && queue.Enqueue(task))
            {
                queued.Add(task);
            }
        }
        return queued;
    }

    /// <summary>Queues the passes of every library that have something to do (<see cref="FindUnfinishedWorkTask"/>)</summary>
    public async Task QueueAllAsync(CancellationToken cancellationToken)
    {
        var found = new List<string>();
        foreach (var library in await libraries.ListAsync(LibraryAccess.All, cancellationToken))
        {
            foreach (var task in await QueueAsync(library, cancellationToken))
            {
                found.Add(task.Key);
            }
        }
        if (found.Count > 0)
        {
            logger.LogInformation("Unfinished work queued: {Tasks}", string.Join(", ", found));
        }
        else
        {
            logger.LogInformation("No unfinished work in the libraries");
        }
    }

    /// <summary>
    /// The passes in the order they were always queued in (their tier decides when they run): how to ask whether there is work, and for some
    /// what to show when there is none
    /// </summary>
    private IEnumerable<(ServerTask Task, Func<CancellationToken, Task<bool>> HasWork, Func<CancellationToken, Task>? ShowDone)> Passes(Library library)
    {
        // resolved here: these services depend on the scanner, which depends on this class
        var scanner = services.GetRequiredService<LibraryScanner>();
        yield return (new AnalyzePendingTask(library.Id), token => scanner.HasBooksToAnalyzeAsync(library, token), null);
        yield return (new HashLibraryTask(library.Id), token => scanner.HasFilesToHashAsync(library, token), null);
        yield return (new ConvertLibraryTask(library.Id), token => services.GetRequiredService<LibraryConversions>().HasWorkAsync(library, token), null);
        yield return (new ApplyIdentificationFileTask(library.Id), token => services.GetRequiredService<Identification.KnownIdentificationService>().HasWorkAsync(library, token), null);
        yield return (new ReadBarcodesTask(library.Id), token => services.GetRequiredService<Barcodes.BarcodeService>().HasWorkAsync(library, token),
            token => services.GetRequiredService<Barcodes.BarcodeService>().ShowCountsAsync(library, token));
        yield return (new HashPagesTask(library.Id), token => services.GetRequiredService<PageHashes.PageHashService>().HasWorkAsync(library, token), null);
        yield return (new RemakeCoversTask(library.Id), token => services.GetRequiredService<Covers.CoverService>().HasOutdatedCoversAsync(library, token), null);
        yield return (new CropWideCoversTask(library.Id), token => services.GetRequiredService<Covers.CoverService>().HasWideCoversAsync(library, token), null);
        yield return (new ReadPanelsTask(library.Id), token => services.GetRequiredService<Panels.PanelService>().HasWorkAsync(library, token), null);
        yield return (new ReadIsbnTextTask(library.Id), token => services.GetRequiredService<Ocr.OcrService>().HasWorkAsync(library, token),
            token => services.GetRequiredService<Ocr.OcrService>().ShowCountsAsync(library, token));
        yield return (new LookupIsbnTask(library.Id), token => services.GetRequiredService<IsbnLookup.IsbnLookupService>().HasWorkAsync(library, token), null);
        yield return (new MatchIsbnByTitleTask(library.Id), token => services.GetRequiredService<IsbnLookup.TitleMatchService>().HasWorkAsync(library, token), null);
        yield return (new FillMatchedIssuesTask(library.Id), token => services.GetRequiredService<IsbnLookup.SeriesMatchService>().HasWorkAsync(library, token), null);
        yield return (new FindIssueListsTask(library.Id), token => services.GetRequiredService<IsbnLookup.VolumeSearchService>().HasWorkAsync(library, token), null);
        yield return (new FindMissingBooksTask(library.Id), token => services.GetRequiredService<MissingBooks.MissingBooksService>().HasWorkAsync(library, token), null);
        yield return (new WriteDetailsTask(library.Id), token => services.GetRequiredService<FileDetails.FileDetailsService>().HasWorkAsync(library, token), null);
    }
}
