using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using StripWolf.Server.Application.Infrastructure;
using StripWolf.Server.Domain;
using Native = StripWolf.Server.Files.Pdf.PdfiumNative;

namespace StripWolf.Server.Files.Pdf;

/// <summary>
/// PDF analysis and page rendering with PDFium.
/// <para>
/// <b>Threading</b>: PDFium keeps global state and is not thread-safe, not even for different documents. Every PDFium call
/// therefore runs on one dedicated thread owned by this service; callers queue work items with a <see cref="PdfPriority"/> and
/// await them. The reader's page (<see cref="PdfPriority.Interactive"/>) is taken before analysis, analysis before conversions. A
/// cancelled item that has not started is dropped; a running render checks the cancellation and its time limit between PDFium's
/// progressive render steps (<c>FPDF_RenderPage_Continue</c> with a pause callback every 50 ms).
/// </para>
/// <para>
/// <b>Heat</b>: this thread is none of the <see cref="BackgroundThreads"/>, so it follows their rule itself: while the server runs warm
/// (<see cref="BackgroundPause.SlowedForHeat"/>) the next <see cref="PdfPriority.Bulk"/> item waits as long as the last one took (at
/// most <see cref="BackgroundThreads.MaxRest"/>). Readers' pages and analysis never wait for that rest.
/// Neither do they for the processor limit (<see cref="CpuLimiter"/>), which lets the next bulk item wait in the same way.
/// </para>
/// <para>
/// <b>Limits</b> (hostile input): page count (<see cref="PdfOptions.MaxPages"/>), objects per page, the pixel size of every image in
/// a page before it is rendered, the rendered size (long edge and pixel count), the render time and the queue length. The open
/// documents are an LRU of <see cref="PdfOptions.OpenDocuments"/>, closed when idle.
/// </para>
/// <para>
/// Encoding the rendered pixels (JPEG) is left to the caller (<c>ImageService.EncodeAsJpegAsync</c>), so the PDFium
/// thread can start on the next page meanwhile. Rendered pixels and passed-through JPEGs are returned in native memory
/// (<see cref="PdfPageImage"/>, disposable), so a page costs no managed allocation: a 2000-pixel page is 8 MB of pixels.
/// A singleton; disposing it stops the thread.
/// </para>
/// </summary>
public sealed class PdfService : IPdfRenderer, IDisposable
{
    private static readonly Lazy<string?> LoadError = new(TryLoadLibrary);

    /// <summary>
    /// PDFium is a process-wide library and not thread-safe: every call from any PdfService (one in the server; tests make many)
    /// holds this lock. In the server only its single PDFium thread takes it, so it is never contended.
    /// </summary>
    private static readonly object NativeLock = new();

    /// <summary>
    /// The pixel layout pages are rendered in: 24-bit BGR, a quarter less memory than BGRA and no alpha for the JPEG encoder to skip
    /// </summary>
    private const PdfPixelFormat RenderFormat = PdfPixelFormat.Bgr24;
    private static bool _libraryInitialized;

    /// <summary>End of the current progressive render slice (Stopwatch ticks); only the PDFium thread renders</summary>
    private static long _sliceEnd;

    private readonly PdfOptions _options;
    private readonly IImageProcessor _images;
    private readonly BackgroundPause? _pause;
    private readonly CpuLimiter? _limiter;
    private readonly object _lock = new();
    private readonly PriorityQueue<WorkItem, (int Priority, long Sequence)> _queue = new();
    private readonly List<OpenDocument> _documents = [];
    private Thread? _thread;
    private long _sequence;
    private int _opened;
    private bool _disposed;
    private unsafe Native.Pause* _renderPause;

    /// <summary>Until when (<see cref="Stopwatch.GetTimestamp"/>) no bulk item starts while the server runs warm; only the PDFium thread uses it</summary>
    private long _bulkRestUntil;

    /// <summary>How long the rest that ends at <see cref="_bulkRestUntil"/> is, 0: none is due; only the PDFium thread uses it</summary>
    private long _bulkRestDue;

    /// <summary>Since when (<see cref="Stopwatch.GetTimestamp"/>) the next bulk item waits for the processor limit, 0: it does not; only the PDFium thread uses it</summary>
    private long _limitedSince;

    /// <param name="pause">Says when the server runs warm (see <see cref="PdfService"/>, "Heat"); null: bulk work never rests for that</param>
    /// <param name="limiter">Says how long bulk work rests to stay within the processor limit; null: there is none</param>
    public PdfService(PdfOptions options, IImageProcessor images, BackgroundPause? pause = null, CpuLimiter? limiter = null)
    {
        _pause = pause;
        _limiter = limiter;
        _options = options;
        _images = images;
    }

    /// <summary>The settings in use</summary>
    public PdfOptions Options => _options;

    /// <summary>True when the native PDFium library can be loaded (else PDFs stay download-only)</summary>
    public static bool IsAvailable => LoadError.Value is null;

    /// <summary>Why PDFium is not available (null when it is)</summary>
    public static string? UnavailableReason => LoadError.Value;

    /// <summary>True when the native PDFium library can be loaded (else PDFs stay download-only)</summary>
    public bool CanRender => IsAvailable;

    /// <summary>Why PDFs cannot be rendered (null when they can)</summary>
    public string? CannotRenderReason => UnavailableReason;

    /// <summary>How often a document was opened, again after it was closed for its loaded data included (for tests)</summary>
    internal int Opened => Volatile.Read(ref _opened);

    /// <summary>
    /// The rest before the latest bulk item that followed one drawn while the server ran warm: how long it had to be and how long it was
    /// (for tests; set before that item is drawn)
    /// </summary>
    internal (TimeSpan Due, TimeSpan Taken) LastBulkRest { get; private set; }

    /// <summary>Requests waiting for the PDFium thread (for tests and diagnostics)</summary>
    public int Queued
    {
        get
        {
            lock (_lock)
            {
                return _queue.Count;
            }
        }
    }

    /// <summary>
    /// Page count, page sizes, content kind (from up to <see cref="PdfOptions.ClassificationSamples"/> pages spread over the
    /// document), document information and outline. Nothing is rendered.
    /// </summary>
    /// <exception cref="PdfEncryptedException">A password is needed.</exception>
    /// <exception cref="PdfException">Damaged, no pages or too many pages.</exception>
    public Task<PdfDocumentInfo> InspectAsync(string path, PdfPriority priority = PdfPriority.Background, CancellationToken cancellationToken = default) =>
        EnqueueAsync(priority, cancellationToken, token => Inspect(path, token));

    /// <summary>
    /// One page (0-based): the page's own JPEG when the page is exactly one upright JPEG image covering it (served without
    /// re-encoding: lossless and fast), else the page rendered with its long edge at <paramref name="longEdge"/> pixels (white
    /// background, annotations drawn). The caller disposes the image.
    /// </summary>
    /// <exception cref="PdfRenderLimitException">Too many objects, a too large image, or the time limit was hit.</exception>
    public async Task<PdfPageImage> GetPageImageAsync(string path, int pageIndex, int longEdge, PdfPriority priority, CancellationToken cancellationToken = default,
        PdfLimits limits = PdfLimits.Normal)
    {
        var image = await EnqueueAsync(priority, cancellationToken, token => GetPage(path, pageIndex, longEdge, allowPassthrough: true, priority, limits, token)).ConfigureAwait(false);
        if (image.IsJpeg && !_images.IsPlainJpeg(image.Jpeg.Span))
        {
            image.Dispose();
            image = await EnqueueAsync(priority, cancellationToken, token => GetPage(path, pageIndex, longEdge, allowPassthrough: false, priority, limits, token)).ConfigureAwait(false);
        }
        return image;
    }

    /// <summary>
    /// <see cref="GetPageImageAsync"/> written as a JPEG to <paramref name="destination"/>; true when the page's own JPEG was passed
    /// through (false: rendered and encoded with <paramref name="jpegQuality"/>)
    /// </summary>
    public async Task<bool> WritePageJpegAsync(string path, int pageIndex, int longEdge, int jpegQuality, PdfPriority priority, Stream destination,
        CancellationToken cancellationToken = default, PdfLimits limits = PdfLimits.Normal)
    {
        using var image = await GetPageImageAsync(path, pageIndex, longEdge, priority, cancellationToken, limits).ConfigureAwait(false);
        if (image.IsJpeg)
        {
            await destination.WriteAsync(image.Jpeg, cancellationToken).ConfigureAwait(false);
            return true;
        }
        // covers and conversions take the image workers' background slots, a reader's page an interactive one
        await _images.EncodeAsJpegAsync(image, jpegQuality, destination, cancellationToken,
            priority == PdfPriority.Interactive ? WorkPriority.Interactive : WorkPriority.Background).ConfigureAwait(false);
        return false;
    }

    /// <summary>
    /// Closes the open documents of <paramref name="path"/> (every version of the file), so it can be deleted, moved or replaced:
    /// Windows refuses that while PDFium holds the file open.
    /// </summary>
    public Task CloseAsync(string path, CancellationToken cancellationToken = default)
    {
        var prefix = Path.GetFullPath(path) + "|";
        return EnqueueAsync(PdfPriority.Interactive, cancellationToken, _ =>
        {
            for (var i = _documents.Count - 1; i >= 0; i--)
            {
                if (_documents[i].Key.StartsWith(prefix, StringComparison.Ordinal))
                {
                    Native.CloseDocument(_documents[i].Handle);
                    _documents.RemoveAt(i);
                }
            }
            return true;
        });
    }

    /// <summary>
    /// Proves that PDF support works in this installation (native library and its dependencies loaded, a page rendered): opens a
    /// built-in one-page PDF and renders it. Used by <c>StripWolf.Server --self-check</c> (the Docker build runs it in the final image).
    /// </summary>
    /// <returns>A one-line description of what was checked.</returns>
    /// <exception cref="PdfException">PDF support does not work.</exception>
    /// <param name="folder">Where the check file is written (default: the temp folder)</param>
    public async Task<string> SelfCheckAsync(string? folder = null, CancellationToken cancellationToken = default)
    {
        var path = Path.Join(folder ?? Path.GetTempPath(), "stripwolf-selfcheck-" + Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            await File.WriteAllBytesAsync(path, SelfCheckPdf(), cancellationToken).ConfigureAwait(false);
            var info = await InspectAsync(path, PdfPriority.Interactive, cancellationToken).ConfigureAwait(false);
            using var page = await GetPageImageAsync(path, 0, 300, PdfPriority.Interactive, cancellationToken).ConfigureAwait(false);
            if (info.PageCount != 1 || page.IsJpeg || page.Width != 200 || page.Height != 300)
            {
                throw new PdfException("The check page was not rendered as expected");
            }
            // the rectangle is red, the rest white (blue, green, red)
            var center = ((150 * page.Width) + 100) * page.BytesPerPixel;
            var pixels = page.Pixels.Span;
            if (pixels[center + 2] < 200 || pixels[center + 1] > 60)
            {
                throw new PdfException("The check page rendered with wrong colors");
            }
            return $"PDFium works: {info.PageCount} page inspected, rendered {page.Width}x{page.Height}";
        }
        finally
        {
            // PDFium keeps the document open for reuse; Windows does not delete an open file
            await CloseAsync(path, CancellationToken.None).ConfigureAwait(false);
            File.Delete(path);
        }
    }

    /// <summary>A minimal valid PDF: one 200 × 300 pt page with a red rectangle in the middle</summary>
    private static byte[] SelfCheckPdf()
    {
        var content = "1 0 0 rg 50 100 100 100 re f";
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 300] /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
        ];
        var text = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(text.Length);
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = text.Length;
        text.Append(System.Globalization.CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        }
        text.Append(System.Globalization.CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(text.ToString());
    }

    public void Dispose()
    {
        Thread? thread;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            thread = _thread;
            Monitor.PulseAll(_lock);
        }
        thread?.Join(TimeSpan.FromSeconds(5));
    }

    // ---------------------------------------------------------------- the PDFium thread

    private Task<T> EnqueueAsync<T>(PdfPriority priority, CancellationToken cancellationToken, Func<CancellationToken, T> work)
    {
        if (LoadError.Value is { } reason)
        {
            return Task.FromException<T>(new PdfUnavailableException("PDFium is not available: " + reason));
        }
        cancellationToken.ThrowIfCancellationRequested();
        var item = new WorkItem<T>(work, cancellationToken) { Exempt = _pause?.ExemptsThisFlow == true };
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_queue.Count >= _options.MaxQueuedRequests)
            {
                throw new PdfBusyException();
            }
            _queue.Enqueue(item, ((int)priority, _sequence++));
            if (_thread is null)
            {
                // A large stack: PDFium recurses over nested objects (it has its own depth limits)
                _thread = new Thread(Run, 16 * 1024 * 1024) { IsBackground = true, Name = "pdfium" };
                _thread.Start();
            }
            Monitor.Pulse(_lock);
        }
        if (cancellationToken.CanBeCanceled)
        {
            // Not started yet: complete as cancelled right away (the thread skips it later)
            var registration = cancellationToken.Register(static state => ((WorkItem)state!).TryCancel(), item);
            item.Task.ContinueWith(static (_, state) => ((CancellationTokenRegistration)state!).Dispose(), registration, CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        return item.Task;
    }

    private unsafe void Run()
    {
        lock (NativeLock)
        {
            if (!_libraryInitialized)
            {
                var config = new Native.LibraryConfig { Version = 2 };
                Native.InitLibraryWithConfig(&config);
                _libraryInitialized = true;
            }
        }
        _renderPause = (Native.Pause*)NativeMemory.AllocZeroed((nuint)sizeof(Native.Pause));
        _renderPause->Version = 1;
        _renderPause->NeedToPauseNow = &NeedToPauseNow;
        try
        {
            while (true)
            {
                WorkItem? item;
                (int Priority, long Sequence) turn;
                lock (_lock)
                {
                    if (!_disposed && (_queue.Count == 0 ? IdlePoll : BulkRest()) is var wait && wait > TimeSpan.Zero)
                    {
                        // new work wakes the thread: a reader's page does not wait for the rest of bulk work
                        Monitor.Wait(_lock, wait);
                    }
                    if (_disposed)
                    {
                        break;
                    }
                    if (BulkRest() > TimeSpan.Zero)
                    {
                        continue;
                    }
                    _queue.TryDequeue(out item, out turn);
                    if (item is not null && turn.Priority == (int)PdfPriority.Bulk)
                    {
                        _limitedSince = 0;
                    }
                }
                var start = Stopwatch.GetTimestamp();
                if (item is not null && turn.Priority == (int)PdfPriority.Bulk && _bulkRestDue > 0)
                {
                    LastBulkRest = (Stopwatch.GetElapsedTime(0, _bulkRestDue), Stopwatch.GetElapsedTime(_bulkRestUntil - _bulkRestDue, start));
                    _bulkRestDue = 0;
                }
                lock (NativeLock)
                {
                    CloseIdleDocuments();
                    item?.Execute();
                }
                if (item is not null && turn.Priority == (int)PdfPriority.Bulk && _pause?.SlowedForHeat == true)
                {
                    var end = Stopwatch.GetTimestamp();
                    _bulkRestDue = Math.Min(end - start, (long)(BackgroundThreads.MaxRest.TotalSeconds * Stopwatch.Frequency));
                    _bulkRestUntil = end + _bulkRestDue;
                }
            }
        }
        finally
        {
            lock (_lock)
            {
                while (_queue.TryDequeue(out var pending, out _))
                {
                    pending.Fail(new ObjectDisposedException(nameof(PdfService)));
                }
            }
            lock (NativeLock)
            {
                foreach (var document in _documents)
                {
                    Native.CloseDocument(document.Handle);
                }
            }
            _documents.Clear();
            NativeMemory.Free(_renderPause);
            _renderPause = null;
            // The library stays initialized for the life of the process (another PdfService may use it; FPDF_DestroyLibrary is
            // only safe when nothing else ever calls PDFium again)
        }
    }

    /// <summary>How long the thread sleeps without work before it looks for idle documents to close</summary>
    private static readonly TimeSpan IdlePoll = TimeSpan.FromSeconds(5);

    /// <summary>The longest sleep of a rest before the thread looks again whether the server is still warm</summary>
    private static readonly TimeSpan RestPoll = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How long to wait before the next queued item may start: zero unless only bulk work is queued, and the server runs warm and the rest
    /// after the last bulk item is not over, or the server used more than the processor limit allows (call it with <see cref="_lock"/> held)
    /// </summary>
    private TimeSpan BulkRest()
    {
        if (!_queue.TryPeek(out var item, out var next) || next.Priority != (int)PdfPriority.Bulk)
        {
            return TimeSpan.Zero;
        }
        var remaining = _pause?.SlowedForHeat == true ? Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), _bulkRestUntil) : TimeSpan.Zero;
        if (remaining <= TimeSpan.Zero && !item.Exempt)
        {
            remaining = LimitRest();
        }
        return remaining <= TimeSpan.Zero ? TimeSpan.Zero : remaining < RestPoll ? remaining : RestPoll;
    }

    /// <summary>How long the next bulk item rests for the processor limit: nothing after <see cref="CpuLimiter.MaxRest"/> of waiting</summary>
    private TimeSpan LimitRest()
    {
        var rest = _limiter?.Rest() ?? TimeSpan.Zero;
        if (rest <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }
        if (_limitedSince == 0)
        {
            _limitedSince = Stopwatch.GetTimestamp();
        }
        var left = CpuLimiter.MaxRest - Stopwatch.GetElapsedTime(_limitedSince);
        return rest < left ? rest : left;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private unsafe static int NeedToPauseNow(Native.Pause* pause) => Stopwatch.GetTimestamp() >= Volatile.Read(ref _sliceEnd) ? 1 : 0;

    private static string? TryLoadLibrary()
    {
        try
        {
            return NativeLibrary.TryLoad("pdfium", typeof(PdfService).Assembly, null, out _) ? null : "libpdfium could not be loaded";
        }
        catch (Exception exception)
        {
            return exception.Message;
        }
    }

    private sealed class OpenDocument(string key, IntPtr handle)
    {
        public readonly string Key = key;
        public readonly IntPtr Handle = handle;
        public long LastUsed = Environment.TickCount64;

        /// <summary>Stream data read through this handle (PDFium keeps what it loaded until the document is closed)</summary>
        public long Loaded;
    }

    /// <summary>
    /// Counts data PDFium loaded for a document; past <see cref="PdfOptions.DocumentLoadedBytes"/> the document is closed (and opened
    /// again by the next request), so reading a large PDF from start to end (a conversion) does not keep all of it in memory
    /// </summary>
    private void Charge(IntPtr handle, long bytes)
    {
        for (var i = 0; i < _documents.Count; i++)
        {
            if (_documents[i].Handle == handle)
            {
                _documents[i].Loaded += bytes;
                if (_documents[i].Loaded > _options.DocumentLoadedBytes)
                {
                    Native.CloseDocument(handle);
                    _documents.RemoveAt(i);
                }
                return;
            }
        }
    }

    /// <summary>Opens (or reuses) a document; the key includes size and modification time, so a changed file is opened anew</summary>
    private IntPtr Open(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            throw new FileNotFoundException("The PDF file does not exist", Path.GetFileName(path));
        }
        var key = string.Concat(file.FullName, "|", file.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), "|",
            file.LastWriteTimeUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
        for (var i = 0; i < _documents.Count; i++)
        {
            if (_documents[i].Key == key)
            {
                var hit = _documents[i];
                hit.LastUsed = Environment.TickCount64;
                _documents.RemoveAt(i);
                _documents.Insert(0, hit);
                return hit.Handle;
            }
        }
        var handle = Native.LoadDocument(file.FullName, null);
        if (handle == IntPtr.Zero)
        {
            var error = (int)Native.GetLastError().Value;
            throw error is Native.ErrorPassword or Native.ErrorSecurity
                ? new PdfEncryptedException("The PDF is protected by a password")
                : new PdfException($"The PDF cannot be read (PDFium error {error})");
        }
        _documents.Insert(0, new OpenDocument(key, handle));
        Interlocked.Increment(ref _opened);
        while (_documents.Count > Math.Max(1, _options.OpenDocuments))
        {
            Native.CloseDocument(_documents[^1].Handle);
            _documents.RemoveAt(_documents.Count - 1);
        }
        return handle;
    }

    private void CloseIdleDocuments()
    {
        var now = Environment.TickCount64;
        for (var i = _documents.Count - 1; i >= 0; i--)
        {
            if (now - _documents[i].LastUsed > _options.DocumentIdle.TotalMilliseconds)
            {
                Native.CloseDocument(_documents[i].Handle);
                _documents.RemoveAt(i);
            }
        }
    }

    // ---------------------------------------------------------------- analysis

    private unsafe PdfDocumentInfo Inspect(string path, CancellationToken cancellationToken)
    {
        var document = Open(path);
        var count = Native.GetPageCount(document);
        if (count <= 0)
        {
            throw new PdfException("The PDF has no pages");
        }
        if (count > _options.MaxPages)
        {
            throw new PdfException($"The PDF has {count} pages, more than the limit of {_options.MaxPages}");
        }
        var sizes = new PdfPageSize[count];
        for (var i = 0; i < count; i++)
        {
            Native.SizeF size;
            sizes[i] = Native.GetPageSizeByIndexF(document, i, &size) != 0 && float.IsFinite(size.Width) && float.IsFinite(size.Height)
                ? new PdfPageSize(Math.Clamp(size.Width, 1f, 200_000f), Math.Clamp(size.Height, 1f, 200_000f))
                : new PdfPageSize(612, 792);
            // a page that is one picture with margins is served cut to the picture (see Render): its size is the picture's
            cancellationToken.ThrowIfCancellationRequested();
            var page = Native.LoadPage(document, i);
            if (page != IntPtr.Zero)
            {
                try
                {
                    if (PictureCrop(page) is { } crop)
                    {
                        sizes[i] = new PdfPageSize(Math.Max(1f, crop.Right - crop.Left), Math.Max(1f, crop.Top - crop.Bottom));
                    }
                }
                finally
                {
                    Native.ClosePage(page);
                }
            }
        }

        var samples = Math.Clamp(_options.ClassificationSamples, 1, count);
        int imagePages = 0, textPages = 0;
        var sampled = new List<ContentSample>(samples);
        var seen = new HashSet<int>();
        for (var s = 0; s < samples; s++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var index = samples == 1 ? 0 : (int)Math.Round(s * (count - 1) / (double)(samples - 1));
            if (!seen.Add(index))
            {
                continue;
            }
            var (pageKind, sample) = ClassifyPage(document, index);
            switch (pageKind)
            {
                case BookContentKind.Comic:
                    imagePages++;
                    break;
                case BookContentKind.Text:
                    textPages++;
                    break;
            }
            sampled.Add(sample);
        }
        var kind = sampled.Count == 0 ? BookContentKind.Unknown
            : imagePages >= sampled.Count * 0.8 ? BookContentKind.Comic
            : imagePages <= sampled.Count * 0.2 && textPages >= sampled.Count * 0.5 ? BookContentKind.Text
            : BookContentKind.Unknown;

        var metadata = new PdfMetadata(MetaText(document, "Title"), MetaText(document, "Author"), MetaText(document, "Subject"), MetaText(document, "Keywords"));
        return new PdfDocumentInfo(count, sizes, kind, metadata, Outline(document, count), sampled);
    }

    /// <summary>
    /// Comic: images (one, or strips of one scan) cover most of the page, or one image fitted to the page fills its height or width,
    /// and there is (almost) no visible text (an invisible OCR layer does not count) or only lettering: text in short lines, as in
    /// the balloons of a digital comic; Text: a lot of text; Unknown otherwise.
    /// The sample says what the page looked like, so an admin can see why a book needs a look.
    /// </summary>
    private const double WideTextShare = 0.4;

    /// <summary>
    /// A page covered by pictures with at most this many visible text lines of <see cref="WideTextShare"/> of its width or more is
    /// a comic page whatever its amount of text (balloon lines are a fifth of the page wide at most; a wide caption or two may pass)
    /// </summary>
    private const int MaxLetteringWideLines = 2;

    private unsafe (BookContentKind Kind, ContentSample Sample) ClassifyPage(IntPtr document, int index)
    {
        var page = Native.LoadPage(document, index);
        if (page == IntPtr.Zero)
        {
            return (BookContentKind.Unknown, new ContentSample(index + 1, BookContentKinds.Unknown, 0, false, 0));
        }
        try
        {
            var pageWidth = Math.Max(1.0, Native.GetPageWidthF(page));
            var pageHeight = Math.Max(1.0, Native.GetPageHeightF(page));
            var area = pageWidth * pageHeight;
            var stats = new ObjectStats(Math.Min(_options.MaxPageObjects, 20_000)) { WideTextWidth = pageWidth * WideTextShare };
            Walk(page, IntPtr.Zero, 0, ref stats);
            var chars = 0;
            var text = Native.LoadTextPage(page);
            if (text != IntPtr.Zero)
            {
                chars = Native.CountChars(text);
                Native.CloseTextPage(text);
            }
            if (stats.TextObjects > 0 && stats.VisibleTextObjects == 0)
            {
                // only invisible text: the OCR layer a scanner puts under the page image, not text a reader sees
                chars = 0;
            }
            // a scan may be stored as strips or tiles of one picture: together they cover the page
            var imageArea = Math.Max(stats.LargestImageArea, stats.ImageAreaSum);
            // a scan fitted to a page of another shape (a comic page on US Letter) fills its height or its width and leaves margins
            var fitted = stats.LargestImageArea >= area * 0.5
                && (stats.LargestImageHeight >= pageHeight * 0.9 || stats.LargestImageWidth >= pageWidth * 0.9);
            // the lettering of a digital comic (balloons, captions, a cover title) is text drawn over the picture in short lines;
            // running text (an afterword, a novel over a background picture) has lines across much of the page
            var lettering = stats.WideTextLines <= MaxLetteringWideLines;
            var kind = (imageArea >= area * 0.85 || fitted) && (chars <= 40 || lettering) ? BookContentKind.Comic
                : chars >= 200 ? BookContentKind.Text
                : BookContentKind.Unknown;
            // overlapping images (a cover drawn over a background) add up to more than the page
            var pictures = (int)Math.Clamp(Math.Floor(imageArea * 100 / area), 0, 100);
            return (kind, new ContentSample(index + 1, kind.ToApiName(), pictures, fitted, chars, stats.WideTextLines));
        }
        finally
        {
            Native.ClosePage(page);
        }
    }

    private struct ObjectStats(int limit, long fullDecodeThreshold = long.MaxValue)
    {
        public readonly int Limit = limit;
        /// <summary>Images with more pixels are checked for whether PDFium has to decode them in full (<see cref="DecodesInParts"/>)</summary>
        public readonly long FullDecodeThreshold = fullDecodeThreshold;
        /// <summary>Whether <see cref="ImageBytes"/> is counted (for a page that is about to be drawn: it makes PDFium load the images)</summary>
        public bool CountBytes;
        public int Objects;
        public double LargestImageArea;
        /// <summary>The width and height of the largest image on the page</summary>
        public double LargestImageWidth;
        public double LargestImageHeight;
        /// <summary>The areas of all images added up (overlaps counted twice)</summary>
        public double ImageAreaSum;
        public int TextObjects;
        /// <summary>Text objects not drawn invisibly (render mode 3 is an OCR layer under a scanned page)</summary>
        public int VisibleTextObjects;
        /// <summary>A visible text object at least this wide (in points) counts as a line of running text; 0: not counted</summary>
        public double WideTextWidth;
        /// <summary>Visible text objects at least <see cref="WideTextWidth"/> wide: lines of running text, not balloon lettering</summary>
        public int WideTextLines;
        public long LargestImagePixels;
        /// <summary>The compressed sizes of all images added up: what PDFium reads from the file to draw them and keeps with the document</summary>
        public long ImageBytes;
        /// <summary>The largest image above <see cref="FullDecodeThreshold"/> that PDFium decodes into memory in full</summary>
        public long LargestFullDecodePixels;
        public bool Exceeded;
    }

    /// <summary>Visits the objects of a page (<paramref name="form"/> zero) or a form object, depth-first, bounded</summary>
    private unsafe static void Walk(IntPtr page, IntPtr form, int depth, ref ObjectStats stats)
    {
        var count = form == IntPtr.Zero ? Native.CountPageObjects(page) : Native.CountFormObjects(form);
        for (var i = 0; i < count; i++)
        {
            if (++stats.Objects > stats.Limit)
            {
                stats.Exceeded = true;
                return;
            }
            var item = form == IntPtr.Zero ? Native.GetPageObject(page, i) : Native.GetFormObject(form, new CULong((nuint)i));
            if (item == IntPtr.Zero)
            {
                continue;
            }
            var type = Native.GetObjectType(item);
            if (type == Native.ObjectImage)
            {
                uint width = 0, height = 0;
                if (Native.GetImagePixelSize(item, &width, &height) != 0)
                {
                    var pixels = (long)width * height;
                    stats.LargestImagePixels = Math.Max(stats.LargestImagePixels, pixels);
                    if (stats.CountBytes)
                    {
                        stats.ImageBytes += (long)Native.GetImageDataRaw(item, null, default).Value;
                    }
                    if (pixels > stats.FullDecodeThreshold && pixels > stats.LargestFullDecodePixels && !DecodesInParts(item))
                    {
                        stats.LargestFullDecodePixels = pixels;
                    }
                }
                float l, b, r, t;
                if (Native.GetObjectBounds(item, &l, &b, &r, &t) != 0)
                {
                    var imageArea = Math.Max(0, (double)(r - l)) * Math.Max(0, (double)(t - b));
                    if (imageArea > stats.LargestImageArea)
                    {
                        stats.LargestImageArea = imageArea;
                        stats.LargestImageWidth = Math.Max(0, (double)(r - l));
                        stats.LargestImageHeight = Math.Max(0, (double)(t - b));
                    }
                    stats.ImageAreaSum += imageArea;
                }
            }
            else if (type == Native.ObjectText)
            {
                stats.TextObjects++;
                if (Native.GetTextRenderMode(item) != Native.TextRenderInvisible)
                {
                    stats.VisibleTextObjects++;
                    float l, b, r, t;
                    if (stats.WideTextWidth > 0 && Native.GetObjectBounds(item, &l, &b, &r, &t) != 0 && r - l >= stats.WideTextWidth)
                    {
                        stats.WideTextLines++;
                    }
                }
            }
            else if (type == Native.ObjectForm && depth < 8)
            {
                Walk(page, item, depth + 1, ref stats);
                if (stats.Exceeded)
                {
                    return;
                }
            }
        }
    }

    private unsafe static string? MetaText(IntPtr document, string tag)
    {
        var name = Encoding.ASCII.GetBytes(tag + "\0");
        fixed (byte* tagPointer = name)
        {
            var length = (long)Native.GetMetaText(document, tagPointer, null, default).Value;
            if (length <= 2 || length > 64 * 1024)
            {
                return null;
            }
            var buffer = new byte[length];
            fixed (byte* pointer = buffer)
            {
                Native.GetMetaText(document, tagPointer, pointer, new CULong((nuint)length));
            }
            return CleanText(Encoding.Unicode.GetString(buffer, 0, (int)length - 2));
        }
    }

    /// <summary>The outline flattened depth-first, at most 1000 entries and 16 levels, protected against cycles</summary>
    private unsafe static List<PdfOutlineEntry> Outline(IntPtr document, int pageCount)
    {
        var entries = new List<PdfOutlineEntry>();
        var visited = new HashSet<IntPtr>();
        var stack = new Stack<(IntPtr Bookmark, int Depth)>();
        var first = Native.GetFirstChildBookmark(document, IntPtr.Zero);
        if (first != IntPtr.Zero)
        {
            stack.Push((first, 0));
        }
        while (stack.Count > 0 && entries.Count < 1000 && visited.Count < 10_000)
        {
            var (bookmark, depth) = stack.Pop();
            if (!visited.Add(bookmark))
            {
                continue;
            }
            var title = BookmarkTitle(bookmark);
            var dest = Native.GetBookmarkDest(document, bookmark);
            if (dest == IntPtr.Zero && Native.GetBookmarkAction(bookmark) is var action && action != IntPtr.Zero
                && Native.GetActionType(action).Value == Native.ActionGoTo)
            {
                dest = Native.GetActionDest(document, action);
            }
            var index = dest == IntPtr.Zero ? -1 : Native.GetDestPageIndex(document, dest);
            if (title is not null)
            {
                entries.Add(new PdfOutlineEntry(title, index >= 0 && index < pageCount ? index : -1, depth));
            }
            // siblings after the children: push the sibling first
            var sibling = Native.GetNextSiblingBookmark(document, bookmark);
            if (sibling != IntPtr.Zero)
            {
                stack.Push((sibling, depth));
            }
            var child = Native.GetFirstChildBookmark(document, bookmark);
            if (child != IntPtr.Zero && depth < 15)
            {
                stack.Push((child, depth + 1));
            }
        }
        return entries;
    }

    private unsafe static string? BookmarkTitle(IntPtr bookmark)
    {
        var length = (long)Native.GetBookmarkTitle(bookmark, null, default).Value;
        if (length <= 2 || length > 8 * 1024)
        {
            return null;
        }
        var buffer = new byte[length];
        fixed (byte* pointer = buffer)
        {
            Native.GetBookmarkTitle(bookmark, pointer, new CULong((nuint)length));
        }
        return CleanText(Encoding.Unicode.GetString(buffer, 0, (int)length - 2));
    }

    /// <summary>Trimmed, control characters removed, at most 500 characters; null when empty</summary>
    internal static string? CleanText(string value)
    {
        var builder = new StringBuilder(Math.Min(value.Length, 500));
        foreach (var c in value)
        {
            if (builder.Length >= 500)
            {
                break;
            }
            builder.Append(char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format ? ' ' : c);
        }
        var text = builder.ToString().Trim();
        return text.Length == 0 ? null : text;
    }

    // ---------------------------------------------------------------- pages

    private unsafe PdfPageImage GetPage(string path, int pageIndex, int longEdge, bool allowPassthrough, PdfPriority priority, PdfLimits limits,
        CancellationToken cancellationToken)
    {
        var document = Open(path);
        var count = Native.GetPageCount(document);
        if (pageIndex < 0 || pageIndex >= count || pageIndex >= _options.MaxPages)
        {
            throw new PdfException("The page does not exist");
        }
        var page = Native.LoadPage(document, pageIndex);
        if (page == IntPtr.Zero)
        {
            throw new PdfException("The page cannot be read");
        }
        // what PDFium loads for this page and keeps: the data of all its images. Not the pixels of the largest one: a page put together
        // from many images, or one stored without loss (a tenth to half of its raw size), is many times that
        long loaded = 0;
        var changed = false;
        try
        {
            var raised = limits == PdfLimits.Raised;
            var maxImagePixels = raised ? Math.Max(_options.RaisedImagePixels, _options.MaxImagePixels) : _options.MaxImagePixels;
            var maxScanImagePixels = raised ? Math.Max(_options.RaisedScanImagePixels, _options.MaxScanImagePixels) : _options.MaxScanImagePixels;
            var stats = new ObjectStats(_options.MaxPageObjects, maxImagePixels) { CountBytes = true };
            Walk(page, IntPtr.Zero, 0, ref stats);
            loaded = stats.ImageBytes;
            if (stats.Exceeded)
            {
                throw new PdfRenderLimitException($"The page has more than {_options.MaxPageObjects} objects");
            }
            // An image PDFium decodes in full costs its pixels in memory: the plain limit. A baseline JPEG, JPEG 2000, CCITT or
            // JBIG2 image is decoded scaled down or at one bit per pixel (measured: 360 megapixels in 120 to 210 MB), so high
            // resolution scans pass up to a higher limit.
            if (stats.LargestFullDecodePixels > 0)
            {
                throw new PdfRenderLimitException(
                    $"An image of the page has {stats.LargestFullDecodePixels} pixels and must be decoded in full, more than the limit of {maxImagePixels}");
            }
            if (stats.LargestImagePixels > maxScanImagePixels)
            {
                throw new PdfRenderLimitException($"An image of the page has {stats.LargestImagePixels} pixels, more than the limit of {maxScanImagePixels}");
            }
            // a passed-through JPEG over the pixel limit would be refused by every reader of the CBZ: render it at the long edge
            if (allowPassthrough && stats.LargestImagePixels <= _options.MaxImagePixels && PassthroughJpeg(page) is { } jpeg)
            {
                return jpeg;
            }
            var timeout = raised ? (_options.RaisedRenderTimeout > _options.BulkRenderTimeout ? _options.RaisedRenderTimeout : _options.BulkRenderTimeout)
                : priority == PdfPriority.Bulk ? _options.BulkRenderTimeout : _options.RenderTimeout;
            var deadline = Deadline(timeout);
            var place = Place(page, longEdge);
            ShrinkPrintPictures(document, page, pageIndex, place, loaded, ref changed, cancellationToken);
            return Render(page, place, timeout, deadline, cancellationToken);
        }
        finally
        {
            Native.ClosePage(page);
            Charge(document, changed ? long.MaxValue / 2 : loaded);
        }
    }

    /// <summary>
    /// The raw JPEG of a page that consists of exactly one upright image covering (nearly) all of it, stored with the single filter
    /// DCTDecode; null otherwise
    /// </summary>
    private unsafe PdfPageImage? PassthroughJpeg(IntPtr page)
    {
        if (Native.GetPageRotation(page) != 0 || Native.CountPageObjects(page) != 1)
        {
            return null;
        }
        var image = Native.GetPageObject(page, 0);
        if (image == IntPtr.Zero || Native.GetObjectType(image) != Native.ObjectImage)
        {
            return null;
        }
        float width = Native.GetPageWidthF(page), height = Native.GetPageHeightF(page);
        float l, b, r, t;
        Native.Matrix matrix;
        if (width <= 0 || height <= 0 || Native.GetObjectBounds(image, &l, &b, &r, &t) == 0 || Native.GetObjectMatrix(image, &matrix) == 0)
        {
            return null;
        }
        // upright and not mirrored: no rotation or skew, positive scale
        if (matrix.A <= 0 || matrix.D <= 0 || Math.Abs(matrix.B) > 1e-3 || Math.Abs(matrix.C) > 1e-3)
        {
            return null;
        }
        var covers = (r - l) * (double)(t - b) >= 0.97 * width * height
            && l <= width * 0.02 && b <= height * 0.02 && r >= width * 0.98 && t >= height * 0.98;
        if (!covers || Native.GetImageFilterCount(image) != 1 || ImageFilter(image) != "DCTDecode")
        {
            return null;
        }
        var length = (long)Native.GetImageDataRaw(image, null, default).Value;
        if (length <= 0 || length > _options.MaxPassthroughBytes)
        {
            return null;
        }
        // native memory, not a new large array per page
        var data = new NativeBuffer((int)length);
        var written = (long)Native.GetImageDataRaw(image, data.Pointer, new CULong((nuint)length)).Value;
        if (written != length)
        {
            ((IDisposable)data).Dispose();
            return null;
        }
        return new PdfPageImage(data, (int)length, isJpeg: true, 0, 0, RenderFormat);
    }

    private unsafe static string? ImageFilter(IntPtr image, int index = 0)
    {
        var length = (long)Native.GetImageFilter(image, index, null, default).Value;
        if (length <= 0 || length > 256)
        {
            return null;
        }
        var buffer = new byte[length];
        fixed (byte* pointer = buffer)
        {
            Native.GetImageFilter(image, index, pointer, new CULong((nuint)length));
        }
        return Encoding.ASCII.GetString(buffer, 0, (int)length - 1);
    }

    /// <summary>The longest JPEG stream read to find out whether it is progressive; a longer one counts as decoded in full</summary>
    private const long MaxJpegProbeBytes = 256L * 1024 * 1024;

    /// <summary>
    /// Whether PDFium renders the image without holding all its pixels: a sequential (baseline) JPEG is decoded line by line and scaled
    /// down by libjpeg, JPEG 2000 at a reduced resolution, CCITT and JBIG2 at one bit per pixel. Everything else (Flate, LZW, raw data,
    /// a progressive JPEG, whose coefficients libjpeg keeps for the whole image, about 3.4 bytes per pixel) is decoded in full.
    /// </summary>
    private unsafe static bool DecodesInParts(IntPtr image)
    {
        var count = Native.GetImageFilterCount(image);
        if (count < 1)
        {
            return false;
        }
        switch (ImageFilter(image, count - 1))
        {
            case "JPXDecode" or "CCITTFaxDecode" or "JBIG2Decode":
                return true;
            case "DCTDecode" when count == 1:
                var length = (long)Native.GetImageDataRaw(image, null, default).Value;
                if (length <= 0 || length > MaxJpegProbeBytes)
                {
                    return false;
                }
                using (var data = new NativeBuffer((int)length))
                {
                    return (long)Native.GetImageDataRaw(image, data.Pointer, new CULong((nuint)length)).Value == length
                        && IsSequentialJpeg(new ReadOnlySpan<byte>(data.Pointer, (int)length));
                }
            default:
                return false;
        }
    }

    /// <summary>Whether the JPEG's frame is baseline or extended sequential Huffman (SOF0, SOF1); false for anything else</summary>
    internal static bool IsSequentialJpeg(ReadOnlySpan<byte> jpeg) => SequentialFrame(jpeg) >= 0;

    /// <summary>Whether the JPEG is sequential and has four components (CMYK or YCCK)</summary>
    private static bool HasFourInks(ReadOnlySpan<byte> jpeg) => SequentialFrame(jpeg) is >= 0 and var frame && frame + 9 < jpeg.Length && jpeg[frame + 9] == 4;

    /// <summary>Where the frame header (SOF0 or SOF1) starts; -1 for anything but a sequential Huffman JPEG</summary>
    private static int SequentialFrame(ReadOnlySpan<byte> jpeg)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
        {
            return -1;
        }
        var position = 2;
        while (position + 1 < jpeg.Length)
        {
            if (jpeg[position] != 0xFF)
            {
                return -1;
            }
            var marker = jpeg[position + 1];
            if (marker == 0xFF)
            {
                // fill byte
                position++;
                continue;
            }
            switch (marker)
            {
                case 0xC0 or 0xC1:
                    return position;
                case 0xDA or 0xD9 or (>= 0xC2 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC):
                    // scan or end before a frame, or another frame type (progressive, lossless, arithmetic)
                    return -1;
                case 0x01 or (>= 0xD0 and <= 0xD7):
                    position += 2;
                    continue;
            }
            if (position + 3 >= jpeg.Length)
            {
                return -1;
            }
            var segment = (jpeg[position + 2] << 8) | jpeg[position + 3];
            if (segment < 2)
            {
                return -1;
            }
            position += 2 + segment;
        }
        return -1;
    }

    /// <summary>The picture of a page that is one picture with margins (see <see cref="PictureCrop"/>), in page points</summary>
    private readonly record struct Crop(float Left, float Bottom, float Right, float Top, long PixelLongEdge);

    /// <summary>
    /// The bounds of the one image of an unrotated page that holds nothing else (but invisible OCR text), when it leaves margins: at
    /// least half the page, filling 90 % of its height or width, not (nearly) all of it. Scan tools put comic pages on US Letter or A4
    /// like that; cut to the picture, the page has no white bars and keeps the scan's own resolution. Null for any other page.
    /// </summary>
    private unsafe static Crop? PictureCrop(IntPtr page)
    {
        if (Native.GetPageRotation(page) != 0)
        {
            return null;
        }
        var count = Native.CountPageObjects(page);
        if (count is < 1 or > 64)
        {
            return null;
        }
        var image = IntPtr.Zero;
        for (var i = 0; i < count; i++)
        {
            var item = Native.GetPageObject(page, i);
            if (item == IntPtr.Zero)
            {
                return null;
            }
            var type = Native.GetObjectType(item);
            if (type == Native.ObjectImage && image == IntPtr.Zero)
            {
                image = item;
            }
            else if (type != Native.ObjectText || Native.GetTextRenderMode(item) != Native.TextRenderInvisible)
            {
                return null;
            }
        }
        double width = Native.GetPageWidthF(page), height = Native.GetPageHeightF(page);
        float l, b, r, t;
        if (image == IntPtr.Zero || width <= 0 || height <= 0 || Native.GetObjectBounds(image, &l, &b, &r, &t) == 0)
        {
            return null;
        }
        // inside the page box only
        l = Math.Max(l, 0f);
        b = Math.Max(b, 0f);
        r = (float)Math.Min(r, width);
        t = (float)Math.Min(t, height);
        double w = r - l, h = t - b;
        if (w <= 0 || h <= 0 || w * h < width * height * 0.5 || (h < height * 0.9 && w < width * 0.9) || w * h >= width * height * 0.98)
        {
            return null;
        }
        uint pixelWidth = 0, pixelHeight = 0;
        var pixels = Native.GetImagePixelSize(image, &pixelWidth, &pixelHeight) != 0 ? Math.Max(pixelWidth, pixelHeight) : 0;
        return new Crop(l, b, r, t, pixels);
    }

    /// <summary>Smaller pictures are drawn by PDFium in no time</summary>
    private const long MinPrintPicturePixels = 1_000_000;

    /// <summary>
    /// Replaces the pictures of a print PDF (JPEGs of the four printing inks with a colour profile) by the same pictures in sRGB at about
    /// the size they are drawn (<see cref="IImageProcessor.DrawPrintPicture"/>). PDFium converts every pixel of the full picture through the
    /// profile and shrinks it then, which takes about ten times as long; it still draws the page, with the text and drawings over the
    /// pictures. A picture that is not clearly such a one stays as it is.
    /// </summary>
    /// <param name="replaced">Set when a picture was replaced: PDFium keeps the new one for the document's next requests, so the document must be closed</param>
    private unsafe void ShrinkPrintPictures(IntPtr document, IntPtr page, int pageIndex, Placement place, long imageBytes, ref bool replaced,
        CancellationToken cancellationToken)
    {
        (NativeBuffer Memory, int Length)? copy = null;
        try
        {
            var scale = Math.Max(place.FullWidth / Math.Max(1.0, Native.GetPageWidthF(page)), place.FullHeight / Math.Max(1.0, Native.GetPageHeightF(page)));
            var count = Native.CountPageObjects(page);
            for (var i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var image = Native.GetPageObject(page, i);
                if (image == IntPtr.Zero || Native.GetObjectType(image) != Native.ObjectImage)
                {
                    continue;
                }
                uint width = 0, height = 0;
                nuint profileLength = 0;
                if (Native.GetImagePixelSize(image, &width, &height) == 0 || (long)width * height is < MinPrintPicturePixels || (long)width * height > _options.MaxImagePixels
                    || Native.GetImageFilterCount(image) != 1 || ImageFilter(image) != "DCTDecode"
                    || Native.GetImageIccProfile(image, page, null, 0, &profileLength) == 0 || profileLength is 0 or > MaxProfileBytes)
                {
                    continue;
                }
                var length = (long)Native.GetImageDataRaw(image, null, default).Value;
                if (length <= 0 || length > _options.MaxPassthroughBytes)
                {
                    continue;
                }
                using var jpeg = new NativeBuffer((int)length);
                using var profile = new NativeBuffer((int)profileLength);
                if ((long)Native.GetImageDataRaw(image, jpeg.Pointer, new CULong((nuint)length)).Value != length || !HasFourInks(jpeg.GetSpan())
                    || Native.GetImageIccProfile(image, page, profile.Pointer, profileLength, &profileLength) == 0)
                {
                    continue;
                }
                copy ??= PdfImageDictionary.WritePage(document, pageIndex, imageBytes);
                if (copy is not { } written)
                {
                    break;
                }
                var samples = PdfImageDictionary.Samples(written.Memory.GetSpan()[..written.Length], jpeg.GetSpan());
                if (samples == InkSamples.Unknown)
                {
                    continue;
                }
                var (drawnWidth, drawnHeight) = LargestDrawn(page, width, height, scale);
                using var picture = _images.DrawPrintPicture(jpeg.GetSpan(), profile.GetSpan(), samples == InkSamples.Inverted,
                    (int)Math.Min(drawnWidth, width), (int)Math.Min(drawnHeight, height));
                replaced |= picture is not null && Replace(image, picture);
            }
        }
        finally
        {
            ((IDisposable?)copy?.Memory)?.Dispose();
        }
    }

    /// <summary>
    /// The largest size in pixels (the lengths of the sides, also when it is turned) at which the page draws a picture of
    /// <paramref name="width"/> × <paramref name="height"/>: one drawn several times is one picture to PDFium, replaced everywhere at once
    /// </summary>
    private static unsafe (double Width, double Height) LargestDrawn(IntPtr page, uint width, uint height, double scale)
    {
        double drawnWidth = 0, drawnHeight = 0;
        var count = Native.CountPageObjects(page);
        for (var i = 0; i < count; i++)
        {
            var image = Native.GetPageObject(page, i);
            uint otherWidth = 0, otherHeight = 0;
            Native.Matrix matrix;
            if (image != IntPtr.Zero && Native.GetObjectType(image) == Native.ObjectImage && Native.GetImagePixelSize(image, &otherWidth, &otherHeight) != 0
                && otherWidth == width && otherHeight == height && Native.GetObjectMatrix(image, &matrix) != 0)
            {
                drawnWidth = Math.Max(drawnWidth, Math.Sqrt((matrix.A * (double)matrix.A) + (matrix.B * (double)matrix.B)) * scale);
                drawnHeight = Math.Max(drawnHeight, Math.Sqrt((matrix.C * (double)matrix.C) + (matrix.D * (double)matrix.D)) * scale);
            }
        }
        return (drawnWidth, drawnHeight);
    }

    /// <summary>The largest colour profile read (printers' profiles take 0.5 to 3 MB)</summary>
    private const int MaxProfileBytes = 16 * 1024 * 1024;

    private static unsafe bool Replace(IntPtr image, PdfPageImage picture)
    {
        using var pixels = picture.Pixels.Pin();
        var bitmap = Native.CreateBitmap(picture.Width, picture.Height, Native.BitmapBgr, pixels.Pointer, picture.Width * picture.BytesPerPixel);
        if (bitmap == IntPtr.Zero)
        {
            return false;
        }
        try
        {
            return Native.SetImageBitmap(null, 0, image, bitmap) != 0;
        }
        finally
        {
            Native.DestroyBitmap(bitmap);
        }
    }

    /// <summary>Where a page lands in its bitmap: shifted so that only its picture is inside when it is cut to it (see <see cref="PictureCrop"/>)</summary>
    private readonly record struct Placement(int Width, int Height, int StartX, int StartY, int FullWidth, int FullHeight);

    private Placement Place(IntPtr page, int longEdge)
    {
        var pageWidth = Native.GetPageWidthF(page);
        var pageHeight = Native.GetPageHeightF(page);
        var crop = PictureCrop(page);
        var size = crop is { } c ? new PdfPageSize(c.Right - c.Left, c.Top - c.Bottom) : new PdfPageSize(pageWidth, pageHeight);
        // a picture is never rendered larger than the scan it holds
        var targetEdge = crop is { PixelLongEdge: > 0 } withPixels ? (int)Math.Min(longEdge, withPixels.PixelLongEdge) : longEdge;
        var (width, height) = size.Scaled(Math.Clamp(targetEdge, 16, 16_384), _options.MaxImagePixels);
        if (crop is not { } box)
        {
            return new Placement(width, height, 0, 0, width, height);
        }
        var scale = width / (double)Math.Max(1f, box.Right - box.Left);
        return new Placement(width, height, -(int)Math.Round(box.Left * scale), -(int)Math.Round((pageHeight - box.Top) * scale),
            (int)Math.Round(pageWidth * scale), (int)Math.Round(pageHeight * scale));
    }

    private static int RenderBytesPerPixel => RenderFormat == PdfPixelFormat.Bgr24 ? 3 : 4;

    private static long Deadline(TimeSpan timeout) => Stopwatch.GetTimestamp() + (long)(timeout.TotalSeconds * Stopwatch.Frequency);

    private PdfPageImage Render(IntPtr page, Placement place, TimeSpan timeout, long deadline, CancellationToken cancellationToken)
    {
        var pixels = Draw(page, place, 0, place.Height, timeout, deadline, cancellationToken);
        return new PdfPageImage(pixels, pixels.Length, isJpeg: false, place.Width, place.Height, RenderFormat);
    }

    /// <summary>Draws the rows from <paramref name="top"/> on of the placed page</summary>
    private unsafe NativeBuffer Draw(IntPtr page, Placement place, int top, int rows, TimeSpan timeout, long deadline, CancellationToken cancellationToken)
    {
        var stride = place.Width * RenderBytesPerPixel;
        // Native memory that PDFium renders into directly and the encoder reads in place; freed when the caller disposes the image
        var pixels = new NativeBuffer(checked(stride * rows));
        var slice = Stopwatch.Frequency / 20;
        try
        {
            var bitmap = Native.CreateBitmap(place.Width, rows, RenderFormat == PdfPixelFormat.Bgr24 ? Native.BitmapBgr : Native.BitmapBgrx, pixels.Pointer, stride);
            if (bitmap == IntPtr.Zero)
            {
                throw new PdfRenderLimitException("The page bitmap could not be created");
            }
            try
            {
                Native.FillRect(bitmap, 0, 0, place.Width, rows, new CULong(0xFFFFFFFF));
                Volatile.Write(ref _sliceEnd, Stopwatch.GetTimestamp() + slice);
                var status = Native.RenderStart(bitmap, page, place.StartX, place.StartY - top, place.FullWidth, place.FullHeight, 0,
                    Native.RenderAnnotations | Native.RenderLimitedImageCache, _renderPause);
                try
                {
                    while (status == Native.RenderToBeContinued)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (Stopwatch.GetTimestamp() > deadline)
                        {
                            throw new PdfRenderLimitException($"Rendering the page took longer than {timeout.TotalSeconds:0} s");
                        }
                        Volatile.Write(ref _sliceEnd, Stopwatch.GetTimestamp() + slice);
                        status = Native.RenderContinue(page, _renderPause);
                    }
                }
                finally
                {
                    Native.RenderClose(page);
                }
                if (status != Native.RenderDone)
                {
                    throw new PdfException("The page could not be rendered");
                }
            }
            finally
            {
                Native.DestroyBitmap(bitmap);
            }
        }
        catch
        {
            ((IDisposable)pixels).Dispose();
            throw;
        }
        return pixels;
    }

    // ---------------------------------------------------------------- work items

    private abstract class WorkItem
    {
        /// <summary>A person asked for it directly: it does not wait for the processor limit</summary>
        public bool Exempt { get; init; }

        public abstract void Execute();
        public abstract void Fail(Exception exception);
        public abstract void TryCancel();
    }

    private sealed class WorkItem<T>(Func<CancellationToken, T> work, CancellationToken cancellationToken) : WorkItem
    {
        private readonly TaskCompletionSource<T> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<T> Task => _completion.Task;

        public override void Execute()
        {
            if (cancellationToken.IsCancellationRequested || _completion.Task.IsCompleted)
            {
                _completion.TrySetCanceled(cancellationToken);
                return;
            }
            try
            {
                var result = work(cancellationToken);
                if (!_completion.TrySetResult(result) && result is IDisposable unclaimed)
                {
                    // cancelled while it ran: nobody takes the page, free its native memory now
                    unclaimed.Dispose();
                }
            }
            catch (OperationCanceledException)
            {
                _completion.TrySetCanceled(cancellationToken);
            }
            catch (Exception exception)
            {
                _completion.TrySetException(exception);
            }
        }

        public override void Fail(Exception exception) => _completion.TrySetException(exception);

        public override void TryCancel() => _completion.TrySetCanceled(cancellationToken);
    }
}
