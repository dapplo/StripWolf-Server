// In-process benchmark of the conversion and image code of the Files and Imaging adapters (see tests/bench/README.md).
//
//   python3 tests/bench/genconv.py --out /var/tmp/bench-conv
//   dotnet run -c Release --project tests/bench/ConvBench -- /var/tmp/bench-conv [scenario ...]
//
// Every scenario runs once to warm up and then measured: wall time, CPU time of the process, managed bytes allocated
// (GC.GetTotalAllocatedBytes), the share of it on the large object heap and the pinned object heap (from the runtime's
// GCAllocationTick events, about one per 100 KB), garbage collections per generation and the peak RSS of the scenario.

using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.IO.Compression;
using System.Text.Json;
using StripWolf.Server.Application.ComicFiles;
using StripWolf.Server.Files.Archives;
using StripWolf.Server.Application.Imaging;
using StripWolf.Server.Files.Images;
using StripWolf.Server.Imaging;
using StripWolf.Server.Application.Pdf;
using StripWolf.Server.Files.Pdf;

var inputs = args.Length > 0 ? args[0] : "/var/tmp/bench-conv";
var selected = args.Skip(1).ToHashSet(StringComparer.OrdinalIgnoreCase);
var lib = Path.Combine(inputs, "Conv");
var pageFiles = Directory.GetFiles(Path.Combine(inputs, "pages"), "*.jpg").Order().ToArray();
var pages = pageFiles.Select(File.ReadAllBytes).ToArray();
var temp = Directory.CreateTempSubdirectory("convbench-").FullName;
using var listener = new AllocationListener();
using var images = new ImageService(new ImageServiceOptions { MaxConcurrency = 2 });
using var pdf = new PdfService(new PdfOptions(), images);

var scenarios = new List<(string Name, Func<Task<object?>> Run)>
{
    ("cover", async () =>
    {
        // a cover from a page entry: the archive's entry stream is not seekable, so the service buffers it first
        long bytes = 0;
        for (var i = 0; i < 40; i++)
        {
            var output = new CountingStream();
            await images.CreateThumbnailAsync(new ForwardOnlyStream(pages[i % pages.Length]), output, 300, 300);
            bytes += output.Length;
        }
        return new { count = 40, avg_bytes = bytes / 40 };
    }),
    ("png", async () =>
    {
        long bytes = 0;
        for (var i = 0; i < 4; i++)
        {
            var output = new CountingStream();
            await images.ConvertAsync(new MemoryStream(pages[i % pages.Length], false), output, ImageTargetFormat.Png);
            bytes += output.Length;
        }
        return new { count = 4, avg_bytes = bytes / 4 };
    }),
    ("jpeg", async () =>
    {
        long bytes = 0;
        for (var i = 0; i < 8; i++)
        {
            var output = new CountingStream();
            await images.ConvertAsync(new MemoryStream(pages[i % pages.Length], false), output, ImageTargetFormat.Jpeg);
            bytes += output.Length;
        }
        return new { count = 8, avg_bytes = bytes / 8 };
    }),
    ("webp", async () =>
    {
        long bytes = 0;
        for (var i = 0; i < 4; i++)
        {
            var output = new CountingStream();
            await images.ConvertAsync(new MemoryStream(pages[i % pages.Length], false), output, ImageTargetFormat.Webp);
            bytes += output.Length;
        }
        return new { count = 4, avg_bytes = bytes / 4 };
    }),
    ("pdf-render", () => PdfToZip(Path.Combine(lib, "Image PDF 200.pdf"), 60)),
    ("pdf-text", () => PdfToZip(Path.Combine(lib, "Text PDF.pdf"), 60)),
    ("pdf-passthrough", () => PdfToZip(Path.Combine(lib, "Passthrough PDF 200.pdf"), 200)),
    ("open-zip", () =>
    {
        // what every analysis, cover and page reader pays to open a ZIP-based book (here the EPUB, 64 entries)
        for (var i = 0; i < 200; i++)
        {
            using var archive = BookArchive.Open(Path.Combine(lib, "Image EPUB.epub"));
        }
        return Task.FromResult<object?>(new { opened = 200 });
    }),
    ("solid-7z", () =>
    {
        using var archive = BookArchive.Open(Path.Combine(lib, "Solid 7z.cb7"));
        var entries = archive.Entries.Where(entry => entry.Name.EndsWith(".jpg", StringComparison.Ordinal)).OrderBy(entry => entry.Name, StringComparer.Ordinal).ToList();
        var target = Path.Combine(temp, "solid.cbz");
        using (var file = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024))
        {
            CbzRepacker.Repack(archive, entries.Select((entry, i) => new RepackPage(entry.Name, $"{i + 1:D4}.jpg")).ToList(), file,
                new RepackOptions { MaxTotalBytes = long.MaxValue, SpillDirectory = temp });
        }
        var size = new FileInfo(target).Length;
        File.Delete(target);
        return Task.FromResult<object?>(new { pages = entries.Count, cbz_mib = Math.Round(size / 1048576.0, 1) });
    }),
};

// A PDF to a CBZ the way the server's conversion does it: each page as the page's own JPEG or rendered and encoded, then written
// as a stored zip entry
async Task<object?> PdfToZip(string path, int count)
{
    var target = Path.Combine(temp, "pdf.cbz");
    var info = await pdf.InspectAsync(path, PdfPriority.Bulk);
    await using (var file = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous))
    using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
    {
        for (var page = 0; page < Math.Min(count, info.PageCount); page++)
        {
            await using var entry = await zip.CreateEntry($"{page + 1:D4}.jpg", CompressionLevel.NoCompression).OpenAsync();
            await ConversionPage(path, page, entry);
        }
    }
    var size = new FileInfo(target).Length;
    File.Delete(target);
    return new { pages = Math.Min(count, info.PageCount), cbz_mib = Math.Round(size / 1048576.0, 2), avg_page_kib = size / 1024 / Math.Min(count, info.PageCount) };
}

// The server's way of making one page of a conversion (Reading/PdfPages.WriteForConversionAsync): the page's own JPEG or the
// rendered page encoded straight into the entry. (Before the review the server took the JPEG bytes into an array first and then
// wrote them: GetPageImageAsync, EncodeBgraAsJpegAsync into a MemoryStream, ToArray; the "before" numbers were measured that way.)
Task ConversionPage(string path, int page, Stream entry) => pdf.WritePageJpegAsync(path, page, 2000, 88, PdfPriority.Bulk, entry);

var results = new List<Dictionary<string, object?>>();
foreach (var (name, run) in scenarios)
{
    if (selected.Count > 0 && !selected.Contains(name))
    {
        continue;
    }
    await run(); // warm-up
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    images.ReleaseRetainedResources();
    await Task.Delay(200);
    ResetPeakRss();
    var process = Process.GetCurrentProcess();
    var cpu0 = process.TotalProcessorTime;
    var allocated0 = GC.GetTotalAllocatedBytes(precise: true);
    var gc0 = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
    listener.Reset();
    var watch = Stopwatch.StartNew();
    var extra = await run();
    watch.Stop();
    await Task.Delay(300); // the allocation events arrive asynchronously
    process.Refresh();
    var row = new Dictionary<string, object?>
    {
        ["scenario"] = name,
        ["wall_ms"] = watch.ElapsedMilliseconds,
        ["cpu_ms"] = (long)(process.TotalProcessorTime - cpu0).TotalMilliseconds,
        ["alloc_mib"] = Math.Round((GC.GetTotalAllocatedBytes(precise: true) - allocated0) / 1048576.0, 1),
        ["loh_mib"] = Math.Round(listener.Large / 1048576.0, 1),
        ["poh_mib"] = Math.Round(listener.Pinned / 1048576.0, 1),
        ["gc0"] = GC.CollectionCount(0) - gc0.Item1,
        ["gc1"] = GC.CollectionCount(1) - gc0.Item2,
        ["gc2"] = GC.CollectionCount(2) - gc0.Item3,
        ["peak_rss_mib"] = Math.Round(PeakRssKib() / 1024.0, 1),
        ["result"] = extra,
    };
    results.Add(row);
    Console.WriteLine(JsonSerializer.Serialize(row));
}
Directory.Delete(temp, recursive: true);

static void ResetPeakRss()
{
    try
    {
        File.WriteAllText("/proc/self/clear_refs", "5");
    }
    catch (IOException)
    {
    }
    catch (UnauthorizedAccessException)
    {
    }
}

static long PeakRssKib()
{
    foreach (var line in File.ReadLines("/proc/self/status"))
    {
        if (line.StartsWith("VmHWM:", StringComparison.Ordinal))
        {
            return long.Parse(line.AsSpan(6).Trim().TrimEnd("kB").Trim(), System.Globalization.CultureInfo.InvariantCulture);
        }
    }
    return 0;
}

/// <summary>Sums the runtime's allocation ticks (about one per 100 KB) by heap: small, large, pinned</summary>
internal sealed class AllocationListener : EventListener
{
    private long _large;
    private long _pinned;

    public long Large => Interlocked.Read(ref _large);

    public long Pinned => Interlocked.Read(ref _pinned);

    public void Reset()
    {
        Interlocked.Exchange(ref _large, 0);
        Interlocked.Exchange(ref _pinned, 0);
    }

    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name == "Microsoft-Windows-DotNETRuntime")
        {
            EnableEvents(source, EventLevel.Verbose, (EventKeywords)0x1);
        }
    }

    protected override void OnEventWritten(EventWrittenEventArgs data)
    {
        if (data.EventName is null || !data.EventName.StartsWith("GCAllocationTick", StringComparison.Ordinal) || data.PayloadNames is null)
        {
            return;
        }
        var kindIndex = data.PayloadNames.IndexOf("AllocationKind");
        var amountIndex = data.PayloadNames.IndexOf("AllocationAmount64");
        if (kindIndex < 0 || amountIndex < 0)
        {
            return;
        }
        var kind = Convert.ToInt32(data.Payload![kindIndex], System.Globalization.CultureInfo.InvariantCulture);
        var amount = Convert.ToInt64(data.Payload[amountIndex], System.Globalization.CultureInfo.InvariantCulture);
        if (kind == 1)
        {
            Interlocked.Add(ref _large, amount);
        }
        else if (kind == 2)
        {
            Interlocked.Add(ref _pinned, amount);
        }
    }
}

/// <summary>Counts what is written and keeps nothing, so a scenario measures the service's allocations, not a destination's</summary>
internal sealed class CountingStream : Stream
{
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => Position;
    public override long Position { get; set; }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => Position += count;
    public override void Write(ReadOnlySpan<byte> buffer) => Position += buffer.Length;
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        Position += buffer.Length;
        return ValueTask.CompletedTask;
    }
}

/// <summary>A read-only stream that cannot seek, like an archive entry</summary>
internal sealed class ForwardOnlyStream(byte[] data) : MemoryStream(data, false)
{
    public override bool CanSeek => false;
}
