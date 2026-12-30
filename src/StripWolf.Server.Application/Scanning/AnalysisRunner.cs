using System.Collections.Concurrent;
using System.Diagnostics;

namespace StripWolf.Server.Application.Scanning;

/// <summary>
/// Analyzes a list of books, several at a time, and brings their series up to date afterwards. Which books, and what follows, is up to
/// the caller (<see cref="LibraryAnalyzer"/>, <see cref="LibraryScanner"/>).
/// </summary>
public sealed class AnalysisRunner(
    IBookRepository books,
    IScanRepository scans,
    BookProcessor processor,
    MetadataRefresher metadata,
    StripWolfOptions options,
    ServerActivity activity,
    BackgroundPause pause,
    TimeProvider clock,
    ILogger<AnalysisRunner> logger)
{
    /// <summary>How often a long analysis writes its progress to the log</summary>
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Analyzes books, the library's <see cref="ScanSettings.Workers"/> at a time (file reading overlaps with image work and
    /// database writes; covers still share the image worker slots, writes the single writer), hashing each file right before its
    /// analysis when the library hashes files (else reading it through the same way), so the file is read from disk once, in large
    /// sequential reads. While someone uses the server
    /// (<see cref="ServerActivity.IsInteractive"/>) only one book is analyzed at a time (<see cref="BackgroundThrottle"/>).
    /// </summary>
    public Task<int> AnalyzeAsync(Library library, IReadOnlyList<string> bookIds, CancellationToken cancellationToken, ScanProgress? tracked = null) =>
        AnalyzeAsync(library, bookIds, bookIds.Count, cancellationToken, tracked);

    /// <summary>The same for books that are not known as a list yet; returns how many were analyzed</summary>
    /// <param name="bookIds">read one by one as workers get free, so it may be a list that changes meanwhile</param>
    /// <param name="total">how many books that are, for the progress</param>
    /// <param name="begin">called when a worker starts with a book (after it waited for a pause or a reader); false skips the book</param>
    /// <param name="end">called when a book that began is done, analyzed or gone</param>
    public async Task<int> AnalyzeAsync(Library library, IEnumerable<string> bookIds, int total, CancellationToken cancellationToken,
        ScanProgress? tracked = null, Func<string, bool>? begin = null, Action<string>? end = null)
    {
        var patches = new ConcurrentDictionary<string, SeriesPatch?>(StringComparer.Ordinal);
        var series = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        var progress = Stopwatch.StartNew();
        var done = 0;
        var settings = ScanSettings.For(library, options);
        var throttle = new BackgroundThrottle(activity, clock, settings.Workers, pause);
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = throttle.Workers, CancellationToken = cancellationToken };
        using var diskReads = BookProcessor.CreateDiskReadLimit(settings);
        tracked?.StartAnalysis(total, throttle);
        try
        {
            await Parallel.ForEachAsync(bookIds, parallel, async (bookId, token) =>
            {
                using var turn = await throttle.EnterAsync(token);
                if (begin?.Invoke(bookId) == false)
                {
                    return;
                }
                if (await books.GetFileInfoAsync(bookId, LibraryAccess.System, token) is not { Deleted: false } info || info.LibraryId != library.Id)
                {
                    tracked?.BookDone(0, error: false);
                    end?.Invoke(bookId);
                    return;
                }
                series.TryAdd(info.SeriesId, 0);
                BookProcessResult result;
                try
                {
                    result = await processor.ProcessAsync(info, library, token, hash: library.HashFiles, readThrough: true, diskReads: diskReads, readSize: settings.ReadBytes);
                }
                catch (Exception exception) when (!token.IsCancellationRequested)
                {
                    // one book's failure must neither end the scan (the books after it would stay UNKNOWN, and the next scan would
                    // stop at the same book again) nor leave the book UNKNOWN
                    result = await processor.RecordFailureAsync(info, exception, token);
                }
                patches[bookId] = result.SeriesPatch;
                tracked?.BookDone(info.FileSize, result.Problem, result.Ignored);
                end?.Invoke(bookId);
                var count = Interlocked.Increment(ref done);
                lock (progress)
                {
                    if (progress.Elapsed > ProgressInterval)
                    {
                        logger.LogInformation("Library {Library}: analyzed {Done} of {Total} books", library.Name, count, total);
                        progress.Restart();
                    }
                }
            });
        }
        finally
        {
            tracked?.SetPhase(ScanPhases.Finishing);
            // once per series instead of once per book (also when the scan was cancelled, so no series keeps stale aggregates)
            foreach (var seriesId in series.Keys)
            {
                await scans.RefreshSeriesAggregatesAsync(seriesId, CancellationToken.None);
            }
        }
        if (!series.IsEmpty)
        {
            await metadata.RefreshSeriesAsync(library, series.Keys.ToHashSet(StringComparer.Ordinal), patches, cancellationToken);
        }
        return done;
    }
}
