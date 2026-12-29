namespace StripWolf.Server.Application.Conversion;

/// <summary>A page tried out, as it would be in the copy</summary>
/// <param name="Number">The page of the book (1-based)</param>
/// <param name="File">Its image, deleted with the trial</param>
public sealed record SmallerSamplePage(int Number, string File, string MediaType, int Width, int Height, long Bytes);

/// <summary>What a trial found for one kind of smaller copy</summary>
/// <param name="Pages">How large its pages are</param>
/// <param name="Bytes">The expected size of the copy</param>
/// <param name="Samples">The pages tried out, by number</param>
/// <param name="FromInks">Pages stored in printing inks (CMYK) get screen colours in it</param>
public sealed record SmallerTrialResult(SmallerPages Pages, long Bytes, IReadOnlyList<SmallerSamplePage> Samples, bool FromInks);

/// <summary>A trial of a book: running while <paramref name="Results"/> is null and there is no <paramref name="Error"/></summary>
/// <param name="Folder">Holds the page images of the trial</param>
/// <param name="SamplePage">The number of the page to show first</param>
public sealed record SmallerTrial(string BookId, string Stamp, string Folder, int SamplePage = 0, IReadOnlyList<SmallerTrialResult>? Results = null, string? Error = null)
{
    /// <summary>The page images written so far, of <see cref="Total"/>; changes while the trial runs</summary>
    public int Done => Volatile.Read(ref _done);

    /// <summary>The page images to write, 0 until the pages are read</summary>
    public int Total => Volatile.Read(ref _total);

    private int _done;
    private int _total;

    internal void Expect(int total) => Volatile.Write(ref _total, total);

    internal void Advance() => Interlocked.Increment(ref _done);
}

/// <summary>
/// Tries out how small a book gets (docs/architecture.md, "Smaller copies"): writes a few pages spread over it again, with and
/// without less resolution, and expects of the others what these did. Only the last few trials are kept, their page images in the
/// conversion temp folder (emptied at startup): a trial takes seconds and is made again when it is needed. One runs at a time.
/// </summary>
public sealed class SmallerCopyTrials(PageFiles files, IImageProcessor images, IComicFiles comicFiles, BackgroundThreads background, BackgroundPause pause,
    ServerPaths paths, ILogger<SmallerCopyTrials> logger) : IDisposable
{
    /// <summary>The pages tried: enough to meet the colour pages, the line art and the shaded ones of a book</summary>
    internal const int SamplePages = 6;

    /// <summary>The trials kept, each with up to 18 page images</summary>
    private const int Kept = 3;

    /// <summary>The pages of a trial are held in memory together</summary>
    private const long MaxSampleBytes = 256L * 1024 * 1024;

    private readonly Lock _lock = new();
    private readonly List<SmallerTrial> _trials = [];
    private readonly SemaphoreSlim _one = new(1);
    private readonly CancellationTokenSource _stop = new();

    /// <summary>The trial of a book's current file, null when there is none (any more)</summary>
    public SmallerTrial? Find(BookFileInfo info)
    {
        lock (_lock)
        {
            return _trials.Find(trial => trial.BookId == info.Id && trial.Stamp == StampOf(info));
        }
    }

    /// <summary>Starts a trial; nothing happens while one of the book's current file runs or when it has results</summary>
    public void Start(ReadableBook book, IReadOnlyList<BookPageInfo> pages)
    {
        SmallerTrial trial;
        lock (_lock)
        {
            if (Find(book.Info) is { Error: null })
            {
                return;
            }
            trial = new SmallerTrial(book.Info.Id, StampOf(book.Info), Path.Join(paths.ConversionTempPath, "trial-" + Guid.NewGuid().ToString("N")));
            Put(trial);
        }
        _ = Task.Run(() => RunAsync(trial, book, pages, _stop.Token));
    }

    private void Put(SmallerTrial trial)
    {
        lock (_lock)
        {
            foreach (var other in _trials.FindAll(other => other.BookId == trial.BookId))
            {
                Remove(other, keepImages: other.Folder == trial.Folder);
            }
            // a running one stays: someone waits for it
            while (_trials.Count >= Kept && _trials.Find(other => other.Results is not null || other.Error is not null) is { } oldest)
            {
                Remove(oldest);
            }
            _trials.Add(trial);
        }
    }

    private void Remove(SmallerTrial trial, bool keepImages = false)
    {
        _trials.Remove(trial);
        if (!keepImages)
        {
            DeleteImages(trial);
        }
    }

    private void DeleteImages(SmallerTrial trial)
    {
        try
        {
            if (Directory.Exists(trial.Folder))
            {
                Directory.Delete(trial.Folder, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug("The pages tried out could not be deleted, the next start does it: {Reason}", exception.Message);
        }
    }

    private async Task RunAsync(SmallerTrial trial, ReadableBook book, IReadOnlyList<BookPageInfo> pages, CancellationToken cancellationToken)
    {
        try
        {
            await _one.WaitAsync(cancellationToken);
            try
            {
                // someone waits for it
                using var asked = pause.Track(trial, exempt: true);
                trial = await TryAsync(trial, book, pages, cancellationToken);
            }
            finally
            {
                _one.Release();
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
        {
            DeleteImages(trial);
            return;
        }
        catch (Exception exception)
        {
            logger.LogWarning("Book {BookId}: its pages could not be tried out: {Reason}", book.Info.Id, exception.Message);
            trial = trial with { Error = exception is IOException or InvalidDataException or ArchiveException ? exception.Message : "The pages could not be tried out" };
            DeleteImages(trial);
        }
        Put(trial);
    }

    private async Task<SmallerTrial> TryAsync(SmallerTrial trial, ReadableBook book, IReadOnlyList<BookPageInfo> pages, CancellationToken cancellationToken)
    {
        var samples = Pick(pages);
        var read = await files.ReadPagesAsync(book, samples, MaxSampleBytes, cancellationToken);
        try
        {
            if (read.Count == 0)
            {
                throw new IOException("The pages of the book cannot be read");
            }
            var shown = samples.Where(page => read.ContainsKey(page.Number)).MinBy(page => Math.Abs(page.Number - ((pages.Count + 1) / 2.0)))!.Number;
            var results = await background.Run(() =>
            {
                bool mayShrink;
                using (var archive = comicFiles.Open(book.Path, null, PageFiles.FormatOf(book.Info)))
                {
                    mayShrink = ConversionService.SmallerPagesMayShrink(archive);
                }
                var found = new List<SmallerTrialResult>();
                // the recommended one first
                List<SmallerPages> kinds = mayShrink && CanShrink(pages, SmallerPages.Reduced) ? [SmallerPages.Reduced, SmallerPages.Same] : [SmallerPages.Same];
                if (mayShrink && CanShrink(pages, SmallerPages.Smallest))
                {
                    kinds.Add(SmallerPages.Smallest);
                }
                Directory.CreateDirectory(trial.Folder);
                trial.Expect(kinds.Count * read.Count);
                foreach (var kind in kinds)
                {
                    found.Add(Try(trial, book.Info.FileSize, read, kind, cancellationToken));
                }
                return found;
            }, cancellationToken);
            logger.LogInformation("Book {BookId} ({Bytes} bytes) tried out with {Pages} pages: {Results}", book.Info.Id, book.Info.FileSize, read.Count,
                string.Join(", ", results.Select(result => $"{result.Pages} pages {result.Bytes} bytes")));
            return trial with { SamplePage = shown, Results = results };
        }
        finally
        {
            foreach (var bytes in read.Values)
            {
                bytes.Dispose();
            }
            comicFiles.ForgetCachedFile(book.Path);
        }
    }

    private SmallerTrialResult Try(SmallerTrial trial, long fileSize, Dictionary<int, PooledBufferStream> pages, SmallerPages kind, CancellationToken cancellationToken)
    {
        long before = 0;
        long after = 0;
        var fromInks = false;
        var samples = new List<SmallerSamplePage>();
        foreach (var (number, page) in pages.OrderBy(page => page.Key))
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var written = new PooledBufferStream();
            page.Position = 0;
            var image = images.WriteSmaller(page, written, kind);
            fromInks |= image is { FromInks: true };
            trial.Advance();
            before += page.Length;
            after += written.Length;
            written.Position = 0;
            var details = images.Identify(written);
            var path = Path.Join(trial.Folder, $"{kind}-{number}");
            using (var file = File.Create(path))
            {
                written.Position = 0;
                written.CopyTo(file);
            }
            samples.Add(new SmallerSamplePage(number, path, image?.MediaType ?? details?.MediaType ?? "application/octet-stream", details?.Width ?? 0, details?.Height ?? 0, written.Length));
        }
        return new SmallerTrialResult(kind, (long)(fileSize * ((double)after / Math.Max(1, before))), samples, fromInks);
    }

    /// <summary>Whether any of the pages would be scaled down</summary>
    private static bool CanShrink(IReadOnlyList<BookPageInfo> pages, SmallerPages kind) =>
        pages.Any(page => SmallerPageSize.Of(page.Width ?? 0, page.Height ?? 0, kind) is not null);

    /// <summary>Pages spread evenly over the book; not its first and last one, which are often unlike the others</summary>
    internal static List<BookPageInfo> Pick(IReadOnlyList<BookPageInfo> pages) => pages.Count <= SamplePages
        ? [.. pages]
        : [.. Enumerable.Range(0, SamplePages).Select(index => pages[(int)((index + 0.5) * pages.Count / SamplePages)])];

    private static string StampOf(BookFileInfo info) => $"{info.FileSize}-{info.FileLastModified.Ticks}";

    public void Dispose()
    {
        _stop.Cancel();
        lock (_lock)
        {
            foreach (var trial in _trials)
            {
                DeleteImages(trial);
            }
            _trials.Clear();
        }
        _stop.Dispose();
        _one.Dispose();
    }
}
